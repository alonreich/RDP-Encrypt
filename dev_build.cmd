@echo off
rem ---------------------------------------------------------------------------
rem  dev_build.cmd - LOCAL build of RDP Vault (Windows + Android). No git, no GitHub, no release.
rem  Builds .\compiled\RDPVault.exe and .\compiled\RDPVault.apk (release-signed when the signing keys
rem  in %USERPROFILE%\.rdpvault-signing exist; otherwise a debug-signed RDPVault-debug.apk), runs the
rem  unit tests. Incremental (no clean) to stay fast.
rem  Log: .\logs\dev_build.log  (plus logs\tests.log, logs\TestResults; overwritten every run)
rem  Official release: build.cmd
rem ---------------------------------------------------------------------------
set "DOTNET_CLI_UI_LANGUAGE=en-US"
set "SCRIPT_DIR=%~dp0"
if not "%~1"=="" (
  echo [ERROR] dev_build.cmd takes no arguments ^(it always builds Windows + Android locally into .\compiled\^).
  exit /b 1
)
pushd "%SCRIPT_DIR%" >nul || exit /b 1
if not exist "logs" mkdir "logs"

powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$ErrorActionPreference = 'Continue'; $w = New-Object System.IO.StreamWriter((Join-Path $PWD 'logs\dev_build.log'), $false, (New-Object System.Text.UTF8Encoding($false))); $w.AutoFlush = $true; try { & (Join-Path $env:SCRIPT_DIR 'developer_tools\Build-RDPVault.ps1') -Mode Dev *>&1 | ForEach-Object { $s = [string]$_; Write-Host $s; $w.WriteLine($s) }; $c = $LASTEXITCODE } finally { $w.Dispose() }; exit $c"
set "RC=%ERRORLEVEL%"

popd >nul
powershell -NoProfile -ExecutionPolicy Bypass -File "%SCRIPT_DIR%developer_tools\SetConsoleFont.ps1" <nul 2>nul
if not "%RC%"=="0" pause
exit /b %RC%
