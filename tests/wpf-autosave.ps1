param([Parameter(Mandatory = $true)][string]$Executable)

$ErrorActionPreference = 'Stop'
if ([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') {
    throw 'Run this check using Windows PowerShell with -Sta.'
}

function Assert-Autosave([bool]$Condition, [string]$Description) {
    if (-not $Condition) { throw $Description }
    $Description
}

function Read-NoteText([string]$Path) {
    $document = [Windows.Documents.FlowDocument]::new()
    $range = [Windows.Documents.TextRange]::new($document.ContentStart, $document.ContentEnd)
    $stream = [IO.File]::OpenRead($Path)
    try { $range.Load($stream, [Windows.DataFormats]::Rtf) }
    finally { $stream.Dispose() }
    $range.Text.Trim()
}

$previousProfile = $env:KIMNOTES_DATA_DIR
$profilePath = Join-Path ([IO.Path]::GetTempPath()) ('KimNotes-wpf-autosave-' + [guid]::NewGuid().ToString('N'))
$env:KIMNOTES_DATA_DIR = $profilePath
$note = $null
try {
    Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase
    $assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Executable).Path)
    $app = [Activator]::CreateInstance($assembly.GetType('KimNotes.Windows.App', $true))
    $config = $assembly.GetType('KimNotes.utils.InitConfig', $true)
    $config.GetMethod('InitSettings').Invoke($null, @())
    $workspace = [Activator]::CreateInstance($assembly.GetType('KimNotes.Windows.Notes.NoteWorkspace', $true), $true)
    $noteType = $assembly.GetType('KimNotes.Windows.Notes.NoteWindow', $true)
    $beforeCreation = [DateTime]::UtcNow
    $note = [Activator]::CreateInstance($noteType, $true)
    $afterCreation = [DateTime]::UtcNow
    $flags = [Reflection.BindingFlags]'Instance, NonPublic'
    $noteType.GetMethod('Connect', $flags).Invoke($note, @($workspace, $null, $null))
    $timer = $noteType.GetField('autoSave', $flags).GetValue($note)
    Assert-Autosave (!$timer.IsEnabled) 'An untouched note has no periodic autosave tick.'
    $editor = $note.FindName('Editor')
    $check = $noteType.GetMethod('CheckAutoSave', $flags)
    $quiet = $noteType.GetField('saveAfterUtc', $flags)
    $deadline = $noteType.GetField('saveDeadlineUtc', $flags)
    $retry = $noteType.GetField('retrySaveAfterUtc', $flags)
    function Send-Composition($event, [string]$text) {
        $inputText = [Windows.Input.TextComposition]::new([Windows.Input.InputManager]::Current, $editor, $text)
        $args = [Windows.Input.TextCompositionEventArgs]::new([Windows.Input.Keyboard]::PrimaryDevice, $inputText)
        $args.RoutedEvent = $event
        $editor.RaiseEvent($args)
    }
    $dragField = $noteType.GetField('titleDrag', $flags)
    $drag = $dragField.FieldType.GetConstructors($flags)[0].Invoke(@($note, [Action[Drawing.Point,Drawing.Point]]{}))
    $dragSurface = $dragField.FieldType.GetField('surface', $flags)
    $dragField.SetValue($note, $drag)

    $beforeEdit = [DateTime]::UtcNow
    $editor.AppendText('first ')
    $afterEdit = [DateTime]::UtcNow
    $firstDeadline = $deadline.GetValue($note)
    Assert-Autosave ($firstDeadline -ge $beforeEdit.AddMilliseconds(150) -and $firstDeadline -le $afterEdit.AddMilliseconds(150) -and
        $quiet.GetValue($note) -ge $beforeEdit.AddSeconds(2) -and $quiet.GetValue($note) -le $afterEdit.AddSeconds(2)) `
        'The first draft has a short deadline separate from the idle timer.'
    $editor.AppendText('note')
    Assert-Autosave ($firstDeadline -eq $deadline.GetValue($note)) 'Further edits do not reset the first edit deadline.'

    # Run the same check as the dispatcher tick with a clock value after later edits.
    $quiet.SetValue($note, $firstDeadline.AddSeconds(1))
    $check.Invoke($note, @($firstDeadline.AddTicks(-1)))
    Assert-Autosave ($null -eq $note.FilePath) 'The first draft waits for the short deadline.'
    Assert-Autosave $timer.IsEnabled 'The first edit schedules a save.'
    Send-Composition ([Windows.Input.TextCompositionManager]::PreviewTextInputStartEvent) 'pin'
    $check.Invoke($note, @($firstDeadline))
    Assert-Autosave ($null -eq $note.FilePath -and -not $note.SaveCurrentNoteSafe()) 'Pending IME input is kept in the editor.'
    Send-Composition ([Windows.Input.TextCompositionManager]::PreviewTextInputUpdateEvent) ''
    Assert-Autosave (!$note.IsImeComposing -and $timer.IsEnabled) 'Cancelling the IME without a commit resumes saving.'
    $dragSurface.SetValue($drag, $editor)
    $check.Invoke($note, @($firstDeadline))
    Assert-Autosave ($null -eq $note.FilePath) 'Automatic writes wait for a note drag to finish.'
    $dragSurface.SetValue($drag, $null)
    $check.Invoke($note, @($firstDeadline))
    $path = $note.FilePath
    Assert-Autosave ($path -and (Read-NoteText $path) -eq 'first note') 'The maximum-delay write persists the full text without waiting for idle.'
    $check.Invoke($note, @([DateTime]::UtcNow.AddSeconds(5)))
    Assert-Autosave (!$timer.IsEnabled) 'Autosave stops once the saved status expires.'
    $storage = $assembly.GetType('KimNotes.utils.Storage', $true)
    $readCreated = $storage.GetMethod('NoteCreatedAtUtc', [Reflection.BindingFlags]'Static, NonPublic')
    $created = $readCreated.Invoke($null, @($path, $null))
    $savedMetadata = Get-Content -LiteralPath "$path.meta.json" -Raw | ConvertFrom-Json
    Assert-Autosave ($created.Kind -eq 'Utc' -and $beforeCreation -le $created -and $created -le $afterCreation -and
        [DateTime]::Parse($savedMetadata.CreatedAtUtc).ToUniversalTime() -eq $created) `
        'The first save records the time the note window was created, in UTC.'
    $legacyTime = [DateTime]::new(2024, 10, 8, 13, 42, 19, 125, [DateTimeKind]::Local)
    $legacyPath = Join-Path $profilePath '20241008134219125-e04753ba20314664ac47a90d9a60335d.rtf'
    $importedPath = Join-Path $profilePath 'imported.rtf'
    Assert-Autosave ($readCreated.Invoke($null, @($legacyPath.PSObject.BaseObject, $null)) -eq $legacyTime.ToUniversalTime() -and
        $null -eq $readCreated.Invoke($null, @($importedPath.PSObject.BaseObject, $null))) `
        'Legacy note filenames recover the original first-save time, while unknown filenames stay unknown.'

    $beforeNextEdit = [DateTime]::UtcNow
    $editor.AppendText(' saved')
    Assert-Autosave ($deadline.GetValue($note) -ge $beforeNextEdit.AddSeconds(15)) 'Subsequent edits keep the normal maximum delay.'
    $nextQuiet = $quiet.GetValue($note)
    $check.Invoke($note, @($nextQuiet.AddTicks(-1)))
    Assert-Autosave ((Read-NoteText $path) -eq 'first note') 'A new edit gets its own idle period.'
    $check.Invoke($note, @($nextQuiet))
    Assert-Autosave ((Read-NoteText $path) -eq 'first note saved' -and (Read-NoteText "$path.bak") -eq 'first note') `
        'Idle saving preserves the previous complete RTF as a backup.'

    $editor.AppendText(' plus')
    $locked = [IO.File]::Open($path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::None)
    try {
        $beforeFailure = [DateTime]::UtcNow
        $check.Invoke($note, @($quiet.GetValue($note)))
        $afterFailure = [DateTime]::UtcNow
        $retryAt = $retry.GetValue($note)
        Assert-Autosave ($retryAt -ge $beforeFailure.AddSeconds(5) -and $retryAt -le $afterFailure.AddSeconds(5)) `
            'A failed write schedules a five-second retry.'
    }
    finally { $locked.Dispose() }
    $editor.AppendText(' latest input')
    $check.Invoke($note, @($retryAt.AddTicks(-1)))
    Assert-Autosave ((Read-NoteText $path) -eq 'first note saved' -and $retry.GetValue($note) -eq $retryAt) `
        'Further typing does not clear the retry delay or overwrite the existing file.'
    $check.Invoke($note, @($retryAt))
    Assert-Autosave ((Read-NoteText $path) -eq 'first note saved plus latest input' -and
        (Read-NoteText "$path.bak") -eq 'first note saved') 'Retry writes all pending edits and retains the previous good version.'
    $noteType.GetMethod('TogglePinClick', $flags).Invoke($note, @($null, $null))
    Assert-Autosave ($readCreated.Invoke($null, @($path, $null)) -eq $created) `
        'Editing, retrying a save, and changing the window pin do not change the note creation time.'
}
finally {
    if ($note) { $note.DiscardAndClose() }
    $env:KIMNOTES_DATA_DIR = $previousProfile
}
