using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;

namespace RDPVault;

public partial class SettingsWindow : Window
{
    private string _initialState = "";
    private bool _allowClose;

    public SettingsWindow()
    {
        InitializeComponent();
        Opened += (_, _) => _initialState = CaptureState();

        AddHandler(InputElement.PointerPressedEvent, (_, _) => SessionManager.Current.Touch(),
                   RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(InputElement.KeyDownEvent, (_, _) => SessionManager.Current.Touch(),
                   RoutingStrategies.Tunnel, handledEventsToo: true);

        var settings = SessionManager.Current.Payload?.Settings;
        var policy = SessionManager.Current.File?.Policy ?? new VaultPolicy();

        if (settings != null)
        {
            TxtLockMinutes.Text = settings.LockMinutes.ToString();
            ChkKillSessions.IsChecked = settings.KillSessionsOnUsbRemoval;
            ChkDeepSweep.IsChecked = settings.DeepSweep;
            ChkWarnBitLocker.IsChecked = settings.WarnIfDriveNotEncrypted;
            CmbSweepScope.SelectedIndex = settings.SweepScope == SweepScope.Everything ? 1 : 0;
            ChkSuppressCertWarnings.IsChecked = settings.SuppressCertWarnings;
            ChkDefaultFullScreen.IsChecked = settings.DefaultFullScreen;
            ChkDefaultMultiMon.IsChecked = settings.DefaultUseMultiMon;
            ChkDefaultAllowClipboard.IsChecked = settings.DefaultAllowClipboard;
            ChkAutoUpdate.IsChecked = settings.CheckForUpdatesAutomatically;
            ChkSuppressRdpFileWarning.IsChecked = settings.SuppressRdpFileWarning;
            CmbAfterConnect.SelectedIndex = Math.Clamp((int)settings.AfterConnect, 0, 2);
        }
        UpdateRdpWarningUI();

        string commit = string.IsNullOrEmpty(AppVersion.CurrentCommit) ? "" : $", build {AppVersion.CurrentCommit}";
        TxtAppVersion.Text = $"You have RDP Vault {AppVersion.Current}{commit} ({(AppPaths.IsInstalledRuntime ? "installed copy" : "portable copy")}).";
        ShowUpdateStatus();

        ChkSelfDestruct.IsChecked = policy.SelfDestructEnabled;
        TxtSelfDestructAttempts.Text = policy.MaxAttempts.ToString();
        TxtSelfDestructWindow.Text = policy.WindowMinutes.ToString();

        CmbSweepScope.SelectionChanged += (_, _) => UpdateScopeHint();
        UpdateScopeHint();
        UpdateHelloUI();
        UpdateRecoveryUI();
        UpdateSelfDestructNote();

        _ = CheckBitLockerAsync();
    }


    private string CaptureState() => string.Join("\u001f", new object?[]
    {
        TxtLockMinutes.Text, ChkKillSessions.IsChecked, ChkDeepSweep.IsChecked, ChkWarnBitLocker.IsChecked,
        CmbSweepScope.SelectedIndex, ChkSuppressCertWarnings.IsChecked, ChkDefaultFullScreen.IsChecked,
        ChkDefaultMultiMon.IsChecked, ChkDefaultAllowClipboard.IsChecked, ChkSelfDestruct.IsChecked,
        TxtSelfDestructAttempts.Text, TxtSelfDestructWindow.Text, ChkAutoUpdate.IsChecked,
        ChkSuppressRdpFileWarning.IsChecked, CmbAfterConnect.SelectedIndex
    });

    private void UpdateRdpWarningUI()
    {
        var state = RdpFileWarning.PolicyState();
        TxtRdpWarningStatus.Text = state switch
        {
            RdpFileWarningState.TurnedOff => "The Windows .rdp file warning is turned off on this PC.",
            RdpFileWarningState.Unknown => "RDP Vault could not read whether the Windows .rdp file warning is on.",
            _ => "Windows still shows its .rdp file warning on this PC. Use the button below to turn it off."
        };
        BtnRdpWarningPolicy.Content = state == RdpFileWarningState.TurnedOff
            ? "Turn the Windows warning back on"
            : "Turn off the warning on this PC";
    }

    private async void BtnRdpWarningPolicy_Click(object? sender, RoutedEventArgs e)
    {
        bool turnOff = RdpFileWarning.PolicyState() != RdpFileWarningState.TurnedOff;
        BtnRdpWarningPolicy.IsEnabled = false;
        try
        {
            string? error = await RdpFileWarning.SetPolicyElevatedAsync(turnOff);
            if (error != null)
                await Dialogs.MessageAsync(this, "Nothing was changed", error, isError: true);
        }
        finally
        {
            BtnRdpWarningPolicy.IsEnabled = true;
            UpdateRdpWarningUI();
        }
    }

    private void ShowUpdateStatus()
    {
        string last = UpdateCoordinator.LastCheckedLocal is { } t ? $" Last checked {t:t}." : "";
        TxtUpdateStatus.Text = UpdateCoordinator.Stage switch
        {
            UpdateStage.Checking => "Checking for updates...",
            UpdateStage.Downloading => "An update is downloading. Progress is shown on the main window.",
            UpdateStage.ReadyToInstall => "An update is downloaded. Install it from the bar on the main window.",
            UpdateStage.Available => UpdateCoordinator.Message + " Use the bar on the main window to update." + last,
            _ => string.IsNullOrEmpty(UpdateCoordinator.Message) ? "" : UpdateCoordinator.Message + last
        };
    }

    private async void BtnCheckUpdates_Click(object? sender, RoutedEventArgs e)
    {
        BtnCheckUpdates.IsEnabled = false;
        TxtUpdateStatus.Text = "Checking for updates...";
        try
        {
            await UpdateCoordinator.CheckAsync(manual: true);
        }
        finally
        {
            BtnCheckUpdates.IsEnabled = true;
            ShowUpdateStatus();
        }
    }

    private async void BtnWhatsNewThis_Click(object? sender, RoutedEventArgs e)
    {
        await Dialogs.MessageAsync(this, $"What's new in RDP Vault {AppVersion.Current}",
            ReleaseNotes.ForBundledVersion(AppVersion.Current) + "\n\nFull history: " + UpdateChecker.ReleasesPage);
    }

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

    private async Task ConfirmDiscardAsync()
    {
        bool discard = await Dialogs.ConfirmAsync(this, "Discard changes?",
            "You have changed settings that have not been saved.", confirmText: "Discard", danger: true);
        if (!discard) return;
        _allowClose = true;
        Close(false);
    }

    private void UpdateScopeHint()
    {
        TxtScopeHint.Text = CmbSweepScope.SelectedIndex == 1
            ? "Warning: this also erases Remote Desktop history for connections you made outside RDP Vault, plus the mstsc entries in Recent items, UserAssist and Prefetch. That cannot be undone."
            : "Only registry entries, Default.rdp, jump-list and Recent entries that mention a host stored in this vault are removed. Your own separate Remote Desktop history is left alone.";
    }

    private void UpdateRecoveryUI()
    {
        bool has = SessionManager.Current.HasRecoveryCode;
        TxtRecoveryStatus.Text = has
            ? "A Recovery Code exists for this vault. Generating a new one immediately invalidates the old one."
            : "This vault has NO Recovery Code. If you forget the master password, the contents are gone for good.";
        TxtRecoveryStatus.Foreground = has
            ? new SolidColorBrush(Color.Parse("#8A8A93"))
            : new SolidColorBrush(Color.Parse("#E8A030"));
        BtnRecoveryCode.Content = has ? "Replace Recovery Code" : "Create Recovery Code";
        UpdateSelfDestructNote();
    }

    private void UpdateHelloUI()
    {
        bool enrolled = SessionManager.Current.HelloSealAvailable();
        BtnToggleHello.Content = enrolled ? "Turn off quick unlock" : "Enable quick unlock";
        TxtHelloStatus.Text = enrolled
            ? "On for this PC and this Windows account."
            : "Not set up on this PC.";
        TxtHelloStatus.Foreground = new SolidColorBrush(Color.Parse(enrolled ? "#2FBF71" : "#8A8A93"));
    }

    private void UpdateSelfDestructNote()
    {
        bool armed = ChkSelfDestruct.IsChecked == true;
        bool hasRecovery = SessionManager.Current.HasRecoveryCode;

        TxtSelfDestructAttempts.IsEnabled = armed;
        TxtSelfDestructWindow.IsEnabled = armed;

        TxtSelfDestructNote.Text = !armed
            ? "Off. Wrong attempts are only slowed down - nothing is deleted."
            : hasRecovery
                ? "Armed. Keep your Recovery Code and a copy of the vault file somewhere safe."
                : "Armed WITHOUT a Recovery Code. Create one first - otherwise a run of typos deletes everything permanently.";
        TxtSelfDestructNote.Foreground = new SolidColorBrush(Color.Parse(
            !armed ? "#8A8A93" : hasRecovery ? "#E8A030" : "#E86060"));
    }

    private async Task CheckBitLockerAsync()
    {
        string? root = Path.GetPathRoot(SessionManager.Current.VaultPath);
        string drive = (root ?? "C:\\").TrimEnd('\\', '/');
        var status = await Task.Run(() => SecurityEnforcer.CheckDrive(drive));

        Dispatcher.UIThread.Post(() =>
        {
            TxtBitLockerStatus.Text = status switch
            {
                BitLockerStatus.Encrypted => $"{drive} is encrypted by BitLocker.",
                BitLockerStatus.NotEncrypted => $"{drive} is NOT encrypted. Anyone who takes this drive gets the vault file - only your master password stands in the way.",
                _ => $"Could not determine whether {drive} is encrypted (manage-bde was unavailable or its output was not recognised)."
            };
            TxtBitLockerStatus.Foreground = new SolidColorBrush(Color.Parse(
                status == BitLockerStatus.Encrypted ? "#2FBF71" :
                status == BitLockerStatus.NotEncrypted ? "#E8A030" : "#8A8A93"));
        });
    }


    private async void BtnChangePassword_Click(object? sender, RoutedEventArgs e)
    {
        SessionManager.Current.Touch();

        bool needOld = !SessionManager.Current.UnlockedViaRecovery;
        var result = await Dialogs.ChangePasswordAsync(this, needOld);
        if (result == null) return;

        try
        {
            await SessionManager.Current.RunWriterAsync(() => SessionManager.Current.ChangePassword(
                needOld ? result.Value.Old : null, result.Value.New));
            UpdateHelloUI();
            await Dialogs.MessageAsync(this, "Password changed",
                "Your master password has been changed. Windows Hello quick unlock was switched off on every PC and must be set up again.");
        }
        catch (Exception ex)
        {
            await Dialogs.MessageAsync(this, "Password not changed", ex.Message, isError: true);
        }
    }

    private async void BtnRecoveryCode_Click(object? sender, RoutedEventArgs e)
    {
        SessionManager.Current.Touch();

        if (SessionManager.Current.HasRecoveryCode)
        {
            bool go = await Dialogs.ConfirmAsync(this, "Replace the Recovery Code?",
                "The code you have written down now will stop working immediately. Only the new one will open this vault.",
                confirmText: "Generate a new code", danger: true);
            if (!go) return;
        }

        try
        {
            string code = await SessionManager.Current.RunWriterAsync(() => SessionManager.Current.RegenerateRecoveryCode());
            if (await Dialogs.ShowRecoveryCodeAsync(this, code))
                await SessionManager.Current.AcknowledgeRecoveryCodeAsync();
            UpdateRecoveryUI();
        }
        catch (Exception ex)
        {
            await Dialogs.MessageAsync(this, "Could not create a Recovery Code", ex.Message, isError: true);
        }
    }

    private async void BtnToggleHello_Click(object? sender, RoutedEventArgs e)
    {
        BtnToggleHello.IsEnabled = false;
        SessionManager.Current.Touch();

        SystemPromptFocus.SetOwner(TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
        Activate();

        try
        {
            if (SessionManager.Current.HelloSealAvailable())
            {
                await SessionManager.Current.RunWriterAsync(SessionManager.Current.DisableHelloSeal);
            }
            else
            {
                var result = await SessionManager.Current.EnableHelloSealAsync();
                if (result != HelloEnrollResult.Success)
                {
                    string message = result switch
                    {
                        HelloEnrollResult.Cancelled => "Windows Hello was cancelled, so nothing was changed.",
                        HelloEnrollResult.NotSupported => "This PC does not offer Windows Hello with a hardware-backed key.",
                        HelloEnrollResult.SignatureNotReproducible =>
                            "This PC's Windows Hello key does not produce a repeatable signature, so it cannot be used to unlock the vault. " +
                            "Quick unlock has been left off; your master password still works normally.",
                        _ => "Quick unlock could not be enabled."
                    };
                    await Dialogs.MessageAsync(this, "Quick unlock not enabled", message,
                        isError: result == HelloEnrollResult.SignatureNotReproducible);
                    return;
                }
            }
            UpdateHelloUI();
        }
        catch (Exception ex)
        {
            await Dialogs.MessageAsync(this, "Quick unlock error", ex.Message, isError: true);
        }
        finally
        {
            BtnToggleHello.IsEnabled = true;
        }
    }

    private async void ChkSelfDestruct_Click(object? sender, RoutedEventArgs e)
    {
        if (ChkSelfDestruct.IsChecked != true) { UpdateSelfDestructNote(); return; }

        if (!SessionManager.Current.HasRecoveryCode)
        {
            ChkSelfDestruct.IsChecked = false;
            UpdateSelfDestructNote();
            await Dialogs.MessageAsync(this, "Create a Recovery Code first",
                "Self-destruct permanently erases the vault. Arming it without a Recovery Code means one bad week of typos could destroy every credential you have. " +
                "Create a Recovery Code, then try again.", isError: true);
            return;
        }

        bool go = await Dialogs.ConfirmAsync(this, "Arm self-destruct?",
            "If the wrong password is entered too many times inside the counting window, this vault file will be overwritten and deleted. " +
            "There is no undo and no support line. Type ERASE to confirm.",
            confirmText: "Arm self-destruct", danger: true, typeToConfirm: "ERASE");

        ChkSelfDestruct.IsChecked = go;
        UpdateSelfDestructNote();
    }

    private async void BtnSave_Click(object? sender, RoutedEventArgs e)
    {
        var settings = SessionManager.Current.Payload?.Settings;
        var file = SessionManager.Current.File;
        if (settings == null || file == null) { _allowClose = true; Close(false); return; }

        if (!int.TryParse((TxtLockMinutes.Text ?? "").Trim(), out int lockMinutes) ||
            lockMinutes < 0 || lockMinutes > 1440)
        {
            TabSettings.SelectedIndex = 0;
            TxtLockMinutes.Focus();
            ShowError("Auto-lock must be a whole number of minutes between 1 and 1440, or 0 to never auto-lock.");
            return;
        }

        int attempts = file.Policy.MaxAttempts;
        int window = file.Policy.WindowMinutes;
        bool armed = ChkSelfDestruct.IsChecked == true;

        if (armed)
        {
            if (!int.TryParse((TxtSelfDestructAttempts.Text ?? "").Trim(), out attempts) ||
                attempts < 5 || attempts > 500)
            {
                TabSettings.SelectedIndex = 0;
                TxtSelfDestructAttempts.Focus();
                ShowError("Self-destruct needs an attempt limit between 5 and 500.");
                return;
            }
            if (!int.TryParse((TxtSelfDestructWindow.Text ?? "").Trim(), out window) ||
                window < 1 || window > 10080)
            {
                TabSettings.SelectedIndex = 0;
                TxtSelfDestructWindow.Focus();
                ShowError("The counting window must be between 1 and 10080 minutes (7 days).");
                return;
            }
        }

        var payload = SessionManager.Current.Payload!;
        var previousSettings = settings.Clone();
        var previousPolicy = file.Policy.Clone();
        bool suppressRdpFileWarning = ChkSuppressRdpFileWarning.IsChecked == true;
        var afterConnect = (AfterConnectAction)Math.Clamp(CmbAfterConnect.SelectedIndex, 0, 2);

        string? error = await SessionManager.Current.SaveAsync(() =>
        {
            settings.LockMinutes = lockMinutes;
            settings.KillSessionsOnUsbRemoval = ChkKillSessions.IsChecked == true;
            settings.DeepSweep = ChkDeepSweep.IsChecked == true;
            settings.WarnIfDriveNotEncrypted = ChkWarnBitLocker.IsChecked == true;
            settings.SweepScope = CmbSweepScope.SelectedIndex == 1 ? SweepScope.Everything : SweepScope.OwnHostsOnly;
            settings.SuppressCertWarnings = ChkSuppressCertWarnings.IsChecked == true;
            settings.DefaultFullScreen = ChkDefaultFullScreen.IsChecked == true;
            settings.DefaultUseMultiMon = ChkDefaultMultiMon.IsChecked == true;
            settings.DefaultAllowClipboard = ChkDefaultAllowClipboard.IsChecked == true;
            settings.CheckForUpdatesAutomatically = ChkAutoUpdate.IsChecked == true;

            file.Policy.SelfDestructEnabled = armed;
            file.Policy.MaxAttempts = attempts;
            file.Policy.WindowMinutes = window;
            settings.SuppressRdpFileWarning = suppressRdpFileWarning;
            settings.AfterConnect = afterConnect;
        }, () =>
        {
            payload.Settings = previousSettings;
            file.Policy = previousPolicy;
        });

        if (error != null)
        {
            await Dialogs.MessageAsync(this, "Settings were not saved", error, isError: true);
            return;
        }
        _allowClose = true;
        Close(true);
    }

    private void ShowError(string message)
    {
        TxtError.Text = message;
        TxtError.IsVisible = true;
    }

    private void BtnCancel_Click(object? sender, RoutedEventArgs e) => Close(false);
}
