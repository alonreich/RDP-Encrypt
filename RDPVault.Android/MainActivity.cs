using System;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Content.Res;
using Android.OS;
using Android.Views;
using AndroidX.Biometric;
using AndroidX.Core.Content;
using Avalonia;
using Avalonia.Android;
using RDPVault;
using RDPVault.Android.Platform;
using RDPVault.Android.Rdp;
using RDPVault.Android.Services;

namespace RDPVault.Android;

[Activity(
    Name = "com.rdpvault.app.MainActivity",
    Label = "RDP Vault",
    Theme = "@style/MainTheme",
    Icon = "@mipmap/icon",
    RoundIcon = "@mipmap/icon",
    MainLauncher = true,
    Exported = true,
    LaunchMode = LaunchMode.SingleTask,
    WindowSoftInputMode = global::Android.Views.SoftInput.AdjustResize,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode | ConfigChanges.SmallestScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.Density | ConfigChanges.FontScale)]
public class MainActivity : AvaloniaMainActivity<App>
{
    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        return base.CustomizeAppBuilder(builder)
            .WithInterFont()
            .With(new AndroidPlatformOptions
            {
                RenderingMode = new[] { AndroidRenderingMode.Egl, AndroidRenderingMode.Software }
            });
    }

    private RdpSessionService? _sessionService;
    private bool _serviceBound;
    private ServiceConnection? _serviceConnection;

    private class ServiceConnection : Java.Lang.Object, IServiceConnection
    {
        private readonly MainActivity _activity;
        public ServiceConnection(MainActivity activity) => _activity = activity;

        public void OnServiceConnected(ComponentName? name, IBinder? service)
        {
            if (service is RdpSessionService.LocalBinder binder)
            {
                _activity._sessionService = binder.Service;
                _activity._serviceBound = true;
            }
        }

        public void OnServiceDisconnected(ComponentName? name)
        {
            _activity._sessionService = null;
            _activity._serviceBound = false;
        }
    }

    public static MainActivity? Instance { get; private set; }

    public static int ConfiguredLockMinutes { get; set; } = 5;

    public static bool LockImmediatelyOnBackground { get; set; } = true;

    private static DateTime _externalActivitySuppressUntilUtc = DateTime.MinValue;

    private static DateTime _lastBackgroundedUtc = DateTime.MinValue;

    private static int _startedActivityCount;

    private static readonly Handler _lockHandler = new(Looper.MainLooper!);

    private static readonly Action _deferredLockCheck = () =>
    {
        if (IsAppInForeground || Instance?.IsConnecting == true) return;
        RunOnAvalonia(() => ResolveMainView()?.AutoLockIfUnlocked());
    };

    public static bool IsAppInForeground => _startedActivityCount > 0;

    public static int ForegroundGeneration { get; private set; }

    public static bool IsVaultUnlockedForSession => ResolveMainView()?.IsVaultUnlocked == true;

    public void BeginExternalActivity(int suppressSeconds = 120)
    {
        _externalActivitySuppressUntilUtc = DateTime.UtcNow.AddSeconds(suppressSeconds);
    }

    private static bool IsExternalActivitySuppressed => DateTime.UtcNow < _externalActivitySuppressUntilUtc;

    public static void NotifyActivityStarted()
    {
        _startedActivityCount++;
        if (_startedActivityCount == 1) OnAppForegrounded();
    }

    public static void NotifyActivityStopped()
    {
        if (_startedActivityCount == 0) return;
        _startedActivityCount--;
        if (_startedActivityCount == 0) OnAppBackgrounded();
    }

    public static void ReportUserActivity()
    {
        try { ResolveMainView()?.NotifyUserActivity(); } catch { }
    }

    private static void RunOnAvalonia(Action action)
    {
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            try { action(); } catch (Exception ex) { AppLog.Warn("Lock policy: " + ex.Message); }
        }
        else
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                try { action(); } catch (Exception ex) { AppLog.Warn("Lock policy: " + ex.Message); }
            });
        }
    }

    private static void OnAppBackgrounded()
    {
        _lastBackgroundedUtc = DateTime.UtcNow;
        RunOnAvalonia(() => ResolveMainView()?.SuspendIdleTimer());

        if (Instance?.IsConnecting == true) return;

        bool sessionActive = RdpSessionBridge.ActiveSession != null;
        if (!LockImmediatelyOnBackground && !sessionActive) return;

        if (IsExternalActivitySuppressed)
        {
            _lockHandler.RemoveCallbacks(_deferredLockCheck);
            long delayMs = Math.Max(0, (long)(_externalActivitySuppressUntilUtc - DateTime.UtcNow).TotalMilliseconds);
            _lockHandler.PostDelayed(_deferredLockCheck, delayMs);
            return;
        }

        RunOnAvalonia(() => ResolveMainView()?.AutoLockIfUnlocked());
    }

    private static void OnAppForegrounded()
    {
        ForegroundGeneration++;
        _lockHandler.RemoveCallbacks(_deferredLockCheck);

        bool shouldLock = false;
        if (_lastBackgroundedUtc != DateTime.MinValue)
        {
            TimeSpan elapsed = DateTime.UtcNow - _lastBackgroundedUtc;
            if (ConfiguredLockMinutes > 0 && elapsed.TotalMinutes >= ConfiguredLockMinutes)
            {
                shouldLock = true;
            }
        }
        _lastBackgroundedUtc = DateTime.MinValue;
        _externalActivitySuppressUntilUtc = DateTime.MinValue;

        RunOnAvalonia(() =>
        {
            var mainView = ResolveMainView();
            if (mainView == null) return;
            if (shouldLock) mainView.AutoLockIfUnlocked();
            mainView.ResumeIdleTimer();
        });
    }

    private PowerManager.WakeLock? _connectingWakeLock;
    public bool IsConnecting { get; private set; }

    public void SetConnectingKeepAwake(bool keepAwake)
    {
        IsConnecting = keepAwake;
        RunOnUiThread(() =>
        {
            try
            {
                if (keepAwake)
                {
                    Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
                    if (_connectingWakeLock == null)
                    {
                        var pm = (PowerManager?)GetSystemService(PowerService);
                        if (pm != null)
                        {
                            _connectingWakeLock = pm.NewWakeLock(WakeLockFlags.Partial, "RDPVault:ConnectingWakeLock");
                            _connectingWakeLock?.SetReferenceCounted(false);
                        }
                    }
                    if (_connectingWakeLock != null && !_connectingWakeLock.IsHeld)
                    {
                        _connectingWakeLock.Acquire(120_000);
                    }
                }
                else
                {
                    Window?.ClearFlags(WindowManagerFlags.KeepScreenOn);
                    if (_connectingWakeLock != null && _connectingWakeLock.IsHeld)
                    {
                        _connectingWakeLock.Release();
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("SetConnectingKeepAwake error: " + ex.Message);
            }
        });
    }

    public void RequestNotificationPermissionIfNeeded()
    {
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(33))
            {
                if (CheckSelfPermission(global::Android.Manifest.Permission.PostNotifications) != Permission.Granted)
                {
                    RequestPermissions(new[] { global::Android.Manifest.Permission.PostNotifications }, 1002);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Notification permission request: " + ex.Message);
        }
    }

    public void ApplyScreenSecurity()
    {
        try
        {
            bool allowScreenshots = AppPrefs.GetBool(AppPrefs.KeyAllowScreenshots, false);
            if (allowScreenshots)
            {
                Window?.ClearFlags(WindowManagerFlags.Secure);
            }
            else
            {
                Window?.SetFlags(WindowManagerFlags.Secure, WindowManagerFlags.Secure);
            Activities.RdpSessionActivity.CurrentInstance?.ApplyScreenSecurity();
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("FLAG_SECURE apply failed: " + ex.Message);
        }
    }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        Instance = this;
        AppLog.Initialize(this);
        base.OnCreate(savedInstanceState);

        ApplyScreenSecurity();
        RequestNotificationPermissionIfNeeded();

        try
        {
            var serviceIntent = new Intent(this, typeof(RdpSessionService));
            _serviceConnection = new ServiceConnection(this);
            BindService(serviceIntent, _serviceConnection, Bind.AutoCreate);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Background service bind skipped: " + ex.Message);
        }
    }

    private static Views.MainView? ResolveMainView()
    {
        try
        {
            if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.ISingleViewApplicationLifetime singleView
                && singleView.MainView is Views.MainView mainView)
            {
                return mainView;
            }
        }
        catch { }
        return null;
    }

    public override void OnUserInteraction()
    {
        base.OnUserInteraction();
        try { ResolveMainView()?.NotifyUserActivity(); } catch { }
    }

    public bool IsInForeground { get; private set; }

    protected override void OnStart()
    {
        base.OnStart();
        NotifyActivityStarted();
    }

    protected override void OnStop()
    {
        NotifyActivityStopped();
        base.OnStop();
    }

    protected override void OnPause()
    {
        base.OnPause();
        IsInForeground = false;
    }

    protected override void OnResume()
    {
        base.OnResume();
        IsInForeground = true;
        try
        {
            RequestedOrientation = ScreenOrientation.Unspecified;

            ApplyScreenSecurity();

            Window?.SetBackgroundDrawable(new global::Android.Graphics.Drawables.ColorDrawable(global::Android.Graphics.Color.ParseColor("#0E0E10")));

            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    var mainView = ResolveMainView();
                    if (mainView == null) return;

                    mainView.OnAppResumed();
                    mainView.CheckAndWipeExpiredClipboard();
                    mainView.InvalidateVisual();
                }
                catch { }
            });

            Task.Delay(60).ContinueWith(_ =>
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.ISingleViewApplicationLifetime singleView)
                        {
                            singleView.MainView?.InvalidateVisual();
                        }
                    }
                    catch { }
                });
            });

            if (Intent?.Action == RdpSessionService.ActionResumeRemoteDesktop)
            {
                Intent.SetAction("");
                HandleResumeRemoteDesktopIntent();
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("OnResume lifecycle restore: " + ex.Message);
        }
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        Intent = intent;
        string? action = intent?.Action;
        if (action == RdpSessionService.ActionEndSession || action == RdpSessionService.ActionResumeRemoteDesktop)
        {
            intent?.SetAction("");
        }

        if (action == RdpSessionService.ActionEndSession)
        {
            EndForegroundSession();
            OnSessionEndedFromNotification();
        }
        else if (action == RdpSessionService.ActionResumeRemoteDesktop)
        {
            HandleResumeRemoteDesktopIntent();
        }
    }

    public void HandleResumeRemoteDesktopIntent() => HandleResumeRemoteDesktopIntent(0);

    private void HandleResumeRemoteDesktopIntent(int attempt)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            var mainView = ResolveMainView();
            if (mainView == null)
            {
                if (attempt < 20)
                {
                    _lockHandler.PostDelayed(() => HandleResumeRemoteDesktopIntent(attempt + 1), 150);
                }
                return;
            }

            if (mainView.IsVaultUnlocked)
            {
                Rdp.RdpLauncher.ResumeRemoteDesktop(this);
            }
            else
            {
                mainView.PromptUnlockForSessionResume();
            }
        });
    }

    public void NotifySessionStateChanged()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            try { ResolveMainView()?.OnAppResumed(); } catch { }
        });
    }

    public void OnSessionEndedFromNotification()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            try { ResolveMainView()?.OnSessionEnded(); } catch { }
        });
    }

    public override void OnBackPressed()
    {
        try
        {
            var mainView = ResolveMainView();
            if (mainView != null && mainView.HandleBackPressed())
            {
                return;
            }

            if (LockImmediatelyOnBackground && !IsSessionActive)
            {
                mainView?.AutoLockIfUnlocked();
            }
        }
        catch { }

        MoveTaskToBack(true);
    }

    public override void OnConfigurationChanged(Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);
        try
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                try { ResolveMainView()?.InvalidateVisual(); } catch { }
            });
        }
        catch { }
    }

    public bool IsSessionActive => Rdp.RdpSessionBridge.IsConnected && Rdp.RdpSessionBridge.ActiveSession != null;
    public RdpProfile? ActiveSessionProfile => Rdp.RdpSessionBridge.ConnectedProfile ?? _sessionService?.ActiveProfile;
    public bool ActiveSessionHostUnreachable => _sessionService?.HostUnreachable == true;

    public void OnSessionConnected(RdpProfile? profile)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            try
            {
                if (profile != null)
                {
                    StartForegroundSession(profile);
                    ResolveMainView()?.OnSessionEstablished(profile);
                }
            }
            catch { }
        });
    }

    public void PersistProfileSignIn(RdpProfile? profile, string userName, char[] password, Action<bool> done)
    {
        if (profile == null)
        {
            Array.Clear(password);
            done(false);
            return;
        }
        Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
        {
            bool saved = false;
            try
            {
                var view = ResolveMainView();
                if (view != null) saved = await view.PersistProfileSignInAsync(profile.Id, userName, password);
            }
            catch (Exception ex) { AppLog.Warn("Saving sign-in failed: " + ex.GetType().Name); }
            finally { Array.Clear(password); }
            done(saved);
        });
    }

    public void PersistCertificatePin(RdpProfile? profile, string fingerprint, bool isGateway)
    {
        if (profile == null || string.IsNullOrEmpty(fingerprint)) return;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            try { ResolveMainView()?.PersistCertificatePin(profile.Id, fingerprint, isGateway); } catch { }
        });
    }

    public void OnSessionEnded()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            try
            {
                EndForegroundSession();
                ResolveMainView()?.OnSessionEnded();
            }
            catch { }
        });
    }

    public void StartForegroundSession(RdpProfile profile)
    {
        try
        {
            RequestNotificationPermissionIfNeeded();
            if (_sessionService != null)
            {
                _sessionService.StartSession(profile);
            }
            else
            {
                var intent = new Intent(this, typeof(RdpSessionService));
                intent.SetAction(RdpSessionService.ActionStartSession);
                intent.PutExtra(RdpSessionService.ExtraProfileName, profile.Name);
                if (OperatingSystem.IsAndroidVersionAtLeast(26))
                {
                    StartForegroundService(intent);
                }
                else
                {
                    StartService(intent);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Failed to start foreground session: " + ex.Message);
        }
    }

    public void EndForegroundSession()
    {
        try
        {
            _sessionService?.EndSession();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Failed to end foreground session: " + ex.Message);
        }
    }

    public void StopForegroundSession() => EndForegroundSession();

    protected override void OnDestroy()
    {
        if (_connectingWakeLock != null && _connectingWakeLock.IsHeld)
        {
            try { _connectingWakeLock.Release(); } catch { }
            _connectingWakeLock = null;
        }
        if (Instance == this) Instance = null;
        if (_serviceBound && _serviceConnection != null)
        {
            try { UnbindService(_serviceConnection); } catch { }
            _serviceBound = false;
        }
        base.OnDestroy();
    }
}
