using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace RDPVault.Tests;

public sealed class QaAuditTests : IDisposable
{
    private const string Password = "correct horse battery";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rdpvault-qa-" + Guid.NewGuid().ToString("N"));
    private string VaultPath => Path.Combine(_dir, AppPaths.VaultFileName);

    public QaAuditTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private VaultFile NewVault(int profiles = 1)
    {
        var payload = new VaultPayload();
        for (int i = 0; i < profiles; i++)
            payload.Profiles.Add(new RdpProfile { Name = "pc" + i, Host = "pc" + i, Password = "secret" + i });
        return VaultCrypto.CreateVault(Password, payload, VaultPath, out _);
    }

    private static VaultFile ReadDisk(string path) => VaultValidation.Read(File.ReadAllBytes(path));

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("macos")]
    public void BackupStaysUsableWhenCopyingItFails()
    {
        var file = NewVault();
        var (master, payload) = VaultCrypto.Open(file, Password);
        VaultCrypto.Save(file, master, payload, VaultPath);
        Assert.Single(VaultCrypto.Open(ReadDisk(VaultPath + AppPaths.BackupSuffix), Password).Payload.Profiles);

        payload.Profiles.Add(new RdpProfile { Name = "added", Host = "added" });
        using (var holder = new FileStream(VaultPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            holder.Lock(0, holder.Length);
            try { VaultCrypto.Save(file, master, payload, VaultPath); } catch (Exception) { }
            try { holder.Unlock(0, holder.Length); } catch (IOException) { }
        }

        var backup = ReadDisk(VaultPath + AppPaths.BackupSuffix);
        Assert.NotEmpty(VaultCrypto.Open(backup, Password).Payload.Profiles);
    }

    public static IEnumerable<object[]> DamagedPasswordHeaders()
    {
        yield return new object[] { "truncated" };
        yield return new object[] { "missing" };
    }

    [Theory]
    [MemberData(nameof(DamagedPasswordHeaders))]
    public void DamagedPasswordHeaderIsNotCountedAsWrongPassword(string damage)
    {
        NewVault();
        var node = JsonNode.Parse(File.ReadAllText(VaultPath))!.AsObject();
        if (damage == "missing") node.Remove("Wrap");
        else node["Wrap"]!["Ct"] = Convert.ToBase64String(new byte[8]);
        var damaged = JsonSerializer.Deserialize(node.ToJsonString(), VaultJsonContext.Default.VaultFile)!;

        var ex = Record.Exception(() => VaultCrypto.Open(damaged, Password));

        Assert.NotNull(ex);
        Assert.IsNotType<WrongPasswordException>(ex);
        Assert.IsAssignableFrom<InvalidDataException>(ex);
    }

    [Fact]
    public void PortraitCustomSizeStaysPortrait()
    {
        var p = new RdpProfile { ResolutionPreset = "Custom", Width = 1080, Height = 1920 };

        var (w, h, _) = p.ResolveResolution(new VaultSettings());

        Assert.Equal((1080, 1920), (w, h));
    }

    private static string Source(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "global.json"))) dir = dir.Parent;
        return File.ReadAllText(Path.Combine(dir!.FullName, relative));
    }

    [Fact]
    public void RestoredVaultCannotBeOverwrittenBeforeTheLock()
    {
        string settings = Source("RDPVault/SettingsWindow.axaml.cs");
        int replace = settings.IndexOf("SessionManager.Current.ReplaceVault(", StringComparison.Ordinal);
        int write = settings.IndexOf("VaultCrypto.WriteBytesAtomic(data, path, keepBackup: true)", StringComparison.Ordinal);
        Assert.True(replace > 0 && write > replace);

        string mgr = Source("RDPVault/SessionManager.cs");
        Assert.Contains("_vaultReplaced = true;", mgr);
        foreach (string method in new[] { "public void Save(", "public string RegenerateRecoveryCode(",
                                          "private void ChangePasswordCore(", "private HelloEnrollResult SealHelloLocked(",
                                          "public void DisableHelloSeal(" })
        {
            int start = mgr.IndexOf(method, StringComparison.Ordinal);
            int guard = mgr.IndexOf("ThrowIfVaultReplaced();", start, StringComparison.Ordinal);
            int save = mgr.IndexOf("VaultCrypto.Save(", start, StringComparison.Ordinal);
            Assert.True(start > 0 && guard > start && guard < save, method);
        }
        int lockCore = mgr.IndexOf("private void LockCore(", StringComparison.Ordinal);
        Assert.True(mgr.IndexOf("_vaultReplaced = false;", lockCore, StringComparison.Ordinal) > lockCore);
    }

    [Theory]
    [InlineData("bob\r\nredirectdrives:i:1\r\ndrivestoredirect:s:*", "bobredirectdrives:i:1drivestoredirect:s:*")]
    [InlineData("DOMAIN\\alice", "DOMAIN\\alice")]
    [InlineData("tab\there", "tabhere")]
    [InlineData(null, "")]
    public void RdpFileValuesStayOnOneLine(string? input, string expected)
    {
        Assert.Equal(expected, RdpFileText.SingleLine(input));
        Assert.Equal(input != null && input != expected, RdpFileText.HasControlCharacters(input));
    }

    [Fact]
    public void RdpFileBuilderAndEditorUseTheOneLineGuard()
    {
        string launcher = Source("RDPVault/RdpLauncher.cs");
        Assert.Contains("\"username:s:\" + RdpFileText.SingleLine(p.Username)", launcher);
        Assert.DoesNotContain("\"gatewayhostname:s:\" + p.GatewayHost", launcher);
        Assert.Contains("RdpFileText.HasControlCharacters(TxtUsername.Text)", Source("RDPVault/ProfileEditorWindow.axaml.cs"));
    }

    [Fact]
    public void TinyFileIsNotCalledTooBig()
    {
        var ex = Assert.ThrowsAny<InvalidDataException>(() => VaultValidation.Read(new byte[10]));

        Assert.DoesNotContain("smaller than 16 MB", ex.Message);
    }

    [Fact]
    public void NonVaultFileGivesAPlainMessage()
    {
        byte[] data = Encoding.UTF8.GetBytes("Hello, this is a text file and not an RDP Vault backup at all. " + new string('x', 64));

        var ex = Record.Exception(() => VaultValidation.Read(data));

        Assert.IsAssignableFrom<InvalidDataException>(ex);
    }

    [Fact]
    public void FailedWriteKeepsDiskAndMemoryOnTheOldPassword()
    {
        var file = NewVault();
        var (master, payload) = VaultCrypto.Open(file, Password);
        string saltBefore = file.Kdf.Salt;
        byte[] diskBefore = File.ReadAllBytes(VaultPath);
        Directory.CreateDirectory(VaultPath + AppPaths.TempSuffix);

        Assert.ThrowsAny<Exception>(() => VaultCrypto.Save(file, master, payload, VaultPath, newPassword: "a brand new password"));

        Assert.Equal(saltBefore, file.Kdf.Salt);
        Assert.Equal(diskBefore, File.ReadAllBytes(VaultPath));
        Assert.Single(VaultCrypto.Open(file, Password).Payload.Profiles);
        Assert.Single(VaultCrypto.Open(ReadDisk(VaultPath), Password).Payload.Profiles);
    }

    [Fact]
    public void LeftoverTempFileFromACrashDoesNotBlockOpenOrSave()
    {
        NewVault();
        File.WriteAllBytes(VaultPath + AppPaths.TempSuffix, RandomNumberGenerator.GetBytes(37));

        var file = ReadDisk(VaultPath);
        var (master, payload) = VaultCrypto.Open(file, Password);
        payload.Profiles.Add(new RdpProfile { Name = "second", Host = "second" });
        VaultCrypto.Save(file, master, payload, VaultPath);

        Assert.False(File.Exists(VaultPath + AppPaths.TempSuffix));
        Assert.Equal(2, VaultCrypto.Open(ReadDisk(VaultPath), Password).Payload.Profiles.Count);
    }

    [Fact]
    public void EverySaveKeepsThePreviousVersionAsBackup()
    {
        var file = NewVault();
        var (master, payload) = VaultCrypto.Open(file, Password);
        payload.Profiles.Add(new RdpProfile { Name = "second", Host = "second" });
        VaultCrypto.Save(file, master, payload, VaultPath);
        payload.Profiles.Add(new RdpProfile { Name = "third", Host = "third" });
        VaultCrypto.Save(file, master, payload, VaultPath);

        Assert.Equal(2, VaultCrypto.Open(ReadDisk(VaultPath + AppPaths.BackupSuffix), Password).Payload.Profiles.Count);
        Assert.Equal(3, VaultCrypto.Open(ReadDisk(VaultPath), Password).Payload.Profiles.Count);
    }

    [Fact]
    public void LockDuringSaveWritesNothing()
    {
        var file = NewVault();
        var (master, payload) = VaultCrypto.Open(file, Password);
        byte[] diskBefore = File.ReadAllBytes(VaultPath);
        CryptographicOperations.ZeroMemory(master);

        Assert.Throws<InvalidOperationException>(() => VaultCrypto.Save(file, master, payload, VaultPath));

        Assert.Equal(diskBefore, File.ReadAllBytes(VaultPath));
    }

    [Fact]
    public void PasswordChangeWipesSealsAndKeepsRecoveryWorking()
    {
        string code;
        var payloadIn = new VaultPayload();
        payloadIn.Profiles.Add(new RdpProfile { Name = "pc", Host = "pc" });
        var file = VaultCrypto.CreateVault(Password, payloadIn, VaultPath, out code);
        file.Seals.Add(new SealEntry { MachineId = "ABCDEF0123456789", KeyId = "k", TpmBlob = "a:b" });
        var (master, payload) = VaultCrypto.Open(file, Password);

        VaultCrypto.Save(file, master, payload, VaultPath, newPassword: "a brand new password");

        var disk = ReadDisk(VaultPath);
        Assert.Empty(disk.Seals);
        Assert.Throws<WrongPasswordException>(() => VaultCrypto.Open(disk, Password));
        Assert.Single(VaultCrypto.Open(disk, "a brand new password").Payload.Profiles);
        Assert.NotNull(VaultCrypto.OpenWithRecoveryCode(disk, code));
    }

    [Fact]
    public void SelfDestructShredsVaultBackupAndTemp()
    {
        var file = NewVault();
        var (master, payload) = VaultCrypto.Open(file, Password);
        VaultCrypto.Save(file, master, payload, VaultPath);
        File.WriteAllText(VaultPath + AppPaths.TempSuffix, "leftover");

        SecurityEnforcer.ShredVault(VaultPath);

        Assert.False(File.Exists(VaultPath));
        Assert.False(File.Exists(VaultPath + AppPaths.BackupSuffix));
        Assert.False(File.Exists(VaultPath + AppPaths.TempSuffix));
    }

    [Theory]
    [InlineData("pc1", 3389, "pc1", 3389)]
    [InlineData("pc1:3390", 3389, "pc1", 3390)]
    [InlineData(" pc1 ", 4000, "pc1", 4000)]
    [InlineData("[fe80::1]:4000", 3389, "fe80::1", 4000)]
    [InlineData("fe80::1", 3389, "fe80::1", 3389)]
    [InlineData("10.0.0.5", 0, "10.0.0.5", 3389)]
    public void EndpointParsingAcceptsValidAddresses(string input, int port, string host, int finalPort)
    {
        Assert.True(ConnectionEndpoint.TryParse(input, out var ep, out string error, port), error);
        Assert.Equal((host, finalPort), (ep.Host, ep.Port));
    }

    [Theory]
    [InlineData("pc1:3390", 4000)]
    [InlineData("http://pc1", 3389)]
    [InlineData("pc 1", 3389)]
    [InlineData("pc1:99999", 3389)]
    [InlineData("[fe80::1", 3389)]
    [InlineData("", 3389)]
    public void EndpointParsingRejectsInvalidAddresses(string input, int port)
    {
        Assert.False(ConnectionEndpoint.TryParse(input, out _, out string error, port));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void DamagedPayloadWithCorrectPasswordIsNotAWrongPassword()
    {
        var file = NewVault();
        byte[] ct = Convert.FromBase64String(file.Data.Ct);
        ct[0] ^= 0xFF;
        file.Data.Ct = Convert.ToBase64String(ct);

        var ex = Record.Exception(() => VaultCrypto.Open(file, Password));

        Assert.IsType<InvalidDataException>(ex);
    }
}
