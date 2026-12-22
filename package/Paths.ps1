# Shared by the per-user installer and uninstaller.
if ($Instance -notmatch '\A[a-zA-Z0-9][a-zA-Z0-9_.-]{0,62}\z' -or $Instance.EndsWith('.') -or
    $Instance -match '^(con|prn|aux|nul|com[0-9]|lpt[0-9])(\.|$)') {throw 'Invalid instance name.'}
$user=[Security.Principal.WindowsIdentity]::GetCurrent()
$name='MulticaWindowsWatcher-'+$Instance
$root=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'MulticaWindowsWatcher'
$appFolder=Join-Path $root "apps\$Instance"
$settings=Join-Path $root "instances\$Instance\settings.json"
$ui=Join-Path $appFolder 'ui\MulticaWatcher.exe'
$cli=Join-Path $appFolder 'cli\watcher.exe'
$scheduledArgs='--scheduled '+$Instance
$guiArgs='--instance '+$Instance
$shortcut=Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) ("Multica Watcher - "+$Instance+".lnk")
function Get-WatcherTask {
    $tasks=@(Get-ScheduledTask -TaskPath '\' | Where-Object { $_.TaskName -eq $name })
    if (!$tasks.Count) {return $null}
    $task=$tasks[0]
    if ($task.Actions.Count -ne 1 -or $task.Actions[0].Execute -ne $ui -or
        $task.Actions[0].Arguments -ne $scheduledArgs -or $task.Principal.RunLevel -ne 'Limited') {
        throw 'Task name is already in use by a different action.'
    }
    return $task
}
