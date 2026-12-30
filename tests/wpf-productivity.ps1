param([Parameter(Mandatory = $true)][string]$Executable)

$ErrorActionPreference = 'Stop'
if ([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') {
    throw 'Run this check using Windows PowerShell -Sta.'
}

function Assert-Productivity([bool]$Condition, [string]$Description) {
    if (-not $Condition) { throw $Description }
    $Description
}

function Pump-Dispatcher([Windows.Threading.Dispatcher]$Dispatcher) {
    $Dispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::ApplicationIdle)
}

$previousProfile = $env:KIMNOTES_DATA_DIR
$profilePath = Join-Path ([IO.Path]::GetTempPath()) ('KimNotes-wpf-productivity-' + [guid]::NewGuid().ToString('N'))
$env:KIMNOTES_DATA_DIR = $profilePath

try {
    Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase, System.Drawing
    $assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Executable).Path)
    $app = [Windows.Application]::new()
    $app.ShutdownMode = [Windows.ShutdownMode]::OnExplicitShutdown

    $instance = [Reflection.BindingFlags]'Instance,Public,NonPublic'
    $static = [Reflection.BindingFlags]'Static,Public,NonPublic'

    function Get-Prop($Obj, [string]$Name) {
        $Obj.GetType().GetProperty($Name, $instance).GetValue($Obj)
    }
    function Invoke-Method($Obj, [string]$Name, [object[]]$MethodArgs = @()) {
        $Obj.GetType().GetMethod($Name, $instance).Invoke($Obj, $MethodArgs)
    }

    $configType = $assembly.GetType('KimNotes.utils.InitConfig', $true)
    $cardThemeType = $assembly.GetType('KimNotes.Windows.Presentation.DesktopCardTheme', $true)
    $clickThroughType = $assembly.GetType('KimNotes.Windows.Presentation.WindowClickThrough', $true)
    $pinType = $assembly.GetType('KimNotes.Windows.Capture.PinnedImageWindow', $true)
    $captureWorkspaceType = $assembly.GetType('KimNotes.Windows.Capture.CaptureWorkspace', $true)
    $textResultType = $assembly.GetType('KimNotes.Windows.Capture.CaptureTextResultWindow', $true)
    $softMarkerType = $assembly.GetType('KimNotes.Windows.Presentation.ISoftwareSurfaceWindow', $true)
    $noteWorkspaceType = $assembly.GetType('KimNotes.Windows.Notes.NoteWorkspace', $true)
    $noteType = $assembly.GetType('KimNotes.Windows.Notes.NoteWindow', $true)
    $placementType = $assembly.GetType('KimNotes.Windows.Notes.NotePlacement', $true)
    $shadowType = $assembly.GetType('KimNotes.Windows.Notes.NoteShadow', $true)
    $bossType = $assembly.GetType('KimNotes.Windows.Runtime.BossKeyController', $true)
    $hotkeysType = $assembly.GetType('KimNotes.Windows.Runtime.GlobalHotkeys', $true)
    $earType = $assembly.GetType('KimNotes.Windows.Presentation.ClickThroughEarWindow', $true)
    $settingsType = $assembly.GetType('KimNotes.Windows.Settings.SettingsWindow', $true)

    $configType.GetMethod('InitSettings').Invoke($null, @())
    $cardThemeType.GetMethod('Ensure', $static).Invoke($null, @())

    # 1. PinnedImageWindow opacity (Ctrl+wheel steps, clamping, reset, Replace keeping invisible test window) & click-through
    $pinBitmap = [Windows.Media.Imaging.WriteableBitmap]::new(160, 120, 96, 96, [Windows.Media.PixelFormats]::Bgra32, $null)
    $pinBitmap.Freeze()
    $pin = $pinType.GetConstructors($instance)[0].Invoke(@($pinBitmap, $true, $false, $null))
    $pin.Opacity = 0
    Invoke-Method $pin 'Open' @([System.Drawing.Point]::new(-12000, -12000))
    try {
        Invoke-Method $pin 'Replace' @($pinBitmap, $null)
        Assert-Productivity ($pin.Opacity -eq 0 -and [Math]::Abs((Get-Prop $pin 'PinOpacity') - 1.0) -lt 0.001 -and
            (-not (Get-Prop $pin 'ShouldShowClickThroughEar')) -and ($null -eq (Get-Prop $pin 'ClickThroughEar'))) `
            'Replace preserves test-controlled Window.Opacity and keeps cat-ear hidden at 100% opacity.'

        for ($i = 0; $i -lt 30; $i++) { Invoke-Method $pin 'AdjustPinOpacity' @(-120) }
        Assert-Productivity ([Math]::Abs((Get-Prop $pin 'PinOpacity') - 0.20) -lt 0.001 -and [Math]::Abs($pin.Opacity - 0.20) -lt 0.001) `
            'Pin Ctrl+Wheel opacity clamps cleanly at the 20% floor.'

        $ear = Get-Prop $pin 'ClickThroughEar'
        Assert-Productivity ((Get-Prop $pin 'ShouldShowClickThroughEar') -and $null -ne $ear -and $ear.IsVisible -and
            $softMarkerType.IsAssignableFrom($earType) -and
            [Math]::Abs($ear.Width - 38) -le 1 -and [Math]::Abs($ear.Height - 26) -le 1 -and
            (-not (Get-Prop $ear 'IsActiveState')) -and
            ((Get-Prop $ear 'ToolTipText') -ceq '点击开启鼠标穿透（Ctrl+2）')) `
            'Translucent pin reveals compact 38x26 (32x16 protruding sheep) ClickThroughEarWindow in software mode.'

        $earHost = $earType.GetField('earHost', $instance).GetValue($ear)
        $clickArgs1 = [Windows.Input.MouseButtonEventArgs]::new([Windows.Input.Mouse]::PrimaryDevice, 0, [Windows.Input.MouseButton]::Left)
        $clickArgs1.RoutedEvent = [Windows.UIElement]::MouseLeftButtonUpEvent
        $earHost.RaiseEvent($clickArgs1)
        Assert-Productivity ((Get-Prop $pin 'IsClickThrough') -and (Get-Prop $ear 'IsActiveState') -and
            ((Get-Prop $ear 'ToolTipText') -ceq '点击关闭鼠标穿透（Ctrl+2）')) `
            'Clicking top-right cat-ear enables pin click-through and lights up ear state.'

        $clickArgs2 = [Windows.Input.MouseButtonEventArgs]::new([Windows.Input.Mouse]::PrimaryDevice, 0, [Windows.Input.MouseButton]::Left)
        $clickArgs2.RoutedEvent = [Windows.UIElement]::MouseLeftButtonUpEvent
        $earHost.RaiseEvent($clickArgs2)
        Assert-Productivity ((-not (Get-Prop $pin 'IsClickThrough')) -and (-not (Get-Prop $ear 'IsActiveState')) -and
            (Get-Prop $pin 'ShouldShowClickThroughEar') -and $null -ne (Get-Prop $pin 'ClickThroughEar')) `
            'Clicking lit cat-ear disables click-through and keeps ear visible while pin remains translucent.'

        $panelField = $pinType.GetField('imagePanel', $instance).GetValue($pin)
        $resetItem = $pinType.GetField('resetOpacityMenuItem', $instance).GetValue($pin)
        $panelField.ContextMenu.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.ContextMenu]::OpenedEvent))
        Assert-Productivity ($resetItem.IsEnabled -and $panelField.ContextMenu.Items[0].Header -ceq '工具栏') `
            'Pin context menu enables Reset Opacity when translucent and preserves toolbar item order.'

        Invoke-Method $pin 'ResetPinOpacity'
        Assert-Productivity ([Math]::Abs((Get-Prop $pin 'PinOpacity') - 1.0) -lt 0.001 -and [Math]::Abs($pin.Opacity - 1.0) -lt 0.001 -and
            (-not (Get-Prop $pin 'ShouldShowClickThroughEar')) -and ($null -eq (Get-Prop $pin 'ClickThroughEar'))) `
            'ResetPinOpacity restores 100% opacity and closes ClickThroughEarWindow.'

        $placeEar = $earType.GetMethod('Place', $static, $null,
            @([System.Drawing.Rectangle], [System.Drawing.Rectangle], [double], [double], [bool].MakeByRefType()), $null)
        $workRect = [System.Drawing.Rectangle]::new(0, 0, 1920, 1040)
        $normalPin = [System.Drawing.Rectangle]::new(400, 200, 300, 220)
        $normalArgs = [object[]]@($normalPin, $workRect, 1.0, 1.0, $false)
        $normalBounds = $placeEar.Invoke($null, $normalArgs)
        Assert-Productivity ((-not $normalArgs[4]) -and $normalBounds.Top -eq ($normalPin.Top - 20) -and
            $normalBounds.Right -eq $normalPin.Right -and $normalBounds.Width -eq 38 -and $normalBounds.Height -eq 26) `
            'ClickThroughEarWindow aligns paws onto top-right pin edge with 16 DIP protrusion.'
        $topPin = [System.Drawing.Rectangle]::new(400, 4, 300, 220)
        $flipArgs = [object[]]@($topPin, $workRect, 1.0, 1.0, $false)
        $flipBounds = $placeEar.Invoke($null, $flipArgs)
        Assert-Productivity ($flipArgs[4] -and $flipBounds.Top -eq ($topPin.Bottom - 6) -and
            $flipBounds.Bottom -eq ($topPin.Bottom + 20) -and $flipBounds.Width -eq 38 -and $flipBounds.Height -eq 26) `
            'ClickThroughEarWindow switches to upright bottom-edge hold when pin touches screen top edge.'

        $pin.Opacity = 0
        $enabled = Invoke-Method $pin 'SetClickThrough' @($true)
        Assert-Productivity ($enabled -and (Get-Prop $pin 'IsClickThrough') -and
            $clickThroughType.GetMethod('IsEnabled', $static).Invoke($null, @($pin))) `
            'Enabling click-through sets WS_EX_TRANSPARENT on the pin HWND.'

        $cleared = Invoke-Method $pin 'SetClickThrough' @($false)
        Assert-Productivity ($cleared -and (-not (Get-Prop $pin 'IsClickThrough')) -and
            (-not $clickThroughType.GetMethod('IsEnabled', $static).Invoke($null, @($pin)))) `
            'Disabling click-through removes WS_EX_TRANSPARENT cleanly.'
    } finally { $pin.Close() }

    # 2. Note click-through (Topmost pairing + Reveal recovery), Roll-Up + ExpandedHeight preservation + NoteShadow cutout, Ctrl+F Search
    $workspace = [Activator]::CreateInstance($noteWorkspaceType, $true)
    $noteA = Invoke-Method $workspace 'New' @("第一行标题`r`n这是可搜索的第二行 Hello World 内容`r`n第三行末尾", $null)
    $noteB = Invoke-Method $workspace 'New' @("关闭对照便签", $null)
    $noteC = Invoke-Method $workspace 'New' @("隐藏不重开测试", $null)
    $noteA.Opacity = 0; $noteB.Opacity = 0; $noteC.Opacity = 0
    $noteA.Left = -12000; $noteA.Top = 120
    $noteB.Left = -11600; $noteB.Top = 120
    $noteC.Left = -11200; $noteC.Top = 120
    Pump-Dispatcher $noteA.Dispatcher

    # Roll-Up tests
    $originalHeight = $noteA.ActualHeight
    Invoke-Method $noteA 'SetCollapsed' @($true, $false)
    $noteA.UpdateLayout()
    $titleChrome = $noteA.FindName('TitleChrome')
    $saveStatus = $noteA.FindName('SaveStatus')
    $normalSize = $placementType.GetMethod('NormalSize', $static).Invoke($null, @($noteA))
    $capturedMeta = $placementType.GetMethod('CaptureState', $static).Invoke($null, @($noteA, 12, [Nullable[int]]$null))
    Assert-Productivity ((Get-Prop $noteA 'IsCollapsed') -and [Math]::Abs($noteA.Height - 33) -lt 1 -and $noteA.MinHeight -eq 33 -and
        $titleChrome.Visibility -eq [Windows.Visibility]::Visible -and
        $saveStatus.Text -ceq '第一行标题' -and
        [Math]::Abs($normalSize.Height - $originalHeight) -lt 1 -and
        $capturedMeta.Bounds.Height -ge 100) `
        'Rolled-up note shrinks to 33 DIP slim bar with title caption while preserving expanded height in metadata and NormalSize.'

    # Verify Deactivated keeps collapsed title strip visible
    Invoke-Method $noteA 'SetChromeVisible' @($false)
    Assert-Productivity ($titleChrome.Visibility -eq [Windows.Visibility]::Visible -and $titleChrome.IsHitTestVisible) `
        'Deactivating a rolled-up note keeps the slim title strip visible and clickable.'

    # Verify vertical resize is blocked while horizontal resize works when collapsed
    $chromeType = $assembly.GetType('KimNotes.Windows.Presentation.NoteWindowChrome', $true)
    $resizeEdgeMethod = $chromeType.GetMethod('ResizeEdge', $static)
    Assert-Productivity ($resizeEdgeMethod.Invoke($null, @([Windows.Point]::new(50, 1), 278.0, 33.0, $false)) -eq 0 -and
        $resizeEdgeMethod.Invoke($null, @([Windows.Point]::new(1, 16), 278.0, 33.0, $false)) -eq 10) `
        'Vertical resize edges are suppressed when collapsed while horizontal edges stay active.'

    # Verify NoteShadow 9-slice rendering at 77px height keeps clear center cutout and solid outer blur halo
    $tilesType = $shadowType.GetNestedType('Tiles', $instance)
    $tiles = $tilesType.GetConstructors($instance)[0].Invoke(@([Windows.DpiScale]::new(1, 1), 11.0))
    $dv = [Windows.Media.DrawingVisual]::new()
    $dc = $dv.RenderOpen()
    Invoke-Method $tiles 'Draw' @($dc, 322, 77)
    $dc.Close()
    $shadowBmp = [Windows.Media.Imaging.RenderTargetBitmap]::new(322, 77, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
    $shadowBmp.Render($dv)
    $shadowPx = [byte[]]::new(322 * 77 * 4)
    $shadowBmp.CopyPixels($shadowPx, 322 * 4, 0)
    $topClearAlpha = $shadowPx[4 * ((22 * 322) + 160) + 3]
    $centerAlpha = $shadowPx[4 * ((38 * 322) + 160) + 3]
    $bottomClearAlpha = $shadowPx[4 * ((54 * 322) + 160) + 3]
    $topHaloAlpha = $shadowPx[4 * ((18 * 322) + 160) + 3]
    $bottomHaloAlpha = $shadowPx[4 * ((60 * 322) + 160) + 3]
    Assert-Productivity ($topClearAlpha -eq 0 -and $centerAlpha -eq 0 -and $bottomClearAlpha -eq 0 -and
        $topHaloAlpha -gt 0 -and $bottomHaloAlpha -gt 0) `
        'NoteShadow crops tiles cleanly at collapsed height without bleeding into the transparent center cutout.'

    # Unroll
    Invoke-Method $noteA 'SetCollapsed' @($false, $false)
    $noteA.UpdateLayout()
    $rollEdge = $noteA.FindName('RollCurtainEdge')
    $editorHost = $noteA.FindName('EditorHost')
    Assert-Productivity ((-not (Get-Prop $noteA 'IsCollapsed')) -and $noteA.MinHeight -eq 100 -and
        [Math]::Abs($noteA.Height - $originalHeight) -lt 1 -and
        $rollEdge.Visibility -eq [Windows.Visibility]::Collapsed -and
        [double]::IsNaN($editorHost.Height)) `
        'Unrolling restores MinHeight=100, the original expanded height, and clears temporary scroll visuals.'

    # Ctrl+F in-note search tests
    [void]$noteA.SaveCurrentNoteSafe()
    $editorA = $noteA.FindName('Editor')
    Assert-Productivity ($null -eq $noteType.GetField('searchBar', $instance).GetValue($noteA) -and
        $null -eq $noteType.GetField('searchAdorner', $instance).GetValue($noteA)) `
        'In-note search allocates zero UI or adorner objects until Ctrl+F is invoked.'

    Invoke-Method $noteA 'OpenSearch'
    $searchInput = $noteType.GetField('searchInput', $instance).GetValue($noteA)
    $searchCount = $noteType.GetField('searchCount', $instance).GetValue($noteA)
    $matchesField = $noteType.GetField('searchMatches', $instance)
    $searchInput.Text = 'hello world'
    Assert-Productivity ((Get-Prop $noteA 'IsSearchOpen') -and $matchesField.GetValue($noteA).Count -eq 1 -and $searchCount.Text -ceq '1/1') `
        'In-note search performs case-insensitive matching and displays 1/1.'

    $searchInput.Text = '第'
    Invoke-Method $noteA 'StepSearch' @(1)
    Assert-Productivity ($matchesField.GetValue($noteA).Count -eq 3 -and $searchCount.Text -ceq '2/3') `
        'StepSearch cycles through multiple matches accurately.'

    $dirtyA = $noteType.GetField('dirty', $instance).GetValue($noteA)
    Assert-Productivity ((-not $editorA.CanUndo) -and (-not $dirtyA)) `
        'In-note search never mutates the FlowDocument or undo stack.'

    Invoke-Method $noteA 'CloseSearch' @($true)
    Assert-Productivity ((-not (Get-Prop $noteA 'IsSearchOpen')) -and
        $matchesField.GetValue($noteA).Count -eq 0 -and
        $null -eq $noteType.GetField('searchAdorner', $instance).GetValue($noteA)) `
        'Closing search detaches the highlight adorner and releases match pointers.'

    # Click-through on NoteWindow + Reveal escape hatch
    $noteA.Topmost = $false
    $ctOk = Invoke-Method $noteA 'SetClickThrough' @($true)
    Assert-Productivity ($ctOk -and (Get-Prop $noteA 'IsClickThrough') -and $noteA.Topmost -and
        $clickThroughType.GetMethod('IsEnabled', $static).Invoke($null, @($noteA)) -and
        (Get-Prop $workspace 'ClickThroughCount') -eq 1) `
        'Note click-through applies WS_EX_TRANSPARENT and promotes Topmost temporarily.'
    Invoke-Method $noteA 'Reveal'
    Assert-Productivity ((-not (Get-Prop $noteA 'IsClickThrough')) -and (-not $noteA.Topmost) -and
        (-not $clickThroughType.GetMethod('IsEnabled', $static).Invoke($null, @($noteA)))) `
        'Revealing a click-through note restores interaction and previous Topmost state.'

    # 3. BossKeyController: hide only currently visible windows, never reopen closed notes, handle closed while hidden
    $noteC.Close()
    $noteB.Hide()
    Pump-Dispatcher $noteA.Dispatcher

    $boss = $bossType.GetConstructors($instance)[0].Invoke(@($app, $null, $null))
    Invoke-Method $boss 'Hide'
    Assert-Productivity ((Get-Prop $boss 'IsHidden') -and (-not $noteA.IsVisible) -and (-not $noteB.IsVisible)) `
        'BossKey hides all currently visible windows.'
    $noteB.Close()
    Invoke-Method $boss 'Restore'
    Assert-Productivity ((-not (Get-Prop $boss 'IsHidden')) -and $noteA.IsVisible -and (-not $noteC.IsVisible)) `
        'BossKey restores only the visible snapshot and never reopens closed notes.'

    # Verify closing a BossKey-hidden window removes it cleanly without leaking references
    $noteB2 = Invoke-Method $workspace 'New' @("Hidden then closed", $null)
    $noteB2.Opacity = 0; $noteB2.Left = -12000
    Invoke-Method $boss 'Hide'
    $hiddenList = $bossType.GetField('hidden', $instance).GetValue($boss)
    $noteB2.Close()
    Assert-Productivity ($hiddenList.Count -eq 1) `
        'Closing a BossKey-hidden window drops its entry immediately instead of retaining it.'
    Invoke-Method $boss 'Restore'
    $boss.Dispose()

    # 4. AppendText & CaptureTextResultWindow (ISoftwareSurfaceWindow)
    $beforeAppendCount = $editorA.Document.Blocks.Count
    Invoke-Method $noteA 'AppendText' @("追加第一行`r`n追加第二行")
    $afterText = [Windows.Documents.TextRange]::new($editorA.Document.ContentStart, $editorA.Document.ContentEnd).Text
    Assert-Productivity ($editorA.Document.Blocks.Count -eq ($beforeAppendCount + 2) -and
        $afterText.Contains('追加第一行') -and $afterText.Contains('追加第二行') -and $editorA.CanUndo) `
        'AppendText adds normalized lines as undoable paragraphs.'
    [void]$editorA.Undo()
    $revertedText = [Windows.Documents.TextRange]::new($editorA.Document.ContentStart, $editorA.Document.ContentEnd).Text
    Assert-Productivity ((-not $revertedText.Contains('追加第一行'))) 'Single Undo reverts the entire appended block.'

    $appendedViaDialog = [Collections.Generic.List[string]]::new()
    $createdViaDialog = [Collections.Generic.List[string]]::new()
    $resultWindow = $textResultType.GetConstructors($instance)[0].Invoke(@(
        '文字识别', "OCR 第一行`r`nOCR 第二行", '识别完成', $null,
        [Action[string]]{ param($s) $createdViaDialog.Add($s) },
        [Action[string]]{ param($s) $appendedViaDialog.Add($s) },
        $null))
    Assert-Productivity ($softMarkerType.IsAssignableFrom($textResultType)) `
        'CaptureTextResultWindow implements ISoftwareSurfaceWindow to stay GPU-free.'
    $boxFrame = $textResultType.GetField('textBoxFrame', $instance).GetValue($resultWindow)
    $innerBox = $textResultType.GetField('textBox', $instance).GetValue($resultWindow)
    Assert-Productivity ($boxFrame.CornerRadius.TopLeft -ge 8 -and $innerBox.BorderThickness.Left -eq 0) `
        'CaptureTextResultWindow wraps its text box in a rounded themed container.'
    $resultWindow.Opacity = 0; $resultWindow.Left = -12000
    $resultWindow.Show()
    $appendBtn = $textResultType.GetField('appendButton', $instance).GetValue($resultWindow)
    $appendBtn.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent, $appendBtn))
    Pump-Dispatcher $resultWindow.Dispatcher
    Assert-Productivity ($appendedViaDialog.Count -eq 1 -and (-not $resultWindow.IsLoaded)) `
        'Clicking Append to Note dispatches text and closes CaptureTextResultWindow cleanly.'

    # 4b. Opacity-gated NoteWindow cat-ear toggle (replacing bottom toolbar ClickThroughButton)
    $toolbarGrid = $noteA.FindName('ToolbarButtons')
    Assert-Productivity ($null -eq $noteA.FindName('ClickThroughButton') -and
        (-not (Get-Prop $noteA 'ShouldShowClickThroughEar')) -and
        $null -eq (Get-Prop $noteA 'ClickThroughEar') -and $toolbarGrid.Width -eq 203) `
        'At 100% opacity, NoteWindow keeps 7 toolbar actions (203 width) and keeps cat-ear hidden.'
    Invoke-Method $noteA 'PreviewOpacity' @(75)
    Pump-Dispatcher $noteA.Dispatcher
    $noteEar = Get-Prop $noteA 'ClickThroughEar'
    Assert-Productivity ((Get-Prop $noteA 'ShouldShowClickThroughEar') -and $null -ne $noteEar -and $noteEar.IsVisible -and
        $noteEar.Opacity -eq 0 -and $noteEar.Topmost -eq $noteA.Topmost -and
        (-not (Get-Prop $noteEar 'IsActiveState')) -and
        ((Get-Prop $noteEar 'ToolTipText') -ceq '点击开启鼠标穿透（Ctrl+2）')) `
        'Lowering note opacity below 100% reveals a themed, matching-topmost ClickThroughEarWindow.'
    $noteEarHost = $earType.GetField('earHost', $instance).GetValue($noteEar)
    $noteEarClick1 = [Windows.Input.MouseButtonEventArgs]::new([Windows.Input.Mouse]::PrimaryDevice, 0, [Windows.Input.MouseButton]::Left)
    $noteEarClick1.RoutedEvent = [Windows.UIElement]::MouseLeftButtonUpEvent
    $noteEarHost.RaiseEvent($noteEarClick1)
    Assert-Productivity ((Get-Prop $noteA 'IsClickThrough') -and $noteA.Topmost -and $noteEar.Topmost -and
        (Get-Prop $noteEar 'IsActiveState') -and
        ((Get-Prop $noteEar 'ToolTipText') -ceq '点击关闭鼠标穿透（Ctrl+2）')) `
        'Clicking note cat-ear enables click-through, promotes Topmost, and lights up the ear.'
    $noteEarClick2 = [Windows.Input.MouseButtonEventArgs]::new([Windows.Input.Mouse]::PrimaryDevice, 0, [Windows.Input.MouseButton]::Left)
    $noteEarClick2.RoutedEvent = [Windows.UIElement]::MouseLeftButtonUpEvent
    $noteEarHost.RaiseEvent($noteEarClick2)
    Assert-Productivity ((-not (Get-Prop $noteA 'IsClickThrough')) -and (-not (Get-Prop $noteEar 'IsActiveState')) -and
        $noteEar.Topmost -eq $noteA.Topmost -and
        (Get-Prop $noteA 'ShouldShowClickThroughEar') -and $null -ne (Get-Prop $noteA 'ClickThroughEar')) `
        'Clicking lit note cat-ear restores interaction while keeping ear visible on translucent note.'
    Invoke-Method $noteA 'PreviewOpacity' @(100)
    Pump-Dispatcher $noteA.Dispatcher
    Assert-Productivity ((-not (Get-Prop $noteA 'ShouldShowClickThroughEar')) -and
        $null -eq (Get-Prop $noteA 'ClickThroughEar')) `
        'Returning note opacity to 100% closes ClickThroughEarWindow cleanly.'

    $noteRightInset = $earType.GetField('NoteRightInset', $static).GetValue($null)
    $placeNoteEar = $earType.GetMethod('Place', $static, $null,
        @([System.Drawing.Rectangle], [System.Drawing.Rectangle], [double], [double], [double], [bool].MakeByRefType()), $null)
    $noteWork = [System.Drawing.Rectangle]::new(0, 0, 1920, 1040)
    $noteRect = [System.Drawing.Rectangle]::new(400, 200, 278, 330)
    $noteEarArgs = [object[]]@($noteRect, $noteWork, 1.0, 1.0, [double]$noteRightInset, $false)
    $noteEarBounds = $placeNoteEar.Invoke($null, $noteEarArgs)
    Assert-Productivity ((-not $noteEarArgs[5]) -and $noteEarBounds.Top -eq ($noteRect.Top - 20) -and
        $noteEarBounds.Right -eq ($noteRect.Right - 9)) `
        'Note sheep toggle uses NoteRightInset (12) to clear the 11px top-right corner cleanly.'

    # 5. SettingsWindow Hotkeys page fits 750x530 cleanly & defaults use clean organized combos
    $hotkeyNames = [string[]]$settingsType.GetField('HotkeyNames', $static).GetValue($null)
    Assert-Productivity (($hotkeyNames -contains '显隐便签') -and ($hotkeyNames -contains '唤起便签') -and
        (-not ($hotkeyNames -contains '最近便签')) -and (-not ($hotkeyNames -contains '一键老板键')) -and (-not ($hotkeyNames -contains '隐藏/显示窗口'))) `
        'SettingsWindow uses clear labels 显隐便签 and 唤起便签.'
    Assert-Productivity ($configType.GetMethod('GetConfigValue').Invoke($null, @('shortcutKey')) -ceq 'D1' -and
        $configType.GetMethod('GetConfigValue').Invoke($null, @('recallKey')) -ceq 'Up' -and
        $configType.GetMethod('GetConfigValue').Invoke($null, @('latestNoteKey')) -ceq 'N' -and
        $configType.GetMethod('GetConfigValue').Invoke($null, @('previousImageKey')) -ceq 'Left' -and
        $configType.GetMethod('GetConfigValue').Invoke($null, @('nextImageKey')) -ceq 'Right' -and
        $configType.GetMethod('GetConfigValue').Invoke($null, @('bossKey')) -ceq 'D3' -and
        $configType.GetMethod('GetConfigValue').Invoke($null, @('clickThroughKey')) -ceq 'D2') `
        'Default hotkeys map cleanly to Ctrl+1, Ctrl+Up, Ctrl+N, Ctrl+Left, Ctrl+Right, Ctrl+3, Ctrl+2.'
    $formatDisplay = $hotkeysType.GetMethod('FormatDisplay', $static)
    Assert-Productivity ($formatDisplay.Invoke($null, @('D2')) -ceq 'Ctrl+2' -and
        $formatDisplay.Invoke($null, @('Up')) -ceq 'Ctrl+↑' -and
        $formatDisplay.Invoke($null, @('D3')) -ceq 'Ctrl+3') `
        'GlobalHotkeys.FormatDisplay formats digits and arrow keys cleanly.'

    # Verify existing user hotkey configs are strictly preserved (never overwritten) on upgrade
    $cfgPath = $configType.GetField('noteConfig', $static).GetValue($null)
    $origCfg = if ([IO.File]::Exists($cfgPath)) { [IO.File]::ReadAllText($cfgPath) } else { $null }
    try {
        [IO.File]::WriteAllText($cfgPath, @(
            'shortcutKey=F1'
            'recallKey=F2'
            'previousImageKey=Left'
            'nextImageKey=Right'
            'latestNoteKey=D3'
            'pasteShortcutVersion=3'
        ) -join "`r`n")
        $configType.GetMethod('InitSettings').Invoke($null, @())
        $getCfg = $configType.GetMethod('GetConfigValue')
        Assert-Productivity ($getCfg.Invoke($null, @('shortcutKey')) -ceq 'F1' -and
            $getCfg.Invoke($null, @('recallKey')) -ceq 'F2' -and
            $getCfg.Invoke($null, @('latestNoteKey')) -ceq 'D3' -and
            $getCfg.Invoke($null, @('bossKey')) -ceq 'None' -and
            $getCfg.Invoke($null, @('clickThroughKey')) -ceq 'D2') `
            'Upgrade preserves existing user hotkeys (F1/F2/D3) and yields colliding new defaults cleanly.'
    } finally {
        if ($null -ne $origCfg) { [IO.File]::WriteAllText($cfgPath, $origCfg) }
        elseif ([IO.File]::Exists($cfgPath)) { [IO.File]::Delete($cfgPath) }
        $configType.GetMethod('InitSettings').Invoke($null, @())
    }
    $tryParse = $hotkeysType.GetMethod('TryParse', $static)
    $p1 = @('F1', [uint32]0, [Windows.Forms.Keys]::None)
    $ok1 = $tryParse.Invoke($null, $p1)
    $p2 = @('Ctrl+Alt+H', [uint32]0, [Windows.Forms.Keys]::None)
    $ok2 = $tryParse.Invoke($null, $p2)
    $p3 = @('Alt+Q', [uint32]0, [Windows.Forms.Keys]::None)
    $ok3 = $tryParse.Invoke($null, $p3)
    $p4 = @('Shift+A', [uint32]0, [Windows.Forms.Keys]::None)
    $ok4 = $tryParse.Invoke($null, $p4)
    Assert-Productivity ($ok1 -and $p1[1] -eq 2 -and $p1[2] -eq [Windows.Forms.Keys]::F1 -and
        $ok2 -and $p2[1] -eq 3 -and $p2[2] -eq [Windows.Forms.Keys]::H -and
        $ok3 -and $p3[1] -eq 1 -and $p3[2] -eq [Windows.Forms.Keys]::Q -and
        (-not $ok4)) `
        'GlobalHotkeys.TryParse handles legacy bare keys and multi-modifier combinations while rejecting bare Shift.'
    $settings = $settingsType.GetConstructors($instance)[0].Invoke(@([Func[Collections.Generic.Dictionary[string,string],string]]{ $null }, $null, $null))
    Invoke-Method $settings 'SelectPage' @('keys')
    $settings.Width = 750; $settings.Height = 530
    $size = [Windows.Size]::new(750, 530)
    $settings.Content.Measure($size); $settings.Content.Arrange([Windows.Rect]::new($size)); $settings.Content.UpdateLayout()
    $settingsScroll = $settingsType.GetField('scroll', $instance).GetValue($settings)
    Assert-Productivity ($settingsScroll.ScrollableHeight -le 1) `
        'Settings hotkeys tab (including BossKey and ClickThrough) fits 750x530 without scrolling.'
    $settings.Close()

    # 6. CaptureWorkspace 1-arg overload compatibility
    $cw = [Activator]::CreateInstance($captureWorkspaceType, $instance, $null, @([Action[System.Windows.Media.Imaging.BitmapSource]]{}), $null)
    $cw.Dispose()
    Invoke-Method $workspace 'CloseNotesWithoutSaving'
    Write-Output 'PASS wpf-productivity'
}
finally {
    try { if ($workspace) { Invoke-Method $workspace 'CloseNotesWithoutSaving' } } catch {}
    if ($app) { $app.Shutdown() }
    $env:KIMNOTES_DATA_DIR = $previousProfile
    try { if (Test-Path $profilePath) { Remove-Item -Recurse -Force $profilePath -ErrorAction SilentlyContinue } } catch {}
}
