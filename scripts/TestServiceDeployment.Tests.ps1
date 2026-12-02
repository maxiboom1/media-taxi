# Pester 3+; runs on stock Windows PowerShell. Files/ZIPs/hashes/rollback are real;
# only elevation, SCM, management commands and HTTP are replaced with local test doubles.
$project = Split-Path -Parent $PSScriptRoot
Import-Module (Join-Path $PSScriptRoot 'service/ServiceTools.psm1') -Force -DisableNameChecking
$updateScript = Join-Path $PSScriptRoot 'service/Update-Service.ps1'

Describe 'Versioned service description' {
    It 'uses only the operator service name and supplied version' {
        (Get-TaxiServiceDescription '1.0.9') | Should Be "I/O Systems Media Taxi Ingest Service. Ver 1.0.9"
        (Get-TaxiServiceDescription '2.3.4') | Should Match 'Ver 2\.3\.4$'
    }
    It 'rejects missing or invalid versions' {
        { Get-TaxiServiceDescription '' } | Should Throw
        { Get-TaxiServiceDescription "1.0.9`nother" } | Should Throw
    }
}

Describe 'Windows PowerShell File entrypoints' {
    It 'resolves script-relative defaults from System32 and preserves explicit targets' -TestCases @(
        @{ ScriptName='Install-Service.ps1'; Explicit=$false },
        @{ ScriptName='Update-Service.ps1'; Explicit=$false },
        @{ ScriptName='Install-Service.ps1'; Explicit=$true },
        @{ ScriptName='Update-Service.ps1'; Explicit=$true }
    ) {
        param($ScriptName,$Explicit)
        $root=Join-Path ([IO.Path]::GetTempPath()) ('taxi entrypoint '+[Guid]::NewGuid().ToString('N'))
        $serviceFolder=Join-Path $root 'service'; New-Item -ItemType Directory -Path $serviceFolder -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot ('service/'+$ScriptName)) -Destination $serviceFolder
        # Stop before any privileged work. Exercise the unchanged production script
        # in a real powershell.exe -File process, replacing only its helper module.
        Set-Content -LiteralPath (Join-Path $serviceFolder 'ServiceTools.psm1') -Value @'
function Assert-Administrator {}
function Resolve-FullPath([string]$Path) { [Console]::WriteLine('Resolved installation: '+$Path); throw 'Entrypoint test complete' }
'@
        $info=New-Object Diagnostics.ProcessStartInfo
        $info.FileName=Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
        $info.WorkingDirectory=Join-Path $env:SystemRoot 'System32'
        $info.Arguments='-NoProfile -ExecutionPolicy Bypass -File "'+(Join-Path $serviceFolder $ScriptName)+'"'
        if($ScriptName -eq 'Update-Service.ps1') { $info.Arguments += ' -Package "C:\unused-test.zip"' }
        $expected=$root
        if($Explicit) { $expected=Join-Path $root 'explicit target'; $info.Arguments += ' -InstallDirectory "'+$expected+'"' }
        $info.UseShellExecute=$false; $info.CreateNoWindow=$true; $info.RedirectStandardError=$true; $info.RedirectStandardOutput=$true
        $process=$null
        try {
            $process=[Diagnostics.Process]::Start($info)
            $stdout=$process.StandardOutput.ReadToEndAsync(); $stderr=$process.StandardError.ReadToEndAsync()
            if(-not $process.WaitForExit(15000)) { $process.Kill(); throw 'Entrypoint test timed out.' }
            $resolved=$stdout.GetAwaiter().GetResult(); $output=$resolved+$stderr.GetAwaiter().GetResult()
            $resolved | Should Match ([Regex]::Escape('Resolved installation: '+$expected))
            $output | Should Not Match 'ParameterArgumentValidationErrorEmptyStringNotAllowed'
        } finally {
            if($process) { $process.Dispose() }
            $safe=Assert-OwnedPath ([IO.Path]::GetTempPath()) ([IO.Path]::GetFileName($root)); Remove-Item -LiteralPath $safe -Recurse -Force
        }
    }
}

