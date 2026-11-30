[CmdletBinding()]
param(
    [string]$SourceDirectory,
    [string]$InstallDirectory,
    [string]$DataDirectory,
    [string]$ServiceName = 'MediaTaxi'
)
$ErrorActionPreference = 'Stop'
if (-not $SourceDirectory) { $SourceDirectory = Split-Path -Parent $PSScriptRoot }
if (-not $InstallDirectory) { $InstallDirectory = Join-Path $env:ProgramFiles 'Media Taxi Ingest' }
if (-not $DataDirectory) { $DataDirectory = Join-Path $env:ProgramData 'Media Taxi Ingest' }
Import-Module (Join-Path $PSScriptRoot 'ServiceTools.psm1') -Force -DisableNameChecking
Assert-Administrator
$SourceDirectory = Resolve-FullPath $SourceDirectory
$InstallDirectory = Resolve-FullPath $InstallDirectory
$DataDirectory = Resolve-FullPath $DataDirectory
if ($ServiceName -notmatch '^[A-Za-z0-9_.-]{1,80}$') { throw 'Invalid service name.' }
foreach ($target in @($InstallDirectory,$DataDirectory)) {
    if (Test-Path -LiteralPath $target) { throw "Target already exists; nothing was changed: $target" }
    [void](Assert-OwnedPath ([IO.Path]::GetDirectoryName($target)) ([IO.Path]::GetFileName($target)))
    foreach ($other in @($SourceDirectory,$InstallDirectory,$DataDirectory) | Where-Object { $_ -ine $target }) {
        if ($target.StartsWith($other.TrimEnd('\','/')+'\',[StringComparison]::OrdinalIgnoreCase) -or $other.StartsWith($target.TrimEnd('\','/')+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Installation, data and source folders must be separate.' }
    }
}
if ($InstallDirectory -ieq $DataDirectory -or $InstallDirectory -ieq $SourceDirectory -or $DataDirectory -ieq $SourceDirectory) { throw 'Installation, data and source folders must be different.' }
$registration = Get-CimInstance Win32_Service -Filter ("Name='"+$ServiceName+"'")
$oldCommand = if ($registration) { $registration.PathName } else { '' }
$sourceExe = Join-Path $SourceDirectory 'MediaTaxi.Service.exe'
if (-not $oldCommand.StartsWith(('"'+$sourceExe+'" '),[StringComparison]::OrdinalIgnoreCase) -or $oldCommand -notmatch '(?:^|\s)--config\s+"([^"]+)"') { throw 'The installed service does not use the selected source directory/configuration.' }
$oldIni = $Matches[1]
$account = $registration.StartName -replace '^\.\\', ($env:COMPUTERNAME+'\')
$operatorSid = ([Security.Principal.NTAccount]::new($account)).Translate([Security.Principal.SecurityIdentifier])
if ([Security.Principal.WindowsIdentity]::GetCurrent().User.Value -ne $operatorSid.Value) { throw 'Run elevated as the existing service/operator Windows account so protected destination passwords remain accessible.' }
$owned = @(Read-ProgramManifest $SourceDirectory)
$hashes = Get-Content -LiteralPath (Join-Path $SourceDirectory '.build-hashes.json') -Raw | ConvertFrom-Json
foreach ($relative in $owned | Where-Object { $_ -ne '.build-hashes.json' }) {
    $file = Assert-OwnedPath $SourceDirectory $relative
    $hash = $hashes.PSObject.Properties[$relative]
    if (-not $hash -or (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ine $hash.Value) { throw "Source program integrity check failed: $relative" }
}
foreach ($required in @('MediaTaxi.exe','MediaTaxi.Service.exe','tools/ffmpeg.exe','tools/ffprobe.exe')) {
    if ($owned -notcontains $required.Replace('/', '\') -and $owned -notcontains $required) { throw "Incomplete source package: $required" }
}
Write-Output (Invoke-ServiceCli $sourceExe @('--validate-config','--config',$oldIni))
$wasRunning = (Get-Service $ServiceName).Status -ne 'Stopped'
$prepared = $false; $stopped = $false; $changed = $false; $startRequested = $false
$stateLock = $null; $workLock = $null
$newIni = Join-Path $DataDirectory 'media-taxi.ini'
$newExe = Join-Path $InstallDirectory 'MediaTaxi.Service.exe'
$newGui = Join-Path $InstallDirectory 'MediaTaxi.exe'
try {
    New-Item -ItemType Directory -Path $InstallDirectory,$DataDirectory -Force | Out-Null
    # Writable data belongs to this operator, SYSTEM and administrators; binaries retain Program Files ACLs.
    $acl = New-Object Security.AccessControl.DirectorySecurity
    $acl.SetAccessRuleProtection($true,$false)
    foreach ($entry in @(@('S-1-5-18','FullControl'),@('S-1-5-32-544','FullControl'),@($operatorSid.Value,'Modify'))) {
        $rule = New-Object Security.AccessControl.FileSystemAccessRule ([Security.Principal.SecurityIdentifier]::new($entry[0])),$entry[1],'ContainerInherit,ObjectInherit','None','Allow'
        $acl.AddAccessRule($rule)
    }
    Set-Acl -LiteralPath $DataDirectory -AclObject $acl
    foreach ($relative in $owned) {
        $target = Assert-OwnedPath $InstallDirectory $relative
        New-Item -ItemType Directory -Path ([IO.Path]::GetDirectoryName($target)) -Force | Out-Null
        Copy-Item -LiteralPath (Assert-OwnedPath $SourceDirectory $relative) -Destination $target
    }
    Write-Output (Invoke-ServiceCli $newGui @('--prepare-production','--source-config',$oldIni,'--config',$newIni,'--install-directory',$InstallDirectory))
    $prepared = $true
    Write-Output (Invoke-ServiceCli $newExe @('--validate-config','--config',$newIni))
    Close-TaxiWindows $SourceDirectory $oldIni
    Stop-TaxiService $ServiceName; $stopped = $true
    $values = Read-IniValues $oldIni
    $oldState = Resolve-IniPath $oldIni $(if ($values['folders:state']) { $values['folders:state'] } else { 'runtime/state' })
    $oldWork = Resolve-IniPath $oldIni $(if ($values['folders:work']) { $values['folders:work'] } else { 'runtime/work' })
    $stateLock = [IO.FileStream]::new((Join-Path $oldState 'instance.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
    $workLock = [IO.FileStream]::new((Join-Path $oldWork 'cache.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
    if (Get-ChildItem -LiteralPath $oldWork -File -Recurse -Force | Where-Object { $_.FullName -ine (Join-Path $oldWork 'cache.lock') } | Select-Object -First 1) { throw 'Temporary cache still contains files. Let active jobs/cleanup finish, then retry. Nothing was removed.' }
    $newState = Join-Path $DataDirectory 'runtime/state'
    New-Item -ItemType Directory -Path $newState,(Join-Path $DataDirectory 'runtime/work'),(Join-Path $DataDirectory 'runtime/logs'),(Join-Path $DataDirectory 'InstallationBackup') -Force | Out-Null
    Copy-Item -LiteralPath $oldIni -Destination (Join-Path $DataDirectory 'InstallationBackup/media-taxi.ini')
    foreach ($file in Get-ChildItem -LiteralPath $oldState -Force | Where-Object { $_.Name -ne 'instance.lock' }) {
        [void](Assert-OwnedPath $oldState $file.Name)
        Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $newState $file.Name) -Recurse
    }
    $logDirectory = Resolve-IniPath $oldIni $(if ($values['logging:directory']) { $values['logging:directory'] } else { 'runtime/logs' })
    if (Test-Path -LiteralPath $logDirectory) {
        foreach ($file in Get-ChildItem -LiteralPath $logDirectory -File -Force) {
            [void](Assert-OwnedPath $logDirectory $file.Name)
            Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $DataDirectory ('runtime/logs/'+$file.Name))
        }
    }
    $stateLock.Dispose(); $stateLock = $null; $workLock.Dispose(); $workLock = $null
    $newCommand = '"'+$newExe+'" --config "'+$newIni+'" --service-name "'+$ServiceName+'"'
    $result = Invoke-CimMethod -InputObject $registration -MethodName Change -Arguments @{ PathName=$newCommand }
    if ($result.ReturnValue -ne 0) { throw "Cannot change service executable path; Windows result $($result.ReturnValue)." }
    $changed = $true
    if ($wasRunning) {
        # Once the new engine may have written its ledger, never switch back to the old state.
        $startRequested = $true
        Start-Service $ServiceName
        (Get-Service $ServiceName).WaitForStatus([ServiceProcess.ServiceControllerStatus]::Running,[TimeSpan]::FromSeconds(30))
        $snapshot = $null; $deadline = [DateTime]::UtcNow.AddSeconds(30)
        do {
            try { $snapshot = Invoke-ServiceCli $newExe @('--status','--service-name',$ServiceName) | ConvertFrom-Json } catch { }
            if ($snapshot -and $snapshot.state -eq 'Running') { break }
            if ($snapshot -and $snapshot.state -eq 'Faulted') { throw 'Service startup reported a fault. Keep the new data directory for diagnosis.' }
            Start-Sleep -Milliseconds 500
        } while ([DateTime]::UtcNow -lt $deadline)
        if (-not $snapshot -or $snapshot.state -ne 'Running' -or $snapshot.version -ne (Get-Content -LiteralPath (Join-Path $InstallDirectory VERSION) -Raw).Trim()) { throw 'Production service has not reported the expected running version.' }
    }
    try { Write-Output (Invoke-ServiceCli $newGui @('--finish-production','--source-config',$oldIni,'--config',$newIni)) }
    catch { Write-Warning 'Production is installed. Old protected credential copies were retained; current production entries remain intact.' }
    New-TaxiStartMenuShortcut $newGui (Join-Path $SourceDirectory 'MediaTaxi.exe') $newIni
    Write-Output "Installed program: $InstallDirectory"
    Write-Output "Writable configuration/state/logs/cache: $DataDirectory"
    Write-Output 'Service identity and startup policy retained. Original files retained; no Desktop paths are required by the installed application.'
} catch {
    if ($stateLock) { $stateLock.Dispose(); $stateLock = $null }; if ($workLock) { $workLock.Dispose(); $workLock = $null }
    if (-not $startRequested) {
        if ($changed) { $restore = Invoke-CimMethod -InputObject $registration -MethodName Change -Arguments @{ PathName=$oldCommand }; if ($restore.ReturnValue -ne 0) { throw 'Cannot restore original service path; retain both directories and inspect Windows Services.' } }
        if ($prepared) { try { [void](Invoke-ServiceCli $newGui @('--abort-production','--source-config',$oldIni,'--config',$newIni)) } catch { Write-Warning 'Unused production credential copies may remain; original credentials were retained.' } }
        if ($stopped -and $wasRunning) { Start-Service $ServiceName }
    } else { Write-Warning "The service now uses $newIni. Its current ledger was retained; no rollback to the old Desktop ledger was attempted." }
    throw
} finally {
    if ($stateLock) { $stateLock.Dispose() }; if ($workLock) { $workLock.Dispose() }
}
