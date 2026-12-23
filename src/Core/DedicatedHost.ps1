#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Idle','Check','Stopped','Retire','Empty')][string]$Action,
    [Guid]$ExpectedVM=[Guid]::Empty
)
Set-StrictMode -Version 2.0
$ErrorActionPreference='Stop'
$system=[Environment]::SystemDirectory
$servicePath=Join-Path $env:ProgramFiles 'WSL\wslservice.exe'
$dockerDir=Join-Path $env:ProgramFiles 'Docker\Docker\'

function Test-ClientBusy {
    $clients=Get-CimInstance Win32_Process -Filter "Name='docker.exe' OR Name='docker-compose.exe' OR Name='docker-desktop.exe' OR Name='kubectl.exe' OR Name='nerdctl.exe' OR Name='podman.exe'"
    foreach($p in $clients) {
        # Let other Docker clients finish. Desktop's own read-only stats stream is benign.
        if($p.ExecutablePath -eq (Join-Path $dockerDir 'resources\bin\docker.exe') -and
           $p.CommandLine -match '^"[^"]+docker\.exe"\s+stats\s') {continue}
        return $true
    }
    return $false
}

function Assert-Idle {
    for($n=0;$n -lt 3;$n++) {
        if(-not (Test-ClientBusy)){return}
        if($n -lt 2){Start-Sleep -Seconds 2}
    }
    throw 'active client'
}

function Get-OnlyVm {
    $lines=@(& (Join-Path $system 'hcsdiag.exe') list | Where-Object { $_ -match '\S' })
    if($LASTEXITCODE -ne 0){throw 'VM inventory'}
    if($lines.Count -eq 0 -or ($lines.Count -eq 1 -and $lines[0] -match '^No (compute systems|containers)( found| are running)?\.?$')){
        return [Guid]::Empty
    }
    if($lines.Count -ne 2){throw 'shared VM host'}
    $id=[Guid]::Parse($lines[0].Trim())
    if($id -eq [Guid]::Empty -or $lines[1] -notmatch ('^\s*VM,\s*Running,\s*'+[Regex]::Escape($id.ToString())+',\s*WSL\s*$')){
        throw 'VM identity'
    }
    return $id
}

function Assert-Host([bool]$Running) {
    $principal=New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    if(-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'privileges'}
    $session=(Get-Process -Id $PID).SessionId
    if($session -eq 0 -or @(Get-Process -Name explorer -ErrorAction SilentlyContinue |
        Where-Object {$_.SessionId -ne $session}).Count -ne 0){throw 'shared session'}
    $names=@()
    foreach($hive in (Get-ChildItem -LiteralPath 'Registry::HKEY_USERS')) {
        $path=Join-Path $hive.PSPath 'Software\Microsoft\Windows\CurrentVersion\Lxss'
        if(Test-Path -LiteralPath $path) {
            foreach($sub in (Get-ChildItem -LiteralPath $path)) {
                $key=Get-ItemProperty -LiteralPath $sub.PSPath
                if($key.PSObject.Properties['DistributionName']){$names+=$key.DistributionName}
                elseif($sub.PSChildName -match '^\{'){throw 'unknown distribution'}
            }
        }
    }
    if($names.Count -ne 1 -or $names[0] -ne 'docker-desktop'){throw 'shared WSL'}
    $desktop=$false
    $procs=Get-CimInstance Win32_Process -Filter "Name='Docker Desktop.exe' OR Name='com.docker.backend.exe' OR Name='wsl.exe' OR Name='wslg.exe'"
    foreach($p in $procs) {
        if(-not $Running -or $p.SessionId -ne $session){throw 'desktop state'}
        if($p.Name -eq 'wsl.exe') {
            if($p.ExecutablePath -ne (Join-Path $env:ProgramFiles 'WSL\wsl.exe') -or
               $p.CommandLine -notmatch '\s-d docker-desktop (?:-u root )?-e (?:wsl-bootstrap run |/usr/bin/vpnkit-bridge )'){
                throw 'WSL client'
            }
        } elseif($p.Name -eq 'wslg.exe' -or -not $p.ExecutablePath.StartsWith($dockerDir,[StringComparison]::OrdinalIgnoreCase)){
            throw 'foreign process'
        } elseif($p.Name -eq 'com.docker.backend.exe'){$desktop=$true}
    }
    if($desktop -ne $Running){throw 'desktop changed'}
    Assert-Idle
}

function Get-VerifiedService {
    $s=Get-CimInstance Win32_Service -Filter "Name='WslService'"
    $id=[int]$s.ProcessId
    if($s.ServiceType -ne 'Own Process' -or $s.PathName.Trim('"') -ne $servicePath){throw 'service scope'}
    if($id -gt 0 -and (@(Get-CimInstance Win32_Service -Filter "ProcessId=$id").Count -ne 1 -or
       (Get-Process -Id $id).Path -ne $servicePath)){throw 'service identity'}
    return $s
}

