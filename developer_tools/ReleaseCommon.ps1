# Shared helpers for the release scripts. Dot-source it:  . "$PSScriptRoot\ReleaseCommon.ps1"
# Works on Windows PowerShell 5.1 (build.cmd) and PowerShell 7 (GitHub Actions, Linux).

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$script:RepoRoot = Split-Path -Parent $PSScriptRoot
$script:ChangelogPath = Join-Path (Join-Path $script:RepoRoot 'docs') 'CHANGELOG.md'
$script:VersionPath = Join-Path $script:RepoRoot 'version.txt'
$script:PlatformAssets = @('RDPVault.exe', 'RDPVault.apk')
$script:ChecksumAsset = 'SHA256SUMS.txt'
$script:SignatureAsset = 'SHA256SUMS.txt.sig'
$script:SigningKeysPath = Join-Path (Join-Path $script:RepoRoot 'RDPVault') 'UpdateSigningKeys.txt'
# Must equal UpdateChecker.ManifestSignaturePrefix: the app rebuilds exactly these bytes to verify.
$script:ManifestPrefix = "RDPVault release manifest v1`nversion: "

function Test-SemVer([string]$Text) {
    return $Text -match '^\d{1,3}\.\d{1,2}\.\d{1,2}(\.\d{1,2})?$'
}

function ConvertTo-VersionOrNull([string]$Tag) {
    $t = $Tag.Trim()
    if ($t.StartsWith('v') -or $t.StartsWith('V')) { $t = $t.Substring(1) }
    if (-not (Test-SemVer $t)) { return $null }
    return [version]$t
}

function Read-ProductVersion {
    $v = ([IO.File]::ReadAllText($script:VersionPath)).Trim()
    if (-not (Test-SemVer $v)) { throw "version.txt must contain YY.M.D or YY.M.D.N, found '$v'." }
    return $v
}

function Read-TextLf([string]$Path) {
    return ([IO.File]::ReadAllText($Path)).Replace("`r`n", "`n")
}

function Write-TextUtf8([string]$Path, [string]$Text) {
    $enc = New-Object System.Text.UTF8Encoding($false)
    [IO.File]::WriteAllText($Path, $Text, $enc)
}

# Returns the body of "## [<Version>] ..." (without the heading) or $null.
function Get-ChangelogSection([string]$Changelog, [string]$Version) {
    $lines = $Changelog.Split("`n")
    $inside = $false
    $out = New-Object System.Collections.Generic.List[string]
    foreach ($line in $lines) {
        if ($line -match '^##\s+\[?([^\]\s]+)\]?') {
            if ($inside) { break }
            $inside = ($Matches[1].TrimStart('v', 'V') -eq $Version.TrimStart('v', 'V'))
            continue
        }
        if ($inside) { $out.Add($line) }
    }
    $text = ($out -join "`n").Trim()
    if ($text.Length -eq 0) { return $null }
    return $text
}

# Returns only the "### What's new for you" (older sections: "### What's new") part of a section (heading included), for the public release page.
function Get-UserSection([string]$Section) {
    $out = New-Object System.Collections.Generic.List[string]
    $inUser = $false
    foreach ($line in $Section.Split("`n")) {
        if ($line -match '^###\s+(.*)$') { $inUser = ($Matches[1].Trim() -imatch "^What's new( for you)?$") }
        if ($inUser) { $out.Add($line) }
    }
    $text = ($out -join "`n").Trim()
    if ($text.Length -eq 0) { return $null }
    return $text
}

function Get-TrustedSigningKeys {
    $keys = @()
    foreach ($line in [IO.File]::ReadAllLines($script:SigningKeysPath)) {
        $l = $line.Trim().TrimStart([char]0xFEFF)
        if ($l.Length -eq 0 -or $l.StartsWith('#')) { continue }
        $keys += , [Convert]::FromBase64String($l)
    }
    return , $keys
}

function Get-ManifestSignedBytes([string]$Version, [byte[]]$Sums) {
    $prefix = [Text.Encoding]::UTF8.GetBytes($script:ManifestPrefix + $Version + "`n")
    $all = New-Object byte[] ($prefix.Length + $Sums.Length)
    [Buffer]::BlockCopy($prefix, 0, $all, 0, $prefix.Length)
    [Buffer]::BlockCopy($Sums, 0, $all, $prefix.Length, $Sums.Length)
    return , $all
}

