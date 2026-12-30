$ErrorActionPreference = 'Stop'
$taskRepo = Split-Path -Parent $PSScriptRoot
Add-Type -Path @(
    (Join-Path $taskRepo 'CS2MCP.Bridge/GridPlanValidation.cs'),
    (Join-Path $taskRepo 'CS2MCP.Bridge/RequestGate.cs'),
    (Join-Path $taskRepo 'CS2MCP.Bridge/AssetFolderCheck.cs'),
    (Join-Path $taskRepo 'CS2MCP.Bridge/AssetFieldValue.cs'),
    (Join-Path $taskRepo 'CS2MCP.Bridge/EntrancePath.cs'),
    (Join-Path $PSScriptRoot 'EntrancePathTests.cs'),
    (Join-Path $PSScriptRoot 'AssetFolderCheckTests.cs'),
    (Join-Path $PSScriptRoot 'AssetFieldValueTests.cs'),
    (Join-Path $PSScriptRoot 'GridPlanValidationTests.cs'),
    (Join-Path $PSScriptRoot 'RequestGateTests.cs')
)
$taskChecks = [CS2MCP.GridPlanValidationTests]::Run()
Write-Output "$taskChecks grid planning regression checks passed."
$taskChecks = [CS2MCP.RequestGateTests]::Run()
Write-Output "$taskChecks request timeout regression checks passed."
$taskChecks = [CS2MCP.AssetFolderCheckTests]::Run()
Write-Output "$taskChecks asset folder regression checks passed."
$taskChecks = [CS2MCP.AssetFieldValueTests]::Run()
Write-Output "$taskChecks asset field value regression checks passed."
$taskChecks = [CS2MCP.EntrancePathTests]::Run()
Write-Output "$taskChecks entrance path regression checks passed."
