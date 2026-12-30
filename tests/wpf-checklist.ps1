param([Parameter(Mandatory = $true)][string]$Executable)

$ErrorActionPreference = 'Stop'
if ([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') {
    throw 'Run this check using Windows PowerShell with -Sta.'
}
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Executable).Path)
$static = [Reflection.BindingFlags]'Static, NonPublic'
$instance = [Reflection.BindingFlags]'Instance, NonPublic'
$checklist = $assembly.GetType('KimNotes.Windows.Notes.NoteChecklist', $true)
$formatting = $assembly.GetType('KimNotes.Windows.Notes.NoteFormatting', $true)
$rtf = $assembly.GetType('KimNotes.Windows.Notes.NoteDocumentRtf', $true)
$app = [Activator]::CreateInstance($assembly.GetType('KimNotes.Windows.App', $true))
$forward = [Windows.Documents.LogicalDirection]::Forward
$backward = [Windows.Documents.LogicalDirection]::Backward
$pending = [char]0x2610
$done = [char]0x2611

function Assert-Checklist([bool]$Condition, [string]$Description) {
    if (-not $Condition) { throw $Description }
    $Description
}

function Invoke-Checklist([string]$Name, [object[]]$Arguments) {
    $checklist.GetMethod($Name, $static).Invoke($null, $Arguments)
}

function Get-Text([Windows.Documents.TextElement]$Element) {
    [Windows.Documents.TextRange]::new($Element.ContentStart, $Element.ContentEnd).Text
}

function Measure-Editor {
    $size = [Windows.Size]::new(164, 126)
    $frame.Measure($size)
    $frame.Arrange([Windows.Rect]::new($size))
    $frame.UpdateLayout()
}

