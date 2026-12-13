using System.Globalization;
using System.Text.RegularExpressions;
using RDPVault;
using Xunit;

namespace RDPVault.Tests;

public class UiConsistencyTests
{
    private static readonly string Root = FindRoot();

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "global.json"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    private static string Read(string relative) => File.ReadAllText(Path.Combine(Root, relative)).Replace("\r\n", "\n");


    private static readonly string[] WindowsXaml =
    {
        "RDPVault/MainWindow.axaml", "RDPVault/ProfileEditorWindow.axaml", "RDPVault/SettingsWindow.axaml",
        "RDPVault/SetupWindow.axaml", "RDPVault/UninstallWindow.axaml"
    };

    private const string AndroidXaml = "RDPVault.Android/Views/MainView.axaml";

    private static string ResourceColor(string xaml, string key)
    {
        var m = Regex.Match(xaml, $"x:Key=\"{key}\" Color=\"#([0-9A-Fa-f]{{6,8}})\"");
        Assert.True(m.Success, $"{key} missing");
        string hex = m.Groups[1].Value;
        return hex.Length == 8 ? hex[2..] : hex;
    }

    private static double Luminance(string hex)
    {
        double Channel(int i)
        {
            double c = int.Parse(hex.Substring(i, 2), NumberStyles.HexNumber) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(0) + 0.7152 * Channel(2) + 0.0722 * Channel(4);
    }

    private static double Contrast(string a, string b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    [Theory]
    [InlineData("RDPVault/App.axaml", "BgBrush")]
    [InlineData("RDPVault/App.axaml", "PanelBrush")]
    [InlineData("RDPVault.Android/App.axaml", "BgBrush")]
    [InlineData("RDPVault.Android/App.axaml", "PanelBrush")]
    [InlineData("RDPVault.Android/App.axaml", "InputBgBrush")]
    public void InputBorderAndFocusMeetNonTextContrast(string app, string background)
    {
        string xaml = Read(app);
        string bg = ResourceColor(xaml, background);
        Assert.True(Contrast(ResourceColor(xaml, "InputBorderBrush"), bg) >= 3.0);
        Assert.True(Contrast(ResourceColor(xaml, "FocusBrush"), bg) >= 3.0);
    }

    [Fact]
    public void PanelBorderColorLivesOnlyInAppResources()
    {
        foreach (string f in WindowsXaml.Append(AndroidXaml)
                     .Concat(new[] { "RDPVault/Dialogs.cs", "RDPVault/MainWindow.axaml.cs", "RDPVault/SettingsWindow.axaml.cs" }))
            Assert.DoesNotContain("#2E2E35", Read(f), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WindowsInputStylesAreNotDuplicatedPerWindow()
    {
        foreach (string f in WindowsXaml)
            Assert.DoesNotContain("<Style Selector=\"TextBox\">", Read(f));
    }

    [Fact]
    public void ButtonAccessibleNamesContainTheirVisibleLabel()
    {
        foreach (string f in WindowsXaml)
        {
            foreach (Match tag in Regex.Matches(Read(f), "<Button\\b[^>]*>", RegexOptions.Singleline))
            {
                var content = Regex.Match(tag.Value, "\\bContent=\"([^\"{]+)\"");
                var name = Regex.Match(tag.Value, "AutomationProperties\\.Name=\"([^\"{]+)\"");
                if (!content.Success || !name.Success) continue;
                string visible = content.Groups[1].Value.Replace("&amp;", "&").TrimStart('+', ' ').Trim();
                if (visible.Length < 2 || !visible.Any(char.IsLetter)) continue;
                Assert.True(name.Groups[1].Value.Contains(visible, StringComparison.OrdinalIgnoreCase),
                    $"{f}: \"{name.Groups[1].Value}\" does not contain \"{visible}\"");
            }
        }
    }

    [Fact]
    public void ProfileEditorWolCheckboxNameMatchesItsText()
    {
        string xaml = Read("RDPVault/ProfileEditorWindow.axaml");
        Assert.Contains("AutomationProperties.Name=\"Wake the PC first\"", xaml);
        Assert.Contains("<TextBlock Text=\"Wake the PC first\"", xaml);
    }

    [Fact]
    public void WindowsUiSaysConnectionNotProfile()
    {
        foreach (string f in WindowsXaml)
        {
            foreach (Match m in Regex.Matches(Read(f), "\\b(?:Text|Content|Watermark|Header|Title|ToolTip\\.Tip|AutomationProperties\\.Name)=\"([^\"]*)\""))
                Assert.DoesNotMatch(new Regex("\\bprofiles?\\b", RegexOptions.IgnoreCase), m.Groups[1].Value);
        }
    }

    [Fact]
    public void EachResolutionHasOneLabelEverywhere()
    {
        var labels = new Dictionary<string, HashSet<string>>();
        foreach (string f in new[] { "RDPVault/ProfileEditorWindow.axaml", "RDPVault/SettingsWindow.axaml", AndroidXaml })
        {
            foreach (Match m in Regex.Matches(Read(f), "<ComboBoxItem Content=\"(\\d{3,4} x \\d{3,4})([^\"]*)\""))
            {
                string size = m.Groups[1].Value;
                string label = Regex.Replace(m.Groups[2].Value, "\\s*full screen", "").Trim();
                if (!labels.TryGetValue(size, out var set)) labels[size] = set = new HashSet<string>();
                set.Add(label);
            }
        }
        Assert.NotEmpty(labels);
        foreach (var (size, set) in labels)
        {
            var withoutRecommended = set.Select(l => l.Replace(", recommended", "")).ToHashSet();
            Assert.True(withoutRecommended.Count == 1, $"{size}: {string.Join(" | ", set)}");
            Assert.DoesNotContain(set, l => l.Contains('[') || l.Contains("Recommended"));
        }
    }

    [Fact]
    public void MagicPacketMeansWakeOnLanOnly()
    {
        foreach (string f in new[] { "RDPVault/ProfileEditorWindow.axaml", AndroidXaml })
        {
            foreach (Match m in Regex.Matches(Read(f), "<ComboBoxItem Content=\"([^\"]*ICMP[^\"]*)\""))
                Assert.DoesNotContain("magic", m.Groups[1].Value, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotMatch(new Regex("Text=\"[^\"]*ICMP[^\"]*Magic", RegexOptions.IgnoreCase), Read(f));
        }
    }

    [Fact]
    public void WakeOnLanWaitDefaultIsTheSameOnBothApps()
    {
        int expected = RdpProfile.DefaultWolWaitSeconds;
        Assert.Equal(expected, new RdpProfile().WolWaitSeconds);
        Assert.Contains($"<TextBox Name=\"TxtWolWait\" Watermark=\"{expected}\"", Read("RDPVault/ProfileEditorWindow.axaml"));
        Assert.Matches($"Name=\"TxtProfileWolWait\"[^>]*Text=\"{expected}\"", Read(AndroidXaml));
        string android = Read("RDPVault.Android/Views/MainView.axaml.cs");
        Assert.DoesNotContain(": 25;", android);
        Assert.DoesNotContain("\"25\"", android);
        Assert.DoesNotContain(": \"5\"", Read("RDPVault/ProfileEditorWindow.axaml.cs"));
    }

    [Fact]
    public void AndroidSaysFingerprintUnlockNotBiometrics()
    {
        foreach (Match m in Regex.Matches(Read(AndroidXaml), "\\b(?:Text|Content)=\"([^\"]*)\""))
            Assert.DoesNotMatch(new Regex("biometric|enroll", RegexOptions.IgnoreCase), m.Groups[1].Value);
        Assert.DoesNotContain("\"Enroll Biometrics\"", Read("RDPVault.Android/Views/MainView.axaml.cs"));
        Assert.DoesNotContain("\"Remove Biometric Seal\"", Read("RDPVault.Android/Views/MainView.axaml.cs"));
    }

    [Fact]
    public void CaptionsAreNotAllCaps()
    {
        var allCaps = new Regex("^[^a-z]*[A-Z]{3,}[^a-z]*$");
        foreach (string f in WindowsXaml.Append(AndroidXaml))
        {
            foreach (Match m in Regex.Matches(Read(f), "<TextBlock\\b[^>]*\\bText=\"([^\"]+)\"", RegexOptions.Singleline))
            {
                string text = m.Groups[1].Value.Replace("&amp;", "&");
                if (text == "RDP VAULT" || !allCaps.IsMatch(text)) continue;
                Assert.Fail($"{f}: all-caps caption \"{text}\"");
            }
        }
    }

    [Fact]
    public void WindowsXamlHasNoLiteralColors()
    {
        foreach (string f in WindowsXaml)
            Assert.DoesNotMatch(new Regex("\"#[0-9A-Fa-f]{6,8}\""), Read(f));
        string palette = Read("RDPVault/UiPalette.cs");
        string app = Read("RDPVault/App.axaml");
        foreach (string key in new[] { "InfoBarBgBrush", "InfoBarBorderBrush", "WarnBarBgBrush", "WarnBarBorderBrush", "ScrimBrush" })
        {
            Assert.Contains($"x:Key=\"{key}\"", app);
            Assert.Contains($"Set(\"{key}\"", palette);
        }
    }

    [Fact]
    public void DialogWindowsCountAsActivity()
    {
        string shell = Regex.Match(Read("RDPVault/Dialogs.cs"), "private static Window Shell\\([\\s\\S]*?return w;").Value;
        Assert.Contains("PointerPressedEvent", shell);
        Assert.Contains("KeyDownEvent", shell);
        Assert.Contains("SessionManager.Current.Touch()", shell);
    }

    [Fact]
    public void ChangePasswordErrorsStayInTheDialog()
    {
        string dialogs = Read("RDPVault/Dialogs.cs");
        Assert.Contains("Func<string?, string, Task<string?>>? apply", dialogs);
        Assert.Contains("error.Text = failure;", dialogs);
        Assert.Contains("apply: MainWindow.TryChangePasswordAsync", Read("RDPVault/SettingsWindow.axaml.cs"));
        Assert.Contains("apply: (_, newPassword) => TryChangePasswordAsync(null, newPassword)", Read("RDPVault/MainWindow.axaml.cs"));
    }

    [Fact]
    public void SelectedCardHasAVisibleBorder()
    {
        string xaml = Read("RDPVault/MainWindow.axaml");
        Assert.Contains("<Border Classes=\"card\"", xaml);
        Assert.Matches("ListBoxItem:selected Border\\.card\">\\s*<Setter Property=\"BorderBrush\" Value=\"\\{DynamicResource FocusBrush\\}\"", xaml);
    }

    [Fact]
    public void AndroidPasswordChangeKeepsTheRecoveryCode()
    {
        string code = Read("RDPVault.Android/Views/MainView.axaml.cs");
        string method = Regex.Match(code, "private async Task ChangeMasterPasswordAsync\\(\\)[\\s\\S]*?\\n    }\\n").Value;
        Assert.NotEmpty(method);
        Assert.DoesNotContain("regenerateRecovery: true", method);
        Assert.DoesNotContain("ShowRecoveryDisplay", method);
        Assert.Contains("Your Recovery Code keeps working.", Read(AndroidXaml));
        Assert.Contains("Your Recovery Code still works.", Read("RDPVault/SettingsWindow.axaml.cs"));
    }

    [Fact]
    public void SearchEnterConnectsAndFailureOffersEdit()
    {
        string code = Read("RDPVault/MainWindow.axaml.cs");
        Assert.Contains("e.Key == Key.Enter && FirstListedProfile() is { } first", code);
        Assert.Contains("e.Key == Key.Down && FirstListedProfile() is { } top", code);
        Assert.Contains("Name=\"BtnEditFailed\"", Read("RDPVault/MainWindow.axaml"));
        Assert.Matches("private void ShowLaunchFailure\\([\\s\\S]*?BtnEditFailed\\.IsVisible = true;", code);
        Assert.Matches("private async void BtnEditFailed_Click[\\s\\S]*?if \\(!await EditProfileAsync\\(p\\)\\) return;[\\s\\S]*?ValidateAndLaunchProfileAsync", code);
    }

    [Fact]
    public void EditorFillsCustomSizeAndNameIsOptional()
    {
        string code = Read("RDPVault/ProfileEditorWindow.axaml.cs");
        Assert.Contains("TxtCustomWidth.Text = \"1920\";", Regex.Match(code, "CmbDisplayMode\\.SelectionChanged \\+=[\\s\\S]*?};").Value);
        Assert.DoesNotContain("Give this connection a name", code);
        Assert.Contains("Profile.Name = typedName.Length > 0 ? typedName : (TxtHost.Text ?? \"\").Trim();", code);
        string android = Read("RDPVault.Android/Views/MainView.axaml.cs");
        Assert.DoesNotContain("Connection name is required.", android);
        Assert.Contains("if (string.IsNullOrWhiteSpace(name)) name = host;", android);
    }

    [Fact]
    public void BothAppsCanDuplicateAConnection()
    {
        string xaml = Read("RDPVault/MainWindow.axaml");
        Assert.Equal(2, Regex.Matches(xaml, "<MenuItem Header=\"Duplicate\" Click=\"BtnDuplicate_Click\"/>").Count);
        string editor = Read("RDPVault/ProfileEditorWindow.axaml.cs");
        Assert.Matches("ForDuplicate[\\s\\S]*?copy\\.Id = Guid\\.NewGuid\\(\\)[\\s\\S]*?copy\\.Password = \"\";", editor);
        Assert.Contains("Name=\"BtnDuplicateProfile\"", Read(AndroidXaml));
        Assert.Matches("private void DuplicateProfileInEditor\\(\\)[\\s\\S]*?_editingProfile = null;[\\s\\S]*?TxtProfilePass\\.Text = \"\";", Read("RDPVault.Android/Views/MainView.axaml.cs"));
    }

    [Fact]
    public void AndroidPasswordFieldsHaveVisibleLabels()
    {
        foreach (Match m in Regex.Matches(Read(AndroidXaml), "<TextBox\\b[^>]*PasswordChar=[^>]*>", RegexOptions.Singleline))
            Assert.DoesNotContain("Watermark=", m.Value);
    }

    [Fact]
    public void TypeToConfirmHasAVisibleLabel()
    {
        Assert.Contains("body.Children.Add(Labeled($\"Type {typeToConfirm} to confirm\", typed));", Read("RDPVault/Dialogs.cs"));
    }

    [Fact]
    public void BackupAndRestoreSitTogether()
    {
        string xaml = Read("RDPVault/SettingsWindow.axaml");
        int backup = xaml.IndexOf("Name=\"BtnBackupVault\"", StringComparison.Ordinal);
        int restore = xaml.IndexOf("Name=\"BtnRestoreVault\"", StringComparison.Ordinal);
        Assert.True(backup > 0 && restore > backup);
        Assert.DoesNotContain("<TextBlock Classes=\"h\"", xaml[backup..restore]);
        Assert.DoesNotContain("TabSettings.SelectedIndex = 0;\n        TxtRestoreStatus", Read("RDPVault/SettingsWindow.axaml.cs"));
    }

    [Fact]
    public void OneConceptHasOneName()
    {
        string android = Read(AndroidXaml);
        string androidCode = Read("RDPVault.Android/Views/MainView.axaml.cs");
        foreach (string bad in new[] { "Save Connection", "Delete Connection", "Connection Name", "Emergency Recovery Code", "Unlock Vault", "New Master Password" })
            Assert.DoesNotContain(bad, android);
        foreach (string bad in new[] { "\"New Connection\"", "\"Edit Connection\"", "\"✏ Edit\"" })
            Assert.DoesNotContain(bad, androidCode);
        Assert.DoesNotMatch(new Regex("\"[^\"]*recovery code[^\"]*\""), android + androidCode);
        foreach (string f in WindowsXaml)
            foreach (string bad in new[] { "Unlock Vault", "Lock Vault", "Run Portably", "Display name", "Custom Width", "Cancel Connection" })
                Assert.DoesNotContain(bad, Read(f));
        Assert.DoesNotContain("\"Uninstall Failed\"", Read("RDPVault/UninstallWindow.axaml.cs"));
    }

    [Fact]
    public void SettingsHasNoDuplicateHeadingOrFakeLink()
    {
        string xaml = Read("RDPVault/SettingsWindow.axaml");
        Assert.DoesNotContain("<TextBlock Grid.Row=\"0\" Text=\"Settings\"", xaml);
        Assert.DoesNotMatch(new Regex("<TextBlock Classes=\"hint\" Foreground=\"\\{DynamicResource LinkBrush\\}\""), xaml);
    }

    [Fact]
    public void SetupWindowsGrowWithTheirContent()
    {
        foreach (string f in new[] { "RDPVault/SetupWindow.axaml", "RDPVault/UninstallWindow.axaml" })
        {
            string xaml = Read(f);
            Assert.Contains("SizeToContent=\"Height\"", xaml);
            Assert.DoesNotContain("Topmost=\"True\"", xaml);
            Assert.Contains("<ScrollViewer", xaml);
        }
    }

    [Fact]
    public void MainWindowOffersShortcutsAndCardMenu()

    {
        string xaml = Read("RDPVault/MainWindow.axaml");
        string code = Read("RDPVault/MainWindow.axaml.cs");
        Assert.Contains("<Border.ContextMenu>", xaml);
        Assert.Contains("<MenuFlyout", xaml);
        Assert.Contains("Name=\"BtnClearSearch\"", xaml);
        Assert.Contains("notes", Regex.Match(xaml, "Name=\"TxtSearch\" Watermark=\"([^\"]*)\"").Groups[1].Value);
        foreach (string key in new[] { "Key.N", "Key.F", "Key.L", "Key.F2", "Key.Delete" })
            Assert.Contains(key, code);
        Assert.Matches("private void HideLaunchOverlay\\(\\)[\\s\\S]*?FocusProfile\\(", code);
        Assert.Contains("Dialogs.ChooseAsync", code);
        Assert.Contains("\"Show session\"", code);
    }
}
