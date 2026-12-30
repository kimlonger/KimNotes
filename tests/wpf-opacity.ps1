param([Parameter(Mandatory = $true)][string]$Executable)

$ErrorActionPreference = 'Stop'
if ([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') {
    throw 'Run this check using Windows PowerShell with -Sta.'
}

function Assert-Opacity([bool]$Condition, [string]$Description) {
    if (-not $Condition) { throw $Description }
    $Description
}

function Pump-Dispatcher([Windows.Threading.Dispatcher]$Dispatcher) {
    $Dispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::ApplicationIdle)
}

$previousProfile = $env:KIMNOTES_DATA_DIR
$profilePath = Join-Path ([IO.Path]::GetTempPath()) ('KimNotes-wpf-opacity-' + [guid]::NewGuid().ToString('N'))
$env:KIMNOTES_DATA_DIR = $profilePath
$runtime = $null
try {
    Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase
    $assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Executable).Path)
    # Pumping WPF bindings must not trigger App.OnStartup single-instance shutdown logic.
    $app = [Windows.Application]::new()
    $app.ShutdownMode = [Windows.ShutdownMode]::OnExplicitShutdown

    $instance = [Reflection.BindingFlags]'Instance,NonPublic'
    $static = [Reflection.BindingFlags]'Static,NonPublic'

    $configType = $assembly.GetType('KimNotes.utils.InitConfig', $true)
    $storageType = $assembly.GetType('KimNotes.utils.Storage', $true)
    $noteType = $assembly.GetType('KimNotes.Windows.Notes.NoteWindow', $true)
    $themeType = $assembly.GetType('KimNotes.NoteTheme', $true)
    $brushesType = $assembly.GetType('KimNotes.Windows.Presentation.NoteThemeBrushes', $true)
    $settingsType = $assembly.GetType('KimNotes.Windows.Settings.SettingsWindow', $true)
    $desktopSettingsType = $assembly.GetType('KimNotes.Windows.Runtime.DesktopSettings', $true)
    $workspaceType = $assembly.GetType('KimNotes.Windows.Notes.NoteWorkspace', $true)
    $cloudSyncType = $assembly.GetType('KimNotes.utils.CloudSync', $true)
    $hotkeysType = $assembly.GetType('KimNotes.Windows.Runtime.GlobalHotkeys', $true)
    $shadowType = $assembly.GetType('KimNotes.Windows.Notes.NoteShadow', $true)
    $cardThemeType = $assembly.GetType('KimNotes.Windows.Presentation.DesktopCardTheme', $true)
    $frameType = $assembly.GetType('KimNotes.Windows.Presentation.WindowFrame', $true)
    $surfaceOpacityProp = $frameType.GetProperty('SurfaceOpacity', $instance)
    function Get-SurfaceOpacity($frame) { [double]$surfaceOpacityProp.GetValue($frame) }

    $configType.GetMethod('InitSettings').Invoke($null, @())
    $cardThemeType.GetMethod('Ensure', $static).Invoke($null, @())

    # 1. Config parsing & clamping contracts
    $parseMethod = $configType.GetMethod('ParseNoteBackgroundOpacity', $static)
    Assert-Opacity ($parseMethod.Invoke($null, @('100')) -eq 100 -and
        $parseMethod.Invoke($null, @('15')) -eq 20 -and
        $parseMethod.Invoke($null, @('-5')) -eq 20 -and
        $parseMethod.Invoke($null, @('140')) -eq 100 -and
        $parseMethod.Invoke($null, @('invalid')) -eq 100 -and
        $parseMethod.Invoke($null, @([string]$null)) -eq 100) `
        'ParseNoteBackgroundOpacity clamps out-of-range numbers and falls back to 100 on invalid inputs.'

    # 2. Settings format page UI, preview card layering, and StageDefaults/UndoDefaults
    $recordedChanges = [Collections.Generic.List[Collections.Generic.Dictionary[string,string]]]::new()
    $applyCallback = [Func[Collections.Generic.Dictionary[string,string], string]]{
        param($changes)
        $recordedChanges.Add($changes)
        $null
    }
    $settings = $settingsType.GetConstructors($instance)[0].Invoke(@($applyCallback, $null, $null))
    $settingsType.GetMethod('SelectPage', $instance).Invoke($settings, @('format'))
    $settings.Width = 750
    $settings.Height = 530
    $settingsSize = [Windows.Size]::new(750, 530)
    $settings.Content.Measure($settingsSize)
    $settings.Content.Arrange([Windows.Rect]::new($settingsSize))
    $settings.Content.UpdateLayout()

    $settingsScroll = $settingsType.GetField('scroll', $instance).GetValue($settings)
    Assert-Opacity ($settingsScroll.ScrollableHeight -le 1 -and
        $settingsScroll.ComputedVerticalScrollBarVisibility -ne [Windows.Visibility]::Visible) `
        'Settings format page fits at default 750x530 without a vertical scrollbar.'

    $opacitySlider = $settingsType.GetField('opacitySlider', $instance).GetValue($settings)
    $opacityValueText = $settingsType.GetField('opacityValueText', $instance).GetValue($settings)
    $noteSizeMode = $settingsType.GetField('noteSizeMode', $instance).GetValue($settings)
    $previewPaperFill = $settingsType.GetField('previewPaperFill', $instance).GetValue($settings)
    $previewBackdrop = $settingsType.GetField('previewBackdrop', $instance).GetValue($settings)
    $bodySample = $settingsType.GetField('bodySample', $instance).GetValue($settings)

    Assert-Opacity ($opacitySlider.Minimum -eq 20 -and $opacitySlider.Maximum -eq 100 -and $opacitySlider.Value -eq 100 -and
        $opacityValueText.Text -ceq '100%' -and $previewPaperFill.Opacity -eq 1 -and
        $previewBackdrop.Visibility -eq [Windows.Visibility]::Collapsed -and
        $bodySample.Opacity -eq 1 -and
        ($noteSizeMode.Children.Content -join ',') -ceq '默认,沿用上次' -and
        $noteSizeMode.Children[0].IsChecked) `
        'Settings format page starts at 100% opacity and default window size mode.'

    $opacitySlider.Value = 65
    $noteSizeMode.Children[1].IsChecked = $true
    $settings.Content.UpdateLayout()
    $draft = $settingsType.GetMethod('ReadDraft', $instance).Invoke($settings, @())
    Assert-Opacity ($draft['noteBackgroundOpacity'] -ceq '65' -and
        $draft['reuseNoteSize'] -ceq 'True' -and
        $opacityValueText.Text -ceq '65%' -and
        [Math]::Abs($previewPaperFill.Opacity - 0.65) -lt 0.001 -and
        $previewBackdrop.Visibility -eq [Windows.Visibility]::Visible -and
        $bodySample.Opacity -eq 1) `
        'Changing global opacity updates the preview paper and draft while keeping sample text at 100% opacity.'

    $settingsType.GetMethod('StageDefaults', $instance).Invoke($settings, @())
    $resetDraft = $settingsType.GetMethod('ReadDraft', $instance).Invoke($settings, @())
    Assert-Opacity ($opacitySlider.Value -eq 100 -and $opacityValueText.Text -ceq '100%' -and
        $resetDraft['reuseNoteSize'] -ceq 'False' -and $noteSizeMode.Children[0].IsChecked -and
        $previewBackdrop.Visibility -eq [Windows.Visibility]::Collapsed) `
        'StageDefaults restores global background opacity to 100%, resets window size to default, and hides the checkerboard.'
    $settingsType.GetMethod('UndoDefaults', $instance).Invoke($settings, @())
    $undoDraft = $settingsType.GetMethod('ReadDraft', $instance).Invoke($settings, @())
    Assert-Opacity ($opacitySlider.Value -eq 65 -and $opacityValueText.Text -ceq '65%' -and
        $undoDraft['reuseNoteSize'] -ceq 'True' -and $noteSizeMode.Children[1].IsChecked -and
        [Math]::Abs($previewPaperFill.Opacity - 0.65) -lt 0.001) `
        'UndoDefaults restores the previous custom global opacity and window size preference.'
    $settings.Close()

    # 3. Two-layer scope, live open-note sync, independent persistence without touching RTF, and shadow hiding at 20%
    $workspace = [Activator]::CreateInstance($workspaceType, $true)
    $cloud = [Activator]::CreateInstance($cloudSyncType, $instance, $null, @($null, $false, $null), $null)
    $hotkeys = $hotkeysType.GetConstructors($instance)[0].Invoke(@(, [Action[]]@({}, {}, {}, {}, {})))
    $desktopSettings = $desktopSettingsType.GetConstructors($instance)[0].Invoke(@($workspace, $hotkeys, $cloud, [Action[bool]]{}, [Action]{}))

    $noteA = $workspaceType.GetMethod('New', $instance).Invoke($workspace, @('第一张跟随默认', $null))
    $noteB = $workspaceType.GetMethod('New', $instance).Invoke($workspace, @('第二张单独锁定', $null))
    Pump-Dispatcher $noteA.Dispatcher

    Assert-Opacity ($noteA.SaveCurrentNoteSafe() -and $noteB.SaveCurrentNoteSafe()) 'Both notes save initially.'
    $pathA = $noteA.FilePath
    $pathB = $noteB.FilePath
    $rtfBytesBeforeB = [IO.File]::ReadAllBytes($pathB)

    # Lock noteB independently to 50%
    $noteType.GetMethod('CommitOpacity', $instance).Invoke($noteB, @(50))
    $frameA = $noteA.FindName('NoteFrame')
    $frameB = $noteB.FindName('NoteFrame')
    $editorB = $noteB.FindName('Editor')
    $metaB = $storageType.GetMethod('Metadata').Invoke($null, @($pathB))
    $rtfBytesAfterB = [IO.File]::ReadAllBytes($pathB)
    $dirtyB = $noteType.GetField('dirty', $instance).GetValue($noteB)
    Assert-Opacity ($metaB.BackgroundOpacity -eq 50 -and (-not $dirtyB) -and
        [Math]::Abs((Get-SurfaceOpacity $frameB) - 0.5) -lt 0.001 -and $noteB.Opacity -eq 1 -and $editorB.Opacity -eq 1 -and
        [Linq.Enumerable]::SequenceEqual($rtfBytesBeforeB, $rtfBytesAfterB)) `
        'Per-note opacity saves only to sidecar metadata without dirtying or rewriting the RTF content.'

    # Save global default = 75%
    $changes = [Collections.Generic.Dictionary[string,string]]::new()
    $changes['noteBackgroundOpacity'] = '75'
    $err = $desktopSettingsType.GetMethod('Apply', $instance).Invoke($desktopSettings, @(,$changes))
    Assert-Opacity ([string]::IsNullOrEmpty($err)) "Applying global opacity succeeded: $err"

    Assert-Opacity ([Math]::Abs((Get-SurfaceOpacity $frameA) - 0.75) -lt 0.001 -and $noteA.Opacity -eq 1 -and
        [Math]::Abs((Get-SurfaceOpacity $frameB) - 0.50) -lt 0.001) `
        'Updating global opacity updates default-following notes immediately while preserving independent overrides.'

    # Check quick panel state for noteA (default) and noteB (custom)
    $moreA = $noteA.FindName('MoreButton')
    $moreA.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent, $moreA))
    $popupA = $noteType.GetField('morePopup', $instance).GetValue($noteA)
    $panelA = $popupA.Child
    $sliderA = $panelA.GetType().GetField('opacitySlider', $instance).GetValue($panelA)
    $valBtnA = $panelA.GetType().GetField('opacityValueButton', $instance).GetValue($panelA)
    Assert-Opacity ($sliderA.Value -eq 75 -and $valBtnA.Content -ceq '75%' -and (-not $valBtnA.Focusable)) `
        'Default-following note displays global 75% without reset affordance.'

    $moreB = $noteB.FindName('MoreButton')
    $moreB.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent, $moreB))
    $popupB = $noteType.GetField('morePopup', $instance).GetValue($noteB)
    $panelB = $popupB.Child
    $sliderB = $panelB.GetType().GetField('opacitySlider', $instance).GetValue($panelB)
    $valBtnB = $panelB.GetType().GetField('opacityValueButton', $instance).GetValue($panelB)
    Assert-Opacity ($sliderB.Value -eq 50 -and $valBtnB.Content -ceq '50%' -and $valBtnB.Focusable -and
        $valBtnB.ToolTip.Content -ceq '点击恢复默认（75%）') `
        'Independently overridden note shows 50% with themed click-to-reset tooltip.'

    $resetTip = $valBtnB.ToolTip
    $previewOpacity = $noteType.GetMethod('PreviewOpacity', $instance)
    foreach ($value in 51..65) { $previewOpacity.Invoke($noteB, @($value)) }
    Assert-Opacity ([object]::ReferenceEquals($resetTip, $valBtnB.ToolTip) -and $valBtnB.Content -ceq '65%' -and
        $storageType.GetMethod('Metadata').Invoke($null, @($pathB)).BackgroundOpacity -eq 50) `
        'Previewing slider positions reuses the reset tooltip and does not write intermediate values.'

    # Dragging/committing noteB to match global 75 clears independent override to null
    $noteType.GetMethod('CommitOpacity', $instance).Invoke($noteB, @(75))
    $metaBAfterMatch = $storageType.GetMethod('Metadata').Invoke($null, @($pathB))
    Assert-Opacity ($null -eq $metaBAfterMatch.BackgroundOpacity -and [Math]::Abs((Get-SurfaceOpacity $frameB) - 0.75) -lt 0.001) `
        'Matching global default opacity clears BackgroundOpacity back to null.'

    # Set noteB back to 20%, close, reopen from disk, verify reload + hidden shadow + ResetOpacity
    $noteType.GetMethod('CommitOpacity', $instance).Invoke($noteB, @(20))
    $shadowB = $frameB.GetType().GetProperty('Shadow', $instance).GetValue($frameB)
    $effectiveShadow = $shadowType.GetMethod('EffectiveOpacity', $instance).Invoke($shadowB, @())
    Assert-Opacity ($effectiveShadow -le 0.01) 'At 20% floor, outer shadow fades out cleanly so translucent cards never show muddy outlines.'
    $noteB.Close()
    Pump-Dispatcher $noteA.Dispatcher

    $reopenedB = $workspaceType.GetMethod('Open', $instance).Invoke($workspace, @($pathB))
    $reopenedFrameB = $reopenedB.FindName('NoteFrame')
    Assert-Opacity ([Math]::Abs((Get-SurfaceOpacity $reopenedFrameB) - 0.20) -lt 0.001 -and
        $noteType.GetProperty('EffectiveBackgroundOpacity', $instance).GetValue($reopenedB) -eq 20) `
        'Reopening a saved note restores its persisted independent 20% opacity.'

    $matching = [Collections.Generic.Dictionary[string,string]]::new()
    $matching['noteBackgroundOpacity'] = '20'
    $null = $desktopSettingsType.GetMethod('Apply', $instance).Invoke($desktopSettings, @(,$matching))
    $more = $reopenedB.FindName('MoreButton')
    $more.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent, $more))
    $panel = $noteType.GetField('morePopup', $instance).GetValue($reopenedB).Child
    $reset = $panel.GetType().GetField('opacityValueButton', $instance).GetValue($panel)
    Assert-Opacity ($reset.Focusable -and $reset.ToolTip.Content -ceq '点击恢复默认（20%）' -and
        $storageType.GetMethod('Metadata').Invoke($null, @($pathB)).BackgroundOpacity -eq 20) `
        'An independent value remains resettable when the global default changes to match it.'
    $reset.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent, $reset))
    $null = $desktopSettingsType.GetMethod('Apply', $instance).Invoke($desktopSettings, @(,$changes))
    $metaBAfterReset = $storageType.GetMethod('Metadata').Invoke($null, @($pathB))
    Assert-Opacity ($null -eq $metaBAfterReset.BackgroundOpacity -and !$reset.Focusable -and
        [Math]::Abs((Get-SurfaceOpacity $reopenedFrameB) - 0.75) -lt 0.001) `
        'ResetOpacity clears the override in sidecar metadata and immediately rejoins the 75% global default.'

    $pending = $noteType.GetField('opacityPendingSave', $instance)
    $timer = $noteType.GetField('autoSave', $instance).GetValue($reopenedB)
    $rtfTime = [IO.File]::GetLastWriteTimeUtc($pathB)
    $lock = [IO.File]::Open($pathB + '.meta.json', 'Open', 'Read', 'None')
    try {
        $noteType.GetMethod('CommitOpacity', $instance).Invoke($reopenedB, @(58))
        Assert-Opacity ($pending.GetValue($reopenedB) -and $timer.IsEnabled -and
            !$noteType.GetField('dirty', $instance).GetValue($reopenedB)) `
            'An exclusive sidecar lock schedules a metadata retry without dirtying the note.'
    } finally { $lock.Dispose() }
    $reopenedB.ReloadCloud()
    $noteType.GetMethod('CheckAutoSave', $instance).Invoke($reopenedB, @([DateTime]::UtcNow.AddMinutes(1)))
    $retried = $storageType.GetMethod('Metadata').Invoke($null, @($pathB))
    Assert-Opacity (!$pending.GetValue($reopenedB) -and !$timer.IsEnabled -and $retried.BackgroundOpacity -eq 58 -and
        $retried.ThemeId -eq $metaBAfterReset.ThemeId -and $retried.CreatedAtUtc -eq $metaBAfterReset.CreatedAtUtc -and
        [IO.File]::GetLastWriteTimeUtc($pathB) -eq $rtfTime) `
        'A reload preserves the pending opacity and the retry saves it without rewriting the RTF or changing theme and creation time.'

    # At 100%, classic theme restores exact NoteBars
    $changes100 = [Collections.Generic.Dictionary[string,string]]::new()
    $changes100['noteBackgroundOpacity'] = '100'
    $null = $desktopSettingsType.GetMethod('Apply', $instance).Invoke($desktopSettings, @(,$changes100))
    $allThemes = $themeType.GetField('All').GetValue($null)
    $currentThemeId = $noteType.GetField('themeId', $instance).GetValue($noteA)
    $expectedBars = $brushesType.GetMethod('NoteBars', $static).Invoke($null, [object[]]@($allThemes[$currentThemeId]))
    Assert-Opacity ($noteA.Resources['NoteTitleBrush'] -eq $expectedBars.Item1 -and
        $noteA.Resources['NoteToolsBrush'] -eq $expectedBars.Item2) `
        'At 100%, titlebar and toolbar brushes match NoteThemeBrushes.NoteBars verbatim.'

    $noteA.Close()
    $reopenedB.Close()
    $hotkeys.Dispose()
    $cloud.Dispose()
} finally {
    $env:KIMNOTES_DATA_DIR = $previousProfile
    if (Test-Path $profilePath) { Remove-Item -Recurse -Force $profilePath -ErrorAction SilentlyContinue }
}
