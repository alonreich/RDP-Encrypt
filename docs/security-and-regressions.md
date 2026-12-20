# Security model, rules and regressions

Part of the RDP Vault developer docs. Start at [README.md](README.md).

## Security model

```text
Protects against: forensic discovery of RDP targets on the launch PC (windows-runtime.md scope); drive theft
  (AES-256-GCM + Argon2id 64 MiB; BitLocker status reported honestly); offline brute force (memory-hard
  KDF); in-app brute force (escalating delay, counter in the vault); credentials at rest (never in the
  .rdp file; session credentials Persist=SESSION, deleted on exit); server impersonation (both
  platforms: only when the user turns certificate checking on; then warnings + pinning); shoulder-surfing / screen capture (no reveal toggles, FLAG_SECURE on Android);
  biometric enrolment by a third party (Android seal invalidates).
Does NOT protect against: a man-in-the-middle on the network path while certificate checking is off
  (the default on both platforms; connecting.md); an attacker in the user's unlocked Windows session on a Hello-enrolled PC; a
  process running as the same user (it can read HKCU, call DPAPI, use the pipe); memory forensics of a
  running unlocked instance (.NET strings cannot be reliably zeroed; VaultMemoryGuard narrows the window);
  event log / EDR telemetry of mstsc; deleted-file carving on SSD / CoW volumes; anyone who copies
  vault.rdpv before attacking it (the in-file counter only governs this app).
```

## Rules for changes and regressions to never reintroduce

```text
Rules:
  1. Update the matching docs\ module and README.md in the same change set as any behaviour change.
  1a. EVERY agent or human that changes code adds an entry to docs\CHANGELOG.md under "## [Unreleased]" in
     the same commit: a plain-English line under "### What's new for you" when users notice the change (what
     changed and why it matters, no class names) and a line under "### Technical" for developers. CI fails
     a push or PR that changes code without changing the "## [Unreleased]" section (editing a released
     section does not count; every file outside docs/, *.md, project_structure.txt, LICENSE and git
     config is code). [no-changelog] opts out only when EVERY commit of the push / PR carries it (pure
     formatting only). Never edit a released section except to fix a typo. AGENTS.md (auto-loaded by
     coding agents; CLAUDE.md and .github\copilot-instructions.md point to it) repeats this rule.
  1b. Never hand-edit version.txt or the release sections; developer_tools\Prepare-Release.ps1 does both.
  2. No secret on disk outside vault.rdpv. Sanctioned exceptions: the session credential (connecting.md) and
     pending_certs.dat (DPAPI, no host names).
  3. File names / paths only through AppPaths.
  4. Never weaken: Argon2 params, AES-256-GCM, KeyId match, seal wipe on password change, atomic save +
     .bak, deny-by-default drive/printer/smart-card redirection, scoped sweeping as the default, fail-closed
     failure counting. (Authentication level 0 is the default since the 2026-12-01 product decision.)
  5. Destructive actions need confirmation; irreversible ones typed confirmation; anything that can destroy
     user data is off by default.
  6. No settings control without the code that enforces it (placebo security toggles are worse than none).
  7. New profile field: RdpProfile -> ProfileEditorWindow + ApplyTo -> BuildRdpFile (and the Android editor
     + RdpLauncher) if it affects the connection.
  8. New cleanup target: private TraceCleaner method, called from Sweep(), scope decided explicitly,
     TryRun-wrapped.
  9. Keep the package list minimal; nothing needing `dynamic` or the runtime binder.
 10. Style: 4-space indent, K&R braces, file-scoped namespaces, nullability on.
 11. Never auto-type passwords into mstsc (SendKeys) or into another Android app: Windows uses
     CredWrite session credentials; Android passes the password to its own FreeRDP engine.
 12. Signing keys, keystores, the update-signing .pem and every password live ONLY in
     ..\Projects_Sensitive_Data\RDP_Encrypt\ (outside the project folder, so cleaning can never delete them).
     Never in this repository, the project folder, GitHub Actions secrets, a command line, a log or console output.
Regressions:
  - Calling freerdp_disconnect / freeing the FreeRDP instance from any thread but the session thread, or input
    calls outside FreeRdpSession._nativeGate.
  - A synchronous vault write on a UI thread, or a payload change outside the vault writer queue (both
    platforms); swallowing a failed failure-counter write (it must block further attempts).
  - A release build that can fall back to a debug APK or that checks signing material only after the
    release commit / tag exist.
  - Deleting vault.rdpv without typed confirmation; uninstall that does not keep the vault by default.
  - A hard-coded vault file name; a brute-force counter stored outside the vault.
  - A settings control with no enforcing code; reading mstsc's temp .rdp back into the profile.
  - Android Settings writing LockMinutes (Windows auto-lock) or Windows Settings writing LockMinutesAndroid.
  - Creating / starting a DispatcherTimer off the UI thread; `dynamic` / WScript.Shell shortcuts.
  - Calling KeyCredentialManager without SystemPromptFocus.
  - Deleting %TEMP%\.net extraction folders while running; UAC or killing processes on portable start.
  - InheritGlobal full screen silently overriding an explicit windowed resolution.
  - Demanding the old password after a Recovery Code unlock.
  - A warning-level cert default combined with sweeping the key that remembers the answer (the
    CertHash of live sessions must survive sweeps).
  - Any password reveal, copy, share, export or log (both platforms).
  - BiometricPrompt without a CryptoObject; a wrap key without SetUserAuthenticationRequired(true) or
    with SetInvalidatedByBiometricEnrollment(false).
  - UI text claiming a connection succeeded / ended when it did not (probe results, cancellations).
  - Writing settings from control handlers during screen population.
  - Fixed control heights, hardcoded scroll offsets, labels naming a resolution the user did not choose.
  - Removing FLAG_SECURE without the user's opt-out; overwriting vault.rdpv with unparsed bytes or
    without the atomic writer.
  - Dynamic resolution (MS-RDPEDISP) on Android; windowFullscreen on the session theme.
  - Calling ExpandTopBar() (which re-arms the collapse timer) from ScheduleCollapseTimer() or
    CollapseTopBar(): use ShowTopBar() there (infinite recursion -> portrait session freeze).
  - An edge scroll strip or a floating keyboard bubble in the session (they cover remote scrollbars and
    the tray); keyboard auto-open on I-beam by default.
  - Listing lib\*.so as AndroidNativeLibrary items; changing FreeRDP struct offsets without re-checking
    the binary.
  - Breaking rule 12; a release APK without the rotation lineage; Release signing fallbacks.
  - Deleting or replacing a published release or any tag from a script; publishing from a push to main;
    a version not chosen by build.cmd (RepoBuild "day" scheme via Prepare-Release.ps1) or not higher than
    every published release; a release whose notes are not from docs\CHANGELOG.md; uploading
    without SHA256SUMS.txt and a download-back hash check; pruning before the new release is verified.
  - UAC elevation for install / upgrade / uninstall; closing running copies before the user agrees;
    overwriting RDPVault.exe in place instead of the .new -> File.Replace swap.
  - An updater that installs or restarts without the user choosing it, accepts a non-newer version, or
    runs a file whose SHA-256 was not verified, or trusts a SHA256SUMS.txt whose publisher signature
    (SHA256SUMS.txt.sig) did not verify against RDPVault\UpdateSigningKeys.txt.
  - Deleting RDPVault.exe.old before the new installed copy reached its main window; an install error
    message that claims the previous version was kept when it was not.
  - Counting, waiting for or killing RDP Vault processes of other Windows sessions; closing running copies
    in Program.Main before a window asked.
  - Publishing from anything but build.cmd on the release PC; a release
    page that shows the "### Technical" section; parsing only the first line of a wrapped changelog bullet.
```

