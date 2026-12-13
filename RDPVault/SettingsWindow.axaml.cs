using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace RDPVault;

public partial class SettingsWindow : Window
{
    private static readonly int[] LockChoices = { 1, 5, 15, 30, 60, 120, 240, 0 };
    private static readonly string[] ResolutionChoices = { "1920x1080", "2560x1440", "3840x2160", "1440x900", "1280x720" };
    private static int? _lastTab;
    private static Size? _lastSize;
    private static PixelPoint? _lastPosition;

    private string _initialState = "";
    private bool _allowClose;
    private int? _customLockMinutes;
    private string? _customResolution;

    public SettingsWindow()
    {
        InitializeComponent();
        Opened += (_, _) => _initialState = CaptureState();

        AddHandler(InputElement.PointerPressedEvent, (_, _) => SessionManager.Current.Touch(),
                   RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(InputElement.KeyDownEvent, (_, _) => SessionManager.Current.Touch(),
                   RoutingStrategies.Tunnel, handledEventsToo: true);

        if (_lastSize is { } size)
        {
            Width = Math.Max(MinWidth, size.Width);
            Height = Math.Max(MinHeight, size.Height);
        }
        if (_lastPosition is { } pos && Screens.ScreenFromPoint(pos) != null)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = pos;
        }
        if (_lastTab is { } tab) TabSettings.SelectedIndex = Math.Clamp(tab, 0, TabSettings.ItemCount - 1);

        var settings = SessionManager.Current.Payload?.Settings ?? new VaultSettings();
        var policy = SessionManager.Current.File?.Policy ?? new VaultPolicy();
        LoadControls(settings, policy);

        bool portable = !AppPaths.IsInstalledRuntime;
        ChkKillSessions.IsEnabled = portable;
        TxtKillSessionsNote.IsVisible = !portable;

        string commit = string.IsNullOrEmpty(AppVersion.CurrentCommit) ? "" : $", build {AppVersion.CurrentCommit}";
        TxtAppVersion.Text = $"You have RDP Vault {AppVersion.Current}{commit} ({(portable ? "portable copy" : "installed copy")}).";
        ShowUpdateStatus();
        UpdateRdpWarningUI();

        CmbSweepScope.SelectionChanged += (_, _) => UpdateScopeHint();
        ChkDefaultFullScreen.IsCheckedChanged += (_, _) => UpdateDisplayDependencies();
        NumSelfDestructAttempts.ValueChanged += (_, _) => TxtSelfDestructError.IsVisible = false;
        NumSelfDestructWindow.ValueChanged += (_, _) => TxtSelfDestructError.IsVisible = false;

        UpdateHelloUI();
        UpdateRecoveryUI();

        _ = CheckBitLockerAsync();
    }

    private void LoadControls(VaultSettings settings, VaultPolicy policy)
    {
        SelectLockMinutes(settings.LockMinutes);
        ChkKillSessions.IsChecked = settings.KillSessionsOnUsbRemoval;
        ChkDeepSweep.IsChecked = settings.DeepSweep;
        ChkWarnBitLocker.IsChecked = settings.WarnIfDriveNotEncrypted;
        CmbSweepScope.SelectedIndex = settings.SweepScope == SweepScope.Everything ? 1 : 0;
        ChkSuppressCertWarnings.IsChecked = settings.SuppressCertWarnings;
        ChkDefaultFullScreen.IsChecked = settings.DefaultFullScreen;
        ChkDefaultMultiMon.IsChecked = settings.DefaultUseMultiMon;
        SelectResolution(settings.DefaultResolution);
        ChkDefaultSmartSizing.IsChecked = settings.DefaultSmartSizing;
        ChkDefaultAllowClipboard.IsChecked = settings.DefaultAllowClipboard;
        ChkAutoUpdate.IsChecked = settings.CheckForUpdatesAutomatically;
        CmbAfterConnect.SelectedIndex = Math.Clamp((int)settings.AfterConnect, 0, 2);

        ChkSelfDestruct.IsChecked = policy.SelfDestructEnabled;
        NumSelfDestructAttempts.Value = policy.MaxAttempts;
        NumSelfDestructWindow.Value = policy.WindowMinutes;
        TxtSelfDestructError.IsVisible = false;

        UpdateScopeHint();
        UpdateDisplayDependencies();
        UpdateSelfDestructNote();
    }

