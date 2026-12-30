param(
    [Parameter(Mandatory = $true)][string]$Executable,
    [string]$Public125,
    [string]$Preview126,
    [switch]$Published126,
    [ValidateSet('Suite','Seed','Inspect','Config','Append')][string]$Mode = 'Suite',
    [string]$Profile,
    [string]$Report,
    [string]$SelectedDirectory
)

$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -ne 'Desktop' -or [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') {
    throw 'Run this regression with Windows PowerShell -STA.'
}
$Executable = (Resolve-Path -LiteralPath $Executable).Path
$files = 'todos.json','todos.json.bak','todo-details.json','todo-details.json.bak','reminders-fired.json','reminders-fired.json.bak'

if ($Mode -ne 'Suite') {
    $env:KIMNOTES_DATA_DIR = $Profile
    [IO.Directory]::CreateDirectory($Profile) | Out-Null
    $assembly = [Reflection.Assembly]::LoadFrom($Executable)
    $flags = [Reflection.BindingFlags]'Static,Public,NonPublic'
    $props = [Reflection.BindingFlags]'Instance,Public,NonPublic'
    $config = $assembly.GetType('KimNotes.utils.InitConfig', $true)
    $store = $assembly.GetType('KimNotes.utils.TodoStore', $true)
    $scope = 'c5df6b9a-5238-40e4-a9d5-43bd09fdaf31'
    $config.GetMethod('InitSettings',$flags).Invoke($null,@())
    if ($Mode -eq 'Seed' -and $SelectedDirectory) {
        [IO.Directory]::CreateDirectory($SelectedDirectory) | Out-Null
        $config.GetMethod('SetConfigValue',$flags).Invoke($null,@('todosPath',$SelectedDirectory))
    }
    $field = $assembly.GetType('KimNotes.utils.CloudStore',$true).GetField('UserId',$flags)
    $field.SetValue($null,$scope)
    $path = $config.GetMethod('GetConfigValue',$flags).Invoke($null,@('todosPath'))
    if (!$path) { $path = $Profile }
    if ($Mode -eq 'Config') {
        [IO.File]::WriteAllText($Report, (@{Path=$path} | ConvertTo-Json -Compress))
        return
    }
    $prepare = $store.GetMethod('PrepareCloudChanges',$flags)
    if ($Mode -eq 'Seed') {
        $add = $store.GetMethod('Add',$flags)
        $weekly = [Enum]::Parse($assembly.GetType('KimNotes.utils.RepeatRule'), 'Weekly')
        $priority = [Enum]::Parse($assembly.GetType('KimNotes.utils.TodoPriority'), 'Important')
        $addDetailed = $store.GetMethod('AddDetailed', $flags)
        $fields = @('Scheduled', [DateTime]::Today.AddDays(7), $weekly, $priority)
        if ($addDetailed.GetParameters().Length -eq 8) { $fields += @($null) }
        $future = $addDetailed.Invoke($null, ($fields + @($true,$null,$null)))
        $done = $add.Invoke($null,@('Completed task',$null,$null,$null))
        $null = $store.GetMethod('SetDone',$flags).Invoke($null,@($done,$true))
        $sent = $add.Invoke($null,@('Delivered reminder',[DateTime]::Now.AddMinutes(10),$null,$null))
        $toSend = $add.Invoke($null,@('Pending reminder',[DateTime]::Now.AddMinutes(30),$null,$null))
        $mark = $store.GetMethod('MarkReminded',$flags)
        $reminders = [Array]::CreateInstance($sent.GetType(),1)
        $reminders.SetValue($sent,0)
        # A second real write also produces the old delivery ledger backup.
        $mark.Invoke($null,@(,$reminders))
        $mark.Invoke($null,@(,$reminders))
        $outbox = $prepare.Invoke($null,@($scope,$true))
        $store.GetMethod('AcknowledgeCloudChanges',$flags).Invoke($null,@($scope,$outbox,$true))
        $store.GetMethod('SetText',$flags).Invoke($null,@($future,'Scheduled edit'))
    }
    if ($Mode -eq 'Append') {
        $null = $store.GetMethod('Add',$flags).Invoke($null,@('Written after migration',$null,$null,$null))
    }
    $all = $store.GetProperty('All',$flags).GetValue($null)
    $items = @(foreach ($todo in ($all | Sort-Object Id)) {
        $type = $todo.GetType()
        [ordered]@{
            Id=$todo.Id; Text=$todo.Text; Done=$todo.Done; DoneAt=if($todo.DoneAt){$todo.DoneAt.Ticks}else{$null}; Created=$todo.Created.Ticks
            Due=if($todo.Due){$todo.Due.Ticks}else{$null}; Repeat=[string]$todo.Repeat; Priority=[string]$todo.Priority; Pinned=$todo.Pinned
            CloudId=$type.GetProperty('CloudId',$props).GetValue($todo); Owner=$type.GetProperty('CloudOwnerId',$props).GetValue($todo)
            Revision=$type.GetProperty('CloudRevision',$props).GetValue($todo); Acknowledged=$type.GetProperty('CloudSyncedRevision',$props).GetValue($todo)
        }
    })
    $due = @($store.GetMethod('TakeDueAt',$flags).Invoke($null,@([DateTime]::Now.AddHours(1))) | ForEach-Object Text)
    $queued = @($prepare.Invoke($null,@($scope,$true)) | ForEach-Object Id)
    $state = [ordered]@{Items=$items; Due=$due; Queued=$queued}
    $result = [ordered]@{Path=$path; State=($state | ConvertTo-Json -Depth 6 -Compress)}
    [IO.File]::WriteAllText($Report, ($result | ConvertTo-Json -Compress))
    return
}