## Known gaps and verification status

```text
Device-verified 2026-11-07: a rotated-key APK installs over the previous build in place.
Open: FreeRDP library preload logs `dlopen failed: library "libwinpr2.so" not found` (non-fatal; the
  session still loads FreeRDP); one attempt failed with 0x20006 (ERRCONNECT_CONNECT_FAILED) before a
  later attempt to the same PC connected.
Device-verified 2026-11-07: Android session screen (connect in portrait, desktop renders, touch works).
Build-verified only (2026-12-01, no device available): Android app-wide lock + session lock cover,
  certificate default off, sign-in failure path, save typed password, RD Gateway credentials, network-
  aware reconnect, GFX + font smoothing, text clipboard (CLIPRDR), overlay Cancel, KeepScreenOn on lock,
  toolbar tooltips. Verify on a device before release: GFX renders (not black), clipboard both ways,
  gateway sign-in, reconnect after airplane mode, lock cover from Recents / notification / idle.
Build-verified only (2026-12-13, round 3): search Enter, Duplicate, failure Edit, inline password errors, dialog
  activity, selected-card border, Setup/Uninstall sizing, Android password captions and kept Recovery Code. Source
  checks in UiConsistencyTests; not yet run in the live app or on a device.
Build-verified only (2026-12-13): UI audit fixes (color tokens, input contrast, high contrast, shortcuts, card
  menu, focus return, Show session, wording). Source checks in UiConsistencyTests; not yet run in the live app:
  Narrator / TalkBack, a Windows contrast theme, Show session against a real mstsc window, 200% DPI.
Build-verified only: Windows/Android UI work of 2026-11-06 and the 2026-11-07 Windows audit fixes (save
  gate, durable writes, DPAPI pins, pipe limits). Still need: TalkBack / Narrator, IME insets on API
  28-35, partial LockCanvas on real GPUs, freerdp_reconnect against a live host, mstsc probe timing,
  200% DPI, two instances on one vault.
Release pipeline / updater: unit-tested (signature, wrapped notes, cumulative notes); Publish-Release.ps1
  -DryRun is rehearsed on every push. The Windows install-and-restart / rollback and the Android in-app
  install have NOT yet run end to end. A private repository is only a warning in Publish-Release.ps1, but
  the in-app update check (unauthenticated) sees releases only while the repository is public.
Backlog: tests still missing for TPM seal, V1->V2 migration of a real V1 file, .rdp generation and
  TraceCleaner scoping (covered: crypto round-trip, Recovery Code, save / .bak / crash-leftover cases, failure counter,
  settings, endpoint parsing, version / update / release notes, UI source checks); manage-bde output is localised (non-English
  Windows reports "unknown"); USB detection is 2 s directory polling; gateway credentials not injected on Windows (Android: same
  account as the connection);
  English only; profile passwords live in .NET strings while unlocked; the shredder cannot guarantee
  erasure on SSD / CoW volumes.
```
