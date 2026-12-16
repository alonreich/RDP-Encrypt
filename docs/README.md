# RDP Vault developer docs (start here)

Source of truth for every AI agent and human working on this project. These docs describe CURRENT
behaviour only; history lives in git and in [CHANGELOG.md](CHANGELOG.md). If code and docs disagree, one
of them is a bug (see [security-and-regressions.md](security-and-regressions.md)).

## Hard rules (always apply)

- Never weaken the vault crypto ([vault-crypto.md](vault-crypto.md)) and never reintroduce anything on the
  regression list ([security-and-regressions.md](security-and-regressions.md), always read it).
- No secret on disk outside vault.rdpv. Signing keys, keystores and passwords live only in
  `..\Projects_Sensitive_Data\RDP_Encrypt\` (rule 12 in security-and-regressions.md).
- Every code change adds lines to `## [Unreleased]` in [CHANGELOG.md](CHANGELOG.md) and updates the module
  below that describes the changed behaviour (rules 1 and 1a).
- Releases only through build.cmd on the release PC ([build-and-release.md](build-and-release.md)).

## Where to look

| Task | Read |
| --- | --- |
| Vault format, KDF, cipher, save / .bak, errors | [vault-crypto.md](vault-crypto.md) |
| Windows startup, install / update, unlock, lock, auto-lock, single instance, USB, trace cleaning | [windows-runtime.md](windows-runtime.md) |
| Connect pipeline, WOL, knock, .rdp file, session credentials, cert pins | [connecting.md](connecting.md) |
| Windows windows, dialogs, theme, keyboard, accessibility | [windows-ui.md](windows-ui.md) |
| Android app, hardware seal, lock policy, FreeRDP session | [android.md](android.md), design: [android-architecture.md](android-architecture.md) |
| Threat model, change rules, regression list, known gaps, verification status | [security-and-regressions.md](security-and-regressions.md) |
| Stack, packages, build commands, logs, signing, CI, versioning, publishing, retention | [build-and-release.md](build-and-release.md) |
| What changed in each release | [CHANGELOG.md](CHANGELOG.md) |
| End-user manual | [../README.md](../README.md) |

## Summary

```text
- RDP Vault stores RDP connection profiles (host, port, user, optional password) in ONE encrypted
  file, vault.rdpv (AES-256-GCM, Argon2id). Same file format on Windows and Android.
- Windows: self-contained single-file Avalonia app. Launches mstsc.exe, injects the password as a
  session-scoped Windows credential, then removes the local traces mstsc leaves. Auto-lock, Windows
  Hello (TPM) quick unlock, Recovery Code, optional self-destruct, desktop shortcuts.
- Android: Avalonia companion app with an EMBEDDED native FreeRDP 2 engine (no external RDP app, no
  Accessibility Service, no ADB). Master key sealed in Android Keystore / StrongBox behind Class 3
  biometrics. Remote desktop renders to a TextureView (trackpad / direct touch, keys bar, IME).
- Before changing anything read vault-crypto.md + windows-runtime.md + android.md + security-and-regressions.md. Never weaken the crypto, never write a
  secret to disk outside vault.rdpv, never reintroduce an item from the regression list (security-and-regressions.md).
```

## Product context

```text
Target user connects over RDP to their own / company PCs and wants:
  (a) no residue on the PC they launch from (a later user cannot see which hosts were contacted);
  (b) one-click connect to a stored host:port, password optionally saved;
  (c) auto re-lock after inactivity WITHOUT killing running RDP sessions;
  (d) Windows Hello / fingerprint unlock on trusted devices;
  (e) desktop shortcuts; (f) a way back in after forgetting the master password.
Windows usage: portable (exe + vault.rdpv on a USB stick) or installed to %LOCALAPPDATA%\RDPVault by
the built-in installer. One instance per Windows session (named mutex + named pipe).
```

## Repository map

