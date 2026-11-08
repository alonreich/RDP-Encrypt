<#
.SYNOPSIS
  Cuts a release in the source tree: moves docs\CHANGELOG.md "Unreleased" into "## [X.Y.Z] - date"
  and writes X.Y.Z to version.txt. Touches nothing online.

.EXAMPLE
  powershell -File developer_tools\Prepare-Release.ps1 -Version 2.1.0
  git commit -am "release: v2.1.0"
  git tag v2.1.0
  git push origin main v2.1.0        # the tag push starts the release workflow
#>
param(
    [Parameter(Mandatory = $true)][string]$Version
)

. "$PSScriptRoot/ReleaseCommon.ps1"

$Version = $Version.Trim().TrimStart('v', 'V')
if (-not (Test-SemVer $Version)) { throw "Version must be MAJOR.MINOR.PATCH (minor/patch 0-99), got '$Version'." }

$changelog = Read-TextLf $script:ChangelogPath
if (Get-ChangelogSection $changelog $Version) { throw "docs\CHANGELOG.md already has a section for $Version." }

$current = [version](Read-ProductVersion)
if ([version]$Version -lt $current) { throw "Version $Version is lower than version.txt ($current)." }

foreach ($m in [regex]::Matches($changelog, '(?m)^##\s+\[(\d{1,3}\.\d{1,2}\.\d{1,2})\]')) {
    if ([version]$m.Groups[1].Value -ge [version]$Version) {
        throw "docs\CHANGELOG.md already lists $($m.Groups[1].Value), which is not lower than $Version."
    }
}

$unreleased = Get-ChangelogSection $changelog 'Unreleased'
if (-not $unreleased) { throw "The Unreleased section is empty. Record the changes before releasing." }
if ((Get-UserFacingItemCount $unreleased) -eq 0) {
    throw "Unreleased has no '### What's new' items. Users need at least one plain-English line."
}

$date = (Get-Date).ToUniversalTime().ToString('yyyy-MM-dd')
$template = "## [Unreleased]`n`n### What's new`n`n### Technical`n`n## [$Version] - $date`n`n"
$pattern = '(?ms)^## \[Unreleased\]\s*\n'
if ($changelog -notmatch $pattern) { throw "docs\CHANGELOG.md has no '## [Unreleased]' heading." }
$updated = [regex]::Replace($changelog, $pattern, $template, 1)

Write-TextUtf8 $script:ChangelogPath $updated
Write-TextUtf8 $script:VersionPath "$Version`n"

Write-Host "Prepared release $Version ($date)."
Write-Host "Next: review docs\CHANGELOG.md, commit, then:  git tag v$Version ; git push origin HEAD v$Version"
