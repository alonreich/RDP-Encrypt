# Stack, build, signing, CI and release

Part of the RDP Vault developer docs. Start at [README.md](README.md).

## Stack, build, signing, CI

```text
Language   : C# 12, nullable ON, implicit usings ON, TreatWarningsAsErrors=true (all projects).
SDK pin    : global.json -> 9.0.300, rollForward latestFeature. WHY: a newer default SDK (10.x) makes
             the Android Release restore ask for win-x64 Mono runtime packs that do not exist (NU1102).

Windows (RDPVault\RDPVault.csproj)
  TFM net9.0-windows10.0.19041.0 (WinRT projections for Windows Hello). WinExe. Version from version.txt via Directory.Build.props.
  Packages: Avalonia, Avalonia.Desktop, Avalonia.Themes.Fluent, Avalonia.Fonts.Inter (11.3.22),
            SkiaSharp 3.119.4, Isopoh.Cryptography.Argon2 2.0.0.
  Publish : PublishSingleFile, SelfContained, PublishReadyToRun=false, PublishTrimmed=false,
            PublishAot=false, IncludeNativeLibrariesForSelfExtract=true, EnableCompressionInSingleFile=false.
    WHY no compression: compressed (~56 MB) cost 7-10 s of CPU decompression per launch; uncompressed
        (~115 MB) is memory-mapped, cold start < 600 ms.
    WHY self-extract: libSkiaSharp.dll must be extracted to %TEMP%\.net\RDPVault or startup throws
        DllNotFoundException. NEVER delete that folder while the app runs (windows-runtime.md).
    WHY no AOT/trim: ShellLink.cs COM interop (IShellLinkW/IPersistFile), WinRT projections and
        managed Argon2 break under AOT/trimming. The app is NOT NativeAOT.
  app.manifest: asInvoker. The app never elevates itself; the ONLY administrator prompt is the user-clicked
    Settings button that runs reg.exe (runas) for the .rdp warning policy (connecting.md). Install / upgrade / uninstall are per-user
    (%LOCALAPPDATA%, HKCU). WHY: elevating with a different admin account (over-the-shoulder UAC) put the
    install into THAT account's profile and registry.
  Windows APIs: AesGcm; KeyCredentialManager (Hello); advapi32 CredWriteW/CredDeleteW/CredEnumerateW/
    CredFree; crypt32 CryptProtectData (LocalDataProtection.cs); Registry (mstsc history, UserAssist,
    file association, uninstall entry); IShellLink COM; System.IO.Pipes + mutex
    Local\RDPVault_SingleInstance_<InstanceScopeId>; manage-bde (BitLocker read-out); UdpClient (Wake-on-LAN).

Shared core (RDPVault.Core\RDPVault.Core.csproj, net9.0)
  Links (does not copy) from RDPVault\: AppPaths, Crypto, Models, RecoveryKeyGenerator,
  ConnectionEndpoint, IcmpKnock, VaultValidation, UnlockThrottle, SecurityEnforcer.
  Anything in these files must compile for both Windows and Android (no DPAPI, no WinRT).

Android (RDPVault.Android\RDPVault.Android.csproj)
  TFM net9.0-android (SDK default platform, built against API 34/35), SupportedOSPlatformVersion 28
  (Android 9). WHY 28: StrongBox, Class 3 BiometricPrompt and ClipboardManager.ClearPrimaryClip.
  ApplicationId com.rdpvault.app. versionName = version.txt; versionCode = 300000000 +
  (MAJOR*10000 + MINOR*100 + PATCH)*100 + N (computed from version.txt at build time, so rebuilding old source keeps its
  old code; N = the 4th number of a second release on the same date, else 0; the 300000000 base is above every earlier
  code: the old 30000000 + MAJOR*10000 + MINOR*100 + PATCH, 3 and yyMMddHH builds).
  Versions are dates, YY.M.D. A second release on the same date is YY.M.D.N (N = 1, 2, ...). Apps older than this change
  read only three numbers: they skip such a same-day release and get the next day's one.
  -p:RdpVaultVersionCode=N exists for local experiments only; CI checks the APK's code and name.
  ABIs: arm64-v8a, x86_64. AllowUnsafeBlocks=true (native-to-native frame copy).
  Packages: Avalonia, Avalonia.Android, Avalonia.Themes.Fluent, Avalonia.Fonts.Inter (11.3.22),
            SkiaSharp 3.119.4, Xamarin.AndroidX.Biometric 1.1.0.33.
    WHY explicit SkiaSharp 3.x: Avalonia 11.3 defaults to SkiaSharp 2.88.9, whose Android .so files
        are not 16 KB-page aligned (XA0141; required by Android 16 devices).
  Native libraries (lib\<abi>\*.so, picked up by the SDK's default glob — do NOT also list them as
  AndroidNativeLibrary items, that packs every library twice, XA4301):
    libfreerdp2.so, libfreerdp-client2.so, libwinpr2.so  (the FreeRDP 2 engine the code binds to),
    libfreerdp.so, libfreerdp-client.so, libwinpr.so, libfreerdp-android.so,
    libcrypto.so, libssl.so (OpenSSL), libavcodec.so, libavutil.so, libswresample.so,
    libswscale.so (FFmpeg, LGPL), libc++_shared.so.
    CONSTRAINT: NativeFreeRdp.cs hardcodes FreeRDP 2 LP64 struct offsets (rdpContext/rdp_freerdp
    slots, rdpGdi.primary @40, gdiBitmap.hdc @288, GDI_DC.hwnd @48, GDI_WND.ninvalid @4 /
    invalid @8, GDI_RGN x/y/w/h @4/8/12/16, null @20, rdp_update.pointer index 22,
    pPointerSystem @80). They were verified by disassembling the bundled arm64 libfreerdp2.so.
    Re-verify ALL of them on any library change. If a GDI pointer is null the full frame is used.

Build commands (Windows dev machine; prerequisites: .NET 9 SDK, Android workload
`dotnet workload install android`, Android SDK/JDK under %LOCALAPPDATA%\RdpVaultBuildTools):
  Both go through build\RepoBuild, which runs developer_tools\Build-RDPVault.ps1: -Mode Dev for dev_build.cmd;
  for build.cmd first -Mode Preflight as a release check (Android SDK, apksigner, keystores, passwords,
  lineage, update-signing .pem, pwsh; refuses with exit 3 BEFORE any commit or tag) and then -Mode Official
  (clean build, Release-signed APK, lineage verified, apksigner required, never a debug fallback)
  and load ..\Projects_Sensitive_Data\RDP_Encrypt\signing-env.cmd themselves when ANDROID_NEXT_KEYSTORE_PATH is
  not set (values are never printed).
  dev.cmd / dev_build.cmd / build.cmd   ONE identical argument-free wrapper -> build\Bootstrap.ps1 (.NET SDK check,
                          per-user install) -> build\RepoBuild (shared C# tool, build\app.json). dev.cmd builds and
                          launches the Windows app.
  build.cmd               OFFICIAL RELEASE, no prompt, no switches. Refuses with a red RELEASE BLOCKED banner (nothing
                          changed) unless: on main, clean tree, identical to origin/main, tag free, gh signed in,
                          Unreleased has notes, green CI on the commit, leak scan clean. Version: the UTC date
                          YY.M.D, e.g. 26.12.1 (build\app.json version.scheme "day"; one release per day; the
                          installed updater and the Android versionCode formula accept it unchanged). Then unit tests + the signing preflight, Prepare-Release.ps1 cuts the release,
                          commit "release: vX.Y.Z" + annotated tag (undone if the build fails), the build of both
                          platforms into compiled\ (APK signed with the keystores in
                          ..\Projects_Sensitive_Data\RDP_Encrypt), one atomic push of main and the tag, then
                          developer_tools\Publish-Local.ps1 publishes from THIS PC (app.json release.publish
                          "script"): signs SHA256SUMS.txt with the local update-signing key and runs
                          Publish-Release.ps1 (draft, upload, download-back hash check, go live, retention).
                          Signing secrets: rule 12 (security-and-regressions.md). An interrupted publish is finished by running build.cmd again.
  dev_build.cmd           LOCAL build of both platforms into compiled\ + unit tests; no git, no GitHub.
                          Incremental. Without signing keys the APK is standalone debug-signed
                          (EmbedAssembliesIntoApk=true) and saved as compiled\RDPVault-debug.apk (it cannot
                          update the official app). Both scripts take no arguments (preventing old --no-publish
                          habits from triggering a release).
  dotnet test RDPVault.Tests\RDPVault.Tests.csproj   unit tests (also the CI release gate).
  Exit codes: 0 ok, 1 build or tests failed, 3 release refused before anything changed.
  Outputs: compiled\RDPVault.exe, compiled\RDPVault.apk (compiled\ is git-ignored and emptied each run).
  Logs: .\build.log (build\RepoBuild summary of dev.cmd / dev_build.cmd / build.cmd, first line OK / WARN /
        FAIL; the only log in the repo root), logs\tests.log, logs\TestResults\results.trx (direct
        `dotnet test` runs also route there), and from RDPVault.Tests\Run-Tests.ps1: logs\RDPVault.Tests.build.log
        plus one logs\<TestFile>.log and logs\<TestFile>\ (trx) per test file. Every run OVERWRITES them (no
        accumulation); logs\ and build.log are git-ignored.

Android release signing (APK Signature Scheme v1/v2/v3)
  - Release APKs are cryptographically signed using RSA-4096 with APK Signature Schemes v1, v2, and v3.
  - Material lives in ..\Projects_Sensitive_Data\RDP_Encrypt\ (sibling of the project folder; rule 12):
    keystores, lineage, update-signing key and signing-env.cmd (silent; key paths relative to its own folder
    via %~dp0).
  - Variables (read by the csproj straight from the environment; passwords reach apksigner only as
    env:NAME, never on a command line): ANDROID_KEYSTORE_PATH, ANDROID_KEYSTORE_PASS, ANDROID_KEY_ALIAS
    (default rdpvault), ANDROID_KEY_PASS (default = store pass), ANDROID_NEXT_KEYSTORE_PATH,
    ANDROID_NEXT_KEYSTORE_PASS (store + key), ANDROID_NEXT_KEY_ALIAS (default rdpvault),
    ANDROID_SIGNING_LINEAGE.
  - Target RdpVaultRequireReleaseSigning fails any Release build missing a keystore, password, next
    key or lineage. build.cmd refuses to start without them; dev_build.cmd falls back to a debug APK.
  - *.keystore / *.jks / *.pem are git-ignored as a second line of defence (rule 12).

Update manifest signing (both platforms; set up 2026-11-08)
  - Every release carries SHA256SUMS.txt.sig: ECDSA P-256 / SHA-256, IEEE P1363 (r||s), base64, over the
    bytes "RDPVault release manifest v1\nversion: X.Y.Z\n" + SHA256SUMS.txt. The version is signed so an
    old genuine manifest cannot be replayed under a newer tag.
  - Public keys: RDPVault\UpdateSigningKeys.txt (embedded as RDPVault.UpdateSigningKeys.txt in the Windows
    exe and RDPVault.Core). Publish-Release.ps1 verifies its own signature against the same file, so a key
    mismatch fails the release instead of shipping updates nobody can install.
  - Private key: ..\Projects_Sensitive_Data\RDP_Encrypt\rdpvault-update-signing.pem (created by
    developer_tools\New-UpdateSigningKey.ps1, never printed; keep a backup; rule 12).
    Publish-Local.ps1 passes its path as UPDATE_SIGNING_KEY_PATH for one run. Rotation: add the new public key, ship a
    release signed with the old key, then switch keys and drop the old line in a later release.
  - The apps refuse a release with no .sig, a bad signature, or no embedded key; access to this repository alone
    cannot push an installable update. Authenticode (optional, below) is only for SmartScreen.

CI (.github\workflows\build-and-release.yml) — details in build-and-release.md
  - Uses zero actions/upload-artifact calls (single windows-latest runner builds both platforms, runs unit
    tests, and rehearses/publishes directly from compiled\) so GitHub Actions artifact storage quotas never
    block CI or releases.
  - Push to main / pull request: changelog gate + verify job (unit tests, Windows single-file build, Android
    Debug compile check with versionCode / versionName check, and on push Publish-Release.ps1 -DryRun with a
    throwaway key). Publishes NOTHING, signs nothing, needs NO secrets (only GitHub's automatic GITHUB_TOKEN).
    There is no tag-triggered job: releases are published from the release PC (build.cmd, build-and-release.md).
  - The release APK's lineage, versionCode and versionName are verified locally by Build-RDPVault.ps1.
  - Planned (CODE_SIGNING_POLICY.md): Windows Authenticode via SignPath Foundation. That needs the Windows
    file built by GitHub Actions plus one SignPath API token on GitHub (a service credential, not a key);
    the owner must approve that exception to the no-secrets-on-GitHub rule when the time comes.
```

