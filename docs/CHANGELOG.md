# Changelog

Every change that alters what the code does gets an entry here, in the same commit, under
`## [Unreleased]`. See [security-and-regressions.md](security-and-regressions.md) (rule 1a) and [build-and-release.md](build-and-release.md) for the full rules.

Each version has two parts:

- `### What's new for you` — plain English for people who use RDP Vault. No class names, no jargon. Say what
  changed and why it matters to them. This text is shown inside the app and on the release page.
- `### Technical` — what changed in the code, for developers.

`developer_tools/Prepare-Release.ps1 -Version X.Y.Z` turns `Unreleased` into `## [X.Y.Z] - date` and bumps
`version.txt`. The release (build.cmd on the release PC) publishes exactly that section as the release notes.

## [Unreleased]

### What's new for you
- When you update from an older version, the update window may show no notes for this one update. Nothing else changes, and notes show as usual after it.
- Fixed: two updates on the same day no longer clash.

### Technical
- `leak-check.yml` (shared) builds the leak checker from the newest Sanitization source on GitHub and turns red when it cannot check. Before, it looked for a release in a repository that did not exist, skipped the check and stayed green. It builds in its own folder, so the .NET version pinned in `global.json` does not matter.
- GitHub: a push that changes only `*.md`, `docs/**/*.md` or `developer_tools/test-window.json` no longer starts the tests (`paths-ignore`). `release.requiredChecks` in `build/app.json` names the checks a release needs; after such a push the shared `build/RepoBuild` uses the checks of the last code change. `Run_Tests.cmd github` waits for the checks after a push (`AGENTS.md` step 9).
- Shared test gate: exit 6 means tests that open windows wait while a game is open. `build/RepoBuild` warns about it in a dev build and stops a release; `AGENTS.md` says what agents do then.
- Shared build tool from Sanitization: a failed release keeps newer work (`Release.Undo`), a push that arrived counts although it reported an error, and the shared test and leak tools are refused when other accounts can change them (`build/Folder-Access.ps1` repairs that).
- Release: the test window's per-project settings file `developer_tools/test-window.json` (tracked in git) is left out of every clean-tree check, so moving the window never blocks a build or release.
- User notes heading renamed to `### What's new for you` (shared rule). `ReleaseNotes`, `ReleaseCommon.ps1` read both it and the old `### What's new` of released sections; `Prepare-Release.ps1` writes the new one. Installed 26.12.16 and older look only for the old heading, so their update window shows no notes for this release (owner accepted 2026-12-20).
- A second release on the same date gets a 4th number (`26.12.20.1`); `AppVersion` reads it, versionCode = 300000000 + (MAJOR*10000 + MINOR*100 + PATCH)*100 + N, CI and `Prepare-Release.ps1` accept it. Older apps skip such a same-day release and get the next day's.
- Unified workflow: shared `build/RepoBuild` (`--checks` CI mode, `when: "ci"`/`"local"` steps, releases keep the newest 10 and delete older releases and tags), tests through `developer_tools\Run_Tests.cmd` (shared test overlay), shared `.github/workflows/leak-check.yml`; `Prune-ReleaseAssets.ps1`, `Publish-Release.ps1` and `Publish-Local.ps1` keep 10 releases per platform; `Pull_Code_files.py` removed.

## [26.12.16] - 2026-12-16

### What's new
- On Windows, you can knock before waking a PC. Turn on both options in the connection editor and select “Knock before Wake-on-LAN”. IPv6 wake addresses are preserved, and Windows reports local send failures.
- Saves stop if the vault changed elsewhere or grew too large. Windows protects existing backups and rejects unsupported vaults. Android handles restore cancellation and backup failures more reliably. Update checks explain unreadable replies.

### Technical
- Persist KnockBeforeWolWindows per profile and test both stage orders with offline transports. Preserve IPv6 endpoints, require primary UDP acceptance and distinguish local knock errors from unanswered attempts.
- Check encrypted file hashes before replacement, bound serialized size, validate Windows loads, stage backup exports, serialize Android restores, guard stale verification results, close exports before recording success and reject malformed release metadata.

## [26.12.13] - 2026-12-13

