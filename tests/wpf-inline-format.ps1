param([Parameter(Mandatory = $true)][string]$Executable)
$ErrorActionPreference = 'Stop'
$before = $env:KIMNOTES_DATA_DIR
$env:KIMNOTES_DATA_DIR = Join-Path ([IO.Path]::GetTempPath()) ('KimNotes-inline-' + [guid]::NewGuid().ToString('N'))
$folder = [IO.Directory]::CreateDirectory($env:KIMNOTES_DATA_DIR)
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Executable).Path)
$instance = [Reflection.BindingFlags]'Instance,NonPublic'
$static = [Reflection.BindingFlags]'Static,NonPublic'
# Pumping WPF data bindings must not run the production single-instance startup code.
$app = [Windows.Application]::new()
$window = [Activator]::CreateInstance($assembly.GetType('KimNotes.Windows.Notes.NoteWindow', $true), $true)
$editor = $window.FindName('Editor')
$format = $assembly.GetType('KimNotes.Windows.Notes.NoteFormatting', $true)
$check = $assembly.GetType('KimNotes.Windows.Notes.NoteChecklist', $true)
$rtf = $assembly.GetType('KimNotes.Windows.Notes.NoteDocumentRtf', $true)
$cloud = $assembly.GetType('KimNotes.utils.CloudDocuments', $true)
$cancel = [Threading.CancellationToken]::None
$font = [Windows.Documents.TextElement]::FontSizeProperty
$weight = [Windows.Documents.TextElement]::FontWeightProperty
$forward = [Windows.Documents.LogicalDirection]::Forward
$backward = [Windows.Documents.LogicalDirection]::Backward

