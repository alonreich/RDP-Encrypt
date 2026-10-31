# RDP Vault Android Companion Architecture

> **Revision 2.0.0 (October 2026 — Embedded FreeRDP Engine Migration).** Section 7 at the
> end of this document is the current, authoritative description of the Android client architecture.
> External intent handoff (rdp://), Microsoft Remote Desktop dependencies, and the
> RdpAutoTypeService accessibility subsystem have been completely superseded and purged.
> RDP Vault for Android embeds a native FreeRDP engine directly. Where sections 1–6
> describe external handoff or accessibility auto-typing, section 7 supersedes them.

## 1. Executive Summary
RDP Vault Android is a parallel distribution branch providing zero-compromise encrypted remote desktop capabilities on mobile devices. It shares the identical cryptographic core, in-memory credential protection, and JSON vault structure (`vault.rdpv`) as the Windows desktop version.

---

## 2. Key Architecture Pillars

### 2.1 Hardware Security Root of Trust (Mobile TPM Equivalent)
- **Technology**: Android Keystore with StrongBox Keymaster.
- **Hardware Layer**: Runs inside the device's dedicated Hardware Security Module (HSM / Secure Element) on supported devices (Pixel, Samsung Knox), falling back gracefully to the ARM TrustZone Trusted Execution Environment (TEE).
- **Authentication**: Requires Class 3 Strong Biometrics (Fingerprint or 3D Face Unlock) via `BiometricPrompt.CryptoObject`.
  > **CORRECTION (see 5.2):** this was aspirational, not true, in 1.1.0 - the wrap key was generated without `SetUserAuthenticationRequired(true)` and `BiometricPrompt` was never handed a `CryptoObject`. It became true in 1.2.0.
- **Compromise Resistance**: Even if the Android OS is rooted, dumped, or compromised, hardware-bound master keys cannot be exported from the secure element.

### 2.2 Screen Rotation & Session Continuity (Zero Mid-Session Re-Authentication)
- **Problem Solved**: Standard Android apps recreate the `Activity` on orientation flip, destroying in-memory keys and prompting for biometrics mid-session.
- **Solution**:
  1. `AndroidManifest.xml` declares:
     `android:configChanges="orientation|screenSize|screenLayout|smallestScreenSize|uiMode|density"`
     Orientation changes are handled in-place via `OnConfigurationChanged` without destroying the activity.
  2. Session metadata and active connection state reside inside a dedicated Android `ForegroundService` (`RdpSessionService`) bound to the in-process native FreeRDP session.
  3. The activity (`RdpSessionActivity`) acts as an immersive viewport with hardware-accelerated `TextureView` rendering. When flipped from portrait to landscape, sensor orientation is handled in-place without activity destruction or session disconnect.
  4. Auto-lock timers are suspended while a foreground session is active.

### 2.3 Embedded Native FreeRDP Engine & In-Memory Credential Streaming
- **Architecture**: In version 2.0.0, external intent handoffs (`rdp://`), Microsoft Remote Desktop dependencies, and accessibility service auto-typing were purged. Connections run in-process via embedded native FreeRDP C/C++ libraries (`libfreerdp.so`, `libwinpr.so`, etc.).
- **Zero Clipboard Exposure**: Passwords stream directly in-memory from `VaultMemoryGuard` to native FreeRDP NLA structures and managed buffers are zeroed immediately (`Array.Clear`). Clipboard redirection is disabled by default (`redirectclipboard = 0`).
- **Host Layout Protection**: Native 1:1 display dimensions are locked with dynamic desktop resizing disabled (`dynamic resolution = 0`), preventing remote window reorganization and icon scrambling.
- **Certificate Pinning**: Automatic certificate fingerprint verification and suppression of untrusted cert warning dialogs.
- **Network Resilience**: Pre-connect Wake-on-LAN (broadcast and unicast) followed by stealth TCP/HTTP port knocking to dynamically whitelist client IP on firewalls.

### 2.4 Vault Interchangeability
- The Android app directly opens, imports, and updates the exact same `vault.rdpv` file used on Windows.
- Android seals register hardware-bound entries in the `Seals` list, allowing identical vaults to move seamlessly between PC and phone.

---

## 3. Project Map & Build Pipeline

```
RDP_Encrypt\
├── RDPVault.Core\                (Shared .NET 9 BCL library linking core components)
│   ├── RDPVault.Core.csproj
│   ├── AppPaths.cs               (linked)
│   ├── Crypto.cs                 (linked)
│   ├── Models.cs                 (linked)
│   ├── RecoveryKeyGenerator.cs   (linked)
│   ├── ConnectionEndpoint.cs     (linked)
│   ├── IcmpKnock.cs              (linked)
│   ├── VaultValidation.cs        (linked)
│   ├── UnlockThrottle.cs         (linked)
│   └── SecurityEnforcer.cs       (linked)
├── RDPVault\                     (Windows Desktop App — compiled\RDPVault.exe)
├── RDPVault.Android\             (Android Companion App — compiled\RDPVault.apk)
│   ├── AndroidManifest.xml
│   ├── MainActivity.cs
│   ├── App.axaml / .cs
│   ├── Directory.Build.targets
│   ├── RDPVault.Android.csproj
│   ├── keystore.jks
│   ├── Activities\
│   │   └── RdpSessionActivity.cs (Immersive TextureView rendering, trackpad, touch, keys bar)
│   ├── Rdp\
│   │   ├── NativeFreeRdp.cs      (FreeRDP P/Invoke declarations & GDI callbacks)
│   │   ├── RdpSessionBridge.cs   (In-memory credential bridge & zero-wiping)
│   │   ├── FreeRdpClient.cs      (Protocol constants and helpers)
│   │   └── RdpLauncher.cs        (Session launcher passing secure memory)
│   ├── Platform\
│   │   ├── AppPrefs.cs           (SharedPreferences persistence & setting keys)
│   │   └── AppLog.cs             (Rolling diagnostic in-memory log)
│   ├── lib\                      (Native FreeRDP C/C++ shared libraries: arm64-v8a, x86_64)
│   ├── Resources\
│   │   ├── values\styles.xml, strings.xml
│   │   ├── drawable\, mipmap-*\
│   │   └── xml\data_extraction_rules.xml, file_paths.xml
│   ├── Security\
│   │   └── AndroidHardwareKeyStore.cs (StrongBox HSM / TrustZone AES-GCM wrap keys)
│   ├── Services\
│   │   └── RdpSessionService.cs  (Bound ForegroundService tracking FreeRDP session)
│   └── Views\
│       ├── MainView.axaml
│       └── MainView.axaml.cs
├── build.cmd                     (Builds & publishes Windows RDPVault.exe)
├── build-apk.cmd                 (Builds & publishes Android RDPVault.apk)
└── dev_build.cmd                 (Offline local development build script)
```

### Local Build Requirements
To compile the APK locally:
1. Run `dotnet workload install android`
2. Run `.\build-apk.cmd`

---

## 4. UI/UX & Technical Hardening (September 2026 Release)

### 4.1 UI/UX Critical Improvements
1. **52-Character Crockford-Base32 Recovery Code**: Emergency recovery displays and unlock inputs use the full 52-character Crockford-Base32 format (`RecoveryCode.Normalize` / `RecoveryCode.Format`), resolving earlier 24-character truncation failures.
2. **Unsaved Profile Discard Protection**: Back button and Cancel triggers prompt `OverlayConfirmDiscardProfile` whenever unsaved edits exist in the connection editor.
3. **RD Gateway Configuration & Handoff**: `TxtProfileGateway` is labeled "RD GATEWAY SERVER (OPTIONAL)" and passes `gatewayhostname`, `gatewayusagemethod=1`, and `gatewayprofileusagemethod=1` in the launch intent.
4. **Dedicated Status/Notice Feedback**: Emerald `TxtLockNotice` (`#2FBF71`) is separated from red `TxtLockError` (`#E83030`) on the lock screen.
5. **Primary Accent Unlock CTA**: Prominent `#005FB8` styling on `BtnUnlock`.
6. **Safe-Area Notch / Status Bar Margins**: 52-56px top padding across all views guarantees zero camera punch-hole occlusion.
7. **Active Remote Session Banner Redesign**: Vertical card layout with equal-width Resume/End action buttons. *(The "✕ Dismiss" control was removed again in 1.2.0 - see 5.3.)*
8. **In-Place Vault Restore Confirmation**: `OverlayConfirmRestoreVault` safeguards against accidental vault overwrites during backup imports, and files standardize on `.rdpv`.
9. **Collapsible Wake-on-LAN**: `PnlWolDetails` expands only when WOL is enabled, and enforces MAC address normalization via `MacAddressHelper.TryNormalizeMac`.
10. **Configurable Auto-Lock**: `CmbSettingsAutoLock` dropdown provides 1, 5, 15, 30, 60 minutes, or Never timeouts.

### 4.2 Architectural Findings Resolved
- **Finding A (Native FreeRDP Cleanup)**: Obsolete native FreeRDP P/Invoke stubs and dead `PanelSession` removed.
- **Finding B (Sensitive Clipboard & Resume Auto-Wipe)**: Copied passwords and recovery keys are flagged with `android.content.extra.IS_SENSITIVE` on Android 13+ and automatically purged via `CheckAndWipeExpiredClipboard()` on app resume.
- **Finding C (Foreground Service & Android 14+ Permissions)**: Service declared as `connectedDevice` with `POST_NOTIFICATIONS` runtime permission request.
- **Finding D (Intent Handoff Parameter Integrity)**: Parameterized `rdp://` URI handoff with fallback to Google Play Store.
- **Finding E (Search Debounce & Status Feedback)**: 150ms debounce on search queries with distinct feedback for empty vault vs no matching query.

---

## 5. September 2026 Audit — Release 1.2.0 (supersedes contradicting statements above)

> Where this section disagrees with sections 1–4, **this section is correct**. Sections 2.1
> and 2.2 in particular described intent rather than shipped behaviour; see 5.2 and 5.4.
> The authoritative, numbered record lives in `project_structure.txt` **SECTION 19**.

### 5.1 Stored remote passwords are deliberately unviewable outside the profile editor

**This is a product decision, not an oversight. Do not "fix" it.**

- A connection password can be entered and changed **only while editing that connection**
  (`PanelProfileEditor`). It is never revealed: since 2026-10-31 every password field,
  including this one, stays permanently masked (`SetupPasswordToggle` hides all eye toggles;
  `project_structure.txt` SECTIONS 33.B.2 and 34).
- Nowhere else may a stored password be shown, copied, exported, logged or placed on the
  clipboard — not on connection cards, not in the launch overlay, not in Settings, not in a
  notification, not in logcat. There is no "copy password" control anywhere in the app.
- The only automated path out of the vault is `RdpAutoTypeService`, which holds the
  credential in volatile memory for at most 45 seconds and wipes it on injection.

Rationale: once a password is set there is no routine reason to look at it, and every
viewing surface is another place it can leak — a shoulder, a screenshot, a screen recorder,
a clipboard monitor, a keyboard history cache. The password therefore never surfaces on
screen at all; to change it, type a new one in the profile editor.

Accepted consequence: when Auto-Type cannot find Remote Desktop's password field, the user
must open **Edit** on that connection, read the password there, and type it. The launch
overlay and the Auto-Type failure notification now say exactly that.

### 5.2 Biometrics are now cryptographically binding (was decorative)

`AndroidHardwareKeyStore.GenerateHardwareKey()` previously accepted a `requireBiometrics`
parameter **and ignored it**: it never called `SetUserAuthenticationRequired(true)`, and
`BiometricPrompt` was shown as an unrelated event before a Cipher was obtained separately.
The master key could be unsealed with no biometric at all, which made every claim in §2.1
false in code.

Now:

- Keys are created with `SetUserAuthenticationRequired(true)`,
  `SetUserAuthenticationValidityDurationSeconds(-1)` (authorise **every** use, strong
  biometric only) and `SetInvalidatedByBiometricEnrollment(true)`.
- Every seal and unseal runs through `BiometricPrompt.CryptoObject`;
  `EnrollAndSealAsync()` / `AuthenticateAndUnsealAsync()` are the only supported entry
  points, and the Cipher that performs `DoFinal` is the one the Keymaster released for that
  authorisation.
- Enrolling a new fingerprint now **destroys** the seal by design rather than silently
  extending vault access to the new finger. The app detects that state and asks the user
  whether to rebuild it (`OverlayRepairBiometrics`) — it never repairs silently.

### 5.3 The app never claims to own the remote session

Android sandboxing forbids one app disconnecting another app's session. Accordingly:

- The banner reads **"HANDED OFF TO REMOTE DESKTOP"**, never "connected".
- "End Session" opens an explainer offering *Open Remote Desktop and disconnect there* or
  *Just stop tracking it here*; the notification action is "Stop tracking".
- `RdpSessionService` TCP-probes the target every 20s and reports **"not responding"** in
  the notification and the banner (which turns red) — a reachability fact, not a claim about
  the RDP session itself.
- The `✕ Dismiss` control is gone: while a hand-off is tracked, the banner stays, so there is
  always a one-tap route back.

### 5.4 No RDP protocol stack exists in this app

§2.2 claimed the `ForegroundService` hosts "the active FreeRDP socket connection,
framebuffer, and memory-protected credentials". Untrue. RDP Vault for Android embeds **no**
RDP stack, no native library and no socket-level implementation. Every session is an Android
`rdp://` VIEW Intent handed to an external, user-installed client. `Rdp/FreeRdpClient.cs`
now declares no types at all; do not reintroduce P/Invoke bindings there.

### 5.5 Locking, privacy and network honesty

- **Real auto-lock**: a foreground idle timer (fed by tunnelled input events and
  `Activity.OnUserInteraction`) locks the vault while the app is open and untouched — the
  old timer only ever ran in the background. New vaults default to 1 minute plus
  "lock the instant the app leaves the screen". Never fires during a connect or while a
  hand-off is tracked; file pickers and the share sheet are exempted via
  `BeginExternalActivity()`.
- **FLAG_SECURE** blanks the app-switcher thumbnail and blocks screenshots and screen
  recording, with an explicit opt-out in Settings. `allowBackup=false` plus
  `data_extraction_rules.xml` forbid cloud backup and device-to-device transfer.
- **Pre-flight reachability**: a 1.5s TCP connect before hand-off, so an asleep PC is
  reported in plain words instead of Remote Desktop spinning into `0x204`. Offers
  *Send Wake-on-LAN* / *Check again* / *Connect anyway*.
- **Wake-on-LAN** targets the subnet-directed broadcast address on Wi-Fi (many OEM builds drop
  `255.255.255.255`) and unicast multi-port dispatch across cellular/WAN (see §6.2), with
  stealth port knocking sequenced first so the router's perimeter firewall accepts the packet.
- **Import validation**: candidate bytes are parsed as a `VaultFile` with a KDF salt and
  Wrap/Data blobs before anything overwrites a live vault. The old check was "longer than
  16 bytes".
- **Backup reminder**: `vault.rdpv` lives in `FilesDir`, which Android destroys on
  uninstall, so the connections list warns whenever the vault has changed since the last
  export. Settings leads with **Share backup** through a scoped `FileProvider`.
- **minSdkVersion 28** (Android 9). StrongBox, Class 3 `BiometricPrompt` and
  `ClearPrimaryClip` all require API 28; API 26–27 devices could previously install and hit
  degraded paths.

### 5.6 Interface corrections

| Was | Now |
|---|---|
| "Keep Native 1920x1080" regardless of the chosen resolution | Label and hint rewritten live from the actual selection, including Custom and "match phone screen" |
| Recovery-code caret jumped to position 52 on every keystroke | Caret preserved by counting significant (non-hyphen) characters, mirroring `RecoveryCode.Normalize` exactly |
| Auto-Type wall of text on every single connect | Asked once, with "Don't ask me again"; adb line removed from user-facing copy; re-armable from Settings |
| Host, port, user, WOL and resolution crammed into one ellipsised line | Wrapping chip row: resolution, ⚡ Wake-on-LAN, 🌐 RD Gateway, 🔑 password state |
| Duplicate Save/Cancel at top *and* bottom of the editor, over 400px of dead space | One Save and one Cancel in the sticky header; essentials visible, rest behind "▸ Advanced options"; form ends on Delete |
| Hardcoded 320px / 520px scroll jumps | `BringIntoView()` on focus — correct on any screen size or keyboard height |
| Clipboard was the only way to save a recovery code; Back skipped the confirmation | Save as file, Share as text, or copy; Back is trapped until the box is ticked |
| Opening Settings silently rewrote the user's scaling setting | `_suppressSettingsSave` guards population; settings are written only on real input |
| Fixed `Height="44"`, 10–11px labels | `MinHeight`, 12px floor, wrapping labels, `ConfigChanges.FontScale` |

### 5.7 Build status — built and verified (2026-09-22)

Built with .NET SDK 9.0.318 + android workload 35.0.105, JDK 21, Android SDK platform 35 /
build-tools 35.0.0. **0 errors, 0 C# warnings.** Avalonia XAML compiles, which proves all
178 named controls in `MainView.axaml` resolve against the code-behind. Every AndroidX
binding flagged as risky in the previous revision compiles as written.

Artifact: `compiled\RDPVault.apk`, 41 MiB, versionCode 2 / versionName 1.2.0,
SHA-256 `233d609d10ac3999ab48d3e73754a18de072c392724f21849108cb114ac7b3dc`.
apksigner reports v1 + v2 + v3 all valid, `zipalign -c 4` OK, ABIs arm64-v8a /
armeabi-v7a / x86_64. Merged manifest verified: minSdk 28, target 35, FileProvider
authority, `connectedDevice` foreground service type, accessibility service intent-filter,
`allowBackup=false`, and `configChanges` `0x40001F80` (including `fontScale`).

Three defects the build caught, all fixed and in the shipped APK:

| # | Fix |
|---|---|
| B1 | `CS0104` — `OperationCanceledException` was ambiguous between `Android.OS` and `System` in `RdpSessionService.cs` (the file has `using Android.OS;`). Now fully qualified. The only hard error in the revision. |
| B2 | `CS8602` — `NotificationManagerCompat.From()` is annotated nullable; `?.Notify` / `?.Cancel` in `RdpSessionService.cs` and `RdpAutoTypeService.cs`. |
| B3 | `data_extraction_rules.xml` used domain `shared_pref`; the correct Android spelling is **`sharedpref`**. aapt accepts the wrong one silently and it only misbehaves at runtime on API 31+. |

**Not published.** The build host has no linked GitHub account (403 on
`dev-user/RDP-Encrypt`), so the release asset must be uploaded from the dev machine:
`build-apk.cmd --publish`, or `gh release upload <tag> compiled\RDPVault.apk --clobber`.

### 5.8 Regressions to never reintroduce

1. A password reveal (anywhere, including the profile editor), copy, share or log.
2. `BiometricPrompt` without a `CryptoObject`, or a wrap key without
   `SetUserAuthenticationRequired(true)`.
3. Any string claiming RDP Vault connected, disconnected or ended a session it does not own.
4. Writing vault settings from a control handler during screen population.
5. Hardcoded pixel scroll offsets, fixed control `Height`, or a resolution label naming a
   resolution the user did not choose.
6. Re-arming the Auto-Type prompt on every connect with no way to opt out.
7. Removing `FLAG_SECURE` without an explicit user opt-out.
8. Overwriting `vault.rdpv` with bytes that have not been parsed as a `VaultFile`.

---

## 6. September 2026 Audit (Release 1.2.0 — Post-Audit Hardening)

Authoritative implementation details recorded in `project_structure.txt` **SECTIONS 22, 23 & 24**.

### 6.1 Stealth Port Knocking & Perimeter Firewall Inversion (`IcmpKnock.cs`)
- **Pipeline Inversion**: Port Knocking runs **first**, dynamically adding the mobile client source IP to the router's whitelist address list (e.g. MikroTik `action=add-src-to-address-list address-list=[REDACTED-LIST]`) before any Wake-on-LAN packets or RDP reachability probes are dispatched.
- **Stealth Drop Handling**: When firewalls follow address-list registration with an immediate `action=drop`, no TCP SYN-ACK is returned. `SendSocketSynKnockAsync` treats `OperationCanceledException` and `SocketException` as expected success.
- **Cellular Latency Tolerance**: Increased knock cancellation timeout to 2500ms to allow mobile baseband modems sufficient time for RRC radio state transitions (`RRC_IDLE` to `RRC_CONNECTED`).
- **Concurrent Dual-Stack Engine**: Concurrently dispatches an HTTP GET request via `HttpClient` (matching `curl -m 1 http://<host>:<port>`) and raw dual-stack TCP SYN attempts to handle carrier NAT64/CLAT translation seamlessly.

### 6.2 Full WAN / Cellular Wake-on-LAN (`MainView.axaml.cs` & `RdpLauncher.cs`)
- **Port Stripping**: Automatically removes port colons and brackets from `profile.Host` before DNS/IP resolution.
- **Multi-Port Dispatch**: Sends magic packets (6x `0xFF` + 16x MAC address) across WOL port 9, echo port 7, and custom RDP ports.
- **Unrestricted Mobile WOL**: Cellular data checks no longer abort WAN WOL magic packet delivery.

### 6.3 Accessibility Service Deprecation & Purge
> **SUPERSEDED IN 2.0.0 (see Section 7)**: RdpAutoTypeService, accessibility service configurations, and ADB rebind requirements were completely purged in release 2.0.0. All credential injection and session rendering are handled natively in-process by the embedded FreeRDP engine without elevated Android permissions.

---

## 7. Release 2.0.0 — Embedded FreeRDP Engine Architecture (October 2026)

Authoritative implementation details recorded in `project_structure.txt` **SECTION 30**.

### 7.1 Deprecation & Purge of External Handoff & Accessibility Auto-Type
- **Architectural Motivation**:
  - In version 1.2.0, RDP Vault dispatched external `rdp://` intents to Microsoft Remote Desktop / Windows App (`com.microsoft.rdc.androidx`) and used an Accessibility Service (`RdpAutoTypeService`) to type passwords into external text fields.
  - This required users on Android 13–15 to bypass "Restricted Settings" menus or issue ADB shell commands, and created fragility when external apps redesigned their login hierarchies.
- **2.0.0 Subsystem Replacement**:
  - Purged `RdpAutoTypeService.cs` and `accessibility_service_config.xml`.
  - Removed all accessibility queries, intent-filters, and permissions from `AndroidManifest.xml`.
  - Android APK installs completely unprivileged without triggering Restricted Settings or requiring ADB commands.

### 7.2 Native FreeRDP Engine Integration
- **Embedded C/C++ Shared Libraries**:
  - Packaged inside APK under `lib/arm64-v8a/` and `lib/x86_64/`:
    `libfreerdp.so`, `libfreerdp2.so`, `libfreerdp-client.so`, `libfreerdp-client2.so`, `libfreerdp-android.so`, `libwinpr.so`, `libwinpr2.so`, `libcrypto.so`, `libssl.so`, `libavcodec.so`, `libavutil.so`, `libswresample.so`, `libswscale.so`, and `libc++_shared.so`.
- **P/Invoke Bindings (`Rdp/NativeFreeRdp.cs`)**:
  - Implements managed P/Invoke signatures for FreeRDP context allocation, settings configuration, network I/O, session thread loop, and input injection.
- **In-Memory Credential Streaming (`Rdp/RdpSessionBridge.cs`)**:
  - Unwraps passwords from `VaultMemoryGuard` directly in RAM, sets `FreeRDP_Password` via native memory pointer, and immediately executes `Array.Clear()` to zero managed buffers.
  - Enforces `redirectclipboard = 0` (default deny) to prevent remote clipboard leakage.
  - Disables dynamic desktop resizing (`dynamic resolution = 0`) to safeguard Windows host desktop icon arrangements.

### 7.3 Immersive Session View & Touch Controls (`Activities/RdpSessionActivity.cs`)
- **Hardware-Accelerated Framebuffer Rendering**:
  - Double-buffered ARGB_8888 bitmap rendering onto native Android `TextureView`.
  - Matrix-based Pan and Pinch-to-Zoom engine for 1:1 desktop navigation.
- **Relative Virtual Trackpad**:
  - Cursor delta is divided by the effective zoom (`EffectiveScale()`), so speed is constant on screen at any zoom.
  - Tap = left click, two-finger tap / long press = right click, tap-then-slide = left drag.
- **Direct Touch Mode**:
  - Inverse-matrix coordinate mapping. The button press is deferred (`_directPressPending`) until the touch is a tap
    (click on lift) or a one-finger slide (drag); a second finger cancels it, so pinch / pan never click.
  - The button actually pressed is tracked (`_directPressButton`) and that same button is released.
- **Scrolling**:
  - Two-finger vertical drag accumulates into wheel notches (`AccumulateTwoFingerScroll`, ~28dp each, max 3 per event).
    Zoomed in, it pans first and the leftover at the viewport edge scrolls the page.
  - Edge auto-pan speed is capped (1.5-12dp per frame) and not multiplied by zoom.
- **Toolbar & hints**:
  - Collapses after 4.5s into a 72x48dp handle; dragging the handle sideways moves the toolbar (`AppPrefs.KeySessionToolbarOffset`).
  - Stays open while a right click is armed; Trackpad mode also shows an amber "R" badge on the cursor.
  - Status hints (`ShowHint`) appear under the toolbar instead of bottom toasts.
- **Soft Keyboard & Keys Bar**:
  - Hidden input uses `VisiblePassword | NoSuggestions` with `NoExtractUi | NoFullscreen`; `RdpInputConnection` also mirrors
    any composing text live (`SetComposingText` diff) so no keystroke is held back.
  - With Ctrl / Alt / Win latched, typed letters / digits are sent as scancodes (`SendTypedText`), so shortcuts work.
  - Keys bar order: Esc, Tab, Ctrl, Alt, Shift, Win, Ctrl+Alt+Del, arrows, Del, `Fn ▸` (F1–F12 folded), `Auto ⌨`, Release, Hide.
  - Auto-opening the keyboard on a text caret is opt-in (`AppPrefs.KeyAutoKeyboardOnText`, default off).
- **Physical keyboards**: non-virtual keyboard devices send real scancode down / up (`TryMapPhysicalKey`), including modifiers.
- **Session Continuity**:
  - Full sensor rotation (`ScreenOrientation.Sensor`), adapting seamlessly without dropping active sessions.
  - Bound `RdpSessionService` tracks connection status in foreground notification.


