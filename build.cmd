@echo off
set "DOTNET_CLI_FORCE_UTF8_ENCODING=false"
set "DOTNET_CLI_UI_LANGUAGE=en-US"
set "VSCONSOLEOUTPUT=1"
set "SCRIPT_DIR=%~dp0"
pushd "%SCRIPT_DIR%" >nul || exit /b 1

if "%~1"=="--internal-log" goto :run_logged
if exist build.log del /f /q build.log

powershell -NoProfile -Command ^
  "$sw = [System.Diagnostics.Stopwatch]::StartNew();" ^
  "& '%~f0' --internal-log %* 2>&1 | Tee-Object -FilePath build.log;" ^
  "$code = $LASTEXITCODE;" ^
  "$sw.Stop();" ^
  "if (Test-Path build.log) {" ^
  "  $lines = Get-Content -Path build.log;" ^
  "  $warnCount = ($lines | Select-String -Pattern '(?i)\b(warning CS|warning XA|warning\b|\d+ Warning\(s\))' -AllMatches).Matches.Count;" ^
  "  $duration = '{0}m{1:D2}s' -f [int]$sw.Elapsed.TotalMinutes, $sw.Elapsed.Seconds;" ^
  "  $timestamp = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss');" ^
  "  $label = if ($code -ne 0) { 'FAIL' } elseif ($warnCount -gt 0) { 'WARN' } else { 'OK' };" ^
  "  $detail = if ($code -ne 0) { \"- exit code $code\" } elseif ($warnCount -gt 0) { \"- $warnCount warning line(s)\" } else { '- clean success' };" ^
  "  $firstLine = \"$label $detail - RDP Vault build $timestamp ($duration)\";" ^
  "  $body = $lines -join [Environment]::NewLine;" ^
  "  Set-Content -Path build.log -Value ($firstLine + [Environment]::NewLine + $body) -Encoding utf8;" ^
  "};" ^
  "exit $code"
set "RC=%ERRORLEVEL%"

if "%RC%"=="1" (
  echo.
  echo ###########################################################
  echo  BUILD OR TESTS FAILED.
  echo  build.cmd never publishes; no GitHub release was touched.
  echo ###########################################################
)
if "%RC%"=="2" (
  echo.
  echo ###########################################################
  echo  BUILD OK - nothing was published ^(--publish is not supported^).
  echo  Releases come only from CI: push a vX.Y.Z tag.
  echo ###########################################################
)

popd >nul

powershell -NoProfile -ExecutionPolicy Bypass -File "%SCRIPT_DIR%developer_tools\SetConsoleFont.ps1" <nul 2>nul

exit /b %RC%

:run_logged
shift
setlocal enabledelayedexpansion
cd /d "."

rem build.cmd builds and tests; it NEVER publishes. Releases are published only by CI from a vX.Y.Z tag
rem (test gate, release environment, signed manifest; project_structure.txt SECTION 14).
rem --no-publish is still accepted for old habits and changes nothing.
set "WANTS_PUBLISH=0"
if /I "%~1"=="--publish" set "WANTS_PUBLISH=1"

set "PROJECT_FILE=RDPVault\RDPVault.csproj"
set "PROJECT_EXE=RDPVault.exe"
set "OUTPUT_EXE=RDPVault.exe"
set "OUTPUT_DIR=.\compiled"
set "PUBLISH_BASE_ARGS=-p:TreatWarningsAsErrors=true"
rem Self-contained single file. This is NOT a NativeAOT build - see
rem project_structure.txt SECTION 2. The csproj sets PublishAot=false on purpose.
set "PUBLISH_SF_ARGS=-p:PublishSingleFile=true -p:SelfContained=true"
set "DOTNET_LOG_ARGS=-consoleLoggerParameters:Summary"
set "ANDROID_BUILD_SUCCESS=0"
set "ANDROID_BUILD_ATTEMPTED=0"

rem The product version comes from version.txt (read by Directory.Build.props). This script never
rem changes it: use developer_tools\Prepare-Release.ps1 -Version X.Y.Z to cut a release.
set "BUILD_VERSION="
for /f "usebackq delims=" %%D in ("%SCRIPT_DIR%version.txt") do if not defined BUILD_VERSION set "BUILD_VERSION=%%D"
set "BUILD_VERSION=!BUILD_VERSION: =!"
set "TAG=v!BUILD_VERSION!"