Describe 'Service update publication safety' {
    BeforeEach {
        $script:testRoot = Join-Path ([IO.Path]::GetTempPath()) ('taxi-update-test-' + [Guid]::NewGuid().ToString('N'))
        $script:installed = Join-Path $testRoot 'installed'
        $script:packageRoot = Join-Path $testRoot 'incoming/media-taxi-current'
        $script:ini = Join-Path $installed 'media-taxi.ini'
        $script:serviceName = 'MediaTaxi.Test'
        $script:running = $false; $script:failStartup = $false; $script:starts = 0
        $script:scm = @{ Description = 'Previous service description' }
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
        Mock Get-CimInstance { [pscustomobject]@{ Description=$scm.Description; PathName=('"'+(Join-Path $installed 'MediaTaxi.Service.exe')+'" --config "'+$ini+'" --service-name "MediaTaxi.Test"') } }
        Mock Set-Service { param($Name,$Description); $scm.Description = $Description }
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
        $scm.Description | Should Be (Get-TaxiServiceDescription '1.0.0')
        Assert-MockCalled Set-Service -Times 1 -Exactly -Scope It -ParameterFilter { $Name -eq $serviceName -and $Description -like '*Ver 1.0.0' }
    }
    It 'starts an originally running service and checks liveness rather than storage readiness' {
        $script:running=$true
        & $updateScript -Package $zip -InstallDirectory $installed -ServiceName $serviceName
        Assert-MockCalled Start-Service -Times 1 -Exactly -Scope It
        Assert-MockCalled Invoke-WebRequest -Times 1 -Exactly -Scope It -ParameterFilter { $Uri.AbsolutePath -eq '/health/live' }
        $scm.Description | Should Be (Get-TaxiServiceDescription '1.0.0')
    }
    It 'retains replacement files and ledger after startup was attempted instead of launching an older binary' {
        $script:running=$true; $script:failStartup=$true
        { & $updateScript -Package $zip -InstallDirectory $installed -ServiceName $serviceName } | Should Throw
        (Get-Content -LiteralPath (Join-Path $installed 'owned.dll') -Raw).Trim() | Should Be 'new'
        (Get-Content -LiteralPath (Join-Path $installed 'runtime/state/ledger.txt') -Raw).Trim() | Should Be 'new runtime ledger'
        (Test-Path -LiteralPath (Join-Path $installed 'obsolete.dll')) | Should Be $false
        Assert-MockCalled Start-Service -Times 1 -Exactly -Scope It
        $scm.Description | Should Be (Get-TaxiServiceDescription '1.0.0')
        Assert-MockCalled Set-Service -Times 1 -Exactly -Scope It
    }
    It 'restores old files only if replacement startup has not been attempted' {
        $script:running=$true
        Mock Set-Service { throw 'Registration update failed before startup' }
        { & $updateScript -Package $zip -InstallDirectory $installed -ServiceName $serviceName } | Should Throw
        (Get-Content -LiteralPath (Join-Path $installed 'owned.dll') -Raw).Trim() | Should Be 'old'
        (Get-Content -LiteralPath (Join-Path $installed 'runtime/state/ledger.txt') -Raw).Trim() | Should Be 'original ledger'
        (Test-Path -LiteralPath (Join-Path $installed 'obsolete.dll')) | Should Be $true
        Assert-MockCalled Start-Service -Times 1 -Exactly -Scope It
    }
    It 'rejects a tampered ZIP before stopping the installed service' {
        Add-Content -LiteralPath (Join-Path $packageRoot 'owned.dll') -Value 'tampered'
        Compress-Archive -Path $packageRoot -DestinationPath $zip -Force
        { & $updateScript -Package $zip -InstallDirectory $installed -ServiceName $serviceName } | Should Throw
        Assert-MockCalled Stop-TaxiService -Times 0 -Exactly -Scope It
        Assert-MockCalled Set-Service -Times 0 -Exactly -Scope It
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
