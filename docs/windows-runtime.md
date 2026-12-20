# Windows runtime flows and trace cleaning

Part of the RDP Vault developer docs. Start at [README.md](README.md).

## Windows runtime flows

```text
Startup (App.OnFrameworkInitializationCompleted is the ONE decision point): --uninstall -> UninstallWindow;
  running from %LOCALAPPDATA%\RDPVault OR vault.rdpv beside the exe -> MainWindow; else SetupWindow.
  Portable first runs never elevate and never kill other instances. --setup / --upgrade never elevate
  and never close a running copy before SetupWindow asks ("RDP Vault is still open"); --uninstall closes
  running copies (it must remove the exe).
Install / upgrade (SetupWindow + InstallerService): shows installed vs this file's version; older file
  -> "Replace a newer version?" danger confirmation; same -> "Reinstall". Copy to RDPVault.exe.new,
  SHA-256 compare with the source, File.Replace onto RDPVault.exe keeping RDPVault.exe.old, verify FileVersion.
  ANY failure after the swap (registry, verification) moves .old back (InstallFailedException says whether
  the previous version is intact; the log never claims it was kept when it was not). .old is deleted only
  by the installed copy reaching MainWindow (InstallerService.ConfirmHealthyStart). Starting the installed
  copy (Finish / --relaunch) goes through LaunchInstalledAndVerify: wait up to 30 s for .old to disappear;
  if the new copy exits first, restore .old, re-register its DisplayVersion and start it. Running copies
  are counted / closed only in the CURRENT Windows session (SessionId filter; taskkill SESSION eq), and
  Program.Main never closes copies for --setup / --upgrade / --uninstall (it runs without the mutex).
  --upgrade starts at once; --relaunch waits up to 15 s for the old window to exit and starts the
  installed copy when done (used by the in-app updater).
Updates (UpdateCoordinator, MainWindow UpdateBar, Settings > Privacy & Updates > Updates):
  automatic check after unlock and then at most once per 24 h while running, only if
  VaultSettings.CheckForUpdatesAutomatically (default on; the last-check time is NOT persisted so the vault
  is not rewritten daily). GET api.github.com/repos/<owner>/<repo>/releases/latest, 20 s timeout;
  only vYY.M.D or vYY.M.D.N tags newer than the running version and with RDPVault.exe count; asset URLs must
  be this repository's release downloads. Bar: What's new / Update now / Skip this version / Later.
  Installed copy: download to %TEMP%\RDPVault-update (resume via Range, 4 retries, 30 s stall timeout,
  free-space check; SHA256SUMS.txt.sig must verify against the embedded publisher keys (build-and-release.md) before
  the SHA-256 from SHA256SUMS.txt is trusted; missing/invalid signature or checksum -> refuse), then
  "Install and restart" (refused while RDP sessions are live, because RDP Vault cleans up after each
  session) re-hashes the file, starts it with --upgrade --relaunch, waits 2 s to make sure it did not exit
  at once (otherwise: error, the running copy stays open) and exits. The live-session / connect-in-progress
  check runs again after the confirmation, and no new launch (pipe / shortcut included) is accepted while
  the update installs. Portable copy: opens the release page.
  Skip stores SkippedUpdateVersion (a manual check clears it). Later hides the bar for that version in every
  stage except Downloading (a manual check shows it again); a failed check keeps an already-found update
  on offer. After an upgrade the first unlock shows the
  bundled "What's new" once for EVERY version after LastSeenVersion up to the current one
  (ReleaseNotes.SinceVersion; skipped for vaults with no profiles).
First run: "Create a new vault" -> Dialogs.CreateVaultAsync (confirmation, 10-char minimum, strength),
  then the Recovery Code screen, which cannot be dismissed until acknowledged. The unlock box NEVER
  creates a vault.
Unlock: password -> Task.Run(SessionManager.UnlockWithPassword) -> cooldown check -> writability check
  (SecurityEnforcer.AttemptBlockedReason: a vault that cannot record a failed attempt refuses unlock
  attempts, fail closed) -> VaultCrypto.Open.
  Recovery Code -> UnlockWithRecoveryCode; sets UnlockedViaRecovery and immediately offers a password
  change WITHOUT asking for the old password (the 256-bit code already proved ownership — demanding the
  forgotten password here was a shipped bug), then offers a fresh code. Declining leaves a warning strip.
  Hello: tried automatically 300 ms after load when a seal for this MachineId exists, and on demand.
Hello prompt focus: KeyCredentialManager cannot take an owner HWND, so its broker window opened behind
  the app and ignored the first fingerprint. Every call is wrapped in SystemPromptFocus.Begin(): activate
  our window, AllowSetForegroundWindow(ASFW_ANY), 120 ms watchdog keeping the broker window
  ("Credential Dialog Xaml Host" / known broker processes only) topmost + focused. The window that may
  raise the prompt calls SystemPromptFocus.SetOwner(hwnd) first. Never call KeyCredentialManager off the
  UI thread or outside that scope.
Vault writes (Windows): one async writer queue (SessionManager.SaveAsync(mutate, rollback) / RunWriterAsync,
  a SemaphoreSlim). UI code applies its change INSIDE the queue on the UI thread, the disk write and every
  Argon2 job (password change, Recovery Code, Hello seal, Hello removal) run on the thread pool; on failure the
  rollback runs. The UI thread never does a synchronous vault write.
Concurrency: SessionManager._gate (Monitor) covers unlock, Save, ChangePassword, Recovery Code, Hello seal
  and Lock/Dispose, so a lock can never wipe the key or payload under a running save. The auto-lock tick
  uses Monitor.TryEnter and retries next second rather than blocking the UI thread.
Auto-lock: 1 s DispatcherTimer created ON THE UI THREAD. Activity = unlock, connect, shortcut creation,
  opening/saving Settings or the editor, pointer/key input in the window. IPC messages are NOT activity.
  Locking never closes RDP windows; the header shows "locks in mm:ss". LockMinutes 0 = never. Settings
  offers 1/5/15/30/60/120/240 min and Never; any other stored value appears as "Custom (N minutes)".
  A connection in progress holds auto-lock off (SessionManager.BeginConnecting / EndConnecting around
  RdpLauncher.LaunchAsync and MainWindow's launch + connection check); the idle clock restarts when it ends.
  RdpProfile.Clone() deep-copies the encrypted password buffers, so a lock wiping the vault copy can never
  blank a launch copy or an edit-rollback copy.
Lock / exit: snapshot live cert pins, zero masterKey, drop payload, raise Locked, optional KillAll,
  Sweep or DeepSweep, ForgetHosts (on exit, SessionManager.Dispose waits up to 10 s for that sweep so the
  process does not end before it runs). Lock closes every window MainWindow owns and says unsaved changes were
  discarded. Closing with live sessions asks first; if the last session ended while that prompt was open,
  "Close anyway" exits at once instead of waiting for a SessionEnded that will never come.
  Recovery Code unlock shows any still-pending Recovery Code first, then the password-reset offer
  (never both dialogs at once).
Brute force: from the 5th failure each attempt waits min(60, 2^(n-4)) s (2, 4, 8 ... 60), counter in the
  vault file; the lock screen counts the cooldown down live and blocks input until it ends.
  Self-destruct: OFF by default, needs an existing Recovery Code and typed ERASE, MaxAttempts 5-500;
  fires by overwriting vault, .bak and .tmp with random bytes, then deleting them.
Single instance: mutex Local\RDPVault_SingleInstance_<InstanceScopeId>; pipe RDPVault_Show_<sessionId>_<InstanceScopeId>
  (CurrentUserOnly; session + exe-dir scope keeps installed and portable copies apart). A second instance
  sends "SHOW" or "LAUNCH:<profileId>" and exits. Server: at most 4 instances, 1 KiB message, 2 s read
  deadline, cancelled on Dispose; LAUNCH accepts only an exact 32-hex profile id and at most one per 2 s.
After connect: VaultSettings.AfterConnect (Settings > Connections): Minimize (default; minimise +
  HWND_BOTTOM), CloseAndLock (same as "Close anyway": hide, lock, stay running invisibly for session cleanup,
  exit when the last session ends; starting RDPVault.exe again shows the window), KeepOpen (window launches
  only). Applied once the connection check passed (MainWindow.ApplyAfterConnect). CloseAndLock falls back to
  Minimize while a dialog is open (OwnedWindows). A launch requested while Settings is open waits until
  Settings closes (MainWindow._settingsWindow), so unsaved Settings edits are never thrown away.
Shortcuts: real .lnk -> RDPVault.exe --launch <profileId>; .rdpvlink -> RDPVault.Link kept for legacy.
  Unlocked: connect, then minimise the vault (SW_MINIMIZE + HWND_BOTTOM) so mstsc keeps the foreground.
  Locked: show the vault, connect after unlock, then minimise. Shortcut launches never steal focus back.
USB removal: 2 s poll of ExeDir / ProcessPath; 3 CONSECUTIVE misses (UsbMissesBeforeShutdown, ~6 s) required (a single transient
  miss used to kill every session). Then UsbRemoved, Lock (kill sessions per setting), DeepSweep and
  Environment.Exit(0) — off the UI thread after a 2.5 s grace so the message renders.
Uninstall: default KEEP (vault + .bak copied to Documents\RDP Vault Backups first); erase needs typed
  ERASE; --quiet always keeps.
```

