<#
.SYNOPSIS
  Keeps installable binaries for the newest -Keep published releases PER PLATFORM (RDPVault.exe and
  RDPVault.apk are counted separately). Older releases lose only those binaries: the release, its tag,
  its notes and its SHA256SUMS.txt stay, and a short note is appended to the release text.

  Runs only after Publish-Release.ps1 has verified the new release (-ExpectNewest guards that).
  -DryRun lists what would be removed and changes nothing.
#>
param(
    [Parameter(Mandatory = $true)][string]$Repo,
    [int]$Keep = 10,
    [string]$ExpectNewest = '',
    [switch]$DryRun
)

. "$PSScriptRoot/ReleaseCommon.ps1"

if ($Keep -lt 1) { throw "-Keep must be at least 1." }

$releases = @(Sort-Releases @(Get-AllReleases $Repo | Where-Object { -not $_.draft -and -not $_.prerelease }))
if ($releases.Count -eq 0) { Write-Host "[retention] No published releases."; return }

if ($ExpectNewest -and $releases[0].tag_name -ne $ExpectNewest) {
    throw "Newest published release is $($releases[0].tag_name), expected $ExpectNewest. Not pruning anything."
}

$retireNote = "`n`n---`n_Installers for this version were removed to keep only the $Keep newest releases per platform. The notes, tag and checksums remain; download a current version from the latest release._"

foreach ($platformAsset in $script:PlatformAssets) {
    $withAsset = @($releases | Where-Object { $_.assets | Where-Object { $_.name -eq $platformAsset } })
    Write-Host "[retention] $platformAsset is attached to $($withAsset.Count) published release(s); keeping $Keep."
    if ($withAsset.Count -le $Keep) { continue }

    foreach ($rel in $withAsset[$Keep..($withAsset.Count - 1)]) {
        $asset = $rel.assets | Where-Object { $_.name -eq $platformAsset } | Select-Object -First 1
        if ($DryRun) {
            Write-Host "[retention] DRY RUN: would remove $platformAsset from $($rel.tag_name)."
            continue
        }
        Write-Host "[retention] Removing $platformAsset from $($rel.tag_name) (asset id $($asset.id))..."
        Invoke-Gh api -X DELETE "repos/$Repo/releases/assets/$($asset.id)" | Out-Null

        $body = [string]$rel.body
        if ($body -notmatch 'Installers for this version were removed') {
            # Release notes are user text; editing them is cosmetic, so a failure here never stops pruning.
            $notesFile = [IO.Path]::GetTempFileName()
            try {
                Write-TextUtf8 $notesFile ($body + $retireNote)
                Invoke-Gh release edit $rel.tag_name --repo $Repo --notes-file $notesFile | Out-Null
                $rel.body = $body + $retireNote
            }
            catch { Write-Host "::warning::[retention] Could not annotate $($rel.tag_name): $($_.Exception.Message)" }
            finally { Remove-Item -LiteralPath $notesFile -Force -ErrorAction SilentlyContinue }
        }
    }
}
Write-Host "[retention] Done."