    private void SelectLockMinutes(int minutes)
    {
        while (CmbLockMinutes.ItemCount > LockChoices.Length)
            CmbLockMinutes.Items.RemoveAt(CmbLockMinutes.ItemCount - 1);
        _customLockMinutes = null;
        int index = Array.IndexOf(LockChoices, Math.Max(0, minutes));
        if (index < 0)
        {
            _customLockMinutes = minutes;
            CmbLockMinutes.Items.Add(new ComboBoxItem { Content = $"Custom ({minutes} minutes)" });
            index = LockChoices.Length;
        }
        CmbLockMinutes.SelectedIndex = index;
    }

    private int SelectedLockMinutes() =>
        CmbLockMinutes.SelectedIndex >= 0 && CmbLockMinutes.SelectedIndex < LockChoices.Length
            ? LockChoices[CmbLockMinutes.SelectedIndex]
            : _customLockMinutes ?? 60;

    private void SelectResolution(string? preset)
    {
        while (CmbDefaultResolution.ItemCount > ResolutionChoices.Length)
            CmbDefaultResolution.Items.RemoveAt(CmbDefaultResolution.ItemCount - 1);
        _customResolution = null;
        string value = string.IsNullOrWhiteSpace(preset) ? "1920x1080" : preset.Trim();
        int index = Array.FindIndex(ResolutionChoices, r => string.Equals(r, value, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            _customResolution = value;
            bool device = value.Equals("Device", StringComparison.OrdinalIgnoreCase) ||
                          value.Equals("Match Device", StringComparison.OrdinalIgnoreCase);
            CmbDefaultResolution.Items.Add(new ComboBoxItem { Content = device ? "Phone screen size (set on Android)" : $"{value} (set elsewhere)" });
            index = ResolutionChoices.Length;
        }
        CmbDefaultResolution.SelectedIndex = index;
    }

    private string SelectedResolution() =>
        CmbDefaultResolution.SelectedIndex >= 0 && CmbDefaultResolution.SelectedIndex < ResolutionChoices.Length
            ? ResolutionChoices[CmbDefaultResolution.SelectedIndex]
            : _customResolution ?? "1920x1080";

    private void UpdateDisplayDependencies()
    {
        bool fullScreen = ChkDefaultFullScreen.IsChecked == true;
        CmbDefaultResolution.IsEnabled = !fullScreen;
        ChkDefaultSmartSizing.IsEnabled = !fullScreen;
        ChkDefaultMultiMon.IsEnabled = fullScreen;
    }

    private string CaptureState() => string.Join("\u001f", new object?[]
    {
        SelectedLockMinutes(), ChkKillSessions.IsChecked, ChkDeepSweep.IsChecked, ChkWarnBitLocker.IsChecked,
        CmbSweepScope.SelectedIndex, ChkSuppressCertWarnings.IsChecked, ChkDefaultFullScreen.IsChecked,
        ChkDefaultMultiMon.IsChecked, SelectedResolution(), ChkDefaultSmartSizing.IsChecked,
        ChkDefaultAllowClipboard.IsChecked, ChkSelfDestruct.IsChecked,
        NumSelfDestructAttempts.Value, NumSelfDestructWindow.Value, ChkAutoUpdate.IsChecked, CmbAfterConnect.SelectedIndex
    });

    private async void BtnRestoreDefaults_Click(object? sender, RoutedEventArgs e)
    {
        bool go = await Dialogs.ConfirmAsync(this, "Restore default settings?",
            "Every option on these tabs goes back to how RDP Vault ships. Nothing is stored until you press Save. " +
            "Your password, Recovery Code, Windows Hello and the Windows warning switch are not changed.",
            confirmText: "Restore defaults");
        if (!go) return;
        var defaults = new VaultSettings { DefaultAllowClipboard = false };
        LoadControls(defaults, new VaultPolicy());
    }

    private async void BtnBackupVault_Click(object? sender, RoutedEventArgs e)
    {
        SessionManager.Current.Touch();
        BtnBackupVault.IsEnabled = false;
        try
        {
            var target = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Back up the vault",
                SuggestedFileName = $"rdp_vault_backup_{DateTime.Now:yyyyMMdd_HHmm}.rdpv",
                DefaultExtension = "rdpv",
                ShowOverwritePrompt = true,
                FileTypeChoices = new[] { new FilePickerFileType("RDP Vault backup") { Patterns = new[] { "*.rdpv" } } }
            });
            if (target == null) return;

            string path = SessionManager.Current.VaultPath;
            byte[] data = await SessionManager.Current.RunWriterAsync(() => File.ReadAllBytes(path));
            VaultValidation.Read(data);
            await using (var stream = await target.OpenWriteAsync())
            {
                stream.SetLength(0);
                await stream.WriteAsync(data);
            }
            ShowBackupStatus($"Backup saved as {target.Name}.", ok: true);
        }
        catch (Exception ex)
        {
            ShowBackupStatus("Backup NOT saved: " + ex.Message, ok: false);
        }
        finally
        {
            BtnBackupVault.IsEnabled = true;
        }
    }

    private async void BtnRestoreVault_Click(object? sender, RoutedEventArgs e)
    {
        SessionManager.Current.Touch();
        TxtRestoreStatus.IsVisible = false;
        BtnRestoreVault.IsEnabled = false;
        bool written = false;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose the vault backup to restore",
                AllowMultiple = false,
                FileTypeFilter = new[] { new FilePickerFileType("RDP Vault backup") { Patterns = new[] { "*.rdpv" } } }
            });
            if (files.Count == 0) return;

            byte[] data;
            await using (var stream = await files[0].OpenReadAsync())
            {
                if (stream.CanSeek && stream.Length > VaultValidation.MaxFileBytes)
                    throw new InvalidDataException("This file is too big to be an RDP Vault backup.");
                using var buffer = new MemoryStream();
                await stream.CopyToAsync(buffer);
                data = buffer.ToArray();
            }
            VaultFile backup = VaultValidation.Read(data);

            string? password = await Dialogs.AskPasswordAsync(this, "Unlock the backup",
                "Type the master password that was in use when this backup was made.",
                "Backup master password", "Check backup");
            if (password == null) return;

            int found;
            try
            {
                var (master, payload) = await Task.Run(() => VaultCrypto.Open(backup, password));
                found = payload.Profiles.Count;
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(master);
                payload.ClearSensitiveMemory();
            }
            catch (WrongPasswordException)
            {
                ShowRestoreStatus("Wrong password for this backup. Nothing was changed.");
                return;
            }

            int current = SessionManager.Current.Payload?.Profiles.Count ?? 0;
            bool go = await Dialogs.ConfirmAsync(this, "Replace this vault with the backup?",
                $"The backup holds {found} connection{(found == 1 ? "" : "s")}. It replaces the {current} connection{(current == 1 ? "" : "s")} " +
                "and all settings in this vault. A copy of the current vault is kept next to it as .before-restore. " +
                "The vault then locks; unlock it with the backup's master password.",
                confirmText: "Restore", danger: true, typeToConfirm: "RESTORE");
            if (!go) return;

            string path = SessionManager.Current.VaultPath;
            await SessionManager.Current.RunWriterAsync(() => SessionManager.Current.ReplaceVault(() =>
            {
                if (File.Exists(path)) File.Copy(path, path + AppPaths.BeforeRestoreSuffix, overwrite: true);
                VaultCrypto.WriteBytesAtomic(data, path, keepBackup: true);
            }));
            written = true;

            await Dialogs.MessageAsync(this, "Backup restored",
                "The vault locks now. Unlock it with the backup's master password.");
            _allowClose = true;
            SessionManager.Current.Lock(killSessions: false);
            SessionManager.Current.LoadFile();
        }
        catch (Exception ex)
        {
            ShowRestoreStatus(written
                ? "The backup was restored, but the vault could not lock cleanly: " + ex.Message
                : "Restore failed. Nothing was changed: " + ex.Message);
        }
        finally
        {
            BtnRestoreVault.IsEnabled = true;
        }
    }

    private void ShowRestoreStatus(string text)
    {
        TabSettings.SelectedIndex = 0;
        TxtRestoreStatus.Text = text;
        TxtRestoreStatus.IsVisible = true;
    }

    private void ShowBackupStatus(string text, bool ok)
    {
        TxtBackupStatus.Text = text;
        TxtBackupStatus.Foreground = UiPalette.Get(ok ? "OkBrush" : "ErrorTextBrush");
        TxtBackupStatus.IsVisible = true;
    }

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
            string? error = await RdpFileWarning.SetPolicyElevatedAsync(turnOff, TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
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
        _lastTab = TabSettings.SelectedIndex;
        if (WindowState == WindowState.Normal)
        {
            _lastSize = ClientSize;
            _lastPosition = Position;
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
            ? "Also erases your other Remote Desktop history. Cannot be undone."
            : "Erases only history for PCs in this vault.";
    }

    private void UpdateRecoveryUI()
    {
        bool has = SessionManager.Current.HasRecoveryCode;
        TxtRecoveryStatus.Text = has
            ? "A Recovery Code exists for this vault. Generating a new one immediately invalidates the old one."
            : "This vault has NO Recovery Code. If you forget the master password, the contents are gone for good.";
        TxtRecoveryStatus.Foreground = has
            ? UiPalette.Get("DimTextBrush")
            : UiPalette.Get("WarnBrush");
        BtnRecoveryCode.Content = has ? "Replace Recovery Code" : "Create Recovery Code";
        UpdateSelfDestructNote();
    }

    private void UpdateHelloUI()
    {
        bool enrolled = SessionManager.Current.HelloSealAvailable();
        BtnToggleHello.Content = enrolled ? "Turn off quick unlock" : "Turn on quick unlock";
        TxtHelloStatus.Text = enrolled
            ? "On for this PC and this Windows account."
            : "Not set up on this PC.";
        TxtHelloStatus.Foreground = UiPalette.Get(enrolled ? "OkBrush" : "DimTextBrush");
    }

    private void UpdateSelfDestructNote()
    {
        bool armed = ChkSelfDestruct.IsChecked == true;
        bool hasRecovery = SessionManager.Current.HasRecoveryCode;

        NumSelfDestructAttempts.IsEnabled = armed;
        NumSelfDestructWindow.IsEnabled = armed;

        TxtSelfDestructNote.Text = !armed
            ? "Off. Wrong attempts are only slowed down - nothing is deleted."
            : hasRecovery
                ? "Armed. Keep your Recovery Code and a copy of the vault file somewhere safe."
                : "Armed WITHOUT a Recovery Code. Create one first - otherwise a run of typos deletes everything permanently.";
        TxtSelfDestructNote.Foreground = UiPalette.Get(!armed ? "DimTextBrush" : hasRecovery ? "WarnBrush" : "ErrorTextBrush");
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
            TxtBitLockerStatus.Foreground = UiPalette.Get(
                status == BitLockerStatus.Encrypted ? "OkBrush" :
                status == BitLockerStatus.NotEncrypted ? "WarnBrush" : "DimTextBrush");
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

        int lockMinutes = SelectedLockMinutes();
        string resolution = SelectedResolution();

        int attempts = file.Policy.MaxAttempts;
        int window = file.Policy.WindowMinutes;
        bool armed = ChkSelfDestruct.IsChecked == true;

        if (armed)
        {
            if (NumSelfDestructAttempts.Value is not { } a || a < 5 || a > 500 || a != decimal.Truncate(a))
            {
                ShowSelfDestructError(NumSelfDestructAttempts, "Wrong tries allowed must be a whole number from 5 to 500.");
                return;
            }
            if (NumSelfDestructWindow.Value is not { } w || w < 1 || w > 10080 || w != decimal.Truncate(w))
            {
                ShowSelfDestructError(NumSelfDestructWindow, "Minutes must be a whole number from 1 to 10080 (7 days).");
                return;
            }
            attempts = (int)a;
            window = (int)w;
        }

        var payload = SessionManager.Current.Payload!;
        var previousSettings = settings.Clone();
        var previousPolicy = file.Policy.Clone();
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
            settings.ApplyDefaultResolution(resolution);
            settings.DefaultSmartSizing = ChkDefaultSmartSizing.IsChecked == true;
            settings.DefaultAllowClipboard = ChkDefaultAllowClipboard.IsChecked == true;
            settings.CheckForUpdatesAutomatically = ChkAutoUpdate.IsChecked == true;

            file.Policy.SelfDestructEnabled = armed;
            file.Policy.MaxAttempts = attempts;
            file.Policy.WindowMinutes = window;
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

    private void ShowSelfDestructError(Control field, string message)
    {
        TabSettings.SelectedIndex = 0;
        TxtSelfDestructError.Text = message;
        TxtSelfDestructError.IsVisible = true;
        field.Focus();
    }

    private void BtnCancel_Click(object? sender, RoutedEventArgs e) => Close(false);
}
