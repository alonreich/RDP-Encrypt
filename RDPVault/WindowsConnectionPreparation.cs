using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace RDPVault;

public sealed class LaunchProgressUpdate
{
    public string Step { get; init; } = "";
    public string Details { get; init; } = "";
    public int? SecondsRemaining { get; init; }
    public double? ProgressPercent { get; init; }
    public bool IsIndeterminate { get; init; } = true;
    public bool CanSkip { get; init; }
    public string? SkipStageLabel { get; init; }
}

internal class WindowsConnectionPreparation
{
    public bool IsWaking { get; private set; }

    public async Task RunAsync(RdpProfile profile, Action<LaunchProgressUpdate>? progress,
        Func<bool> skip, Action resetSkip, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (profile.EnableIcmpKnock && profile.KnockBeforeWolWindows) await RunStageAsync(wake: false);
        if (profile.EnableWol) await RunStageAsync(wake: true);
        if (profile.EnableIcmpKnock && !profile.KnockBeforeWolWindows) await RunStageAsync(wake: false);
        ct.ThrowIfCancellationRequested();

        async Task RunStageAsync(bool wake)
        {
            ct.ThrowIfCancellationRequested();
            IsWaking = wake;
            resetSkip();
            string stage = wake ? "Wake-on-LAN" : "Port knocking";
            string details = wake ? $"Sending wake packets on UDP port {profile.WolPort}..."
                : string.Equals(profile.KnockProtocol, "TCP", StringComparison.OrdinalIgnoreCase)
                    ? $"Attempting TCP knock on port {profile.KnockTcpPort}..." : "Attempting ICMP knock...";
            progress?.Invoke(new LaunchProgressUpdate { Step = stage, Details = details });
            ct.ThrowIfCancellationRequested();
            if (wake)
            {
                details = await WakeAsync(profile, ct);
            }
            else
            {
                if (string.Equals(profile.KnockProtocol, "TCP", StringComparison.OrdinalIgnoreCase)
                    && profile.KnockTcpPort is < 1 or > 65535)
                    throw new ArgumentException("Check the TCP knock port.");
                await IcmpKnock.SendKnockAsync(profile, SendPingAsync, ct, SendTcpAsync);
                details = "Knock attempted. Router acceptance is unconfirmed.";
            }
            ct.ThrowIfCancellationRequested();
            int total = wake ? profile.WolWaitSeconds : profile.KnockDelaySeconds;
            try
            {
                for (int left = total; left > 0 && !skip(); left--)
                {
                    progress?.Invoke(new LaunchProgressUpdate
                    {
                        Step = stage,
                        Details = $"{details} Waiting {left}s.",
                        SecondsRemaining = left,
                        ProgressPercent = 100.0 * (total - left) / total,
                        IsIndeterminate = false,
                        CanSkip = true,
                        SkipStageLabel = wake ? "Skip wake-up" : "Skip knock"
                    });
                    await WaitOneSecondAsync(ct);
                    ct.ThrowIfCancellationRequested();
                }
            }
            finally
            {
                progress?.Invoke(new LaunchProgressUpdate { Step = stage, Details = details });
            }
        }
    }

    internal virtual Task WaitOneSecondAsync(CancellationToken ct) => Task.Delay(1000, ct);

    internal virtual Task<IPAddress[]> LookupAsync(string host, CancellationToken ct)
        => Dns.GetHostAddressesAsync(host, ct);

