$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
$root = Split-Path -Parent $PSScriptRoot
$logs = Join-Path $root 'logs'
New-Item -ItemType Directory -Force $logs | Out-Null
$suite = Join-Path $root 'RDPVault.Tests'
$project = Join-Path $suite 'RDPVault.Tests.csproj'
$failed = $false
$files = Get-ChildItem -Path $suite,$PSScriptRoot -Filter '*Tests.cs' -File
foreach ($file in $files) {
    $name = $file.BaseName
    if ($name -eq 'WindowsDispatchTests') { continue }
    $classes = Select-String -Path $file.FullName -Pattern '^\s*public\s+(?:sealed\s+)?class\s+(\w+)' |
        ForEach-Object { "FullyQualifiedName~RDPVault.Tests.$($_.Matches[0].Groups[1].Value)." }
    if (!$classes) { throw "No test classes in $name" }
    $log = Join-Path $logs "$name.log"
    & dotnet test $project --no-restore -p:RdpVaultRepository=local/audit -p:EnableSourceControlManagerQueries=false -p:EnableSourceLink=false --filter ($classes -join '|') --results-directory (Join-Path $logs $name) --logger "trx;LogFileName=$name.trx" --logger 'console;verbosity=normal' *> $log
    if ($LASTEXITCODE) { $failed = $true }
}
& pwsh -NoProfile -File (Join-Path $PSScriptRoot 'WindowsDispatch.Tests.ps1')
if ($failed -or $LASTEXITCODE) { exit 1 }
