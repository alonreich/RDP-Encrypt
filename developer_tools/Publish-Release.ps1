<#
.SYNOPSIS
  Publishes release vX.Y.Z safely. Run by build.cmd on the release PC through Publish-Local.ps1 (and by CI as a
  -DryRun rehearsal only). Signing keys never go to GitHub.

  Order (nothing public changes until step 6):
    1. Checks: PowerShell 7, version = version.txt, notes exist in docs\CHANGELOG.md, tag (if present) points
       at -Target, the repository is PUBLIC (the in-app updater cannot see private releases), version is
       higher than every published release, a published vX.Y.Z is never overwritten.
    2. Writes SHA256SUMS.txt and signs it (plus the version) with the update signing key
       (UPDATE_SIGNING_KEY_PEM / UPDATE_SIGNING_KEY_PATH) -> SHA256SUMS.txt.sig, then verifies that signature
       against RDPVault\UpdateSigningKeys.txt, the same keys the apps trust.
    3. Creates a DRAFT release (invisible to users and to the in-app update check).
    4. Uploads every asset (with retries).
    5. Downloads every asset back and compares SHA-256 with the local file.
    6. Publishes the draft and marks it latest; confirms /releases/latest now reports it.
    7. Retires installers beyond the -Keep newest releases per platform (Prune-ReleaseAssets.ps1).
  Any failure before step 6 leaves the previous release untouched; the draft is deleted.

  -DryRun (CI "release rehearsal" on every push to main): runs steps 1-2 and the retention dry run, prints the
  notes, and changes nothing online. Problems that only matter for a real release (version not bumped yet,
  private repository, no signing secret) are reported as warnings.
  -SkipIfPublished: a re-run for an already complete release only re-runs retention.
#>
param(
    [Parameter(Mandatory = $true)][string]$Repo,
    [Parameter(Mandatory = $true)][string]$Version,
    [Parameter(Mandatory = $true)][string]$Target,
    [Parameter(Mandatory = $true)][string[]]$Assets,
    [int]$Keep = 10,
    [switch]$SkipIfPublished,
    [switch]$DryRun
)

. "$PSScriptRoot/ReleaseCommon.ps1"

if ($PSVersionTable.PSVersion.Major -lt 7) { throw "Publish-Release.ps1 needs PowerShell 7 (pwsh) for manifest signing." }