function Invoke-WslClient([string]$Arguments,[int]$Seconds) {
    $info=New-Object Diagnostics.ProcessStartInfo
    $info.FileName=Join-Path $system 'wsl.exe'
    $info.Arguments=$Arguments
    $info.UseShellExecute=$false
    $info.CreateNoWindow=$true
    $info.RedirectStandardOutput=$true
    $info.StandardOutputEncoding=[Text.Encoding]::Unicode
    $proc=[Diagnostics.Process]::Start($info)
    try {
        $out=$proc.StandardOutput.ReadToEndAsync()
        if(-not $proc.WaitForExit($Seconds*1000)) {
            $proc.Kill()
            if(-not $proc.WaitForExit(3000)){throw 'WSL client stuck'}
            return 124
        }
        if($Arguments -eq '--list --all --quiet' -and
           (-not $out.Wait(2000) -or $out.Result.Trim() -ne 'docker-desktop')){throw 'unexpected distribution'}
        return $proc.ExitCode
    } finally {$proc.Dispose()}
}

function Test-Retired {
    for($i=0;$i -lt 6;$i++) {
        $vm=Get-OnlyVm
        if($vm -eq [Guid]::Empty){return $true}
        if($vm -ne $ExpectedVM){throw 'VM changed'}
        Start-Sleep -Seconds 2
    }
    return $false
}

function Restore-WslService {
    Assert-Host $false
    $s=Get-VerifiedService
    if($s.State -ne 'Running' -or $s.ProcessId -le 0 -or (Get-OnlyVm) -ne $ExpectedVM){throw 'service changed'}
    # Hold a handle from before the stop request through the final identity check.
    $proc=Get-Process -Id $s.ProcessId
    $null=$proc.Handle
    $birth=$proc.StartTime
    & (Join-Path $system 'sc.exe') stop WslService | Out-Null
    if($LASTEXITCODE -ne 0){throw 'stop failed'}
    $clock=[Diagnostics.Stopwatch]::StartNew()
    while($true) {
        $live=Get-VerifiedService
        if($live.State -eq 'Stopped'){break}
        if($live.State -ne 'Stop Pending' -or $live.ProcessId -ne $proc.Id){throw 'service changed'}
        if($clock.Elapsed.TotalSeconds -ge 25) {
            Assert-Host $false
            $live=Get-VerifiedService
            if($live.State -ne 'Stop Pending' -or $live.ProcessId -ne $proc.Id -or $proc.HasExited -or
               (Get-Process -Id $proc.Id).StartTime -ne $birth -or $proc.Path -ne $servicePath -or
               (Get-OnlyVm) -ne $ExpectedVM){throw 'identity changed'}
            $proc.Kill()
            if(-not $proc.WaitForExit(10000)){throw 'service exit'}
            break
        }
        Start-Sleep -Seconds 2
    }
    Start-Sleep -Seconds 2
    if((Get-VerifiedService).State -eq 'Stopped'){Start-Service -Name WslService}
    $new=Get-VerifiedService
    if($new.State -ne 'Running' -or $new.ProcessId -eq $proc.Id -or -not $proc.HasExited){throw 'service restart'}
}

function Invoke-VmRetirement {
    Assert-Host $false
    $current=Get-OnlyVm
    if($current -eq [Guid]::Empty){return}
    if($ExpectedVM -eq [Guid]::Empty -or $current -ne $ExpectedVM){throw 'unexpected VM'}
    $null=Invoke-WslClient '--terminate docker-desktop' 25
    if(Test-Retired){return}
    Assert-Host $false
    if((Get-OnlyVm) -ne $ExpectedVM){throw 'changed before shutdown'}
    $shutdown=Invoke-WslClient '--shutdown' 30
    if(Test-Retired){return}
    if($shutdown -ne 124){throw 'shutdown unconfirmed'}
    Restore-WslService
    if(-not (Test-Retired)){throw 'original VM still running'}
}

# Dot sourcing loads the functions for offline tests without touching the host.
if($MyInvocation.InvocationName -eq '.'){return}
try {
    if($Action -eq 'Idle'){Assert-Idle;exit 0}
    if($Action -eq 'Stopped') {
        if(Get-Process -Name 'Docker Desktop','com.docker.backend' -ErrorAction SilentlyContinue){exit 2}
        Assert-Host $false
        exit 0
    }
    if($Action -eq 'Check') {
        Assert-Host $true
        $vm=Get-OnlyVm
        if($vm -eq [Guid]::Empty -or (Get-VerifiedService).State -ne 'Running' -or
           (Invoke-WslClient '--list --all --quiet' 7) -ne 0){throw 'unverified WSL'}
        Write-Output $vm.ToString('D')
        exit 0
    }
    if($Action -eq 'Retire'){Invoke-VmRetirement;exit 0}
    Assert-Host $false
    if((Get-OnlyVm) -ne [Guid]::Empty){throw 'unexpected VM'}
    exit 0
} catch {exit 1}
