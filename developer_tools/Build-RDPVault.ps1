param(
    [ValidateSet('Dev', 'Release', 'Official', 'Preflight')][string]$Mode = 'Dev'
)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/ReleaseCommon.ps1"

$Root = $script:RepoRoot
$Compiled = Join-Path $Root 'compiled'
$Logs = Join-Path $Root 'logs'
$ExeOut = Join-Path $Compiled 'RDPVault.exe'
$ApkOut = Join-Path $Compiled 'RDPVault.apk'
$DebugApkOut = Join-Path $Compiled 'RDPVault-debug.apk'
$BuildTools = Join-Path $env:LOCALAPPDATA 'RdpVaultBuildTools'

function Resolve-FirstExistingPath([string[]]$Candidates) {
    foreach ($c in $Candidates) {
        if ($c -and (Test-Path -LiteralPath $c)) { return $c }
    }
    return $null
}

$AndroidSdk = Resolve-FirstExistingPath @(
    (Join-Path $BuildTools 'android-sdk'),
    $env:ANDROID_HOME,
    $env:ANDROID_SDK_ROOT,
    $(if ($env:LOCALAPPDATA) { Join-Path $env:LOCALAPPDATA 'Android\Sdk' } else { $null })
)
$Jdk = Resolve-FirstExistingPath @(
    (Join-Path $BuildTools 'jdk'),
    $env:JAVA_HOME,
    'C:\Program Files\Microsoft\jdk-17'
)
$SigningEnv = Join-Path (Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'Projects_Sensitive_Data\RDP_Encrypt') 'signing-env.cmd'
$Repo = if ($env:GITHUB_REPOSITORY) { $env:GITHUB_REPOSITORY } else { (([string](git -C (Split-Path $PSScriptRoot -Parent) remote get-url origin 2>$null)) -replace '^.*github\.com[:/]', '' -replace '\.git/?$', '').Trim() }
if (-not $Repo) { throw 'Cannot tell the GitHub repository: no GITHUB_REPOSITORY and no github.com origin remote.' }
$sw = [Diagnostics.Stopwatch]::StartNew()

function New-Refusal([string]$Message) {
    $e = New-Object System.InvalidOperationException $Message
    $e.Data['RdpVaultRefused'] = $true
    return $e
}

function Banner([string]$Text) {
    Write-Host ''
    Write-Host '###########################################################'
    Write-Host $Text
    Write-Host '###########################################################'
}

function Run {
    if ($args.Count -lt 1) { throw 'Run needs an executable.' }
    $exe = [string]$args[0]
    $rest = @()
    if ($args.Count -gt 1) { $rest = @($args[1..($args.Count - 1)] | ForEach-Object { [string]$_ }) }
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { & $exe @rest 2>&1 | ForEach-Object { Write-Host "$_" } }
    finally { $ErrorActionPreference = $old }
    if ($LASTEXITCODE -ne 0) { throw "$exe $($rest -join ' ') failed (exit $LASTEXITCODE)." }
}

function Invoke-Git { Invoke-Native git.exe -C $Root @args }

function Remove-PathQuietly([string]$Path) {
    if (Test-Path -LiteralPath $Path) { Remove-Item -LiteralPath $Path -Recurse -Force -ErrorAction SilentlyContinue }
}

