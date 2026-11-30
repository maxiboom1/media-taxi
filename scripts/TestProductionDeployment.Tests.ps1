# Relocation uses real files, hashes, locks and state copying. SCM/ACLs/CLI/shortcuts are isolated.
Import-Module (Join-Path $PSScriptRoot 'service/ServiceTools.psm1') -Force -DisableNameChecking
$moveScript = Join-Path $PSScriptRoot 'service/Move-ToProgramFiles.ps1'
Describe 'Separate production program and data folders' {
    BeforeEach {
        $script:moveRoot = Join-Path ([IO.Path]::GetTempPath()) ('taxi-production-test-'+[Guid]::NewGuid().ToString('N'))
        $script:moveSource = Join-Path $moveRoot 'source'
        $script:moveProgram = Join-Path $moveRoot 'Program Files/Media Taxi Ingest'
        $script:moveData = Join-Path $moveRoot 'ProgramData/Media Taxi Ingest'
        $script:moveIni = Join-Path $moveSource 'media-taxi.ini'
        $script:moveRunning = $true; $script:moveFailStart = $false
        New-Item -ItemType Directory -Path $moveSource,(Join-Path $moveSource 'runtime/state'),(Join-Path $moveSource 'runtime/work'),(Join-Path $moveSource 'runtime/logs'),(Join-Path $moveSource 'tools') -Force | Out-Null
        Set-Content -LiteralPath $moveIni -Value "; operator comment`n[folders]`nstate = runtime/state`nwork = runtime/work`n[logging]`ndirectory = runtime/logs"
        Set-Content -LiteralPath (Join-Path $moveSource 'runtime/state/ledger.txt') -Value 'retained ledger'
        Set-Content -LiteralPath (Join-Path $moveSource 'runtime/logs/existing.log') -Value 'retained log'
        Set-Content -LiteralPath (Join-Path $moveSource 'untracked.txt') -Value 'do not install'
        $files=@('MediaTaxi.exe','MediaTaxi.Service.exe','VERSION','tools/ffmpeg.exe','tools/ffprobe.exe','.build-files.txt','.build-hashes.json')
        foreach($file in $files | Where-Object { $_ -notlike '.build-*' }) { Set-Content -LiteralPath (Join-Path $moveSource $file) -Value '1.0.3' }
        $files | Set-Content -LiteralPath (Join-Path $moveSource '.build-files.txt')
        $hashes=@{}; foreach($file in $files | Where-Object { $_ -ne '.build-hashes.json' }) { $hashes[$file]=(Get-FileHash -LiteralPath (Join-Path $moveSource $file)).Hash }
        $hashes|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $moveSource '.build-hashes.json')
        Mock Import-Module {} -ParameterFilter { $Name -like '*ServiceTools.psm1' }
        Mock Assert-Administrator {}
        Mock Set-Acl {}
        Mock New-TaxiStartMenuShortcut {}
        Mock Get-CimInstance { New-CimInstance -ClientOnly -Namespace root/cimv2 -ClassName Win32_Service -Property @{PathName=('"'+(Join-Path $moveSource 'MediaTaxi.Service.exe')+'" --config "'+$moveIni+'" --service-name "MediaTaxi"');StartName=[Security.Principal.WindowsIdentity]::GetCurrent().Name} }
        Mock Get-Service { $item=[pscustomobject]@{Status=$(if($moveRunning){'Running'}else{'Stopped'})};$item|Add-Member ScriptMethod WaitForStatus {param($status,$timeout)} -PassThru }
        Mock Close-TaxiWindows {}
        Mock Stop-TaxiService {$script:moveRunning=$false}
        Mock Start-Service { $script:moveRunning=$true; if($moveFailStart) { Set-Content -LiteralPath (Join-Path $moveData 'runtime/state/ledger.txt') -Value 'new production ledger' } }
        Mock Invoke-CimMethod { [pscustomobject]@{ReturnValue=0} }
        Mock Invoke-ServiceCli {
            param($Executable,$Arguments)
            if($Arguments -contains '--prepare-production') { Copy-Item -LiteralPath $moveIni -Destination (Join-Path $moveData media-taxi.ini); return 'Prepared protected configuration' }
            if($Arguments -contains '--status') { return (@{state=$(if($moveFailStart){'Faulted'}else{'Running'});version='1.0.3'}|ConvertTo-Json) }
            return 'Command completed'
        }
    }
    AfterEach {
        $safe=Assert-OwnedPath ([IO.Path]::GetTempPath()) ([IO.Path]::GetFileName($moveRoot)); Remove-Item -LiteralPath $safe -Recurse -Force
    }
    It 'installs owned binaries separately and preserves source/state/logs and service identity' {
        $hash=(Get-FileHash -LiteralPath $moveIni).Hash
        & $moveScript -SourceDirectory $moveSource -InstallDirectory $moveProgram -DataDirectory $moveData
        (Test-Path -LiteralPath (Join-Path $moveProgram 'MediaTaxi.Service.exe')) | Should Be $true
        (Test-Path -LiteralPath (Join-Path $moveProgram 'untracked.txt')) | Should Be $false
        (Test-Path -LiteralPath (Join-Path $moveProgram 'media-taxi.ini')) | Should Be $false
        (Get-Content -LiteralPath (Join-Path $moveData 'runtime/state/ledger.txt') -Raw).Trim() | Should Be 'retained ledger'
        (Get-Content -LiteralPath (Join-Path $moveData 'runtime/logs/existing.log') -Raw).Trim() | Should Be 'retained log'
        (Get-FileHash -LiteralPath $moveIni).Hash | Should Be $hash
        Assert-MockCalled Invoke-CimMethod -Times 1 -Exactly -Scope It -ParameterFilter {$Arguments.Count -eq 1 -and $Arguments.PathName.Contains($moveProgram) -and $Arguments.PathName.Contains($moveData)}
        Assert-MockCalled Invoke-ServiceCli -Times 1 -Exactly -Scope It -ParameterFilter {$Arguments -contains '--finish-production'}
        Assert-MockCalled New-TaxiStartMenuShortcut -Times 1 -Exactly -Scope It -ParameterFilter {$Executable -eq (Join-Path $moveProgram 'MediaTaxi.exe') -and $SourceExecutable -eq (Join-Path $moveSource 'MediaTaxi.exe') -and $ConfigPath -eq (Join-Path $moveData 'media-taxi.ini')}
    }
    It 'rejects tampering before stopping the service' {
        Add-Content -LiteralPath (Join-Path $moveSource MediaTaxi.exe) -Value 'tampered'
        { & $moveScript -SourceDirectory $moveSource -InstallDirectory $moveProgram -DataDirectory $moveData } | Should Throw
        Assert-MockCalled Stop-TaxiService -Times 0 -Exactly -Scope It
    }
    It 'never overwrites an existing installation or data directory' -TestCases @(@{Target='Program'},@{Target='Data'}) {
        param($Target)
        $existing=if($Target -eq 'Program') {$moveProgram} else {$moveData}
        New-Item -ItemType Directory -Path $existing -Force|Out-Null
        Set-Content -LiteralPath (Join-Path $existing 'operator.txt') -Value 'retained'
        { & $moveScript -SourceDirectory $moveSource -InstallDirectory $moveProgram -DataDirectory $moveData } | Should Throw
        (Get-Content -LiteralPath (Join-Path $existing 'operator.txt') -Raw).Trim() | Should Be 'retained'
        Assert-MockCalled Stop-TaxiService -Times 0 -Exactly -Scope It
    }
    It 'does not stop a service when its GUI has unsaved edits' {
        Mock Close-TaxiWindows {throw 'Unsaved edits'}
        { & $moveScript -SourceDirectory $moveSource -InstallDirectory $moveProgram -DataDirectory $moveData } | Should Throw
        Assert-MockCalled Stop-TaxiService -Times 0 -Exactly -Scope It
        Assert-MockCalled Invoke-ServiceCli -Times 1 -Exactly -Scope It -ParameterFilter {$Arguments -contains '--abort-production'}
    }
    It 'retains busy cache and original credentials and restarts the original service' {
        Set-Content -LiteralPath (Join-Path $moveSource 'runtime/work/delivery.clip') -Value 'owned cache'
        { & $moveScript -SourceDirectory $moveSource -InstallDirectory $moveProgram -DataDirectory $moveData } | Should Throw
        (Get-Content -LiteralPath (Join-Path $moveSource 'runtime/work/delivery.clip') -Raw).Trim() | Should Be 'owned cache'
        Assert-MockCalled Invoke-CimMethod -Times 0 -Exactly -Scope It
        Assert-MockCalled Start-Service -Times 1 -Exactly -Scope It
    }
    It 'never rolls back to an old ledger after production startup was attempted' {
        $script:moveFailStart=$true
        { & $moveScript -SourceDirectory $moveSource -InstallDirectory $moveProgram -DataDirectory $moveData } | Should Throw
        (Get-Content -LiteralPath (Join-Path $moveData 'runtime/state/ledger.txt') -Raw).Trim() | Should Be 'new production ledger'
        Assert-MockCalled Invoke-CimMethod -Times 1 -Exactly -Scope It
        Assert-MockCalled Invoke-ServiceCli -Times 0 -Exactly -Scope It -ParameterFilter {$Arguments -contains '--abort-production' -or $Arguments -contains '--finish-production'}
    }
}
