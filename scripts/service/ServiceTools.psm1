Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Assert-Administrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    if (-not ([Security.Principal.WindowsPrincipal]::new($identity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run this script in an elevated PowerShell window.' }
}
function Resolve-FullPath([string]$Path) { return [IO.Path]::GetFullPath($Path) }
function Get-TaxiServiceDescription([string]$Version) {
    if ($Version -notmatch '^\d+\.\d+\.\d+(?:[-+][0-9A-Za-z.-]+)?$') { throw 'Invalid Media Taxi version for service description.' }
    return "Broadcast ingest, Tria delivery and newsroom proxies. GUI may be closed.`r`n`r`nI/O Systems Media Taxi Ingest Service. Ver $Version"
}
function Get-TaxiConfigurationPath([string]$Directory, [string]$Name) {
    $registration = Get-CimInstance Win32_Service -Filter ("Name='" + $Name.Replace("'","''") + "'")
    if ($registration -and $registration.PathName.StartsWith(('"' + (Join-Path $Directory 'MediaTaxi.Service.exe') + '" '),[StringComparison]::OrdinalIgnoreCase) -and $registration.PathName -match '(?:^|\s)--config\s+"([^"]+)"') { return $Matches[1] }
    return Join-Path $Directory 'media-taxi.ini'
}
function Get-TaxiUpdateRoot([string]$Directory, [string]$Ini) {
    $data = [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($Ini))
    $program = [IO.Path]::GetFullPath($Directory).TrimEnd('\','/')
    if ($data -ieq $program -or $data.StartsWith($program+'\',[StringComparison]::OrdinalIgnoreCase)) { return Join-Path $env:ProgramData 'Media Taxi Ingest' }
    return $data
}
function New-TaxiStartMenuShortcut([string]$Executable, [string]$SourceExecutable, [string]$ConfigPath) {
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut((Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'Media Taxi Ingest.lnk'))
    $shortcut.TargetPath = $Executable; $shortcut.WorkingDirectory = [IO.Path]::GetDirectoryName($Executable); $shortcut.IconLocation = $Executable+',0'; $shortcut.Save()
    foreach ($desktop in @([Environment]::GetFolderPath('Desktop'),[Environment]::GetFolderPath('CommonDesktopDirectory')) | Select-Object -Unique) {
        if (-not (Test-Path -LiteralPath $desktop)) { continue }
        foreach ($file in Get-ChildItem -LiteralPath $desktop -File -Filter '*.lnk') {
            $link = $shell.CreateShortcut($file.FullName)
            if ($link.TargetPath -ine $SourceExecutable) { continue }
            $link.TargetPath = $Executable; $link.WorkingDirectory = [IO.Path]::GetDirectoryName($Executable); $link.IconLocation = $Executable+',0'
            if ($link.Arguments -match '(?:^|\s)--config\s+') { $link.Arguments = '--config "'+$ConfigPath+'"' }
            $link.Save()
        }
    }
}
function Resolve-IniPath([string]$Ini, [string]$Value) {
    if ([IO.Path]::IsPathRooted($Value)) { return [IO.Path]::GetFullPath($Value) }
    return [IO.Path]::GetFullPath((Join-Path ([IO.Path]::GetDirectoryName($Ini)) $Value))
}
function Read-IniValues([string]$Ini) {
    $values = @{}; $section = ''
    foreach ($line in Get-Content -LiteralPath $Ini -Encoding UTF8) {
        if ($line -match '^\s*\[([^\]]+)\]') { $section = $Matches[1] }
        elseif ($line -match '^\s*([^;#=]+?)\s*=\s*(.*?)\s*$') { $values[($section + ':' + $Matches[1])] = $Matches[2] }
    }
    return $values
}
function Assert-OwnedPath([string]$Root, [string]$Relative) {
    if ([IO.Path]::IsPathRooted($Relative)) { throw "Manifest contains an absolute path: $Relative" }
    $base = [IO.Path]::GetFullPath($Root).TrimEnd('\','/')
    $path = [IO.Path]::GetFullPath((Join-Path $base $Relative))
    if (-not $path.StartsWith($base + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw "Path escaped program folder: $Relative" }
    $ancestor = $path
    while ($ancestor.Length -ge $base.Length) {
        if (Test-Path -LiteralPath $ancestor) {
            if ((Get-Item -LiteralPath $ancestor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked program path is not allowed: $ancestor" }
        }
        $ancestor = [IO.Path]::GetDirectoryName($ancestor)
        if (-not $ancestor) { break }
    }
    return $path
}
function Read-ProgramManifest([string]$Root, [string[]]$Protected = @()) {
    $manifest = Join-Path $Root '.build-files.txt'
    if (-not (Test-Path -LiteralPath $manifest)) { throw "Program manifest missing: $manifest" }
    $files = @(Get-Content -LiteralPath $manifest | Where-Object { $_ })
    foreach ($file in $files) {
        $path = Assert-OwnedPath $Root $file
        if ($file -ieq 'media-taxi.ini' -or $file -match '^runtime([/\\]|$)') { throw "Manifest refers to private data: $file" }
        foreach ($private in $Protected) {
            if ($path -ieq $private -or $path.StartsWith($private.TrimEnd('\','/') + '\', [StringComparison]::OrdinalIgnoreCase)) { throw "Manifest refers to a configured data path: $path" }
        }
    }
    return $files
}
function Invoke-ServiceCli([string]$Executable, [string[]]$Arguments) {
    # Paths cannot contain a quote on Windows. No credentials are passed to a process.
    $info = New-Object Diagnostics.ProcessStartInfo
    $info.FileName = $Executable; $info.Arguments = ($Arguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
    $info.UseShellExecute = $false; $info.CreateNoWindow = $true; $info.RedirectStandardOutput = $true; $info.RedirectStandardError = $true
    $process = [Diagnostics.Process]::Start($info)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync(); $stderr = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(30000)) { $process.Kill(); throw 'Service command timed out.' }
        $output = $stdout.GetAwaiter().GetResult(); $failure = $stderr.GetAwaiter().GetResult()
        if ($process.ExitCode -ne 0) { throw "Service command failed: $failure" }
        return $output.Trim()
    } finally { $process.Dispose() }
}
function Stop-TaxiService([string]$Name) {
    $service = Get-Service -Name $Name -ErrorAction Stop
    $record = Get-CimInstance Win32_Service -Filter ("Name='" + $Name.Replace("'","''") + "'")
    $process = $null
    if ($record.ProcessId) { $process = Get-Process -Id $record.ProcessId -ErrorAction SilentlyContinue }
    try {
        if ($service.Status -ne 'Stopped') {
            if ($service.Status -ne 'StopPending') { $service.Stop() }
            $service.WaitForStatus([ServiceProcess.ServiceControllerStatus]::Stopped, [TimeSpan]::FromSeconds(45))
        }
        if ($process) {
            $deadline=[DateTime]::UtcNow.AddSeconds(10)
            do {
                $stillRunning=Get-Process -Id $process.Id -ErrorAction SilentlyContinue
                if (-not $stillRunning) { break }
                $stillRunning.Dispose(); Start-Sleep -Milliseconds 100
            } while([DateTime]::UtcNow -lt $deadline)
            if ($stillRunning) { throw 'Service process has not exited. Update/restart blocked.' }
        }
    } finally { if ($process) { $process.Dispose() }; $service.Dispose() }
}
function Grant-TaxiOperator([string]$Name, [string]$Account) {
    $sid = ([Security.Principal.NTAccount]::new($Account)).Translate([Security.Principal.SecurityIdentifier])
    $text = (& sc.exe sdshow $Name | Where-Object { $_ -match '^[DOGS]:' }) -join ''
    if ($LASTEXITCODE -ne 0 -or -not $text) { throw 'Cannot read service security descriptor.' }
    $descriptor = [Security.AccessControl.RawSecurityDescriptor]::new($text)
    # Query configuration/status, enumerate dependents, start, stop, read permissions. No CHANGE_CONFIG.
    $ace = [Security.AccessControl.CommonAce]::new([Security.AccessControl.AceFlags]::None, [Security.AccessControl.AceQualifier]::AccessAllowed, 0x2003d, $sid, $false, $null)
    $descriptor.DiscretionaryAcl.InsertAce($descriptor.DiscretionaryAcl.Count, $ace)
    & sc.exe sdset $Name ($descriptor.GetSddlForm([Security.AccessControl.AccessControlSections]::All)) | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Cannot grant operator service permissions.' }
}
function Grant-ServiceLogon([string]$Account) {
    if (-not ('TaxiServiceRights' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
public static class TaxiServiceRights {
    [StructLayout(LayoutKind.Sequential)] struct Attributes { public int Length; public IntPtr RootDirectory, ObjectName; public uint Flags; public IntPtr SecurityDescriptor, SecurityQualityOfService; }
    [StructLayout(LayoutKind.Sequential)] struct Unicode { public ushort Length, MaximumLength; public IntPtr Buffer; }
    [DllImport("advapi32.dll")] static extern uint LsaOpenPolicy(IntPtr system, ref Attributes attributes, uint access, out IntPtr policy);
    [DllImport("advapi32.dll")] static extern uint LsaAddAccountRights(IntPtr policy, byte[] sid, Unicode[] rights, uint count);
    [DllImport("advapi32.dll")] static extern uint LsaClose(IntPtr policy);
    [DllImport("advapi32.dll")] static extern uint LsaNtStatusToWinError(uint status);
    public static void Grant(string account) {
        var sid = (SecurityIdentifier)new NTAccount(account).Translate(typeof(SecurityIdentifier));
        var bytes = new byte[sid.BinaryLength]; sid.GetBinaryForm(bytes, 0);
        var attributes = new Attributes { Length = Marshal.SizeOf(typeof(Attributes)) }; IntPtr policy;
        uint result = LsaOpenPolicy(IntPtr.Zero, ref attributes, 0x810, out policy);
        if (result != 0) throw new Win32Exception((int)LsaNtStatusToWinError(result));
        var right = "SeServiceLogonRight"; var buffer = Marshal.StringToHGlobalUni(right);
        try { result = LsaAddAccountRights(policy, bytes, new[] { new Unicode { Length = (ushort)(right.Length * 2), MaximumLength = (ushort)((right.Length + 1) * 2), Buffer = buffer } }, 1);
            if (result != 0) throw new Win32Exception((int)LsaNtStatusToWinError(result));
        } finally { Marshal.FreeHGlobal(buffer); LsaClose(policy); }
    }
}
'@
    }
    [TaxiServiceRights]::Grant($Account)
}
function Close-TaxiWindows([string]$Directory, [string]$Ini) {
    $processes = @(Get-Process MediaTaxi -ErrorAction SilentlyContinue | Where-Object { $_.Path -ieq (Join-Path $Directory 'MediaTaxi.exe') })
    foreach ($process in $processes) {
        $bytes = [Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes(([IO.Path]::GetFullPath($Ini)).ToUpperInvariant()))
        $hash = ([BitConverter]::ToString($bytes)).Replace('-','').ToLowerInvariant().Substring(0,24)
        $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', ('MediaTaxi.UI.' + $process.SessionId + '.' + $hash), [IO.Pipes.PipeDirection]::InOut, [IO.Pipes.PipeOptions]::Asynchronous)
        try {
            $pipe.Connect(3000); $pipe.WriteByte(2)
            $response = [byte[]]::new(1); $read = $pipe.ReadAsync($response,0,1)
            if (-not $read.Wait(5000) -or $read.Result -ne 1 -or $response[0] -ne 1) { throw 'Management window blocked update. Save/discard unsaved settings and retry.' }
            if (-not $process.WaitForExit(10000)) { throw 'Management window has not closed. Update cancelled.' }
        } finally { $pipe.Dispose(); $process.Dispose() }
    }
}
Export-ModuleMember -Function *
