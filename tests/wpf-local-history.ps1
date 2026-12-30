param([Parameter(Mandatory = $true)][string]$Executable)

$ErrorActionPreference = 'Stop'
$dataDirectory = Join-Path ([IO.Path]::GetTempPath()) ('KimNotes-local-history-' + [Guid]::NewGuid().ToString('N'))
$originalDataDirectory = $env:KIMNOTES_DATA_DIR
$env:KIMNOTES_DATA_DIR = $dataDirectory

Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase
$app = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Executable).Path)
$static = [Reflection.BindingFlags]'Static, Public, NonPublic'
$instance = [Reflection.BindingFlags]'Instance, Public, NonPublic'
$config = $app.GetType('KimNotes.utils.InitConfig', $true)
$cloudStore = $app.GetType('KimNotes.utils.CloudStore', $true)
$history = $app.GetType('KimNotes.Windows.Notes.NoteLocalHistory', $true)
$repositoryType = $app.GetType('KimNotes.Windows.Notes.NoteRepository', $true)
$metadataType = $app.GetType('KimNotes.utils.NoteMetadata', $true)
$repository = [Activator]::CreateInstance($repositoryType, $true)

function Call-Repository([string]$Method, [object[]]$Arguments) {
    for ($index = 0; $index -lt $Arguments.Length; $index++) {
        if ($null -ne $Arguments[$index]) { $Arguments[$index] = $Arguments[$index].PSObject.BaseObject }
    }
    $repositoryType.GetMethod($Method, $instance).Invoke($repository, $Arguments)
}

function Save-Note([string]$Text) {
    $document = [Windows.Documents.FlowDocument]::new()
    $document.Blocks.Add([Windows.Documents.Paragraph]::new([Windows.Documents.Run]::new($Text)))
    Call-Repository 'Save' @($script:note, $document, $Text, [Activator]::CreateInstance($metadataType, $true))
}

function Set-Config([string]$Key, [string]$Value) {
    $config.GetMethod('SetConfigValue', $static).Invoke($null, @($Key.PSObject.BaseObject, $Value.PSObject.BaseObject))
}

function Assert-History([bool]$Condition, [string]$Description) {
    if (!$Condition) { throw $Description }
    Write-Output ('PASS ' + $Description)
}

function Read-History([string]$Before = '') {
    $cursor = if ($Before) { $Before } else { $null }
    Call-Repository 'ReadLocalVersions' @($script:note, $cursor)
}

function Version-Key($Version) {
    $Version.GetType().GetProperty('Key', $instance).GetValue($Version)
}

function Preview-Text($Version) {
    $document = Call-Repository 'PreviewLocalVersion' @($script:note, (Version-Key $Version))
    [Windows.Documents.TextRange]::new($document.ContentStart, $document.ContentEnd).Text.Trim()
}