echo ###########################################################
echo PRODUCT VERSION: !BUILD_VERSION! ^(release tag !TAG!^)
echo ###########################################################

echo.
echo ###########################################################
echo PURGING PREVIOUS BUILD ARTIFACTS...
echo ###########################################################
call :TERMINATE_PROCESSES
if not exist "%OUTPUT_DIR%" mkdir "%OUTPUT_DIR%"
if exist "%OUTPUT_DIR%\%OUTPUT_EXE%" del /f /q "%OUTPUT_DIR%\%OUTPUT_EXE%" 2>nul
call :CLEAN_ALL

echo.
echo ###########################################################
echo BUILDING RDP Vault: Self-Contained SingleFile win-x64
echo ###########################################################
call :BUILD_SINGLEFILE
if errorlevel 1 exit /b 1

echo.
echo ###########################################################
echo RUNNING UNIT TESTS ^(same gate as CI^)
echo ###########################################################
dotnet test RDPVault.Tests\RDPVault.Tests.csproj -c Release %DOTNET_LOG_ARGS%
if errorlevel 1 (
  echo [ERROR] Unit tests failed.
  exit /b 1
)

if exist "%LOCALAPPDATA%\RdpVaultBuildTools\android-sdk" (
  echo.
  echo ###########################################################
  echo BUILDING RDP Vault: Android APK
  echo ###########################################################
  call :BUILD_ANDROID
  if errorlevel 1 exit /b 1
)

call :VALIDATE_COMPILED_OUTPUT
if errorlevel 1 exit /b 1

echo.
echo ###########################################################
echo SUCCESS: Build completed successfully.
echo.
echo Single EXE: %OUTPUT_DIR%\%OUTPUT_EXE%
if "!ANDROID_BUILD_SUCCESS!"=="1" (
  echo Android APK: %OUTPUT_DIR%\RDPVault.apk
)
echo Log file:   .\build.log  ^(first line: OK / WARN / FAIL verdict^)
echo ###########################################################

if "!WANTS_PUBLISH!"=="1" (
  echo.
  echo [PUBLISH] build.cmd does not publish. To release: Prepare-Release.ps1 -Version X.Y.Z, commit, push main,
  echo           wait for CI, then push the tag vX.Y.Z. CI publishes after its tests and checks pass.
  exit /b 2
)
exit /b 0

:BUILD_SINGLEFILE
set "FINAL_DIR=.\obj\SingleFile_final"
if exist "%FINAL_DIR%" rd /s /q "%FINAL_DIR%"

dotnet publish "%PROJECT_FILE%" -c Release -r win-x64 %PUBLISH_BASE_ARGS% %PUBLISH_SF_ARGS% -o "%FINAL_DIR%" %DOTNET_LOG_ARGS%
if errorlevel 1 exit /b 1

if not exist "%FINAL_DIR%\%PROJECT_EXE%" (
  echo ERROR: Expected single-file EXE was not produced.
  exit /b 1
)

move /y "%FINAL_DIR%\%PROJECT_EXE%" "%OUTPUT_DIR%\%OUTPUT_EXE%" >nul
if errorlevel 1 exit /b 1

call :PURGE_COMPILED_EXTRAS
if errorlevel 1 exit /b 1
if exist "%FINAL_DIR%" rd /s /q "%FINAL_DIR%"
exit /b 0

:BUILD_ANDROID
set "ANDROID_BUILD_ATTEMPTED=1"
set "ANDROID_BUILD_SUCCESS=0"
set "ANDROID_SDK=%LOCALAPPDATA%\RdpVaultBuildTools\android-sdk"
set "JAVA_SDK=%LOCALAPPDATA%\RdpVaultBuildTools\jdk"
if exist "%JAVA_SDK%" set "JAVA_HOME=%JAVA_SDK%"

