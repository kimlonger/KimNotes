param(
    [Parameter(Mandatory = $true)]
    [string]$Executable,
    [string]$PreviewDirectory
)

$ErrorActionPreference = 'Stop'
if ([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') {
    throw 'Run this check using Windows PowerShell with -Sta.'
}

$oldDataDirectory = [Environment]::GetEnvironmentVariable('KIMNOTES_DATA_DIR')
$testDirectory = Join-Path ([IO.Path]::GetTempPath()) ('KimNotes-wpf-migration-' + [Guid]::NewGuid().ToString('N'))
[Environment]::SetEnvironmentVariable('KIMNOTES_DATA_DIR', $testDirectory)

Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Executable).Path)
$instanceFlags = [Reflection.BindingFlags]'Instance, Public, NonPublic'
$staticFlags = [Reflection.BindingFlags]'Static, Public, NonPublic'

function New-Component([string]$Name, [object[]]$Arguments = @()) {
    $type = $assembly.GetType($Name, $true)
    $ctor = $type.GetConstructors($instanceFlags) | Where-Object { $_.GetParameters().Count -eq $Arguments.Count } | Select-Object -First 1
    if ($null -eq $ctor) { throw "No constructor for $Name and $($Arguments.Count) arguments." }
    for ($index = 0; $index -lt $Arguments.Count; $index++) {
        if ($null -ne $Arguments[$index]) { $Arguments[$index] = $Arguments[$index].PSObject.BaseObject }
    }
    return $ctor.Invoke($Arguments)
}

function Invoke-Component($Target, [string]$Method, [object[]]$Arguments = @()) {
    for ($index = 0; $index -lt $Arguments.Count; $index++) {
        if ($null -ne $Arguments[$index]) { $Arguments[$index] = $Arguments[$index].PSObject.BaseObject }
    }
    if ($Target -is [Type]) { return $Target.GetMethod($Method, $staticFlags).Invoke($null, $Arguments) }
    return $Target.GetType().GetMethod($Method, $instanceFlags).Invoke($Target, $Arguments)
}

function Assert-Migration([bool]$Condition, [string]$Description) {
    if (-not $Condition) { throw $Description }
    Write-Output $Description
}

function Wait-CatalogTask([Threading.Tasks.Task]$Task) {
    $dispatcher = [Windows.Threading.Dispatcher]::CurrentDispatcher
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    while (!$Task.IsCompleted -and [DateTime]::UtcNow -lt $deadline) {
        $dispatcher.Invoke([Windows.Threading.DispatcherPriority]::ApplicationIdle, [Action]{})
        Start-Sleep -Milliseconds 5
    }
    if (!$Task.IsCompleted) { throw 'Catalog did not finish loading.' }
    $Task.GetAwaiter().GetResult() | Out-Null
}

function Wait-CatalogSearch {
    # A scheduled storage refresh can cancel the initial filter and start a new
    # one. Inspect the count only after the current load and filter both finish.
    $loadField = $catalogType.GetField('loadTask', $instanceFlags)
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        $load = $loadField.GetValue($catalog)
        Wait-CatalogTask $load
        $filter = $catalogSearchTask.GetValue($catalog)
        Wait-CatalogTask $filter
        if ($load -eq $loadField.GetValue($catalog) -and $filter -eq $catalogSearchTask.GetValue($catalog)) { return }
        Write-Output 'Catalog refresh replaced a pending search. Waiting for its replacement.'
    } while ([DateTime]::UtcNow -lt $deadline)
    throw 'The catalog kept replacing the active search.'
}

function Read-CatalogEntry($Catalog, $Index, [string]$Path) {
    $preview = Invoke-Component $Catalog 'ReadPreview' @($Index, [IO.FileInfo]::new($Path))
    if ($null -ne $preview) { Invoke-Component $Catalog 'CreateEntry' @(,$preview) }
}

function Find-Visuals($Root, [Type]$Type) {
    if ($Type.IsInstanceOfType($Root)) { $Root }
    for ($index = 0; $index -lt [Windows.Media.VisualTreeHelper]::GetChildrenCount($Root); $index++) {
        Find-Visuals ([Windows.Media.VisualTreeHelper]::GetChild($Root, $index)) $Type
    }
}

function Invoke-CardRightClick([Windows.UIElement]$Element) {
    $release = [Windows.Input.MouseButtonEventArgs]::new([Windows.Input.Mouse]::PrimaryDevice, 0, [Windows.Input.MouseButton]::Right)
    $release.RoutedEvent = [Windows.Input.Mouse]::PreviewMouseUpEvent
    $Element.RaiseEvent($release)
    return $release.Handled
}

function Test-ChromeSelectionSurface([Windows.Controls.Primitives.ButtonBase]$Button, [Windows.Media.Brush]$Brush,
        [string]$ActiveInk = 'NoteToolActiveBrush') {
    $null = $Button.ApplyTemplate()
    $indicator = $Button.Template.FindName('SelectionSurface', $Button)
    $ink = if ($Brush.Color.A) { $ActiveInk } else { 'NoteIconBrush' }
    return $null -ne $indicator -and $indicator.Visibility -eq 'Visible' -and
        $indicator.Background -is [Windows.Media.SolidColorBrush] -and $indicator.Background.Color -eq $Brush.Color -and
        $Button.Foreground -eq $Button.FindResource($ink)
}

function Test-ControlVisibility([Windows.UIElement]$Element, [Windows.UIElement]$Root) {
    for ($current = $Element; $null -ne $current; $current = [Windows.Media.VisualTreeHelper]::GetParent($current)) {
        if ($current -is [Windows.UIElement] -and $current.Visibility -ne 'Visible') { return $false }
        if ($current -eq $Root) { return $true }
    }
    return $false
}

function Render-Window([Windows.Window]$Window, [string]$Name) {
    Render-Surface $Window.Content ([Windows.Size]::new($Window.Width, $Window.Height)) $Name
}

