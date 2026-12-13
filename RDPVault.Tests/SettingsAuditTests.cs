using System.Text.RegularExpressions;
using RDPVault;
using Xunit;

namespace RDPVault.Tests;

public sealed class SettingsAuditTests : IDisposable
{
    private static readonly string Root = FindRoot();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rdpvault-settings-tests-" + Guid.NewGuid().ToString("N"));

    public SettingsAuditTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "global.json"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    private static string Read(string relative) => File.ReadAllText(Path.Combine(Root, relative));

    [Fact]
    public void NewConnectionFollowsEverySettingsDisplayValue()
    {
        var settings = new VaultSettings
        {
            DefaultFullScreen = false,
            DefaultUseMultiMon = true,
            DefaultResolution = "1280x720",
            DefaultSmartSizing = true
        };
        var profile = new RdpProfile();

        Assert.False(profile.ResolveFullScreen(settings));
        Assert.True(profile.ResolveUseMultiMon(settings));
        Assert.True(profile.ResolveSmartSizing(settings));
        var (w, h, _) = profile.ResolveResolution(settings);
        Assert.Equal((1280, 720), (w, h));
    }

    [Fact]
    public void WindowsEditorOpensNewConnectionsOnSameAsSettings()
    {
        string code = Read("RDPVault/ProfileEditorWindow.axaml.cs");
        Assert.Contains("bool followsDefaults = _isNewProfile ||", code);
        Assert.DoesNotContain("is1080pFullScreen = _isNewProfile", code);
    }

    [Fact]
    public void SettingsXamlUsesThemeColorsOnly()
    {
        foreach (string file in new[] { "RDPVault/SettingsWindow.axaml" })
            Assert.DoesNotMatch("\"#[0-9A-Fa-f]{6,8}\"", Read(file));
        Assert.DoesNotContain("#E86060", Read("RDPVault.Android/Views/MainView.axaml"));
        foreach (string key in new[] { "SeparatorBrush", "DangerZoneBgBrush", "DangerZoneBorderBrush", "DangerHeadingBrush" })
        {
            Assert.Contains($"x:Key=\"{key}\"", Read("RDPVault/App.axaml"));
            Assert.Contains($"x:Key=\"{key}\"", Read("RDPVault.Android/App.axaml"));
            Assert.Contains($"Set(\"{key}\"", Read("RDPVault/UiPalette.cs"));
        }
    }

