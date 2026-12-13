using System.Text;
using Xunit;

namespace RDPVault.Tests;

public sealed class VaultCryptoTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rdpvault-tests-" + Guid.NewGuid().ToString("N"));

    public VaultCryptoTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static VaultPayload SamplePayload() => new()
    {
        Profiles = { new RdpProfile { Name = "Office", Host = "office.example", Port = 3390, Username = "me" } },
        Settings = new VaultSettings { LockMinutes = 15, SkippedUpdateVersion = "2.2.0", LastSeenVersion = "2.1.0" }
    };

    [Fact]
    public void CreateOpenSaveRoundTripKeepsProfilesAndSettings()
    {
        string path = Path.Combine(_dir, AppPaths.VaultFileName);
        var file = VaultCrypto.CreateVault("correct horse battery", SamplePayload(), path, out _);
        Assert.True(File.Exists(path));
        Assert.Equal(2, file.V);

        var reread = VaultValidation.Read(File.ReadAllBytes(path));
        var (master, payload) = VaultCrypto.Open(reread, "correct horse battery");
        Assert.Equal("office.example", payload.Profiles.Single().Host);
        Assert.Equal(15, payload.Settings.LockMinutes);
        Assert.Equal("2.2.0", payload.Settings.SkippedUpdateVersion);

        payload.Profiles.Add(new RdpProfile { Name = "Lab", Host = "lab.example" });
        VaultCrypto.Save(reread, master, payload, path);
        Assert.True(File.Exists(path + AppPaths.BackupSuffix), "a rolling .bak must exist after a save");

        var (_, again) = VaultCrypto.Open(VaultValidation.Read(File.ReadAllBytes(path)), "correct horse battery");
        Assert.Equal(2, again.Profiles.Count);
    }

    [Fact]
    public void WrongPasswordIsRejected()
    {
        string path = Path.Combine(_dir, AppPaths.VaultFileName);
        var file = VaultCrypto.CreateVault("right password", SamplePayload(), path, out _);
        Assert.ThrowsAny<Exception>(() => VaultCrypto.Open(file, "wrong password"));
    }

    [Fact]
    public void RecoveryCodeOpensTheVault()
    {
        string path = Path.Combine(_dir, AppPaths.VaultFileName);
        var file = VaultCrypto.CreateVault("right password", SamplePayload(), path, out string code);
        var opened = VaultCrypto.OpenWithRecoveryCode(file, code);
        Assert.NotNull(opened);
        Assert.Equal("Office", opened!.Value.Payload.Profiles.Single().Name);
    }

    [Fact]
    public void PasswordChangeKeepsTheRecoveryCodeWorking()
    {
        string path = Path.Combine(_dir, AppPaths.VaultFileName);
        var file = VaultCrypto.CreateVault("old password 1", SamplePayload(), path, out string code);
        var (master, payload) = VaultCrypto.Open(file, "old password 1");
        VaultCrypto.Save(file, master, payload, path, newPassword: "new password 2", newSeals: new List<SealEntry>());

        var reread = VaultValidation.Read(File.ReadAllBytes(path));
        Assert.ThrowsAny<Exception>(() => VaultCrypto.Open(reread, "old password 1"));
        Assert.Equal("Office", VaultCrypto.Open(reread, "new password 2").Payload.Profiles.Single().Name);
        Assert.NotNull(VaultCrypto.OpenWithRecoveryCode(reread, code));
    }

    [Fact]
    public void VaultWrittenByOlderBuildWithoutNewSettingsStillOpens()
    {
        string path = Path.Combine(_dir, AppPaths.VaultFileName);
        VaultCrypto.CreateVault("pw-123456", new VaultPayload(), path, out _);
        var file = VaultValidation.Read(File.ReadAllBytes(path));
        var (_, payload) = VaultCrypto.Open(file, "pw-123456");
        Assert.True(payload.Settings.CheckForUpdatesAutomatically);
        Assert.Equal("", payload.Settings.LastSeenVersion);
    }

    [Fact]
    public void UnknownFutureFieldsAreIgnoredButUnknownFormatVersionIsRefused()
    {
        string path = Path.Combine(_dir, AppPaths.VaultFileName);
        VaultCrypto.CreateVault("pw-123456", new VaultPayload(), path, out _);
        string json = File.ReadAllText(path);

        string trimmed = json.TrimEnd();
        Assert.EndsWith("}", trimmed);
        string withExtra = trimmed[..^1] + ",\"SomeFutureField\":{\"x\":1}}";
        Assert.Equal(2, VaultValidation.Read(Encoding.UTF8.GetBytes(withExtra)).V);

        string future = json.Replace("\"V\":2", "\"V\":3");
        Assert.NotEqual(json, future);
        Assert.Throws<InvalidDataException>(() => VaultValidation.Read(Encoding.UTF8.GetBytes(future)));
    }
}
