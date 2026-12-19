<#
.SYNOPSIS
  Publishes release vX.Y.Z from THIS PC (called by build.cmd after the release commit and tag are pushed).

  Signing keys never go to GitHub: the APK was already signed by the build with the keystores in
  ..\Projects_Sensitive_Data\RDP_Encrypt\, and this script signs the release manifest (SHA256SUMS.txt.sig)
  with the update-signing key from the same folder. Publish-Release.ps1 then does the safe publish:
  draft -> upload -> download every file back and compare SHA-256 -> go live -> keep 5 per platform.
#>
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [Parameter(Mandatory = $true)][string]$Target
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$sensitive = Join-Path (Split-Path $root -Parent) 'Projects_Sensitive_Data\RDP_Encrypt'
$keyPath = Join-Path $sensitive 'rdpvault-update-signing.pem'
if (-not (Test-Path -LiteralPath $keyPath)) { throw "Update-signing key not found: $keyPath" }

$repo = (([string](git -C $root remote get-url origin 2>$null)) -replace '^.*github\.com[:/]', '' -replace '\.git/?$', '').Trim()
if (-not $repo) { throw 'Cannot tell the GitHub repository from the origin remote.' }

$assets = @((Join-Path $root 'compiled\RDPVault.exe'), (Join-Path $root 'compiled\RDPVault.apk'))
foreach ($a in $assets) { if (-not (Test-Path -LiteralPath $a)) { throw "Release file missing: $a" } }

$pwsh = (Get-Command pwsh -ErrorAction SilentlyContinue).Source
if (-not $pwsh) { throw 'PowerShell 7 (pwsh) is required to sign the release manifest.' }

$env:UPDATE_SIGNING_KEY_PATH = $keyPath
try {
    $publish = Join-Path $PSScriptRoot 'Publish-Release.ps1'
    $assetList = ($assets | ForEach-Object { "'" + $_.Replace("'", "''") + "'" }) -join ','
    $command = "& '$($publish.Replace("'", "''"))' -Repo '$repo' -Version '$Version' -Target '$Target' -Assets $assetList -Keep 10; exit `$LASTEXITCODE"
    & $pwsh -NoProfile -ExecutionPolicy Bypass -Command $command
    if ($LASTEXITCODE -ne 0) { throw "Publish-Release.ps1 failed (exit $LASTEXITCODE)." }
}
finally {
    Remove-Item Env:UPDATE_SIGNING_KEY_PATH -ErrorAction SilentlyContinue
}
