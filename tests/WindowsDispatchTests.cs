using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using Xunit;

namespace RDPVault.Tests;

public sealed class WindowsDispatchTests
{
    private sealed class Offline : WindowsConnectionPreparation
    {
        internal readonly List<string> Events = [];
        internal readonly List<IPEndPoint> Sent = [];
        internal readonly List<LaunchProgressUpdate> Progress = [];
        internal Func<IPEndPoint, bool> Reject = _ => false;
        internal Exception? LookupError;
        internal Exception? KnockError;
        internal IPStatus Reply = IPStatus.Success;
        internal Action? Tick;
        internal bool Skip;

        internal Task Run(RdpProfile p, CancellationToken ct = default)
            => RunAsync(p, Progress.Add, () => Skip, () => Skip = false, ct);

        internal override Task WaitOneSecondAsync(CancellationToken ct)
        {
            Events.Add("wait");
            Tick?.Invoke();
            return Task.CompletedTask;
        }

        internal override Task<IPAddress[]> LookupAsync(string host, CancellationToken ct)
        {
            if (LookupError != null) throw LookupError;
            Assert.Equal("edge.invalid", host);
            return Task.FromResult(new[] { IPAddress.Parse("192.0.2.77") });
        }

        internal override IEnumerable<(IPAddress Local, IPAddress Broadcast)> Interfaces()
        {
            yield return (IPAddress.Parse("198.51.100.5"), IPAddress.Parse("198.51.100.255"));
        }

        internal override Task SendUdpAsync(IPAddress? local, IPEndPoint destination, byte[] packet, CancellationToken ct)
        {
            Assert.Equal(new string('F', 12) + string.Concat(Enumerable.Repeat("021122334455", 16)), Convert.ToHexString(packet));
            if (Reject(destination)) throw new SocketException((int)SocketError.NetworkUnreachable);
            if (Sent.Count == 0) Events.Add("wake");
            Sent.Add(destination);
            return Task.CompletedTask;
        }

        internal override Task<IPStatus> PingAsync(string host, byte[] payload, CancellationToken ct)
        {
            Events.Add("icmp:" + host);
            Assert.Equal(new byte[32], payload);
            if (KnockError != null) throw KnockError;
            return Task.FromResult(Reply);
        }

        internal override Task ConnectAsync(IPEndPoint endpoint, string host, CancellationToken ct)
        {
            Events.Add("tcp:" + endpoint);
            if (KnockError != null) throw KnockError;
            return Task.CompletedTask;
        }
    }

    private static RdpProfile Profile() => new()
    {
        Host = "edge.invalid:43001", EnableWol = true, WolMacAddress = "02-11-22-33-44-55",
        WolPort = 40009, WolWaitSeconds = 2, EnableIcmpKnock = true,
        KnockTcpPort = 40123, KnockDelaySeconds = 1, IcmpKnockSignature = new string('0', 64)
    };

    [Theory]
    [InlineData("192.0.2.77")]
    [InlineData("edge.invalid:43001")]
    public async Task CorrectMagicPacketAndIndependentDestinations(string host)
    {
        var p = Profile();
        p.Host = host;
        p.Port = 43001;
        p.WolBroadcastIp = "192.0.2.255";
        var network = new Offline();
        await network.Run(p);
        foreach (string dest in new[] { "192.0.2.77", "192.0.2.255", "255.255.255.255", "198.51.100.255" })
            foreach (int port in new[] { 40009, 7, 43001 })
                Assert.Contains(new IPEndPoint(IPAddress.Parse(dest), port), network.Sent);
        Assert.DoesNotContain(network.Sent, t => t.Port == 40123);
    }

