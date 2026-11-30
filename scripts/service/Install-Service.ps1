[CmdletBinding()]
param(
    [string]$InstallDirectory,
    [string]$ConfigPath,
    [string]$ServiceName = 'MediaTaxi',
    [PSCredential]$Credential,
    [string]$OperatorAccount = [Security.Principal.WindowsIdentity]::GetCurrent().Name
)
$ErrorActionPreference = 'Stop'
if (-not $InstallDirectory) { $InstallDirectory = Split-Path -Parent $PSScriptRoot }
Import-Module (Join-Path $PSScriptRoot 'ServiceTools.psm1') -Force
Assert-Administrator
$InstallDirectory = Resolve-FullPath $InstallDirectory
if (-not $ConfigPath) { $ConfigPath = Join-Path $InstallDirectory 'media-taxi.ini' }
$ConfigPath = Resolve-FullPath $ConfigPath
if ($ServiceName -notmatch '^[A-Za-z0-9_.-]{1,80}$') { throw 'Invalid service name.' }
if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) { throw 'Service already installed. Use Update-Service.ps1; do not reinstall for updates.' }
$executable = Join-Path $InstallDirectory 'MediaTaxi.Service.exe'
Write-Output (Invoke-ServiceCli $executable @('--validate-config','--config',$ConfigPath))
$version = (Get-Content -LiteralPath (Join-Path $InstallDirectory 'VERSION') -Raw).Trim()
$description = Get-TaxiServiceDescription $version
if (-not $Credential) { $Credential = Get-Credential -UserName $OperatorAccount -Message 'Windows account for Media Taxi service. Password is stored by Windows, never in the INI.' }
if (-not $Credential) { throw 'Service installation cancelled.' }
if ($Credential.UserName -ine $OperatorAccount) { throw 'This installation expects service and operator to use the same selected Windows account.' }
Close-TaxiWindows $InstallDirectory $ConfigPath
Grant-ServiceLogon $Credential.UserName
if (-not [Diagnostics.EventLog]::SourceExists($ServiceName)) { [Diagnostics.EventLog]::CreateEventSource($ServiceName,'Application') }
$binary = '"' + $executable + '" --config "' + $ConfigPath + '" --service-name "' + $ServiceName + '"'
New-Service -Name $ServiceName -DisplayName 'Media Taxi Ingest' -BinaryPathName $binary -StartupType Automatic -Credential $Credential -Description $description | Out-Null
try {
    Grant-TaxiOperator $ServiceName $OperatorAccount
    Start-Service -Name $ServiceName
    (Get-Service -Name $ServiceName).WaitForStatus([ServiceProcess.ServiceControllerStatus]::Running, [TimeSpan]::FromSeconds(30))
    Write-Output "Installed automatic service $ServiceName as $($Credential.UserName)."
    Write-Output (Invoke-ServiceCli $executable @('--status','--service-name',$ServiceName))
} catch { Write-Warning 'Service registration was preserved for diagnosis. Check account password, logon policy and Windows Event Viewer.'; throw }
