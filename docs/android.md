# Android app

Part of the RDP Vault developer docs. Start at [README.md](README.md).

## Android

```text
Storage: vault.rdpv in Context.FilesDir (destroyed on uninstall -> an amber "exists only on this phone"
  strip until exported). allowBackup=false + data_extraction_rules.xml (domain spelled `sharedpref`)
  block cloud / device-transfer backup. AppPrefs holds only non-secret state (screenshot opt-out,
  pre-flight toggle, backup bookkeeping, gesture guide seen, toolbar offset, auto-keyboard, pending
  certificate pins, update-check toggle / last check / skipped version / last seen version).
Updates (Views\MainView.Updates.cs): when the unlocked list is shown, at most one check per 24 h
  (persisted in AppPrefs) if "Check for updates automatically" is on (Settings > App Updates, default on).
  Same UpdateChecker rules as Windows with RDPVault.apk. BannerUpdate -> OverlayUpdate (notes, Download
  and install, Share a backup first, Skip this version, Later) with the warning to install over the app
  and never uninstall first. "Download and install" uses UpdateChecker.DownloadVerifiedAsync into
  CacheDir/update (progress bar, Cancel = pause/resume, publisher signature + SHA-256; the download keeps
  running if the vault locks, and closing the same overlay in its "What's new" mode never cancels it),
  then hands the APK to the system installer only while the app is in the foreground, unlocked and the
  update overlay is open (otherwise a toast + "downloaded, tap Details" banner), via the FileProvider
  (cache-path update/) and ACTION_VIEW; if
  CanRequestPackageInstalls() is false it opens ACTION_MANAGE_UNKNOWN_APP_SOURCES first
  (REQUEST_INSTALL_PACKAGES). Android's installer still asks, enforces the signing lineage and refuses
  lower versionCodes. Old downloads (<= running version) are deleted on start. After an upgrade the
  first unlocked list shows the bundled "What's new" for every version after the last seen one
  (skipped for vaults with no profiles).
Hardware seal (AndroidHardwareKeyStore): AES-256-GCM key in Keystore / StrongBox with
  SetUserAuthenticationRequired(true), validity -1 (every use, strong biometric only),
  SetInvalidatedByBiometricEnrollment(true), randomized encryption. EVERY seal / unseal goes through
  BiometricPrompt.CryptoObject and uses the Cipher the prompt authorised. Adding a fingerprint/face or
  removing the screen lock DESTROYS the seal by design; the app detects it (IsKeyInvalidated, Java
  exception class names unpacked via GetExceptionDetails), purges the alias and asks consent
  (OverlayRepairBiometrics) before re-sealing after a password unlock. Keys from builds that did not
  invalidate are re-sealed after the next unlock (old key deleted only after the new seal is saved).
Unlock & lock: password (UnlockThrottle, same curve as Windows), biometric, Recovery Code (resets the
  password, issues a new code, deletes stale aliases). Every vault write goes through ONE async writer
  (MainView._vaultWriter, SemaphoreSlim): profile save/delete, settings, sign-in and certificate-pin
  persistence enter it, change the payload on the UI thread and write on the thread pool, so a UI change can
  never race a KDF save and the UI thread never waits on SaveLock. KDF-heavy saves (password change, recovery reset,
  Recovery Code regenerate) run on the thread pool (RunVaultSaveAsync); a LockVault during one detaches
  key + payload and wipes them when it finishes (_lockGeneration stops re-population). Lock policy is
  APP-wide: MainActivity and RdpSessionActivity report OnStart/OnStop (MainActivity.NotifyActivityStarted /
  NotifyActivityStopped), so moving between the vault and the app's own session never counts as leaving.
  When the last activity stops (Home, another app, screen off) the vault locks if LockImmediatelyOnBackground
  or a session is active; not while the connect overlay runs (IsConnecting); during BeginExternalActivity
  (pickers, share sheet, settings, the session sign-in prompt; 120 s) the lock is deferred to the end of
  that window and runs then if the app is still in the background. On return, background time >= LockMinutes locks. Auto-lock: MainView
  10 s timer, suspended only while the app is in the background, fed by vault input and by session input
  (OnUserInteraction, generic motion, IME) via MainActivity.ReportUserActivity. Session lock gate:
  RdpSessionActivity shows the desktop only while MainActivity.IsVaultUnlockedForSession; otherwise an
  opaque "Session locked" cover blocks touch, keys, mouse and IME (the connection keeps running).
  LockVault / SwitchToUnlocked call RdpSessionActivity.OnVaultLockStateChanged. Returning to a locked
  session from the background opens the vault's unlock once per return (ForegroundGeneration; Back on the
  lock screen then leaves the cover with an Unlock button, no ping-pong); after unlock the session
  resumes. The fingerprint prompt (RequestBiometricPrompt) runs only while the vault screen is in front
  and one at a time (_biometricInFlight); requested in the background it waits for OnAppResumed. The
  notification's Resume action is consumed in OnNewIntent (handled once); HandleResumeRemoteDesktopIntent
  never resumes a session before the vault screen exists. A re-attached MainView with an open vault
  locks (CheckInitialVaultState). Android auto-lock reads and writes VaultSettings.LockMinutesAndroid only
  (ResolveAndroidLockMinutes falls back to the shared LockMinutes for older vaults), so the phone and PC
  never change each other's auto-lock. Unlisted values are shown as "Custom (N minutes)" and saved back
  unchanged; DefaultUseMultiMon is never rewritten.
Settings screen order: Auto-lock, Fingerprint, Connections, Display, Updates, Backup (share / save to file),
  Screen privacy, then a red DANGER ZONE card (Restore backup, new Recovery Code, change password).
  Changing the master password keeps the Recovery Code (same as Windows) and turns fingerprint unlock off;
  every password field has a visible caption (no placeholder-only labels). The editor's name is optional (empty =
  host) and "Duplicate" (editing only, no unsaved edits) turns the editor into a new connection with the same
  settings, " (copy)" and no password.

Screen privacy: FLAG_SECURE on by default (blank recents thumbnail, no screenshots); opt-out in Settings.
Clipboard: stored passwords NEVER touch the clipboard. Recovery Code copies are flagged IS_SENSITIVE
  (API 33+) and wiped on resume after expiry (ClearPrimaryClip).
  Session clipboard redirection (text only on Android, see FreeRDP session > Clipboard) follows
  RdpProfile.ResolveAllowClipboard (profile override ->
  VaultSettings.DefaultAllowClipboard). EVERY NEW VAULT (Android first-run AND Windows CreateVaultFlowAsync)
  writes DefaultAllowClipboard = false, i.e. OFF by default on both platforms. The property default stays
  true only so vaults created by older Windows builds (no explicit value) keep what they had until the
  user changes it in Settings. Both Settings screens show and edit the same vault-wide value.
Passwords are never revealed: every password field is permanently masked and has no eye toggle (the
  hidden toggle buttons were removed entirely); no view / copy / share / log of a stored password anywhere. To change one, type a new
  one in the profile editor. WHY: every viewing surface is another leak path (shoulder, screenshot,
  recorder, clipboard monitor, keyboard history).
Vault UI (MainView): first-run wizard (create or restore a backup), lock screen, connection cards (tap a
  card or Connect; taps start on Avalonia Tapped so scrolling never connects), editor (essentials
  visible, "Advanced options" collapsed; one Save/Cancel at the top plus bottom Save/Cancel; unsaved-edit
  guard; WOL / knock panels expand when enabled), Settings, backup: Share (FileProvider
  com.rdpvault.app.fileprovider, cache-path "share" only, stale copies deleted), Save to file (records success after closing the stream), Restore
  (uses the writer queue through lock, ignores cancelled verification results, verifies the backup's own password, test-opens it and shows how many connections will be replaced;
  from the LOCK SCREEN the phone vault cannot be counted, so the confirmation says it will replace the
  locked vault of unknown size and suggests unlocking + Save to file first - it never shows "0").
  Switching to another computer during a session asks first (OverlayConfirmSwitchSession).
Connect: builds RdpSessionConfig (RdpLauncher) and hands it over in memory (RdpSessionBridge; password as
  char[] wiped by ClearSecrets when the session is discarded, reused by Retry / auto-reconnect). WOL ->
  knock -> optional pre-flight TCP probe (gateway-aware; 3 tries when knocking; plain-language WAN vs LAN
  failure text; [Send WOL] only on Wi-Fi/Ethernet, [Check again], [Connect anyway]). Screen kept awake
  (KeepScreenOn + 120 s WakeLock) during the whole connect. Failures keep OverlayLaunch as CONNECTION
  FAILED (Retry / Close).
FreeRDP session (NativeFreeRdp.cs / RdpSessionActivity.cs):
  - Libraries preloaded in dependency order (crypto, ssl, winpr2, freerdp2, freerdp-client2). Settings
    are written by name AND by dynamic key; port set explicitly; +auto-reconnect,
    /auto-reconnect-max-retries:5; dynamic resolution (MS-RDPEDISP) OFF so the host desktop is never
    resized; +clipboard / -clipboard from ResolveAllowClipboard (see Clipboard above);
    /cert:ignore only when SuppressCertWarnings (on Android: by default, see Certificates). Also /gfx,
    +fonts, /network:auto plus SupportGraphicsPipeline, AllowFontSmoothing, NetworkAutoDetect,
    ConnectionType 7 (auto): graphics pipeline (progressive / RemoteFX), smoothed text, link-speed
    detection. ChannelConnected (WinPR PubSub on context->pubSub, slot 18) hands the RDPGFX channel to
    gdi_graphics_pipeline_init (FreeRdpSession.Channels.cs), so GFX output reaches the same BeginPaint /
    EndPaint hooks.
  - Native lifetime: the session thread OWNS the FreeRDP instance. Other threads may only call
    freerdp_abort_connect (Disconnect/Dispose) and input / redraw / clipboard-announce calls, all under
    FreeRdpSession._nativeGate with an alive flag; the session thread alone calls freerdp_disconnect and frees
    gdi / context / instance (CleanupNative, which clears the clipboard channel first). Never call
    freerdp_disconnect or free from the UI thread (use-after-free -> SIGSEGV).
  - Password: copied from char[] into a native UTF-8 buffer, set as FreeRDP_Password, buffer zeroed and
    freed. No saved password -> OnAuthenticate asks via CredentialPrompt (2-minute timeout; typed
    password is session-only and cleared after a sign-in failure).
  - Certificates: NO certificate pop-ups by default (product decision 2026-12-01: pure annoyance for
    this app). Android ignores the vault-wide SuppressCertWarnings (that is the Windows default) and uses
    the profile override, else AppPrefs.KeyVerifyCertificates (Settings > "Ask me to verify remote
    certificates", default OFF -> /cert:ignore + IgnoreCertificate). Turned on (globally or per
    connection), the pinning below applies. Trade-off accepted: with checking off, a man-in-the-middle
    on the network path is not detected (security-and-regressions.md).
    With checking on: SHA-256 fingerprint pinned in RdpProfile.AndroidCertFingerprint (target PC) and, behind
    an RD Gateway, AndroidGatewayCertFingerprint (the gateway's TLS certificate, recognised by
    FreeRdpSession.IsGatewayCertificate: callback host = gateway host). Each is compared with its own pin.
    Pins trusted while locked are staged under the profile id (gateway: id + "|gw"). First use prompts,
    a changed fingerprint warns, unanswered for 2 min = rejected and explained; SuppressCertWarnings
    accepts for the session. A gateway profile pinned by an older build may warn once after upgrade.
  - Rendering: OnBeginPaint clears the GDI invalid region; OnEndPaint raises FramebufferUpdated with the
    changed rectangle; the activity copies changed rows native-to-native into a reused direct ByteBuffer
    under _renderLock and repaints only that rectangle (TextureView.LockCanvas(dirty)). TextureView (not
    SurfaceView: its buffer stayed portrait after rotation). Rotation / resize keep zoom and centre.
  - Reconnect: ErrorInfo 0 (network drop) -> freerdp_reconnect up to 5 times, 3 s apart, "Reconnecting
    (n of 5)"; before each attempt it waits up to 2 min for a network (ConnectivityManager, INTERNET
    capability; "No network. Waiting for Wi-Fi or mobile data..."), so offline time does not use up the
    attempts. A drop within 30 s of reconnecting counts against the same budget. The connecting /
    reconnecting panel has its own dark backdrop and a Cancel button (= Stop). Failure / closed dialogs
    map FreeRDP ERRCONNECT_* (0x00020000|code) and ERRINFO_* codes to plain language; raw text behind
    "Details"; buttons Retry / Reconnect / Back to Vault. A sign-in failure never offers Retry with the
    same password (account lockout): it offers "Enter password", which clears the session password and
    asks through the sign-in prompt.
  - Sign-in prompt (no saved password, or after a sign-in failure): user name + password, 2 min timeout,
    BeginExternalActivity grace (password managers), optional "Save password in this connection" (off by
    default): after the PC accepts it, MainActivity.PersistProfileSignIn -> MainView.PersistProfileSignIn
    saves user + password into the vault (never elsewhere); the hint reports the real outcome (not saved
    when the vault is locked).
  - RD Gateway: GatewayUseSameCredentials + GatewayUsername / Domain / Password = the connection's own
    account; GatewayAuthenticate (freerdp slot 56) = the same Authenticate callback, so a gateway that
    needs an unsaved password asks through the sign-in prompt.
  - Clipboard (text only, CF_UNICODETEXT, both directions) when ResolveAllowClipboard is on: CLIPRDR
    client context wired in FreeRdpSession.Channels.cs after a runtime layout check (rdpcontext back-link
    at slot 23 must equal the session context, client functions present; otherwise the clipboard stays
    off for that session). PC -> phone writes ClipData flagged IS_SENSITIVE (API 33+); phone -> PC
    announces on copy and when the session regains focus (Android lets only the focused app read the
    clipboard). Nothing moves while the session is locked. Max 1,000,000 characters.
  - Screen: KeepScreenOn only while the session is visible and unlocked; the lock cover clears it so the
    phone's own screen timeout / keyguard apply.
  - Input: Trackpad (default; tap = left, two-finger tap = right (10dp slop), double-tap-hold = drag,
    pointer speed divided by fit x zoom, acceleration 1.0/1.3/1.8) or Direct Touch (press deferred until
    lift or a >14px slide; second finger cancels; double tap within 400 ms/24dp reuses the point).
    Pinch zoom 1-5x; two-finger vertical drag = wheel (1 notch / 28dp, max 3 per event; zoomed in it pans
    first); edge auto-pan 36dp zone, 1.5-12dp per frame, no zoom multiplier. Physical mouse buttons /
    wheel and physical keys (real scancodes) forwarded 1:1.
  - Toolbar: auto-collapses after 4.5 s to a 72x48dp handle draggable sideways (offset as a fraction of
    screen width in AppPrefs.KeySessionToolbarOffset);
    stays open while right-click is armed ("Tap = Left" / "Tap = Right ●", amber R badge); compact
    labels below 640dp; every pill and the handle ("Show toolbar") have a long-press TooltipText. Keys bar (48dp, docks above the IME): Esc, Tab, Ctrl, Alt, Shift, Win,
    Ctrl+Alt+Del, arrows, Del, Home, End, PgUp, PgDn, Fn ▸ (F1-F12), Auto ⌨, Release, Hide; modifiers
    show "Ctrl •" (next key) / "Ctrl 🔒" (locked). Soft keyboard: hidden EditText VisiblePassword |
    NoSuggestions, NoExtractUi | NoFullscreen; composing text diffed live; Ctrl/Alt/Win + letter sent as
    scancodes. Auto-opening the keyboard on an I-beam is OPT-IN (default off: the I-beam also shows over
    plain text). The keyboard / keys bar never shrink the desktop (they only limit panning).
  - Window: edge-to-edge immersive (SetDecorFitsSystemWindows false), NOT windowFullscreen (that
    disabled adjustResize, so API 28-29 never reported the IME height; IME height now comes from insets). Dedicated task (TaskAffinity com.rdpvault.app.rdpsession, SingleTask);
    Home / recents never drop the connection; Back asks Disconnect / Keep Connected; the toolbar's
    "⌂ Vault" pill opens the vault keeping the session (ShowVaultKeepingSession).
  - RdpSessionService: foreground service (connectedDevice; CHANGE_WIFI_MULTICAST_STATE also satisfies
    the API 34 type requirement) started only on Connected; notification Disconnect calls
    MarkExplicitDisconnect first. POST_NOTIFICATIONS requested on API 33+.
Host-side tips (optional, on the remote PC; documented for users in README):
  - IgnoreClientDesktopScaleFactor=1 under HKLM\SYSTEM\CurrentControlSet\Control\Terminal Server\WinStations
    (and \RDP-Tcp) keeps a phone's 225% DPI request from rescaling the desktop.
  - HKCU\Control Panel\Desktop\RestorePreviousStateRecalcBehavior=0 keeps window positions per monitor
    layout; policy MaxXResolution / MaxYResolution (HKLM\SOFTWARE\Policies\Microsoft\Windows NT\
    Terminal Services) caps the session size a client may request.
```
