# Pester 3+; runs on stock Windows PowerShell. Files/ZIPs/hashes/rollback are real;
# only elevation, SCM, management commands and HTTP are replaced with local test doubles.
$project = Split-Path -Parent $PSScriptRoot
Import-Module (Join-Path $PSScriptRoot 'service/ServiceTools.psm1') -Force -DisableNameChecking
$updateScript = Join-Path $PSScriptRoot 'service/Update-Service.ps1'

Describe 'Service update publication safety' {
    BeforeEach {
        $script:testRoot = Join-Path ([IO.Path]::GetTempPath()) ('taxi-update-test-' + [Guid]::NewGuid().ToString('N'))
        $script:installed = Join-Path $testRoot 'installed'
        $script:packageRoot = Join-Path $testRoot 'incoming/media-taxi-current'
        $script:ini = Join-Path $installed 'media-taxi.ini'
        $script:serviceName = 'MediaTaxi.Test'
        $script:running = $false; $script:failStartup = $false; $script:starts = 0
        $script:priorProgramData = $env:ProgramData; $env:ProgramData = Join-Path $testRoot 'program-data'
        New-Item -ItemType Directory -Path $installed,$packageRoot,(Join-Path $installed 'runtime/state'),(Join-Path $installed 'runtime/work') -Force | Out-Null
        Set-Content -LiteralPath $ini -Value "; Private operator comment`n[folders]`nstate=runtime/state`nwork=runtime/work"
        Set-Content -LiteralPath (Join-Path $installed 'runtime/state/ledger.txt') -Value 'original ledger'
        Set-Content -LiteralPath (Join-Path $installed 'unrelated.txt') -Value 'operator file'
        foreach ($file in @('MediaTaxi.Service.exe','MediaTaxi.exe','VERSION','owned.dll','obsolete.dll')) { Set-Content -LiteralPath (Join-Path $installed $file) -Value 'old' }
        @('MediaTaxi.Service.exe','MediaTaxi.exe','VERSION','owned.dll','obsolete.dll','.build-files.txt') | Set-Content -LiteralPath (Join-Path $installed '.build-files.txt')
        foreach ($file in @('MediaTaxi.Service.exe','MediaTaxi.exe','owned.dll')) { Set-Content -LiteralPath (Join-Path $packageRoot $file) -Value 'new' }
        Set-Content -LiteralPath (Join-Path $packageRoot 'VERSION') -Value '1.0.0'
        function script:Build-Package {
            $files = @('MediaTaxi.Service.exe','MediaTaxi.exe','VERSION','owned.dll','.build-files.txt','.build-hashes.json')
            $files | Set-Content -LiteralPath (Join-Path $packageRoot '.build-files.txt')
            $hashes = @{}; foreach($file in $files | Where-Object { $_ -ne '.build-hashes.json' }) { $hashes[$file]=(Get-FileHash -LiteralPath (Join-Path $packageRoot $file)).Hash }
            $hashes | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $packageRoot '.build-hashes.json')
            $script:zip=Join-Path $testRoot 'update.zip'; Compress-Archive -Path $packageRoot -DestinationPath $zip -Force
        }
        Build-Package
        Mock Import-Module {} -ParameterFilter { $Name -like '*ServiceTools.psm1' }
        Mock Assert-Administrator {}
        Mock Close-TaxiWindows {}
        Mock Stop-TaxiService {}
        Mock Get-CimInstance { [pscustomobject]@{ PathName=('"'+(Join-Path $installed 'MediaTaxi.Service.exe')+'" --config "'+$ini+'" --service-name "MediaTaxi.Test"') } }
        Mock Get-Service {
            $item = [pscustomobject]@{ Status=$(if($running){'Running'}else{'Stopped'}) }
            $item | Add-Member ScriptMethod WaitForStatus { param($status,$timeout) } -PassThru
        }
        Mock Start-Service { $script:starts++; $script:running=$true; if($failStartup -and $starts -eq 1) { Set-Content -LiteralPath (Join-Path $installed 'runtime/state/ledger.txt') -Value 'new runtime ledger' } }
        Mock Invoke-ServiceCli {
            param($Executable,$Arguments)
            if ($Arguments -contains '--version') { return 'Media Taxi 1.0.0' }
            if ($Arguments -contains '--validate-config') { return 'Configuration valid' }
            if ($Arguments -contains '--status') { return (@{state=$(if($failStartup){'Faulted'}else{'Running'});error='synthetic startup failure';version='1.0.0';options=@{web=@{listen='http://127.0.0.1:9999'}}} | ConvertTo-Json -Depth 5) }
            throw 'Unexpected test command'
        }
        Mock Invoke-WebRequest { [pscustomobject]@{StatusCode=200} }
    }
    AfterEach {
        $env:ProgramData=$priorProgramData
        $safe = Assert-OwnedPath ([IO.Path]::GetTempPath()) ([IO.Path]::GetFileName($testRoot))
        Remove-Item -LiteralPath $safe -Recurse -Force
    }
    It 'replaces only owned files and preserves private INI, state and unrelated files with a stopped service' {
        $before=(Get-FileHash -LiteralPath $ini).Hash
        & $updateScript -Package $zip -InstallDirectory $installed -ServiceName $serviceName
        (Get-Content -LiteralPath (Join-Path $installed 'owned.dll') -Raw).Trim() | Should Be 'new'
        (Get-Content -LiteralPath (Join-Path $installed 'runtime/state/ledger.txt') -Raw).Trim() | Should Be 'original ledger'
        (Get-FileHash -LiteralPath $ini).Hash | Should Be $before
        (Test-Path -LiteralPath (Join-Path $installed 'unrelated.txt')) | Should Be $true
        (Test-Path -LiteralPath (Join-Path $installed 'obsolete.dll')) | Should Be $false
        Assert-MockCalled Start-Service -Times 0 -Exactly -Scope It
    }
    It 'starts an originally running service and checks liveness rather than storage readiness' {
        $script:running=$true
        & $updateScript -Package $zip -InstallDirectory $installed -ServiceName $serviceName
        Assert-MockCalled Start-Service -Times 1 -Exactly -Scope It
        Assert-MockCalled Invoke-WebRequest -Times 1 -Exactly -Scope It -ParameterFilter { $Uri.AbsolutePath -eq '/health/live' }
    }
    It 'restores program files after startup failure without rolling back a changed ledger' {
        $script:running=$true; $script:failStartup=$true
        { & $updateScript -Package $zip -InstallDirectory $installed -ServiceName $serviceName } | Should Throw
        (Get-Content -LiteralPath (Join-Path $installed 'owned.dll') -Raw).Trim() | Should Be 'old'
        (Get-Content -LiteralPath (Join-Path $installed 'runtime/state/ledger.txt') -Raw).Trim() | Should Be 'new runtime ledger'
        (Test-Path -LiteralPath (Join-Path $installed 'obsolete.dll')) | Should Be $true
        Assert-MockCalled Start-Service -Times 2 -Exactly -Scope It
    }
    It 'rejects a tampered ZIP before stopping the installed service' {
        Add-Content -LiteralPath (Join-Path $packageRoot 'owned.dll') -Value 'tampered'
        Compress-Archive -Path $packageRoot -DestinationPath $zip -Force
        { & $updateScript -Package $zip -InstallDirectory $installed -ServiceName $serviceName } | Should Throw
        Assert-MockCalled Stop-TaxiService -Times 0 -Exactly -Scope It
        (Get-Content -LiteralPath (Join-Path $installed 'owned.dll') -Raw).Trim() | Should Be 'old'
    }
    It 'rejects path traversal and private runtime paths' {
        { Assert-OwnedPath $installed '../escape.txt' } | Should Throw
        Add-Content -LiteralPath (Join-Path $installed '.build-files.txt') -Value 'runtime/state/ledger.txt'
        { Read-ProgramManifest $installed } | Should Throw
    }
    It 'does not stop the service when a management window has unsaved edits' {
        Mock Close-TaxiWindows { throw 'Unsaved draft' }
        { & $updateScript -Package $zip -InstallDirectory $installed -ServiceName $serviceName } | Should Throw
        Assert-MockCalled Stop-TaxiService -Times 0 -Exactly -Scope It
    }
    It 'bootstraps an updater located inside the installation before replacing files' {
        $tools = Join-Path $installed 'service'; New-Item -ItemType Directory -Path $tools | Out-Null
        Copy-Item -LiteralPath $updateScript,(Join-Path $PSScriptRoot 'service/ServiceTools.psm1') -Destination $tools
        Mock Remove-Module {}
        & (Join-Path $tools 'Update-Service.ps1') -Package $zip -InstallDirectory $installed -ServiceName $serviceName
        (Get-Content -LiteralPath (Join-Path $installed 'owned.dll') -Raw).Trim() | Should Be 'new'
    }
}