try {
    $editor = [Windows.Controls.RichTextBox]::new()
    $editor.Document.PagePadding = [Windows.Thickness]::new(0)
    $editor.Document.Blocks.Clear()
    $note = [Windows.Documents.Run]::new('An emphasized line that wraps inside the compact note')
    $note.FontWeight = [Windows.FontWeights]::Bold
    $note.Foreground = [Windows.Media.Brushes]::Crimson
    $paragraph = [Windows.Documents.Paragraph]::new($note)
    $editor.Document.Blocks.Add($paragraph)
    $editor.CaretPosition = $note.ContentStart
    Invoke-Checklist 'Toggle' @($editor)
    Assert-Checklist ((Get-Text $paragraph) -eq "$pending $($note.Text)" -and
        $note.FontWeight -eq [Windows.FontWeights]::Bold -and $note.Foreground.Color -eq [Windows.Media.Colors]::Crimson) 'Checklist conversion preserves the original rich text.'

    $frame = [Windows.Documents.AdornerDecorator]::new()
    $frame.Child = $editor
    Measure-Editor
    $editor.IsUndoEnabled = $false
    $editor.IsUndoEnabled = $true
    $editor.CaretPosition = $note.ContentStart
    Assert-Checklist ((Invoke-Checklist 'TryBackspace' @($editor)) -and (Get-Text $paragraph) -eq $note.Text) 'Backspace removes just the checkbox.'
    Assert-Checklist ($editor.Undo() -and (Get-Text $paragraph).StartsWith("$pending ")) 'One undo restores the original checkbox.'
    Measure-Editor
    $markerRun = $paragraph.Inlines.FirstInline
    $from = $markerRun.ContentStart.GetCharacterRect($forward)
    $to = $markerRun.ContentEnd.GetCharacterRect($backward)
    $markerPoint = [Windows.Point]::new(($from.X + $to.X) / 2, $from.Y + $from.Height / 2)
    $bodyBounds = $note.ContentStart.GetCharacterRect($forward)
    $bodyPoint = [Windows.Point]::new($bodyBounds.X + 5, $bodyBounds.Y + $bodyBounds.Height / 2)
    Assert-Checklist ($null -ne (Invoke-Checklist 'FindMarkerAt' @($editor, $markerPoint)) -and
        $null -eq (Invoke-Checklist 'FindMarkerAt' @($editor, $bodyPoint))) 'The hover hit area covers the checkbox and excludes editable text.'
    $editor.IsReadOnly = $true
    Assert-Checklist ($null -eq (Invoke-Checklist 'FindMarkerAt' @($editor, $markerPoint))) 'A read-only checkbox has no interactive hover target.'
    $editor.IsReadOnly = $false
    $editor.IsUndoEnabled = $false
    $editor.IsUndoEnabled = $true
    Assert-Checklist (-not (Invoke-Checklist 'TryToggleAt' @($editor, $bodyPoint)) -and
        (Invoke-Checklist 'TryToggleAt' @($editor, $markerPoint)) -and (Get-Text $paragraph).StartsWith("$done ")) 'Only the checkbox target reacts to an ordinary click.'
    $null = $editor.Undo()
    Assert-Checklist ((Get-Text $paragraph).StartsWith("$pending ")) 'The checkbox toggle is one undoable step.'
    $null = $editor.Redo()
    Assert-Checklist ((Get-Text $paragraph).StartsWith("$done ")) 'Redo restores the checked state.'

    Measure-Editor
    $listAdorner = $checklist.GetNestedType('ListAdorner', [Reflection.BindingFlags]::NonPublic)
    $adorner = $listAdorner.GetConstructors($instance)[0].Invoke(@($editor))
    $drawing = [Windows.Media.DrawingGroup]::new()
    $context = $drawing.Open()
    try {
        $listAdorner.GetMethod('OnRender', $instance).Invoke($adorner, @($context))
    } finally { $context.Close() }
    $bodyLeft = $note.ContentStart.GetCharacterRect($forward).Left
    Assert-Checklist (-not $drawing.Bounds.IsEmpty -and $drawing.Bounds.Right -le $bodyLeft) 'Checked items only draw an accent in the checkbox area.'

    $buffer = [IO.MemoryStream]::new()
    try {
        $rtf.GetMethod('Write', $static).Invoke($null, @($editor.Document, $buffer))
        $buffer.Position = 0
        $saved = $rtf.GetMethod('Read', $static).Invoke($null, @($buffer))
    } finally { $buffer.Dispose() }
    $savedItem = $saved.Blocks.FirstBlock
    $editor.Document = $saved
    $editor.CaretPosition = $savedItem.ContentStart.GetInsertionPosition($forward)
    Assert-Checklist ((Invoke-Checklist 'IsActive' @($editor)) -and (Get-Text $savedItem).StartsWith("$done ")) 'A checked row round-trips through the normal note RTF path.'
    Assert-Checklist (Invoke-Checklist 'TryToggleAtCaret' @($editor)) 'A caret on the marker can toggle the checkbox.'
    Assert-Checklist ((Get-Text $savedItem).StartsWith("$pending ") -and
        $savedItem.Inlines.LastInline.Foreground.Color -eq [Windows.Media.Colors]::Crimson -and
        $savedItem.Inlines.LastInline.FontWeight -eq [Windows.FontWeights]::Bold) 'Unchecking preserves authored colors and weight after reopening.'

    $editor.CaretPosition = $savedItem.ContentStart.GetInsertionPosition($forward)
    $null = Invoke-Checklist 'TryToggleAtCaret' @($editor)
    $isStruck = $formatting.GetMethod('IsStrikethrough', $static)
    $bodyRun = $savedItem.Inlines.LastInline
    $editor.Selection.Select($bodyRun.ContentStart, $bodyRun.ContentEnd)
    Assert-Checklist (-not $isStruck.Invoke($null, @($editor.Selection))) 'Checkbox completion does not apply editable strikethrough.'
    $editor.CaretPosition = $savedItem.ContentEnd.GetInsertionPosition($backward)
    Assert-Checklist ((Invoke-Checklist 'TryEnter' @($editor,$true)) -and
        (Get-Text $savedItem).StartsWith("$done ") -and
        (Get-Text $editor.Document.Blocks.LastBlock) -eq "$pending " -and
        -not $isStruck.Invoke($null, @($editor.Selection))) 'Enter after a checked item creates an unchecked item without strikethrough.'
    Assert-Checklist ((Invoke-Checklist 'TryEnter' @($editor,$true)) -and
        (Get-Text $editor.Document.Blocks.LastBlock) -eq '') 'Enter exits a blank checklist item.'

    $editor.Selection.Select($bodyRun.ContentStart, $bodyRun.ContentEnd)
    $formatting.GetMethod('ToggleStrikethrough', $static).Invoke($null, @($editor))
    $editor.CaretPosition = $savedItem.ContentStart.GetInsertionPosition($forward)
    $null = Invoke-Checklist 'TryToggleAtCaret' @($editor)
    $bodyRun = $savedItem.Inlines.LastInline
    $editor.Selection.Select($bodyRun.ContentStart, $bodyRun.ContentEnd)
    Assert-Checklist ((Get-Text $savedItem).StartsWith("$pending ") -and
        $isStruck.Invoke($null, @($editor.Selection))) 'Unchecking does not clear a manually applied strikethrough.'

    $editor.CaretPosition = $savedItem.ContentEnd.GetInsertionPosition($backward)
    Assert-Checklist ((Invoke-Checklist 'TryEnter' @($editor,$true)) -and
        (Get-Text $editor.CaretPosition.Paragraph) -eq "$pending " -and
        -not $isStruck.Invoke($null, @($editor.Selection))) 'A manually struck item does not carry strikethrough into the next checkbox.'

    $editor.Document.Blocks.Clear()
    $editor.Document.Blocks.Add([Windows.Documents.Paragraph]::new([Windows.Documents.Run]::new("$done Copied as plain text")))
    $editor.CaretPosition = $editor.Document.Blocks.FirstBlock.ContentStart.GetInsertionPosition($forward)
    Assert-Checklist ((Invoke-Checklist 'IsActive' @($editor)) -and (Invoke-Checklist 'TryToggleAtCaret' @($editor)) -and
        (Get-Text $editor.Document.Blocks.FirstBlock) -eq "$pending Copied as plain text") 'Plain clipboard prefixes remain interactive.'

    $editor.Document.Blocks.Clear()
    $editor.FontFamily = [Windows.Media.FontFamily]::new('Calibri, Microsoft YaHei UI')
    $editor.FontSize = 14
    $chinese = [string]::new([char[]](0x6574, 0x7406, 0x4F1A, 0x8BAE, 0x8BB0, 0x5F55))
    $chineseItem = [Windows.Documents.Paragraph]::new([Windows.Documents.Run]::new($chinese))
    $editor.Document.Blocks.Add($chineseItem)
    $editor.CaretPosition = $chineseItem.ContentStart.GetInsertionPosition($forward)
    Invoke-Checklist 'Toggle' @($editor)
    $editor.CaretPosition = $chineseItem.ContentStart.GetInsertionPosition($forward)
    $null = Invoke-Checklist 'TryToggleAtCaret' @($editor)
    [Windows.Media.VisualTreeHelper]::SetRootDpi($frame, [Windows.DpiScale]::new(1.5, 1.5))
    Measure-Editor
    $chineseMarker = Invoke-Checklist 'FindMarker' @($chineseItem)
    $glyphStart = $chineseMarker.GetType().GetField('Start', $instance).GetValue($chineseMarker)
    $glyphEnd = $chineseMarker.GetType().GetField('GlyphEnd', $instance).GetValue($chineseMarker)
    $glyphBounds = Invoke-Checklist 'BoundsOf' @($glyphStart, $glyphEnd)
    Assert-Checklist (-not $glyphBounds.IsEmpty -and $glyphBounds.Width -gt 0 -and
        $null -ne (Invoke-Checklist 'FindMarkerAt' @($editor, [Windows.Point]::new(
            $glyphBounds.X + $glyphBounds.Width / 2, $glyphBounds.Y + $glyphBounds.Height / 2)))) 'Chinese fallback glyphs retain an interactive checkbox at 150% DPI.'

    foreach ($numbered in $false, $true) {
        $expected = if ($numbered) { 'Decimal' } else { 'Disc' }
        $opposite = if ($numbered) { 'Disc' } else { 'Decimal' }
        $editor.Document.Blocks.Clear()
        $top = [Windows.Documents.Paragraph]::new([Windows.Documents.Run]::new('First'))
        $middle = [Windows.Documents.Paragraph]::new([Windows.Documents.Run]::new('Second'))
        $bottom = [Windows.Documents.Paragraph]::new([Windows.Documents.Run]::new('Third'))
        $editor.Document.Blocks.Add($top)
        $editor.Document.Blocks.Add($middle)
        $editor.Document.Blocks.Add($bottom)
        $editor.Selection.Select($top.ContentStart, $bottom.ContentEnd)
        Invoke-Checklist 'ToggleNative' @($editor, $numbered)
        $editor.Selection.Select($middle.ContentStart, $middle.ContentEnd)
        Invoke-Checklist 'Toggle' @($editor)
        Assert-Checklist ($top.Parent -is [Windows.Documents.ListItem] -and $middle.Parent -is [Windows.Documents.FlowDocument] -and
            $bottom.Parent -is [Windows.Documents.ListItem] -and (Get-Text $middle) -eq "$pending Second") 'Converting a selected row keeps the neighboring native list.'
        Invoke-Checklist 'ToggleNative' @($editor, $numbered)
        Assert-Checklist ($middle.Parent.Parent.MarkerStyle -eq $expected -and $middle.Inlines.LastInline.Text -eq 'Second' -and
            -not (Get-Text $middle).Contains([string]$pending)) 'Converting back to a native list removes the checklist prefix.'

        $editor.Selection.Select($middle.ContentStart, $middle.ContentEnd)
        Invoke-Checklist 'ToggleNative' @($editor, (-not $numbered))
        Assert-Checklist ($top.Parent.Parent.MarkerStyle -eq $expected -and $middle.Parent.Parent.MarkerStyle -eq $opposite -and
            $bottom.Parent.Parent.MarkerStyle -eq $expected) 'Switching a single row between native styles keeps neighboring rows unchanged.'

        $editor.Selection.Select($top.ContentStart, $bottom.ContentStart.GetInsertionPosition($forward))
        Assert-Checklist (-not (Invoke-Checklist 'IsNativeActive' @($editor, $numbered))) 'A mixed selection does not advertise a single active native marker.'
        Invoke-Checklist 'ToggleNative' @($editor, $numbered)
        Assert-Checklist ($middle.Parent.Parent.MarkerStyle -eq $expected) 'Applying a native style makes the selected rows agree.'
    }

    $editor.Document.Blocks.Clear()
    $top = [Windows.Documents.Paragraph]::new([Windows.Documents.Run]::new('Numbered'))
    $middle = [Windows.Documents.Paragraph]::new([Windows.Documents.Run]::new('1. Typed number'))
    $last = [Windows.Documents.Paragraph]::new([Windows.Documents.Run]::new('Bulleted'))
    $after = [Windows.Documents.Paragraph]::new([Windows.Documents.Run]::new('Outside selection'))
    foreach ($row in $top, $middle, $last, $after) { $editor.Document.Blocks.Add($row) }
    $editor.Selection.Select($top.ContentStart, $top.ContentEnd)
    Invoke-Checklist 'ToggleNative' @($editor, $true)
    $editor.Selection.Select($middle.ContentStart, $middle.ContentEnd)
    Invoke-Checklist 'Toggle' @($editor)
    $editor.Selection.Select($last.ContentStart, $last.ContentEnd)
    Invoke-Checklist 'ToggleNative' @($editor, $false)
    Measure-Editor
    $editor.IsUndoEnabled = $false
    $editor.IsUndoEnabled = $true
    $editor.Selection.Select($top.ContentStart, $after.ContentStart.GetInsertionPosition($forward))
    Invoke-Checklist 'ToggleNative' @($editor, $true)
    Assert-Checklist ($top.Parent.Parent.MarkerStyle -eq 'Decimal' -and $middle.Parent.Parent.MarkerStyle -eq 'Decimal' -and
        $last.Parent.Parent.MarkerStyle -eq 'Decimal' -and $after.Parent -eq $editor.Document -and
        $middle.Inlines.LastInline.Text -eq '1. Typed number') 'A mixed three-style selection gets one marker per row, preserving typed numbers and excluding the next row.'
    $null = $editor.Undo()
    $undoBlocks = @($editor.Document.Blocks)
    Assert-Checklist ($undoBlocks.Count -eq 4 -and $undoBlocks[0].MarkerStyle -eq 'Decimal' -and
        (Get-Text $undoBlocks[1]) -eq "$pending 1. Typed number" -and $undoBlocks[2].MarkerStyle -eq 'Disc') `
        'One undo restores all three original list styles.'

    $editor.Document.Blocks.Clear()
    $legacy = [Windows.Documents.Paragraph]::new([Windows.Documents.Run]::new("$done Legacy mixed marker"))
    $editor.Document.Blocks.Add([Windows.Documents.List]::new([Windows.Documents.ListItem]::new($legacy)))
    $editor.Selection.Select($legacy.ContentStart, $legacy.ContentEnd)
    Assert-Checklist (-not (Invoke-Checklist 'IsActive' @($editor))) 'A legacy checkbox prefix inside a native list does not hijack checklist interactions.'
    Invoke-Checklist 'ToggleNative' @($editor, $false)
    Assert-Checklist ($legacy.Parent -eq $editor.Document -and (Get-Text $legacy) -eq 'Legacy mixed marker') `
        'Removing a native marker also removes the legacy second marker.'
} finally {
    $app.Shutdown()
}