### What's new
- Easier everyday use: in search, Enter connects to the top match; "Duplicate" copies a connection; a failed connection offers "Edit connection"; the name is optional (the host is used); Backup and Restore sit together in Settings; the selected connection is clearly outlined; and the password change form keeps what you typed when the current password is wrong.
- Changing the master password on the phone now keeps your Recovery Code, the same as on the PC. Typing in a dialog now counts as activity, so the vault no longer locks while you type. Contrast themes, password labels on Android and button names (Unlock, Lock, Save, Edit) are now clear and the same on both apps.
- The project's documentation now lives in the docs folder with one start page (no change to the app itself).
- A save that fails halfway (full disk, file locked by another program) no longer empties the backup copy of your vault.
- A damaged vault file now says it is damaged instead of "Wrong password", so trying your correct password no longer counts as a failed attempt.
- Windows: after restoring a backup, nothing can write the old vault back over it before the vault locks.
- Windows: a custom window size taller than it is wide (portrait monitor) now opens exactly as set instead of turned sideways.
- Windows: a username with a line break is refused, so it can no longer change other connection settings such as drive sharing.
- Restoring a file that is not an RDP Vault backup now says so in plain words instead of showing a technical error.
- Windows: new connections now follow the display options in Settings (full screen, all monitors, window size, shrink to fit) until you pick something else.
- Windows: Settings > Security > Danger Zone has "Restore from backup..." to put a backup back without the phone.
- Settings is tidier: no repeated notes, options that have no effect are grayed out, the Danger Zone stays readable in contrast themes, and Settings reopens where you left it.
- "Shrink to fit" now has the same name and meaning on PC and phone (it was "Keep sharp" on Android, the opposite way round), and the Android Settings labels match the PC.
- Easier to see and use: text boxes have clear outlines, Windows contrast themes are followed, headings are no longer in capitals, and "profile" is now called "connection" everywhere.
- Windows: keyboard shortcuts (Ctrl+N add, F2 edit, Delete, Ctrl+F search, Esc clears search, Ctrl+L lock), a right-click menu and a ⋯ button on each connection, and the list keeps your place after you edit or connect.
- Windows: connecting to a PC that is already open now offers "Show session" to bring that window to the front.
- Wake-on-LAN now waits 25 seconds by default on both PC and phone, and the connection editor opens Advanced by itself when a connection uses it.
- Android: "Enroll Biometrics" is now "Fingerprint unlock" with simple Turn on / Turn off buttons.
- Windows: after a connection succeeds, the vault window now minimizes itself. In Settings > Connections you can choose to close it instead (the vault locks and RDP Vault cleans up quietly in the background) or keep it open.
- Windows: the "identity of the remote computer cannot be verified" certificate warning is now off by default, also for existing vaults (switched once at the next unlock). You can turn it back on in Settings.
- Windows: a new Settings button turns off Windows' "Caution: Unknown remote connection" warning on this PC. Windows asks for administrator permission once.
- Windows: saving changes, setting up Windows Hello and other vault writes no longer freeze the window, even on a slow USB stick.
- If the vault file cannot be written (read-only drive, locked file, full disk), unlocking now stops with a clear message, so failed attempts are always counted.
- Android: fixed a crash when cancelling, retrying or leaving a remote desktop while it was connecting or reconnecting.
- Android: saving a password or certificate from a session while the master password was being changed could freeze the app or lose the change; vault saves now happen one at a time in the background.
- Windows: Settings is easier to use: three clear tabs (Security, Connections, Privacy & Updates), short labels, a help tip on every option, auto-lock as a simple list, number boxes with arrows for self-destruct, a red Danger Zone, and a "Restore defaults" button.
- Windows: Settings now lets you pick the window size and "Shrink to fit the window" for connections that use the defaults.
- Windows: new "Back up vault..." button saves an encrypted copy of your vault anywhere you choose (the Android app can restore it).
- Windows: Settings reopens on the tab and at the size you last used, and the administrator prompt for the Windows warning now opens in front.
- Windows: clicking a desktop shortcut while Settings is open now waits for you to close Settings instead of throwing away your changes.
- The phone and the PC now each keep their own auto-lock time, so a strict phone setting no longer locks your PC every minute.
- Fixed: connections set to use the default 1440 x 900 size opened at the wrong size.
- Android: Settings is reordered (auto-lock first), labels are shorter, and restoring a backup, a new Recovery Code and changing the password sit together in a red Danger Zone at the bottom.