## Trace cleaning (TraceCleaner.cs)

```text
Every step is TryRun-wrapped (cleanup never crashes or blocks) and runs off the UI thread. Sweep() after
each RDP window closes, on unlock, lock and exit; DeepSweep() = Sweep() + credential wipe. Results are
reported via SweepReport (inspected / cleaned / locked-and-queued).
Host matching is whole-name (ContainsHost): "pc1" never matches "pc10" or the "SRV" in "TERMSRV".
Hosts and temp files of LIVE sessions are always exempt (their Servers\<host>\CertHash must survive).
OwnHostsOnly (default): Terminal Server Client MRU/Default values and Servers subkeys naming a vault
  host; Documents\Default.rdp only if it names a vault host; jump lists containing "mstsc" + a vault
  host; Recent items rdpv_* or naming a vault host; %TEMP%\rdpv_*.rdp always; UserAssist / Prefetch
  untouched; saved TERMSRV/* credentials naming a vault host only with DeepSweep.
Everything (opt-in, spelled out in Settings): all MRU / Servers / Default, every mstsc jump list, every
  *.rdp* in Recent, UserAssist ROT13 mstsc counters, MSTSC.EXE-*.pf, every TERMSRV/* credential.
Never touched: event logs, server-side logs, anything outside the user profile, and %TEMP%\.net bundle
  extraction folders (deleting them while running breaks SkiaSharp; only uninstall cleans them).
```
