# Offline QA

Run from the repository root with PowerShell 7, the SDK pinned in global.json and existing restored Debug build assets for RDPVault.Tests and RDPVault.Core. The runner uses the local xUnit project without restoring packages or querying source control.

    pwsh -NoProfile -File tests/Run.ps1
    pwsh -NoProfile -File tests/WindowsDispatch.Tests.ps1

Run.ps1 runs all xUnit files in RDPVault.Tests and tests, then WindowsDispatch.Tests.ps1. Each xUnit file replaces logs/<name>.log and its logs/<name>/<name>.trx through the project VSTest target. VaultBoundaryTests uses disposable vaults and synthetic update responses. Its platform handler checks inspect source and cannot verify UI behavior.

WindowsDispatch.Tests.ps1 runs WindowsDispatchTests.cs independently and is also called by the first command. Both commands use the same production WindowsConnectionPreparation class with fake DNS, interfaces, UDP, ping, TCP and time. The runner replaces logs/WindowsDispatchTests.log, its TRX directory and the legacy logs/WindowsDispatch.Tests.log summary. All regressions run by default. No live packets are sent.
