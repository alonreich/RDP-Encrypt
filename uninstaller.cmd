@echo off
setlocal
echo =========================================
echo  UNINSTALLING RDP VAULT
echo =========================================

rem Auto-elevate via UAC if not already running as administrator
net session >nul 2>&1
if %errorLevel% neq 0 (
    echo Requesting administrative privileges via UAC...
    powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process cmd.exe -ArgumentList '/c `\"%~f0`\" %*' -Verb RunAs"
    exit /b
)

echo Terminating active Vault instances...
taskkill /F /IM RDPVault.exe /T >nul 2>&1

set "INSTALL_DIR=%LOCALAPPDATA%\RDPVault"
set "REG_PATH=HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\RDPVault"

echo Removing registry hooks...
reg delete "%REG_PATH%" /f >nul 2>&1
reg delete "HKCU\Software\Classes\.rdpvlink" /f >nul 2>&1
reg delete "HKCU\Software\Classes\RDPVault.Link" /f >nul 2>&1

echo Removing shortcuts...
del /f /q "%USERPROFILE%\Desktop\RDP Vault.lnk" >nul 2>&1
rd /s /q "%APPDATA%\Microsoft\Windows\Start Menu\Programs\RDP Vault" >nul 2>&1

echo Scrubbing temporary RDP configuration traces...
del /f /q "%TEMP%\rdpv_*.rdp" >nul 2>&1

if exist "%INSTALL_DIR%\vault.rdpv" (
    echo Rescuing your vault to Documents\RDP Vault Backups...
    mkdir "%USERPROFILE%\Documents\RDP Vault Backups" 2>nul
    set "STAMP="
    for /f "usebackq delims=" %%T in (`powershell -NoProfile -Command "Get-Date -Format 'yyyy-MM-dd_HHmmss'"`) do set "STAMP=%%T"
    if not defined STAMP set "STAMP=%RANDOM%"
    set "RESCUE_BASE=%USERPROFILE%\Documents\RDP Vault Backups\vault-%STAMP%"
    if exist "%RESCUE_BASE%.rdpv" set "RESCUE_BASE=%RESCUE_BASE%-%RANDOM%"
    copy "%INSTALL_DIR%\vault.rdpv" "%RESCUE_BASE%.rdpv" >nul
    if exist "%INSTALL_DIR%\vault.rdpv.bak" (
        copy "%INSTALL_DIR%\vault.rdpv.bak" "%RESCUE_BASE%.rdpv.bak" >nul
    )
)

echo SUCCESS: RDP Vault cleanly uninstalled.
echo Closing window and cleaning directory...

ping 127.0.0.1 -n 2 >nul
cd /d "%USERPROFILE%"
(goto) 2>nul & rd /s /q "%INSTALL_DIR%"