function Import-SigningEnvironment {
    if ($env:ANDROID_NEXT_KEYSTORE_PATH) { return $true }
    if (-not (Test-Path -LiteralPath $SigningEnv)) { return $false }
    Write-Host "Loading the Android signing environment from $SigningEnv (values are not printed)."
    $lines = & cmd.exe /d /c "call `"$SigningEnv`" >nul 2>&1 && set"
    foreach ($line in $lines) {
        $i = $line.IndexOf('=')
        if ($i -le 0) { continue }
        $name = $line.Substring(0, $i)
        if ($name -like 'ANDROID_*') { Set-Item -Path "Env:$name" -Value $line.Substring($i + 1) }
    }
    return [bool]$env:ANDROID_NEXT_KEYSTORE_PATH
}

function Stop-CompiledCopies {
    $currentSession = [Diagnostics.Process]::GetCurrentProcess().SessionId
    $prefix = $Compiled.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    foreach ($p in @(Get-Process -Name 'RDPVault' -ErrorAction SilentlyContinue)) {
        try {
            if ($p.SessionId -eq $currentSession -and $p.Path -and $p.Path.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
                Write-Host "Closing the copy running from compiled\ (PID $($p.Id)) so it can be replaced."
                $p.Kill()
                $p.WaitForExit(5000) | Out-Null
            }
        } catch { }
    }
}

function Get-ReleasePlan {
    Banner 'CHECKING THAT A RELEASE CAN BE MADE...'
    try { Invoke-Native git.exe --version | Out-Null } catch { throw (New-Refusal 'git is not installed or not on PATH.') }

    $branch = (Invoke-Git rev-parse --abbrev-ref HEAD | Select-Object -Last 1).Trim()
    if ($branch -ne 'main') { throw (New-Refusal "Releases are made from main; you are on '$branch'.") }

    $dirty = @(Invoke-Git status --porcelain -- . ':(exclude)developer_tools/test-window.json')
    if ($dirty.Count -gt 0) {
        throw (New-Refusal ("The working tree has uncommitted changes. Commit or stash them first:`n  " + ($dirty -join "`n  ")))
    }

    Write-Host 'Fetching origin...'
    Invoke-Git fetch origin main --tags --quiet | Out-Null
    $ahead = $true
    try { Invoke-Git merge-base --is-ancestor origin/main HEAD | Out-Null } catch { $ahead = $false }
    if (-not $ahead) { throw (New-Refusal 'Local main is behind or has diverged from origin/main. Pull first.') }

    if (Get-Command gh -ErrorAction SilentlyContinue) {
        $vis = ''
        try { $vis = (Invoke-Native gh repo view $Repo --json visibility -q .visibility | Select-Object -Last 1).Trim() } catch { }
        if ($vis -eq 'PRIVATE') {
            Write-Host "[WARN] GitHub repository $Repo is PRIVATE: releases will be published for authenticated GitHub access, though unauthenticated in-app update checks require a public repository."
        } elseif ($vis) {
            Write-Host "Repository visibility: $vis"
        } else {
            Write-Host '[WARN] Could not read the repository visibility with gh.'
        }
    } else {
        Write-Host '[WARN] gh is not installed; CI progress will not be watched locally.'
    }

    $current = Read-ProductVersion
    $changelog = Read-TextLf $script:ChangelogPath
    $remoteTag = @(Invoke-Git ls-remote --tags origin "refs/tags/v$current" | Where-Object { $_ -match '\S' })
    $hasSection = [bool](Get-ChangelogSection $changelog $current)

    if ($remoteTag.Count -gt 0) {
        $parts = $current.Split('.')
        $patch = [int]$parts[2] + 1
        if ($patch -gt 99) { throw (New-Refusal "v$current is released and the patch number cannot go above 99. Run Prepare-Release.ps1 -Version with a new minor version.") }
        $next = "$($parts[0]).$($parts[1]).$patch"
        $prepare = $true
        Write-Host "v$current is already published; this release will be v$next."
    } elseif ($hasSection) {
        $next = $current
        $prepare = $false
        Write-Host "v$current is prepared in docs\CHANGELOG.md but not tagged yet; releasing it."
    } else {
        $next = $current
        $prepare = $true
        Write-Host "v$current has not been released yet; releasing it."
    }

    if ($prepare) {
        $unreleased = Get-ChangelogSection $changelog 'Unreleased'
        if (-not $unreleased -or (Get-UserFacingItemCount $unreleased) -eq 0) {
            throw (New-Refusal "docs\CHANGELOG.md has no '### What's new for you' lines under Unreleased. Record the changes before releasing.")
        }
    }

    $localTag = @(Invoke-Git tag --list "v$next" | Where-Object { $_ -match '\S' })
    if ($localTag.Count -gt 0 -and -not $prepare) {
        $tagCommit = (Invoke-Git rev-list -n 1 "v$next" | Select-Object -Last 1).Trim()
        $head = (Invoke-Git rev-parse HEAD | Select-Object -Last 1).Trim()
        if ($tagCommit -ne $head) { throw (New-Refusal "A local tag v$next already exists on another commit. Delete it (git tag -d v$next) or check it.") }
    } elseif ($localTag.Count -gt 0) {
        throw (New-Refusal "A local tag v$next already exists. Delete it (git tag -d v$next) or check it.")
    }

    if (-not $AndroidSdk) { throw (New-Refusal "An official release needs the Android SDK (expected under $BuildTools\android-sdk or ANDROID_HOME).") }
    if (-not (Import-SigningEnvironment)) { throw (New-Refusal "An official release needs the Android signing environment ($SigningEnv).") }

    return [pscustomobject]@{ Version = $next; Prepare = $prepare }
}

function Build-Windows([bool]$Clean) {
    Banner 'BUILDING RDP Vault: Windows (self-contained single file, win-x64)'
    if ($Clean) {
        Remove-PathQuietly (Join-Path $Root 'RDPVault\bin')
        Remove-PathQuietly (Join-Path $Root 'RDPVault\obj')
    }
    $stage = Join-Path $Root 'obj\SingleFile_final'
    Remove-PathQuietly $stage
    Run dotnet publish (Join-Path $Root 'RDPVault\RDPVault.csproj') -c Release -r win-x64 `
        '-p:PublishSingleFile=true' '-p:SelfContained=true' -o $stage -nologo '-consoleLoggerParameters:Summary'
    $exe = Join-Path $stage 'RDPVault.exe'
    if (-not (Test-Path -LiteralPath $exe)) { throw 'The Windows build did not produce RDPVault.exe.' }
    Move-Item -LiteralPath $exe -Destination $ExeOut -Force
    Remove-PathQuietly $stage
    Write-Host "Windows: $ExeOut"
}