$Version = $Version.Trim().TrimStart('v', 'V')
$tag = "v$Version"
$work = Join-Path ([IO.Path]::GetTempPath()) ("rdpvault-release-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null

function Step([string]$Text) { Write-Host "[release] $Text" }
function Problem([string]$Text) {
    if ($DryRun) { Write-Host "::warning::[rehearsal] $Text" } else { throw $Text }
}

try {
    # ------------------------------------------------------------ 1. checks
    $fileVersion = Read-ProductVersion
    if ($fileVersion -ne $Version) { throw "Tag $tag does not match version.txt ($fileVersion)." }

    foreach ($a in $Assets) {
        if (-not (Test-Path -LiteralPath $a)) { throw "Asset not found: $a" }
        $name = [IO.Path]::GetFileName($a)
        if ($script:PlatformAssets -notcontains $name) { throw "Unexpected asset name '$name'. Allowed: $($script:PlatformAssets -join ', ')." }
    }

    $changelog = Read-TextLf $script:ChangelogPath
    $section = Get-ChangelogSection $changelog $Version
    if (-not $section) {
        if ($DryRun) {
            Write-Host "::notice::[rehearsal] No '## [$Version]' section yet; rehearsing with the Unreleased notes."
            $section = Get-ChangelogSection $changelog 'Unreleased'
        }
        if (-not $section) { throw "docs\CHANGELOG.md has no '## [$Version]' section. Run developer_tools\Prepare-Release.ps1 -Version $Version first." }
    }
    if ((Get-UserFacingItemCount $section) -eq 0) { throw "The $Version notes have no '### What's new for you' items." }
    $userSection = Get-UserSection $section

    $localTag = $null
    try { $localTag = (Invoke-Native git -C $script:RepoRoot rev-parse -q --verify "refs/tags/$tag^{commit}" | Select-Object -First 1) } catch { $localTag = $null }
    if (-not $DryRun -and $localTag -and ($localTag.Trim() -ne $Target)) {
        throw "Tag $tag points at $($localTag.Trim()), but the build is from $Target."
    }

    $visibility = (Invoke-Gh repo view $Repo --json visibility --jq '.visibility' | Out-String).Trim()
    if ($visibility -ne 'PUBLIC') {
        Write-Host "::warning::Repository $Repo is $visibility. Releases are published for authenticated GitHub access; unauthenticated in-app update checks require the repository to be public."
    }

    Step "Checking existing releases on $Repo..."
    $releases = @(Get-AllReleases $Repo)
    $published = @($releases | Where-Object { -not $_.draft -and -not $_.prerelease })
    $same = $releases | Where-Object { $_.tag_name -eq $tag } | Select-Object -First 1
    $required = @($Assets | ForEach-Object { [IO.Path]::GetFileName($_) }) + @($script:ChecksumAsset, $script:SignatureAsset)
    if ($same -and -not $same.draft) {
        $missing = @($required | Where-Object { $n = $_; -not ($same.assets | Where-Object { $_.name -eq $n }) })
        if ($DryRun) {
            Write-Host "::notice::[rehearsal] $tag is already published; the next release needs a version bump (Prepare-Release.ps1)."
        }
        elseif ($SkipIfPublished -and $missing.Count -eq 0) {
            Step "Release $tag is already published with all assets. Re-running retention only."
            & "$PSScriptRoot/Prune-ReleaseAssets.ps1" -Repo $Repo -Keep $Keep
            return
        }
        else {
            throw "Release $tag is already published$(if ($missing.Count) { " without $($missing -join ', ')" }). Published releases are never replaced; bump the version instead."
        }
    }
    if (-not $DryRun -and $same -and $same.draft) {
        # Only build.cmd on the release PC publishes, one run at a time, so a draft is a leftover.
        Step "Removing an unfinished draft of $tag left by an earlier failed run..."
        Invoke-Gh release delete $tag --repo $Repo --yes | Out-Null
    }
    foreach ($r in $published) {
        $v = ConvertTo-VersionOrNull $r.tag_name
        if ($v -and $v -ge [version]$Version -and $r.tag_name -ne $tag) {
            Problem "Release $($r.tag_name) is already published and is not lower than $tag. Versions must only go up."
        }
    }

    # ------------------------------------------------------------ 2. checksums + signature + notes
    $sumsPath = Join-Path $work $script:ChecksumAsset
    $sigPath = Join-Path $work $script:SignatureAsset
    $hashes = @{}
    $sumLines = @()
    foreach ($a in $Assets) {
        $name = [IO.Path]::GetFileName($a)
        $hashes[$name] = Get-Sha256 $a
        $sumLines += "$($hashes[$name])  $name"
    }
    Write-TextUtf8 $sumsPath (($sumLines -join "`n") + "`n")
    $sumsBytes = [IO.File]::ReadAllBytes($sumsPath)

    $pem = $env:UPDATE_SIGNING_KEY_PEM
    if (-not $pem -and $env:UPDATE_SIGNING_KEY_PATH) { $pem = [IO.File]::ReadAllText($env:UPDATE_SIGNING_KEY_PATH) }
    $trusted = Get-TrustedSigningKeys
    if ($trusted.Count -eq 0) { throw "RDPVault\UpdateSigningKeys.txt lists no public key; the apps could not verify any release." }
    if ($pem) {
        $signature = New-ManifestSignature $Version $sumsBytes $pem
        $pem = $null
        if (-not (Test-ManifestSignature $Version $sumsBytes $signature $trusted)) {
            throw "The update signing key does not match any key in RDPVault\UpdateSigningKeys.txt. The apps would reject this release."
        }
        Step "SHA256SUMS.txt signed; the signature verifies against the keys the apps trust."
    }
    elseif ($DryRun) {
        Write-Host "::notice::[rehearsal] UPDATE_SIGNING_KEY_PEM is not available to this job (expected when it is a 'release' environment secret). Signing with a throwaway key to exercise the code; the tag release fails if the secret is missing there."
        $tmp = [System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve+NamedCurves]::nistP256)
        try { $signature = New-ManifestSignature $Version $sumsBytes $tmp.ExportPkcs8PrivateKeyPem() } finally { $tmp.Dispose() }
    }
    else {
        throw "UPDATE_SIGNING_KEY_PEM (or UPDATE_SIGNING_KEY_PATH) is not set. Unsigned releases are refused by the apps, so none is published."
    }
    Write-TextUtf8 $sigPath ($signature + "`n")

    $hashTable = ($Assets | ForEach-Object {
        $n = [IO.Path]::GetFileName($_)
        $size = (Get-Item -LiteralPath $_).Length
        "| ``$n`` | $([math]::Round($size / 1MB, 1)) MB | ``$($hashes[$n])`` |"
    }) -join "`n"

    $hasApk = @($Assets | Where-Object { [IO.Path]::GetFileName($_) -eq 'RDPVault.apk' }).Count -gt 0
    $androidNote = ''
    if ($hasApk) {
        $androidNote = @"

### Installing on Android

Open ``RDPVault.apk`` on the phone and tap **Update**. **Never uninstall RDP Vault first**: uninstalling
deletes the vault stored on the phone. If you want a safety copy, use *Settings -> Vault Backup -> Share
backup* before updating. Builds signed only with the retired signing key (release v2026.10.31) cannot be
installed over this version.
"@
    }

    $notes = @"
$userSection
$androidNote

### Downloads and checksums

| File | Size | SHA-256 |
|------|------|---------|
$hashTable

``SHA256SUMS.txt.sig`` is the publisher signature the app checks before installing an update.
Verify by hand on Windows with ``Get-FileHash RDPVault.exe`` or on Linux/macOS with ``sha256sum -c SHA256SUMS.txt``.
Commit: ``$Target``. Technical details and full history: [docs/CHANGELOG.md](https://github.com/$Repo/blob/$tag/docs/CHANGELOG.md).
"@
    $notesPath = Join-Path $work 'notes.md'
    Write-TextUtf8 $notesPath $notes

    if ($DryRun) {
        Step "Rehearsal: release notes that would be published:"
        Write-Host $notes
        & "$PSScriptRoot/Prune-ReleaseAssets.ps1" -Repo $Repo -Keep $Keep -DryRun
        Step "Rehearsal finished. Nothing was changed online."
        return
    }

    $draftCreated = $false
    $uploadList = @($Assets) + @($sumsPath, $sigPath)
    try {
        # -------------------------------------------------------- 3. draft
        Step "Creating draft release $tag at $Target..."
        Invoke-Gh release create $tag --repo $Repo --draft --target $Target --title "RDP Vault $Version" --notes-file $notesPath | Out-Null
        $draftCreated = $true

        # -------------------------------------------------------- 4. upload
        foreach ($file in $uploadList) {
            $name = [IO.Path]::GetFileName($file)
            $ok = $false
            for ($attempt = 1; $attempt -le 4 -and -not $ok; $attempt++) {
                Step "Uploading $name (attempt $attempt/4)..."
                try {
                    Invoke-Gh release upload $tag $file --repo $Repo --clobber | Out-Null
                    $ok = $true
                }
                catch {
                    Write-Host "[release] $($_.Exception.Message)"
                    Start-Sleep -Seconds (5 * $attempt)
                }
            }
            if (-not $ok) { throw "Uploading $name failed four times." }
        }

        # -------------------------------------------------------- 5. verify by download
        $verifyDir = Join-Path $work 'verify'
        New-Item -ItemType Directory -Path $verifyDir | Out-Null
        foreach ($file in $uploadList) {
            $name = [IO.Path]::GetFileName($file)
            Step "Verifying uploaded $name by downloading it back..."
            Invoke-Gh release download $tag --repo $Repo --pattern $name --dir $verifyDir --clobber | Out-Null
            $remoteHash = Get-Sha256 (Join-Path $verifyDir $name)
            $localHash = Get-Sha256 $file
            if ($remoteHash -ne $localHash) { throw "$name on GitHub ($remoteHash) differs from the local file ($localHash)." }
        }

        # -------------------------------------------------------- 6. publish
        Step "All assets verified. Publishing $tag..."
        Invoke-Gh release edit $tag --repo $Repo --draft=false --latest | Out-Null
        $draftCreated = $false
    }
    catch {
        if ($draftCreated) {
            Write-Host "[release] FAILED before publishing; deleting the draft. The previous release is untouched."
            try { Invoke-Gh release delete $tag --repo $Repo --yes | Out-Null } catch { Write-Host "[release] Could not delete the draft: $($_.Exception.Message)" }
        }
        throw
    }

    $latest = ''
    for ($i = 1; $i -le 6; $i++) {
        $latest = (Invoke-Gh api "repos/$Repo/releases/latest" --jq '.tag_name' | Out-String).Trim()
        if ($latest -eq $tag) { break }
        Start-Sleep -Seconds 5
    }
    if ($latest -ne $tag) { throw "Published, but /releases/latest reports '$latest' instead of $tag. Check the release page; re-running this job only re-runs retention." }
    $view = (Invoke-Gh release view $tag --repo $Repo --json 'isDraft,assets' | Out-String) | ConvertFrom-Json
    if ($view.isDraft) { throw "Release $tag is still a draft after publishing." }
    foreach ($file in $uploadList) {
        $name = [IO.Path]::GetFileName($file)
        if (-not ($view.assets | Where-Object { $_.name -eq $name })) { throw "Published release $tag is missing $name." }
    }
    Step "Release $tag is live and verified."

    # ------------------------------------------------------------ 7. retention
    & "$PSScriptRoot/Prune-ReleaseAssets.ps1" -Repo $Repo -Keep $Keep -ExpectNewest $tag
    Step "Done."
}
finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
