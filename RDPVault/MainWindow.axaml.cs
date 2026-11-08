using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Threading;
using System;
using System.Threading.Tasks;

namespace RDPVault;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _uiTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _busy;
    private bool _closing;
    private System.Threading.CancellationTokenSource? _connectCts;
    private RdpProfile? _failedProfile;
    private bool _failedFromShortcut;
    private bool _showingRecoveryDialog;
    private bool _inCooldown;
    // How long a gateway / shortcut launch watches mstsc for an early exit (no target socket to probe).
    private const int StartupWatchSeconds = 10;

    private static readonly Avalonia.Media.IBrush StatusBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#D0E2FF"));
    private static readonly Avalonia.Media.IBrush StatusErrorBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#FF6B6B"));

    public MainWindow()
    {
        InitializeComponent();

        var mgr = SessionManager.Current;
        mgr.Locked += OnLocked;
        mgr.Unlocked += OnUnlocked;
        mgr.ShowRequested += OnShowRequested;
        mgr.UsbRemoved += OnUsbRemoved;
        mgr.VaultDestroyed += OnVaultDestroyed;
        mgr.Notice += SetStatus;
        mgr.LaunchRequested += async (p, fromShortcut) =>
        {
            if (!fromShortcut)
            {
                BringToForeground();
            }
            await ValidateAndLaunchProfileAsync(p, fromShortcut);
        };

        RdpLauncher.SessionStarted += name => Dispatcher.UIThread.Post(() => SetStatus($"Connecting to {name}..."));
        RdpLauncher.SessionEnded += status => Dispatcher.UIThread.Post(() => SetStatus(status));
        RdpLauncher.LaunchFailed += msg => Dispatcher.UIThread.Post(() => SetStatus(msg, isError: true));
        RdpLauncher.LaunchCancelled += msg => Dispatcher.UIThread.Post(() => SetStatus(msg));

        TxtSearch.TextChanged += (_, _) => RefreshProfiles();

        // Enter or double-click on a selected profile card connects (card buttons handle their own clicks).
        LstProfiles.DoubleTapped += (_, e) =>
        {
            if (e.Source is Avalonia.Visual v && Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<Button>(v, includeSelf: true) != null) return;
            ConnectSelectedProfile();
        };
        LstProfiles.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            ConnectSelectedProfile();
        };

        AddHandler(InputElement.PointerPressedEvent, (_, _) => SessionManager.Current.Touch(),
                   RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(InputElement.KeyDownEvent, (_, _) => SessionManager.Current.Touch(),
                   RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(InputElement.KeyDownEvent, OnOverlayKeyDown, RoutingStrategies.Tunnel);

        _uiTimer.Tick += (_, _) =>
        {
            UpdateIdleReadout();
            UpdateCooldown();
        };
        _uiTimer.Start();

        UpdateUIState();

        Loaded += async (_, _) =>
        {
            var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            SystemPromptFocus.SetOwner(handle);
            BringToForeground();

            await Task.Delay(300);
            if (SessionManager.Current.VaultExists && SessionManager.Current.HelloSealAvailable())
            {
                BtnHello.IsVisible = true;
                await AttemptHelloUnlockAsync();
            }
        };
    }

    public void BringToForeground()
    {
        Dispatcher.UIThread.Post(() =>
        {
            _closing = false;
            RdpLauncher.SessionEnded -= CheckExitOnAllSessionsEnded;
            _uiTimer.Start();
            UpdateIdleReadout();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Show();
            Activate();
            Topmost = true;
            Topmost = false;
            Focus();
            var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (handle != IntPtr.Zero)
            {
                SystemPromptFocus.ActivateWindow(handle);
            }
        });
    }


    private void UpdateUIState()
    {
        var mgr = SessionManager.Current;
        bool unlocked = mgr.IsUnlocked;
        bool vaultExists = mgr.VaultExists;

        LockedPanel.IsVisible = !unlocked;
        MainPanel.IsVisible = unlocked;

        if (!unlocked)
        {
            PnlUnlock.IsVisible = vaultExists;
            PnlFirstRun.IsVisible = !vaultExists;
            TxtLockSubtitle.Text = vaultExists
                ? "Enter your master password."
                : "Welcome to RDP Vault.";
            TxtPassword.Text = "";
            TxtLockError.IsVisible = false;
            TxtLockStatus.IsVisible = false;
            ProgUnlock.IsVisible = false;
            BtnHello.IsVisible = vaultExists && mgr.HelloSealAvailable();
            BtnRecovery.IsVisible = vaultExists;
            if (vaultExists) TxtPassword.Focus();
            UpdateCooldown(force: true);
        }
        else
        {
            RefreshProfiles();
            ShowWarning(null);
        }
    }

    private void ConnectSelectedProfile()
    {
        if (_busy || OverlayLaunch.IsVisible) return;
        if (LstProfiles.SelectedItem is RdpProfile p) _ = ValidateAndLaunchProfileAsync(p);
    }

    private void RefreshProfiles()
    {
        var profiles = SessionManager.Current.Payload?.Profiles;
        if (profiles == null) return;

        string query = (TxtSearch?.Text ?? "").Trim();
        var filtered = string.IsNullOrEmpty(query)
            ? profiles
            : profiles.Where(p =>
                (p.Name ?? "").Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (p.Host ?? "").Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (p.Username ?? "").Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (p.Notes ?? "").Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        LstProfiles.ItemsSource = null;
        LstProfiles.ItemsSource = filtered;
        LstProfiles.IsVisible = filtered.Count > 0;
        TxtEmpty.IsVisible = filtered.Count == 0;

        if (string.IsNullOrEmpty(query))
        {
            TxtEmpty.Text = "No profiles yet. Use \"Add Profile\" to store your first connection.";
            TxtCount.Text = $"{profiles.Count} profile{(profiles.Count != 1 ? "s" : "")}";
        }
        else
        {
            TxtEmpty.Text = $"No profiles matching \"{query}\".";
            TxtCount.Text = $"{filtered.Count} of {profiles.Count} profile{(profiles.Count != 1 ? "s" : "")}";
        }
    }

    private void SetStatus(string text) => SetStatus(text, isError: false);

    private void SetStatus(string text, bool isError)
    {
        TxtStatus.Text = text;
        TxtStatus.Foreground = isError ? StatusErrorBrush : StatusBrush;
        ToolTip.SetTip(TxtStatus, string.IsNullOrEmpty(text) ? null : text);
    }

    private void ShowWarning(string? text)
    {
        WarnBar.IsVisible = !string.IsNullOrEmpty(text);
        TxtWarn.Text = text ?? "";
    }

    private void BtnDismissWarn_Click(object? sender, RoutedEventArgs e)
    {
        WarnBar.IsVisible = false;
    }

    private void UpdateIdleReadout()
    {
        var mgr = SessionManager.Current;
        if (!mgr.IsUnlocked) { TxtIdle.Text = ""; return; }

        int live = RdpLauncher.LiveCount();
        string sessions = live > 0 ? $"{live} session{(live != 1 ? "s" : "")} open  ·  " : "";
        if (mgr.AutoLockDisabled)
        {
            TxtIdle.Text = $"{sessions}auto-lock off";
            return;
        }
        TimeSpan left = mgr.IdleRemaining();
        TxtIdle.Text = $"{sessions}locks in {(int)left.TotalMinutes:00}:{left.Seconds:00}";
    }

    private void OnLocked() => Dispatcher.UIThread.Post(() =>
    {
        // Editors, Settings and dialogs hold decrypted vault data; they must not outlive the lock,
        // and the user must be told that whatever was open in them was not saved.
        _connectCts?.Cancel();
        HideLaunchOverlay();
        _busy = false;
        bool hadOpenWindows = false;
        foreach (var owned in OwnedWindows.ToList())
        {
            hadOpenWindows = true;
            owned.Close();
        }

        UpdateUIState();
        SetStatus("Vault locked.");
        if (hadOpenWindows)
        {
            TxtLockStatus.Text = "The vault locked while a window was open. Unsaved changes in it were discarded.";
            TxtLockStatus.IsVisible = true;
        }
    });
    private void OnUnlocked() => Dispatcher.UIThread.Post(() =>
    {
        UpdateUIState();
        SetStatus("Vault unlocked.");
        _ = ShowPendingRecoveryCodeIfAnyAsync();
    });

    private async Task ShowPendingRecoveryCodeIfAnyAsync()
    {
        if (_showingRecoveryDialog) return;
        string? pending = SessionManager.Current.Payload?.PendingRecoveryCode;
        if (string.IsNullOrWhiteSpace(pending) || !SessionManager.Current.IsUnlocked) return;
        _showingRecoveryDialog = true;
        try
        {
            string formatted = RecoveryCode.Format(pending);
            if (await Dialogs.ShowRecoveryCodeAsync(this, formatted))
                SessionManager.Current.AcknowledgeRecoveryCode();
        }
        finally
        {
            _showingRecoveryDialog = false;
        }
    }

    private void OnShowRequested() => Dispatcher.UIThread.Post(() =>
    {
        BringToForeground();
    });

    private void OnUsbRemoved() => Dispatcher.UIThread.Post(() =>
        SetStatus("The drive holding RDP Vault was removed. Locking and closing."));

    private void OnVaultDestroyed() => Dispatcher.UIThread.Post(async () =>
    {
        await Dialogs.MessageAsync(this, "Vault destroyed",
            "Self-destruct was armed and the failed-attempt limit was reached. The vault file has been erased. " +
            "Restore a copy from your backups if you have one.", isError: true);
        UpdateUIState();
    });


    private void BtnUnlock_Click(object? sender, RoutedEventArgs e) => _ = SubmitPasswordAsync();

    private void TxtPassword_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) _ = SubmitPasswordAsync();
    }

    private async Task SubmitPasswordAsync()
    {
        if (_busy) return;
        var mgr = SessionManager.Current;

        if (!mgr.VaultExists)
        {
            await CreateVaultFlowAsync();
            return;
        }

        string pwd = TxtPassword.Text ?? "";
        if (pwd.Length == 0) return;

        SetBusy(true, "Unlocking...");
        try
        {
            await Task.Run(() => mgr.UnlockWithPassword(pwd));
            UpdateUIState();
        }
        catch (Exception ex)
        {
            ShowLockError(ex.Message);
        }
        finally
        {
            SetBusy(false, null);
            TxtPassword.Text = "";
            if (!mgr.IsUnlocked) TxtPassword.Focus();
            UpdateCooldown(force: true);
        }
    }

    private async void BtnCreateVault_Click(object? sender, RoutedEventArgs e) => await CreateVaultFlowAsync();

    private async Task CreateVaultFlowAsync()
    {
        string? password = await Dialogs.CreateVaultAsync(this);
        if (string.IsNullOrEmpty(password)) return;

        SetBusy(true, "Creating your vault...");
        _showingRecoveryDialog = true;
        string recoveryCode;
        try
        {
            // New vaults deny clipboard redirection by default on BOTH platforms (Android writes the same);
            // the VaultSettings property default stays true only so older vaults without the field keep
            // the behaviour they had. The user turns it on in Settings or per profile.
            var payload = new VaultPayload();
            payload.Settings.DefaultAllowClipboard = false;
            recoveryCode = await Task.Run(() => { try { return SessionManager.Current.CreateNew(password, payload); } catch { _showingRecoveryDialog = false; throw; } });
        }
        catch (Exception ex)
        {
            SetBusy(false, null);
            ShowLockError(ex.Message);
            return;
        }
        SetBusy(false, null);

        _showingRecoveryDialog = true;
        try
        {
            if (await Dialogs.ShowRecoveryCodeAsync(this, recoveryCode))
                SessionManager.Current.AcknowledgeRecoveryCode();
        }
        finally
        {
            _showingRecoveryDialog = false;
        }
        UpdateUIState();
    }

    private async void BtnRecovery_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy) return;
        string? code = await Dialogs.AskRecoveryCodeAsync(this);
        if (string.IsNullOrWhiteSpace(code)) return;

        SetBusy(true, "Checking your Recovery Code...");
        // Owns the recovery dialogs for this whole flow: OnUnlocked must not open the pending-code
        // dialog on top of the password-reset flow below; it is shown here, first, instead.
        _showingRecoveryDialog = true;
        try
        {
            bool ok = await Task.Run(() => SessionManager.Current.UnlockWithRecoveryCode(code));
            if (!ok) { ShowLockError("That Recovery Code did not work."); return; }

            UpdateUIState();
            SetBusy(false, null);

            string? pending = SessionManager.Current.Payload?.PendingRecoveryCode;
            if (!string.IsNullOrWhiteSpace(pending) && SessionManager.Current.IsUnlocked &&
                await Dialogs.ShowRecoveryCodeAsync(this, RecoveryCode.Format(pending)))
                SessionManager.Current.AcknowledgeRecoveryCode();

            _showingRecoveryDialog = false;
            if (!SessionManager.Current.IsUnlocked) return;
            await OfferPasswordResetAfterRecoveryAsync();
            return;
        }
        catch (Exception ex)
        {
            ShowLockError(ex.Message);
        }
        finally
        {
            _showingRecoveryDialog = false;
            SetBusy(false, null);
            UpdateCooldown(force: true);
        }
    }

    private async Task OfferPasswordResetAfterRecoveryAsync()
    {
        await Dialogs.MessageAsync(this, "Unlocked with your Recovery Code",
            "Your Recovery Code opened the vault. Choose a new master password now - the old one still works " +
            "until you do, and right now the Recovery Code is the only key you are certain of.");

        var result = await Dialogs.ChangePasswordAsync(this, requireOldPassword: false);
        if (result == null)
        {
            SetStatus("Unlocked with your Recovery Code. The master password was NOT changed.");
            ShowWarning("You unlocked with your Recovery Code and did not set a new master password. " +
                        "Open Settings > Change master password to set one - you will not be asked for the old one.");
            return;
        }

        try
        {
            await Task.Run(() => SessionManager.Current.ChangePassword(null, result.Value.New));
        }
        catch (Exception ex)
        {
            await Dialogs.MessageAsync(this, "Password not changed", ex.Message, isError: true);
            return;
        }

        bool fresh = await Dialogs.ConfirmAsync(this, "Generate a new Recovery Code?",
            "Your master password has been changed and Windows Hello quick unlock was switched off on every PC. " +
            "The Recovery Code you just used still works. Replacing it now retires the copy you have been carrying around.",
            confirmText: "Generate a new code");

        if (fresh)
        {
            try
            {
                string code = await Task.Run(() => SessionManager.Current.RegenerateRecoveryCode());
                _showingRecoveryDialog = true;
                try
                {
                    if (await Dialogs.ShowRecoveryCodeAsync(this, code))
                        SessionManager.Current.AcknowledgeRecoveryCode();
                }
                finally
                {
                    _showingRecoveryDialog = false;
                }
            }
            catch (Exception ex)
            {
                await Dialogs.MessageAsync(this, "Could not create a Recovery Code", ex.Message, isError: true);
            }
        }

        UpdateUIState();
        SetStatus("Master password changed.");
    }

    private async void BtnHello_Click(object? sender, RoutedEventArgs e) => await AttemptHelloUnlockAsync();

    private async Task AttemptHelloUnlockAsync()
    {
        if (_busy) return;

        SystemPromptFocus.SetOwner(TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Activate();

        SetBusy(true, "Waiting for Windows Hello...");
        try
        {
            bool ok = await SessionManager.Current.UnlockWithHelloAsync();
            if (ok) UpdateUIState();
            else ShowLockError("Windows Hello could not unlock this vault. Use your master password.");
        }
        catch (Exception ex)
        {
            ShowLockError(ex.Message);
        }
        finally
        {
            SetBusy(false, null);
            UpdateCooldown(force: true);
        }
    }

    private void SetBusy(bool busy, string? status)
    {
        _busy = busy;
        TxtPassword.IsEnabled = !busy;
        BtnUnlock.IsEnabled = !busy;
        BtnHello.IsEnabled = !busy;
        BtnRecovery.IsEnabled = !busy;
        BtnCreateVault.IsEnabled = !busy;
        ProgUnlock.IsVisible = busy;

        if (status != null)
        {
            TxtLockError.IsVisible = false;
            TxtLockStatus.Text = status;
            TxtLockStatus.IsVisible = true;
        }
        else if (!busy)
        {
            TxtLockStatus.IsVisible = false;
        }
    }

    // While the failed-attempt cooldown runs, the lock screen counts down live and blocks password /
    // Recovery Code entry; it re-enables them by itself when the wait is over.
    private void UpdateCooldown(bool force = false)
    {
        var mgr = SessionManager.Current;
        if (mgr.IsUnlocked || !mgr.VaultExists || _busy) return;
        if (!force && !_inCooldown) return;

        TimeSpan left = mgr.CooldownRemaining();
        if (left > TimeSpan.Zero)
        {
            bool starting = !_inCooldown;
            _inCooldown = true;
            TxtPassword.IsEnabled = false;
            BtnUnlock.IsEnabled = false;
            BtnRecovery.IsEnabled = false;
            // Announce once; the per-second updates that follow are not read out every tick.
            Avalonia.Automation.AutomationProperties.SetLiveSetting(TxtLockError,
                starting ? Avalonia.Automation.AutomationLiveSetting.Assertive : Avalonia.Automation.AutomationLiveSetting.Off);
            ShowLockError($"Too many failed attempts. You can try again in {(int)Math.Ceiling(left.TotalSeconds)} s.");
        }
        else if (_inCooldown)
        {
            _inCooldown = false;
            Avalonia.Automation.AutomationProperties.SetLiveSetting(TxtLockError, Avalonia.Automation.AutomationLiveSetting.Assertive);
            TxtPassword.IsEnabled = true;
            BtnUnlock.IsEnabled = true;
            BtnRecovery.IsEnabled = true;
            TxtLockError.IsVisible = false;
            TxtLockStatus.Text = "You can try again now.";
            TxtLockStatus.IsVisible = true;
            TxtPassword.Focus();
        }
    }

    private void ShowLockError(string message)
    {
        TxtLockStatus.IsVisible = false;
        TxtLockError.Text = message;
        TxtLockError.IsVisible = true;
    }


    private void BtnLock_Click(object? sender, RoutedEventArgs e) => SessionManager.Current.Lock(killSessions: false);

    private async void BtnSettings_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy) return;
        SessionManager.Current.Touch();
        bool saved = await new SettingsWindow().ShowDialog<bool>(this);
        SystemPromptFocus.SetOwner(TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
        if (!SessionManager.Current.IsUnlocked) return;
        UpdateUIState();
        if (saved) SetStatus("Settings saved.");
    }

    private async void BtnAddProfile_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy) return;
        SessionManager.Current.Touch();
        var editor = new ProfileEditorWindow();
        if (!await editor.ShowDialog<bool>(this)) return;
        var payload = SessionManager.Current.Payload;
        if (payload == null) return;

        payload.Profiles.Add(editor.Profile);
        if (!await SaveOrReport())
        {
            payload.Profiles.Remove(editor.Profile);
            RefreshProfiles();
            SetStatus($"Profile \"{editor.Profile.Name}\" was NOT created - the vault could not be saved.", isError: true);
            return;
        }
        RefreshProfiles();
        SetStatus($"Profile \"{editor.Profile.Name}\" created.");
    }

    private async void BtnEdit_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not RdpProfile p) return;
        if (_busy) return;
        SessionManager.Current.Touch();

        var editor = new ProfileEditorWindow(p);
        if (!await editor.ShowDialog<bool>(this)) return;
        var payload = SessionManager.Current.Payload;
        if (payload == null) return;

        var before = p.Clone();
        editor.ApplyTo(p);
        if (!await SaveOrReport())
        {
            int idx = payload.Profiles.IndexOf(p);
            if (idx >= 0) payload.Profiles[idx] = before;
            RefreshProfiles();
            SetStatus($"Changes to \"{before.Name}\" were NOT saved - the vault could not be written.", isError: true);
            return;
        }
        RefreshProfiles();
        SetStatus($"Profile \"{p.Name}\" updated.");
    }

    private async void BtnDelete_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not RdpProfile p) return;
        if (SessionManager.Current.Payload == null || _busy) return;
        SessionManager.Current.Touch();

        bool go = await Dialogs.ConfirmAsync(this, "Delete this profile?",
            $"\"{(string.IsNullOrWhiteSpace(p.Name) ? p.Host : p.Name)}\" and its saved password will be removed from the vault. " +
            "This cannot be undone.",
            confirmText: "Delete", danger: true);
        if (!go) return;

        var payload = SessionManager.Current.Payload;
        if (payload == null) return;
        string removedName = string.IsNullOrWhiteSpace(p.Name) ? p.Host : p.Name;
        int index = payload.Profiles.IndexOf(p);
        payload.Profiles.Remove(p);
        if (!await SaveOrReport())
        {
            payload.Profiles.Insert(Math.Max(0, Math.Min(index, payload.Profiles.Count)), p);
            RefreshProfiles();
            SetStatus($"Profile \"{removedName}\" was NOT deleted - the vault could not be saved.", isError: true);
            return;
        }
        RefreshProfiles();
        SetStatus($"Profile \"{removedName}\" deleted.");
    }

    private async void BtnConnect_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is RdpProfile p)
        {
            await ValidateAndLaunchProfileAsync(p);
        }
    }

    private async Task ValidateAndLaunchProfileAsync(RdpProfile p, bool fromShortcut = false)
    {
        if (_busy)
        {
            if (fromShortcut)
            {
                // A previous launch may still be in its startup watch (StartupWatchSeconds).
                for (int i = 0; i < (StartupWatchSeconds + 5) * 10 && _busy; i++)
                    await Task.Delay(100);
            }
            if (_busy) return;
        }
        SessionManager.Current.Touch();

        var active = RdpLauncher.FindActiveSession(p);
        if (active != null)
        {
            string hostDisplay = $"{active.Host}:{active.Port}";
            string nameDisplay = string.IsNullOrWhiteSpace(active.ProfileName) ? hostDisplay : active.ProfileName;
            bool disconnectAndReconnect = await Dialogs.ConfirmAsync(
                this,
                "Active Session Detected",
                $"A Remote Desktop session to \"{nameDisplay}\" ({hostDisplay}) is currently active.\n\n" +
                "Do you want to disconnect the active session and start a new connection, or abort and keep the current session running?",
                confirmText: "Disconnect & Connect",
                danger: true);

            if (!disconnectAndReconnect)
            {
                SetStatus($"Connection to {p.Name} cancelled. Active session was kept.");
                return;
            }

            SetStatus($"Disconnecting existing session to {hostDisplay}...");
            // Wait for the old session's exit cleanup, so it cannot delete the new session's pin or files.
            _busy = true;
            try { await RdpLauncher.DisconnectSessionAndWaitAsync(active, TimeSpan.FromSeconds(10)); }
            finally { _busy = false; }
            if (!SessionManager.Current.IsUnlocked) return;
        }

        _connectCts?.Dispose();
        var cts = new System.Threading.CancellationTokenSource();
        _connectCts = cts;
        var ct = cts.Token;

        string? failure = null;
        void OnLaunchFailed(string msg) => failure = msg;
        RdpLauncher.LaunchFailed += OnLaunchFailed;

        _failedProfile = null;
        BtnRetryLaunch.IsVisible = false;
        BtnCancelLaunch.Content = "Cancel";
        Avalonia.Automation.AutomationProperties.SetName(BtnCancelLaunch, "Cancel Connection");
        ProgLaunch.IsVisible = true;
        TxtLaunchTitle.Text = p.EnableWol ? "WAKE-ON-LAN & CONNECT" : "CONNECTING TO REMOTE DESKTOP";
        TxtLaunchTarget.Text = $"{p.Name}  ·  {p.DisplayHost}";
        ProgLaunch.IsIndeterminate = true;
        ProgLaunch.Value = 0;
        TxtLaunchCountdown.IsVisible = false;
        BtnSkipStage.IsVisible = false;
        TxtLaunchStep.Text = "Initializing connection...";
        TxtLaunchSubStatus.Text = "";
        BtnCancelLaunch.IsEnabled = true;
        OverlayLaunch.IsVisible = true;
        MainPanel.IsEnabled = false;
        _busy = true;
        BtnCancelLaunch.Focus();

        void OnProgress(LaunchProgressUpdate u)
        {
            Dispatcher.UIThread.Post(() =>
            {
                TxtLaunchStep.Text = u.Details;
                TxtLaunchSubStatus.Text = u.Step;
                if (u.CanSkip)
                {
                    BtnSkipStage.Content = u.SkipStageLabel ?? "SKIP";
                    BtnSkipStage.IsEnabled = true;
                    BtnSkipStage.IsVisible = true;
                }
                else
                {
                    BtnSkipStage.IsVisible = false;
                }
                if (u.IsIndeterminate)
                {
                    ProgLaunch.IsIndeterminate = true;
                    TxtLaunchCountdown.IsVisible = false;
                }
                else
                {
                    ProgLaunch.IsIndeterminate = false;
                    ProgLaunch.Value = u.ProgressPercent ?? 0;
                    if (u.SecondsRemaining.HasValue)
                    {
                        TxtLaunchCountdown.Text = $"{u.SecondsRemaining.Value}s remaining";
                        TxtLaunchCountdown.IsVisible = true;
                    }
                    else
                    {
                        TxtLaunchCountdown.IsVisible = false;
                    }
                }
            });
        }

        bool launched = false;
        bool cancelled = false;
        string? probeFailure = null;
        string? details = null;
        ActiveSessionInfo? currentSession = null;
        // Covers launch AND the connection check / startup watch below: auto-lock must not cancel either.
        SessionManager.Current.BeginConnecting();
        try
        {
            launched = await RdpLauncher.LaunchAsync(p, OnProgress, ct);
            if (!launched) details = RdpLauncher.LastFailureDetails;
            if (launched)
            {
                if (fromShortcut)
                {
                    // Out of mstsc's way at once; _busy stays set until the startup watch has finished.
                    Dispatcher.UIThread.Post(() =>
                    {
                        OverlayLaunch.IsVisible = false;
                        WindowState = WindowState.Minimized;
                        var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
                        if (handle != IntPtr.Zero)
                        {
                            SystemPromptFocus.SendToBackground(handle);
                        }
                    });
                }

                currentSession = RdpLauncher.FindActiveSession(p);
                if (currentSession != null && currentSession.Process != null)
                {
                    if (!string.IsNullOrWhiteSpace(p.GatewayHost) || fromShortcut)
                    {
                        // Internal host behind RD Gateway or shortcut launch: only the process can be checked,
                        // so watch it for a few seconds instead of reading HasExited once right after start.
                        OnProgress(new LaunchProgressUpdate
                        {
                            Step = "Checking connection",
                            Details = $"Making sure Remote Desktop stays open ({StartupWatchSeconds} s)...",
                            IsIndeterminate = true
                        });
                        bool closed = await RdpLauncher.WatchStartupAsync(
                            currentSession.Process, TimeSpan.FromSeconds(StartupWatchSeconds), ct);
                        if (closed)
                            probeFailure = "Remote Desktop closed right after it started. The PC may be off, the sign-in may have been refused, or the connection was blocked.";
                    }
                    else
                    {
                        var endpoint = ConnectionEndpoint.FromProfile(p);
                        OnProgress(new LaunchProgressUpdate
                        {
                            Step = "Checking connection",
                            Details = $"Waiting for {endpoint.Host}:{endpoint.Port} to answer...",
                            IsIndeterminate = true
                        });

                        var probe = await RdpLauncher.ProbeRdpConnectionAsync(
                            endpoint.Host, endpoint.Port, currentSession.Process, ct);
                        probeFailure = probe switch
                        {
                            RdpLauncher.ProbeResult.RemoteDesktopClosed =>
                                "Remote Desktop closed before the connection was made. The PC may be off, the sign-in may have been refused, or the connection was blocked.",
                            RdpLauncher.ProbeResult.HostUnreachable =>
                                $"{endpoint.Host} did not answer on port {endpoint.Port} within 12 seconds. Check that the PC is on, Remote Desktop is enabled on it, and the address and port are right. " +
                                "If a Remote Desktop window is still open, it may show its own message.",
                            _ => null
                        };
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
            // Cancel during the connection check stops the attempt: close the window that was just opened.
            if (currentSession != null) RdpLauncher.DisconnectSession(currentSession);
        }
        catch (Exception ex)
        {
            failure = "Something went wrong while starting the connection. Try again; if it keeps happening, restart RDP Vault.";
            details = ex.Message;
            launched = false;
        }
        finally
        {
            SessionManager.Current.EndConnecting();
            RdpLauncher.LaunchFailed -= OnLaunchFailed;
            _busy = false;
            BtnSkipStage.IsVisible = false;
        }

        cancelled |= ct.IsCancellationRequested;
        if (!SessionManager.Current.IsUnlocked) { HideLaunchOverlay(); return; }

        // Cancelling is the user's own choice: close quietly with a neutral status.
        if (cancelled)
        {
            HideLaunchOverlay();
            SetStatus($"Connection to {p.Name} cancelled.");
            if (fromShortcut) BringToForeground();
            return;
        }

        // Any other failure keeps the overlay up with the reason, Retry and Close.
        string? reason = launched ? probeFailure : (failure ?? "The connection could not be started.");
        if (reason != null)
        {
            ShowLaunchFailure(p, reason, fromShortcut, details);
            return;
        }

        if (!fromShortcut) await Task.Delay(350);
        HideLaunchOverlay();

        if (fromShortcut)
        {
            Dispatcher.UIThread.Post(() =>
            {
                WindowState = WindowState.Minimized;
                var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
                if (handle != IntPtr.Zero)
                {
                    SystemPromptFocus.SendToBackground(handle);
                }
            });
        }
        else
        {
            SetStatus($"Connected to {p.Name}. Session active.");
        }
    }

    private void ShowLaunchFailure(RdpProfile p, string reason, bool fromShortcut, string? details = null)
    {
        TxtLaunchDetails.Text = string.IsNullOrWhiteSpace(details) ? "" : "Details: " + details;
        TxtLaunchDetails.IsVisible = !string.IsNullOrWhiteSpace(details);
        _failedProfile = p;
        _failedFromShortcut = fromShortcut;
        TxtLaunchTitle.Text = "CONNECTION FAILED";
        TxtLaunchStep.Text = reason;
        TxtLaunchSubStatus.Text = "";
        TxtLaunchCountdown.IsVisible = false;
        ProgLaunch.IsVisible = false;
        BtnSkipStage.IsVisible = false;
        BtnRetryLaunch.IsVisible = true;
        BtnCancelLaunch.Content = "Close";
        BtnCancelLaunch.IsEnabled = true;
        Avalonia.Automation.AutomationProperties.SetName(BtnCancelLaunch, "Close");
        OverlayLaunch.IsVisible = true;
        MainPanel.IsEnabled = false;
        // A Remote Desktop window (or the shortcut launch) may have pushed the vault behind it.
        BringToForeground();
        BtnRetryLaunch.Focus();
    }

    private void HideLaunchOverlay()
    {
        OverlayLaunch.IsVisible = false;
        MainPanel.IsEnabled = true;
        ProgLaunch.IsVisible = true;
        TxtLaunchDetails.IsVisible = false;
        BtnRetryLaunch.IsVisible = false;
        _failedProfile = null;
    }

    private async void BtnRetryLaunch_Click(object? sender, RoutedEventArgs e)
    {
        if (!SessionManager.Current.IsUnlocked || _failedProfile is not { } p) { HideLaunchOverlay(); return; }
        bool fromShortcut = _failedFromShortcut;
        HideLaunchOverlay();
        await ValidateAndLaunchProfileAsync(p, fromShortcut);
    }

    private void OnOverlayKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !OverlayLaunch.IsVisible) return;
        e.Handled = true;
        if (_failedProfile != null) HideLaunchOverlay();
        else if (BtnCancelLaunch.IsEnabled) BtnCancelLaunch_Click(BtnCancelLaunch, new RoutedEventArgs());
    }

    private void BtnSkipStage_Click(object? sender, RoutedEventArgs e)
    {
        BtnSkipStage.IsEnabled = false;
        RdpLauncher.RequestSkipCurrentWait();
    }

    private void BtnCancelLaunch_Click(object? sender, RoutedEventArgs e)
    {
        if (_failedProfile != null)
        {
            HideLaunchOverlay();
            return;
        }
        BtnCancelLaunch.IsEnabled = false;
        TxtLaunchStep.Text = "Cancelling connection...";
        _connectCts?.Cancel();
    }

    private async void BtnShortcut_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not RdpProfile p) return;
        if (_busy) return;
        SessionManager.Current.Touch();

        var result = ShortcutGenerator.CreateDesktopShortcut(p, overwrite: false);
        if (!result.Ok && result.Message == "exists")
        {
            bool go = await Dialogs.ConfirmAsync(this, "Replace the existing shortcut?",
                $"There is already a shortcut named \"{System.IO.Path.GetFileName(result.Path)}\" on your desktop.",
                confirmText: "Replace");
            if (!go) return;
            result = ShortcutGenerator.CreateDesktopShortcut(p, overwrite: true);
        }

        SetStatus(result.Message, isError: !result.Ok);
        if (!result.Ok && result.Message != "exists")
            await Dialogs.MessageAsync(this, "Shortcut not created", result.Message, isError: true);
    }

    private async Task<bool> SaveOrReport()
    {
        if (SessionManager.Current.TrySave(out string? error)) return true;
        await Dialogs.MessageAsync(this, "Changes were not saved",
            (error ?? "The vault could not be saved.") + " Your change has been undone.", isError: true);
        return false;
    }


    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!_closing && RdpLauncher.AnyLive())
        {
            e.Cancel = true;
            _ = ConfirmExitAsync();
            return;
        }
        base.OnClosing(e);
    }

    private async Task ConfirmExitAsync()
    {
        int live = RdpLauncher.LiveCount();
        bool go = await Dialogs.ConfirmAsync(this, "Close RDP Vault?",
            $"{live} Remote Desktop window{(live != 1 ? "s are" : " is")} still open. " +
            "Closing RDP Vault leaves them running, but the vault will lock and local traces will be cleaned.",
            confirmText: "Close anyway");
        if (!go) return;

        _closing = true;
        _uiTimer.Stop();
        Hide();
        SessionManager.Current.Lock(killSessions: false);
        RdpLauncher.SessionEnded -= CheckExitOnAllSessionsEnded;
        RdpLauncher.SessionEnded += CheckExitOnAllSessionsEnded;
        // The last session may have ended while the prompt was open: no SessionEnded will follow, so
        // check now (after subscribing, so an ending session in between is not missed either).
        CheckExitOnAllSessionsEnded("");
    }

    protected override void OnClosed(EventArgs e)
    {
        _uiTimer.Stop();
        base.OnClosed(e);

        if (RdpLauncher.AnyLive())
        {
            SessionManager.Current.Lock(killSessions: false);

            RdpLauncher.SessionEnded += CheckExitOnAllSessionsEnded;
        }
        else
        {
            SessionManager.Current.Dispose();
            if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            {
                desktop.Shutdown();
            }
            else
            {
                Environment.Exit(0);
            }
        }
    }

    private static void CheckExitOnAllSessionsEnded(string status)
    {
        if (RdpLauncher.AnyLive()) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (RdpLauncher.AnyLive()) return;
            if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime d)
            {
                var main = d.MainWindow as MainWindow;
                if (main == null)
                {
                    foreach (var w in d.Windows)
                    {
                        if (w is MainWindow mw) { main = mw; break; }
                    }
                }
                if (main != null && (main.IsVisible || !main._closing))
                {
                    RdpLauncher.SessionEnded -= CheckExitOnAllSessionsEnded;
                    return;
                }
            }
            RdpLauncher.SessionEnded -= CheckExitOnAllSessionsEnded;
            SessionManager.Current.Dispose();
            if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            {
                desktop.Shutdown();
            }
            else
            {
                Environment.Exit(0);
            }
        });
    }
}