### Technical
- README names the private data folder relatively (..\Projects_Sensitive_Data\RDP_Encrypt\); build/sanitize-allowlist.txt accepts GitHub's public Dependabot address (support@github.com) as a false alarm.
- UiConsistencyTests reads source files with LF line endings, so source checks pass on CRLF checkouts (CI).
- UI/UX audit round 3: Windows .axaml colors -> tokens (InfoBarBg/Border, WarnBarBg/Border, ScrimBrush, mapped in UiPalette high contrast); Dialogs.Shell Touch handlers; ChangePasswordAsync apply callback (MainWindow.TryChangePasswordAsync) with inline errors; Border.card selected style; search Enter/Down; BtnEditFailed; ProfileEditorWindow.ForDuplicate + Duplicate menu items; custom size prefill; optional name (both apps); Restore moved next to Backup; Settings heading/tooltip clutter removed; Setup/Uninstall SizeToContent + ScrollViewer, no Topmost; Android ChangeMasterPasswordAsync no longer regenerates the Recovery Code, password captions instead of watermarks, BtnDuplicateProfile, unified labels; new UiConsistencyTests + VaultCryptoTests.PasswordChangeKeepsTheRecoveryCodeWorking.
- Docs: project_structure.txt split into docs/README.md (entry: hard rules, routing index, repository map) plus vault-crypto, windows-runtime, connecting, windows-ui, android, security-and-regressions and build-and-release modules; ANDROID_ARCHITECTURE.md moved to docs/android-architecture.md; project_structure.txt is a one-line pointer.
- Docs now match the code: date versioning YY.M.D (build/app.json scheme "day"), root build.log from build/RepoBuild, per-test-file logs, private repository is a Publish-Release warning, full repository map; resolved incident history, the duplicated quick reference and six copies of the signing-secret rule (now rule 12) removed.
- Links repointed to docs/: AGENTS.md, .github/copilot-instructions.md, build-and-release.yml comment, README.md, developer_tools/Pull_Code_files.py.
- WriteBytesAtomic copies the vault to .bak.tmp and moves it over .bak; a failed copy deletes .bak.tmp and leaves the old .bak (was: FileMode.Create truncated .bak, error swallowed). ShredVault also removes .bak.tmp (AppPaths.BackupTempSuffix).
- VaultCrypto.Open / OpenWithRecoveryCode throw InvalidDataException before Argon2 when the Wrap / Recovery blob is malformed (nonce != 12 bytes or ciphertext != 48 bytes), so a structurally damaged header never reaches RecordFailure.
- SessionManager.ReplaceVault wraps the Windows restore write and sets _vaultReplaced; Save, RegenerateRecoveryCode, ChangePasswordCore, SealHelloLocked and DisableHelloSeal throw VaultReplacedMessage until LockCore clears it (a cert-pin save during the "Backup restored" dialog went to the pending queue instead of overwriting the restore).
- RdpProfile.ResolveResolution no longer swaps portrait sizes; the Android RdpLauncher swaps non-device sizes itself, so Android behaviour is unchanged.
- New RdpFileText (Models.cs): BuildRdpFile strips control characters from username and the raw gatewayhostname; ProfileEditorWindow rejects control characters in the username.
- VaultValidation.Read: files under 64 bytes, non-object JSON and JsonException now throw InvalidDataException(NotAVaultMessage) instead of the 16 MB message or a raw JsonReaderException.
- Tests: RDPVault.Tests/QaAuditTests.cs (backup copy fault injection, damaged headers, crash leftovers, lock during save, password change, shredding, endpoint parsing, restore guard, .rdp one-line values); RDPVault.Tests/Run-Tests.ps1 writes logs\<TestFile>.log + logs\<TestFile>\ per test file.
- Settings audit (10 items): `ProfileEditorWindow` new connections start on display index 0 ("Same as Settings", InheritGlobal). `SettingsWindow` Danger Zone/separators use new tokens `SeparatorBrush`, `DangerZoneBgBrush`, `DangerZoneBorderBrush`, `DangerHeadingBrush` (both `App.axaml`, `UiPalette` high contrast). `UpdateDisplayDependencies` disables Shrink to fit in full screen and Use all monitors when windowed. New `BtnRestoreVault_Click` (VaultValidation.Read, VaultCrypto.Open with `Dialogs.AskPasswordAsync`, typed RESTORE, `.before-restore` copy + `WriteBytesAtomic` under `RunWriterAsync`, then Lock). Settings position kept in memory (`_lastPosition`, checked with `Screens.ScreenFromPoint`). Merged duplicate hints, shorter trace-scope hint. Android: `ChkSettingsPreserveNative` → `ChkSettingsSmartSizing` (no inversion of `DefaultSmartSizing`), header "Settings", "1 hour", clipboard label, removed leftover `LetterSpacing`. Tests: `SettingsAuditTests`.
- UI audit (19 items): color tokens as `SolidColorBrush` resources in both `App.axaml` files (`InputBorderBrush` #6B6B75, `FocusBrush` #3A8FE0 2 px), shared TextBox/ComboBox styles, new `UiPalette` (`Get`, `ApplyHighContrastIfOn` via `SPI_GETHIGHCONTRAST` + `GetSysColor`), Android `MainView.ThemeBrush`. `MainWindow`: `RefreshProfiles(selectId)`, `FocusProfile` after the launch overlay, `OnMainKeyDown`, card `ContextMenu` + `MenuFlyout`, `Dialogs.ChooseAsync` + `SystemPromptFocus.RestoreAndActivate` for "Already connected". `RdpProfile.DefaultWolWaitSeconds` = 25; `ProfileEditorWindow.UsesAdvancedOptions`. Accessible names now contain the visible label (extra text in `HelpText`). New `UiConsistencyTests`.
- Windows: `VaultSettings.AfterConnect` (Minimize / CloseAndLock / KeepOpen), applied by `MainWindow.ApplyAfterConnect` after the connection check; `CloseToBackground` is shared with "Close anyway".
- Windows: `SuppressCertWarnings` defaults to true; `CertWarningDefaultApplied` flips existing vaults once on unlock. New `RdpFileWarning.cs`: per-launch HKCU `RdpLaunchConsentAccepted=1` and a user-clicked elevated `reg.exe` for HKLM `RedirectionWarningDialogVersion=1`.
- Windows: `SessionManager.SaveAsync(mutate, rollback)` / `RunWriterAsync` single-writer queue; all UI saves, Hello enrol/remove (Argon2 off the UI thread), password change, Recovery Code and update skip go through it.
- Settings audit: removed placebo `VaultSettings.SuppressRdpFileWarning` (consent flag is now always written) and dead `ForceMultiMon`; old JSON still loads. New `LockMinutesAndroid` + `ResolveAndroidLockMinutes()` (Android only; falls back to `LockMinutes`). New `VaultSettings.ApplyDefaultResolution` shared by both Settings screens; `RdpProfile.ResolveResolution` now maps `1440x900`. Tests added.
- Windows `SettingsWindow` rewritten: tabs Security / Connections / Privacy & Updates, `CmbLockMinutes`, `CmbDefaultResolution` (disabled while full screen) + `ChkDefaultSmartSizing`, `NumericUpDown` self-destruct fields with inline error, `BtnRestoreDefaults`, `BtnBackupVault` (writer queue + `VaultValidation.Read`), static last tab/size, `ToolTip.Tip` + `AutomationProperties.Name/HelpText` on every control, hint text 12 px #9A9AA3. `RdpFileWarning.SetPolicyElevatedAsync(turnOff, owner)` sets `ErrorDialogParentHandle`. `MainWindow._settingsWindow` single instance; launches wait while it is open; `CloseAndLock` falls back to Minimize while `OwnedWindows` is non-empty.
- Android Settings: cards reordered, Danger Zone card (`BtnImportVault`, Recovery Code, password change), shorter labels, tooltips and `AutomationProperties.HelpText`; removed the hidden `BtnToggle*Pass` buttons and `SetupPasswordToggle`.
- `SecurityEnforcer.AttemptBlockedReason` / `CanWriteCounter`: unlock attempts fail closed when the failure counter cannot be persisted; `FailureOutcome.CounterSaved`. Tests in `FailureCounterAndSettingsTests`.
- Android: `FreeRdpSession` now has one owner thread for the native instance; other threads only `freerdp_abort_connect` and send input/redraw/clipboard under `_nativeGate`; `freerdp_disconnect` and frees run on the session thread.
- Android: `MainView` single vault writer (`_vaultWriter`); `PersistProfileSignInAsync`, `ApplyPendingCertPinsAsync`, profile/settings/biometric saves no longer write synchronously on the UI thread.
- Release: `build.cmd` runs `Build-RDPVault.ps1 -Mode Preflight` as a release check (keystores, passwords, lineage, update-signing key, apksigner, pwsh) before any commit or tag, and builds with the new `-Mode Official` (clean, release signing required, no debug fallback).
- Shared build tool `build/RepoBuild` updated to the merged master copy kept in the Sanitization project; Dependabot proposes package updates once a month; commits and pushes run the shared leak check.

- Agent rules: `AGENTS.md` now holds the shared order of work
  (docs, changelog, comments, tests, leak check, commit); new
  `developer_tools\Find_and_Remove_Comments.cmd` and `Sanitize_Check.cmd` run the shared native tools.
- Removed `developer_tools\Find_and_Remove_Comments.py`; the `.cmd` with the same name replaces it.
- `Publish-Local.ps1` passes the asset list to `Publish-Release.ps1` through `pwsh -Command`, so both
  files arrive as one array (`-File` split them and the first local publish of v26.12.1 stopped before upload).

## [26.12.1] - 2026-12-01

### What's new

- Update checks find new versions again (they were looking in the wrong place).
- RDP Vault is now open source under the MIT licence.
- Android: switching between your connections and an open remote session no longer locks the vault, so you
  are not asked to unlock again while you are still in the app.
- Android: an open remote session is now protected by the vault lock. After you leave the app, after the
  auto-lock timeout, or after you tap Lock, the session screen stays hidden until you unlock again, however
  you return to it. The connection keeps running.
- Android: the fingerprint prompt no longer pops up over a session or twice in a row.
- Android: a new Vault button on the session toolbar takes you to your connections in one tap.
- Android: connections no longer interrupt you with certificate pop-ups. You can turn checking back on in
  Settings ("Ask me to verify remote certificates") or for a single connection.
- Android: when Windows rejects the saved password, RDP Vault no longer resends it (which could lock your
  account); it asks you for the password instead, and you can save a typed password into the connection.
- Android: copy and paste text between the phone and the PC when clipboard sharing is on.
- Android: sessions survive switching between Wi-Fi and mobile data: RDP Vault waits for the network and
  reconnects, and the connecting panel is readable on any screen and has a Cancel button.
- Android: text on the remote screen is smoother and updates faster on slow connections.
- Android: Remote Desktop Gateway connections sign in to the gateway with the same account.
- Android: a locked session no longer keeps the phone's screen on, and toolbar buttons show their name on
  long-press.

### Technical

- Build commands: `dev.cmd` (new), `dev_build.cmd` and `build.cmd` are one identical argument-free wrapper over
  `build/Bootstrap.ps1` and the shared C# tool `build/RepoBuild` (`build/app.json`). `build.cmd` runs a full preflight
  (clean, pushed, tag free, gh, notes, green CI, leak scan) with a red RELEASE BLOCKED banner, versions releases
  by date (YY.MM.DD, compatible with the installed updater and the Android versionCode), cuts the release with
  `Prepare-Release.ps1`, builds, then pushes main and the tag; CI publishes as before.
- Release watcher in `Build-RDPVault.ps1` polls up to 200 seconds for GitHub Actions to start the tag workflow.
- Android lock policy is app-wide: `MainActivity.NotifyActivityStarted/Stopped` (called from OnStart/OnStop of
  MainActivity and RdpSessionActivity) replace the OnPause/OnResume lock logic; the picker grace period
  now ends in a deferred lock; session input feeds the idle timer (`MainActivity.ReportUserActivity`).
- `RdpSessionActivity` lock gate: opaque "Session locked" cover that blocks all input while
  `MainActivity.IsVaultUnlockedForSession` is false, `OnVaultLockStateChanged` from `LockVault` /
  `SwitchToUnlocked`, one automatic unlock request per return from background (`ForegroundGeneration`).
- `MainView.RequestBiometricPrompt` + `_biometricInFlight`: fingerprint prompt only while the vault screen is
  resumed and never twice; notification Resume consumed in `OnNewIntent`; `HandleResumeRemoteDesktopIntent`
  no longer resumes a session before the vault view exists; re-attached MainView with an open vault locks.
- Session toolbar gains `⌂ Vault` (`ShowVaultKeepingSession`); the Back dialog drops its "Back to Vault"
  button. Recovery-code save is skipped if the vault locked while the picker was open. The session sign-in
  prompt calls `BeginExternalActivity` so switching to a password manager does not lock mid-sign-in.
- Android certificates: `RdpLauncher` ignores the vault-wide `SuppressCertWarnings` and uses the profile override,
  else `AppPrefs.KeyVerifyCertificates` (default false -> `/cert:ignore`). Settings checkbox renamed
  `ChkSettingsVerifyCert`; the profile combo reads Default (Settings) / Don't ask / Ask to verify.
- `RdpSessionActivity`: sign-in failure offers "Enter password" (`RetryWithTypedPassword`); sign-in prompt
  "Save password in this connection" -> `MainActivity.PersistProfileSignIn` -> `MainView.PersistProfileSignIn`;
  overlay backdrop + Cancel (`CancelConnecting`); `KeepScreenOn` cleared by the lock cover; `TooltipText` on
  all toolbar pills and the handle; clipboard listener + focus announce.
- `FreeRdpSession.Channels.cs` (new): WinPR PubSub ChannelConnected/Disconnected; RDPGFX ->
  `gdi_graphics_pipeline_init`; CLIPRDR text client with a runtime layout check (FreeRDP 2.11.7 offsets).
- `NativeFreeRdp.cs`: `/gfx`, `+fonts`, `/network:auto`, SupportGraphicsPipeline, AllowFontSmoothing,
  NetworkAutoDetect, ConnectionType 7; gateway same credentials + `GatewayAuthenticate` (slot 56);
  `WaitForNetwork` before each reconnect attempt (`WaitingForNetwork` event); settings with an unknown name
  and no fixed key are skipped.
- `UpdateChecker.Repository` is no longer a constant: `Directory.Build.props` stamps the GitHub repository
  (`GITHUB_REPOSITORY`, else the `origin` remote) into every assembly as AssemblyMetadata `RdpVaultRepository`;
  Release builds fail without it. `Build-RDPVault.ps1` / `UploadAsset.ps1` derive it the same way. The source
  no longer holds a placeholder repository (`dev-user/...`) that broke update checks and release watching.
- Signing material moved out of `%USERPROFILE%\.rdpvault-signing\` to the sibling folder
  `..\Projects_Sensitive_Data\RDP_Encrypt\` (never inside the project); `Build-RDPVault.ps1` and
  `New-UpdateSigningKey.ps1` look there; `signing-env.cmd` uses paths relative to its own folder.
- Releases are built, signed and published from the release PC: `build/app.json` release.publish = "script"
  runs the new `developer_tools/Publish-Local.ps1` (local update-signing key -> `Publish-Release.ps1`); RepoBuild
  gained the "script" publish mode (`Release.PublishWithScript`, resumes an unfinished release). CI keeps only
  the changelog gate, tests, a Windows build, an Android Debug compile check and a dry-run rehearsal; the
  tag-triggered publish job and every signing secret were removed. MIT `LICENSE` and `CODE_SIGNING_POLICY.md`
  (planned SignPath Foundation Authenticode signing for Windows) added.
- Docs: Windows plan to turn off the legacy certificate warning and the April 2026 .rdp-file warning
  (CVE-2026-26151) recorded in `project_structure.txt` SECTION 7; not implemented on Windows yet.

## [2.1.1] - 2026-11-08

### What's new

- RDP Vault now tells you when a newer version is out. It checks quietly once a day (you can turn this off
  in Settings), and you can check by hand at any time from Settings.
- On Windows, the installed app can download the update for you, check that the file is genuine, and then
  restart into the new version. You choose when; nothing restarts on its own.
- After an update, RDP Vault shows a short "What's new" summary once.
- Windows and Android now share one version number, shown in Settings, so you always know which build you
  have.
- Installing over an existing copy is safer: RDP Vault asks before closing a running copy, keeps the old
  version if the install is interrupted, and warns before installing an older version over a newer one.
- Installing no longer asks for administrator permission. It never needed it, and approving it with a
  different account could put RDP Vault into that account instead of yours.
- Android: the update screen reminds you to install over the existing app and never uninstall first,
  because uninstalling deletes the vault on the phone.
- Android: connecting with the phone held upright no longer freezes the session screen.
- Android: release builds are signed with a new key (the old key was exposed). Phones with an older copy
  update in place as usual.
- Many Windows and Android screen and session fixes from the November audits.
- Updates are only installed when they carry the RDP Vault publisher's signature. Even someone who
  took over the project's download page could not push a fake update to you.
- Windows: if a new version fails to install or cannot start, RDP Vault puts the previous version back
  and opens it, and tells you plainly what happened.
- Windows: on shared PCs and Remote Desktop servers, updating no longer waits for, or tries to close,
  RDP Vault windows that belong to other people.
- Android: updates now download inside the app with a progress bar, are checked for the publisher's
  signature, and then open Android's installer directly. You can pause and resume the download.
- "What's new" now shows complete sentences, and after skipping versions you see the changes from every
  version you missed, not only the newest one.
- Windows: closing RDP Vault now waits (up to 10 seconds) for its final cleanup to finish, so the
  traces of your connections are removed even when you close the app right away.
- Windows: "Later" on a downloaded update now hides the update bar; "Check for updates now" brings it
  back. A failed update check no longer hides an update that was already found.
- Windows: "Install and restart" checks again for open Remote Desktop windows after you confirm, and no
  new connection can start while the update is being installed.
- Android: closing "What's new" no longer stops an update that is downloading in the background, and a
  download that finishes while you are away waits for you instead of trying to open the installer unseen.

### Technical

- Single version source: `version.txt` feeds `Directory.Build.props` (`Version`, `AssemblyVersion`,
  `FileVersion`, Android `ApplicationDisplayVersion`). Android `versionCode` = 30000000 + MAJOR*10000 +
  MINOR*100 + PATCH, so it is derived from the source instead of the build clock. Programs and Features
  `DisplayVersion` reads the assembly version.
- New shared `AppVersion`, `ReleaseNotes` and `UpdateChecker` (linked into `RDPVault.Core`). The updater
  only accepts `vMAJOR.MINOR.PATCH` tags (legacy date tags are ignored), only GitHub asset URLs of this
  repository, and verifies the SHA-256 from `SHA256SUMS.txt`. Downloads resume, retry, detect stalls and
  check free disk space first.
- Windows: `UpdateCoordinator` with update bar on the main window, Updates section in Settings
  (`CheckForUpdatesAutomatically`, `SkippedUpdateVersion`, `LastSeenVersion` stored in `VaultSettings`).
  Installed copies download to `%TEMP%\RDPVault-update` and relaunch with `--upgrade --relaunch`; portable
  copies open the release page.
- Installer: copies to `RDPVault.exe.new`, compares hashes, then swaps with `File.Replace` (keeping `.old`
  until success). Downgrade detection via `FileVersionInfo`. No more automatic UAC elevation for
  setup/upgrade/uninstall, and no closing of running copies before the user agrees.
- Android: update banner, update overlay and Updates card in Settings, preferences in `AppPrefs`.
- Release pipeline rewritten: releases are published only from a `vX.Y.Z` tag that matches `version.txt`,
  after the test suite passes; draft → upload → hash check → publish; `SHA256SUMS.txt` attached; notes
  taken from this file; installers retained for the five newest releases per platform (older releases keep
  their notes and tags). `build.cmd` no longer deletes releases or tags; `build-apk.cmd --publish` no
  longer uploads (mismatched assets). Optional Authenticode signing in CI (`WINDOWS_SIGNING_CERT_BASE64` /
  `WINDOWS_SIGNING_CERT_PASS`).
- Signed update manifests: `SHA256SUMS.txt.sig` = ECDSA P-256/SHA-256 (IEEE P1363, base64) over
  `"RDPVault release manifest v1\nversion: X.Y.Z\n" + SHA256SUMS.txt`. Public keys in
  `RDPVault/UpdateSigningKeys.txt` (embedded resource `RDPVault.UpdateSigningKeys.txt`);
  `UpdateChecker.FetchVerifiedHashAsync` refuses a missing/invalid signature or an empty key list.
  `Publish-Release.ps1` signs with `UPDATE_SIGNING_KEY_PEM` and verifies against the same key file;
  `developer_tools/New-UpdateSigningKey.ps1` creates the key outside the repository.
- `Publish-Release.ps1` refuses to publish to a private repository, needs PowerShell 7, publishes only
  `### What's new` on the release page, retries the `/releases/latest` confirmation, and with
  `-SkipIfPublished` re-runs retention for an already complete release. New `-DryRun`, run by the new
  `release-rehearsal` CI job on every push to main.
- `build.cmd` never publishes any more (it runs the unit tests instead; `--publish` exits 2). CI from a
  tag is the only publisher.
- Fixed `ReleaseCommon.ps1` `Invoke-Native` / `Invoke-Gh`: as advanced functions they bound native flags
  (`git -C`, `cat-file -e`, `gh api -X DELETE`) as PowerShell parameters, silently disabling the
  tag-target check and breaking retention deletes. They now take `$args`.
- Installer: `InstallFailedException(PreviousVersionIntact)`; any failure after the `File.Replace` swap
  restores `.old`; `.old` is deleted only by `InstallerService.ConfirmHealthyStart()` from the installed
  copy's `MainWindow`; `LaunchInstalledAndVerify` rolls back and starts the previous version if the new one
  exits before confirming. `UpdateCoordinator.LaunchInstallerAsync` re-hashes the download and reports an
  installer that exits within 2 s.
- Process handling limited to the current Windows session (`SessionId` filter, `taskkill /FI "SESSION eq"`);
  `Program.Main` no longer kills copies for `--setup` / `--upgrade` / `--uninstall`.
- `ReleaseNotes.UserFacingItems` joins indented continuation lines of wrapped bullets;
  `ReleaseNotes.SinceVersion` / `ForBundledUpgrade` build cumulative post-update notes.
- Android: in-app `DownloadVerifiedAsync` into `CacheDir/update`, FileProvider `cache-path update/`,
  `REQUEST_INSTALL_PACKAGES`, `ACTION_MANAGE_UNKNOWN_APP_SOURCES` when needed, then `ACTION_VIEW` to the
  package installer. Free-space check uses the target directory on non-Windows.
- Changelog gate compares the `## [Unreleased]` section between base and head, treats every
  non-documentation file as code, and accepts `[no-changelog]` only when every commit carries it.
  New `AGENTS.md` (+ `CLAUDE.md`, `.github/copilot-instructions.md` pointers).
- Failed update checks retry after one hour instead of every screen change; a private repository is
  reported as such instead of "no release".
- New `RDPVault.Tests` (xUnit): version parsing and ordering, changelog extraction, update evaluation,
  checksum parsing, vault crypto round-trip, V1/V2 format validation.
- CI fails when code changes without a changelog entry.
- Android: signing key rotated with APK Signature Scheme v3 proof-of-rotation (lineage enforced in CI).
- Android: fixed infinite recursion between `ScheduleCollapseTimer()` and `ExpandTopBar()` (portrait ANR).
- Removed unused native libraries (`libsqlcipher.so`, `libzstd-jni`).
- QA audit fixes: gateway certificate pinning, wrong-password accounting, save gate, durable writes, DPAPI
  pins, pipe limits.
- `SessionManager.Dispose` waits up to 10 s for the exit `Sweep`/`DeepSweep` + `ForgetHosts` task;
  previously `desktop.Shutdown()` ended the process before the background sweep ran.
- `UpdateCoordinator.BannerVisible` honours `Dismiss()` in `ReadyToInstall`; a manual check clears the
  dismissal; a failed check keeps `Stage.Available` when a newer `Release` is already known.
- `MainWindow.InstallDownloadedUpdateAsync`: `RefuseUpdateWhileSessionsOpenAsync` before and after the
  confirmation (live sessions or a connect in progress); `_installingUpdate` blocks
  `ValidateAndLaunchProfileAsync` (pipe / shortcut launches) until shutdown.
- Android `MainView.Updates`: `_updateOverlayShowsRelease` separates the What's-new mode of
  `OverlayUpdate` from the release mode (Close only cancels a download in release mode;
  `ApplyUpdateOverlayState` no-ops otherwise); the installer is opened only when
  `MainActivity.IsInForeground`, unlocked and the update overlay is showing; otherwise a toast and a
  "downloaded" banner.
- Build scripts & CI release pipeline: `build.cmd` is now the official-release entry point (preflight: main,
  clean, not behind origin, Unreleased notes, Android SDK + signing keys; version = untagged `version.txt`
  or PATCH+1 via `Prepare-Release.ps1`, restored on failure; clean build of both platforms into `compiled\` +
  tests + v3 rotation lineage verification; commit `release: vX.Y.Z`, push main + annotated tag, then watch
  CI and verify all release assets are live on GitHub Releases). `dev_build.cmd` builds both platforms
  locally into `compiled\` (standalone debug-signed `RDPVault-debug.apk` with `EmbedAssembliesIntoApk=true`
  when signing keys are absent) and never touches git. Both reject unexpected CLI flags, wrap
  `developer_tools/Build-RDPVault.ps1`, and load `signing-env.cmd` themselves (`build-apk.cmd` removed).
  `.github/workflows/build-and-release.yml` runs tests, Windows, Android and `Publish-Release.ps1` directly
  on `windows-latest` with zero `actions/upload-artifact` calls (eliminating Actions artifact storage quota
  failures), and `Publish-Release.ps1` warns rather than failing when publishing to a private repository.
- All build / test logs go to `logs\` (`build.log` / `dev_build.log`, `tests.log`, `TestResults\results.trx`),
  including direct `dotnet test` runs via `RDPVault.Tests.csproj`; every run overwrites previous logs with
  no accumulation, and `logs/` is git-ignored.

## [2026.10.31] - 2026-10-31

Last release with date-based numbering (Windows 1.1.0, Android 2.0.0). Releases before this one were not
recorded in a changelog; `git log` has the details.

### What's new

- Android connects with its own built-in remote desktop engine. No separate remote desktop app,
  accessibility permission or USB debugging is needed any more.
- Many fixes from the October quality audits on both Windows and Android.