    [Theory]
    [InlineData("2001:db8::77")]
    [InlineData("[2001:db8::77]:43001")]
    public async Task IPv6NeverBecomesIPv4(string host)
    {
        var p = Profile();
        p.Host = host;
        var network = new Offline();
        await network.Run(p);
        Assert.Contains(IPEndPoint.Parse("[2001:db8::77]:40009"), network.Sent);
        Assert.All(network.Sent, t => Assert.Contains(t.Address.ToString(), new[] { "2001:db8::77", "198.51.100.255", "255.255.255.255" }));
        Assert.Contains("icmp:2001:db8::77", network.Events);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BroadcastOrFallbackPortCannotMaskWanFailure(bool onlyPrimary)
    {
        var network = new Offline { Reject = t => t.Address.ToString() == "192.0.2.77" && (!onlyPrimary || t.Port == 40009) };
        var error = await Assert.ThrowsAsync<IOException>(() => network.Run(Profile()));
        Assert.Contains("40009", error.Message);
        Assert.Contains(network.Sent, t => t.Address.Equals(IPAddress.Broadcast));
        Assert.DoesNotContain(network.Progress, u => u.Details.Contains("Windows accepted"));
        Assert.Equal(new[] { "wake" }, network.Events);
    }

    [Fact]
    public async Task CustomTargetFailureIsReportedEvenIfHostAccepted()
    {
        var p = Profile();
        p.WolBroadcastIp = "192.0.2.255";
        var network = new Offline { Reject = t => t.Address.ToString() == p.WolBroadcastIp };
        await Assert.ThrowsAsync<IOException>(() => network.Run(p));
        Assert.Contains(IPEndPoint.Parse("192.0.2.77:40009"), network.Sent);
    }

    [Fact]
    public async Task PingExceptionStopsKnockFirstBeforeWake()
    {
        var p = Profile();
        p.KnockBeforeWolWindows = true;
        var network = new Offline { KnockError = new PingException("No local route") };
        await Assert.ThrowsAsync<PingException>(() => network.Run(p));
        Assert.Empty(network.Sent);
    }

    [Fact]
    public async Task RouteFailuresAreNotDroppedKnocks()
    {
        var p = Profile();
        p.EnableWol = false;
        await Assert.ThrowsAsync<IOException>(() => new Offline { Reply = IPStatus.DestinationNetworkUnreachable }.Run(p));
        p.KnockProtocol = "TCP";
        var network = new Offline { KnockError = new SocketException((int)SocketError.NetworkUnreachable) };
        await Assert.ThrowsAsync<IOException>(() => network.Run(p));
        Assert.Equal(new[] { "tcp:192.0.2.77:40123" }, network.Events);
    }

    [Theory]
    [InlineData(false, "ICMP", "wake,wait,wait,icmp:edge.invalid,wait")]
    [InlineData(true, "ICMP", "icmp:edge.invalid,wait,wake,wait,wait")]
    [InlineData(false, "TCP", "wake,wait,wait,tcp:192.0.2.77:40123,wait")]
    [InlineData(true, "TCP", "tcp:192.0.2.77:40123,wait,wake,wait,wait")]
    public async Task BothOrdersPreserveDelaysAndAllowUnansweredKnocks(bool first, string protocol, string expected)
    {
        var p = Profile();
        p.KnockBeforeWolWindows = first;
        p.KnockProtocol = protocol;
        var network = new Offline { Reply = IPStatus.TimedOut };
        if (protocol == "TCP") network.KnockError = new SocketException((int)SocketError.ConnectionRefused);
        await network.Run(p);
        Assert.Equal(expected, string.Join(",", network.Events));
        Assert.Equal(3, network.Progress.Count(x => x.CanSkip));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelDuringFirstWaitStopsSecondStage(bool first)
    {
        using var cts = new CancellationTokenSource();
        var p = Profile();
        p.KnockBeforeWolWindows = first;
        var network = new Offline { Tick = cts.Cancel };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => network.Run(p, cts.Token));
        Assert.Equal(new[] { first ? "icmp:edge.invalid" : "wake", "wait" }, network.Events);
    }

    [Fact]
    public async Task SkipOnlyAffectsCurrentWait()
    {
        var network = new Offline();
        network.Tick = () => network.Skip = true;
        await network.Run(Profile());
        Assert.Equal(new[] { "wake", "wait", "icmp:edge.invalid", "wait" }, network.Events);
    }

    [Fact]
    public async Task DisabledStagesStayDisabled()
    {
        var p = Profile();
        p.KnockBeforeWolWindows = true;
        p.EnableIcmpKnock = false;
        p.WolWaitSeconds = 0;
        var network = new Offline();
        await network.Run(p);
        Assert.Equal(new[] { "wake" }, network.Events);
        p.EnableWol = false;
        await network.Run(p);
        Assert.Single(network.Events);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DnsFailureDoesNotReportSuccess(bool knockFirst)
    {
        var p = Profile();
        p.KnockProtocol = "TCP";
        p.KnockBeforeWolWindows = knockFirst;
        var network = new Offline { LookupError = new SocketException((int)SocketError.HostNotFound) };
        var error = await Record.ExceptionAsync(() => network.Run(p));
        Assert.True(error is IOException or SocketException);
        Assert.Equal(knockFirst, network.Sent.Count == 0);
        Assert.DoesNotContain(network.Progress, x => x.CanSkip);
    }

    [Fact]
    public async Task CustomDestinationSuccessIsDistinctFromFailedHost()
    {
        var p = Profile();
        p.WolBroadcastIp = "192.0.2.255";
        var network = new Offline { Reject = t => t.Address.ToString() == "192.0.2.77" };
        var report = await network.WakeAsync(p, CancellationToken.None);
        Assert.Contains("192.0.2.255:40009", report);
        Assert.Contains("host send failed", report);
        Assert.DoesNotContain("192.0.2.77", report);
    }

    [Fact]
    public void ExistingConnectionsDefaultToWakeFirst()
    {
        var old = JsonSerializer.Deserialize("{}", VaultJsonContext.Default.RdpProfile);
        Assert.False(old!.KnockBeforeWolWindows);
    }
}