function Invoke-Tests {
    Banner 'RUNNING UNIT TESTS (same gate as CI) -> logs\tests.log'
    $results = Join-Path $Logs 'TestResults'
    Remove-PathQuietly $results
    $testLog = Join-Path $Logs 'tests.log'
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $out = & dotnet test (Join-Path $Root 'RDPVault.Tests\RDPVault.Tests.csproj') -c Release -nologo `
            --logger 'trx;LogFileName=results.trx' --results-directory $results 2>&1 | ForEach-Object { "$_" }
        $code = $LASTEXITCODE
    } finally { $ErrorActionPreference = $old }
    $out = @($out)
    [IO.File]::WriteAllLines($testLog, [string[]]$out, (New-Object Text.UTF8Encoding($false)))
    $out | Select-Object -Last 4 | ForEach-Object { Write-Host $_ }
    if ($code -ne 0) { throw "Unit tests failed (exit $code). Details: $testLog" }
}

$UpdateSigningKey = Join-Path (Split-Path $SigningEnv -Parent) 'rdpvault-update-signing.pem'

function Get-Apksigner {
    if (-not $AndroidSdk) { return $null }
    return Get-ChildItem -Path (Join-Path $AndroidSdk 'build-tools') -Filter 'apksigner.bat' -Recurse -ErrorAction SilentlyContinue |
           Sort-Object FullName -Descending | Select-Object -First 1
}

function Assert-OfficialReady {
    $missing = @()
    if (-not $AndroidSdk) { $missing += "the Android SDK ($BuildTools\android-sdk or ANDROID_HOME)" }
    elseif (-not (Get-Apksigner)) { $missing += 'apksigner from the Android SDK build-tools' }
    if (-not (Import-SigningEnvironment)) {
        $missing += "the Android signing environment ($SigningEnv)"
    } else {
        foreach ($name in 'ANDROID_KEYSTORE_PATH', 'ANDROID_NEXT_KEYSTORE_PATH', 'ANDROID_SIGNING_LINEAGE') {
            $value = [Environment]::GetEnvironmentVariable($name)
            if (-not $value -or -not (Test-Path -LiteralPath $value)) { $missing += "$name (file not found)" }
        }
        foreach ($name in 'ANDROID_KEYSTORE_PASS', 'ANDROID_NEXT_KEYSTORE_PASS') {
            if (-not [Environment]::GetEnvironmentVariable($name)) { $missing += "$name (not set)" }
        }
    }
    if (-not (Test-Path -LiteralPath $UpdateSigningKey)) { $missing += "the update-signing key ($UpdateSigningKey)" }
    if (-not (Get-Command pwsh -ErrorAction SilentlyContinue)) { $missing += 'PowerShell 7 (pwsh)' }
    if ($missing.Count -gt 0) {
        throw (New-Refusal ("An official release needs: " + ($missing -join '; ') + '. Nothing was built, committed, tagged or published.'))
    }
}

function Build-Android([bool]$Clean, [bool]$RequireRelease) {
    Banner 'BUILDING RDP Vault: Android APK (arm64-v8a / x86_64)'
    if (-not $AndroidSdk) {
        throw "Android SDK not found (checked $BuildTools\android-sdk, ANDROID_HOME, and %LOCALAPPDATA%\Android\Sdk)."
    }
    $signed = Import-SigningEnvironment
    if (-not $signed -and $RequireRelease) { throw "Android signing environment not available ($SigningEnv)." }
    $config = if ($signed) { 'Release' } else { 'Debug' }
    if (-not $signed) {
        Write-Host "[WARN] No release signing keys ($SigningEnv). Building a standalone DEBUG-signed APK instead:"
        Write-Host '       it cannot be installed over the official app and is saved as RDPVault-debug.apk.'
    }
    if ($Clean) {
        Remove-PathQuietly (Join-Path $Root 'RDPVault.Android\bin')
        Remove-PathQuietly (Join-Path $Root 'RDPVault.Android\obj')
    }
    $apk = Join-Path $Root "RDPVault.Android\bin\$config\net9.0-android\com.rdpvault.app-Signed.apk"
    Remove-PathQuietly $apk
    $sdkArgs = @("-t:SignAndroidPackage", "-p:AndroidSdkDirectory=$AndroidSdk")
    if (-not $signed) { $sdkArgs += '-p:EmbedAssembliesIntoApk=true' }
    if ($Jdk) { $sdkArgs += "-p:JavaSdkDirectory=$Jdk"; $env:JAVA_HOME = $Jdk }
    Run dotnet build (Join-Path $Root 'RDPVault.Android\RDPVault.Android.csproj') -c $config @sdkArgs -nologo '-consoleLoggerParameters:Summary'
    if (-not (Test-Path -LiteralPath $apk)) { throw "The Android build did not produce $apk." }
    $target = if ($signed) { $ApkOut } else { $DebugApkOut }
    Copy-Item -LiteralPath $apk -Destination $target -Force

    $apksigner = Get-Apksigner
    if (-not $apksigner -and $RequireRelease) { throw 'apksigner was not found, so the release APK signature and lineage cannot be verified.' }
    if ($apksigner) {
        Write-Host '[ANDROID] Verifying the APK signature:'
        Run $apksigner.FullName verify --print-certs $target
        if ($signed) {
            $lineageOut = Invoke-Native $apksigner.FullName lineage --in $target --print-certs
            if (-not ($lineageOut | Where-Object { $_ -match 'Signer #2 in lineage' })) {
                throw 'The Release APK is missing the v3 key-rotation lineage (Signer #2 in lineage).'
            }
            Write-Host '[ANDROID] Verified v3 key-rotation lineage (Signer #2 in lineage).'
        }
    }
    Write-Host "Android: $target"
}

if ($Mode -eq 'Preflight') {
    try {
        Assert-OfficialReady
        Write-Host '[PREFLIGHT] Android SDK, apksigner, keystores, lineage, update-signing key and pwsh are all present.'
        exit 0
    } catch {
        Write-Host "[RELEASE REFUSED] $($_.Exception.Message)"
        exit 3
    }
}

$exitCode = 0
$backupDir = Join-Path $Root 'obj\release-backup'
$prepared = $false
try {
    New-Item -ItemType Directory -Force -Path $Compiled, $Logs | Out-Null
    $plan = $null
    if ($Mode -eq 'Release') { $plan = Get-ReleasePlan }

    if ($plan -and $plan.Prepare) {
        Banner "PREPARING RELEASE v$($plan.Version) (version.txt + docs\CHANGELOG.md)"
        Remove-PathQuietly $backupDir
        New-Item -ItemType Directory -Force -Path $backupDir | Out-Null
        Copy-Item -LiteralPath $script:VersionPath, $script:ChangelogPath -Destination $backupDir -Force
        $prepared = $true
        & "$PSScriptRoot/Prepare-Release.ps1" -Version $plan.Version
    }

    Banner "RDP Vault $(Read-ProductVersion) - $Mode build"
    Stop-CompiledCopies
    foreach ($item in @(Get-ChildItem -LiteralPath $Compiled -Force)) { Remove-PathQuietly $item.FullName }

    $official = ($Mode -in 'Release', 'Official')
    if ($Mode -eq 'Official') { Assert-OfficialReady }
    $clean = $official
    Build-Windows $clean
    Invoke-Tests
    Build-Android $clean $official

    if ($plan) {
        $v = $plan.Version
        Banner "PUBLISHING v$v (commit, push main, push tag; CI builds and publishes)"
        if ($prepared) {
            Invoke-Git add -- version.txt docs/CHANGELOG.md | Out-Null
            Run git.exe -C $Root commit -m "release: v$v" -m "Prepared by build.cmd (developer_tools/Prepare-Release.ps1)."
            $prepared = $false
            Remove-PathQuietly $backupDir
        }
        if (@(Invoke-Git tag --list "v$v" | Where-Object { $_ -match '\S' }).Count -eq 0) {
            Run git.exe -C $Root tag -a "v$v" -m "RDP Vault $v"
        }
        Run git.exe -C $Root push origin main
        Run git.exe -C $Root push origin "v$v"
        Write-Host ''
        Write-Host "Tag v$v pushed. Waiting for GitHub Actions to build, sign, verify and publish v$v..."
        if (Get-Command gh -ErrorAction SilentlyContinue) {
            $runId = $null
            for ($w = 1; $w -le 40 -and -not $runId; $w++) {
                Start-Sleep -Seconds 5
                try {
                    $idLines = @(Invoke-Native gh run list --repo $Repo --event push --limit 10 --json databaseId,headBranch --jq "[.[] | select(.headBranch == `"v$v`")][0].databaseId // empty")
                    $candidate = ($idLines | Select-Object -Last 1)
                    if ($candidate -and $candidate.Trim() -match '^\d+$') { $runId = $candidate.Trim() }
                } catch { }
            }
            if (-not $runId) {
                throw "Timed out waiting for GitHub Actions to start the workflow for tag v$v. Check https://github.com/$Repo/actions"
            }
            Write-Host "Watching GitHub Actions run #$runId (https://github.com/$Repo/actions/runs/$runId)..."
            $ciSw = [Diagnostics.Stopwatch]::StartNew()
            $lastSummary = ''
            $conclusion = ''
            while ($ciSw.Elapsed.TotalMinutes -lt 25) {
                $runJson = (Invoke-Native gh run view $runId --repo $Repo --json 'status,conclusion,jobs') -join "`n"
                $runObj = $runJson | ConvertFrom-Json
                $activeStep = ''
                if ($runObj.PSObject.Properties['jobs'] -and $runObj.jobs) {
                    foreach ($j in @($runObj.jobs)) {
                        if ($j.PSObject.Properties['steps'] -and $j.steps) {
                            $inProg = @($j.steps | Where-Object { $_.status -eq 'in_progress' }) | Select-Object -First 1
                            if ($inProg) { $activeStep = "$($j.name) -> $($inProg.name)"; break }
                        }
                        if ($j.status -eq 'in_progress' -or $j.status -eq 'queued' -or $j.status -eq 'waiting') { $activeStep = "$($j.name) ($($j.status))"; break }
                    }
                }
                $summary = "$($runObj.status)" + $(if ($activeStep) { ": $activeStep" } else { '' })
                if ($summary -ne $lastSummary) {
                    Write-Host ("[CI {0:mm\:ss}] {1}" -f $ciSw.Elapsed, $summary)
                    $lastSummary = $summary
                }
                if ($runObj.status -eq 'completed') {
                    $conclusion = [string]$runObj.conclusion
                    break
                }
                Start-Sleep -Seconds 10
            }
            if (-not $conclusion) {
                throw "Timed out after 25 minutes waiting for GitHub Actions run #$runId. Check https://github.com/$Repo/actions/runs/$runId"
            }
            if ($conclusion -ne 'success') {
                Write-Host "[ERROR] GitHub Actions run #$runId finished with '$conclusion'. Failed step logs:"
                try { Invoke-Native gh run view $runId --repo $Repo --log-failed | ForEach-Object { Write-Host $_ } } catch { }
                throw "GitHub Actions release run #$runId failed ($conclusion)."
            }

            $relRaw = (Invoke-Native gh release view "v$v" --repo $Repo --json 'isDraft,url,assets') -join "`n"
            $rel = $relRaw | ConvertFrom-Json
            if ($rel.isDraft) { throw "Release v$v on GitHub is still marked as draft." }
            $assetNames = @($rel.assets | ForEach-Object { $_.name })
            foreach ($reqAsset in @('RDPVault.exe', 'RDPVault.apk', 'SHA256SUMS.txt', 'SHA256SUMS.txt.sig')) {
                if ($assetNames -notcontains $reqAsset) {
                    throw "Published release v$v is missing expected asset '$reqAsset' (found: $($assetNames -join ', '))."
                }
            }
            Write-Host ''
            Write-Host "Official GitHub Release LIVE and verified: $($rel.url)"
            Write-Host ("Published assets: " + ($assetNames -join ', '))
        } else {
            Write-Host "[WARN] gh CLI is not installed; check release progress at https://github.com/$Repo/actions"
        }
    }
} catch {
    Write-Host ''
    if ($_.Exception.Data['RdpVaultRefused']) {
        Write-Host "[RELEASE REFUSED] $($_.Exception.Message)"
        Write-Host 'Nothing was changed: no file, commit, tag or release.'
        $exitCode = 3
    } else {
        Write-Host "[ERROR] $($_.Exception.Message)"
        $exitCode = 1
    }
} finally {
    if ($prepared -and (Test-Path -LiteralPath $backupDir)) {
        Copy-Item -LiteralPath (Join-Path $backupDir 'version.txt') -Destination $script:VersionPath -Force
        Copy-Item -LiteralPath (Join-Path $backupDir 'CHANGELOG.md') -Destination $script:ChangelogPath -Force
        Remove-PathQuietly $backupDir
        Write-Host 'Restored version.txt and docs\CHANGELOG.md to what they were before this run.'
    }
}

$sw.Stop()
Banner ("{0} - {1} build of RDP Vault {2} in {3:mm\:ss}" -f $(if ($exitCode -eq 0) { 'SUCCESS' } elseif ($exitCode -eq 3) { 'REFUSED' } else { 'FAILED' }), $Mode, (Read-ProductVersion), $sw.Elapsed)
if ($exitCode -eq 0) {
    foreach ($f in @(Get-ChildItem -LiteralPath $Compiled -File)) { Write-Host ("  compiled\{0}  ({1:N1} MB)" -f $f.Name, ($f.Length / 1MB)) }
}
Write-Host '  logs\ holds this run''s log, tests.log and TestResults (each run overwrites them).'
exit $exitCode
