[CmdletBinding(SupportsShouldProcess=$true, ConfirmImpact='High')]
param([string]$ServiceName = 'MediaTaxi')
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'ServiceTools.psm1') -Force
Assert-Administrator
if ($PSCmdlet.ShouldProcess($ServiceName,'Stop and remove Windows service registration; retain all files and media')) {
    Stop-TaxiService $ServiceName
    & sc.exe delete $ServiceName | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Service deletion failed.' }
    Write-Output 'Service registration removed. Configuration, runtime state and media were retained.'
}
