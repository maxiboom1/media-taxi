[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Package,
    [string]$InstallDirectory,
    [string]$ConfigPath,
    [string]$ServiceName = 'MediaTaxi'
)
$ErrorActionPreference = 'Stop'
if (-not $InstallDirectory) { $InstallDirectory = Split-Path -Parent $PSScriptRoot }
Import-Module (Join-Path $PSScriptRoot 'ServiceTools.psm1') -Force
Assert-Administrator
$InstallDirectory = Resolve-FullPath $InstallDirectory
$Package = Resolve-FullPath $Package
if (-not $ConfigPath) { $ConfigPath = Get-TaxiConfigurationPath $InstallDirectory $ServiceName }
$ConfigPath = Resolve-FullPath $ConfigPath
if ($ServiceName -notmatch '^[A-Za-z0-9_.-]{1,80}$') { throw 'Invalid service name.' }

# Execute a copied script/module outside the tree whose files will be replaced.
if ($PSCommandPath.StartsWith($InstallDirectory.TrimEnd('\','/') + '\', [StringComparison]::OrdinalIgnoreCase)) {
    $launcherRoot = Join-Path (Get-TaxiUpdateRoot $InstallDirectory $ConfigPath) 'UpdateStaging'
    $launcher = Join-Path $launcherRoot ('launcher-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $launcher | Out-Null
    Copy-Item -LiteralPath $PSCommandPath,(Join-Path $PSScriptRoot 'ServiceTools.psm1') -Destination $launcher
    try { & (Join-Path $launcher 'Update-Service.ps1') -Package $Package -InstallDirectory $InstallDirectory -ConfigPath $ConfigPath -ServiceName $ServiceName }
    finally { $safeLauncher = Assert-OwnedPath $launcherRoot ([IO.Path]::GetFileName($launcher)); Remove-Module ServiceTools -ErrorAction SilentlyContinue; Remove-Item -LiteralPath $safeLauncher -Recurse -Force }
    return
}

$stagingRoot = Join-Path (Get-TaxiUpdateRoot $InstallDirectory $ConfigPath) 'UpdateStaging'
$staging = Join-Path $stagingRoot ('package-' + [Guid]::NewGuid().ToString('N'))
$backupRoot = Join-Path (Get-TaxiUpdateRoot $InstallDirectory $ConfigPath) ('UpdateBackups\' + $ServiceName)
New-Item -ItemType Directory -Path $staging,$backupRoot -Force | Out-Null
$updateLock = [IO.FileStream]::new((Join-Path $backupRoot 'update.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
$backup = Join-Path $backupRoot ([DateTime]::Now.ToString('yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N'))
$stateLock = $null; $workLock = $null; $serviceStopped = $false; $replaced = $false; $startedNewRuntime = $false; $wasRunning = $false
$descriptionChanged = $false; $previousDescription = $null
$replacementStartAttempted = $false
try {
    Expand-Archive -LiteralPath $Package -DestinationPath $staging
    $candidate = Join-Path $staging 'media-taxi-current'
    $incoming = @(Read-ProgramManifest $candidate)
    foreach ($required in @('MediaTaxi.exe','MediaTaxi.Service.exe','VERSION','.build-hashes.json')) {
        if ($incoming -notcontains $required) { throw "Incomplete package: $required" }
    }
    $hashes = Get-Content -LiteralPath (Join-Path $candidate '.build-hashes.json') -Raw | ConvertFrom-Json
    foreach ($relative in $incoming | Where-Object { $_ -ne '.build-hashes.json' }) {
        $file = Assert-OwnedPath $candidate $relative
        $entry = $hashes.PSObject.Properties[$relative]
        if (-not $entry -or -not (Test-Path -LiteralPath $file -PathType Leaf) -or (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ine $entry.Value) { throw "Package integrity check failed: $relative" }
    }
    $version = (Get-Content -LiteralPath (Join-Path $candidate 'VERSION') -Raw).Trim()
    $description = Get-TaxiServiceDescription $version
    if ((Invoke-ServiceCli (Join-Path $candidate 'MediaTaxi.Service.exe') @('--version')) -ne "Media Taxi $version") { throw 'Package version mismatch.' }
    Write-Output (Invoke-ServiceCli (Join-Path $candidate 'MediaTaxi.Service.exe') @('--validate-config','--config',$ConfigPath))
    $values = Read-IniValues $ConfigPath
    $state = Resolve-IniPath $ConfigPath $(if ($values['folders:state']) {$values['folders:state']} else {'runtime/state'})
    $work = Resolve-IniPath $ConfigPath $(if ($values['folders:work']) {$values['folders:work']} else {'runtime/work'})
    $protected = @($ConfigPath,$state,$work)
    foreach ($key in $values.Keys) { if ($key -like 'folders:*' -or $key -eq 'logging:directory') { $protected += Resolve-IniPath $ConfigPath $values[$key] } }
    $owned = @(Read-ProgramManifest $InstallDirectory $protected)
    # Apply the same private-path protection to the incoming manifest at its eventual location.
    foreach ($file in $incoming) {
        $target = Assert-OwnedPath $InstallDirectory $file
        foreach ($private in $protected) { if ($target -ieq $private -or $target.StartsWith($private.TrimEnd('\','/') + '\',[StringComparison]::OrdinalIgnoreCase)) { throw "Incoming program refers to private data: $file" } }
    }
    $registration = Get-CimInstance Win32_Service -Filter ("Name='" + $ServiceName + "'")
    if (-not $registration -or -not $registration.PathName.StartsWith(('"' + (Join-Path $InstallDirectory 'MediaTaxi.Service.exe') + '" '),[StringComparison]::OrdinalIgnoreCase) -or $registration.PathName.IndexOf(('--config "' + $ConfigPath + '"'),[StringComparison]::OrdinalIgnoreCase) -lt 0) { throw 'Installed service executable/config does not match this update target.' }
    $previousDescription = $registration.Description
    Close-TaxiWindows $InstallDirectory $ConfigPath
    $wasRunning = (Get-Service -Name $ServiceName).Status -ne 'Stopped'
    Stop-TaxiService $ServiceName; $serviceStopped = $true
    New-Item -ItemType Directory -Path $state,$work -Force | Out-Null
    $stateLock = [IO.FileStream]::new((Join-Path $state 'instance.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
    $workLock = [IO.FileStream]::new((Join-Path $work 'cache.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
    New-Item -ItemType Directory -Path (Join-Path $backup 'program'),(Join-Path $backup 'state') -Force | Out-Null
    Copy-Item -LiteralPath $ConfigPath -Destination (Join-Path $backup 'media-taxi.ini')
    foreach ($file in Get-ChildItem -LiteralPath $state -Force | Where-Object { $_.Name -ne 'instance.lock' }) { Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $backup 'state') -Recurse }
    foreach ($relative in @($owned + @('.build-files.txt','.build-hashes.json') | Select-Object -Unique)) {
        $source = Assert-OwnedPath $InstallDirectory $relative
        if (Test-Path -LiteralPath $source -PathType Leaf) { $target = Assert-OwnedPath (Join-Path $backup 'program') $relative; New-Item -ItemType Directory -Path ([IO.Path]::GetDirectoryName($target)) -Force | Out-Null; Copy-Item -LiteralPath $source -Destination $target }
    }
    $replaced = $true
    foreach ($relative in $owned | Where-Object { $incoming -notcontains $_ }) {
        $obsolete = Assert-OwnedPath $InstallDirectory $relative
        if (Test-Path -LiteralPath $obsolete -PathType Leaf) { Remove-Item -LiteralPath $obsolete -Force }
    }
    foreach ($relative in $incoming) {
        $target = Assert-OwnedPath $InstallDirectory $relative
        New-Item -ItemType Directory -Path ([IO.Path]::GetDirectoryName($target)) -Force | Out-Null
        Copy-Item -LiteralPath (Assert-OwnedPath $candidate $relative) -Destination $target -Force
    }
    $stateLock.Dispose(); $stateLock = $null; $workLock.Dispose(); $workLock = $null
    Set-Service -Name $ServiceName -Description $description
    $descriptionChanged = $true
    if ($wasRunning) {
        # After this point the replacement can write new job states. Never launch
        # an older binary against that live ledger as an automatic rollback.
        $replacementStartAttempted = $true
        Start-Service -Name $ServiceName
        (Get-Service -Name $ServiceName).WaitForStatus([ServiceProcess.ServiceControllerStatus]::Running,[TimeSpan]::FromSeconds(30))
        $deadline = [DateTime]::UtcNow.AddSeconds(30); $snapshot = $null
        while ([DateTime]::UtcNow -lt $deadline) {
            try {
                $snapshot = Invoke-ServiceCli (Join-Path $InstallDirectory 'MediaTaxi.Service.exe') @('--status','--service-name',$ServiceName) | ConvertFrom-Json
                if ($snapshot.state -eq 'Running') { $startedNewRuntime = $true; break }
                if ($snapshot.state -eq 'Faulted' -or $snapshot.state -eq 'Stop failed') { throw ('Runtime startup failed: ' + $snapshot.error) }
            } catch { if ($snapshot -and $snapshot.state -in @('Faulted','Stop failed')) { throw } }
            Start-Sleep -Milliseconds 500
        }
        if (-not $startedNewRuntime -or $snapshot.version -ne $version) { throw 'New service did not report the expected running version.' }
        # Liveness, not readiness: unavailable external storage is a normal degraded state.
        $url = [Uri]$snapshot.options.web.listen
        $builder = [UriBuilder]::new($url); if ($builder.Host -in @('0.0.0.0','::','*','+')) { $builder.Host = 'localhost' }; $builder.Path = '/health/live'
        $response = Invoke-WebRequest -Uri $builder.Uri -UseBasicParsing -TimeoutSec 10
        if ($response.StatusCode -ne 200) { throw 'Dashboard liveness check failed.' }
    }
    foreach ($old in Get-ChildItem -LiteralPath $backupRoot -Directory | Where-Object { $_.FullName -ne $backup }) {
        $safe = Assert-OwnedPath $backupRoot $old.Name; Remove-Item -LiteralPath $safe -Recurse -Force
    }
    Write-Output "Updated Media Taxi to $version. Service running: $wasRunning. Latest rollback backup: $backup"
} catch {
    $failure = $_
    if ($stateLock) { $stateLock.Dispose(); $stateLock = $null }; if ($workLock) { $workLock.Dispose(); $workLock = $null }
    if ($replaced) {
        Stop-TaxiService $ServiceName
        if ($replacementStartAttempted) {
            Write-Warning "Replacement startup was attempted. New program files, INI and current job ledger were retained; automatic rollback/restart was skipped. Correct the reported problem and start this version, or apply a forward fix. Backup: $backup"
            throw $failure
        }
        if ($descriptionChanged) { Set-Service -Name $ServiceName -Description ([string]$previousDescription) }
        foreach ($relative in $incoming | Where-Object { $owned -notcontains $_ }) { $path = Assert-OwnedPath $InstallDirectory $relative; if (Test-Path -LiteralPath $path -PathType Leaf) { Remove-Item -LiteralPath $path -Force } }
        foreach ($file in Get-ChildItem -LiteralPath (Join-Path $backup 'program') -File -Recurse -Force) {
            $relative = $file.FullName.Substring((Join-Path $backup 'program').Length + 1)
            $target = Assert-OwnedPath $InstallDirectory $relative; New-Item -ItemType Directory -Path ([IO.Path]::GetDirectoryName($target)) -Force | Out-Null; Copy-Item -LiteralPath $file.FullName -Destination $target -Force
        }
        Write-Warning "Program files restored before replacement startup; INI and current job ledger retained. Backup: $backup"
    }
    if ($serviceStopped -and $wasRunning) { Start-Service -Name $ServiceName }
    throw $failure
} finally {
    if ($stateLock) { $stateLock.Dispose() }; if ($workLock) { $workLock.Dispose() }; $updateLock.Dispose()
    if (Test-Path -LiteralPath $staging) { $safeStaging = Assert-OwnedPath $stagingRoot ([IO.Path]::GetFileName($staging)); Remove-Item -LiteralPath $safeStaging -Recurse -Force }
}
