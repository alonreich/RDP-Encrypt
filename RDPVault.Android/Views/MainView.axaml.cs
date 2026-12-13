using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Button = Avalonia.Controls.Button;
using CheckBox = Avalonia.Controls.CheckBox;
using ProgressBar = Avalonia.Controls.ProgressBar;
using TextBox = Avalonia.Controls.TextBox;
using Orientation = Avalonia.Layout.Orientation;
using Avalonia.Platform.Storage;
using RDPVault;
using RDPVault.Android.Net;
using RDPVault.Android.Platform;
using RDPVault.Android.Rdp;
using RDPVault.Android.Security;
using RDPVault.Android.Services;

namespace RDPVault.Android.Views;

public partial class MainView : UserControl
{
    private VaultFile? _vaultFile;
    private VaultPayload? _payload;
    private byte[]? _masterKey;

    private int _vaultSavesInFlight;
    private readonly List<(byte[]? Key, VaultPayload? Payload)> _deferredWipes = new();
    private int _lockGeneration;
    private RdpProfile? _editingProfile;
    private RdpProfile? _activeLaunchProfile;
    private string _activeRecoveryCode = "";
    private CancellationTokenSource? _connectCts;
    private CancellationTokenSource? _searchCts;
    private const string KeyLastAuthMethod = "rdpvault_last_auth_method";
    private bool _biometricPromptSuppressed;
    private bool _biometricInFlight;
    private bool _biometricPromptPending;
    private volatile bool _skipWolWait;
    private volatile bool _skipWait;
    private bool _isFormattingRecovery;
    private byte[]? _stagedRestoreBytes;
    private VaultFile? _stagedRestoreVaultFile;
    private readonly UnlockThrottle _unlockThrottle = new();
    private bool _isLaunching;
    private DateTime _lastSensitiveCopyUtc = DateTime.MinValue;
    private string? _lastSensitiveCopiedText;

    private bool _suppressSettingsSave;

    private DispatcherTimer? _idleTimer;
    private DateTime _lastActivityUtc = DateTime.UtcNow;
    private bool _idleTimerSuspended;

    private enum UnreachableChoice { Cancel = 0, ConnectAnyway = 1, Retry = 2, SendWol = 3 }
    private TaskCompletionSource<UnreachableChoice>? _unreachableChoiceTcs;
    private TaskCompletionSource<bool>? _switchSessionTcs;
    private TaskCompletionSource<bool>? _launchFailureTcs;

    private bool _pendingSealRepair;

    private struct ProfileEditorState
    {
        public string Name;
        public string Host;
        public string Port;
        public string User;
        public string Pass;
        public string Gateway;
        public int ResIndex;
        public string CustomWidth;
        public string CustomHeight;
        public bool AllowClipboard;
        public bool EnableWol;
        public string WolMac;
        public string WolPort;
        public string WolWait;
        public bool EnableKnock;
        public int KnockProtocolIndex;
        public string KnockTcpPort;
        public string KnockDelay;
        public string KnockSignature;
        public int SuppressCertIndex;
        public string Notes;
    }
    private ProfileEditorState _editorInitialState;

    private static string ResolveVaultPath()
    {
        string baseDir = global::Android.App.Application.Context?.FilesDir?.AbsolutePath
            ?? Environment.GetFolderPath(Environment.SpecialFolder.Personal);

        if (!Directory.Exists(baseDir))
        {
            Directory.CreateDirectory(baseDir);
        }

        string standardPath = Path.Combine(baseDir, AppPaths.VaultFileName);
        if (File.Exists(standardPath)) return standardPath;

        try
        {
            string legacyDir = Environment.GetFolderPath(Environment.SpecialFolder.Personal);
            string legacyPath = Path.Combine(legacyDir, AppPaths.VaultFileName);
            if (File.Exists(legacyPath))
            {
                File.Move(legacyPath, standardPath, overwrite: true);
                string legacyBak = legacyPath + AppPaths.BackupSuffix;
                if (File.Exists(legacyBak))
                {
                    File.Move(legacyBak, standardPath + AppPaths.BackupSuffix, overwrite: true);
                }
                return standardPath;
            }
        }
        catch { }

        return standardPath;
    }

    private string VaultPath => ResolveVaultPath();

    private static global::Android.Content.Context AndroidContext =>
        (global::Android.Content.Context?)MainActivity.Instance ?? global::Android.App.Application.Context;

    public MainView()
    {
        InitializeComponent();
        WireEvents();
        SetupIdleTimer();
        Loaded += (_, _) => CheckInitialVaultState();
    }


    private void SetupIdleTimer()
    {
        AddHandler(InputElement.PointerPressedEvent, (_, _) => NotifyUserActivity(), RoutingStrategies.Tunnel);
        AddHandler(InputElement.PointerReleasedEvent, (_, _) => NotifyUserActivity(), RoutingStrategies.Tunnel);
        AddHandler(InputElement.KeyDownEvent, (_, _) => NotifyUserActivity(), RoutingStrategies.Tunnel);
        AddHandler(InputElement.TextInputEvent, (_, _) => NotifyUserActivity(), RoutingStrategies.Tunnel);

        _idleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _idleTimer.Tick += (_, _) => EvaluateIdleTimeout();
        _idleTimer.Start();
    }

    public void NotifyUserActivity() => _lastActivityUtc = DateTime.UtcNow;

    public void SuspendIdleTimer() => _idleTimerSuspended = true;

    public void ResumeIdleTimer()
    {
        _idleTimerSuspended = false;
        _lastActivityUtc = DateTime.UtcNow;
    }

    private void EvaluateIdleTimeout()
    {
        if (_idleTimerSuspended) return;
        if (_masterKey == null) return;
        if (OverlayLaunch.IsVisible && !CardLaunchUnreachable.IsVisible) return;

        int minutes = _payload?.Settings?.LockMinutes ?? 0;
        if (minutes <= 0) return;

        if ((DateTime.UtcNow - _lastActivityUtc).TotalMinutes >= minutes)
        {
            LockVault();
            TxtLockNotice.Text = $"Vault locked automatically after {minutes} minute{(minutes == 1 ? "" : "s")} without activity.";
            TxtLockNotice.IsVisible = true;
        }
    }


