using System.Text.Json;
using Xunit;

namespace RDPVault.Tests;

public sealed class VaultBoundaryTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("vault-boundary-");
    private string Target => Path.Combine(_dir.FullName, AppPaths.VaultFileName);
    private readonly string _password = Guid.NewGuid().ToString("N");

    public void Dispose() => _dir.Delete(true);

    private VaultFile Create() => VaultCrypto.CreateVault(_password, new VaultPayload(), Target, out _);

    [Fact]
    public void StaleSessionCannotOverwriteReplacement()
    {
        var original = Create();
        var (key, payload) = VaultCrypto.Open(original, _password);
        payload.Profiles.Add(new RdpProfile { Host = "test.invalid" });
        var replacement = Path.Combine(_dir.FullName, "replacement.rdpv");
        VaultCrypto.CreateVault(_password, new VaultPayload(), replacement, out _);
        File.Move(replacement, Target, true);
        var expected = File.ReadAllBytes(Target);
        var error = Record.Exception(() => VaultCrypto.Save(original, key, payload, Target));
        Assert.Equal(expected, File.ReadAllBytes(Target));
        Assert.False(File.Exists(Target + AppPaths.TempSuffix));
        Assert.NotNull(error);
    }

    [Fact]
    public void DesktopPasswordOpenRejectsFutureFormat()
    {
        Create();
        string json = File.ReadAllText(Target).Replace("\"V\":2", "\"V\":3");
        File.WriteAllText(Target, json);
        var file = JsonSerializer.Deserialize(File.ReadAllText(Target), VaultJsonContext.Default.VaultFile)!;
        Assert.Equal(3, file.V);
        Assert.Throws<InvalidDataException>(() => VaultCrypto.Open(file, _password));
    }

    [Fact]
    public void OversizedEditPreservesReadableVault()
    {
        var file = Create();
        var (key, payload) = VaultCrypto.Open(file, _password);
        var before = File.ReadAllBytes(Target);
        payload.Profiles.Add(new RdpProfile { Host = "test.invalid", Notes = new string('x', 13 * 1024 * 1024) });
        var error = Record.Exception(() => VaultCrypto.Save(file, key, payload, Target));
        var disk = File.ReadAllBytes(Target);
        VaultValidation.Read(disk);
        Assert.Equal(before, disk);
        Assert.NotNull(error);
    }

    [Fact]
    public void WrongAssetTypeReturnsCheckFailure()
    {
        var result = UpdateChecker.Evaluate("""{"tag_name":"v3.0.0","assets":[{"size":"unknown"}]}""",
            new AppVersion(2, 0, 0), UpdateChecker.WindowsAssetName);
        Assert.Equal(UpdateCheckOutcome.Failed, result.Outcome);
    }

    [Fact]
    public void MissingReleaseMetadataCannotConfirmCurrentVersion()
    {
        var result = UpdateChecker.Evaluate("{}", new AppVersion(2, 0, 0), UpdateChecker.WindowsAssetName);
        Assert.Equal(UpdateCheckOutcome.Failed, result.Outcome);
    }

    [Fact]
    public void BlockedRecoveryRotationKeepsPreviousCodeAndAllowsRetry()
    {
        var file = VaultCrypto.CreateVault(_password, new VaultPayload(), Target, out string previous);
        var (key, payload) = VaultCrypto.Open(file, _password);
        string? issued = null;
        void Rotate() => VaultCrypto.Save(file, key, payload, Target, regenerateRecovery: true,
            recoveryCodeOut: code => issued = code, retainRecoveryUntilAcknowledged: true);
        using (File.Open(Target + AppPaths.TempSuffix, FileMode.Create, FileAccess.Write, FileShare.None))
            Assert.ThrowsAny<IOException>(Rotate);
        Assert.Null(issued);
        Assert.NotNull(VaultCrypto.OpenWithRecoveryCode(VaultValidation.Read(File.ReadAllBytes(Target)), previous));
        Rotate();
        Assert.NotNull(issued);
        var saved = VaultValidation.Read(File.ReadAllBytes(Target));
        Assert.Null(VaultCrypto.OpenWithRecoveryCode(saved, previous));
        var reopened = VaultCrypto.OpenWithRecoveryCode(saved, issued);
        Assert.NotNull(reopened);
        Assert.Equal(RecoveryCode.Normalize(issued), reopened.Value.Payload.PendingRecoveryCode);
    }

    [Fact]
    public void DuplicateConnectionIdsBlockAndroidRestore()
    {
        var first = new RdpProfile { Host = "first.invalid" };
        var payload = new VaultPayload();
        payload.Profiles.Add(first);
        payload.Profiles.Add(new RdpProfile { Host = "second.invalid", Id = first.Id });
        Assert.Throws<InvalidDataException>(() => VaultValidation.ValidatePayload(payload));
    }

    [Fact]
    public void BlockedBackupReplacementPreservesDestinationAndRetries()
    {
        Create();
        var bytes = File.ReadAllBytes(Target);
        string backup = Path.Combine(_dir.FullName, "export.rdpv");
        File.WriteAllText(backup, "original");
        if (OperatingSystem.IsWindows())
        {
            using var held = File.OpenRead(backup);
            Assert.ThrowsAny<IOException>(() => VaultCrypto.ExportBackup(bytes, backup, Target));
            Assert.Equal("original", File.ReadAllText(backup));
            Assert.Equal(2, _dir.GetFiles().Length);
        }
        VaultCrypto.ExportBackup(bytes, backup, Target);
        Assert.Equal(bytes, File.ReadAllBytes(backup));
        Assert.Throws<IOException>(() => VaultCrypto.ExportBackup(bytes, Target, Target));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{")]
    [InlineData("""{"tag_name":3}""")]
    [InlineData("""{"tag_name":"v3.0.0","assets":[null]}""")]
    [InlineData("""{"tag_name":"v3.0.0","assets":{}}""")]
    public void InvalidReleaseIsRetryable(string json)
    {
        Assert.Equal(UpdateCheckOutcome.Failed, UpdateChecker.Evaluate(json, new AppVersion(2, 0, 0), UpdateChecker.WindowsAssetName).Outcome);
    }

    [Theory]
    [InlineData("192.0.2.77:43001", 3389, "192.0.2.77")]
    [InlineData("edge.invalid", 43001, "edge.invalid")]
    [InlineData("[2001:db8::77]:43001", 3389, "2001:db8::77")]
    public async Task ConnectionFieldsRemainIndependentAfterReopen(string input, int port, string host)
    {
        Assert.True(MacAddressHelper.TryNormalizeMac("0211.2233.4455", out var mac, out _));
        var profile = new RdpProfile
        {
            Host = input, Port = port, EnableWol = true, WolMacAddress = mac,
            WolBroadcastIp = "192.0.2.255", WolPort = 40009, EnableIcmpKnock = true,
            KnockBeforeWolWindows = true, KnockTcpPort = 40123, IcmpKnockSignature = Convert.ToHexString(new byte[32])
        };
        var payload = new VaultPayload();
        payload.Profiles.Add(profile);
        VaultCrypto.CreateVault(_password, payload, Target, out _);
        var opened = VaultCrypto.Open(VaultValidation.Read(File.ReadAllBytes(Target)), _password);
        var p = Assert.Single(opened.Payload.Profiles).Clone();
        Assert.True(p.KnockBeforeWolWindows);
        var endpoint = ConnectionEndpoint.FromProfile(p);
        Assert.Equal((host, 43001), (endpoint.Host, endpoint.Port));
        Assert.Equal(("02:11:22:33:44:55", "192.0.2.255", 40009, 40123),
            (p.WolMacAddress, p.WolBroadcastIp, p.WolPort, p.KnockTcpPort));
        string? observed = null;
        await IcmpKnock.SendKnockAsync(p, (destination, bytes, _) =>
        {
            observed = destination;
            Assert.Equal(32, bytes.Length);
            return Task.CompletedTask;
        }, CancellationToken.None);
        Assert.Equal(host, observed);
    }

    private static string Handler(string path, string signature)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "global.json"))) root = root.Parent;
        string source = File.ReadAllText(Path.Combine(root!.FullName, path));
        int start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0);
        return source[start..source.IndexOf("\n    }", start, StringComparison.Ordinal)];
    }

    private const string AndroidView = "RDPVault.Android/Views/MainView.axaml.cs";

    [Fact]
    public void DesktopBackupNeverTruncatesSelectedFileInPlace()
    {
        var save = Handler("RDPVault/SettingsWindow.axaml.cs", "async void BtnBackupVault_Click(");
        Assert.DoesNotContain("target.OpenWriteAsync()", save);
    }

    [Fact]
    public void AndroidRestoreTakesWriterBeforeReplacingVault()
    {
        var restore = Handler(AndroidView, "async Task ExecuteVaultRestoreAsync(");
        int writer = restore.IndexOf("await EnterVaultWriterAsync()", StringComparison.Ordinal);
        Assert.InRange(writer, 0, restore.IndexOf("VaultCrypto.WriteBytesAtomic", StringComparison.Ordinal));
    }

    [Fact]
    public void AndroidExportClosesStreamBeforeRecordingSuccess()
    {
        var export = Handler(AndroidView, "async Task ExportVaultFileAsync(");
        var beforeSuccess = export[..export.IndexOf("AppPrefs.MarkVaultExported()", StringComparison.Ordinal)];
        Assert.Matches(@"WriteAsync\(vaultBytes\);\s*\}", beforeSuccess);
    }

    [Fact]
    public void CancelledVerificationCannotReopenConfirmation()
    {
        var verify = Handler(AndroidView, "async Task SubmitVerifyBackupPasswordAsync(");
        var afterOpen = verify[verify.IndexOf("int count =", StringComparison.Ordinal)..verify.IndexOf("OverlayConfirmRestoreVault.IsVisible = true", StringComparison.Ordinal)];
        Assert.Contains("_stagedRestore", afterOpen);
    }
}
