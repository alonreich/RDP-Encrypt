# RDP Vault Android Companion Architecture

> **Current state: 2.0.x — embedded FreeRDP engine.** This document describes the Android app as it
> works today. Exact values, file map and the full regression list live in [android.md](android.md),
> [build-and-release.md](build-and-release.md), [connecting.md](connecting.md),
> [security-and-regressions.md](security-and-regressions.md) and the map in [README.md](README.md); if they
> disagree with this document, those modules and the code win. The 1.x design (hand-off to an external RDP app plus an Accessibility auto-typer) was removed in
> 2.0.0; see section 6 and git history.

## 1. Summary
RDP Vault for Android is a self-contained Remote Desktop client. It opens, edits and saves the same
encrypted `vault.rdpv` as the Windows app (shared `RDPVault.Core`), unlocks with a hardware-bound
biometric seal or the master password, and connects with an in-process native FreeRDP 2 engine. No
external RDP app, Accessibility Service, ADB command or "Restricted Settings" step is involved.

## 2. Architecture pillars

### 2.1 Hardware root of trust
- AES-256-GCM wrap key in Android Keystore / StrongBox (HSM where available, otherwise the TrustZone TEE).
- Created with `SetUserAuthenticationRequired(true)`, validity `-1` (every use, strong biometric only),
  `SetInvalidatedByBiometricEnrollment(true)`; every seal / unseal goes through
  `BiometricPrompt.CryptoObject` (Class 3 fingerprint / face). Details and rationale: section 4.2.

### 2.2 Rotation and session continuity
- `MainActivity` and `RdpSessionActivity` declare
  `ConfigurationChanges = Orientation | ScreenSize | ScreenLayout | SmallestScreenSize | UiMode | Density | FontScale`,
  so rotation and font-size changes are handled in place (`OnConfigurationChanged`) without recreating
  the activity or dropping the connection. The session screen uses `ScreenOrientation.Sensor`.
- The session runs in its own task (`RdpSessionActivity`, TaskAffinity `com.rdpvault.app.rdpsession`);
  `RdpSessionService` is a `connectedDevice` foreground service started once the session connects.
- The vault's idle timer pauses while the session screen is in front, and the vault locks as soon as it
  leaves the screen during a live session (`MainActivity.OnPause`); resuming needs biometric or password.