    private void WireEvents()
    {
        SetupPasswordToggle(TxtRecoveryNewPass, BtnToggleRecoveryNewPass);
        SetupPasswordToggle(TxtSettingsCurrentPass, BtnToggleSettingsCurrentPass);
        SetupPasswordToggle(TxtSettingsNewPass, BtnToggleSettingsNewPass);
        SetupPasswordToggle(TxtSettingsConfirmPass, BtnToggleSettingsConfirmPass);
        SetupPasswordToggle(TxtVerifyPassForRecovery, BtnToggleVerifyRecoveryPass);
        SetupPasswordToggle(TxtRecoveryConfirmPass, BtnToggleRecoveryConfirmPass);
        SetupPasswordToggle(TxtProfilePass, BtnToggleProfilePass);
        SetupPasswordToggle(TxtVerifyBackupPass, BtnToggleVerifyBackupPass);

        RestrictToDigits(TxtProfilePort);
        RestrictToDigits(TxtProfileWolPort);
        RestrictToDigits(TxtProfileWolWait);
        RestrictToDigits(TxtProfileCustomWidth);
        RestrictToDigits(TxtProfileCustomHeight);

        BtnFirstRunCreate.Click += async (_, _) => await CreateVaultFirstTimeAsync();
        BtnFirstRunImportExisting.Click += async (_, _) => await ImportVaultFileAsync();

        BtnCopyRecoveryCode.Click += (_, _) => CopyRecoveryCodeToClipboard();
        BtnSaveRecoveryCodeFile.Click += async (_, _) => await SaveRecoveryCodeToFileAsync();
        BtnShareRecoveryCode.Click += (_, _) => ShareRecoveryCodeText();
        ChkConfirmRecoverySaved.IsCheckedChanged += (_, _) =>
        {
            BtnFinishSetupAndEnter.IsEnabled = ChkConfirmRecoverySaved.IsChecked == true;
        };
        BtnFinishSetupAndEnter.Click += (_, _) => FinishRecoveryAcknowledgement();

        BtnBiometricUnlock.Click += async (_, _) =>
        {
            _biometricPromptSuppressed = false;
            await UnlockWithBiometricsAsync();
        };
        BtnSwitchToPassword.Click += (_, _) =>
        {
            CardPasswordUnlock.IsVisible = true;
            PnlBiometricCard.IsVisible = false;
            TxtPassword.Focus();
        };
        BtnSwitchToBiometric.Click += async (_, _) =>
        {
            _biometricPromptSuppressed = false;
            PnlBiometricCard.IsVisible = true;
            CardPasswordUnlock.IsVisible = false;
            await UnlockWithBiometricsAsync();
        };
        BtnUnlock.Click += async (_, _) => await UnlockWithPasswordAsync();
        TxtPassword.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter) await UnlockWithPasswordAsync();
        };
        BtnShowRecovery.Click += (_, _) => ShowRecoveryUnlock();
        BtnLockRestoreBackup.Click += async (_, _) => await RestoreVaultFromFileAsync();

        BtnPasteRecoveryCode.Click += async (_, _) => await PasteRecoveryCodeAsync();
        BtnClearRecoveryInput.Click += (_, _) =>
        {
            _isFormattingRecovery = true;
            try { TxtRecoveryInput.Text = ""; }
            finally { _isFormattingRecovery = false; }
            TxtRecoveryCharCount.Text = "0 / 52 characters";
            TxtRecoveryCharCount.Foreground = new SolidColorBrush(Color.Parse("#9A9AA3"));
        };
        TxtRecoveryInput.TextChanged += (_, _) => OnRecoveryInputChanged();
        BtnSubmitRecoveryUnlock.Click += async (_, _) => await SubmitRecoveryUnlockAsync();
        BtnCancelRecoveryUnlock.Click += (_, _) => ShowLockScreen();

        BtnAddProfile.Click += (_, _) => ShowProfileEditor(null);
        BtnSettings.Click += (_, _) => ShowSettings();
        BtnLock.Click += (_, _) => LockVault();

        TxtSearch.TextChanged += (_, _) =>
        {
            _searchCts?.Cancel();
            var cts = new CancellationTokenSource();
            _searchCts = cts;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(150, cts.Token);
                    if (!cts.Token.IsCancellationRequested)
                    {
                        await Dispatcher.UIThread.InvokeAsync(RefreshProfilesList);
                    }
                }
                catch (TaskCanceledException) { }
                catch (OperationCanceledException) { }
            });
        };
        BtnClearSearch.Click += (_, _) =>
        {
            _searchCts?.Cancel();
            TxtSearch.Text = "";
            RefreshProfilesList();
        };

        BtnReturnToRdp.Click += (_, _) => RdpLauncher.ResumeRemoteDesktop(AndroidContext);
        BtnEndActiveSession.Click += (_, _) => OverlayEndSession.IsVisible = true;

        BtnEndSessionOpenRdp.Click += (_, _) =>
        {
            OverlayEndSession.IsVisible = false;
            RdpLauncher.ResumeRemoteDesktop(AndroidContext);
        };
        BtnEndSessionStopTracking.Click += (_, _) =>
        {
            OverlayEndSession.IsVisible = false;
            var session = RdpSessionBridge.ActiveSession;
            try { RDPVault.Android.Activities.RdpSessionActivity.CurrentInstance?.MarkExplicitDisconnect(session); } catch { }
            session?.Disconnect();
            EndActiveSession();
        };
        BtnEndSessionCancel.Click += (_, _) => OverlayEndSession.IsVisible = false;

        BtnBackupNow.Click += async (_, _) => await ShareVaultBackupAsync();
        InitializeUpdates();
        BtnDismissBackupReminder.Click += (_, _) =>
        {
            AppPrefs.DismissBackupReminder();
            BannerBackupReminder.IsVisible = false;
        };

        BtnTopSaveProfile.Click += (_, _) => SaveProfile();
        BtnTopCancelProfile.Click += (_, _) => OnCancelProfileEditor();
        BtnBottomSaveProfile.Click += (_, _) => SaveProfile();
        BtnBottomCancelProfile.Click += (_, _) => OnCancelProfileEditor();
        BtnKeepEditingProfile.Click += (_, _) => OverlayConfirmDiscardProfile.IsVisible = false;
        BtnConfirmDiscardProfile.Click += (_, _) =>
        {
            OverlayConfirmDiscardProfile.IsVisible = false;
            PanelProfileEditor.IsVisible = false;
            PanelUnlocked.IsVisible = true;
        };

        BtnToggleAdvanced.Click += (_, _) => SetAdvancedVisible(!PnlProfileAdvanced.IsVisible);

        ChkProfileEnableKnock.IsCheckedChanged += (_, _) =>
        {
            PnlKnockDetails.IsVisible = ChkProfileEnableKnock.IsChecked == true;
        };
        CmbProfileKnockProtocol.SelectionChanged += (_, _) =>
        {
            bool isTcp = CmbProfileKnockProtocol.SelectedIndex == 1;
            PnlProfileKnockTcp.IsVisible = isTcp;
            PnlProfileKnockIcmp.IsVisible = !isTcp;
        };
        BtnGenerateKnockSignature.Click += (_, _) =>
        {
            TxtProfileKnockSignature.Text = IcmpKnock.GenerateSignature();
        };

        ChkProfileEnableWol.IsCheckedChanged += (_, _) =>
        {
            PnlWolDetails.IsVisible = ChkProfileEnableWol.IsChecked == true;
        };
        TxtProfileWolMac.LostFocus += (_, _) =>
        {
            if (MacAddressHelper.TryNormalizeMac(TxtProfileWolMac.Text, out string formatted, out _))
            {
                TxtProfileWolMac.Text = formatted;
            }
        };

        BtnDeleteProfile.Click += (_, _) =>
        {
            if (_editingProfile != null)
            {
                TxtConfirmDeleteMessage.Text = $"Are you sure you want to delete '{_editingProfile.Name}' ({_editingProfile.Host})? This cannot be undone.";
                OverlayConfirmDelete.IsVisible = true;
            }
        };
        BtnCancelDelete.Click += (_, _) => OverlayConfirmDelete.IsVisible = false;
        BtnConfirmDelete.Click += (_, _) =>
        {
            OverlayConfirmDelete.IsVisible = false;
            ConfirmDeleteProfile();
        };

        CmbProfileResolution.SelectionChanged += (_, _) =>
        {
            int idx = CmbProfileResolution.SelectedIndex;
            PnlProfileCustomRes.IsVisible = idx == 6;
            TxtProfileMatchScreenWarning.IsVisible = idx == 7;
        };

        PanelProfileEditor.AddHandler(InputElement.GotFocusEvent, OnEditorChildGotFocus, RoutingStrategies.Bubble);
        PanelSettings.AddHandler(InputElement.GotFocusEvent, OnEditorChildGotFocus, RoutingStrategies.Bubble);

        BtnTopCloseSettings.Click += (_, _) =>
        {
            PanelSettings.IsVisible = false;
            PanelUnlocked.IsVisible = true;
            RefreshBackupReminder();
        };
        BtnToggleBiometrics.Click += async (_, _) => await ToggleBiometricsAsync();
        BtnExportVault.Click += async (_, _) => await ExportVaultFileAsync();
        BtnShareVault.Click += async (_, _) => await ShareVaultBackupAsync();
        BtnImportVault.Click += async (_, _) => await RestoreVaultFromFileAsync();
        BtnCancelRestoreVault.Click += (_, _) =>
        {
            _stagedRestoreBytes = null;
            _stagedRestoreVaultFile = null;
            OverlayConfirmRestoreVault.IsVisible = false;
        };
        BtnConfirmRestoreVault.Click += async (_, _) => await ExecuteVaultRestoreAsync();
        BtnCancelVerifyBackupPass.Click += (_, _) =>
        {
            OverlayVerifyBackupPassword.IsVisible = false;
            _stagedRestoreBytes = null;
            _stagedRestoreVaultFile = null;
        };
        BtnSubmitVerifyBackupPass.Click += async (_, _) => await SubmitVerifyBackupPasswordAsync();
        TxtVerifyBackupPass.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter) await SubmitVerifyBackupPasswordAsync();
        };
        BtnRegenerateRecoveryCode.Click += (_, _) =>
        {
            TxtVerifyPassForRecovery.Text = "";
            TxtVerifyPassForRecoveryError.IsVisible = false;
            OverlayPromptPasswordForRecovery.IsVisible = true;
        };
        BtnCancelVerifyPassForRecovery.Click += (_, _) => OverlayPromptPasswordForRecovery.IsVisible = false;
        BtnSubmitVerifyPassForRecovery.Click += async (_, _) => await SubmitRegenerateRecoveryCodeAsync();
        BtnChangeMasterPassword.Click += async (_, _) => await ChangeMasterPasswordAsync();

        ChkSettingsAllowScreenshots.IsCheckedChanged += (_, _) =>
        {
            if (_suppressSettingsSave) return;
            AppPrefs.SetBool(AppPrefs.KeyAllowScreenshots, ChkSettingsAllowScreenshots.IsChecked == true);
            MainActivity.Instance?.ApplyScreenSecurity();
        };

        CmbSettingsAutoLock.SelectionChanged += (_, _) => SaveSettingsDefaults();
        ChkSettingsLockOnBackground.IsCheckedChanged += (_, _) => SaveSettingsDefaults();
        CmbSettingsResolution.SelectionChanged += (_, _) =>
        {
            if (!_suppressSettingsSave && CmbSettingsResolution.SelectedIndex == 5)
            {
                ChkSettingsPreserveNative.IsChecked = false;
            }
            TxtSettingsMatchScreenWarning.IsVisible = CmbSettingsResolution.SelectedIndex == 5;
            UpdateSettingsPreserveNativeHint();
            SaveSettingsDefaults();
        };
        ChkSettingsAllowClipboard.IsCheckedChanged += (_, _) => SaveSettingsDefaults();
        ChkSettingsPreserveNative.IsCheckedChanged += (_, _) =>
        {
            UpdateSettingsPreserveNativeHint();
            SaveSettingsDefaults();
        };
        ChkSettingsVerifyCert.IsCheckedChanged += (_, _) =>
        {
            if (_suppressSettingsSave) return;
            AppPrefs.SetBool(AppPrefs.KeyVerifyCertificates, ChkSettingsVerifyCert.IsChecked == true);
        };
        ChkSettingsPreflight.IsCheckedChanged += (_, _) =>
        {
            if (_suppressSettingsSave) return;
            AppPrefs.SetBool(AppPrefs.KeyPreflightEnabled, ChkSettingsPreflight.IsChecked == true);
        };

        BtnSkipWolWait.Click += (_, _) => SkipWolWait();
        BtnCancelLaunch.Click += (_, _) => CancelLaunch();
        BtnLaunchRetry.Click += (_, _) => _launchFailureTcs?.TrySetResult(true);
        BtnSwitchSessionCancel.Click += (_, _) => _switchSessionTcs?.TrySetResult(false);
        BtnSwitchSessionConfirm.Click += (_, _) => _switchSessionTcs?.TrySetResult(true);
        BtnLaunchConnectAnyway.Click += (_, _) => _unreachableChoiceTcs?.TrySetResult(UnreachableChoice.ConnectAnyway);
        BtnLaunchRetryProbe.Click += (_, _) => _unreachableChoiceTcs?.TrySetResult(UnreachableChoice.Retry);
        BtnLaunchSendWol.Click += (_, _) => _unreachableChoiceTcs?.TrySetResult(UnreachableChoice.SendWol);

        BtnSkipRepairBiometrics.Click += (_, _) =>
        {
            _pendingSealRepair = false;
            OverlayRepairBiometrics.IsVisible = false;
        };
        BtnDoRepairBiometrics.Click += async (_, _) => await RepairBiometricSealAsync();
    }

    private void OnEditorChildGotFocus(object? sender, GotFocusEventArgs e)
    {
        if (e.Source is not Control c) return;
        Dispatcher.UIThread.Post(() =>
        {
            try { c.BringIntoView(); } catch { }
        }, DispatcherPriority.Background);
    }

    private void SetAdvancedVisible(bool visible)
    {
        PnlProfileAdvanced.IsVisible = visible;
        BtnToggleAdvanced.Content = visible
            ? "▾  Advanced options (display, wake-on-LAN, gateway, notes)"
            : "▸  Advanced options (display, wake-on-LAN, gateway, notes)";
    }


    private string CurrentEditorResolutionLabel()
    {
        int idx = CmbProfileResolution.SelectedIndex;
        return idx switch
        {
            0 => CurrentSettingsResolutionLabel(),
            1 => "1920x1080",
            2 => "2560x1440",
            3 => "3840x2160",
            4 => "1440x900",
            5 => "1280x720",
            6 => $"{(string.IsNullOrWhiteSpace(TxtProfileCustomWidth.Text) ? "1920" : TxtProfileCustomWidth.Text.Trim())}x{(string.IsNullOrWhiteSpace(TxtProfileCustomHeight.Text) ? "1080" : TxtProfileCustomHeight.Text.Trim())}",
            7 => "Match Phone Screen",
            _ => CurrentSettingsResolutionLabel()
        };
    }

    private string CurrentSettingsResolutionLabel()
    {
        return CmbSettingsResolution.SelectedIndex switch
        {
            1 => "2560x1440",
            2 => "3840x2160",
            3 => "1440x900",
            4 => "1280x720",
            5 => "your phone's screen size",
            _ => "1920x1080"
        };
    }

    private void UpdateSettingsPreserveNativeHint()
    {
        string res = CurrentSettingsResolutionLabel();
        bool deviceNative = CmbSettingsResolution.SelectedIndex == 5;

        ChkSettingsPreserveNative.Content = deviceNative
            ? "Keep native size by default (not applicable when matching the phone screen)"
            : $"Keep native {res} by default (never squash or distort - scroll to view)";

        if (ChkSettingsPreserveNative.IsChecked == true)
        {
            TxtSettingsPreserveNativeHint.Text = deviceNative
                ? "The remote desktop is resized to fit your phone, so there is nothing to preserve."
                : $"Requests native {res} desktop without squashing or distortion.";
            TxtSettingsPreserveNativeHint.Foreground = new SolidColorBrush(Color.Parse("#2FBF71"));
        }
        else
        {
            TxtSettingsPreserveNativeHint.Text = deviceNative
                ? "The remote desktop is resized to match your phone screen."
                : $"Auto-fit: scales {res} remote desktop to fit phone screen. Apps and icons will appear smaller.";
            TxtSettingsPreserveNativeHint.Foreground = new SolidColorBrush(Color.Parse("#E5A93C"));
        }
    }

    private void SetupPasswordToggle(TextBox tb, Button btn)
    {
        btn.IsVisible = false;
        btn.Click += (_, _) =>
        {
            if (tb.PasswordChar == '\0')
            {
                tb.PasswordChar = '●';
                btn.Content = "👁";
            }
            else
            {
                tb.PasswordChar = '\0';
                btn.Content = "🙈";
            }
        };
    }

    private static void RestrictToDigits(TextBox tb)
    {
        tb.TextInput += (_, e) =>
        {
            if (e.Text != null && !e.Text.All(char.IsDigit))
            {
                e.Handled = true;
            }
        };
    }


    public bool HandleBackPressed()
    {
        NotifyUserActivity();

        if (OverlayRepairBiometrics.IsVisible)
        {
            _pendingSealRepair = false;
            OverlayRepairBiometrics.IsVisible = false;
            return true;
        }

        if (OverlayEndSession.IsVisible)
        {
            OverlayEndSession.IsVisible = false;
            return true;
        }

        if (OverlayConfirmSwitchSession.IsVisible)
        {
            _switchSessionTcs?.TrySetResult(false);
            return true;
        }

        if (OverlayPromptPasswordForRecovery.IsVisible)
        {
            OverlayPromptPasswordForRecovery.IsVisible = false;
            return true;
        }

        if (OverlayConfirmDiscardProfile.IsVisible)
        {
            OverlayConfirmDiscardProfile.IsVisible = false;
            return true;
        }

        if (OverlayVerifyBackupPassword.IsVisible)
        {
            OverlayVerifyBackupPassword.IsVisible = false;
            TxtVerifyBackupPass.Text = "";
            _stagedRestoreBytes = null;
            _stagedRestoreVaultFile = null;
            return true;
        }

        if (OverlayConfirmRestoreVault.IsVisible)
        {
            OverlayConfirmRestoreVault.IsVisible = false;
            _stagedRestoreBytes = null;
            _stagedRestoreVaultFile = null;
            return true;
        }

        if (OverlayConfirmDelete.IsVisible)
        {
            OverlayConfirmDelete.IsVisible = false;
            return true;
        }

        if (OverlayLaunch.IsVisible)
        {
            CancelLaunch();
            return true;
        }

        if (PanelProfileEditor.IsVisible)
        {
            OnCancelProfileEditor();
            return true;
        }

        if (PanelSettings.IsVisible)
        {
            PanelSettings.IsVisible = false;
            PanelUnlocked.IsVisible = true;
            RefreshBackupReminder();
            return true;
        }

        if (PanelRecoveryUnlock.IsVisible)
        {
            ShowLockScreen();
            return true;
        }

        if (PanelRecoveryDisplay.IsVisible)
        {
            if (ChkConfirmRecoverySaved.IsChecked == true && _payload != null)
            {
                FinishRecoveryAcknowledgement();
            }
            else
            {
                TxtRecoveryGateHint.Text = "Save the code first, then tick the box below it. If you lose this code and forget your master password, the vault can never be opened again.";
                TxtRecoveryGateHint.Foreground = new SolidColorBrush(Color.Parse("#E8A030"));
            }
            return true;
        }

        if (PanelUnlocked.IsVisible && !string.IsNullOrEmpty(TxtSearch.Text))
        {
            _searchCts?.Cancel();
            TxtSearch.Text = "";
            RefreshProfilesList();
            return true;
        }

        return false;
    }

    private void FinishRecoveryAcknowledgement()
    {
        _activeRecoveryCode = "";
        _ = AcknowledgeRecoveryCodeAsync();
        PanelRecoveryDisplay.IsVisible = false;
        SwitchToUnlocked();
    }

    private async Task AcknowledgeRecoveryCodeAsync()
    {
        string? error = await SaveVaultAsync(() =>
        {
            if (_payload == null || string.IsNullOrEmpty(_payload.PendingRecoveryCode)) return false;
            _payload.PendingRecoveryCode = "";
            return true;
        });
        if (error != null) ShowToast("Changes were not saved: " + error);
    }

    public bool IsVaultUnlocked => _masterKey != null;
    private bool _pendingResumeAfterUnlock;

    public void AutoLockIfUnlocked()
    {
        if (_masterKey != null)
        {
            LockVault();
        }
    }

    public void PromptUnlockForSessionResume()
    {
        _pendingResumeAfterUnlock = true;
        if (_masterKey != null)
        {
            _pendingResumeAfterUnlock = false;
            RdpLauncher.ResumeRemoteDesktop(AndroidContext);
            return;
        }

        _biometricPromptSuppressed = false;
        if (!PanelLocked.IsVisible)
        {
            ShowLockScreen();
        }
        if (FindDeviceSeal() != null)
        {
            RequestBiometricPrompt();
        }
    }

    private void RequestBiometricPrompt()
    {
        if (_biometricInFlight) return;
        Dispatcher.UIThread.Post(async () =>
        {
            if (_masterKey != null || !PanelLocked.IsVisible || _biometricInFlight) return;
            if (MainActivity.Instance?.IsInForeground != true)
            {
                _biometricPromptPending = true;
                return;
            }
            await UnlockWithBiometricsAsync();
        }, DispatcherPriority.Background);
    }

    private void ShowPanel(Control panel)
    {
        PanelFirstRun.IsVisible = panel == PanelFirstRun;
        PanelRecoveryDisplay.IsVisible = panel == PanelRecoveryDisplay;
        PanelLocked.IsVisible = panel == PanelLocked;
        PanelRecoveryUnlock.IsVisible = panel == PanelRecoveryUnlock;
        PanelUnlocked.IsVisible = panel == PanelUnlocked;
        PanelProfileEditor.IsVisible = panel == PanelProfileEditor;
        PanelSettings.IsVisible = panel == PanelSettings;
    }


    private void CheckInitialVaultState()
    {
        if (_masterKey != null)
        {
            LockVault();
            return;
        }

        if (!File.Exists(VaultPath))
        {
            ShowFirstRunWizard();
        }
        else
        {
            ShowLockScreen();
        }
    }

    private void ShowFirstRunWizard()
    {
        ShowPanel(PanelFirstRun);
        TxtFirstRunPass.Text = "";
        TxtFirstRunPass.PasswordChar = '●';
        TxtFirstRunConfirm.Text = "";
        TxtFirstRunConfirm.PasswordChar = '●';
        TxtFirstRunError.IsVisible = false;
        PnlFirstRunProgress.IsVisible = false;
        BtnFirstRunCreate.IsEnabled = true;

        string? unavailable = AndroidHardwareKeyStore.DescribeBiometricUnavailability(MainActivity.Instance);
        bool bioAvail = unavailable == null;
        ChkFirstRunBiometrics.IsChecked = bioAvail;
        ChkFirstRunBiometrics.IsEnabled = bioAvail;
        if (!bioAvail)
        {
            ChkFirstRunBiometrics.Content = "Fingerprint / Face Unlock unavailable";
            TxtFirstRunBiometricsHint.Text = unavailable + " You can still create the vault and turn this on later in Settings.";
            TxtFirstRunBiometricsHint.Foreground = new SolidColorBrush(Color.Parse("#E5A93C"));
        }
    }

    private async Task CreateVaultFirstTimeAsync()
    {
        string pass = TxtFirstRunPass.Text ?? "";
        string confirm = TxtFirstRunConfirm.Text ?? "";

        if (pass.Length < 10)
        {
            TxtFirstRunError.Text = "Master password must be at least 10 characters.";
            TxtFirstRunError.IsVisible = true;
            return;
        }

        if (pass != confirm)
        {
            TxtFirstRunError.Text = "Passwords do not match. Please re-enter.";
            TxtFirstRunError.IsVisible = true;
            return;
        }

        TxtFirstRunError.IsVisible = false;
        PnlFirstRunProgress.IsVisible = true;
        BtnFirstRunCreate.IsEnabled = false;

        string recoveryCode = "";
        var payload = new VaultPayload();
        payload.Settings.SuppressCertWarnings = false;
        payload.Settings.DefaultResolution = "1920x1080";
        payload.Settings.DefaultWidth = 1920;
        payload.Settings.DefaultHeight = 1080;
        payload.Settings.DefaultSmartSizing = false;
        payload.Settings.DefaultUseMultiMon = false;
        payload.Settings.DefaultAllowClipboard = false;

        payload.Settings.LockMinutes = 1;
        payload.Settings.LockImmediatelyOnBackground = true;

        try
        {
            var file = await Task.Run(() => VaultCrypto.CreateVault(pass, payload, VaultPath, out recoveryCode, retainRecoveryUntilAcknowledged: true));
            var (masterKey, verifyPayload) = await Task.Run(() => VaultCrypto.Open(file, pass));
            verifyPayload.ClearSensitiveMemory();

            _vaultFile = file;
            _masterKey = masterKey;
            _payload = payload;
            ApplyLockSettingsToActivity();

            if (ChkFirstRunBiometrics.IsChecked == true && MainActivity.Instance != null)
            {
                var enroll = await AndroidHardwareKeyStore.EnrollAndSealAsync(
                    MainActivity.Instance, masterKey,
                    "Protect your vault",
                    "Confirm your fingerprint or face to seal the master key in this phone's security chip",
                    "Skip for now");

                if (enroll.Success && enroll.Seal != null && enroll.KeyId != null)
                {
                    var seals = new List<SealEntry>
                    {
                        new SealEntry
                        {
                            MachineId = VaultCrypto.CurrentMachineId(),
                            KeyId = enroll.KeyId,
                            TpmBlob = enroll.Seal
                        }
                    };
                    await RunVaultSaveAsync(() => VaultCrypto.Save(file, masterKey, payload, VaultPath, newSeals: seals));
                    file.Seals = seals;
                    _vaultFile = file;
                }
                else if (!enroll.Cancelled && !string.IsNullOrEmpty(enroll.Error))
                {
                    AppLog.Warn("Biometric enrolment skipped: " + enroll.Error);
                }
            }

            AppPrefs.MarkVaultChanged();
            ShowRecoveryDisplay(recoveryCode);
        }
        catch (Exception ex)
        {
            TxtFirstRunError.Text = "Failed to create vault: " + ex.Message;
            TxtFirstRunError.IsVisible = true;
        }
        finally
        {
            PnlFirstRunProgress.IsVisible = false;
            BtnFirstRunCreate.IsEnabled = true;
        }
    }

    private void ShowRecoveryDisplay(string code)
    {
        _activeRecoveryCode = RecoveryCode.Normalize(code);
        TxtRecoveryDisplayCode.Text = RecoveryCode.Format(_activeRecoveryCode);
        TxtCopyNotice.IsVisible = false;
        ChkConfirmRecoverySaved.IsChecked = false;
        BtnFinishSetupAndEnter.IsEnabled = false;
        TxtRecoveryGateHint.Text = "The Back button is disabled on this screen until the box above is ticked - losing this code means losing the vault.";
        TxtRecoveryGateHint.Foreground = new SolidColorBrush(Color.Parse("#8A8A93"));
        ShowPanel(PanelRecoveryDisplay);
    }

    private void CopyRecoveryCodeToClipboard()
    {
        if (string.IsNullOrEmpty(_activeRecoveryCode)) return;
        CopySensitiveTextToClipboard(RecoveryCode.Format(_activeRecoveryCode), "RDP Vault Recovery Code");
        ShowRecoveryNotice("Copied. The clipboard clears itself in 60 seconds - paste it somewhere safe now.", true);
    }

    private void ShowRecoveryNotice(string text, bool good)
    {
        TxtCopyNotice.Text = text;
        TxtCopyNotice.Foreground = new SolidColorBrush(Color.Parse(good ? "#2FBF71" : "#FF6B6B"));
        TxtCopyNotice.IsVisible = true;
    }

    private async Task SaveRecoveryCodeToFileAsync()
    {
        if (string.IsNullOrEmpty(_activeRecoveryCode)) return;

        try
        {
            var top = TopLevel.GetTopLevel(this);
            if (top == null) return;

            MainActivity.Instance?.BeginExternalActivity();
            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save recovery code",
                DefaultExtension = "txt",
                SuggestedFileName = $"rdpvault_recovery_{DateTime.Now:yyyyMMdd_HHmm}.txt"
            });

            if (file == null) return;
            if (string.IsNullOrEmpty(_activeRecoveryCode)) return;

            string body =
                "RDP VAULT - EMERGENCY RECOVERY CODE\r\n" +
                "Created: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "\r\n\r\n" +
                RecoveryCode.Format(_activeRecoveryCode) + "\r\n\r\n" +
                "Anyone holding this code can unlock the vault. Store it somewhere private,\r\n" +
                "and somewhere other than the phone the vault lives on.\r\n";

            await using var stream = await file.OpenWriteAsync();
            byte[] bytes = Encoding.UTF8.GetBytes(body);
            await stream.WriteAsync(bytes);

            ShowRecoveryNotice("Saved. Move it somewhere off this phone when you can.", true);
        }
        catch (Exception ex)
        {
            ShowRecoveryNotice("Could not save the file: " + ex.Message, false);
        }
    }

    private void ShareRecoveryCodeText()
    {
        if (string.IsNullOrEmpty(_activeRecoveryCode)) return;

        try
        {
            var intent = new global::Android.Content.Intent(global::Android.Content.Intent.ActionSend);
            intent.SetType("text/plain");
            intent.PutExtra(global::Android.Content.Intent.ExtraSubject, "RDP Vault recovery code");
            intent.PutExtra(global::Android.Content.Intent.ExtraText, RecoveryCode.Format(_activeRecoveryCode));

            var chooser = global::Android.Content.Intent.CreateChooser(intent, "Send recovery code to...");
            chooser?.AddFlags(global::Android.Content.ActivityFlags.NewTask);

            MainActivity.Instance?.BeginExternalActivity();
            AndroidContext.StartActivity(chooser);
            ShowRecoveryNotice("Sent to the share sheet.", true);
        }
        catch (Exception ex)
        {
            ShowRecoveryNotice("Could not open the share sheet: " + ex.Message, false);
        }
    }


    private void ShowLockScreen()
    {
        ShowPanel(PanelLocked);
        TxtPassword.Text = "";
        TxtPassword.PasswordChar = '●';
        TxtLockNotice.IsVisible = false;
        TxtLockError.IsVisible = false;
        PnlUnlockProgress.IsVisible = false;
        BtnUnlock.IsEnabled = true;

        try
        {
            if (File.Exists(VaultPath))
            {
                byte[] raw = File.ReadAllBytes(VaultPath);
                _vaultFile = VaultValidation.Read(raw);
            }
        }
        catch
        {
            _vaultFile = null;
        }

        var seal = FindDeviceSeal();
        string lastAuth = AppPrefs.GetString(KeyLastAuthMethod, "Biometric");

        if (seal != null)
        {
            BtnSwitchToBiometric.IsVisible = true;
            if (lastAuth == "Biometric")
            {
                PnlBiometricCard.IsVisible = true;
                CardPasswordUnlock.IsVisible = false;
                if (!_biometricPromptSuppressed && MainActivity.Instance != null)
                {
                    RequestBiometricPrompt();
                }
            }
            else
            {
                PnlBiometricCard.IsVisible = false;
                CardPasswordUnlock.IsVisible = true;
            }
        }
        else
        {
            PnlBiometricCard.IsVisible = false;
            CardPasswordUnlock.IsVisible = true;
            BtnSwitchToBiometric.IsVisible = false;
        }
    }

    private SealEntry? FindDeviceSeal()
    {
        string machineId = VaultCrypto.CurrentMachineId();
        return _vaultFile?.Seals?.FirstOrDefault(s =>
            s.MachineId == machineId && !string.IsNullOrEmpty(s.KeyId) && !string.IsNullOrEmpty(s.TpmBlob));
    }

    private async Task UnlockWithBiometricsAsync()
    {
        var activity = MainActivity.Instance;
        var vaultFile = _vaultFile;
        if (activity == null || vaultFile == null || _biometricInFlight) return;
        _biometricInFlight = true;
        _biometricPromptPending = false;
        try
        {
            await UnlockWithBiometricsCoreAsync(activity, vaultFile);
        }
        finally
        {
            _biometricInFlight = false;
        }
    }

    private async Task UnlockWithBiometricsCoreAsync(MainActivity activity, VaultFile vaultFile)
    {
        TxtLockNotice.IsVisible = false;

        var seal = FindDeviceSeal();
        if (seal == null)
        {
            TxtLockError.Text = "Fingerprint unlock is not set up on this device. Use your master password.";
            TxtLockError.IsVisible = true;
            CardPasswordUnlock.IsVisible = true;
            PnlBiometricCard.IsVisible = false;
            return;
        }

        var result = await AndroidHardwareKeyStore.AuthenticateAndUnsealAsync(
            activity,
            seal.KeyId,
            seal.TpmBlob,
            "Unlock RDP Vault",
            "Confirm your fingerprint or face to open your connections",
            "Use Master Password");

        if (result.Success && result.MasterKey != null)
        {
            try
            {
                var payload = VaultCrypto.OpenPayload(vaultFile, result.MasterKey);
                _unlockThrottle.Clear(vaultFile, VaultPath);
                _masterKey = result.MasterKey;
                _payload = payload;
                _biometricPromptSuppressed = false;
                AppPrefs.SetString(KeyLastAuthMethod, "Biometric");
                ApplyLockSettingsToActivity();
                SwitchToUnlocked();
                UpgradeLegacyBiometricSealIfNeeded(seal);
            }
            catch (Exception ex)
            {
                CryptographicOperations.ZeroMemory(result.MasterKey);
                TxtLockError.Text = "The vault could not be opened with the stored key: " + ex.Message;
                TxtLockError.IsVisible = true;
                CardPasswordUnlock.IsVisible = true;
                PnlBiometricCard.IsVisible = false;
            }
            return;
        }

        _biometricPromptSuppressed = true;
        CardPasswordUnlock.IsVisible = true;
        PnlBiometricCard.IsVisible = false;

        if (result.Invalidated)
        {
            _pendingSealRepair = true;
            TxtLockError.Text = "Fingerprint unlock stopped working - a new fingerprint or face was added to this phone, or Android was updated. Unlock with your master password and RDP Vault will offer to set it up again.";
            TxtLockError.IsVisible = true;
            return;
        }

        if (!result.Cancelled && !string.IsNullOrEmpty(result.Error))
        {
            TxtLockError.Text = "Fingerprint unlock: " + result.Error;
            TxtLockError.IsVisible = true;
        }
    }

    private async Task UnlockWithPasswordAsync()
    {
        string password = TxtPassword.Text ?? "";
        if (string.IsNullOrEmpty(password))
        {
            TxtLockError.Text = "Please enter your master password.";
            TxtLockError.IsVisible = true;
            return;
        }

        PnlUnlockProgress.IsVisible = true;
        BtnUnlock.IsEnabled = false;
        TxtLockNotice.IsVisible = false;
        TxtLockError.IsVisible = false;

        VaultFile? file = null;
        try
        {
            if (!File.Exists(VaultPath))
            {
                ShowFirstRunWizard();
                return;
            }

            byte[] raw = await File.ReadAllBytesAsync(VaultPath);
            file = VaultValidation.Read(raw);

            var remaining = _unlockThrottle.Remaining(file);
            if (remaining.TotalSeconds > 0.5)
            {
                int sec = (int)Math.Ceiling(remaining.TotalSeconds);
                TxtLockError.Text = $"Too many failed attempts. Please wait {sec} second{(sec == 1 ? "" : "s")}.";
                TxtLockError.IsVisible = true;
                return;
            }
            if (_unlockThrottle.BlockedReason(file, VaultPath) is { } blockedReason)
            {
                TxtLockError.Text = blockedReason;
                TxtLockError.IsVisible = true;
                return;
            }

            var (master, payload) = await Task.Run(() => VaultCrypto.Open(file, password));
            _unlockThrottle.Clear(file, VaultPath);
            _vaultFile = file;
            _masterKey = master;
            _payload = payload;
            ApplyLockSettingsToActivity();

            TxtPassword.Text = "";
            _biometricPromptSuppressed = false;
            AppPrefs.SetString(KeyLastAuthMethod, "Password");

            string machineId = VaultCrypto.CurrentMachineId();
            var deviceSeal = file.Seals?.FirstOrDefault(s => s.MachineId == machineId);
            if (deviceSeal != null && (string.IsNullOrEmpty(deviceSeal.KeyId) || !AndroidHardwareKeyStore.HasKey(deviceSeal.KeyId)))
            {
                _pendingSealRepair = true;
            }

            SwitchToUnlocked();

            if (_pendingSealRepair && AndroidHardwareKeyStore.DescribeBiometricUnavailability(MainActivity.Instance) == null)
            {
                OverlayRepairBiometrics.IsVisible = true;
            }
            else if (deviceSeal != null)
            {
                UpgradeLegacyBiometricSealIfNeeded(deviceSeal);
            }
        }
        catch (Exception ex)
        {
            if (file != null && ex is WrongPasswordException)
            {
                try
                {
                    var outcome = _unlockThrottle.Record(file, VaultPath);
                    if (outcome.VaultDestroyed)
                    {
                        _vaultFile = file;
                        HandleSelfDestructTriggered();
                        return;
                    }
                }
                catch { }
            }
            TxtLockError.Text = "Unlock failed: " + (ex is WrongPasswordException
                ? "Incorrect master password."
                : ex is InvalidDataException && file != null
                    ? ex.Message + " Your password was accepted; this attempt was not counted as a failure."
                    : ex.Message);
            TxtLockError.IsVisible = true;
        }
        finally
        {
            PnlUnlockProgress.IsVisible = false;
            BtnUnlock.IsEnabled = true;
        }
    }

    private void HandleSelfDestructTriggered()
    {
        try
        {
            var oldKeyIds = (_vaultFile?.Seals ?? new List<SealEntry>())
                .Select(s => s.KeyId).Where(id => !string.IsNullOrEmpty(id)).ToList();
            foreach (string keyId in oldKeyIds)
            {
                AndroidHardwareKeyStore.DeleteHardwareKey(keyId);
            }
        }
        catch { }

        _payload?.ClearSensitiveMemory();
        _payload = null;
        if (_masterKey != null)
        {
            CryptographicOperations.ZeroMemory(_masterKey);
            _masterKey = null;
        }
        _vaultFile = null;
        AppPrefs.ClearStagedCertPins();
        PendingCertPins.Clear();

        ShowFirstRunWizard();
        TxtFirstRunError.Text = "Self-destruct activated: too many failed unlock attempts permanently erased the vault.";
        TxtFirstRunError.IsVisible = true;
    }

    private void UpgradeLegacyBiometricSealIfNeeded(SealEntry seal)
    {
        if (string.IsNullOrEmpty(seal.KeyId) || !AndroidHardwareKeyStore.IsLegacyNonInvalidatingKey(seal.KeyId)) return;
        if (AndroidHardwareKeyStore.DescribeBiometricUnavailability(MainActivity.Instance) != null) return;
        ShowToast("Security upgrade: confirm your fingerprint or face once more to re-seal the vault key.");
        _ = RepairBiometricSealAsync();
    }

    private async Task RepairBiometricSealAsync()
    {
        OverlayRepairBiometrics.IsVisible = false;
        _pendingSealRepair = false;

        if (MainActivity.Instance == null || _vaultFile == null || _masterKey == null || _payload == null) return;

        string machineId = VaultCrypto.CurrentMachineId();

        var old = _vaultFile.Seals?.FirstOrDefault(s => s.MachineId == machineId);
        string? oldKeyId = string.IsNullOrEmpty(old?.KeyId) ? null : old!.KeyId;

        var enroll = await AndroidHardwareKeyStore.EnrollAndSealAsync(
            MainActivity.Instance, _masterKey,
            "Set up fingerprint unlock again",
            "Confirm your fingerprint or face to re-seal the master key",
            "Cancel");

        if (enroll.Success && enroll.Seal != null && enroll.KeyId != null)
        {
            try
            {
                var seals = (_vaultFile.Seals ?? new List<SealEntry>()).Where(s => s.MachineId != machineId).ToList();
                seals.Add(new SealEntry { MachineId = machineId, KeyId = enroll.KeyId, TpmBlob = enroll.Seal });
                var repairFile = _vaultFile;
                var repairKey = _masterKey;
                var repairPayload = _payload;
                await RunVaultSaveAsync(() => VaultCrypto.Save(repairFile, repairKey, repairPayload, VaultPath, newSeals: seals));
                if (oldKeyId != null && oldKeyId != enroll.KeyId) AndroidHardwareKeyStore.DeleteHardwareKey(oldKeyId);
                TxtUnlockedStatus.Text = "Vault Unlocked (Fingerprint / Face Protected)";
                AppLog.Info("[Biometrics] Successfully repaired biometric seal.");
            }
            catch (Exception ex)
            {
                AndroidHardwareKeyStore.DeleteHardwareKey(enroll.KeyId);
                AppLog.Error($"[Biometrics] Failed to save repaired seal: {ex}");
            }
        }
        else
        {
            AppLog.Warn($"[Biometrics] Re-seal cancelled or failed: {enroll.Error}");
        }
    }

    private void ShowRecoveryUnlock()
    {
        ShowPanel(PanelRecoveryUnlock);
        _isFormattingRecovery = true;
        try { TxtRecoveryInput.Text = ""; }
        finally { _isFormattingRecovery = false; }
        TxtRecoveryCharCount.Text = "0 / 52 characters";
        TxtRecoveryCharCount.Foreground = new SolidColorBrush(Color.Parse("#9A9AA3"));
        TxtRecoveryNewPass.Text = "";
        TxtRecoveryNewPass.PasswordChar = '●';
        BtnToggleRecoveryNewPass.Content = "👁";
        TxtRecoveryConfirmPass.Text = "";
        TxtRecoveryConfirmPass.PasswordChar = '●';
        BtnToggleRecoveryConfirmPass.Content = "👁";
        TxtRecoveryUnlockError.IsVisible = false;
        PnlRecoveryUnlockProgress.IsVisible = false;
    }

    private async Task SubmitRecoveryUnlockAsync()
    {
        string code = RecoveryCode.Normalize(TxtRecoveryInput.Text ?? "");
        string newPass = TxtRecoveryNewPass.Text ?? "";
        string confirmPass = TxtRecoveryConfirmPass.Text ?? "";

        if (code.Length != 52)
        {
            TxtRecoveryUnlockError.Text = $"The recovery code is 52 characters. You have entered {code.Length}.";
            TxtRecoveryUnlockError.IsVisible = true;
            return;
        }

        if (newPass.Length < 10)
        {
            TxtRecoveryUnlockError.Text = "New master password must be at least 10 characters.";
            TxtRecoveryUnlockError.IsVisible = true;
            return;
        }

        if (newPass != confirmPass)
        {
            TxtRecoveryUnlockError.Text = "New passwords do not match.";
            TxtRecoveryUnlockError.IsVisible = true;
            return;
        }

        PnlRecoveryUnlockProgress.IsVisible = true;
        BtnSubmitRecoveryUnlock.IsEnabled = false;
        TxtRecoveryUnlockError.IsVisible = false;

        try
        {
            if (!File.Exists(VaultPath))
            {
                ShowFirstRunWizard();
                return;
            }

            byte[] raw = await File.ReadAllBytesAsync(VaultPath);
            _vaultFile = VaultValidation.Read(raw);

            var remaining = _unlockThrottle.Remaining(_vaultFile);
            if (remaining.TotalSeconds > 0.5)
            {
                int sec = (int)Math.Ceiling(remaining.TotalSeconds);
                TxtRecoveryUnlockError.Text = $"Too many failed attempts. Please wait {sec} second{(sec == 1 ? "" : "s")}.";
                TxtRecoveryUnlockError.IsVisible = true;
                return;
            }
            if (_unlockThrottle.BlockedReason(_vaultFile, VaultPath) is { } recoveryBlocked)
            {
                TxtRecoveryUnlockError.Text = recoveryBlocked;
                TxtRecoveryUnlockError.IsVisible = true;
                return;
            }

            var result = await Task.Run(() => VaultCrypto.OpenWithRecoveryCode(_vaultFile, code));
            if (result == null)
            {
                try
                {
                    var outcome = _unlockThrottle.Record(_vaultFile, VaultPath);
                    if (outcome.VaultDestroyed)
                    {
                        HandleSelfDestructTriggered();
                        return;
                    }
                }
                catch { }

                TxtRecoveryUnlockError.Text = "That recovery code does not match this vault. Check for mistyped characters.";
                TxtRecoveryUnlockError.IsVisible = true;
                return;
            }

            _unlockThrottle.Clear(_vaultFile, VaultPath);
            var (masterKey, payload) = result.Value;

            var oldKeyIds = (_vaultFile.Seals ?? new List<SealEntry>())
                .Select(s => s.KeyId).Where(id => !string.IsNullOrEmpty(id)).ToList();

            string freshCode = "";
            var recoveryVaultFile = _vaultFile;
            int generation = _lockGeneration;
            try
            {
                await RunVaultSaveAsync(() => VaultCrypto.Save(recoveryVaultFile, masterKey, payload, VaultPath,
                    newPassword: newPass, newSeals: new List<SealEntry>(),
                    regenerateRecovery: true, recoveryCodeOut: c => freshCode = c,
                    retainRecoveryUntilAcknowledged: true));
            }
            catch
            {
                CryptographicOperations.ZeroMemory(masterKey);
                payload.ClearSensitiveMemory();
                throw;
            }

            foreach (string keyId in oldKeyIds) AndroidHardwareKeyStore.DeleteHardwareKey(keyId);

            if (generation != _lockGeneration)
            {
                CryptographicOperations.ZeroMemory(masterKey);
                payload.ClearSensitiveMemory();
                return;
            }

            _masterKey = masterKey;
            _payload = payload;
            ApplyLockSettingsToActivity();

            _isFormattingRecovery = true;
            try { TxtRecoveryInput.Text = ""; }
            finally { _isFormattingRecovery = false; }

            AppPrefs.MarkVaultChanged();
            ShowRecoveryDisplay(freshCode);
        }
        catch (Exception ex)
        {
            TxtRecoveryUnlockError.Text = "Recovery failed: " + ex.Message;
            TxtRecoveryUnlockError.IsVisible = true;
        }
        finally
        {
            PnlRecoveryUnlockProgress.IsVisible = false;
            BtnSubmitRecoveryUnlock.IsEnabled = true;
        }
    }

    private void ApplyLockSettingsToActivity()
    {
        if (_payload?.Settings == null) return;
        MainActivity.ConfiguredLockMinutes = _payload.Settings.LockMinutes;
        MainActivity.LockImmediatelyOnBackground = _payload.Settings.LockImmediatelyOnBackground;
    }

    private void SwitchToUnlocked()
    {
        if (!string.IsNullOrEmpty(_payload?.PendingRecoveryCode))
        {
            ShowRecoveryDisplay(_payload.PendingRecoveryCode);
            return;
        }

        ShowPanel(PanelUnlocked);
        ApplyLockSettingsToActivity();
        NotifyUserActivity();
        _biometricPromptPending = false;
        NotifySessionLockStateChanged();

        _ = ApplyPendingCertPinsAsync();

        if (_pendingResumeAfterUnlock)
        {
            _pendingResumeAfterUnlock = false;
            RdpLauncher.ResumeRemoteDesktop(AndroidContext);
            return;
        }

        bool hasBio = FindDeviceSeal() != null;
        TxtUnlockedStatus.Text = hasBio
            ? "Vault Unlocked (Fingerprint / Face Protected)"
            : "Vault Unlocked (Password Mode)";

        RefreshProfilesList();
        RefreshBackupReminder();
        OnAppResumed();
    }

    private void LockVault()
    {
        CancelLaunch();
        _switchSessionTcs?.TrySetResult(false);

        OverlayLaunch.IsVisible = false;
        OverlayConfirmDelete.IsVisible = false;
        OverlayConfirmDiscardProfile.IsVisible = false;
        OverlayVerifyBackupPassword.IsVisible = false;
        OverlayConfirmRestoreVault.IsVisible = false;
        OverlayPromptPasswordForRecovery.IsVisible = false;
        OverlayEndSession.IsVisible = false;
        OverlayRepairBiometrics.IsVisible = false;
        OverlayUpdate.IsVisible = false;
        BannerUpdate.IsVisible = false;

        TxtPassword.Text = "";
        TxtFirstRunPass.Text = "";
        TxtFirstRunConfirm.Text = "";
        TxtRecoveryNewPass.Text = "";
        TxtRecoveryConfirmPass.Text = "";
        TxtRecoveryInput.Text = "";
        TxtSettingsCurrentPass.Text = "";
        TxtSettingsNewPass.Text = "";
        TxtSettingsConfirmPass.Text = "";
        TxtVerifyPassForRecovery.Text = "";
        TxtVerifyBackupPass.Text = "";
        TxtProfilePass.Text = "";
        TxtRecoveryDisplayCode.Text = "";

        _lockGeneration++;
        WipeOrDefer(_masterKey, _payload);
        _payload = null;
        _masterKey = null;
        _vaultFile = null;
        _editingProfile = null;
        _editorInitialState = default;
        _activeLaunchProfile = null;
        _activeRecoveryCode = "";
        _stagedRestoreBytes = null;
        _stagedRestoreVaultFile = null;
        _biometricPromptSuppressed = false;

        PnlProfilesList.Children.Clear();
        TxtSearch.Text = "";

        ShowLockScreen();
        TxtLockNotice.Text = "Vault locked";
        TxtLockNotice.IsVisible = true;
        NotifySessionLockStateChanged();
    }

    private static void NotifySessionLockStateChanged()
    {
        try { RDPVault.Android.Activities.RdpSessionActivity.CurrentInstance?.OnVaultLockStateChanged(); } catch { }
    }


    private static async Task<byte[]?> ReadBoundedAsync(Stream stream)
    {
        int limit = VaultValidation.MaxFileBytes;
        using var ms = new MemoryStream();
        byte[] buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length))) > 0)
        {
            if (ms.Length + read > limit) return null;
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    private void WipeOrDefer(byte[]? key, VaultPayload? payload)
    {
        if (key == null && payload == null) return;
        if (_vaultSavesInFlight > 0)
        {
            _deferredWipes.Add((key, payload));
            return;
        }
        payload?.ClearSensitiveMemory();
        if (key != null) CryptographicOperations.ZeroMemory(key);
    }

    private readonly SemaphoreSlim _vaultWriter = new(1, 1);

    private sealed class VaultWriterLease : IDisposable
    {
        private SemaphoreSlim? _gate;
        public VaultWriterLease(SemaphoreSlim gate) => _gate = gate;
        public void Dispose() => Interlocked.Exchange(ref _gate, null)?.Release();
    }

    private async Task<IDisposable> EnterVaultWriterAsync()
    {
        await _vaultWriter.WaitAsync();
        return new VaultWriterLease(_vaultWriter);
    }

    private async Task RunVaultSaveAsync(Action save)
    {
        using (await EnterVaultWriterAsync())
        {
            await RunVaultSaveHeldAsync(save);
        }
    }

    private async Task RunVaultSaveHeldAsync(Action save)
    {
        _vaultSavesInFlight++;
        try
        {
            await Task.Run(save);
        }
        finally
        {
            if (--_vaultSavesInFlight == 0 && _deferredWipes.Count > 0)
            {
                foreach (var (key, payload) in _deferredWipes)
                {
                    payload?.ClearSensitiveMemory();
                    if (key != null) CryptographicOperations.ZeroMemory(key);
                }
                _deferredWipes.Clear();
            }
        }
    }

    private async Task<string?> SaveVaultHeldAsync()
    {
        var file = _vaultFile;
        var key = _masterKey;
        var payload = _payload;
        if (payload == null || file == null || key == null) return "The vault is locked.";
        try
        {
            await RunVaultSaveHeldAsync(() => VaultCrypto.Save(file, key, payload, VaultPath));
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
        AppPrefs.MarkVaultChanged();
        RefreshBackupReminder();
        return null;
    }

    private async Task<string?> SaveVaultAsync(Func<bool> mutate, Action? rollback = null)
    {
        using (await EnterVaultWriterAsync())
        {
            if (_payload == null || _vaultFile == null || _masterKey == null) return "The vault is locked.";
            if (!mutate()) return null;
            string? error = await SaveVaultHeldAsync();
            if (error != null) rollback?.Invoke();
            return error;
        }
    }

    private static void ShowToast(string message)
    {
        try { global::Android.Widget.Toast.MakeText(AndroidContext, message, global::Android.Widget.ToastLength.Long)?.Show(); }
        catch { }
    }

    private static readonly Dictionary<string, string> PendingCertPins = new();
    private const string GatewayPinSuffix = "|gw";

    public void PersistCertificatePin(string profileId, string fingerprint, bool isGateway)
    {
        if (string.IsNullOrEmpty(profileId) || string.IsNullOrEmpty(fingerprint)) return;
        string key = isGateway ? profileId + GatewayPinSuffix : profileId;
        PendingCertPins[key] = fingerprint;
        AppPrefs.StagePendingCertPin(key, fingerprint);
        _ = ApplyPendingCertPinsAsync();
    }

    private async Task ApplyPendingCertPinsAsync()
    {
        using var writer = await EnterVaultWriterAsync();
        if (_payload?.Profiles == null) return;

        foreach (var (id, fp) in AppPrefs.GetStagedCertPins())
        {
            if (!PendingCertPins.ContainsKey(id))
            {
                PendingCertPins[id] = fp;
            }
        }

        if (PendingCertPins.Count == 0) return;

        var previous = new List<(RdpProfile Profile, string Fingerprint, bool Gateway)>();
        foreach (var (key, fingerprint) in PendingCertPins)
        {
            bool isGateway = key.EndsWith(GatewayPinSuffix, StringComparison.Ordinal);
            string id = isGateway ? key[..^GatewayPinSuffix.Length] : key;
            var target = _payload.Profiles.FirstOrDefault(p => p.Id == id);
            if (target == null) continue;
            if (isGateway)
            {
                previous.Add((target, target.AndroidGatewayCertFingerprint, true));
                target.AndroidGatewayCertFingerprint = fingerprint;
            }
            else
            {
                previous.Add((target, target.AndroidCertFingerprint, false));
                target.AndroidCertFingerprint = fingerprint;
            }
        }

        if (previous.Count == 0)
        {
            PendingCertPins.Clear();
            AppPrefs.ClearStagedCertPins();
            return;
        }

        if (await SaveVaultHeldAsync() == null)
        {
            PendingCertPins.Clear();
            AppPrefs.ClearStagedCertPins();
        }
        else
        {
            foreach (var (profile, fingerprint, gateway) in previous)
            {
                if (gateway) profile.AndroidGatewayCertFingerprint = fingerprint;
                else profile.AndroidCertFingerprint = fingerprint;
            }
        }
    }

    public async Task<bool> PersistProfileSignInAsync(string profileId, string userName, char[] password)
    {
        using var writer = await EnterVaultWriterAsync();
        if (_payload?.Profiles == null || password.Length == 0) return false;
        var target = _payload.Profiles.FirstOrDefault(p => p.Id == profileId);
        if (target == null) return false;

        string previousPassword = target.Password;
        string previousUser = target.Username;
        target.Password = new string(password);
        if (!string.IsNullOrWhiteSpace(userName)) target.Username = userName;

        if (await SaveVaultHeldAsync() == null) return true;
        target.Password = previousPassword;
        target.Username = previousUser;
        return false;
    }

    private void RefreshBackupReminder()
    {
        bool hasProfiles = (_payload?.Profiles?.Count ?? 0) > 0;
        BannerBackupReminder.IsVisible = PanelUnlocked.IsVisible && hasProfiles && AppPrefs.ShouldNagAboutBackup();
        OnUnlockedSurfaceShownForUpdates();
    }

    private void RefreshProfilesList()
    {
        PnlProfilesList.Children.Clear();
        if (_payload?.Profiles == null || _payload.Profiles.Count == 0)
        {
            TxtEmptyProfiles.Text = "No connections yet. Tap '+ Add' above to configure your first computer.";
            TxtEmptyProfiles.IsVisible = true;
            return;
        }

        string query = TxtSearch.Text?.Trim() ?? "";
        var profiles = _payload.Profiles.AsEnumerable();

        if (!string.IsNullOrEmpty(query))
        {
            profiles = profiles.Where(p =>
                p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Host.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Username.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.GatewayHost.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Notes.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        var list = profiles.ToList();
        if (list.Count == 0)
        {
            TxtEmptyProfiles.Text = $"No connections found matching '{query}'.";
            TxtEmptyProfiles.IsVisible = true;
        }
        else
        {
            TxtEmptyProfiles.IsVisible = false;
            foreach (var profile in list)
            {
                PnlProfilesList.Children.Add(CreateProfileCard(profile));
            }
        }
    }

    private Control CreateProfileCard(RdpProfile profile)
    {
        var border = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#141417")),
            CornerRadius = new CornerRadius(8),
            BorderBrush = new SolidColorBrush(Color.Parse("#2E2E35")),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16, 14),
            Margin = new Thickness(0, 0, 0, 8),
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand)
        };

        var rootStack = new StackPanel { Spacing = 10 };

        var infoStack = new StackPanel { Spacing = 2 };

        var nameBlock = new TextBlock
        {
            Text = profile.Name,
            FontSize = 18,
            FontWeight = FontWeight.Bold,
            Foreground = new SolidColorBrush(Color.Parse("#FFFFFF")),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        infoStack.Children.Add(nameBlock);

        var subBlock = new TextBlock
        {
            Text = profile.CardSubtitle,
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.Parse("#8E8E98")),
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        infoStack.Children.Add(subBlock);

        rootStack.Children.Add(infoStack);

        var actionsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };

        var btnConnect = new Button
        {
            Content = "Connect",
            Background = new SolidColorBrush(Color.Parse("#005FB8")),
            Foreground = Brushes.White,
            CornerRadius = new CornerRadius(6),
            MinHeight = 44,
            Padding = new Thickness(20, 8),
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            FontWeight = FontWeight.SemiBold,
            FontSize = 14
        };
        Avalonia.Automation.AutomationProperties.SetName(btnConnect, $"Connect to {profile.Name}");
        btnConnect.Click += async (_, e) =>
        {
            e.Handled = true;
            await StartSessionAsync(profile);
        };
        actionsRow.Children.Add(btnConnect);

        var btnEdit = new Button
        {
            Content = "✏ Edit",
            Background = new SolidColorBrush(Color.Parse("#1C1C21")),
            Foreground = new SolidColorBrush(Color.Parse("#EDEDED")),
            BorderBrush = new SolidColorBrush(Color.Parse("#2E2E35")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            MinHeight = 44,
            Padding = new Thickness(14, 8),
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            FontSize = 13
        };
        Avalonia.Automation.AutomationProperties.SetName(btnEdit, $"Edit {profile.Name}");
        btnEdit.Click += (_, e) =>
        {
            e.Handled = true;
            ShowProfileEditor(profile);
        };
        actionsRow.Children.Add(btnEdit);

        rootStack.Children.Add(actionsRow);
        border.Child = rootStack;

        border.Tapped += async (_, e) =>
        {
            if (e.Handled) return;
            if (e.Source is Avalonia.Visual v && Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<Button>(v, includeSelf: true) != null) return;
            e.Handled = true;
            await StartSessionAsync(profile);
        };

        return border;
    }

    private void CaptureProfileEditorInitialState()
    {
        _editorInitialState = new ProfileEditorState
        {
            Name = TxtProfileName.Text ?? "",
            Host = TxtProfileHost.Text ?? "",
            Port = TxtProfilePort.Text ?? "3389",
            User = TxtProfileUser.Text ?? "",
            Pass = TxtProfilePass.Text ?? "",
            Gateway = TxtProfileGateway.Text ?? "",
            ResIndex = CmbProfileResolution.SelectedIndex,
            CustomWidth = TxtProfileCustomWidth.Text ?? "1920",
            CustomHeight = TxtProfileCustomHeight.Text ?? "1080",
            AllowClipboard = ChkClipboard.IsChecked == true,
            EnableWol = ChkProfileEnableWol.IsChecked == true,
            WolMac = TxtProfileWolMac.Text ?? "",
            WolPort = TxtProfileWolPort.Text ?? "9",
            WolWait = TxtProfileWolWait.Text ?? "25",
            EnableKnock = ChkProfileEnableKnock.IsChecked == true,
            KnockProtocolIndex = CmbProfileKnockProtocol.SelectedIndex,
            KnockTcpPort = TxtProfileKnockTcpPort.Text ?? "7777",
            KnockDelay = TxtProfileKnockDelay.Text ?? "2",
            KnockSignature = TxtProfileKnockSignature.Text ?? "",
            SuppressCertIndex = CmbProfileSuppressCert.SelectedIndex,
            Notes = TxtProfileNotes.Text ?? ""
        };
    }

    private bool HasUnsavedProfileEdits()
    {
        if (!PanelProfileEditor.IsVisible) return false;
        return (TxtProfileName.Text ?? "") != _editorInitialState.Name
            || (TxtProfileHost.Text ?? "") != _editorInitialState.Host
            || (TxtProfilePort.Text ?? "") != _editorInitialState.Port
            || (TxtProfileUser.Text ?? "") != _editorInitialState.User
            || (TxtProfilePass.Text ?? "") != _editorInitialState.Pass
            || (TxtProfileGateway.Text ?? "") != _editorInitialState.Gateway
            || CmbProfileResolution.SelectedIndex != _editorInitialState.ResIndex
            || (TxtProfileCustomWidth.Text ?? "") != _editorInitialState.CustomWidth
            || (TxtProfileCustomHeight.Text ?? "") != _editorInitialState.CustomHeight
            || (ChkClipboard.IsChecked == true) != _editorInitialState.AllowClipboard
            || (ChkProfileEnableWol.IsChecked == true) != _editorInitialState.EnableWol
            || (TxtProfileWolMac.Text ?? "") != _editorInitialState.WolMac
            || (TxtProfileWolPort.Text ?? "") != _editorInitialState.WolPort
            || (TxtProfileWolWait.Text ?? "") != _editorInitialState.WolWait
            || (ChkProfileEnableKnock.IsChecked == true) != _editorInitialState.EnableKnock
            || CmbProfileKnockProtocol.SelectedIndex != _editorInitialState.KnockProtocolIndex
            || (TxtProfileKnockTcpPort.Text ?? "") != _editorInitialState.KnockTcpPort
            || (TxtProfileKnockDelay.Text ?? "") != _editorInitialState.KnockDelay
            || (TxtProfileKnockSignature.Text ?? "") != _editorInitialState.KnockSignature
            || CmbProfileSuppressCert.SelectedIndex != _editorInitialState.SuppressCertIndex
            || (TxtProfileNotes.Text ?? "") != _editorInitialState.Notes;
    }

    private void OnCancelProfileEditor()
    {
        if (HasUnsavedProfileEdits())
        {
            OverlayConfirmDiscardProfile.IsVisible = true;
        }
        else
        {
            PanelProfileEditor.IsVisible = false;
            PanelUnlocked.IsVisible = true;
            RefreshBackupReminder();
        }
    }

    private void ShowProfileEditor(RdpProfile? profile)
    {
        _editingProfile = profile;
        TxtProfileError.IsVisible = false;
        TxtProfilePass.PasswordChar = '●';
        BtnToggleProfilePass.Content = "👁";

        if (profile == null)
        {
            TxtEditorTitle.Text = "New Connection";
            TxtProfileName.Text = "";
            TxtProfileHost.Text = "";
            TxtProfilePort.Text = "3389";
            TxtProfileUser.Text = "";
            TxtProfilePass.Text = "";
            TxtProfileGateway.Text = "";

            CmbProfileResolution.SelectedIndex = 0;
            PnlProfileCustomRes.IsVisible = false;
            TxtProfileMatchScreenWarning.IsVisible = false;
            TxtProfileCustomWidth.Text = "1920";
            TxtProfileCustomHeight.Text = "1080";
            ChkClipboard.IsChecked = _payload?.Settings?.DefaultAllowClipboard ?? false;

            ChkProfileEnableWol.IsChecked = false;
            PnlWolDetails.IsVisible = false;
            TxtProfileWolMac.Text = "";
            TxtProfileWolPort.Text = "9";
            TxtProfileWolWait.Text = "25";
            ChkProfileEnableKnock.IsChecked = false;
            CmbProfileKnockProtocol.SelectedIndex = 0;
            PnlKnockDetails.IsVisible = false;
            PnlProfileKnockTcp.IsVisible = false;
            PnlProfileKnockIcmp.IsVisible = true;
            TxtProfileKnockSignature.Text = "";
            TxtProfileKnockTcpPort.Text = "7777";
            TxtProfileKnockDelay.Text = "2";
            TxtProfileNotes.Text = "";
            CmbProfileSuppressCert.SelectedIndex = 0;
            BtnDeleteProfile.IsVisible = false;
            SetAdvancedVisible(false);
        }
        else
        {
            TxtEditorTitle.Text = "Edit Connection";
            TxtProfileName.Text = profile.Name;
            TxtProfileHost.Text = profile.Host;
            TxtProfilePort.Text = profile.Port.ToString();
            TxtProfileUser.Text = profile.Username;
            TxtProfilePass.Text = profile.Password;
            TxtProfileGateway.Text = profile.GatewayHost;

            string preset = profile.ResolutionPreset ?? "InheritGlobal";
            if (string.IsNullOrWhiteSpace(preset) || string.Equals(preset, "InheritGlobal", StringComparison.OrdinalIgnoreCase))
            {
                CmbProfileResolution.SelectedIndex = 0;
            }
            else if (string.Equals(preset, "1920x1080", StringComparison.OrdinalIgnoreCase) || string.Equals(preset, "FullScreen", StringComparison.OrdinalIgnoreCase))
            {
                CmbProfileResolution.SelectedIndex = 1;
            }
            else if (string.Equals(preset, "2560x1440", StringComparison.OrdinalIgnoreCase))
            {
                CmbProfileResolution.SelectedIndex = 2;
            }
            else if (string.Equals(preset, "3840x2160", StringComparison.OrdinalIgnoreCase))
            {
                CmbProfileResolution.SelectedIndex = 3;
            }
            else if (string.Equals(preset, "1440x900", StringComparison.OrdinalIgnoreCase))
            {
                CmbProfileResolution.SelectedIndex = 4;
            }
            else if (string.Equals(preset, "1280x720", StringComparison.OrdinalIgnoreCase))
            {
                CmbProfileResolution.SelectedIndex = 5;
            }
            else if (string.Equals(preset, "Device", StringComparison.OrdinalIgnoreCase) || string.Equals(preset, "Match Device", StringComparison.OrdinalIgnoreCase))
            {
                CmbProfileResolution.SelectedIndex = 7;
            }
            else
            {
                CmbProfileResolution.SelectedIndex = 6;
            }
            PnlProfileCustomRes.IsVisible = CmbProfileResolution.SelectedIndex == 6;
            TxtProfileMatchScreenWarning.IsVisible = CmbProfileResolution.SelectedIndex == 7;
            TxtProfileCustomWidth.Text = (profile.Width > 0 ? profile.Width : 1920).ToString();
            TxtProfileCustomHeight.Text = (profile.Height > 0 ? profile.Height : 1080).ToString();
            ChkClipboard.IsChecked = profile.ResolveAllowClipboard(_payload?.Settings);

            ChkProfileEnableWol.IsChecked = profile.EnableWol;
            PnlWolDetails.IsVisible = profile.EnableWol;
            TxtProfileWolMac.Text = profile.WolMacAddress;
            TxtProfileWolPort.Text = profile.WolPort.ToString();
            TxtProfileWolWait.Text = profile.WolWaitSeconds.ToString();
            ChkProfileEnableKnock.IsChecked = profile.EnableIcmpKnock;
            PnlKnockDetails.IsVisible = profile.EnableIcmpKnock;
            bool isKnockTcp = string.Equals(profile.KnockProtocol, "TCP", StringComparison.OrdinalIgnoreCase);
            CmbProfileKnockProtocol.SelectedIndex = isKnockTcp ? 1 : 0;
            PnlProfileKnockTcp.IsVisible = isKnockTcp;
            PnlProfileKnockIcmp.IsVisible = !isKnockTcp;
            TxtProfileKnockSignature.Text = profile.IcmpKnockSignature;
            TxtProfileKnockTcpPort.Text = profile.KnockTcpPort > 0 ? profile.KnockTcpPort.ToString() : "7777";
            TxtProfileKnockDelay.Text = profile.KnockDelaySeconds >= 0 ? profile.KnockDelaySeconds.ToString() : "2";
            TxtProfileNotes.Text = profile.Notes;
            CmbProfileSuppressCert.SelectedIndex = profile.SuppressCertWarningsOverride switch
            {
                TriStateOverride.Enabled => 1,
                TriStateOverride.Disabled => 2,
                _ => 0
            };
            BtnDeleteProfile.IsVisible = true;

            SetAdvancedVisible(false);
        }
        CaptureProfileEditorInitialState();
        ScrollProfileEditor.Offset = new Vector(0, 0);
        ShowPanel(PanelProfileEditor);
    }

    private async void SaveProfile()
    {
        string name = TxtProfileName.Text?.Trim() ?? "";
        string host = TxtProfileHost.Text?.Trim() ?? "";

        if (string.IsNullOrWhiteSpace(name))
        {
            ShowProfileError("Connection name is required.", false);
            return;
        }

        if (string.IsNullOrWhiteSpace(host))
        {
            ShowProfileError("Host IP or hostname is required.", false);
            return;
        }

        if (!int.TryParse(TxtProfilePort.Text, out int port) || port < 1 || port > 65535)
        {
            ShowProfileError("Port must be a number between 1 and 65535.", false);
            return;
        }

        if (!ConnectionEndpoint.TryParse(host, out var parsedEp, out string epErr, port))
        {
            ShowProfileError(epErr, false);
            return;
        }
        host = parsedEp.Host;
        port = parsedEp.Port;

        bool enableKnock = ChkProfileEnableKnock.IsChecked == true;
        string knockProtocol = CmbProfileKnockProtocol.SelectedIndex == 1 ? "TCP" : "ICMP";
        string knockSig = (TxtProfileKnockSignature.Text ?? "").Trim();
        int knockTcpPort = 7777;
        int knockDelay = 2;

        if (enableKnock)
        {
            if (knockProtocol == "TCP")
            {
                if (!int.TryParse(TxtProfileKnockTcpPort.Text, out knockTcpPort) || knockTcpPort < 1 || knockTcpPort > 65535)
                {
                    ShowProfileError("Knock TCP port must be a number between 1 and 65535.", true);
                    return;
                }
            }
            else
            {
                if (!string.IsNullOrEmpty(knockSig))
                {
                    try
                    {
                        IcmpKnock.ParseSignature(knockSig);
                    }
                    catch (Exception ex)
                    {
                        ShowProfileError(ex.Message, true);
                        return;
                    }
                }
            }

            if (!int.TryParse(TxtProfileKnockDelay.Text, out knockDelay) || knockDelay < 0 || knockDelay > 300)
            {
                ShowProfileError("Knock delay must be between 0 and 300 seconds.", true);
                return;
            }
        }

        int wolPort = 9;
        int wolWait = 25;
        string wolMac = (TxtProfileWolMac.Text ?? "").Trim();
        if (ChkProfileEnableWol.IsChecked == true)
        {
            if (!MacAddressHelper.TryNormalizeMac(wolMac, out string formattedMac, out string macError))
            {
                ShowProfileError(macError, true);
                return;
            }
            wolMac = formattedMac;
            TxtProfileWolMac.Text = formattedMac;

            if (!int.TryParse(TxtProfileWolPort.Text, out wolPort) || wolPort < 1 || wolPort > 65535)
            {
                ShowProfileError("Wake-on-LAN port must be between 1 and 65535 (standard is 9).", true);
                return;
            }

            if (!int.TryParse(TxtProfileWolWait.Text, out wolWait) || wolWait < 0 || wolWait > 300)
            {
                ShowProfileError("Wake-on-LAN wait must be between 0 and 300 seconds.", true);
                return;
            }
        }

        if (_payload == null || _vaultFile == null || _masterKey == null) return;

        string gateway = TxtProfileGateway.Text?.Trim() ?? "";
        if (!string.IsNullOrEmpty(gateway))
        {
            if (!ConnectionEndpoint.TryParseGatewayAuthority(gateway, out var parsedGw, out string gwErr))
            {
                ShowProfileError(gwErr, true);
                return;
            }
            gateway = parsedGw.Port == 443 ? parsedGw.Host : parsedGw.Address;
        }

        int resIdx = CmbProfileResolution.SelectedIndex;
        string resPreset;
        int customWidth = _editingProfile?.Width > 0 ? _editingProfile.Width : (_payload.Settings?.DefaultWidth ?? 1920);
        int customHeight = _editingProfile?.Height > 0 ? _editingProfile.Height : (_payload.Settings?.DefaultHeight ?? 1080);

        switch (resIdx)
        {
            case 1:
                resPreset = "1920x1080";
                customWidth = 1920;
                customHeight = 1080;
                break;
            case 2:
                resPreset = "2560x1440";
                customWidth = 2560;
                customHeight = 1440;
                break;
            case 3:
                resPreset = "3840x2160";
                customWidth = 3840;
                customHeight = 2160;
                break;
            case 4:
                resPreset = "1440x900";
                customWidth = 1440;
                customHeight = 900;
                break;
            case 5:
                resPreset = "1280x720";
                customWidth = 1280;
                customHeight = 720;
                break;
            case 6:
                resPreset = "Custom";
                int.TryParse(TxtProfileCustomWidth.Text, out customWidth);
                if (customWidth <= 0) customWidth = 1920;
                int.TryParse(TxtProfileCustomHeight.Text, out customHeight);
                if (customHeight <= 0) customHeight = 1080;
                break;
            case 7:
                resPreset = "Device";
                break;
            default:
                resPreset = "InheritGlobal";
                break;
        }

        bool allowClip = ChkClipboard.IsChecked == true;
        bool globalClip = _payload.Settings?.DefaultAllowClipboard ?? false;
        TriStateOverride allowClipOverride = (_editingProfile == null || _editingProfile.AllowClipboardOverride == TriStateOverride.InheritGlobal) && allowClip == globalClip
            ? TriStateOverride.InheritGlobal
            : (allowClip ? TriStateOverride.Enabled : TriStateOverride.Disabled);

        TriStateOverride certOverride = CmbProfileSuppressCert.SelectedIndex switch
        {
            1 => TriStateOverride.Enabled,
            2 => TriStateOverride.Disabled,
            _ => TriStateOverride.InheritGlobal
        };

        using var writer = await EnterVaultWriterAsync();
        if (_payload == null || _vaultFile == null || _masterKey == null) return;
        var payload = _payload;

        RdpProfile? added = null;
        RdpProfile? before = null;
        int editIndex = -1;

        if (_editingProfile == null)
        {
            var p = new RdpProfile
            {
                Name = name,
                Host = host,
                Port = port,
                Username = TxtProfileUser.Text?.Trim() ?? "",
                Password = TxtProfilePass.Text ?? "",
                GatewayHost = gateway,
                ResolutionPreset = resPreset,
                Width = customWidth,
                Height = customHeight,
                AllowClipboard = allowClip,
                AllowClipboardOverride = allowClipOverride,
                MultiMonOverride = TriStateOverride.InheritGlobal,
                UseMultiMon = false,
                SmartSizingOverride = TriStateOverride.InheritGlobal,
                EnableWol = ChkProfileEnableWol.IsChecked == true,
                WolMacAddress = wolMac,
                WolPort = wolPort > 0 ? wolPort : 9,
                WolWaitSeconds = wolWait >= 0 ? wolWait : 25,
                EnableIcmpKnock = enableKnock,
                KnockProtocol = knockProtocol,
                KnockTcpPort = knockTcpPort,
                KnockDelaySeconds = knockDelay,
                IcmpKnockSignature = knockSig,
                Notes = TxtProfileNotes.Text?.Trim() ?? "",
                SuppressCertWarningsOverride = certOverride
            };
            _payload.Profiles.Add(p);
            added = p;
        }
        else
        {
            before = _editingProfile.Clone();
            editIndex = _payload.Profiles.IndexOf(_editingProfile);
            if (!string.Equals(_editingProfile.Host, host, StringComparison.OrdinalIgnoreCase) || _editingProfile.Port != port)
            {
                _editingProfile.CertThumbprint = "";
                _editingProfile.AndroidCertFingerprint = "";
            }
            if (!string.Equals(_editingProfile.GatewayHost ?? "", gateway, StringComparison.OrdinalIgnoreCase))
            {
                _editingProfile.AndroidGatewayCertFingerprint = "";
            }
            _editingProfile.Name = name;
            _editingProfile.Host = host;
            _editingProfile.Port = port;
            _editingProfile.Username = TxtProfileUser.Text?.Trim() ?? "";
            _editingProfile.Password = TxtProfilePass.Text ?? "";
            _editingProfile.GatewayHost = gateway;
            _editingProfile.ResolutionPreset = resPreset;
            _editingProfile.Width = customWidth;
            _editingProfile.Height = customHeight;
            _editingProfile.AllowClipboard = allowClip;
            _editingProfile.AllowClipboardOverride = allowClipOverride;
            _editingProfile.EnableWol = ChkProfileEnableWol.IsChecked == true;
            _editingProfile.WolMacAddress = wolMac;
            _editingProfile.WolPort = wolPort > 0 ? wolPort : 9;
            _editingProfile.WolWaitSeconds = wolWait >= 0 ? wolWait : 25;
            _editingProfile.EnableIcmpKnock = enableKnock;
            _editingProfile.KnockProtocol = knockProtocol;
            _editingProfile.KnockTcpPort = knockTcpPort;
            _editingProfile.KnockDelaySeconds = knockDelay;
            _editingProfile.IcmpKnockSignature = knockSig;
            _editingProfile.Notes = TxtProfileNotes.Text?.Trim() ?? "";
            _editingProfile.SuppressCertWarningsOverride = certOverride;
        }

        string? saveError = await SaveVaultHeldAsync();
        if (saveError != null)
        {
            if (added != null)
            {
                payload.Profiles.Remove(added);
            }
            else if (before != null && editIndex >= 0 && editIndex < payload.Profiles.Count)
            {
                payload.Profiles[editIndex] = before;
                _editingProfile = before;
            }
            ShowProfileError("The connection was NOT saved: " + saveError, false);
            return;
        }

        PanelProfileEditor.IsVisible = false;
        PanelUnlocked.IsVisible = true;
        RefreshProfilesList();
        RefreshBackupReminder();
    }

    private void ShowProfileError(string message, bool inAdvancedSection)
    {
        if (inAdvancedSection) SetAdvancedVisible(true);
        TxtProfileError.Text = message;
        TxtProfileError.IsVisible = true;
        Dispatcher.UIThread.Post(() =>
        {
            try { TxtProfileError.BringIntoView(); } catch { }
        }, DispatcherPriority.Background);
    }

    private async void ConfirmDeleteProfile()
    {
        using var writer = await EnterVaultWriterAsync();
        if (_editingProfile != null && _payload != null && _vaultFile != null && _masterKey != null)
        {
            var payload = _payload;
            var removed = _editingProfile;
            int index = payload.Profiles.IndexOf(removed);
            payload.Profiles.Remove(removed);
            string? deleteError = await SaveVaultHeldAsync();
            if (deleteError != null)
            {
                payload.Profiles.Insert(Math.Clamp(index, 0, payload.Profiles.Count), removed);
                ShowProfileError("The connection was NOT deleted: " + deleteError, false);
                return;
            }
        }

        _editingProfile = null;
        PanelProfileEditor.IsVisible = false;
        PanelUnlocked.IsVisible = true;
        RefreshProfilesList();
        RefreshBackupReminder();
    }


    private const int AutoLockStandardItemCount = 6;
    private int? _unlistedLockMinutes;

    private void ShowSettings()
    {
        ShowPanel(PanelSettings);

        _suppressSettingsSave = true;
        try
        {
            TxtSettingsCurrentPass.Text = "";
            TxtSettingsCurrentPass.PasswordChar = '●';
            BtnToggleSettingsCurrentPass.Content = "👁";
            TxtSettingsNewPass.Text = "";
            TxtSettingsNewPass.PasswordChar = '●';
            BtnToggleSettingsNewPass.Content = "👁";
            TxtSettingsConfirmPass.Text = "";
            TxtSettingsConfirmPass.PasswordChar = '●';
            BtnToggleSettingsConfirmPass.Content = "👁";
            TxtChangePasswordError.IsVisible = false;
            PnlChangePassProgress.IsVisible = false;
            TxtVaultBackupStatus.IsVisible = false;

            ChkSettingsVerifyCert.IsChecked = AppPrefs.GetBool(AppPrefs.KeyVerifyCertificates, false);
            ChkSettingsAllowScreenshots.IsChecked = AppPrefs.GetBool(AppPrefs.KeyAllowScreenshots, false);
            PopulateUpdateSettings();
            ChkSettingsPreflight.IsChecked = AppPrefs.GetBool(AppPrefs.KeyPreflightEnabled, true);
            ChkSettingsLockOnBackground.IsChecked = _payload?.Settings?.LockImmediatelyOnBackground ?? true;

            int lockMinutes = _payload?.Settings?.LockMinutes ?? 1;
            while (CmbSettingsAutoLock.Items.Count > AutoLockStandardItemCount)
                CmbSettingsAutoLock.Items.RemoveAt(CmbSettingsAutoLock.Items.Count - 1);
            _unlistedLockMinutes = null;
            int lockIndex = lockMinutes switch
            {
                1 => 0,
                5 => 1,
                15 => 2,
                30 => 3,
                60 => 4,
                <= 0 => 5,
                _ => -1
            };
            if (lockIndex < 0)
            {
                _unlistedLockMinutes = lockMinutes;
                CmbSettingsAutoLock.Items.Add(new ComboBoxItem { Content = $"{lockMinutes} minutes (set on Windows)" });
                lockIndex = AutoLockStandardItemCount;
            }
            CmbSettingsAutoLock.SelectedIndex = lockIndex;

            string defRes = _payload?.Settings?.DefaultResolution ?? "1920x1080";
            CmbSettingsResolution.SelectedIndex = defRes.ToLowerInvariant() switch
            {
                "2560x1440" => 1,
                "3840x2160" => 2,
                "1440x900" => 3,
                "1280x720" => 4,
                "device" or "match device" => 5,
                _ => 0
            };
            TxtSettingsMatchScreenWarning.IsVisible = CmbSettingsResolution.SelectedIndex == 5;
            ChkSettingsAllowClipboard.IsChecked = _payload?.Settings?.DefaultAllowClipboard ?? false;
            ChkSettingsPreserveNative.IsChecked = !(_payload?.Settings?.DefaultSmartSizing ?? false);
            UpdateSettingsPreserveNativeHint();

            bool enrolled = FindDeviceSeal() != null;
            string? bioUnavailable = AndroidHardwareKeyStore.DescribeBiometricUnavailability(MainActivity.Instance);

            if (enrolled)
            {
                TxtBiometricStatus.Text = "Fingerprint / Face Unlock: active on this device";
                BtnToggleBiometrics.Content = "Remove Biometric Seal";
                BtnToggleBiometrics.IsEnabled = true;
            }
            else if (bioUnavailable != null)
            {
                TxtBiometricStatus.Text = "Fingerprint / Face Unlock: unavailable. " + bioUnavailable;
                BtnToggleBiometrics.Content = "Enroll Biometrics";
                BtnToggleBiometrics.IsEnabled = false;
            }
            else
            {
                TxtBiometricStatus.Text = "Fingerprint / Face Unlock: not set up on this device";
                BtnToggleBiometrics.Content = "Enroll Biometrics";
                BtnToggleBiometrics.IsEnabled = true;
            }

            TxtSettingsVersion.Text = "RDP Vault for Android " + (AppVersionName() ?? "");
        }
        finally
        {
            _suppressSettingsSave = false;
        }
    }

    private static string? AppVersionName()
    {
        try
        {
            var ctx = AndroidContext;
            var info = ctx.PackageManager?.GetPackageInfo(ctx.PackageName ?? "", (global::Android.Content.PM.PackageInfoFlags)0);
            return info?.VersionName;
        }
        catch
        {
            return null;
        }
    }

    private async void SaveSettingsDefaults()
    {
        if (_suppressSettingsSave) return;
        using var writer = await EnterVaultWriterAsync();
        if (_payload?.Settings == null || _vaultFile == null || _masterKey == null) return;

        var previous = _payload.Settings.Clone();

        int lockMins = CmbSettingsAutoLock.SelectedIndex switch
        {
            0 => 1,
            1 => 5,
            2 => 15,
            3 => 30,
            4 => 60,
            5 => 0,
            AutoLockStandardItemCount when _unlistedLockMinutes.HasValue => _unlistedLockMinutes.Value,
            _ => _payload.Settings.LockMinutes
        };
        _payload.Settings.LockMinutes = lockMins;
        _payload.Settings.LockImmediatelyOnBackground = ChkSettingsLockOnBackground.IsChecked == true;
        ApplyLockSettingsToActivity();
        NotifyUserActivity();

        _payload.Settings.DefaultResolution = CmbSettingsResolution.SelectedIndex switch
        {
            1 => "2560x1440",
            2 => "3840x2160",
            3 => "1440x900",
            4 => "1280x720",
            5 => "Device",
            _ => "1920x1080"
        };

        var (w, h) = _payload.Settings.DefaultResolution switch
        {
            "2560x1440" => (2560, 1440),
            "3840x2160" => (3840, 2160),
            "1440x900" => (1440, 900),
            "1280x720" => (1280, 720),
            _ => (1920, 1080)
        };
        _payload.Settings.DefaultWidth = w;
        _payload.Settings.DefaultHeight = h;

        _payload.Settings.DefaultAllowClipboard = ChkSettingsAllowClipboard.IsChecked == true;
        _payload.Settings.DefaultSmartSizing = ChkSettingsPreserveNative.IsChecked != true;

        string? error = await SaveVaultHeldAsync();
        if (error != null && _payload != null)
        {
            _payload.Settings = previous;
            ApplyLockSettingsToActivity();
            ShowSettings();
            ShowBackupStatus("Settings were NOT saved: " + error, false);
        }
    }

    private async Task ToggleBiometricsAsync()
    {
        if (MainActivity.Instance == null || _vaultFile == null || _masterKey == null || _payload == null) return;

        string machineId = VaultCrypto.CurrentMachineId();
        var existing = _vaultFile.Seals?.FirstOrDefault(s => s.MachineId == machineId);

        if (existing != null)
        {
            var updated = (_vaultFile.Seals ?? new List<SealEntry>()).Where(s => s.MachineId != machineId).ToList();
            try
            {
                var saveFile = _vaultFile;
                var saveKey = _masterKey;
                var savePayload = _payload;
                await RunVaultSaveAsync(() => VaultCrypto.Save(saveFile, saveKey, savePayload, VaultPath, newSeals: updated));
            }
            catch (Exception ex)
            {
                TxtBiometricStatus.Text = "Could not remove fingerprint unlock: " + ex.Message;
                return;
            }
            if (!string.IsNullOrEmpty(existing.KeyId)) AndroidHardwareKeyStore.DeleteHardwareKey(existing.KeyId);

            TxtBiometricStatus.Text = "Fingerprint / Face Unlock: not set up on this device";
            BtnToggleBiometrics.Content = "Enroll Biometrics";
            TxtUnlockedStatus.Text = "Vault Unlocked (Password Mode)";
            return;
        }

        var enroll = await AndroidHardwareKeyStore.EnrollAndSealAsync(
            MainActivity.Instance, _masterKey,
            "Set up fingerprint unlock",
            "Confirm your fingerprint or face to seal the master key in this phone's security chip",
            "Cancel");

        if (enroll.Success && enroll.Seal != null && enroll.KeyId != null)
        {
            var seals = (_vaultFile.Seals ?? new List<SealEntry>()).Where(s => s.MachineId != machineId).ToList();
            seals.Add(new SealEntry { MachineId = machineId, KeyId = enroll.KeyId, TpmBlob = enroll.Seal });
            try
            {
                var saveFile = _vaultFile;
                var saveKey = _masterKey;
                var savePayload = _payload;
                await RunVaultSaveAsync(() => VaultCrypto.Save(saveFile, saveKey, savePayload, VaultPath, newSeals: seals));
            }
            catch (Exception ex)
            {
                AndroidHardwareKeyStore.DeleteHardwareKey(enroll.KeyId);
                TxtBiometricStatus.Text = "Could not set up fingerprint unlock: " + ex.Message;
                return;
            }

            TxtBiometricStatus.Text = "Fingerprint / Face Unlock: active on this device";
            BtnToggleBiometrics.Content = "Remove Biometric Seal";
            TxtUnlockedStatus.Text = "Vault Unlocked (Fingerprint / Face Protected)";
        }
        else if (!enroll.Cancelled && !string.IsNullOrEmpty(enroll.Error))
        {
            TxtBiometricStatus.Text = "Could not set up fingerprint unlock: " + enroll.Error;
        }
    }

    private async Task SubmitRegenerateRecoveryCodeAsync()
    {
        string pass = TxtVerifyPassForRecovery.Text ?? "";
        if (string.IsNullOrEmpty(pass))
        {
            TxtVerifyPassForRecoveryError.Text = "Please enter your master password.";
            TxtVerifyPassForRecoveryError.IsVisible = true;
            return;
        }

        if (_vaultFile == null || _masterKey == null || _payload == null) return;
        var vaultFile = _vaultFile;

        try
        {
            var (verifyMaster, verifyPayload) = await Task.Run(() => VaultCrypto.Open(vaultFile, pass));
            CryptographicOperations.ZeroMemory(verifyMaster);
            verifyPayload.ClearSensitiveMemory();
        }
        catch
        {
            TxtVerifyPassForRecoveryError.Text = "Incorrect master password. Please try again.";
            TxtVerifyPassForRecoveryError.IsVisible = true;
            return;
        }

        if (_vaultFile == null || _masterKey == null || _payload == null) return;

        string freshCode = "";
        var saveFile = _vaultFile;
        var saveKey = _masterKey;
        var savePayload = _payload;
        int generation = _lockGeneration;
        try
        {
            await RunVaultSaveAsync(() => VaultCrypto.Save(saveFile, saveKey, savePayload, VaultPath,
                regenerateRecovery: true, recoveryCodeOut: c => freshCode = c,
                retainRecoveryUntilAcknowledged: true));
        }
        catch (Exception ex)
        {
            TxtVerifyPassForRecoveryError.Text = "The Recovery Code was NOT changed - the vault could not be saved: " + ex.Message;
            TxtVerifyPassForRecoveryError.IsVisible = true;
            return;
        }

        AppPrefs.MarkVaultChanged();
        if (generation != _lockGeneration) return;

        TxtVerifyPassForRecovery.Text = "";
        OverlayPromptPasswordForRecovery.IsVisible = false;
        ShowRecoveryDisplay(freshCode);
    }

    private async Task ChangeMasterPasswordAsync()
    {
        string current = TxtSettingsCurrentPass.Text ?? "";
        string newPass = TxtSettingsNewPass.Text ?? "";
        string confirm = TxtSettingsConfirmPass.Text ?? "";

        if (string.IsNullOrEmpty(current))
        {
            TxtChangePasswordError.Text = "Current password is required.";
            TxtChangePasswordError.IsVisible = true;
            return;
        }

        if (newPass.Length < 10)
        {
            TxtChangePasswordError.Text = "New password must be at least 10 characters.";
            TxtChangePasswordError.IsVisible = true;
            return;
        }

        if (newPass != confirm)
        {
            TxtChangePasswordError.Text = "New passwords do not match.";
            TxtChangePasswordError.IsVisible = true;
            return;
        }

        PnlChangePassProgress.IsVisible = true;
        BtnChangeMasterPassword.IsEnabled = false;
        TxtChangePasswordError.IsVisible = false;

        try
        {
            if (_vaultFile == null || _masterKey == null || _payload == null) return;

            var vaultFile = _vaultFile;
            var (verifyMaster, verifyPayload) = await Task.Run(() => VaultCrypto.Open(vaultFile, current));
            CryptographicOperations.ZeroMemory(verifyMaster);
            verifyPayload.ClearSensitiveMemory();
            if (_vaultFile == null || _masterKey == null || _payload == null) return;

            var oldKeyIds = (_vaultFile.Seals ?? new List<SealEntry>())
                .Select(s => s.KeyId).Where(id => !string.IsNullOrEmpty(id)).ToList();

            string freshCode = "";
            var saveFile = _vaultFile;
            var saveKey = _masterKey;
            var savePayload = _payload;
            int generation = _lockGeneration;
            await RunVaultSaveAsync(() => VaultCrypto.Save(saveFile, saveKey, savePayload, VaultPath,
                newPassword: newPass, newSeals: new List<SealEntry>(), regenerateRecovery: true,
                recoveryCodeOut: c => freshCode = c, retainRecoveryUntilAcknowledged: true));

            foreach (string keyId in oldKeyIds) AndroidHardwareKeyStore.DeleteHardwareKey(keyId);

            AppPrefs.MarkVaultChanged();
            if (generation != _lockGeneration) return;

            TxtSettingsCurrentPass.Text = "";
            TxtSettingsNewPass.Text = "";
            TxtSettingsConfirmPass.Text = "";

            ShowRecoveryDisplay(freshCode);
        }
        catch (Exception ex)
        {
            TxtChangePasswordError.Text = "Password update failed: " + (ex is WrongPasswordException ? "Current password incorrect." : ex.Message);
            TxtChangePasswordError.IsVisible = true;
        }
        finally
        {
            PnlChangePassProgress.IsVisible = false;
            BtnChangeMasterPassword.IsEnabled = true;
        }
    }


    private void CopySensitiveTextToClipboard(string text, string label)
    {
        if (string.IsNullOrEmpty(text)) return;
        _lastSensitiveCopyUtc = DateTime.UtcNow;
        _lastSensitiveCopiedText = text;

        try
        {
            var context = AndroidContext;
            var clipboardManager = (global::Android.Content.ClipboardManager?)context.GetSystemService(global::Android.Content.Context.ClipboardService);
            if (clipboardManager != null)
            {
                var clip = global::Android.Content.ClipData.NewPlainText(label, text);
                if (clip != null && OperatingSystem.IsAndroidVersionAtLeast(33) && clip.Description != null)
                {
                    try
                    {
                        var extras = new global::Android.OS.PersistableBundle();
                        extras.PutBoolean("android.content.extra.IS_SENSITIVE", true);
                        clip.Description.Extras = extras;
                    }
                    catch { }
                }
                clipboardManager.PrimaryClip = clip;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Sensitive clip error: " + ex.Message);
        }

        string textToWipe = text;
        _ = Task.Run(async () =>
        {
            await Task.Delay(60000);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_lastSensitiveCopiedText == textToWipe)
                {
                    ClearSensitiveClipboard();
                }
            });
        });
    }

    public void CheckAndWipeExpiredClipboard()
    {
        if (_lastSensitiveCopiedText == null) return;
        if ((DateTime.UtcNow - _lastSensitiveCopyUtc).TotalSeconds >= 60)
        {
            ClearSensitiveClipboard();
        }
    }

    private void ClearSensitiveClipboard()
    {
        string? expected = _lastSensitiveCopiedText;
        _lastSensitiveCopiedText = null;
        if (string.IsNullOrEmpty(expected)) return;

        try
        {
            var context = AndroidContext;
            var clipboardManager = (global::Android.Content.ClipboardManager?)context.GetSystemService(global::Android.Content.Context.ClipboardService);
            if (clipboardManager != null)
            {
                var primary = clipboardManager.PrimaryClip;
                if (primary != null && primary.ItemCount > 0)
                {
                    string? currentText = primary.GetItemAt(0)?.Text;
                    if (currentText != null && !string.Equals(currentText, expected, StringComparison.Ordinal))
                    {
                        return;
                    }
                }
                clipboardManager.ClearPrimaryClip();
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Clear clipboard error: " + ex.Message);
        }

        try
        {
            var top = TopLevel.GetTopLevel(this);
            top?.Clipboard?.ClearAsync();
        }
        catch { }
    }


    private void CancelLaunch()
    {
        _unreachableChoiceTcs?.TrySetResult(UnreachableChoice.Cancel);
        _launchFailureTcs?.TrySetResult(false);
        _connectCts?.Cancel();
        OverlayLaunch.IsVisible = false;
    }

    private async Task<bool> ConfirmSwitchSessionAsync(string currentName, string nextName)
    {
        _switchSessionTcs?.TrySetResult(false);
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _switchSessionTcs = tcs;
        TxtSwitchSessionMessage.Text = $"You are connected to {currentName}. Connecting to {nextName} disconnects that session first.";
        OverlayConfirmSwitchSession.IsVisible = true;
        try
        {
            return await tcs.Task;
        }
        finally
        {
            if (_switchSessionTcs == tcs) _switchSessionTcs = null;
            OverlayConfirmSwitchSession.IsVisible = false;
        }
    }

    private async Task StartSessionAsync(RdpProfile profile)
    {
        NotifyUserActivity();
        if (_isLaunching || OverlayConfirmSwitchSession.IsVisible) return;

        if (RdpSessionBridge.IsConnected && RdpSessionBridge.ActiveSession != null)
        {
            if (RdpSessionBridge.ConnectedProfile?.Id == profile.Id)
            {
                RdpLauncher.ResumeRemoteDesktop(AndroidContext);
                return;
            }

            string currentName = RdpSessionBridge.ConnectedProfile?.Name ?? "another computer";
            if (!await ConfirmSwitchSessionAsync(currentName, profile.Name)) return;
            if (!RdpSessionBridge.IsConnected || RdpSessionBridge.ActiveSession == null)
            {
                _activeLaunchProfile = profile;
                await ProceedLaunchAsync(profile);
                return;
            }

            try { RDPVault.Android.Activities.RdpSessionActivity.CurrentInstance?.MarkExplicitDisconnect(RdpSessionBridge.ActiveSession); } catch { }
            try { RdpSessionBridge.ActiveSession.Disconnect(); } catch { }
            RdpSessionBridge.IsConnected = false;
            RdpSessionBridge.ConnectedProfile = null;
            RdpSessionBridge.ActiveSession = null;
            RdpSessionBridge.SessionStateChanged?.Invoke();
            MainActivity.Instance?.OnSessionEnded();
        }

        _activeLaunchProfile = profile;
        await ProceedLaunchAsync(profile);
    }

    private async Task ProceedLaunchAsync(RdpProfile profile)
    {
        if (_isLaunching) return;
        _isLaunching = true;

        MainActivity.Instance?.SetConnectingKeepAwake(true);

        _connectCts?.Dispose();
        _connectCts = new CancellationTokenSource();
        var ct = _connectCts.Token;
        _skipWolWait = false;

        var ep = ConnectionEndpoint.FromProfile(profile);
        string host = ep.Host;
        int port = ep.Port;

        TxtLaunchTitle.Text = profile.EnableWol ? "WAKING COMPUTER & CONNECTING" : "CONNECTING TO REMOTE COMPUTER";
        TxtLaunchTarget.Text = $"{profile.Name}  •  {ep.Address}";
        ProgLaunch.IsIndeterminate = true;
        ProgLaunch.Value = 0;
        TxtLaunchCountdown.IsVisible = false;
        BtnSkipWolWait.IsVisible = false;
        CardLaunchUnreachable.IsVisible = false;
        CardLaunchPanTip.IsVisible = false;

        TxtLaunchSubStatus.Text = "";
        TxtLaunchStep.Text = "Preparing connection...";
        BtnCancelLaunch.IsEnabled = true;
        BtnCancelLaunch.Content = "Cancel";
        BtnLaunchRetry.IsVisible = false;
        ProgLaunch.IsVisible = true;
        OverlayLaunch.IsVisible = true;

        string? failureMessage = null;
        try
        {
            await Task.Delay(150, ct);

            if (profile.EnableWol && !string.IsNullOrWhiteSpace(profile.WolMacAddress))
            {
                await RunWolSequenceAsync(profile, host, ct);
            }

            if (ct.IsCancellationRequested) return;

            if (profile.EnableIcmpKnock)
            {
                bool isTcp = string.Equals(profile.KnockProtocol, "TCP", StringComparison.OrdinalIgnoreCase);
                int delaySec = profile.KnockDelaySeconds >= 0 ? profile.KnockDelaySeconds : 2;
                TxtLaunchSubStatus.Text = "Port Knocking";
                TxtLaunchStep.Text = isTcp
                    ? $"Sending TCP knock to {host}:{profile.KnockTcpPort}..."
                    : $"Sending ICMP knock to {host}...";
                try
                {
                    await IcmpKnock.SendKnockAsync(profile, null, ct);
                    if (delaySec > 0)
                    {
                        _skipWait = false;
                        _skipWolWait = false;
                        BtnSkipWolWait.Content = "SKIP PORT KNOCKING";
                        BtnSkipWolWait.IsEnabled = true;
                        BtnSkipWolWait.IsVisible = true;
                        for (int s = delaySec; s > 0; s--)
                        {
                            if (ct.IsCancellationRequested || _skipWait || _skipWolWait) break;
                            ProgLaunch.IsIndeterminate = false;
                            ProgLaunch.Value = 100.0 * (delaySec - s) / delaySec;
                            TxtLaunchCountdown.Text = $"{s}s remaining";
                            TxtLaunchCountdown.IsVisible = true;
                            TxtLaunchStep.Text = $"Port knock sent. Waiting for firewall ({s}s remaining)...";
                            await Task.Delay(1000, ct);
                        }
                    }
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex)
                {
                    AppLog.Warn("Port knock failed: " + ex.GetType().Name + ": " + ex.Message);
                    TxtLaunchSubStatus.Text = "Knock warning";
                    TxtLaunchStep.Text = "The port knock could not be sent. Trying to connect anyway...";
                    await Task.Delay(1000, ct);
                }
                finally
                {
                    BtnSkipWolWait.IsVisible = false;
                    TxtLaunchCountdown.IsVisible = false;
                    ProgLaunch.IsIndeterminate = true;
                }
            }

            if (ct.IsCancellationRequested) return;

            if (AppPrefs.GetBool(AppPrefs.KeyPreflightEnabled, true))
            {
                bool proceed = await RunPreflightAsync(profile, host, port, ct);
                if (!proceed) return;
            }

            if (ct.IsCancellationRequested) return;

            ProgLaunch.IsIndeterminate = true;
            TxtLaunchCountdown.IsVisible = false;
            CardLaunchUnreachable.IsVisible = false;
            TxtLaunchSubStatus.Text = "Connecting";
            TxtLaunchStep.Text = $"Connecting to {ep.Address}...";

            var result = RdpLauncher.LaunchRdp(AndroidContext, profile, _payload?.Settings, out string message);

            if (result == RdpLaunchStatus.Success)
            {
                OverlayLaunch.IsVisible = false;
            }
            else
            {
                failureMessage = message;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLog.Warn("Launch failed: " + ex.GetType().Name + ": " + ex.Message);
            failureMessage = "The connection could not be started. Check the connection settings, then tap Retry.";
        }
        finally
        {
            MainActivity.Instance?.SetConnectingKeepAwake(false);
            _isLaunching = false;
            OverlayLaunch.IsVisible = false;
            BtnSkipWolWait.IsVisible = false;
            CardLaunchUnreachable.IsVisible = false;
            _unreachableChoiceTcs = null;
            _connectCts?.Dispose();
            _connectCts = null;
        }

        if (failureMessage != null && await ShowLaunchFailureAsync(failureMessage))
        {
            await ProceedLaunchAsync(profile);
        }
    }

    private async Task<bool> ShowLaunchFailureAsync(string reason)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _launchFailureTcs = tcs;
        TxtLaunchTitle.Text = "CONNECTION FAILED";
        TxtLaunchSubStatus.Text = "";
        TxtLaunchStep.Text = reason;
        ProgLaunch.IsVisible = false;
        TxtLaunchCountdown.IsVisible = false;
        BtnSkipWolWait.IsVisible = false;
        BtnLaunchRetry.IsVisible = true;
        BtnCancelLaunch.Content = "Close";
        BtnCancelLaunch.IsEnabled = true;
        OverlayLaunch.IsVisible = true;
        try
        {
            return await tcs.Task;
        }
        finally
        {
            if (_launchFailureTcs == tcs) _launchFailureTcs = null;
            BtnLaunchRetry.IsVisible = false;
            BtnCancelLaunch.Content = "Cancel";
            ProgLaunch.IsVisible = true;
            OverlayLaunch.IsVisible = false;
        }
    }

    private static string ExtractHost(RdpProfile profile)
    {
        string host = profile.Host.Trim();
        if (host.Contains(':') && !host.Contains('['))
        {
            var parts = host.Split(':');
            if (parts.Length == 2) host = parts[0];
        }
        return host;
    }

    private async Task RunWolSequenceAsync(RdpProfile profile, string host, CancellationToken ct)
    {
        TxtLaunchSubStatus.Text = "Sending wake signal";
        TxtLaunchStep.Text = $"Sending wake-up signal to {profile.WolMacAddress}...";
        await DispatchWolAsync(profile, host);

        if (profile.WolWaitSeconds <= 0) return;

        _skipWait = false;
        _skipWolWait = false;
        BtnSkipWolWait.Content = "SKIP WAKE-ON-LAN";
        BtnSkipWolWait.IsEnabled = true;
        BtnSkipWolWait.IsVisible = true;
        int total = profile.WolWaitSeconds;
        for (int s = total; s > 0; s--)
        {
            if (ct.IsCancellationRequested || _skipWait || _skipWolWait) break;

            ProgLaunch.IsIndeterminate = false;
            ProgLaunch.Value = 100.0 * (total - s) / total;
            TxtLaunchCountdown.Text = $"{s}s remaining";
            TxtLaunchCountdown.IsVisible = true;
            TxtLaunchSubStatus.Text = "Waking computer";
            TxtLaunchStep.Text = $"Wake-up signal sent. Waiting for the computer to start ({s}s remaining)...";

            await Task.Delay(1000, ct);
        }
        BtnSkipWolWait.IsVisible = false;
        TxtLaunchCountdown.IsVisible = false;
        ProgLaunch.IsIndeterminate = true;
    }

    private async Task<bool> RunPreflightAsync(RdpProfile profile, string host, int port, CancellationToken ct)
    {
        while (true)
        {
            if (ct.IsCancellationRequested) return false;

            ProgLaunch.IsIndeterminate = true;
            CardLaunchUnreachable.IsVisible = false;
            TxtLaunchSubStatus.Text = "Checking the computer";

            if (!string.IsNullOrWhiteSpace(profile.GatewayHost))
            {
                if (!ConnectionEndpoint.TryParseGatewayAuthority(profile.GatewayHost, out var gwEp, out _))
                {
                    gwEp = new ConnectionEndpoint(profile.GatewayHost.Trim(), 443);
                }

                TxtLaunchStep.Text = $"Checking RD Gateway ({gwEp.Address})...";
                bool gwReachable = await HostProbe.IsReachableAsync(gwEp.Host, gwEp.Port, 1500, ct);
                if (gwReachable)
                {
                    TxtLaunchStep.Text = "RD Gateway answered. Connecting...";
                    return true;
                }

                if (ct.IsCancellationRequested) return false;

                TxtLaunchUnreachableTitle.Text = "COULD NOT VERIFY GATEWAY";
                TxtLaunchUnreachableBody.Text = $"Could not verify connection to RD Gateway '{profile.GatewayHost}'. The remote computer '{host}:{port}' is routed through this gateway and cannot be probed directly. You can continue connecting anyway.";
                BtnLaunchSendWol.IsVisible = false;
                CardLaunchUnreachable.IsVisible = true;
                ProgLaunch.IsIndeterminate = false;
                ProgLaunch.Value = 0;
                TxtLaunchSubStatus.Text = "";
                TxtLaunchStep.Text = "Waiting for you to choose what to do.";
            }
            else
            {
                TxtLaunchStep.Text = $"Checking that {host}:{port} is awake...";

                bool reachable = false;
                int maxAttempts = profile.EnableIcmpKnock ? 3 : 1;
                for (int attempt = 1; attempt <= maxAttempts; attempt++)
                {
                    if (profile.EnableIcmpKnock && maxAttempts > 1)
                    {
                        TxtLaunchStep.Text = $"Checking that {host}:{port} is awake (attempt {attempt}/{maxAttempts})...";
                    }

                    reachable = await HostProbe.IsReachableAsync(host, port, 1500, ct);
                    if (reachable) break;

                    if (attempt < maxAttempts && !ct.IsCancellationRequested)
                    {
                        await Task.Delay(1000, ct);
                    }
                }

                if (reachable)
                {
                    TxtLaunchStep.Text = $"{host}:{port} answered. Connecting...";
                    return true;
                }

                if (ct.IsCancellationRequested) return false;

                TxtLaunchUnreachableTitle.Text = "HOST NOT RESPONDING";
                TxtLaunchUnreachableBody.Text = $"'{host}:{port}' did not respond to the connection check. It may be asleep, turned off, or behind a firewall.";
                BtnLaunchSendWol.IsVisible = !string.IsNullOrWhiteSpace(profile.WolMacAddress);
                CardLaunchUnreachable.IsVisible = true;
                ProgLaunch.IsIndeterminate = false;
                ProgLaunch.Value = 0;
                TxtLaunchSubStatus.Text = "";
                TxtLaunchStep.Text = "Waiting for you to choose what to do.";
            }

            _unreachableChoiceTcs = new TaskCompletionSource<UnreachableChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var cancelReg = ct.Register(() => _unreachableChoiceTcs.TrySetCanceled(ct));

            UnreachableChoice choice;
            try
            {
                choice = await _unreachableChoiceTcs.Task;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            finally
            {
                _unreachableChoiceTcs = null;
            }

            switch (choice)
            {
                case UnreachableChoice.SendWol:
                    CardLaunchUnreachable.IsVisible = false;
                    await RunWolSequenceAsync(profile, host, ct);
                    continue;
                case UnreachableChoice.Retry:
                    continue;
                case UnreachableChoice.ConnectAnyway:
                    CardLaunchUnreachable.IsVisible = false;
                    return true;
                default:
                    return false;
            }
        }
    }

    private static async Task DispatchWolAsync(RdpProfile profile, string host)
    {
        try
        {
            string macClean = Regex.Replace(profile.WolMacAddress ?? "", "[^0-9A-Fa-f]", "");
            if (macClean.Length != 12) return;
            byte[] macBytes = Convert.FromHexString(macClean);

            byte[] packet = new byte[102];
            for (int i = 0; i < 6; i++) packet[i] = 0xFF;
            for (int i = 1; i <= 16; i++) Buffer.BlockCopy(macBytes, 0, packet, i * 6, 6);

            using var client = new UdpClient { EnableBroadcast = true };
            try { client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.Broadcast, 1); } catch { }

            int wolPort = profile.WolPort > 0 ? profile.WolPort : 9;
            var ports = new HashSet<int> { wolPort, 7 };
            if (profile.Port > 0 && profile.Port != 3389)
            {
                ports.Add(profile.Port);
            }

            var targets = new List<IPAddress> { IPAddress.Broadcast };
            targets.AddRange(HostProbe.GetDirectedBroadcastAddresses());

            string cleanHost = host.Trim();
            if (cleanHost.Contains(':') && !cleanHost.Contains('['))
            {
                var parts = cleanHost.Split(':');
                cleanHost = parts[0];
            }
            else if (cleanHost.StartsWith('[') && cleanHost.Contains(']'))
            {
                int end = cleanHost.IndexOf(']');
                cleanHost = cleanHost[1..end];
            }

            if (IPAddress.TryParse(cleanHost, out var hostIp))
            {
                targets.Add(hostIp);
            }
            else if (!string.IsNullOrWhiteSpace(cleanHost))
            {
                try
                {
                    var addresses = await Dns.GetHostAddressesAsync(cleanHost);
                    targets.AddRange(addresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork));
                }
                catch { }
            }

            foreach (var ip in targets.Distinct())
            {
                foreach (int port in ports)
                {
                    try
                    {
                        await client.SendAsync(packet, packet.Length, new IPEndPoint(ip, port));
                    }
                    catch { }
                }
            }
        }
        catch
        {
        }
    }

    private void SkipWolWait()
    {
        _skipWait = true;
        _skipWolWait = true;
        BtnSkipWolWait.IsVisible = false;
        TxtLaunchStep.Text = "Skipping wait countdown, proceeding...";
    }

    public void OnSessionEstablished(RdpProfile profile)
    {
        string host = profile.Host ?? "";
        int port = profile.Port > 0 ? profile.Port : 3389;
        UpdateSessionBanner(profile.Name, host, port, unreachable: false, profile);
    }

    private void UpdateSessionBanner(string name, string host, int port, bool unreachable, RdpProfile? profile = null)
    {
        BannerActiveSession.IsVisible = true;
        TxtActiveSessionDetails.Text = $"{name}  •  {host}:{port}";

        if (unreachable)
        {
            BannerActiveSession.Background = new SolidColorBrush(Color.Parse("#2A1212"));
            BannerActiveSession.BorderBrush = new SolidColorBrush(Color.Parse("#7A2A2A"));
            TxtActiveSessionDot.Foreground = new SolidColorBrush(Color.Parse("#FF8A8A"));
            TxtActiveSessionHeading.Foreground = new SolidColorBrush(Color.Parse("#FF8A8A"));
            TxtActiveSessionHeading.Text = "REMOTE PC NOT RESPONDING";
            TxtActiveSessionSub.Text = "The computer stopped answering. It may have gone to sleep, or dropped off the network.";
            TxtActiveSessionSub.Foreground = new SolidColorBrush(Color.Parse("#F0C9C9"));
        }
        else
        {
            BannerActiveSession.Background = new SolidColorBrush(Color.Parse("#162719"));
            BannerActiveSession.BorderBrush = new SolidColorBrush(Color.Parse("#2FBF71"));
            TxtActiveSessionDot.Foreground = new SolidColorBrush(Color.Parse("#2FBF71"));
            TxtActiveSessionHeading.Foreground = new SolidColorBrush(Color.Parse("#2FBF71"));
            TxtActiveSessionHeading.Text = "CONNECTED";
            TxtActiveSessionSub.Text = "Remote session is running.";
            TxtActiveSessionSub.Foreground = new SolidColorBrush(Color.Parse("#9FC7A6"));
        }
    }

    private void EndActiveSession()
    {
        MainActivity.Instance?.StopForegroundSession();
        BannerActiveSession.IsVisible = false;
        TxtActiveSessionDetails.Text = "";
    }

    public void OnSessionEnded()
    {
        BannerActiveSession.IsVisible = false;
        TxtActiveSessionDetails.Text = "";
    }

    public void OnAppResumed()
    {
        if (_biometricPromptPending)
        {
            _biometricPromptPending = false;
            if (_masterKey == null && PanelLocked.IsVisible && !_biometricPromptSuppressed && FindDeviceSeal() != null)
            {
                RequestBiometricPrompt();
            }
        }

        if (OverlayLaunch.IsVisible && _connectCts == null && _launchFailureTcs == null)
        {
            OverlayLaunch.IsVisible = false;
        }

        var activity = MainActivity.Instance;
        if (activity != null && activity.IsSessionActive)
        {
            var p = activity.ActiveSessionProfile;
            string name = p?.Name ?? "Remote PC";
            string host = p?.Host ?? "";
            int port = p?.Port ?? 3389;
            UpdateSessionBanner(name, host, port, activity.ActiveSessionHostUnreachable, p);
        }
        else
        {
            BannerActiveSession.IsVisible = false;
        }

        RefreshBackupReminder();
    }


    private static bool IsSignificantRecoveryChar(char raw)
    {
        char c = char.ToUpperInvariant(raw);
        c = c switch
        {
            'I' or 'L' => '1',
            'O' => '0',
            'U' => 'V',
            _ => c
        };
        return "0123456789ABCDEFGHJKMNPQRSTVWXYZ".IndexOf(c) >= 0;
    }

    private void OnRecoveryInputChanged()
    {
        if (_isFormattingRecovery) return;

        var tb = TxtRecoveryInput;
        string raw = tb.Text ?? "";
        int caret = Math.Clamp(tb.CaretIndex, 0, raw.Length);

        int significantBefore = 0;
        for (int i = 0; i < caret; i++)
        {
            if (IsSignificantRecoveryChar(raw[i])) significantBefore++;
        }

        string clean = RecoveryCode.Normalize(raw);
        if (clean.Length > 52) clean = clean[..52];
        if (significantBefore > clean.Length) significantBefore = clean.Length;

        TxtRecoveryCharCount.Text = $"{clean.Length} / 52 characters";
        TxtRecoveryCharCount.Foreground = new SolidColorBrush(Color.Parse(clean.Length == 52 ? "#2FBF71" : "#9A9AA3"));

        string formatted = RecoveryCode.Format(clean);
        if (formatted == raw) return;

        int newCaret = 0, seen = 0;
        while (newCaret < formatted.Length && seen < significantBefore)
        {
            if (formatted[newCaret] != '-') seen++;
            newCaret++;
        }
        if (newCaret < formatted.Length && formatted[newCaret] == '-' && significantBefore > 0)
        {
            newCaret++;
        }

        _isFormattingRecovery = true;
        try
        {
            tb.Text = formatted;
            tb.CaretIndex = Math.Clamp(newCaret, 0, formatted.Length);
        }
        finally
        {
            _isFormattingRecovery = false;
        }
    }

    private async Task PasteRecoveryCodeAsync()
    {
        try
        {
            var top = TopLevel.GetTopLevel(this);
            if (top?.Clipboard != null)
            {
                string? text = await Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(top.Clipboard);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    TxtRecoveryInput.Text = text.Trim();
                    TxtRecoveryInput.CaretIndex = TxtRecoveryInput.Text?.Length ?? 0;
                }
            }
        }
        catch { }
    }


    private static bool TryValidateVaultBytes(byte[] data, out string error, out int profileCountHint)
    {
        error = "";
        profileCountHint = -1;
        try
        {
            VaultValidation.Read(data);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private async Task ImportVaultFileAsync()
    {
        try
        {
            var top = TopLevel.GetTopLevel(this);
            if (top == null) return;

            MainActivity.Instance?.BeginExternalActivity();
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Select your vault file (.rdpv)",
                AllowMultiple = false
            });

            if (files.Count == 0) return;

            byte[]? importedData;
            await using (var stream = await files[0].OpenReadAsync())
                importedData = await ReadBoundedAsync(stream);
            if (importedData == null)
            {
                TxtFirstRunError.Text = "Choose a vault backup smaller than 16 MB.";
                TxtFirstRunError.IsVisible = true;
                return;
            }

            if (!TryValidateVaultBytes(importedData, out string error, out _))
            {
                TxtFirstRunError.Text = error;
                TxtFirstRunError.IsVisible = true;
                return;
            }

            byte[] toWrite = importedData;
            await Task.Run(() => VaultCrypto.WriteBytesAtomic(toWrite, VaultPath, keepBackup: true));
            AppPrefs.MarkVaultExported();

            ShowLockScreen();
            TxtLockNotice.Text = "Vault imported. Enter its master password to unlock.";
            TxtLockNotice.IsVisible = true;
            TxtLockError.IsVisible = false;
        }
        catch (Exception ex)
        {
            TxtFirstRunError.Text = $"Import failed: {ex.Message}";
            TxtFirstRunError.IsVisible = true;
        }
    }

    private void ShowBackupStatus(string message, bool good)
    {
        TxtVaultBackupStatus.Text = message;
        TxtVaultBackupStatus.Foreground = new SolidColorBrush(Color.Parse(good ? "#2FBF71" : "#FF6B6B"));
        TxtVaultBackupStatus.IsVisible = true;
    }

    private async Task ExportVaultFileAsync()
    {
        try
        {
            if (!File.Exists(VaultPath))
            {
                ShowBackupStatus("There is no vault file to export yet.", false);
                return;
            }

            var top = TopLevel.GetTopLevel(this);
            if (top == null) return;

            MainActivity.Instance?.BeginExternalActivity();
            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save encrypted vault backup",
                DefaultExtension = "rdpv",
                SuggestedFileName = $"rdp_vault_backup_{DateTime.Now:yyyyMMdd_HHmm}.rdpv"
            });

            if (file == null) return;

            byte[] vaultBytes = await File.ReadAllBytesAsync(VaultPath);
            await using var stream = await file.OpenWriteAsync();
            await stream.WriteAsync(vaultBytes);

            AppPrefs.MarkVaultExported();
            RefreshBackupReminder();
            ShowBackupStatus($"Saved ({vaultBytes.Length:N0} bytes). It is still encrypted - your master password is required to open it.", true);
        }
        catch (Exception ex)
        {
            ShowBackupStatus($"Export failed: {ex.Message}", false);
        }
    }

    private async Task ShareVaultBackupAsync()
    {
        try
        {
            if (!File.Exists(VaultPath))
            {
                ShowBackupStatus("There is no vault file to share yet.", false);
                return;
            }

            var ctx = AndroidContext;
            string cacheRoot = ctx.CacheDir?.AbsolutePath ?? Path.GetTempPath();
            string shareDir = Path.Combine(cacheRoot, "share");
            Directory.CreateDirectory(shareDir);

            foreach (var stale in Directory.GetFiles(shareDir, "*.rdpv"))
            {
                try { File.Delete(stale); } catch { }
            }

            string shareName = $"rdp_vault_backup_{DateTime.Now:yyyyMMdd_HHmm}.rdpv";
            string sharePath = Path.Combine(shareDir, shareName);
            File.Copy(VaultPath, sharePath, overwrite: true);

            var javaFile = new Java.IO.File(sharePath);
            var uri = AndroidX.Core.Content.FileProvider.GetUriForFile(ctx, "com.rdpvault.app.fileprovider", javaFile);

            var intent = new global::Android.Content.Intent(global::Android.Content.Intent.ActionSend);
            intent.SetType("application/octet-stream");
            intent.PutExtra(global::Android.Content.Intent.ExtraSubject, "RDP Vault encrypted backup");
            intent.PutExtra(global::Android.Content.Intent.ExtraStream, uri);
            intent.AddFlags(global::Android.Content.ActivityFlags.GrantReadUriPermission);

            var chooser = global::Android.Content.Intent.CreateChooser(intent, "Send encrypted vault backup to...");
            chooser?.AddFlags(global::Android.Content.ActivityFlags.NewTask | global::Android.Content.ActivityFlags.GrantReadUriPermission);

            MainActivity.Instance?.BeginExternalActivity();
            ctx.StartActivity(chooser);

            ShowBackupStatus("Sent to share sheet. Complete sending or saving to finish your backup. (Use 'Save to File' to mark backed up).", true);

            await Task.CompletedTask;
        }
        catch (Exception ex)
        {
            ShowBackupStatus($"Could not open the share sheet: {ex.Message}", false);
        }
    }

    private async Task RestoreVaultFromFileAsync()
    {
        try
        {
            var top = TopLevel.GetTopLevel(this);
            if (top == null) return;

            MainActivity.Instance?.BeginExternalActivity();
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Select the vault backup to restore (.rdpv)",
                AllowMultiple = false
            });

            if (files.Count == 0) return;

            byte[]? importedData;
            await using (var stream = await files[0].OpenReadAsync())
                importedData = await ReadBoundedAsync(stream);
            if (importedData == null)
            {
                ShowRestoreError("Choose a vault backup smaller than 16 MB.");
                return;
            }

            VaultFile staged;
            try
            {
                staged = VaultValidation.Read(importedData);
            }
            catch (Exception ex)
            {
                ShowRestoreError(ex.Message);
                return;
            }

            _stagedRestoreBytes = importedData;
            _stagedRestoreVaultFile = staged;

            TxtVerifyBackupPass.Text = "";
            TxtVerifyBackupPassError.IsVisible = false;
            OverlayVerifyBackupPassword.IsVisible = true;
        }
        catch (Exception ex)
        {
            ShowRestoreError($"Restore failed: {ex.Message}");
        }
    }

    private void ShowRestoreError(string message)
    {
        if (PanelLocked.IsVisible)
        {
            TxtLockError.Text = message;
            TxtLockError.IsVisible = true;
        }
        else
        {
            ShowBackupStatus(message, false);
        }
    }

    private async Task SubmitVerifyBackupPasswordAsync()
    {
        string pass = TxtVerifyBackupPass.Text ?? "";
        if (string.IsNullOrEmpty(pass))
        {
            TxtVerifyBackupPassError.Text = "Please enter the backup's master password.";
            TxtVerifyBackupPassError.IsVisible = true;
            return;
        }

        if (_stagedRestoreVaultFile == null || _stagedRestoreBytes == null)
        {
            OverlayVerifyBackupPassword.IsVisible = false;
            return;
        }

        TxtVerifyBackupPassError.IsVisible = false;

        try
        {
            var (testMaster, testPayload) = await Task.Run(() => VaultCrypto.Open(_stagedRestoreVaultFile, pass));
            int count = 0;
            try
            {
                VaultValidation.ValidatePayload(testPayload);
                count = testPayload.Profiles?.Count ?? 0;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(testMaster);
                testPayload.ClearSensitiveMemory();
            }

            OverlayVerifyBackupPassword.IsVisible = false;
            string found = $"Backup verified successfully ({count} connection{(count == 1 ? "" : "s")} found).\n\n";
            if (_payload?.Profiles is { } currentProfiles)
            {
                int current = currentProfiles.Count;
                TxtConfirmRestoreMessage.Text = found +
                    $"Restoring will replace the {current} connection{(current == 1 ? "" : "s")} and all settings currently on this phone with whatever is inside the backup. " +
                    "A copy of your current vault is saved alongside it as a .bak first.";
            }
            else if (File.Exists(VaultPath))
            {
                TxtConfirmRestoreMessage.Text = found +
                    "Restoring will REPLACE the vault currently on this phone - every connection and setting in it - with the backup. " +
                    "That vault is locked, so RDP Vault cannot tell how many connections it holds. " +
                    "If you still know its master password and it holds anything you need, cancel, unlock it and use Settings > Save to file first. " +
                    "A .bak copy of it is kept, but RDP Vault cannot restore that copy for you.";
            }
            else
            {
                TxtConfirmRestoreMessage.Text = found +
                    "There is no vault on this phone yet; the backup becomes this phone's vault.";
            }
            OverlayConfirmRestoreVault.IsVisible = true;
        }
        catch (Exception ex)
        {
            TxtVerifyBackupPassError.Text = "Cannot open backup: " + (ex is InvalidDataException ? ex.Message : "Incorrect master password.");
            TxtVerifyBackupPassError.IsVisible = true;
        }
    }

    private async Task ExecuteVaultRestoreAsync()
    {
        OverlayConfirmRestoreVault.IsVisible = false;
        if (_stagedRestoreBytes == null) return;

        try
        {
            byte[] restoreBytes = _stagedRestoreBytes;
            await Task.Run(() =>
            {
                if (File.Exists(VaultPath))
                    File.Copy(VaultPath, VaultPath + AppPaths.BeforeRestoreSuffix, overwrite: true);
                VaultCrypto.WriteBytesAtomic(restoreBytes, VaultPath, keepBackup: true);
            });
            _stagedRestoreBytes = null;
            _stagedRestoreVaultFile = null;
            AppPrefs.MarkVaultExported();

            LockVault();
            TxtLockNotice.Text = "Vault restored from backup. Enter that vault's master password to unlock.";
            TxtLockNotice.IsVisible = true;
            TxtLockError.IsVisible = false;
        }
        catch (Exception ex)
        {
            ShowRestoreError($"Restore failed: {ex.Message}");
        }
    }
}
