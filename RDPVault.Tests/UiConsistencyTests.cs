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

    private static string Read(string relative) => File.ReadAllText(Path.Combine(Root, relative));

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
        Assert.Contains("AutomationProperties.Name=\"Send Wake-on-LAN magic packet before connecting\"", xaml);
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
