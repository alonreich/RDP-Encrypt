param([string]$Configuration = 'Debug')

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $PSScriptRoot 'RDPVault.Tests.csproj'
$logs = Join-Path $root 'logs'
New-Item -ItemType Directory -Force $logs | Out-Null

& dotnet build $project -c $Configuration -nologo -v quiet *> (Join-Path $logs 'RDPVault.Tests.build.log')
if ($LASTEXITCODE -ne 0) {
    Write-Host "Build failed. See logs\RDPVault.Tests.build.log"
    exit 1
}

$failed = @()
foreach ($file in Get-ChildItem $PSScriptRoot -Filter '*Tests.cs' -File) {
    $name = $file.BaseName
    $artifacts = Join-Path $logs $name
    if (Test-Path $artifacts) { Remove-Item -Recurse -Force $artifacts }
    New-Item -ItemType Directory -Force $artifacts | Out-Null
    $log = Join-Path $logs "$name.log"
    $classes = Select-String -Path $file.FullName -Pattern '^\s*public\s+(?:sealed\s+)?class\s+(\w+)' |
        ForEach-Object { "FullyQualifiedName~RDPVault.Tests.$($_.Matches[0].Groups[1].Value)." }
    if (-not $classes) { Set-Content $log "No public test class in $($file.Name)."; continue }
    & dotnet test $project -c $Configuration --no-build -nologo `
        --filter ($classes -join '|') `
        --results-directory $artifacts `
        --logger "trx;LogFileName=$name.trx" `
        --logger "console;verbosity=normal" *> $log
    $counts = Select-String -Path $log -Pattern '^\s+(Total tests|Passed|Failed|Skipped):\s*\d+' |
        ForEach-Object { $_.Line.Trim() }
    Write-Host ("{0,-32} {1}" -f $name, $(if ($counts) { $counts -join ', ' } else { 'no result, see log' }))
    if ($LASTEXITCODE -ne 0) { $failed += $name }
}

if ($failed.Count -gt 0) {
    Write-Host "Failed: $($failed -join ', ')"
    exit 1
}
