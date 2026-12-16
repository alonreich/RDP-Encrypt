# RDP Vault

RDP Vault stores your Remote Desktop connections in a single encrypted file, launches them through Windows' own `mstsc.exe`, and cleans up the traces Windows leaves behind afterwards.

It is one self-contained `.exe`. Nothing to install first, no .NET runtime required.

## Downloads

- **[Download RDP Vault for Windows (RDPVault.exe)](https://github.com/dev-user/RDP-Encrypt/releases/latest/download/RDPVault.exe)**  
  *Self-contained single executable for Windows 10/11 x64. Portable, installer, and uninstaller in one binary.*

- **[Download RDP Vault for Android (RDPVault.apk)](https://github.com/dev-user/RDP-Encrypt/releases/latest/download/RDPVault.apk)**  
  *Android mobile package with embedded native FreeRDP engine, hardware StrongBox Keystore security, virtual trackpad, and screen-flip continuity.*

Both links always resolve to the newest release online. Every release also lists a `SHA256SUMS.txt`
file; compare it with `Get-FileHash RDPVault.exe` (Windows) to make sure your download is genuine.
What changed in each version is in [docs/CHANGELOG.md](docs/CHANGELOG.md) and on the
[releases page](https://github.com/dev-user/RDP-Encrypt/releases).

> **Android: never uninstall to update.** Open the new `RDPVault.apk` and tap **Update**. Uninstalling RDP
> Vault deletes the vault stored on the phone. Make a backup first (**Settings → Backup → Share
> backup**) if you are unsure. The old v2026.10.31 APK cannot be installed over newer builds, because the
> app's signing key was replaced.

## Updates

RDP Vault checks for a newer version once a day after you unlock it, and you can check at any time
(**Windows:** Settings → Privacy & Updates → *Check now*; **Android:** Settings → App
Updates → *Check now*). The check only asks GitHub which release is newest; nothing about you or your
vault is sent. Turn the automatic check off in the same place.

When an update is available a small bar appears above your connections. Nothing happens until you choose:

- **Windows, installed copy:** *Update now* downloads the new version in the background (you can keep
  working or cancel; an interrupted download resumes), checks that it is signed by the RDP Vault
  publisher and unchanged, and then offers *Install and restart*. RDP Vault restarts once and keeps your
  vault and settings. While Remote Desktop windows are open it waits, so it can still clean up after them.
  If the new version cannot start, the previous version is put back and opened automatically.
- **Windows, portable copy:** the bar opens the download page; replace the `.exe` on your stick yourself.
- **Android:** *Details* → *Download and install* downloads the update inside the app with a progress
  bar, checks the publisher signature, and opens Android's installer. Tap **Update** there (the first
  time, Android asks you to allow RDP Vault to install updates). Never uninstall first. If the download
  finishes while you are in another app or the vault is locked, the banner says it is ready; tap
  *Details* → *Install now*.
- *Skip this version* stops reminders for that version only. *Later* hides the bar until next time
  (also after the download finished); *Check for updates now* in Settings shows it again.

An update that is not signed by the publisher is never installed automatically, even if it comes from
the right GitHub page. After an update RDP Vault shows a short "What's new" summary once, covering every
version you skipped since the one you had.

Updates need the project's GitHub releases to be public; while the repository is private the check
reports that it cannot see any release.

## What it does

- **One encrypted vault.** Everything lives in `vault.rdpv`: AES-256-GCM, with the key derived from your master password by Argon2id (64 MiB, 3 passes). Without the password the file is noise.
- **Passwords never touch disk in the clear.** When you connect, the password is handed to Windows Credential Manager as a *session* credential and deleted the moment the Remote Desktop window closes. It is never written into the generated `.rdp` file.
- **Recovery Code.** When you create a vault you get a 52-character recovery code. Write it down — on paper. It is the only other way in if you forget your master password, and it is shown once, because it is not stored anywhere readable. You cannot dismiss that screen until you confirm you have saved it. There is a Copy button for convenience; it clears the clipboard again after 60 seconds, though Windows clipboard history (Win+V) may still hold a copy. RDP Vault will not write the code to a file for you — a second master key sitting in your Documents folder defeats the point.
- **If you forget your master password**, use *I forgot my master password* on the lock screen and enter the Recovery Code. RDP Vault then takes you straight to setting a new master password, and does **not** ask for the old one — you obviously do not have it. Changing your master password (on the PC or the phone) keeps your Recovery Code working.
- **Windows Hello quick unlock.** Optional, per PC. The key is created and held by that machine's TPM; the vault key is derived from a TPM signature, so it never leaves the hardware. Enrollment verifies the signature is reproducible before trusting it, and refuses rather than silently creating a quick unlock that could never work.
- **Trace cleaning.** After each session, and on lock, RDP Vault removes the Remote Desktop registry history, `Default.rdp`, jump-list and Recent-items entries, and its own temporary files. By default it only removes entries that mention a host stored in *your vault* — your own separate Remote Desktop history is left alone. If any file is locked by Windows Explorer, RDP Vault reports it honestly and queues it for the next sweep. Settings has an opt-in "clean everything" mode that also clears UserAssist, Prefetch and every saved `TERMSRV/*` credential.
- **No connection warnings.** RDP Vault builds every connection file itself from your own vault, so Windows' prompts add nothing. The certificate warning ("identity of the remote computer cannot be verified") is off by default; vaults from older versions are switched over once at the next unlock, and *Settings > Connections* turns it back on. The "Caution: Unknown remote connection" dialog that Windows added in April 2026 can only be stopped PC-wide: click *Turn off the warning on this PC* in the same Settings tab and allow the one administrator prompt (RDP Vault itself still never runs as administrator). Windows may stop honouring that setting in a later update.
- **After connecting.** Once Remote Desktop has connected, the vault window minimizes itself. In *Settings > Connections* you can instead have it close (the vault locks, the window disappears, and RDP Vault quietly cleans up after your sessions and exits when the last one ends) or stay open.
- **Auto-lock.** The vault re-locks after a period of inactivity (60 minutes by default on Windows, 1 minute on Android; each device keeps its own time). Open Remote Desktop windows are never closed by this, and it waits while a connection is still being made (Wake-on-LAN countdown, port knock, connection check).
- **Removable-drive safety.** If you run it from a USB stick and pull the stick, the vault locks, optionally closes the open sessions, and the app exits. The drive has to stay missing for about six seconds first, so a momentary hiccup — an antivirus scan, waking from sleep — does not drop your open desktops.
- **Optional server identity check.** With certificate warnings turned back on (Settings, or per connection), Windows verifies host certificates (`authentication level: 2`). RDP Vault remembers your answer *inside the encrypted vault* and replays it, so you are asked once per host rather than on every connection, and nothing is left on the PC. If a host's certificate ever changes you are warned again. With the check off (the default), an attacker on the network path between you and the PC would not be detected and would receive your saved password.
- **Failed attempts are always counted.** If the vault file cannot be written (read-only drive, file locked, disk full), RDP Vault refuses further unlock attempts instead of letting the delay and self-destruct counter silently stop working.
- **Tactical connection overlay, Wake-on-LAN & Stage Skips.** Shows a real-time progress overlay during unlock and connection sequences with live countdowns and instant stage skip buttons (*Skip wake-up*, *Skip knock*). The Wake-on-LAN wait is 25 seconds by default on both PC and phone. You can advance immediately if the target machine is already awake or whitelisted without aborting the sequence.
- **Wake and knock order on Windows.** Edit the connection, expand Advanced options, enable Wake-on-LAN and port knocking, then select **Knock before Wake-on-LAN** if your router requires it. Save the connection. Windows waits after each action. With the default delays, knock-first waits 2 seconds before waking the PC and another 25 seconds before connecting. Leave the option off for wake-first. Android stays wake-first.
- **Addresses and ports.** Use the computer address and RDP port for Remote Desktop, the target PC's MAC address and UDP wake port for Wake-on-LAN, and the knock port for TCP knocking. An optional IPv4 broadcast address becomes the primary wake destination. Knocking still uses the connection host. Windows can report a local send failure, but cannot confirm that the router forwarded a packet or that the PC woke up.
- **Fast on the keyboard.** Ctrl+N adds a connection, F2 edits the selected one, Delete deletes it (after a confirmation), Ctrl+F searches (Enter connects the top match, Esc clears), Ctrl+L locks, and Enter connects. Right-click a connection, or use its ⋯ button, for *Duplicate*, *Create desktop shortcut* and *Delete*. If a connection fails, *Edit connection* lets you fix it and connects again.
- **Already connected?** Connecting to a PC that is already open offers *Show session*, which brings that Remote Desktop window to the front, or *Disconnect and reconnect*.
- **High contrast.** With a Windows contrast theme on, RDP Vault uses the theme's colors.
- **Desktop shortcuts.** One click per connection. These are ordinary Windows `.lnk` shortcuts pointing at `RDPVault.exe --launch <id>`; they contain no host name.
- **Optional self-destruct.** Off by default. Repeated wrong passwords are always slowed down with an escalating delay, which is the real protection. If you deliberately arm self-destruct, the vault is erased after the limit you set — you have to save a Recovery Code and type `ERASE` to turn it on. Only a wrong password counts as a failed attempt: if the correct password opens a damaged vault file, you are told the file is damaged and nothing is counted or erased.

## Install, portable, uninstall

Run the downloaded `RDPVault.exe`:

- **Install to this PC** — copies itself to `%LocalAppData%\RDPVault`, creates Desktop and Start Menu shortcuts, registers the `.rdpvlink` file type, and adds an entry to Programs and Features. It never asks for administrator rights.
- **Installing over an existing copy** shows which version is installed and which one you are about to install, warns you before an older version replaces a newer one, and asks before closing an RDP Vault window that is still open. The new file is checked and swapped in only when complete; if anything fails, the previous version stays.
- **Run portable** —
 keep the `.exe` and its `vault.rdpv` side by side on a USB stick. Nothing is written to the host PC outside the temporary files it cleans up itself. Standard portable execution never requires administrator rights.

If a `vault.rdpv` already sits next to the `.exe`, it opens straight into that vault instead of offering to install.

**Uninstalling keeps your vault.** Removing RDP Vault through Programs and Features copies `vault.rdpv` (and its automatic backup) to `Documents\RDP Vault Backups` before deleting anything, and tells you where it went. Erasing the vault is a separate, clearly labelled choice that requires typing `ERASE`. A silent uninstall always keeps the vault.

## Backups

Keep the encrypted vault under 16 MB. If another program replaces it while it is open, unlock it again before saving. Windows backup exports use a separate local file and replace an existing backup only after writing the new copy. Android records a completed export after the file closes.

Every save writes `vault.rdpv.bak` next to the vault — the previous good copy. A save that fails halfway leaves that copy untouched, and a damaged vault file says so instead of "Wrong password" (it never counts as a failed attempt). On Windows, **Settings → Privacy & Updates → Back up vault...** saves an encrypted copy wherever you choose. **Restore from backup...** right next to it (or the Android app) puts it back after checking its master password. Losing both the file and your Recovery Code means losing the contents; there is no reset and no support line.

On Android the vault lives inside the app's private storage, which **Android deletes when the app is uninstalled** or the phone is reset. Use **Settings → Backup → Share backup** to send the encrypted file to your PC or cloud drive. The backup is still encrypted; it is useless to anyone without your master password.

## What it does not protect against

Being straight about the limits:

- Anyone using your unlocked Windows session on a PC where you enabled Windows Hello can open the vault. Lock your screen.
- Memory forensics against a running, unlocked instance. The master key is wiped on lock, and connection passwords in RAM are shielded with ephemeral AES-256-GCM session encryption (`VaultMemoryGuard`) rather than cleartext strings. However, unmanaged memory during active connection setup may still be vulnerable to aggressive kernel-level inspection.
- Windows Event Logs, EDR/telemetry records of `mstsc.exe` running, and anything logged on the *remote* server. RDP Vault does not touch those — clearing them needs admin rights and is conspicuous in itself.
- Recovery of deleted files by forensic carving. Deleting is not shredding, and on SSDs even overwriting is not a guarantee.
- Aggressive vendor battery managers (Xiaomi MIUI, Samsung OneUI power saving) can kill background processes and drop ongoing notifications if the app is placed in deep sleep. Exempt RDP Vault from battery optimisation if that happens.
- BitLocker. RDP Vault checks whether the drive holding the vault is encrypted and warns you if it is not. It does not, and cannot, encrypt the drive for you, and it will not refuse to open your own vault.

## Android Companion (Embedded FreeRDP Engine)

RDP Vault provides an Android mobile companion sharing the exact same cryptographic core and `vault.rdpv` file format. Requires **Android 9 (API 28) or newer**.

In version 2.0.0, RDP Vault incorporates a **fully embedded, self-contained native FreeRDP engine** (`aFreeRDP` for ARM64 and x86_64), eliminating external RDP client dependencies (Microsoft Remote Desktop / aRDP) and completely removing the need for Android Accessibility Services or ADB configurations:

- **Fully Embedded Native Engine**: End-to-end RDP connection management, NLA credential negotiation, hardware-accelerated GDI framebuffer rendering, and touch/keyboard input run entirely inside RDP Vault.
- **Zero ADB / Zero Accessibility Requirement**: Installs cleanly via standard Android package installers on Android 9 through Android 15. Requires no Accessibility Service permissions, never triggers Android 13-15 "Restricted Settings", and requires no USB debugging or ADB commands.
- **Zero Cleartext Credentials on Disk / Zero Clipboard Exposure**: Passwords remain encrypted in RAM via `VaultMemoryGuard` until the exact moment of connection, decrypting directly in memory into FreeRDP's native NLA structures and wiped immediately from RAM (`Array.Clear`). Clipboard redirection is off in every newly created vault (Android and Windows), preventing remote data leakage to the local clipboard or IME caches; it follows the vault's clipboard default in Settings and each connection's own override. A vault created by an older Windows version keeps the default it was created with (on) until you change it in Settings.
- **Mobile TPM Equivalent (Hardware Root of Trust)**: Master keys are sealed inside the phone's hardware Secure Element (StrongBox Keymaster) or ARM TrustZone TEE and released exclusively by Class 3 Strong Biometrics (Fingerprint / 3D Face Unlock) bound through `BiometricPrompt.CryptoObject`. Keys cannot be exported even from rooted devices. Adding a new biometric enrollee cancels the seal intentionally, prompting master password verification to re-seal.
- **Mobile Input Controls & Virtual Trackpad**:
  - **Relative Virtual Trackpad (Default)**: Phone screen works like a laptop trackpad for an on-screen pointer. Cursor speed follows the zoom level, so the same finger movement moves the pointer the same visible distance at 1x and 5x. Tap = left click, two-finger tap or long press = right click, tap-then-slide = drag.
  - **Click Flipper**: The toolbar pill reads `Tap = Left`; tapping it arms one right click (`Tap = Right ●`, amber). While armed the toolbar stays open and, in Trackpad mode, an amber **R** badge rides on the cursor. The next tap right-clicks and the pill reverts.
  - **Direct Touch Mode**: Tap directly on remote UI elements. The mouse button is pressed only once a touch is clearly a tap or a one-finger drag, so pinch, pan and two-finger gestures never click or drag on the PC.
  - **Movable, Collapsing Toolbar**: Top controls (`[Mode]` → `[Tap = Left/Right]` → `[⌨ Keyboard]` → `[☰ Keys]` → `[⌂ Vault]` → `[?]` → `[✕ Disconnect]`; `⌂ Vault` opens the vault in one tap and keeps the session running) collapse after 4.5s into a 72×48dp `⌨ ☰` handle. Drag the handle sideways to move it off whatever remote window title bar or tabs you need; the position is remembered. Short status hints appear under the toolbar instead of Android toasts at the bottom.
  - **Two-Finger Scrolling**: Two-finger vertical drag scrolls the remote page smoothly (one wheel notch per ~28dp). When zoomed in, the drag pans the view first and scrolls the page once the view reaches its edge.
  - **Zoomed-In Edge Auto-Pan**: When zoomed in, holding the pointer within 36dp of a screen edge pans the view at a steady, capped speed that does not grow with zoom.
  - **Soft Keyboard & Keys Bar**: The on-screen keyboard sends every keystroke immediately (no held-back "composing" words) and never switches to a full-screen text box in landscape. The keys bar (48dp, 40dp keys) starts with Esc, Tab, Ctrl, Alt, Shift, Win and Ctrl+Alt+Del, then arrows, Del, Home, End, PgUp and PgDn; F1–F12 fold behind `Fn ▸`. With Ctrl / Alt / Win latched, letters typed on the on-screen keyboard go out as real shortcuts (Ctrl+C, Alt+F4, Win+R). `Auto ⌨ Off/On` controls whether tapping a text cursor opens the keyboard automatically (off by default).
  - **Physical Mouse & Keyboard Forwarding**: Bluetooth and USB mice (left, right, middle click, scroll wheel) forward 1:1. Physical keyboards send real key-down / key-up scancodes, so held modifiers, shortcuts (Ctrl+C, Alt+Tab) and key repeat work like on a PC.
  - **Pinch-to-Zoom & Pan**: Smooth two-finger pinch-zoom and pan navigation across the complete remote desktop.
  - **Disconnect Confirmation Guard**: Android Back gesture presents a confirmation dialog (Disconnect / Keep Connected) to prevent accidental session drops.
  - **Haptic Feedback**: Crisp tactile response on mouse clicks and modifier drawer toggles.
- **Host Desktop Layout Protection**: Locks remote desktop dimensions to native resolution with dynamic resize PDUs disabled (`dynamic resolution = 0`). Connecting from mobile will never squash application windows or scramble multi-monitor desktop icons.
- **Sensor Orientation Freedom & TextureView Rendering**: Hardware-accelerated `TextureView` rendering with full screen rotation freedom (`ScreenOrientation.Sensor`), adapting in-place to portrait or landscape holding positions without aspect distortion or buffer desynchronization.
- **Wake-on-LAN First, Stealth Port Knocking Second**: Dispatches Wake-on-LAN magic packets first, followed by raw TCP SYN and HTTP GET port knocking to dynamically open perimeter firewall rules (e.g. MikroTik `action=add-src-to-address-list`). Interactive skip buttons (`SKIP WAKE-ON-LAN`, `SKIP PORT KNOCKING`) allow skipping stages at any time.
- **Zero False-Positive Notification & Biometric Session Resume**: Ongoing foreground notification appears strictly after FreeRDP connection succeeds (`OnSessionConnected`). Tapping notification requires biometric (fingerprint/3D face) vault authentication before resuming the session. Tapping `[Disconnect]` immediately terminates the connection without unlocking the vault.
- **One Lock for Vault and Session**: The vault and the remote session count as one app. Switching between them never locks the vault. Leaving the app (Home, another app, screen off) with a session open, the auto-lock timeout, or tapping Lock covers the session with a "Session locked" screen; the connection keeps running, and the desktop comes back only after fingerprint/face or the master password, however you return (Recents, the notification or the vault). Activity in the session (touch, keyboard, mouse) counts against the auto-lock timeout.
- **No Certificate Pop-ups by Default**: Connections open straight away without "verify this computer" prompts. Turn on *Ask me to verify remote certificates* in Settings (or per connection) if you want the first connection to a PC to ask, and a changed certificate to warn you. With checking off, an attacker sitting on the network path would not be detected.
- **Sign-in Without Surprises**: If Windows rejects the saved password, RDP Vault does not resend it (that can lock the account); it asks you for the password instead. A password typed at sign-in can be saved into the connection with one tick. Remote Desktop Gateway connections sign in to the gateway with the same account.
- **Smooth on Mobile Data**: Uses the modern RDP graphics pipeline with smoothed text and link-speed detection, and when the network drops (Wi-Fi to mobile data, a lift, a tunnel) the session waits for the network to come back and reconnects on its own. The connecting panel always has a Cancel button.
- **Clipboard (Text)**: When clipboard sharing is on for a connection, text copied on the PC can be pasted on the phone and the other way round. Copied PC text is hidden from clipboard previews. Nothing is shared while the session is locked.
- **Vault Portability & Backup**: Open or save the same `vault.rdpv` file used on Windows. Settings includes a one-tap **Share backup** (Quick Share, Drive, email) of the encrypted vault file.

## Android Installation & Quick Start Guide

### Direct Phone Installation

Download **[`RDPVault.apk`](https://github.com/dev-user/RDP-Encrypt/releases/latest/download/RDPVault.apk)** directly to your Android device and tap the file to install. If prompted by your browser or file manager, allow "Install unknown apps" for that app.

### Host Desktop Scale Protection (Recommended for 1080p / Multi-Monitor Hosts)

When connecting from a high-DPI phone to a Windows PC, Windows may attempt to apply mobile DPI scaling (e.g. 225%), which enlarges fonts and rearranges desktop icons. To ensure your host layout remains completely untouched at native 100% scale (96 DPI), run this once in an elevated PowerShell prompt on the Windows host machine:

```powershell
Set-ItemProperty -Path "HKLM:\SYSTEM\CurrentControlSet\Control\Terminal Server\WinStations" -Name "IgnoreClientDesktopScaleFactor" -Value 1 -Type DWord; Set-ItemProperty -Path "HKLM:\SYSTEM\CurrentControlSet\Control\Terminal Server\WinStations\RDP-Tcp" -Name "IgnoreClientDesktopScaleFactor" -Value 1 -Type DWord
```

### In-Session Gestures & Navigation

| Action | Trackpad Mode | Direct Touch Mode |
|---|---|---|
| **Move Cursor** | Drag one finger across screen | Cursor moves to touch location |
| **Left Click** | Single tap | Single tap |
| **Right Click** | Two-finger tap or long press (or arm the Click Flipper) | Two-finger tap or long press (or arm the Click Flipper) |
| **Click Flipper** | Tap `Tap = Left` on the toolbar to arm one right click (`Tap = Right ●`, amber, R badge on the cursor); the next tap right-clicks and it reverts | Same (the toolbar stays open while armed) |
| **Drag & Select** | Tap, then slide | Touch and slide one finger |
| **Scroll Wheel** | Two-finger vertical drag | Two-finger vertical drag |
| **Zoom Canvas** | Two-finger pinch / spread | Two-finger pinch / spread |
| **Pan Canvas** | Two-finger drag when zoomed in (or edge auto-pan) | Two-finger drag when zoomed in (or edge auto-pan while dragging) |
| **Edge Auto-Pan** | When zoomed in, keep the cursor within 36dp of an edge; steady speed at any zoom | While dragging near an edge |
| **Toolbar** | Collapses after 4.5s into a `⌨ ☰` handle; tap to expand, drag sideways to move (remembered) | Same |
| **Keys Bar** | Tap `[☰ Keys]`: Esc, Tab, Ctrl, Alt, Shift, Win, Ctrl+Alt+Del, arrows, Del, Home, End, PgUp, PgDn, `Fn ▸` (F1-F12), `Auto ⌨` | Same |
| **Keyboard** | Tap `[⌨ Keyboard]`. Auto-open on text cursors is off unless `Auto ⌨ On` is set in the keys bar | Same |
| **Physical Mouse & Keys** | Bluetooth/USB mouse clicks and wheel forwarded 1:1; physical keys sent as real key down/up | Same |
| **Disconnect Guard** | Back button triggers confirmation dialog: *"Disconnect Remote Desktop?"* | Same |

### Developer Sideloading via ADB (Optional)

If installing from a development PC using bundled ADB:
```cmd
.\adb\adb.exe install -r compiled\RDPVault.apk
```

---

## Build from source

Requires the .NET 9 SDK on Windows. For the Android APK also `dotnet workload install android` and the
Android SDK / JDK under `%LOCALAPPDATA%\RdpVaultBuildTools`. Release signing keys live outside the
project in `..\Projects_Sensitive_Data\RDP_Encrypt\` (never inside the project folder); both build scripts load `signing-env.cmd` from there
themselves.

Local build only (Windows + Android into `compiled\`, unit tests; touches neither git nor GitHub):

```cmd
dev_build.cmd
```

Without the signing keys the APK is debug-signed and saved as `compiled\RDPVault-debug.apk`; it cannot
be installed over the official app.

Official release (Windows + Android, published on GitHub, plus the same build in `compiled\`):

```cmd
build.cmd
```

`build.cmd` first checks that you are on a clean `main` that is not behind GitHub and that
`docs/CHANGELOG.md` has "What's new" lines under `Unreleased` (warning if the repository is currently
private); otherwise it stops and changes nothing. It then picks the version (the current `version.txt` if
the UTC date YY.MM.DD, one release per day), builds and tests both platforms into `compiled\`,
commits `release: vX.Y.Z`, pushes `main` and the tag `vX.Y.Z`, and then publishes from this PC: it signs the
checksum file, creates a draft release, uploads `RDPVault.exe` and `RDPVault.apk`, downloads them back to
compare hashes, and publishes the release with the changelog section as its notes. Installers are kept for
the five newest releases per platform. Signing keys stay in
`..\Projects_Sensitive_Data\RDP_Encrypt\` and are never stored on GitHub; GitHub Actions
only builds and tests. Windows code signing through SignPath Foundation is planned (see
[CODE_SIGNING_POLICY.md](CODE_SIGNING_POLICY.md)).

Logs go to `logs\` (`build.log` or `dev_build.log`, `tests.log`, `TestResults\`). Every run overwrites
them, so nothing piles up; the folder is not tracked by git.

Run only the tests:

```cmd
dotnet test RDPVault.Tests\RDPVault.Tests.csproj
```

### Versions and changelog

`version.txt` holds the one version number used by Windows and Android. Every code change adds a line to
`docs/CHANGELOG.md` under `Unreleased` (CI rejects code changes without one). Pushes to `main` are built
and tested but never published; only `build.cmd` on the release PC publishes. For a new minor or major version, run
`powershell -File developer_tools\Prepare-Release.ps1 -Version X.Y.0`, commit, then `build.cmd`.

## Technical summary

| | |
|---|---|
| Vault file | `vault.rdpv` — JSON envelope, format V2, atomic save with rolling `.bak` |
| Cipher | AES-256-GCM, 12-byte nonce, 16-byte tag |
| Key derivation | Argon2id v1.3, 64 MiB, 3 iterations, 4 lanes, 32-byte salt |
| Recovery Code | 256-bit secret, 52 Crockford-Base32 characters, wrapped over the master key |
| Quick unlock (PC) | TPM signature → Argon2id → AES-GCM seal, bound to machine + Windows account |
| Quick unlock (Android) | Android Keystore / StrongBox Keymaster → Class 3 BiometricPrompt (Hardware TEE) |
| Android Engine | Embedded native FreeRDP (aFreeRDP), ARM64 / x86_64, TextureView rendering |
| Runtime | .NET 9, Avalonia UI, Windows single-file & Android APK |

Detailed design notes live in [docs/README.md](docs/README.md) (start there) and [docs/android-architecture.md](docs/android-architecture.md).

## License

RDP Vault is released under the [MIT License](LICENSE).

## Third-Party Licenses & Legal Notices

RDP Vault embeds and links open-source software libraries under their respective permissive licenses:

- **FreeRDP & WinPR**: Licensed under the [Apache License, Version 2.0](https://www.apache.org/licenses/LICENSE-2.0). Copyright (c) 2009-2024 FreeRDP Developers. FreeRDP provides the core native Remote Desktop Protocol engine.
- **OpenSSL**: Licensed under the Apache License 2.0 / Dual OpenSSL and SSLeay License. Copyright (c) 1998-2024 The OpenSSL Project.
- **FFmpeg / Libav Native Codecs**: Dynamically linked shared libraries (`libavcodec`, `libavutil`, `libswresample`, `libswscale`) licensed under the [GNU Lesser General Public License (LGPL) v2.1+](https://www.gnu.org/licenses/old-licenses/lgpl-2.1.html).
- **Isopoh.Cryptography.Argon2**: Licensed under the MIT License. Copyright (c) 2018 Michael Heyman.
- **Avalonia UI**: Licensed under the MIT License. Copyright (c) 2014-2024 AvaloniaUI OÜ.

For full license texts and legal notices, see [`THIRD_PARTY_LICENSES.md`](THIRD_PARTY_LICENSES.md).

