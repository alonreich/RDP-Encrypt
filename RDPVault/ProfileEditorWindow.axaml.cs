using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace RDPVault;

public partial class ProfileEditorWindow : Window
{
    public RdpProfile Profile { get; }

    private string _initialState = "";
    private bool _allowClose;
    private Control? _invalidField;
    private readonly bool _isNewProfile;
    private bool _hasPreservedPresetItem;

    public ProfileEditorWindow() : this(null) { }

    public static ProfileEditorWindow ForDuplicate(RdpProfile source)
    {
        var copy = source.Clone();
        copy.Id = Guid.NewGuid().ToString("N");
        copy.Name = (string.IsNullOrWhiteSpace(source.Name) ? source.Host : source.Name) + " (copy)";
        copy.Password = "";
        copy.CertThumbprint = "";
        copy.AndroidCertFingerprint = "";
        copy.AndroidGatewayCertFingerprint = "";
        var editor = new ProfileEditorWindow(copy) { Title = "Add connection" };
        return editor;
    }

    public ProfileEditorWindow(RdpProfile? existing)
    {
        InitializeComponent();

        AddHandler(InputElement.PointerPressedEvent, (_, _) => SessionManager.Current.Touch(),
                   RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(InputElement.KeyDownEvent, (_, _) => SessionManager.Current.Touch(),
                   RoutingStrategies.Tunnel, handledEventsToo: true);

        Title = existing == null ? "Add connection" : "Edit connection";
        Profile = existing?.Clone() ?? new RdpProfile();
        _isNewProfile = existing == null;
        LoadProfileToUI();
        Opened += (_, _) => _initialState = CaptureState();
    }

    private string CaptureState() => string.Join("\u001f", new object?[]
    {
        TxtName.Text, TxtHost.Text, TxtPort.Text, TxtUsername.Text, TxtPassword.Text, TxtNotes.Text, TxtGateway.Text,
        CmbDisplayMode.SelectedIndex, TxtCustomWidth.Text, TxtCustomHeight.Text, CmbCertWarnings.SelectedIndex,
        ChkEnableWol.IsChecked, TxtWolMac.Text, TxtWolBroadcast.Text, TxtWolPort.Text, TxtWolWait.Text,
        ChkEnableKnock.IsChecked, ChkKnockFirst.IsChecked, CmbKnockProtocol.SelectedIndex, TxtIcmpSignature.Text, TxtKnockTcpPort.Text, TxtKnockDelay.Text,
        ChkClipboard.IsChecked, ChkDrives.IsChecked, ChkPrinters.IsChecked, ChkSmartCards.IsChecked
    });

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!_allowClose && SessionManager.Current.IsUnlocked && CaptureState() != _initialState)
        {
            e.Cancel = true;
            _ = ConfirmDiscardAsync();
            return;
        }
        base.OnClosing(e);
    }

    private async System.Threading.Tasks.Task ConfirmDiscardAsync()
    {
        bool discard = await Dialogs.ConfirmAsync(this, "Discard changes?",
            "You have unsaved changes to this connection.", confirmText: "Discard", danger: true);
        if (!discard) return;
        _allowClose = true;
        Close(false);
    }

    public void ApplyTo(RdpProfile target)
    {
        target.Name = Profile.Name;
        target.Host = Profile.Host;
        target.Port = Profile.Port;
        target.Username = Profile.Username;
        target.Password = Profile.Password;
        target.GatewayHost = Profile.GatewayHost;
        target.UseMultiMon = Profile.UseMultiMon;
        target.FullScreen = Profile.FullScreen;
        target.Width = Profile.Width;
        target.Height = Profile.Height;
        target.SuppressCertWarningsOverride = Profile.SuppressCertWarningsOverride;
        target.FullScreenOverride = Profile.FullScreenOverride;
        target.MultiMonOverride = Profile.MultiMonOverride;
        target.AllowClipboardOverride = Profile.AllowClipboardOverride;
        target.SmartSizing = Profile.SmartSizing;
        target.SmartSizingOverride = Profile.SmartSizingOverride;
        target.EnableWol = Profile.EnableWol;
        target.WolMacAddress = Profile.WolMacAddress;
        target.WolBroadcastIp = Profile.WolBroadcastIp;
        target.WolPort = Profile.WolPort;
        target.WolWaitSeconds = Profile.WolWaitSeconds;
        target.KnockBeforeWolWindows = Profile.KnockBeforeWolWindows;
        target.EnableIcmpKnock = Profile.EnableIcmpKnock;
        target.KnockProtocol = Profile.KnockProtocol;
        target.KnockTcpPort = Profile.KnockTcpPort;
        target.KnockDelaySeconds = Profile.KnockDelaySeconds;
        target.IcmpKnockSignature = Profile.IcmpKnockSignature;
        target.AllowClipboard = Profile.AllowClipboard;
        target.AllowDrives = Profile.AllowDrives;
        target.AllowPrinters = Profile.AllowPrinters;
        target.AllowSmartCards = Profile.AllowSmartCards;
        target.AllowUnverifiedServer = Profile.AllowUnverifiedServer;
        target.CertThumbprint = Profile.CertThumbprint;
        target.AndroidCertFingerprint = Profile.AndroidCertFingerprint;
        target.AndroidGatewayCertFingerprint = Profile.AndroidGatewayCertFingerprint;
        target.ResolutionPreset = Profile.ResolutionPreset;
        target.Notes = Profile.Notes;
    }

    private void LoadProfileToUI()
    {
        var settings = SessionManager.Current.Payload?.Settings;
        ExpAdvanced.IsExpanded = false;

        TxtName.Text = Profile.Name;
        TxtHost.Text = Profile.Host;
        TxtPort.Text = Profile.Port > 0 ? Profile.Port.ToString() : "3389";
        TxtUsername.Text = Profile.Username;
        TxtPassword.Text = Profile.Password;
        TxtNotes.Text = Profile.Notes;
        TxtGateway.Text = Profile.GatewayHost;

        void RefreshWakeLabel()
        {
            string label = ChkEnableKnock.IsChecked == true && ChkKnockFirst.IsChecked == true
                ? "Wake the PC after knocking" : "Wake the PC first";
            if (ChkEnableWol.Content is TextBlock caption) caption.Text = label;
            Avalonia.Automation.AutomationProperties.SetName(ChkEnableWol, label);
        }
        ChkKnockFirst.IsCheckedChanged += (_, _) => RefreshWakeLabel();
        ChkEnableKnock.IsCheckedChanged += (_, _) => RefreshWakeLabel();
        ChkKnockFirst.IsChecked = Profile.KnockBeforeWolWindows;
        ChkEnableKnock.IsChecked = Profile.EnableIcmpKnock;
        PnlKnockDetails.IsVisible = Profile.EnableIcmpKnock;
        ChkEnableKnock.IsCheckedChanged += (_, _) => PnlKnockDetails.IsVisible = ChkEnableKnock.IsChecked == true;

        bool isTcp = string.Equals(Profile.KnockProtocol, "TCP", StringComparison.OrdinalIgnoreCase);
        CmbKnockProtocol.SelectedIndex = isTcp ? 1 : 0;
        PnlKnockTcp.IsVisible = isTcp;
        PnlKnockIcmp.IsVisible = !isTcp;

        CmbKnockProtocol.SelectionChanged += (_, _) =>
        {
            bool tcpSelected = CmbKnockProtocol.SelectedIndex == 1;
            PnlKnockTcp.IsVisible = tcpSelected;
            PnlKnockIcmp.IsVisible = !tcpSelected;
        };

        TxtIcmpSignature.Text = Profile.IcmpKnockSignature;
        BtnGenerateIcmpSignature.Click += (_, _) => TxtIcmpSignature.Text = IcmpKnock.GenerateSignature();
        TxtKnockTcpPort.Text = Profile.KnockTcpPort > 0 ? Profile.KnockTcpPort.ToString() : "7777";
        TxtKnockDelay.Text = Profile.KnockDelaySeconds >= 0 ? Profile.KnockDelaySeconds.ToString() : "2";

        bool followsDefaults = _isNewProfile ||
                              (Profile.FullScreenOverride == TriStateOverride.InheritGlobal &&
                               Profile.MultiMonOverride == TriStateOverride.InheritGlobal &&
                               (string.IsNullOrWhiteSpace(Profile.ResolutionPreset) ||
                                string.Equals(Profile.ResolutionPreset, "InheritGlobal", StringComparison.OrdinalIgnoreCase)));

        bool isCustomWindowed = !_isNewProfile &&
                                (string.Equals(Profile.ResolutionPreset, "Custom", StringComparison.OrdinalIgnoreCase) ||
                                 !Profile.FullScreen ||
                                 Profile.FullScreenOverride == TriStateOverride.Disabled);

        bool is1080pFullScreen = (string.Equals(Profile.ResolutionPreset, "1920x1080", StringComparison.OrdinalIgnoreCase) ||
                                  string.IsNullOrWhiteSpace(Profile.ResolutionPreset) ||
                                  string.Equals(Profile.ResolutionPreset, "InheritGlobal", StringComparison.OrdinalIgnoreCase)) &&
                                 (Profile.Width <= 0 || Profile.Width == 1920) &&
                                 (Profile.Height <= 0 || Profile.Height == 1080);

        if (followsDefaults)
        {
            CmbDisplayMode.SelectedIndex = 0;
        }
        else if (Profile.MultiMonOverride == TriStateOverride.Enabled || Profile.UseMultiMon ||
                 string.Equals(Profile.ResolutionPreset, "MultiMon", StringComparison.OrdinalIgnoreCase))
        {
            CmbDisplayMode.SelectedIndex = 2;
        }
        else if (isCustomWindowed)
        {
            CmbDisplayMode.SelectedIndex = 3;
            TxtCustomWidth.Text = Profile.Width > 0 ? Profile.Width.ToString() : "1920";
            TxtCustomHeight.Text = Profile.Height > 0 ? Profile.Height.ToString() : "1080";
        }
        else if (is1080pFullScreen)
        {
            CmbDisplayMode.SelectedIndex = 1;
        }
        else
        {
            string label = !string.IsNullOrWhiteSpace(Profile.ResolutionPreset)
                ? Profile.ResolutionPreset
                : $"{Profile.Width}x{Profile.Height}";
            CmbDisplayMode.Items.Add(new ComboBoxItem { Content = $"Keep current size ({label})" });
            _hasPreservedPresetItem = true;
            CmbDisplayMode.SelectedIndex = 4;
        }

        PnlCustomRes.IsVisible = CmbDisplayMode.SelectedIndex == 3;
        UpdateDisplayModeDesc();
        CmbDisplayMode.SelectionChanged += (_, _) =>
        {
            PnlCustomRes.IsVisible = CmbDisplayMode.SelectedIndex == 3;
            if (CmbDisplayMode.SelectedIndex == 3)
            {
                if (string.IsNullOrWhiteSpace(TxtCustomWidth.Text)) TxtCustomWidth.Text = "1920";
                if (string.IsNullOrWhiteSpace(TxtCustomHeight.Text)) TxtCustomHeight.Text = "1080";
            }
            UpdateDisplayModeDesc();
        };

        CmbCertWarnings.SelectedIndex = (int)Profile.SuppressCertWarningsOverride;

        ChkEnableWol.IsChecked = Profile.EnableWol;
        TxtWolMac.Text = Profile.WolMacAddress;
        TxtWolBroadcast.Text = (string.IsNullOrWhiteSpace(Profile.WolBroadcastIp) || Profile.WolBroadcastIp == "255.255.255.255") ? "" : Profile.WolBroadcastIp;
        TxtWolPort.Text = Profile.WolPort > 0 ? Profile.WolPort.ToString() : "9";
        TxtWolWait.Text = Profile.WolWaitSeconds >= 0 ? Profile.WolWaitSeconds.ToString() : RdpProfile.DefaultWolWaitSeconds.ToString();
        PnlWolDetails.IsVisible = Profile.EnableWol;
        PnlKnockOrder.IsVisible = Profile.EnableWol;
        ChkEnableWol.IsCheckedChanged += (_, _) =>
        {
            PnlWolDetails.IsVisible = PnlKnockOrder.IsVisible = ChkEnableWol.IsChecked == true;
        };

        TxtWolMac.LostFocus += (_, _) =>
        {
            if (MacAddressHelper.TryNormalizeMac(TxtWolMac.Text, out string formatted, out _))
            {
                TxtWolMac.Text = formatted;
            }
        };

        ChkClipboard.IsChecked = Profile.ResolveAllowClipboard(settings);
        ChkDrives.IsChecked = Profile.AllowDrives;
        ChkPrinters.IsChecked = Profile.AllowPrinters;
        ChkSmartCards.IsChecked = Profile.AllowSmartCards;

        ExpAdvanced.IsExpanded = !_isNewProfile && UsesAdvancedOptions(Profile, CmbDisplayMode.SelectedIndex);
    }

    internal static bool UsesAdvancedOptions(RdpProfile p, int displayModeIndex) =>
        p.EnableWol || p.EnableIcmpKnock || !string.IsNullOrWhiteSpace(p.GatewayHost) ||
        displayModeIndex >= 2 || p.SuppressCertWarningsOverride != TriStateOverride.InheritGlobal ||
        p.AllowDrives || p.AllowPrinters || p.AllowSmartCards;

    private void UpdateDisplayModeDesc()
    {
        int idx = CmbDisplayMode.SelectedIndex;
        TxtDisplayModeDesc.Text = idx switch
        {
            0 => "Uses Settings > Connections > Display. Changing it there changes this connection too.",
            1 => "Full screen at 1920 x 1080.",
            2 => "Full screen across all your monitors.",
            3 => "A window with the width and height below.",
            4 => "Keeps the size this connection already has (set on Android).",
            _ => ""
        };
    }

    private bool Validate(out string error, out ConnectionEndpoint endpoint)
    {
        bool ok = ValidateFields(out error, out endpoint);
        if (ok) _invalidField = null;
        return ok;
    }

    private bool ValidateFields(out string error, out ConnectionEndpoint endpoint)
    {
        endpoint = default;
        _invalidField = null;
        string host = (TxtHost.Text ?? "").Trim();
        string portText = (TxtPort.Text ?? "").Trim();
        string gatewayText = (TxtGateway.Text ?? "").Trim();

        if (host.Length == 0) { _invalidField = TxtHost; error = "Enter the host name or IP address to connect to."; return false; }
        if (RdpFileText.HasControlCharacters(TxtUsername.Text))
        {
            _invalidField = TxtUsername;
            error = "The username cannot contain line breaks or tabs.";
            return false;
        }

        if (portText.Length == 0) portText = "3389";
        if (!int.TryParse(portText, out int port) || port < 1 || port > 65535)
        {
            _invalidField = TxtPort;
            error = "The port must be a whole number between 1 and 65535.";
            return false;
        }

        if (!ConnectionEndpoint.TryParse(host, out endpoint, out string epErr, port))
        {
            _invalidField = TxtHost;
            error = epErr;
            return false;
        }

        if (gatewayText.Length > 0 && !ConnectionEndpoint.TryParseGatewayAuthority(gatewayText, out _, out string gwErr))
        {
            _invalidField = TxtGateway;
            error = gwErr;
            return false;
        }

        if (ChkEnableKnock.IsChecked == true)
        {
            bool isTcp = CmbKnockProtocol.SelectedIndex == 1;
            if (isTcp)
            {
                string tcpText = (TxtKnockTcpPort.Text ?? "").Trim();
                if (!int.TryParse(tcpText, out int knockPort) || knockPort < 1 || knockPort > 65535)
                {
                    _invalidField = TxtKnockTcpPort;
                    error = "Knock TCP port must be a whole number between 1 and 65535.";
                    return false;
                }
            }
            else
            {
                try
                {
                    _ = IcmpKnock.ParseSignature(TxtIcmpSignature.Text ?? "");
                }
                catch (ArgumentException ex) { _invalidField = TxtIcmpSignature; error = ex.Message; return false; }
            }

            string delayText = (TxtKnockDelay.Text ?? "").Trim();
            if (!int.TryParse(delayText, out int delaySec) || delaySec < 0 || delaySec > 300)
            {
                _invalidField = TxtKnockDelay;
                error = "Knock delay must be a number of seconds between 0 and 300.";
                return false;
            }
        }

        if (ChkEnableWol.IsChecked == true)
        {
            if (!MacAddressHelper.TryNormalizeMac(TxtWolMac.Text, out string formattedMac, out string macError))
            {
                _invalidField = TxtWolMac;
                error = macError;
                return false;
            }
            TxtWolMac.Text = formattedMac;

            string wolBcastText = (TxtWolBroadcast.Text ?? "").Trim();
            if (wolBcastText.Length > 0 &&
                (!IPAddress.TryParse(wolBcastText, out var bcastIp) || bcastIp.AddressFamily != AddressFamily.InterNetwork))
            {
                _invalidField = TxtWolBroadcast;
                error = "Wake-on-LAN broadcast address must be a valid IPv4 address (for example, 192.168.1.255).";
                return false;
            }

            string wolPortText = (TxtWolPort.Text ?? "").Trim();
            if (!int.TryParse(wolPortText, out int wolPort) || wolPort < 1 || wolPort > 65535)
            {
                _invalidField = TxtWolPort;
                error = "Wake-on-LAN port must be a whole number between 1 and 65535.";
                return false;
            }

            string wolWaitText = (TxtWolWait.Text ?? "").Trim();
            if (!int.TryParse(wolWaitText, out int waitSec) || waitSec < 0 || waitSec > 300)
            {
                _invalidField = TxtWolWait;
                error = "Wake-on-LAN wait time must be between 0 and 300 seconds.";
                return false;
            }
        }

        if (CmbDisplayMode.SelectedIndex == 3)
        {
            string wText = (TxtCustomWidth.Text ?? "").Trim();
            string hText = (TxtCustomHeight.Text ?? "").Trim();
            if (!int.TryParse(wText, out int w) || w < 640 || w > 7680)
            {
                _invalidField = TxtCustomWidth;
                error = "Custom width must be between 640 and 7680 pixels.";
                return false;
            }
            if (!int.TryParse(hText, out int h) || h < 480 || h > 4320)
            {
                _invalidField = TxtCustomHeight;
                error = "Custom height must be between 480 and 4320 pixels.";
                return false;
            }
        }

        error = "";
        return true;
    }

    private void BtnSave_Click(object? sender, RoutedEventArgs e)
    {
        if (!Validate(out string error, out var endpoint))
        {
            TxtError.Text = error;
            TxtError.IsVisible = true;
            if (_invalidField != null)
            {
                if (_invalidField.FindAncestorOfType<Expander>() == ExpAdvanced) ExpAdvanced.IsExpanded = true;
                var field = _invalidField;
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    field.BringIntoView();
                    field.Focus();
                }, Avalonia.Threading.DispatcherPriority.Loaded);
            }
            return;
        }
        TxtError.IsVisible = false;

        string newHost = endpoint.Host;
        int newPort = endpoint.Port;

        if (!string.Equals(Profile.Host, newHost, StringComparison.OrdinalIgnoreCase) ||
            Profile.Port != newPort)
        {
            Profile.CertThumbprint = "";
            Profile.AndroidCertFingerprint = "";
        }

        string typedName = (TxtName.Text ?? "").Trim();
        Profile.Name = typedName.Length > 0 ? typedName : (TxtHost.Text ?? "").Trim();

        Profile.Host = newHost;
        Profile.Port = newPort;
        Profile.Username = (TxtUsername.Text ?? "").Trim();
        Profile.Password = TxtPassword.Text ?? "";
        Profile.Notes = (TxtNotes.Text ?? "").Trim();
        string newGateway = (TxtGateway.Text ?? "").Trim();
        if (!string.Equals(Profile.GatewayHost ?? "", newGateway, StringComparison.OrdinalIgnoreCase))
            Profile.AndroidGatewayCertFingerprint = "";
        Profile.GatewayHost = newGateway;

        int dispIdx = CmbDisplayMode.SelectedIndex;
        if (dispIdx == 0)
        {
            Profile.ResolutionPreset = "InheritGlobal";
            Profile.FullScreenOverride = TriStateOverride.InheritGlobal;
            Profile.MultiMonOverride = TriStateOverride.InheritGlobal;
            Profile.UseMultiMon = false;
            Profile.FullScreen = true;
        }
        else if (dispIdx == 2)
        {
            Profile.ResolutionPreset = "MultiMon";
            Profile.FullScreenOverride = TriStateOverride.Enabled;
            Profile.MultiMonOverride = TriStateOverride.Enabled;
            Profile.UseMultiMon = true;
            Profile.FullScreen = true;
        }
        else if (dispIdx == 3)
        {
            Profile.ResolutionPreset = "Custom";
            Profile.FullScreenOverride = TriStateOverride.Disabled;
            Profile.MultiMonOverride = TriStateOverride.Disabled;
            Profile.UseMultiMon = false;
            Profile.FullScreen = false;
            int.TryParse((TxtCustomWidth.Text ?? "").Trim(), out int cw);
            int.TryParse((TxtCustomHeight.Text ?? "").Trim(), out int ch);
            Profile.Width = cw > 0 ? cw : 1920;
            Profile.Height = ch > 0 ? ch : 1080;
        }
        else if (dispIdx == 4 && _hasPreservedPresetItem)
        {
        }
        else
        {
            Profile.ResolutionPreset = "1920x1080";
            Profile.Width = 1920;
            Profile.Height = 1080;
            Profile.FullScreenOverride = TriStateOverride.Enabled;
            Profile.MultiMonOverride = TriStateOverride.Disabled;
            Profile.UseMultiMon = false;
            Profile.FullScreen = true;
        }

        Profile.SuppressCertWarningsOverride = (TriStateOverride)Math.Clamp(CmbCertWarnings.SelectedIndex, 0, 2);

        Profile.KnockBeforeWolWindows = ChkKnockFirst.IsChecked == true;
        Profile.EnableIcmpKnock = ChkEnableKnock.IsChecked == true;
        Profile.KnockProtocol = CmbKnockProtocol.SelectedIndex == 1 ? "TCP" : "ICMP";
        Profile.IcmpKnockSignature = (TxtIcmpSignature.Text ?? "").Trim();
        Profile.KnockTcpPort = int.TryParse((TxtKnockTcpPort.Text ?? "").Trim(), out int kp) ? kp : 7777;
        Profile.KnockDelaySeconds = int.TryParse((TxtKnockDelay.Text ?? "").Trim(), out int kd) ? kd : 2;

        Profile.EnableWol = ChkEnableWol.IsChecked == true;
        if (Profile.EnableWol && MacAddressHelper.TryNormalizeMac(TxtWolMac.Text, out string normMac, out _))
        {
            Profile.WolMacAddress = normMac;
            TxtWolMac.Text = normMac;
        }
        else
        {
            Profile.WolMacAddress = (TxtWolMac.Text ?? "").Trim();
        }
        Profile.WolBroadcastIp = string.IsNullOrWhiteSpace(TxtWolBroadcast.Text) ? "255.255.255.255" : TxtWolBroadcast.Text.Trim();
        Profile.WolPort = int.TryParse((TxtWolPort.Text ?? "").Trim(), out int wp) ? wp : 9;
        Profile.WolWaitSeconds = int.TryParse((TxtWolWait.Text ?? "").Trim(), out int ww) ? ww : RdpProfile.DefaultWolWaitSeconds;

        var globalSettings = SessionManager.Current.Payload?.Settings;
        bool globalClipboard = globalSettings?.DefaultAllowClipboard ?? true;
        bool profileClipboard = ChkClipboard.IsChecked ?? true;

        Profile.AllowClipboard = profileClipboard;
        Profile.AllowClipboardOverride = profileClipboard == globalClipboard
            ? TriStateOverride.InheritGlobal
            : (profileClipboard ? TriStateOverride.Enabled : TriStateOverride.Disabled);

        Profile.AllowDrives = ChkDrives.IsChecked ?? false;
        Profile.AllowPrinters = ChkPrinters.IsChecked ?? false;
        Profile.AllowSmartCards = ChkSmartCards.IsChecked ?? false;
        Profile.AllowUnverifiedServer = Profile.SuppressCertWarningsOverride == TriStateOverride.Enabled;

        _allowClose = true;
        Close(true);
    }

    private void BtnCancel_Click(object? sender, RoutedEventArgs e) => Close(false);
}
