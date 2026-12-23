#requires -Version 5.1
# The only real functions used here are the decision sequence and Assert-Idle.
$ErrorActionPreference='Stop'
$ExpectedVM=[Guid]::NewGuid()
. (Join-Path $PSScriptRoot '..\src\Core\DedicatedHost.ps1') -Action Idle -ExpectedVM $ExpectedVM

function Test-ClientBusy {return $true}
function Assert-Host([bool]$Running) {
    if($Running -or $simulation.shared){throw 'unsafe host'}
}
function Get-OnlyVm { return $simulation.vm }
function Test-Retired {return $simulation.steps.Count -ge $simulation.after}
function Invoke-WslClient([string]$Arguments,[int]$Seconds) {
    $simulation.steps.Add($Arguments)
    if($simulation.change){$simulation.vm=[Guid]::NewGuid()}
    return $simulation.code
}
function Restore-WslService {$simulation.steps.Add('service')}

$cases=@(
    @{name='already empty';empty=$true;want=''},
    @{name='shared host';shared=$true;want='';error='unsafe host'},
    @{name='foreign VM';other=$true;want='';error='unexpected VM'},
    @{name='normal terminate';after=1;want='--terminate docker-desktop'},
    @{name='changed VM';change=$true;want='--terminate docker-desktop';error='changed before shutdown'},
    @{name='normal shutdown';after=2;want='--terminate docker-desktop,--shutdown'},
    @{name='survived successful shutdown';want='--terminate docker-desktop,--shutdown';error='shutdown unconfirmed'},
    @{name='shutdown failed';code=1;want='--terminate docker-desktop,--shutdown';error='shutdown unconfirmed'},
    @{name='shutdown timeout';code=124;after=3;want='--terminate docker-desktop,--shutdown,service'},
    @{name='survived reset';code=124;want='--terminate docker-desktop,--shutdown,service';error='original VM still running'}
)
foreach($case in $cases) {
    $simulation=@{vm=$ExpectedVM;shared=$false;change=$false;code=0;after=99;error='';empty=$false;other=$false
                  steps=(New-Object 'System.Collections.Generic.List[string]')}
    foreach($key in $case.Keys){$simulation[$key]=$case[$key]}
    if($simulation.empty){$simulation.vm=[Guid]::Empty}
    if($simulation.other){$simulation.vm=[Guid]::NewGuid()}
    $message=''
    try {Invoke-VmRetirement} catch {$message=$_.Exception.Message}
    if($simulation.error -ne $message -or ($simulation.steps -join ',') -ne $simulation.want){
        throw ('Unexpected recovery sequence for '+$case.name)
    }
}
Write-Output "$($cases.Count) offline host policy checks passed."