try {
    $config.GetMethod('InitSettings', $static).Invoke($null, $null)
    $script:note = Call-Repository 'NewPath' @($null)

    Save-Note 'First text'
    Save-Note 'First text'
    Assert-History (@(Read-History).Count -eq 0) 'A new note and identical saves have no recovery point.'

    Save-Note 'Second text'
    $first = @(Read-History)
    Assert-History ($first.Count -eq 1 -and (Preview-Text $first[0]) -eq 'First text') 'The first edit preserves the exact previous content.'

    $history.GetField('latestByDirectory', $static).GetValue($null).Clear()
    Save-Note 'Third text'
    Assert-History (@(Read-History).Count -eq 1) 'Continuing to edit within the group reuses its persisted recovery point after reopening.'

    $moved = Join-Path $dataDirectory 'relocated-notes'
    [IO.Directory]::CreateDirectory($moved) | Out-Null
    $name = [IO.Path]::GetFileName($script:note)
    foreach ($suffix in '', '.bak', '.meta.json', '.meta.json.bak') {
        [IO.File]::Copy($script:note + $suffix, (Join-Path $moved ($name + $suffix)))
    }
    Set-Config 'notesPath' $moved
    $script:note = Join-Path $moved $name
    Assert-History ((Preview-Text @(Read-History)[0]) -eq 'First text') 'The history remains available after the note storage directory changes.'

    $changed = Call-Repository 'RestoreLocalVersion' @($script:note, (Version-Key $first[0]))
    $restored = @(Read-History)
    Assert-History ($changed -and $restored.Count -eq 3 -and (Preview-Text $restored[0]) -eq 'First text' -and
        (Preview-Text $restored[1]) -eq 'Third text' -and (Version-Key $restored[2]) -ceq (Version-Key $first[0]) -and
        (Call-Repository 'ReadPreview' @($script:note)).Trim() -eq 'First text') 'Restore creates the newest version, preserves the preceding one and leaves the selected original in place.'
    $changed = Call-Repository 'RestoreLocalVersion' @($script:note, (Version-Key $first[0]))
    Assert-History (!$changed -and @(Read-History).Count -eq 3) 'Restoring identical content creates no duplicate history.'

    Save-Note 'Edit immediately after restore'
    $afterEdit = @(Read-History)
    Assert-History ($afterEdit.Count -eq 3 -and (Version-Key $afterEdit[0]) -ceq (Version-Key $restored[0]) -and
        (Preview-Text $afterEdit[0]) -eq 'First text') 'Editing immediately after restore keeps the explicit restored version.'

    $wrongKey = $false
    try { Call-Repository 'PreviewLocalVersion' @($script:note, '..\elsewhere.rtf') }
    catch { $wrongKey = $true }
    Assert-History $wrongKey 'The history preview rejects an invalid version path.'

    $historyRoot = Join-Path $dataDirectory 'note-history'
    $localFolder = [IO.Directory]::GetDirectories($historyRoot)[0]
    foreach ($index in 1..29) {
        $key = [DateTime]::UtcNow.AddDays(-1).AddMinutes(-$index).ToString('yyyyMMddHHmmssfffffff',
            [Globalization.CultureInfo]::InvariantCulture) + '-' + [Guid]::NewGuid().ToString('N') + '.rtf'
        [IO.File]::Copy($script:note, (Join-Path $localFolder $key))
    }
    $page = @(Read-History)
    $older = @(Read-History (Version-Key $page[-1]))
    Assert-History ($page.Count -eq 25 -and $older.Count -eq 7) 'The local store displays subsequent pages without applying a retention count.'

    Set-Config 'checkBox3' 'True'
    $privateBlocked = $false
    try { $null = Read-History }
    catch { $privateBlocked = $true }
    $history.GetMethod('CaptureAfterSave', $static).Invoke($null, @($script:note.PSObject.BaseObject))
    Assert-History ($privateBlocked -and [IO.Directory]::GetFiles($localFolder).Length -eq 32) 'Private mode does not expose or capture local history.'
    Set-Config 'checkBox3' 'False'

    $user = $cloudStore.GetField('UserId', $static)
    $user.SetValue($null, [Guid]::NewGuid().ToString())
    Save-Note 'Claimed by owner'
    $ownerVersion = @(Read-History)[0]
    Assert-History ((Preview-Text $ownerVersion) -eq 'Edit immediately after restore') 'The first signed-in account can access its own recovery point.'

    $user.SetValue($null, [Guid]::NewGuid().ToString())
    $sharedVersions = @(Read-History)
    $privateVersionBlocked = $false
    try { $null = Preview-Text $ownerVersion }
    catch { $privateVersionBlocked = $true }
    Assert-History ($sharedVersions.Count -eq 25 -and (Version-Key $sharedVersions[0]) -ceq (Version-Key $afterEdit[0]) -and
        $privateVersionBlocked) 'The second account can read the shared note and signed-out history while the first account keeps its private versions.'

    $script:note = Call-Repository 'NewPath' @($null)
    Save-Note 'First group'
    Save-Note 'Most recent edit'
    $groupKey = Version-Key @(Read-History)[0]
    $groupVersionPath = $history.GetMethod('Resolve', $static).Invoke($null,
        @($script:note.PSObject.BaseObject, $groupKey.PSObject.BaseObject))
    $oldKey = [DateTime]::UtcNow.AddMinutes(-11).ToString('yyyyMMddHHmmssfffffff',
        [Globalization.CultureInfo]::InvariantCulture) + $groupKey.Substring(21)
    [IO.File]::Move($groupVersionPath, (Join-Path ([IO.Path]::GetDirectoryName($groupVersionPath)) $oldKey))
    $history.GetField('latestByDirectory', $static).GetValue($null).Clear()
    Save-Note 'Second group'
    $groupVersions = @(Read-History)
    $newGroup = $groupVersions.Count -eq 2 -and (Preview-Text $groupVersions[0]) -eq 'Most recent edit'
    Assert-History $newGroup 'An edit after the ten-minute window starts a new recovery point.'

    $restoreBlocked = $false
    $held = [IO.File]::Open($script:note, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try { $null = Call-Repository 'RestoreLocalVersion' @($script:note, (Version-Key $groupVersions[0])) }
    catch { $restoreBlocked = $true }
    finally { $held.Dispose() }
    $afterFailure = @(Read-History)
    Assert-History ($restoreBlocked -and $afterFailure.Count -eq 3 -and
        (Preview-Text $afterFailure[0]) -eq 'Second group' -and
        (Version-Key $afterFailure[1]) -ceq (Version-Key $groupVersions[0]) -and
        (Call-Repository 'ReadPreview' @($script:note)).Trim() -eq 'Second group') 'A locked live file leaves the current content safe without keeping a false restored version.'

    $source = $moved
    Set-Config 'notesSyncOriginalDirectory' $source
    $other = Join-Path $dataDirectory 'separate'
    [IO.Directory]::CreateDirectory($other) | Out-Null
    $originalNote = $script:note
    $meta = Get-Content -LiteralPath ($originalNote + '.meta.json') -Raw | ConvertFrom-Json
    $meta.PSObject.Properties.Remove('LocalHistoryKey')
    [IO.File]::WriteAllText($originalNote + '.meta.json', (ConvertTo-Json $meta))
    Set-Config 'notesPath' $other
    $script:note = Join-Path $other ([IO.Path]::GetFileName($originalNote))
    Save-Note 'Other directory'
    Assert-History (@(Read-History).Count -eq 0) 'Selecting a different directory isolates same-named local history.'
    Save-Note 'Other edit'
    Assert-History ((Preview-Text @(Read-History)[0]) -eq 'Other directory') 'The same-named file has its own edit history.'
    Set-Config 'notesPath' $source
    $migration = [Activator]::CreateInstance($app.GetType('KimNotes.Windows.Runtime.StorageLocationMigration'), $true)
    try {
        $migration.GetType().GetMethod('Prepare', $instance).Invoke($migration, @($source.PSObject.BaseObject, $other.PSObject.BaseObject, $true))
        $migration.GetType().GetMethod('Apply', $instance).Invoke($migration, @())
        $migration.GetType().GetMethod('Complete', $instance).Invoke($migration, @())
    } finally { $migration.Dispose() }
    Set-Config 'notesPath' $other
    Assert-History ((Preview-Text @(Read-History)[0]) -eq 'Second group') 'Explicit migration carries pre-upgrade history with the copied note.'

    foreach ($length in 225, 240) {
        $folder = Join-Path $dataDirectory ('n' * ($length - $dataDirectory.Length - $name.Length - 2))
        [IO.Directory]::CreateDirectory($folder) | Out-Null
        Set-Config 'notesPath' $folder
        $script:note = Call-Repository 'NewPath' @($null)
        Save-Note 'Original'
        Save-Note 'Modified'
        Assert-History ($script:note.Length -eq $length -and
            (Call-Repository 'ReadPreview' @($script:note)).Trim() -eq 'Modified' -and
            [IO.File]::Exists($script:note + '.meta.json.bak')) "Saving and reopening the note and sidecar works at path length $length."
        $key = Version-Key @(Read-History)[0]
        Assert-History ((Call-Repository 'RestoreLocalVersion' @($script:note, $key)) -and
            (Call-Repository 'ReadPreview' @($script:note)).Trim() -eq 'Original') "History restores at path length $length."
        [IO.File]::WriteAllBytes($script:note, [byte[]]@(0, 1, 2))
        $null = Call-Repository 'Load' @($script:note, $true)
        Assert-History ((Call-Repository 'ReadPreview' @($script:note)).Trim() -eq 'Modified' -and
            [IO.Directory]::GetFiles($folder, '*.damaged-*').Length -eq 1) "Recovery keeps the damaged file at path length $length."
    }
}
finally {
    $env:KIMNOTES_DATA_DIR = $originalDataDirectory
    if ([IO.Directory]::Exists($dataDirectory)) { [IO.Directory]::Delete($dataDirectory, $true) }
}
