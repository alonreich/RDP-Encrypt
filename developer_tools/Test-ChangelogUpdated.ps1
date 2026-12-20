<#
.SYNOPSIS
  CI gate: fails when a push or pull request changes code but does not add to the "## [Unreleased]" section
  of docs\CHANGELOG.md (editing an already released section does not count).

  "Code" is every file except documentation: docs/**, *.md, project_structure.txt, LICENSE*, .gitignore,
  .gitattributes.

  Opt-out: [no-changelog] must appear in EVERY commit message of the range (pure formatting, comment-only or
  documentation-tool changes; say why). One opted-out commit no longer exempts the rest of a push.
  Release commits made by Prepare-Release.ps1 change the Unreleased section (it is emptied), so they pass.
#>
param(
    [Parameter(Mandatory = $true)][string]$Base,
    [Parameter(Mandatory = $true)][string]$Head
)

. "$PSScriptRoot/ReleaseCommon.ps1"

if ($Base -match '^0+$') {
    # New branch: compare with its fork point from main when available, else with the parent commit.
    $Base = ''
    try { $Base = (Invoke-Native git -C $script:RepoRoot merge-base origin/main $Head | Select-Object -First 1).Trim() } catch { }
    if (-not $Base) { $Base = "$Head~1" }
    Write-Host "[changelog] New branch; comparing with $Base."
}
try { Invoke-Native git -C $script:RepoRoot cat-file -e "$Base^{commit}" | Out-Null }
catch {
    Write-Host "[changelog] Base $Base is not in the history (force push?); comparing with the parent commit instead."
    $Base = "$Head~1"
}

$files = @(Invoke-Native git -C $script:RepoRoot diff --name-only "$Base" "$Head" | Where-Object { $_ })

$code = @($files | Where-Object {
    -not ($_ -match '^docs/' -or $_ -match '\.md$' -or $_ -eq 'project_structure.txt' -or
          $_ -match '(^|/)LICENSE' -or $_ -match '(^|/)\.git(ignore|attributes)$')
})
if ($code.Count -eq 0) { Write-Host "[changelog] No code changes."; return }

function Get-UnreleasedAt([string]$Rev) {
    try {
        $text = (Invoke-Native git -C $script:RepoRoot show "${Rev}:docs/CHANGELOG.md") -join "`n"
    }
    catch { return '' }
    $section = Get-ChangelogSection $text.Replace("`r`n", "`n") 'Unreleased'
    if ($section) { return $section } else { return '' }
}

$before = Get-UnreleasedAt $Base
$after = Get-UnreleasedAt $Head
if ($before -ne $after) { Write-Host "[changelog] The Unreleased section of docs/CHANGELOG.md was updated."; return }

$subjects = @(Invoke-Native git -C $script:RepoRoot log --format=%H "$Base..$Head" | Where-Object { $_ })
$optedOut = $subjects.Count -gt 0
foreach ($sha in $subjects) {
    $msg = (Invoke-Native git -C $script:RepoRoot log -1 --format=%B $sha) -join "`n"
    if ($msg -notmatch '\[no-changelog\]') { $optedOut = $false; break }
}
if ($optedOut) { Write-Host "[changelog] Every commit opted out with [no-changelog]."; return }

Write-Host "::error::Code changed but the '## [Unreleased]' section of docs/CHANGELOG.md did not. Add a line under '### What's new for you' (plain English for users) and/or '### Technical' (developers). See AGENTS.md."
Write-Host "Changed code files:"
$code | ForEach-Object { Write-Host "  $_" }
exit 1
