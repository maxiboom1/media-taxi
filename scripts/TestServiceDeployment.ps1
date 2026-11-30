$ErrorActionPreference = 'Stop'
Import-Module Pester -RequiredVersion 3.4.0
$result = Invoke-Pester -Script @((Join-Path $PSScriptRoot 'TestServiceDeployment.Tests.ps1'),(Join-Path $PSScriptRoot 'TestProductionDeployment.Tests.ps1')) -PassThru
if ($result.FailedCount -gt 0) { exit 1 }
