using System.Text.Json;
using Xunit;

namespace RDPVault.Tests;

public sealed class FailureCounterAndSettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rdpvault-counter-" + Guid.NewGuid().ToString("N"));

    public FailureCounterAndSettingsTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        foreach (string f in Directory.Exists(_dir) ? Directory.GetFiles(_dir) : Array.Empty<string>())
        {
            try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
        }
        try { Directory.Delete(_dir, true); } catch { }
    }

    private (VaultFile File, string Path) NewVault()
    {
        string path = Path.Combine(_dir, AppPaths.VaultFileName);
        var file = VaultCrypto.CreateVault("correct horse battery", new VaultPayload(), path, out _);
        return (file, path);
    }

    [Fact]
    public void WritableVaultRecordsFailureAndAllowsAttempts()
    {
        var (file, path) = NewVault();
        Assert.Null(SecurityEnforcer.AttemptBlockedReason(file, path));

        var outcome = SecurityEnforcer.RecordFailure(file, path);

        Assert.True(outcome.CounterSaved);
        Assert.Equal(1, VaultValidation.Read(File.ReadAllBytes(path)).Fails.Count);
        Assert.Null(SecurityEnforcer.AttemptBlockedReason(file, path));
        Assert.False(File.Exists(path + AppPaths.TempSuffix));
    }

    [Fact]
    public void ReadOnlyVaultBlocksAttemptsBeforeAndAfterAFailure()
    {
        var (file, path) = NewVault();
        File.SetAttributes(path, FileAttributes.ReadOnly);

        Assert.False(SecurityEnforcer.CanWriteCounter(path));
        Assert.Equal(SecurityEnforcer.CounterNotWritableMessage, SecurityEnforcer.AttemptBlockedReason(file, path));

        var outcome = SecurityEnforcer.RecordFailure(file, path);
        Assert.False(outcome.CounterSaved);

        File.SetAttributes(path, FileAttributes.Normal);
        Assert.Equal(SecurityEnforcer.CounterNotWritableMessage, SecurityEnforcer.AttemptBlockedReason(file, path));

        SecurityEnforcer.ClearFailures(file, path);
        Assert.Null(SecurityEnforcer.AttemptBlockedReason(file, path));
    }

    [Fact]
    public void ThrottleAndSelfDestructOffNeverBlock()
    {
        var (file, path) = NewVault();
        file.Policy.ThrottleEnabled = false;
        file.Policy.SelfDestructEnabled = false;
        File.SetAttributes(path, FileAttributes.ReadOnly);
        Assert.Null(SecurityEnforcer.AttemptBlockedReason(file, path));
    }

    [Fact]
    public void LockedVaultFileCountsAsNotWritable()
    {
        var (_, path) = NewVault();
        using var holder = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.False(SecurityEnforcer.CanWriteCounter(path));
    }

    [Fact]
    public void NewSettingsDefaultToNoWarningsAndMinimize()
    {
        var settings = new VaultSettings();
        Assert.True(settings.SuppressCertWarnings);
        Assert.True(settings.SuppressRdpFileWarning);
        Assert.False(settings.CertWarningDefaultApplied);
        Assert.Equal(AfterConnectAction.Minimize, settings.AfterConnect);
    }

    [Fact]
    public void OlderVaultSettingsKeepTheirValuesAndAreMarkedForTheOneTimeDefault()
    {
        const string oldJson = "{\"Profiles\":[],\"Settings\":{\"LockMinutes\":15,\"SuppressCertWarnings\":false}}";
        var payload = JsonSerializer.Deserialize(oldJson, VaultJsonContext.Default.VaultPayload)!;
        Assert.False(payload.Settings.SuppressCertWarnings);
        Assert.False(payload.Settings.CertWarningDefaultApplied);
        Assert.Equal(AfterConnectAction.Minimize, payload.Settings.AfterConnect);

        payload.Settings.AfterConnect = AfterConnectAction.CloseAndLock;
        payload.Settings.CertWarningDefaultApplied = true;
        var round = JsonSerializer.Deserialize(
            JsonSerializer.SerializeToUtf8Bytes(payload, VaultJsonContext.Default.VaultPayload),
            VaultJsonContext.Default.VaultPayload)!;
        Assert.Equal(AfterConnectAction.CloseAndLock, round.Settings.AfterConnect);
        Assert.True(round.Settings.CertWarningDefaultApplied);
    }
}