### 2.3 Embedded FreeRDP engine and credentials
- **Architecture**: In version 2.0.0, external intent handoffs (`rdp://`), Microsoft Remote Desktop dependencies, and accessibility service auto-typing were purged. Connections run in-process via embedded native FreeRDP C/C++ libraries (`libfreerdp.so`, `libwinpr.so`, etc.).
- **Zero Clipboard Exposure**: Passwords stream directly in-memory from `VaultMemoryGuard` to native FreeRDP NLA structures and managed buffers are zeroed immediately (`Array.Clear`). Clipboard redirection is off in every newly created vault (both platforms); the session follows `RdpProfile.ResolveAllowClipboard` (profile override, then the vault's `DefaultAllowClipboard`). Vaults created by older Windows versions keep `DefaultAllowClipboard = true` until changed in Settings.
- **Host layout protection**: dynamic resolution (MS-RDPEDISP) is off, so the host desktop is never
  resized or its icons rearranged; the phone shows a native-resolution, pannable canvas.
- **Certificates**: SHA-256 fingerprint pinned per profile; first use asks, a changed certificate warns.

### 2.4 Vault interchangeability
- The same `vault.rdpv` moves between PC and phone. Android hardware seals are added to the `Seals` list
  next to Windows Hello seals.

## 3. Project map and build

```
RDPVault.Android\
├── AndroidManifest.xml, MainActivity.cs, App.axaml(.cs), Directory.Build.targets, RDPVault.Android.csproj
├── Activities\RdpSessionActivity.cs   session UI: TextureView, trackpad / touch, keys bar, IME, dialogs
├── Rdp\NativeFreeRdp.cs               P/Invoke + FreeRdpSession (connect loop, callbacks, reconnect)
├── Rdp\RdpSessionBridge.cs            in-memory hand-off of the session config (password as char[])
├── Rdp\RdpLauncher.cs                 profile -> RdpSessionConfig -> RdpSessionActivity
├── Net\HostProbe.cs                   TCP reachability, LAN/WAN check, WOL-capable network
├── Platform\AppPrefs.cs, AppLog.cs    non-secret prefs; in-memory diagnostic log
├── Security\AndroidHardwareKeyStore.cs
├── Services\RdpSessionService.cs
├── Views\MainView.axaml(.cs)          vault UI
├── lib\arm64-v8a\, lib\x86_64\        FreeRDP 2, WinPR, OpenSSL, FFmpeg, libc++ (.so)
└── Resources\ values\, drawable\, xml\ (data_extraction_rules.xml, file_paths.xml), mipmap-*\
```

### Local build requirements
1. `dotnet workload install android`
2. Release signing keys in `..\Projects_Sensitive_Data\RDP_Encrypt\` (sibling of the project folder, outside it). `dev_build.cmd` and
   `build.cmd` load `signing-env.cmd` themselves; without it `dev_build.cmd` builds a debug-signed
   `compiled\RDPVault-debug.apk`.
3. `.\dev_build.cmd` -> `compiled\RDPVault.exe` + `compiled\RDPVault.apk` (local only; log in `logs\`)

Signing uses APK Signature Scheme v3 key rotation; see [build-and-release.md](build-and-release.md).

## 4. Product rules (deliberate — do not "fix")

### 4.1 Stored passwords are never shown
- A connection password can be typed and changed only in that connection's editor; every password field
  stays permanently masked (`SetupPasswordToggle` hides all eye toggles).
- Nowhere may a stored password be shown, copied, exported, logged or placed on the clipboard — not on
  cards, the launch overlay, Settings, a notification or logcat. There is no "copy password" control.
- The only path out of the vault is the embedded FreeRDP engine: the password is copied into FreeRDP's
  in-memory sign-in settings and the managed copy is zeroed.
- Why: once set there is no routine reason to look at a password, and every viewing surface is another
  leak path (a shoulder, a screenshot, a screen recorder, a clipboard monitor, a keyboard history cache).
  To change one, type a new one in the editor.

### 4.2 Biometrics are cryptographically binding
- The Cipher that performs `DoFinal` is the one the Keymaster released for that biometric authorisation
  (`EnrollAndSealAsync` / `AuthenticateAndUnsealAsync` are the only entry points).
- Enrolling a new fingerprint / face or removing the screen lock **destroys** the seal by design instead of
  silently extending vault access to the new finger. The app detects it and asks before rebuilding the
  seal (`OverlayRepairBiometrics`) — never silently.
- History: in 1.1.0 the biometric prompt was decorative (no `SetUserAuthenticationRequired`, no
  `CryptoObject`); fixed in 1.2.0. Never reintroduce either gap.

### 4.3 Locking, privacy and storage
- Foreground idle timer (input events + `Activity.OnUserInteraction`); new vaults default to 1 minute plus
  "lock when the app leaves the screen". Never fires during a connect; file pickers and the share sheet
  are exempt (`BeginExternalActivity()`).
- `FLAG_SECURE` blanks the app-switcher thumbnail and blocks screenshots / recording, with an explicit
  opt-out in Settings. `allowBackup=false` plus `data_extraction_rules.xml` (domain spelled `sharedpref`)
  forbid cloud backup and device transfer.
- `vault.rdpv` lives in `FilesDir`, which Android deletes on uninstall, so the list warns until the vault
  is exported; Settings leads with **Share backup** through a scoped `FileProvider`.
- Imports are parsed as a `VaultFile` (KDF salt, Wrap and Data blobs, 16 MB cap) before anything
  overwrites the live vault, and are written with the crash-safe atomic writer.
- minSdk 28 (Android 9): StrongBox, Class 3 `BiometricPrompt` and `ClearPrimaryClip` need API 28.

### 4.4 Interface rules that came from real defects
- Resolution labels and hints are rewritten from the actual selection (never "1920x1080" for something else).
- The recovery-code caret is preserved by counting significant characters (mirrors `RecoveryCode.Normalize`).
- Settings are written only on real input (`_suppressSettingsSave` guards screen population).
- Focused fields scroll into view with `BringIntoView()`; no hardcoded scroll offsets, no fixed control
  heights (`MinHeight`, 12px text floor, `ConfigChanges.FontScale`).
- The recovery-code screen cannot be left until "I saved it" is ticked; the code can be saved as a file,
  shared as text, or copied (flagged sensitive on API 33+, wiped on resume after expiry).

### 4.5 Regressions to never reintroduce
1. A password reveal (anywhere, including the editor), copy, share or log.
2. `BiometricPrompt` without a `CryptoObject`, or a wrap key without `SetUserAuthenticationRequired(true)`.
3. UI text claiming a connection succeeded or ended when it did not.
4. Writing vault settings from a control handler during screen population.
5. Hardcoded pixel scroll offsets, fixed control `Height`, or a resolution label naming a resolution the
   user did not choose.
6. Removing `FLAG_SECURE` without an explicit user opt-out.
7. Overwriting `vault.rdpv` with bytes that have not been parsed as a `VaultFile`.
8. Calling `ExpandTopBar()` from `ScheduleCollapseTimer()` / `CollapseTopBar()` (infinite recursion that
   froze the session in portrait; use `ShowTopBar()`).
Full list: [security-and-regressions.md](security-and-regressions.md).

## 5. Connecting

### 5.1 Pre-connect pipeline (`Views/MainView.axaml.cs`)
1. **Wake-on-LAN first** — wakes the PC. Magic packet (6x `0xFF` + 16x MAC) to the subnet-directed
   broadcast on Wi-Fi (many OEM builds drop `255.255.255.255`) and unicast to the host over WAN / cellular,
   on WOL port 9, echo port 7 and the RDP port; ports embedded in `profile.Host` are stripped first.
2. **Port knock second** — opens the firewall while the PC boots (`IcmpKnock.cs`): ICMP signature, or TCP
   SYN, plus an HTTP GET; 2500 ms deadline for cellular radio wake-up; a dropped / reset knock counts as
   success (firewalls add the source to a list, then drop).
3. **Reachability probe** (optional): 1.5 s TCP connect, up to 3 tries when knocking, gateway-aware; plain
   language for asleep / LAN-only PCs, with *Send Wake-on-LAN* / *Check again* / *Connect anyway*.
4. **Launch** `RdpSessionActivity` with the in-memory session config; the screen stays awake (KeepScreenOn
   + 120 s wake lock) for the whole connect.

### 5.2 Native FreeRDP engine
- **Embedded C/C++ Shared Libraries**:
  - Packaged inside APK under `lib/arm64-v8a/` and `lib/x86_64/`:
    `libfreerdp.so`, `libfreerdp2.so`, `libfreerdp-client.so`, `libfreerdp-client2.so`, `libfreerdp-android.so`, `libwinpr.so`, `libwinpr2.so`, `libcrypto.so`, `libssl.so`, `libavcodec.so`, `libavutil.so`, `libswresample.so`, `libswscale.so`, and `libc++_shared.so`.
- **P/Invoke Bindings (`Rdp/NativeFreeRdp.cs`)**: FreeRDP context allocation, settings, network I/O, the
  session loop, input, GDI callbacks and auto-reconnect. Struct offsets are hardcoded for FreeRDP 2 LP64
  (see [build-and-release.md](build-and-release.md) before touching them).
- **In-Memory Credential Streaming (`Rdp/RdpSessionBridge.cs`)**:
  - Unwraps passwords from `VaultMemoryGuard` directly in RAM, sets `FreeRDP_Password` via native memory pointer, and immediately executes `Array.Clear()` to zero managed buffers.
  - Passes `+clipboard` / `-clipboard` from `ResolveAllowClipboard` (new vaults: off by default).
  - Disables dynamic desktop resizing (`dynamic resolution = 0`) to safeguard Windows host desktop icon arrangements.

### 5.3 Session view and touch controls (`Activities/RdpSessionActivity.cs`)
- **Rendering**: ARGB_8888 frame bitmap drawn onto a `TextureView`; matrix-based pan and pinch-zoom for
  native-resolution navigation.
- **Relative virtual trackpad**: cursor delta divided by the effective zoom (`EffectiveScale()`), so speed
  is constant on screen; tap = left click, two-finger tap / long press = right click, tap-then-slide = drag.
- **Direct touch**: inverse-matrix mapping; the press is deferred (`_directPressPending`) until the touch
  is a tap (click on lift) or a one-finger slide (drag); a second finger cancels it; the button actually
  pressed (`_directPressButton`) is the one released.
- **Scrolling**: two-finger vertical drag accumulates into wheel notches (`AccumulateTwoFingerScroll`,
  ~28dp each, max 3 per event); zoomed in, it pans first. Edge auto-pan 1.5-12dp per frame, not
  multiplied by zoom.
- **Toolbar & hints**: collapses after 4.5 s into a 72x48dp handle that can be dragged sideways
  (`AppPrefs.KeySessionToolbarOffset`); stays open while a right click is armed (amber "R" badge in
  Trackpad mode) and in portrait; hints (`ShowHint`) appear under the toolbar.
- **Soft keyboard & keys bar**: hidden input `VisiblePassword | NoSuggestions`, `NoExtractUi | NoFullscreen`;
  composing text mirrored live (`SetComposingText` diff); with Ctrl / Alt / Win latched, letters and digits
  go as scancodes (`SendTypedText`). Keys bar order: Esc, Tab, Ctrl, Alt, Shift, Win, Ctrl+Alt+Del, arrows,
  Del, Home, End, PgUp, PgDn, `Fn ▸` (F1–F12 folded), `Auto ⌨`, Release, Hide. Auto-opening the keyboard on
  a text caret is opt-in (`AppPrefs.KeyAutoKeyboardOnText`, default off).
- **Physical keyboards**: real scancode down / up (`TryMapPhysicalKey`), including modifiers.

## 6. History (removed designs)
- **1.1.0–1.2.0**: sessions were `rdp://` intents handed to Microsoft Remote Desktop / aRDP, and an
  Accessibility Service (`RdpAutoTypeService`) typed the password into the other app. Android sandboxing
  meant the app could not see or end that session, and users on Android 13–15 had to bypass
  "Restricted Settings" or run ADB commands.
- **2.0.0**: replaced by the embedded FreeRDP engine; `RdpAutoTypeService.cs`,
  `accessibility_service_config.xml`, the accessibility permission / intent-filter, the external-app
  `<queries>` and the Play Store fallback were all removed. Do not reintroduce any of them.
