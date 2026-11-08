@echo off
rem ---------------------------------------------------------------------------
rem  build.cmd - OFFICIAL RELEASE of RDP Vault (Windows + Android).
rem  1. checks: on main, clean tree, pushed, repository public, Android SDK + signing keys
rem  2. next version (patch bump when the current one is already tagged) via Prepare-Release.ps1
rem  3. builds both platforms into .\compiled\ and runs the unit tests
rem  4. commits "release: vX.Y.Z", pushes main and the tag vX.Y.Z
rem  5. CI (tag push) builds, tests, signs and publishes the GitHub release
rem  Log: .\logs\build.log  (plus logs\tests.log, logs\TestResults; overwritten every run)
rem  Exit codes: 0 ok, 1 build/test failure, 3 release refused before anything changed.
rem  Local-only build: dev_build.cmd
rem ---------------------------------------------------------------------------
set "DOTNET_CLI_UI_LANGUAGE=en-US"
set "SCRIPT_DIR=%~dp0"
if not "%~1"=="" (
  echo [RELEASE REFUSED] build.cmd takes no arguments ^(it always cuts an official release^).
  echo For a local-only build without touching git or GitHub, run: .\dev_build.cmd
  exit /b 3
)
pushd "%SCRIPT_DIR%" >nul || exit /b 1
if not exist "logs" mkdir "logs"

powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$ErrorActionPreference = 'Continue'; $w = New-Object System.IO.StreamWriter((Join-Path $PWD 'logs\build.log'), $false, (New-Object System.Text.UTF8Encoding($false))); $w.AutoFlush = $true; try { & (Join-Path $env:SCRIPT_DIR 'developer_tools\Build-RDPVault.ps1') -Mode Release *>&1 | ForEach-Object { $s = [string]$_; Write-Host $s; $w.WriteLine($s) }; $c = $LASTEXITCODE } finally { $w.Dispose() }; exit $c"
set "RC=%ERRORLEVEL%"

popd >nul
powershell -NoProfile -ExecutionPolicy Bypass -File "%SCRIPT_DIR%developer_tools\SetConsoleFont.ps1" <nul 2>nul
if not "%RC%"=="0" pause
exit /b %RC%
