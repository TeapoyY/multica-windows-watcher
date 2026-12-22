#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$Instance = 'default',
    [string]$Project = 'multica',
    [string]$Context = 'desktop-linux',
    [ValidateRange(1,1440)][int]$IntervalMinutes = 60,
    [switch]$EnableRecovery,
    [switch]$NoShortcut
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version 2.0
. (Join-Path $PSScriptRoot 'Paths.ps1')
$inputCli=Join-Path $PSScriptRoot 'cli\watcher.exe'
$inputUi=Join-Path $PSScriptRoot 'ui\MulticaWatcher.exe'
if (!(Test-Path -LiteralPath $inputCli) -or !(Test-Path -LiteralPath $inputUi)) {
    throw 'Run this script from the extracted release directory.'
}
if (!(dotnet --list-runtimes | Select-String '^Microsoft.WindowsDesktop.App 10\.0\.')) {
    throw 'Install .NET Desktop Runtime 10 first.'
}
$previous=Get-WatcherTask
if ($previous -and $previous.State -eq 'Running') { throw 'A scheduled check is running. Wait for it to finish.' }
if ((Get-Process -Name MulticaWatcher -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $ui })) {
    throw 'Close this instance of the dashboard before upgrading.'
}
if (Test-Path -LiteralPath $settings) {
    foreach($key in @('Project','Context','IntervalMinutes','EnableRecovery')) {
        if ($PSBoundParameters.ContainsKey($key)) { throw 'Existing settings are never overwritten. Edit settings.json and run Install.ps1 with only -Instance.' }
    }
    $config=Get-Content -LiteralPath $settings -Raw -Encoding UTF8 | ConvertFrom-Json
    $IntervalMinutes=[int]$config.intervalMinutes
    if ($IntervalMinutes -lt 1 -or $IntervalMinutes -gt 1440){throw 'Invalid intervalMinutes.'}
} else {
    $initArgs=@('init','--instance',$Instance,'--project',$Project,'--context',$Context,'--interval',[string]$IntervalMinutes)
    if ($EnableRecovery){$initArgs+='--enable-recovery'}
    & $inputCli @initArgs
    if ($LASTEXITCODE -ne 0){ throw 'Could not initialize settings.' }
    if ($EnableRecovery) {
        & $inputCli bind --instance $Instance
        if ($LASTEXITCODE -ne 0){throw 'No task installed. Check settings, run bind manually, then install again with only -Instance.'}
    }
}
foreach ($part in 'cli','ui') {
    $to=Join-Path $appFolder $part
    $null=New-Item -ItemType Directory -Path $to -Force
    foreach ($item in (Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot $part) -File)) {
        Copy-Item -LiteralPath $item.FullName -Destination (Join-Path $to $item.Name) -Force
    }
}
$action=New-ScheduledTaskAction -Execute $ui -Argument $scheduledArgs -WorkingDirectory (Split-Path -Parent $ui)
$timer=New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes($IntervalMinutes) -RepetitionInterval (New-TimeSpan -Minutes $IntervalMinutes)
$signIn=New-ScheduledTaskTrigger -AtLogOn -User $user.Name
$signIn.Delay='PT2M'
$principal=New-ScheduledTaskPrincipal -UserId $user.Name -LogonType Interactive -RunLevel Limited
$prefs=New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Minutes 25) -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
$null=Register-ScheduledTask -TaskName $name -TaskPath '\' -Principal $principal -Trigger @($timer,$signIn) -Settings $prefs -Action $action -Description 'Local health checks for one Multica Compose project.' -Force
if (!$NoShortcut) {
    $shell=New-Object -ComObject WScript.Shell
    $link=$shell.CreateShortcut($shortcut)
    if (!(Test-Path -LiteralPath $shortcut) -or ($link.TargetPath -eq $ui -and $link.Arguments -eq $guiArgs)) {
        $link.TargetPath=$ui
        $link.WorkingDirectory=Split-Path -Parent $ui
        $link.Arguments=$guiArgs
        $link.IconLocation=$ui+',0'
        $link.Save()
    } else {Write-Warning 'An unrelated shortcut already exists. It has been preserved.'}
}
Start-ScheduledTask -TaskName $name -TaskPath '\'
Write-Output "Task: $name"
Write-Output "Settings: $settings"
Write-Output "CLI: $cli"
Write-Output "Dashboard: $ui $guiArgs"
