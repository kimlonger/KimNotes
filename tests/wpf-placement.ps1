param([Parameter(Mandatory = $true)][string]$Executable, [switch]$Software, [switch]$Hybrid)
$ErrorActionPreference = 'Stop'
if ([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Run with Windows PowerShell -STA.' }
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase, System.Windows.Forms, System.Drawing
if ($Software) { [Windows.Media.RenderOptions]::ProcessRenderMode = [Windows.Interop.RenderMode]::SoftwareOnly }
Add-Type @'
using System;
using System.Drawing;
using System.Runtime.InteropServices;
public static class PlacementTestNative {
    private const uint WmActivate = 0x0006;
    private const int ClickActive = 2;
    private const int Inactive = 0;
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    public static void SendActivation(IntPtr hwnd, bool clicked) {
        SendMessage(hwnd, WmActivate, new IntPtr(clicked ? ClickActive : Inactive), IntPtr.Zero);
    }
    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr hwnd, ref Point point);
    [DllImport("user32.dll")] public static extern IntPtr GetCapture();
    [DllImport("user32.dll")] public static extern bool ReleaseCapture();
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr hwnd, uint which);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, [Out] int[] rect);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, System.Text.StringBuilder text, int length);
    public static Rectangle PreviewBounds(IntPtr hwnd) {
        var text = new System.Text.StringBuilder(64);
        GetWindowText(hwnd, text, text.Capacity);
        var rect = new int[4];
        return text.ToString() == "KimNotes Resize" && GetWindowRect(hwnd, rect)
            ? Rectangle.FromLTRB(rect[0], rect[1], rect[2], rect[3]) : Rectangle.Empty;
    }
    public static Rectangle Bounds(IntPtr hwnd) {
        var rect = new int[4];
        if (!GetWindowRect(hwnd, rect)) throw new InvalidOperationException("Invalid window handle.");
        return Rectangle.FromLTRB(rect[0], rect[1], rect[2], rect[3]);
    }
    public static int ShadowDifference(byte[] actual, byte[] previous, int width, int height) {
        int max = 0, alpha = 0;
        for (int i = 3; i < actual.Length; i += 4) {
            max = Math.Max(max, Math.Abs(actual[i] - previous[i]));
            alpha = Math.Max(alpha, actual[i]);
        }
        return alpha == 0 || actual[4 * (height / 2 * width + width / 2) + 3] != 0 ? 255 : max;
    }
    public static bool FramesNote(IntPtr shadow, IntPtr hwnd) {
        int[] outer = new int[4], inner = new int[4];
        return IsWindowVisible(shadow) && GetWindow(hwnd, 2) == shadow &&
            GetWindowRect(shadow, outer) && GetWindowRect(hwnd, inner) &&
            inner[0] > outer[0] && inner[1] > outer[1] &&
            inner[0] - outer[0] == outer[2] - inner[2] && inner[1] - outer[1] == outer[3] - inner[3];
    }
    private static IntPtr Pack(int x, int y) {
        return new IntPtr((x & 0xffff) | (y << 16));
    }
    public static void Wheel(IntPtr hwnd, Point at, int delta) {
        SendMessage(hwnd, 0x020A, new IntPtr(delta << 16), Pack(at.X, at.Y));
    }
    public static int HitTest(IntPtr hwnd, int x, int y) {
        return SendMessage(hwnd, 0x0084, IntPtr.Zero, Pack(x, y)).ToInt32();
    }
    public static Point Grip(Rectangle bounds, int edge) {
        int x = edge == 1 || edge == 4 || edge == 7 ? bounds.Left + 3 :
                edge == 2 || edge == 5 || edge == 8 ? bounds.Right - 3 : bounds.Left + bounds.Width / 2;
        int y = edge >= 3 && edge <= 5 ? bounds.Top + 3 :
                edge >= 6 ? bounds.Bottom - 3 : bounds.Top + bounds.Height / 2;
        return new Point(x, y);
    }
    public static void StartResize(IntPtr hwnd, int edge, Rectangle bounds) {
        Point p = Grip(bounds, edge);
        SendMessage(hwnd, 0x00A1, new IntPtr(edge + 9), Pack(p.X, p.Y));
    }
    public static void Pointer(IntPtr hwnd, Point screen, bool up) {
        // The window may have moved since button-down. Use its current client origin.
        if (!ScreenToClient(hwnd, ref screen)) throw new InvalidOperationException("ScreenToClient failed.");
        SendMessage(hwnd, up ? 0x0202u : 0x0200u, up ? IntPtr.Zero : new IntPtr(1), Pack(screen.X, screen.Y));
    }
    public static void CancelResize(IntPtr hwnd) {
        SendMessage(hwnd, 0x001F, IntPtr.Zero, IntPtr.Zero);
    }
    public static void DisplayChanged(IntPtr hwnd) {
        SendMessage(hwnd, 0x007E, new IntPtr(32), IntPtr.Zero);
    }
    public static void Escape(IntPtr hwnd) {
        SendMessage(hwnd, 0x0100, new IntPtr(0x1B), IntPtr.Zero);
    }
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    public static IntPtr SetThreadDpi(IntPtr context) {
        try { return SetThreadDpiAwarenessContext(context); }
        catch (EntryPointNotFoundException) { return IntPtr.Zero; }
    }
    public static uint Read(IntPtr hwnd) {
        try { return GetDpiForWindow(hwnd); }
        catch (EntryPointNotFoundException) { return 0; }
    }
}
'@ -ReferencedAssemblies System.Drawing
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Executable).Path)
$instance = [Reflection.BindingFlags]'Instance, Public, NonPublic'
$static = [Reflection.BindingFlags]'Static, Public, NonPublic'
$placement = $assembly.GetType('KimNotes.Windows.Notes.NotePlacement', $true)
$pointerBusy = $assembly.GetType('KimNotes.Windows.Presentation.WindowResize', $true).GetProperty('IsPointerBusy', $static)
if ($Hybrid) {
    $memory = $assembly.GetType('KimNotes.Windows.Presentation.MemoryReclaimer', $true)
    $memory.GetMethod('ConfigureRendering', $static).Invoke($null, @(,[string[]]@('--hybrid-rendering')))
}
$capture = $placement.GetMethod('Capture', $static)
$move = $placement.GetMethod('SetWindowPos', $static)
$profile = Join-Path ([IO.Path]::GetTempPath()) ('KimNotes-placement-' + [Guid]::NewGuid().ToString('N'))
$original = $env:KIMNOTES_DATA_DIR
$env:KIMNOTES_DATA_DIR = $profile
$failures = @()