function Render-Surface([Windows.FrameworkElement]$body, [Windows.Size]$size, [string]$Name) {
    [Windows.Media.VisualTreeHelper]::SetRootDpi($body, [Windows.DpiScale]::new(1, 1))
    $body.Measure($size)
    $body.Arrange([Windows.Rect]::new($size))
    $body.UpdateLayout()
    Assert-Migration ($body.RenderSize.Width -gt 0 -and $body.RenderSize.Height -gt 0) "$Name builds its WPF visual tree."
    if ($PreviewDirectory) {
        [IO.Directory]::CreateDirectory($PreviewDirectory) | Out-Null
        $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new([int]$size.Width, [int]$size.Height, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
        $bitmap.Render($body)
        $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
        $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
        $stream = [IO.File]::Create((Join-Path $PreviewDirectory ($Name + '.png')))
        try { $encoder.Save($stream) } finally { $stream.Dispose() }
    }
}

$app = [Windows.Application]::new()
$config = $assembly.GetType('KimNotes.utils.InitConfig', $true)
$todoStore = $assembly.GetType('KimNotes.utils.TodoStore', $true)
try {
    Invoke-Component $config 'InitSettings'
    $syncClock = [DateTime]::new(2026, 12, 1, 0, 0, 0, [DateTimeKind]::Utc)
    $syncTiming = New-Component 'KimNotes.utils.SyncSchedule'
    Invoke-Component $syncTiming 'Begin' @($true)
    Invoke-Component $syncTiming 'Complete' @($syncClock, $null)
    Invoke-Component $syncTiming 'Saved' @($syncClock.AddSeconds(50))
    Invoke-Component $syncTiming 'Saved' @($syncClock.AddSeconds(57))
    Assert-Migration ((Invoke-Component $syncTiming 'IsDue' @($syncClock.AddSeconds(60))) -and
        -not (Invoke-Component $syncTiming 'UploadDue' @($syncClock.AddSeconds(60)))) `
        'The WPF periodic pull does not upload before thirty seconds of quiet.'
    Invoke-Component $syncTiming 'Begin' @($false)
    Invoke-Component $syncTiming 'Complete' @($syncClock.AddSeconds(60), $null)
    Assert-Migration ((-not (Invoke-Component $syncTiming 'UploadDue' @($syncClock.AddSeconds(86)))) -and
        (Invoke-Component $syncTiming 'UploadDue' @($syncClock.AddSeconds(87)))) `
        'A pull-only round preserves the deadline for the merged WPF upload.'

    Invoke-Component $syncTiming 'Begin' @($true)
    Invoke-Component $syncTiming 'Complete' @($syncClock, $null)
    foreach ($seconds in 0, 20, 40, 60, 80, 100, 118) {
        Invoke-Component $syncTiming 'Saved' @($syncClock.AddSeconds($seconds))
    }
    Assert-Migration ((-not (Invoke-Component $syncTiming 'UploadDue' @($syncClock.AddSeconds(119)))) -and
        (Invoke-Component $syncTiming 'UploadDue' @($syncClock.AddSeconds(120)))) `
        'In WPF, continuous saves defer one upload for at most two minutes.'
    $configPath = Join-Path $testDirectory 'config.txt'
    $configBackup = $configPath + '.bak'
    $freshConfig = [IO.File]::ReadAllBytes($configPath)
    $defaultTodoDirectory = Join-Path $testDirectory 'todos'
    Assert-Migration ((Invoke-Component $todoStore 'get_DirectoryPath') -eq $defaultTodoDirectory -and
        [IO.Directory]::Exists($defaultTodoDirectory)) 'A new profile starts with an available dedicated todo directory.'
    $customNotes = Join-Path $testDirectory 'custom=notes'
    $null = [IO.Directory]::CreateDirectory($customNotes)
    $customNote = Join-Path $customNotes 'original.rtf'
    [IO.File]::WriteAllText($customNote, '{\rtf1\ansi Original contents}', [Text.Encoding]::ASCII)
    $originalNoteHash = (Get-FileHash -LiteralPath $customNote).Hash
    $repository = New-Component 'KimNotes.Windows.Notes.NoteRepository'
    try {
        $backupText = "notesPath=$customNotes`r`ntodosPath=$defaultTodoDirectory`r`nfutureSetting=keep=value"
        [IO.File]::WriteAllText($configBackup, $backupText)
        [IO.File]::Delete($configPath)
        Invoke-Component $config 'InitSettings'
        Assert-Migration ((Invoke-Component $config 'GetConfigValue' @('notesPath')) -eq $customNotes -and
            (Invoke-Component $config 'GetConfigValue' @('futureSetting')) -eq 'keep=value' -and
            [IO.File]::ReadAllText($configPath) -ceq $backupText -and
            [IO.File]::ReadAllText($configBackup) -ceq $backupText -and
            (Invoke-Component $repository 'VisibleFiles') -eq $customNote) `
            'A missing main config recovers the saved custom note location and preserves the backup.'

        $badConfig = 'notesPath=C:\broken|notes'
        [IO.File]::WriteAllText($configPath, $badConfig)
        Invoke-Component $config 'InitSettings'
        $damaged = Get-ChildItem -LiteralPath $testDirectory -Filter 'config.txt.damaged-*'
        Assert-Migration ((Invoke-Component $config 'GetConfigValue' @('notesPath')) -eq $customNotes -and
            [IO.File]::ReadAllText($damaged.FullName) -ceq $badConfig -and
            [IO.File]::ReadAllText($configBackup) -ceq $backupText) `
            'A malformed main config is preserved before the valid backup is promoted.'

        $offlineNotes = Join-Path $testDirectory 'currently-unavailable'
        [IO.File]::WriteAllText($configPath, "notesPath=$offlineNotes`r`ntodosPath=$defaultTodoDirectory")
        Invoke-Component $config 'InitSettings'
        Assert-Migration ((Invoke-Component $config 'GetConfigValue' @('notesPath')) -eq $offlineNotes -and
            -not [IO.Directory]::Exists($offlineNotes) -and
            [IO.File]::ReadAllText($configBackup) -ceq $backupText) `
            'A valid main config retains its path while the custom note directory is unavailable.'

        [IO.File]::WriteAllText($configPath, "theme=3`r`ntodosPath=$defaultTodoDirectory")
        Invoke-Component $config 'InitSettings'
        Assert-Migration ((Invoke-Component $config 'GetConfigValue' @('notesPath')) -eq $customNotes -and
            (Invoke-Component $config 'GetConfigValue' @('theme')) -eq '3' -and
            [IO.File]::ReadAllText($configBackup) -ceq $backupText) `
            'An incomplete main config recovers its note path without losing readable settings or its backup.'

        [IO.File]::WriteAllText($configPath, $badConfig)
        [IO.File]::WriteAllText($configBackup, 'theme=0')
        $rejected = $false
        try { Invoke-Component $config 'InitSettings' }
        catch { $rejected = $_.Exception.GetBaseException() -is [IO.InvalidDataException] }
        Assert-Migration ($rejected -and [IO.File]::ReadAllText($configPath) -ceq $badConfig -and
            [IO.File]::ReadAllText($configBackup) -ceq 'theme=0' -and
            (Get-FileHash -LiteralPath $customNote).Hash -ceq $originalNoteHash) `
            'Recovery without a valid saved location preserves both config files and existing note contents.'
    }
    finally {
        [IO.File]::WriteAllBytes($configPath, $freshConfig)
        [IO.File]::Delete($configBackup)
        Invoke-Component $config 'InitSettings'
    }
    $legacyTodoFile = Join-Path $testDirectory 'todos.json'
    $upgradedTodoFile = Join-Path $defaultTodoDirectory 'todos.json'
    $legacyTodo = '[{"Id":72,"Text":"Legacy profile todo","Created":"2026-01-02T08:00:00"}]'
    try {
        [IO.File]::WriteAllText($legacyTodoFile, $legacyTodo)
        [IO.File]::WriteAllText($configPath, "notesPath=$(Join-Path $testDirectory 'notes')")
        Invoke-Component $config 'InitSettings'
        Invoke-Component $todoStore 'ReloadStorage'
        Assert-Migration ((Invoke-Component $config 'Snapshot')['todosPath'] -eq $defaultTodoDirectory -and
            (Invoke-Component $todoStore 'Find' @(72)).Text -eq 'Legacy profile todo' -and
            [IO.File]::ReadAllText($upgradedTodoFile) -ceq $legacyTodo -and
            [IO.File]::ReadAllText($legacyTodoFile) -ceq $legacyTodo) `
            'Opening an old config without a todo path copies the existing profile data and records the new directory.'

        $explicitRootTodo = '[{"Id":73,"Text":"Explicit profile todo","Created":"2026-01-03T08:00:00"}]'
        [IO.File]::WriteAllText($legacyTodoFile, $explicitRootTodo)
        Invoke-Component $config 'SetConfigValue' @('todosPath', $testDirectory)
        Invoke-Component $config 'InitSettings'
        Invoke-Component $todoStore 'ReloadStorage'
        Assert-Migration ((Invoke-Component $todoStore 'get_DirectoryPath') -eq $testDirectory -and
            (Invoke-Component $todoStore 'Find' @(73)).Text -eq 'Explicit profile todo' -and
            $null -eq (Invoke-Component $todoStore 'Find' @(72)) -and
            [IO.File]::ReadAllText($upgradedTodoFile) -ceq $legacyTodo) `
            'An explicitly selected profile root survives restart and its tasks stay independent of the default directory.'
    } finally {
        [IO.File]::Delete($legacyTodoFile)
        [IO.File]::Delete($upgradedTodoFile)
        [IO.File]::WriteAllBytes($configPath, $freshConfig)
        [IO.File]::Delete($configBackup)
        Invoke-Component $config 'InitSettings'
        Invoke-Component $todoStore 'ReloadStorage'
    }
    $initialSettings = Invoke-Component $config 'Snapshot'
    try {
        Assert-Migration ((Invoke-Component $config 'GetConfigValue' @('editorFontSize')) -ceq '14') 'Fresh settings default to the medium body size.'
        Assert-Migration ((Invoke-Component $config 'GetConfigValue' @('editorEmphasisColor')) -ceq 'theme') 'New settings start with a bold mark in the current writing ink.'
        foreach ($legacyMode in 'bold','color','both') {
            Invoke-Component $config 'SetConfigValue' @('editorEmphasis', $legacyMode)
            Invoke-Component $config 'SetConfigValue' @('editorEmphasisColor', 'purple')
            Invoke-Component $config 'InitSettings'
            $migratedInk = if ($legacyMode -eq 'bold') { 'theme' } else { 'purple' }
            Assert-Migration ((Invoke-Component $config 'GetConfigValue' @('editorEmphasisColor')) -ceq $migratedInk -and
                -not (Invoke-Component $config 'Snapshot').ContainsKey('editorEmphasis')) "Legacy mark mode '$legacyMode' migrates to '$migratedInk'."
            Invoke-Component $config 'SetConfigValue' @('editorEmphasisColor', 'green')
            Invoke-Component $config 'InitSettings'
            Assert-Migration ((Invoke-Component $config 'GetConfigValue' @('editorEmphasisColor')) -ceq 'green') 'A saved replacement color survives the next startup.'
        }
    } finally { Invoke-Component $config 'Restore' @($initialSettings) }
    $notes = New-Component 'KimNotes.Windows.Notes.NoteWorkspace'
    $directoryPath = Invoke-Component $config 'GetConfigValue' @('notesPath')
    [IO.Directory]::CreateDirectory($directoryPath) | Out-Null
    $old = Join-Path $directoryPath 'legacy.rtf'
    [IO.File]::WriteAllText($old, '{\rtf1\ansi{\fonttbl{\f0 Calibri;}}\pard\f0 \b Legacy text\b0\par}', [Text.Encoding]::ASCII)
    $legacy = New-Component 'KimNotes.Windows.Notes.NoteWindow'
    Invoke-Component $legacy 'Connect' @($notes, $old, $null)
    $legacyEditor = $legacy.FindName('Editor')
    Assert-Migration ([Windows.Documents.TextRange]::new($legacyEditor.Document.ContentStart, $legacyEditor.Document.ContentEnd).Text.Trim() -eq 'Legacy text') 'The live WPF note loads a legacy RTF from the current notes directory.'
    $legacyEditor.AppendText(' edited')
    Assert-Migration ($legacy.SaveCurrentNoteSafe() -and [IO.File]::Exists($old + '.bak') -and [IO.File]::Exists($old + '.meta.json')) 'Editing a legacy note uses atomic storage with backup and metadata.'

    $desktopSession = $assembly.GetType('KimNotes.utils.DesktopSession', $true)
    $noteDirectoryWithSeparator = $directoryPath.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    try {
        Invoke-Component $config 'SetConfigValue' @('notesPath', $noteDirectoryWithSeparator)
        Invoke-Component $desktopSession 'RememberOpenPaths' (,[string[]]@($old))
        $reopenedPaths = @(Invoke-Component $desktopSession 'Read')
        Assert-Migration ($reopenedPaths.Count -eq 1 -and $reopenedPaths[0] -eq $old) `
            'Session restore keeps an open note when its configured directory ends with a path separator.'
    } finally { Invoke-Component $config 'SetConfigValue' @('notesPath', $directoryPath) }

    $missingNote = Join-Path $directoryPath 'deleted-source-note.rtf'
    [IO.File]::Copy($old, $missingNote + '.bak')
    $missingWindow = New-Component 'KimNotes.Windows.Notes.NoteWindow'
    $missingError = $null
    try { Invoke-Component $missingWindow 'Connect' @($notes, $missingNote, $null) }
    catch {
        $missingError = $_.Exception
        while ($null -ne $missingError.InnerException) { $missingError = $missingError.InnerException }
    }
    Assert-Migration ($missingError -is [IO.FileNotFoundException] -and -not [IO.File]::Exists($missingNote) -and
        [IO.File]::Exists($missingNote + '.bak')) 'Opening a deleted source note does not recreate it from a leftover backup.'

    $busyNote = [IO.Path]::Combine($testDirectory, 'locked-source.rtf')
    [IO.File]::WriteAllText($busyNote, '{\rtf1\ansi new}')
    [IO.File]::Copy($old, $busyNote + '.bak')
    $guard = [IO.File]::Open($busyNote, 'Open', 'Read', 'None')
    try {
        $blockedRead = $false
        try { $null = Invoke-Component $repository 'ReadPreview' @($busyNote) }
        catch { $blockedRead = $_.Exception.GetBaseException() -is [IO.IOException] }
        Assert-Migration $blockedRead 'A sharing violation does not return an obsolete RTF preview from backup.'
    } finally { $guard.Dispose() }
    Assert-Migration ([IO.File]::ReadAllText($busyNote) -ceq '{\rtf1\ansi new}') 'A busy note keeps the latest content.'
    $damagedNote = Join-Path $testDirectory 'damaged-source-note.rtf'
    [IO.File]::WriteAllBytes($damagedNote, [byte[]]@(0, 255, 0, 255))
    [IO.File]::Copy($old, $damagedNote + '.bak')
    $recoveredWindow = New-Component 'KimNotes.Windows.Notes.NoteWindow'
    Invoke-Component $recoveredWindow 'Connect' @($notes, $damagedNote, $null)
    $recoveredEditor = $recoveredWindow.FindName('Editor')
    $recoveredRange = [Windows.Documents.TextRange]::new($recoveredEditor.Document.ContentStart, $recoveredEditor.Document.ContentEnd)
    $legacyRange = [Windows.Documents.TextRange]::new($legacyEditor.Document.ContentStart, $legacyEditor.Document.ContentEnd)
    Assert-Migration ($recoveredRange.Text -eq $legacyRange.Text -and
        [IO.Directory]::GetFiles($testDirectory, 'damaged-source-note.rtf.damaged-*').Length -eq 1) `
        'Opening an existing damaged note recovers from its backup and preserves the damaged copy.'

    $rtfReader = $assembly.GetType('KimNotes.Windows.Notes.NoteDocumentRtf', $true)
    $listWindow = New-Component 'KimNotes.Windows.Notes.NoteWindow'
    try {
        $listEditor = $listWindow.FindName('Editor')
        $listEditor.Document.Blocks.Clear()
        foreach ($line in 'First', '  Indented') {
            $listEditor.Document.Blocks.Add([Windows.Documents.Paragraph]::new([Windows.Documents.Run]::new($line)))
        }
        $listEditor.SelectAll()
        [Windows.Documents.EditingCommands]::ToggleBullets.Execute($null, $listEditor)
        $savedBodySize = Invoke-Component $config 'GetConfigValue' @('editorFontSize')
        $bulletStream = [IO.MemoryStream]::new()
        try {
            foreach ($pass in 0, 1) {
                foreach ($fontSize in 12, 14, 18, 28) {
                    $oldSize = $listEditor.FontSize
                    Invoke-Component $config 'SetConfigValue' @('editorFontSize', "custom:$fontSize")
                    Invoke-Component $listWindow 'UpdateDefaultTheme'
                    Assert-Migration ($listEditor.FontSize -eq $oldSize) 'Changing defaults leaves an existing list alone.'
                    $listEditor.FontSize = $fontSize
                    Invoke-Component $listWindow 'UpdateDefaultTheme'
                    Render-Window $listWindow "bullet-size-$pass-$fontSize"
                    $disc = $listEditor.Document.Blocks.FirstBlock
                    $bulletLine = $disc.ListItems.FirstListItem.Blocks.FirstBlock
                    $bulletText = [Windows.Documents.TextRange]::new($bulletLine.ContentStart, $bulletLine.ContentEnd)
                    Assert-Migration ($disc.MarkerStyle -eq 'Disc' -and $disc.FontSize -eq $fontSize + 2 -and
                        $bulletText.GetPropertyValue([Windows.Documents.TextElement]::FontSizeProperty) -eq $fontSize -and
                        $bulletText.Text.EndsWith('First', [StringComparison]::Ordinal)) `
                        "At $fontSize DIP the round marker scales independently of the text ($pass RTF reloads)."
                }
                if ($pass -eq 0) {
                    Invoke-Component $rtfReader 'Write' @($listEditor.Document, $bulletStream)
                    $bulletStream.Position = 0
                    $savedList = Invoke-Component $rtfReader 'Read' @($bulletStream)
                    Invoke-Component $listWindow 'UseDocument' @($savedList)
                    Assert-Migration ($listEditor.FontSize -eq 28) 'The editor takes the saved list font size on reload.'
                }
            }
        } finally {
            $bulletStream.Dispose()
            Invoke-Component $config 'SetConfigValue' @('editorFontSize', $savedBodySize)
            $listEditor.FontSize = [double]$savedBodySize
            Invoke-Component $listWindow 'UpdateDefaultTheme'
        }
        $listEditor.SelectAll()
        [Windows.Documents.EditingCommands]::ToggleNumbering.Execute($null, $listEditor)
        $listStream = [IO.MemoryStream]::new()
        try {
            for ($pass = 0; $pass -lt 3; $pass++) {
                Render-Window $listWindow "numbered-list-$pass"
                $list = $listEditor.Document.Blocks.FirstBlock
                $row = $list.ListItems.LastListItem.Blocks.FirstBlock
                $text = [Windows.Documents.TextRange]::new($row.ContentStart, $row.ContentEnd).Text
                $numberIndent = Invoke-Component ($assembly.GetType('KimNotes.Windows.Notes.NoteChecklist')) 'ListIndent' @($list.FontSize)
                Assert-Migration ($list.MarkerStyle -eq 'Decimal' -and $list.Padding -eq $numberIndent -and
                    $list.MarkerOffset -eq 2 -and $list.ListItems.LastListItem.Margin.Left -eq 0 -and
                    $text -ceq "2.`t  Indented") "Compact numbering retains its indent and the author's spaces after $pass RTF reloads."
                $listStream.SetLength(0)
                Invoke-Component $rtfReader 'Write' @($listEditor.Document, $listStream)
                $listStream.Position = 0
                Invoke-Component $listWindow 'UseDocument' @((Invoke-Component $rtfReader 'Read' @($listStream)))
            }
            $original = [Text.Encoding]::ASCII.GetString($listStream.ToArray())
            foreach ($example in @(
                @{ Rtf = $original.Replace('\li720\ri0', '\li900\ri0'); Indent = 60 }
                @{ Rtf = $original.Replace('\htmautsp', ''); Indent = 48 }
            )) {
                $encoded = [IO.MemoryStream]::new([Text.Encoding]::ASCII.GetBytes($example.Rtf))
                try { $imported = Invoke-Component $rtfReader 'Read' @($encoded) }
                finally { $encoded.Dispose() }
                Assert-Migration ($imported.Blocks.FirstBlock.ListItems.FirstListItem.Margin.Left -eq $example.Indent) `
                    "Import preserves the original $($example.Indent) DIP list indentation."
            }
        } finally { $listStream.Dispose() }
    } finally { $listWindow.DiscardAndClose() }
    $prefixedRtf = [IO.MemoryStream]::new([byte[]](@(239, 187, 191, 32, 9, 13, 10) + [IO.File]::ReadAllBytes($old)))
    try {
        $prefixedDocument = Invoke-Component $rtfReader 'Read' @($prefixedRtf)
        $prefixedRange = [Windows.Documents.TextRange]::new($prefixedDocument.ContentStart, $prefixedDocument.ContentEnd)
        Assert-Migration ($prefixedRange.Text -eq $legacyRange.Text) 'An RTF file can start with a UTF-8 BOM and ASCII whitespace.'
    } finally { $prefixedRtf.Dispose() }

    $blank = New-Component 'KimNotes.Windows.Notes.NoteWindow'
    Invoke-Component $blank 'Connect' @($notes, $null, $null)
    $blank.FindName('Editor').AppendText(' ')
    Assert-Migration ($blank.SaveCurrentNoteSafe() -and $null -eq $blank.FilePath -and [IO.Directory]::GetFiles($directoryPath, '*.rtf').Count -eq 1) 'An empty new note does not create a file.'

    $cloud = New-Component 'KimNotes.utils.CloudSync' @($null, $false, $null)
    $repo = $notes.GetType().GetProperty('Repository', $instanceFlags).GetValue($notes)
    $deleteState = New-Component 'KimNotes.utils.CloudState'
    $deleteSession = New-Component 'KimNotes.utils.CloudSession'
    $deleteSession.UserId = [Guid]::NewGuid().ToString()
    $cloud.GetType().GetProperty('Session', $instanceFlags).SetValue($cloud, $deleteSession)
    $cloud.GetType().GetField('state', $instanceFlags).SetValue($cloud, $deleteState)
    $deleteName = 'delete-fixture.rtf'
    $deletePath = Join-Path $directoryPath $deleteName
    $deleteRecord = New-Component 'KimNotes.utils.CloudRecord'
    $deleteState.Notes.Add($deleteName, $deleteRecord)
    [IO.File]::Copy($old, $deletePath)
    [IO.File]::Copy($old, $deletePath + '.bak')
    $deleteLock = [IO.File]::Open($deletePath, 'Open', 'Read', 'Read')
    try {
        $rejected = $false
        try { Invoke-Component $repo 'Delete' @($deletePath) } catch { $rejected = $true }
        Assert-Migration ($rejected -and [IO.File]::Exists($deletePath) -and -not $deleteRecord.DeleteRequested) `
            'A locked local note remains in place without queuing a cloud deletion.'
    } finally { $deleteLock.Dispose() }
    $cloudStore = $assembly.GetType('KimNotes.utils.CloudStore', $true)
    $stateFile = $cloudStore.GetMethod('StateFile', $staticFlags, $null, [type[]]@([string]), $null).Invoke($null, @($deleteSession.UserId))
    $stateLock = [IO.File]::Open($stateFile, 'Open', 'Read', 'Read')
    try {
        $rejected = $false
        try { Invoke-Component $repo 'Delete' @($deletePath) } catch { $rejected = $true }
        Assert-Migration ($rejected -and -not $deleteRecord.DeleteRequested -and
            [IO.File]::ReadAllText($old) -ceq [IO.File]::ReadAllText($deletePath)) `
            'A failed sync-state write preserves the original bytes and clears the pending deletion.'
    } finally { $stateLock.Dispose() }
    Invoke-Component $repo 'Delete' @($deletePath)
    Assert-Migration ($deleteRecord.DeleteRequested -and [IO.File]::Exists($stateFile) -and
        -not [IO.File]::Exists($deletePath) -and -not [IO.File]::Exists($deletePath + '.bak')) `
        'Retrying an unlocked deletion persists the request and removes the active note and backup.'
    $cloud.GetType().GetProperty('Session', $instanceFlags).SetValue($cloud, $null)
    $cloud.GetType().GetField('state', $instanceFlags).SetValue($cloud, $null)
    $catalog = New-Component 'KimNotes.Windows.Notes.NoteCatalogWindow' @($notes)
    $applySettings = [Func[Collections.Generic.Dictionary[string,string],string]]{ return $null }
    $settings = New-Component 'KimNotes.Windows.Settings.SettingsWindow' @($applySettings, $cloud, $null)
    $account = New-Component 'KimNotes.Windows.Settings.AccountWindow' @($cloud)
    $accountPanel = $account.GetType().GetProperty('Panel', $instanceFlags).GetValue($account)
    $dueTime = (Get-Date).AddMinutes(10)

    $desktopSettings = $assembly.GetType('KimNotes.Windows.Runtime.DesktopSettings', $true)
    $sharedProfileName = Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::ApplicationData)) 'KimNotes'
    $testStartupExe = Join-Path $testDirectory 'example startup folder/KimNotes.WpfPreview.exe'
    $sharedStartupEnabled = Invoke-Component $desktopSettings 'StartupEntries' @($sharedProfileName, $testStartupExe, $true)
    $sharedStartupDisabled = Invoke-Component $desktopSettings 'StartupEntries' @($sharedProfileName, $testStartupExe, $false)
    Assert-Migration ($sharedStartupEnabled.Count -eq 2 -and $sharedStartupEnabled['KimNotes.WpfPreview'] -eq ('"' + $testStartupExe + '" --startup') -and
        $sharedStartupEnabled.ContainsKey('小羊便签') -and $null -eq $sharedStartupEnabled['小羊便签'] -and
        $sharedStartupDisabled.Count -eq 2 -and $null -eq $sharedStartupDisabled['KimNotes.WpfPreview'] -and
        $sharedStartupDisabled.ContainsKey('小羊便签') -and $null -eq $sharedStartupDisabled['小羊便签']) `
        'Shared-profile startup replaces the legacy entry and removes both entries when disabled.'
    $isolatedStartup = Invoke-Component $desktopSettings 'StartupEntries' @($testDirectory, $testStartupExe, $true)
    Assert-Migration ($isolatedStartup.Count -eq 1 -and -not $isolatedStartup.ContainsKey('小羊便签')) `
        'Startup for an isolated profile does not change the legacy startup entry.'

    Render-Window $legacy 'note'
    $noteTools = $legacy.FindName('ToolsChrome').Child
    $noteToolButtons = @($noteTools.Children | Where-Object { $_ -is [Windows.Controls.Primitives.ButtonBase] -and $_.Visibility -eq [Windows.Visibility]::Visible })
    $defaultToolPositions = @($noteToolButtons | ForEach-Object {
        $_.TranslatePoint([Windows.Point]::new(0, 0), $legacy.Content).X
    })
    Render-Surface $legacy.Content ([Windows.Size]::new(620, $legacy.Height)) 'note-wide'
    $wideToolPositions = @($noteToolButtons | ForEach-Object {
        $_.TranslatePoint([Windows.Point]::new(0, 0), $legacy.Content).X
    })
    Assert-Migration ($defaultToolPositions.Count -eq 7 -and $defaultToolPositions[0] -lt 20 -and
        ($defaultToolPositions -join ',') -eq ($wideToolPositions -join ',')) 'The note toolbar stays left-aligned with fixed button positions as the window widens.'
    $titleBar = $legacy.FindName('TitleChrome')
    $titleButtons = @('PinButton', 'NewButton', 'MoreButton', 'CloseButton' | ForEach-Object { $legacy.FindName($_) })
    $toolsBar = $legacy.FindName('ToolsChrome')
    $toolsRow = $legacy.FindName('ToolsRow')
    Assert-Migration (@($titleButtons | Where-Object { $titleBar.IsAncestorOf($_) }).Count -eq 4) `
        'The note keeps all four title actions.'
    $chromeButtons = @($titleButtons) + $noteToolButtons
    $sharedButton = $noteToolButtons[0]
    Assert-Migration (@($chromeButtons | Where-Object {
        $surface = $_.Template.FindName('ButtonSurface', $_)
        $indicator = $_.Template.FindName('SelectionSurface', $_)
        $_.Width -eq 26 -and $_.Height -eq 26 -and $_.Template -eq $sharedButton.Template -and
        $null -ne $surface -and $surface.ActualWidth -eq 24 -and $surface.ActualHeight -eq 24 -and
        $surface.CornerRadius -eq [Windows.CornerRadius]::new(6) -and $surface.BorderThickness -eq [Windows.Thickness]::new(0) -and
        $surface.Background.Color.A -eq 0 -and $null -ne $indicator -and
        $indicator.ActualWidth -eq 20 -and $indicator.ActualHeight -eq 20 -and $indicator.CornerRadius -eq [Windows.CornerRadius]::new(6) -and
        $indicator.BorderThickness -eq [Windows.Thickness]::new(0) -and $indicator.Opacity -eq 0.10 -and
        $indicator.TranslatePoint([Windows.Point]::new(0, 0), $_) -eq [Windows.Point]::new(3, 3) -and -not $indicator.IsHitTestVisible
    }).Count -eq 11) 'Both bars share the same hit area, hover treatment and soft, centered selection tint.'

    $toolGlyph = $legacy.FindResource('NoteGeometryGlyph')
    $filledGlyph = $legacy.FindResource('NoteFilledGlyph')
    Assert-Migration (@($chromeButtons | Where-Object {
        $viewBox = $_.Template.FindName('ButtonGlyph', $_)
        $paths = @(Find-Visuals $viewBox ([Windows.Shapes.Path]))
        if ($viewBox.ActualWidth -ne 18 -or $viewBox.ActualHeight -ne 18 -or $paths.Count -ne 1 -or
            $paths[0].Opacity -ne 1 -or $paths[0].Data.IsEmpty()) { return $false }
        if ($_.Name -in 'BoldButton','MoreButton') {
            $_.ContentTemplate -eq $filledGlyph -and $paths[0].Fill -eq $_.Foreground -and $null -eq $paths[0].Stroke
        } else {
            $_.ContentTemplate -eq $toolGlyph -and $paths[0].StrokeThickness -eq 1.8 -and $paths[0].Stroke -eq $_.Foreground
        }
    }).Count -eq 11) 'Title and toolbar icons share size and stroke weight, with solid bold and menu glyphs.'

    $logo = $legacy.FindName('SheepLogo')
    $status = $legacy.FindName('SaveStatus')
    $titleText = @(Find-Visuals $titleBar ([Windows.Controls.TextBlock]))
    Assert-Migration ($titleBar.IsAncestorOf($logo) -and $null -eq $logo.ToolTip -and $null -eq $titleBar.ToolTip -and
        $null -eq $legacy.FindName('SheepAvatar') -and $null -eq $legacy.FindName('AvatarTitle') -and
        $titleText.Count -eq 1 -and $titleText[0] -eq $status -and $status.Visibility -eq 'Visible') `
        'The title shows the avatar and save status without a product-name label or avatar tooltip.'
    $wasTopmost = $legacy.Topmost
    $idlePin = $legacy.FindResource('NoteIcon.Pin')
    $solidPin = $legacy.FindResource('NoteIcon.Pinned')
    $solidGlyph = $legacy.FindResource('NoteSolidGlyph')
    Assert-Migration ($idlePin.Bounds -eq $solidPin.Bounds) `
        'The pinned solid pin keeps the exact diagonal angle and bounds on the 24 DIP canvas.'
    $legacy.Topmost = $true
    Render-Window $legacy 'note-light-title-pinned'
    Assert-Migration ($titleButtons[0].Content -eq $solidPin -and $titleButtons[0].ContentTemplate -eq $solidGlyph) `
        'A pinned note uses the solid diagonal pin.'
    $lightStrike = $legacy.FindName('StrikeButton')
    $wasStrikeChecked = $lightStrike.IsChecked
    $lightStrike.IsChecked = $true
    Render-Window $legacy 'note-light-selected-tools'
    $lightAccent = $legacy.Resources['NoteIconHoverBrush']
    Assert-Migration ((Test-ChromeSelectionSurface $titleButtons[0] $titleButtons[1].Foreground 'NoteIconBrush') -and
        (Test-ChromeSelectionSurface $lightStrike $lightAccent) -and
        $lightStrike.ContentTemplate -eq $toolGlyph -and
        (Test-ChromeSelectionSurface $titleButtons[1] ([Windows.Media.Brushes]::Transparent))) `
        'The pinned note keeps the title icon color, while selected formatting uses the accent.'
    $lightStrike.IsEnabled = $false
    Assert-Migration ($lightStrike.Template.FindName('SelectionSurface', $lightStrike).Visibility -eq 'Hidden') `
        'Disabling a checked formatting control hides its selection tint.'
    $lightStrike.IsEnabled = $true
    $lightStrike.IsChecked = $wasStrikeChecked
    $legacy.Topmost = $wasTopmost
    $widthNeeded = $legacy.Content.BorderThickness.Left + $legacy.Content.BorderThickness.Right + $noteTools.Width + $legacy.Content.Padding.Left + $legacy.Content.Padding.Right +
        $toolsBar.Padding.Left + $toolsBar.Padding.Right
    Render-Surface $legacy.Content ([Windows.Size]::new($widthNeeded - 1, $legacy.Height)) 'note-toolbar-too-narrow'
    Assert-Migration ($toolsBar.Visibility -eq 'Collapsed' -and $toolsRow.ActualHeight -eq 0 -and
        $titleBar.Visibility -eq 'Visible') 'The whole toolbar collapses at the first width that cannot fit its buttons.'
    Render-Surface $legacy.Content ([Windows.Size]::new($legacy.MinWidth, $legacy.MinHeight)) 'note-compact-minimum'
    Assert-Migration ($legacy.MinWidth -eq 194 -and $legacy.MinHeight -eq 100 -and
        $legacyEditor.ActualHeight -ge 50 -and @($titleButtons | Where-Object { $_.ActualWidth -ge 25 }).Count -eq 4) `
        'The minimum note keeps room for writing and all four title actions.'
    Invoke-Component $legacy 'SetChromeVisible' @($false)
    Render-Window $legacy 'note-wide-again-idle'
    Assert-Migration ($toolsRow.ActualHeight -gt 0 -and $toolsBar.Visibility -eq 'Hidden' -and
        $titleBar.Visibility -eq 'Hidden') 'Widening an idle note keeps both bars hidden without collapsing the idle toolbar row.'
    Invoke-Component $legacy 'SetChromeVisible' @($true)
    Render-Surface $legacy.Content ([Windows.Size]::new($widthNeeded, $legacy.MinHeight)) 'note-short-with-toolbar'
    Assert-Migration ($toolsBar.Visibility -eq 'Visible' -and $legacyEditor.ActualHeight -ge 21 -and
        $legacyEditor.Margin -eq [Windows.Thickness]::new(10, 10, 10, 4)) 'The shortest note still fits one default line with both bars visible.'
    Render-Surface $legacy.Content ([Windows.Size]::new($widthNeeded, $legacy.Height)) 'note-toolbar-fits'
    Assert-Migration ($toolsBar.Visibility -eq 'Visible' -and $toolsRow.ActualHeight -gt 0 -and
        $legacyEditor.Margin -eq [Windows.Thickness]::new(10, 12, 10, 6)) 'The full toolbar and text margins return when there is room.'
    Render-Window $legacy 'note-restored-width'
    $tabType = $assembly.GetType('KimNotes.Windows.Notes.NoteEdgeTab', $true)
    $dockSide = $assembly.GetType('KimNotes.Windows.Notes.NoteDockSide', $true)
    $screen = [Drawing.Rectangle]::new(-1000, 0, 1000, 800)
    $work = [Drawing.Rectangle]::new(-1000, 0, 1000, 760)
    $adjacent = [Drawing.Rectangle]::new(0, 0, 1100, 800)
    $screens = [Drawing.Rectangle[]]@($screen, $adjacent)
    $topPoint = [Drawing.Point]::new(-500, 1)
    $topWindow = [Drawing.Rectangle]::new(-650, -9, 301, 401)
    $up = [Drawing.Point]::new(0, -80)
    $top = (Invoke-Component $tabType 'FindDockTarget' @($topPoint, $topWindow, $up, $screen, $work, $screens, 18)).Item1
    $left = [Drawing.Point]::new(-80, 0)
    $right = [Drawing.Point]::new(80, 0)
    $nextWork = [Drawing.Rectangle]::new(0, 0, 1100, 760)
    $nearLeftWindow = [Drawing.Rectangle]::new(-989, 260, 301, 401)
    $nearLeftCursor = [Drawing.Point]::new(-836, 270)
    $nearLeft = (Invoke-Component $tabType 'FindDockTarget' @($nearLeftCursor, $nearLeftWindow, $left, $screen, $work, $screens, 18)).Item1
    $nearRight = (Invoke-Component $tabType 'FindDockTarget' @([Drawing.Point]::new(930, 245),
        [Drawing.Rectangle]::new(788, 240, 301, 401), $right, $adjacent, $nextWork, $screens, 18)).Item1
    Assert-Migration ($top -eq [Enum]::Parse($dockSide, 'Top') -and $nearLeft -eq [Enum]::Parse($dockSide, 'Left') -and
        $nearRight -eq [Enum]::Parse($dockSide, 'Right')) 'Either outer side docks at the note edge while the cursor is still over the middle of the title.'
    $towardRightSeam = Invoke-Component $tabType 'FindDockTarget' @([Drawing.Point]::new(-155, 280),
        [Drawing.Rectangle]::new(-306, 264, 301, 401), $right, $screen, $work, $screens, 18)
    $towardLeftSeam = Invoke-Component $tabType 'FindDockTarget' @([Drawing.Point]::new(145, 280),
        [Drawing.Rectangle]::new(7, 264, 301, 401), $left, $adjacent, $nextWork, $screens, 18)
    $above = [Drawing.Rectangle]::new(-1000, -650, 1000, 650)
    $stacked = [Drawing.Rectangle[]]@($screen, $above)
    $towardTopSeam = Invoke-Component $tabType 'FindDockTarget' @($topPoint, $topWindow, $up, $screen, $work, $stacked, 18)
    Assert-Migration ($null -eq $towardRightSeam -and $null -eq $towardLeftSeam -and $null -eq $towardTopSeam) `
        'Both directions across a display seam and docking under an upper display stay undocked.'
    $offset = [Drawing.Rectangle[]]@($screen,[Drawing.Rectangle]::new(0, 300, 1100, 300))
    $rightWindow = [Drawing.Rectangle]::new(-306, 264, 301, 401)
    $atEnd = [Drawing.Point]::new(-155,299)
    $outer = Invoke-Component $tabType 'FindDockTarget' @($atEnd, $rightWindow, $right, $screen, $work, $offset, 18)
    $inside = Invoke-Component $tabType 'FindDockTarget' @([Drawing.Point]::new(-155,300), $rightWindow, $right, $screen, $work, $offset, 18)
    $below = Invoke-Component $tabType 'FindDockTarget' @([Drawing.Point]::new(-155,600), [Drawing.Rectangle]::new(-306,590,301,180), $right, $screen, $work, $offset, 18)
    Assert-Migration ($outer.Item1 -eq $nearRight -and $outer.Item2.Bottom -eq 300 -and $null -eq $inside -and
        $below.Item2.Top -eq 600 -and $below.Item2.Bottom -eq $work.Bottom) 'Only the shared part of an offset screen edge stays open for crossing.'
    $edgeTab = Invoke-Component $tabType 'FindTabBounds' @($outer.Item1, $outer.Item2, $atEnd,
        [Drawing.Size]::new(42,102), 6, [Drawing.Rectangle[]]@())
    $dragged = Invoke-Component $tabType 'FindDraggedTabBounds' @($outer.Item1, $outer.Item2, $edgeTab,
        [Drawing.Point]::new(0,700), 6, [Drawing.Rectangle[]]@())
    Assert-Migration ($edgeTab.Right -eq $work.Right -and $edgeTab.Bottom -eq 300 -and $dragged -eq $edgeTab) 'The whole scaled tab stays on the exposed strip even when dragged toward the seam.'
    $aboveCorner = [Drawing.Rectangle[]]@($screen,[Drawing.Rectangle]::new(-950,-600,950,600))
    $corner = Invoke-Component $tabType 'FindDockTarget' @([Drawing.Point]::new(-970,1),
        [Drawing.Rectangle]::new(-995,0,301,401), $up, $screen, $work, $aboveCorner, 18)
    $tooShort = Invoke-Component $tabType 'FindTabBounds' @($corner.Item1, $corner.Item2, [Drawing.Point]::new(-970,1),
        [Drawing.Size]::new(68,28), 4, [Drawing.Rectangle[]]@())
    Assert-Migration ($corner.Item1 -eq $top -and $corner.Item2.Width -eq 50 -and $null -eq $tooShort) 'A short outer corner cannot hide a note behind an inaccessible tab.'
    $pulledAway = Invoke-Component $tabType 'FindDockTarget' @($nearLeftCursor, $nearLeftWindow, $right, $screen, $work, $screens, 18)
    $alongEdge = Invoke-Component $tabType 'FindDockTarget' @($nearLeftCursor, $nearLeftWindow, [Drawing.Point]::new(-1, 40), $screen, $work, $screens, 18)
    $tooFar = Invoke-Component $tabType 'FindDockTarget' @([Drawing.Point]::new(-810, 280),
        [Drawing.Rectangle]::new(-962, 264, 301, 401), $left, $screen, $work, $screens, 18)
    Assert-Migration ($null -eq $pulledAway -and $null -eq $alongEdge -and $null -eq $tooFar) `
        'Pulling inward, moving along an edge or releasing with space left does not dock.'
    $tabSize = [Drawing.Size]::new(60, 26)
    $firstTab = Invoke-Component $tabType 'FindTabBounds' @($top, $work, $topPoint, $tabSize, 3, [Drawing.Rectangle[]]@())
    $secondTab = Invoke-Component $tabType 'FindTabBounds' @($top, $work, $topPoint, $tabSize, 3, [Drawing.Rectangle[]]@($firstTab))
    Assert-Migration ($null -ne $firstTab -and $null -ne $secondTab -and $work.Contains($secondTab) -and
        -not $firstTab.IntersectsWith($secondTab)) 'Tabs dropped at the same point use distinct visible positions.'
    $emptyBounds = [Drawing.Rectangle[]]@()
    $topMoved = Invoke-Component $tabType 'FindDraggedTabBounds' @($top, $work, $firstTab,
        [Drawing.Point]::new(137, 90), 3, $emptyBounds)
    $leftStart = [Drawing.Rectangle]::new($work.Left, 210, 28, 68)
    $leftMoved = Invoke-Component $tabType 'FindDraggedTabBounds' @($nearLeft, $work, $leftStart,
        [Drawing.Point]::new(140, -125), 3, $emptyBounds)
    $rightStart = [Drawing.Rectangle]::new(($nextWork.Right - 42), 120, 42, 102)
    $large = Invoke-Component $tabType 'FindWindowBounds' @($top, $firstTab, $work, [Drawing.Size]::new(1332,1212), 10, $false)
    $tall = Invoke-Component $tabType 'FindWindowBounds' @($nearLeft, $leftStart, $work, [Drawing.Size]::new(417,810), 10, $false)
    $wide = Invoke-Component $tabType 'FindWindowBounds' @($top, $firstTab, $work, [Drawing.Size]::new(1190,495), 10, $false)
    $peek = Invoke-Component $tabType 'FindWindowBounds' @($nearRight, $rightStart, $nextWork, [Drawing.Size]::new(450,540), 10, $true)
    Assert-Migration ($large -eq $work -and $tall -eq [Drawing.Rectangle]::new(-990,0,417,760) -and
        $wide -eq [Drawing.Rectangle]::new(-1000,10,1000,495) -and
        $peek -eq [Drawing.Rectangle]::new(($rightStart.Left - 460),120,450,540)) `
        'Unfolding on a smaller screen fits only overflowing dimensions and keeps a normal preview clear of its tab.'
    $rightMoved = Invoke-Component $tabType 'FindDraggedTabBounds' @($nearRight, $nextWork, $rightStart,
        [Drawing.Point]::new(-150, 174), 6, $emptyBounds)
    Assert-Migration ($topMoved.X -eq ($firstTab.X + 137) -and $topMoved.Y -eq $work.Top -and
        $leftMoved.X -eq $work.Left -and $leftMoved.Y -eq ($leftStart.Y - 125) -and
        $rightMoved.Right -eq $nextWork.Right -and $rightMoved.Y -eq ($rightStart.Y + 174) -and
        $rightMoved.Size -eq $rightStart.Size) 'Docked tabs follow the exact drag offset along their edge, including a scaled side tab.'
    $towardSeam = Invoke-Component $tabType 'FindDraggedTabBounds' @($top, $work, $firstTab,
        [Drawing.Point]::new(900, 5), 3, $emptyBounds)
    $towardTaskbar = Invoke-Component $tabType 'FindDraggedTabBounds' @($nearRight, $nextWork, $rightStart,
        [Drawing.Point]::new(20, 800), 6, $emptyBounds)
    Assert-Migration ($towardSeam.Right -eq $work.Right -and $towardSeam.Top -eq $work.Top -and
        $towardTaskbar.Bottom -eq $nextWork.Bottom -and $towardTaskbar.Right -eq $nextWork.Right) `
        'Dragging a tab cannot cross into the neighboring display or cover its taskbar.'
    $blocked = [Drawing.Rectangle]::new(($firstTab.Left + 137), $work.Top, $firstTab.Width, $firstTab.Height)
    $aroundNeighbor = Invoke-Component $tabType 'FindDraggedTabBounds' @($top, $work, $firstTab,
        [Drawing.Point]::new(137, 0), 3, [Drawing.Rectangle[]]@($blocked))
    Assert-Migration ($null -ne $aroundNeighbor -and -not $aroundNeighbor.IntersectsWith([Drawing.Rectangle]::Inflate($blocked, 3, 3))) `
        'Moving a tab to an occupied slot keeps it visible with a gap beside the neighboring tab.'
    $heading = Invoke-Component $tabType 'FirstLineCaption' @(('  本周工作计划  ' + [Environment]::NewLine + '会议内容'))
    $emptyHeading = Invoke-Component $tabType 'FirstLineCaption' @(('  ' + [Environment]::NewLine + '这一行不作标签'))
    $horizontalCaption = Invoke-Component $tabType 'FormatCaption' @($heading, $true)
    $verticalCaption = Invoke-Component $tabType 'FormatCaption' @($emptyHeading, $false)
    $sheep = [char]::ConvertFromUtf32(0x1F411)
    $unicodeCaption = Invoke-Component $tabType 'FormatCaption' @(($sheep + '一二三四'), $true)
    Assert-Migration ($heading -eq '本周工作计划' -and $horizontalCaption -eq '本周工作' -and
        $emptyHeading -eq '小羊便签' -and (($verticalCaption -split '\r?\n') -join '') -eq '小羊便签' -and
        ($verticalCaption -split '\r?\n').Count -eq 4 -and $unicodeCaption -eq ($sheep + '一二三')) `
        'Edge captions use up to four complete characters from the first line, with a vertical default for blank notes.'
    Render-Window $legacy 'note'
    $viewportBeforeMenu = $legacyEditor.TranslatePoint([Windows.Point]::new(0, 0), $legacy.Content)
    $moreButton = $legacy.FindName('MoreButton')
    $showMenu = [Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent, $moreButton)
    $moreButton.RaiseEvent($showMenu)
    $menuHost = $legacy.GetType().GetField('morePopup', $instanceFlags).GetValue($legacy)
    $menuSurface = $menuHost.Child
    $menuSurface.Measure([Windows.Size]::new([double]::PositiveInfinity, [double]::PositiveInfinity))
    Render-Surface $menuSurface $menuSurface.DesiredSize 'note-menu'
    $menu = $menuSurface.Child
    $palette = $menu.Children[0]
    $paletteRule = $menu.Children[1]
    $opacitySection = $menu.Children[2]
    $opacityRule = $menu.Children[3]
    $actionRows = $menu.Children[4]
    $rows = @($actionRows.Children)
    $currentThemeStatus = '当前主题'
    $caption = $legacy.FindName('TitleChrome')
    $viewportWhileMenuOpen = $legacyEditor.TranslatePoint([Windows.Point]::new(0, 0), $legacy.Content)
    Assert-Migration ($menuHost.IsOpen -and $menuHost.PlacementTarget -eq $caption -and
        $caption.Visibility -eq [Windows.Visibility]::Visible -and $menuSurface.ActualWidth -eq 178 -and
        $menuSurface.Padding -eq [Windows.Thickness]::new(6) -and
        $menuSurface.CornerRadius -eq [Windows.CornerRadius]::new(12) -and
        [Windows.Point]::Subtract($viewportWhileMenuOpen, $viewportBeforeMenu).Length -lt 0.001) `
        'The three-dot control opens a compact rounded popup without moving the editor or hiding the title.'
    $menuAccent = $legacy.Resources['NoteIconHoverBrush']
    Assert-Migration (Test-ChromeSelectionSurface $moreButton $menuAccent) `
        'The open note menu uses the same accent tint as formatting controls.'
    $titleBounds = [Windows.Size]::new(192, $caption.ActualHeight)
    $placement = $menuHost.CustomPopupPlacementCallback.Invoke($menuSurface.RenderSize, $titleBounds, [Windows.Point]::new(0, 0))
    Assert-Migration ($placement.Count -eq 2 -and $placement[0].Point.X -ge 0 -and
        $placement[0].Point.Y -gt $titleBounds.Height -and $placement[1].Point.Y -lt -$menuSurface.ActualHeight) `
        'The menu fits the minimum note width and can open above or below its title.'
    Assert-Migration ($palette.Columns -eq 5 -and $palette.ActualHeight -eq 56 -and $palette.Children.Count -eq 10 -and
        @($palette.Children | Where-Object {
            [Windows.Automation.AutomationProperties]::GetItemStatus($_) -ceq $currentThemeStatus
        }).Count -eq 1 -and $rows.Count -eq 2 -and
        @($rows | Where-Object { $_.ActualHeight -eq 30 -and $_.Content.Children[0] -is [Windows.Controls.Viewbox] }).Count -eq 2) `
        'Two rows of themes sit above the quick action rows.'
    $rowLabels = @($rows | ForEach-Object { $_.Content.Children[1].Text })
    $rowNames = @($rows | ForEach-Object { [Windows.Automation.AutomationProperties]::GetName($_) })
    $rowOrigins = @($rows | ForEach-Object { $_.TranslatePoint([Windows.Point]::new(0, 0), $menu) })
    $iconXs = @($rows | ForEach-Object { $_.Content.Children[0].TranslatePoint([Windows.Point]::new(0, 0), $menu).X })
    $labelXs = @($rows | ForEach-Object { $_.Content.Children[1].TranslatePoint([Windows.Point]::new(0, 0), $menu).X })
    Assert-Migration (($rowLabels -join ',') -ceq '列表,设置' -and ($rowNames -join ',') -ceq '列表,设置' -and
        $rowOrigins[0].X -eq $rowOrigins[1].X -and
        $rowOrigins[1].Y - $rowOrigins[0].Y -eq 32 -and
        $rows[0].ActualWidth -eq $rows[1].ActualWidth -and
        $iconXs[0] -eq $iconXs[1] -and
        $labelXs[0] -eq $labelXs[1]) `
        'The list and settings rows align their icons and labels with a two-DIP gap.'
    $firstActionTop = $rowOrigins[0].Y
    $opacityHeader = $opacitySection.Children[0]
    $opacitySlider = $opacitySection.Children[1]
    $opacityValueLabel = $opacityHeader.Children[0]
    $opacityTitleLabel = $opacityHeader.Children[1]
    Assert-Migration ($paletteRule.ActualHeight -eq 1 -and $paletteRule.ActualWidth -lt $palette.ActualWidth -and
        -not $paletteRule.IsHitTestVisible -and $opacityRule.ActualHeight -eq 1 -and -not $opacityRule.IsHitTestVisible -and
        $opacityTitleLabel.Text -ceq '背景透明度' -and $opacityValueLabel.Content -ceq '100%' -and
        $opacitySlider.GetType().Name -eq 'OpacitySlider' -and
        $firstActionTop -gt $opacitySection.TranslatePoint([Windows.Point]::new(0, $opacitySection.ActualHeight), $menu).Y) `
        'The opacity slider sits between two subtle rules separating the swatches from the action rows.'
    $columnWidths = $palette.Children.ActualWidth | Measure-Object -Minimum -Maximum
    Assert-Migration ($columnWidths.Minimum -ge 26 -and $columnWidths.Maximum - $columnWidths.Minimum -le 1 -and
        @($palette.Children | Where-Object { $_.ActualHeight -ne 28 }).Count -eq 0) `
        'The swatches have ten evenly sized click targets.'
    Assert-Migration (@($palette.Children | Where-Object {
        $_.ToolTip -is [Windows.Controls.ToolTip] -and [Windows.Automation.AutomationProperties]::GetName($_) -eq $_.ToolTip.Content -and
        [Windows.Controls.ToolTipService]::GetInitialShowDelay($_) -le 200 -and
        $_.ToolTip.Placement -eq [Windows.Controls.Primitives.PlacementMode]::Top
    }).Count -eq $palette.Children.Count) 'Each theme shows its accessible name above its swatch on hover.'
    $themeTip = $palette.Children[0].ToolTip
    $themeTip.Measure([Windows.Size]::new([double]::PositiveInfinity, [double]::PositiveInfinity))
    Render-Surface $themeTip $themeTip.DesiredSize 'note-theme-tooltip'
    $tipSurface = $themeTip.Template.FindName('TipSurface', $themeTip)
    Assert-Migration ($tipSurface.CornerRadius.TopLeft -eq 6 -and $tipSurface.Background -eq $menuSurface.Background -and
        $tipSurface.BorderBrush -eq $paletteRule.Background -and $themeTip.VerticalOffset -lt 0) `
        'Theme tooltips use matching colors, a rounded border and a gap above their swatches.'
    foreach ($swatch in $palette.Children) {
        $fill = $swatch.Template.FindName('SwatchFill', $swatch)
        $selectionMark = $swatch.Template.FindName('SelectionMark', $swatch)
        $artwork = $swatch.Background -is [Windows.Media.ImageBrush]
        $fillRadius = if ($artwork) { 5 } else { 10 }
        Assert-Migration ($fill.Background -eq $swatch.Background -and $fill.CornerRadius -eq [Windows.CornerRadius]::new($fillRadius) -and
            $fill.ActualWidth -eq 20 -and $fill.ActualHeight -eq 20 -and
            $selectionMark -is [Windows.Shapes.Path] -and
            $null -eq $swatch.Template.FindName('Outline', $swatch) -and
            $null -eq $swatch.Template.FindName('FocusOutline', $swatch)) `
            "The $($swatch.ToolTip.Content) swatch keeps its original shape and uses a checkmark without an outer ring."
    }
    $menuSize = $menuSurface.RenderSize
    [Windows.Media.VisualTreeHelper]::SetRootDpi($menuSurface, [Windows.DpiScale]::new(1.5, 1.5))
    $menuSurface.Measure($menuSize)
    $menuSurface.Arrange([Windows.Rect]::new($menuSize))
    $menuSurface.UpdateLayout()
    foreach ($swatch in $palette.Children) {
        $face = $swatch.Template.FindName('SwatchFace', $swatch)
        $fill = $swatch.Template.FindName('SwatchFill', $swatch)
        $selectionMark = $swatch.Template.FindName('SelectionMark', $swatch)
        $fillCenter = $fill.TranslatePoint([Windows.Point]::new($fill.ActualWidth / 2, $fill.ActualHeight / 2), $face)
        $bounds = $selectionMark.RenderedGeometry.Bounds
        $markCenter = $selectionMark.TranslatePoint([Windows.Point]::new($bounds.X + $bounds.Width / 2, $bounds.Y + $bounds.Height / 2), $face)
        Assert-Migration ([Windows.Point]::Subtract($markCenter, $fillCenter).Length -lt 0.01 -and
            $bounds.Width -lt $fill.ActualWidth -and $bounds.Height -lt $fill.ActualHeight -and
            -not $face.UseLayoutRounding -and -not $face.SnapsToDevicePixels) `
            "The $($swatch.ToolTip.Content) checkmark stays centered inside the preview at 150%."
    }
    [Windows.Media.VisualTreeHelper]::SetRootDpi($menuSurface, [Windows.DpiScale]::new(1, 1))
    $menuSurface.Measure($menuSize)
    $menuSurface.Arrange([Windows.Rect]::new($menuSize))
    $menuSurface.UpdateLayout()
    $popupKeyWindow = [Windows.Interop.HwndSourceParameters]::new('KimNotes menu keyboard fixture', 1, 1)
    $popupKeyWindow.WindowStyle = 0
    $popupKeySource = [Windows.Interop.HwndSource]::new($popupKeyWindow)
    try {
        $escape = [Windows.Input.KeyEventArgs]::new([Windows.Input.Keyboard]::PrimaryDevice, $popupKeySource, 0, [Windows.Input.Key]::Escape)
        $escape.RoutedEvent = [Windows.Input.Keyboard]::PreviewKeyDownEvent
        $menuSurface.RaiseEvent($escape)
        Assert-Migration ($escape.Handled -and -not $menuHost.IsOpen -and $caption.Visibility -eq [Windows.Visibility]::Visible) `
            'Escape closes the menu from inside the popup and leaves the note controls available.'
        $moreButton.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent, $moreButton))
        Assert-Migration ($menuHost.IsOpen) 'The ellipsis opens the same menu again after a keyboard dismissal.'
    } finally { $popupKeySource.Dispose() }
    $themeType = $assembly.GetType('KimNotes.NoteTheme', $true)
    $themeBrushes = $assembly.GetType('KimNotes.Windows.Presentation.NoteThemeBrushes', $true)
    $allThemes = $themeType.GetField('All').GetValue($null)
    $markFormatting = $assembly.GetType('KimNotes.Windows.Notes.NoteFormatting', $true)
    $legacyMarkColors = @{
        red = '#B3263F','#FF9FB0'; orange = '#B35A10','#FDC58A'; green = '#23714F','#93DFBF'
        blue = '#2459A6','#9FCFFF'; purple = '#7240A0','#DCB8FA'
    }
    foreach ($inkKey in $legacyMarkColors.Keys) {
        foreach ($oldRgb in $legacyMarkColors[$inkKey]) {
            $markEditor = [Windows.Controls.RichTextBox]::new()
            $run = [Windows.Documents.Run]::new('记号')
            $run.FontWeight = [Windows.FontWeights]::Bold
            $run.Foreground = [Windows.Media.BrushConverter]::new().ConvertFromString($oldRgb)
            $markEditor.Document.Blocks.Clear()
            $markEditor.Document.Blocks.Add([Windows.Documents.Paragraph]::new($run))
            $markEditor.Selection.Select($run.ContentStart, $run.ContentEnd)
            Assert-Migration (Invoke-Component $markFormatting 'IsEmphasisActive' @($markEditor.Selection, $inkKey, $true)) "Legacy mark ink $oldRgb remains recognizable."
            foreach ($themeId in 9,0) {
                Invoke-Component $markFormatting 'ApplyEmphasisTheme' @($markEditor.Document, $allThemes[$themeId])
                $expectedInk = Invoke-Component $markFormatting 'EmphasisInk' @($inkKey, $allThemes[$themeId])
                Assert-Migration ($run.Foreground.Color -eq $expectedInk.Color) "Legacy ink $oldRgb follows the current theme $themeId."
            }
        }
    }
    $shownNames = @($palette.Children | ForEach-Object { $_.ToolTip.Content })
    $spokenNames = @($palette.Children | ForEach-Object { [Windows.Automation.AutomationProperties]::GetName($_) })
    $expectedNames = @('浅蓝', '新绿', '书页', '樱花', '素纸', '远山', '海雾', '云鲸', '暗夜', '墨灰')
    $selectableThemeIds = @(12, 10, 11, 13, 15, 4, 5, 6, 9, 14)
    $artworkIds = @($selectableThemeIds | Where-Object { Invoke-Component $themeBrushes 'HasArtwork' @($allThemes[$_]) })
    $pictureSwatches = @($palette.Children | Where-Object { $_.Background -is [Windows.Media.ImageBrush] })
    $classicSwatches = @($palette.Children | Where-Object { $_.Background -is [Windows.Media.SolidColorBrush] })
    Assert-Migration (($shownNames -join ',') -eq ($expectedNames -join ',') -and ($spokenNames -join ',') -eq ($expectedNames -join ',') -and
        ($artworkIds -join ',') -eq '4,5,6,9' -and
        $classicSwatches.Count -eq 6 -and $pictureSwatches.Count -eq 4 -and @($pictureSwatches | Where-Object {
            $source = $_.Background.ImageSource
            $_.Background.IsFrozen -and $source.PixelWidth -eq 64 -and $source.PixelHeight -eq 64
        }).Count -eq 4) 'The chooser shows six solid colors and four cached square artwork previews.'
    Invoke-Component $menuSurface 'ApplyTheme' @(9)
    Render-Surface $menuSurface $menuSurface.DesiredSize 'note-menu-dark'
    $nightSwatch = $palette.Children[$selectableThemeIds.IndexOf(9)]
    $nightColors = Invoke-Component $themeBrushes 'CardColors' @($allThemes[9])
    $nightMark = $nightSwatch.Template.FindName('SelectionMark', $nightSwatch)
    Assert-Migration ($menuSurface.Background -eq (Invoke-Component $themeBrushes 'Surface' @($allThemes[9])) -and
        [Windows.Automation.AutomationProperties]::GetItemStatus($nightSwatch) -ceq $currentThemeStatus -and
        $nightMark.Visibility -eq [Windows.Visibility]::Visible -and $nightMark.Stroke -eq $nightColors.Item2) `
        'The dark menu uses the note theme and shows its light checkmark inside the selected swatch.'
    $expectedClassicPalettes = @{
        10 = @([Windows.Media.Color]::FromRgb(237, 245, 234), [Windows.Media.Color]::FromRgb(222, 237, 218))
        11 = @([Windows.Media.Color]::FromRgb(244, 237, 222), [Windows.Media.Color]::FromRgb(235, 225, 204))
        12 = @([Windows.Media.Color]::FromRgb(236, 243, 250), [Windows.Media.Color]::FromRgb(223, 235, 247))
        13 = @([Windows.Media.Color]::FromRgb(250, 240, 244), [Windows.Media.Color]::FromRgb(245, 227, 235))
        14 = @([Windows.Media.Color]::FromRgb(31, 34, 40), [Windows.Media.Color]::FromRgb(39, 43, 51))
        15 = @([Windows.Media.Color]::FromRgb(250, 249, 246), [Windows.Media.Color]::FromRgb(242, 240, 235))
    }
    foreach ($classicId in 10..15) {
        $classicTheme = $allThemes[$classicId]
        $classicSwatch = $palette.Children[$selectableThemeIds.IndexOf($classicId)]
        $classicLogo = Invoke-Component $themeBrushes 'LogoColors' @($classicTheme)
        $logoFill = if ($classicId -eq 14) { [Windows.Media.Color]::FromRgb(255,247,233) } else { $classicSwatch.Background.Color }
        Assert-Migration ($classicTheme.Id -eq $classicId -and
            $classicSwatch.Background.Color -eq $expectedClassicPalettes[$classicId][0] -and
            (Invoke-Component $themeBrushes 'IsDark' @($classicTheme)) -eq ($classicId -eq 14) -and
            $classicLogo.Item1.Color -eq $logoFill) `
            "Solid theme $classicId keeps its ID and a legible logo."
    }
    Invoke-Component $menuSurface 'ApplyTheme' @(14)
    Render-Surface $menuSurface $menuSurface.DesiredSize 'note-menu-ink'
    $inkSwatch = $palette.Children[$selectableThemeIds.IndexOf(14)]
    $inkMark = $inkSwatch.Template.FindName('SelectionMark', $inkSwatch)
    Assert-Migration ($menuSurface.Background.Color -eq $expectedClassicPalettes[14][1] -and
        $inkMark.Visibility -eq 'Visible' -and $inkMark.Stroke.Color.R -ge 220) 'Ink gray keeps the menu dark and the checkmark light.'
    $classicBlue = Invoke-Component $themeBrushes 'Body' @($allThemes[12])
    $documentColors = $assembly.GetType('KimNotes.Windows.Notes.NoteDocumentColors', $true)
    $legacyInkDocument = [Windows.Documents.FlowDocument]::new()
    $legacyInkParagraph = [Windows.Documents.Paragraph]::new()
    $legacyInkDocument.Blocks.Add($legacyInkParagraph)
    $convertInk = [Windows.Media.BrushConverter]::new()
    $legacyClassicRuns = @('#2A3B43', '#433E35', '#303E4A', '#28453F', '#23262B', '#314353', '#294528', '#473F29', '#48313F', '#353A34', '#263A3D', '#303850', '#F5F8FD' | ForEach-Object {
        $legacyRun = [Windows.Documents.Run]::new('Imported ink')
        $legacyRun.Foreground = $convertInk.ConvertFromString($_)
        $legacyInkParagraph.Inlines.Add($legacyRun)
        $legacyRun
    })
    $manualInk = $convertInk.ConvertFromString('#514270')
    $manualInkRun = [Windows.Documents.Run]::new('Custom ink')
    $manualInkRun.Foreground = $manualInk
    $legacyInkParagraph.Inlines.Add($manualInkRun)
    Invoke-Component $documentColors 'RestoreThemeInheritance' @($legacyInkDocument)
    Assert-Migration (@($legacyClassicRuns | Where-Object {
        $_.ReadLocalValue([Windows.Documents.TextElement]::ForegroundProperty) -eq [Windows.DependencyProperty]::UnsetValue
    }).Count -eq $legacyClassicRuns.Count -and $manualInkRun.Foreground -eq $manualInk) `
        'Imported automatic classic ink follows the refreshed theme and custom ink remains explicit.'
    $legacyThemeIds = [ordered]@{ '0' = 10; '1' = 11; '2' = 12; '3' = 13; '7' = 13; '8' = 4 }
    foreach ($entry in $legacyThemeIds.GetEnumerator()) {
        $legacyId = [int]$entry.Key
        $replacement = $allThemes[$entry.Value]
        Invoke-Component $menuSurface 'ApplyTheme' @($legacyId)
        $markedSwatches = @($palette.Children | Where-Object {
            [Windows.Automation.AutomationProperties]::GetItemStatus($_) -ceq $currentThemeStatus
        })
        $replacementBody = Invoke-Component $themeBrushes 'Body' @($replacement)
        Assert-Migration ($markedSwatches.Count -eq 1 -and
            $markedSwatches[0].Background -eq (Invoke-Component $themeBrushes 'Swatch' @($replacement)) -and
            (Invoke-Component $themeBrushes 'Body' @($allThemes[$legacyId])) -eq $replacementBody -and
            (Invoke-Component $themeBrushes 'Surface' @($allThemes[$legacyId])) -eq (Invoke-Component $themeBrushes 'Surface' @($replacement))) `
            "Legacy theme $legacyId uses its available replacement in both the note and chooser."
    }
    $classicColor = $palette.Children[$selectableThemeIds.IndexOf(10)]
    $classicColor.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent, $classicColor))
    $classicMark = $classicColor.Template.FindName('SelectionMark', $classicColor)
    Assert-Migration ($legacy.Content.Background -eq (Invoke-Component $themeBrushes 'Body' @($allThemes[10])) -and
        [Windows.Automation.AutomationProperties]::GetItemStatus($classicColor) -ceq $currentThemeStatus -and
        $classicMark.Visibility -eq [Windows.Visibility]::Visible -and $classicMark.Stroke -eq $classicColor.Foreground -and
        @($palette.Children | Where-Object {
            $_.Template.FindName('SelectionMark', $_).Visibility -eq [Windows.Visibility]::Visible
        }).Count -eq 1) `
        'Choosing a classic color draws one checkmark and reports the selection to assistive tools.'
    $color = $palette.Children[0]
    $color.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent, $color))
    Assert-Migration ([Windows.Automation.AutomationProperties]::GetItemStatus($color) -ceq $currentThemeStatus -and
        $legacy.Content.Background -eq $classicBlue -and
        $color.Template.FindName('SelectionMark', $color).Visibility -eq [Windows.Visibility]::Visible -and
        $classicMark.Visibility -eq [Windows.Visibility]::Hidden -and $menuHost.IsOpen) `
        'Choosing another color moves the checkmark while the menu stays open.'

    $todo = Invoke-Component $todoStore 'Add' @('Migration test todo', $dueTime, $old, 'Legacy text')
    $menuClosedForAction = [Collections.Generic.List[bool]]::new()
    $openedCardThemes = [Collections.Generic.List[object]]::new()
    $desktopCardTheme = $assembly.GetType('KimNotes.Windows.Presentation.DesktopCardTheme', $true)
    Invoke-Component $desktopCardTheme 'Apply' @(1)
    $fakeAction = [Action]({
        $menuClosedForAction.Add(-not $menuHost.IsOpen)
        $openedCardThemes.Add([Windows.Application]::Current.Resources['CardTheme.Surface'])
    }.GetNewClosure())
    $legacy.Content.UpdateLayout()
    $viewportBeforeClose = $legacyEditor.TranslatePoint([Windows.Point]::new(0, 0), $legacy.Content)
    Invoke-Component $legacy 'RunMoreAction' @($fakeAction)
    $legacy.Content.UpdateLayout()
    $viewportAfterMenu = $legacyEditor.TranslatePoint([Windows.Point]::new(0, 0), $legacy.Content)
    Assert-Migration ($menuClosedForAction.Count -eq 1 -and $menuClosedForAction[0] -and $caption.Visibility -eq [Windows.Visibility]::Visible -and
        [Windows.Point]::Subtract($viewportAfterMenu, $viewportBeforeClose).Length -lt 0.001) `
        'A command closes the popup before dispatch and leaves the editor layout unchanged.'
    Assert-Migration (Test-ChromeSelectionSurface $moreButton ([Windows.Media.Brushes]::Transparent)) `
        'Closing the note menu clears its selection tint.'
    Assert-Migration ($openedCardThemes.Count -eq 1 -and $openedCardThemes[0] -eq (Invoke-Component $themeBrushes 'Surface' @($allThemes[2]))) `
        'A command uses its source note theme even when a different palette was last active.'

    $toolbarCalls = [Collections.Generic.List[string]]::new()
    $toolsRequested = [Action]({ $toolbarCalls.Add('tools') }.GetNewClosure())
    $summaryRequested = [Action]({ $toolbarCalls.Add('summary') }.GetNewClosure())
    $todoRequested = [Action]({ $toolbarCalls.Add('todos') }.GetNewClosure())
    $notes.GetType().GetEvent('ToolsRequested', $instanceFlags).GetAddMethod($true).Invoke($notes, @($toolsRequested))
    $notes.GetType().GetEvent('SummaryRequested', $instanceFlags).GetAddMethod($true).Invoke($notes, @($summaryRequested))
    $notes.GetType().GetEvent('TodoRequested', $instanceFlags).GetAddMethod($true).Invoke($notes, @($todoRequested))
    $toolsButton = $legacy.FindName('DesktopToolsButton')
    $toolsButton.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent, $toolsButton))
    $contentStart = $legacyEditor.Document.ContentStart
    $legacyEditor.Selection.Select($contentStart, $contentStart)
    $todoButton = $legacy.FindName('TodoButton')
    $todoButton.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent, $todoButton))
    Assert-Migration (($toolbarCalls -join ',') -eq 'tools,todos') 'The bottom buttons open Desktop Tools and open Todos when the note selection is empty.'
    $tipOpening = [Windows.Controls.ToolTipEventArgs].GetConstructor($instanceFlags, $null, [type[]]@([bool]), $null)
    $fallbackTip = $tipOpening.Invoke(@($true))
    $toolsButton.RaiseEvent($fallbackTip)
    Assert-Migration (-not $fallbackTip.Handled) 'The desktop tools tooltip is available when the hover popup is unavailable.'
    $toolsAvailable = $notes.GetType().GetProperty('ToolsAvailable', $instanceFlags)
    $toolsAvailable.SetValue($notes, [Func[bool]]{ return $true })
    $popupTip = $tipOpening.Invoke(@($true))
    $toolsButton.RaiseEvent($popupTip)
    Assert-Migration $popupTip.Handled 'The desktop tools tooltip is suppressed before the hover popup opens.'
    $toolsButton.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent, $toolsButton))
    $toolsPopup = Invoke-Component $legacy 'GetToolsPopup'
    # This fixture renders notes without showing a native window.
    Invoke-Component ($legacy.GetType()) 'SetPopupButtonSelected' @($toolsButton, $true)
    $toolsAccent = $legacy.Resources['NoteIconHoverBrush']
    Assert-Migration (Test-ChromeSelectionSurface $toolsButton $toolsAccent) `
        'The Desktop Tools button uses the same themed selection tint.'
    Invoke-Component ($legacy.GetType()) 'SetPopupButtonSelected' @($toolsButton, $false)
    Assert-Migration (Test-ChromeSelectionSurface $toolsButton ([Windows.Media.Brushes]::Transparent)) `
        'The Desktop Tools button returns to its idle appearance.'
    $toolsPopup.Child.Measure([Windows.Size]::new(160, 100))
    Render-Surface $toolsPopup.Child $toolsPopup.Child.DesiredSize 'tools-popup'
    $toolTiles = @(Find-Visuals $toolsPopup.Child ([Windows.Controls.Button]))
    $toolSurface = $toolsPopup.Child.Children[1]
    Assert-Migration ($toolsPopup.PlacementTarget -eq $toolsButton -and $toolTiles.Count -eq 2 -and
        $toolSurface.ActualWidth -eq 126 -and $toolSurface.ActualHeight -eq 72 -and
        [Windows.Automation.AutomationProperties]::GetName($toolTiles[0]) -eq '工作总结' -and
        [Windows.Automation.AutomationProperties]::GetName($toolTiles[1]) -eq '文件互传' -and
        ($toolbarCalls -join ',') -eq 'tools,todos') 'The toolbar has two anchored tiles (Work Summary and File Transfer) without firing actions prematurely.'
    $toolTiles[0].RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent, $toolTiles[0]))
    $toolTiles[1].RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent, $toolTiles[1]))
    Assert-Migration (($toolbarCalls -join ',') -eq 'tools,todos,summary,tools') 'The toolbox tiles run the Work Summary and File Transfer entry points.'
    $translateTip = $legacy.FindName('TranslateButton').ToolTip
    $translateTip.ApplyTemplate() | Out-Null
    $tooltipSurface = $translateTip.Template.FindName('TipSurface', $translateTip)
    $tooltipPlacement = $translateTip.CustomPopupPlacementCallback.Invoke([Windows.Size]::new(40, 24),
        [Windows.Size]::new(26, 26), [Windows.Point]::new(0, 0))
    Assert-Migration ($translateTip.Content -eq '翻译' -and $tooltipSurface.CornerRadius.TopLeft -eq 6 -and
        $tooltipPlacement[0].Point -eq [Windows.Point]::new(-7, 30) -and $tooltipPlacement[1].Point.Y -lt 0) `
        'The rounded translation tooltip is centered below the control and can flip above it.'

    $legacyEditor.Selection.Select($legacyEditor.Document.ContentStart, $legacyEditor.Document.ContentEnd)
    $selection = Invoke-Component $legacy 'GetTodoSelection'
    Assert-Migration ($selection -eq $legacyEditor.Selection.Text -and $selection.Contains('Legacy text')) 'The add-todo branch takes the actual note selection.'
    $legacyEditor.Selection.Select($contentStart, $contentStart)

    $todoWindow = New-Component 'KimNotes.Windows.Todos.TodoWindow' @($null)
    $noRepeat = [Enum]::ToObject($assembly.GetType('KimNotes.utils.RepeatRule', $true), 0)
    $todoEditor = New-Component 'KimNotes.Windows.Todos.TodoEditor' @('Example', $null, $noRepeat, $false, $false)
    $null = $legacy.SaveCurrentNoteSafe()
    $peachNote = Join-Path $directoryPath 'peach.rtf'
    [IO.File]::WriteAllText($peachNote, '{\rtf1\ansi Peach note\par Preview from the peach note\par}', [Text.Encoding]::ASCII)
    $peachYear = [DateTime]::Today.Year - 1
    $peachCreated = [DateTime]::new($peachYear, 2, 3, 8, 5, 0, [DateTimeKind]::Local)
    $peachModified = [DateTime]::new($peachYear, 4, 5, 17, 46, 0, [DateTimeKind]::Local)
    $peachMetadata = '{"ThemeId":1,"CreatedAtUtc":"' + $peachCreated.ToUniversalTime().ToString('o') + '"}'
    [IO.File]::WriteAllText($peachNote + '.meta.json', $peachMetadata)
    [IO.File]::SetLastWriteTime($peachNote, $peachModified)
    $longNote = Join-Path $directoryPath 'catalog-preview.rtf'
    $longParagraph = ('One long paragraph that needs wrapping at the width of a default note catalog card. ' * 3).Trim()
    [IO.File]::WriteAllText($longNote, ('{\rtf1\ansi Catalog preview fixture\par ' + $longParagraph +
        '\par A separate body paragraph\par A third body paragraph\par A fourth body paragraph\par}'), [Text.Encoding]::ASCII)
    Wait-CatalogTask (Invoke-Component $catalog 'Reload')
    Render-Window $catalog 'catalog'
    $catalogType = $catalog.GetType()
    $catalogSearch = $catalogType.GetField('search', $instanceFlags).GetValue($catalog)
    $catalogSearchTask = $catalogType.GetField('searchTask', $instanceFlags)
    $catalogCount = $catalogType.GetField('entryCount', $instanceFlags).GetValue($catalog)
    $catalogResults = $catalogType.GetField('results', $instanceFlags).GetValue($catalog)
    $catalogSearchPill = $catalogSearch.Parent.Parent.Parent
    Assert-Migration ($catalogSearchPill.BorderThickness -eq [Windows.Thickness]::new(1) -and
        $catalogSearchPill.BorderBrush -eq $app.Resources['CardTheme.SearchBorder'] -and
        $catalogSearchPill.Background -eq $app.Resources['CardTheme.SearchSurface'] -and
        $catalogSearchPill.Background.Color -ne $catalogSearchPill.BorderBrush.Color -and
        $catalogCount.Parent -eq $catalogSearchPill.Child -and $catalogSearch.BorderThickness -eq [Windows.Thickness]::new(0) -and
        $null -eq $catalogSearch.FocusVisualStyle) 'Catalog search keeps its theme outline and count inside the field without a focus border.'
    $peachIndex = $catalogResults.Items.IndexOf(($catalogResults.Items | Where-Object Path -eq $peachNote))
    $otherDirectory = [IO.Directory]::CreateDirectory((Join-Path $testDirectory 'archive-notes')).FullName
    $otherPeach = Join-Path $otherDirectory 'peach.rtf'
    [IO.File]::WriteAllText($otherPeach, [IO.File]::ReadAllText($peachNote).Replace('Peach note', 'Other note'))
    [IO.File]::SetLastWriteTimeUtc($otherPeach, [IO.File]::GetLastWriteTimeUtc($peachNote))
    $previewIndex = Invoke-Component ($assembly.GetType('KimNotes.utils.NoteIndex', $true)) 'Load'
    $otherEntry = Read-CatalogEntry $catalog $previewIndex $otherPeach
    Assert-Migration ($otherEntry.Name -ceq 'Other note') 'Same-name notes in different folders have independent cached previews.'
    $orphan = Join-Path $otherDirectory 'unlisted.rtf'
    [IO.File]::Copy($peachNote, $orphan + '.bak')
    Assert-Migration ($null -eq (Read-CatalogEntry $catalog $previewIndex $orphan) -and -not (Test-Path -LiteralPath $orphan)) 'A note removed during a catalog refresh is skipped even if a backup survives.'
    [IO.File]::WriteAllText($orphan, 'damaged fixture')
    $fallbackEntry = Read-CatalogEntry $catalog $previewIndex $orphan
    Assert-Migration ($fallbackEntry.Name -ceq 'Peach note' -and [IO.File]::ReadAllText($orphan) -eq 'damaged fixture') 'Catalog previews can read a backup without overwriting the original note.'
    $peachContainer = $catalogResults.ItemContainerGenerator.ContainerFromIndex($peachIndex)
    $peachPresenter = [Windows.Media.VisualTreeHelper]::GetChild($peachContainer, 0)
    $peachCard = [Windows.Media.VisualTreeHelper]::GetChild($peachPresenter, 0)
    $tipEvent = [Windows.Controls.ToolTipEventArgs].GetConstructor($instanceFlags, $null, [type[]]@([bool]), $null)
    Assert-Migration ($peachContainer.ToolTip -is [string]) 'An unhovered card has not allocated its tooltip visual.'
    $peachContainer.RaiseEvent($tipEvent.Invoke(@($true)))
    $peachTip = $peachContainer.ToolTip
    $peachTip.ApplyTemplate() | Out-Null
    $peachTipSurface = $peachTip.Template.FindName('TipSurface', $peachTip)
    $peachDate = $peachCard.Child.Children[0].Children[0].Children[0]
    Assert-Migration ($peachTip.Content -is [Windows.Controls.Grid] -and $peachTip.Content.Children.Count -eq 4 -and
        ($peachTip.Content.Children.Text -join '|') -ceq "创建时间|${peachYear}年2月3日 08:05|更新时间|${peachYear}年4月5日 17:46" -and
        $peachDate.Text -ceq $peachModified.ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture) -and
        $peachTipSurface.Background -eq (Invoke-Component $themeBrushes 'Surface' @($allThemes[1])) -and
        $peachTipSurface.CornerRadius.TopLeft -gt 0 -and [Windows.Controls.ToolTipService]::GetInitialShowDelay($peachContainer) -eq 400) `
        'The catalog card shows its modified date and a rounded themed tooltip with only creation and modification times.'
    Assert-Migration (($otherEntry.TimeTip.Content.Children.Text -join '|') -ceq
        "创建时间|未记录|更新时间|${peachYear}年4月5日 17:46") 'A note with an unknown original date does not invent a creation time.'
    if ($PreviewDirectory) {
        $peachTip.Measure([Windows.Size]::new([double]::PositiveInfinity, [double]::PositiveInfinity))
        Render-Surface $peachTip $peachTip.DesiredSize 'note-catalog-time-tooltip'
    }
    $peachContainer.RaiseEvent($tipEvent.Invoke(@($false)))
    Assert-Migration ($peachContainer.ToolTip -is [string]) 'The previous card tooltip is released before the row is recycled.'
    $cardTitle = $peachCard.Child.Children[0].Children[1]
    Assert-Migration ($cardTitle.FontWeight -eq [Windows.FontWeights]::Normal -and $cardTitle.FontSize -eq 13) `
        'The first line of a note card uses regular weight at its existing size.'
    $shortPreviewHeight = $peachCard.Child.Children[1].ActualHeight
    $peachFill = $peachCard.Background
    $catalogResults.SelectedIndex = $peachIndex
    $catalog.Content.UpdateLayout()
    Assert-Migration ($cardTitle.FontWeight -eq [Windows.FontWeights]::Normal) 'Selecting a note card keeps its first line at regular weight.'
    Assert-Migration ($peachFill -eq (Invoke-Component $themeBrushes 'Body' @($allThemes[1])) -and
        $peachCard.Background -eq (Invoke-Component $themeBrushes 'SelectedBody' @($allThemes[1])) -and
        $peachCard.Background -ne $peachFill) 'Selecting a peach note uses its own selected palette.'
    $catalogHover = @($peachCard.Style.Triggers | Where-Object {
        $_ -is [Windows.Trigger] -and $_.Property -eq [Windows.UIElement]::IsMouseOverProperty -and $_.Value -eq $true
    })
    Assert-Migration ($catalogHover.Count -eq 1 -and $catalogHover[0].Setters[0].Property -eq [Windows.Controls.Border]::BackgroundProperty -and
        $catalogHover[0].Setters[0].Value.Path.Path -eq 'SelectedFill') 'Hover uses the same deeper shade of the note theme without clicking.'
    $catalogResults.SelectedIndex = if ($peachIndex -eq 0) { 1 } else { 0 }
    $catalogMenuField = $catalogType.GetField('openMenu', $instanceFlags)
    try {
        $handled = Invoke-CardRightClick $cardTitle
        $popup = $catalogMenuField.GetValue($catalog)
        $entry = $peachCard.DataContext
        Assert-Migration ($handled -and $popup.IsOpen -and $catalogResults.SelectedItem -eq $entry -and
            $popup.PlacementTarget -eq $peachCard.Child.Children[0].Children[0].Children[1] -and
            $popup.Items[0].Command -eq $entry.OpenAction -and $popup.Items[1].Command -eq $entry.HistoryAction -and
            $popup.Items[2].Command -eq $entry.DeleteAction) 'Right-clicking a different note opens its own ellipsis menu with its commands.'
    } finally { Invoke-Component $catalog 'DismissMenu' }
    Assert-Migration (-not (Invoke-CardRightClick $catalogResults)) 'Right-clicking empty catalog space does not trigger a note menu.'
    $catalogSearch.Text = 'does not exist'
    Wait-CatalogSearch
    Assert-Migration ($catalogResults.Items.Count -eq 0 -and $catalogCount.Text -eq '0 条便签') `
        'The search pill shows the number of matched notes.'
    $catalogSearch.Text = 'edited'
    Wait-CatalogSearch
    $catalogResults.SelectedIndex = 0
    Render-Window $catalog 'catalog-selected'
    $catalogItem = $catalogResults.ItemContainerGenerator.ContainerFromIndex(0)
    $catalogPresenter = [Windows.Media.VisualTreeHelper]::GetChild($catalogItem, 0)
    $catalogCard = [Windows.Media.VisualTreeHelper]::GetChild($catalogPresenter, 0)
    Assert-Migration ($catalogResults.SelectedItem.Fill -eq (Invoke-Component $themeBrushes 'Body' @($allThemes[2])) -and
        $catalogCard.Background -eq (Invoke-Component $themeBrushes 'SelectedBody' @($allThemes[2]))) `
        'A saved legacy theme selects the classic light-blue catalog card.'
    $catalogDate = $catalogCard.Child.Children[0].Children[0].Children[0]
    $catalogMore = $catalogCard.Child.Children[0].Children[0].Children[1]
    Assert-Migration ($catalogDate.Text -match '^\d{4}-\d{2}-\d{2}$' -and
        $catalogDate.Visibility -eq [Windows.Visibility]::Collapsed -and $catalogMore.Visibility -eq [Windows.Visibility]::Visible) `
        'A selected card swaps its date for a single ellipsis control.'
    $catalogEntry = $catalogResults.SelectedItem
    $catalogMenuType = $assembly.GetType('KimNotes.Windows.Notes.NoteCatalogMenu', $true)
    try {
        $catalogMore.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent, $catalogMore))
        $catalogMenu = $catalogMenuField.GetValue($catalog)
        Assert-Migration ($catalogMenu.IsOpen -and $catalogMenu.Items.Count -eq 3 -and
            @($catalogMenu.Items | Where-Object { $_ -is [Windows.Controls.MenuItem] -and $_.MinHeight -eq 26 }).Count -eq 3 -and
            -not $catalogMenu.StaysOpen -and $catalogMenu.PlacementTarget -eq $catalogMore -and
            $catalogMenu.Items[0].Command -eq $catalogEntry.OpenAction) 'After filtering, the ellipsis opens the three compact actions for the current note and dismisses outside the anchor.'
    } finally { Invoke-Component $catalog 'DismissMenu' }
    $globalMenuSurface = [Windows.Application]::Current.Resources['TraySurface']
    foreach ($menuThemeId in 10, 9) {
        $menuTheme = $allThemes[$menuThemeId]
        $themedMenu = Invoke-Component $catalogMenuType 'Create' @($catalogMore, $menuTheme, $catalogEntry.OpenAction, $catalogEntry.HistoryAction, $catalogEntry.DeleteAction)
        $menuHover = $themedMenu.Items[0].FindResource('TrayHover')
        $menuColors = Invoke-Component $themeBrushes 'CardColors' @($menuTheme)
        $menuTriggers = @($themedMenu.Items[0].Style.Triggers | Where-Object {
            $_.Property -in [Windows.Controls.MenuItem]::IsHighlightedProperty, [Windows.UIElement]::IsKeyboardFocusedProperty
        })
        $deleteCaption = $themedMenu.Items[2].Header.Children[1]
        Assert-Migration ($themedMenu.Items[0].FindResource('TraySurface') -eq (Invoke-Component $themeBrushes 'Surface' @($menuTheme)) -and
            $themedMenu.Items[0].Foreground -eq $menuColors.Item2 -and $menuHover.Color -eq $menuColors.Item4.Color -and
            $menuHover.Opacity -eq 1 -and $menuHover.Color.A -eq 255 -and $menuTriggers.Count -eq 2 -and
            $deleteCaption.Foreground -eq $themedMenu.Resources['CardTheme.Danger'] -and
            [Windows.Application]::Current.Resources['TraySurface'] -eq $globalMenuSurface) `
            'The catalog popup uses the source note palette for its surface, pointer and keyboard highlight, and destructive action.'
        $deleteEntry = $themedMenu.Items[2]
        $deleteGlyph = $deleteEntry.Header.Children[0].Child
        $highlight = [Windows.Controls.MenuItem].GetMethod('set_IsHighlighted', [Reflection.BindingFlags]'Instance,NonPublic')
        $highlight.Invoke($deleteEntry, @($true))
        Assert-Migration ($deleteEntry.Background -eq $menuHover -and
            $deleteCaption.Foreground -eq $themedMenu.Resources['CardTheme.PrimaryInk'] -and
            $deleteGlyph.Stroke -eq $deleteCaption.Foreground) 'The highlighted delete glyph and caption use the same contrasting ink.'
        $highlight.Invoke($deleteEntry, @($false))
        Assert-Migration ($deleteGlyph.Stroke -eq $themedMenu.Resources['CardTheme.Danger']) 'The delete glyph returns to its warning color.'
    }
    $catalogSearch.Text = 'Catalog preview fixture'
    Wait-CatalogSearch
    Render-Window $catalog 'catalog-four-lines'
    $longContainer = $catalogResults.ItemContainerGenerator.ContainerFromIndex(0)
    $longPresenter = [Windows.Media.VisualTreeHelper]::GetChild($longContainer, 0)
    $longCard = [Windows.Media.VisualTreeHelper]::GetChild($longPresenter, 0)
    $longPreview = $longCard.Child.Children[1]
    Assert-Migration ($longPreview.Text -match '\r?\nA separate body paragraph' -and
        $longPreview.TextWrapping -eq [Windows.TextWrapping]::Wrap -and
        $longPreview.TextTrimming -eq [Windows.TextTrimming]::CharacterEllipsis -and
        [Math]::Abs($shortPreviewHeight - $longPreview.LineHeight) -lt 1 -and
        [Math]::Abs($longPreview.ActualHeight - 3 * $longPreview.LineHeight) -lt 1) `
        'Note previews keep paragraph breaks, fit short bodies to one line, and cap long bodies at three rendered lines.'

    $versionEntry = $catalogResults.Items[0]
    Assert-Migration $versionEntry.CanShowHistory 'An accessible local note allows history outside private mode.'
    Invoke-Component $catalog 'ShowVersions' @($versionEntry)
    $history = $catalogType.GetField('history', $instanceFlags).GetValue($catalog)
    $historyType = $history.GetType()
    $versions = $historyType.GetField('versions', $instanceFlags).GetValue($history)
    $versionPreview = $historyType.GetField('preview', $instanceFlags).GetValue($history)
    $versionSurface = $historyType.GetField('previewSurface', $instanceFlags).GetValue($history)
    $versionRow = $historyType.GetNestedType('VersionRow', [Reflection.BindingFlags]::NonPublic).GetConstructors($instanceFlags)[0]
    $current = [Newtonsoft.Json.Linq.JObject]::Parse('{"revision":2,"document":{"text":"Short version"}}')
    $earlier = [Newtonsoft.Json.Linq.JObject]::Parse('{"revision":1,"document":{"text":"Line 1\nLine 2\nLine 3\nLine 4\nLine 5\nLine 6\nLine 7\nLine 8"}}')
    $historyType.GetField('latest', $instanceFlags).SetValue($history, $current)
    $null = $versions.Items.Add($versionRow.Invoke(@($current, $true)))
    $null = $versions.Items.Add($versionRow.Invoke(@($earlier, $false)))
    $versions.SelectedIndex = 0
    Render-Window $catalog 'history-short'
    $shortVersionHeight = $versionSurface.ActualHeight
    $versions.SelectedIndex = 1
    Render-Window $catalog 'history-overflow'
    $back = $historyType.GetField('back', $instanceFlags).GetValue($history)
    $restore = $historyType.GetField('restore', $instanceFlags).GetValue($history)
    $versionScroll = $versionPreview.Template.FindName('PART_ContentHost', $versionPreview)
    Assert-Migration ($catalog.Width -eq 316 -and $catalog.Height -eq 420 -and $catalog.Title -eq '历史版本' -and
        $versionSurface.ActualHeight -eq $shortVersionHeight -and $versionPreview.ActualHeight -eq 4 * $versionPreview.Document.LineHeight -and
        $versionScroll.ScrollableHeight -gt 0 -and $versionScroll.ComputedVerticalScrollBarVisibility -eq [Windows.Visibility]::Collapsed -and
        [Math]::Abs($back.ActualWidth - $restore.ActualWidth) -le 1 -and $back.ActualHeight -eq $restore.ActualHeight) `
        'History keeps the default card size, a fixed four-line preview without a visible scrollbar, and equal footer buttons.'
    $wheel = [Windows.Input.MouseWheelEventArgs]::new([Windows.Input.Mouse]::PrimaryDevice, 0, -120)
    $wheel.RoutedEvent = [Windows.Input.Mouse]::MouseWheelEvent
    $versionScroll.RaiseEvent($wheel)
    $versionScroll.UpdateLayout()
    Assert-Migration ($wheel.Handled -and $versionScroll.VerticalOffset -gt 0) 'The history preview can still be scrolled using the mouse wheel.'
    Invoke-Component $catalog 'CloseVersions'

    Render-Window $settings 'settings'
    $settingsType = $settings.GetType()
    $settingsFooter = $settingsType.GetField('footer', $instanceFlags).GetValue($settings)
    $settingsNav = $settingsType.GetField('nav', $instanceFlags).GetValue($settings)
    $accountNav = $settingsNav['account']
    $sidebar = $settingsType.GetField('settingsSurface', $instanceFlags).GetValue($settings).Children[0].Children[0]
    $avatarEntry = $accountNav.Content
    $avatarCenter = $avatarEntry.TranslatePoint([Windows.Point]::new($avatarEntry.ActualWidth / 2, 0), $sidebar)
    $guestLogo = $avatarEntry.Children[0].Child
    $guestBadge = $avatarEntry.Children[2]
    $badgeBottomRight = $guestBadge.TranslatePoint([Windows.Point]::new($guestBadge.ActualWidth, $guestBadge.ActualHeight), $accountNav)
    Assert-Migration ($avatarEntry.ActualWidth -eq 52 -and [Math]::Abs($avatarCenter.X - $sidebar.ActualWidth / 2) -le 1 -and
        $guestLogo.IsMonochrome -and [Windows.Automation.AutomationProperties]::GetName($accountNav) -eq '登录账号' -and
        [Windows.Automation.AutomationProperties]::GetItemStatus($accountNav) -eq '未登录' -and $guestBadge.Visibility -eq 'Visible' -and
        $badgeBottomRight.X -le $accountNav.ActualWidth -and $badgeBottomRight.Y -le $accountNav.ActualHeight -and
        @(Find-Visuals $avatarEntry ([Windows.Controls.TextBlock])).Count -eq 0) 'The signed-out avatar is centered and displays a login badge inside its clickable area.'
    $navigationRows = @($accountNav.Parent.Children | Select-Object -Skip 1)
    $navigationNames = @($navigationRows | ForEach-Object { [Windows.Automation.AutomationProperties]::GetName($_) })
    $groupEnds = @($navigationRows | Where-Object { $_.Margin.Bottom -gt 0 } | ForEach-Object {
        [Windows.Automation.AutomationProperties]::GetName($_)
    })
    Assert-Migration (($navigationNames -join ',') -eq '常规,快捷键,便签样式,保存位置,通知中心,更新记录,关于' -and
        ($groupEnds -join ',') -eq '保存位置') 'Settings places preferences before announcements, release notes, and About.'
    $settingOptions = @(Find-Visuals $settings.Content ([Windows.Controls.CheckBox]))
    $settingLabels = @($settingOptions | ForEach-Object { [Windows.Automation.AutomationProperties]::GetName($_) })
    $edgeKeys = @('NoteEdgeDockKey', 'TodoEdgeDockKey' | ForEach-Object {
        $config.GetField($_, $staticFlags).GetRawConstantValue()
    })
    Assert-Migration ($settings.Width -eq 750 -and $settings.Height -eq 530 -and $settingsFooter.Height -eq 52 -and
        $settingsFooter.Visibility -eq 'Visible' -and ($settingLabels -join ',') -eq '开机启动,显示任务栏图标,无痕模式,便签贴边,待办贴边,弹窗,铃声' -and
        @($settingOptions | Where-Object {
            $box = $_.Template.FindName('Box', $_)
            $edge = $_.Template.FindName('BoxEdge', $_)
            $tick = $_.Template.FindName('Tick', $_)
            $name = [Windows.Automation.AutomationProperties]::GetName($_)
            $label = Find-Visuals $_.Content ([Windows.Controls.TextBlock]) | Where-Object Text -eq $name | Select-Object -First 1
            $fill = if ($_.IsChecked) { $app.Resources['SettingsTheme.CheckFill'] } else { [Windows.Media.Brushes]::Transparent }
            $box.CornerRadius -eq [Windows.CornerRadius]::new(4) -and $box.Width -eq 16 -and $box.Height -eq 16 -and
                $box.Background.Color -eq $fill.Color -and ($edge.Visibility -eq 'Hidden') -eq $_.IsChecked -and
                $edge.BorderBrush -eq $app.Resources['SettingsTheme.Muted'] -and $tick.Stroke.Color -eq [Windows.Media.Colors]::White -and
                $_.FocusVisualStyle -eq $settings.FindResource('Settings.FormatFocus') -and
                $box.TranslatePoint([Windows.Point]::new($box.Width, 0), $_).X -lt $label.TranslatePoint([Windows.Point]::new(0, 0), $_).X -and
                ($tick.Visibility -eq 'Visible') -eq $_.IsChecked -and $_.ActualWidth -gt $box.Width
        }).Count -eq $settingOptions.Count) 'General checkboxes use solid theme fills and aligned, clickable labels.'
    $boxPositions = @($settingOptions | ForEach-Object {
        $_.Template.FindName('Box', $_).TranslatePoint([Windows.Point]::new(0, 0), $settings.Content)
    })
    $generalPage = $settingsType.GetField('pages', $instanceFlags).GetValue($settings)['general']
    $generalGroups = @($generalPage.Children | Where-Object { $_ -is [Windows.Controls.Border] })
    Assert-Migration ($generalGroups.Count -eq 2 -and @(Find-Visuals $generalGroups[0] ([Windows.Controls.CheckBox])).Count -eq 5 -and
        @(Find-Visuals $generalGroups[1] ([Windows.Controls.CheckBox])).Count -eq 2 -and
        @($boxPositions[0..4] | ForEach-Object X | Select-Object -Unique).Count -eq 1 -and
        $boxPositions[5].Y -eq $boxPositions[6].Y) `
        'General preferences and reminder channels have separate groups with aligned checkboxes.'

    # Verify new Todo default reminder dropdown, custom minutes validation, and default priority controls.
    $todoReminderBtn = $settingsType.GetField('todoReminderButton', $instanceFlags).GetValue($settings)
    $todoReminderMenu = $settingsType.GetField('todoReminderMenu', $instanceFlags).GetValue($settings)
    $todoCustomWrap = $settingsType.GetField('todoCustomReminderWrap', $instanceFlags).GetValue($settings)
    $todoCustomInput = $settingsType.GetField('todoCustomReminderInput', $instanceFlags).GetValue($settings)
    $todoPriorityGrid = $settingsType.GetField('todoDefaultPriority', $instanceFlags).GetValue($settings)
    $saveSettingsBtn = $settingsType.GetField('saveButton', $instanceFlags).GetValue($settings)
    $menuLabels = @($todoReminderMenu.Items | ForEach-Object { [Windows.Automation.AutomationProperties]::GetName($_) })
    $priorityLabels = @($todoPriorityGrid.Children | ForEach-Object { $_.Content })
    $initialGeneralDraft = Invoke-Component $settings 'ReadDraft'
    Assert-Migration (($menuLabels -join ',') -ceq '5 分钟后,15 分钟后,30 分钟后,自定义,不提醒' -and
        ($priorityLabels -join ',') -ceq '普通,重要,紧急' -and
        $initialGeneralDraft['todoDefaultReminder'] -eq '15' -and
        $initialGeneralDraft['todoDefaultPriority'] -eq 'normal' -and
        $todoCustomWrap.Visibility -eq 'Collapsed') `
        'Todo defaults use exact 5-item order, factory default 15 minutes + Normal, and hide custom input until selected.'
    Invoke-Component $settings 'SelectTodoReminder' @('custom', $false)
    Assert-Migration ($todoCustomWrap.Visibility -eq 'Visible' -and
        (Invoke-Component $settings 'ReadDraft')['todoDefaultReminder'] -eq 'custom:45' -and $saveSettingsBtn.IsEnabled) `
        'Selecting custom default reminder reveals the custom minutes box with 45 minutes preset.'
    foreach ($invalidMin in '0', '181', 'abc') {
        $todoCustomInput.Text = $invalidMin
        Assert-Migration (-not $saveSettingsBtn.IsEnabled) "Out-of-range custom reminder '$invalidMin' disables saving."
    }
    $todoCustomInput.Text = '45'
    ($todoPriorityGrid.Children | Where-Object Tag -eq 'urgent').IsChecked = $true
    Assert-Migration ($saveSettingsBtn.IsEnabled -and (Invoke-Component $settings 'ReadDraft')['todoDefaultPriority'] -eq 'urgent') `
        'Valid custom minutes (45) and Urgent priority enable saving.'
    Invoke-Component $settings 'StageDefaults'
    $stagedGeneralDraft = Invoke-Component $settings 'ReadDraft'
    Assert-Migration ($stagedGeneralDraft['todoDefaultReminder'] -eq '15' -and $stagedGeneralDraft['todoDefaultPriority'] -eq 'normal' -and
        $todoCustomWrap.Visibility -eq 'Collapsed') 'Resetting General defaults restores 15 minutes and Normal priority.'
    Invoke-Component $settings 'UndoDefaults'
    $revertedGeneralDraft = Invoke-Component $settings 'ReadDraft'
    Assert-Migration ($revertedGeneralDraft['todoDefaultReminder'] -eq 'custom:45' -and $revertedGeneralDraft['todoDefaultPriority'] -eq 'urgent' -and
        $todoCustomWrap.Visibility -eq 'Visible') 'Undoing General reset restores previous custom reminder and Urgent priority.'
    Invoke-Component $settings 'StageDefaults'
    $settingsType.GetField('beforeReset', $instanceFlags).GetValue($settings).Remove('general') | Out-Null
    Invoke-Component $settings 'RefreshDraft'
    $edgeDraft = Invoke-Component $settings 'ReadDraft'
    Assert-Migration ($settingOptions[3].IsChecked -and $settingOptions[4].IsChecked -and
        $edgeDraft[$edgeKeys[0]] -eq 'True' -and $edgeDraft[$edgeKeys[1]] -eq 'True') `
        'Note and todo edge docking are checked by default.'
    $privacyOption = $settingOptions[2]
    $privacyBefore = $privacyOption.IsChecked
    $privacyOption.IsChecked = $false
    $settings.Content.UpdateLayout()
    $privacyHeight = $privacyOption.ActualHeight
    $privacyOption.IsChecked = $true
    Render-Window $settings 'settings-private-status'
    $hint = $settingsType.GetField('privacyHint', $instanceFlags).GetValue($settings)
    $hintPos = $hint.TranslatePoint([Windows.Point]::new(0, 0), $privacyOption)
    Assert-Migration ($hint.Visibility -eq 'Visible' -and $hintPos.X -gt $privacyOption.ActualWidth / 2 -and
        $privacyHeight -eq $privacyOption.ActualHeight) 'Private mode shows sync status on the right without shifting surrounding rows.'
    $privacyOption.IsChecked = $privacyBefore
    $withSound = $settingsType.GetField('reminder', $instanceFlags).GetValue($settings)
    $withPopup = $settingsType.GetField('reminderPopup', $instanceFlags).GetValue($settings)
    $withPopup.IsChecked = $true
    $withSound.IsChecked = $false
    Assert-Migration ((Invoke-Component $settings 'ReadDraft')['remindMode'] -eq '0' -and -not $withPopup.IsEnabled -and $withSound.IsEnabled) `
        'Popup-only reminders keep the popup checked while sound is available to enable.'
    $withSound.IsChecked = $true
    Assert-Migration ($withPopup.IsEnabled -and $withSound.IsEnabled -and (Invoke-Component $settings 'ReadDraft')['remindMode'] -eq '1') `
        'With both channels checked either one can be turned off.'
    $withPopup.IsChecked = $false
    $soundOnly = Invoke-Component $settings 'ReadDraft'
    Assert-Migration ($withPopup.IsEnabled -and -not $withSound.IsEnabled -and $soundOnly['reminderPopup'] -eq 'False' -and $soundOnly['remindMode'] -eq '1') `
        'Sound-only reminders keep sound checked and persist popup independently.'
    $withPopup.IsChecked = $true
    $settingsScroll = $settingsType.GetField('scroll', $instanceFlags).GetValue($settings)
    $pageActions = $settingsType.GetField('pageActions', $instanceFlags).GetValue($settings)
    $sectionTitle = $settingsType.GetField('sectionTitle', $instanceFlags).GetValue($settings)
    $sectionDivider = $settingsType.GetField('sectionDivider', $instanceFlags).GetValue($settings)
    $sections = [ordered]@{
        general = '应用行为'; format = '预览'; keys = '常用'; paths = '本地目录'
        account = '账号与同步'; notify = '通知'; changelog = '版本迭代'; about = '关于'
    }
    $firstHeading = $null
    $defaultSettingsSize = [Windows.Size]::new($settings.Width, $settings.Height)
    $compactSettingsSize = [Windows.Size]::new($settings.MinWidth, $settings.MinHeight)
    foreach ($size in $defaultSettingsSize, $compactSettingsSize) {
        $settings.Width = $size.Width
        $settings.Height = $size.Height
        foreach ($section in $sections.GetEnumerator()) {
            $page = $section.Key
            Invoke-Component $settings 'SelectPage' @($page)
            Render-Window $settings ("settings-section-" + $page + "-" + $size.Width)
            $pageName = [Windows.Automation.AutomationProperties]::GetName($settingsScroll)
            $headings = if ($sectionTitle.Text) { @($sectionTitle | Where-Object Text -eq $section.Value) }
                else { @(Find-Visuals $settingsScroll.Content ([Windows.Controls.TextBlock]) | Where-Object Text -eq $section.Value) }
            if (!$pageName -or @($headings).Count -ne 1 -or
                @(Find-Visuals $settingsScroll.Content ([Windows.Controls.TextBlock]) | Where-Object Text -eq $pageName).Count -gt 0 -or
                $pageActions.Visibility -ne 'Collapsed') { throw "Missing or duplicate section heading on '$page'." }
            $position = @($headings)[0].TranslatePoint([Windows.Point]::new(0, 0), $settings.Content)
            if ($null -eq $firstHeading) { $firstHeading = $position }
            if ([Math]::Abs($position.X - $firstHeading.X) -gt 1 -or [Math]::Abs($position.Y - $firstHeading.Y) -gt 1) {
                throw "Section heading on '$page' starts at $position instead of $firstHeading."
            }
            if ($page -eq 'general') {
                Assert-Migration ($settingsScroll.ScrollableHeight -le 1) `
                    "General page fits without vertical scrolling at settings size $($size.Width)x$($size.Height)."
                $descriptionEdges = [Collections.Generic.List[double]]::new()
                foreach ($option in $settingOptions[0..4]) {
                    $label, $description = $option.Content.Children
                    $labelEnd = $label.TranslatePoint([Windows.Point]::new($label.ActualWidth, 0), $settingsScroll).X
                    $descriptionStart = $description.TranslatePoint([Windows.Point]::new(0, 0), $settingsScroll).X
                    Assert-Migration ($description.ActualWidth -gt 0 -and $descriptionStart -gt $labelEnd -and
                        $description.Foreground -eq $app.Resources['SettingsTheme.Muted'] -and
                        $description.Text -eq [Windows.Automation.AutomationProperties]::GetHelpText($option)) `
                        'An application behavior has a themed, accessible description beside its label.'
                    $descriptionEdges.Add($descriptionStart + $description.ActualWidth)
                }
                Assert-Migration ($descriptionEdges.Count -eq 5 -and
                    ($descriptionEdges | Measure-Object -Maximum).Maximum - ($descriptionEdges | Measure-Object -Minimum).Minimum -le 1) `
                    'The application behavior descriptions share a right edge at both settings widths.'
            }
            if ($page -in 'notify', 'changelog') {
                $line = $sectionDivider.TranslatePoint([Windows.Point]::new(0, 0), $settings.Content)
                $list = $settingsScroll.TranslatePoint([Windows.Point]::new(0, 0), $settings.Content)
                if ($sectionDivider.Visibility -ne 'Visible' -or $line.X -ne $position.X -or
                    $line.Y -le $position.Y -or $line.Y -ge $list.Y -or $sectionDivider.ActualWidth -ne $settingsScroll.ActualWidth) {
                    throw "The divider on '$page' should separate the heading from the content."
                }
            } elseif ($sectionDivider.Visibility -ne 'Collapsed') {
                throw "An extra divider appeared on '$page'."
            }
            if ($page -eq 'format') {
                $formatHeadings = @(Find-Visuals $settingsScroll.Content ([Windows.Controls.TextBlock]) | Where-Object Text -in '新便签默认样式','快捷编辑')
                if ($formatHeadings.Count -ne 2) { throw 'Missing new-note or quick-edit section heading.' }
            }
            if ($page -in 'account', 'notify', 'changelog', 'about' -and $settingsFooter.Visibility -ne 'Collapsed') {
                throw "Settings info page '$page' shows the editing footer."
            }
        }
    }
    $navigationScroll = $accountNav.Parent.Parent
    $sidebarGuide = Find-Visuals $sidebar ([Windows.Controls.Button]) | Where-Object {
        [Windows.Automation.AutomationProperties]::GetAutomationId($_) -ceq 'SidebarOpenGuide'
    }
    Assert-Migration ($navigationScroll -is [Windows.Controls.ScrollViewer] -and $navigationScroll.ScrollableHeight -le 1) `
        'All navigation buttons fit at the minimum Settings height.'
    Assert-Migration ($sidebarGuide -and (Test-ControlVisibility $sidebarGuide $sidebar) -and
        [Windows.Automation.AutomationProperties]::GetName($sidebarGuide) -ceq '使用帮助' -and
        !$navigationScroll.IsAncestorOf($sidebarGuide) -and $sidebarGuide.ActualHeight -gt 0 -and
        $sidebarGuide.TranslatePoint([Windows.Point]::new(0, $sidebarGuide.ActualHeight), $sidebar).Y -le $sidebar.ActualHeight) `
        'The guide stays visible outside the scrolling navigation at the minimum Settings height.'
    $settings.Width = $defaultSettingsSize.Width
    $settings.Height = $defaultSettingsSize.Height
    Assert-Migration ($settingsFooter.Visibility -eq 'Collapsed') 'All settings sections align to one starting position and information pages hide the editing footer.'
    Invoke-Component $settings 'SelectPage' @('account')
    $accountPage = $settingsScroll.Content
    $inlineAccountContent = $accountPage.GetType().GetField('accountContent', $instanceFlags).GetValue($accountPage)
    $inlineAccountName = $accountPage.GetType().GetField('accountName', $instanceFlags).GetValue($accountPage)
    $inlineStatusSurface = $accountPage.GetType().GetField('statusSurface', $instanceFlags).GetValue($accountPage)
    $inlineSummary = $accountPage.GetType().GetField('accountSummary', $instanceFlags).GetValue($accountPage)
    function Assert-AccountPlacement([string]$name, [double]$lift = 0) {
        foreach ($size in $defaultSettingsSize, $compactSettingsSize) {
            Render-Surface $settings.Content $size ($name + '-' + $size.Width)
            $origin = $inlineAccountContent.TranslatePoint([Windows.Point]::new(0, 0), $settingsScroll)
            $right = $settingsScroll.ActualWidth - $inlineAccountContent.ActualWidth - $origin.X
            $bottom = $settingsScroll.ActualHeight - $inlineAccountContent.ActualHeight - $origin.Y
            Assert-Migration ([Math]::Abs($origin.X - $right) -le 1 -and [Math]::Abs($bottom - $origin.Y - 2 * $lift) -le 1 -and
                $origin.Y -ge -1 -and $right -ge -1 -and $bottom -ge -1) "The account panel is horizontally centered, raised by $lift and fully visible at width $($size.Width)."
        }
    }
    Render-Window $settings 'settings-account-login'
    $emailField = Find-Visuals $accountPage ([Windows.Controls.TextBox]) | Where-Object {
        [Windows.Automation.AutomationProperties]::GetName($_) -eq '邮箱'
    } | Select-Object -First 1
    $passwordField = Find-Visuals $accountPage ([Windows.Controls.PasswordBox]) | Select-Object -First 1
    $loginAction = Find-Visuals $accountPage ([Windows.Controls.Button]) | Where-Object Content -eq '登录' | Select-Object -First 1
    Assert-Migration ($emailField -and $passwordField -and $loginAction -and
        (Test-ControlVisibility $emailField $accountPage) -and (Test-ControlVisibility $passwordField $accountPage) -and
        @((Find-Visuals $accountPage ([Windows.Controls.Button])) | Where-Object Content -eq '注册账号').Count -eq 1 -and
        @(Find-Visuals $accountPage ([Windows.Controls.Image])).Count -eq 0) `
        'The account section presents login and registration directly inside Settings.'
    Assert-AccountPlacement 'settings-account-login-centered'
    $sessionProperty = $cloud.GetType().GetProperty('Session', $instanceFlags)
    $statusProperty = $cloud.GetType().GetProperty('Status', $instanceFlags)
    $originalStatus = $statusProperty.GetValue($cloud)
    $inlineSession = New-Component 'KimNotes.utils.CloudSession'
    $inlineSession.Nickname = '小羊便签测试账号'
    $inlineSession.Email = 'account-preview@example.test'
    try {
        $sessionProperty.SetValue($cloud, $inlineSession)
        Invoke-Component $cloud 'Update' @('已同步')
        $settings.Dispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::ApplicationIdle)
        Render-Window $settings 'settings-account-signed-in'
        $syncAction = Find-Visuals $accountPage ([Windows.Controls.Button]) | Where-Object Content -eq '立即同步' | Select-Object -First 1
        $signOutAction = Find-Visuals $accountPage ([Windows.Controls.Button]) | Where-Object Content -eq '退出账号' | Select-Object -First 1
        $identityStart = $inlineAccountName.TranslatePoint([Windows.Point]::new(0, 0), $accountPage)
        $syncCardStart = $inlineStatusSurface.TranslatePoint([Windows.Point]::new(0, 0), $accountPage)
        Assert-Migration ($settingsScroll.Content -eq $accountPage -and $syncAction -and $signOutAction -and
            (Test-ControlVisibility $syncAction $accountPage) -and (Test-ControlVisibility $signOutAction $accountPage) -and
            !$guestLogo.IsMonochrome -and $guestBadge.Visibility -eq 'Collapsed' -and
            !(Test-ControlVisibility $emailField $accountPage)) 'A session replaces the login fields with sync and sign-out on the same page.'
        Assert-Migration ($identityStart.X -eq $syncCardStart.X -and
            @(Find-Visuals $accountPage ([Windows.Controls.Image])).Count -eq 0) `
            'The account name aligns with the sync card, with the portrait shown only in the sidebar.'
        $summaryText = @(Find-Visuals $inlineSummary ([Windows.Controls.TextBlock]) | ForEach-Object Text)
        Assert-Migration ($inlineSummary.BorderThickness.Left -eq 1 -and $inlineStatusSurface.BorderThickness.Left -eq 0 -and
            $summaryText -contains $inlineSession.Nickname -and $summaryText -contains '同步内容：' -and
            $summaryText -contains '便签（含附图）、待办' -and !$inlineSummary.IsAncestorOf($syncAction)) `
            'The account and its sync scope share one card, with the sync actions below.'
        Assert-AccountPlacement 'settings-account-signed-in-raised' 18
    } finally {
        $sessionProperty.SetValue($cloud, $null)
        Invoke-Component $cloud 'Update' @($originalStatus)
        $settings.Dispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::ApplicationIdle)
    }
    Assert-Migration ($guestLogo.IsMonochrome -and $guestBadge.Visibility -eq 'Visible') 'Signing out restores the gray avatar and its login badge.'
    Invoke-Component $settings 'SelectPage' @('about')
    Render-Window $settings 'settings-about'
    $aboutPage = $settingsScroll.Content
    $intro = $aboutPage.Children[0]
    $introText = @(Find-Visuals $intro ([Windows.Controls.TextBlock]))
    $product = $introText | Where-Object Text -eq '小羊便签'
    $tagline = $introText | Where-Object Text -eq '随手落笔的此刻，便是未来的浮木'
    $productStart = $product.TranslatePoint([Windows.Point]::new(0, 0), $intro)
    $taglineStart = $tagline.TranslatePoint([Windows.Point]::new(0, 0), $intro)
    Assert-Migration ($sectionTitle.Text -ceq '关于' -and $intro.Children[0].Child.GetType().Name -eq 'TitleLogo' -and
        $productStart.X -eq $taglineStart.X -and $taglineStart.Y -gt $productStart.Y -and $tagline.TextAlignment -eq 'Left') `
        'About aligns the product name and introduction beside the logo.'

    $infoGroup = $aboutPage.Children[1]
    $infoRows = @($infoGroup.Child.Children | Where-Object { $_ -is [Windows.Controls.Grid] })
    $rowLabels = @($infoRows | ForEach-Object { $_.Children[0].Text })
    $actionIds = @($infoRows | ForEach-Object { [Windows.Automation.AutomationProperties]::GetAutomationId($_.Children[2]) })
    $actionLabels = @($infoRows | ForEach-Object { $_.Children[2].Content.Children[1].Text })
    $valueStarts = @($infoRows | ForEach-Object { [Math]::Round($_.Children[1].TranslatePoint([Windows.Point]::new(0, 0), $infoGroup).X, 2) })
    $actionEnds = @($infoRows | ForEach-Object {
        $button = $_.Children[2]
        [Math]::Round($button.TranslatePoint([Windows.Point]::new($button.ActualWidth, 0), $infoGroup).X, 2)
    })
    Assert-Migration ($infoGroup.Background -eq $app.Resources['SettingsTheme.Group'] -and
        ($rowLabels -join ',') -ceq '官网,使用帮助,QQ群,版本' -and ($actionLabels -join ',') -ceq '打开,查看,复制,检查更新' -and
        ($actionIds -join ',') -ceq 'AboutOpenWebsite,AboutOpenGuide,AboutCopyGroup,AboutCheckUpdates' -and
        ($valueStarts | Select-Object -Unique | Measure-Object).Count -eq 1 -and
        ($actionEnds | Select-Object -Unique | Measure-Object).Count -eq 1) `
        'About aligns the website, guide, group and version in a themed table with a right-hand action column.'

    $siteRoot = Invoke-Component ($assembly.GetType('KimNotes.utils.DesktopEndpoints', $true)) 'get_WebsiteRoot'
    $siteAddress = if ($siteRoot) { $siteRoot.GetLeftPart([UriPartial]::Authority) } else { 'https://notes.example.com' }
    $groupLink = $infoRows[2].Children[1].Children[0].Inlines.FirstInline
    $activityType = $assembly.GetType('KimNotes.Windows.Runtime.SettingsActivity', $true)
    $installedVersion = Invoke-Component $activityType 'get_InstalledVersion'
    $versionInfo = $infoRows[3].Children[1]
    Assert-Migration ($infoRows[0].Children[1].Text -ceq $siteAddress -and
        $groupLink -is [Windows.Documents.Hyperlink] -and $groupLink.Inlines.FirstInline.Text -ceq '1135382915' -and
        [Windows.Automation.AutomationProperties]::GetHelpText($groupLink) -match '二维码' -and
        $versionInfo.Children[0].Text -ceq $installedVersion -and $versionInfo.Children.Count -eq 1) `
        'About preserves the full address and QR link and shows the version before the first update check.'
    Render-Surface $settings.Content $compactSettingsSize 'settings-about-compact'
    Assert-Migration ($settingsScroll.ScrollableHeight -le 1) 'The version and contact rows fit at the minimum Settings size.'
    $activity = New-Component 'KimNotes.Windows.Runtime.SettingsActivity'
    Add-Type -ReferencedAssemblies System.Net.Http -TypeDefinition @'
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
public sealed class KimNotesAnnouncementProbe : HttpMessageHandler {
    public HttpStatusCode ApiStatus;
    public string Activity;
    public readonly List<string> Routes = new List<string>();
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) {
        if (request.Method != HttpMethod.Get || request.Headers.Authorization != null)
            throw new System.InvalidOperationException("Announcements require an anonymous GET.");
        bool api = request.RequestUri.Host == "shared.invalid";
        if (request.Headers.Contains("X-Kim-Note-Activity")) {
            if (!api || string.Join("", request.Headers.GetValues("X-Kim-Client")) != "desktop")
                throw new System.InvalidOperationException("Unexpected activity report outside the desktop API.");
            Activity = string.Join("", request.Headers.GetValues("X-Kim-Note-Activity"));
        }
        Routes.Add(request.RequestUri.AbsoluteUri);
        return Task.FromResult(new HttpResponseMessage(api ? ApiStatus : HttpStatusCode.OK) {
            Content = new StringContent(api ? "api" : "website")
        });
    }
}
'@
    $feedApi = [uri]'https://shared.invalid/api/v1/apps/kimnotes/'
    $feedWebsite = [uri]'https://notes.invalid/'
    $reported = $false
    foreach ($code in 404, 501, 503, 403, 200, 200) {
        $handler = [KimNotesAnnouncementProbe]::new()
        $handler.ApiStatus = [Net.HttpStatusCode]$code
        $client = [Net.Http.HttpClient]::new($handler)
        try {
            $download = Invoke-Component $activityType 'DownloadAnnouncements' @($client, $feedApi, $feedWebsite, [Threading.CancellationToken]::None)
            $result = $null
            try { $result = $download.GetAwaiter().GetResult() }
            catch { if ($_.Exception.GetBaseException() -isnot [Net.Http.HttpRequestException]) { throw } }
            $fallback = $code -in 404, 501
            $expected = if ($fallback) { 'website' } elseif ($code -eq 200) { 'api' }
            $paths = @($feedApi.AbsoluteUri + 'announcements')
            if ($fallback) { $paths += $feedWebsite.AbsoluteUri + 'announcements.json' }
            if ($reported) {
                Assert-Migration (!$handler.Activity) 'A successful anonymous report suppresses repeat reports.'
            } else {
                $localId = [IO.File]::ReadAllText((Join-Path $testDirectory 'client-activity.id'))
                Assert-Migration ($handler.Activity -cmatch ('^' + $localId + ';\d+\.\d+\.\d+(\.\d+)?;portable$')) 'Guest reports retry on the next API visit after an unsuccessful response.'
                $reported = $code -eq 200
            }
            Assert-Migration ($result -eq $expected -and $download.IsFaulted -eq ($code -in 503, 403) -and
                ($handler.Routes -join ',') -ceq ($paths -join ',')) "Announcement API HTTP $code follows the expected anonymous route and fallback policy."
        } finally { $client.Dispose() }
    }
    $updateChecks = [Collections.Generic.List[bool]]::new()
    $checkForUpdates = [Action]({ $updateChecks.Add($true) }.GetNewClosure())
    Invoke-Component $settings 'ConnectInformation' @($activity, $checkForUpdates)
    function Set-TestAnnouncements($target, [object[]]$items) {
        $json = ConvertTo-Json -InputObject @{ announcements = $items } -Depth 4 -Compress
        [void](Invoke-Component $target 'ApplyAnnouncements' @($json))
    }
    function Invoke-NoticeLink([string]$caption) {
        $links = @(Find-Visuals $settings.Content ([Windows.Controls.TextBlock]) | ForEach-Object { $_.Inlines.FirstInline } |
            Where-Object { $_ -is [Windows.Documents.Hyperlink] -and $_.Inlines.FirstInline.Text -eq $caption })
        if ($links.Count -ne 1) { throw "Expected one visible notice action '$caption'." }
        $links[0].RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Documents.Hyperlink]::ClickEvent, $links[0]))
    }
    Render-Window $settings 'settings-about'
    $updateAction = Find-Visuals $settingsScroll.Content ([Windows.Controls.Button]) | Where-Object {
        [Windows.Automation.AutomationProperties]::GetAutomationId($_) -ceq 'AboutCheckUpdates'
    }
    $updateAction.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent, $updateAction))
    Assert-Migration ($updateAction.IsEnabled -and $updateChecks.Count -eq 1) 'The About button invokes the update check.'
    $updates = New-Component 'KimNotes.Windows.Runtime.DesktopUpdates' @($null)
    $clock = $updates.GetType().GetField('clock', $instanceFlags).GetValue($updates)
    Assert-Migration ($clock.Interval -eq [TimeSpan]::FromSeconds(15)) 'The first automatic update check is scheduled after 15 seconds.'
    $updates.GetType().GetField('checking', $instanceFlags).SetValue($updates, $true)
    Invoke-Component $updates 'CheckScheduledUpdate' @($clock, [EventArgs]::Empty)
    Assert-Migration ($clock.Interval -eq [TimeSpan]::FromHours(1)) 'Automatic update checks recur every hour.'
    Invoke-Component $updates 'Dispose'

    $noticeType = $assembly.GetType('KimNotes.utils.UpdateNotice', $true)
    $release = Invoke-Component $noticeType 'ParseRelease' @('{"version":"1.4.26","summary":["安装时自动保存退出","优化了更新提醒"]}')
    $updateWindow = New-Component 'KimNotes.Windows.Runtime.DesktopUpdates+UpdateWindow' @(
        $release.Item1, '1.4.25', $false, $release.Item2, $null)
    Render-Surface $updateWindow.Content ([Windows.Size]::new(330, 310)) 'update-summary'
    $updateTexts = @(Find-Visuals $updateWindow.Content ([Windows.Controls.TextBlock]) | ForEach-Object Text)
    Assert-Migration ($updateTexts -contains '更新简要' -and $updateTexts -contains '安装时自动保存退出' -and
        $updateTexts -contains '优化了更新提醒') 'The new-version popup shows the release summary supplied by the update feed.'
    $updateWindow.Close()

    Invoke-Component $activity 'RecordUpdateCheck' @($installedVersion)
    $settings.Dispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::ApplicationIdle)
    Render-Window $settings 'settings-about-latest'
    $latestBadge = Find-Visuals $settingsScroll.Content ([Windows.Controls.TextBlock]) | Where-Object Text -ceq '已是最新'
    Assert-Migration ($latestBadge.Parent -is [Windows.Controls.Border] -and
        $latestBadge.Parent.Background -eq $app.Resources['SettingsTheme.Selected']) `
        'The confirmed current version gains a themed status badge.'
    $announcements = @(1..14 | ForEach-Object {
        @{ id = "fixture-$_"; title = "公告 $_"; body = "第 $_ 条公告正文"; publishedAt = '2026-12-01T09:{0:D2}:00+08:00' -f $_ }
    })
    $announcements[0].body = (1..28 | ForEach-Object { "第 $_ 段：这是一条管理员发布的公告。" }) -join "`n"
    Set-TestAnnouncements $activity @($announcements[0], $announcements[1])
    Invoke-Component $settings 'SelectPage' @('notify')
    Render-Window $settings 'settings-notifications'
    $noticeHeading = $sectionTitle.TranslatePoint([Windows.Point]::new(0, 0), $settings.Content)
    $noticeActions = $pageActions.TranslatePoint([Windows.Point]::new(0, 0), $settings.Content)
    Assert-Migration ($noticeHeading -eq $firstHeading -and $pageActions.Visibility -eq 'Visible' -and
        $sectionDivider.Visibility -eq 'Visible' -and $sectionDivider.Background -eq $app.Resources['SettingsTheme.Line'] -and
        $noticeActions.X -gt $noticeHeading.X + 200) 'Notification actions keep the heading on the same baseline as the other settings pages.'
    $firstRow = Find-Visuals $settingsScroll.Content ([Windows.Controls.Button]) | Where-Object Tag -eq 'fixture-1'
    Assert-Migration ($firstRow.Focusable -and $firstRow.IsTabStop -and
        [Windows.Automation.AutomationProperties]::GetName($firstRow) -eq $announcements[0].title -and
        [Windows.Automation.AutomationProperties]::GetItemStatus($firstRow) -eq '未读') `
        'An unread announcement is a keyboard-accessible button with its title and read status.'
    $firstRow.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent, $firstRow))
    Render-Window $settings 'settings-notice-detail'
    $detailPanel = $settingsScroll.Content
    $fullBody = Find-Visuals $detailPanel ([Windows.Controls.TextBlock]) | Where-Object {
        [Windows.Automation.AutomationProperties]::GetAutomationId($_) -eq 'NoticeDetail'
    }
    $settingsScroll.ScrollToEnd()
    $settings.Content.UpdateLayout()
    $readingOffset = $settingsScroll.VerticalOffset
    Assert-Migration ($fullBody.Text -ceq $announcements[0].body -and $readingOffset -gt 0 -and
        (Invoke-Component $activity 'get_UnreadCount') -eq 1) 'Opening one announcement marks only that item and shows its entire scrollable body.'
    Set-TestAnnouncements $activity $announcements[0..2]
    $settings.Dispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::ApplicationIdle)
    Assert-Migration ($settingsScroll.Content -eq $detailPanel -and $settingsScroll.VerticalOffset -eq $readingOffset -and
        (Invoke-Component $activity 'get_UnreadCount') -eq 2) 'Receiving another announcement preserves the open detail and reading position.'
    Invoke-NoticeLink '返回列表'
    Render-Window $settings 'settings-notifications-mixed'
    $noticePanel = $settingsScroll.Content
    $headings = @(Find-Visuals $noticePanel ([Windows.Controls.TextBlock]))
    $unread = $headings | Where-Object { [Windows.Automation.AutomationProperties]::GetItemStatus($_) -eq '未读' } | Select-Object -First 1
    $read = $headings | Where-Object { [Windows.Automation.AutomationProperties]::GetItemStatus($_) -eq '已读' }
    $noticeCards = $noticePanel.Children
    $unreadCard = $noticeCards[0]
    $readCard = $noticeCards[2]
    $unreadGrid = $unreadCard.Child.Content
    $readGrid = $readCard.Child.Content
    $unreadSummary = $unreadGrid.Children[3]
    $unreadTitle = $unreadGrid.Children[1]
    $unreadTime = $unreadGrid.Children[2]
    $readTime = $readGrid.Children[2]
    $topLeft = [Windows.Point]::new(0, 0)
    $noticeRight = { param($time) $time.TranslatePoint([Windows.Point]::new($time.ActualWidth, 0), $noticePanel).X }
    Assert-Migration ($unread.FontWeight -eq [Windows.FontWeights]::SemiBold -and $read.FontWeight -eq [Windows.FontWeights]::Normal -and
        $noticePanel.ActualHeight -lt $settingsScroll.ViewportHeight -and $noticeCards.Count -eq 3 -and
        $unreadCard.CornerRadius.TopLeft -eq 9 -and $unreadCard.Margin.Bottom -eq 7 -and $readCard.Margin.Bottom -eq 0 -and
        $unreadGrid.Children[0].Visibility -eq 'Visible' -and $readGrid.Children[0].Visibility -eq 'Hidden' -and
        $unreadTitle.TranslatePoint($topLeft, $noticePanel).X -eq $unreadSummary.TranslatePoint($topLeft, $noticePanel).X -and
        (& $noticeRight $unreadTime) -eq (& $noticeRight $readTime) -and $unreadSummary.TextWrapping -eq 'Wrap' -and
        $unreadSummary.MaxHeight -eq 2 * $unreadSummary.LineHeight) `
        'Notice cards keep a visible unread dot, matching title and summary starts, aligned time and room for a two-line excerpt.'
    $originalNoticeTheme = (Invoke-Component $desktopCardTheme 'get_Current').Id
    try {
        foreach ($themeId in 0, 9) {
            Invoke-Component $desktopCardTheme 'Apply' @($themeId)
            Assert-Migration ($unreadCard.Background -eq $app.Resources['SettingsTheme.NoticeUnread'] -and
                $readCard.Background -eq $app.Resources['SettingsTheme.Group'] -and
                $unread.Foreground -eq $app.Resources['CardTheme.Ink'] -and $read.Foreground -eq $app.Resources['SettingsTheme.Muted']) `
                "Read and unread announcements use the active palette on theme $themeId."
        }
    } finally { Invoke-Component $desktopCardTheme 'Apply' @($originalNoticeTheme) }
    $keyWindow = [Windows.Interop.HwndSourceParameters]::new('KimNotes notice keyboard fixture', 1, 1)
    $keyWindow.WindowStyle = 0
    $keySource = [Windows.Interop.HwndSource]::new($keyWindow)
    try {
        $readButton = Find-Visuals $noticePanel ([Windows.Controls.Button]) | Where-Object Tag -eq 'fixture-1'
        $enter = [Windows.Input.KeyEventArgs]::new([Windows.Input.Keyboard]::PrimaryDevice, $keySource, 0, [Windows.Input.Key]::Return)
        $enter.RoutedEvent = [Windows.Input.Keyboard]::KeyDownEvent
        $readButton.RaiseEvent($enter)
        Assert-Migration ($enter.Handled -and $settingsScroll.Content -ne $noticePanel -and
            (Invoke-Component $activity 'get_UnreadCount') -eq 2) 'Enter reopens a keyboard-selected announcement without marking other entries read.'
        $escape = [Windows.Input.KeyEventArgs]::new([Windows.Input.Keyboard]::PrimaryDevice, $keySource, 0, [Windows.Input.Key]::Escape)
        $escape.RoutedEvent = [Windows.Input.Keyboard]::PreviewKeyDownEvent
        $settings.RaiseEvent($escape)
        Render-Window $settings 'settings-notifications-back'
        Assert-Migration ($escape.Handled -and @(Find-Visuals $settingsScroll.Content ([Windows.Controls.Button])).Count -eq 3) `
            'Escape returns from announcement detail to the inbox.'
    } finally { $keySource.Dispose() }
    $reopenedActivity = New-Component 'KimNotes.Windows.Runtime.SettingsActivity'
    Set-TestAnnouncements $reopenedActivity $announcements[0..2]
    Assert-Migration ((Invoke-Component $reopenedActivity 'get_UnreadCount') -eq 2) 'The read item stays read after reloading the feed on restart.'
    Set-TestAnnouncements $activity $announcements
    Invoke-Component $settings 'SelectPage' @('notify')
    Render-Window $settings 'settings-notifications-long'
    $settingsScroll.ScrollToEnd()
    $settings.Content.UpdateLayout()
    Assert-Migration ($settingsScroll.ScrollableHeight -gt 0 -and $settingsScroll.VerticalOffset -ge $settingsScroll.ScrollableHeight - 1) `
        'A long announcement list scrolls to its last item.'
    Invoke-NoticeLink '全部已读'
    Assert-Migration ((Invoke-Component $activity 'get_UnreadCount') -eq 0) 'Marking all announcements read clears the unread count.'
    Invoke-NoticeLink '清空'
    $settings.Dispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::ApplicationIdle)
    Render-Window $settings 'settings-notifications-empty'
    Assert-Migration (@(Find-Visuals $settingsScroll.Content ([Windows.Controls.TextBlock]) | Where-Object Text -eq '暂无通知').Count -eq 1) `
        'Clearing the inbox returns it to the empty state.'
    $reopenedActivity = New-Component 'KimNotes.Windows.Runtime.SettingsActivity'
    Set-TestAnnouncements $reopenedActivity $announcements
    $visibleNotices = $reopenedActivity.GetType().GetProperty('Notices', $instanceFlags)
    Assert-Migration ($visibleNotices.GetValue($reopenedActivity).Count -eq 0) 'Previously cleared announcements do not return when the feed is fetched again after restart.'
    $fresh = @{ id = 'fixture-new'; title = '最新公告'; body = '这是新下发的消息。'; publishedAt = '2026-12-02T09:00:00+08:00' }
    Set-TestAnnouncements $reopenedActivity ($announcements + @($fresh))
    Assert-Migration ($visibleNotices.GetValue($reopenedActivity).Count -eq 1 -and
        (Invoke-Component $reopenedActivity 'get_UnreadCount') -eq 1) 'A new announcement appears unread without reviving dismissed items.'
    Invoke-Component $settings 'SelectPage' @('changelog')
    $settings.Height = $settings.MinHeight
    Render-Window $settings 'settings-changelog-compact'
    $settingsScroll.ScrollToEnd()
    $settings.Content.UpdateLayout()
    Assert-Migration ($settingsScroll.VerticalScrollBarVisibility -eq 'Auto' -and
        $settingsScroll.ComputedVerticalScrollBarVisibility -eq 'Visible' -and
        [Math]::Abs($settingsScroll.ScrollableHeight - $settingsScroll.VerticalOffset) -le 1) `
        'Compact settings expose the vertical scrollbar and the last changelog item.'
    $settings.Height = 530
    Invoke-Component $settings 'SelectPage' @('format')
    $bodyColors = $settingsType.GetField('bodyColors', $instanceFlags).GetValue($settings)
    $fontSizes = $settingsType.GetField('fontSizes', $instanceFlags).GetValue($settings)
    $noteSizeMode = $settingsType.GetField('noteSizeMode', $instanceFlags).GetValue($settings)
    $bodySample = $settingsType.GetField('bodySample', $instanceFlags).GetValue($settings)
    $markedSample = $settingsType.GetField('markedSample', $instanceFlags).GetValue($settings)
    $firstMarker = $settingsType.GetField('firstMarker', $instanceFlags).GetValue($settings)
    Assert-Migration (($noteSizeMode.Children.Content -join ',') -ceq '默认,沿用上次' -and
        ($noteSizeMode.Children.Tag -join ',') -eq 'False,True' -and
        $noteSizeMode.Children[0].IsChecked -and -not $noteSizeMode.Children[1].IsChecked -and
        (Invoke-Component $settings 'ReadDraft')['reuseNoteSize'] -eq 'False') 'New note window size preference starts on default inside Format settings.'
    $noteSizeMode.Children[1].IsChecked = $true
    Assert-Migration ((Invoke-Component $settings 'ReadDraft')['reuseNoteSize'] -eq 'True' -and
        (Invoke-Component $config 'GetConfigValue' @('reuseNoteSize')) -eq 'False' -and
        @($fontSizes.Children | Where-Object IsChecked).Count -eq 1) 'An unsaved window size preference stays isolated from font presets and persisted settings.'
    $noteSizeMode.Children[0].IsChecked = $true
    Assert-Migration (($fontSizes.Children.Content -join ',') -ceq '小,中,大' -and
        ($fontSizes.Children.Tag -join ',') -eq '12,14,18') 'The size control offers small, medium and large text.'
    foreach ($option in $fontSizes.Children) {
        $option.IsChecked = $true
        $draft = Invoke-Component $settings 'ReadDraft'
        Assert-Migration (@($fontSizes.Children | Where-Object IsChecked).Count -eq 1 -and
            $draft['editorFontSize'] -eq $option.Tag -and $bodySample.FontSize -eq [double]$option.Tag) `
            "Choosing $($option.Content) updates the preview and draft to $($option.Tag) DIP."
    }
    $sizeInput = $settingsType.GetField('sizeInput', $instanceFlags).GetValue($settings)
    $decreaseSize = $settingsType.GetField('decreaseSize', $instanceFlags).GetValue($settings)
    $increaseSize = $settingsType.GetField('increaseSize', $instanceFlags).GetValue($settings)
    $sizeSave = $settingsType.GetField('saveButton', $instanceFlags).GetValue($settings)
    $sizeClick = [Windows.Controls.Primitives.ButtonBase]::ClickEvent
    $increaseSize.RaiseEvent([Windows.RoutedEventArgs]::new($sizeClick, $increaseSize))
    Assert-Migration ($sizeInput.Text -eq '19' -and $bodySample.FontSize -eq 19 -and
        (Invoke-Component $settings 'ReadDraft')['editorFontSize'] -eq 'custom:19') 'Plus increases the size by one and updates the preview.'
    $decreaseSize.RaiseEvent([Windows.RoutedEventArgs]::new($sizeClick, $decreaseSize))
    Assert-Migration ($sizeInput.Text -eq '18' -and ($fontSizes.Children | Where-Object IsChecked).Tag -eq '18') `
        'Minus decreases by one and reselects a matching preset.'
    Render-Window $settings 'settings-format-layout'
    foreach ($preset in $fontSizes.Children) {
        $marker = $preset.Template.FindName('Marker', $preset)
        Assert-Migration ($null -ne $marker -and ($marker.Visibility -eq 'Visible') -eq $preset.IsChecked -and
            (!$preset.IsChecked -or ($preset.Foreground -eq $app.Resources['CardTheme.Accent'] -and
             $marker.Background -eq $preset.Foreground -and $marker.ActualWidth -lt $preset.ActualWidth))) `
            "Only the selected font preset carries a short themed marker ($($preset.Content))."
    }
    $frameHeight = $bodySample.Parent.ActualHeight
    $beforeY = $fontSizes.TranslatePoint([Windows.Point]::new(0,0), $settingsScroll).Y
    foreach ($number in 10,16,20,24,36) {
        $sizeInput.Text = [string]$number
        $settings.Content.UpdateLayout()
        Assert-Migration ($frameHeight -gt 0 -and $bodySample.Parent.ActualHeight -eq $frameHeight -and
            $fontSizes.TranslatePoint([Windows.Point]::new(0,0), $settingsScroll).Y -eq $beforeY) `
            "Changing size to $number keeps the preview frame and settings rows stationary."
        $customDraft = Invoke-Component $settings 'ReadDraft'
        Assert-Migration ($bodySample.FontSize -eq $number -and $customDraft['editorFontSize'] -ceq "custom:$number" -and
            @($fontSizes.Children | Where-Object IsChecked).Count -eq 0) "Custom size $number previews immediately without selecting a preset."
        Assert-Migration ($decreaseSize.IsEnabled -eq ($number -gt 10) -and
            $increaseSize.IsEnabled -eq ($number -lt 36)) "The step buttons respect the bounds at size $number."
    }
    $settings.Width = $settings.MinWidth
    Render-Window $settings 'settings-custom-size-compact'
    $markBold = $settingsType.GetField('markBold', $instanceFlags).GetValue($settings)
    Assert-Migration ($markBold.ActualWidth -gt 0 -and
        $markBold.TranslatePoint([Windows.Point]::new($markBold.ActualWidth,0), $settingsScroll).X -le $settingsScroll.ActualWidth) `
        'The bold checkbox stays within the panel even at the minimum settings width.'
    $rightEdge = $increaseSize.TranslatePoint([Windows.Point]::new($increaseSize.ActualWidth, 0), $settingsScroll).X
    Assert-Migration ($sizeInput.ActualWidth -ge 40 -and $rightEdge -le $settingsScroll.ActualWidth -and
        $decreaseSize.ActualWidth -ge 20 -and $increaseSize.ActualWidth -ge 20 -and
        $decreaseSize.TranslatePoint([Windows.Point]::new(0,0), $fontSizes).X -ge $fontSizes.ActualWidth) `
        'All three presets and the full custom size stepper fit at minimum window width.'
    $settings.Width = $defaultSettingsSize.Width
    foreach ($invalid in '','9','37','big','12.5') {
        $sizeInput.Text = $invalid
        Assert-Migration (!$sizeSave.IsEnabled -and $bodySample.FontSize -eq 36 -and
            (Invoke-Component $settings 'DraftErrors').ContainsKey('editorFontSize')) "Invalid size '$invalid' blocks saving and keeps the last valid preview."
    }
    $decreaseSize.RaiseEvent([Windows.RoutedEventArgs]::new($sizeClick, $decreaseSize))
    Assert-Migration ($sizeInput.Text -eq '35' -and $bodySample.FontSize -eq 35 -and $sizeSave.IsEnabled) `
        'Stepping after invalid input resumes from the last valid preview size.'
    $sizeInput.Text = '19'
    Invoke-Component $settings 'StageDefaults'
    Assert-Migration ($sizeInput.Text -eq '14' -and $bodySample.FontSize -eq 14 -and
        ($fontSizes.Children | Where-Object IsChecked).Tag -eq '14') 'Restore defaults resets a custom size to medium.'
    Invoke-Component $settings 'UndoDefaults'
    Assert-Migration ($sizeInput.Text -eq '19' -and $bodySample.FontSize -eq 19) 'Undo defaults restores the custom size.'
    $fontSizes.Children[2].IsChecked = $true
    $blueFont = $bodyColors.Children | Where-Object Tag -eq 'blue'
    $visibleInks = @($bodyColors.Children | Where-Object Visibility -eq 'Visible')
    Assert-Migration (($visibleInks.Tag -join ',') -ceq 'theme,red,yellow,green,blue,purple,black') 'Body text offers theme ink, five colors and solid black.'
    foreach ($option in $visibleInks | Where-Object Tag -ne 'theme') {
        $option.IsChecked = $true
        Assert-Migration ((Invoke-Component $settings 'ReadDraft')['editorFontColor'] -eq $option.Tag -and
            $bodySample.Foreground.Color -eq $option.Background.Color) "The $($option.Tag) writing ink previews and saves."
    }
    $legacyDraft = Invoke-Component $settings 'ReadDraft'
    foreach ($legacyColor in 'orange','gray','purple','theme') {
        $legacyDraft['editorFontColor'] = $legacyColor
        Invoke-Component $settings 'LoadDraft' @($legacyDraft)
        Assert-Migration ($bodyColors.Children.Count -eq 7 -and
            (Invoke-Component $settings 'ReadDraft')['editorFontColor'] -ceq $legacyColor) "Saved body ink '$legacyColor' survives opening the settings page."
    }
    $blueFont.IsChecked = $true
    $fontDraft = Invoke-Component $settings 'ReadDraft'
    $formatBadge = $settingsType.GetField('badges', $instanceFlags).GetValue($settings)['format']
    Assert-Migration ($fontDraft['editorFontColor'] -eq 'blue' -and
        $bodySample.Foreground.Color -eq $blueFont.Background.Color -and [string]::IsNullOrEmpty($formatBadge.Text)) `
        'Changing text color updates the sample without adding navigation badges.'
    foreach ($mapping in ([ordered]@{ '16' = '14'; '20' = '18'; '24' = '18'; '99' = '14'; 'invalid' = '14' }).GetEnumerator()) {
        $fontDraft['editorFontSize'] = $mapping.Key
        Invoke-Component $settings 'LoadDraft' @($fontDraft)
        $actual = Invoke-Component $settings 'ReadDraft'
        Assert-Migration ($actual['editorFontSize'] -eq $mapping.Value -and $bodySample.FontSize -eq [double]$mapping.Value -and
            ($fontSizes.Children | Where-Object IsChecked).Tag -eq $mapping.Value -and $blueFont.IsChecked) `
            "Saved size '$($mapping.Key)' maps to $($mapping.Value) DIP in the preview and selection."
    }
    $listSelector = $settingsType.GetField('listStyle', $instanceFlags).GetValue($settings)
    $numbered = $listSelector.Children | Where-Object Tag -eq 'number'
    $numbered.IsChecked = $true
    Render-Window $settings 'settings-list-numbered'
    Assert-Migration (($listSelector.Children.Content -join ',') -ceq '圆点,1.,一、,(1),清单' -and
        [Windows.Automation.AutomationProperties]::GetName($numbered) -eq '自动编号') `
        'List options use short labels and retain the full accessible name for automatic numbering.'
    foreach ($option in $listSelector.Children) {
        $option.IsChecked = $true
        $visibleDots = @($listSelector.Children | Where-Object { $_.Template.FindName('Dot', $_).Visibility -eq 'Visible' })
        $ring = $option.Template.FindName('Ring', $option)
        $dot = $option.Template.FindName('Dot', $option)
        $marker = switch ($option.Tag) {
            'none' { '' } 'number' { '1. ' } 'checklist' { '☑ ' } 'comma' { '一、 ' } 'parentheses' { '(1) ' } default { '• ' }
        }
        Assert-Migration ($visibleDots.Count -eq 1 -and $visibleDots[0] -eq $option -and
            $ring.Data -is [Windows.Media.EllipseGeometry] -and $dot.Data.Center -eq $ring.Data.Center -and
            $option.Focusable -and $firstMarker.Text -ceq $marker -and
            (Invoke-Component $settings 'ReadDraft')['editorListStyle'] -eq $option.Tag) `
            "Choosing '$($option.Content)' selects its radio circle and updates the draft and preview."
    }
    $secondMarker = $settingsType.GetField('secondMarker', $instanceFlags).GetValue($settings)
    $firstSample = $settingsType.GetField('firstSample', $instanceFlags).GetValue($settings)
    $checklistDraft = Invoke-Component $settings 'ReadDraft'
    $numbered.IsChecked = $true
    Invoke-Component $settings 'LoadDraft' @($checklistDraft)
    Render-Window $settings 'settings-list-checklist'
    Assert-Migration (($listSelector.Children | Where-Object IsChecked).Tag -eq 'checklist' -and
        $firstMarker.Text -ceq '☑ ' -and $secondMarker.Text -ceq '☐ ' -and
        $firstMarker.FontFamily.Source -eq 'Segoe UI Symbol' -and $firstMarker.FontFamily -eq $secondMarker.FontFamily -and
        $firstSample.TextDecorations.Count -eq 0 -and
        $firstSample.Foreground.Color -eq $bodySample.Foreground.Color -and
        $firstMarker.Foreground.Color -ne $secondMarker.Foreground.Color) `
        'A saved checklist setting restores the checkbox states without marking the completed item text.'
    $numbered.IsChecked = $true
    Assert-Migration ($firstSample.TextDecorations.Count -eq 0 -and
        $firstSample.Foreground.Color -eq $bodySample.Foreground.Color) `
        'Changing away from a checklist restores the ordinary sample text.'
    $formatLabels = @(Find-Visuals $settingsScroll.Content ([Windows.Controls.TextBlock]) | ForEach-Object { $_.Text })
    $inkOptions = $settingsType.GetField('colorStrip', $instanceFlags).GetValue($settings)
    Assert-Migration ($formatLabels -contains '默认项目符号' -and $formatLabels -notcontains '标题' -and $formatLabels -contains '一键标注' -and
        [Windows.Automation.AutomationProperties]::GetName($inkOptions) -eq '一键标注' -and
        (($inkOptions.Children | Where-Object Visibility -eq 'Visible').Tag -join ',') -ceq 'theme,red,yellow,green,blue,purple,black') 'One labeled row holds the complete mark palette.'
    $yellowMark = $inkOptions.Children | Where-Object Tag -eq 'yellow'
    Assert-Migration ($yellowMark.Background.Color -eq $app.Resources['CardTheme.EditorInk.yellow'].Color -and
        [Windows.Automation.AutomationProperties]::GetName($yellowMark) -ceq '金黄') 'The yellow swatch matches the actual mark color and has an accessible name.'
    foreach ($option in $inkOptions.Children | Where-Object Visibility -eq 'Visible') {
        $option.IsChecked = $true
        $expectedColor = switch ($option.Tag) {
            'theme' { $bodySample.Foreground.Color }
            'yellow' { $app.Resources['CardTheme.EditorInk.yellow'].Color }
            default { $option.Background.Color }
        }
        $draft = Invoke-Component $settings 'ReadDraft'
        Assert-Migration ($markedSample.Foreground.Color -eq $expectedColor -and $markedSample.FontWeight -eq [Windows.FontWeights]::Bold -and
            $draft['editorEmphasisColor'] -eq $option.Tag -and -not $draft.ContainsKey('editorEmphasis') -and
            $draft['editorListStyle'] -eq 'number' -and $draft['remindMode'] -eq '1' -and $inkOptions.IsEnabled) `
            "Choosing '$($option.Tag)' immediately previews a bold mark and saves just its ink."
    }
    foreach ($strip in $bodyColors, $inkOptions) {
        $themeOption = $strip.Children | Where-Object Tag -eq 'theme'
        $themeOption.ApplyTemplate() | Out-Null
        $themeColor = $themeOption.Template.FindName('Color', $themeOption)
        Assert-Migration ($themeOption.Content -ceq 'A' -and
            $themeColor.Background -eq $app.Resources['SettingsTheme.Input'] -and
            $themeOption.Foreground -eq $app.Resources['SettingsTheme.Accent'] -and
            $themeColor.Width -eq 16 -and $themeColor.Height -eq 16 -and
            $themeColor.CornerRadius -eq [Windows.CornerRadius]::new(4)) 'The theme-default A uses the same rounded square and themed ink.'
    }
    $settingsSize = [Windows.Size]::new($settings.Width, $settings.Height)
    foreach ($scale in 1.0, 1.25, 1.5) {
        [Windows.Media.VisualTreeHelper]::SetRootDpi($settings.Content, [Windows.DpiScale]::new($scale, $scale))
        $settings.Content.Measure($settingsSize)
        $settings.Content.Arrange([Windows.Rect]::new($settingsSize))
        $settings.Content.UpdateLayout()
        $ring = $blueFont.Template.FindName('Ring', $blueFont)
        $color = $blueFont.Template.FindName('Color', $blueFont)
        $ringCenter = $ring.TranslatePoint([Windows.Point]::new($ring.ActualWidth / 2, $ring.ActualHeight / 2), $blueFont)
        $colorCenter = $color.TranslatePoint([Windows.Point]::new($color.ActualWidth / 2, $color.ActualHeight / 2), $blueFont)
        $buttonCenter = [Windows.Point]::new($blueFont.ActualWidth / 2, $blueFont.ActualHeight / 2)
        Assert-Migration ([Windows.Point]::Subtract($ringCenter, $colorCenter).Length -lt 0.5 -and
            [Windows.Point]::Subtract($ringCenter, $buttonCenter).Length -lt 0.5 -and
            $ring.BorderBrush -eq $app.Resources['CardTheme.Accent'] -and $ring.Opacity -eq 0.9 -and
            $ring.Width -eq 21 -and $ring.Height -eq 21 -and $ring.CornerRadius -eq [Windows.CornerRadius]::new(6) -and
            $color.Width -eq 16 -and $color.Height -eq 16 -and $color.CornerRadius -eq [Windows.CornerRadius]::new(4)) `
            "The rounded selection outline and swatch stay centered at DPI scale $scale."
    }
    [Windows.Media.VisualTreeHelper]::SetRootDpi($settings.Content, [Windows.DpiScale]::new(1, 1))
    Invoke-Component $settings 'LoadDraft' @($settingsType.GetField('saved', $instanceFlags).GetValue($settings))
    Invoke-Component $settings 'RefreshDraft'
    Invoke-Component $settings 'SelectPage' @('keys')
    $shortcutDraft = Invoke-Component $settings 'ReadDraft'
    $shortcutDraft['shortcutKey'] = 'None'
    Invoke-Component $settings 'LoadDraft' @($shortcutDraft)
    Render-Window $settings 'settings-keys'
    $keyButtons = $settingsType.GetField('keyButtons', $instanceFlags).GetValue($settings)
    $keyGroups = @($settingsScroll.Content.Children | Where-Object { $_ -is [Windows.Controls.Border] })
    Assert-Migration ($settingsScroll.ScrollableHeight -le 1) 'All hotkeys fit inside the default 750x530 Settings window without scrolling.'
    $commonKeys = @(Find-Visuals $keyGroups[0] ([Windows.Controls.Button]))
    $pinKeys = @(Find-Visuals $keyGroups[1] ([Windows.Controls.Button]))
    Assert-Migration ($commonKeys.Count -eq 4 -and $commonKeys[0] -eq $keyButtons[0] -and $commonKeys[1] -eq $keyButtons[2] -and
        $commonKeys[2] -eq $keyButtons[5] -and $commonKeys[3] -eq $keyButtons[6] -and
        $pinKeys.Count -eq 3 -and $pinKeys[0] -eq $keyButtons[1] -and $pinKeys[1] -eq $keyButtons[3] -and $pinKeys[2] -eq $keyButtons[4]) `
        'Common actions and pinned image shortcuts stay grouped cleanly with their key bindings.'
    foreach ($button in $keyButtons) {
        $keys = @(Find-Visuals $button ([Windows.Controls.TextBlock]) | ForEach-Object { $_.Text })
        Assert-Migration ($keys -contains 'Ctrl') "Shortcut '$([Windows.Automation.AutomationProperties]::GetName($button))' shows its fixed Ctrl modifier."
    }
    Invoke-Component $settings 'BeginCapture' @(0)
    $settings.Content.UpdateLayout()
    $captureKeys = @(Find-Visuals $keyButtons[0] ([Windows.Controls.TextBlock]) | ForEach-Object { $_.Text })
    $captureFrame = [Windows.Media.VisualTreeHelper]::GetChild($keyButtons[0], 0)
    Assert-Migration ($captureKeys -contains 'Ctrl' -and $captureKeys -contains '请按键' -and
        $captureFrame.BorderThickness -eq [Windows.Thickness]::new(0) -and
        (Invoke-Component $settings 'ReadDraft')['shortcutKey'] -eq 'None') `
        'Recording highlights only the editable keycap and leaves a disabled binding intact until a key is chosen.'
    $originalKeyTheme = (Invoke-Component $desktopCardTheme 'get_Current').Id
    try {
        foreach ($themeId in 0, 9) {
            Invoke-Component $desktopCardTheme 'Apply' @($themeId)
            Render-Window $settings "settings-key-capture-$themeId"
            $modifierCap = $keyButtons[0].Content.Children[0]
            $waitingCap = $keyButtons[0].Content.Children[2]
            Assert-Migration ($modifierCap.Background -eq $app.Resources['SettingsTheme.Popup'] -and
                $waitingCap.Background -eq $app.Resources['SettingsTheme.KeycapRecording'] -and
                $waitingCap.BorderBrush -eq $app.Resources['SettingsTheme.KeycapRecordingEdge'] -and
                $waitingCap.Child.Foreground -eq $app.Resources['CardTheme.Ink'] -and
                $waitingCap.ActualWidth -eq $keyButtons[2].Content.Children[2].ActualWidth) `
                "Recording preserves the key column width and uses the normal and listening surfaces of theme $themeId."
        }
    } finally { Invoke-Component $desktopCardTheme 'Apply' @($originalKeyTheme) }
    Invoke-Component $settings 'LoadDraft' @($settingsType.GetField('saved', $instanceFlags).GetValue($settings))
    Invoke-Component $settings 'RefreshDraft'
    Invoke-Component $settings 'SelectPage' @('paths')
    Render-Window $settings 'settings-paths'
    $pathFields = @(Find-Visuals $settings.Content ([Windows.Controls.TextBox]) | Where-Object {
        $_.Template -and $_.Template.FindName('PathPreview', $_)
    })
    Assert-Migration ($settingsFooter.Visibility -eq 'Visible' -and $pathFields.Count -eq 3 -and @($pathFields | Where-Object {
        $preview = $_.Template.FindName('PathPreview', $_)
        $preview.TextTrimming -eq 'CharacterEllipsis' -and $preview.Text -eq $_.Text -and
            $_.ToolTip.GetType().Name -eq 'RoundedToolTip' -and $_.ToolTip.Content.Text -eq $_.Text
    }).Count -eq 3 -and @($pathFields | Where-Object {
        [Windows.Automation.AutomationProperties]::GetName($_) -eq '待办目录'
    }).Count -eq 1) 'The three settings paths show trimmed text and a full tooltip, including the todo directory.'
    $directoryActions = @(Find-Visuals $settings.Content ([Windows.Controls.Button]) | Where-Object {
        [Windows.Automation.AutomationProperties]::GetName($_) -match '^(更改|在资源管理器中打开).+目录$'
    })
    Assert-Migration ($directoryActions.Count -eq 6 -and @($directoryActions | Where-Object {
        $_.Content -is [Windows.FrameworkElement] -and $_.ToolTip.Content -eq [Windows.Automation.AutomationProperties]::GetName($_)
    }).Count -eq 6) 'Each directory row uses icon actions with matching tooltips and accessible names.'
    Invoke-Component $settings 'SelectPage' @('general')

    $settingsPayloads = [Collections.Generic.List[Collections.Generic.Dictionary[string,string]]]::new()
    $recordSettings = [Func[Collections.Generic.Dictionary[string,string],string]]({
        param($values)
        $settingsPayloads.Add($values)
        return $null
    }.GetNewClosure())
    $originalTaskbar = Invoke-Component $config 'GetConfigValue' @('showInTaskbar')
    $originalFixtureFontSize = Invoke-Component $config 'GetConfigValue' @('editorFontSize')
    Invoke-Component $config 'SetConfigValue' @('showInTaskbar', 'False')
    Invoke-Component $config 'SetConfigValue' @('editorFontSize', 'custom:22')
    $settingsFixture = $null
    try {
        $settingsFixture = New-Component 'KimNotes.Windows.Settings.SettingsWindow' @($recordSettings, $null, $null)
        $saveSettingsButton = $settingsType.GetField('saveButton', $instanceFlags).GetValue($settingsFixture)
        $settingsStatus = $settingsType.GetField('status', $instanceFlags).GetValue($settingsFixture)
        $fixtureNotesPath = $settingsType.GetField('notesPath', $instanceFlags).GetValue($settingsFixture)
        $fixtureImagesPath = $settingsType.GetField('imagesPath', $instanceFlags).GetValue($settingsFixture)
        $fixtureTodosPath = $settingsType.GetField('todosPath', $instanceFlags).GetValue($settingsFixture)
        [IO.Directory]::CreateDirectory($fixtureNotesPath.Text) | Out-Null
        [IO.Directory]::CreateDirectory($fixtureImagesPath.Text) | Out-Null
        Assert-Migration (-not $saveSettingsButton.IsEnabled) 'Save is disabled when settings are unchanged.'
        $fixtureFontSize = $settingsType.GetField('sizeInput', $instanceFlags).GetValue($settingsFixture)
        $fixtureUndo = $settingsType.GetField('undoButton', $instanceFlags).GetValue($settingsFixture)
        Invoke-Component $settingsFixture 'SaveSettings' @($false)
        Invoke-Component $settingsFixture 'SelectPage' @('format')
        $fixtureFontSize.Text = 'invalid'
        Invoke-Component $settingsFixture 'SelectPage' @('general')
        Invoke-Component $settingsFixture 'StageDefaults'
        $resetDraft = Invoke-Component $settingsFixture 'ReadDraft'
        Assert-Migration ($resetDraft['showInTaskbar'] -eq 'True' -and $fixtureFontSize.Text -ceq 'invalid' -and
            (Invoke-Component $settingsFixture 'DraftErrors').ContainsKey('editorFontSize') -and -not $saveSettingsButton.IsEnabled -and
            (Invoke-Component $config 'GetConfigValue' @('showInTaskbar')) -eq 'False' -and
            (Invoke-Component $config 'GetConfigValue' @('editorFontSize')) -eq 'custom:22' -and
            $settingsPayloads.Count -eq 0) 'Restoring General defaults preserves another page''s invalid draft and leaves persisted settings intact.'
        Invoke-Component $settingsFixture 'UndoDefaults'
        Assert-Migration ((Invoke-Component $settingsFixture 'ReadDraft')['showInTaskbar'] -eq 'False' -and
            $fixtureFontSize.Text -ceq 'invalid' -and $settingsPayloads.Count -eq 0) 'Undo restores only the visible reset page.'

        Invoke-Component $settingsFixture 'SelectPage' @('format')
        $fixtureFontSize.Text = '19'
        Invoke-Component $settingsFixture 'ShowResetPrompt'
        $fixtureResetPrompt = $settingsType.GetField('resetPrompt', $instanceFlags).GetValue($settingsFixture)
        Assert-Migration ($fixtureResetPrompt.IsOpen -and $fixtureResetPrompt.Child.Child.Children[0].Text -ceq '恢复「便签样式」的默认设置？') `
            'The reset confirmation names the selected page.'
        Invoke-Component $settingsFixture 'SelectPage' @('general')
        Assert-Migration (-not $fixtureResetPrompt.IsOpen) 'Switching pages dismisses the old reset confirmation.'
        Invoke-Component $settingsFixture 'SelectPage' @('format')
        Invoke-Component $settingsFixture 'StageDefaults'
        Invoke-Component $settingsFixture 'SelectPage' @('general')
        Assert-Migration ($fixtureFontSize.Text -eq '14' -and $fixtureUndo.Visibility -eq 'Collapsed') `
            'The reset remains pending on its original page and does not offer Undo on another page.'
        Invoke-Component $settingsFixture 'StageDefaults'
        Invoke-Component $settingsFixture 'SelectPage' @('format')
        Invoke-Component $settingsFixture 'UndoDefaults'
        $restoredDraft = Invoke-Component $settingsFixture 'ReadDraft'
        Assert-Migration ($restoredDraft['showInTaskbar'] -eq 'True' -and $restoredDraft['editorFontSize'] -eq 'custom:19' -and
            $saveSettingsButton.IsEnabled -and $settingsPayloads.Count -eq 0) 'Undo on Format keeps the staged reset on General.'
        Invoke-Component $settingsFixture 'SelectPage' @('keys')
        Invoke-Component $settingsFixture 'SaveSettings' @($false)
        Assert-Migration ($settingsPayloads.Count -eq 1 -and $settingsPayloads[0].Count -eq 2 -and
            $settingsPayloads[0]['showInTaskbar'] -eq 'True' -and $settingsPayloads[0]['editorFontSize'] -eq 'custom:19' -and
            -not $saveSettingsButton.IsEnabled -and $settingsStatus.Text -eq '已保存') `
            'Save submits changed fields from all pages together, including an off-page reset.'

        $newNotesDirectory = Join-Path $testDirectory 'relocated-fixture-notes'
        [IO.Directory]::CreateDirectory($newNotesDirectory) | Out-Null
        $validNotesDirectory = $fixtureNotesPath.Text
        $validImagesDirectory = $fixtureImagesPath.Text
        $migrationPrompt = $settingsType.GetField('modalPrompt', $instanceFlags)
        $buttonClick = [Windows.Controls.Primitives.ButtonBase]::ClickEvent
        Invoke-Component $settingsFixture 'SelectPage' @('paths')
        Invoke-Component $settingsFixture 'StagePathChange' @('notesPath', $fixtureNotesPath, ($validNotesDirectory + '\'))
        Assert-Migration ($null -eq $migrationPrompt.GetValue($settingsFixture) -and $fixtureNotesPath.Text -ceq $validNotesDirectory) `
            'Selecting the current folder with a trailing separator does not require a choice.'
        Invoke-Component $settingsFixture 'StagePathChange' @('notesPath', $fixtureNotesPath, $newNotesDirectory)
        Render-Window $settingsFixture 'settings-path-choice-notes'
        $noteDialog = $migrationPrompt.GetValue($settingsFixture)
        $noteOptions = @(Find-Visuals $noteDialog ([Windows.Controls.Button]))
        $noteMigration = @(Find-Visuals $noteDialog ([Windows.Controls.CheckBox]))
        $noteMessage = ((Find-Visuals $noteDialog ([Windows.Controls.TextBlock])).Text -join "`n")
        Assert-Migration (($noteOptions.Content -join ',') -ceq '取消,确认' -and $noteMigration.Count -eq 1 -and
            [Windows.Automation.AutomationProperties]::GetName($noteMigration[0]) -ceq '迁移数据' -and
            $noteMigration[0].IsChecked -and $noteMessage -like '*勾选后*复制*全部便签*其他账号*保留*取消勾选后*关闭*切回原目录*' -and
            $noteMessage -like '*同名*覆盖*') `
            'The notes prompt starts with migration checked and explains overwrite and both choices before confirmation.'
        $noteMigration[0].IsChecked = $false
        Assert-Migration ($fixtureNotesPath.Text -ceq $validNotesDirectory -and $settingsPayloads.Count -eq 1) `
            'Toggling the migration checkbox does not change or apply the draft folder.'
        $noteOptions[0].RaiseEvent([Windows.RoutedEventArgs]::new($buttonClick))
        Assert-Migration ($null -eq $migrationPrompt.GetValue($settingsFixture) -and $fixtureNotesPath.Text -ceq $validNotesDirectory) `
            'Cancelling the migration prompt keeps the previous draft folder.'

        $fixtureNotesPath.Text = $newNotesDirectory
        Assert-Migration ($saveSettingsButton.IsEnabled -and [string]::IsNullOrEmpty($settingsStatus.Text)) `
            'A valid changed draft enables Save while keeping the footer copy clear.'
        $fixtureImagesPath.Text = 'relative-fixture-images'
        Invoke-Component $settingsFixture 'SaveSettings' @($false)
        $activeSettingsPage = $settingsType.GetField('activePage', $instanceFlags).GetValue($settingsFixture)
        Assert-Migration ($settingsPayloads.Count -eq 1 -and $activeSettingsPage -eq 'paths' -and
            -not $saveSettingsButton.IsEnabled -and $settingsStatus.Text -like '*未保存任何修改*') `
            'An invalid path routes to the storage page and blocks the full settings submission.'
        Invoke-Component $settingsFixture 'SelectPage' @('general')
        Invoke-Component $settingsFixture 'StageDefaults'
        Assert-Migration ((Invoke-Component $settingsFixture 'DraftErrors').ContainsKey('imagesPath') -and
            $fixtureImagesPath.Text -ceq 'relative-fixture-images' -and -not $saveSettingsButton.IsEnabled) `
            'Resetting General preserves a previously validated path error on another page.'
        Invoke-Component $settingsFixture 'SelectPage' @('paths')
        $fixtureImagesPath.Text = $validImagesDirectory
        Invoke-Component $settingsFixture 'SaveSettings' @($false)
        $noteDialog = $migrationPrompt.GetValue($settingsFixture)
        Assert-Migration ($null -ne $noteDialog -and $settingsPayloads.Count -eq 1) `
            'A manually entered folder also requires a choice before settings are applied.'
        $noteMigration = @(Find-Visuals $noteDialog ([Windows.Controls.CheckBox]))[0]
        Assert-Migration ($noteMigration.IsChecked) 'A new prompt defaults to migration after cancelling the previous choice.'
        $noteMigration.IsChecked = $false
        $noteConfirm = @(Find-Visuals $noteDialog ([Windows.Controls.Button]) | Where-Object Content -ceq '确认')[0]
        $noteConfirm.RaiseEvent([Windows.RoutedEventArgs]::new($buttonClick))
        Assert-Migration ($settingsPayloads.Count -eq 2 -and $settingsPayloads[1].Count -eq 2 -and
            $settingsPayloads[1]['notesPath'] -eq $newNotesDirectory -and $settingsPayloads[1]['migrateNotesPath'] -eq 'False' -and
            -not $saveSettingsButton.IsEnabled) 'Switching folders without migration saves only the path and its explicit choice.'

        Invoke-Component $settingsFixture 'SelectPage' @('general')
        $fixtureToggles = $settingsType.GetField('toggles', $instanceFlags).GetValue($settingsFixture)
        $fixtureToggles[3].IsChecked = $false
        $edgeDraft = Invoke-Component $settingsFixture 'ReadDraft'
        Assert-Migration ($saveSettingsButton.IsEnabled -and $edgeDraft[$edgeKeys[0]] -eq 'False' -and
            $edgeDraft[$edgeKeys[1]] -eq 'True' -and $settingsPayloads.Count -eq 2) `
            'The two edge docking controls are independent and wait for Save.'
        Invoke-Component $settingsFixture 'SaveSettings' @($false)
        Assert-Migration ($settingsPayloads.Count -eq 3 -and $settingsPayloads[2].Count -eq 1 -and
            $settingsPayloads[2][$edgeKeys[0]] -eq 'False' -and -not $saveSettingsButton.IsEnabled) `
            'Saving the edge docking draft sends only the changed setting.'
        $fixtureToggles[4].IsChecked = $false
        Invoke-Component $settingsFixture 'StageDefaults'
        Assert-Migration ($fixtureToggles[3].IsChecked -and $fixtureToggles[4].IsChecked -and $settingsPayloads.Count -eq 3) `
            'General defaults recheck both edge docking controls and wait for Save.'
        Invoke-Component $settingsFixture 'UndoDefaults'
        Assert-Migration (-not $fixtureToggles[3].IsChecked -and -not $fixtureToggles[4].IsChecked) `
            'Undo restores both edge docking drafts.'
        $fixtureToggles[4].IsChecked = $true

        $newImagesDirectory = Join-Path $testDirectory 'relocated-fixture-images'
        [IO.Directory]::CreateDirectory($newImagesDirectory) | Out-Null
        Invoke-Component $settingsFixture 'SelectPage' @('paths')
        Invoke-Component $settingsFixture 'StagePathChange' @('imagesPath', $fixtureImagesPath, $newImagesDirectory)
        Render-Window $settingsFixture 'settings-path-choice-images'
        $imageDialog = $migrationPrompt.GetValue($settingsFixture)
        $imageOptions = @(Find-Visuals $imageDialog ([Windows.Controls.Button]))
        $imageMigration = @(Find-Visuals $imageDialog ([Windows.Controls.CheckBox]))
        $imageMessage = ((Find-Visuals $imageDialog ([Windows.Controls.TextBlock])).Text -join "`n")
        Assert-Migration (($imageOptions.Content -join ',') -ceq '取消,确认' -and $imageMigration.Count -eq 1 -and
            [Windows.Automation.AutomationProperties]::GetName($imageMigration[0]) -ceq '迁移数据' -and
            $imageMigration[0].IsChecked -and $imageMessage -like '*勾选后*图片*保留*取消勾选后*原目录*' -and
            $imageMessage -like '*同名*覆盖*' -and $fixtureImagesPath.Text -eq $validImagesDirectory) `
            'The image folder choice explains what happens to saved pictures and same-named files.'
        $imageMigration[0].IsChecked = $false
        $imageOptions[1].RaiseEvent([Windows.RoutedEventArgs]::new($buttonClick))
        Invoke-Component $settingsFixture 'StagePathChange' @('imagesPath', $fixtureImagesPath, $newImagesDirectory)
        $imageDialog = $migrationPrompt.GetValue($settingsFixture)
        Assert-Migration ($null -ne $imageDialog) 'Editing a pending destination lets the user revise the migration choice.'
        $imageMigration = @(Find-Visuals $imageDialog ([Windows.Controls.CheckBox]))[0]
        Assert-Migration ($imageMigration.IsChecked) 'The reopened image prompt defaults to migration.'
        $imageConfirm = @(Find-Visuals $imageDialog ([Windows.Controls.Button]) | Where-Object Content -ceq '确认')[0]
        $imageConfirm.RaiseEvent([Windows.RoutedEventArgs]::new($buttonClick))
        Assert-Migration ($settingsPayloads.Count -eq 3 -and $fixtureImagesPath.Text -ceq $newImagesDirectory -and $saveSettingsButton.IsEnabled) `
            'Choosing migration stages the selected folder until Save.'
        Invoke-Component $settingsFixture 'SaveSettings' @($false)
        Assert-Migration ($settingsPayloads.Count -eq 4 -and $settingsPayloads[3].Count -eq 2 -and
            $settingsPayloads[3]['imagesPath'] -eq $newImagesDirectory -and $settingsPayloads[3]['migrateImagesPath'] -eq 'True') `
            'Saving a changed image directory submits its migration choice independently.'

        $newTodosDirectory = Join-Path $testDirectory 'relocated-fixture-todos'
        [IO.Directory]::CreateDirectory($newTodosDirectory) | Out-Null
        Invoke-Component $settingsFixture 'StagePathChange' @('todosPath', $fixtureTodosPath, $newTodosDirectory)
        Render-Window $settingsFixture 'settings-path-choice-todos'
        $todoDialog = $migrationPrompt.GetValue($settingsFixture)
        $todoOptions = @(Find-Visuals $todoDialog ([Windows.Controls.Button]))
        $todoMigration = @(Find-Visuals $todoDialog ([Windows.Controls.CheckBox]))
        Assert-Migration (($todoOptions.Content -join ',') -ceq '取消,确认' -and $todoMigration.Count -eq 1 -and
            [Windows.Automation.AutomationProperties]::GetName($todoMigration[0]) -ceq '迁移数据' -and
            $todoMigration[0].IsChecked -and $fixtureTodosPath.Text -eq $defaultTodoDirectory) `
            'The todo path keeps its current directory until the migration prompt is confirmed, with migration checked by default.'
        $todoOptions[1].RaiseEvent([Windows.RoutedEventArgs]::new($buttonClick))
        Assert-Migration ($settingsPayloads.Count -eq 4 -and $fixtureTodosPath.Text -eq $newTodosDirectory) `
            'Confirming the todo directory stages the change until Save.'
        Invoke-Component $settingsFixture 'SaveSettings' @($false)
        Assert-Migration ($settingsPayloads.Count -eq 5 -and $settingsPayloads[4].Count -eq 2 -and
            $settingsPayloads[4]['todosPath'] -eq $newTodosDirectory -and $settingsPayloads[4]['migrateTodosPath'] -eq 'True') `
            'Saving the todo directory passes its own migration flag and leaves other path settings out of the submission.'
        Invoke-Component $settingsFixture 'StageDefaults'
        Assert-Migration ($fixtureTodosPath.Text -eq $defaultTodoDirectory -and $settingsPayloads.Count -eq 5) `
            'Restoring path defaults stages the dedicated todo directory without saving or copying.'
        Invoke-Component $settingsFixture 'UndoDefaults'
        Assert-Migration ($fixtureTodosPath.Text -eq $newTodosDirectory -and $settingsPayloads.Count -eq 5) `
            'Undoing path defaults brings back the selected todo folder without writing settings.'
    } finally {
        if ($null -ne $settingsFixture) { $settingsFixture.Close() }
        Invoke-Component $config 'SetConfigValue' @('showInTaskbar', $originalTaskbar)
        Invoke-Component $config 'SetConfigValue' @('editorFontSize', $originalFixtureFontSize)
    }
    Render-Window $account 'account'
    $accountControls = @{}
    foreach ($name in 'accountName', 'accountInfo', 'email', 'password', 'visiblePassword', 'login', 'profile', 'synchronize', 'signOut', 'register', 'status', 'lastSync', 'syncLabel', 'syncTimeLabel', 'rememberPassword') {
        $accountControls[$name] = $accountPanel.GetType().GetField($name, $instanceFlags).GetValue($accountPanel)
    }
    $guestControls = 'email', 'password', 'rememberPassword', 'login', 'register'
    $memberControls = 'accountInfo', 'profile', 'synchronize', 'signOut', 'lastSync', 'syncLabel', 'syncTimeLabel'
    $guestVisible = @($guestControls | Where-Object { Test-ControlVisibility $accountControls[$_] $account.Content })
    $memberVisible = @($memberControls | Where-Object { Test-ControlVisibility $accountControls[$_] $account.Content })
    $passwordPosition = $accountControls.password.TranslatePoint([Windows.Point]::new(0, 0), $account.Content)
    $rememberPosition = $accountControls.rememberPassword.TranslatePoint([Windows.Point]::new(0, 0), $account.Content)
    $loginPosition = $accountControls.login.TranslatePoint([Windows.Point]::new(0, 0), $account.Content)
    $formGap = $loginPosition.Y - $rememberPosition.Y - $accountControls.rememberPassword.ActualHeight
    $rememberGap = $rememberPosition.Y - $passwordPosition.Y - $accountControls.password.ActualHeight
    Assert-Migration ($account.Width -eq 336 -and $account.Height -eq 444 -and
        $accountControls.accountName.Text -eq '登录小羊便签' -and $guestVisible.Count -eq $guestControls.Count -and
        $memberVisible.Count -eq 0 -and -not (Test-ControlVisibility $accountControls.visiblePassword $account.Content) -and
        $accountControls.login.Content -eq '登录' -and $accountControls.login.IsDefault -and $formGap -ge 0 -and $formGap -le 20 -and
        $rememberGap -ge 0 -and $rememberGap -le 16 -and $accountControls.rememberPassword.IsChecked -eq $false) `
        'The default account card keeps the login button beside the credential form and exposes registration to a guest.'

    $pendingField = $accountPanel.GetType().GetField('registrationRequest', $instanceFlags)
    $pendingRegistration = [Threading.CancellationTokenSource]::new()
    try {
        $pendingField.SetValue($accountPanel, $pendingRegistration)
        Invoke-Component $accountPanel 'Refresh'
        Render-Window $account 'account-reopened-during-registration'
        $waitingCopy = @(Find-Visuals $account.Content ([Windows.Controls.TextBlock]) | Where-Object {
            $_.Text -in @('请在浏览器完成注册', '注册成功后，小羊便签会自动登录。')
        })
        Assert-Migration ((Test-ControlVisibility $accountControls.email $account.Content) -and
            $waitingCopy.Count -eq 0 -and -not $accountControls.login.IsEnabled -and -not $accountControls.login.IsDefault -and
            $accountControls.register.Content -eq '取消自动登录' -and $accountControls.register.IsEnabled) `
            'Reopening the account during browser registration shows the regular form and allows cancellation.'
        $cancelRegistration = $accountControls.register
        $cancelRegistration.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent, $cancelRegistration))
        Assert-Migration ($pendingRegistration.IsCancellationRequested -and -not $cancelRegistration.IsEnabled) `
            'Cancelling auto sign-in stops the pending registration and disables duplicate clicks.'
    } finally {
        $pendingField.SetValue($accountPanel, $null)
        $pendingRegistration.Dispose()
        Invoke-Component $accountPanel 'Refresh'
        Render-Window $account 'account'
    }

    $passwordToggles = @(Find-Visuals $account.Content ([Windows.Controls.Button]) | Where-Object {
        [Windows.Automation.AutomationProperties]::GetName($_) -eq '显示密码'
    })
    Assert-Migration ($passwordToggles.Count -eq 1) 'The masked password has one accessible show action.'
    $passwordToggle = $passwordToggles[0]
    $maskedEyePaths = @(Find-Visuals $passwordToggle.Content ([Windows.Shapes.Path]) | ForEach-Object { $_.Data.ToString() })
    $accountControls.password.Password = 'synthetic-mask-value'
    $clickEvent = [Windows.Controls.Primitives.ButtonBase]::ClickEvent
    $passwordToggle.RaiseEvent([Windows.RoutedEventArgs]::new($clickEvent, $passwordToggle))
    $revealedEyePaths = @(Find-Visuals $passwordToggle.Content ([Windows.Shapes.Path]) | ForEach-Object { $_.Data.ToString() })
    Assert-Migration ([Windows.Automation.AutomationProperties]::GetName($passwordToggle) -eq '隐藏密码' -and
        $maskedEyePaths.Count -gt 0 -and $revealedEyePaths.Count -gt 0 -and
        ($maskedEyePaths -join '|') -ne ($revealedEyePaths -join '|') -and
        $accountControls.password.Visibility -eq 'Collapsed' -and $accountControls.visiblePassword.Visibility -eq 'Visible' -and
        $accountControls.visiblePassword.Text -eq 'synthetic-mask-value') `
        'Showing the password changes the eye icon and preserves the entered value.'
    $accountControls.visiblePassword.Text = 'synthetic-edited-value'
    $passwordToggle.RaiseEvent([Windows.RoutedEventArgs]::new($clickEvent, $passwordToggle))
    Assert-Migration ([Windows.Automation.AutomationProperties]::GetName($passwordToggle) -eq '显示密码' -and
        $accountControls.password.Visibility -eq 'Visible' -and $accountControls.visiblePassword.Visibility -eq 'Collapsed' -and
        $accountControls.password.Password -eq 'synthetic-edited-value' -and $accountControls.visiblePassword.Text -eq '') `
        'Hiding the password preserves edits in the masked field and clears the plaintext view.'
    $accountControls.password.Clear()

    $fixtureSession = New-Component 'KimNotes.utils.CloudSession'
    $fixtureSession.UserId = [Guid]::NewGuid().ToString()
    $fixtureSession.Nickname = '小羊便签测试账号'
    $fixtureSession.Email = 'account-preview@example.test'
    $fixtureLastSync = [DateTime]::new(2026, 11, 26, 6, 17, 0, [DateTimeKind]::Utc)
    $fixtureSyncStatus = '已同步；待办优先级、备注和置顶保存在本机'
    $accountTheme = $desktopCardTheme.GetProperty('Current', $staticFlags).GetValue($null).Id
    $fixtureProperties = @{}
    $originalProperties = @{}
    foreach ($name in 'Session', 'Status', 'LastSyncUtc', 'NeedsLogin', 'Busy') {
        $fixtureProperties[$name] = $cloud.GetType().GetProperty($name, $instanceFlags)
        $originalProperties[$name] = $fixtureProperties[$name].GetValue($cloud)
    }
    try {
        Invoke-Component $desktopCardTheme 'Apply' @(9)
        Render-Window $account 'account-guest-dark'
        Invoke-Component $desktopCardTheme 'Apply' @($accountTheme)
        $fixtureProperties.Session.SetValue($cloud, $fixtureSession)
        $fixtureProperties.Status.SetValue($cloud, $fixtureSyncStatus)
        $fixtureProperties.LastSyncUtc.SetValue($cloud, $fixtureLastSync)
        Invoke-Component $accountPanel 'Refresh'
        # An offscreen window has no presentation source to propagate a remeasure.
        for ($visual = $accountControls.synchronize; $visual; $visual = [Windows.Media.VisualTreeHelper]::GetParent($visual)) {
            $visual.InvalidateMeasure()
        }
        Render-Window $account 'account-signed-in'
        $guestVisible = @($guestControls | Where-Object { Test-ControlVisibility $accountControls[$_] $account.Content })
        $memberVisible = @($memberControls | Where-Object { Test-ControlVisibility $accountControls[$_] $account.Content })
        $syncPosition = $accountControls.synchronize.TranslatePoint([Windows.Point]::new(0, 0), $account.Content)
        $exitPosition = $accountControls.signOut.TranslatePoint([Windows.Point]::new(0, 0), $account.Content)
        $syncDetails = $accountPanel.GetType().GetField('statusSurface', $instanceFlags).GetValue($accountPanel)
        $detailsPosition = $syncDetails.TranslatePoint([Windows.Point]::new(0, 0), $account.Content)
        $statusLabelStart = $accountControls.syncLabel.TranslatePoint([Windows.Point]::new(0, 0), $syncDetails)
        $statusValueStart = $accountControls.status.TranslatePoint([Windows.Point]::new(0, 0), $syncDetails)
        $timeLabelStart = $accountControls.syncTimeLabel.TranslatePoint([Windows.Point]::new(0, 0), $syncDetails)
        $timeValueStart = $accountControls.lastSync.TranslatePoint([Windows.Point]::new(0, 0), $syncDetails)
        $actionGap = $syncPosition.Y - $detailsPosition.Y - $syncDetails.ActualHeight
        $group = $accountPanel.GetType().GetField('accountContent', $instanceFlags).GetValue($accountPanel)
        $viewport = $group.Parent
        $topGap = $group.TranslatePoint([Windows.Point]::new(0, 0), $viewport).Y
        $bottomGap = $viewport.ActualHeight - $topGap - $group.ActualHeight
        Assert-Migration ($topGap -gt 0 -and [Math]::Abs($bottomGap - $topGap - 20) -le 2) `
            'The signed-in identity, status and actions sit ten DIPs above the viewport midpoint.'
        Assert-Migration ($accountControls.accountName.Text -eq $fixtureSession.Nickname -and
            $guestVisible.Count -eq 0 -and $memberVisible.Count -eq $memberControls.Count -and
            $accountControls.syncLabel.Text -eq '同步状态：' -and $accountControls.status.Text -eq $fixtureSyncStatus -and
            $accountControls.syncTimeLabel.Text -eq '同步时间：' -and
            $accountControls.lastSync.Text -eq $fixtureLastSync.ToLocalTime().ToString('MM-dd HH:mm') -and
            $statusLabelStart.X -eq $timeLabelStart.X -and $statusValueStart.X -eq $timeValueStart.X -and
            $statusLabelStart.Y -eq $statusValueStart.Y -and $timeLabelStart.Y -eq $timeValueStart.Y -and $timeLabelStart.Y -gt $statusLabelStart.Y) `
            'A signed-in account aligns sync status and sync time as two label and value rows.'
        $fixtureProperties.LastSyncUtc.SetValue($cloud, $null)
        Invoke-Component $accountPanel 'Refresh'
        Assert-Migration ($accountControls.lastSync.Text -eq '暂无' -and $accountControls.lastSync.Visibility -eq 'Visible') `
            'The sync time row shows a placeholder when a timestamp is unavailable.'
        $fixtureProperties.LastSyncUtc.SetValue($cloud, $fixtureLastSync)
        Invoke-Component $accountPanel 'Refresh'
        Assert-Migration ([Windows.Automation.AutomationProperties]::GetName($accountControls.profile) -eq '编辑资料' -and
            @(Find-Visuals $accountControls.profile.Content ([Windows.Shapes.Path])).Count -gt 0) `
            'The pencil action retains the accessible edit-profile name.'
        $titleRow = $accountControls.profile.Parent
        $titleStart = $accountControls.accountName.TranslatePoint([Windows.Point]::new(0, 0), $titleRow)
        $pencilStart = $accountControls.profile.TranslatePoint([Windows.Point]::new(0, 0), $titleRow)
        $pencilGap = $pencilStart.X - $titleStart.X - $accountControls.accountName.ActualWidth
        Assert-Migration ($pencilGap -ge 2 -and $pencilGap -le 5 -and
            $titleRow.ActualWidth -lt $titleRow.Parent.ActualWidth - 12 -and
            [Math]::Abs(($titleStart.Y + $accountControls.accountName.ActualHeight / 2) -
                        ($pencilStart.Y + $accountControls.profile.ActualHeight / 2)) -le 1) `
            'The edit pencil sits next to the nickname and shares its vertical center.'
        $fixtureNickname = $fixtureSession.Nickname
        $fixtureSession.Nickname = $fixtureNickname * 12
        Invoke-Component $accountPanel 'Refresh'
        for ($visual = $accountControls.accountName; $visual; $visual = [Windows.Media.VisualTreeHelper]::GetParent($visual)) {
            $visual.InvalidateMeasure()
        }
        Render-Window $account 'account-long-nickname'
        $pencilRight = $accountControls.profile.TranslatePoint([Windows.Point]::new($accountControls.profile.ActualWidth, 0), $titleRow.Parent).X
        Assert-Migration ($accountControls.accountName.TextTrimming -eq 'CharacterEllipsis' -and
            $accountControls.profile.ActualWidth -ge 24 -and $pencilRight -le $titleRow.Parent.ActualWidth + 1) `
            'A long nickname trims within the identity row and keeps the full edit target visible.'
        $fixtureSession.Nickname = $fixtureNickname
        Invoke-Component $accountPanel 'Refresh'
        for ($visual = $accountControls.accountName; $visual; $visual = [Windows.Media.VisualTreeHelper]::GetParent($visual)) {
            $visual.InvalidateMeasure()
        }
        Assert-Migration ($accountControls.synchronize.IsEnabled -and $accountControls.synchronize.ActualHeight -gt 0 -and
            $accountControls.synchronize.ActualHeight -eq $accountControls.signOut.ActualHeight -and
            [Math]::Abs($accountControls.synchronize.ActualWidth - $accountControls.signOut.ActualWidth) -le 1 -and
            [Math]::Abs($syncPosition.Y - $exitPosition.Y) -le 1 -and $actionGap -ge 0 -and $actionGap -le 20) `
            'Sync and sign-out are equally sized, aligned, and grouped with the sync details.'
        Invoke-Component $desktopCardTheme 'Apply' @(9)
        Render-Window $account 'account-signed-in-dark'
        $fixtureProperties.Busy.SetValue($cloud, $true)
        Invoke-Component $accountPanel 'Refresh'
        Assert-Migration (-not $accountControls.synchronize.IsEnabled) 'Background sync disables the manual sync action while it is busy.'
        $fixtureProperties.Busy.SetValue($cloud, $false)
        $fixtureProperties.NeedsLogin.SetValue($cloud, $true)
        $expiredMessage = '登录已失效，本机内容已保留，请重新登录'
        $fixtureProperties.Status.SetValue($cloud, $expiredMessage)
        Invoke-Component $accountPanel 'Refresh'
        for ($visual = $accountControls.status; $visual; $visual = [Windows.Media.VisualTreeHelper]::GetParent($visual)) {
            $visual.InvalidateMeasure()
        }
        Render-Window $account 'account-expired'
        Assert-Migration ((Test-ControlVisibility $accountControls.email $account.Content) -and
            (Test-ControlVisibility $accountControls.login $account.Content) -and
            (Test-ControlVisibility $accountControls.signOut $account.Content) -and
            -not (Test-ControlVisibility $accountControls.profile $account.Content) -and
            -not (Test-ControlVisibility $accountControls.synchronize $account.Content) -and
            $accountControls.status.Text -eq $expiredMessage) `
            'An expired session shows the login form and sign-out alongside the error, and hides signed-in actions.'

        $loginSurface = $account.Content
        $layoutCases = @(
            @{ Name = 'default'; Width = $account.Width; Scale = 1.0; Message = $expiredMessage }
            @{ Name = 'narrow at 150%'; Width = $account.MinWidth; Scale = 1.5; Message = $expiredMessage }
            @{ Name = 'long message at 150%'; Width = $account.MinWidth; Scale = 1.5; Message = $expiredMessage * 10 }
        )
        foreach ($case in $layoutCases) {
            $fixtureProperties.Status.SetValue($cloud, $case.Message)
            Invoke-Component $accountPanel 'Refresh'
            [Windows.Media.VisualTreeHelper]::SetRootDpi($loginSurface, [Windows.DpiScale]::new($case.Scale, $case.Scale))
            $size = [Windows.Size]::new($case.Width, $account.MinHeight)
            $loginSurface.Measure($size)
            $loginSurface.Arrange([Windows.Rect]::new($size))
            $loginSurface.UpdateLayout()
            $visibleScrollbars = @(Find-Visuals $loginSurface ([Windows.Controls.Primitives.ScrollBar]) |
                Where-Object { Test-ControlVisibility $_ $loginSurface })
            $clipped = @('email', 'password', 'rememberPassword', 'status', 'login', 'register', 'signOut' | Where-Object {
                $control = $accountControls[$_]
                $position = $control.TranslatePoint([Windows.Point]::new(0, 0), $loginSurface)
                -not (Test-ControlVisibility $control $loginSurface) -or $control.ActualHeight -le 0 -or
                    $position.Y -lt 0 -or $position.Y + $control.ActualHeight -gt $loginSurface.ActualHeight - 1
            })
            Assert-Migration ($account.MinHeight -eq 444 -and $visibleScrollbars.Count -eq 0 -and $clipped.Count -eq 0 -and
                $accountControls.status.ToolTip.Content.Text -eq $case.Message) `
                "The expired login card fits without visible scrollbars at $($case.Name); clipped: $($clipped -join ', ')."
        }
        [Windows.Media.VisualTreeHelper]::SetRootDpi($loginSurface, [Windows.DpiScale]::new(1, 1))
    } finally {
        foreach ($name in $fixtureProperties.Keys) { $fixtureProperties[$name].SetValue($cloud, $originalProperties[$name]) }
        Invoke-Component $desktopCardTheme 'Apply' @($accountTheme)
        Invoke-Component $accountPanel 'Refresh'
    }
    Render-Window $todoWindow 'todos'
    Render-Window $todoEditor 'todo-edit'
    $newTodoLabels = @(Find-Visuals $todoEditor.Content ([Windows.Controls.TextBlock]) | Select-Object -ExpandProperty Text)
    $newTodoButtons = @(Find-Visuals $todoEditor.Content ([Windows.Controls.Button]) | Where-Object Content -in @('取消', '加入待办'))
    Assert-Migration ($newTodoButtons.Count -eq 2 -and $newTodoButtons[1].ActualWidth -gt $newTodoButtons[0].ActualWidth -and
        $newTodoButtons[0].ActualHeight -eq $newTodoButtons[1].ActualHeight -and '备注' -notin $newTodoLabels -and
        '置顶到清单最上方' -notin $newTodoLabels) 'A new todo has weighted footer buttons and only the requested fields.'
    $priorityIcons = @(Find-Visuals $todoEditor.Content ([Windows.Controls.RadioButton]) |
        Where-Object GroupName -eq 'TodoPriority' | ForEach-Object {
            @(Find-Visuals $_ ([Windows.Shapes.Path]))[0].Data.ToString()
        } | Sort-Object -Unique)
    Assert-Migration ($priorityIcons.Count -eq 3) 'The three priorities have different icon geometry without relying on color.'
    $presetChoices = $todoEditor.GetType().GetField('presets', $instanceFlags).GetValue($todoEditor)
    $customFields = $todoEditor.GetType().GetField('customFields', $instanceFlags).GetValue($todoEditor)
    Assert-Migration ($presetChoices[0].IsChecked -and $customFields.Visibility -eq 'Visible' -and $customFields.IsEnabled) `
        'A new todo defaults to Later with active date and time fields.'
    $customFieldHeight = $customFields.ActualHeight
    $presetChoices[2].IsChecked = $true
    Render-Window $todoEditor 'todo-add-no-reminder'
    $onePixel = 1 / [Windows.Media.VisualTreeHelper]::GetDpi($customFields).DpiScaleY
    Assert-Migration (-not $customFields.IsEnabled -and $customFields.Visibility -eq 'Visible' -and
        [Math]::Abs($customFields.ActualHeight - $customFieldHeight) -le $onePixel) `
        'No-reminder mode disables date and time editing without shrinking the form.'
    $presetChoices[3].IsChecked = $true
    Render-Window $todoEditor 'todo-add-custom'
    Assert-Migration ($customFields.IsEnabled -and $customFieldHeight -gt 0 -and
        [Math]::Abs($customFields.ActualHeight - $customFieldHeight) -le $onePixel) `
        'Custom mode enables date and time editing without shifting the form.'
    $repeatButton = $todoEditor.GetType().GetField('repeatButton', $instanceFlags).GetValue($todoEditor)
    $formScrollers = @(Find-Visuals $todoEditor.Content ([Windows.Controls.ScrollViewer]) | Where-Object {
        $_.IsAncestorOf($repeatButton)
    })
    $fieldsBottom = $customFields.TranslatePoint([Windows.Point]::new(0, $customFields.ActualHeight), $todoEditor.Content).Y
    $buttonsTop = $newTodoButtons[0].TranslatePoint([Windows.Point]::new(0, 0), $todoEditor.Content).Y
    Assert-Migration ($formScrollers.Count -eq 0 -and $customFields.ActualHeight -gt 0 -and $fieldsBottom -le $buttonsTop -and
        $todoEditor.MinHeight -ge $todoEditor.Height) 'The complete todo form fits at its default height without a scrolling container.'
    $repeatMenu = $repeatButton.ContextMenu
    $repeatItems = @($repeatMenu.Items | Where-Object { $_ -is [Windows.Controls.MenuItem] -and $_.MinHeight -le 28 })
    $repeatLabels = @($repeatItems | ForEach-Object { [Windows.Automation.AutomationProperties]::GetName($_) })
    Assert-Migration ($repeatItems.Count -eq 4 -and $repeatItems[0].IsChecked -and
        ($repeatLabels -join ',') -eq '不重复,每天,工作日,每周') 'Repeat uses a compact menu with a clear current selection.'
    $todoInput = $todoEditor.GetType().GetField('content', $instanceFlags).GetValue($todoEditor)
    $todoInput.Clear()
    Invoke-Component $todoEditor 'Commit'
    Render-Window $todoEditor 'todo-validation'
    $validation = $todoEditor.GetType().GetField('status', $instanceFlags).GetValue($todoEditor)
    $fieldsBottom = $customFields.TranslatePoint([Windows.Point]::new(0, $customFields.ActualHeight), $todoEditor.Content).Y
    $buttonsTop = $newTodoButtons[0].TranslatePoint([Windows.Point]::new(0, 0), $todoEditor.Content).Y
    Assert-Migration ($validation.Visibility -eq 'Visible' -and $validation.Text -ne '' -and $fieldsBottom -le $buttonsTop) `
        'Validation stays visible without crowding the date fields or footer.'
    $todoInput.Text = 'Example'
    $editorPlacement = $assembly.GetType('KimNotes.Windows.Todos.TodoEditorPlacement', $true)
    $workArea = [Windows.Rect]::new(0, 0, 1200, 800)
    $editorSize = [Windows.Size]::new($todoEditor.Width, $todoEditor.Height)
    $rightOfOwner = Invoke-Component $editorPlacement 'GetPosition' @([Windows.Rect]::new(400, 100, 301, 401), $workArea, $editorSize, [double]12, [double]36)
    $leftOfOwner = Invoke-Component $editorPlacement 'GetPosition' @([Windows.Rect]::new(860, 100, 301, 401), $workArea, $editorSize, [double]12, [double]36)
    Assert-Migration ($todoEditor.Width -eq $todoWindow.Width -and $todoEditor.Height -le $todoWindow.Height -and $rightOfOwner.X -gt 701 -and
        $leftOfOwner.X + $editorSize.Width -lt 860) 'A new todo keeps its compact size and opens on whichever side fits.'
    $narrowArea = [Windows.Rect]::new(-620, -40, 560, 480)
    $narrowOwner = [Windows.Rect]::new(-510, -20, 301, 401)
    $offsetEditor = Invoke-Component $editorPlacement 'GetPosition' @($narrowOwner, $narrowArea, $editorSize, [double]12, [double]36)
    Assert-Migration ($offsetEditor -ne $narrowOwner.TopLeft -and
        $narrowArea.Contains([Windows.Rect]::new($offsetEditor, $editorSize))) 'A new todo stays within a narrow secondary display and avoids the exact owner position.'

    $priorityType = $assembly.GetType('KimNotes.utils.TodoPriority', $true)
    $important = [Enum]::Parse($priorityType, 'Important')
    $creationTime = [DateTime]::new([DateTime]::Now.Year, 12, 2, 14, 35, 0, [DateTimeKind]::Local)
    $existingEditor = New-Component 'KimNotes.Windows.Todos.TodoEditor' @('Existing todo', $dueTime, $noRepeat, $true, $false, $important, $creationTime)
    Render-Window $existingEditor 'todo-edit-existing'
    $existingLabels = @(Find-Visuals $existingEditor.Content ([Windows.Controls.TextBlock]))
    $existingButtons = @(Find-Visuals $existingEditor.Content ([Windows.Controls.Button]) | Where-Object Content -in @('取消', '保存'))
    Assert-Migration ($existingEditor.Width -eq $todoEditor.Width -and
        $existingButtons.Count -eq 2 -and $existingButtons[0].ActualHeight -eq $newTodoButtons[0].ActualHeight -and
        @($existingLabels | Where-Object Text -match '备注|置顶').Count -eq 0) `
        'Editing a todo keeps the compact form and matching footer buttons, with no notes or pin controls.'
    $creationLabel = $existingLabels | Where-Object Text -eq '创建于 12月2日 14:35'
    $saveButton = $existingButtons | Where-Object Content -eq '保存'
    Assert-Migration ($null -ne $creationLabel -and -not $creationLabel.Focusable -and
        @($newTodoLabels | Where-Object { $_.StartsWith('创建于') }).Count -eq 0) `
        'Only editing an existing todo displays its recorded creation time as read-only text.'
    $existingFields = $existingEditor.GetType().GetField('customFields', $instanceFlags).GetValue($existingEditor)
    $editorBottom = $existingFields.TranslatePoint([Windows.Point]::new(0, $existingFields.ActualHeight), $existingEditor.Content).Y
    $creationTop = $creationLabel.TranslatePoint([Windows.Point]::new(0, 0), $existingEditor.Content).Y
    $creationBottom = $creationTop + $creationLabel.ActualHeight
    $saveTop = $saveButton.TranslatePoint([Windows.Point]::new(0, 0), $existingEditor.Content).Y
    Assert-Migration ($editorBottom -le $creationTop -and $creationBottom -le $saveTop -and
        $creationLabel.Foreground -eq $app.Resources['CardTheme.Icon']) `
        'The creation line follows the theme and fits between the schedule controls and the Save button.'
    $unknownEditor = New-Component 'KimNotes.Windows.Todos.TodoEditor' @('Legacy todo', $null, $noRepeat, $true, $false, $important, [DateTime]::MinValue)
    Render-Window $unknownEditor 'todo-edit-unknown-created'
    Assert-Migration (@(Find-Visuals $unknownEditor.Content ([Windows.Controls.TextBlock]) |
        Where-Object Text -like '创建于*').Count -eq 0) 'Missing creation timestamps are not replaced with a guessed date.'

    # Verify TodoEditor defaults linkage and strict same-day midnight clamp.
    $editorType = $todoEditor.GetType()
    $lateEvening = [DateTime]::new(2026, 12, 29, 23, 45, 0, [DateTimeKind]::Local)
    $cappedLate = Invoke-Component $editorType 'ComputeLaterTime' @($lateEvening, 30)
    $beforeMidnight = [DateTime]::new(2026, 12, 29, 23, 59, 40, [DateTimeKind]::Local)
    $cappedSec = Invoke-Component $editorType 'ComputeLaterTime' @($beforeMidnight, 5)
    $midday = [DateTime]::new(2026, 12, 29, 14, 10, 10, [DateTimeKind]::Local)
    $exact15 = Invoke-Component $editorType 'ComputeLaterTime' @($midday, 15)
    Assert-Migration ($cappedLate -eq [DateTime]::new(2026, 12, 29, 23, 59, 0, [DateTimeKind]::Local) -and
        $cappedSec -eq [DateTime]::new(2026, 12, 29, 23, 59, 0, [DateTimeKind]::Local) -and
        $exact15 -eq [DateTime]::new(2026, 12, 29, 14, 25, 0, [DateTimeKind]::Local)) `
        'ComputeLaterTime adds exact minutes and never rolls past 23:59 on the current day.'

    $savedTodoReminder = $config.GetMethod('GetConfigValue', $staticFlags).Invoke($null, @('todoDefaultReminder'))
    $savedTodoPriority = $config.GetMethod('GetConfigValue', $staticFlags).Invoke($null, @('todoDefaultPriority'))
    $priorityProp = $editorType.GetProperty('Priority', $instanceFlags)
    try {
        $config.GetMethod('SetConfigValue', $staticFlags).Invoke($null, @('todoDefaultReminder', 'none'))
        $config.GetMethod('SetConfigValue', $staticFlags).Invoke($null, @('todoDefaultPriority', 'important'))
        $noneDefaultEditor = New-Component 'KimNotes.Windows.Todos.TodoEditor' @('No reminder draft', $null, $noRepeat, $false, $false)
        $nonePresets = $editorType.GetField('presets', $instanceFlags).GetValue($noneDefaultEditor)
        Assert-Migration ($nonePresets[2].IsChecked -and $priorityProp.GetValue($noneDefaultEditor) -eq $important) `
            'TodoEditor preselects NoReminder and Important when configured as defaults.'
        $noneDefaultEditor.Close()

        $config.GetMethod('SetConfigValue', $staticFlags).Invoke($null, @('todoDefaultReminder', 'custom:45'))
        $config.GetMethod('SetConfigValue', $staticFlags).Invoke($null, @('todoDefaultPriority', 'urgent'))
        $urgent = [Enum]::Parse($priorityType, 'Urgent')
        $customDefaultEditor = New-Component 'KimNotes.Windows.Todos.TodoEditor' @('Custom 45 draft', $null, $noRepeat, $false, $false)
        $customPresets = $editorType.GetField('presets', $instanceFlags).GetValue($customDefaultEditor)
        $laterTip = $customPresets[0].ToolTip.Content
        Assert-Migration ($customPresets[0].IsChecked -and $priorityProp.GetValue($customDefaultEditor) -eq $urgent -and
            $laterTip -like '*45 分钟后*') `
            'TodoEditor preselects Later (45m tooltip) and Urgent when configured as custom defaults.'
        $customDefaultEditor.Close()
    } finally {
        $config.GetMethod('SetConfigValue', $staticFlags).Invoke($null, @('todoDefaultReminder', $savedTodoReminder))
        $config.GetMethod('SetConfigValue', $staticFlags).Invoke($null, @('todoDefaultPriority', $savedTodoPriority))
    }

    $reception = New-Component 'KimNotes.FileTransferReception' @($cloud, $null)
    $receptionType = $reception.GetType()
    Assert-Migration ($null -eq $assembly.GetType('KimNotes.LanTransferReceiver', $false) -and
        $null -eq $receptionType.GetMethod('WaitForLanAsync', $instanceFlags) -and
        $null -ne $receptionType.GetMethod('WaitForAccountAsync', $instanceFlags)) `
        'WPF keeps account-authenticated reception without the legacy LAN listener.'
    $transferSession = New-Component 'KimNotes.Windows.Transfer.TransferSession' @($reception, $null)
    $clipboardFixture = [Func[string]]{ return '  abcd2345  ' }
    $transferWindow = New-Component 'KimNotes.Windows.Transfer.TransferWindow' @($transferSession, $clipboardFixture)
    Assert-Migration ($transferWindow.Width -eq 316 -and $transferWindow.Height -eq 416) 'File transfer opens at its card dimensions.'
    $transferType = $transferWindow.GetType()
    Render-Window $transferWindow 'transfer-send'
    $sendTab = $transferType.GetField('sendTab', $instanceFlags).GetValue($transferWindow)
    $receiveTab = $transferType.GetField('receiveTab', $instanceFlags).GetValue($transferWindow)
    $modeRow = $sendTab.Parent
    $dropArea = $transferType.GetField('chooseFiles', $instanceFlags).GetValue($transferWindow)
    $transferFooter = $transferType.GetField('footer', $instanceFlags).GetValue($transferWindow)
    $folderAction = $dropArea.Children[1].Children[2].Inlines | Where-Object { $_ -is [Windows.Documents.Hyperlink] }
    $fileActions = $transferFooter.Children[1].Children[0]
    $pickupHint = $transferFooter.Children[1].Children[1].Children[1]
    Assert-Migration ($transferWindow.Title -eq '文件互传' -and $dropArea.Visibility -eq 'Visible') `
        'The file transfer window opens directly on the send page.'
    Assert-Migration ($sendTab.Parent -eq $receiveTab.Parent -and $modeRow.Parent -is [Windows.Controls.DockPanel] -and
        $sendTab.BorderThickness.Left -gt 0 -and $receiveTab.BorderThickness.Left -gt 0 -and
        $sendTab.ActualWidth -eq $receiveTab.ActualWidth -and $sendTab.ActualHeight -eq $receiveTab.ActualHeight -and
        $sendTab.Background.Color -ne $receiveTab.Background.Color -and $sendTab.BorderBrush.Color -ne $receiveTab.BorderBrush.Color) `
        'Transfer modes use two separate buttons with a distinct selection.'
    $activeModeFill = $sendTab.Background.Color
    $inactiveModeFill = $receiveTab.Background.Color
    Assert-Migration ($folderAction -and $folderAction.Inlines.FirstInline.Text -eq '选择文件夹' -and $dropArea.AllowDrop -and
        $dropArea.Children[0].StrokeDashArray.Count -gt 0 -and $fileActions.Children.Count -eq 1 -and
        $fileActions.Children[0].Content -eq '选择文件' -and $pickupHint.Text.Contains('8 位取件码')) `
        'The send layout provides a folder link in its dashed drop area and one full width file action with the real pickup-code length.'
    $transferApi = $cloud.GetType().GetField('api', $instanceFlags).GetValue($cloud)
    $transferHttp = $transferApi.GetType().GetField('client', $instanceFlags).GetValue($transferApi)
    $originalTransferAddress = $transferHttp.BaseAddress
    $originalTransferIdentity = $sessionProperty.GetValue($cloud)
    $currentCloudProperty = $cloud.GetType().GetProperty('Current', $staticFlags)
    $originalCurrentCloud = $currentCloudProperty.GetValue($null)
    $transferIdentity = New-Component 'KimNotes.utils.CloudSession'
    $transferIdentity.ProtocolVersion = 2
    $transferIdentity.SessionId = [guid]::NewGuid().ToString()
    $priorDropContext = [Threading.SynchronizationContext]::Current
    $dropWindow = $dropSession = $dropReception = $null
    try {
        if ($null -eq $originalTransferAddress) { $transferHttp.BaseAddress = [uri]'https://transfer-fixture.invalid/' }
        $sessionProperty.SetValue($cloud, $transferIdentity)
        $currentCloudProperty.SetValue($null, $cloud)
        $dropReception = New-Component 'KimNotes.FileTransferReception' @($cloud, $null)
        $dropSession = New-Component 'KimNotes.Windows.Transfer.TransferSession' @($dropReception, $null)
        $dropWindow = New-Component 'KimNotes.Windows.Transfer.TransferWindow' @($dropSession, $clipboardFixture)
        Render-Window $dropWindow 'transfer-drag'
        $dropCard = $transferType.GetField('chooseFiles', $instanceFlags).GetValue($dropWindow)
        $dropTab = $transferType.GetField('sendTab', $instanceFlags).GetValue($dropWindow)
        $dispatcher = [Windows.Threading.Dispatcher]::CurrentDispatcher
        [Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new($dispatcher))
        $eventCtor = [Windows.DragEventArgs].GetConstructors($instanceFlags) | Where-Object { $_.GetParameters().Count -eq 5 }
        $transferState = $dropSession.GetType()
        $transferBusy = $transferState.GetProperty('Busy', $instanceFlags)
        $transferFailed = $transferState.GetProperty('Failed', $instanceFlags)
        $transferStatus = $transferState.GetProperty('Status', $instanceFlags)
        function Raise-TransferDrag($Source, $Payload, $Event, [Windows.Point]$Point,
            [Windows.DragDropEffects]$AllowedEffects = [Windows.DragDropEffects]::All) {
            $eventArgs = $eventCtor.Invoke(@($Payload, [Windows.DragDropKeyStates]::LeftMouseButton, $AllowedEffects, $Source, $Point))
            $eventArgs.RoutedEvent = $Event
            $Source.RaiseEvent($eventArgs)
            return $eventArgs
        }
        $dropFixtureFolder = Join-Path $testDirectory 'transfer-drop-folder'
        $dropFixtureFile = Join-Path $testDirectory 'transfer-drop-file.txt'
        $null = [IO.Directory]::CreateDirectory($dropFixtureFolder)
        [IO.File]::WriteAllText($dropFixtureFile, 'fixture')
        $dropPaths = [Collections.Specialized.StringCollection]::new()
        $dropPaths.AddRange(@($dropFixtureFile, $dropFixtureFolder))
        $shellDrop = [Windows.DataObject]::new()
        $shellDrop.SetFileDropList($dropPaths)
        $dropLabel = $dropCard.Children[1].Children[2]
        $inside = [Windows.Point]::new(3, 3)
        $enter = Raise-TransferDrag $dropLabel $shellDrop ([Windows.DragDrop]::PreviewDragEnterEvent) $inside
        Assert-Migration ($dropWindow.AllowDrop -and $enter.Handled -and $enter.Effects -eq 'Copy' -and
            $dropCard.Children[0].Stroke -eq $app.Resources['CardTheme.Accent']) `
            'A shell file and folder entering over the drop card text gets Copy immediately and highlights the card.'
        $over = Raise-TransferDrag $dropLabel $shellDrop ([Windows.DragDrop]::PreviewDragOverEvent) $inside ([Windows.DragDropEffects]::Move)
        Assert-Migration ($over.Handled -and $over.Effects -eq 'None' -and
            $dropCard.Children[0].Stroke -eq $app.Resources['CardTheme.Line']) `
            'A source that disallows Copy cannot move files into the transfer card.'
        $outside = Raise-TransferDrag $dropTab $shellDrop ([Windows.DragDrop]::PreviewDropEvent) $inside
        Assert-Migration ($outside.Handled -and $outside.Effects -eq 'None' -and -not $transferBusy.GetValue($dropSession)) `
            'Dropping on the send tab outside the dashed card never starts a transfer.'
        $plainText = [Windows.DataObject]::new([Windows.DataFormats]::Text, 'not a file')
        $plain = Raise-TransferDrag $dropLabel $plainText ([Windows.DragDrop]::PreviewDragEnterEvent) $inside
        Assert-Migration ($plain.Handled -and $plain.Effects -eq 'None') 'The drop card rejects dragged text.'
        # A missing last file makes the real send path stop during local preparation, before any network call.
        $null = $dropPaths.Add((Join-Path $testDirectory 'missing-transfer-drop-file.txt'))
        $shellDrop.SetFileDropList($dropPaths)
        $drop = Raise-TransferDrag $dropLabel $shellDrop ([Windows.DragDrop]::PreviewDropEvent) $inside
        $dropDeadline = [DateTime]::UtcNow.AddSeconds(5)
        while ($transferBusy.GetValue($dropSession) -and [DateTime]::UtcNow -lt $dropDeadline) {
            $dispatcher.Invoke([Windows.Threading.DispatcherPriority]::ApplicationIdle, [Action]{})
            Start-Sleep -Milliseconds 5
        }
        Assert-Migration ($drop.Handled -and $drop.Effects -eq 'Copy' -and -not $transferBusy.GetValue($dropSession) -and
            $transferFailed.GetValue($dropSession) -and
            $transferStatus.GetValue($dropSession).Contains('missing-transfer-drop-file.txt')) `
            'A drop on the card forwards shell file and folder paths to the existing send preparation.'
    } finally {
        if ($dropWindow) { Invoke-Component $dropWindow 'CloseForSession' }
        if ($dropSession) { $dropSession.Dispose() }
        if ($dropReception) { $dropReception.Dispose() }
        [Threading.SynchronizationContext]::SetSynchronizationContext($priorDropContext)
        $sessionProperty.SetValue($cloud, $originalTransferIdentity)
        $currentCloudProperty.SetValue($null, $originalCurrentCloud)
        if ($null -eq $originalTransferAddress) { $transferHttp.BaseAddress = $null }
    }
    $surface = $transferWindow.Content
    $fileButton = $fileActions.Children[0]
    $transferSizes = @(
        [Windows.Size]::new($transferWindow.Width, $transferWindow.Height),
        [Windows.Size]::new($transferWindow.MinWidth, $transferWindow.MinHeight),
        [Windows.Size]::new($transferWindow.Width + 60, $transferWindow.Height + 75)
    )
    $sendButtonBounds = @{}
    foreach ($bounds in $transferSizes) {
        $surface.Measure($bounds)
        $surface.Arrange([Windows.Rect]::new($bounds))
        $surface.UpdateLayout()
        $dropTop = $dropArea.TranslatePoint([Windows.Point]::new(0, 0), $surface)
        $tabsBottom = $modeRow.TranslatePoint([Windows.Point]::new(0, $modeRow.ActualHeight), $surface).Y
        $footerTop = $transferFooter.TranslatePoint([Windows.Point]::new(0, 0), $surface).Y
        Assert-Migration ($dropTop.X -eq 14 -and $dropArea.ActualWidth -eq ($bounds.Width - 28) -and
            $dropTop.Y - $tabsBottom -eq 10 -and $footerTop - $dropTop.Y - $dropArea.ActualHeight -eq 10 -and
            $dropArea.ActualHeight -gt 175) "The send area grows vertically and keeps 10 DIP gaps at $bounds."
        $sendButtonBounds[$bounds] = [Windows.Rect]::new($fileButton.TranslatePoint([Windows.Point]::new(0, 0), $surface), $fileButton.RenderSize)
    }
    Invoke-Component $transferWindow 'SetMode' @($true)
    Render-Window $transferWindow 'transfer-receive'
    Assert-Migration ($receiveTab.Background.Color -eq $activeModeFill -and $sendTab.Background.Color -eq $inactiveModeFill) `
        'The selected appearance follows the active transfer mode.'
    $codeInput = $transferType.GetField('codeInput', $instanceFlags).GetValue($transferWindow)
    $pickupButton = $transferType.GetField('takeButton', $instanceFlags).GetValue($transferWindow)
    Assert-Migration ($transferFooter.Children[1].Children[1].Visibility -eq 'Hidden' -and
        $pickupButton.FontWeight -eq $fileButton.FontWeight) 'The receive footer reserves the hint space and matches the send action styling.'
    foreach ($bounds in $transferSizes) {
        $surface.Measure($bounds)
        $surface.Arrange([Windows.Rect]::new($bounds))
        $surface.UpdateLayout()
        $pickupBounds = [Windows.Rect]::new($pickupButton.TranslatePoint([Windows.Point]::new(0, 0), $surface), $pickupButton.RenderSize)
        Assert-Migration ($pickupBounds -eq $sendButtonBounds[$bounds] -and $pickupButton.ActualHeight -eq 36) `
            "Send and receive actions occupy the same fixed-height position at $bounds."
    }
    Render-Window $transferWindow 'transfer-receive'
    Assert-Migration ($pickupButton.IsEnabled -and $pickupButton.Content -eq '粘贴取件码' -and $codeInput.Text.Length -eq 0) `
        'An empty pickup field offers a working paste button.'
    $pickupButton.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent, $pickupButton))
    $surface.UpdateLayout()
    Assert-Migration ($codeInput.Text -eq 'ABCD2345' -and $pickupButton.Content -eq '接收文件' -and -not $transferSession.Busy) `
        'Pasting fills and normalizes the pickup code without starting a transfer.'
    $receiveBounds = [Windows.Rect]::new($pickupButton.TranslatePoint([Windows.Point]::new(0, 0), $surface), $pickupButton.RenderSize)
    Assert-Migration ($receiveBounds -eq $sendButtonBounds[$transferSizes[0]]) 'Changing from paste to receive leaves the primary action in place.'
    Assert-Migration ($codeInput.ContextMenu.Template -ne $null -and
        @($codeInput.ContextMenu.Items | Where-Object { [Windows.Automation.AutomationProperties]::GetName($_) -eq '粘贴' }).Count -eq 1 -and
        @($codeInput.ContextMenu.Items | Where-Object { $_.Command -eq [Windows.Input.ApplicationCommands]::Copy -and $_.CommandTarget -eq $codeInput }).Count -eq 1) `
        'The pickup input has a styled menu with paste and a copy command targeted to the input.'

    Invoke-Component $transferWindow 'SetMode' @($false)
    $transferSessionType = $transferSession.GetType()
    $activeTransfer = [Threading.CancellationTokenSource]::new()
    $operationField = $transferSessionType.GetField('operation', $instanceFlags)
    $codeProperty = $transferSessionType.GetProperty('Code', $instanceFlags)
    $renderTransfer = $transferType.GetMethod('Render', ($instanceFlags -bor [Reflection.BindingFlags]::DeclaredOnly))
    try {
        $operationField.SetValue($transferSession, $activeTransfer)
        $codeProperty.SetValue($transferSession, 'ABCD2345')
        $renderTransfer.Invoke($transferWindow, @())
        Render-Window $transferWindow 'transfer-waiting'
        $pendingButtons = @($transferFooter.Children[1].Children)
        $pendingWidths = $pendingButtons.ActualWidth | Measure-Object -Maximum -Minimum
        Assert-Migration (($pendingButtons.Content -join ',') -eq '取消,后台传输,复制取件码' -and
            @($pendingButtons | Where-Object { $_.ActualHeight -ne 36 }).Count -eq 0 -and
            $pendingWidths.Maximum - $pendingWidths.Minimum -le 1 -and
            $transferType.GetProperty('ShouldHideOnClose', $instanceFlags).GetValue($transferWindow)) `
            'The waiting pickup code offers background transfer and closes to the background.'
    } finally {
        $operationField.SetValue($transferSession, $null)
        $codeProperty.SetValue($transferSession, $null)
        $activeTransfer.Dispose()
        $renderTransfer.Invoke($transferWindow, @())
    }

    $toolbarButtons = @($blank.FindName('ToolbarButtons').Children | Where-Object { $_ -is [Windows.Controls.Primitives.ButtonBase] })
    $toolbarLabels = @($toolbarButtons | ForEach-Object { [Windows.Automation.AutomationProperties]::GetName($_) })
    Assert-Migration (($toolbarLabels -join ',') -ceq '标注重点,删除线,项目符号（圆点）,待办清单,翻译,截屏,桌面工具' -and
        ($toolbarButtons | ForEach-Object { [Windows.Controls.Grid]::GetColumn($_) }) -join ',' -eq '0,1,2,4,5,6,7') `
        'The toolbar lists three formatting actions followed by four tools in the same visual and keyboard order.'
    $distinctTips = [Collections.Generic.HashSet[Windows.Controls.ToolTip]]::new()
    foreach ($button in $toolbarButtons) {
        $label = [Windows.Automation.AutomationProperties]::GetName($button)
        $tip = $button.ToolTip
        $help = switch ($label) {
            '待办清单' { '待办清单（选中文字可新增待办）' }
            '项目符号（圆点）' { '项目符号' }
            default { $label }
        }
        Assert-Migration ($tip -is [Windows.Controls.ToolTip] -and $tip.Content -ceq $help -and $distinctTips.Add($tip) -and
            [Windows.Controls.ToolTipService]::GetShowOnDisabled($button)) `
            "Toolbar action '$label' has its own help, including while disabled."
    }
    $formattingPreferences = @{
        editorFontSize = '20'
        editorFontColor = 'green'
        editorListStyle = 'number'
        editorEmphasisColor = 'blue'
    }
    $originalFormattingPreferences = @{}
    try {
        foreach ($key in $formattingPreferences.Keys) {
            $originalFormattingPreferences[$key] = Invoke-Component $config 'GetConfigValue' @($key)
            Invoke-Component $config 'SetConfigValue' @($key, $formattingPreferences[$key])
        }
        $setConfigValues = $config.GetMethod('SetConfigValues', $staticFlags)
        $applyFont = [Func[Collections.Generic.Dictionary[string,string],string]]({
            param($changedSettings)
            $null = $setConfigValues.Invoke($null, @($changedSettings))
            return $null
        }.GetNewClosure())
        $storedFormat = New-Component 'KimNotes.Windows.Settings.SettingsWindow' @($applyFont, $null, $null)
        $initialFontNote = New-Component 'KimNotes.Windows.Notes.NoteWindow'
        try {
            $storedDraft = Invoke-Component $storedFormat 'ReadDraft'
            $storedSample = $settingsType.GetField('bodySample', $instanceFlags).GetValue($storedFormat)
            $initialEditor = $initialFontNote.FindName('Editor')
            Assert-Migration ($storedDraft['editorListStyle'] -eq 'number' -and
                $storedDraft['editorFontSize'] -eq '18' -and $storedDraft['editorFontColor'] -eq 'green' -and
                $storedDraft['editorEmphasisColor'] -eq 'blue' -and
                -not $settingsType.GetField('saveButton', $instanceFlags).GetValue($storedFormat).IsEnabled) `
                'Settings map the saved 20 DIP preference to large while keeping the draft clean.'
            Assert-Migration ($storedSample.FontSize -eq 18 -and $initialEditor.FontSize -eq $storedSample.FontSize -and
                $initialEditor.FontFamily.Source -ceq $storedSample.FontFamily.Source -and
                [Windows.Media.TextOptions]::GetTextFormattingMode($storedSample) -eq 'Ideal') `
                'The settings preview and a newly initialized editor use the same font family and saved size.'
            $sizeEditor = $settingsType.GetField('sizeInput', $instanceFlags).GetValue($storedFormat)
            $sizeEditor.Text = '23'
            Invoke-Component $storedFormat 'SaveSettings' @($false)
            Invoke-Component $config 'InitSettings'
            Assert-Migration ((Invoke-Component $storedFormat 'ReadDraft')['editorFontSize'] -ceq 'custom:23' -and
                (Invoke-Component $config 'GetConfigValue' @('editorFontSize')) -ceq 'custom:23' -and
                -not $settingsType.GetField('saveButton', $instanceFlags).GetValue($storedFormat).IsEnabled) 'Saving commits the custom size across initialization and clears the dirty flag.'
        } finally { $storedFormat.Close(); $initialFontNote.DiscardAndClose() }
        $fontProbe = New-Component 'KimNotes.Windows.Notes.NoteWindow'
        $fontReopened = $null
        $webFontProbe = $null
        try {
            Invoke-Component $fontProbe 'Connect' @($notes, $null, $null)
            $probeEditor = $fontProbe.FindName('Editor')
            $plain = [Windows.Documents.Run]::new('default')
            $custom = [Windows.Documents.Run]::new('custom')
            $custom.FontSize = 32
            $custom.Foreground = [Windows.Media.Brushes]::Magenta
            $fixedSize = [Windows.Documents.Run]::new('fixed')
            $fixedSize.FontSize = 16
            $fixedMedium = [Windows.Documents.Run]::new('fixed medium')
            $fixedMedium.FontSize = 14
            $paragraph = [Windows.Documents.Paragraph]::new()
            $paragraph.Inlines.Add($plain)
            $paragraph.Inlines.Add($custom)
            $paragraph.Inlines.Add($fixedSize)
            $paragraph.Inlines.Add($fixedMedium)
            $probeEditor.Document.Blocks.Clear()
            $probeEditor.Document.Blocks.Add($paragraph)
            $formatting = $assembly.GetType('KimNotes.Windows.Notes.NoteFormatting', $true)
            Invoke-Component $fontProbe 'ApplyNoteTheme' @(0)
            $green = Invoke-Component $formatting 'BodyInk' @('green', $allThemes[0])
            Assert-Migration ($plain.FontSize -eq 23 -and $plain.Foreground.Color -eq $green.Color -and
                $custom.FontSize -eq 32 -and $custom.Foreground.Color -eq [Windows.Media.Colors]::Magenta) `
                'The live editor applies saved defaults to ordinary text while retaining explicit rich formatting.'
            Invoke-Component $fontProbe 'ApplyNoteTheme' @(0)
            $newFontNote = New-Component 'KimNotes.Windows.Notes.NoteWindow'
            try {
                Invoke-Component $newFontNote 'Connect' @($notes, $null, $null)
                Assert-Migration ($plain.FontSize -eq 23 -and $custom.FontSize -eq 32 -and
                    $newFontNote.FindName('Editor').FontSize -eq 23) 'Open and newly created notes use the exact custom size without overwriting explicit text.'
                Invoke-Component $config 'SetConfigValue' @('editorFontSize', 'custom:36')
                Invoke-Component $newFontNote 'ApplyNoteTheme' @(0)
                $largeEditor = $newFontNote.FindName('Editor')
                $largeEditor.AppendText('Two digits')
                [Windows.Documents.EditingCommands]::ToggleNumbering.Execute($null, $largeEditor)
                $largeList = $largeEditor.Document.Blocks.FirstBlock
                $largeList.StartIndex = 99
                $largeEditor.Foreground = [Windows.Media.Brushes]::Black
                Render-Window $newFontNote 'numbered-list-large-font'
                $nativeIndent = $largeList.Padding.Left
                $markerInk = @(foreach ($extra in 0, 8) {
                    $largeList.Padding = [Windows.Thickness]::new(($nativeIndent + $extra), 0, 0, 0)
                    $newFontNote.Content.UpdateLayout()
                    $bodyStart = $largeList.ListItems.FirstListItem.Blocks.FirstBlock.ContentStart.GetCharacterRect(
                        [Windows.Documents.LogicalDirection]::Forward)
                    $width = [int][Math]::Floor($bodyStart.X - 1)
                    $height = [int][Math]::Ceiling($bodyStart.Bottom)
                    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($width, $height, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
                    $bitmap.Render($largeEditor)
                    $stride = $width * 4
                    $pixels = [byte[]]::new($stride * $height)
                    $bitmap.CopyPixels($pixels, $stride, 0)
                    $columns = for ($x = 0; $x -lt $width; $x++) {
                        $ink = 0
                        for ($y = 0; $y -lt $height; $y++) {
                            $index = $y * $stride + $x * 4
                            if ($pixels[$index] -lt 100 -and $pixels[$index + 3] -gt 100) { $ink++ }
                        }
                        if ($ink -gt 0) { '{0}:{1}' -f ($x - $extra), $ink }
                    }
                    $columns -join ','
                })
                Assert-Migration ($markerInk[0].Length -gt 0 -and $markerInk[0] -ceq $markerInk[1]) `
                    'The compact indent renders both digits identically to the wider reference at the maximum custom size.'
            } finally { $newFontNote.DiscardAndClose() }
            $probePath = Join-Path $testDirectory 'font-preferences.rtf'
            $probeStream = [IO.File]::Create($probePath)
            try { Invoke-Component $rtfReader 'Write' @($probeEditor.Document, $probeStream) }
            finally { $probeStream.Dispose() }
            Invoke-Component $config 'SetConfigValue' @('editorFontSize', 'custom:21')
            Invoke-Component $config 'SetConfigValue' @('editorFontColor', 'purple')
            $fontReopened = New-Component 'KimNotes.Windows.Notes.NoteWindow'
            Invoke-Component $fontReopened 'Connect' @($notes, $probePath, $null)
            $reloaded = $fontReopened.FindName('Editor')
            $themeId = $fontReopened.GetType().GetField('themeId', $instanceFlags).GetValue($fontReopened)
            $savedInk = Invoke-Component $formatting 'BodyInk' @('green', $allThemes[$themeId])
            $runs = @{}
            $forward = [Windows.Documents.LogicalDirection]::Forward
            for ($p = $reloaded.Document.ContentStart; $p; $p = $p.GetNextContextPosition($forward)) {
                if ($p.GetPointerContext($forward) -eq 'Text') { $runs[$p.GetTextInRun($forward)] = $p.Parent }
            }
            Assert-Migration ($runs['default'].FontSize -eq 23 -and $reloaded.FontSize -eq 23 -and $runs['default'].Foreground.Color -eq $savedInk.Color -and
                $runs['custom'].FontSize -eq 32 -and $runs['custom'].Foreground.Color -eq [Windows.Media.Colors]::Magenta -and
                $runs['fixed'].FontSize -eq 16 -and $runs['fixed'].Foreground.Color -eq $savedInk.Color -and
                $runs['fixed medium'].FontSize -eq 14 -and $runs['fixed medium'].Foreground.Color -eq $savedInk.Color) `
                'Reopening an RTF retains its original body ink and size and all explicit formatting after changing defaults.'

            $cloudDocuments = $assembly.GetType('KimNotes.utils.CloudDocuments', $true)
            $webText = [Newtonsoft.Json.Linq.JObject]::Parse('{"title":"Web note title","text":"Web note text"}')
            $importMethod = $cloudDocuments.GetMethod('Import', $staticFlags)
            $import = $importMethod.Invoke($null, @($webText, $null, $null, [Threading.CancellationToken]::None))
            $webNotePath = Join-Path $testDirectory 'web-font-preferences.rtf'
            [IO.File]::WriteAllText($webNotePath, $import.GetAwaiter().GetResult())
            $webFontProbe = New-Component 'KimNotes.Windows.Notes.NoteWindow'
            Invoke-Component $webFontProbe 'Connect' @($notes, $webNotePath, $null)
            $webDoc = $webFontProbe.FindName('Editor').Document
            Assert-Migration ($webDoc.Blocks.FirstBlock.Inlines.FirstInline.FontSize -eq 21 -and
                $webDoc.Blocks.LastBlock.Inlines.FirstInline.FontSize -eq 21) `
                'Imported plain web notes inherit the configured desktop font size on open.'
        } finally {
            if ($webFontProbe) { $webFontProbe.DiscardAndClose() }
            if ($fontReopened) { $fontReopened.DiscardAndClose() }
            $fontProbe.DiscardAndClose()
        }
        Invoke-Component $blank 'RefreshFormattingSelection'
        $bulletButton = $blank.FindName('BulletButton')
        $boldButton = $blank.FindName('BoldButton')
        Assert-Migration ($bulletButton.Content -eq $blank.FindResource('NoteIcon.Bullet') -and
            $boldButton.Content -eq $blank.FindResource('NoteIcon.Bold') -and
            [Windows.Automation.AutomationProperties]::GetName($bulletButton) -ceq '项目符号（自动编号）' -and
            [Windows.Automation.AutomationProperties]::GetName($boldButton) -ceq '标注重点' -and
            $bulletButton.ToolTip.Content -ceq '项目符号' -and
            $boldButton.ToolTip.Content -ceq '标注重点') `
            'The list and emphasis icons stay fixed as the formatting preferences change.'
        $emphasisProbe = New-Component 'KimNotes.Windows.Notes.NoteWindow'
        try {
            Invoke-Component $config 'SetConfigValue' @('editorFontColor', 'theme')
            Invoke-Component $emphasisProbe 'ApplyNoteTheme' @(10)
            $probe = $emphasisProbe.FindName('Editor')
            $probe.Document.Blocks.Clear()
            $line = [Windows.Documents.Paragraph]::new([Windows.Documents.Run]::new('强调样例'))
            $probe.Document.Blocks.Add($line)
            $probe.Selection.Select($line.ContentStart, $line.ContentEnd)
            $button = $emphasisProbe.FindName('BoldButton')
            $click = [Windows.Controls.Primitives.ButtonBase]::ClickEvent
            foreach ($markColor in 'blue','yellow') {
                Invoke-Component $config 'SetConfigValue' @('editorEmphasisColor', $markColor)
                $expectedAccent = Invoke-Component $formatting 'EmphasisInk' @($markColor, $allThemes[10])
                $button.RaiseEvent([Windows.RoutedEventArgs]::new($click, $button))
                Assert-Migration ($probe.Selection.GetPropertyValue([Windows.Documents.TextElement]::FontWeightProperty) -eq [Windows.FontWeights]::Bold -and
                    $probe.Selection.GetPropertyValue([Windows.Documents.TextElement]::ForegroundProperty).Color -eq $expectedAccent.Color) `
                    "The '$markColor' choice makes the toolbar emphasize text with both color and bold."
                if ($markColor -eq 'yellow') {
                    foreach ($themeId in 9,10) {
                        $inkColor = if ($themeId -eq 9) { '#FFDA66' } else { '#8A5C00' }
                        Invoke-Component $emphasisProbe 'ApplyNoteTheme' @($themeId)
                        Assert-Migration ($probe.Selection.GetPropertyValue([Windows.Documents.TextElement]::ForegroundProperty).Color -eq
                            [Windows.Media.ColorConverter]::ConvertFromString($inkColor)) "Existing yellow marks adapt to theme $themeId."
                    }
                }
                $button.RaiseEvent([Windows.RoutedEventArgs]::new($click, $button))
            }
            Invoke-Component $config 'SetConfigValue' @('editorEmphasisColor', 'theme')
            $button.RaiseEvent([Windows.RoutedEventArgs]::new($click, $button))
            Assert-Migration ($probe.Selection.GetPropertyValue([Windows.Documents.TextElement]::FontWeightProperty) -eq [Windows.FontWeights]::Bold -and
                $probe.Selection.GetPropertyValue([Windows.Documents.TextElement]::ForegroundProperty).Color -eq $probe.Foreground.Color) `
                'Following the theme makes the toolbar bold text using the note ink.'
        } finally { $emphasisProbe.DiscardAndClose() }

        $nativeEditor = [Windows.Controls.RichTextBox].Assembly.GetType('System.Windows.Documents.TextEditor', $true)
        $getNativeEditor = $nativeEditor.GetMethod('_GetTextEditor', $staticFlags)
        $insertNativeText = $nativeEditor.GetMethod('SetSelectedText', $instanceFlags)
        $enterNative = $nativeEditor.Assembly.GetType('System.Windows.Documents.TextEditorTyping', $true).
            GetMethod('HandleEnterBreakForRichText', $staticFlags)
        $previewCommand = [Windows.Input.ExecutedRoutedEventArgs].GetConstructor($instanceFlags, $null,
            [type[]]@([Windows.Input.ICommand], [object]), $null)
        $backward = [Windows.Documents.LogicalDirection]::Backward
        $weight = [Windows.Documents.TextElement]::FontWeightProperty
        $ink = [Windows.Documents.TextElement]::ForegroundProperty

        function Enter-NoteTestText($editor, $native, $text) {
            $composition = [Windows.Input.TextComposition]::new([Windows.Input.InputManager]::Current, $editor, $text)
            $event = [Windows.Input.TextCompositionEventArgs]::new([Windows.Input.Keyboard]::PrimaryDevice, $composition)
            $event.RoutedEvent = [Windows.Input.TextCompositionManager]::PreviewTextInputEvent
            $editor.RaiseEvent($event)
            # Use WPF's insertion routine under the same routed input hook without switching desktop focus.
            [void]$insertNativeText.Invoke($native, @($text, [Globalization.CultureInfo]::GetCultureInfo('zh-CN')))
        }

        $typingProbe = New-Component 'KimNotes.Windows.Notes.NoteWindow'
        try {
            Invoke-Component $config 'SetConfigValue' @('editorFontColor', 'green')
            Invoke-Component $typingProbe 'ApplyNoteTheme' @(10)
            $editor = $typingProbe.FindName('Editor')
            $mark = $typingProbe.FindName('BoldButton')
            $native = $getNativeEditor.Invoke($null, @($editor))
            Assert-Migration ($mark.IsEnabled -and -not $mark.IsChecked) 'The mark button is available in an empty editable note.'
            $mark.RaiseEvent([Windows.RoutedEventArgs]::new($click, $mark))
            Assert-Migration ($typingProbe.FindName('SaveStatus').Text -ceq '本行无文字' -and
                -not $mark.IsChecked -and $editor.Selection.IsEmpty -and
                [string]::IsNullOrWhiteSpace([Windows.Documents.TextRange]::new($editor.Document.ContentStart, $editor.Document.ContentEnd).Text)) `
                'An empty line gives feedback without changing the note.'
            Enter-NoteTestText $editor $native '普通正文'
            $emptyLineText = [Windows.Documents.TextRange]::new($editor.Document.ContentStart, $editor.Document.ContentEnd)
            Assert-Migration ($emptyLineText.Text.TrimEnd() -ceq '普通正文' -and
                $editor.Selection.GetPropertyValue($weight) -eq [Windows.FontWeights]::Normal -and
                $editor.Selection.GetPropertyValue($ink).Color -eq $editor.Foreground.Color) `
                'Clicking mark on an empty line does not prime later typing.'
            foreach ($markColor in 'theme','blue') {
                Invoke-Component $config 'SetConfigValue' @('editorEmphasisColor', $markColor)
                $markInk = if ($markColor -eq 'theme') { $editor.Foreground }
                else { Invoke-Component $formatting 'EmphasisInk' @($markColor, $allThemes[10]) }
                $prior = [Windows.Documents.Paragraph]::new([Windows.Documents.Run]::new('上一段'))
                $line = [Windows.Documents.Paragraph]::new()
                $before = [Windows.Documents.Run]::new('前一行')
                $target = [Windows.Documents.Run]::new('本行重点')
                $after = [Windows.Documents.Run]::new('后一行')
                $line.Inlines.Add($before)
                $line.Inlines.Add([Windows.Documents.LineBreak]::new())
                $line.Inlines.Add($target)
                $line.Inlines.Add([Windows.Documents.LineBreak]::new())
                $line.Inlines.Add($after)
                $editor.Document.Blocks.Clear()
                $editor.Document.Blocks.Add($prior)
                $editor.Document.Blocks.Add($line)
                $targetText = [Windows.Documents.TextRange]::new($target.ContentStart, $target.ContentEnd)
                $editor.CaretPosition = $target.ContentStart.GetPositionAtOffset(2, $backward)
                $caretPrefix = [Windows.Documents.TextRange]::new($line.ContentStart, $editor.CaretPosition).Text
                $mark.RaiseEvent([Windows.RoutedEventArgs]::new($click, $mark))
                Assert-Migration ($mark.IsChecked -and $editor.Selection.IsEmpty -and
                    [Windows.Documents.TextRange]::new($line.ContentStart, $editor.CaretPosition).Text -ceq $caretPrefix -and
                    $targetText.GetPropertyValue($weight) -eq [Windows.FontWeights]::Bold -and
                    $targetText.GetPropertyValue($ink).Color -eq $markInk.Color -and
                    $before.FontWeight -eq [Windows.FontWeights]::Normal -and $after.FontWeight -eq [Windows.FontWeights]::Normal -and
                    $prior.Inlines.FirstInline.FontWeight -eq [Windows.FontWeights]::Normal) `
                    "Clicking '$markColor' mark at the caret works on the current logical line and restores the caret."
                $mark.RaiseEvent([Windows.RoutedEventArgs]::new($click, $mark))
                Assert-Migration (-not $mark.IsChecked -and $editor.Selection.IsEmpty -and
                    $targetText.GetPropertyValue($weight) -eq [Windows.FontWeights]::Normal -and
                    $targetText.GetPropertyValue($ink).Color -eq $editor.Foreground.Color) `
                    "Clicking '$markColor' mark again clears the current logical line."
                $mark.RaiseEvent([Windows.RoutedEventArgs]::new($click, $mark))
                $editor.CaretPosition = $targetText.End.GetInsertionPosition($backward)
                Enter-NoteTestText $editor $native '续写'
                Assert-Migration ([Windows.Documents.TextRange]::new($line.ContentStart, $line.ContentEnd).Text -match '本行重点续写' -and
                    $editor.Selection.GetPropertyValue($weight) -eq [Windows.FontWeights]::Normal -and
                    $editor.Selection.GetPropertyValue($ink).Color -eq $editor.Foreground.Color) `
                    "Typing after caret-only '$markColor' mark uses body formatting."

                $markPrefix = [Windows.Documents.Run]::new('☐ ')
                $markBody = [Windows.Documents.Run]::new('待办正文')
                $checklistLine = [Windows.Documents.Paragraph]::new($markPrefix)
                $checklistLine.Inlines.Add($markBody)
                $editor.Document.Blocks.Clear()
                $editor.Document.Blocks.Add($checklistLine)
                $editor.CaretPosition = $markBody.ContentStart.GetPositionAtOffset(1, $backward)
                $prefixRange = [Windows.Documents.TextRange]::new($markPrefix.ContentStart, $markPrefix.ContentEnd)
                $bodyRange = [Windows.Documents.TextRange]::new($markBody.ContentStart, $markBody.ContentEnd)
                $mark.RaiseEvent([Windows.RoutedEventArgs]::new($click, $mark))
                Assert-Migration ($prefixRange.Text -ceq '☐ ' -and
                    $prefixRange.GetPropertyValue($weight) -eq [Windows.FontWeights]::Normal -and
                    $prefixRange.GetPropertyValue($ink).Color -eq $editor.Foreground.Color -and
                    $bodyRange.GetPropertyValue($weight) -eq [Windows.FontWeights]::Bold -and
                    $bodyRange.GetPropertyValue($ink).Color -eq $markInk.Color) `
                    "Caret-only '$markColor' mark leaves the checklist prefix untouched."

                foreach ($action in 'same-line','end-before-word','end-before-space','enter','shift-enter','inside-mark') {
                    $selected = '原有标注'
                    $following = switch ($action) { 'end-before-word' { '原正文' } 'end-before-space' { ' 原正文' } default { '' } }
                    $run = [Windows.Documents.Run]::new($selected + $following)
                    $line = [Windows.Documents.Paragraph]::new($run)
                    $editor.Document.Blocks.Clear()
                    $editor.Document.Blocks.Add($line)
                    $editor.Selection.Select($run.ContentStart, $run.ContentStart.GetPositionAtOffset($selected.Length))
                    $mark.RaiseEvent([Windows.RoutedEventArgs]::new($click, $mark))
                    $caret = if ($action -eq 'inside-mark') { $editor.Selection.Start.GetPositionAtOffset(2, $backward) }
                    else { $editor.Selection.End.GetPositionAtOffset(0, $backward) }
                    $editor.CaretPosition = $caret
                    if ($action -in 'enter','shift-enter') {
                        $command = if ($action -eq 'enter') { [Windows.Documents.EditingCommands]::EnterParagraphBreak }
                        else { [Windows.Documents.EditingCommands]::EnterLineBreak }
                        $event = $previewCommand.Invoke(@($command, $null))
                        $event.RoutedEvent = [Windows.Input.CommandManager]::PreviewExecutedEvent
                        $editor.RaiseEvent($event)
                        [void]$enterNative.Invoke($null, @($native, $command))
                    }
                    Enter-NoteTestText $editor $native '继续输入'
                    $editor.CaretPosition = $editor.Selection.End.GetInsertionPosition($backward)
                    Enter-NoteTestText $editor $native '下一次'
                    $afterText = '继续输入下一次'
                    $bodyRuns = @()
                    for ($p = $editor.Document.ContentStart; $p; $p = $p.GetNextContextPosition($forward)) {
                        if ($p.GetPointerContext($forward) -eq 'Text') { $bodyRuns += $p.Parent }
                    }
                    $correct = if ($action -eq 'inside-mark') {
                        ($bodyRuns.Text -join '') -ceq $selected.Insert(2, $afterText) -and
                            @($bodyRuns | Where-Object { $_.FontWeight -ne [Windows.FontWeights]::Bold -or $_.Foreground.Color -ne $markInk.Color }).Count -eq 0
                    } else {
                        $rest = @($bodyRuns | Select-Object -Skip 1)
                        $bodyRuns.Count -ge 2 -and $bodyRuns[0].Text -ceq $selected -and
                            $bodyRuns[0].FontWeight -eq [Windows.FontWeights]::Bold -and $bodyRuns[0].Foreground.Color -eq $markInk.Color -and
                            ($rest.Text -join '') -ceq ($afterText + $following) -and
                            @($rest | Where-Object { $_.FontWeight -ne [Windows.FontWeights]::Normal -or $_.Foreground.Color -ne $editor.Foreground.Color }).Count -eq 0
                    }
                    Assert-Migration $correct "Marking with '$markColor' keeps the correct style during $action input."
                }
            }

            $plain = [Windows.Documents.Paragraph]::new([Windows.Documents.Run]::new('正文'))
            $plain.Language = [Windows.Markup.XmlLanguage]::GetLanguage('zh-CN')
            $editor.Document.Blocks.Clear()
            $editor.Document.Blocks.Add($plain)
            $editor.CaretPosition = $plain.ContentEnd.GetInsertionPosition($backward)
            [Windows.Documents.EditingCommands]::ToggleBold.Execute($null, $editor)
            Enter-NoteTestText $editor $native '持续'
            $editor.CaretPosition = $editor.Selection.End.GetInsertionPosition($backward)
            Enter-NoteTestText $editor $native '加粗'
            Assert-Migration ($plain.Inlines.LastInline.Text -ceq '持续加粗' -and
                $plain.Inlines.LastInline.FontWeight -eq [Windows.FontWeights]::Bold) 'Explicit keyboard bold still allows continuous bold typing.'
        } finally { $typingProbe.DiscardAndClose() }
    } finally {
        foreach ($key in $originalFormattingPreferences.Keys) {
            Invoke-Component $config 'SetConfigValue' @($key, $originalFormattingPreferences[$key])
        }
        Invoke-Component $blank 'RefreshFormattingSelection'
    }
    foreach ($theme in $allThemes) {
        Invoke-Component $blank 'ApplyNoteTheme' @($theme.Id)
        $edgeInk = (Invoke-Component $themeBrushes 'Text' @($theme)).Color
        $edgeInk.A = if (Invoke-Component $themeBrushes 'IsDark' @($theme)) { 14 } else { 12 }
        Assert-Migration ($blank.Content.BorderBrush.Color -eq $edgeInk) `
            "The note frame follows the palette ink at low opacity for theme $($theme.Id)."
        Assert-Migration ($blank.FindName('ToolbarDivider').Background -eq $blank.Resources['NoteIconBrush']) `
            "The toolbar divider follows the note icon color for theme $($theme.Id)."
        $expectedSurface = Invoke-Component $themeBrushes 'Surface' @($theme)
        $expectedBorder = Invoke-Component $themeBrushes 'Divider' @($theme)
        $expectedText = Invoke-Component $themeBrushes 'ChromeText' @($theme)
        foreach ($button in $toolbarButtons) {
            $tip = $button.ToolTip
            $tip.ApplyTemplate() | Out-Null
            $surface = @(Find-Visuals $tip ([Windows.Controls.Border]))[0]
            if ($null -eq $surface -or $surface.CornerRadius -ne [Windows.CornerRadius]::new(6) -or
                $surface.Background -ne $expectedSurface -or $surface.BorderBrush -ne $expectedBorder -or $tip.Foreground -ne $expectedText) {
                throw "Toolbar tooltip '$($tip.Content)' lost its rounded surface or colors on theme $($theme.Id)."
            }
        }
    }
    $legacyFill = $legacy.Content.Background
    Assert-Migration ($legacy.FindName('TranslateButton').ToolTip.Background -eq (Invoke-Component $themeBrushes 'Surface' @($allThemes[2]))) `
        'Tooltips follow each theme, including dark and retired palettes, independently for each open note.'
    Invoke-Component $blank 'SelectTheme' @(3)
    $themeShell = [Windows.Application]::Current.Resources['CardTheme.Surface']
    $themeHeader = [Windows.Application]::Current.Resources['CardTheme.Chrome']
    $sharedCards = @($account, $catalog, $todoWindow, $todoEditor, $existingEditor)
    Assert-Migration ($blank.Content.Background -eq (Invoke-Component $themeBrushes 'Body' @($allThemes[3])) -and
        $themeShell -eq (Invoke-Component $themeBrushes 'Surface' @($allThemes[3])) -and
        @($sharedCards | Where-Object { $_.Content.Background -ne $themeShell }).Count -eq 0 -and
        $settings.Content.Background -eq $app.Resources['SettingsTheme.Surface'] -and
        $transferWindow.Content.Background -eq $themeShell -and $transferWindow.Content.Children[0].Background -eq $themeHeader) `
        'Switching a note theme immediately refreshes both WPF card families and file transfer.'
    Render-Window $todoWindow 'todos-classic-pink'
    $artEditor = $blank.FindName('Editor')
    $artEditor.Document.Blocks.Clear()
    $artEditor.Document.Blocks.Add([Windows.Documents.Paragraph]::new([Windows.Documents.Run]::new('本周计划')))
    $artCaption = $blank.FindName('TitleChrome')
    $artTools = $blank.FindName('ToolsChrome')
    $artLogo = $blank.FindName('SheepLogo')
    $artTitleRule = $blank.FindName('TitleRule')
    foreach ($artId in $artworkIds) {
        Invoke-Component $blank 'SelectTheme' @($artId)
        Render-Window $blank ('note-theme-' + $artId)
        $artBody = $blank.Content.Background
        $source = $artBody.ImageSource
        if ($source -is [Windows.Media.DrawingImage]) { $source = $source.Drawing.Children[0].ImageSource }
        $artBars = Invoke-Component $themeBrushes 'NoteBars' @($allThemes[$artId])
        Assert-Migration ($artBody -eq (Invoke-Component $themeBrushes 'Body' @($allThemes[$artId])) -and
            $source.PixelWidth -eq 560 -and $source.PixelHeight -eq 750 -and
            $artBody.Stretch -eq 'UniformToFill' -and $artBody.AlignmentX -eq 'Center' -and $artBody.AlignmentY -eq 'Bottom' -and
            $artCaption.Background -eq $artBars.Item1 -and $artTools.Background -eq $artBars.Item2 -and
            $artBars.Item1 -is [Windows.Media.LinearGradientBrush] -and $artBars.Item2 -is [Windows.Media.LinearGradientBrush] -and
            $artBars.Item1.GradientStops[-1].Color.A -eq 0 -and $artBars.Item2.GradientStops[-1].Color.A -eq 0 -and
            $artTitleRule.Background -eq $artBars.Item3 -and $artTools.BorderBrush -eq $artBars.Item4 -and
            $artTools.BorderThickness.Top -eq 1 -and $artTools.BorderBrush.Color.A -eq 17 -and
            $artTitleRule.ActualWidth -eq $artCaption.ActualWidth -and $artTitleRule.ActualWidth -eq $artTools.ActualWidth -and
            $artBars.Item3.Color.A -eq 15) `
            "Illustration $artId retains the soft title rule and the themed separator above the toolbar."
    }
    $lastArtTheme = $allThemes[$artworkIds[-1]]
    $artShell = [Windows.Application]::Current.Resources['CardTheme.Surface']
    Assert-Migration ($artShell -eq (Invoke-Component $themeBrushes 'Surface' @($lastArtTheme)) -and
        $artShell -is [Windows.Media.SolidColorBrush] -and
        @($sharedCards | Where-Object { $_.Content.Background -ne $artShell }).Count -eq 0 -and
        $transferWindow.Content.Background -eq $artShell -and $legacy.Content.Background -eq $legacyFill) `
        'Illustration palettes refresh shared cards while the other open note retains its own theme.'
    $barPalettes = @($selectableThemeIds | Where-Object { $_ -notin $artworkIds } |
        ForEach-Object { Invoke-Component $themeBrushes 'NoteBars' @($allThemes[$_]) })
    $visibleBarPalettes = @($barPalettes | Where-Object {
        $_.Item1.Color.A -gt 0 -and $_.Item2.Color.A -gt 0 -and
        $_.Item3.Color.A -gt 0 -and $_.Item3.Color.A -lt 100
    })
    Assert-Migration ($visibleBarPalettes.Count -eq $barPalettes.Count) 'All solid themes retain their bar tints and a soft title rule.'
    $artViewport = $artEditor.TranslatePoint([Windows.Point]::new(0, 0), $blank.Content)
    Assert-Migration ($artLogo.WoolTint -is [Windows.Media.SolidColorBrush] -and
        $artLogo.WoolTint.Color.R -ge 245 -and $artLogo.WoolTint.Color.R -gt $artLogo.WoolTint.Color.B -and
        $artLogo.OutlineTint.Color.R -lt 105 -and $artLogo.OutlineTint -eq $blank.Resources['NoteLogoOutlineBrush'] -and
        $artCaption.ActualHeight -eq $blank.FindName('TitleRow').ActualHeight -and
        $blank.FindName('TitleRow').Height.Value -eq 31) 'Illustration chrome keeps the title row height and matching logo colors.'
    $nightButtons = @($blank.FindName('BulletButton'), $blank.FindName('BoldButton'), $blank.FindName('StrikeButton'))
    foreach ($button in $nightButtons) { $button.IsChecked = $true }
    $blank.Topmost = $true
    $nightPin = $blank.FindName('PinButton')
    Render-Window $blank 'note-theme-selected-tools'
    $nightAccent = Invoke-Component $themeBrushes 'Accent' @($lastArtTheme)
    Assert-Migration (Test-ChromeSelectionSurface $nightPin ($blank.FindName('NewButton').Foreground) 'NoteIconBrush') `
        'The dark theme uses the same ink for the pinned icon, its translucent tint and the new note icon.'
    Assert-Migration (@($nightButtons | Where-Object {
        $surface = $_.Template.FindName('ButtonSurface', $_)
        (Test-ChromeSelectionSurface $_ $nightAccent) -and $surface.Background.Color.A -eq 0
    }).Count -eq 3) `
        'Selected formatting controls retain their soft, borderless dark-theme accent.'
    foreach ($button in $nightButtons) { $button.IsChecked = $false }
    $blank.Topmost = $false
    Invoke-Component $blank 'SetChromeVisible' @($false)
    Render-Window $blank 'note-theme-inactive'
    Assert-Migration ($nightPin.Content -eq $blank.FindResource('NoteIcon.Pin')) 'Unpinning a note restores the diagonal pin.'
    Assert-Migration ($artCaption.Visibility -eq 'Hidden' -and $artTools.Visibility -eq 'Hidden' -and
        $blank.Content.Background -eq $artBody -and
        $artEditor.TranslatePoint([Windows.Point]::new(0, 0), $blank.Content) -eq $artViewport) `
        'Hiding illustration controls exposes the same background and never moves the editor.'
    $cardSize = [Windows.Size]::new($blank.Width, $blank.Height)
    [Windows.Media.VisualTreeHelper]::SetRootDpi($blank.Content, [Windows.DpiScale]::new(1.5, 1.5))
    $blank.Content.Measure($cardSize)
    $blank.Content.Arrange([Windows.Rect]::new($cardSize))
    $blank.Content.UpdateLayout()
    $pixelWidth = [int][Math]::Ceiling($cardSize.Width * 1.5)
    $pixelHeight = [int][Math]::Ceiling($cardSize.Height * 1.5)
    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($pixelWidth, $pixelHeight, 144, 144, [Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($blank.Content)
    $pixels = [byte[]]::new($pixelWidth * $pixelHeight * 4)
    $bitmap.CopyPixels($pixels, $pixelWidth * 4, 0)
    $scanline = [int]($pixelHeight / 2) * $pixelWidth
    Assert-Migration ($pixels[4 * ($scanline + 1) + 3] -eq 255 -and $pixels[4 * ($scanline + $pixelWidth - 2) + 3] -eq 255 -and
        $pixels[3] -eq 0 -and $pixels[7] -eq 0) 'At 150% DPI, the artwork meets both side borders while the corners remain transparent.'
    [Windows.Media.VisualTreeHelper]::SetRootDpi($blank.Content, [Windows.DpiScale]::new(1, 1))
    Invoke-Component $blank 'SetChromeVisible' @($true)
    $codeInput.ContextMenu.ApplyTemplate() | Out-Null
    $codeMenuSurface = @(Find-Visuals $codeInput.ContextMenu ([Windows.Controls.Border]))[0]
    $toolChrome = $toolSurface.Child.Children[0]
    Assert-Migration ($toolChrome.Background -eq $artShell -and $codeMenuSurface.Background -eq $artShell) `
        'Already created tool popups and context menus refresh with the same palette.'
    Render-Window $settings 'settings-illustration-palette'
    foreach ($classicId in 14, 15, 10, 11, 12, 13) {
        Invoke-Component $blank 'SelectTheme' @($classicId)
        Render-Window $blank ('note-classic-' + $classicId)
        $classic = $allThemes[$classicId]
        $classicBody = $blank.Content.Background
        $expectedBody, $expectedChrome = $expectedClassicPalettes[$classicId]
        $classicSurface = Invoke-Component $themeBrushes 'Surface' @($classic)
        $classicBars = Invoke-Component $themeBrushes 'NoteBars' @($classic)
        $classicIcon = Invoke-Component $themeBrushes 'Icon' @($classic)
        Assert-Migration ($classicBody -is [Windows.Media.SolidColorBrush] -and $classicBody.Color -eq $expectedBody -and
            $artCaption.Background.Color -eq $expectedChrome -and $artTools.Background -eq $classicBody -and
            $artTitleRule.Background -eq $classicBars.Item3 -and $artTools.BorderBrush -eq $classicBars.Item4 -and
            $artTools.BorderThickness.Top -eq 1 -and $artTitleRule.Background.Color.A -eq 68 -and $artTools.BorderBrush.Color.A -eq 85 -and
            $blank.FindName('StrikeButton').Foreground -eq $classicIcon -and
            $settings.Content.Background -eq $app.Resources['SettingsTheme.Surface'] -and $transferWindow.Content.Background -eq $classicSurface) `
            "Classic theme $classicId uses the expected title and body colors, toolbar separator, icons and auxiliary cards."
    }
    $settingsTheme = $assembly.GetType('KimNotes.Windows.Presentation.DesktopCardTheme', $true)
    $settingsPalettes = [Collections.Generic.HashSet[string]]::new()
    Invoke-Component $settings 'SelectPage' @('general')
    $selectedNav = $settingsNav['general']
    $selectedNav.ApplyTemplate() | Out-Null
    $navFill = $selectedNav.Template.FindName('Fill', $selectedNav)
    $navFlag = $selectedNav.Template.FindName('Flag', $selectedNav)
    Assert-Migration ($navFlag.Visibility -eq 'Visible' -and $navFlag.ActualHeight -lt $selectedNav.ActualHeight -and
        $navFill.Background.Color.A -eq 0) 'The current settings page uses a short side marker on a transparent row.'
    foreach ($themeId in $selectableThemeIds) {
        Invoke-Component $settingsTheme 'Apply' @($themeId)
        $surface = $app.Resources['SettingsTheme.Surface']
        $side = $app.Resources['SettingsTheme.Sidebar']
        $group = $app.Resources['SettingsTheme.Group']
        $field = $app.Resources['SettingsTheme.Input']
        $hover = $app.Resources['SettingsTheme.Hover']
        $selected = $app.Resources['CardTheme.Accent']
        $guestFill = $app.Resources['SettingsTheme.GuestAvatar']
        if ($settings.Content.Background -ne $surface -or $surface.Color -eq $group.Color -or
            $selectedNav.Foreground -ne $selected -or $selectedNav.FontWeight -ne [Windows.FontWeights]::SemiBold -or
            $group.Color -eq $field.Color -or $side.Color -eq $hover.Color -or $hover.Color -eq $selected.Color -or
            $navFlag.Background -ne $selected -or $navFill.Background.Color.A -ne 0 -or $avatarEntry.Children[0].Background -ne $guestFill -or
            $guestBadge.Background -ne $app.Resources['SettingsTheme.Popup'] -or
            $guestBadge.Child.Child.Children[0].Stroke -ne $app.Resources['SettingsTheme.Accent'] -or
            -not $settingsPalettes.Add("$($surface.Color)/$($side.Color)/$($selected.Color)")) {
            throw "Settings lost its separate themed surfaces or interaction colors in theme $themeId."
        }
    }
    Assert-Migration ($settingsPalettes.Count -eq 10) 'The open Settings card follows all ten visible palettes with distinct sidebar, field, hover and selection colors.'
    Invoke-Component $settingsTheme 'Apply' @(2)

    $referenceClose = $blank.FindName('CloseButton')
    $referenceClose.ApplyTemplate() | Out-Null
    $referenceCloseGlyph = @(Find-Visuals $referenceClose ([Windows.Shapes.Path]))[0]
    $referenceCloseSurface = $referenceClose.Template.FindName('ButtonSurface', $referenceClose)
    $titleCloseWindows = @($catalog, $settings, $account, $todoWindow, $todoEditor, $transferWindow)
    foreach ($titleCloseWindow in $titleCloseWindows) {
        $buttons = @(Find-Visuals $titleCloseWindow.Content ([Windows.Controls.Button]) | Where-Object {
            [Windows.Automation.AutomationProperties]::GetAutomationId($_) -eq 'WindowCloseButton'
        })
        if ($buttons.Count -ne 1) { throw "Expected a single close button in $($titleCloseWindow.Title)." }
        $close = $buttons[0]
        $close.ApplyTemplate() | Out-Null
        $glyph = @(Find-Visuals $close ([Windows.Shapes.Path]))[0]
        $surface = $close.Template.FindName('ButtonSurface', $close)
        Assert-Migration ($null -ne $glyph -and $null -ne $referenceCloseGlyph -and $null -ne $surface -and
            $glyph.Data.ToString() -eq $referenceCloseGlyph.Data.ToString() -and
            $glyph.StrokeThickness -eq $referenceCloseGlyph.StrokeThickness -and $glyph.Opacity -eq $referenceCloseGlyph.Opacity -and
            $close.Width -eq $referenceClose.Width -and $close.Height -eq $referenceClose.Height -and $close.FocusVisualStyle -ne $null -and
            $surface.CornerRadius -eq $referenceCloseSurface.CornerRadius -and $surface.BorderThickness.Left -eq 0) `
            "The $($titleCloseWindow.Title) card uses the note title bar close glyph, rounded target and keyboard focus."
    }
    $referencePin = $blank.FindName('PinButton')
    $todoPin = @(Find-Visuals $todoWindow.Content ([Windows.Controls.Primitives.ToggleButton]) | Where-Object {
        [Windows.Automation.AutomationProperties]::GetAutomationId($_) -eq 'WindowPinButton'
    })[0]
    $todoPin.ApplyTemplate() | Out-Null
    $pinGlyph = @(Find-Visuals $todoPin ([Windows.Shapes.Path]))[0]
    $pinSurface = $todoPin.Template.FindName('SelectionSurface', $todoPin)
    Assert-Migration ($pinGlyph.Data.ToString() -eq $referencePin.Content.ToString() -and
        $todoPin.Width -eq $referencePin.Width -and $todoPin.Height -eq $referencePin.Height -and
        $pinSurface.BorderThickness.Left -eq 0 -and $pinSurface.Opacity -eq 0.10) `
        'The todo title uses the same pin glyph and subtle borderless selection as the note title.'
    $todoPin.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent))
    foreach ($themeId in $selectableThemeIds) {
        Invoke-Component $settingsTheme 'Apply' @($themeId)
        $todoPin.UpdateLayout()
        $todoPinnedPath = @(Find-Visuals $todoPin ([Windows.Shapes.Path]))[0]
        Assert-Migration ($todoWindow.Topmost -and $todoPin.IsChecked -and
            $todoPin.Content.GetFlattenedPathGeometry().ToString() -eq $solidPin.GetFlattenedPathGeometry().ToString() -and
            $null -ne $todoPinnedPath -and $null -ne $todoPinnedPath.Fill -and
            (Test-ChromeSelectionSurface $todoPin $app.Resources['NoteIconBrush'] 'NoteIconBrush')) `
            "The pinned todo title keeps the title icon color and matching tint in theme $themeId."
    }
    $todoPin.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent))
    Assert-Migration (!$todoWindow.Topmost -and !$todoPin.IsChecked -and $todoPin.Content.ToString() -eq $idlePin.ToString() -and
        (Test-ChromeSelectionSurface $todoPin ([Windows.Media.Brushes]::Transparent))) `
        'Unpinning the todo restores the unselected title button and normal stacking.'
    Invoke-Component $settingsTheme 'Apply' @(2)

    $today = @(Invoke-Component $todoStore 'TakeDueAt' @($dueTime))
    Assert-Migration ($today.Count -eq 1 -and $today[0].Id -eq $todo.Id) 'The migrated client reads due reminders from the shared store.'
    $todoConfigBefore = Invoke-Component $config 'Snapshot'
    try {
        $todoSource = Join-Path $testDirectory 'todo-migration-source'
        $todoDestination = Join-Path $testDirectory 'todo-migration-destination'
        $todoConflict = Join-Path $testDirectory 'todo-migration-conflict'
        foreach ($folder in $todoSource, $todoDestination, $todoConflict) { [IO.Directory]::CreateDirectory($folder) | Out-Null }
        $todoFiles = [ordered]@{
            'todos.json' = '[{"Id":7,"Text":"Relocated task","Created":"2026-01-02T08:00:00"}]'
            'todos.json.bak' = '[{"Id":7,"Text":"Backup task","Created":"2026-01-02T08:00:00"}]'
            'todo-details.json' = '{"7":{"Created":"2026-01-02T08:00:00","Priority":2,"Notes":"Legacy details","Pinned":true}}'
            'todo-details.json.bak' = '{}'
            'reminders-fired.json' = '["7|"]'
            'reminders-fired.json.bak' = '[]'
        }
        foreach ($name in $todoFiles.Keys) { [IO.File]::WriteAllText((Join-Path $todoSource $name), $todoFiles[$name]) }
        [IO.File]::WriteAllText((Join-Path $todoSource 'unrelated.json'), '{}')
        [IO.File]::Copy((Join-Path $todoSource 'todos.json'), (Join-Path $todoDestination 'todos.json'))

        foreach ($attempt in 1, 2) {
            $moveTodos = New-Component 'KimNotes.Windows.Runtime.StorageLocationMigration'
            try {
                Invoke-Component $moveTodos 'PrepareTodos' @($todoSource, $todoDestination)
                Invoke-Component $moveTodos 'Apply'
                Invoke-Component $moveTodos 'Complete'
            } finally { $moveTodos.Dispose() }
            $matching = @($todoFiles.Keys | Where-Object {
                [IO.File]::ReadAllText((Join-Path $todoSource $_)) -ceq $todoFiles[$_] -and
                [IO.File]::ReadAllText((Join-Path $todoDestination $_)) -ceq $todoFiles[$_]
            })
            Assert-Migration ($matching.Count -eq $todoFiles.Count -and [IO.Directory]::GetFiles($todoDestination).Length -eq $todoFiles.Count) `
                "Todo migration attempt $attempt copies all data and backups, tolerates identical files, and keeps the source intact."
        }

        $conflictingTodoFile = Join-Path $todoConflict 'todos.json'
        [IO.File]::WriteAllText($conflictingTodoFile, '[]')
        $moveTodos = New-Component 'KimNotes.Windows.Runtime.StorageLocationMigration'
        $blocked = $false
        try {
            Invoke-Component $moveTodos 'PrepareTodos' @($todoSource, $todoConflict)
            Invoke-Component $moveTodos 'Apply'
        } catch { $blocked = $true }
        finally { $moveTodos.Dispose() }
        Assert-Migration ($blocked -and [IO.File]::ReadAllText($conflictingTodoFile) -ceq '[]' -and
            [IO.Directory]::GetFiles($todoConflict).Length -eq 1) 'Migration refuses conflicting todo data without changing the destination.'

        $beforeTodoScope = Invoke-Component $todoStore 'CurrentScopeVersion'
        Invoke-Component $config 'SetConfigValue' @('todosPath', $todoDestination)
        Invoke-Component $todoStore 'ResetForPrivacyChange'
        $relocatedTodo = Invoke-Component $todoStore 'Find' @(7)
        Assert-Migration ((Invoke-Component $todoStore 'get_DirectoryPath') -eq $todoDestination -and
            (Invoke-Component $todoStore 'CurrentScopeVersion') -gt $beforeTodoScope -and
            $relocatedTodo.Text -eq 'Relocated task' -and [int]$relocatedTodo.Priority -eq 2 -and $relocatedTodo.Pinned) `
            'A changed directory refreshes the todo scope and reads migrated legacy task details.'

        $todoHotkeys = New-Component 'KimNotes.Windows.Runtime.GlobalHotkeys' ([object[]](,[Action[]]@()))
        try {
            $todoSettings = New-Component 'KimNotes.Windows.Runtime.DesktopSettings' @(
                $notes, $todoHotkeys, $cloud, [Action[bool]]{ param($visible) }, [Action]{})
            $todoAppliedPath = Join-Path $testDirectory 'todo-applied-path'
            $todoChanges = [Collections.Generic.Dictionary[string,string]]::new()
            $todoChanges['todosPath'] = $todoAppliedPath
            $applyError = Invoke-Component $todoSettings 'Apply' @($todoChanges)
            Assert-Migration ([string]::IsNullOrEmpty($applyError) -and
                (Invoke-Component $config 'GetConfigValue' @('todosPath')) -eq $todoAppliedPath -and
                (Invoke-Component $todoStore 'Find' @(7)).Text -eq 'Relocated task' -and
                @($todoFiles.Keys | Where-Object {
                    [IO.File]::ReadAllText((Join-Path $todoDestination $_)) -ceq $todoFiles[$_] -and
                    [IO.File]::ReadAllText((Join-Path $todoAppliedPath $_)) -ceq $todoFiles[$_]
                }).Count -eq $todoFiles.Count) "Saving the new todo directory migrates its files by default and switches the live store. $applyError"

            Invoke-Component $config 'InitSettings'
            Invoke-Component $todoStore 'ResetForPrivacyChange'
            Assert-Migration ((Invoke-Component $todoStore 'get_DirectoryPath') -eq $todoAppliedPath -and
                (Invoke-Component $todoStore 'Find' @(7)).Pinned) `
                'Reloading configuration and the todo cache reopens the migrated store.'

            $todoInvalid = Join-Path $testDirectory 'todo-invalid-path'
            [IO.Directory]::CreateDirectory($todoInvalid) | Out-Null
            [IO.File]::WriteAllText((Join-Path $todoInvalid 'todos.json'), '{invalid')
            $todoChanges['todosPath'] = $todoInvalid
            $todoChanges['migrateTodosPath'] = 'False'
            $applyError = Invoke-Component $todoSettings 'Apply' @($todoChanges)
            Assert-Migration (-not [string]::IsNullOrEmpty($applyError) -and
                (Invoke-Component $config 'GetConfigValue' @('todosPath')) -eq $todoAppliedPath -and
                (Invoke-Component $todoStore 'Find' @(7)).Text -eq 'Relocated task' -and
                [IO.File]::ReadAllText((Join-Path $todoInvalid 'todos.json')) -ceq '{invalid') `
                'An unreadable destination keeps the previous configuration and active data intact.'

            $todoChanges['todosPath'] = $todoConflict
            $applyError = Invoke-Component $todoSettings 'Apply' @($todoChanges)
            Assert-Migration ([string]::IsNullOrEmpty($applyError) -and
                (Invoke-Component $config 'GetConfigValue' @('todosPath')) -eq $todoConflict -and
                $null -eq (Invoke-Component $config 'GetConfigValue' @('migrateTodosPath')) -and
                @(Invoke-Component $todoStore 'Active').Count -eq 0 -and
                [IO.File]::ReadAllText($conflictingTodoFile) -ceq '[]' -and
                [IO.File]::ReadAllText((Join-Path $todoAppliedPath 'todos.json')) -ceq $todoFiles['todos.json']) `
                "Saving without migration uses the destination data and keeps the previous directory untouched. $applyError"
        } finally { $todoHotkeys.Dispose() }
    } finally {
        Invoke-Component $config 'Restore' @($todoConfigBefore)
        Invoke-Component $todoStore 'ResetForPrivacyChange'
    }
    $todoFile = Join-Path (Invoke-Component $todoStore 'get_DirectoryPath') 'todos.json'
    $beforePrivacy = [IO.File]::ReadAllText($todoFile)
    Invoke-Component $config 'SetConfigValue' @('checkBox3', 'True')
    Invoke-Component $cloud 'ApplyPrivacyMode'
    Invoke-Component $todoStore 'ResetForPrivacyChange'
    Assert-Migration (@(Invoke-Component $todoStore 'Active').Count -eq 0) 'Switching into private mode clears the normal todo cache.'
    $null = Invoke-Component $todoStore 'Add' @('Private todo', $null, $null, $null)
    Assert-Migration ([IO.File]::ReadAllText($todoFile) -eq $beforePrivacy) 'Private-mode tasks stay out of the persisted todo file.'
    Invoke-Component $config 'SetConfigValue' @('checkBox3', 'False')
    Invoke-Component $cloud 'ApplyPrivacyMode'
    Invoke-Component $todoStore 'ResetForPrivacyChange'
    $normalAgain = @(Invoke-Component $todoStore 'Active')
    Assert-Migration ($normalAgain.Count -eq 1 -and $normalAgain[0].Text -eq 'Migration test todo') 'Leaving private mode restores the normal todo data.'

    $cloudStore = $assembly.GetType('KimNotes.utils.CloudStore', $true)
    $ownerField = $cloudStore.GetField('UserId', $staticFlags)
    $owner = [Guid]::NewGuid().ToString()
    $ownerField.SetValue($null, $owner)
    $entry = New-Component 'KimNotes.utils.TodoCloudEntry'
    $entry.Id = [Guid]::NewGuid().ToString()
    $entry.Text = 'First cloud copy'
    $entry.CreatedAt = [DateTime]::UtcNow
    $entries = [Array]::CreateInstance($entry.GetType(), 1)
    $entries.SetValue($entry, 0)
    $merge = $todoStore.GetMethod('MergeDownloaded', $staticFlags)
    $merge.Invoke($null, @($owner, $entries))
    $merge.Invoke($null, @($owner, $entries))
    Invoke-Component $todoStore 'ResetForPrivacyChange'
    $cloudCopies = @(Invoke-Component $todoStore 'Active' | Where-Object Text -eq $entry.Text)
    Assert-Migration ($cloudCopies.Count -eq 1) 'A cloud task from the deployed revisionless response persists locally without duplicating.'
    $ownerField.SetValue($null, [Guid]::NewGuid().ToString())
    Assert-Migration (@(Invoke-Component $todoStore 'Active').Count -eq 1) 'Downloaded tasks belong only to their original account.'
    $ownerField.SetValue($null, $owner)
    Invoke-Component $todoStore 'SetText' @($cloudCopies[0], 'Changed while offline')
    Assert-Migration (Invoke-Component $todoStore 'HasPendingLegacySync' @($owner)) 'A revisionless task keeps edits locally until the server can version them.'
    $entry.Revision = 3
    $merge.Invoke($null, @($owner, $entries))
    Assert-Migration ((Invoke-Component $todoStore 'Find' @($cloudCopies[0].Id)).Text -eq 'Changed while offline' -and
        -not (Invoke-Component $todoStore 'HasPendingLegacySync' @($owner))) 'A versioned response makes the local edit eligible to upload and preserves its text.'
    $entry.Revision = 5
    $entry.DeletedAt = [DateTime]::UtcNow
    $merge.Invoke($null, @($owner, $entries))
    Assert-Migration ($null -eq (Invoke-Component $todoStore 'Find' @($cloudCopies[0].Id)) -and
        [IO.File]::ReadAllText($todoFile).Contains('Changed while offline')) 'A remote tombstone hides the task while preserving its persisted contents.'

    $offlineCopies = @(Invoke-Component $todoStore 'Active' | Where-Object Text -eq 'Changed while offline')
    Assert-Migration ($offlineCopies.Count -eq 1 -and $offlineCopies[0].Id -ne $cloudCopies[0].Id -and
        $offlineCopies[0].GetType().GetProperty('LocalRecovery', $instanceFlags).GetValue($offlineCopies[0])) `
        'A remote delete leaves exactly one independent local recovery copy for the offline edit.'
    Invoke-Component $todoStore 'Delete' @($offlineCopies[0])

    $normal = [Enum]::Parse($priorityType, 'Normal')
    $urgent = [Enum]::Parse($priorityType, 'Urgent')
    $pinnedTask = Invoke-Component $todoStore 'AddDetailed' @('Pinned task', $null, $noRepeat, $normal, $true, $null, $null)
    $urgentTask = Invoke-Component $todoStore 'AddDetailed' @('Urgent task', $null, $noRepeat, $urgent, $false, $null, $null)
    Invoke-Component $todoStore 'ResetForPrivacyChange'
    $ordered = @(Invoke-Component $todoStore 'Active')
    Assert-Migration ($ordered[0].Id -eq $pinnedTask.Id -and $ordered[1].Id -eq $urgentTask.Id -and
        $ordered[0].Pinned -and $ordered[1].Priority -eq $urgent) `
        'Pinned tasks and priority persist and control the sort after restarting.'
    $legacyRecords = [Newtonsoft.Json.Linq.JArray]::Parse([IO.File]::ReadAllText($todoFile))
    foreach ($record in $legacyRecords) {
        foreach ($field in @('Priority','Pinned','CloudDetailsPending','SavedWithDetails')) {
            $null = $record.Remove($field)
        }
    }
    [IO.File]::WriteAllText($todoFile, $legacyRecords.ToString())
    Invoke-Component $todoStore 'ResetForPrivacyChange'
    $ordered = @(Invoke-Component $todoStore 'Active')
    Assert-Migration ($ordered[0].Pinned -and $ordered[1].Priority -eq $urgent) `
        'New task details survive a rewrite by the released client.'
    $pending = $todoStore.GetMethod('PrepareCloudChanges', $staticFlags).Invoke($null, @($owner, $false))
    $ack = $todoStore.GetMethod('AcknowledgeCloudChanges', $staticFlags)
    $ack.Invoke($null, @($owner, $pending, $false))
    Assert-Migration (-not (Invoke-Component $todoStore 'HasPendingCloudChanges' @($owner, $false)) -and
        (Invoke-Component $todoStore 'HasPendingCloudChanges' @($owner, $true))) `
        'A legacy acknowledgement does not discard details that only a newer server can accept.'
    $pending = $todoStore.GetMethod('PrepareCloudChanges', $staticFlags).Invoke($null, @($owner, $true))
    $ack.Invoke($null, @($owner, $pending, $true))
    Assert-Migration (-not (Invoke-Component $todoStore 'HasPendingCloudChanges' @($owner, $true))) `
        'Detailed acknowledgements settle the pending task metadata.'
    Invoke-Component $todoStore 'Delete' @($ordered[1])
    Assert-Migration ($null -eq (Invoke-Component $todoStore 'Find' @($urgentTask.Id)) -and
        [IO.File]::ReadAllText($todoFile).Contains('Urgent task')) 'Deleting an unfinished task hides it and keeps its data.'

    $todoBody = "Overdue task`nSecond line`nThird line`nFourth line`nFifth line"
    $pastDue = Invoke-Component $todoStore 'AddDetailed' @($todoBody, (Get-Date).AddHours(-2), $noRepeat, $normal, $false, $null, $null)
    $done = Invoke-Component $todoStore 'Add' @('Completed task', $null, $null, $null)
    Invoke-Component $todoStore 'SetDone' @($done, $true)
    $todoCatalog = New-Component 'KimNotes.Windows.Todos.TodoWindow' @($null)
    Render-Window $todoCatalog 'todo-list'
    $todoCatalogType = $todoCatalog.GetType()
    $todoCards = $todoCatalogType.GetField('visibleCards', $instanceFlags).GetValue($todoCatalog)
    $allTab = $todoCatalogType.GetField('allTabButton', $instanceFlags).GetValue($todoCatalog)
    $todayTab = $todoCatalogType.GetField('todayTabButton', $instanceFlags).GetValue($todoCatalog)
    $allTabText = @(Find-Visuals $allTab ([Windows.Controls.TextBlock]))
    Assert-Migration ($allTabText.Count -eq 2 -and $allTabText[0].Text -eq '全部' -and $allTabText[1].Text -eq '3' -and
        $todoCards.Count -eq 3 -and -not $todoCards.ContainsKey($done.Id)) `
        'Completed tasks start collapsed on opening, and the todo counter counts only active items.'
    $expandCompleted = @(Find-Visuals $todoCatalog.Content ([Windows.Controls.Button]) | Where-Object {
        [Windows.Automation.AutomationProperties]::GetName($_) -eq '展开已完成待办'
    })[0]
    $expandCompleted.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent))
    $todoCatalog.Content.UpdateLayout()
    # The last row may be virtualized at the default height. Scroll to it as a user would.
    $todoViewport = $todoCatalogType.GetField('viewport', $instanceFlags).GetValue($todoCatalog)
    $todoViewport.ScrollToEnd()
    $todoCatalog.Content.UpdateLayout()
    Assert-Migration ($todoCards.Count -eq 4 -and $todoCards.ContainsKey($done.Id)) `
        'Expanding completed tasks reveals the completed card.'
    $pastDueCard = $todoCards[$pastDue.Id]
    $todoTimestamp = $pastDueCard.GetType().GetField('timestamp', $instanceFlags).GetValue($pastDueCard)
    Assert-Migration ($todoTimestamp.Text -match '^(已过期|昨天) \d{2}:\d{2}$') 'The overdue pill displays the overdue status and time.'
    $bodyCopy = @(Find-Visuals $pastDueCard ([Windows.Controls.TextBlock]) | Where-Object Text -eq $todoBody)
    Assert-Migration ($bodyCopy.Count -eq 1 -and $bodyCopy[0].TextWrapping -eq 'Wrap' -and
        [Math]::Abs($bodyCopy[0].ActualHeight - 4 * $bodyCopy[0].LineHeight) -le 1) 'A todo displays its text as one body with at most four lines.'
    $todoMore = @(Find-Visuals $pastDueCard ([Windows.Controls.Button]) | Where-Object {
        [Windows.Automation.AutomationProperties]::GetName($_) -eq '待办操作'
    })
    $todoComplete = @(Find-Visuals $pastDueCard ([Windows.Controls.Button]) | Where-Object {
        [Windows.Automation.AutomationProperties]::GetName($_) -eq '完成待办'
    })
    Assert-Migration ($todoComplete.Count -eq 1 -and [Object]::ReferenceEquals($todoComplete[0].Template, $todoMore[0].Template) -and
        @($todoMore[0].Template.Triggers | Where-Object Property -eq ([Windows.UIElement]::IsMouseOverProperty)).Count -eq 0) `
        'The completion button and ellipsis share quiet chrome without a hover outline.'
    $timestampInk = $todoTimestamp.Foreground
    $bodyWidth = $bodyCopy[0].ActualWidth
    Assert-Migration ($todoMore.Count -eq 1 -and $todoMore[0].Visibility -eq 'Hidden' -and
        $todoTimestamp.Visibility -eq 'Visible' -and
        @(Find-Visuals $pastDueCard ([Windows.Controls.Button]) | Where-Object Content -eq $todoTimestamp).Count -eq 0) `
        'A todo shows a plain timestamp label at rest and keeps the menu button hidden.'
    Invoke-Component $todoCatalog 'OnCardSelected' @($pastDue.Id)
    Assert-Migration ($todoMore[0].Visibility -eq 'Hidden' -and $todoTimestamp.Visibility -eq 'Visible' -and
        $todoTimestamp.Foreground -eq $timestampInk) 'Selecting a todo alone neither reveals its menu nor changes the timestamp color.'
    Invoke-Component $pastDueCard 'SetActionsVisible' @($true)
    $todoCatalog.Content.UpdateLayout()
    Assert-Migration ($todoMore[0].Visibility -eq 'Visible' -and $todoTimestamp.Visibility -eq 'Visible' -and
        $bodyCopy[0].ActualWidth -eq $bodyWidth) 'Showing actions reveals the menu button while keeping the timestamp visible without reflowing the todo body.'
    Render-Window $todoCatalog 'todo-list-selected'
    Assert-Migration ($null -eq $todoMore[0].ContextMenu) 'Hovering does not allocate a todo menu.'
    Invoke-Component $pastDueCard 'SetActionsVisible' @($false)
    Assert-Migration ($todoMore[0].Visibility -eq 'Hidden' -and $todoTimestamp.Visibility -eq 'Visible' -and
        $todoTimestamp.Foreground -eq $timestampInk) 'Hiding actions restores the same timestamp appearance.'
    $doneCard = $todoCards[$done.Id]
    $selectedFill = $pastDueCard.Background
    $doneFill = $doneCard.Background
    $mouseEnter = [Windows.Input.MouseEventArgs]::new([Windows.Input.Mouse]::PrimaryDevice, 0)
    $mouseEnter.RoutedEvent = [Windows.UIElement]::MouseEnterEvent
    $doneCard.RaiseEvent($mouseEnter)
    Assert-Migration ($doneCard.Background -eq $selectedFill -and $pastDueCard.Background -ne $selectedFill) `
        'Hover highlights the current todo without clicking.'
    $mouseLeave = [Windows.Input.MouseEventArgs]::new([Windows.Input.Mouse]::PrimaryDevice, 0)
    $mouseLeave.RoutedEvent = [Windows.UIElement]::MouseLeaveEvent
    $doneCard.RaiseEvent($mouseLeave)
    Assert-Migration ($doneCard.Background -eq $doneFill -and $pastDueCard.Background -eq $selectedFill) `
        'Leaving a todo restores the selection.'
    $todoMenu = $doneMenu = $null
    try {
        $todoMore[0].RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent, $todoMore[0]))
        $todoMenu = $todoMore[0].ContextMenu
        Assert-Migration $todoMenu.IsOpen 'The ellipsis still opens the selected todo menu.'
        Assert-Migration ($todoMenu.Items.Count -eq 3 -and
            @($todoMenu.Items | Where-Object { $_ -is [Windows.Controls.MenuItem] -and $_.MinHeight -eq 24 }).Count -eq 3) 'A selected todo exposes compact pin, edit and delete commands.'
        $todoMenu.IsOpen = $false
        $handled = Invoke-CardRightClick $doneCard.Child
        $doneMenu = (Find-Visuals $doneCard ([Windows.Controls.Button]) | Where-Object ContextMenu).ContextMenu
        Assert-Migration ($handled -and $doneMenu.IsOpen -and $done.Done -and
            (Invoke-Component $todoCatalog 'SelectedCard') -eq $doneCard) 'A completed todo opens its own actions on right-click and stays completed.'
        $handled = Invoke-CardRightClick $todoComplete[0]
        Assert-Migration ($handled -and $todoMenu.IsOpen -and -not $doneMenu.IsOpen -and
            $todoMenu.PlacementTarget -eq $todoMore[0] -and -not $pastDue.Done -and
            (Invoke-Component $todoCatalog 'SelectedCard') -eq $pastDueCard) 'Right-clicking a completion button switches menus without toggling the todo.'
    } finally {
        if ($doneMenu) { $doneMenu.IsOpen = $false }
        if ($todoMenu) { $todoMenu.IsOpen = $false }
    }
    $todoSearch = $todoCatalogType.GetField('search', $instanceFlags).GetValue($todoCatalog)
    $todoSearchPill = $todoSearch.Parent.Parent.Parent
    $todoAdd = @(Find-Visuals $todoCatalog.Content ([Windows.Controls.Button]) | Where-Object {
        [Windows.Automation.AutomationProperties]::GetName($_) -eq '新增待办'
    })
    Assert-Migration ($todoAdd.Count -eq 1 -and $todoAdd[0].Parent.Children.Count -eq 3 -and
        $todoAdd[0].Parent.Children[1] -eq $todoAdd[0] -and $todoSearchPill.Child.Children.Count -eq 2 -and
        $todoSearchPill.BorderThickness.Left -eq 1 -and $null -eq $todoSearch.FocusVisualStyle -and
        $allTab.FontWeight -eq [Windows.FontWeights]::SemiBold -and $todayTab.FontWeight -eq [Windows.FontWeights]::Normal) `
        'The title bar holds pin, add and close. Search is borderless without a count, and the active text tab stands out.'
    Assert-Migration ([Math]::Abs($allTab.ActualWidth - $todayTab.ActualWidth) -le 1 -and
        [Math]::Abs($allTab.ActualWidth + $todayTab.ActualWidth - $todoSearchPill.ActualWidth) -le 1 -and
        [Math]::Abs($allTab.ActualHeight - 31) -le 1) `
        'The two todo tabs keep the original height and split the full search width equally.'
    $todoSearch.Text = 'Completed task'
    $todoCatalog.Content.UpdateLayout()
    $todoSearchCopy = @(Find-Visuals $todoCatalog.Content ([Windows.Controls.TextBlock]) | Select-Object -ExpandProperty Text)
    Assert-Migration ($allTabText[1].Text -eq '3' -and $todoCards.Count -eq 1 -and $todoCards.ContainsKey($done.Id)) `
        'A completed-only search keeps the tab total and shows the matching completed card.'
    Assert-Migration ($todoSearchCopy -contains '没有匹配的进行中待办') `
        'A completed-only search keeps a matching empty state for active tasks.'
    $collapseCompleted = @(Find-Visuals $todoCatalog.Content ([Windows.Controls.Button]) | Where-Object {
        [Windows.Automation.AutomationProperties]::GetName($_) -eq '收起已完成待办'
    })[0]
    $collapseCompleted.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent))
    Assert-Migration ($allTabText[1].Text -eq '3' -and $todoCards.Count -eq 0) `
        'Collapsing completed tasks removes their search results without changing the active count.'
    $todoSearch.Clear()
    $catalogSearch.Clear()
    foreach ($theme in $allThemes) {
        Invoke-Component $desktopCardTheme 'Apply' @($theme.Id)
        $inputFill = $app.Resources['CardTheme.SearchSurface']
        $inputEdge = $app.Resources['CardTheme.SearchBorder']
        Assert-Migration ($catalogSearchPill.Background -eq $inputFill -and $todoSearchPill.Background -eq $inputFill -and
            $catalogSearchPill.BorderBrush -eq $inputEdge -and $todoSearchPill.BorderThickness.Left -eq 1 -and
            $todoSearchPill.BorderBrush -eq $app.Resources['CardTheme.TodoCardLine'] -and
            $allTab.Foreground -eq $app.Resources['CardTheme.Accent'] -and
            $inputFill.Color -ne $inputEdge.Color -and $inputFill -ne $app.Resources['CardTheme.Surface']) `
            "The $($theme.Name) search field updates independently of the window surface."
        if ($theme.Id -in 3, 9) {
            Render-Window $catalog ('catalog-search-' + $theme.Id)
            Render-Window $todoCatalog ('todo-search-' + $theme.Id)
        }
    }
    Invoke-Component $desktopCardTheme 'Apply' @(2)

    Add-Type -TypeDefinition @'
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

