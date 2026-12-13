using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Threading;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace RDPVault;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _uiTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _busy;
    private SettingsWindow? _settingsWindow;
    private bool _closing;
    private bool _installingUpdate;
    private System.Threading.CancellationTokenSource? _connectCts;
    private RdpProfile? _failedProfile;
    private bool _failedFromShortcut;
    private bool _showingRecoveryDialog;
    private bool _inCooldown;
    private RdpProfile? _menuProfile;
    private string? _overlayReturnProfileId;
    private const int StartupWatchSeconds = 10;

    private static readonly Avalonia.Media.IBrush StatusBrush = UiPalette.Get("InfoTextBrush");
    private static readonly Avalonia.Media.IBrush StatusErrorBrush = UiPalette.Get("ErrorTextBrush");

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

        TxtSearch.TextChanged += (_, _) =>
        {
            BtnClearSearch.IsVisible = !string.IsNullOrEmpty(TxtSearch.Text);
            RefreshProfiles();
        };
        TxtSearch.KeyDown += (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            if (e.Key == Key.Escape && !string.IsNullOrEmpty(TxtSearch.Text))
            {
                e.Handled = true;
                TxtSearch.Text = "";
            }
            else if (e.Key == Key.Enter && FirstListedProfile() is { } first)
            {
                e.Handled = true;
                LstProfiles.SelectedItem = first;
                ConnectSelectedProfile();
            }
            else if (e.Key == Key.Down && FirstListedProfile() is { } top)
            {
                e.Handled = true;
                var target = LstProfiles.SelectedItem as RdpProfile ?? top;
                FocusProfile(target.Id);

            }
        };
        KeyDown += OnMainKeyDown;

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
            if (SessionManager.Current.IsUnlocked) UpdateCoordinator.MaybeCheckAutomatically();
        };

        UpdateCoordinator.Changed += RefreshUpdateBar;
        if (AppPaths.IsInstalledRuntime)
        {
            InstallerService.ConfirmHealthyStart();
            UpdateCoordinator.CleanupFinishedDownloads();
        }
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
        RefreshUpdateBar();
    }

    private void RefreshUpdateBar()
    {
        bool show = SessionManager.Current.IsUnlocked && UpdateCoordinator.BannerVisible;
        UpdateBar.IsVisible = show;
        if (!show) return;

        var release = UpdateCoordinator.Release;
        string version = release?.Version.ToString() ?? "";
        BtnUpdateNotes.IsVisible = release != null;
        ProgUpdate.IsVisible = false;
        BtnUpdateSkip.IsVisible = false;
        BtnUpdateDismiss.IsVisible = true;

        switch (UpdateCoordinator.Stage)
        {
            case UpdateStage.Downloading:
            {
                var p = UpdateCoordinator.Progress;
                ProgUpdate.IsVisible = true;
                if (p == null || p.Total <= 0)
                {
                    ProgUpdate.IsIndeterminate = true;
                    TxtUpdate.Text = $"Downloading RDP Vault {version}... You can keep working.";
                }
                else if (p.Verifying)
                {
                    ProgUpdate.IsIndeterminate = true;
                    TxtUpdate.Text = $"Checking that the RDP Vault {version} download is genuine...";
                }
                else
                {
                    ProgUpdate.IsIndeterminate = false;
                    double pct = Math.Clamp(p.Received * 100.0 / p.Total, 0, 100);
                    ProgUpdate.Value = pct;
                    TxtUpdate.Text = $"Downloading RDP Vault {version}: {pct:0}% ({p.Received / 1048576.0:0.0} of {p.Total / 1048576.0:0.0} MB). You can keep working.";
                }
                BtnUpdatePrimary.Content = "Cancel download";
                BtnUpdateDismiss.IsVisible = false;
                break;
            }
            case UpdateStage.ReadyToInstall:
                TxtUpdate.Text = $"RDP Vault {version} is downloaded and verified. Install it when it suits you; RDP Vault restarts once.";
                BtnUpdatePrimary.Content = "Install and restart";
                break;
            default:
                string extra = UpdateCoordinator.Message.StartsWith("Download", StringComparison.Ordinal)
                    ? " " + UpdateCoordinator.Message
                    : "";
                TxtUpdate.Text = UpdateCoordinator.CanInstallInPlace
                    ? $"RDP Vault {version} is available (you have {AppVersion.Current}).{extra}"
                    : $"RDP Vault {version} is available (you have {AppVersion.Current}). This portable copy is updated by downloading the new file.{extra}";
                BtnUpdatePrimary.Content = UpdateCoordinator.CanInstallInPlace ? "Update now" : "Open download page";
                BtnUpdateSkip.IsVisible = true;
                break;
        }
    }

    private async void BtnUpdateNotes_Click(object? sender, RoutedEventArgs e)
    {
        var release = UpdateCoordinator.Release;
        if (release == null) return;
        string when = release.PublishedAt is { } d ? $"Released {d.LocalDateTime:d}.\n\n" : "";
        await Dialogs.MessageAsync(this, $"What's new in RDP Vault {release.Version}", when + release.UserNotes);
    }

    private async void BtnUpdatePrimary_Click(object? sender, RoutedEventArgs e)
    {
        SessionManager.Current.Touch();
        switch (UpdateCoordinator.Stage)
        {
            case UpdateStage.Downloading:
                UpdateCoordinator.CancelDownload();
                return;
            case UpdateStage.ReadyToInstall:
                await InstallDownloadedUpdateAsync();
                return;
            default:
                if (UpdateCoordinator.CanInstallInPlace) await UpdateCoordinator.DownloadAsync();
                else UpdateCoordinator.OpenReleasePage();
                return;
        }
    }

    private async Task InstallDownloadedUpdateAsync()
    {
        var release = UpdateCoordinator.Release;
        if (release == null || _installingUpdate) return;
        if (await RefuseUpdateWhileSessionsOpenAsync()) return;

        _installingUpdate = true;
        try
        {
            bool go = await Dialogs.ConfirmAsync(this, $"Install RDP Vault {release.Version}?",
                $"RDP Vault will close, install version {release.Version} and open again. This takes a few seconds.\n\n" +
                "Your vault, connections and settings are kept. You will need to unlock the vault again.",
                confirmText: "Install and restart");
            if (!go) return;
            if (await RefuseUpdateWhileSessionsOpenAsync()) return;

            SetStatus($"Starting the RDP Vault {release.Version} installer...");
            string? error = await UpdateCoordinator.LaunchInstallerAsync();
            if (error != null)
            {
                SetStatus("The update did not start.");
                await Dialogs.MessageAsync(this, "The update could not start", error, isError: true);
                return;
            }
            _closing = true;
        }
        finally
        {
            if (!_closing) _installingUpdate = false;
        }

        _uiTimer.Stop();
        SessionManager.Current.Dispose();
        if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
        else
            Environment.Exit(0);
    }

    private async Task<bool> RefuseUpdateWhileSessionsOpenAsync()
    {
        bool connecting = SessionManager.Current.IsConnecting || OverlayLaunch.IsVisible;
        if (!RdpLauncher.AnyLive() && !connecting) return false;

        int live = RdpLauncher.LiveCount();
        string what = live > 0
            ? $"{live} Remote Desktop window{(live != 1 ? "s are" : " is")} still open."
            : "A connection is being started.";
        await Dialogs.MessageAsync(this, "Finish your remote sessions first",
            $"{what} RDP Vault cleans up after each session when it ends, so it cannot restart for the update right now.\n\n" +
            "Close those windows, then choose \"Install and restart\" again. The downloaded update is kept.");
        return true;
    }

    private async void BtnUpdateSkip_Click(object? sender, RoutedEventArgs e)
    {
        var release = UpdateCoordinator.Release;
        if (release == null) return;
        bool go = await Dialogs.ConfirmAsync(this, $"Skip version {release.Version}?",
            "RDP Vault will not remind you about this version again. You are still told about the next one, and you " +
            "can install this one any time from Settings > Privacy & Updates > Check now.",
            confirmText: "Skip this version");
        if (!go) return;
        await UpdateCoordinator.SkipAsync();
    }

    private void BtnUpdateDismiss_Click(object? sender, RoutedEventArgs e) => UpdateCoordinator.Dismiss();

    private async Task ShowWhatsNewIfUpgradedAsync()
    {
        var mgr = SessionManager.Current;
        var settings = mgr.Payload?.Settings;
        if (settings == null) return;
        string current = AppVersion.Current.ToString();
        if (string.Equals(settings.LastSeenVersion, current, StringComparison.Ordinal)) return;

        bool existingUser = (mgr.Payload?.Profiles.Count ?? 0) > 0;
        string previous = settings.LastSeenVersion;
        if (await mgr.SaveAsync(() => settings.LastSeenVersion = current, () => settings.LastSeenVersion = previous) != null)
            return;
        if (!existingUser) return;

        await Dialogs.MessageAsync(this, $"What's new in RDP Vault {current}",
            ReleaseNotes.ForBundledUpgrade(previous, AppVersion.Current));
    }

    private void ConnectSelectedProfile()
    {
        if (_busy || OverlayLaunch.IsVisible) return;
        if (LstProfiles.SelectedItem is RdpProfile p) _ = ValidateAndLaunchProfileAsync(p);
    }

    private void RefreshProfiles(string? selectId = null)
    {
        var profiles = SessionManager.Current.Payload?.Profiles;
        if (profiles == null) return;
        selectId ??= (LstProfiles.SelectedItem as RdpProfile)?.Id;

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

        var keep = selectId == null ? null : filtered.FirstOrDefault(x => x.Id == selectId);
        if (keep != null)
        {
            LstProfiles.SelectedItem = keep;
            LstProfiles.ScrollIntoView(keep);
        }

        if (string.IsNullOrEmpty(query))
        {
            TxtEmpty.Text = "No connections yet. Use \"+ Add connection\" to add your first one.";
            TxtCount.Text = $"{profiles.Count} connection{(profiles.Count != 1 ? "s" : "")}";
        }
        else
        {
            TxtEmpty.Text = $"No connections match \"{query}\".";
            TxtCount.Text = $"{filtered.Count} of {profiles.Count} connection{(profiles.Count != 1 ? "s" : "")}";
        }
    }

    private void FocusProfile(string? id)
    {
        if (id == null || !MainPanel.IsVisible) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (LstProfiles.ItemsSource is not System.Collections.Generic.IEnumerable<RdpProfile> items) return;
            var target = items.FirstOrDefault(x => x.Id == id);
            if (target == null) { LstProfiles.Focus(); return; }
            LstProfiles.SelectedItem = target;
            LstProfiles.ScrollIntoView(target);
            if (LstProfiles.ContainerFromItem(target) is Control c) c.Focus(NavigationMethod.Tab);
            else LstProfiles.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Background);
    }

    private RdpProfile? FirstListedProfile() =>
        LstProfiles.ItemsSource is System.Collections.Generic.IEnumerable<RdpProfile> items ? items.FirstOrDefault() : null;

    private static RdpProfile? ProfileFrom(object? sender) =>
        sender is Control c ? (c.Tag as RdpProfile ?? c.DataContext as RdpProfile) : null;

    private RdpProfile? ProfileFromMenu(object? sender) => ProfileFrom(sender) ?? _menuProfile;

    private void Card_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is Control c && c.DataContext is RdpProfile p)
        {
            _menuProfile = p;
            LstProfiles.SelectedItem = p;
        }
    }

    private void BtnMore_Click(object? sender, RoutedEventArgs e)
    {
        _menuProfile = ProfileFrom(sender);
        if (_menuProfile != null) LstProfiles.SelectedItem = _menuProfile;
    }

    private void BtnClearSearch_Click(object? sender, RoutedEventArgs e)
    {
        TxtSearch.Text = "";
        TxtSearch.Focus();
    }

    private void OnMainKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || !MainPanel.IsVisible || !MainPanel.IsEnabled || OverlayLaunch.IsVisible || _busy) return;
        bool ctrl = e.KeyModifiers == KeyModifiers.Control;
        bool none = e.KeyModifiers == KeyModifiers.None;
        bool inText = e.Source is TextBox;
        var selected = LstProfiles.SelectedItem as RdpProfile;

        if (ctrl && e.Key == Key.N) { e.Handled = true; BtnAddProfile_Click(this, new RoutedEventArgs()); }
        else if (ctrl && e.Key == Key.F) { e.Handled = true; TxtSearch.Focus(); TxtSearch.SelectAll(); }
        else if (ctrl && e.Key == Key.L) { e.Handled = true; BtnLock_Click(this, new RoutedEventArgs()); }
        else if (none && !inText && e.Key == Key.F2 && selected != null) { e.Handled = true; _ = EditProfileAsync(selected); }
        else if (none && !inText && e.Key == Key.Delete && selected != null) { e.Handled = true; _ = DeleteProfileAsync(selected); }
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
        _ = AfterUnlockAsync();
    });

    private async Task AfterUnlockAsync()
    {
        await ShowPendingRecoveryCodeIfAnyAsync();
        if (!SessionManager.Current.IsUnlocked) return;
        await ApplyCertWarningDefaultAsync();
        if (!SessionManager.Current.IsUnlocked) return;
        await ShowWhatsNewIfUpgradedAsync();
        UpdateCoordinator.MaybeCheckAutomatically();
    }

    private async Task ApplyCertWarningDefaultAsync()
    {
        var settings = SessionManager.Current.Payload?.Settings;
        if (settings == null || settings.CertWarningDefaultApplied) return;
        bool previousSuppress = settings.SuppressCertWarnings;
        string? error = await SessionManager.Current.SaveAsync(
            () => { settings.SuppressCertWarnings = true; settings.CertWarningDefaultApplied = true; },
            () => { settings.SuppressCertWarnings = previousSuppress; settings.CertWarningDefaultApplied = false; });
        if (error == null && !previousSuppress)
            SetStatus("Remote Desktop certificate warnings are now off. Turn them back on in Settings > Connections.");
    }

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
                await SessionManager.Current.AcknowledgeRecoveryCodeAsync();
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
            var payload = new VaultPayload();
            payload.Settings.DefaultAllowClipboard = false;
            payload.Settings.CertWarningDefaultApplied = true;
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
                await SessionManager.Current.AcknowledgeRecoveryCodeAsync();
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
                await SessionManager.Current.AcknowledgeRecoveryCodeAsync();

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

        var result = await Dialogs.ChangePasswordAsync(this, requireOldPassword: false,
            apply: (_, newPassword) => TryChangePasswordAsync(null, newPassword));
        if (result == null)
        {
            SetStatus("Unlocked with your Recovery Code. The master password was NOT changed.");
            ShowWarning("You unlocked with your Recovery Code and did not set a new master password. " +
                        "Open Settings > Change master password to set one - you will not be asked for the old one.");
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
                string code = await SessionManager.Current.RunWriterAsync(() => SessionManager.Current.RegenerateRecoveryCode());
                _showingRecoveryDialog = true;
                try
                {
                    if (await Dialogs.ShowRecoveryCodeAsync(this, code))
                        await SessionManager.Current.AcknowledgeRecoveryCodeAsync();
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

    internal static async Task<string?> TryChangePasswordAsync(string? oldPassword, string newPassword)
    {
        try
        {
            await SessionManager.Current.RunWriterAsync(() => SessionManager.Current.ChangePassword(oldPassword, newPassword));
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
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
        if (_settingsWindow != null) { _settingsWindow.Activate(); return; }
        SessionManager.Current.Touch();
        bool saved;
        _settingsWindow = new SettingsWindow();
        try { saved = await _settingsWindow.ShowDialog<bool>(this); }
        finally { _settingsWindow = null; }
        SystemPromptFocus.SetOwner(TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
        if (!SessionManager.Current.IsUnlocked) return;
        UpdateUIState();
        if (saved) SetStatus("Settings saved.");
    }

    private void BtnAddProfile_Click(object? sender, RoutedEventArgs e) => _ = AddProfileAsync(null);

    private async void BtnDuplicate_Click(object? sender, RoutedEventArgs e)
    {
        if (ProfileFromMenu(sender) is { } p) await AddProfileAsync(p);
    }

    private async Task AddProfileAsync(RdpProfile? copyFrom)
    {
        if (_busy) return;
        SessionManager.Current.Touch();
        var editor = copyFrom == null ? new ProfileEditorWindow() : ProfileEditorWindow.ForDuplicate(copyFrom);
        if (!await editor.ShowDialog<bool>(this)) return;
        var payload = SessionManager.Current.Payload;
        if (payload == null) return;

        if (!await SaveOrReport(() => payload.Profiles.Add(editor.Profile), () => payload.Profiles.Remove(editor.Profile)))
        {
            RefreshProfiles();
            SetStatus($"Connection \"{editor.Profile.Name}\" was NOT created - the vault could not be saved.", isError: true);
            return;
        }
        RefreshProfiles(editor.Profile.Id);
        FocusProfile(editor.Profile.Id);
        SetStatus($"Connection \"{editor.Profile.Name}\" created.");
    }

    private async void BtnEdit_Click(object? sender, RoutedEventArgs e)
    {
        if (ProfileFromMenu(sender) is { } p) await EditProfileAsync(p);
    }

    private async Task<bool> EditProfileAsync(RdpProfile p)
    {
        if (_busy) return false;
        SessionManager.Current.Touch();

        var editor = new ProfileEditorWindow(p);
        if (!await editor.ShowDialog<bool>(this)) return false;
        var payload = SessionManager.Current.Payload;
        if (payload == null) return false;

        var before = p.Clone();
        if (!await SaveOrReport(() => editor.ApplyTo(p), () =>
            {
                int idx = payload.Profiles.IndexOf(p);
                if (idx >= 0) payload.Profiles[idx] = before;
            }))
        {
            RefreshProfiles();
            SetStatus($"Changes to \"{before.Name}\" were NOT saved - the vault could not be written.", isError: true);
            return false;
        }
        RefreshProfiles(p.Id);
        FocusProfile(p.Id);
        SetStatus($"Connection \"{p.Name}\" updated.");
        return true;
    }

    private async void BtnDelete_Click(object? sender, RoutedEventArgs e)
    {
        if (ProfileFromMenu(sender) is { } p) await DeleteProfileAsync(p);
    }

    private async Task DeleteProfileAsync(RdpProfile p)
    {
        if (SessionManager.Current.Payload == null || _busy) return;
        SessionManager.Current.Touch();

        bool go = await Dialogs.ConfirmAsync(this, "Delete this connection?",
            $"\"{(string.IsNullOrWhiteSpace(p.Name) ? p.Host : p.Name)}\" and its saved password will be removed from the vault. " +
            "This cannot be undone.",
            confirmText: "Delete", danger: true);
        if (!go) return;

        var payload = SessionManager.Current.Payload;
        if (payload == null) return;
        string removedName = string.IsNullOrWhiteSpace(p.Name) ? p.Host : p.Name;
        int index = -1;
        if (!await SaveOrReport(() => { index = payload.Profiles.IndexOf(p); payload.Profiles.Remove(p); },
                                () => { if (index >= 0 && !payload.Profiles.Contains(p)) payload.Profiles.Insert(Math.Min(index, payload.Profiles.Count), p); }))
        {
            RefreshProfiles(p.Id);
            SetStatus($"Connection \"{removedName}\" was NOT deleted - the vault could not be saved.", isError: true);
            return;
        }
        string? nextId = payload.Profiles.Count == 0 ? null : payload.Profiles[Math.Clamp(index, 0, payload.Profiles.Count - 1)].Id;
        RefreshProfiles(nextId);
        FocusProfile(nextId);
        SetStatus($"Connection \"{removedName}\" deleted.");
    }

    private async void BtnConnect_Click(object? sender, RoutedEventArgs e)
    {
        if (ProfileFromMenu(sender) is { } p)
        {
            await ValidateAndLaunchProfileAsync(p);
        }
    }

    private async Task ValidateAndLaunchProfileAsync(RdpProfile p, bool fromShortcut = false)
    {
        if (_installingUpdate)
        {
            SetStatus("An update is being installed, so no new connection was started. Connect again after RDP Vault restarts.", isError: true);
            return;
        }
        if (_busy)
        {
            if (fromShortcut)
            {
                for (int i = 0; i < (StartupWatchSeconds + 5) * 10 && _busy; i++)
                    await Task.Delay(100);
            }
            if (_busy || _installingUpdate) return;
        }
        if (_settingsWindow != null)
        {
            SetStatus($"Connecting to {p.Name} as soon as Settings is closed.");
            _settingsWindow.Activate();
            while (_settingsWindow != null) await Task.Delay(200);
            if (!SessionManager.Current.IsUnlocked || _busy || _installingUpdate) return;
        }
        SessionManager.Current.Touch();

        var active = RdpLauncher.FindActiveSession(p);
        if (active != null)
        {
            string hostDisplay = $"{active.Host}:{active.Port}";
            string nameDisplay = string.IsNullOrWhiteSpace(active.ProfileName) ? hostDisplay : active.ProfileName;
            int choice = await Dialogs.ChooseAsync(
                this,
                "Already connected",
                $"\"{nameDisplay}\" ({hostDisplay}) is already open in Remote Desktop.",
                new[] { "Show session", "Disconnect and reconnect" },
                defaultIndex: 0, dangerIndex: 1);

            if (choice == 0)
            {
                bool shown = false;
                try
                {
                    active.Process.Refresh();
                    shown = !active.Process.HasExited && SystemPromptFocus.RestoreAndActivate(active.Process.MainWindowHandle);
                }
                catch { }
                SetStatus(shown ? $"Showing the open session to {nameDisplay}." : $"Could not find the window for {nameDisplay}. Find it on the taskbar.", isError: !shown);
                return;
            }
            if (choice != 1)
            {
                SetStatus($"Connection to {p.Name} cancelled. Active session was kept.");
                return;
            }

            SetStatus($"Disconnecting existing session to {hostDisplay}...");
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
        _overlayReturnProfileId = p.Id;
        BtnRetryLaunch.IsVisible = false;
        BtnEditFailed.IsVisible = false;
        BtnCancelLaunch.Content = "Cancel";
        Avalonia.Automation.AutomationProperties.SetName(BtnCancelLaunch, "Cancel connection");
        ProgLaunch.IsVisible = true;
        TxtLaunchTitle.Text = p.EnableWol ? "Waking the PC and connecting" : "Connecting";
        TxtLaunchTarget.Text = $"{p.Name}  ·  {p.DisplayHost}";
        ProgLaunch.IsIndeterminate = true;
        ProgLaunch.Value = 0;
        TxtLaunchCountdown.IsVisible = false;
        BtnSkipStage.IsVisible = false;
        TxtLaunchStep.Text = "Starting...";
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
                    BtnSkipStage.Content = u.SkipStageLabel ?? "Skip";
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
        SessionManager.Current.BeginConnecting();
        try
        {
            launched = await RdpLauncher.LaunchAsync(p, OnProgress, ct);
            if (!launched) details = RdpLauncher.LastFailureDetails;
            if (launched)
            {
                if (fromShortcut)
                {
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

        if (cancelled)
        {
            HideLaunchOverlay();
            SetStatus($"Connection to {p.Name} cancelled.");
            if (fromShortcut) BringToForeground();
            return;
        }

        string? reason = launched ? probeFailure : (failure ?? "The connection could not be started.");
        if (reason != null)
        {
            ShowLaunchFailure(p, reason, fromShortcut, details);
            return;
        }

        if (!fromShortcut) await Task.Delay(350);
        HideLaunchOverlay();
        ApplyAfterConnect(p, fromShortcut);
    }

    private void ApplyAfterConnect(RdpProfile p, bool fromShortcut)
    {
        var action = SessionManager.Current.Payload?.Settings.AfterConnect ?? AfterConnectAction.Minimize;
        SetStatus($"Connected to {p.Name}. Session active.");

        if (action == AfterConnectAction.CloseAndLock && OwnedWindows.Count == 0)
        {
            CloseToBackground();
            return;
        }
        if (action == AfterConnectAction.KeepOpen && !fromShortcut) return;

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

    private void CloseToBackground()
    {
        _closing = true;
        _uiTimer.Stop();
        Hide();
        SessionManager.Current.Lock(killSessions: false);
        RdpLauncher.SessionEnded -= CheckExitOnAllSessionsEnded;
        RdpLauncher.SessionEnded += CheckExitOnAllSessionsEnded;
        CheckExitOnAllSessionsEnded("");
    }

    private void ShowLaunchFailure(RdpProfile p, string reason, bool fromShortcut, string? details = null)
    {
        TxtLaunchDetails.Text = string.IsNullOrWhiteSpace(details) ? "" : "Details: " + details;
        TxtLaunchDetails.IsVisible = !string.IsNullOrWhiteSpace(details);
        _failedProfile = p;
        _failedFromShortcut = fromShortcut;
        TxtLaunchTitle.Text = "Connection failed";
        TxtLaunchStep.Text = reason;
        TxtLaunchSubStatus.Text = "";
        TxtLaunchCountdown.IsVisible = false;
        ProgLaunch.IsVisible = false;
        BtnSkipStage.IsVisible = false;
        BtnRetryLaunch.IsVisible = true;
        BtnEditFailed.IsVisible = true;
        BtnCancelLaunch.Content = "Close";
        BtnCancelLaunch.IsEnabled = true;
        Avalonia.Automation.AutomationProperties.SetName(BtnCancelLaunch, "Close");
        OverlayLaunch.IsVisible = true;
        MainPanel.IsEnabled = false;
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
        BtnEditFailed.IsVisible = false;
        _failedProfile = null;
        FocusProfile(_overlayReturnProfileId);
    }

    private async void BtnRetryLaunch_Click(object? sender, RoutedEventArgs e)
    {
        if (!SessionManager.Current.IsUnlocked || _failedProfile is not { } p) { HideLaunchOverlay(); return; }
        bool fromShortcut = _failedFromShortcut;
        HideLaunchOverlay();
        await ValidateAndLaunchProfileAsync(p, fromShortcut);
    }

    private async void BtnEditFailed_Click(object? sender, RoutedEventArgs e)
    {
        if (!SessionManager.Current.IsUnlocked || _failedProfile is not { } p) { HideLaunchOverlay(); return; }
        bool fromShortcut = _failedFromShortcut;
        HideLaunchOverlay();
        if (!await EditProfileAsync(p)) return;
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
        if (ProfileFromMenu(sender) is not { } p) return;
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

    private async Task<bool> SaveOrReport(Action mutate, Action rollback)
    {
        string? error = await SessionManager.Current.SaveAsync(mutate, rollback);
        if (error == null) return true;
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

        CloseToBackground();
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
