#requires -Version 5.1
[CmdletBinding(SupportsShouldProcess)]
param([string]$Instance='default')
$ErrorActionPreference='Stop'
Set-StrictMode -Version 2.0
. (Join-Path $PSScriptRoot 'Paths.ps1')
$current=Get-WatcherTask
if ($current -and $current.State -eq 'Running') {throw 'A check is running. Wait for it to finish.'}
if ($current -and $PSCmdlet.ShouldProcess($name,'Unregister local scheduled task')) {
    Unregister-ScheduledTask -TaskPath '\' -TaskName $name -Confirm:$false
}
if (Test-Path -LiteralPath $shortcut) {
    $shell=New-Object -ComObject WScript.Shell
    $link=$shell.CreateShortcut($shortcut)
    if ($link.TargetPath -eq $ui -and $link.Arguments -eq $guiArgs -and $PSCmdlet.ShouldProcess($shortcut,'Remove watcher shortcut')) {
        Remove-Item -LiteralPath $shortcut
    }
}
Write-Output 'App files, user settings and local diagnostics retained. Containers unchanged.'