public sealed class KimNotesPrivateSyncProbe : HttpMessageHandler
{
    public int Requests;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Requests++;
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("{}") });
    }
}
'@ -ReferencedAssemblies 'System.Net.Http'
    Invoke-Component $config 'SetConfigValue' @('checkBox3', 'True')
    $probe = [KimNotesPrivateSyncProbe]::new()
    $privateApi = New-Component 'KimNotes.utils.CloudApi' @($probe)
    $privateSync = New-Component 'KimNotes.utils.CloudSync' @($privateApi, $true, $null)
    $privateType = $privateSync.GetType()
    $privateTimer = $privateType.GetField('timer', $instanceFlags).GetValue($privateSync)
    $privateLogin = New-Component 'KimNotes.utils.CloudSession'
    $privateLogin.UserId = [Guid]::NewGuid().ToString()
    $privateType.GetProperty('Session', $instanceFlags).SetValue($privateSync, $privateLogin)
    $privateAccount = New-Component 'KimNotes.Windows.Settings.AccountWindow' @($privateSync)
    $privatePanel = $privateAccount.GetType().GetProperty('Panel', $instanceFlags).GetValue($privateAccount)
    $syncButton = $privatePanel.GetType().GetField('synchronize', $instanceFlags).GetValue($privatePanel)
    $null = (Invoke-Component $privateSync 'SyncNow' @($true)).GetAwaiter().GetResult()
    Assert-Migration (-not $privateTimer.IsEnabled -and -not $syncButton.IsEnabled -and $probe.Requests -eq 0) `
        'Private mode disables scheduled and manual sync, even with a saved session, without sending a request.'
    Invoke-Component $config 'SetConfigValue' @('checkBox3', 'False')
    Invoke-Component $privateSync 'ApplyPrivacyMode'
    $privateAccount.Dispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::Background)
    Assert-Migration ($privateTimer.IsEnabled -and $syncButton.IsEnabled) 'Leaving private mode restores normal sync controls and scheduling.'
    Assert-Migration ($blank.SaveCurrentNoteSafe() -and $null -ne $blank.FilePath) 'A note using a classic theme saves normally.'
    $themeSeed = New-Component 'KimNotes.Windows.Notes.NoteWindow'
    Invoke-Component $themeSeed 'Connect' @($notes, $null, $null)
    Invoke-Component $themeSeed 'SelectTheme' @(11)
    $themeSeed.Close()
    Invoke-Component $config 'InitSettings'
    $newThemeProbe = New-Component 'KimNotes.Windows.Notes.NoteWindow'
    Invoke-Component $newThemeProbe 'Connect' @($notes, $null, $null)
    try {
        Assert-Migration ($null -eq $themeSeed.FilePath -and
            $newThemeProbe.Content.Background -eq (Invoke-Component $themeBrushes 'Body' @($allThemes[11]))) `
            'The most recent swatch persists across settings reload and becomes the new note color even after closing an empty note.'
    } finally { $newThemeProbe.DiscardAndClose() }
    $classicReopened = New-Component 'KimNotes.Windows.Notes.NoteWindow'
    Invoke-Component $classicReopened 'Connect' @($notes, $blank.FilePath, $null)
    Assert-Migration ($classicReopened.Content.Background -eq (Invoke-Component $themeBrushes 'Body' @($allThemes[13]))) `
        'Reopening a saved note restores its own classic theme with a different new-note default.'
    Invoke-Component $classicReopened 'SelectTheme' @(13)
    Invoke-Component $config 'InitSettings'
    Assert-Migration ((Invoke-Component $config 'GetConfigValue' @('theme')) -ceq '13') `
        'Selecting the already checked swatch updates the new-note default.'
    $storedTheme = $blank.GetType().GetField('themeId', $instanceFlags)
    foreach ($neutralId in 14, 15) {
        Invoke-Component $blank 'SelectTheme' @($neutralId)
        Assert-Migration ($blank.SaveCurrentNoteSafe()) "Solid theme $neutralId saves normally."
        Invoke-Component $config 'InitSettings'
        $reopened = New-Component 'KimNotes.Windows.Notes.NoteWindow'
        Invoke-Component $reopened 'Connect' @($notes, $blank.FilePath, $null)
        Assert-Migration ($storedTheme.GetValue($reopened) -eq $neutralId -and
            $reopened.Content.Background.Color -eq $expectedClassicPalettes[$neutralId][0] -and
            (Invoke-Component $config 'GetConfigValue' @('theme')) -ceq "$neutralId") `
            "Solid theme $neutralId survives reopening and becomes the new-note default."
        $reopened.DiscardAndClose()
    }
    foreach ($entry in $legacyThemeIds.GetEnumerator()) {
        $retiredId = [int]$entry.Key
        Invoke-Component $blank 'SelectTheme' @($retiredId)
        Assert-Migration ($blank.SaveCurrentNoteSafe()) "A note using legacy theme $retiredId saves normally."
        $retiredReopened = New-Component 'KimNotes.Windows.Notes.NoteWindow'
        Invoke-Component $retiredReopened 'Connect' @($notes, $blank.FilePath, $null)
        Assert-Migration ($storedTheme.GetValue($retiredReopened) -eq $retiredId -and
            $retiredReopened.Content.Background -eq (Invoke-Component $themeBrushes 'Body' @($allThemes[$entry.Value]))) `
            "Reopening a note with legacy theme $retiredId keeps its ID and displays the replacement theme."
    }

    # Exercise HWND visibility after the offscreen layout checks.
    $desktopEndpoints = $assembly.GetType('KimNotes.utils.DesktopEndpoints', $true)
    if ($desktopEndpoints.GetProperty('WebsiteRoot', $staticFlags).GetValue($null)) {
        function New-RegistrationWindow {
            $window = New-Component 'KimNotes.Windows.Settings.AccountWindow' @($cloud)
            $window.ShowActivated = $window.ShowInTaskbar = $false
            $window.Opacity = 0
            $window.WindowStartupLocation = [Windows.WindowStartupLocation]::Manual
            $window.Left = $window.Top = -10000
            return $window
        }
        $registrationAccount = New-RegistrationWindow
        $panelProperty = $registrationAccount.GetType().GetProperty('Panel', $instanceFlags)
        $registrationPanel = $panelProperty.GetValue($registrationAccount)
        $oldContext = [Threading.SynchronizationContext]::Current
        $dispatcher = [Windows.Threading.Dispatcher]::CurrentDispatcher
        [Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new($dispatcher))
        try {
            $registrationAccount.Show()
            $browserFailed = [Func[string, string]]{ param($route) return '模拟浏览器启动失败' }
            $failed = Invoke-Component $registrationPanel 'Register' @($browserFailed)
            $null = $failed.GetAwaiter().GetResult()
            $registrationStatus = $registrationPanel.GetType().GetField('status', $instanceFlags).GetValue($registrationPanel)
            Assert-Migration ($registrationAccount.IsVisible -and $registrationStatus.Text -eq '模拟浏览器启动失败') `
                'A browser launch failure leaves the ordinary account form visible with its error.'
            $browserOpened = [Func[string, string]]{ param($route) return [NullString]::Value }
            $registration = Invoke-Component $registrationPanel 'Register' @($browserOpened)
            $background = $pendingField.GetValue($registrationPanel)
            Assert-Migration (-not $registrationAccount.IsVisible -and -not $registration.IsCompleted -and
                $background -and -not $background.IsCancellationRequested) `
                'Opening the browser hides the account without cancelling the registration listener.'
            $background.Cancel()
            $deadline = [Diagnostics.Stopwatch]::StartNew()
            while (!$registration.IsCompleted -and $deadline.Elapsed.TotalSeconds -lt 3) {
                $dispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::Background)
                Start-Sleep -Milliseconds 10
            }
            Assert-Migration ($registration.Status -eq [Threading.Tasks.TaskStatus]::RanToCompletion -and !$registrationAccount.IsVisible) `
                'Cancelling the listener keeps the hidden account from returning unexpectedly.'
            $handoff = $assembly.GetType('KimNotes.Windows.Settings.DesktopRegistrationHandoff', $true)
            $limit = $handoff.GetField('Limit', [Reflection.BindingFlags]'Static,NonPublic')
            $normalLimit = $limit.GetValue($null)
            try {
                Assert-Migration (!$registrationAccount.IsLoaded) 'Explicit cancellation closes the hidden standalone registration window.'
                $registrationAccount = New-RegistrationWindow
                $registrationPanel = $panelProperty.GetValue($registrationAccount)
                $registrationStatus = $registrationPanel.GetType().GetField('status', $instanceFlags).GetValue($registrationPanel)
                $registrationAccount.Show()
                $limit.SetValue($null, [TimeSpan]::FromMilliseconds(100))
                $timeout = Invoke-Component $registrationPanel 'Register' @($browserOpened)
                $deadline.Restart()
                while (!$timeout.IsCompleted -and $deadline.Elapsed.TotalSeconds -lt 3) {
                    $dispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::Background)
                    Start-Sleep -Milliseconds 10
                }
                Assert-Migration ($timeout.IsCompleted -and $registrationAccount.IsVisible -and
                    $registrationStatus.Text.Contains('超时')) 'A timed-out registration restores the form and explains how to sign in.'
            } finally { $limit.SetValue($null, $normalLimit) }
        } finally {
            $registrationAccount.Close()
            [Threading.SynchronizationContext]::SetSynchronizationContext($oldContext)
        }
    }
}
finally {
    if ($privateSync) { $privateSync.Dispose() }
    if ($transferSession) { $transferSession.Dispose() }
    if ($reception) { $reception.Dispose() }
    if ($cloud) { $cloud.Dispose() }
    [Environment]::SetEnvironmentVariable('KIMNOTES_DATA_DIR', $oldDataDirectory)
    if ([IO.Directory]::Exists($testDirectory) -and
        [IO.Path]::GetFullPath($testDirectory).StartsWith([IO.Path]::GetTempPath(), [StringComparison]::OrdinalIgnoreCase) -and
        [IO.Path]::GetFileName($testDirectory).StartsWith('KimNotes-wpf-migration-')) {
        Remove-Item -LiteralPath $testDirectory -Recurse -Force
    }
}