function New-Component([string]$Name, [object[]]$Arguments = @()) {
    $type = $assembly.GetType($Name, $true)
    return $type.GetConstructors($instance).Where({ $_.GetParameters().Count -eq $Arguments.Count })[0].Invoke($Arguments)
}
function New-Note {
    $note = New-Component 'KimNotes.Windows.Notes.NoteWindow'
    $note.Opacity = 0
    $note.ShowInTaskbar = $false
    $note.ShowActivated = $false
    return $note
}
function Pump($Window) {
    $Window.Dispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::ApplicationIdle)
}
function Wait-ForLayout($Window, [scriptblock]$Condition) {
    $wait = [Diagnostics.Stopwatch]::StartNew()
    do {
        if (& $Condition) { return $true }
        Pump $Window
        Start-Sleep -Milliseconds 10
    } while ($wait.ElapsedMilliseconds -lt 1500)
    return $false
}
function Check([bool]$Condition, [string]$Description) {
    if ($Condition) { Write-Host "PASS $Description" }
    else { Write-Host "FAIL $Description"; $script:failures += $Description }
}
# Run only on a real contiguous, mixed-DPI desktop. No cursor motion or changes
# to the user's display settings. Use both directions: Windows can keep the
# previous scale at a seam even after the dominant monitor has changed.
function Test-DisplaySeam($left, $right) {
    $seam = $left.Right
    $y = [Math]::Max($left.Top, $right.Top) + 44
    $bottom = [Math]::Min($left.Bottom, $right.Bottom)
    if ($right.Left -ne $seam -or $bottom - $y -lt 760 -or [Math]::Min($left.Width, $right.Width) -lt 1100) { return }
    $dpiAt = $placement.GetMethod('DpiAt', $static)
    $scales = foreach ($work in $left, $right) {
        $dpiAt.Invoke($null, @($work.Location, [Windows.Controls.Border]::new())).DpiScaleX
    }
    if ($scales[0] -eq $scales[1]) { return }
    # Move only the top-right toggle over the seam. The note itself stays
    # on the left display, so it cannot mask a focus change by reactivating.
    $note = New-Note
    try {
        $note.Show()
        $hwnd = [Windows.Interop.WindowInteropHelper]::new($note).Handle
        $null = $move.Invoke($null, @($hwnd, [IntPtr]::Zero, ($seam - 880), $y, 0, 0, [uint32]0x15))
        Pump $note
        $null = $move.Invoke($null, @($hwnd, [IntPtr]::Zero, ($seam - 880), $y, 740, 450, [uint32]0x14))
        Pump $note
        $note.GetType().GetMethod('PreviewOpacity', $instance).Invoke($note, @(75))
        Pump $note
        $ear = $note.GetType().GetProperty('ClickThroughEar', $instance).GetValue($note)
        $earHandle = [Windows.Interop.WindowInteropHelper]::new($ear).Handle
        $events = @{ activated = 0 }
        $ear.Add_Activated({ $events.activated++ })
        foreach ($side in 1, 0) {
            $x = $seam - 880 + 280 * $side
            $null = $move.Invoke($null, @($hwnd, [IntPtr]::Zero, $x, $y, 0, 0, [uint32]0x15))
            Pump $note
            $scale = $scales[$side]
            $bounds = [PlacementTestNative]::Bounds($earHandle)
            $ownerBounds = [PlacementTestNative]::Bounds($hwnd)
            Check ($bounds.Width -eq [Math]::Round(38 * $scale) -and $bounds.Height -eq [Math]::Round(26 * $scale) -and
                [Math]::Abs($ownerBounds.Right - $bounds.Right - 9 * $scale) -le 2 -and
                $events.activated -eq 0 -and !$ear.IsActive) 'The translucent toggle follows its own display without taking focus.'
        }
    } finally { $note.Close() }
    function Get-TextDpi($editor, $frame) {
        # Measure the displayed scale, including any temporary layout transform.
        $a = $editor.TranslatePoint([Windows.Point]::new(0, 0), $frame)
        $b = $editor.TranslatePoint([Windows.Point]::new(100, 0), $frame)
        [Math]::Round(($b.X - $a.X) * [Windows.Media.VisualTreeHelper]::GetDpi($frame).PixelsPerInchX / 100)
    }
    $travel = [Math]::Min(1450, [Math]::Min($left.Width, $right.Width) - 24)
    foreach ($direction in 1, -1) {
        $toRight = $direction -eq 1
        $edge = if ($toRight) { 2 } else { 1 }
        $startX = if ($toRight) { $seam - 544 } else { $seam + 24 }
        $otherX = if ($toRight) { $seam + 64 } else { $seam - 920 }
        $note = New-Note
        $copy = $toolbar = $null
        try {
            $note.Show()
            $hwnd = [Windows.Interop.WindowInteropHelper]::new($note).Handle
            $sourceArea = if ($toRight) { $left } else { $right }
            $null = $move.Invoke($null, @($hwnd, [IntPtr]::Zero, $sourceArea.X, $y, 0, 0, [uint32]0x15))
            Pump $note
            $null = $move.Invoke($null, @($hwnd, [IntPtr]::Zero, $startX, $y, 520, 450, [uint32]0x14))
            Pump $note
            $initial = $capture.Invoke($null, @($note, 2))
            $sourceDpi = $initial.Dpi
            $frame = $note.FindName('NoteFrame')
            $editor = $note.FindName('Editor')
            $bodySize = $editor.FontSize
            $line = [Windows.Documents.Paragraph]::new()
            $small = [Windows.Documents.Run]::new('Small')
            $small.FontSize = 10
            $large = [Windows.Documents.Run]::new(' Emphasis')
            $large.FontSize = 36
            $large.FontWeight = [Windows.FontWeights]::Bold
            $line.Inlines.Add($small)
            $line.Inlines.Add($large)
            $editor.Document.Blocks.Add($line)
            Pump $note
            $livePreview = [Windows.SystemParameters]::DragFullWindows
            $grip = [PlacementTestNative]::Grip($initial.Bounds, $edge)
            $grip.X += $travel * $direction
            $expected = $initial.Bounds
            if (!$toRight) { $expected.X -= $travel }
            $expected.Width += $travel
            [PlacementTestNative]::StartResize($hwnd, $edge, $initial.Bounds)
            if ($livePreview) {
                # Move the centre a pixel either side of the seam. Neither
                # the font scale nor the underlying document should toggle.
                $anchor = if ($toRight) { $initial.Bounds.Left } else { $initial.Bounds.Right }
                $halfway = 2 * [Math]::Abs($anchor - $seam) - $initial.Bounds.Width
                foreach ($offset in -2, 2, -1, 1) {
                    $near = [PlacementTestNative]::Grip($initial.Bounds, $edge)
                    $near.X += ($halfway + $offset) * $direction
                    [PlacementTestNative]::Pointer($hwnd, $near, $false)
                    $note.UpdateLayout()
                    Check ((Get-TextDpi $editor $frame) -eq $sourceDpi -and $editor.FontSize -eq $bodySize) `
                        "A small reversal at the seam keeps text at $sourceDpi DPI (offset $offset)."
                }
            }
            [PlacementTestNative]::Pointer($hwnd, $grip, $false)
            if ($livePreview) {
                Check (Wait-ForLayout $note {
                    [Math]::Abs($frame.ActualWidth * $sourceDpi / 96 - $expected.Width) -le 1 -and
                    [PlacementTestNative]::Bounds($hwnd) -eq $initial.Bounds
                }) "The fixed HWND is covered while the preview crosses the DPI boundary ($sourceDpi DPI)."
                $previewDpi = Get-TextDpi $editor $frame
                Check ($previewDpi -ne $sourceDpi -and $small.FontSize -eq 10 -and $large.FontSize -eq 36) `
                    'The preview adapts its text scale before button-up without editing the runs.'
                [PlacementTestNative]::Pointer($hwnd, $near, $false)
                $note.UpdateLayout()
                Check ((Get-TextDpi $editor $frame) -eq $previewDpi) 'Returning to the seam retains the destination scale.'
                [PlacementTestNative]::Pointer($hwnd, $grip, $false)
                $note.UpdateLayout()
            }
            [PlacementTestNative]::Pointer($hwnd, $grip, $true)
            Check (Wait-ForLayout $note {
                !$pointerBusy.GetValue($null) -and [PlacementTestNative]::Bounds($hwnd) -eq $expected
            }) "Releasing across the seam keeps all four preview edges ($expected)."
            $destinationDpi = [PlacementTestNative]::Read($hwnd)
            Check ($destinationDpi -ne $sourceDpi -and
                [Windows.Media.VisualTreeHelper]::GetDpi($frame).PixelsPerInchX -eq $destinationDpi) 'Only the contents switch DPI during a physical resize.'
            Check ((!$livePreview -or $previewDpi -eq $destinationDpi) -and
                (Get-TextDpi $editor $frame) -eq $destinationDpi -and $editor.FontSize -eq $bodySize -and
                $small.FontSize -eq 10 -and $large.FontSize -eq 36 -and $large.FontWeight -eq [Windows.FontWeights]::Bold) `
                "Preview and committed text agree at $destinationDpi DPI and mixed formatting survives."
            $layout = $note.FindName('NoteLayout')
            Check ($layout.LayoutTransform.Value.IsIdentity -and $layout.UseLayoutRounding -and
                $layout.Margin -eq [Windows.Thickness]::new(0)) 'The committed note has no temporary scaling or offsets.'

            $toolWidth = [int][Math]::Max(440.0, 278 * [Math]::Max($scales[0], $scales[1]))
            $null = $move.Invoke($null, @($hwnd, [IntPtr]::Zero, $otherX, $y, $toolWidth, 416, [uint32]0x14))
            Pump $note
            $note.GetType().GetMethod('OpenFormatPanel', $instance).Invoke($note, @($false))
            $popup = $note.GetType().GetField('formatPopup', $instance).GetValue($note)
            $panel = $popup.Child
            $panel.Opacity = 0
            $toolbar = New-Component 'KimNotes.Windows.Capture.FloatingCaptureToolbar' @($null, $false)
            $toolbar.Opacity = 0
            $follow = $toolbar.GetType().GetMethod('Follow', $instance)
            $follow.Invoke($toolbar, @($note, [PlacementTestNative]::Bounds($hwnd)))
            Pump $note
            $null = $move.Invoke($null, @($hwnd, [IntPtr]::Zero, $startX, $y, 0, 0, [uint32]0x15))
            Pump $note
            $follow.Invoke($toolbar, @($note, [PlacementTestNative]::Bounds($hwnd)))
            Check (Wait-ForLayout $note {
                $popup.IsOpen -and $popup.Child -eq $panel -and
                [Windows.Media.VisualTreeHelper]::GetDpi($panel).PixelsPerInchX -eq $sourceDpi
            }) "The attached format panel keeps its controls and follows back to $sourceDpi DPI."
            Check (Wait-ForLayout $note {
                [Windows.Media.VisualTreeHelper]::GetDpi($toolbar).PixelsPerInchX -eq $sourceDpi
            }) "The pinned image toolbar follows back to $sourceDpi DPI."
            $note.GetType().GetMethod('CloseFormatPanel', $instance).Invoke($note, @())
            $toolbar.Close()
            $bounds = [PlacementTestNative]::Bounds($hwnd)
            $x = [int]($seam - [Math]::Floor($bounds.Width / 2) + 3 * $direction)
            $null = $move.Invoke($null, @($hwnd, [IntPtr]::Zero, $x, $y, 0, 0, [uint32]0x15))
            Pump $note
            $saved = $capture.Invoke($null, @($note, 2))
            $copy = New-Note
            $placement.GetMethod('Restore', $static).Invoke($null, @($copy, $saved))
            $copy.Show()
            Pump $copy
            $opened = $capture.Invoke($null, @($copy, 2))
            Check ($saved.Bounds -eq $opened.Bounds -and $saved.Dpi -eq $opened.Dpi) 'Reopen at the seam preserves the saved rectangle and its actual DPI.'

            $null = $move.Invoke($null, @($hwnd, [IntPtr]::Zero, $otherX, $y, 0, 0, [uint32]0x15))
            Pump $note
            $note.GetType().GetMethod('PreviewOpacity', $instance).Invoke($note, @(75))
            Pump $note
            $ear = $note.GetType().GetProperty('ClickThroughEar', $instance).GetValue($note)
            Check ($null -ne $ear -and $ear.IsVisible) 'Translucent note reveals its top-right cat-ear on the secondary display.'
            if ($null -ne $ear) {
                $noteBounds = [PlacementTestNative]::Bounds($hwnd)
                $earBounds = [PlacementTestNative]::Bounds([Windows.Interop.WindowInteropHelper]::new($ear).Handle)
                $earDpi = [Windows.Media.VisualTreeHelper]::GetDpi($ear)
                Check ([Math]::Abs($earBounds.Top - ($noteBounds.Top - [int][Math]::Round(20 * $earDpi.DpiScaleY))) -le 2 -and
                    [Math]::Abs($earBounds.Right - ($noteBounds.Right - [int][Math]::Round(9 * $earDpi.DpiScaleX))) -le 2) `
                    'The sheep toggle aligns cleanly on the top-right edge even on a secondary DPI screen.'
            }
            $note.GetType().GetMethod('PreviewOpacity', $instance).Invoke($note, @(100))
            Pump $note
            Check ($null -eq $note.GetType().GetProperty('ClickThroughEar', $instance).GetValue($note)) `
                'Restoring 100% opacity closes the note cat-ear.'

            # Expand immediately after the first DPI switch, without an extra
            # move that would refresh a stale WPF Left or Top.
            $collapse = $note.GetType().GetMethod('SetCollapsed', $instance)
            $collapse.Invoke($note, @($true, $false))
            Pump $note
            $targetArea = if ($toRight) { $right } else { $left }
            $null = $move.Invoke($null, @($hwnd, [IntPtr]::Zero, $otherX, [int]($targetArea.Bottom - 90), 0, 0, [uint32]0x15))
            Pump $note
            $rolled = [PlacementTestNative]::Bounds($hwnd)
            $collapse.Invoke($note, @($false, $false))
            Pump $note
            $expanded = [PlacementTestNative]::Bounds($hwnd)
            Check ($expanded.X -eq $rolled.X -and $expanded.Height -gt $rolled.Height -and
                $expanded.Bottom -le $targetArea.Bottom + 1) 'Expanding at the bottom after a DPI change stays on the target monitor.'
        } finally {
            if ($toolbar -and $toolbar.IsVisible) { $toolbar.Close() }
            if ($copy) { $copy.Close() }
            $note.Close()
        }
    }
}
try {
    $app = [Windows.Application]::new()
    $app.ShutdownMode = [Windows.ShutdownMode]::OnExplicitShutdown
    $assembly.GetType('KimNotes.utils.InitConfig').GetMethod('InitSettings', $static).Invoke($null, @())
    $restoreBounds = $placement.GetMethod('RestoreBounds', $static)
    $workArea = [Drawing.Rectangle]::new(0, 0, 2880, 1800)
    $initial = [Drawing.Rectangle]::new(40, 50, 278, 330)
    $scaled = $restoreBounds.Invoke($null, @($initial, $workArea, 96, 192))
    Check ($scaled -eq [Drawing.Rectangle]::new(40, 50, 556, 660)) 'A 100% note reopens at the same logical size on a 200% display.'
    Check ($restoreBounds.Invoke($null, @($scaled, $workArea, 192, 192)) -eq $scaled -and
        $restoreBounds.Invoke($null, @($scaled, $workArea, 192, 96)) -eq $initial -and
        $restoreBounds.Invoke($null, @($initial, $workArea, 0, 192)) -eq $initial) 'Restoring is reversible, does not compound, and retains legacy pixel bounds.'
    $leftScreen = [Drawing.Rectangle]::new(-1600, 0, 1600, 900)
    $custom = [Drawing.Rectangle]::new(-500, 720, 600, 420)
    Check ($restoreBounds.Invoke($null, @($custom, $leftScreen, 144, 192)) -eq
        [Drawing.Rectangle]::new(-800, 340, 800, 560)) 'A custom size scales and stays inside a negative-coordinate working area.'
    $canSpan = $placement.GetMethod('CanRestoreAcrossScreens', $static)
    $saved = New-Component 'KimNotes.utils.NoteMetadata'
    $saved.Dpi = 144
    $rightScreen = [Drawing.Rectangle]::new(0, 0, 1920, 1040)
    $horizontal = [Drawing.Rectangle[]]@($leftScreen, $rightScreen)
    foreach ($x in -209,-207) {
        $saved.Bounds = [Drawing.Rectangle]::new($x, 140, 417, 495)
        $saved.Monitor = if ($x -eq -209) { 'left' } else { 'right' }
        Check ($canSpan.Invoke($null, @($saved, $saved.Monitor, 144, $horizontal))) "Preserve a note straddling the seam at x=$x."
    }
    Check (!$canSpan.Invoke($null, @($saved, 'right', 192, $horizontal)) -and
        !$canSpan.Invoke($null, @($saved, 'changed', 144, $horizontal)) -and
        !$canSpan.Invoke($null, @($saved, 'right', 144, [Drawing.Rectangle[]]@($rightScreen)))) 'Changed DPI, monitor or disconnection falls back to single-screen placement.'
    $offsetLeft = [Drawing.Rectangle]::new(-1600, 141, 1600, 900)
    $taskbarLeft = [Drawing.Rectangle]::new(-1600, 0, 1599, 900)
    foreach ($other in $offsetLeft,$taskbarLeft,$rightScreen) {
        $gap = [Drawing.Rectangle[]]@($rightScreen,$other)
        Check (!$canSpan.Invoke($null, @($saved, 'right', 144, $gap))) 'Do not hide content in a one-pixel gap or double-count mirrored work areas.'
    }
    $upper = [Drawing.Rectangle]::new(-1600, -900, 3520, 900)
    $saved.Bounds = [Drawing.Rectangle]::new(-150, -110, 417, 495)
    Check ($canSpan.Invoke($null, @($saved, 'right', 144, [Drawing.Rectangle[]]@($upper,$leftScreen,$rightScreen)))) 'A note can cover three work areas, including one above the primary.'
    $saved.Monitor = $null
    Check (!$canSpan.Invoke($null, @($saved, 'right', 144, [Drawing.Rectangle[]]@($upper,$leftScreen,$rightScreen)))) 'Missing monitor metadata keeps the legacy fallback.'
    # The new visual may still carry the previous screen's DPI before its HWND exists.
    $applyNewSize = $placement.GetMethod('ApplyNewSize', $static)
    $capped = foreach ($scale in 1.0, 2.0) {
        $pending = New-Note
        try {
            [Windows.Media.VisualTreeHelper]::SetRootDpi($pending, [Windows.DpiScale]::new($scale,$scale))
            $null = $applyNewSize.Invoke($null, @($pending, [Windows.Size]::new(32000,32000)))
            [Windows.Size]::new($pending.Width,$pending.Height)
        } finally { $pending.Close() }
    }
    Check ($capped.Count -eq 2 -and $capped[0] -eq $capped[1] -and $capped[0].Width -lt 32000) 'Reusing a size limits it by the destination screen, independent of the unattached visual DPI.'
    # Compare the tiled shadow against the original full-size effect at physical
    # pixel boundaries. No screen capture or changes to the display DPI.
    $shadowType = $assembly.GetType('KimNotes.Windows.Notes.NoteShadow', $true)
    $tilesType = $shadowType.GetNestedType('Tiles', [Reflection.BindingFlags]::NonPublic)
    foreach ($scale in 1.0, 1.25, 1.5, 2.0) {
        $scaleDpi = [Windows.DpiScale]::new($scale, $scale)
        $tiles = $tilesType.GetMethod('Get', $static).Invoke($null, @($scaleDpi, [double]11))
        Check ([object]::ReferenceEquals($tiles, $tilesType.GetMethod('Get', $static).Invoke($null, @($scaleDpi, [double]11)))) "Reuse shadow at scale $scale."
        $pad = [Math]::Ceiling(22 * $scale)
        foreach ($side in 184, 325) {
            $w = [int]($side * $scale + 2 * $pad)
            $h = $w + 57
            $card = [Windows.Rect]::new($pad / $scale, $pad / $scale, ($w - 2 * $pad) / $scale, ($h - 2 * $pad) / $scale)
            $mask = [Windows.Media.ContainerVisual]::new()
            $mask.Clip = [Windows.Media.CombinedGeometry]::new('Exclude',
                [Windows.Media.RectangleGeometry]::new([Windows.Rect]::new(0,0,$w/$scale,$h/$scale)),
                [Windows.Media.RectangleGeometry]::new($card,11,11))
            $sample = [Windows.Media.DrawingVisual]::new()
            $sample.Effect = $shadowType.GetMethod('CreateEffect',$static).Invoke($null,@())
            $card.Inflate(-1, -1)
            $dc = $sample.RenderOpen()
            $dc.DrawRoundedRectangle([Windows.Media.Brushes]::Black,$null,$card,10,10)
            $dc.Close()
            $null = $mask.Children.Add($sample)
            $format = [Windows.Media.PixelFormats]::Pbgra32
            $old = [Windows.Media.Imaging.RenderTargetBitmap]::new($w,$h,96*$scale,96*$scale,$format)
            $old.Render($mask)
            $view = [Windows.Media.DrawingVisual]::new()
            [Windows.Media.RenderOptions]::SetBitmapScalingMode($view,'NearestNeighbor')
            $dc = $view.RenderOpen()
            $tilesType.GetMethod('Draw',$instance).Invoke($tiles,@($dc,$w,$h))
            $dc.Close()
            $new = [Windows.Media.Imaging.RenderTargetBitmap]::new($w,$h,96,96,$format)
            $new.Render($view)
            $expectedPixels = [byte[]]::new($w*$h*4)
            $actualPixels = [byte[]]::new($expectedPixels.Length)
            $old.CopyPixels($expectedPixels,$w*4,0)
            $new.CopyPixels($actualPixels,$w*4,0)
            $delta = [PlacementTestNative]::ShadowDifference($actualPixels,$expectedPixels,$w,$h)
            Check ($delta -le 2) "Shadow $w x $h at scale $scale keeps a clear center and soft edges (max alpha delta $delta)."
        }
    }
    $activationNote = New-Note
    try {
        $hwnd = [Windows.Interop.WindowInteropHelper]::new($activationNote).EnsureHandle()
        $null = [PlacementTestNative]::HitTest($hwnd, 0, 0)
        Check (!$activationNote.IsVisible) 'An early native hit test does not require an attached note visual.'
        $activationNote.Show()
        Pump $activationNote
        $edgePoint = $activationNote.PointToScreen([Windows.Point]::new(1, 80))
        Check ([PlacementTestNative]::HitTest($hwnd, $edgePoint.X, $edgePoint.Y) -eq 10) `
            'The same note can still be resized from the left edge once visible.'
        $title = $activationNote.FindName('TitleChrome')
        $titleLayer = $activationNote.FindName('TitleLayer')
        $pinButton = $activationNote.FindName('PinButton')
        $titleRule = $activationNote.FindName('TitleRule')
        $tools = $activationNote.FindName('ToolsChrome')
        $editor = $activationNote.FindName('Editor')
        $body = $activationNote.Content
        $before = $editor.TranslatePoint([Windows.Point]::new(0, 0), $body)
        $height = $editor.ActualHeight
        $motion = [Windows.SystemParameters]::ClientAreaAnimation
        Check (-not $activationNote.IsActive -and $title.Visibility -eq 'Hidden' -and $tools.Visibility -eq 'Hidden') `
            'A note shown without activation starts with both bars hidden.'

        # Deliver the same WPF window message as a click without changing the system foreground window.
        [PlacementTestNative]::SendActivation($hwnd, $true)
        Check ($activationNote.IsActive -and $title.Visibility -eq 'Visible' -and $titleRule.Visibility -eq 'Visible' -and
            $tools.Visibility -eq 'Visible') `
            'Click activation makes the title and toolbar available immediately.'
        $pinOrigin = $pinButton.TranslatePoint([Windows.Point]::new(0, 0), $body)
        Check ($titleLayer.HasAnimatedProperties -eq $motion) 'The title fade respects the system animation setting.'

        $visible = Wait-ForLayout $activationNote {
            $title.Visibility -eq 'Visible' -and $titleLayer.Opacity -eq 1 -and -not $titleLayer.HasAnimatedProperties
        }
        Check ($visible -and $pinButton.TranslatePoint([Windows.Point]::new(0, 0), $body) -eq $pinOrigin) `
            'Title controls stay under the pointer from activation through the end of the fade.'
        [PlacementTestNative]::SendActivation($hwnd, $false)
        Check (-not $activationNote.IsActive -and -not $title.IsHitTestVisible -and $tools.Visibility -eq 'Hidden') `
            'Deactivation immediately removes the toolbar and the title hit targets.'
        if ($motion) {
            Check ($title.Visibility -eq 'Visible' -and $titleLayer.HasAnimatedProperties) `
                'The deactivating title remains visible only for its fade.'
        } else {
            Check ($title.Visibility -eq 'Hidden') 'With animation disabled the title hides immediately.'
        }
        $hidden = Wait-ForLayout $activationNote { $title.Visibility -eq 'Hidden' -and $titleRule.Visibility -eq 'Hidden' }
        Check ($hidden) 'The title and divider are hidden once deactivation settles.'
        Check ($editor.TranslatePoint([Windows.Point]::new(0, 0), $body) -eq $before -and $editor.ActualHeight -eq $height) `
            'Focus changes keep the note editor in the same position and size.'

        $hover = [Windows.Input.MouseEventArgs]::new([Windows.Input.Mouse]::PrimaryDevice, [Environment]::TickCount)
        $hover.RoutedEvent = [Windows.UIElement]::MouseEnterEvent
        if ($Hybrid) { $memory.GetMethod('Park', $static).Invoke($null, @()) }
        $activationNote.RaiseEvent($hover)
        Check ($title.Visibility -eq 'Hidden' -and $tools.Visibility -eq 'Hidden') `
            'Hovering an inactive note leaves both bars hidden.'
        if ($Hybrid) {
            Start-Sleep -Milliseconds 160
            Pump $activationNote
            Check ([Windows.Media.RenderOptions]::ProcessRenderMode -eq 'SoftwareOnly') `
                'Hover before a title drag does not start a graphics device.'
            $wheel = [Windows.Input.MouseWheelEventArgs]::new([Windows.Input.Mouse]::PrimaryDevice, [Environment]::TickCount, 120)
            $wheel.RoutedEvent = [Windows.UIElement]::PreviewMouseWheelEvent
            $activationNote.RaiseEvent($wheel)
            Check ([Windows.Media.RenderOptions]::ProcessRenderMode -eq 'Default') 'Scrolling still wakes the renderer.'
        }

        [PlacementTestNative]::SendActivation($hwnd, $true)
        [PlacementTestNative]::SendActivation($hwnd, $false)
        [PlacementTestNative]::SendActivation($hwnd, $true)
        $visible = Wait-ForLayout $activationNote {
            $title.Visibility -eq 'Visible' -and $titleLayer.Opacity -eq 1 -and -not $titleLayer.HasAnimatedProperties
        }
        Check ($visible -and $activationNote.IsActive -and $title.IsHitTestVisible -and $tools.Visibility -eq 'Visible') `
            'Rapid reactivation leaves the title and toolbar visible after the transitions.'

        [PlacementTestNative]::SendActivation($hwnd, $false)
        $activationNote.Width = $activationNote.MinWidth
        $hidden = Wait-ForLayout $activationNote { $title.Visibility -eq 'Hidden' }
        Check ($hidden -and $tools.Visibility -eq 'Collapsed') 'Narrowing an inactive note keeps the toolbar collapsed.'
        [PlacementTestNative]::SendActivation($hwnd, $true)
        Check ($title.Visibility -eq 'Visible' -and $tools.Visibility -eq 'Collapsed') `
            'Click activation shows the title and still collapses the toolbar on a narrow note.'
    } finally { $activationNote.Close() }

    if (![Windows.SystemParameters]::HighContrast) {
        $note = New-Note
        try {
            $note.Opacity = 0.001
            $note.Show()
            Pump $note
            $hwnd = [Windows.Interop.WindowInteropHelper]::new($note).Handle
            $shadow = [PlacementTestNative]::GetWindow($hwnd, 2)
            $style = [PlacementTestNative]::GetWindowLong($shadow, -20)
            Check ([PlacementTestNative]::FramesNote($shadow, $hwnd) -and
                ($style -band 0x080800A0) -eq 0x080800A0) 'The soft shadow sits behind the note without taking clicks or focus.'
            $bounds = $capture.Invoke($null, @($note, 2)).Bounds
            $halo = $note.Content.GetType().GetProperty('Shadow', $instance).GetValue($note.Content)
            $movePair = $shadowType.GetMethod('TryMoveTogether', $instance)
            foreach ($pin in $true, $false, $true) {
                $note.Topmost = $pin
                Pump $note
                Check ([PlacementTestNative]::FramesNote($shadow, $hwnd) -and
                    [bool]([PlacementTestNative]::GetWindowLong($hwnd, -20) -band 8) -eq $pin -and
                    [bool]([PlacementTestNative]::GetWindowLong($shadow, -20) -band 8) -eq $pin -and
                    $capture.Invoke($null, @($note, 2)).Bounds -eq $bounds) "Shadow stays adjacent without changing bounds on pin=$pin."
                foreach ($offset in 1, 60, -30, 0) {
                    $target = [Drawing.Rectangle]::new($bounds.X + $offset, $bounds.Y - $offset, $bounds.Width, $bounds.Height)
                    $moved = $movePair.Invoke($halo, @($hwnd, $target.X, $target.Y))
                    Check ($moved -and [PlacementTestNative]::FramesNote($shadow, $hwnd) -and
                        $capture.Invoke($null, @($note, 2)).Bounds -eq $target) `
                        "Title movement keeps the pinned state and shadow aligned at offset $offset on pin=$pin."
                }
            }
            foreach ($edge in 1, 6) {
                $bounds = $capture.Invoke($null, @($note, 2)).Bounds
                $cursor = [PlacementTestNative]::Grip($bounds, $edge)
                $cursor.Offset(-20, 20)
                [PlacementTestNative]::StartResize($hwnd, $edge, $bounds)
                [PlacementTestNative]::Pointer($hwnd, $cursor, $false)
                Check (![PlacementTestNative]::IsWindowVisible($shadow)) "Edge $edge leaves no shadow at the previous size."
                [PlacementTestNative]::Pointer($hwnd, $cursor, $true)
                Check (Wait-ForLayout $note { [PlacementTestNative]::FramesNote($shadow, $hwnd) }) `
                    "Edge $edge restores the shadow at the final bounds."
            }
            $note.Hide()
            Pump $note
            Check (![PlacementTestNative]::IsWindowVisible($shadow)) 'Hiding a note for edge docking hides its shadow.'
            Check (!$movePair.Invoke($halo, @($hwnd, 0, 0))) 'A hidden shadow skips grouped movement.'
            $note.Show()
            Check (Wait-ForLayout $note { [PlacementTestNative]::FramesNote($shadow, $hwnd) }) 'Revealing the note restores its shadow.'
        } finally { $note.Close() }
        Check (![PlacementTestNative]::IsWindow($shadow)) 'Closing the note releases its shadow.'
    }

    function Test-CardResize([Windows.Window]$note) {
        # Keep the transparent fixture on a real monitor. Send messages only to its
        # HWND without moving the system cursor or activating a desktop window.
        Write-Host "Checking resize: $($note.GetType().Name)"
        $note.Opacity = 0
        $note.ShowInTaskbar = $false
        $note.ShowActivated = $false
        $note.WindowStartupLocation = 'CenterScreen'
        $note.Show()
        Pump $note
        $hwnd = [Windows.Interop.WindowInteropHelper]::new($note).Handle
        $bounds = $capture.Invoke($null, @($note, 2)).Bounds
        $frame = $note.Content
        $hostVisual = [Windows.Media.VisualTreeHelper]::GetParent($frame)
        $renderTarget = [Windows.Interop.HwndSource]::FromHwnd($hwnd).CompositionTarget
        $originalMode = $renderTarget.RenderMode
        if ($note.GetType().Name -eq 'NoteWindow') {
            # Simulate Windows relocating the auxiliary HWND when a display
            # goes away. The owner has not moved, so there is no LocationChanged.
            $opacity = $note.GetType().GetMethod('PreviewOpacity', $instance)
            $opacity.Invoke($note, @(75))
            Pump $note
            $ear = $note.GetType().GetProperty('ClickThroughEar', $instance).GetValue($note)
            $earHandle = [Windows.Interop.WindowInteropHelper]::new($ear).Handle
            $earBounds = [PlacementTestNative]::Bounds($earHandle)
            $cache = $ear.GetType().GetField('displays', $instance)
            $previous = $cache.GetValue($ear)
            $null = $move.Invoke($null, @($earHandle, [IntPtr]::Zero, ($earBounds.X - 60), $earBounds.Y, 0, 0, [uint32]0x15))
            Check ([PlacementTestNative]::Bounds($earHandle) -ne $earBounds) 'The auxiliary window moved independently.'
            [PlacementTestNative]::DisplayChanged($earHandle)
            Pump $note
            Check ([PlacementTestNative]::Bounds($earHandle) -eq $earBounds -and !$ear.IsActive -and
                $null -ne $cache.GetValue($ear) -and ![object]::ReferenceEquals($previous, $cache.GetValue($ear))) `
                'A display change refreshes the work area and reattaches the toggle without taking focus.'
            $opacity.Invoke($note, @(100))
            Pump $note
        }
        if ($note.GetType().Name -eq 'WorkSummaryWindow') {
            Check ($originalMode -eq 'SoftwareOnly') 'Summary uses its own software target.'
        } elseif (!$Software) {
            Check ($originalMode -eq 'Default') 'Ordinary cards start with default rendering.'
        }
        $dpi = [Windows.Media.VisualTreeHelper]::GetDpi($frame)
        if ($note.SizeToContent -ne 'Manual') {
            $area = [Windows.Forms.Screen]::FromHandle($hwnd).WorkingArea
            $null = $move.Invoke($null, @($hwnd, [IntPtr]::Zero, [int]($area.Left + ($area.Width - $bounds.Width) / 2),
                [int]($area.Top + ($area.Height - $bounds.Height) / 2), 0, 0, [uint32]0x15))
            Pump $note
            $bounds = $capture.Invoke($null, @($note, 2)).Bounds
            [PlacementTestNative]::StartResize($hwnd, 1, $bounds)
            [PlacementTestNative]::Pointer($hwnd, [Drawing.Point]::new($bounds.Left - 10, $bounds.Top + 30), $false)
            Pump $note
            [PlacementTestNative]::Escape($hwnd)
            Pump $note
            Check ($note.SizeToContent -eq 'Height' -and $capture.Invoke($null, @($note, 2)).Bounds -eq $bounds) 'Cancelling a reminder resize preserves automatic height.'
        }
        function Get-Previews {
            foreach ($item in [Windows.PresentationSource]::CurrentSources) {
                if ($item -isnot [Windows.Interop.HwndSource] -or $item.IsDisposed) { continue }
                $rect = [PlacementTestNative]::PreviewBounds($item.Handle)
                if (!$rect.IsEmpty) {
                    if ($item.CompositionTarget.RenderMode -ne 'SoftwareOnly') { throw 'Hardware preview target' }
                    $rect
                }
            }
        }
        $editorHost = $note.FindName('EditorHost')
        function Test-ResizeEnd($expected, $description) {
            Pump $note
            Check ($capture.Invoke($null, @($note, 2)).Bounds -eq $expected -and
                [PlacementTestNative]::GetCapture() -ne $hwnd -and $note.Opacity -eq 0 -and
                $frame.Margin -eq [Windows.Thickness]::new(0) -and $hostVisual.Opacity -eq 1 -and
                (Wait-ForLayout $note { @(Get-Previews).Count -eq 0 }) -and
                (!$editorHost -or ($editorHost.VerticalAlignment -eq 'Stretch' -and
                    $editorHost.ReadLocalValue([Windows.FrameworkElement]::VerticalAlignmentProperty) -eq [Windows.DependencyProperty]::UnsetValue)) -and
                -not $pointerBusy.GetValue($null) -and
                $renderTarget.RenderMode -eq $originalMode) $description
        }
        $livePreview = [Windows.SystemParameters]::DragFullWindows
        foreach ($edge in 1..8) {
            $grip = [PlacementTestNative]::Grip($bounds, $edge)
            Check ([PlacementTestNative]::HitTest($hwnd, $grip.X, $grip.Y) -eq $edge + 9) "Edge $edge exposes the expected grip."
            [PlacementTestNative]::StartResize($hwnd, $edge, $bounds)
            Check ([PlacementTestNative]::GetCapture() -eq $hwnd) "Edge $edge captures the pointer."
            foreach ($step in 1, 7, 16, 5) {
                $expected = [Drawing.Rectangle]::FromLTRB(
                    $bounds.Left - $step * [int]($edge -in 1, 4, 7), $bounds.Top - $step * [int]($edge -in 3, 4, 5),
                    $bounds.Right + $step * [int]($edge -in 2, 5, 8), $bounds.Bottom + $step * [int]($edge -in 6, 7, 8))
                $cursor = [PlacementTestNative]::Grip($expected, $edge)
                [PlacementTestNative]::Pointer($hwnd, $cursor, $false)
                $laidOut = Wait-ForLayout $note {
                    [Math]::Abs($frame.ActualWidth * $dpi.DpiScaleX - $expected.Width) -lt 0.1 -and
                    [Math]::Abs($frame.ActualHeight * $dpi.DpiScaleY - $expected.Height) -lt 0.1
                }
                $native = $capture.Invoke($null, @($note, 2)).Bounds
                $expectedNative = if ($livePreview) { $bounds } else { $expected }
                $previews = @(Get-Previews)
                $covered = !$livePreview -or ($previews.Count -eq 1 -and $previews[0].Contains($expected))
                Check ($note.Opacity -eq 0 -and $laidOut -and $covered -and $native -eq $expectedNative -and
                    $pointerBusy.GetValue($null) -and $renderTarget.RenderMode -eq $originalMode) `
                    "Edge $edge step $step updates the layout without resizing the native window during live preview."
                if ($livePreview -and $step -eq 1 -and $edge -in 1,2,3,6 -and $note.GetType().Name -eq 'NoteWindow') {
                    Check ($editorHost.ActualHeight -lt $frame.ActualHeight / 2) 'A short note does not repaint an empty editor across the whole preview.'
                    # A single moving edge may use spare space, but not allocate a screen-sized layer.
                    $layer = $previews[0]
                    $horizontal = $edge -in 1,2
                    $cross = if ($horizontal) { $bounds.Height } else { $bounds.Width }
                    $span = if ($horizontal) { $bounds.Width } else { $bounds.Height }
                    $reserve = if ($horizontal) { $layer.Width - $span } else { $layer.Height - $span }
                    Check ($reserve -le 1152 -and ($reserve -le 384 -or 4 * $layer.Width * $layer.Height -le 3MB)) `
                        "Edge $edge keeps extra preallocation within the small-window budget."
                    $desktop = [Windows.Forms.SystemInformation]::VirtualScreen
                    if (4 * ($span + 768) * $cross -le 3MB -and $desktop.Contains($bounds)) {
                        $room = switch ($edge) {
                            1 { $bounds.Left - $desktop.Left }
                            2 { $desktop.Right - $bounds.Right }
                            3 { $bounds.Top - $desktop.Top }
                            6 { $desktop.Bottom - $bounds.Bottom }
                        }
                        Check ($reserve -ge [Math]::Min(768, $room)) "Edge $edge covers a long first drag without replacing its layer."
                    }
                }
                if ($Hybrid -and $edge -eq 1 -and $step -eq 7 -and $note.GetType().Name -eq 'NoteWindow') {
                    $mode = [Windows.Media.RenderOptions]::ProcessRenderMode
                    $memory.GetMethod('CheckLater', $static).Invoke($null, @(1))
                    Start-Sleep -Milliseconds 20
                    Pump $note
                    Check ([Windows.Media.RenderOptions]::ProcessRenderMode -eq $mode) 'Idle timer cannot switch renderer during native capture.'
                }
            }
            [PlacementTestNative]::Pointer($hwnd, $cursor, $true)
            if ($livePreview) {
                Check ($pointerBusy.GetValue($null)) "Edge $edge protects the final handover after release."
            }
            Test-ResizeEnd $expected "Edge $edge commits the final size and restores the original visual on release."
            $bounds = $expected
        }
        # Exercise opposite grips without waiting for the first paint.
        foreach ($edge in 1, 8) {
            foreach ($finish in 'cancel', 'escape', 'display change', 'capture loss', 'release') {
                $next = [Drawing.Rectangle]::FromLTRB($bounds.Left - 8 * [int]($edge -eq 1), $bounds.Top,
                    $bounds.Right + 8 * [int]($edge -eq 8), $bounds.Bottom + 8 * [int]($edge -eq 8))
                $cursor = [PlacementTestNative]::Grip($next, $edge)
                [PlacementTestNative]::StartResize($hwnd, $edge, $bounds)
                [PlacementTestNative]::Pointer($hwnd, $cursor, $false)
                switch ($finish) {
                    'cancel' { [PlacementTestNative]::CancelResize($hwnd) }
                    'escape' { [PlacementTestNative]::Escape($hwnd) }
                    'display change' { [PlacementTestNative]::DisplayChanged($hwnd) }
                    'capture loss' {
                        Check ([PlacementTestNative]::GetCapture() -eq $hwnd -and [PlacementTestNative]::ReleaseCapture()) `
                            "Edge $edge loses mouse capture."
                    }
                    'release' { [PlacementTestNative]::Pointer($hwnd, $cursor, $true); $bounds = $next }
                }
                Test-ResizeEnd $bounds "Edge $edge short drag ends correctly on $finish."
            }
        }
        $screen = [Windows.Forms.Screen]::FromHandle($hwnd)
        $area = $screen.WorkingArea
        if ($note.GetType().Name -eq 'NoteWindow' -and $livePreview) {
            $roomX = $bounds.Left - $area.Left
            $roomY = $bounds.Top - $area.Top
            foreach ($finish in 'escape','capture loss','cancel','burst') {
                [PlacementTestNative]::StartResize($hwnd, 4, $bounds)
                foreach ($step in 8, 400, 832) {
                    if ($step -gt [Math]::Max($roomX, $roomY)) { break }
                    $expected = [Drawing.Rectangle]::FromLTRB($bounds.Left - [Math]::Min($roomX, $step),
                        $bounds.Top - [Math]::Min($roomY, $step), $bounds.Right, $bounds.Bottom)
                    $cursor = [PlacementTestNative]::Grip($expected, 4)
                    [PlacementTestNative]::Pointer($hwnd, $cursor, $false)
                    Check (@(Get-Previews).Count -le 2) "At most two preview HWNDs during handover at $step px."
                    if ($finish -eq 'cancel') {
                        # A layout pass without pumping Rendering must already follow the pointer.
                        $note.UpdateLayout()
                        Check ([Math]::Abs($frame.ActualWidth * $dpi.DpiScaleX - $expected.Width) -lt 0.1 -and
                            [Math]::Abs($frame.ActualHeight * $dpi.DpiScaleY - $expected.Height) -lt 0.1 -and
                            [PlacementTestNative]::Bounds($hwnd) -eq $bounds) "Preview follows the first layout at $step px."
                        if ($step -eq 400) {
                            $back = [Drawing.Rectangle]::FromLTRB($bounds.Left - [Math]::Min($roomX, 64),
                                $bounds.Top - [Math]::Min($roomY, 64), $bounds.Right, $bounds.Bottom)
                            [PlacementTestNative]::Pointer($hwnd, [PlacementTestNative]::Grip($back, 4), $false)
                            $note.UpdateLayout()
                            Check ([Math]::Abs($frame.ActualWidth * $dpi.DpiScaleX - $back.Width) -lt 0.1 -and
                                [Math]::Abs($frame.ActualHeight * $dpi.DpiScaleY - $back.Height) -lt 0.1) `
                                'Reversing during expansion updates the layout before either surface is retired.'
                            [PlacementTestNative]::Pointer($hwnd, $cursor, $false)
                        }
                    }
                    if ($finish -in 'escape','capture loss' -and $step -gt 8) { break }
                    if ($finish -eq 'burst' -and $step -lt 832 -and [Math]::Max($roomX,$roomY) -ge 832) { continue }
                    $ready = Wait-ForLayout $note {
                        [Math]::Abs($frame.ActualWidth * $dpi.DpiScaleX - $expected.Width) -lt 0.1 -and
                        [Math]::Abs($frame.ActualHeight * $dpi.DpiScaleY - $expected.Height) -lt 0.1 -and
                        $hostVisual.Opacity -eq 0 -and @(Get-Previews).Count -eq 1
                    }
                    $previews = @(Get-Previews)
                    Check ($ready -and $previews.Count -eq 1 -and $previews[0].Contains($expected) -and
                        $previews[0].Right -eq $bounds.Right -and $previews[0].Bottom -eq $bounds.Bottom -and
                        $previews[0].Width -le $expected.Width + 384 -and $previews[0].Height -le $expected.Height + 384 -and
                        $capture.Invoke($null, @($note, 2)).Bounds -eq $bounds) "Bounded preview at $step px keeps both fixed edges."
                }
                switch ($finish) {
                    'escape' { [PlacementTestNative]::Escape($hwnd) }
                    'capture loss' { $null = [PlacementTestNative]::ReleaseCapture() }
                    'cancel' { [PlacementTestNative]::CancelResize($hwnd) }
                    'burst' { [PlacementTestNative]::Pointer($hwnd, $cursor, $true) }
                }
                if ($finish -eq 'burst') {
                    Test-ResizeEnd $expected 'Rapid resize commits the most recent pointer sample.'
                    $null = $move.Invoke($null, @($hwnd, [IntPtr]::Zero, $bounds.X, $bounds.Y, $bounds.Width, $bounds.Height, [uint32]0x14))
                    Pump $note
                } else { Test-ResizeEnd $bounds "Expanded preview restores the original note after $finish." }
            }
            # SetWindowPos can synchronously reset the preview before Finish returns.
            # Hide on the first committed move, then check that a new drag still works.
            $expected = [Drawing.Rectangle]::FromLTRB($bounds.Left + 12, $bounds.Top, $bounds.Right, $bounds.Bottom)
            $cursor = [PlacementTestNative]::Grip($expected, 1)
            [PlacementTestNative]::StartResize($hwnd, 1, $bounds)
            [PlacementTestNative]::Pointer($hwnd, $cursor, $false)
            $hideOnMove = [EventHandler]{
                param($sender, $eventArgs)
                Check ($sender.Content.Margin -eq [Windows.Thickness]::new(0)) 'Native placement sees no temporary drag margins.'
                $sender.Hide()
            }
            $note.add_LocationChanged($hideOnMove)
            try {
                [PlacementTestNative]::Pointer($hwnd, $cursor, $true)
                Check (!$note.IsVisible) 'A nested visibility change interrupts the final window placement.'
            } finally { $note.remove_LocationChanged($hideOnMove) }
            $note.Show()
            Test-ResizeEnd $expected 'Interrupted release restores the host and leaves no preview or capture.'
            $null = $move.Invoke($null, @($hwnd, [IntPtr]::Zero, $bounds.X, $bounds.Y, $bounds.Width, $bounds.Height, [uint32]0x14))
            Pump $note
        }
        foreach ($edge in 1, 2, 3, 6) {
            $cursor = [PlacementTestNative]::Grip($bounds, $edge)
            $expected = $bounds
            switch ($edge) {
                1 { $cursor.X = $screen.Bounds.Left; $expected.X = $area.Left; $expected.Width = $bounds.Right - $area.Left }
                2 { $cursor.X = $screen.Bounds.Right - 1; $expected.Width = $area.Right - $bounds.Left }
                3 { $cursor.Y = $screen.Bounds.Top; $expected.Y = $area.Top; $expected.Height = $bounds.Bottom - $area.Top }
                6 { $cursor.Y = $screen.Bounds.Bottom - 1; $expected.Height = $area.Bottom - $bounds.Top }
            }
            if ($expected.Height -gt $note.MaxHeight * $dpi.DpiScaleY) {
                $expected.Height = [Math]::Floor($note.MaxHeight * $dpi.DpiScaleY)
                if ($edge -eq 3) { $expected.Y = $bounds.Bottom - $expected.Height }
            }
            [PlacementTestNative]::StartResize($hwnd, $edge, $bounds)
            [PlacementTestNative]::Pointer($hwnd, $cursor, $false)
            Check (Wait-ForLayout $note {
                [Math]::Abs($frame.ActualWidth * $dpi.DpiScaleX - $expected.Width) -lt 0.1 -and
                [Math]::Abs($frame.ActualHeight * $dpi.DpiScaleY - $expected.Height) -lt 0.1
            }) "Edge $edge already fits the working area while the mouse is held."
            [PlacementTestNative]::Pointer($hwnd, $cursor, $true)
            Test-ResizeEnd $expected "Edge $edge stops at the working area without stretching the opposite edge."
            $null = $move.Invoke($null, @($hwnd, [IntPtr]::Zero, $bounds.X, $bounds.Y, $bounds.Width, $bounds.Height, [uint32]0x14))
            Pump $note
        }
        $cursor = [Drawing.Point]::new($bounds.Right - 2, $bounds.Bottom - 2)
        [PlacementTestNative]::StartResize($hwnd, 4, $bounds)
        [PlacementTestNative]::Pointer($hwnd, $cursor, $false)
        [PlacementTestNative]::Pointer($hwnd, $cursor, $true)
        $expected = [Drawing.Rectangle]::FromLTRB($bounds.Right - [Math]::Ceiling($note.MinWidth * $dpi.DpiScaleX),
            $bounds.Bottom - [Math]::Ceiling($note.MinHeight * $dpi.DpiScaleY), $bounds.Right, $bounds.Bottom)
        Test-ResizeEnd $expected 'The top-left grip respects both minimum dimensions and keeps the opposite corner fixed.'
    }

    # Exercise a real layered pin on the test desktop without taking focus or
    # changing the clipboard. Check the HWND during a burst, not just at rest.
    $image = [Windows.Media.Imaging.BitmapSource]::Create(160, 120, 96, 96,
        [Windows.Media.PixelFormats]::Bgr32, $null, [byte[]]::new(160 * 120 * 4), 640)
    $pinWindow = New-Component 'KimNotes.Windows.Capture.PinnedImageWindow' @($image, $true, $false, $null)
    try {
        $pinWindow.Opacity = 0
        $pinWindow.ShowActivated = $pinWindow.Topmost = $false
        $viewer = $pinWindow.GetType()
        $hostRect = [Drawing.Rectangle]::new(180, 180, 160, 120)
        $viewer.GetMethod('PrepareHost', $instance).Invoke($pinWindow, @($hostRect))
        $viewer.GetMethod('ResizeFor', $instance).Invoke($pinWindow, @($hostRect.Location, $null, $false))
        $pinWindow.Show()
        Pump $pinWindow
        $handle = [Windows.Interop.WindowInteropHelper]::new($pinWindow).Handle
        $before = [PlacementTestNative]::Bounds($handle)
        $pivot = [Drawing.Point]::new($before.Left + 80, $before.Top + 60)
        $layer = $viewer.GetField('zoomSurface', $instance)
        $panel = $viewer.GetField('imagePanel', $instance).GetValue($pinWindow)
        $playing = $viewer.GetField('animatingZoom', $instance)
        [PlacementTestNative]::Wheel($handle, $pivot, 120)
        Check ($playing.GetValue($pinWindow) -and [PlacementTestNative]::Bounds($handle) -eq $before) 'The first wheel tick schedules zoom without moving the owner.'
        Check (Wait-ForLayout $pinWindow { $null -ne $layer.GetValue($pinWindow) }) 'The first rendered frame creates the preview.'
        $firstLayer = $layer.GetValue($pinWindow)
        Check ($null -ne $firstLayer -and [PlacementTestNative]::Bounds($handle) -eq $before -and
            [PlacementTestNative]::Bounds($firstLayer.Handle).Width -lt 320) 'The first zoom frame keeps the owner fixed and the preview bounded.'
        [PlacementTestNative]::Wheel($firstLayer.Handle, $pivot, 840)
        Check (Wait-ForLayout $pinWindow { $firstLayer.IsDisposed -and $panel.Opacity -eq 0 }) 'Growth retires the previous surface after painting its replacement.'
        $nextLayer = $layer.GetValue($pinWindow)
        Check ($null -ne $nextLayer -and [PlacementTestNative]::Bounds($handle) -eq $before) 'Crossing the reserve during a burst never moves the original pixels.'
        Check (Wait-ForLayout $pinWindow { $null -eq $layer.GetValue($pinWindow) -and $panel.Opacity -eq 1 }) 'The owner repaints and releases the zoom preview.'
        Check ($nextLayer.IsDisposed -and [PlacementTestNative]::Bounds($handle).Width -eq [Math]::Round(160 * [Math]::Pow(1.1,8))) 'The enlarged pin consumes each wheel step exactly once across the handover.'
        [PlacementTestNative]::Wheel($handle, $pivot, -960)
        Check (Wait-ForLayout $pinWindow { $null -eq $layer.GetValue($pinWindow) -and [PlacementTestNative]::Bounds($handle) -eq $before }) 'Reverse scrolling restores the exact starting rectangle.'
        [PlacementTestNative]::Wheel($handle, $pivot, -120)
        Check (Wait-ForLayout $pinWindow { $null -ne $layer.GetValue($pinWindow) }) 'The shrinking preview is active before closing.'
        $pending = $layer.GetValue($pinWindow)
    } finally { $pinWindow.Close() }
    Check ($pending.IsDisposed -and !$playing.GetValue($pinWindow)) 'Closing a zooming pin releases the preview and frame callbacks.'

    $cloud = New-Component 'KimNotes.utils.CloudSync' @($null, $false, $null)
    $reception = New-Component 'KimNotes.FileTransferReception' @($cloud, $null)
    $session = New-Component 'KimNotes.Windows.Transfer.TransferSession' @($reception, $null)
    $summarySession = $null
    try {
        $workspace = New-Component 'KimNotes.Windows.Notes.NoteWorkspace'
        $summarySession = New-Component 'KimNotes.Windows.Summary.WorkSummarySession' @($workspace, $null, $null)
        $save = [Func[Collections.Generic.Dictionary[string,string],string]]{ return $null }
        $repeat = [Enum]::ToObject($assembly.GetType('KimNotes.utils.RepeatRule', $true), 0)
        $todo = New-Component 'KimNotes.utils.TodoItem'
        $todo.Text = 'Resize test'
        $cards = @(
            New-Note
            New-Component 'KimNotes.Windows.Notes.NoteCatalogWindow' @(,$workspace)
            New-Component 'KimNotes.Windows.Summary.WorkSummaryWindow' @(,$summarySession)
            New-Component 'KimNotes.Windows.Settings.SettingsWindow' @($save, $cloud, $null)
            New-Component 'KimNotes.Windows.Settings.AccountWindow' @(,$cloud)
            New-Component 'KimNotes.Windows.Todos.TodoWindow' @(,$null)
            New-Component 'KimNotes.Windows.Todos.TodoEditor' @('Example', $null, $repeat, $false, $false)
            New-Component 'KimNotes.Windows.Transfer.TransferWindow' @($session, [Func[string]]{ return '' })
            New-Component 'KimNotes.Windows.Todos.TodoReminderService+ReminderWindow' @($todo, [Action[int]]{})
        )
        foreach ($card in $cards) {
            try { Test-CardResize $card } finally { $card.Close() }
        }
    } finally {
        if ($summarySession) { $summarySession.Dispose() }
        $session.Dispose()
        $reception.Dispose()
        $cloud.Dispose()
    }

    foreach ($leftDisplay in [Windows.Forms.Screen]::AllScreens) {
        foreach ($rightDisplay in [Windows.Forms.Screen]::AllScreens) {
            Test-DisplaySeam $leftDisplay.WorkingArea $rightDisplay.WorkingArea
        }
    }
    foreach ($screen in [Windows.Forms.Screen]::AllScreens) {
        $note = New-Note
        $reopened = $null
        try {
            $note.Show()
            $hwnd = [Windows.Interop.WindowInteropHelper]::new($note).Handle
            $area = $screen.WorkingArea
            $null = $move.Invoke($null, @($hwnd, [IntPtr]::Zero, [int]($area.Left + 39), [int]($area.Top + 53), 523, 507, [uint32]0x14))
            Pump $note
            $normal = $capture.Invoke($null, @($note, 2))
            $nativeDpi = [PlacementTestNative]::Read($hwnd)
            if ($nativeDpi) {
                Check ($normal.Dpi -eq $nativeDpi) "Saved DPI matches the native window on $($screen.DeviceName) ($nativeDpi DPI)."
            }
            $adjacent = [Windows.Forms.Screen]::AllScreens | Where-Object {
                $_.Bounds.Right -le $area.Left -and $_.Bounds.Top -lt $normal.Bounds.Bottom -and
                $_.Bounds.Bottom -gt $normal.Bounds.Top
            } | Sort-Object { $_.Bounds.Right } -Descending | Select-Object -First 1
            if ($adjacent -and [Windows.SystemParameters]::DragFullWindows) {
                $frame = $note.FindName('NoteFrame')
                $scale = [Windows.Media.VisualTreeHelper]::GetDpi($frame).DpiScaleX
                [PlacementTestNative]::StartResize($hwnd, 1, $normal.Bounds)
                foreach ($x in ($area.Left + 10), ($adjacent.Bounds.Right - 80)) {
                    $expected = [Drawing.Rectangle]::FromLTRB($x, $normal.Bounds.Top, $normal.Bounds.Right, $normal.Bounds.Bottom)
                    $cursor = [PlacementTestNative]::Grip($expected, 1)
                    [PlacementTestNative]::Pointer($hwnd, $cursor, $false)
                    Check (Wait-ForLayout $note { [Math]::Abs($frame.ActualWidth * $scale - $expected.Width) -lt 0.1 }) `
                        "Dragging across monitors lays out the full width at x=$x."
                }
                [PlacementTestNative]::Pointer($hwnd, $cursor, $true)
                Pump $note
                Check ($capture.Invoke($null, @($note, 2)).Bounds -eq $expected) 'Cross-monitor release preserves the fixed right edge.'
                $null = $move.Invoke($null, @($hwnd, [IntPtr]::Zero, $normal.Bounds.X, $normal.Bounds.Y,
                    $normal.Bounds.Width, $normal.Bounds.Height, [uint32]0x14))
                Pump $note
            }
            $note.WindowState = [Windows.WindowState]::Minimized
            Pump $note
            $minimized = $capture.Invoke($null, @($note, 2))
            Check ($minimized.Bounds -eq $normal.Bounds -and $minimized.Dpi -eq $normal.Dpi -and $minimized.Monitor -eq $normal.Monitor) `
                "Minimizing keeps $($normal.Bounds) on $($screen.DeviceName) at $($normal.Dpi) DPI (saved $($minimized.Bounds))."
            $note.Close()
            $reopened = New-Note
            $placement.GetMethod('Restore', $static).Invoke($null, @($reopened, $minimized))
            $reopened.Show()
            Pump $reopened
            $opened = $capture.Invoke($null, @($reopened, 2))
            Check ($opened.Bounds -eq $normal.Bounds) "Reopening uses the same screen pixels and working area (opened $($opened.Bounds))."
        } finally {
            if ($note.IsVisible) { $note.Close() }
            if ($reopened -and $reopened.IsVisible) { $reopened.Close() }
        }
    }
    $workspace = New-Component 'KimNotes.Windows.Notes.NoteWorkspace'
    $config = $assembly.GetType('KimNotes.utils.InitConfig')
    $config.GetMethod('SetConfigValue',$static).Invoke($null,@('showInTaskbar','False'))
    $noteType = $assembly.GetType('KimNotes.Windows.Notes.NoteWindow')
    $hidden = [Windows.Style]::new($noteType)
    $hidden.Setters.Add([Windows.Setter]::new([Windows.Window]::ShowActivatedProperty,$false))
    $hidden.Setters.Add([Windows.Setter]::new([Windows.Window]::OpacityProperty,0.0))
    $app.Resources[$noteType] = $hidden
    $new = $workspace.GetType().GetMethod('New',$instance)
    $open = $workspace.GetType().GetProperty('OpenNotes',$instance)
    function Add-FromCard($source) {
        $button = $source.FindName('NewButton')
        $button.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent,$button))
        Pump $source
        @($open.GetValue($workspace))[-1]
    }
    function Has-Size($card,$width,$height) {
        [Math]::Abs($card.ActualWidth - $width) -lt 1 -and [Math]::Abs($card.ActualHeight - $height) -lt 1
    }
    try {
        $a = $new.Invoke($workspace,@($null,$null))
        Pump $a
        $defaultSize = $a.RenderSize
        $initialBounds = $capture.Invoke($null, @($a, 0)).Bounds
        $config.GetMethod('SetConfigValue',$static).Invoke($null,@('editorFontSize','custom:36'))
        $workspace.GetType().GetMethod('UpdateDefaultTheme',$instance).Invoke($workspace,@())
        Pump $a
        Check ($a.FindName('Editor').FontSize -eq 36 -and $a.RenderSize -eq $defaultSize -and
            $capture.Invoke($null, @($a, 0)).Bounds -eq $initialBounds) 'Saving a new body size keeps the window and its physical bounds unchanged.'
        $oldContext = [PlacementTestNative]::SetThreadDpi([IntPtr]::new(-1))
        if ($oldContext -ne [IntPtr]::Zero) {
            try {
                $callbackBounds = $capture.Invoke($null, @($a, 0)).Bounds
                $callbackNote = $new.Invoke($workspace,@($null,$null))
            } finally { $null = [PlacementTestNative]::SetThreadDpi($oldContext) }
            Pump $callbackNote
            Check ($callbackBounds -eq $initialBounds -and $capture.Invoke($null, @($callbackNote, 0)).Bounds.Size -eq $initialBounds.Size) `
                'A DPI-unaware callback cannot shrink saved bounds or initialize a miniature note.'
            $callbackNote.Close()
        }
        $config.GetMethod('SetConfigValue',$static).Invoke($null,@('editorFontSize','14'))
        $a.Width = 344
        $a.Height = 204
        Pump $a
        $b = Add-FromCard $a
        Check (Has-Size $b $defaultSize.Width $defaultSize.Height) 'Older settings keep the usual size until the preference is enabled.'
        $b.Close()
        $enable = [Collections.Generic.Dictionary[string,string]]::new()
        $enable['reuseNoteSize'] = 'True'
        $workspace.GetType().GetMethod('IncludeCurrentSize',$instance).Invoke($workspace,@($enable))
        $config.GetMethod('SetConfigValues',$static).Invoke($null,@($enable))
        $tray = $new.Invoke($workspace,@($null,$null))
        Pump $tray
        Check (Has-Size $tray 344 204) 'Enabling reuse after resizing also applies to the tray.'
        $tray.Width = 310
        $tray.Height = 250
        Pump $tray
        $a.Topmost = $true
        $b = Add-FromCard $a
        Check ((Has-Size $b 344 204) -and !$b.Topmost -and !$b.FilePath) 'Plus uses the invoking card size without copying pin or content.'
        $b.Width = 222
        $b.Height = 154
        Pump $b
        $c = Add-FromCard $b
        Check ((Has-Size $c 222 154) -and (Has-Size $a 344 204)) 'Resizing the next card updates only subsequent notes.'
        $c.Width = 326
        $c.Height = 238
        Pump $c
        foreach ($card in $c,$a,$tray,$b) { $card.Close() }
        $config.GetMethod('InitSettings',$static).Invoke($null,@())
        $workspace = New-Component 'KimNotes.Windows.Notes.NoteWorkspace'
        $workspace.GetType().GetMethod('Restore',$instance).Invoke($workspace,@())
        $restored = @($open.GetValue($workspace))[-1]
        Pump $restored
        Check (Has-Size $restored 326 238) 'Restart with no open files remembers the last resize regardless of close order.'
        $config.GetMethod('SetConfigValue',$static).Invoke($null,@('reuseNoteSize','False'))
        $standard = Add-FromCard $restored
        Check ((Has-Size $standard $defaultSize.Width $defaultSize.Height) -and (Has-Size $restored 326 238)) 'Turning reuse off restores the default for new notes only.'
    } finally {
        foreach ($card in @($open.GetValue($workspace))) { $card.Close() }
        $app.Resources.Remove($noteType)
    }
    $catalog = New-Component 'KimNotes.Windows.Notes.NoteCatalogWindow' @(,$workspace)
    try {
        $catalog.Opacity = 0
        $catalog.ShowInTaskbar = $false
        $catalog.ShowActivated = $false
        $catalog.Show()
        $catalog.WindowState = [Windows.WindowState]::Minimized
        Pump $catalog
        $field = $workspace.GetType().GetField('catalog', $instance)
        $field.SetValue($workspace, $catalog)
        $workspace.GetType().GetMethod('ShowCatalog', $instance).Invoke($workspace, @())
        Pump $catalog
        Check ($catalog.WindowState -eq [Windows.WindowState]::Normal -and $field.GetValue($workspace) -eq $catalog) `
            'Opening the minimized catalog restores the same window.'
    } finally { $catalog.Close() }
} finally { $env:KIMNOTES_DATA_DIR = $original }
if ($failures.Count) { throw "$($failures.Count) placement checks failed." }
