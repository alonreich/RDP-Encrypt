param([switch]$Reproduce)
$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
$root = Split-Path -Parent $PSScriptRoot
$logs = Join-Path $root 'logs'
New-Item -ItemType Directory -Force $logs | Out-Null
$project = Join-Path $root 'RDPVault.Tests/RDPVault.Tests.csproj'
& dotnet test $project --no-restore -p:RdpVaultRepository=local/audit -p:EnableSourceControlManagerQueries=false -p:EnableSourceLink=false --filter 'FullyQualifiedName~RDPVault.Tests.WindowsDispatchTests.' --results-directory (Join-Path $logs 'WindowsDispatchTests') --logger 'trx;LogFileName=WindowsDispatchTests.trx' --logger 'console;verbosity=normal' *> (Join-Path $logs 'WindowsDispatchTests.log')
$result = $LASTEXITCODE
Get-Content (Join-Path $logs 'WindowsDispatchTests.log') -Tail 6 | Set-Content (Join-Path $logs 'WindowsDispatch.Tests.log')
exit $result