function Assert-Format([bool]$ok, [string]$message) {
    if (!$ok) { throw $message }
    $message
}
function New-Panel {
    $window.GetType().GetMethod('CreateFormatPanel', $instance).Invoke($window, $null)
}
function Get-FormatChoices($panel) {
    if ($panel -is [Windows.Controls.Button]) { $panel; return }
    if ($panel -is [Windows.Controls.Border]) { Get-FormatChoices $panel.Child; return }
    if ($panel -is [Windows.Controls.Panel]) {
        foreach ($child in $panel.Children) { Get-FormatChoices $child }
    }
}
function Click-Choice($panel, [string]$name) {
    $button = Get-FormatChoices $panel | Where-Object { [Windows.Automation.AutomationProperties]::GetName($_) -ceq $name } | Select-Object -First 1
    if (!$button -or !$button.IsEnabled) { throw "Missing or disabled button: $name" }
    $button.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent, $button))
}
function Get-ListSwitch($panel) {
    $panel.GetType().GetField('listSwitch',$instance).GetValue($panel)
}
function Toggle-List($panel) {
    $toggle = Get-ListSwitch $panel
    # Use the ToggleButton click path so IsChecked changes before the Click event.
    $toggle.GetType().GetMethod('OnClick',$instance).Invoke($toggle,$null)
}
function Move-Panel($panel, [double]$x, [double]$y) {
    $grip = $panel.GetType().GetProperty('DragHandle',$instance).GetValue($panel)
    $eventArgs = [Windows.Controls.Primitives.DragDeltaEventArgs]::new($x,$y)
    $grip.RaiseEvent($eventArgs)
    $panel.Dispatcher.Invoke([action]{},[Windows.Threading.DispatcherPriority]::Background)
    $panel.PointToScreen([Windows.Point]::new(0,0))
}
function Set-LargeBoldText($panel) {
    for ($size = [int]$editor.Selection.GetPropertyValue($font); $size -lt 22; $size++) { Click-Choice $panel '增大字号' }
    Click-Choice $panel '加粗'
}
function Add-Line([string]$text) {
    $run = [Windows.Documents.Run]::new($text)
    $p = [Windows.Documents.Paragraph]::new($run)
    $editor.Document.Blocks.Add($p)
    $editor.Selection.Select($run.ContentStart, $run.ContentEnd)
    $p
}
function Get-Range($p) { [Windows.Documents.TextRange]::new($p.ContentStart, $p.ContentEnd) }
function Get-Ink($target) { $format.GetMethod('SelectedColor', $static).Invoke($null, @($target, $editor)) }
function Read-NoteBytes {
    $buffer = [IO.MemoryStream]::new()
    try {
        [void]$rtf.GetMethod('Write',$static).Invoke($null,@($editor.Document,$buffer))
        [Convert]::ToBase64String($buffer.ToArray())
    } finally { $buffer.Dispose() }
}
function Click-Button($button) {
    $button.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent, $button))
}
function Pick-Custom($panel, $value, [switch]$Cancel) {
    Click-Choice $panel '自选颜色'
    $picker = $panel.GetType().GetField('page',$instance).GetValue($panel).Child
    $code = $picker.GetType().GetField('code', $instance).GetValue($picker)
    $ok = $picker.GetType().GetField('confirm', $instance).GetValue($picker)
    $code.Text = '#123Z45'
    if ($ok.IsEnabled) { throw 'Invalid RGB input was accepted.' }
    $code.Text = $value
    if (!$ok.IsEnabled) { throw 'A valid RGB input was rejected.' }
    if ($Cancel) { Click-Button $ok.Parent.Children[0] } else { Click-Button $ok }
}
function Insert-Body([string]$text) {
    $type = [Windows.Controls.RichTextBox].Assembly.GetType('System.Windows.Documents.TextEditor', $true)
    $native = $type.GetMethod('_GetTextEditor', $static).Invoke($null, @($editor))
    $composition = [Windows.Input.TextComposition]::new([Windows.Input.InputManager]::Current, $editor, $text)
    $event = [Windows.Input.TextCompositionEventArgs]::new([Windows.Input.Keyboard]::PrimaryDevice, $composition)
    $event.RoutedEvent = [Windows.Input.TextCompositionManager]::PreviewTextInputEvent
    $editor.RaiseEvent($event)
    [void]$type.GetMethod('SetSelectedText', $instance).Invoke($native, @($text, [Globalization.CultureInfo]::GetCultureInfo('zh-CN')))
    $editor.CaretPosition = $editor.Selection.End.GetInsertionPosition($backward)
}
function Enter-NoteLine([switch]$Soft) {
    # Exercise both command hooks and WPF's real line split without taking keyboard focus.
    $command = if ($Soft) { [Windows.Documents.EditingCommands]::EnterLineBreak }
               else { [Windows.Documents.EditingCommands]::EnterParagraphBreak }
    $ctor = [Windows.Input.ExecutedRoutedEventArgs].GetConstructor($instance,$null,[type[]]@([Windows.Input.ICommand],[object]),$null)
    $event = $ctor.Invoke(@($command,$null))
    $event.RoutedEvent = [Windows.Input.CommandManager]::PreviewExecutedEvent
    $editor.RaiseEvent($event)
    if ($event.Handled) { return }
    $type = [Windows.Controls.RichTextBox].Assembly.GetType('System.Windows.Documents.TextEditor',$true)
    $native = $type.GetMethod('_GetTextEditor',$static).Invoke($null,@($editor))
    # Like OnEnterBreak, keep intermediate list splits inside the selection change block.
    $editor.BeginChange()
    try {
        $null = $type.Assembly.GetType('System.Windows.Documents.TextEditorTyping',$true).
            GetMethod('HandleEnterBreakForRichText',$static).Invoke($null,@($native,$command))
    } finally { $editor.EndChange() }
    $event = $ctor.Invoke(@($command,$null))
    $event.RoutedEvent = [Windows.Input.CommandManager]::ExecutedEvent
    $event.Handled = $true
    $editor.RaiseEvent($event)
}
function Get-KeepSwitch($panel) {
    $panel.GetType().GetProperty('KeepFormatSwitch',$instance).GetValue($panel)
}
function Save-Reopen([switch]$ViaSync) {
    $stream = [IO.MemoryStream]::new()
    try {
        $rtf.GetMethod('Write', $static).Invoke($null, @($editor.Document, $stream))
        if ($ViaSync) {
            # No API request. Exercise the production export/import codecs on text-only rich content.
            $file = [IO.Path]::Combine($folder.FullName, 'example.rtf')
            [IO.File]::WriteAllBytes($file, $stream.ToArray())
            $api = $assembly.GetType('KimNotes.utils.CloudApi').GetConstructors($instance)[0].Invoke(@($null))
            try {
                $doc = $cloud.GetMethod('Export', $static).Invoke($null, @($file, $api, $null, $null, $null, $cancel, $true)).GetAwaiter().GetResult()
                $wire = $cloud.GetMethod('Import', $static).Invoke($null, @($doc, $null, $null, $cancel)).GetAwaiter().GetResult()
                $raw = $cloud.GetMethod('NativeBytes', $static).Invoke($null, @($wire, $cancel)).GetAwaiter().GetResult()
                $stream.SetLength(0)
                $stream.Write($raw, 0, $raw.Length)
            } finally { $api.Dispose() }
        }
        $stream.Position = 0
        $loaded = $rtf.GetMethod('Read', $static).Invoke($null, @($stream))
        $window.GetType().GetMethod('UseDocument',$instance).Invoke($window, @($loaded))
    } finally { $stream.Dispose() }
}
try {
    $place = $window.GetType().GetMethod('FormatPanelPosition', $static)
    $measured = New-Panel
    $measured.Measure([Windows.Size]::new(400,500))
    foreach ($scale in 1.0,1.25,1.5,2.0) {
        $panelSize = [Windows.Size]::new($measured.DesiredSize.Width*$scale, $measured.DesiredSize.Height*$scale)
        $card = [Windows.Size]::new(278*$scale, 330*$scale)
        $gap = 6*$scale
        $work = [Windows.Rect]::new(-300*$scale,-100*$scale,1100*$scale,700*$scale)
        $point = $place.Invoke($null,@($panelSize,$card,$work,0.0,$gap))
        Assert-Format ($point.X -eq $card.Width+$gap -and $point.Y -eq 0) "The format panel starts at the top right at scale $scale."
        $point = $place.Invoke($null,@($panelSize,$card,$work,(67*$scale),$gap))
        Assert-Format ($point.X -eq $card.Width+$gap -and $point.Y -eq 67*$scale) "The smaller context menu still aligns with text at scale $scale."
        $work = [Windows.Rect]::new(-500*$scale,-160*$scale,800*$scale,500*$scale)
        $point = $place.Invoke($null,@($panelSize,$card,$work,0.0,$gap))
        Assert-Format ($point.X -eq -$panelSize.Width-$gap -and $point.Y -eq 0) "When there is no space on the right, the panel starts at the top left at scale $scale."
        $point = $place.Invoke($null,@($panelSize,$card,$work,(315*$scale),$gap))
        Assert-Format ($point.X -eq -$panelSize.Width-$gap -and $point.Y+$panelSize.Height -eq $work.Bottom) "At the bottom right, the panel flips left and stays above the taskbar at scale $scale."
        $work = [Windows.Rect]::new(-40*$scale,0,400*$scale,500*$scale)
        $point = $place.Invoke($null,@($panelSize,$card,$work,(-10*$scale),$gap))
        Assert-Format ($point.X+$panelSize.Width -eq $work.Right -and $point.Y -eq 0) "A narrow work area keeps the entire panel reachable at scale $scale."
        $work = [Windows.Rect]::new(-100*$scale,0,400*$scale,500*$scale)
        $point = $place.Invoke($null,@($panelSize,$card,$work,0.0,$gap))
        Assert-Format ($point.X -eq $work.Left -and $point.Y -eq 0) "When neither side fits, the wider left side is used at scale $scale."
        $clamp = $window.GetType().GetMethod('ClampPanel', $static)
        $drag = $clamp.Invoke($null,@($panelSize,$work,-2000.0,2000.0))
        Assert-Format ($drag.X -eq $work.Left -and $drag.Y+$panelSize.Height -eq $work.Bottom) "Dragging stops at the edges of the work area at scale $scale."
    }
    $window.GetType().GetMethod('ApplyNoteTheme', $instance).Invoke($window, @(12))
    $window.Content.Measure([Windows.Size]::new(278,330))
    $window.Content.Arrange([Windows.Rect]::new(0,0,278,330))
    $window.Content.UpdateLayout()
    $editor.Document.Blocks.Clear()
    $title = Add-Line '月底检查'
    $panel = New-Panel
    $grip = $panel.GetType().GetProperty('DragHandle',$instance).GetValue($panel)
    $panel.Measure([Windows.Size]::new(400,500))
    $panel.Arrange([Windows.Rect]::new($panel.DesiredSize))
    $header = $grip.Parent
    Assert-Format ($grip -is [Windows.Controls.Primitives.Thumb] -and !$grip.Focusable -and
        $grip.ActualWidth -ge 170 -and $grip.ActualHeight -ge 28 -and
        $header.Children.Count -eq 2 -and [Windows.Automation.AutomationProperties]::GetName($header.Children[0]) -ceq '关闭文本格式面板') 'The wide drag header excludes close and size controls and does not steal editor focus.'
    $dismiss = $header.Children[0]
    Assert-Format ($grip.Cursor -eq [Windows.Input.Cursors]::Arrow -and $dismiss.Cursor -eq $grip.Cursor -and
        $dismiss.FindResource('NoteToolHoverBrush') -eq [Windows.Media.Brushes]::Transparent) 'Hovering across the formatting header keeps the same arrow and background.'
    Assert-Format ($header.Parent.Background -eq $window.FindName('TitleChrome').Background -and
        $header.Parent.BorderBrush -eq $window.FindName('TitleRule').Background) 'The panel uses the note title bar background and separator across the entire header.'
    $toggle = Get-ListSwitch $panel
    Assert-Format ([Windows.Automation.AutomationProperties]::GetName($panel) -ceq '文本格式' -and
        $toggle -is [Windows.Controls.Primitives.ToggleButton] -and !$toggle.IsChecked -and
        [Windows.Automation.AutomationProperties]::GetName($toggle) -ceq '项目符号') 'The list switch starts off on an unformatted paragraph.'
    $swatches = $panel.GetType().GetField('swatches',$instance).GetValue($panel)
    $colorButtons = $swatches['theme'].Parent.Children
    Assert-Format (($swatches.Keys -join ',') -eq 'theme,red,yellow,green,blue,purple,black' -and
        $colorButtons.Count -eq 8) 'The text menu uses seven fixed swatches and one color picker.'
    Assert-Format (($colorButtons.ToolTip.Content -join ',') -ceq '正文颜色,红色,金黄,绿色,蓝色,紫色,黑色,自选颜色' -and
        !($colorButtons | Where-Object { $_.ToolTip.GetType().Name -ne 'RoundedToolTip' -or
            $_.ToolTip.Background -ne $panel.Background -or [Windows.Controls.ToolTipService]::GetInitialShowDelay($_) -ne 160 })) 'Every color choice has a short themed hover label.'
    $choices = @(Get-FormatChoices $panel)
    $boldChoice = $choices | Where-Object Content -eq '加粗'
    Assert-Format ($choices.Content -notcontains '标题' -and $choices.Content -notcontains '正文' -and
        $choices.Content -notcontains '取消列表' -and ($boldChoice.Parent.Children.Content -join ',') -ceq '加粗,清除文字格式') 'Bold and clear share one row without title, body or clear-list buttons.'
    $clearChoice = $choices | Where-Object Content -eq '清除文字格式'
    $previews = $panel.GetType().GetField('listButtons',$instance).GetValue($panel).Values
    $fontLabel = $panel.GetType().GetField('sizeLabel',$instance).GetValue($panel).Parent.Parent.Children[0]
    $listLabel = $toggle.Parent.Children[0]
    Assert-Format ($fontLabel.Text -eq '字体大小' -and $listLabel.Text -eq '项目符号' -and
        $fontLabel.ActualWidth -eq $listLabel.ActualWidth -and $fontLabel.Margin -eq $listLabel.Margin -and
        $previews.Count -eq 5 -and !($previews | Where-Object {
            $_.Content.Width -ne 31 -or ($_.Content.Children | Where-Object {
                $_.Children[0].Margin.Left -ne 0 -or $_.Children[0].TextAlignment -ne 'Left'
            })
        })) 'Panel headings share one column and all five preview markers start at the same inset.'
    Assert-Format ($boldChoice.ActualHeight -eq $clearChoice.ActualHeight -and $boldChoice.ActualHeight -le 25 -and
        $boldChoice.Background -eq $clearChoice.Background -and $boldChoice.Background -ne [Windows.Media.Brushes]::Transparent -and
        !($previews | Where-Object { $_.ActualHeight -lt 48 })) 'Compact text buttons leave room for the taller list previews.'
    Click-Choice $panel '红色'
    Set-LargeBoldText $panel
    foreach ($choice in '增大字号','减小字号') { Click-Choice $panel $choice }
    Assert-Format ($editor.Selection.Text -ceq '月底检查' -and (Get-Ink $editor.Selection) -eq 'red' -and
        $editor.Selection.GetPropertyValue($font) -eq 22 -and $editor.Selection.GetPropertyValue($weight) -eq [Windows.FontWeights]::Bold) 'The size, color and weight controls retain one selection.'
    $sub = Add-Line '考勤'
    $format.GetMethod('FormatText',$static).Invoke($null,@($editor,$assembly.GetType('KimNotes.NoteTheme').GetField('All').GetValue($null)[12],'size','18'))
    Click-Choice (New-Panel) '中文编号'
    $a = Add-Line '时间'
    $b = Add-Line '月份为当月'
    $end = $editor.Selection.End
    $editor.Selection.Select($end.GetPositionAtOffset(-2), $end)
    Click-Choice (New-Panel) '蓝色'
    Assert-Format ($editor.Selection.Text -ceq '当月' -and (Get-Ink $editor.Selection) -eq 'blue' -and
        $editor.Selection.GetPropertyValue($weight) -eq [Windows.FontWeights]::Normal) 'Changing only the selected words to blue does not bold them.'
    $editor.CaretPosition = $editor.Selection.End.GetPositionAtOffset(0, $backward)
    Insert-Body '继续写'
    Assert-Format ((Get-Ink $editor.Selection) -eq 'theme' -and (Get-Range $b).Text -ceq '月份为当月继续写') 'Following text resumes the body color.'
    $c = Add-Line '签字人'
    $editor.Selection.Select($a.ContentStart, $c.ContentEnd)
    Click-Choice (New-Panel) '括号编号'
    Assert-Format ((Get-Range $sub).Text.StartsWith('一、') -and (Get-Range $a).Text.StartsWith('(1)') -and
        (Get-Range $b).Text.StartsWith('(2)') -and (Get-Range $c).Text.StartsWith('(3)')) 'Adjacent sections support different numbering formats.'
    $editor.Selection.Select($b.ContentStart, $b.ContentEnd)
    Click-Choice (New-Panel) '勾选清单'
    Assert-Format ((Get-Range $b).Text -ceq '☐ 月份为当月继续写' -and (Get-Range $a).Text.StartsWith('(1)') -and
        (Get-Range $c).Text.StartsWith('(3)')) 'Converting one paragraph replaces only its marker.'
    $null = $editor.Undo()
    Assert-Format ((Get-Range $b).Text.StartsWith('(2)') -and (Get-Range $c).Text.StartsWith('(3)')) 'One undo restores the numbered section.'
    $editor.CaretPosition = $c.ContentEnd
    Assert-Format ($check.GetMethod('TryEnter',$static).Invoke($null,@($editor,$true)) -and
        (Get-Range $editor.CaretPosition.Paragraph).Text.StartsWith('(4)')) 'Enter continues the numbering.'
    Assert-Format ($check.GetMethod('TryEnter',$static).Invoke($null,@($editor,$true)) -and
        (Get-Range $editor.CaretPosition.Paragraph).Text.Length -eq 0) 'Enter on an empty item ends the list.'
    foreach ($literal in '1、这是手打的编号','一、 这是手打的编号') {
        $typed = Add-Line $literal
        foreach ($style in '圆点','括号编号','编号','中文编号') { Click-Choice (New-Panel) $style }
        Toggle-List (New-Panel)
        Assert-Format ((Get-Range $typed).Text -ceq $literal) 'Switching styles preserves a manually typed prefix.'
    }
    Save-Reopen
    $title = $editor.Document.Blocks.FirstBlock
    $editor.Selection.Select($title.ContentStart,$title.ContentEnd)
    Assert-Format ((Get-Ink $editor.Selection) -eq 'red' -and $editor.Selection.GetPropertyValue($font) -eq 22 -and
        $editor.Selection.GetPropertyValue($weight) -eq [Windows.FontWeights]::Bold) 'Local RTF preserves manually sized, bold, colored text.'
    Click-Choice (New-Panel) '清除文字格式'
    Assert-Format ($editor.Selection.GetPropertyValue($font) -eq $editor.FontSize -and (Get-Ink $editor.Selection) -eq 'theme' -and
        $editor.Selection.GetPropertyValue($weight) -eq [Windows.FontWeights]::Normal) 'Clearing a reopened heading restores body formatting.'
    $null = $editor.Undo()
    $editor.FontSize = 19
    $null = Add-Line '默认正文'
    $null = Add-Line '固定十四'
    $format.GetMethod('FormatText',$static).Invoke($null,@($editor,$assembly.GetType('KimNotes.NoteTheme').GetField('All').GetValue($null)[12],'size','14'))
    $null = Add-Line '固定十五'
    $format.GetMethod('FormatText',$static).Invoke($null,@($editor,$assembly.GetType('KimNotes.NoteTheme').GetField('All').GetValue($null)[12],'size','15'))
    Save-Reopen -ViaSync
    Assert-Format ($editor.FontSize -eq 19) 'An odd inherited body size survives a sync round-trip.'
    $last = $editor.Document.Blocks.LastBlock
    $title = $editor.Document.Blocks.FirstBlock
    Assert-Format ((Get-Range $title).GetPropertyValue($font) -eq 22 -and (Get-Ink (Get-Range $title)) -eq 'red' -and
        (Get-Range $title).GetPropertyValue($weight) -eq [Windows.FontWeights]::Bold -and
        (Get-Range $last.PreviousBlock.PreviousBlock).GetPropertyValue($font) -eq 19 -and
        (Get-Range $last.PreviousBlock).GetPropertyValue($font) -eq 14 -and
        [math]::Round((Get-Range $last).GetPropertyValue($font)) -eq 15) 'The sync round-trip distinguishes inherited body text and adjacent explicit sizes.'
    $editor.CaretPosition = $title.NextBlock.NextBlock.ContentEnd
    Assert-Format ($check.GetMethod('SelectedStyle',$static).Invoke($null,@($editor)).ToString() -eq 'Parentheses') 'The synced numbering remains editable.'
    $editor.CaretPosition = $title.ContentEnd.GetInsertionPosition($backward)
    Insert-Body '正文'
    Assert-Format ($editor.Selection.GetPropertyValue($font) -eq 19 -and
        (Get-Ink $editor.Selection) -eq 'theme') 'Text following a reopened heading uses the body size and color.'
    $editor.Document.Blocks.Clear()
    $null = Add-Line ''
    Set-LargeBoldText (New-Panel)
    Insert-Body '先选'
    Insert-Body '再写'
    Assert-Format ($editor.Selection.GetPropertyValue($font) -eq 22 -and
        $editor.Selection.GetPropertyValue($weight) -eq [Windows.FontWeights]::Bold -and
        (Get-Range $editor.Document.Blocks.FirstBlock).Text -ceq '先选再写') 'An empty line accepts the chosen style before typing.'
    $editor.SelectAll()
    Click-Choice (New-Panel) '清除文字格式'
    Click-Choice (New-Panel) '中文编号'
    $editor.CaretPosition = $editor.Document.Blocks.FirstBlock.ContentEnd
    $null = $check.GetMethod('TryEnter',$static).Invoke($null,@($editor,$true))
    Insert-Body '第二行'
    $second = $editor.Document.Blocks.LastBlock
    $editor.CaretPosition = $editor.Document.Blocks.FirstBlock.ContentEnd
    $null = $check.GetMethod('TryEnter',$static).Invoke($null,@($editor,$true))
    Assert-Format ((Get-Range $second).Text.StartsWith('三、') -and
        (Get-Range $second).Text.EndsWith('第二行')) 'Inserting a numbered line in the middle shifts the following number.'
    Assert-Format ($check.GetMethod('TryBackspace',$static).Invoke($null,@($editor)) -and
        (Get-Range $editor.CaretPosition.Paragraph).Text.Length -eq 0) 'Backspace clears the entire custom marker in one operation.'

    $editor.Document.Blocks.Clear()
    $formatNumber = $check.GetMethod('ChineseNumber',$static)
    $readNumber = $check.GetMethod('ReadChineseNumber',$static)
    $samples = @{ 1='一'; 9='九'; 10='十'; 11='十一'; 20='二十'; 99='九十九'; 100='一百'; 101='一百零一';
        110='一百一十'; 1001='一千零一'; 10010='一万零一十'; 110000='十一万' }
    foreach ($sample in $samples.GetEnumerator()) {
        $label = $formatNumber.Invoke($null,@($sample.Key,$true))
        Assert-Format ($label -ceq $sample.Value -and $readNumber.Invoke($null,@($label)) -eq $sample.Key) "Chinese numeral $label round-trips."
    }
    foreach ($n in 1..11) { $null = Add-Line "条目$n" }
    $editor.SelectAll()
    Click-Choice (New-Panel) '中文编号'
    foreach ($sync in $false,$true) {
        Save-Reopen -ViaSync:$sync
        $last = $editor.Document.Blocks.LastBlock
        $editor.CaretPosition = $last.ContentEnd
        Assert-Format ((Get-Range $last.PreviousBlock).Text.StartsWith('十、') -and
            (Get-Range $last).Text.StartsWith('十一、') -and $check.GetMethod('SelectedStyle',$static).Invoke($null,@($editor)).ToString() -eq 'Comma') "Chinese numbering survives save and reload (sync codec: $sync)."
    }
    Assert-Format ($check.GetMethod('TryEnter',$static).Invoke($null,@($editor,$true)) -and
        (Get-Range $editor.CaretPosition.Paragraph).Text.StartsWith('十二、')) 'Chinese numbering resumes after reload.'
    $editor.Document.Blocks.Clear()
    $sampleA = Add-Line '预览颜色'
    $sampleA.Inlines.FirstInline.Foreground = [Windows.Media.Brushes]::Blue
    $sampleB = Add-Line '不同颜色'
    $sampleB.Inlines.FirstInline.FontWeight = [Windows.FontWeights]::Bold
    $editor.Selection.Select($sampleA.Inlines.FirstInline.ContentStart.GetPositionAtOffset(1),
        $sampleB.Inlines.FirstInline.ContentStart.GetPositionAtOffset(2))
    $editor.IsUndoEnabled = $false
    $editor.IsUndoEnabled = $true
    $opacity = $editor.SelectionOpacity
    $beforeColor = Read-NoteBytes
    $panel = New-Panel
    Click-Choice $panel '自选颜色'
    $picker = $panel.GetType().GetField('page',$instance).GetValue($panel).Child
    $code = $picker.GetType().GetField('code',$instance).GetValue($picker)
    $ok = $picker.GetType().GetField('confirm',$instance).GetValue($picker)
    foreach ($hex in '#FA3010','#1C79A5') {
        $code.Text = $hex
        $effect = $sampleA.Inlines.FirstInline.TextEffects[0]
        Assert-Format ($effect.Foreground.Color.ToString() -ceq ('#FF' + $hex.Substring(1)) -and
            $effect.PositionStart -eq $editor.Document.ContentStart.GetOffsetToPosition($editor.Selection.Start) -and
            $effect.PositionCount -eq $editor.Selection.Start.GetOffsetToPosition($editor.Selection.End) -and
            (Read-NoteBytes) -ceq $beforeColor -and !$editor.CanUndo) "Preview $hex targets the selection without changing saved data or undo."
    }
    Click-Button $ok.Parent.Children[0]
    Assert-Format (!$editor.Resources.Contains('NoteInkPreview') -and $editor.SelectionOpacity -eq $opacity -and
        (Read-NoteBytes) -ceq $beforeColor -and !$editor.CanUndo) 'Cancel restores all colors and the selection tint without editing.'
    Pick-Custom $panel '#1C79A5'
    Assert-Format ((Get-Ink $editor.Selection) -ceq '#1C79A5' -and !$editor.Resources.Contains('NoteInkPreview') -and
        $editor.Undo() -and !$editor.CanUndo -and (Read-NoteBytes) -ceq $beforeColor) 'Confirm applies one undoable change across differently styled lines.'
    $editor.Document.Blocks.Clear()
    $body = Add-Line '普通正文'
    $line = Add-Line '局部颜色'
    $panel = New-Panel
    $palette = $panel.GetType().GetField('custom',$instance).GetValue($panel)
    $icon = $palette.Content
    Pick-Custom $panel '#F75710' -Cancel
    Assert-Format ((Get-Ink $editor.Selection) -ceq 'theme' -and
        $icon.BorderBrush.Color.A -eq 0) 'Cancelling the picker leaves the selection unchanged.'
    Pick-Custom $panel '1C79A5'
    Assert-Format ([object]::ReferenceEquals($icon,$palette.Content) -and $icon.BorderBrush.Color.A -gt 0 -and
        $icon.Child.Background -is [Windows.Media.LinearGradientBrush]) 'Picking custom ink outlines the same rainbow button in the context panel.'
    Assert-Format ((Get-Ink $editor.Selection) -ceq '#1C79A5' -and $editor.Selection.Text -ceq '局部颜色' -and
        $editor.Selection.GetPropertyValue($weight) -eq [Windows.FontWeights]::Normal) 'The picker applies a custom ink without forcing bold.'
    $editor.CaretPosition = $line.ContentEnd.GetInsertionPosition($backward)
    Insert-Body '继续'
    Assert-Format ((Get-Ink $editor.Selection) -ceq 'theme' -and (Get-Range $line).Text -ceq '局部颜色继续') 'Typing after custom color uses the body ink.'
    $black = Add-Line '纯黑文字'
    Pick-Custom (New-Panel) '#000000'
    $null = Add-Line '固定字号'
    $format.GetMethod('FormatText',$static).Invoke($null,@($editor,$assembly.GetType('KimNotes.NoteTheme').GetField('All').GetValue($null)[12],'size','14'))
    foreach ($sync in $false,$true) {
        Save-Reopen -ViaSync:$sync
        $window.GetType().GetMethod('ApplyNoteTheme', $instance).Invoke($window, @($(if ($sync) {12} else {9})))
        $body = $editor.Document.Blocks.FirstBlock
        $colored = $body.NextBlock.ContentStart.GetInsertionPosition($forward)
        $part = [Windows.Documents.TextRange]::new($colored,$colored.GetNextInsertionPosition($forward))
        Assert-Format ((Get-Ink (Get-Range $body)) -ceq 'theme' -and (Get-Ink $part) -ceq '#1C79A5' -and
            (Get-Ink (Get-Range $body.NextBlock.NextBlock)) -ceq 'black' -and
            (Get-Range $body.NextBlock.NextBlock).GetPropertyValue([Windows.Documents.TextElement]::ForegroundProperty).Color -eq [Windows.Media.Colors]::Black -and
            (Get-Range $editor.Document.Blocks.LastBlock).GetPropertyValue($font) -eq 14) "Body, custom ink, black and explicit size survive theme switching and reload (sync codec: $sync)."
    }

    $editor.Document.Blocks.Clear()
    $sample = Add-Line '黑色文字'
    $sample.Inlines.FirstInline.Foreground = [Windows.Media.Brushes]::Black
    $format.GetMethod('SetDocumentInk',$static).Invoke($null,@($editor.Document,'black'))
    $original = Read-NoteBytes
    foreach ($id in 14,15,9,12) {
        $window.GetType().GetMethod('ApplyNoteTheme',$instance).Invoke($window,@($id))
        $window.Content.UpdateLayout()
        $run = $sample.Inlines.FirstInline
        $isDark = $id -in 9,14
        Assert-Format ($run.Foreground.Color -eq [Windows.Media.Colors]::Black -and
            $(if ($isDark) { $run.TextEffects[0].Foreground.Color.R -gt 220 -and $editor.CaretBrush.Color.R -gt 220 } else { !$run.TextEffects.Count }) -and
            (Read-NoteBytes) -ceq $original) "Theme $id keeps explicit black in the file and renders it legibly."
        if ($isDark) {
            $panel = New-Panel
            Pick-Custom $panel '#ADF583' -Cancel
            Assert-Format ($run.TextEffects.Count -eq 1 -and $run.TextEffects[0].Foreground.Color.R -gt 220 -and
                (Read-NoteBytes) -ceq $original) "Canceling a preview restores the black text override in theme $id."
        }
    }
    $format.GetMethod('SetDocumentInk',$static).Invoke($null,@($editor.Document,'theme'))
    $window.GetType().GetMethod('ApplyNoteTheme',$instance).Invoke($window,@(12))

    # Exercise the deployed theme contract without sending data or changing rich text.
    $path = [IO.Path]::Combine($folder.FullName, 'theme.rtf')
    [IO.File]::WriteAllBytes($path, [Convert]::FromBase64String($original))
    $api = $assembly.GetType('KimNotes.utils.CloudApi').GetConstructors($instance)[0].Invoke(@($null))
    try {
        $cap = $api.GetType().GetField('capabilities',$instance)
        $readTheme = $cloud.GetMethod('ReadThemeId',$static)
        $payload = $null
        foreach ($variant in 0,1) {
            $cap.SetValue($api,[Newtonsoft.Json.Linq.JObject]::Parse('{"noteThemeVariantVersion":' + $variant + '}'))
            foreach ($id in 14,15,9,10,11,12,13) {
                [IO.File]::WriteAllText($path + '.meta.json', '{"ThemeId":' + $id + '}')
                $doc = $cloud.GetMethod('Export',$static).Invoke($null,@($path,$api,$null,$null,$null,$cancel,$true)).GetAwaiter().GetResult()
                $wire = $cloud.GetMethod('Import',$static).Invoke($null,@($doc,$null,$null,$cancel)).GetAwaiter().GetResult()
                if (!$payload) { $payload = $wire }
                $fresh = $readTheme.Invoke($null,@($doc,-1))
                $expected = @{14=0;15=1;9=0;10=0;11=1;12=2;13=3}[$id]
                if ($variant -and $expected -eq 0) { $expected = if ($id -eq 10) { 10 } else { 9 } }
                Assert-Format ($null -eq $doc.Property('themeKey') -and $fresh -eq $expected -and $readTheme.Invoke($null,@($doc,$id)) -eq $id -and
                    $payload -ceq $wire) "Theme $id uses a compatible slot and returns to its local color without changing RTF (variants $variant)."
            }
        }
        $green = [Newtonsoft.Json.Linq.JObject]::Parse('{"themeId":0,"themeVariant":"green"}')
        Assert-Format ($readTheme.Invoke($null,@($green,14)) -eq 10) 'An explicit green variant supersedes the local dark theme.'
        $cap.SetValue($api,[Newtonsoft.Json.Linq.JObject]::Parse('{"noteThemeVariantVersion":1,"noteThemeKeyVersion":1}'))
        $keys = [Collections.Generic.HashSet[string]]::new()
        $themeBrushes = $assembly.GetType('KimNotes.Windows.Presentation.NoteThemeBrushes')
        foreach ($id in $themeBrushes.GetProperty('SelectableThemeIds',$static).GetValue($null)) {
            [IO.File]::WriteAllText($path + '.meta.json', '{"ThemeId":' + $id + '}')
            $doc = $cloud.GetMethod('Export',$static).Invoke($null,@($path,$api,$null,$null,$null,$cancel,$true)).GetAwaiter().GetResult()
            $key = $doc['themeKey'].ToString()
            Assert-Format ($key -cmatch '^[a-z][a-z0-9-]{0,47}$' -and $keys.Add($key) -and
                $readTheme.Invoke($null,@($doc,-1)) -eq $id -and $doc['themeId'].ToObject([int]) -in 0..7) `
                "Theme $id has a stable unique key and round-trips to a fresh device."
        }
        $metaType = $assembly.GetType('KimNotes.utils.NoteMetadata')
        $upgraded = [Newtonsoft.Json.JsonConvert]::DeserializeObject('{"ThemeId":9,"UnknownThemeKey":"ink-gray"}',$metaType)
        Assert-Format ($upgraded.ThemeId -eq 14 -and !$upgraded.UnknownThemeKey) 'Installing a build that knows the key upgrades the saved fallback.'
    } finally { $api.Dispose() }

    $config = $assembly.GetType('KimNotes.utils.InitConfig')
    $config.GetMethod('InitSettings').Invoke($null,$null)
    $config.GetMethod('SetConfigValue').Invoke($null,@('editorTitle','27'))
    $settingsType = $assembly.GetType('KimNotes.Windows.Settings.SettingsWindow')
    $save = $config.GetMethod('SetConfigValues', [Reflection.BindingFlags]'Static,NonPublic,Public')
    $apply = [Func[Collections.Generic.Dictionary[string,string],string]]({
        param($changed)
        $null = $save.Invoke($null,@($changed))
        return $null
    }.GetNewClosure())
    $settings = $settingsType.GetConstructors($instance)[0].Invoke(@($apply,$null,$null))
    $settingsType.GetMethod('SelectPage',$instance).Invoke($settings,@('format'))
    function Field($key) { $settingsType.GetField($key,$instance).GetValue($settings) }
    $legacyPath = Join-Path $folder.FullName 'pre-upgrade.rtf'
    $legacyText = '{\rtf1\ansi\ansicpg1252\uc1\htmautsp\deff0{\fonttbl{\f0 Calibri;}}\pard\f0\fs21 regular\par\fs33\b old title\par}'
    [IO.File]::WriteAllText($legacyPath,$legacyText,[Text.Encoding]::ASCII)
    $legacyHash = (Get-FileHash -LiteralPath $legacyPath).Hash
    $legacyTime = (Get-Item -LiteralPath $legacyPath).LastWriteTimeUtc
    $pick = $settingsType.GetMethod('PickInk', $instance)
    Assert-Format ((Field 'markBold').IsChecked -and (Field 'markBold').IsEnabled) 'The default emphasis is bold and its checkbox is editable.'
    (Field 'markBold').IsChecked = $false
    Assert-Format ((Field 'markedSample').FontWeight -eq [Windows.FontWeights]::Normal -and
        -not (Field 'markBold').IsChecked -and -not (Field 'saveButton').IsEnabled -and
        (Field 'status').Text -match '标注颜色') 'A no-effect mark must be corrected before saving.'
    $pick.Invoke($settings,@((Field 'colorStrip'),'red'))
    $pick.Invoke($settings,@((Field 'bodyColors'),'red'))
    Assert-Format (-not (Field 'saveButton').IsEnabled) 'Matching body and mark colors require bold.'
    $pick.Invoke($settings,@((Field 'bodyColors'),'theme'))
    $settingsType.GetMethod('SaveSettings',$instance).Invoke($settings,@($false))
    $config.GetMethod('InitSettings').Invoke($null,$null)
    $settings = $settingsType.GetConstructors($instance)[0].Invoke(@($apply,$null,$null))
    $settingsType.GetMethod('SelectPage',$instance).Invoke($settings,@('format'))
    Assert-Format (-not (Field 'markBold').IsChecked -and (Field 'markBold').IsEnabled) 'Color-only emphasis persists with a distinct ink.'
    foreach ($strip in (Field 'bodyColors'),(Field 'colorStrip')) {
        $picker = $strip.Parent.Children[1]
        $icon = $picker.Content
        foreach ($ink in 'orange','#AC4600','red') {
            $pick.Invoke($settings,@($strip,$ink))
            $settings.Dispatcher.Invoke([action]{},[Windows.Threading.DispatcherPriority]::DataBind)
            Assert-Format ([object]::ReferenceEquals($picker.Content,$icon) -and
                $icon.Background -is [Windows.Media.LinearGradientBrush] -and
                ($picker.BorderBrush.Color.A -gt 0) -eq ($ink -ne 'red')) "Settings preserve the rainbow and move the selection outline for $ink."
        }
    }
    $pick.Invoke($settings,@((Field 'bodyColors'),'#186647'))
    $pick.Invoke($settings,@((Field 'colorStrip'),'#CC6721'))
    $pick.Invoke($settings,@((Field 'colorStrip'),'#CC316B'))
    (Field 'markBold').IsChecked = $false
    (Field 'listStyle').Children[3].IsChecked = $true
    (Field 'sizeInput').Text = '16'
    Assert-Format ($null -eq $settingsType.GetField('titleInput',$instance) -and
        (Field 'bodySample').FontSize -eq 16) 'Only body size is configurable in settings.'
    $settingsType.GetMethod('StageDefaults',$instance).Invoke($settings,$null)
    $defaults = $settingsType.GetMethod('ReadDraft',$instance).Invoke($settings,$null)
    Assert-Format (-not $defaults.ContainsKey('editorKeepLineFormat') -and
        -not $defaults.ContainsKey('editorTitle') -and $defaults['editorFontColor'] -eq 'theme' -and
        $defaults['editorEmphasisColor'] -eq 'theme' -and $defaults['editorEmphasisBold'] -eq 'True' -and
        $defaults['editorListStyle'] -eq 'bullet') 'Resetting the page restores automatic presets, inherited colors, bold and bullets.'
    $settingsType.GetMethod('UndoDefaults',$instance).Invoke($settings,$null)
    $settingsType.GetMethod('SaveSettings',$instance).Invoke($settings,@($false))
    $config.GetMethod('InitSettings').Invoke($null,$null)
    $source = [IO.File]::OpenRead($legacyPath)
    try { $oldNote = $rtf.GetMethod('Read',$static).Invoke($null,@($source)) } finally { $source.Dispose() }
    Assert-Format ($oldNote.FontSize -eq 14 -and (Get-Range $oldNote.Blocks.FirstBlock).GetPropertyValue($font) -eq 14 -and
        (Get-Range $oldNote.Blocks.LastBlock).GetPropertyValue($font) -eq 22 -and
        (Get-FileHash -LiteralPath $legacyPath).Hash -eq $legacyHash -and
        (Get-Item -LiteralPath $legacyPath).LastWriteTimeUtc -eq $legacyTime) 'A closed legacy note keeps its former body and title sizes without being rewritten when settings change.'
    $settings = $settingsType.GetConstructors($instance)[0].Invoke(@($apply,$null,$null))
    $saved = $settingsType.GetMethod('ReadDraft',$instance).Invoke($settings,$null)
    Assert-Format ($saved['editorListStyle'] -eq 'parentheses' -and $saved['editorEmphasisBold'] -eq 'False' -and
        $saved['editorFontColor'] -ceq '#186647' -and $saved['editorEmphasisColor'] -ceq '#CC316B' -and
        -not $saved.ContainsKey('editorTitle') -and
        $config.GetMethod('GetConfigValue').Invoke($null,@('editorTitle')) -eq '27') 'Undo, save and reopen restore all editing defaults including both custom palettes.'
    $window = [Activator]::CreateInstance($window.GetType(), $true)
    $editor = $window.FindName('Editor')
    $editor.Document.Blocks.Clear()
    $line = Add-Line '新便签'
    Assert-Format ($editor.Foreground.Color.ToString() -ceq '#FF186647') 'The new note adopts the saved custom body color.'
    Click-Button ($window.FindName('BoldButton'))
    Assert-Format ((Get-Ink $editor.Selection) -ceq '#CC316B' -and $editor.Selection.GetPropertyValue($weight) -eq [Windows.FontWeights]::Normal) 'Left-click honors the chosen color-only mark.'
    $panel = New-Panel
    Assert-Format (-not (@(Get-FormatChoices $panel) | Where-Object {
        [Windows.Automation.AutomationProperties]::GetName($_) -like '标题*'
    })) 'A legacy title preference cannot bring the removed preset back.'
    foreach ($choice in '增大字号','加粗','清除文字格式') { Click-Choice $panel $choice }
    Assert-Format ($editor.Selection.GetPropertyValue($font) -eq 16 -and
        $editor.Selection.GetPropertyValue($weight) -eq [Windows.FontWeights]::Normal -and
        (Get-Ink $editor.Selection) -eq 'theme') 'Clear format restores the configured body size, weight and ink.'
    Click-Button ($window.FindName('BulletButton'))
    Assert-Format ((Get-Range $line).Text.StartsWith('(1)')) 'Left-click uses the saved parenthesized style.'
    Click-Choice (New-Panel) '中文编号'
    Assert-Format ((Get-Range $line).Text.StartsWith('一、') -and
        $config.GetMethod('GetConfigValue').Invoke($null,@('editorListStyle')) -eq 'parentheses') 'Right-click changes the paragraph without replacing the saved default.'
    $bottomList = $window.FindName('BulletButton')
    Assert-Format ($bottomList.IsChecked) 'A non-default marker also activates the toolbar button.'
    Click-Button $bottomList
    Assert-Format (!$bottomList.IsChecked -and (Get-Range $line).Text -ceq '新便签') 'Toolbar removes a non-default list instead of replacing it.'
    Click-Button $bottomList
    Assert-Format ($bottomList.IsChecked -and (Get-Range $line).Text.StartsWith('一、')) 'The toolbar reuses this note''s marker.'

    # Exercise the actual popup without activating a window or interacting with the user's notes.
    $window.ShowActivated = $window.ShowInTaskbar = $editor.Focusable = $false
    $window.Opacity = 0
    $window.WindowStartupLocation = 'Manual'
    $window.IsHitTestVisible = $false
    $window.Left = $window.Top = 32
    $window.Show()
    $open = $window.GetType().GetMethod('OpenFormatPanel',$instance)
    $activePopup = $window.GetType().GetField('formatPopup',$instance)
    $open.Invoke($window,@($false))
    $popup = $activePopup.GetValue($window)
    $panel = $popup.Child
    $panel.Opacity = 0
    $window.Dispatcher.Invoke([action]{},[Windows.Threading.DispatcherPriority]::Background)
    $beforeMove = $panel.PointToScreen([Windows.Point]::new(0,0))
    $beforeOwner = $window.PointToScreen([Windows.Point]::new(0,0))
    $window.Top += 24
    $window.Dispatcher.Invoke([action]{},[Windows.Threading.DispatcherPriority]::Background)
    $ownerMove = $window.PointToScreen([Windows.Point]::new(0,0)).Y - $beforeOwner.Y
    $panelMove = $panel.PointToScreen([Windows.Point]::new(0,0)).Y - $beforeMove.Y
    Assert-Format ($popup.IsOpen -and $popup.Child -eq $panel -and $ownerMove -gt 0 -and
        [Math]::Abs($panelMove-$ownerMove) -le 1) 'The attached format panel follows its note without reopening.'
    $ownerRight = $window.PointToScreen([Windows.Point]::new($window.ActualWidth,0)).X
    $gap = $panel.PointToScreen([Windows.Point]::new(0,0)).X - $ownerRight
    $window.Hide()
    $window.Width -= 24
    $window.Dispatcher.Invoke([action]{},[Windows.Threading.DispatcherPriority]::Background)
    $window.Show()
    $window.Dispatcher.Invoke([action]{},[Windows.Threading.DispatcherPriority]::Background)
    $right = $window.PointToScreen([Windows.Point]::new($window.ActualWidth,0)).X
    $newGap = $panel.PointToScreen([Windows.Point]::new(0,0)).X - $right
    Assert-Format ($popup.IsOpen -and $popup.Child -eq $panel -and $right -lt $ownerRight -and
        ($gap -lt 0 -or [Math]::Abs($newGap-$gap) -le 1)) 'A panel reopening after a hidden resize uses the new note width.'
    $dropped = Move-Panel $panel 12 10
    $window.Width += 16
    $window.Left += 10
    $window.Dispatcher.Invoke([action]{},[Windows.Threading.DispatcherPriority]::Background)
    $from = $panel.PointToScreen([Windows.Point]::new(0,0))
    Assert-Format ($from -eq $dropped) 'A manually positioned panel stays put while the note moves and resizes.'
    $dpi = [Windows.Media.VisualTreeHelper]::GetDpi($panel)
    $to = Move-Panel $panel -4 3
    Assert-Format ([Math]::Abs($to.X-$from.X+4*$dpi.DpiScaleX) -le 1 -and
        [Math]::Abs($to.Y-$from.Y-3*$dpi.DpiScaleY) -le 1) 'Dragging again after a note move or resize starts at the visible panel without jumping.'
    $toggle = Get-ListSwitch $panel
    $styles = $panel.GetType().GetField('listButtons',$instance).GetValue($panel)
    $buttons = @($styles.Values)
    $keep = Get-KeepSwitch $panel
    Assert-Format (!$keep.IsChecked -and $keep.Template -eq $toggle.Template -and
        [Windows.Automation.AutomationProperties]::GetName($keep) -ceq '换行沿用格式' -and
        [Windows.Automation.AutomationProperties]::GetHelpText($keep).Contains('列表') -and
        $keep.Parent.Parent.Children[$keep.Parent.Parent.Children.Count - 1] -eq $keep.Parent) 'One switch below both text and list controls defaults off and explains continuation.'
    $keep.GetType().GetMethod('OnClick',$instance).Invoke($keep,$null)
    Assert-Format ($keep.IsChecked -and $toggle.IsChecked -and (Get-Range $line).Text.StartsWith('一、')) 'Enabling next-line format leaves existing content and list style intact.'
    Assert-Format ($toggle.IsChecked -and $styles.Count -eq 5) 'The switch follows the existing list when opening the panel.'
    Toggle-List $panel
    Assert-Format (!$toggle.IsChecked -and (Get-Range $line).Text -ceq '新便签') 'Switching off removes only the list marker.'
    Toggle-List $panel
    Assert-Format ($toggle.IsChecked -and (Get-Range $line).Text.StartsWith('一、')) 'Switching on restores the last style used in this note.'
    Click-Choice $panel '勾选清单'
    Click-Choice $panel '勾选清单'
    Assert-Format ($popup.StaysOpen -and $popup.IsOpen -and $toggle.IsChecked -and
        (Get-Range $line).Text -ceq '☐ 新便签') 'Reapplying a style neither cancels nor duplicates the list and the panel stays open.'
    $other = Add-Line '另一行'
    Assert-Format (!$toggle.IsChecked -and !($buttons | Where-Object { $_.Background -ne [Windows.Media.Brushes]::Transparent })) 'The switch and preview follow the caret to a plain line.'
    $editor.Selection.ApplyPropertyValue($font,21.0)
    $open.Invoke($window,@($false))
    $shownSize = $panel.GetType().GetField('sizeLabel',$instance).GetValue($panel)
    Assert-Format ($shownSize.Text -eq '21' -and $popup.IsOpen -and $activePopup.GetValue($window) -eq $popup) 'Selection changes and repeated opens reuse the live panel.'
    Click-Choice $panel '减小字号'
    Assert-Format ((Get-Range $other).GetPropertyValue($font) -eq 20 -and (Get-Range $line).Text.StartsWith('☐')) 'The persistent panel changes the newly selected line.'
    Click-Choice $panel '圆点'
    Assert-Format ($toggle.IsChecked -and $check.GetMethod('SelectedStyle',$static).Invoke($null,@($editor)).ToString() -eq 'Bullet') 'A list style applies directly even when the switch was off.'
    $plain = Add-Line '保留普通行'
    $editor.Selection.Select($line.ContentStart,$plain.ContentEnd)
    Assert-Format ($toggle.IsChecked -and !($buttons | Where-Object { $_.Background -ne [Windows.Media.Brushes]::Transparent })) 'Mixed lists keep the switch on without highlighting one style.'
    Toggle-List $panel
    Assert-Format (!$toggle.IsChecked -and (Get-Range $line).Text -ceq '新便签' -and
        (Get-Range $other).Text -ceq '另一行' -and (Get-Range $other).GetPropertyValue($font) -eq 20 -and
        (Get-Range $plain).Text -ceq '保留普通行' -and $check.GetMethod('SelectedStyle',$static).Invoke($null,@($editor)).ToString() -eq 'None') 'Switching off a mixed selection preserves plain text and local size.'
    Click-Choice $panel '自选颜色'
    $picker = $panel.GetType().GetField('page',$instance).GetValue($panel).Child
    $window.Dispatcher.Invoke([action]{},[Windows.Threading.DispatcherPriority]::Background)
    $picker.GetType().GetField('code',$instance).GetValue($picker).Text = '#706294'
    Assert-Format ($editor.Resources.Contains('NoteInkPreview')) 'The open floating panel previews the current selection.'
    Click-Choice $panel '关闭文本格式面板'
    $window.Dispatcher.Invoke([action]{},[Windows.Threading.DispatcherPriority]::Background)
    Assert-Format (!$editor.Resources.Contains('NoteInkPreview') -and $editor.SelectionOpacity -eq $opacity) 'Closing the panel abandons any unconfirmed preview.'
    Assert-Format (-not $popup.IsOpen -and $null -eq $activePopup.GetValue($window) -and $window.IsVisible) 'The close button stays available in the color picker and closes only the panel.'
    $keep = Get-KeepSwitch (New-Panel)
    Assert-Format ($keep.IsChecked) 'The same note retains next-line format when the panel reopens.'
    $otherNote = [Activator]::CreateInstance($window.GetType(),$true)
    $otherPanel = $otherNote.GetType().GetMethod('CreateFormatPanel',$instance).Invoke($otherNote,$null)
    Assert-Format (!(Get-KeepSwitch $otherPanel).IsChecked) 'The next-line choice is independent in each note.'
    $otherNote.Close()

    foreach ($enabled in $true,$false) {
        if ($keep.IsChecked -ne $enabled) { $keep.GetType().GetMethod('OnClick',$instance).Invoke($keep,$null) }
        foreach ($kind in '正文','软换行','圆点','编号','中文编号','括号编号','勾选清单') {
            $editor.Document.Blocks.Clear()
            $p = Add-Line '本周计划'
            $run = $p.Inlines.FirstInline
            $run.FontSize = 22
            $run.Foreground = [Windows.Media.Brushes]::Crimson
            $run.FontWeight = [Windows.FontWeights]::Bold
            $run.TextDecorations = [Windows.TextDecorations]::Strikethrough
            $list = $kind -notin '正文','软换行'
            if ($list) { Click-Choice (New-Panel) $kind }
            $editor.CaretPosition = $run.ContentEnd.GetInsertionPosition($backward)
            $style = if ($list) { $check.GetMethod('SelectedStyle',$static).Invoke($null,@($editor)).ToString() } else { 'None' }
            $original = (Get-Range $p).Text
            foreach ($word in '一天','二天') {
                Enter-NoteLine -Soft:($kind -eq '软换行')
                Insert-Body '第'
                Insert-Body $word
                $expectedSize = if ($enabled) { 22 } else { $editor.FontSize }
                $ink = if ($enabled) { $run.Foreground } else { $editor.Foreground }
                Assert-Format ($editor.Selection.GetPropertyValue($font) -eq $expectedSize -and
                    ($editor.Selection.GetPropertyValue($weight) -eq [Windows.FontWeights]::Bold) -eq $enabled -and
                    $editor.Selection.GetPropertyValue([Windows.Documents.TextElement]::ForegroundProperty).Color -eq $ink.Color -and
                    $format.GetMethod('IsStrikethrough',$static).Invoke($null,@($editor.Selection)) -eq $enabled -and
                    $check.GetMethod('SelectedStyle',$static).Invoke($null,@($editor)).ToString() -eq $style) "Keep format $enabled for $kind on 第$word."
            }
            if ($list) {
                Assert-Format ((Get-Range $p).Text -ceq $original) "Enter preserves the original $kind item ($enabled)."
                Enter-NoteLine
                $window.Dispatcher.Invoke([action]{},[Windows.Threading.DispatcherPriority]::Background)
                Enter-NoteLine
                Assert-Format ($check.GetMethod('SelectedStyle',$static).Invoke($null,@($editor)).ToString() -eq 'None') "An empty list exits on Enter for $kind ($enabled)."
            }
        }
    }

    foreach ($kind in '正文','圆点','编号','中文编号','括号编号','勾选清单') {
        $editor.Document.Blocks.Clear()
        $p = Add-Line '给客户回电'
        $run = $p.Inlines.LastInline
        $run.FontSize = 22
        $run.FontWeight = [Windows.FontWeights]::Bold
        if ($kind -ne '正文') { Click-Choice (New-Panel) $kind }
        $expectedListStyle = if ($kind -ne '正文') { $check.GetMethod('SelectedStyle',$static).Invoke($null,@($editor)).ToString() } else { 'None' }
        $editor.Selection.Select($run.ContentStart.GetNextInsertionPosition($forward),$run.ContentEnd)
        Enter-NoteLine
        Insert-Body '备注'
        $newLineText = (Get-Range $editor.CaretPosition.Paragraph).Text
        $textOk = if ($kind -eq '正文') { $newLineText -ceq '备注' } else { $newLineText.EndsWith('备注') }
        Assert-Format ($textOk -and
            $check.GetMethod('SelectedStyle',$static).Invoke($null,@($editor)).ToString() -eq $expectedListStyle -and
            $editor.Selection.GetPropertyValue($font) -eq $editor.FontSize -and
            $editor.Selection.GetPropertyValue($weight) -eq [Windows.FontWeights]::Normal) "Enter after selecting a formatted $kind suffix keeps list continuation with plain text."
    }

    foreach ($kind in '圆点','编号','中文编号','括号编号','勾选清单') {
        $editor.Document.Blocks.Clear()
        $first = Add-Line '第一项'
        $middle = Add-Line '第二项'
        $last = Add-Line '第三项'
        $middle.Inlines.LastInline.FontSize = 22
        $middle.Inlines.LastInline.FontWeight = [Windows.FontWeights]::Bold
        $editor.Selection.Select($first.ContentStart,$last.ContentEnd)
        Click-Choice (New-Panel) $kind
        if ($kind -eq '编号') { $editor.Document.Blocks.FirstBlock.StartIndex = 7 }
        if ($kind -eq '勾选清单') {
            $editor.CaretPosition = $middle.ContentStart.GetInsertionPosition($forward)
            $null = $check.GetMethod('TryToggleAtCaret',$static).Invoke($null,@($editor))
        }
        $middleText = (Get-Range $middle).Text
        $lastText = (Get-Range $last).Text
        $expectedKind = $check.GetMethod('SelectedStyle',$static).Invoke($null,@($editor)).ToString()
        $beforeEnter = (Get-Range $editor.Document).Text
        $editor.CaretPosition = $middle.ContentEnd.GetInsertionPosition($backward)
        Enter-NoteLine
        $lastMatches = switch ($kind) {
            '编号' { (Get-Range $last).Text.StartsWith('10.') }
            '中文编号' { (Get-Range $last).Text.StartsWith('四、') }
            '括号编号' { (Get-Range $last).Text.StartsWith('(4)') }
            default { (Get-Range $last).Text -ceq $lastText }
        }
        Assert-Format ((Get-Range $middle).Text -ceq $middleText -and $lastMatches -and
            $check.GetMethod('SelectedStyle',$static).Invoke($null,@($editor)).ToString() -eq $expectedKind -and
            ($kind -ne '勾选清单' -or (Get-Range $editor.CaretPosition.Paragraph).Text.StartsWith('☐ '))) "Pressing Enter between $kind items inserts a new item, preserves completion, and keeps numbering continuous."
        Assert-Format ($editor.Undo() -and (Get-Range $editor.Document).Text -ceq $beforeEnter) "One undo rejoins the $kind items."
        # Undo can reconstruct a paragraph, invalidating the original object.
        $block = $editor.Document.Blocks.FirstBlock
        $middle = if ($block -is [Windows.Documents.List]) {
            $block.ListItems.FirstListItem.NextListItem.Blocks.FirstBlock
        } else { $block.NextBlock }
        $run = $middle.Inlines.LastInline
        $editor.Selection.Select($run.ContentStart.GetNextInsertionPosition($forward),$editor.Document.ContentEnd.GetInsertionPosition($backward))
        Enter-NoteLine
        Insert-Body '备注'
        Assert-Format ((Get-Range $editor.CaretPosition.Paragraph).Text -ceq '备注' -and
            $editor.Selection.GetPropertyValue($font) -eq $editor.FontSize -and
            $editor.Selection.GetPropertyValue($weight) -eq [Windows.FontWeights]::Normal) "Replacing a multi-line $kind selection with Enter resets both the text and list."
    }

    # Read the actual marker layout after WPF has connected the editor's adorner.
    $layout = $assembly.GetType('KimNotes.Windows.Notes.NoteListLayout',$true)
    $initialPadding = $editor.Document.PagePadding
    $getMarker = $layout.GetMethod('GetMarker')
    $bodyStart = $check.GetMethod('ContentStart',$static)
    $theme = $assembly.GetType('KimNotes.NoteTheme').GetField('All').GetValue($null)[5]
    function Set-SelectedSize([int]$size) {
        $null = $format.GetMethod('FormatText',$static).Invoke($null,@($editor,$theme,'size',$size.ToString()))
    }
    function Update-Layout {
        $window.Dispatcher.Invoke([action]{},[Windows.Threading.DispatcherPriority]::Background)
        $window.Content.UpdateLayout()
    }
    $editor.Document.Blocks.Clear()
    foreach ($style in '圆点','编号','中文编号','括号编号','勾选清单') {
        $p = Add-Line '核对发布清单'
        Click-Choice (New-Panel) $style
        $editor.Selection.Select($bodyStart.Invoke($null,@($p)),$p.ContentEnd)
        Set-SelectedSize 20
        $end = $p.ContentEnd.GetInsertionPosition($backward)
        $editor.Selection.Select($end.GetPositionAtOffset(-1),$end)
        Set-SelectedSize 32
    }
    foreach ($pass in 'edit','rtf','sync') {
        if ($pass -ne 'edit') { Save-Reopen -ViaSync:($pass -eq 'sync') }
        Update-Layout
        $blocks = @($editor.Document.Blocks)
        Assert-Format ($blocks.Count -eq 5 -and $editor.Document.PagePadding -eq $initialPadding) "No extra list margin or rows after $pass."
        foreach ($i in 0..4) {
            if ($i -lt 2) {
                $item = $blocks[$i].ListItems.FirstListItem
                $p = $item.Blocks.FirstBlock
                $marker = $getMarker.Invoke($null,@($item))
                $size = $marker.GetType().GetField('Size',$instance).GetValue($marker)
                Assert-Format ($blocks[$i].Padding.Left -eq 0 -and $item.Padding.Left -gt 0 -and
                    $item.Padding.Left -eq $marker.Padding.Left) "Native list reserves just the measured marker column after $pass."
            } else {
                $p = $blocks[$i]
                $prefix = [Windows.Documents.TextRange]::new($p.ContentStart,$bodyStart.Invoke($null,@($p)))
                $size = $prefix.GetPropertyValue($font)
            }
            $text = [Windows.Documents.TextRange]::new($bodyStart.Invoke($null,@($p)),$p.ContentEnd)
            # WPF includes its native bullet/number and a tab in TextRange.Text.
            $expected = @("•`t","1.`t",'','','')[$i] + '核对发布清单'
            Assert-Format ($size -eq 20 -and $text.Text -ceq $expected -and
                $text.GetPropertyValue($font) -eq [Windows.DependencyProperty]::UnsetValue) "Marker $i follows the row, not an enlarged word, after $pass."
        }
    }
    $editor.Document.Blocks.Clear()
    $numbers = [Windows.Documents.List]::new()
    $numbers.MarkerStyle = 'Decimal'
    $numbers.StartIndex = 98
    $editor.Document.Blocks.Add($numbers)
    foreach ($i in 0..4) {
        $p = [Windows.Documents.Paragraph]::new([Windows.Documents.Run]::new('条目'))
        $numbers.ListItems.Add([Windows.Documents.ListItem]::new($p))
        $editor.Selection.Select($p.ContentStart,$p.ContentEnd)
        Set-SelectedSize (12 + 4*$i)
    }
    Save-Reopen
    Update-Layout
    $items = @($editor.Document.Blocks.FirstBlock.ListItems)
    foreach ($i in 0..4) {
        $marker = $getMarker.Invoke($null,@($items[$i]))
        Assert-Format ($marker.GetType().GetField('Index',$instance).GetValue($marker) -eq 98+$i -and
            $marker.GetType().GetField('Size',$instance).GetValue($marker) -eq 12+4*$i) "Number $($i+98) follows its own row size."
    }
    Assert-Format ($items[2].Padding.Left/20 -gt $items[1].Padding.Left/16) 'Three-digit markers reserve space for the extra digit.'
    $p = $items[2].Blocks.FirstBlock
    $editor.Selection.Select($p.ContentStart,$p.ContentEnd)
    $original = $items[2].Padding.Left
    $neighbor = $items[1].Padding.Left
    Set-SelectedSize 30
    Update-Layout
    Assert-Format ($items[2].Padding.Left -gt $original -and $items[1].Padding.Left -eq $neighbor) 'Resizing one numbered row leaves the others alone.'
    $null = $editor.Undo()
    Update-Layout
    Assert-Format ($items[2].Padding.Left -eq $original -and (Get-Range $p).GetPropertyValue($font) -eq 20) 'A single undo restores the row and its marker together.'

    # An empty selection is an input preference. It must not change a word under the caret.
    foreach ($offset in 0,2,4) {
        $editor.Document.Blocks.Clear()
        $p = Add-Line 'abcd'
        $editor.CaretPosition = $p.Inlines.FirstInline.ContentStart.GetPositionAtOffset($offset,$backward)
        $panel = New-Panel
        foreach ($choice in '蓝色','加粗','增大字号') { Click-Choice $panel $choice }
        Assert-Format ((Get-Range $p).Text -ceq 'abcd' -and (Get-Ink (Get-Range $p)) -eq 'theme' -and
            (Get-Range $p).GetPropertyValue($font) -eq $editor.FontSize) "Choosing an insertion style preserves existing text at $offset."
        Insert-Body '中'
        Insert-Body '文'
        Click-Choice $panel '增大字号'
        Insert-Body '字'
        $actual = (Get-Range $p).Text
        $runs = @($p.Inlines | Where-Object Text)
        $written = @($runs | Where-Object Text -match '[中文字]')
        Assert-Format ($actual -ceq ('abcd'.Insert($offset,'中文字')) -and $written.Count -ge 2 -and
            $written[0].FontSize -eq ($editor.FontSize + 1) -and $written[-1].FontSize -eq ($editor.FontSize + 2) -and
            @($written | Where-Object { $_.FontWeight -ne [Windows.FontWeights]::Bold -or (Get-Ink (Get-Range $_)) -ne 'blue' }).Count -eq 0 -and
            @($runs | Where-Object { $_.Text -match '[a-d]' -and ($_.FontSize -ne $editor.FontSize -or $_.Foreground.Color -ne $editor.Foreground.Color) }).Count -eq 0
        ) "Only subsequent typing at $offset takes the new color, size and weight."
        Click-Choice $panel '清除文字格式'
        Insert-Body '续'
        $lastRun = $p.Inlines | Where-Object Text -match '续'
        Assert-Format ($lastRun.FontSize -eq $editor.FontSize -and $lastRun.Foreground.Color -eq $editor.Foreground.Color -and
            $lastRun.FontWeight -eq [Windows.FontWeights]::Normal) 'Clear at the caret restores normal typing.'
    }

    $editor.Document.Blocks.Clear()
    $mixed = Add-Line '开会'
    $mixed.Inlines.FirstInline.FontSize = 14
    Click-Choice (New-Panel) '蓝色'
    $part = [Windows.Documents.Run]::new('周五')
    $part.FontSize = 24
    $part.FontWeight = [Windows.FontWeights]::Bold
    $mixed.Inlines.Add($part)
    $editor.Selection.Select($mixed.ContentStart,$mixed.ContentEnd)
    Click-Choice (New-Panel) '增大字号'
    Assert-Format ($mixed.Inlines.FirstInline.FontSize -eq 15 -and $mixed.Inlines.LastInline.FontSize -eq 25) 'Mixed size stepping preserves the gap between 14 and 24.'
    $null = $editor.Undo()
    Assert-Format ($mixed.Inlines.FirstInline.FontSize -eq 14 -and $mixed.Inlines.LastInline.FontSize -eq 24) 'One undo restores every size in the selection.'
    $config.GetMethod('SetConfigValue').Invoke($null,@('editorEmphasisColor','red'))
    $config.GetMethod('SetConfigValue').Invoke($null,@('editorEmphasisBold','True'))
    $mark = $window.FindName('BoldButton')
    $editor.Selection.Select($mixed.ContentStart,$mixed.ContentEnd)
    Click-Button $mark
    $secondMark = Add-Line '发出邀请'
    Click-Choice (New-Panel) '绿色'
    Click-Button $mark
    $editor.Document.Blocks.InsertBefore($mixed,[Windows.Documents.Paragraph]::new([Windows.Documents.Run]::new('日程')))
    $bodyColor = $editor.Foreground.Color
    $bodySize = $editor.FontSize
    $config.GetMethod('SetConfigValue').Invoke($null,@('editorFontColor','purple'))
    $config.GetMethod('SetConfigValue').Invoke($null,@('editorFontSize','18'))
    $window.GetType().GetMethod('UpdateDefaultTheme',$instance).Invoke($window,$null)
    foreach ($pass in 'settings','disk','sync') {
        if ($pass -eq 'disk') { Save-Reopen }
        if ($pass -eq 'sync') { Save-Reopen -ViaSync }
        Assert-Format ($editor.FontSize -eq $bodySize -and $editor.Foreground.Color -eq $bodyColor -and
            (Get-Range $editor.Document.Blocks.FirstBlock).Text -ceq '日程') "The note keeps its own body ink and size after $pass."
    }
    $mixed = $editor.Document.Blocks.FirstBlock.NextBlock
    $editor.Selection.Select($mixed.ContentStart,$mixed.ContentEnd)
    Click-Button $mark
    $head = $mixed.ContentStart.GetInsertionPosition($forward)
    $tail = $mixed.ContentEnd.GetInsertionPosition($backward)
    $first = [Windows.Documents.TextRange]::new($head,$head.GetNextInsertionPosition($forward))
    $last = [Windows.Documents.TextRange]::new($tail.GetNextInsertionPosition($backward),$tail)
    Assert-Format ((Get-Ink $first) -eq 'blue' -and $first.GetPropertyValue($weight) -eq [Windows.FontWeights]::Normal -and
        (Get-Ink $last) -eq 'theme' -and $last.GetPropertyValue($weight) -eq [Windows.FontWeights]::Bold -and
        $first.GetPropertyValue($font) -eq 14 -and $last.GetPropertyValue($font) -eq 24) 'After sync, removing a mark restores each original run, including independent bold.'
    $null = $editor.Undo()
    Assert-Format ((Get-Ink (Get-Range $mixed)) -eq 'red' -and (Get-Range $mixed).GetPropertyValue($weight) -eq [Windows.FontWeights]::Bold) 'Removing emphasis is one undo unit.'
    $null = $editor.Redo()
    $secondMark = $editor.Document.Blocks.LastBlock
    $editor.Selection.Select($secondMark.ContentStart,$secondMark.ContentEnd)
    Click-Button $mark
    Assert-Format ((Get-Ink $editor.Selection) -eq 'green' -and $editor.Selection.GetPropertyValue($weight) -eq [Windows.FontWeights]::Normal) 'A second marked selection retains a separate restore point.'
    Click-Button $mark
    $head = $secondMark.ContentStart.GetInsertionPosition($forward)
    $editor.Selection.Select($head,$head.GetNextInsertionPosition($forward))
    Click-Button $mark
    Save-Reopen -ViaSync
    $secondMark = $editor.Document.Blocks.LastBlock
    $head = $secondMark.ContentStart.GetInsertionPosition($forward)
    $editor.Selection.Select($head.GetNextInsertionPosition($forward),$secondMark.ContentEnd)
    Click-Button $mark
    Assert-Format ((Get-Ink (Get-Range $secondMark)) -eq 'green' -and
        (Get-Range $secondMark).GetPropertyValue($weight) -eq [Windows.FontWeights]::Normal) 'Unmarking one word before a sync does not lose the other words & their original formatting.'

    $config.GetMethod('SetConfigValue').Invoke($null,@('editorKeepLineFormat','True'))
    $config.GetMethod('InitSettings').Invoke($null,$null)
    $otherNote = [Activator]::CreateInstance($window.GetType(),$true)
    $otherPanel = $otherNote.GetType().GetMethod('CreateFormatPanel',$instance).Invoke($otherNote,$null)
    Assert-Format (!(Get-KeepSwitch $otherPanel).IsChecked -and !(Get-KeepSwitch (New-Panel)).IsChecked) 'A legacy global continuation setting has no effect on new or open notes.'
    $otherNote.Close()

    # Keep the range during color changes, but hide only its painted backdrop.
    if (![Windows.SystemParameters]::HighContrast) {
        function Test-SelectionBackground {
            $window.Dispatcher.Invoke([action]{},[Windows.Threading.DispatcherPriority]::ApplicationIdle)
            ![Windows.Media.VisualTreeHelper]::GetDrawing($editor).Bounds.IsEmpty
        }
        $window.GetType().GetMethod('ApplyNoteTheme',$instance).Invoke($window,@(12))
        $editor.IsInactiveSelectionHighlightEnabled = $true
        $editor.Document.Blocks.Clear()
        $sample = Add-Line '我的视觉'
        $sample.Inlines.FirstInline.FontSize = 14
        $open.Invoke($window,@($false))
        $panel = $activePopup.GetValue($window).Child
        $panel.Opacity = 0
        foreach ($choice in '黑色','增大字号','加粗','红色') {
            Click-Choice $panel $choice
            $background = Test-SelectionBackground
            $image = [Windows.Media.Imaging.RenderTargetBitmap]::new(320,108,192,192,[Windows.Media.PixelFormats]::Pbgra32)
            $image.Render($editor)
            $pixels = [int[]]::new(320*108)
            $image.CopyPixels($pixels,320*4,0)
            $expected = if ($choice -eq '红色') { 0xFFBC1233 } else { 0xFF000000 }
            $ink = $editor.Selection.GetPropertyValue([Windows.Documents.TextElement]::ForegroundProperty)
            Assert-Format ($background -eq ($choice -in '增大字号','加粗') -and
                $editor.Selection.Text -ceq '我的视觉' -and $editor.SelectionOpacity -eq 0 -and
                $ink.Color.ToString() -ceq ('#{0:X8}' -f $expected) -and $pixels -contains $expected) "Selection keeps the rendered ink after $choice."
        }
        $beforePicker = Read-NoteBytes
        Click-Choice $panel '自选颜色'
        $picker = $panel.GetType().GetField('page',$instance).GetValue($panel).Child
        $picker.GetType().GetField('code',$instance).GetValue($picker).Text = '#00815F'
        Assert-Format (!(Test-SelectionBackground) -and (Read-NoteBytes) -ceq $beforePicker) 'Live color preview removes the backdrop without saving the color.'
        Click-Button $picker.GetType().GetField('confirm',$instance).GetValue($picker).Parent.Children[0]
        Assert-Format ((Test-SelectionBackground) -and (Read-NoteBytes) -ceq $beforePicker) 'Cancel restores the original color and selection background.'
        Pick-Custom $panel '#00815F'
        Assert-Format (!(Test-SelectionBackground) -and $editor.Selection.Text -ceq '我的视觉' -and
            (Get-Ink $editor.Selection) -ceq '#00815F') 'Confirmed color is visible directly on the note with the range preserved.'
        Click-Choice $panel '关闭文本格式面板'
        Assert-Format (Test-SelectionBackground) 'Closing the format panel restores the selection background.'
        $beforeCollapse = Read-NoteBytes
        $editor.CaretPosition = $editor.Selection.End
        Assert-Format (!(Test-SelectionBackground) -and
            (Read-NoteBytes) -ceq $beforeCollapse) 'Collapsing the selection clears only the background.'
    }
    # Real RTF controls stay forbidden even next to an escaped slash.
    foreach ($block in @('{\rtf1\object test}', '{\rtf1\\\bin4 test}', '{\rtf1\objdata abc}')) {
        $rejected = $false
        try { $null = $cloud.GetMethod('Pack',$static).Invoke($null,@($block)) }
        catch { $rejected = $_.Exception.GetBaseException() -is [IO.InvalidDataException] }
        Assert-Format $rejected 'An actual embedded-object control is still blocked.'
    }
    $paths = 'C:\app\bin\Debug C:\pict\1.png C:\data\object\text C:\kimimage\file C:\pngblip'
    $editor.Document.Blocks.Clear()
    $null = Add-Line $paths
    Save-Reopen -ViaSync
    Assert-Format ((Get-Range $editor.Document.Blocks.FirstBlock).Text -ceq $paths) 'Literal Windows paths round-trip through the cloud codecs.'
    $rawAnsi = '{\rtf1\ansi\ansicpg936{\fonttbl{\f0\fnil\fcharset134 simsun;}}\f0 caf' + [char]168 + [char]166 + '\par}'
    $preview = $rtf.GetMethod('ReadCloudPreview',$static).Invoke($null,@($rawAnsi))
    Assert-Format ((Get-Range $preview.Blocks.FirstBlock).Text -ceq ('caf' + [char]233)) 'Preview preserves raw DBCS text in legacy RTF.'

    $restoredBytes = $cloud.GetMethod('NativeBytes',$static).Invoke($null,@($rawAnsi,$cancel)).GetAwaiter().GetResult()
    $restoredStream = [IO.MemoryStream]::new($restoredBytes)
    try { $restoredDoc = $rtf.GetMethod('Read',$static).Invoke($null,@($restoredStream)) }
    finally { $restoredStream.Dispose() }
    Assert-Format ((Get-Range $restoredDoc.Blocks.FirstBlock).Text -ceq (Get-Range $preview.Blocks.FirstBlock).Text) 'Restored ANSI text matches its history preview.'

    foreach ($reload in @($false,$true)) {
        $editor.Document.Blocks.Clear()
        $line = Add-Line 'abcdef'
        $start = $line.ContentStart.GetInsertionPosition($forward)
        $editor.Selection.Select($start,$start.GetPositionAtOffset(4))
        Click-Button $mark
        $start = $line.ContentStart.GetInsertionPosition($forward)
        $editor.Selection.Select($start.GetPositionAtOffset(2),$line.ContentEnd)
        Click-Button $mark
        if ($reload) { Save-Reopen -ViaSync }
        $line = $editor.Document.Blocks.FirstBlock
        $start = $line.ContentStart.GetInsertionPosition($forward)
        $editor.Selection.Select($start.GetPositionAtOffset(2),$line.ContentEnd)
        Click-Button $mark
        $line = $editor.Document.Blocks.FirstBlock
        $start = $line.ContentStart.GetInsertionPosition($forward)
        $restored = [Windows.Documents.TextRange]::new($start.GetPositionAtOffset(2),$line.ContentEnd)
        Assert-Format ($restored.Text -ceq 'cdef' -and $restored.GetPropertyValue($weight) -eq [Windows.FontWeights]::Normal -and
            $line.Inlines.FirstInline.FontWeight -eq [Windows.FontWeights]::Bold) "Extending emphasis preserves original weight in the overlap, round-trip=$reload."
    }

    # Clearing emphasis or selecting body color must restore theme inheritance across light/dark switches and save/reopen.
    $fgProp = [Windows.Documents.TextElement]::ForegroundProperty
    $window.GetType().GetMethod('ApplyNoteTheme',$instance).Invoke($window,@(12))
    $editor.Document.Blocks.Clear()
    $line = Add-Line 'abcdef'
    $start = $line.ContentStart.GetInsertionPosition($forward)
    $editor.Selection.Select($start.GetPositionAtOffset(1),$start.GetPositionAtOffset(4))
    Click-Button $mark
    Click-Button $mark
    $line = $editor.Document.Blocks.FirstBlock
    $start = $line.ContentStart.GetInsertionPosition($forward)
    $restored = [Windows.Documents.TextRange]::new($start.GetPositionAtOffset(1),$start.GetPositionAtOffset(4))
    $window.GetType().GetMethod('ApplyNoteTheme',$instance).Invoke($window,@(9))
    Assert-Format ($restored.GetPropertyValue($fgProp).Color -eq $editor.Foreground.Color) 'Unmarking follows theme switch immediately.'
    Save-Reopen -ViaSync
    $line = $editor.Document.Blocks.FirstBlock
    $start = $line.ContentStart.GetInsertionPosition($forward)
    $restored = [Windows.Documents.TextRange]::new($start.GetPositionAtOffset(1),$start.GetPositionAtOffset(4))
    $window.GetType().GetMethod('ApplyNoteTheme',$instance).Invoke($window,@(12))
    Assert-Format ($restored.GetPropertyValue($fgProp).Color -eq $editor.Foreground.Color) 'Unmarked text keeps following theme after save/reopen.'

    $editor.Selection.Select($start.GetPositionAtOffset(1),$start.GetPositionAtOffset(4))
    $format.GetMethod('FormatText',$static).Invoke($null,@($editor,$assembly.GetType('KimNotes.NoteTheme').GetField('All').GetValue($null)[12],'color','red'))
    $format.GetMethod('FormatText',$static).Invoke($null,@($editor,$assembly.GetType('KimNotes.NoteTheme').GetField('All').GetValue($null)[12],'color','theme'))
    $line = $editor.Document.Blocks.FirstBlock
    $start = $line.ContentStart.GetInsertionPosition($forward)
    $restored = [Windows.Documents.TextRange]::new($start.GetPositionAtOffset(1),$start.GetPositionAtOffset(4))
    $window.GetType().GetMethod('ApplyNoteTheme',$instance).Invoke($window,@(9))
    Assert-Format ($restored.GetPropertyValue($fgProp).Color -eq $editor.Foreground.Color) 'Resetting a selection to body color follows theme switch.'
    $null = $editor.Undo()
    $line = $editor.Document.Blocks.FirstBlock
    $start = $line.ContentStart.GetInsertionPosition($forward)
    $restored = [Windows.Documents.TextRange]::new($start.GetPositionAtOffset(1),$start.GetPositionAtOffset(4))
    Assert-Format ((Get-Ink $restored) -eq 'red') 'Resetting a selection to body color is undoable.'
    $null = $editor.Redo()
    Save-Reopen -ViaSync
    $line = $editor.Document.Blocks.FirstBlock
    $start = $line.ContentStart.GetInsertionPosition($forward)
    $restored = [Windows.Documents.TextRange]::new($start.GetPositionAtOffset(1),$start.GetPositionAtOffset(4))
    $window.GetType().GetMethod('ApplyNoteTheme',$instance).Invoke($window,@(12))
    Assert-Format ($restored.GetPropertyValue($fgProp).Color -eq $editor.Foreground.Color) 'Selection reset to body color keeps following theme after save/reopen.'

    # Imported non-PNG attachments (e.g. JPEG from web) must normalize to real PNG bytes; unsupported formats fail clearly.
    $normalizeImage = $cloud.GetMethod('NormalizeImportedImage', ($static -bor [Reflection.BindingFlags]::NonPublic))
    $bmp = [Drawing.Bitmap]::new(4, 4)
    try {
        $pngMs = [IO.MemoryStream]::new()
        $jpgMs = [IO.MemoryStream]::new()
        $bmp.Save($pngMs, [Drawing.Imaging.ImageFormat]::Png)
        $bmp.Save($jpgMs, [Drawing.Imaging.ImageFormat]::Jpeg)
        $pngBytes = $pngMs.ToArray()
        $jpgBytes = $jpgMs.ToArray()
        $kept = $normalizeImage.Invoke($null, @(,$pngBytes))
        $converted = $normalizeImage.Invoke($null, @(,$jpgBytes))
        $pngHeader = @(0x89,0x50,0x4E,0x47,0x0D,0x0A,0x1A,0x0A)
        $convertedIsPng = $true
        for ($i = 0; $i -lt 8; $i++) { if ($converted.Item1[$i] -ne $pngHeader[$i]) { $convertedIsPng = $false } }
        Assert-Format ($kept.Item1.Length -eq $pngBytes.Length -and $convertedIsPng -and $converted.Item2 -eq 4 -and $converted.Item3 -eq 4) 'NormalizeImportedImage preserves PNG and converts JPEG to real PNG.'
        $unsupportedRejected = $false
        try { $null = $normalizeImage.Invoke($null, @(,[byte[]](0x52,0x49,0x46,0x46,0x00,0x00,0x00,0x00,0x57,0x45,0x42,0x50))) }
        catch { $unsupportedRejected = $_.Exception.InnerException -is [IO.InvalidDataException] -and $_.Exception.InnerException.InnerException -is [ArgumentException] }
        Assert-Format $unsupportedRejected 'Unsupported image payloads fail with InvalidDataException.'
    } finally { $bmp.Dispose() }

    $window.Close()
} finally {
    $app.Shutdown()
    $env:KIMNOTES_DATA_DIR = $before
    if ($folder.Name -like 'KimNotes-inline-*' -and $folder.Parent.FullName -eq [IO.Path]::GetTempPath().TrimEnd('\')) {
        Remove-Item -LiteralPath $folder.FullName -Force -Recurse
    }
}
