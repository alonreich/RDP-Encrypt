using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Content.Res;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;
using AndroidX.AppCompat.App;
using AndroidX.Core.View;
using RDPVault.Android.Platform;
using RDPVault.Android.Rdp;
using RDPVault.Android.Services;

namespace RDPVault.Android.Activities;

[Activity(
    Label = "Remote Desktop",
    LaunchMode = LaunchMode.SingleTask,
    TaskAffinity = "com.rdpvault.app.rdpsession",
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout |
                           ConfigChanges.SmallestScreenSize | ConfigChanges.UiMode | ConfigChanges.Density | ConfigChanges.FontScale,
    WindowSoftInputMode = SoftInput.AdjustResize,
    ScreenOrientation = ScreenOrientation.Sensor,
    Theme = "@style/Theme.AppCompat.NoActionBar.FullScreen"
)]
public class RdpSessionActivity : AppCompatActivity, TextureView.ISurfaceTextureListener, View.IOnTouchListener
{
    private FreeRdpSession? _session;
    private RdpSessionConfig? _config;
    private TextureView? _textureView;
    private volatile bool _isSurfaceAvailable;
    private Bitmap? _frameBitmap;
    private Java.Nio.ByteBuffer? _pixelBuffer;
    private IntPtr _pixelBufferAddress;
    private int _pixelBufferBytes;
    private readonly object _renderLock = new();
    private bool _isExplicitDisconnect = false;

    private float _scale = 1.0f;
    private float _panX = 0f;
    private float _panY = 0f;
    private int _screenWidth;
    private int _screenHeight;
    private volatile int _imeHeight = 0;
    private volatile int _keysBarObstruction = 0;

    private float _cursorX = 960f;
    private float _cursorY = 540f;
    private bool _directTouchMode = false;
    private bool _isRightClickArmed = false;
    private bool _isDragging = false;
    private bool _isPotentialDoubleClick = false;
    private long _lastTapTime = 0;
    private float _lastTouchX = 0;
    private float _lastTouchY = 0;
    private float _touchStartX = 0;
    private float _touchStartY = 0;
    private long _touchStartTime = 0;
    private bool _hasMoved = false;
    private bool _isTwoFingerGesture = false;
    private bool _isScaling = false;
    private float _prevFocusX = 0;
    private float _prevFocusY = 0;
    private ScaleGestureDetector? _scaleDetector;

    private bool _isTextCaretActive = false;
    private long _lastClickOrTapTime = 0;
    private bool _keyboardAutoTriggered = false;
    private long _lastManualKeyboardCloseTime = 0;
    private Bitmap? _arrowCursorBitmap;
    private Bitmap? _ibeamCursorBitmap;

    private FrameLayout? _rootLayout;
    private View? _topControls;
    private LinearLayout? _topBar;
    private Button? _collapsedHandle;
    private ImageView? _cursorView;
    private View? _loadingOverlay;
    private ProgressBar? _progressBar;
    private TextView? _statusText;
    private Button? _topModeBtn;
    private Button? _clickFlipperBtn;
    private View? _helpOverlay;

    private LinearLayout? _keyboardAssistantBar;
    private EditText? _hiddenInput;

    private enum ModifierMode { Inactive, Latched, Locked }
    private ModifierMode _ctrlMode = ModifierMode.Inactive;
    private ModifierMode _altMode = ModifierMode.Inactive;
    private ModifierMode _shiftMode = ModifierMode.Inactive;
    private ModifierMode _winMode = ModifierMode.Inactive;
    private Button? _btnCtrl;
    private Button? _btnAlt;
    private Button? _btnShift;
    private Button? _btnWin;

    private readonly Handler _collapseHandler = new(Looper.MainLooper!);
    private Action? _collapseRunnable;

    private readonly Handler _edgeScrollHandler = new(Looper.MainLooper!);
    private bool _isEdgeScrolling = false;
    private float _edgeScrollSpeedX = 0f;
    private float _edgeScrollSpeedY = 0f;

    private readonly Handler _longPressHandler = new(Looper.MainLooper!);
    private Action? _longPressRunnable;
    private bool _isLongPressTriggered = false;

    private bool _directPressPending = false;
    private bool _snapToLastTap;
    private long _lastDirectTapTime;
    private float _lastDirectTapScreenX, _lastDirectTapScreenY;
    private float _lastDirectTapRemoteX, _lastDirectTapRemoteY;
    private ushort _directPressButton = 0;
    private float _scrollAccumY = 0f;

    private FrameLayout? _topContainer;
    private float _toolbarPreferredTx = 0f;
    private TextView? _hintLabel;
    private TextView? _rightArmedBadge;
    private readonly Handler _hintHandler = new(Looper.MainLooper!);
    private Action? _hintHideRunnable;
    private readonly List<View> _fnKeys = new();
    private Button? _autoKbdBtn;
    internal static RdpSessionActivity? CurrentInstance { get; private set; }
    private bool _isHoldEngaged = false;
    private LinearLayout? _lockCover;
    private TextView? _lockCoverText;
    private Button? _lockCoverUnlockBtn;
    private int _autoUnlockGeneration = -1;
    private Button? _vaultBtn;

    private volatile bool _certRejectedByUser;
    private volatile bool _certPromptTimedOut;

    private bool _gestureDidScale;
    private float _twoFingerStartFocusX;
    private float _twoFingerStartFocusY;

    private Button? _kbdBtn;
    private Button? _keysBtn;
    private Button? _discBtn;
    private bool _compactToolbar;

    private float _ibeamHotspotX;
    private float _ibeamHotspotY;

    internal void MarkExplicitDisconnect(FreeRdpSession? session)
    {
        if (session != null && ReferenceEquals(session, _session)) _isExplicitDisconnect = true;
    }

