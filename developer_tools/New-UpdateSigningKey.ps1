<#
.SYNOPSIS
  Creates the release-manifest signing key (ECDSA P-256) that the in-app updater trusts.

  - The PRIVATE key is written OUTSIDE the repository (default ..\Projects_Sensitive_Data\RDP_Encrypt\
    rdpvault-update-signing.pem, next to the project folder). It is never printed. Back it up offline and store its contents in the
    GitHub secret UPDATE_SIGNING_KEY_PEM. Losing it means shipping a new public key in an app update
    signed by the OLD key first (keep both lines in UpdateSigningKeys.txt during a rotation).
  - The PUBLIC key (SubjectPublicKeyInfo, base64) is appended to RDPVault\UpdateSigningKeys.txt, which is
    embedded in the Windows and Android apps and read by Publish-Release.ps1 to check its own signature.

  Requires PowerShell 7 (.NET 6+). Refuses to overwrite an existing private key.

.EXAMPLE
  pwsh -File developer_tools\New-UpdateSigningKey.ps1
#>
param(
    [string]$PrivateKeyPath = (Join-Path (Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'Projects_Sensitive_Data\RDP_Encrypt') 'rdpvault-update-signing.pem')
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

if ($PSVersionTable.PSVersion.Major -lt 7) { throw "Run this with PowerShell 7 (pwsh)." }
if (Test-Path -LiteralPath $PrivateKeyPath) { throw "A private key already exists at $PrivateKeyPath. Refusing to overwrite it." }

$repoRoot = Split-Path -Parent $PSScriptRoot
$keysFile = Join-Path (Join-Path $repoRoot 'RDPVault') 'UpdateSigningKeys.txt'

$dir = Split-Path -Parent $PrivateKeyPath
if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir | Out-Null }

$ecdsa = [System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve+NamedCurves]::nistP256)
try {
    $pem = $ecdsa.ExportPkcs8PrivateKeyPem()
    [IO.File]::WriteAllText($PrivateKeyPath, $pem, (New-Object System.Text.UTF8Encoding($false)))
    $public = [Convert]::ToBase64String($ecdsa.ExportSubjectPublicKeyInfo())
}
finally {
    $ecdsa.Dispose()
}

$stamp = (Get-Date).ToUniversalTime().ToString('yyyy-MM-dd')
Add-Content -LiteralPath $keysFile -Value "# added $stamp`n$public" -Encoding utf8

Write-Host "Private key written to $PrivateKeyPath (not printed). Back it up offline."
Write-Host "Public key appended to $keysFile."
Write-Host "Next: store the private key file's contents in the GitHub secret UPDATE_SIGNING_KEY_PEM, e.g."
Write-Host "  gh secret set UPDATE_SIGNING_KEY_PEM < `"$PrivateKeyPath`""