    private async Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct)
    {
        if (IPAddress.TryParse(host, out var literal)) return [literal];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var result = await LookupAsync(host, timeout.Token).ConfigureAwait(false);
            if (result.Length == 0) throw new IOException("No address was found for the connection host.");
            return result.Distinct().ToArray();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException("The connection host lookup timed out.");
        }
    }

    internal virtual IEnumerable<(IPAddress Local, IPAddress Broadcast)> Interfaces()
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            foreach (var entry in nic.GetIPProperties().UnicastAddresses)
            {
                if (entry.Address.AddressFamily != AddressFamily.InterNetwork || entry.IPv4Mask == null) continue;
                byte[] address = entry.Address.GetAddressBytes();
                byte[] mask = entry.IPv4Mask.GetAddressBytes();
                for (int i = 0; i < address.Length; i++) address[i] |= (byte)~mask[i];
                yield return (entry.Address, new IPAddress(address));
            }
        }
    }

    internal virtual async Task SendUdpAsync(IPAddress? local, IPEndPoint destination, byte[] packet, CancellationToken ct)
    {
        using var client = local == null ? new UdpClient(destination.AddressFamily) : new UdpClient(new IPEndPoint(local, 0));
        if (destination.AddressFamily == AddressFamily.InterNetwork) client.EnableBroadcast = true;
        if (await client.SendAsync(packet, destination, ct).ConfigureAwait(false) != packet.Length)
            throw new IOException("Incomplete wake packet.");
    }

    internal async Task<string> WakeAsync(RdpProfile profile, CancellationToken ct)
    {
        if (!MacAddressHelper.TryNormalizeMac(profile.WolMacAddress, out var mac, out var error))
            throw new ArgumentException(error);
        if (profile.WolPort is < 1 or > 65535) throw new ArgumentException("Check the UDP wake port.");
        var endpoint = ConnectionEndpoint.FromProfile(profile);
        byte[] address = Convert.FromHexString(mac.Replace(":", ""));
        byte[] packet = new byte[102];
        packet.AsSpan(0, 6).Fill(0xff);
        for (int i = 6; i < packet.Length; i += 6) address.CopyTo(packet, i);

        IPAddress? custom = null;
        if (!string.IsNullOrWhiteSpace(profile.WolBroadcastIp) && profile.WolBroadcastIp.Trim() != "255.255.255.255"
            && (!IPAddress.TryParse(profile.WolBroadcastIp.Trim(), out custom) || custom.AddressFamily != AddressFamily.InterNetwork))
            throw new ArgumentException("Check the IPv4 wake address.");

        IPAddress[] hosts;
        Exception? lookupFailure = null;
        try { hosts = await ResolveAsync(endpoint.Host, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is SocketException or IOException)
        {
            lookupFailure = ex;
            hosts = [];
        }
        var targets = new HashSet<(IPAddress? Local, IPAddress Destination)>();
        foreach (var host in hosts) targets.Add((null, host));
        if (custom != null) targets.Add((null, custom));
        targets.Add((null, IPAddress.Broadcast));
        try
        {
            foreach (var (local, broadcast) in Interfaces())
            {
                targets.Add((local, broadcast));
                targets.Add((local, IPAddress.Broadcast));
                targets.Add((null, broadcast));
            }
        }
        catch (NetworkInformationException) { }

        var ports = new HashSet<int> { profile.WolPort, 7 };
        if (endpoint.Port != ConnectionEndpoint.DefaultRdpPort) ports.Add(endpoint.Port);
        var accepted = new HashSet<IPEndPoint>();
        Exception? failure = null;
        foreach (var (local, destination) in targets)
        {
            foreach (int port in ports)
            {
                ct.ThrowIfCancellationRequested();
                var target = new IPEndPoint(destination, port);
                try
                {
                    await SendUdpAsync(local, target, packet, ct).ConfigureAwait(false);
                    accepted.Add(target);
                }
                catch (Exception ex) when (ex is SocketException or IOException or NotSupportedException)
                {
                    if (port == profile.WolPort) failure ??= ex;
                }
            }
        }
        ct.ThrowIfCancellationRequested();
        var primary = accepted.Where(t => t.Port == profile.WolPort &&
            (custom != null ? t.Address.Equals(custom) : hosts.Contains(t.Address))).ToArray();
        if (lookupFailure != null && custom == null)
            throw new IOException("The host lookup failed. Local broadcasts cannot confirm a remote wake attempt.", lookupFailure);
        if (primary.Length == 0)
            throw new IOException($"Windows could not send to the wake destination on UDP port {profile.WolPort}. Check the address and network route.", failure);
        bool hostSent = accepted.Any(t => t.Port == profile.WolPort && hosts.Contains(t.Address));
        string warning = hostSent ? "" : " The separate host send failed.";
        return $"Windows accepted UDP to {string.Join(", ", primary.Select(t => t.ToString()))}.{warning} Wake-up is unconfirmed.";
    }

    internal virtual async Task<IPStatus> PingAsync(string host, byte[] payload, CancellationToken ct)
    {
        using var ping = new Ping();
        var reply = await ping.SendPingAsync(host, TimeSpan.FromMilliseconds(750), payload, cancellationToken: ct).ConfigureAwait(false);
        return reply.Status;
    }

    private async Task SendPingAsync(string host, byte[] payload, CancellationToken ct)
    {
        var status = await PingAsync(host, payload, ct).ConfigureAwait(false);
        if (status is not (IPStatus.Success or IPStatus.TimedOut))
            throw new IOException($"ICMP failed ({status}). Check the network route.");
    }

    internal virtual async Task ConnectAsync(IPEndPoint endpoint, string host, CancellationToken ct)
    {
        using var socket = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        await socket.ConnectAsync(endpoint, ct).ConfigureAwait(false);
        var authority = new ConnectionEndpoint(host, endpoint.Port).Address;
        var request = Encoding.ASCII.GetBytes($"GET / HTTP/1.1\r\nHost: {authority}\r\nUser-Agent: curl/8.0\r\nAccept: */*\r\nConnection: close\r\n\r\n");
        for (int offset = 0; offset < request.Length;)
        {
            int count = await socket.SendAsync(request.AsMemory(offset), SocketFlags.None, ct).ConfigureAwait(false);
            if (count == 0) throw new IOException("TCP connection closed during the knock.");
            offset += count;
        }
    }

    private async Task SendTcpAsync(string host, int port, CancellationToken ct)
    {
        var addresses = await ResolveAsync(host, ct).ConfigureAwait(false);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(2500));
        async Task<Exception?> Attempt(IPAddress ip)
        {
            try { await ConnectAsync(new IPEndPoint(ip, port), host, timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeout.IsCancellationRequested) { }
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.ConnectionRefused or SocketError.ConnectionReset or SocketError.TimedOut) { }
            catch (Exception ex) when (ex is SocketException or IOException or NotSupportedException) { return ex; }
            return null;
        }
        var errors = await Task.WhenAll(addresses.Select(Attempt)).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (errors.All(e => e != null))
            throw new IOException($"Windows could not send a TCP knock on port {port}. {errors[0]!.Message}", errors[0]);
    }
}