    internal void ApplyScreenSecurity()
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
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("ApplyScreenSecurity failed: " + ex.Message);
        }
    }

    private static bool AutoKeyboardEnabled => AppPrefs.GetBool(AppPrefs.KeyAutoKeyboardOnText, false);

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
        if (Window != null) WindowCompat.SetDecorFitsSystemWindows(Window, false);
        ApplyImmersiveFullscreen();

        UpdateScreenMetrics();

        _rootLayout = new FrameLayout(this)
        {
            LayoutParameters = new ViewGroup.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.MatchParent)
        };
        _rootLayout.SetBackgroundColor(Color.Black);

        ViewCompat.SetOnApplyWindowInsetsListener(_rootLayout, new InsetListener(this));

        _textureView = new TextureView(this)
        {
            LayoutParameters = new FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.MatchParent,
                FrameLayout.LayoutParams.MatchParent)
        };
        _textureView.SurfaceTextureListener = this;
        _textureView.SetOnTouchListener(this);
        _rootLayout.AddView(_textureView);

        _hiddenInput = CreateHiddenInput();
        _rootLayout.AddView(_hiddenInput);

        _cursorView = CreateCursorView();
        _rootLayout.AddView(_cursorView);

        _rightArmedBadge = CreateRightArmedBadge();
        _rootLayout.AddView(_rightArmedBadge);

        _keyboardAssistantBar = CreateKeyboardAssistantBar();
        _rootLayout.AddView(_keyboardAssistantBar);

        _topControls = CreateTopControls();
        _rootLayout.AddView(_topControls);
        CurrentInstance = this;
        ApplyScreenSecurity();

        _loadingOverlay = CreateLoadingOverlay(out _progressBar, out _statusText);
        _rootLayout.AddView(_loadingOverlay);

        SetContentView(_rootLayout);

        _scaleDetector = new ScaleGestureDetector(this, new ScaleListener(this));

        try
        {
            var cm = (ClipboardManager?)GetSystemService(ClipboardService);
            _clipListener = new ClipChangedListener(this);
            cm?.AddPrimaryClipChangedListener(_clipListener);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Clipboard listener: " + ex.GetType().Name);
        }

        _collapseRunnable = () =>
        {
            if (_keyboardAssistantBar != null && _keyboardAssistantBar.Visibility == ViewStates.Visible) return;
            if (_imeHeight > 0) return;
            if (_isRightClickArmed) return;
            CollapseTopBar();
        };

        if (RdpSessionBridge.ActiveSession != null && RdpSessionBridge.ActiveSession.IsConnected)
        {
            _session = RdpSessionBridge.ActiveSession;
            _config = _session.Config;
            _cursorX = _session.RemoteWidth / 2f;
            _cursorY = _session.RemoteHeight / 2f;

            BindSessionEvents(_session);

            if (_loadingOverlay != null) _loadingOverlay.Visibility = ViewStates.Gone;
            if (_progressBar != null) _progressBar.Visibility = ViewStates.Gone;
            if (_statusText != null) _statusText.Visibility = ViewStates.Gone;

            _session.RequestRedraw();
            UpdateCursorPosition();
            RedrawCurrentFrame();
            ScheduleCollapseTimer();
            CheckAndShowFirstSessionGuide();
        }
        else
        {
            var config = RdpSessionBridge.ConsumePendingConfig();
            if (config == null)
            {
                Toast.MakeText(this, "No active session to resume.", ToastLength.Short)?.Show();
                Finish();
                return;
            }

            _config = config;
            _cursorX = config.Width / 2f;
            _cursorY = config.Height / 2f;

            InitializeAndConnect(config);
        }
    }

    private void BindSessionEvents(FreeRdpSession session)
    {
        session.Connected += OnSessionConnected;
        session.ConnectionFailed += OnSessionConnectionFailed;
        session.Disconnected += OnSessionDisconnected;
        session.FramebufferUpdated += OnFramebufferUpdated;
        session.PointerTypeChanged += OnPointerTypeChanged;
        session.CertificateTrusted += OnCertificateTrusted;
        session.Reconnecting += OnSessionReconnecting;
        session.Reconnected += OnSessionReconnected;
        session.WaitingForNetwork += OnSessionWaitingForNetwork;
        session.RemoteClipboardReceived += OnRemoteClipboardReceived;
        session.LocalClipboardProvider = ReadLocalClipboardForSession;
        session.CertificatePrompt = PromptCertificateTrust;
        session.CredentialPrompt = PromptCredentials;
    }

    private volatile bool _isReconnecting;

    private void OnSessionReconnecting(int attempt, int max)
    {
        _isReconnecting = true;
        ShowProgressStatus($"Connection lost. Reconnecting ({attempt} of {max})...");
    }

    private void OnSessionWaitingForNetwork()
    {
        _isReconnecting = true;
        ShowProgressStatus("No network. Waiting for Wi-Fi or mobile data to come back...");
    }

    private void ShowProgressStatus(string text)
    {
        RunOnUiThread(() =>
        {
            if (IsFinishing || IsDestroyed) return;
            if (_loadingOverlay != null) _loadingOverlay.Visibility = ViewStates.Visible;
            if (_progressBar != null) _progressBar.Visibility = ViewStates.Visible;
            if (_statusText != null)
            {
                _statusText.Visibility = ViewStates.Visible;
                _statusText.Text = text;
            }
            ExpandTopBar();
        });
    }

    private void CancelConnecting()
    {
        _isExplicitDisconnect = true;
        _session?.Disconnect();
        Finish();
    }


    private string? ReadLocalClipboardForSession()
    {
        if (_config?.AllowClipboard != true) return null;
        string? result = null;
        void Read()
        {
            if (IsSessionLocked || IsFinishing || IsDestroyed) return;
            try
            {
                var cm = (ClipboardManager?)GetSystemService(ClipboardService);
                var item = cm?.PrimaryClip?.ItemCount > 0 ? cm.PrimaryClip.GetItemAt(0) : null;
                string? text = item?.CoerceToText(this)?.ToString();
                result = string.IsNullOrEmpty(text) ? null : text;
            }
            catch (Exception ex)
            {
                AppLog.Warn("Clipboard read: " + ex.GetType().Name);
            }
        }

        if (Looper.MyLooper() == Looper.MainLooper)
        {
            Read();
            return result;
        }
        using var done = new System.Threading.ManualResetEventSlim(false);
        RunOnUiThread(() => { try { Read(); } finally { done.Set(); } });
        done.Wait(TimeSpan.FromSeconds(2));
        return result;
    }

    private void OnRemoteClipboardReceived(string text)
    {
        RunOnUiThread(() =>
        {
            if (IsFinishing || IsDestroyed || IsSessionLocked || _config?.AllowClipboard != true) return;
            try
            {
                var cm = (ClipboardManager?)GetSystemService(ClipboardService);
                var clip = ClipData.NewPlainText("Remote PC", text);
                if (clip != null && OperatingSystem.IsAndroidVersionAtLeast(33) && clip.Description != null)
                {
                    var extras = new PersistableBundle();
                    extras.PutBoolean("android.content.extra.IS_SENSITIVE", true);
                    clip.Description.Extras = extras;
                }
                _ignoreNextLocalClipChange = true;
                if (cm != null) cm.PrimaryClip = clip;
            }
            catch (Exception ex)
            {
                AppLog.Warn("Clipboard write: " + ex.GetType().Name);
            }
        });
    }

    private bool _ignoreNextLocalClipChange;
    private ClipChangedListener? _clipListener;

    private void AnnounceLocalClipboardToPc()
    {
        var session = _session;
        if (session == null || _config?.AllowClipboard != true || IsSessionLocked) return;
        Task.Run(() => session.AnnounceLocalClipboard());
    }

    private sealed class ClipChangedListener : Java.Lang.Object, ClipboardManager.IOnPrimaryClipChangedListener
    {
        private readonly RdpSessionActivity _act;
        public ClipChangedListener(RdpSessionActivity act) => _act = act;

        public void OnPrimaryClipChanged()
        {
            if (_act._ignoreNextLocalClipChange)
            {
                _act._ignoreNextLocalClipChange = false;
                return;
            }
            _act.AnnounceLocalClipboardToPc();
        }
    }

    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        if (hasFocus) AnnounceLocalClipboardToPc();
    }

    private void OnSessionReconnected()
    {
        _isReconnecting = false;
        RunOnUiThread(() =>
        {
            if (IsFinishing || IsDestroyed) return;
            if (_loadingOverlay != null) _loadingOverlay.Visibility = ViewStates.Gone;
            ShowHint("Reconnected");
            RedrawCurrentFrame();
            UpdateCursorPosition();
            ScheduleCollapseTimer();
        });
    }

    private void UnbindSessionEvents(FreeRdpSession session)
    {
        session.Connected -= OnSessionConnected;
        session.ConnectionFailed -= OnSessionConnectionFailed;
        session.Disconnected -= OnSessionDisconnected;
        session.FramebufferUpdated -= OnFramebufferUpdated;
        session.PointerTypeChanged -= OnPointerTypeChanged;
        session.CertificateTrusted -= OnCertificateTrusted;
        session.Reconnecting -= OnSessionReconnecting;
        session.Reconnected -= OnSessionReconnected;
        session.WaitingForNetwork -= OnSessionWaitingForNetwork;
        session.RemoteClipboardReceived -= OnRemoteClipboardReceived;
        session.LocalClipboardProvider = null;
        session.CertificatePrompt = null;
        session.CredentialPrompt = null;
    }

    private bool PromptCertificateTrust(string host, string fingerprint, bool changed)
    {
        if (IsFinishing || IsDestroyed) return false;

        bool accepted = false;
        AndroidX.AppCompat.App.AlertDialog? dialog = null;
        using var answered = new System.Threading.ManualResetEventSlim(false);
        RunOnUiThread(() =>
        {
            try
            {
                string intro = changed
                    ? $"WARNING: the certificate of {host} is DIFFERENT from the one you trusted before. " +
                      "This happens when the computer was reinstalled or its certificate renewed - or when someone is intercepting the connection."
                    : $"This is the first connection to {host} with certificate checking on. Compare the fingerprint with the one shown on the remote computer before trusting it.";
                var builder = new AndroidX.AppCompat.App.AlertDialog.Builder(this);
                builder.SetTitle(changed ? "Remote certificate changed" : "Verify remote computer");
                builder.SetMessage($"{intro}\n\nFingerprint:\n{fingerprint}");
                builder.SetCancelable(false);
                builder.SetPositiveButton(changed ? "Trust new certificate" : "Trust and connect", (_, _) =>
                {
                    accepted = true;
                    answered.Set();
                });
                builder.SetNegativeButton("Cancel", (_, _) => answered.Set());
                dialog = builder.Show();
            }
            catch
            {
                answered.Set();
            }
        });

        bool answeredInTime = answered.Wait(TimeSpan.FromMinutes(2));
        if (!answeredInTime)
        {
            _certPromptTimedOut = true;
            RunOnUiThread(() =>
            {
                try { dialog?.Dismiss(); } catch { }
            });
            return false;
        }
        if (!accepted) _certRejectedByUser = true;
        return accepted;
    }

    private volatile bool _passwordFromPrompt;
    private volatile bool _savePromptedPassword;

    private void SavePromptedPasswordIfRequested()
    {
        if (!_savePromptedPassword || !_passwordFromPrompt) return;
        _savePromptedPassword = false;
        var cfg = _session?.Config;
        if (cfg?.Profile == null || cfg.PasswordChars == null || cfg.PasswordChars.Length == 0) return;

        string userName = string.IsNullOrEmpty(cfg.Domain) ? cfg.Username : cfg.Domain + "\\" + cfg.Username;
        char[] copy = (char[])cfg.PasswordChars.Clone();
        var main = MainActivity.Instance;
        if (main == null)
        {
            Array.Clear(copy);
            ShowHint("Password not saved: open the vault and edit this connection");
            return;
        }
        main.PersistProfileSignIn(cfg.Profile, userName, copy, saved =>
            ShowHint(saved ? "Password saved in this connection" : "Password not saved: the vault is locked"));
    }

    private (string User, char[] Password)? PromptCredentials(string user)
    {
        if (IsFinishing || IsDestroyed) return null;

        (string User, char[] Password)? result = null;
        AndroidX.AppCompat.App.AlertDialog? dialog = null;
        using var answered = new System.Threading.ManualResetEventSlim(false);
        RunOnUiThread(() =>
        {
            try
            {
                float density = Resources?.DisplayMetrics?.Density ?? 2.0f;
                int pad = (int)(20 * density);
                var form = new LinearLayout(this) { Orientation = global::Android.Widget.Orientation.Vertical };
                form.SetPadding(pad, (int)(8 * density), pad, 0);
                int userId = View.GenerateViewId();
                int passId = View.GenerateViewId();

                var userLabel = new TextView(this) { Text = "User name", LabelFor = userId };
                var userBox = new EditText(this)
                {
                    Id = userId,
                    Text = user,
                    InputType = global::Android.Text.InputTypes.ClassText | global::Android.Text.InputTypes.TextVariationVisiblePassword,
                    ContentDescription = "User name"
                };
                userBox.SetSingleLine(true);
                userBox.SetAutofillHints(View.AutofillHintUsername);

                var passLabel = new TextView(this) { Text = "Password", LabelFor = passId };
                var passBox = new EditText(this)
                {
                    Id = passId,
                    InputType = global::Android.Text.InputTypes.ClassText | global::Android.Text.InputTypes.TextVariationPassword,
                    ContentDescription = "Password",
                    ImeOptions = ImeAction.Done
                };
                passBox.SetSingleLine(true);
                passBox.SetAutofillHints(View.AutofillHintPassword);

                form.AddView(userLabel);
                form.AddView(userBox);
                form.AddView(passLabel);
                form.AddView(passBox);

                CheckBox? saveBox = null;
                if (_config?.Profile != null)
                {
                    saveBox = new CheckBox(this) { Text = "Save password in this connection", Checked = false };
                    saveBox.SetMinHeight((int)(48 * density));
                    form.AddView(saveBox);
                }

                string host = _config?.Host ?? "the remote computer";
                var builder = new AndroidX.AppCompat.App.AlertDialog.Builder(this);
                builder.SetTitle($"Sign in to {_config?.ProfileName ?? host}");
                builder.SetMessage(_askPasswordAfterFailure
                    ? "The saved password was not accepted. Enter the password to use for this session."
                    : "This connection has no saved password. Enter it to sign in.");
                builder.SetView(form);
                builder.SetCancelable(false);
                builder.SetPositiveButton("Sign in", (_, _) => { });
                builder.SetNegativeButton("Cancel", (_, _) => answered.Set());
                dialog = builder.Create();
                dialog.Window?.SetSoftInputMode(SoftInput.StateVisible | SoftInput.AdjustResize);
                MainActivity.Instance?.BeginExternalActivity();
                dialog.Show();

                var signIn = dialog.GetButton((int)DialogButtonType.Positive);
                void Submit()
                {
                    string u = userBox.Text?.Trim() ?? "";
                    string pw = passBox.Text ?? "";
                    if (u.Length == 0) { userBox.Error = "Enter the Windows user name"; userBox.RequestFocus(); return; }
                    if (pw.Length == 0) { passBox.Error = "Enter the password"; passBox.RequestFocus(); return; }
                    result = (u, pw.ToCharArray());
                    passBox.Text = "";
                    _passwordFromPrompt = true;
                    _savePromptedPassword = saveBox?.Checked == true;
                    dialog?.Dismiss();
                    answered.Set();
                }
                if (signIn != null) signIn.Click += (_, _) => Submit();
                passBox.EditorAction += (_, e) =>
                {
                    if (e.ActionId == ImeAction.Done) { Submit(); e.Handled = true; }
                };
                if (string.IsNullOrEmpty(user)) userBox.RequestFocus(); else passBox.RequestFocus();
            }
            catch (Exception ex)
            {
                AppLog.Warn("Sign-in prompt not shown: " + ex.GetType().Name);
                answered.Set();
            }
        });

        if (!answered.Wait(TimeSpan.FromMinutes(2)))
        {
            RunOnUiThread(() => { try { dialog?.Dismiss(); } catch { } });
            return null;
        }
        return result;
    }

    private static bool IsSignInFailure(string reason, uint errorCode)
    {
        uint code = (errorCode & 0xFFFF0000) == ErrConnectClass ? errorCode & 0xFFFF : 0;
        if (code is 0x09 or 0x14 or 0x15 or 0x16 or 0x1B) return true;
        return reason.Contains("logon", StringComparison.OrdinalIgnoreCase) ||
               reason.Contains("password", StringComparison.OrdinalIgnoreCase) ||
               reason.Contains("authentication", StringComparison.OrdinalIgnoreCase);
    }

    private void OnCertificateTrusted(string fingerprint, bool isGateway)
    {
        MainActivity.Instance?.PersistCertificatePin(_session?.Config.Profile, fingerprint, isGateway);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        Intent = intent;
        ApplyImmersiveFullscreen();
        if (_session != null && _session.IsConnected)
        {
            if (_loadingOverlay != null) _loadingOverlay.Visibility = ViewStates.Gone;
            _session.RequestRedraw();
            UpdateCursorPosition();
            RedrawCurrentFrame();
            ScheduleCollapseTimer();
        }
    }

    protected override void OnResume()
    {
        base.OnResume();
        CurrentInstance = this;
        ApplyScreenSecurity();
        ApplyImmersiveFullscreen();
        if (_session != null && _session.IsConnected)
        {
            if (_loadingOverlay != null) _loadingOverlay.Visibility = ViewStates.Gone;
            _session.RequestRedraw();
            UpdateCursorPosition();
            RedrawCurrentFrame();
            ScheduleCollapseTimer();
        }
        EnforceVaultLock(autoRequestUnlock: true);
    }

    protected override void OnStart()
    {
        base.OnStart();
        MainActivity.NotifyActivityStarted();
    }

    protected override void OnStop()
    {
        MainActivity.NotifyActivityStopped();
        base.OnStop();
    }

    public override void OnUserInteraction()
    {
        base.OnUserInteraction();
        if (!IsSessionLocked) MainActivity.ReportUserActivity();
    }


    internal bool IsSessionLocked => _lockCover != null && _lockCover.Visibility == ViewStates.Visible;

    internal void OnVaultLockStateChanged()
    {
        RunOnUiThread(() =>
        {
            if (IsFinishing || IsDestroyed) return;
            EnforceVaultLock(autoRequestUnlock: false);
        });
    }

    private void EnforceVaultLock(bool autoRequestUnlock)
    {
        if (MainActivity.IsVaultUnlockedForSession)
        {
            Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
            if (_lockCover != null && _lockCover.Visibility != ViewStates.Gone)
            {
                _lockCover.Visibility = ViewStates.Gone;
                _session?.RequestRedraw();
                RedrawCurrentFrame();
                ScheduleCollapseTimer();
            }
            return;
        }

        ShowLockCover();
        if (autoRequestUnlock && _autoUnlockGeneration != MainActivity.ForegroundGeneration)
        {
            _autoUnlockGeneration = MainActivity.ForegroundGeneration;
            RequestVaultUnlock();
        }
    }

    private void ShowLockCover()
    {
        if (_rootLayout == null) return;
        if (_lockCover == null)
        {
            float density = Resources?.DisplayMetrics?.Density ?? 2.0f;
            var cover = new LinearLayout(this)
            {
                Orientation = global::Android.Widget.Orientation.Vertical,
                Clickable = true,
                Focusable = true,
                Elevation = 100f * density,
                LayoutParameters = new FrameLayout.LayoutParams(
                    ViewGroup.LayoutParams.MatchParent,
                    ViewGroup.LayoutParams.MatchParent)
            };
            cover.SetGravity(GravityFlags.Center);
            cover.SetBackgroundColor(Color.ParseColor("#0E0E10"));
            int pad = (int)(24 * density);
            cover.SetPadding(pad, pad, pad, pad);

            var title = new TextView(this) { Text = "Session locked", TextSize = 20, Gravity = GravityFlags.Center };
            title.SetTextColor(Color.White);
            title.SetTypeface(null, TypefaceStyle.Bold);
            title.AccessibilityHeading = true;
            cover.AddView(title);

            var body = new TextView(this) { TextSize = 14, Gravity = GravityFlags.Center };
            body.SetTextColor(Color.ParseColor("#B8B8C0"));
            body.SetPadding(0, (int)(8 * density), 0, (int)(20 * density));
            cover.AddView(body);

            var unlockBg = new GradientDrawable();
            unlockBg.SetShape(ShapeType.Rectangle);
            unlockBg.SetCornerRadius(8 * density);
            unlockBg.SetColor(Color.ParseColor("#005FB8"));
            var unlock = new Button(this)
            {
                Text = "Unlock",
                TextSize = 16,
                LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, (int)(48 * density))
            };
            unlock.SetAllCaps(false);
            unlock.SetMinimumWidth((int)(160 * density));
            unlock.SetTextColor(Color.White);
            unlock.Background = Pressable(unlockBg);
            unlock.Click += (_, _) => RequestVaultUnlock();
            cover.AddView(unlock);

            _lockCover = cover;
            _lockCoverText = body;
            _lockCoverUnlockBtn = unlock;
            _rootLayout.AddView(cover);
        }

        string name = _session?.Config.ProfileName ?? _config?.ProfileName ?? "the remote computer";
        if (_lockCoverText != null)
        {
            _lockCoverText.Text = $"Unlock RDP Vault to see and control {name}. The connection stays open.";
        }

        bool wasVisible = _lockCover.Visibility == ViewStates.Visible;
        _lockCover.Visibility = ViewStates.Visible;
        _lockCover.BringToFront();
        Window?.ClearFlags(WindowManagerFlags.KeepScreenOn);
        if (wasVisible) return;

        HideSoftKeyboard();
        _hiddenInput?.ClearFocus();
        _lockCoverUnlockBtn?.RequestFocus();
        _lockCover.AnnounceForAccessibility("Session locked. Unlock RDP Vault to continue.");
    }

    private void RequestVaultUnlock()
    {
        try
        {
            var intent = new Intent(this, typeof(MainActivity));
            intent.SetAction(RdpSessionService.ActionResumeRemoteDesktop);
            intent.AddFlags(ActivityFlags.NewTask | ActivityFlags.ReorderToFront);
            StartActivity(intent);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Session unlock request failed: " + ex.GetType().Name);
        }
    }

    private void UpdateScreenMetrics()
    {
        if (Build.VERSION.SdkInt >= BuildVersionCodes.R)
        {
            var bounds = WindowManager?.CurrentWindowMetrics?.Bounds;
            _screenWidth = bounds?.Width() ?? Resources?.DisplayMetrics?.WidthPixels ?? 1920;
            _screenHeight = bounds?.Height() ?? Resources?.DisplayMetrics?.HeightPixels ?? 1080;
        }
        else
        {
            _screenWidth = Resources?.DisplayMetrics?.WidthPixels ?? 1920;
            _screenHeight = Resources?.DisplayMetrics?.HeightPixels ?? 1080;
        }
    }

    private void ApplyImmersiveFullscreen()
    {
        try
        {
            if (Window != null)
            {
                var controller = WindowCompat.GetInsetsController(Window, Window.DecorView);
                if (controller != null)
                {
                    controller.Hide(WindowInsetsCompat.Type.SystemBars());
                    controller.SystemBarsBehavior = WindowInsetsControllerCompat.BehaviorShowTransientBarsBySwipe;
                }
                else
                {
#pragma warning disable CS0618
                    Window.DecorView.SystemUiVisibility = (StatusBarVisibility)(
                        SystemUiFlags.ImmersiveSticky |
                        SystemUiFlags.HideNavigation |
                        SystemUiFlags.Fullscreen |
                        SystemUiFlags.LayoutHideNavigation |
                        SystemUiFlags.LayoutFullscreen |
                        SystemUiFlags.LayoutStable);
#pragma warning restore CS0618
                }
            }
        }
        catch { }
    }

    private void InitializeAndConnect(RdpSessionConfig config)
    {
        if (_session != null)
        {
            UnbindSessionEvents(_session);
            _session.Dispose();
            _session = null;
        }

        if (_loadingOverlay != null) _loadingOverlay.Visibility = ViewStates.Visible;
        if (_progressBar != null) _progressBar.Visibility = ViewStates.Visible;
        if (_statusText != null)
        {
            _statusText.Visibility = ViewStates.Visible;
            _statusText.Text = $"Connecting to {config.ProfileName}...";
        }

        _isExplicitDisconnect = false;
        _certRejectedByUser = false;
        _certPromptTimedOut = false;
        _session = new FreeRdpSession(config);
        RdpSessionBridge.ActiveSession = _session;

        BindSessionEvents(_session);
        _session.Start();
    }

    private void OnSessionConnected()
    {
        RdpSessionBridge.IsConnected = true;
        RdpSessionBridge.ConnectedProfile = _session?.Config.Profile;
        RdpSessionBridge.SessionStateChanged?.Invoke();
        MainActivity.Instance?.OnSessionConnected(_session?.Config.Profile);

        if (_session != null)
        {
            var serviceIntent = new Intent(this, typeof(RdpSessionService));
            serviceIntent.SetAction(RdpSessionService.ActionStartSession);
            serviceIntent.PutExtra(RdpSessionService.ExtraProfileName, _session.Config.ProfileName);
            serviceIntent.PutExtra(RdpSessionService.ExtraProfileHost, _session.Config.Host);
            serviceIntent.PutExtra(RdpSessionService.ExtraProfilePort, _session.Config.Port);
            StartService(serviceIntent);
        }

        RunOnUiThread(() =>
        {
            if (IsFinishing || IsDestroyed) return;
            if (_loadingOverlay != null) _loadingOverlay.Visibility = ViewStates.Gone;
            if (_progressBar != null) _progressBar.Visibility = ViewStates.Gone;
            if (_statusText != null) _statusText.Visibility = ViewStates.Gone;
            ShowHint("Connected");
            UpdateCursorPosition();
            RedrawCurrentFrame();
            ScheduleCollapseTimer();
            CheckAndShowFirstSessionGuide();
            SavePromptedPasswordIfRequested();
        });
    }

    private void OnSessionConnectionFailed(string reason)
    {
        bool wasExplicit = _isExplicitDisconnect;
        _isExplicitDisconnect = true;
        _isReconnecting = false;
        TearDownSessionNotification();
        RdpSessionBridge.IsConnected = false;
        RdpSessionBridge.ConnectedProfile = null;
        RdpSessionBridge.ActiveSession = null;
        RdpSessionBridge.SessionStateChanged?.Invoke();
        MainActivity.Instance?.OnSessionEnded();

        uint errorCode = _session?.LastErrorCode ?? 0;
        if (_passwordFromPrompt && IsSignInFailure(reason, errorCode))
        {
            _passwordFromPrompt = false;
            _config?.ClearSecrets();
        }
        RunOnUiThread(() =>
        {
            if (IsFinishing || IsDestroyed) return;
            if (wasExplicit)
            {
                Finish();
                return;
            }
            if (_loadingOverlay != null) _loadingOverlay.Visibility = ViewStates.Gone;
            ShowConnectionFailedDialog(reason, errorCode);
        });
    }

    private void ShowSessionDialog(string title, string guidance, string? details,
        string positive, Action onPositive, string negative, Action onNegative)
    {
        if (IsFinishing || IsDestroyed) return;
        var builder = new AndroidX.AppCompat.App.AlertDialog.Builder(this);
        builder.SetTitle(title);
        builder.SetMessage(guidance);
        builder.SetCancelable(false);
        builder.SetPositiveButton(positive, (_, _) => onPositive());
        builder.SetNegativeButton(negative, (_, _) => onNegative());
        bool hasDetails = !string.IsNullOrWhiteSpace(details);
        if (hasDetails) builder.SetNeutralButton("Details", (_, _) => { });
        AndroidX.AppCompat.App.AlertDialog dialog;
        try
        {
            dialog = builder.Create();
            dialog.Show();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Session dialog not shown: " + ex.GetType().Name);
            return;
        }
        if (!hasDetails) return;
        var detailsBtn = dialog.GetButton((int)DialogButtonType.Neutral);
        if (detailsBtn == null) return;
        detailsBtn.Click += (_, _) =>
        {
            dialog.SetMessage($"{guidance}\n\nTechnical details: {details}");
            detailsBtn.Visibility = ViewStates.Gone;
        };
    }

    private const uint ErrConnectClass = 0x00020000;

    private static string Guidance(string title, string body) => title + System.Environment.NewLine + body;

    private string DescribeConnectionFailure(string reason, uint errorCode)
    {
        if (_certPromptTimedOut)
            return Guidance("Certificate not confirmed in time.", "The certificate prompt was open for 2 minutes without an answer. Tap Retry to see it again.");
        if (_certRejectedByUser)
            return Guidance("Certificate not trusted.", "You chose not to trust this computer's certificate, so the connection was stopped.");
        if (_session?.CredentialsCancelled == true)
            return Guidance("Sign-in cancelled.", "No password was entered. Tap Retry to sign in, or save the password in this connection.");

        uint code = (errorCode & 0xFFFF0000) == ErrConnectClass ? errorCode & 0xFFFF : 0;
        switch (code)
        {
            case 0x09: case 0x14: case 0x15: case 0x16: case 0x1B:
                return Guidance("Sign-in failed.", "Windows did not accept the user name or password. Tap Enter password to sign in for this session, or fix the password saved in this connection.");
            case 0x0E: case 0x0F: case 0x13:
                return Guidance("Password expired.", "The Windows password must be changed. Sign in once on the PC, then update this connection.");
            case 0x12: case 0x17: case 0x18: case 0x19: case 0x1A: case 0x0A: case 0x10:
                return Guidance("Account not allowed to sign in.", "The Windows account is locked, disabled, expired, or not allowed to use Remote Desktop.");
            case 0x0B:
                return Guidance("Connection cancelled.", "The connection was stopped before it finished.");
            case 0x08: case 0x0C:
                return Guidance("Security check failed.", "The PC refused the secure connection. Check Network Level Authentication and the certificate settings on the PC.");
            case 0x04: case 0x05:
                return Guidance("Computer name not found.", "Check the host name in this connection, or use the PC's IP address.");
            case 0x06: case 0x0D: case 0x11:
                return Guidance("Computer not reachable.", "Make sure the PC is on, on the same network or VPN, and accepting Remote Desktop on this port.");
        }

        if (reason.Contains("logon", StringComparison.OrdinalIgnoreCase) ||
            reason.Contains("password", StringComparison.OrdinalIgnoreCase) ||
            reason.Contains("authentication", StringComparison.OrdinalIgnoreCase))
            return Guidance("Sign-in failed.", "Windows did not accept the user name or password. Tap Enter password to sign in for this session, or fix the password saved in this connection.");
        if (reason.Contains("tls", StringComparison.OrdinalIgnoreCase) ||
            reason.Contains("security", StringComparison.OrdinalIgnoreCase) ||
            reason.Contains("certificate", StringComparison.OrdinalIgnoreCase))
            return Guidance("Security check failed.", "The PC refused the secure connection. Check Network Level Authentication and the certificate settings on the PC.");
        if (reason.Contains("timed out", StringComparison.OrdinalIgnoreCase) ||
            reason.Contains("unreachable", StringComparison.OrdinalIgnoreCase))
            return Guidance("Computer not reachable.", "Make sure the PC is on, on the same network or VPN, and accepting Remote Desktop on this port.");

        return Guidance("Could not connect.", "The remote computer did not accept the connection.");
    }

    private void ShowConnectionFailedDialog(string reason, uint errorCode)
    {
        string guidance = DescribeConnectionFailure(reason, errorCode);
        bool signInFailed = _session?.CredentialsCancelled != true && !_certRejectedByUser && !_certPromptTimedOut &&
                            IsSignInFailure(reason, errorCode);
        if (signInFailed)
        {
            ShowSessionDialog("Sign-in Failed", guidance, reason,
                "Enter password", RetryWithTypedPassword, "Back to Vault", Finish);
            return;
        }
        ShowSessionDialog("Connection Failed", guidance, reason,
            "Retry", RetryOrFinish, "Back to Vault", Finish);
    }

    private bool _askPasswordAfterFailure;

    private void RetryWithTypedPassword()
    {
        if (_config == null) { Finish(); return; }
        _config.ClearSecrets();
        _askPasswordAfterFailure = true;
        InitializeAndConnect(_config);
    }

    private void RetryOrFinish()
    {
        if (_config != null) InitializeAndConnect(_config);
        else Finish();
    }

    private static string DescribeSessionEnd(uint errorInfo) => errorInfo switch
    {
        0x01 => Guidance("Disconnected by the PC.", "An administrator or another program ended this remote session."),
        0x02 => Guidance("Signed out by the PC.", "An administrator or another program signed this account out."),
        0x03 => Guidance("Session timed out.", "The PC ended the session after a period of inactivity."),
        0x04 => Guidance("Sign-in timed out.", "The sign-in screen was left open too long."),
        0x05 => Guidance("Another sign-in took over.", "Someone signed in to this PC, locally or remotely, which ended this session."),
        0x06 => Guidance("The PC ran out of memory.", "The remote computer could not keep the session running."),
        0x07 => Guidance("The PC refused the connection.", "The remote computer is not accepting this session."),
        0x09 => Guidance("Account not allowed to sign in.", "This Windows account is not allowed to use Remote Desktop."),
        0x0B => Guidance("Disconnected on the PC.", "The session was disconnected from the remote computer's Start menu."),
        0x0C => Guidance("You signed out.", "You signed out of the remote computer."),
        0 => Guidance("Connection lost.", "The network dropped and reconnecting did not work. Check Wi-Fi or mobile data, then tap Reconnect."),
        _ => Guidance("The PC ended the session.", "The remote computer closed this session.")
    };

    private void OnSessionDisconnected()
    {
        bool wasExplicit = _isExplicitDisconnect;
        _isExplicitDisconnect = true;
        _isReconnecting = false;
        uint errorInfo = _session?.ErrorInfo ?? 0;
        uint lastError = _session?.LastErrorCode ?? 0;
        TearDownSessionNotification();
        RdpSessionBridge.IsConnected = false;
        RdpSessionBridge.ConnectedProfile = null;
        RdpSessionBridge.ActiveSession = null;
        RdpSessionBridge.SessionStateChanged?.Invoke();
        MainActivity.Instance?.OnSessionEnded();
        RunOnUiThread(() =>
        {
            if (IsFinishing || IsDestroyed) return;
            if (wasExplicit)
            {
                Finish();
                return;
            }
            if (_loadingOverlay != null) _loadingOverlay.Visibility = ViewStates.Gone;
            ShowSessionDialog("Connection Closed", DescribeSessionEnd(errorInfo),
                $"Error info 0x{errorInfo:X}, last error 0x{lastError:X}",
                "Reconnect", RetryOrFinish, "Back to Vault", Finish);
        });
    }

    private void TearDownSessionNotification()
    {
        try
        {
            var endServiceIntent = new Intent(this, typeof(RdpSessionService));
            endServiceIntent.SetAction(RdpSessionService.ActionEndSession);
            StartService(endServiceIntent);
        }
        catch { }
    }

    private unsafe void OnFramebufferUpdated(FrameUpdate f)
    {
        if (!_isSurfaceAvailable || f.Buffer == IntPtr.Zero || f.FullWidth <= 0 || f.FullHeight <= 0 ||
            f.Stride < f.FullWidth * 4 || f.Width <= 0 || f.Height <= 0) return;

        try
        {
            int width = f.FullWidth;
            int height = f.FullHeight;
            int rowBytes = width * 4;
            Rect? screenDirty;

            lock (_renderLock)
            {
                bool full = false;
                if (_frameBitmap == null || _frameBitmap.Width != width || _frameBitmap.Height != height || _frameBitmap.IsRecycled)
                {
                    _frameBitmap?.Recycle();
                    _frameBitmap = Bitmap.CreateBitmap(width, height, Bitmap.Config.Argb8888!);
                    full = true;
                }
                if (_pixelBuffer == null || _pixelBufferBytes != rowBytes * height)
                {
                    _pixelBuffer?.Dispose();
                    _pixelBufferBytes = rowBytes * height;
                    _pixelBuffer = Java.Nio.ByteBuffer.AllocateDirect(_pixelBufferBytes);
                    _pixelBufferAddress = global::Android.Runtime.JNIEnv.GetDirectBufferAddress(_pixelBuffer!.Handle);
                    full = true;
                }
                if (_frameBitmap == null || _pixelBuffer == null || _pixelBufferAddress == IntPtr.Zero) return;

                int y0 = full ? 0 : Math.Clamp(f.Y, 0, height);
                int y1 = full ? height : Math.Clamp(f.Y + f.Height, 0, height);
                byte* src = (byte*)f.Buffer;
                byte* dst = (byte*)_pixelBufferAddress;
                if (f.Stride == rowBytes)
                {
                    long n = (long)(y1 - y0) * rowBytes;
                    Buffer.MemoryCopy(src + (long)y0 * rowBytes, dst + (long)y0 * rowBytes, n, n);
                }
                else
                {
                    for (int row = y0; row < y1; row++)
                        Buffer.MemoryCopy(src + (long)row * f.Stride, dst + (long)row * rowBytes, rowBytes, rowBytes);
                }
                _pixelBuffer.Rewind();
                _frameBitmap.CopyPixelsFromBuffer(_pixelBuffer);

                screenDirty = full ? null : RemoteRectToScreen(f.X, f.Y, f.Width, f.Height);
            }

            RenderBitmapToView(_frameBitmap, screenDirty);
        }
        catch (Exception ex)
        {
            AppLog.Warn("OnFramebufferUpdated error: " + ex.Message);
        }
    }

    private Rect RemoteRectToScreen(int x, int y, int w, int h)
    {
        RemoteToScreen(x, y, out float sx0, out float sy0);
        RemoteToScreen(x + w, y + h, out float sx1, out float sy1);
        return new Rect((int)Math.Floor(sx0) - 2, (int)Math.Floor(sy0) - 2,
                        (int)Math.Ceiling(sx1) + 2, (int)Math.Ceiling(sy1) + 2);
    }

    private void OnPointerTypeChanged(uint pointerType)
    {
        bool isText = (pointerType == 0x7F01);
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        bool justClicked = (now - _lastClickOrTapTime) < 700;

        if (_isTextCaretActive != isText)
        {
            _isTextCaretActive = isText;
            RunOnUiThread(() =>
            {
                if (_cursorView != null)
                {
                    _cursorView.SetImageBitmap(_isTextCaretActive ? _ibeamCursorBitmap : _arrowCursorBitmap);
                    UpdateCursorPosition();
                }
            });
        }

        if (isText)
        {
            if (AutoKeyboardEnabled && justClicked && (now - _lastManualKeyboardCloseTime > 1000))
            {
                _keyboardAutoTriggered = true;
                RunOnUiThread(ShowSoftKeyboard);
            }
        }
        else
        {
            if (_keyboardAutoTriggered && justClicked)
            {
                _keyboardAutoTriggered = false;
                RunOnUiThread(HideSoftKeyboard);
            }
        }
    }

    private void RenderBitmapToView(Bitmap? bmp, Rect? dirty = null)
    {
        if (bmp == null || bmp.IsRecycled || !_isSurfaceAvailable || _textureView == null) return;

        lock (_renderLock)
        {
            Canvas? canvas = null;
            try
            {
                if (dirty != null)
                {
                    if (!dirty.Intersect(0, 0, Math.Max(1, _textureView.Width), Math.Max(1, _textureView.Height))) return;
                    canvas = _textureView.LockCanvas(dirty);
                }
                else
                {
                    canvas = _textureView.LockCanvas();
                }
                if (canvas == null) return;

                int canvasW = canvas.Width;
                int canvasH = canvas.Height;
                if (canvasW <= 0 || canvasH <= 0) return;

                _screenWidth = canvasW;
                _screenHeight = canvasH;

                canvas.DrawColor(Color.Black);

                int rw = bmp.Width;
                int rh = bmp.Height;
                if (rw <= 0 || rh <= 0) return;

                int visibleH = VisibleHeight();
                float baseScale = BaseScale(rw, rh);

                float currentW = rw * baseScale * _scale;
                float currentH = rh * baseScale * _scale;

                CalculateViewportBounds(out float maxPanX, out float maxPanY);

                _panX = Math.Clamp(_panX, -maxPanX, maxPanX);
                _panY = Math.Clamp(_panY, -maxPanY, maxPanY);

                float tx = (canvasW - currentW) / 2f + _panX;
                float ty = (visibleH - currentH) / 2f + _panY;

                using var matrix = new Matrix();
                matrix.PostScale(baseScale * _scale, baseScale * _scale);
                matrix.PostTranslate(tx, ty);

                using var paint = new Paint { FilterBitmap = true, AntiAlias = true };
                canvas.DrawBitmap(bmp, matrix, paint);
            }
            catch (Exception ex)
            {
                AppLog.Warn("RenderBitmapToView: " + ex.Message);
            }
            finally
            {
                if (canvas != null)
                {
                    try { _textureView.UnlockCanvasAndPost(canvas); } catch { }
                }
            }
        }
    }

    private void CalculateViewportBounds(out float maxPanX, out float maxPanY)
    {
        int rw = _session?.RemoteWidth > 0 ? _session.RemoteWidth : 1920;
        int rh = _session?.RemoteHeight > 0 ? _session.RemoteHeight : 1080;

        int visibleH = VisibleHeight();
        float baseScale = BaseScale(rw, rh);

        float currentW = rw * baseScale * _scale;
        float currentH = rh * baseScale * _scale;

        maxPanX = currentW > _screenWidth ? (currentW - _screenWidth) / 2f : 0f;
        maxPanY = currentH > visibleH ? (currentH - visibleH) / 2f : (visibleH - currentH) / 2f;
    }

    private void RedrawCurrentFrame()
    {
        if (_frameBitmap != null && !_frameBitmap.IsRecycled)
        {
            RenderBitmapToView(_frameBitmap);
        }
    }

    public void OnSurfaceTextureAvailable(SurfaceTexture surface, int width, int height)
    {
        _isSurfaceAvailable = true;
        if (width > 0 && height > 0)
        {
            _screenWidth = width;
            _screenHeight = height;
        }
        _session?.RequestRedraw();
        RedrawCurrentFrame();
        UpdateCursorPosition();
        ScheduleCollapseTimer();
    }

    public void OnSurfaceTextureSizeChanged(SurfaceTexture surface, int width, int height)
    {
        CaptureViewCenter(out float crx, out float cry);
        if (width > 0 && height > 0)
        {
            _screenWidth = width;
            _screenHeight = height;
        }
        RestoreViewCenter(crx, cry);
        RedrawCurrentFrame();
        UpdateCursorPosition();
    }

    public bool OnSurfaceTextureDestroyed(SurfaceTexture surface)
    {
        _isSurfaceAvailable = false;
        return true;
    }

    public void OnSurfaceTextureUpdated(SurfaceTexture surface) { }

    public override void OnConfigurationChanged(Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);
        ApplyImmersiveFullscreen();

        CaptureViewCenter(out float crx, out float cry);
        UpdateScreenMetrics();
        RestoreViewCenter(crx, cry);
        _compactToolbar = IsNarrowScreen();
        ApplyToolbarLabels();
        if (_topContainer != null && _topBar != null && _topBar.Visibility == ViewStates.Visible)
        {
            var container = _topContainer;
            var bar = _topBar;
            container.Post(() => container.TranslationX = ClampToolbarOffset(_toolbarPreferredTx, bar.Width));
        }
        RedrawCurrentFrame();
        UpdateCursorPosition();
    }

    public bool OnTouch(View? v, MotionEvent? e)
    {
        if (e == null || _session == null || !_session.IsConnected) return false;

        ResetCollapseTimer();

        if (e.GetToolType(0) == MotionEventToolType.Mouse || e.IsFromSource(InputSourceType.Mouse))
        {
            return HandleNativeMouseTouch(e);
        }

        _scaleDetector?.OnTouchEvent(e);

        int action = (int)e.ActionMasked;
        int pointerCount = e.PointerCount;
        float x = e.GetX();
        float y = e.GetY();
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        switch (action)
        {
            case (int)MotionEventActions.Down:
                _touchStartTime = now;
                _touchStartX = x;
                _touchStartY = y;
                _lastTouchX = x;
                _lastTouchY = y;
                _hasMoved = false;
                _isTwoFingerGesture = false;
                _isLongPressTriggered = false;
                _isHoldEngaged = false;
                _gestureDidScale = false;

                if (_longPressRunnable != null) _longPressHandler.RemoveCallbacks(_longPressRunnable);
                _longPressRunnable = () =>
                {
                    if (_hasMoved || _isTwoFingerGesture || _isScaling || _session == null || !_session.IsConnected) return;
                    _isLongPressTriggered = true;
                    _directPressPending = false;
                    TriggerHaptic();

                    if (_directTouchMode)
                    {
                        ScreenToRemote(_touchStartX, _touchStartY, out float rxf, out float ryf);
                        ushort rx = (ushort)rxf;
                        ushort ry = (ushort)ryf;
                        _cursorX = rx;
                        _cursorY = ry;
                        _session.SendMouseMove(rx, ry);
                        _session.SendMouseButton(NativeFreeRdp.PTR_FLAGS_BUTTON2, true, rx, ry);
                        Task.Delay(45).ContinueWith(_ =>
                        {
                            _session?.SendMouseButton(NativeFreeRdp.PTR_FLAGS_BUTTON2, false, rx, ry);
                        });
                        CheckAndAutoReleaseLatchedModifiers();
                    }
                    else
                    {
                        _isHoldEngaged = true;
                    }
                };
                _longPressHandler.PostDelayed(_longPressRunnable, 450);

                long tapInterval = now - _lastTapTime;
                if (tapInterval < 300)
                {
                    _isPotentialDoubleClick = true;
                }
                else
                {
                    _isPotentialDoubleClick = false;
                }

                if (_directTouchMode)
                {
                    float tapSlop = 24f * (Resources?.DisplayMetrics?.Density ?? 2.0f);
                    _snapToLastTap = now - _lastDirectTapTime < 400 &&
                                     Math.Abs(x - _lastDirectTapScreenX) < tapSlop &&
                                     Math.Abs(y - _lastDirectTapScreenY) < tapSlop;
                    if (_snapToLastTap)
                    {
                        _cursorX = _lastDirectTapRemoteX;
                        _cursorY = _lastDirectTapRemoteY;
                    }
                    else
                    {
                        ScreenToRemote(x, y, out _cursorX, out _cursorY);
                    }
                    _session.SendMouseMove((ushort)_cursorX, (ushort)_cursorY);
                    _directPressPending = true;
                    _directPressButton = 0;
                }
                break;

            case (int)MotionEventActions.PointerDown:
                if (_longPressRunnable != null) _longPressHandler.RemoveCallbacks(_longPressRunnable);
                if (pointerCount >= 2)
                {
                    _isTwoFingerGesture = true;
                    _isPotentialDoubleClick = false;
                    _directPressPending = false;
                    ReleaseDirectPress();
                    _scrollAccumY = 0f;
                    _prevFocusX = _scaleDetector?.FocusX ?? x;
                    _prevFocusY = _scaleDetector?.FocusY ?? y;
                    _twoFingerStartFocusX = _prevFocusX;
                    _twoFingerStartFocusY = _prevFocusY;
                }
                break;

            case (int)MotionEventActions.Move:
                float dx = x - _lastTouchX;
                float dy = y - _lastTouchY;
                _lastTouchX = x;
                _lastTouchY = y;

                float distFromStart = (float)Math.Sqrt(Math.Pow(x - _touchStartX, 2) + Math.Pow(y - _touchStartY, 2));
                if (distFromStart > 14)
                {
                    _hasMoved = true;
                    if (_directTouchMode && _directPressPending && pointerCount == 1 && !_isTwoFingerGesture)
                    {
                        _directPressPending = false;
                        BeginDirectPress(_touchStartX, _touchStartY);
                    }
                    if (_longPressRunnable != null) _longPressHandler.RemoveCallbacks(_longPressRunnable);

                    if (!_directTouchMode)
                    {
                        if (_isHoldEngaged && !_isDragging)
                        {
                            _isDragging = true;
                            TriggerHaptic();
                            ushort cx = (ushort)Math.Clamp(_cursorX, 0, _session.RemoteWidth);
                            ushort cy = (ushort)Math.Clamp(_cursorY, 0, _session.RemoteHeight);
                            _session.SendMouseMove(cx, cy);
                            _session.SendMouseButton(NativeFreeRdp.PTR_FLAGS_BUTTON1, true, cx, cy);
                        }
                        else if (_isPotentialDoubleClick && !_isDragging)
                        {
                            _isDragging = true;
                            _isPotentialDoubleClick = false;
                            TriggerHaptic();
                            ushort cx = (ushort)Math.Clamp(_cursorX, 0, _session.RemoteWidth);
                            ushort cy = (ushort)Math.Clamp(_cursorY, 0, _session.RemoteHeight);
                            _session.SendMouseMove(cx, cy);
                            _session.SendMouseButton(NativeFreeRdp.PTR_FLAGS_BUTTON1, true, cx, cy);
                        }
                    }
                }

                if (pointerCount == 1 && !_isTwoFingerGesture)
                {
                    if (_directTouchMode)
                    {
                        ScreenToRemote(x, y, out _cursorX, out _cursorY);
                        ushort cx = (ushort)_cursorX;
                        ushort cy = (ushort)_cursorY;
                        _session.SendMouseMove(cx, cy);
                        CheckAndHandleEdgeAutoScroll();
                    }
                    else
                    {
                        float density = Resources?.DisplayMetrics?.Density ?? 2.0f;
                        float speed = (float)Math.Sqrt(dx * dx + dy * dy) / density;
                        float accel = speed > 12f ? 1.8f : speed > 4f ? 1.3f : 1.0f;
                        float eff = Math.Max(0.05f, EffectiveScale());
                        _cursorX += dx * accel / eff;
                        _cursorY += dy * accel / eff;
                        _cursorX = Math.Clamp(_cursorX, 0, _session.RemoteWidth);
                        _cursorY = Math.Clamp(_cursorY, 0, _session.RemoteHeight);

                        ushort mx = (ushort)_cursorX;
                        ushort my = (ushort)_cursorY;
                        _session.SendMouseMove(mx, my);
                        UpdateCursorPosition();

                        CheckAndHandleEdgeAutoScroll();
                    }
                }
                else if (pointerCount >= 2)
                {
                    if (!_isScaling)
                    {
                        float focusX = _scaleDetector?.FocusX ?? x;
                        float focusY = _scaleDetector?.FocusY ?? y;
                        float tapSlop = 10f * (Resources?.DisplayMetrics?.Density ?? 2.0f);
                        float fdist = (float)Math.Sqrt(Math.Pow(focusX - _twoFingerStartFocusX, 2) + Math.Pow(focusY - _twoFingerStartFocusY, 2));
                        if (fdist > tapSlop) _hasMoved = true;
                        float fdx = focusX - _prevFocusX;
                        float fdy = focusY - _prevFocusY;
                        _prevFocusX = focusX;
                        _prevFocusY = focusY;

                        CalculateViewportBounds(out float maxPanX, out float maxPanY);

                        float leftoverY = fdy;
                        if (_scale > 1.05f || maxPanX > 0 || maxPanY > 0)
                        {
                            float oldPanY = _panY;
                            _panX = Math.Clamp(_panX + fdx, -maxPanX, maxPanX);
                            _panY = Math.Clamp(_panY + fdy, -maxPanY, maxPanY);
                            leftoverY = fdy - (_panY - oldPanY);
                            RedrawCurrentFrame();
                            UpdateCursorPosition();
                        }
                        AccumulateTwoFingerScroll(leftoverY);
                    }
                }
                break;

            case (int)MotionEventActions.PointerUp:
                if (_isTwoFingerGesture && !_hasMoved && !_isScaling && !_gestureDidScale && pointerCount == 2)
                {
                    long duration = now - _touchStartTime;
                    if (duration < 350)
                    {
                        TriggerHaptic();
                        ushort rx, ry;
                        if (_directTouchMode)
                        {
                            ScreenToRemote(x, y, out float rxf, out float ryf);
                            rx = (ushort)rxf;
                            ry = (ushort)ryf;
                        }
                        else
                        {
                            rx = (ushort)Math.Clamp(_cursorX, 0, _session.RemoteWidth);
                            ry = (ushort)Math.Clamp(_cursorY, 0, _session.RemoteHeight);
                        }

                        _session.SendMouseMove(rx, ry);
                        _session.SendMouseButton(NativeFreeRdp.PTR_FLAGS_BUTTON2, true, rx, ry);
                        Task.Delay(35).ContinueWith(_ =>
                        {
                            _session?.SendMouseButton(NativeFreeRdp.PTR_FLAGS_BUTTON2, false, rx, ry);
                        });
                        CheckAndAutoReleaseLatchedModifiers();
                    }
                }
                break;

            case (int)MotionEventActions.Up:
                StopEdgeScroll();
                if (_longPressRunnable != null) _longPressHandler.RemoveCallbacks(_longPressRunnable);

                if (_directTouchMode)
                {
                    if (_isLongPressTriggered)
                    {
                        _isLongPressTriggered = false;
                        _isDragging = false;
                        _isTwoFingerGesture = false;
                        _hasMoved = false;
                        _isPotentialDoubleClick = false;
                        break;
                    }

                    if (_directPressPending && !_isTwoFingerGesture)
                    {
                        _directPressPending = false;
                        if (_snapToLastTap) BeginDirectPressAtRemote(_lastDirectTapRemoteX, _lastDirectTapRemoteY);
                        else BeginDirectPress(_touchStartX, _touchStartY);
                        _lastDirectTapTime = now;
                        _lastDirectTapScreenX = _touchStartX;
                        _lastDirectTapScreenY = _touchStartY;
                        _lastDirectTapRemoteX = _cursorX;
                        _lastDirectTapRemoteY = _cursorY;
                        ushort tapX = (ushort)_cursorX;
                        ushort tapY = (ushort)_cursorY;
                        ushort tapButton = _directPressButton;
                        _directPressButton = 0;
                        _isDragging = false;
                        Task.Delay(35).ContinueWith(_ => _session?.SendMouseButton(tapButton, false, tapX, tapY));
                        TriggerHaptic();
                        _lastClickOrTapTime = now;
                        if (tapButton == NativeFreeRdp.PTR_FLAGS_BUTTON1) MaybeAutoShowKeyboard(now);
                    }
                    else
                    {
                        if (_directPressButton != 0) ScreenToRemote(x, y, out _cursorX, out _cursorY);
                        ReleaseDirectPress();
                    }
                    _directPressPending = false;
                    CheckAndAutoReleaseLatchedModifiers();
                }
                else
                {
                    if (_isDragging)
                    {
                        _isDragging = false;
                        _isHoldEngaged = false;
                        ushort cx = (ushort)Math.Clamp(_cursorX, 0, _session.RemoteWidth);
                        ushort cy = (ushort)Math.Clamp(_cursorY, 0, _session.RemoteHeight);
                        _session.SendMouseButton(NativeFreeRdp.PTR_FLAGS_BUTTON1, false, cx, cy);
                        CheckAndAutoReleaseLatchedModifiers();
                    }
                    else if (_isHoldEngaged && !_hasMoved)
                    {
                        _isHoldEngaged = false;
                        ushort cx = (ushort)Math.Clamp(_cursorX, 0, _session.RemoteWidth);
                        ushort cy = (ushort)Math.Clamp(_cursorY, 0, _session.RemoteHeight);
                        _session.SendMouseMove(cx, cy);
                        _session.SendMouseButton(NativeFreeRdp.PTR_FLAGS_BUTTON2, true, cx, cy);
                        Task.Delay(35).ContinueWith(_ =>
                        {
                            _session?.SendMouseButton(NativeFreeRdp.PTR_FLAGS_BUTTON2, false, cx, cy);
                        });
                        TriggerHaptic();
                        ShowHint("Right-clicked at cursor");
                        CheckAndAutoReleaseLatchedModifiers();
                    }
                    else if (!_isTwoFingerGesture && !_hasMoved)
                    {
                        TriggerHaptic();
                        _lastClickOrTapTime = now;
                        ushort buttonFlag = _isRightClickArmed ? NativeFreeRdp.PTR_FLAGS_BUTTON2 : NativeFreeRdp.PTR_FLAGS_BUTTON1;
                        if (_isRightClickArmed)
                        {
                            _isRightClickArmed = false;
                            RunOnUiThread(() =>
                            {
                                UpdateClickFlipperUi();
                                UpdateCursorPosition();
                            });
                        }

                        if (buttonFlag == NativeFreeRdp.PTR_FLAGS_BUTTON1) MaybeAutoShowKeyboard(now);

                        ushort cx = (ushort)Math.Clamp(_cursorX, 0, _session.RemoteWidth);
                        ushort cy = (ushort)Math.Clamp(_cursorY, 0, _session.RemoteHeight);
                        _session.SendMouseMove(cx, cy);
                        _session.SendMouseButton(buttonFlag, true, cx, cy);
                        Task.Delay(35).ContinueWith(_ =>
                        {
                            _session?.SendMouseButton(buttonFlag, false, cx, cy);
                        });
                        _lastTapTime = now;
                        CheckAndAutoReleaseLatchedModifiers();
                    }
                    _isHoldEngaged = false;
                }
                _isTwoFingerGesture = false;
                _hasMoved = false;
                _isPotentialDoubleClick = false;
                break;

            case (int)MotionEventActions.Cancel:
                StopEdgeScroll();
                _directPressPending = false;
                _isHoldEngaged = false;
                ReleaseDirectPress();
                if (_isDragging)
                {
                    _isDragging = false;
                    ushort cx = (ushort)Math.Clamp(_cursorX, 0, _session.RemoteWidth);
                    ushort cy = (ushort)Math.Clamp(_cursorY, 0, _session.RemoteHeight);
                    _session.SendMouseButton(NativeFreeRdp.PTR_FLAGS_BUTTON1, false, cx, cy);
                }
                _isTwoFingerGesture = false;
                _hasMoved = false;
                _isPotentialDoubleClick = false;
                break;
        }

        return true;
    }

    private bool HandleNativeMouseTouch(MotionEvent e)
    {
        ScreenToRemote(e.GetX(), e.GetY(), out _cursorX, out _cursorY);
        ushort cx = (ushort)_cursorX;
        ushort cy = (ushort)_cursorY;
        _session?.SendMouseMove(cx, cy);
        UpdateCursorPosition();

        if (e.Action == MotionEventActions.Down)
        {
            if (e.ButtonState.HasFlag(MotionEventButtonState.Primary))
            {
                _session?.SendMouseButton(NativeFreeRdp.PTR_FLAGS_BUTTON1, true, cx, cy);
            }
            if (e.ButtonState.HasFlag(MotionEventButtonState.Secondary))
            {
                _session?.SendMouseButton(NativeFreeRdp.PTR_FLAGS_BUTTON2, true, cx, cy);
            }
        }
        else if (e.Action == MotionEventActions.Up)
        {
            _session?.SendMouseButton(NativeFreeRdp.PTR_FLAGS_BUTTON1, false, cx, cy);
            _session?.SendMouseButton(NativeFreeRdp.PTR_FLAGS_BUTTON2, false, cx, cy);
            CheckAndAutoReleaseLatchedModifiers();

            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            _lastClickOrTapTime = now;
            MaybeAutoShowKeyboard(now);
        }
        return true;
    }

    public override bool OnGenericMotionEvent(MotionEvent? e)
    {
        if (IsSessionLocked) return true;
        if (e != null && _session != null && _session.IsConnected)
        {
            MainActivity.ReportUserActivity();
            ResetCollapseTimer();
            if (e.IsFromSource(InputSourceType.Mouse) || e.GetToolType(0) == MotionEventToolType.Mouse)
            {
                if (e.Action == MotionEventActions.Scroll)
                {
                    float vScroll = e.GetAxisValue(Axis.Vscroll);
                    if (Math.Abs(vScroll) > 0.01f)
                    {
                        bool up = vScroll > 0;
                        ScreenToRemote(e.GetX(), e.GetY(), out float rx, out float ry);
                        _session.SendMouseWheel(up, (ushort)(Math.Abs(vScroll) * 120), (ushort)rx, (ushort)ry);
                        return true;
                    }
                }
                else if (e.Action == MotionEventActions.HoverMove)
                {
                    ScreenToRemote(e.GetX(), e.GetY(), out _cursorX, out _cursorY);
                    _session.SendMouseMove((ushort)_cursorX, (ushort)_cursorY);
                    UpdateCursorPosition();
                    return true;
                }
            }
        }
        return base.OnGenericMotionEvent(e);
    }

    private void CheckAndHandleEdgeAutoScroll()
    {
        if (_session == null || !_session.IsConnected)
        {
            StopEdgeScroll();
            return;
        }

        CalculateViewportBounds(out float maxPanX, out float maxPanY);
        if (maxPanX <= 0 && maxPanY <= 0)
        {
            StopEdgeScroll();
            return;
        }

        RemoteToScreen(_cursorX, _cursorY, out float sx, out float sy);
        float density = Resources?.DisplayMetrics?.Density ?? 2.0f;
        float edgeMargin = 36f * density;

        int visibleW = _screenWidth;
        int visibleH = VisibleHeight();

        float speedX = 0f;
        float speedY = 0f;

        const float zoomMultiplier = 1.0f;
        float minSpeed = 1.5f * density;
        float maxSpeed = 12.0f * density;

        if (sx < edgeMargin && maxPanX > 0)
        {
            float dist = edgeMargin - sx;
            float penetration = Math.Clamp(dist / edgeMargin, 0f, 1.5f);
            float curve = (float)Math.Pow(penetration, 1.6);
            speedX = (minSpeed + curve * (maxSpeed - minSpeed)) * zoomMultiplier;
        }
        else if (sx > visibleW - edgeMargin && maxPanX > 0)
        {
            float dist = sx - (visibleW - edgeMargin);
            float penetration = Math.Clamp(dist / edgeMargin, 0f, 1.5f);
            float curve = (float)Math.Pow(penetration, 1.6);
            speedX = -(minSpeed + curve * (maxSpeed - minSpeed)) * zoomMultiplier;
        }

        if (sy < edgeMargin && maxPanY > 0)
        {
            float dist = edgeMargin - sy;
            float penetration = Math.Clamp(dist / edgeMargin, 0f, 1.5f);
            float curve = (float)Math.Pow(penetration, 1.6);
            speedY = (minSpeed + curve * (maxSpeed - minSpeed)) * zoomMultiplier;
        }
        else if (sy > visibleH - edgeMargin && maxPanY > 0)
        {
            float dist = sy - (visibleH - edgeMargin);
            float penetration = Math.Clamp(dist / edgeMargin, 0f, 1.5f);
            float curve = (float)Math.Pow(penetration, 1.6);
            speedY = -(minSpeed + curve * (maxSpeed - minSpeed)) * zoomMultiplier;
        }

        if (speedX != 0f || speedY != 0f)
        {
            StartEdgeScroll(speedX, speedY);
        }
        else
        {
            StopEdgeScroll();
        }
    }

    private void StartEdgeScroll(float speedX, float speedY)
    {
        _edgeScrollSpeedX = speedX;
        _edgeScrollSpeedY = speedY;
        if (!_isEdgeScrolling)
        {
            _isEdgeScrolling = true;
            _edgeScrollHandler.Post(EdgeScrollStep);
        }
    }

    private void StopEdgeScroll()
    {
        _isEdgeScrolling = false;
        _edgeScrollSpeedX = 0f;
        _edgeScrollSpeedY = 0f;
    }

    private void EdgeScrollStep()
    {
        if (!_isEdgeScrolling || _session == null || !_session.IsConnected)
        {
            _isEdgeScrolling = false;
            return;
        }

        CalculateViewportBounds(out float maxPanX, out float maxPanY);
        if (maxPanX <= 0 && maxPanY <= 0)
        {
            _isEdgeScrolling = false;
            return;
        }

        float oldPanX = _panX;
        float oldPanY = _panY;

        if (_edgeScrollSpeedX != 0f && maxPanX > 0)
        {
            _panX = Math.Clamp(_panX + _edgeScrollSpeedX, -maxPanX, maxPanX);
        }
        if (_edgeScrollSpeedY != 0f && maxPanY > 0)
        {
            _panY = Math.Clamp(_panY + _edgeScrollSpeedY, -maxPanY, maxPanY);
        }

        float actualDeltaPanX = _panX - oldPanX;
        float actualDeltaPanY = _panY - oldPanY;

        if (Math.Abs(actualDeltaPanX) > 0.05f || Math.Abs(actualDeltaPanY) > 0.05f)
        {
            int rw = _session.RemoteWidth > 0 ? _session.RemoteWidth : 1920;
            int rh = _session.RemoteHeight > 0 ? _session.RemoteHeight : 1080;
            float effectiveScale = BaseScale(rw, rh) * _scale;

            if (effectiveScale > 0.001f)
            {
                if (!_directTouchMode)
                {
                    _cursorX = Math.Clamp(_cursorX - actualDeltaPanX / effectiveScale, 0, _session.RemoteWidth);
                    _cursorY = Math.Clamp(_cursorY - actualDeltaPanY / effectiveScale, 0, _session.RemoteHeight);
                }
                else
                {
                    ScreenToRemote(_lastTouchX, _lastTouchY, out _cursorX, out _cursorY);
                }
                _session.SendMouseMove((ushort)_cursorX, (ushort)_cursorY);
            }

            RedrawCurrentFrame();
            UpdateCursorPosition();

            CheckAndHandleEdgeAutoScroll();

            if (_isEdgeScrolling)
            {
                _edgeScrollHandler.PostDelayed(EdgeScrollStep, 16);
            }
        }
        else
        {
            StopEdgeScroll();
        }
    }

    private float EffectiveScale()
    {
        int rw = _session?.RemoteWidth > 0 ? _session.RemoteWidth : 1920;
        int rh = _session?.RemoteHeight > 0 ? _session.RemoteHeight : 1080;
        return BaseScale(rw, rh) * _scale;
    }

    private float BaseScale(int rw, int rh)
        => Math.Min((float)_screenWidth / Math.Max(1, rw), (float)_screenHeight / Math.Max(1, rh));

    private int VisibleHeight() => Math.Max(100, _screenHeight - _imeHeight - _keysBarObstruction);

    private void KeepCursorVisible()
    {
        if (_session == null) return;
        float density = Resources?.DisplayMetrics?.Density ?? 2.0f;
        float margin = 24f * density;
        int visibleH = VisibleHeight();
        CalculateViewportBounds(out float maxPanX, out float maxPanY);
        RemoteToScreen(_cursorX, _cursorY, out _, out float sy);
        if (sy > visibleH - margin) _panY -= sy - (visibleH - margin);
        else if (sy < margin) _panY += margin - sy;
        _panX = Math.Clamp(_panX, -maxPanX, maxPanX);
        _panY = Math.Clamp(_panY, -maxPanY, maxPanY);
        RedrawCurrentFrame();
        UpdateCursorPosition();
    }

    private void SetKeysBarVisible(bool visible)
    {
        if (_keyboardAssistantBar == null) return;
        bool wasVisible = _keyboardAssistantBar.Visibility == ViewStates.Visible;
        _keyboardAssistantBar.Visibility = visible ? ViewStates.Visible : ViewStates.Gone;
        float density = Resources?.DisplayMetrics?.Density ?? 2.0f;
        _keysBarObstruction = visible ? (int)(48 * density) : 0;
        if (wasVisible != visible) KeepCursorVisible();
    }

    private void CaptureViewCenter(out float rx, out float ry)
        => ScreenToRemote(_screenWidth / 2f, VisibleHeight() / 2f, out rx, out ry);

    private void RestoreViewCenter(float rx, float ry)
    {
        int rw = _session?.RemoteWidth > 0 ? _session.RemoteWidth : 1920;
        int rh = _session?.RemoteHeight > 0 ? _session.RemoteHeight : 1080;
        float s = BaseScale(rw, rh) * _scale;
        _panX = (rw / 2f - rx) * s;
        _panY = (rh / 2f - ry) * s;
        CalculateViewportBounds(out float maxPanX, out float maxPanY);
        _panX = Math.Clamp(_panX, -maxPanX, maxPanX);
        _panY = Math.Clamp(_panY, -maxPanY, maxPanY);
    }

    private void BeginDirectPress(float screenX, float screenY)
    {
        ScreenToRemote(screenX, screenY, out float rx, out float ry);
        BeginDirectPressAtRemote(rx, ry);
    }

    private void BeginDirectPressAtRemote(float remoteX, float remoteY)
    {
        if (_session == null) return;
        _cursorX = remoteX;
        _cursorY = remoteY;
        ushort cx = (ushort)_cursorX;
        ushort cy = (ushort)_cursorY;
        ushort button = _isRightClickArmed ? NativeFreeRdp.PTR_FLAGS_BUTTON2 : NativeFreeRdp.PTR_FLAGS_BUTTON1;
        if (_isRightClickArmed)
        {
            _isRightClickArmed = false;
            RunOnUiThread(() => { UpdateClickFlipperUi(); UpdateCursorPosition(); ScheduleCollapseTimer(); });
        }
        _session.SendMouseMove(cx, cy);
        _session.SendMouseButton(button, true, cx, cy);
        _directPressButton = button;
        _isDragging = true;
    }

    private void ReleaseDirectPress()
    {
        if (_directPressButton == 0 || _session == null) return;
        ushort cx = (ushort)Math.Clamp(_cursorX, 0, _session.RemoteWidth);
        ushort cy = (ushort)Math.Clamp(_cursorY, 0, _session.RemoteHeight);
        _session.SendMouseMove(cx, cy);
        _session.SendMouseButton(_directPressButton, false, cx, cy);
        _directPressButton = 0;
        _isDragging = false;
    }

    private void AccumulateTwoFingerScroll(float dy)
    {
        if (_session == null || dy == 0f) return;
        float density = Resources?.DisplayMetrics?.Density ?? 2.0f;
        float step = 28f * density;
        _scrollAccumY += dy;
        int notches = 0;
        ushort cx = (ushort)Math.Clamp(_cursorX, 0, _session.RemoteWidth);
        ushort cy = (ushort)Math.Clamp(_cursorY, 0, _session.RemoteHeight);
        while (Math.Abs(_scrollAccumY) >= step && notches < 3)
        {
            bool up = _scrollAccumY > 0;
            _session.SendMouseWheel(up, 120, cx, cy);
            _scrollAccumY += up ? -step : step;
            notches++;
        }
        if (notches == 3) _scrollAccumY = 0f;
    }

    private void MaybeAutoShowKeyboard(long now)
    {
        if (!AutoKeyboardEnabled || !_isTextCaretActive) return;
        if (now - _lastManualKeyboardCloseTime <= 1000) return;
        _keyboardAutoTriggered = true;
        RunOnUiThread(ShowSoftKeyboard);
    }

    private void ScreenToRemote(float sx, float sy, out float rx, out float ry)
    {
        int rw = _session?.RemoteWidth > 0 ? _session.RemoteWidth : 1920;
        int rh = _session?.RemoteHeight > 0 ? _session.RemoteHeight : 1080;
        int visibleH = VisibleHeight();
        float baseScale = BaseScale(rw, rh);

        float currentW = rw * baseScale * _scale;
        float currentH = rh * baseScale * _scale;

        float tx = (_screenWidth - currentW) / 2f + _panX;
        float ty = (visibleH - currentH) / 2f + _panY;

        rx =(sx - tx) / (baseScale * _scale);
        ry = (sy - ty) / (baseScale * _scale);

        rx = Math.Clamp(rx, 0, rw);
        ry = Math.Clamp(ry, 0, rh);
    }

    private void RemoteToScreen(float rx, float ry, out float sx, out float sy)
    {
        int rw = _session?.RemoteWidth > 0 ? _session.RemoteWidth : 1920;
        int rh = _session?.RemoteHeight > 0 ? _session.RemoteHeight : 1080;
        int visibleH = VisibleHeight();
        float baseScale = BaseScale(rw, rh);

        float currentW = rw * baseScale * _scale;
        float currentH = rh * baseScale * _scale;

        float tx = (_screenWidth - currentW) / 2f + _panX;
        float ty = (visibleH - currentH) / 2f + _panY;

        sx =rx * (baseScale * _scale) + tx;
        sy = ry * (baseScale * _scale) + ty;
    }

    private void UpdateCursorPosition()
    {
        if (_cursorView == null) return;
        RemoteToScreen(_cursorX, _cursorY, out float sx, out float sy);
        float hotX = _isTextCaretActive ? _ibeamHotspotX : 0f;
        float hotY = _isTextCaretActive ? _ibeamHotspotY : 0f;
        _cursorView.TranslationX = sx - hotX;
        _cursorView.TranslationY = sy - hotY;
        _cursorView.Visibility = _directTouchMode ? ViewStates.Gone : ViewStates.Visible;

        if (_rightArmedBadge != null)
        {
            bool show = _isRightClickArmed && !_directTouchMode;
            _rightArmedBadge.Visibility = show ? ViewStates.Visible : ViewStates.Gone;
            if (show)
            {
                float offset = _cursorView.LayoutParameters?.Width ?? 40;
                _rightArmedBadge.TranslationX = sx + offset * 0.7f;
                _rightArmedBadge.TranslationY = sy + offset * 0.7f;
            }
        }
    }

    private TextView CreateRightArmedBadge()
    {
        float density = Resources?.DisplayMetrics?.Density ?? 2.0f;
        var badge = new TextView(this)
        {
            Text = "R",
            TextSize = 12,
            Typeface = Typeface.DefaultBold,
            Gravity = GravityFlags.Center,
            Visibility = ViewStates.Gone,
            Clickable = false,
            Focusable = false,
            ContentDescription = "Right click armed",
            LayoutParameters = new FrameLayout.LayoutParams((int)(22 * density), (int)(22 * density))
        };
        var bg = new GradientDrawable();
        bg.SetShape(ShapeType.Oval);
        bg.SetColor(Color.Argb(245, 255, 179, 0));
        bg.SetStroke((int)(1 * density), Color.Black);
        badge.Background = bg;
        badge.SetTextColor(Color.Black);
        return badge;
    }

    private static Drawable Pressable(Drawable shape)
        => new RippleDrawable(ColorStateList.ValueOf(Color.Argb(110, 255, 255, 255)), shape, null);

    private void TriggerHaptic()
    {
        try
        {
            if (Build.VERSION.SdkInt >= BuildVersionCodes.Q)
            {
                var vibrator = (Vibrator?)GetSystemService(VibratorService);
                vibrator?.Vibrate(VibrationEffect.CreatePredefined(VibrationEffect.EffectClick));
            }
            else
            {
                var vibrator = (Vibrator?)GetSystemService(VibratorService);
                vibrator?.Vibrate(15);
            }
        }
        catch { }
    }

    private ImageView CreateCursorView()
    {
        float density = Resources?.DisplayMetrics?.Density ?? 2.0f;
        int sizePx = Math.Max(28, (int)(22 * density));
        var cursor = new ImageView(this)
        {
            Clickable = false,
            Focusable = false,
            LayoutParameters = new FrameLayout.LayoutParams(sizePx, sizePx)
        };

        _arrowCursorBitmap = Bitmap.CreateBitmap(sizePx, sizePx, Bitmap.Config.Argb8888!);
        using (var canvas = new Canvas(_arrowCursorBitmap))
        using (var path = new global::Android.Graphics.Path())
        {
            float scale = sizePx / 24f;
            path.MoveTo(0 * scale, 0 * scale);
            path.LineTo(0 * scale, 20 * scale);
            path.LineTo(6 * scale, 15 * scale);
            path.LineTo(11 * scale, 23 * scale);
            path.LineTo(14 * scale, 21 * scale);
            path.LineTo(9 * scale, 13 * scale);
            path.LineTo(16 * scale, 13 * scale);
            path.Close();

            using var fillPaint = new Paint { Color = Color.White, AntiAlias = true };
            fillPaint.SetStyle(Paint.Style.Fill);
            using var strokePaint = new Paint { Color = Color.Black, AntiAlias = true, StrokeWidth = Math.Max(2f, 2f * scale) };
            strokePaint.SetStyle(Paint.Style.Stroke);

            canvas.DrawPath(path, fillPaint);
            canvas.DrawPath(path, strokePaint);
        }

        _ibeamCursorBitmap = Bitmap.CreateBitmap(sizePx, sizePx, Bitmap.Config.Argb8888!);
        using (var canvas = new Canvas(_ibeamCursorBitmap))
        {
            float scale = sizePx / 24f;
            _ibeamHotspotX = 11 * scale;
            _ibeamHotspotY = 12 * scale;
            using var paint = new Paint { Color = Color.White, AntiAlias = true, StrokeWidth = 2.5f * scale };
            using var stroke = new Paint { Color = Color.Black, AntiAlias = true, StrokeWidth = 4.5f * scale };

            canvas.DrawLine(5 * scale, 2 * scale, 17 * scale, 2 * scale, stroke);
            canvas.DrawLine(5 * scale, 22 * scale, 17 * scale, 22 * scale, stroke);
            canvas.DrawLine(11 * scale, 2 * scale, 11 * scale, 22 * scale, stroke);

            canvas.DrawLine(5 * scale, 2 * scale, 17 * scale, 2 * scale, paint);
            canvas.DrawLine(5 * scale, 22 * scale, 17 * scale, 22 * scale, paint);
            canvas.DrawLine(11 * scale, 2 * scale, 11 * scale, 22 * scale, paint);
        }

        cursor.SetImageBitmap(_arrowCursorBitmap);
        return cursor;
    }

    private View CreateTopControls()
    {
        float density = Resources?.DisplayMetrics?.Density ?? 2.0f;
        int safeTop = (int)(28 * density);
        if (Build.VERSION.SdkInt >= BuildVersionCodes.R)
        {
            var insets = WindowManager?.CurrentWindowMetrics?.WindowInsets?.GetInsetsIgnoringVisibility(
                WindowInsetsCompat.Type.StatusBars() | WindowInsetsCompat.Type.DisplayCutout());
            if (insets != null && insets.Top > safeTop)
            {
                safeTop = insets.Top + (int)(4 * density);
            }
        }

        var container = new FrameLayout(this)
        {
            LayoutParameters = new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.WrapContent)
            {
                Gravity = GravityFlags.Top | GravityFlags.CenterHorizontal,
                TopMargin = safeTop
            },
            Elevation = 20f
        };
        _topContainer = container;
        _toolbarPreferredTx = AppPrefs.GetLong(AppPrefs.KeySessionToolbarOffset, 0) / 10000f * Math.Max(1, _screenWidth);

        int handleW = (int)(72 * density);
        int handleH = (int)(48 * density);
        var handle = new Button(this)
        {
            Text = "⌨ ☰",
            TextSize = 12,
            ContentDescription = "Show remote desktop toolbar. Drag sideways to move it.",
            LayoutParameters = new FrameLayout.LayoutParams(handleW, handleH)
            {
                Gravity = GravityFlags.Top | GravityFlags.CenterHorizontal
            },
            Visibility = ViewStates.Gone
        };
        handle.SetPadding(0, 0, 0, 0);
        handle.SetMinWidth(0);
        handle.SetMinimumWidth(0);
        handle.SetAllCaps(false);
        var handleBg = new GradientDrawable();
        handleBg.SetShape(ShapeType.Rectangle);
        handleBg.SetCornerRadius(12 * density);
        handleBg.SetColor(Color.Argb(150, 20, 20, 28));
        handleBg.SetStroke((int)(1 * density), Color.Argb(160, 0, 120, 215));
        handle.Background = Pressable(handleBg);
        handle.SetTextColor(Color.White);
        float downRawX = 0f;
        float startTx = 0f;
        bool dragged = false;
        handle.SetOnTouchListener(new CustomTouchListener((_, ev) =>
        {
            switch (ev.Action)
            {
                case MotionEventActions.Down:
                    downRawX = ev.RawX;
                    startTx = container.TranslationX;
                    dragged = false;
                    handle.Background?.SetHotspot(ev.GetX(), ev.GetY());
                    handle.Pressed = true;
                    return true;
                case MotionEventActions.Move:
                    float delta = ev.RawX - downRawX;
                    if (Math.Abs(delta) > 8 * density)
                    {
                        dragged = true;
                        handle.Pressed = false;
                    }
                    if (dragged) container.TranslationX = ClampToolbarOffset(startTx + delta, handleW);
                    return true;
                case MotionEventActions.Up:
                    handle.Pressed = false;
                    if (dragged)
                    {
                        _toolbarPreferredTx = container.TranslationX;
                        AppPrefs.SetLong(AppPrefs.KeySessionToolbarOffset,
                            (long)(_toolbarPreferredTx / Math.Max(1, _screenWidth) * 10000));
                    }
                    else
                    {
                        handle.PerformClick();
                    }
                    return true;
                case MotionEventActions.Cancel:
                    handle.Pressed = false;
                    return true;
            }
            return false;
        }));
        handle.Click += (_, _) => ExpandTopBar();
        _collapsedHandle = handle;
        container.AddView(_collapsedHandle);

        var topBar = new LinearLayout(this)
        {
            Orientation = global::Android.Widget.Orientation.Horizontal,
            LayoutParameters = new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.WrapContent,
                ViewGroup.LayoutParams.WrapContent)
            {
                Gravity = GravityFlags.Top | GravityFlags.CenterHorizontal
            }
        };
        topBar.SetPadding((int)(8 * density), (int)(4 * density), (int)(8 * density), (int)(4 * density));

        var bg = new GradientDrawable();
        bg.SetShape(ShapeType.Rectangle);
        bg.SetCornerRadius(18 * density);
        bg.SetColor(Color.Argb(225, 18, 18, 24));
        bg.SetStroke((int)(1 * density), Color.Argb(90, 255, 255, 255));
        topBar.Background = bg;

        int btnHeight = (int)(40 * density);
        int padH = (int)(10 * density);
        _compactToolbar = IsNarrowScreen();

        _topModeBtn = CreatePillButton("", btnHeight, padH, () =>
        {
            ToggleInputMode();
            ScheduleCollapseTimer();
        });
        topBar.AddView(_topModeBtn);

        _clickFlipperBtn = CreatePillButton("", btnHeight, padH, () =>
        {
            ToggleClickMode();
            ScheduleCollapseTimer();
        });
        var lpFlip = (LinearLayout.LayoutParams)_clickFlipperBtn.LayoutParameters!;
        lpFlip.LeftMargin = (int)(5 * density);
        topBar.AddView(_clickFlipperBtn);
        UpdateClickFlipperUi();

        var kbdBtn = CreatePillButton("", btnHeight, padH, () =>
        {
            ToggleSoftKeyboard();
            ScheduleCollapseTimer();
        });
        var lpKbd = (LinearLayout.LayoutParams)kbdBtn.LayoutParameters!;
        lpKbd.LeftMargin = (int)(5 * density);
        topBar.AddView(kbdBtn);
        _kbdBtn = kbdBtn;

        var keysBtn = CreatePillButton("", btnHeight, padH, () =>
        {
            ToggleKeyboardAssistantBar();
            ScheduleCollapseTimer();
        });
        var lpKeys = (LinearLayout.LayoutParams)keysBtn.LayoutParameters!;
        lpKeys.LeftMargin = (int)(5 * density);
        topBar.AddView(keysBtn);
        _keysBtn = keysBtn;

        var vaultBtn = CreatePillButton("", btnHeight, padH, () =>
        {
            ShowVaultKeepingSession();
        });
        var lpVault = (LinearLayout.LayoutParams)vaultBtn.LayoutParameters!;
        lpVault.LeftMargin = (int)(5 * density);
        topBar.AddView(vaultBtn);
        _vaultBtn = vaultBtn;

        var helpBtn = CreatePillButton("?", btnHeight, (int)(8 * density), () =>
        {
            ShowFirstSessionGuide();
        });
        helpBtn.ContentDescription = "Show gesture help";
        helpBtn.TooltipText = "Gesture help";
        var lpHelp = (LinearLayout.LayoutParams)helpBtn.LayoutParameters!;
        lpHelp.LeftMargin = (int)(5 * density);
        topBar.AddView(helpBtn);

        var discBtn = CreatePillButton("", btnHeight, (int)(10 * density), () =>
        {
            ShowDisconnectConfirmation();
        }, isDanger: true);
        var lpDisc = (LinearLayout.LayoutParams)discBtn.LayoutParameters!;
        lpDisc.LeftMargin = (int)(5 * density);
        topBar.AddView(discBtn);
        _discBtn = discBtn;

        _topBar = topBar;
        ApplyToolbarLabels();
        container.AddView(_topBar);

        var hint = new TextView(this)
        {
            TextSize = 12,
            Visibility = ViewStates.Gone,
            LayoutParameters = new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.WrapContent,
                ViewGroup.LayoutParams.WrapContent)
            {
                Gravity = GravityFlags.Top | GravityFlags.CenterHorizontal,
                TopMargin = (int)(54 * density)
            }
        };
        hint.SetPadding((int)(12 * density), (int)(4 * density), (int)(12 * density), (int)(4 * density));
        var hintBg = new GradientDrawable();
        hintBg.SetShape(ShapeType.Rectangle);
        hintBg.SetCornerRadius(12 * density);
        hintBg.SetColor(Color.Argb(220, 18, 18, 24));
        hint.Background = hintBg;
        hint.SetTextColor(Color.White);
        hint.AccessibilityLiveRegion = AccessibilityLiveRegion.Polite;
        _hintLabel = hint;
        container.AddView(hint);

        container.Post(() => container.TranslationX = ClampToolbarOffset(_toolbarPreferredTx, topBar.Width));

        return container;
    }

    private float ClampToolbarOffset(float tx, int contentWidth)
    {
        float max = Math.Max(0f, (_screenWidth - contentWidth) / 2f);
        return Math.Clamp(tx, -max, max);
    }

    private bool IsNarrowScreen()
    {
        float density = Resources?.DisplayMetrics?.Density ?? 2.0f;
        return _screenWidth / density < 640f;
    }

    private void ApplyToolbarLabels()
    {
        bool c = _compactToolbar;
        if (_topModeBtn != null)
        {
            _topModeBtn.Text = _directTouchMode ? (c ? "👆" : "👆 Touch") : (c ? "🖱" : "🖱 Trackpad");
            _topModeBtn.ContentDescription = _directTouchMode
                ? "Input mode: Direct Touch. Tap to switch to Trackpad."
                : "Input mode: Trackpad. Tap to switch to Direct Touch.";
        }
        if (_kbdBtn != null)
        {
            _kbdBtn.Text = c ? "⌨" : "⌨ Keyboard";
            _kbdBtn.ContentDescription = "Show or hide the keyboard";
        }
        if (_keysBtn != null)
        {
            _keysBtn.Text = c ? "☰" : "☰ Keys";
            _keysBtn.ContentDescription = "Show or hide special keys";
        }
        if (_vaultBtn != null)
        {
            _vaultBtn.Text = c ? "⌂" : "⌂ Vault";
            _vaultBtn.ContentDescription = "Back to the vault. The session keeps running.";
        }
        if (_discBtn != null)
        {
            _discBtn.Text = c ? "✕ End" : "✕ Disconnect";
            _discBtn.ContentDescription = "Disconnect";
        }
        if (_topModeBtn != null) _topModeBtn.TooltipText = _directTouchMode ? "Input: Touch" : "Input: Trackpad";
        if (_kbdBtn != null) _kbdBtn.TooltipText = "Keyboard";
        if (_keysBtn != null) _keysBtn.TooltipText = "Special keys";
        if (_vaultBtn != null) _vaultBtn.TooltipText = "Vault (session keeps running)";
        if (_discBtn != null) _discBtn.TooltipText = "Disconnect";
        if (_collapsedHandle != null)
        {
            _collapsedHandle.ContentDescription = "Show toolbar";
            _collapsedHandle.TooltipText = "Show toolbar";
        }
        UpdateClickFlipperUi();
    }

    private void ExpandTopBar()
    {
        ShowTopBar();
        ScheduleCollapseTimer();
    }

    private void ShowTopBar()
    {
        if (_topBar == null || _collapsedHandle == null || _topContainer == null) return;
        bool wasVisible = _topBar.Visibility == ViewStates.Visible;
        _topBar.Visibility = ViewStates.Visible;
        _collapsedHandle.Visibility = ViewStates.Gone;
        if (wasVisible) return;
        var container = _topContainer;
        var bar = _topBar;
        container.Post(() => container.TranslationX = ClampToolbarOffset(_toolbarPreferredTx, bar.Width));
    }

    private void CollapseTopBar()
    {
        if (IsPortraitLetterboxed())
        {
            ShowTopBar();
            return;
        }
        if (_topBar == null || _collapsedHandle == null || _topContainer == null) return;
        _topBar.Visibility = ViewStates.Gone;
        _collapsedHandle.Visibility = ViewStates.Visible;
        _topContainer.TranslationX = ClampToolbarOffset(_toolbarPreferredTx, _collapsedHandle.LayoutParameters?.Width ?? 0);
    }

    private void ShowHint(string text)
    {
        RunOnUiThread(() =>
        {
            if (_hintLabel == null) return;
            _hintLabel.Visibility = ViewStates.Visible;
            _hintLabel.Text = "";
            _hintLabel.Text = text;
            _hintHideRunnable ??= () => { if (_hintLabel != null) _hintLabel.Visibility = ViewStates.Gone; };
            _hintHandler.RemoveCallbacks(_hintHideRunnable);
            _hintHandler.PostDelayed(_hintHideRunnable, 1800);
        });
    }

    private void ResetCollapseTimer()
    {
        ScheduleCollapseTimer();
    }

    private bool IsPortraitLetterboxed() => _screenHeight > _screenWidth;

    private void ScheduleCollapseTimer()
    {
        if (_collapseRunnable == null) return;
        _collapseHandler.RemoveCallbacks(_collapseRunnable);
        if (IsPortraitLetterboxed())
        {
            ShowTopBar();
            return;
        }
        if (_imeHeight > 0 || (_keyboardAssistantBar != null && _keyboardAssistantBar.Visibility == ViewStates.Visible) || _isRightClickArmed) return;
        _collapseHandler.PostDelayed(_collapseRunnable, 4500);
    }

    private Button CreatePillButton(string text, int height, int padH, Action onClick, bool isDanger = false)
    {
        float density = Resources?.DisplayMetrics?.Density ?? 2.0f;
        var btn = new Button(this)
        {
            Text = text,
            TextSize = 12,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, height)
        };
        btn.SetPadding(padH, 0, padH, 0);
        btn.SetMinWidth(0);
        btn.SetMinimumWidth((int)(44 * density));
        btn.SetAllCaps(false);

        var bg = new GradientDrawable();
        bg.SetShape(ShapeType.Rectangle);
        bg.SetCornerRadius(16 * density);
        bg.SetColor(isDanger ? Color.Argb(200, 160, 30, 30) : Color.Argb(180, 42, 42, 52));
        btn.Background = Pressable(bg);
        btn.SetTextColor(Color.White);
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void ToggleInputMode()
    {
        _directTouchMode = !_directTouchMode;
        ApplyToolbarLabels();
        UpdateCursorPosition();
        ShowHint(_directTouchMode ? "Touch mode: tap to click directly" : "Trackpad mode: slide to move, tap to click at cursor");
    }

    private void ToggleClickMode()
    {
        _isRightClickArmed = !_isRightClickArmed;
        UpdateClickFlipperUi();
        TriggerHaptic();
        UpdateCursorPosition();
        ShowHint(_isRightClickArmed ? "Next tap will RIGHT click" : "Taps left click");
        if (_isRightClickArmed) _collapseHandler.RemoveCallbacks(_collapseRunnable!);
        else ScheduleCollapseTimer();
    }

    private void UpdateClickFlipperUi()
    {
        if (_clickFlipperBtn == null) return;
        float density = Resources?.DisplayMetrics?.Density ?? 2.0f;
        _clickFlipperBtn.Text = _compactToolbar
            ? (_isRightClickArmed ? "R ●" : "L")
            : (_isRightClickArmed ? "Tap = Right ●" : "Tap = Left");
        _clickFlipperBtn.ContentDescription = _isRightClickArmed
            ? "Next tap right clicks. Tap to switch back to left click."
            : "Taps left click. Tap to make the next tap a right click.";
        _clickFlipperBtn.TooltipText = _isRightClickArmed ? "Next tap: right click" : "Tap = left click";

        var bg = new GradientDrawable();
        bg.SetShape(ShapeType.Rectangle);
        bg.SetCornerRadius(16 * density);
        bg.SetColor(_isRightClickArmed ? Color.Argb(245, 255, 179, 0) : Color.Argb(180, 42, 42, 52));
        _clickFlipperBtn.Background = Pressable(bg);
        _clickFlipperBtn.SetTextColor(_isRightClickArmed ? Color.Black : Color.White);
    }

    private EditText CreateHiddenInput()
    {
        var edit = new CustomInputEditText(this);
        return edit;
    }

    private class CustomInputEditText : EditText
    {
        private readonly RdpSessionActivity _activity;

        public CustomInputEditText(RdpSessionActivity activity) : base(activity)
        {
            _activity = activity;
            LayoutParameters = new FrameLayout.LayoutParams(1, 1);
            Alpha = 0f;
            Focusable = true;
            FocusableInTouchMode = true;
            InputType = global::Android.Text.InputTypes.ClassText |
                        global::Android.Text.InputTypes.TextVariationVisiblePassword |
                        global::Android.Text.InputTypes.TextFlagNoSuggestions;
            ImeOptions = (ImeAction)((int)ImeAction.None | (int)ImeFlags.NoExtractUi | (int)ImeFlags.NoFullscreen);
        }

        public override IInputConnection? OnCreateInputConnection(EditorInfo? outAttrs)
        {
            var baseConn = base.OnCreateInputConnection(outAttrs);
            if (baseConn == null) return null;
            return new RdpInputConnection(baseConn, true, _activity);
        }
    }

    private class RdpInputConnection : InputConnectionWrapper
    {
        private readonly RdpSessionActivity _activity;
        private string _composing = "";

        public RdpInputConnection(IInputConnection target, bool mutable, RdpSessionActivity activity)
            : base(target, mutable)
        {
            _activity = activity;
        }

        public override bool DeleteSurroundingText(int beforeLength, int afterLength)
        {
            if (_activity.IsSessionLocked) return true;
            MainActivity.ReportUserActivity();
            for (int i = 0; i < beforeLength; i++)
            {
                _activity.SendScanCode(0x0E);
            }
            _activity.CheckAndAutoReleaseLatchedModifiers();
            return true;
        }

        public override bool CommitText(Java.Lang.ICharSequence? text, int newCursorPosition)
        {
            if (_activity.IsSessionLocked) return true;
            MainActivity.ReportUserActivity();
            string s = text?.ToString() ?? "";
            if (_composing.Length > 0)
            {
                _activity.ApplyComposingDiff(_composing, s);
                _composing = "";
            }
            else
            {
                _activity.SendTypedText(s);
            }
            return true;
        }

        public override bool SetComposingText(Java.Lang.ICharSequence? text, int newCursorPosition)
        {
            if (_activity.IsSessionLocked) return true;
            MainActivity.ReportUserActivity();
            string s = text?.ToString() ?? "";
            _activity.ApplyComposingDiff(_composing, s);
            _composing = s;
            return true;
        }

        public override bool FinishComposingText()
        {
            _composing = "";
            return true;
        }

        public override bool SendKeyEvent(KeyEvent? e)
        {
            if (_activity.IsSessionLocked) return true;
            MainActivity.ReportUserActivity();
            if (e != null && e.Action == KeyEventActions.Down)
            {
                if (e.KeyCode == Keycode.Del)
                {
                    _activity.SendScanCode(0x0E);
                    _activity.CheckAndAutoReleaseLatchedModifiers();
                    return true;
                }
                if (e.KeyCode == Keycode.Enter)
                {
                    _activity.SendScanCode(0x1C);
                    _activity.CheckAndAutoReleaseLatchedModifiers();
                    return true;
                }
            }
            return base.SendKeyEvent(e);
        }
    }

    private void SendTypedText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        bool chord = _ctrlMode != ModifierMode.Inactive || _altMode != ModifierMode.Inactive || _winMode != ModifierMode.Inactive;
        foreach (char c in text)
        {
            if (c == '\n' || c == '\r') SendScanCode(0x1C);
            else if (chord && TryMapCharToScancode(c, out ushort sc)) SendScanCode(sc);
            else _session?.SendUnicodeChar(c);
        }
        CheckAndAutoReleaseLatchedModifiers();
    }

    private void ApplyComposingDiff(string oldText, string newText)
    {
        int common = 0;
        while (common < oldText.Length && common < newText.Length && oldText[common] == newText[common]) common++;
        for (int i = common; i < oldText.Length; i++) SendScanCode(0x0E);
        SendTypedText(newText.Substring(common));
    }

    private static bool TryMapCharToScancode(char c, out ushort scancode)
    {
        char lower = char.ToLowerInvariant(c);
        Keycode kc;
        if (lower >= 'a' && lower <= 'z') kc = (Keycode)((int)Keycode.A + (lower - 'a'));
        else if (c >= '0' && c <= '9') kc = (Keycode)((int)Keycode.Num0 + (c - '0'));
        else if (c == ' ') kc = Keycode.Space;
        else { scancode = 0; return false; }
        return TryMapKeycodeToScancode(kc, out scancode, out _);
    }

    private static bool TryMapPhysicalKey(Keycode kc, out ushort scancode, out bool extended)
    {
        if (TryMapKeycodeToScancode(kc, out scancode, out extended)) return true;
        extended = false;
        (scancode, extended) = kc switch
        {
            Keycode.Enter => ((ushort)0x1C, false),
            Keycode.NumpadEnter => ((ushort)0x1C, true),
            Keycode.Del => ((ushort)0x0E, false),
            Keycode.ForwardDel => ((ushort)0x53, true),
            Keycode.Tab => ((ushort)0x0F, false),
            Keycode.Escape => ((ushort)0x01, false),
            Keycode.CtrlLeft => ((ushort)0x1D, false),
            Keycode.CtrlRight => ((ushort)0x1D, true),
            Keycode.ShiftLeft => ((ushort)0x2A, false),
            Keycode.ShiftRight => ((ushort)0x36, false),
            Keycode.AltLeft => ((ushort)0x38, false),
            Keycode.AltRight => ((ushort)0x38, true),
            Keycode.MetaLeft => ((ushort)0x5B, true),
            Keycode.MetaRight => ((ushort)0x5C, true),
            Keycode.CapsLock => ((ushort)0x3A, false),
            Keycode.DpadUp => ((ushort)0x48, true),
            Keycode.DpadDown => ((ushort)0x50, true),
            Keycode.DpadLeft => ((ushort)0x4B, true),
            Keycode.DpadRight => ((ushort)0x4D, true),
            Keycode.MoveHome => ((ushort)0x47, true),
            Keycode.MoveEnd => ((ushort)0x4F, true),
            Keycode.PageUp => ((ushort)0x49, true),
            Keycode.PageDown => ((ushort)0x51, true),
            Keycode.Insert => ((ushort)0x52, true),
            Keycode.Minus => ((ushort)0x0C, false),
            Keycode.Equals => ((ushort)0x0D, false),
            Keycode.LeftBracket => ((ushort)0x1A, false),
            Keycode.RightBracket => ((ushort)0x1B, false),
            Keycode.Backslash => ((ushort)0x2B, false),
            Keycode.Semicolon => ((ushort)0x27, false),
            Keycode.Apostrophe => ((ushort)0x28, false),
            Keycode.Grave => ((ushort)0x29, false),
            Keycode.Comma => ((ushort)0x33, false),
            Keycode.Period => ((ushort)0x34, false),
            Keycode.Slash => ((ushort)0x35, false),
            Keycode.F1 => ((ushort)0x3B, false),
            Keycode.F2 => ((ushort)0x3C, false),
            Keycode.F3 => ((ushort)0x3D, false),
            Keycode.F4 => ((ushort)0x3E, false),
            Keycode.F5 => ((ushort)0x3F, false),
            Keycode.F6 => ((ushort)0x40, false),
            Keycode.F7 => ((ushort)0x41, false),
            Keycode.F8 => ((ushort)0x42, false),
            Keycode.F9 => ((ushort)0x43, false),
            Keycode.F10 => ((ushort)0x44, false),
            Keycode.F11 => ((ushort)0x57, false),
            Keycode.F12 => ((ushort)0x58, false),
            _ => ((ushort)0, false)
        };
        return scancode != 0;
    }

    private LinearLayout CreateKeyboardAssistantBar()
    {
        float density = Resources?.DisplayMetrics?.Density ?? 2.0f;

        var bar = new LinearLayout(this)
        {
            Orientation = global::Android.Widget.Orientation.Horizontal,
            Visibility = ViewStates.Gone,
            Elevation = 30f,
            LayoutParameters = new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                (int)(48 * density))
            {
                Gravity = GravityFlags.Bottom | GravityFlags.CenterHorizontal,
                BottomMargin = 0
            }
        };
        bar.SetPadding((int)(6 * density), (int)(4 * density), (int)(6 * density), (int)(4 * density));

        var bg = new GradientDrawable();
        bg.SetShape(ShapeType.Rectangle);
        bg.SetColor(Color.Argb(235, 16, 16, 22));
        bg.SetStroke((int)(1 * density), Color.Argb(100, 255, 255, 255));
        bar.Background = bg;

        var scroll = new HorizontalScrollView(this)
        {
            HorizontalScrollBarEnabled = true,
            ScrollbarFadingEnabled = false,
            ScrollBarStyle = ScrollbarStyles.InsideOverlay,
            HorizontalFadingEdgeEnabled = true,
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.MatchParent)
        };
        scroll.SetFadingEdgeLength((int)(40 * density));
        scroll.ScrollBarSize = (int)(3 * density);

        var row = new LinearLayout(this)
        {
            Orientation = global::Android.Widget.Orientation.Horizontal,
            LayoutParameters = new ViewGroup.LayoutParams(
                ViewGroup.LayoutParams.WrapContent,
                ViewGroup.LayoutParams.MatchParent)
        };

        int keyH = (int)(40 * density);

        AddAssistantKey(row, "Esc", keyH, () => SendScanCode(0x01));
        AddAssistantKey(row, "Tab", keyH, () => SendScanCode(0x0F));

        _btnCtrl = AddToggleModifierButton(row, "Ctrl", keyH, ref _ctrlMode, 0x1D);
        _btnAlt = AddToggleModifierButton(row, "Alt", keyH, ref _altMode, 0x38);
        _btnShift = AddToggleModifierButton(row, "Shift", keyH, ref _shiftMode, 0x2A);
        _btnWin = AddToggleModifierButton(row, "Win", keyH, ref _winMode, 0x5B, extended: true);
        AddAssistantKey(row, "Ctrl+Alt+Del", keyH, SendCtrlAltDel, isAccent: true);

        AddAssistantKey(row, "←", keyH, () => SendScanCode(0x4B, extended: true)).ContentDescription = "Left arrow";
        AddAssistantKey(row, "↑", keyH, () => SendScanCode(0x48, extended: true)).ContentDescription = "Up arrow";
        AddAssistantKey(row, "↓", keyH, () => SendScanCode(0x50, extended: true)).ContentDescription = "Down arrow";
        AddAssistantKey(row, "→", keyH, () => SendScanCode(0x4D, extended: true)).ContentDescription = "Right arrow";
        AddAssistantKey(row, "Del", keyH, () => SendScanCode(0x53, extended: true)).ContentDescription = "Delete";
        AddAssistantKey(row, "Home", keyH, () => SendScanCode(0x47, extended: true)).ContentDescription = "Home";
        AddAssistantKey(row, "End", keyH, () => SendScanCode(0x4F, extended: true)).ContentDescription = "End";
        AddAssistantKey(row, "PgUp", keyH, () => SendScanCode(0x49, extended: true)).ContentDescription = "Page up";
        AddAssistantKey(row, "PgDn", keyH, () => SendScanCode(0x51, extended: true)).ContentDescription = "Page down";

        var fnToggle = AddAssistantKey(row, "Fn ▸", keyH, () => { }, releasesModifiers: false);
        fnToggle.ContentDescription = "Show function keys F1 to F12";
        ushort[] fCodes = [0x3B, 0x3C, 0x3D, 0x3E, 0x3F, 0x40, 0x41, 0x42, 0x43, 0x44, 0x57, 0x58];
        for (int i = 0; i < 12; i++)
        {
            ushort code = fCodes[i];
            var fKey = AddAssistantKey(row, $"F{i + 1}", keyH, () => SendScanCode(code));
            fKey.Visibility = ViewStates.Gone;
            _fnKeys.Add(fKey);
        }
        fnToggle.Click += (_, _) =>
        {
            bool show = _fnKeys.Count > 0 && _fnKeys[0].Visibility != ViewStates.Visible;
            foreach (var k in _fnKeys) k.Visibility = show ? ViewStates.Visible : ViewStates.Gone;
            fnToggle.Text = show ? "Fn ◂" : "Fn ▸";
            fnToggle.ContentDescription = show ? "Hide function keys" : "Show function keys F1 to F12";
        };

        _autoKbdBtn = AddAssistantKey(row, AutoKeyboardEnabled ? "Auto ⌨ On" : "Auto ⌨ Off", keyH, () =>
        {
            bool enable = !AutoKeyboardEnabled;
            AppPrefs.SetBool(AppPrefs.KeyAutoKeyboardOnText, enable);
            if (_autoKbdBtn != null) _autoKbdBtn.Text = enable ? "Auto ⌨ On" : "Auto ⌨ Off";
            ShowHint(enable ? "Keyboard opens when you tap a text cursor" : "Keyboard opens only from the toolbar");
        }, releasesModifiers: false);
        _autoKbdBtn.ContentDescription = "Open the keyboard automatically when tapping text";
        AddAssistantKey(row, "✕ Release", keyH, ReleaseAllModifiers).ContentDescription = "Release Ctrl, Alt, Shift and Win";
        AddAssistantKey(row, "⌨▼", keyH, HideSoftKeyboard).ContentDescription = "Hide keyboard";

        scroll.AddView(row);
        bar.AddView(scroll);

        return bar;
    }

    private Button AddAssistantKey(LinearLayout row, string label, int height, Action action, bool isAccent = false, bool releasesModifiers = true)
    {
        float density = Resources?.DisplayMetrics?.Density ?? 2.0f;
        var btn = new Button(this)
        {
            Text = label,
            TextSize = 12,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, height)
            {
                RightMargin = (int)(4 * density)
            }
        };
        btn.SetPadding((int)(8 * density), 0, (int)(8 * density), 0);
        btn.SetMinWidth(0);
        btn.SetMinimumWidth((int)(44 * density));
        btn.SetAllCaps(false);

        var bg = new GradientDrawable();
        bg.SetShape(ShapeType.Rectangle);
        bg.SetCornerRadius(6 * density);
        bg.SetColor(isAccent ? Color.Argb(210, 180, 50, 40) : Color.Argb(190, 36, 36, 44));
        btn.Background = Pressable(bg);
        btn.SetTextColor(Color.White);
        btn.Click += (_, _) =>
        {
            ResetCollapseTimer();
            action();
            if (releasesModifiers) CheckAndAutoReleaseLatchedModifiers();
        };
        row.AddView(btn);
        return btn;
    }

    private Button AddToggleModifierButton(LinearLayout row, string label, int height, ref ModifierMode modeRef, ushort code, bool extended = false)
    {
        float density = Resources?.DisplayMetrics?.Density ?? 2.0f;
        var btn = new Button(this)
        {
            Text = label,
            TextSize = 12,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, height)
            {
                RightMargin = (int)(4 * density)
            }
        };
        btn.SetPadding((int)(8 * density), 0, (int)(8 * density), 0);
        btn.SetMinWidth(0);
        btn.SetMinimumWidth((int)(44 * density));
        btn.SetAllCaps(false);
        UpdateModifierButtonStyle(btn, label, ModifierMode.Inactive);

        btn.Click += (_, _) =>
        {
            ResetCollapseTimer();
            ModifierMode current = GetModifierMode(label);
            ModifierMode next = current switch
            {
                ModifierMode.Inactive => ModifierMode.Latched,
                ModifierMode.Latched => ModifierMode.Locked,
                _ => ModifierMode.Inactive
            };

            SetModifierMode(label, next);

            if (next == ModifierMode.Inactive)
            {
                _session?.SendKeyboardScanCode(code, false, extended);
            }
            else
            {
                _session?.SendKeyboardScanCode(code, true, extended);
            }

            UpdateModifierButtonStyle(btn, label, next);
        };

        row.AddView(btn);
        return btn;
    }

    private ModifierMode GetModifierMode(string label) => label switch
    {
        "Ctrl" => _ctrlMode,
        "Alt" => _altMode,
        "Shift" => _shiftMode,
        "Win" => _winMode,
        _ => ModifierMode.Inactive
    };

    private void SetModifierMode(string label, ModifierMode mode)
    {
        switch (label)
        {
            case "Ctrl": _ctrlMode = mode; break;
            case "Alt": _altMode = mode; break;
            case "Shift": _shiftMode = mode; break;
            case "Win": _winMode = mode; break;
        }
    }

    private void UpdateModifierButtonStyle(Button btn, string name, ModifierMode mode)
    {
        float density = Resources?.DisplayMetrics?.Density ?? 2.0f;
        btn.Text = mode switch
        {
            ModifierMode.Latched => name + " •",
            ModifierMode.Locked => name + " 🔒",
            _ => name
        };
        btn.ContentDescription = mode switch
        {
            ModifierMode.Latched => $"{name}, held for the next key. Tap to lock.",
            ModifierMode.Locked => $"{name}, locked. Tap to release.",
            _ => $"{name}. Tap once for the next key, twice to lock."
        };
        var bg = new GradientDrawable();
        bg.SetShape(ShapeType.Rectangle);
        bg.SetCornerRadius(6 * density);

        switch (mode)
        {
            case ModifierMode.Latched:
                bg.SetColor(Color.Argb(240, 0, 120, 215));
                btn.SetTextColor(Color.White);
                break;
            case ModifierMode.Locked:
                bg.SetColor(Color.Argb(250, 255, 179, 0));
                btn.SetTextColor(Color.Black);
                break;
            default:
                bg.SetColor(Color.Argb(190, 36, 36, 44));
                btn.SetTextColor(Color.White);
                break;
        }
        btn.Background = Pressable(bg);
    }

    private void UpdateModifierButtonsUi()
    {
        if (_btnCtrl != null) UpdateModifierButtonStyle(_btnCtrl, "Ctrl", _ctrlMode);
        if (_btnAlt != null) UpdateModifierButtonStyle(_btnAlt, "Alt", _altMode);
        if (_btnShift != null) UpdateModifierButtonStyle(_btnShift, "Shift", _shiftMode);
        if (_btnWin != null) UpdateModifierButtonStyle(_btnWin, "Win", _winMode);
    }

    private void CheckAndAutoReleaseLatchedModifiers()
    {
        bool changed = false;
        if (_ctrlMode == ModifierMode.Latched)
        {
            _ctrlMode = ModifierMode.Inactive;
            _session?.SendKeyboardScanCode(0x1D, false, false);
            changed = true;
        }
        if (_altMode == ModifierMode.Latched)
        {
            _altMode = ModifierMode.Inactive;
            _session?.SendKeyboardScanCode(0x38, false, false);
            changed = true;
        }
        if (_shiftMode == ModifierMode.Latched)
        {
            _shiftMode = ModifierMode.Inactive;
            _session?.SendKeyboardScanCode(0x2A, false, false);
            changed = true;
        }
        if (_winMode == ModifierMode.Latched)
        {
            _winMode = ModifierMode.Inactive;
            _session?.SendKeyboardScanCode(0x5B, false, true);
            changed = true;
        }

        if (changed)
        {
            RunOnUiThread(UpdateModifierButtonsUi);
        }
    }

    private void ReleaseAllModifiers()
    {
        _ctrlMode = ModifierMode.Inactive;
        _altMode = ModifierMode.Inactive;
        _shiftMode = ModifierMode.Inactive;
        _winMode = ModifierMode.Inactive;

        _session?.SendKeyboardScanCode(0x1D, false, false);
        _session?.SendKeyboardScanCode(0x38, false, false);
        _session?.SendKeyboardScanCode(0x2A, false, false);
        _session?.SendKeyboardScanCode(0x5B, false, true);

        UpdateModifierButtonsUi();
        ShowHint("Modifiers released");
    }

    private void SendScanCode(ushort code, bool extended = false)
    {
        _session?.SendKeyboardScanCode(code, true, extended);
        _session?.SendKeyboardScanCode(code, false, extended);
    }

    private void SendCtrlAltDel()
    {
        _session?.SendKeyboardScanCode(0x1D, true, false);
        _session?.SendKeyboardScanCode(0x38, true, false);
        _session?.SendKeyboardScanCode(0x53, true, true);
        _session?.SendKeyboardScanCode(0x53, false, true);
        _session?.SendKeyboardScanCode(0x38, false, false);
        _session?.SendKeyboardScanCode(0x1D, false, false);
    }

    public void ShowSoftKeyboard()
    {
        _hiddenInput?.RequestFocus();
        var imm = (InputMethodManager?)GetSystemService(InputMethodService);
        imm?.ShowSoftInput(_hiddenInput, ShowFlags.Forced);
        SetKeysBarVisible(true);
        ResetCollapseTimer();
    }

    public void HideSoftKeyboard()
    {
        _lastManualKeyboardCloseTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _keyboardAutoTriggered = false;
        var imm = (InputMethodManager?)GetSystemService(InputMethodService);
        if (_hiddenInput != null)
        {
            imm?.HideSoftInputFromWindow(_hiddenInput.WindowToken, HideSoftInputFlags.None);
        }
        SetKeysBarVisible(false);
        ResetCollapseTimer();
    }

    private void ToggleSoftKeyboard()
    {
        if (_imeHeight > 0)
        {
            HideSoftKeyboard();
        }
        else
        {
            ShowSoftKeyboard();
        }
    }

    private void ToggleKeyboardAssistantBar()
    {
        if (_keyboardAssistantBar == null) return;
        bool willOpen = _keyboardAssistantBar.Visibility != ViewStates.Visible;
        SetKeysBarVisible(willOpen);
        ResetCollapseTimer();
    }

    public void OnImeInsetsChanged(int imeHeight, bool isImeVisible)
    {
        _imeHeight = imeHeight;
        if (!isImeVisible && imeHeight == 0)
        {
            _keyboardAutoTriggered = false;
            _lastManualKeyboardCloseTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }
        if (_keyboardAssistantBar != null)
        {
            var lp = (FrameLayout.LayoutParams)_keyboardAssistantBar.LayoutParameters!;
            lp.BottomMargin = imeHeight;
            _keyboardAssistantBar.LayoutParameters = lp;

            if (isImeVisible)
            {
                SetKeysBarVisible(true);
            }
        }

        KeepCursorVisible();
    }

    public override bool DispatchKeyEvent(KeyEvent? e)
    {
        if (e == null) return base.DispatchKeyEvent(e);
        if (IsSessionLocked) return base.DispatchKeyEvent(e);

        bool physical = e.Device != null && !e.Device.IsVirtual &&
                        (e.Source & InputSourceType.Keyboard) == InputSourceType.Keyboard;
        if (physical && (e.Action == KeyEventActions.Down || e.Action == KeyEventActions.Up) &&
            TryMapPhysicalKey(e.KeyCode, out ushort physCode, out bool physExt))
        {
            ResetCollapseTimer();
            _session?.SendKeyboardScanCode(physCode, e.Action == KeyEventActions.Down, physExt);
            if (e.Action == KeyEventActions.Up && !KeyEvent.IsModifierKey(e.KeyCode))
                CheckAndAutoReleaseLatchedModifiers();
            return true;
        }

        if (e.Action == KeyEventActions.Down)
        {
            ResetCollapseTimer();
            Keycode kc = e.KeyCode;

            if (kc == Keycode.Enter || kc == Keycode.NumpadEnter)
            {
                SendScanCode(0x1C);
                CheckAndAutoReleaseLatchedModifiers();
                return true;
            }

            if (kc == Keycode.Del)
            {
                SendScanCode(0x0E);
                CheckAndAutoReleaseLatchedModifiers();
                return true;
            }

            if (kc == Keycode.ForwardDel)
            {
                SendScanCode(0x53, extended: true);
                CheckAndAutoReleaseLatchedModifiers();
                return true;
            }

            if (kc == Keycode.Tab)
            {
                SendScanCode(0x0F);
                CheckAndAutoReleaseLatchedModifiers();
                return true;
            }

            if (kc == Keycode.Escape)
            {
                SendScanCode(0x01);
                CheckAndAutoReleaseLatchedModifiers();
                return true;
            }

            if (kc == Keycode.DpadUp)
            {
                SendScanCode(0x48, extended: true);
                CheckAndAutoReleaseLatchedModifiers();
                return true;
            }
            if (kc == Keycode.DpadDown)
            {
                SendScanCode(0x50, extended: true);
                CheckAndAutoReleaseLatchedModifiers();
                return true;
            }
            if (kc == Keycode.DpadLeft)
            {
                SendScanCode(0x4B, extended: true);
                CheckAndAutoReleaseLatchedModifiers();
                return true;
            }
            if (kc == Keycode.DpadRight)
            {
                SendScanCode(0x4D, extended: true);
                CheckAndAutoReleaseLatchedModifiers();
                return true;
            }
            if (kc == Keycode.MoveHome)
            {
                SendScanCode(0x47, extended: true);
                CheckAndAutoReleaseLatchedModifiers();
                return true;
            }
            if (kc == Keycode.MoveEnd)
            {
                SendScanCode(0x4F, extended: true);
                CheckAndAutoReleaseLatchedModifiers();
                return true;
            }
            if (kc == Keycode.PageUp)
            {
                SendScanCode(0x49, extended: true);
                CheckAndAutoReleaseLatchedModifiers();
                return true;
            }
            if (kc == Keycode.PageDown)
            {
                SendScanCode(0x51, extended: true);
                CheckAndAutoReleaseLatchedModifiers();
                return true;
            }

            if (_ctrlMode != ModifierMode.Inactive || _altMode != ModifierMode.Inactive || _winMode != ModifierMode.Inactive)
            {
                if (TryMapKeycodeToScancode(kc, out ushort scancode, out bool ext))
                {
                    SendScanCode(scancode, ext);
                    CheckAndAutoReleaseLatchedModifiers();
                    return true;
                }
            }

            int unicode = e.GetUnicodeChar(e.MetaState);
            if (unicode > 0)
            {
                if (unicode == 10 || unicode == 13)
                {
                    SendScanCode(0x1C);
                }
                else
                {
                    _session?.SendUnicodeChar((char)unicode);
                }
                CheckAndAutoReleaseLatchedModifiers();
                return true;
            }
        }
        else if (e.Action == KeyEventActions.Multiple && !string.IsNullOrEmpty(e.Characters))
        {
            SendTypedText(e.Characters);
            return true;
        }

        return base.DispatchKeyEvent(e);
    }

    private static bool TryMapKeycodeToScancode(Keycode kc, out ushort scancode, out bool extended)
    {
        extended = false;
        scancode = kc switch
        {
            Keycode.A => 0x1E,
            Keycode.B => 0x30,
            Keycode.C => 0x2E,
            Keycode.D => 0x20,
            Keycode.E => 0x12,
            Keycode.F => 0x21,
            Keycode.G => 0x22,
            Keycode.H => 0x23,
            Keycode.I => 0x17,
            Keycode.J => 0x24,
            Keycode.K => 0x25,
            Keycode.L => 0x26,
            Keycode.M => 0x32,
            Keycode.N => 0x31,
            Keycode.O => 0x18,
            Keycode.P => 0x19,
            Keycode.Q => 0x10,
            Keycode.R => 0x13,
            Keycode.S => 0x1F,
            Keycode.T => 0x14,
            Keycode.U => 0x16,
            Keycode.V => 0x2F,
            Keycode.W => 0x11,
            Keycode.X => 0x2D,
            Keycode.Y => 0x15,
            Keycode.Z => 0x2C,
            Keycode.Num0 => 0x0B,
            Keycode.Num1 => 0x02,
            Keycode.Num2 => 0x03,
            Keycode.Num3 => 0x04,
            Keycode.Num4 => 0x05,
            Keycode.Num5 => 0x06,
            Keycode.Num6 => 0x07,
            Keycode.Num7 => 0x08,
            Keycode.Num8 => 0x09,
            Keycode.Num9 => 0x0A,
            Keycode.Space => 0x39,
            _ => 0
        };
        return scancode != 0;
    }

    public override void OnBackPressed()
    {
        if (IsSessionLocked)
        {
            MoveTaskToBack(true);
            return;
        }

        if (_helpOverlay != null && _helpOverlay.Visibility == ViewStates.Visible)
        {
            DismissGestureGuide();
            return;
        }

        if (_imeHeight > 0)
        {
            HideSoftKeyboard();
            return;
        }

        if (_keyboardAssistantBar != null && _keyboardAssistantBar.Visibility == ViewStates.Visible)
        {
            SetKeysBarVisible(false);
            ScheduleCollapseTimer();
            return;
        }

        ShowDisconnectConfirmation();
    }

    private void ShowDisconnectConfirmation()
    {
        if (IsFinishing || IsDestroyed) return;
        string name = _session?.Config.ProfileName ?? _config?.ProfileName ?? "the remote computer";
        bool connected = _session != null && _session.IsConnected;
        var builder = new AndroidX.AppCompat.App.AlertDialog.Builder(this);
        if (connected)
        {
            builder.SetTitle("Disconnect Remote Desktop?");
            builder.SetMessage($"Do you want to disconnect from {name}?");
        }
        else
        {
            builder.SetTitle(_isReconnecting ? "Stop reconnecting?" : "Stop connecting?");
            builder.SetMessage($"Stop connecting to {name} and go back to the vault?");
        }
        builder.SetPositiveButton(connected ? "Disconnect" : "Stop", (_, _) =>
        {
            _isExplicitDisconnect = true;
            _session?.Disconnect();
            Finish();
        });
        builder.SetNegativeButton(connected ? "Keep Connected" : "Keep Waiting", (_, _) => { });
        builder.Show();
    }

    private void ShowVaultKeepingSession()
    {
        try
        {
            HideSoftKeyboard();
            var intent = new Intent(this, typeof(MainActivity));
            intent.AddFlags(ActivityFlags.NewTask | ActivityFlags.ReorderToFront);
            StartActivity(intent);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Back to Vault failed: " + ex.GetType().Name);
        }
    }

    private void CheckAndShowFirstSessionGuide()
    {
        if (!AppPrefs.GetBool(AppPrefs.KeyHasSeenGestureHelp, false))
        {
            ShowFirstSessionGuide();
        }
    }

    private void ShowFirstSessionGuide()
    {
        if (_helpOverlay != null)
        {
            _helpOverlay.Visibility = ViewStates.Visible;
            return;
        }

        float density = Resources?.DisplayMetrics?.Density ?? 2.0f;

        var overlay = new FrameLayout(this)
        {
            LayoutParameters = new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.MatchParent),
            Elevation = 40f
        };
        overlay.SetBackgroundColor(Color.Argb(210, 8, 8, 12));
        overlay.Clickable = true;
        overlay.Focusable = true;
        overlay.SetOnTouchListener(new CustomTouchListener((_, _) => true));

        var scroll = new ScrollView(this)
        {
            FillViewport = false,
            LayoutParameters = new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.WrapContent,
                ViewGroup.LayoutParams.WrapContent)
            {
                Gravity = GravityFlags.Center
            }
        };

        var card = new LinearLayout(this)
        {
            Orientation = global::Android.Widget.Orientation.Vertical,
            Clickable = true,
            LayoutParameters = new FrameLayout.LayoutParams(
                (int)Math.Min(_screenWidth * 0.9f, 440 * density),
                ViewGroup.LayoutParams.WrapContent)
        };
        card.SetPadding((int)(20 * density), (int)(18 * density), (int)(20 * density), (int)(18 * density));

        var cardBg = new GradientDrawable();
        cardBg.SetShape(ShapeType.Rectangle);
        cardBg.SetCornerRadius(16 * density);
        cardBg.SetColor(Color.Argb(245, 24, 24, 32));
        cardBg.SetStroke((int)(1.5f * density), Color.Argb(160, 0, 120, 215));
        card.Background = cardBg;

        var title = new TextView(this)
        {
            Text = "REMOTE DESKTOP GESTURES",
            TextSize = 14,
            Typeface = Typeface.DefaultBold
        };
        title.SetTextColor(Color.White);
        card.AddView(title);

        AddGuideItem(card, "👆 Tap", "Left click (right click after arming Right / R on the toolbar)");
        AddGuideItem(card, "👆👆 Double Tap", "Double click");
        AddGuideItem(card, "👆 Long Press", "Right click (Trackpad: hold, then slide to drag)");
        AddGuideItem(card, "✌ Two-Finger Tap", "Right click");
        AddGuideItem(card, "✌ Two-Finger Drag", "Scroll the page (pans first when zoomed in)");
        AddGuideItem(card, "🤏 Pinch", "Zoom 1x to 5x");
        AddGuideItem(card, "🖱 Trackpad: Tap, then slide", "Drag with the left button held");
        AddGuideItem(card, "↔ Slide near Edge", "Pans the zoomed view");
        AddGuideItem(card, "Ctrl Alt Shift Win", "Tap once = next key only (•), twice = locked (🔒), again = off");
        AddGuideItem(card, "⌨ ☰ Toolbar", "Keyboard, special keys (swipe the keys row for Home / End / PgUp / F-keys), input mode. Drag its handle sideways to move it");
        AddGuideItem(card, "◁ Back", "Disconnect, or Back to Vault with the session kept running");

        var btnGotIt = new Button(this)
        {
            Text = "Got it",
            TextSize = 12,
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                (int)(48 * density))
            {
                TopMargin = (int)(14 * density)
            }
        };
        var btnBg = new GradientDrawable();
        btnBg.SetShape(ShapeType.Rectangle);
        btnBg.SetCornerRadius(8 * density);
        btnBg.SetColor(Color.Argb(255, 0, 120, 215));
        btnGotIt.Background = Pressable(btnBg);
        btnGotIt.SetTextColor(Color.White);
        btnGotIt.SetAllCaps(false);
        btnGotIt.Click += (_, _) => DismissGestureGuide();
        card.AddView(btnGotIt);

        scroll.AddView(card);
        overlay.AddView(scroll);
        _helpOverlay = overlay;
        _rootLayout?.AddView(_helpOverlay);
    }

    private void DismissGestureGuide()
    {
        AppPrefs.SetBool(AppPrefs.KeyHasSeenGestureHelp, true);
        if (_helpOverlay != null) _helpOverlay.Visibility = ViewStates.Gone;
    }

    private void AddGuideItem(LinearLayout card, string gesture, string desc)
    {
        float density = Resources?.DisplayMetrics?.Density ?? 2.0f;
        var row = new LinearLayout(this)
        {
            Orientation = global::Android.Widget.Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = (int)(8 * density)
            }
        };

        var tvGesture = new TextView(this)
        {
            Text = gesture,
            TextSize = 12,
            Typeface = Typeface.DefaultBold,
            LayoutParameters = new LinearLayout.LayoutParams((int)(140 * density), ViewGroup.LayoutParams.WrapContent)
        };
        tvGesture.SetTextColor(Color.ParseColor("#8AB4F8"));

        var tvDesc = new TextView(this)
        {
            Text = desc,
            TextSize = 12,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        tvDesc.SetTextColor(Color.ParseColor("#D0D0D8"));

        row.AddView(tvGesture);
        row.AddView(tvDesc);
        card.AddView(row);
    }

    private View CreateLoadingOverlay(out ProgressBar? pb, out TextView? tv)
    {
        float density = Resources?.DisplayMetrics?.Density ?? 2.0f;
        var layout = new LinearLayout(this)
        {
            Orientation = global::Android.Widget.Orientation.Vertical,
            Elevation = 50f * density,
            LayoutParameters = new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.WrapContent,
                ViewGroup.LayoutParams.WrapContent)
            {
                Gravity = GravityFlags.Center
            }
        };
        layout.SetGravity(GravityFlags.CenterHorizontal);
        int pad = (int)(20 * density);
        layout.SetPadding(pad, pad, pad, (int)(14 * density));
        var panelBg = new GradientDrawable();
        panelBg.SetShape(ShapeType.Rectangle);
        panelBg.SetCornerRadius(18 * density);
        panelBg.SetColor(Color.Argb(235, 18, 18, 24));
        panelBg.SetStroke((int)(1 * density), Color.Argb(90, 255, 255, 255));
        layout.Background = panelBg;

        pb = new ProgressBar(this) { Indeterminate = true };
        tv = new TextView(this)
        {
            Text = "Connecting...",
            TextSize = 14,
            Gravity = GravityFlags.Center
        };
        tv.SetTextColor(Color.White);
        tv.SetMaxWidth((int)(320 * density));
        tv.SetPadding(0, (int)(8 * density), 0, (int)(12 * density));
        tv.AccessibilityLiveRegion = AccessibilityLiveRegion.Polite;
        pb.ContentDescription = "Connecting";

        var cancel = CreatePillButton("Cancel", (int)(48 * density), (int)(18 * density), CancelConnecting);
        cancel.ContentDescription = "Cancel connecting";

        layout.AddView(pb);
        layout.AddView(tv);
        layout.AddView(cancel);
        return layout;
    }

    protected override void OnDestroy()
    {
        if (CurrentInstance == this) CurrentInstance = null;
        if (_clipListener != null)
        {
            try { ((ClipboardManager?)GetSystemService(ClipboardService))?.RemovePrimaryClipChangedListener(_clipListener); } catch { }
            _clipListener = null;
        }
        StopEdgeScroll();

        if (_collapseRunnable != null)
        {
            _collapseHandler.RemoveCallbacks(_collapseRunnable);
        }

        if (_session != null)
        {
            UnbindSessionEvents(_session);

            if (_isExplicitDisconnect || !_session.IsConnected)
            {
                TearDownSessionNotification();
                RdpSessionBridge.IsConnected = false;
                RdpSessionBridge.ConnectedProfile = null;
                _session.Dispose();
                _session = null;
                RdpSessionBridge.ActiveSession = null;
                RdpSessionBridge.SessionStateChanged?.Invoke();
                MainActivity.Instance?.OnSessionEnded();
                _config?.ClearSecrets();
                _config = null;
            }
        }
        else
        {
            _config?.ClearSecrets();
            _config = null;
        }

        _arrowCursorBitmap?.Recycle();
        _arrowCursorBitmap = null;
        _ibeamCursorBitmap?.Recycle();
        _ibeamCursorBitmap = null;
        lock (_renderLock)
        {
            _frameBitmap?.Recycle();
            _frameBitmap = null;
            _pixelBuffer?.Dispose();
            _pixelBuffer = null;
            _pixelBufferAddress = IntPtr.Zero;
            _pixelBufferBytes = 0;
        }
        base.OnDestroy();
    }

    private class InsetListener : Java.Lang.Object, IOnApplyWindowInsetsListener
    {
        private readonly RdpSessionActivity _act;
        public InsetListener(RdpSessionActivity act) => _act = act;

        public WindowInsetsCompat? OnApplyWindowInsets(View? v, WindowInsetsCompat? insets)
        {
            if (insets != null)
            {
                var imeInsets = insets.GetInsets(WindowInsetsCompat.Type.Ime());
                bool isImeVisible = insets.IsVisible(WindowInsetsCompat.Type.Ime());
                _act.OnImeInsetsChanged(imeInsets?.Bottom ?? 0, isImeVisible);
            }
            return insets;
        }
    }

    private class ScaleListener : ScaleGestureDetector.SimpleOnScaleGestureListener
    {
        private readonly RdpSessionActivity _act;
        public ScaleListener(RdpSessionActivity act) => _act = act;

        public override bool OnScaleBegin(ScaleGestureDetector detector)
        {
            _act._isScaling = true;
            _act._gestureDidScale = true;
            return true;
        }

        public override bool OnScale(ScaleGestureDetector detector)
        {
            float factor = detector.ScaleFactor;
            if (factor <= 0 || float.IsNaN(factor) || float.IsInfinity(factor)) return true;

            float oldScale = _act._scale;
            float newScale = Math.Clamp(oldScale * factor, 1.0f, 5.0f);
            if (Math.Abs(newScale - oldScale) < 0.001f) return true;

            float focusX = detector.FocusX;
            float focusY = detector.FocusY;
            float scaleRatio = newScale / oldScale;

            float screenCenterX = _act._screenWidth / 2f;
            int visibleH = _act.VisibleHeight();
            float screenCenterY = visibleH / 2f;

            _act._panX = (focusX - screenCenterX) - scaleRatio * (focusX - screenCenterX - _act._panX);
            _act._panY = (focusY - screenCenterY) - scaleRatio * (focusY - screenCenterY - _act._panY);
            _act._scale = newScale;

            _act.CalculateViewportBounds(out float maxPanX, out float maxPanY);
            _act._panX = Math.Clamp(_act._panX, -maxPanX, maxPanX);
            _act._panY = Math.Clamp(_act._panY, -maxPanY, maxPanY);

            _act.RedrawCurrentFrame();
            _act.UpdateCursorPosition();
            return true;
        }

        public override void OnScaleEnd(ScaleGestureDetector detector)
        {
            _act._isScaling = false;
        }
    }

    private class CustomTouchListener : Java.Lang.Object, View.IOnTouchListener
    {
        private readonly Func<View?, MotionEvent, bool> _handler;
        public CustomTouchListener(Func<View?, MotionEvent, bool> handler) => _handler = handler;
        public bool OnTouch(View? v, MotionEvent? e) => e != null && _handler(v, e);
    }
}