    [Fact]
    public void NoTextNamesTheRemovedUseSettingsDefaultsOption()
    {
        foreach (string file in Directory.EnumerateFiles(Root, "*.axaml", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") ||
                file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")) continue;
            Assert.DoesNotContain("Use Settings defaults", File.ReadAllText(file));
        }
    }

    [Fact]
    public void DisplayOptionsGrayOutWhenTheyHaveNoEffect()
    {
        string code = Read("RDPVault/SettingsWindow.axaml.cs");
        Assert.Contains("ChkDefaultSmartSizing.IsEnabled = !fullScreen;", code);
        Assert.Contains("ChkDefaultMultiMon.IsEnabled = fullScreen;", code);
    }

    [Fact]
    public void ChangesRightAwayNoteAppearsOnce()
    {
        string xaml = Read("RDPVault/SettingsWindow.axaml");
        Assert.Single(Regex.Matches(xaml, "changes? right away\\. Save and Cancel", RegexOptions.IgnoreCase));
        Assert.DoesNotContain("<TextBlock Classes=\"hint\" Text=\"Only contacts github.com", xaml);
    }

    [Fact]
    public void ShrinkToFitHasOneNameAndOneMeaningOnBothApps()
    {
        string android = Read("RDPVault.Android/Views/MainView.axaml");
        string androidCode = Read("RDPVault.Android/Views/MainView.axaml.cs");
        Assert.Contains("Content=\"Shrink to fit\"", android);
        Assert.Contains("<TextBlock Text=\"Shrink to fit\"", Read("RDPVault/SettingsWindow.axaml"));
        Assert.DoesNotContain("Keep sharp", android + androidCode);
        Assert.Contains("DefaultSmartSizing = ChkSettingsSmartSizing.IsChecked == true", androidCode);
        Assert.DoesNotContain("!(_payload?.Settings?.DefaultSmartSizing", androidCode);
    }

    [Fact]
    public void AndroidSettingsLabelsMatchWindows()
    {
        string android = Read("RDPVault.Android/Views/MainView.axaml");
        Assert.DoesNotContain("Vault Settings", android);
        Assert.DoesNotContain("(Recommended)", android);
        Assert.DoesNotContain("\"60 minutes\"", android);
        Assert.Contains("Content=\"Share clipboard with the remote PC\"", android);
    }

    [Fact]
    public void OnlyTheBrandTitleUsesLetterSpacing()
    {
        foreach (Match m in Regex.Matches(Read("RDPVault.Android/Views/MainView.axaml"), "<TextBlock\\b[^>]*LetterSpacing[^>]*>"))
            Assert.Contains("Text=\"RDP VAULT\"", m.Value);
    }

    [Fact]
    public void SettingsWindowRemembersItsPositionInMemoryOnly()
    {
        string code = Read("RDPVault/SettingsWindow.axaml.cs");
        Assert.Contains("private static PixelPoint? _lastPosition;", code);
        Assert.Contains("Screens.ScreenFromPoint(pos) != null", code);
    }

    [Fact]
    public void WindowsRestoreChecksPasswordAndTypedConfirmBeforeWriting()
    {
        string code = Read("RDPVault/SettingsWindow.axaml.cs");
        int open = code.IndexOf("VaultCrypto.Open(backup, password)", StringComparison.Ordinal);
        int confirm = code.IndexOf("typeToConfirm: \"RESTORE\"", StringComparison.Ordinal);
        int write = code.IndexOf("VaultCrypto.WriteBytesAtomic(data, path, keepBackup: true)", StringComparison.Ordinal);
        int validate = code.IndexOf("VaultValidation.Read(data)", StringComparison.Ordinal);
        Assert.True(validate > 0 && open > validate && confirm > open && write > confirm);
        Assert.Contains("AppPaths.BeforeRestoreSuffix", code);
    }

    [Fact]
    public void RestoredBackupReplacesVaultAndKeepsPreviousCopy()
    {
        string vault = Path.Combine(_dir, "vault.rdpv");
        var current = new VaultPayload();
        current.Profiles.Add(new RdpProfile { Name = "current" });
        VaultCrypto.CreateVault("current password", current, vault, out _);

        string backupPath = Path.Combine(_dir, "backup.rdpv");
        var backupPayload = new VaultPayload();
        backupPayload.Profiles.Add(new RdpProfile { Name = "a" });
        backupPayload.Profiles.Add(new RdpProfile { Name = "b" });
        VaultCrypto.CreateVault("backup password", backupPayload, backupPath, out _);

        byte[] data = File.ReadAllBytes(backupPath);
        var parsed = VaultValidation.Read(data);
        Assert.Throws<WrongPasswordException>(() => VaultCrypto.Open(parsed, "current password"));
        Assert.Equal(2, VaultCrypto.Open(parsed, "backup password").Payload.Profiles.Count);

        File.Copy(vault, vault + AppPaths.BeforeRestoreSuffix, overwrite: true);
        VaultCrypto.WriteBytesAtomic(data, vault, keepBackup: true);

        var restored = VaultCrypto.Open(VaultValidation.Read(File.ReadAllBytes(vault)), "backup password").Payload;
        Assert.Equal(new[] { "a", "b" }, restored.Profiles.Select(p => p.Name));
        var previous = VaultCrypto.Open(VaultValidation.Read(File.ReadAllBytes(vault + AppPaths.BeforeRestoreSuffix)), "current password").Payload;
        Assert.Equal("current", Assert.Single(previous.Profiles).Name);
    }
}