## Release and distribution

```text
Assets per release: RDPVault.exe, RDPVault.apk, SHA256SUMS.txt, SHA256SUMS.txt.sig (build-and-release.md). The
  repository must be PUBLIC for any of this to reach users. Version-agnostic URLs:
  https://github.com/<owner>/<repo>/releases/latest/download/RDPVault.exe
  https://github.com/<owner>/<repo>/releases/latest/download/RDPVault.apk
Repository name: NEVER written in the source (it contains the owner's user name). Directory.Build.props
  (target RdpVaultStampRepository) stamps it into every assembly as AssemblyMetadata "RdpVaultRepository":
  CI uses GITHUB_REPOSITORY, a local build the github.com "origin" remote, or -p:RdpVaultRepository=owner/name.
  Release builds fail without it; UpdateChecker.Repository reads it (empty = "Update checks are not available
  in this build"). Build-RDPVault.ps1 derives the same name from GITHUB_REPOSITORY or origin.
Versioning: version.txt holds the product version (Windows and Android share it). Tag = "v" + version.txt.
  build.cmd sets it to the UTC date YY.M.D (build\app.json version.scheme "day") through Prepare-Release.ps1;
  build\RepoBuild ignores the previous value, so a hand-picked X.Y.Z is replaced at the next build.cmd.
  Directory.Build.props feeds it to every project; the build fails on a malformed value.
Changelog: docs\CHANGELOG.md, Keep-a-Changelog style. "## [Unreleased]" collects entries (security-and-regressions.md rule
  1a). Each version: "### What's new for you" (users; versions before 2026-12-20: "### What's new"; shown in the app and as the release page notes) and
  "### Technical" (developers; only in the file, linked from the release page). Bullets may wrap; indented
  continuation lines belong to the bullet. The file is embedded in the app (RDPVault.CHANGELOG.md) for
  the post-update dialog, which shows every version since the last one the user saw.
Cutting a release:
  build.cmd on a clean, pushed main with green CI (build-and-release.md): date version YY.M.D, release commit + tag,
  signed build into compiled\, push, then Publish-Local.ps1 publishes from this PC.
Publish-Local.ps1 -> Publish-Release.ps1 (PowerShell 7; the ONLY publisher, run by build.cmd on the release PC
  with UPDATE_SIGNING_KEY_PATH = ..\Projects_Sensitive_Data\RDP_Encrypt\rdpvault-update-signing.pem):
  checks tag == version.txt, commit on main, notes present (warns if repository is private), version higher than every
  published release, a published tag is never replaced -> SHA256SUMS.txt -> sign it (UPDATE_SIGNING_KEY_PEM)
  and verify against RDPVault\UpdateSigningKeys.txt -> DRAFT release (invisible to users and the updater)
  -> upload with retries -> download each asset back and compare SHA-256 -> publish + mark latest ->
  confirm /releases/latest (retries) -> retention. Any failure before "publish" deletes the draft and leaves
  the previous release live. Re-running a run whose release is already complete only re-runs retention
  (-SkipIfPublished). -DryRun (release-rehearsal on every push to main) does everything except going
  online and turns release-only blockers into warnings.
  ReleaseCommon.ps1 Invoke-Native / Invoke-Gh take $args (no param block) so native flags like -C, -e and
  -X are never bound as PowerShell parameters.
Retention (Prune-ReleaseAssets.ps1): installers of the 5 newest published releases are kept PER PLATFORM
  (exe and apk counted separately). Older releases lose only RDPVault.exe / RDPVault.apk; their notes,
  tag and SHA256SUMS.txt stay and a "installers removed" line is appended. Runs only after the new
  release is verified (-ExpectNewest). Dry run: Prune-ReleaseAssets.ps1 -Repo <owner/name> -DryRun.
Release notes = the version's "### What's new for you" + Android install warning (never uninstall first) +
  checksum table + signature note + commit + link to the full changelog (technical details).
Legacy: v2026.10.31 and v2026.11.08 are date tags. They are ignored by the update check, sort below every
  vX.Y.Z release, and lose their installers through normal retention.
```

## Release history

```text
Released versions and their notes: docs\CHANGELOG.md (one section per release); the current version is
version.txt. Releases before the changelog: 1.0.0 initial Windows release; 1.1.0 crypto matches spec,
Recovery Code, scoped trace cleaning, Hello foreground fix, real .lnk; 1.2.0 (09-2026) Android biometrics,
auto-lock, FLAG_SECURE, backup share; 2.0.0 (10-2026) Android embeds FreeRDP 2. v2026.10.31 and v2026.11.08
are legacy date tags (see Legacy above).
```