rem Release signing is read by RDPVault.Android.csproj straight from the environment
rem (ANDROID_KEYSTORE_*, ANDROID_NEXT_KEYSTORE_*, ANDROID_SIGNING_LINEAGE), so no password is ever
rem placed on a command line. Load them first, e.g.:  call "%USERPROFILE%\.rdpvault-signing\signing-env.cmd"
set "KEYSTORE_PARAM="
if not defined ANDROID_NEXT_KEYSTORE_PATH (
  echo ERROR: Android release signing environment not loaded.
  echo        Run: call "%USERPROFILE%\.rdpvault-signing\signing-env.cmd"
  exit /b 1
)

if exist "%OUTPUT_DIR%\RDPVault.apk" del /f /q "%OUTPUT_DIR%\RDPVault.apk" 2>nul
if exist "RDPVault.Android\bin\Release\net9.0-android\com.rdpvault.app-Signed.apk" del /f /q "RDPVault.Android\bin\Release\net9.0-android\com.rdpvault.app-Signed.apk" 2>nul

dotnet build RDPVault.Android\RDPVault.Android.csproj -c Release /p:AndroidSdkDirectory="%ANDROID_SDK%" /p:JavaSdkDirectory="%JAVA_SDK%" !KEYSTORE_PARAM! %DOTNET_LOG_ARGS%
if errorlevel 1 (
  echo [ERROR] Android APK build failed.
  exit /b 1
)
if not exist "RDPVault.Android\bin\Release\net9.0-android\com.rdpvault.app-Signed.apk" (
  echo [ERROR] Expected Android signed APK was not produced.
  exit /b 1
)

copy /y "RDPVault.Android\bin\Release\net9.0-android\com.rdpvault.app-Signed.apk" "%OUTPUT_DIR%\RDPVault.apk" >nul
if errorlevel 1 (
  echo [ERROR] Failed to copy Android signed APK to compiled output directory.
  exit /b 1
)

for /f "delims=" %%A in ('dir /s /b "%ANDROID_SDK%\build-tools\apksigner.bat" 2^>nul') do (
  if exist "%%A" (
    echo [ANDROID] Verifying APK signature:
    call "%%A" verify --print-certs "%OUTPUT_DIR%\RDPVault.apk"
  )
)

set "ANDROID_BUILD_SUCCESS=1"
echo [ANDROID] Freshly signed APK copied to %OUTPUT_DIR%\RDPVault.apk.
exit /b 0

:PURGE_COMPILED_EXTRAS
for /d %%D in ("%OUTPUT_DIR%\*") do rd /s /q "%%~fD" 2>nul
for %%F in ("%OUTPUT_DIR%\*") do (
  if /I not "%%~nxF"=="%OUTPUT_EXE%" if /I not "%%~nxF"=="RDPVault.apk" (
    del /f /q "%%~fF" 2>nul
  )
)
exit /b 0

:VALIDATE_COMPILED_OUTPUT
if not exist "%OUTPUT_DIR%\%OUTPUT_EXE%" exit /b 1
set "EXTRA=0"
for /d %%D in ("%OUTPUT_DIR%\*") do set /a EXTRA+=1
for %%F in ("%OUTPUT_DIR%\*") do (
  if /I not "%%~nxF"=="%OUTPUT_EXE%" if /I not "%%~nxF"=="RDPVault.apk" set /a EXTRA+=1
)
if not "!EXTRA!"=="0" (
  echo ERROR: %OUTPUT_DIR% must contain only %OUTPUT_EXE% and RDPVault.apk; found !EXTRA! extra item^(s^).
  exit /b 1
)
exit /b 0

:TERMINATE_PROCESSES
taskkill /F /IM RDPVault.exe /T 2>nul
dotnet build-server shutdown 2>nul
exit /b 0

:CLEAN_ALL
if exist "RDPVault\bin" rd /s /q "RDPVault\bin" 2>nul
if exist "RDPVault\obj" rd /s /q "RDPVault\obj" 2>nul
if exist "RDPVault.Android\bin" rd /s /q "RDPVault.Android\bin" 2>nul
if exist "RDPVault.Android\obj" rd /s /q "RDPVault.Android\obj" 2>nul
if exist "%OUTPUT_DIR%\RDPVault.apk" del /f /q "%OUTPUT_DIR%\RDPVault.apk" 2>nul
dotnet clean RDPVault\RDPVault.csproj -c Release -r win-x64 --nologo -v q >nul 2>&1
exit /b 0