if (!$Public125 -or !$Preview126) { throw 'Supply the extracted official 1.4.25 and prior 1.4.26 executables.' }
$Public125 = (Resolve-Path -LiteralPath $Public125).Path
$Preview126 = (Resolve-Path -LiteralPath $Preview126).Path
$root = Join-Path ([IO.Path]::GetTempPath()) ('KimNotes-todo-upgrade-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($root) | Out-Null
function Run-Phase([string]$Exe, [string]$Stage, [string]$Dir, [string]$Selected) {
    $result = Join-Path $root ([Guid]::NewGuid().ToString('N') + '.result')
    $opts = @('-NoProfile','-NonInteractive','-STA','-File',$PSCommandPath,'-Executable',$Exe,'-Mode',$Stage,'-Profile',$Dir,'-Report',$result)
    if ($Selected) { $opts += @('-SelectedDirectory',$Selected) }
    $output = & (Join-Path $PSHOME 'powershell.exe') @opts 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Failed phase $Stage in $Dir. $output" }
    return [IO.File]::ReadAllText($result) | ConvertFrom-Json
}
function Check([bool]$Ok, [string]$Message) {
    if (!$Ok) { throw $Message }
    Write-Output "PASS $Message"
}
function Clone-OldProfile([string]$Name) {
    $dir = Join-Path $root $Name
    [IO.Directory]::CreateDirectory($dir) | Out-Null
    foreach ($file in $files) { [IO.File]::Copy((Join-Path $publicProfile $file),(Join-Path $dir $file)) }
    [IO.File]::WriteAllLines((Join-Path $dir 'config.txt'),[string[]]@("notesPath=$(Join-Path $dir 'notes')",'checkBox3=False'))
    return $dir
}
function Fingerprints([string]$Dir) {
    return (@(foreach ($file in $files) {
        $path = Join-Path $Dir $file
        if (Test-Path -LiteralPath $path -PathType Leaf) { "$file/$((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash)" } else { "$file/missing" }
    }) -join '|')
}
try {
    $publicProfile = Join-Path $root 'public'
    $old = Run-Phase $Public125 Seed $publicProfile
    $fields = $old.State | ConvertFrom-Json
    Check ($fields.Items.Count -eq 4 -and @($fields.Items.CloudId | Select-Object -Unique).Count -eq 4 -and $fields.Queued.Count -eq 1 -and
        $fields.Due.Count -eq 1 -and $fields.Due[0] -eq 'Pending reminder' -and ($fields.Items | Where-Object Done).DoneAt) 'The official store wrote four distinct cloud IDs, a completion time, a delivered reminder and one pending edit.'
    Check (([IO.File]::ReadAllText((Join-Path $publicProfile 'config.txt')) -notmatch '(?m)^todosPath=') -and
        (Fingerprints $publicProfile) -notmatch '/missing') 'The public 1.4.25 fixture actually uses the old root and produces all six data and backup files.'
    [IO.File]::WriteAllText((Join-Path $publicProfile 'other-feature.json'), '{"other":true}')
    $oldHashes = Fingerprints $publicProfile
    $up = Run-Phase $Executable Inspect $publicProfile
    $newData = Join-Path $publicProfile 'todos'
    Check ($up.Path -eq $newData -and $up.State -ceq $old.State) 'Upgrading the official build preserves IDs, revisions, completed time, custom details, repeat schedule, reminders and pending edits.'
    Check ((Fingerprints $publicProfile) -ceq $oldHashes -and (Fingerprints $newData) -ceq $oldHashes -and
        !(Test-Path -LiteralPath (Join-Path $newData 'other-feature.json'))) 'Only the six todo data and backup files are copied, byte-for-byte.'
    $again = Run-Phase $Executable Inspect $publicProfile
    Check ($again.Path -eq $newData -and $again.State -ceq $old.State -and (Fingerprints $newData) -ceq $oldHashes) 'Restarting opens the same four items and the same outbox without rewriting their files.'
    $added = Run-Phase $Executable Append $publicProfile
    [IO.File]::WriteAllBytes((Join-Path $publicProfile 'config.txt'), [byte[]]@(0,0))
    $restoredConfig = Run-Phase $Executable Inspect $publicProfile
    Check ($restoredConfig.Path -eq $newData -and ($added.State | ConvertFrom-Json).Items.Count -eq 5 -and
        $added.State -ceq $restoredConfig.State -and (Fingerprints $publicProfile) -ceq $oldHashes) 'Recovering a damaged config immediately after migration keeps the new directory and a task written only there.'

    $stepped = Clone-OldProfile 'through-preview'
    $intermediate = Run-Phase $Preview126 Inspect $stepped
    $latest = Run-Phase $Executable Inspect $stepped
    # The official 1.4.26 already migrates to todos. Earlier previews did not.
    $intermediatePath = if ($Published126) { Join-Path $stepped 'todos' } else { $stepped }
    Check ($intermediate.Path -eq $intermediatePath -and $latest.Path -eq (Join-Path $stepped 'todos') -and
        $intermediate.State -ceq $old.State -and $latest.State -ceq $old.State) 'The official 1.4.25 records survive a two-step upgrade through the previous 1.4.26 build.'

    $missingConfig = Clone-OldProfile 'missing-config'
    [IO.File]::Delete((Join-Path $missingConfig 'config.txt'))
    $withoutConfig = Run-Phase $Executable Inspect $missingConfig
    Check ($withoutConfig.Path -eq (Join-Path $missingConfig 'todos') -and $withoutConfig.State -ceq $old.State) 'Existing root data survives even if the old configuration file is missing.'
    $fresh = Join-Path $root 'new-install'
    $empty = Run-Phase $Executable Inspect $fresh
    Check ($empty.Path -eq (Join-Path $fresh 'todos') -and ($empty.State | ConvertFrom-Json).Items.Count -eq 0) 'A new profile starts with an empty independent todo directory.'

    foreach ($kind in 'root','custom') {
        $profileDir = Join-Path $root ('preview-' + $kind)
        $selected = if ($kind -eq 'root') { $profileDir } else { Join-Path $root 'chosen-todos' }
        $before = Run-Phase $Preview126 Seed $profileDir $selected
        $after = Run-Phase $Executable Inspect $profileDir
        Check ($before.Path -eq $selected -and $after.Path -eq $selected -and $after.State -ceq $before.State) "An explicit $kind directory from the prior 1.4.26 build is respected."
    }

    $partial = Clone-OldProfile 'interrupted'
    $target = Join-Path $partial 'todos'
    [IO.Directory]::CreateDirectory($target) | Out-Null
    [IO.File]::Copy((Join-Path $partial 'todos.json'),(Join-Path $target 'todos.json'))
    $resumed = Run-Phase $Executable Inspect $partial
    Check ($resumed.Path -eq $target -and $resumed.State -ceq $old.State -and (Fingerprints $target) -ceq $oldHashes) 'A partial migration containing a matching target file can safely resume.'

    $conflict = Clone-OldProfile 'occupied'
    $target = Join-Path $conflict 'todos'
    [IO.Directory]::CreateDirectory($target) | Out-Null
    $occupiedFile = Join-Path $target 'todos.json'
    [IO.File]::WriteAllText($occupiedFile, '[]')
    $blocked = Run-Phase $Executable Inspect $conflict
    Check ($blocked.Path -eq $conflict -and $blocked.State -ceq $old.State -and
        [IO.File]::ReadAllText($occupiedFile) -ceq '[]' -and (Fingerprints $conflict) -ceq $oldHashes) 'An occupied target is preserved and the user still sees the original four tasks.'
    [IO.File]::Delete($occupiedFile)
    $retried = Run-Phase $Executable Inspect $conflict
    Check ($retried.Path -eq $target -and $retried.State -ceq $old.State) 'Resolving the destination collision allows the next startup to finish migration once.'

    $interrupted = Clone-OldProfile 'locked-config'
    $lock = [IO.File]::Open((Join-Path $interrupted 'config.txt'), 'Open', 'Read', 'Read')
    try { $stayed = Run-Phase $Executable Inspect $interrupted } finally { $lock.Dispose() }
    Check ($stayed.Path -eq $interrupted -and $stayed.State -ceq $old.State) 'Failure to persist the final config switch leaves the running store pointed at its original data.'
    $finished = Run-Phase $Executable Inspect $interrupted
    Check ($finished.Path -eq (Join-Path $interrupted 'todos') -and $finished.State -ceq $old.State) 'A later cold start retries migration after the config file is unlocked.'

    $badBackup = Clone-OldProfile 'damaged-backup'
    [IO.File]::WriteAllText((Join-Path $badBackup 'todos.json.bak'),'{invalid backup')
    $usable = Run-Phase $Executable Inspect $badBackup
    Check ($usable.Path -eq (Join-Path $badBackup 'todos') -and $usable.State -ceq $old.State -and
        [IO.File]::ReadAllText((Join-Path $badBackup 'todos.json.bak')) -ceq '{invalid backup') 'A damaged backup cannot hide a valid primary, and the source backup survives.'

    $recoverable = Clone-OldProfile 'damaged-primary'
    $main = Join-Path $recoverable 'todos.json'
    [IO.File]::Copy($main, ($main+'.bak'), $true)
    [IO.File]::WriteAllText($main,'{invalid primary')
    $recovered = Run-Phase $Executable Inspect $recoverable
    Check ($recovered.Path -eq (Join-Path $recoverable 'todos') -and $recovered.State -ceq $old.State -and
        [IO.File]::ReadAllText($main) -ceq '{invalid primary') 'A usable legacy backup recovers all four tasks without overwriting the original damaged file.'

    $unreadable = Clone-OldProfile 'both-damaged'
    $main = Join-Path $unreadable 'todos.json'
    [IO.File]::WriteAllText($main,'{invalid primary')
    [IO.File]::WriteAllText(($main+'.bak'),'{invalid backup')
    $preserved = Run-Phase $Executable Config $unreadable
    Check ($preserved.Path -eq $unreadable -and [IO.File]::ReadAllText($main) -ceq '{invalid primary' -and
        [IO.File]::ReadAllText(($main+'.bak')) -ceq '{invalid backup') 'Two damaged source copies keep their original location and bytes.'
}
finally {
    $safe = [IO.Path]::GetFullPath($root)
    if ([IO.Path]::GetDirectoryName($safe) -eq [IO.Path]::GetTempPath().TrimEnd('\') -and [IO.Path]::GetFileName($safe) -like 'KimNotes-todo-upgrade-*') {
        [IO.Directory]::Delete($safe,$true)
    }
}
