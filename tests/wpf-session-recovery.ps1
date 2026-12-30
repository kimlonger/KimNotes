param([Parameter(Mandatory = $true)][string]$Executable)

$ErrorActionPreference = 'Stop'
if ([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Run with Windows PowerShell -STA.' }
$root = [IO.Path]::Combine([IO.Path]::GetTempPath(), ('KimNotes-session-recovery-' + [guid]::NewGuid().ToString('N')))
$env:KIMNOTES_DATA_DIR = $root
[IO.Directory]::CreateDirectory($root) | Out-Null
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Executable).Path)
$instance = [Reflection.BindingFlags]'Instance, NonPublic, Public'
$static = [Reflection.BindingFlags]'Static, NonPublic, Public'
$config = $assembly.GetType('KimNotes.utils.InitConfig', $true)
$cloud = $assembly.GetType('KimNotes.utils.CloudStore', $true)
$storage = $assembly.GetType('KimNotes.utils.Storage', $true)
$account = $cloud.GetField('UserId', $static)
$workspaceType = $assembly.GetType('KimNotes.Windows.Notes.NoteWorkspace', $true)
$openNotes = $workspaceType.GetProperty('OpenNotes', $instance)
$workspace = [Activator]::CreateInstance($workspaceType, $true)
$app = [Activator]::CreateInstance($assembly.GetType('KimNotes.Windows.App', $true))
$owner = [guid]::NewGuid().ToString()
$other = [guid]::NewGuid().ToString()
$directory = [IO.Path]::Combine($root, 'original-notes')
$note = [IO.Path]::Combine($directory, 'original.rtf')
$destination = [IO.Path]::Combine($root, 'migrated-notes')
$copy = [IO.Path]::Combine($destination, 'original.rtf')
$session = [IO.Path]::Combine($root, 'open-notes.json')

function Assert-Recovery([bool]$Condition, [string]$Message) {
    if (!$Condition) { throw $Message }
    Write-Output $Message
}

function Set-NoteDirectory([string]$Directory) {
    $config.GetMethod('SetConfigValue', $static).Invoke($null, @('notesPath', $Directory))
}

function Recorded-Paths {
    foreach ($path in (Get-Content -LiteralPath $session -Raw | ConvertFrom-Json)) { $path }
}

function Open-Paths {
    foreach ($window in $openNotes.GetValue($workspace)) {
        if ($window.FilePath) { $window.FilePath }
    }
}

try {
    $config.GetMethod('InitSettings', $static).Invoke($null, @())
    $dataFile = [IO.Path]::Combine($root, 'saved.json')
    $readJson = $storage.GetMethod('ReadJson', $static).MakeGenericMethod([string])
    [IO.File]::WriteAllText($dataFile, '"latest"')
    [IO.File]::WriteAllText("$dataFile.bak", '"previous"')
    $held = [IO.File]::Open($dataFile, 'Open', 'ReadWrite', 'None')
    try {
        $busy = $false
        try { $null = $readJson.Invoke($null, @($dataFile, $null, $false)) }
        catch { $busy = $_.Exception.GetBaseException() -is [IO.IOException] }
        Assert-Recovery $busy 'Even read-only access must not return a stale backup during a sharing violation.'
    } finally { $held.Dispose() }
    Assert-Recovery ([IO.File]::ReadAllText($dataFile) -eq '"latest"' -and
        [IO.Directory]::GetFiles($root, 'saved.json.damaged-*').Length -eq 0) 'A locked primary stays intact.'
    [IO.File]::WriteAllText($dataFile, '{invalid')
    $restored = $readJson.Invoke($null, @($dataFile, $null, $true))
    $damaged = [IO.Directory]::GetFiles($root, 'saved.json.damaged-*')
    Assert-Recovery ($restored -eq 'previous' -and $damaged.Length -eq 1 -and
        [IO.File]::ReadAllText($damaged[0]) -eq '{invalid' -and [IO.File]::ReadAllText($dataFile) -eq '"previous"' -and
        [IO.File]::ReadAllText("$dataFile.bak") -eq '"previous"') 'A damaged primary is preserved while the good backup remains available.'
    [IO.Directory]::CreateDirectory($directory) | Out-Null
    [IO.File]::WriteAllText($note, '{\rtf1\ansi The original note.\par}')
    $hash = (Get-FileHash -LiteralPath $note).Hash
    [IO.File]::WriteAllText($session, (ConvertTo-Json -InputObject @($note) -Compress))
    $cloud.GetMethod('Claim', $static).Invoke($null, @($note, $owner))
    $account.SetValue($null, $other)
    Set-NoteDirectory ([IO.Path]::Combine($root, 'unavailable'))
    $workspaceType.GetMethod('Restore', $instance).Invoke($workspace, @())
    $workspaceType.GetMethod('Remember', $instance).Invoke($workspace, @())
    Assert-Recovery (@(Open-Paths).Count -eq 0 -and @(Recorded-Paths) -contains $note) `
        'Starting with an unavailable directory preserves the unresolved window record.'

    Set-NoteDirectory $directory
    $workspaceType.GetMethod('RestorePending', $instance).Invoke($workspace, @())
    Assert-Recovery (@(Open-Paths) -contains $note -and (Get-FileHash -LiteralPath $note).Hash -eq $hash) `
        'The active account can reopen a note once its directory is selected, preserving the original RTF.'

    $account.SetValue($null, $null)
    ($openNotes.GetValue($workspace) | Where-Object FilePath -EQ $note).Close()
    $workspaceType.GetMethod('RestorePending', $instance).Invoke($workspace, @())
    Assert-Recovery (@(Open-Paths).Count -eq 0 -and @(Recorded-Paths) -contains $note) `
        'Signing out preserves the window record while applying the legacy ownership visibility.'

    $storage.GetMethod('CopyNotes', $static).Invoke($null, @($directory, $destination))
    Set-NoteDirectory $destination
    $workspaceType.GetMethod('RelocateNotes', $instance).Invoke($workspace, @($directory, $destination))
    $workspaceType.GetMethod('RestorePending', $instance).Invoke($workspace, @())
    Assert-Recovery (@(Open-Paths).Count -eq 0 -and @(Recorded-Paths) -contains $copy) `
        'Migration updates the pending window path while the profile is signed out.'

    $account.SetValue($null, $other)
    $workspaceType.GetMethod('RestorePending', $instance).Invoke($workspace, @())
    Assert-Recovery (@(Open-Paths) -contains $copy -and (Get-FileHash -LiteralPath $copy).Hash -eq $hash) `
        'The active account can reopen the note in the migrated directory.'
    ($openNotes.GetValue($workspace) | Where-Object FilePath -EQ $copy).Close()
    $workspaceType.GetMethod('RestorePending', $instance).Invoke($workspace, @())
    Assert-Recovery (@(Open-Paths).Count -eq 0 -and [IO.File]::ReadAllText($session) -eq '[]' -and
        (Get-FileHash -LiteralPath $note).Hash -eq $hash) `
        'Deliberately closing the recovered note clears the window record and retains the RTF.'
}
finally { $app.Shutdown() }