# ECDSA P-256 / SHA-256, IEEE P1363 (r||s) signature, base64. Needs PowerShell 7 (ImportFromPem).
function New-ManifestSignature([string]$Version, [byte[]]$Sums, [string]$PrivateKeyPem) {
    $ecdsa = [System.Security.Cryptography.ECDsa]::Create()
    try {
        $ecdsa.ImportFromPem($PrivateKeyPem)
        if ($ecdsa.KeySize -ne 256) { throw "The update signing key must be ECDSA P-256." }
        $sig = $ecdsa.SignData((Get-ManifestSignedBytes $Version $Sums), [System.Security.Cryptography.HashAlgorithmName]::SHA256,
            [System.Security.Cryptography.DSASignatureFormat]::IeeeP1363FixedFieldConcatenation)
        return [Convert]::ToBase64String($sig)
    }
    finally { $ecdsa.Dispose() }
}

function Test-ManifestSignature([string]$Version, [byte[]]$Sums, [string]$Signature, $Keys) {
    $sig = [Convert]::FromBase64String($Signature.Trim())
    $data = Get-ManifestSignedBytes $Version $Sums
    foreach ($k in $Keys) {
        $ecdsa = [System.Security.Cryptography.ECDsa]::Create()
        try {
            $read = 0
            $ecdsa.ImportSubjectPublicKeyInfo([byte[]]$k, [ref]$read)
            if ($ecdsa.VerifyData($data, $sig, [System.Security.Cryptography.HashAlgorithmName]::SHA256,
                    [System.Security.Cryptography.DSASignatureFormat]::IeeeP1363FixedFieldConcatenation)) { return $true }
        }
        catch { }
        finally { $ecdsa.Dispose() }
    }
    return $false
}

function Get-UserFacingItemCount([string]$Section) {
    $count = 0
    $inUser = $false
    foreach ($line in $Section.Split("`n")) {
        if ($line -match '^###\s+(.*)$') { $inUser = ($Matches[1].Trim() -imatch "^What's new( for you)?$"); continue }
        if ($inUser -and $line -match '^\s*[-*]\s+\S') { $count++ }
    }
    return $count
}

# Runs a native command without letting Windows PowerShell 5.1 turn stderr chatter into a terminating
# error; fails on a non-zero exit code instead. Returns stdout+stderr lines.
# Deliberately NOT advanced functions (no param block): with [Parameter] attributes PowerShell binds native
# flags such as -C, -e or -X to its own parameters, which broke `git -C ... -e` and `gh api -X DELETE`.
function Invoke-Native {
    if ($args.Count -lt 1) { throw "Invoke-Native needs an executable." }
    $exe = [string]$args[0]
    $nativeArgs = @()
    if ($args.Count -gt 1) { $nativeArgs = @($args[1..($args.Count - 1)] | ForEach-Object { [string]$_ }) }
    $ErrorActionPreference = 'Continue'
    $output = & $exe @nativeArgs 2>&1 | ForEach-Object { "$_" }
    if ($LASTEXITCODE -ne 0) { throw "$exe $($nativeArgs -join ' ') failed (exit $LASTEXITCODE): $($output -join ' ')" }
    return $output
}

function Invoke-Gh {
    return Invoke-Native gh @args
}

function Get-AllReleases([string]$Repo) {
    $lines = Invoke-Gh api "repos/$Repo/releases?per_page=100" --paginate --jq '.[] | @json'
    $list = @()
    foreach ($l in $lines) {
        if ([string]::IsNullOrWhiteSpace($l)) { continue }
        $list += ($l | ConvertFrom-Json)
    }
    return $list
}

# Newest first: semantic versions by number, then legacy (date) tags by publish date.
function Sort-Releases($Releases) {
    return $Releases | Sort-Object -Descending -Property `
        @{ Expression = { if (ConvertTo-VersionOrNull $_.tag_name) { 1 } else { 0 } } }, `
        @{ Expression = { $v = ConvertTo-VersionOrNull $_.tag_name; if ($v) { $v } else { [version]'0.0.0' } } }, `
        @{ Expression = { if ($_.published_at) { [datetime]$_.published_at } else { [datetime]::MinValue } } }
}

function Get-Sha256([string]$Path) {
    return (Get-FileHash -Algorithm SHA256 -LiteralPath $Path).Hash.ToLowerInvariant()
}