```text
RDP_Encrypt\
├── docs\                        README.md (start here) + one module per area (index in README.md),
│                                android-architecture.md (Android design), CHANGELOG.md (build-and-release.md)
├── project_structure.txt        one-line pointer to docs\README.md (old links keep working)
├── README.md                    end-user manual      THIRD_PARTY_LICENSES.md  FreeRDP/OpenSSL/FFmpeg/MIT notices
├── AGENTS.md  CLAUDE.md  .github\copilot-instructions.md   agent rules (this project + shared order of work)
├── build.cmd (official release)  dev_build.cmd (local only)  dev.cmd (build + launch)  installer.cmd  uninstaller.cmd
├── build\                       Bootstrap.ps1 (.NET SDK check), RepoBuild\ (shared build tool), app.json (its config)
├── build.log                    build\RepoBuild summary of the last build (git-ignored, overwritten)
├── logs\                        build / test logs, overwritten every run (git-ignored)
├── global.json (SDK pin)   version.txt (product version, build-and-release.md)   .gitattributes (adb\ via Git LFS)
├── Directory.Build.props        version.txt -> Version/AssemblyVersion/FileVersion for every project
├── .github\workflows\build-and-release.yml
├── adb\                         Android platform tools (adb.exe + DLLs, Git LFS)
├── developer_tools\             Find_and_Remove_Comments.cmd (lists comments, asks y/n),
│                                Sanitize_Check.cmd (leak check before every commit),
│                                Pull_Code_files.py (stages <=10 files for AI chat),
│                                Build-RDPVault.ps1 (engine of build.cmd / dev_build.cmd),
│                                assemble-apk.cmd,
│                                ReleaseCommon.ps1, Prepare-Release.ps1 (cut changelog + version),
│                                Publish-Release.ps1 (safe publish / -DryRun rehearsal),
│                                Prune-ReleaseAssets.ps1 (five-per-platform retention),
│                                Test-ChangelogUpdated.ps1 (CI gate), New-UpdateSigningKey.ps1
│                                (creates the update-manifest key; private half stays outside the repo),
│                                UploadAsset.ps1 (LEGACY, no longer called by any script)
├── AvaloniaPort\                LEGACY prototype — not built, not shipped
├── RDPVault.Core\RDPVault.Core.csproj   (links the shared files listed in build-and-release.md + AppVersion,
│                                         ReleaseNotes, UpdateChecker; embeds docs\CHANGELOG.md)
├── RDPVault.Tests\                xUnit tests on RDPVault.Core (version, changelog, update check,
│                                 vault crypto round-trip, format validation, QaAuditTests: save /
│                                 backup / crash-leftover chaos cases; Skip = "QA #n" marks a known open
│                                 defect). Run-Tests.ps1 runs each test file and overwrites
│                                 logs\<TestFile>.log + logs\<TestFile>\ (trx) every run.
├── RDPVault.Android\
│   ├── AndroidManifest.xml      permissions, configChanges, RdpSessionActivity, FileProvider
│   ├── MainActivity.cs          AvaloniaActivity host: lifecycle, auto-lock, FLAG_SECURE, keep-awake,
│   │                            certificate-pin persistence, notification intents
│   ├── App.axaml(.cs)           SingleView startup
│   ├── Directory.Build.targets  package / asset build settings
│   ├── RDPVault.Android.csproj  (signing, see build-and-release.md)
│   ├── Activities\RdpSessionActivity.cs  FreeRDP session UI (TextureView, gestures, keys bar, IME,
│   │                                     prompts, reconnect, failure dialogs)
│   ├── Rdp\NativeFreeRdp.cs     P/Invoke + FreeRdpSession (connect loop, callbacks, GDI, reconnect)
│   ├── Rdp\FreeRdpSession.Channels.cs  channel wiring: RDPGFX graphics pipeline, CLIPRDR text clipboard
│   ├── Rdp\RdpSessionBridge.cs  in-memory hand-off of RdpSessionConfig (password as char[])
│   ├── Rdp\RdpLauncher.cs       builds RdpSessionConfig from a profile, starts RdpSessionActivity
│   ├── Net\HostProbe.cs         TCP reachability (dual-stack), private/LAN host check,
│   │                            WOL-capable network check, directed-broadcast addresses
│   ├── Platform\AppPrefs.cs     device-local NON-SECRET SharedPreferences
│   ├── Platform\AppLog.cs       in-memory diagnostic log
│   ├── Security\AndroidHardwareKeyStore.cs  Keystore/StrongBox wrap keys + BiometricPrompt.CryptoObject
│   ├── Services\RdpSessionService.cs        foreground service (connectedDevice) for a live session
│   ├── Views\MainView.axaml(.cs)            vault UI (setup, unlock, list, editor, settings, overlays)
│   ├── Views\MainView.Updates.cs            update check, verified download, installer hand-off
│   ├── lib\arm64-v8a\, lib\x86_64\          native libraries (build-and-release.md)
│   └── Resources\ values\ (styles.xml, strings.xml), drawable\ (icon.png, ic_stat_vault.xml),
│                  xml\ (data_extraction_rules.xml, file_paths.xml), mipmap-*\ (launcher icons)
└── RDPVault\  (Windows)
    ├── RDPVault.csproj, app.manifest, Assets\icon.ico
    ├── AppPaths.cs              the ONLY place file names / paths live
    ├── Crypto.cs                VaultCrypto: KDF, AES-GCM, recovery wrap, TPM seal, atomic save
    ├── Models.cs                RdpProfile, VaultSettings, VaultPolicy, FailState, VaultFile,
    │                            TriStateOverride, MacAddressHelper, VaultMemoryGuard, JSON source-gen
    ├── RecoveryKeyGenerator.cs  class RecoveryCode (generate / normalise / format)
    ├── VaultValidation.cs       structural validation of vault / backup bytes (16 MB cap)
    ├── ConnectionEndpoint.cs    host:port parsing, bracketed IPv6, RD Gateway authority
    ├── IcmpKnock.cs             ICMP / TCP / HTTP port-knock engine
    ├── UnlockThrottle.cs        failure delay curve       SecurityEnforcer.cs  throttle, self-destruct, BitLocker
    ├── WindowsHello.cs          TPM signature + reproducibility check
    ├── SystemPromptFocus.cs     forces the Hello prompt to the foreground
    ├── LocalDataProtection.cs   DPAPI wrapper for pending_certs.dat + endpoint digest
    ├── TraceCleaner.cs          scoped residue removal, SweepReport
    ├── WindowsConnectionPreparation.cs  Windows wake and knock order, transports, countdowns
    ├── RdpLauncher.cs           .rdp generation, mstsc launch, session credentials,
    │                            cert pinning, live-session tracking, connection probe
    ├── ShortcutGenerator.cs, ShellLink.cs   .lnk creation (--launch <profileId>)
    ├── SessionManager.cs        vault state, unlock/lock, timers, single-instance pipe server
    ├── InstallerService.cs      install / uninstall / file association; staged .new + File.Replace
    │                            swap with .old rollback, installed-version detection
    ├── AppVersion.cs, ReleaseNotes.cs, UpdateChecker.cs   shared (linked into Core): version parsing,
    │                            changelog extraction, GitHub update check + verified resumable download
    │                            (repository name stamped at build time, build-and-release.md)
    ├── UpdateCoordinator.cs     Windows update state machine (check, download, install-and-restart)
    ├── Program.cs               entry point, mutex + pipe client, portable cold start
    ├── Dialogs.cs               code-built dialogs
    ├── RdpFileWarning.cs        reads / sets (one UAC prompt) the Windows .rdp warning policy
    ├── UiPalette.cs             theme brushes for code + high-contrast replacement
    ├── UpdateSigningKeys.txt    public update-signing keys (embedded)
    └── App, MainWindow, ProfileEditorWindow, SettingsWindow, SetupWindow, UninstallWindow (.axaml/.cs)
Generated / git-ignored: compiled\, logs\, publish\, bin\, obj\, *.log, TestResults\.
```
