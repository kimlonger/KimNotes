using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using KimNotes.Windows.Notes;
using PixelPoint = System.Drawing.Point;
using PixelRect = System.Drawing.Rectangle;
using Screen = System.Windows.Forms.Screen;
using NativeRect = KimNotes.Windows.Notes.NotePlacement.NativeRect;

namespace KimNotes.Windows.Presentation
{
    // Resizing a layered HWND on every pointer sample blocks input even when
    // its origin stays fixed. Lay out all edges on the preview and commit the
    // native bounds once on release. This also keeps the opposite edges still.
    internal sealed class WindowResize
    {
        private const int NonClientDown = 0x00A1, NonClientDoubleClick = 0x00A3;
        private const int MouseMove = 0x0200, LeftButtonUp = 0x0202, CaptureChanged = 0x0215, LeftButton = 1;
        private const int CancelMode = 0x001F, DisplayChange = 0x007E, KeyDown = 0x0100, Escape = 0x1B;
        // WM_NCHITTEST codes returned by NoteWindowChrome.
        private const int Left = 10, Right = 11, Top = 12, TopLeft = 13, TopRight = 14;
        private const int Bottom = 15, BottomLeft = 16, BottomRight = 17;
        private const int Popup = unchecked((int)0x80000000);
        private const int Transparent = 0x20, ToolWindow = 0x80, NoActivate = 0x08000000;
        private const uint KeepFocus = 0x0014, KeepBounds = 0x0001 | 0x0002, ShowOnly = KeepFocus | 0x0040 | KeepBounds;

        [DllImport("user32.dll")] private static extern IntPtr SetCapture(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr GetCapture();
        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref PixelPoint point);

        // SetCapture on a border bypasses WPF mouse capture. After button-up
        // the preview still has to cover the owner until it repaints.
        [ThreadStatic] private static int previews;
        internal static bool IsPointerBusy => GetCapture() != IntPtr.Zero || previews != 0;

        private readonly Window window;
        private readonly FrameworkElement frame;
        private readonly Action<bool> resizing;
        private readonly HwndSource source;
        private HwndSource surface, outgoing;
        private UIElement host;
        private FrameworkElement fittedEditor;
        private DrawingVisual visual;
        private VisualBrush brush;
        private NativeRect start, target;
        private PixelPoint pressed;
        private Screen monitor;
        private Screen[] displays;
        private Screen measuredDisplay;
        private DpiScale displayDpi, previewDpi;
        private ScaleTransform contentScale;
        private bool left, top, right, bottom;
        private int minWidth, minHeight, maxWidth, maxHeight;
        private SizeToContent sizing;
        private Thickness margin;
        private PixelRect surfaceBounds, desktopBounds;
        private Rect previewContent, outgoingContent;
        private Vector outgoingOffset;
        private DpiScale dpi;
        private double opacity;
        private bool dragging, previewOnMove, pendingPaint;
        private int frames, guardFrame;
        private long previewReadyAt, nextDrawAt;
        private TimeSpan lastRenderTime = TimeSpan.MinValue;

        internal WindowResize(Window window, HwndSource source, FrameworkElement frame, Action<bool> resizing)
        {
            this.window = window;
            this.frame = frame;
            this.resizing = resizing;
            this.source = source;
            source.AddHook(OnMessage);
            window.IsVisibleChanged += (sender, args) => { if (!window.IsVisible) Reset(); };
            window.StateChanged += (sender, args) => { if (window.WindowState != WindowState.Normal) Reset(); };
            window.Deactivated += (sender, args) => { if (dragging) Finish(false); };
            window.Closed += (sender, args) =>
            {
                if (!source.IsDisposed) source.RemoveHook(OnMessage);
                Reset();
            };
        }

        private static PixelPoint Coordinates(IntPtr value) =>
            new PixelPoint(unchecked((short)value.ToInt64()), unchecked((short)(value.ToInt64() >> 16)));

        private IntPtr OnMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // Take only border drags, before DefWindowProc starts the system
            // sizing loop (which also previews vertical Snap at screen edges).
            if (message == NonClientDown || message == NonClientDoubleClick)
            {
                int edge = wParam.ToInt32();
                if (edge >= Left && edge <= BottomRight)
                    handled = dragging || Begin(hwnd, edge, Coordinates(lParam));
            }
            else if (dragging && (message == LeftButtonUp || (message == MouseMove && (wParam.ToInt64() & LeftButton) != 0)))
            {
                handled = true;
                var point = Coordinates(lParam);
                if (ClientToScreen(hwnd, ref point)) Move(point, message == LeftButtonUp);
                if (message == LeftButtonUp) Finish(true);
            }
            else if (message == DisplayChange && (dragging || surface != null))
            {
                // The captured desktop rectangle can now refer to a removed
                // display. Release it without moving the owner back there.
                bool restoreSizing = dragging && window.SizeToContent != sizing;
                Reset();
                if (restoreSizing) window.SizeToContent = sizing;
            }
            else if (dragging && (message == CaptureChanged || message == CancelMode ||
                (message == KeyDown && wParam.ToInt32() == Escape)))
            {
                handled = message == KeyDown;
                Finish(false);
            }
            return IntPtr.Zero;
        }

        private bool Begin(IntPtr hwnd, int edge, PixelPoint point)
        {
            if (surface != null) Reset();
            if (!window.IsVisible || window.WindowState != WindowState.Normal ||
                window.ResizeMode is ResizeMode.NoResize or ResizeMode.CanMinimize ||
                !NotePlacement.GetWindowRect(hwnd, out start)) return false;
            SetCapture(hwnd);
            if (GetCapture() != hwnd) return false;

            dragging = true;
            pressed = point;
            monitor = Screen.FromPoint(point);
            displays = Screen.AllScreens;
            measuredDisplay = null;
            target = start;
            left = edge == Left || edge == TopLeft || edge == BottomLeft;
            right = edge == Right || edge == TopRight || edge == BottomRight;
            top = edge == Top || edge == TopLeft || edge == TopRight;
            bottom = edge == Bottom || edge == BottomLeft || edge == BottomRight;
            dpi = previewDpi = VisualTreeHelper.GetDpi(window);
            minWidth = Math.Max(1, (int)Math.Ceiling(window.MinWidth * dpi.DpiScaleX));
            minHeight = Math.Max(1, (int)Math.Ceiling(window.MinHeight * dpi.DpiScaleY));
            maxWidth = MaxPixels(window.MaxWidth, dpi.DpiScaleX, minWidth);
            maxHeight = MaxPixels(window.MaxHeight, dpi.DpiScaleY, minHeight);
            sizing = window.SizeToContent;
            margin = frame.Margin;
            previewOnMove = SystemParameters.DragFullWindows;
            return true;
        }

        private static int Limit(int value, int min, int max) => Math.Max(min, Math.Min(max, value));

        private static int MaxPixels(double size, double scale, int min) =>
            Math.Max(min, (int)Math.Min(int.MaxValue / 2, size * scale));

        private void Move(PixelPoint point, bool releasing)
        {
            if (!monitor.Bounds.Contains(point)) monitor = Screen.FromPoint(point);
            var work = monitor.WorkingArea;
            int dx = point.X - pressed.X, dy = point.Y - pressed.Y;
            // Keep the original grip offset inside the hot zone, but never let
            // that offset pull the moving edge past the current work area.
            var next = start;
            if (left) next.Left = Limit(start.Left + dx,
                Math.Max(start.Right - maxWidth, Math.Min(start.Left, work.Left)), start.Right - minWidth);
            if (right) next.Right = Limit(start.Right + dx,
                start.Left + minWidth, Math.Min(start.Left + maxWidth, Math.Max(start.Right, work.Right)));
            if (top) next.Top = Limit(start.Top + dy,
                Math.Max(start.Bottom - maxHeight, Math.Min(start.Top, work.Top)), start.Bottom - minHeight);
            if (bottom) next.Bottom = Limit(start.Bottom + dy,
                start.Top + minHeight, Math.Min(start.Top + maxHeight, Math.Max(start.Bottom, work.Bottom)));
            RespectDisplayMinimum(ref next);
            if (next.Left == target.Left && next.Top == target.Top &&
                next.Right == target.Right && next.Bottom == target.Bottom) return;
            resizing?.Invoke(true);
            // A reminder sizes to its text until the user actually drags a border.
            if (window.SizeToContent != SizeToContent.Manual) window.SizeToContent = SizeToContent.Manual;
            target = next;
            // A click or release without a drag needs no extra drawing surface.
            if (previewOnMove && !releasing)
            {
                previewOnMove = false;
                BeginPreview();
            }
            if (surface == null) SetBounds(target);
            else if (!releasing) Layout();
        }

        // The frame uses the starting DPI until release. Account for a larger
        // minimum at the destination now so the fixed edge stays in place.
        private void RespectDisplayMinimum(ref NativeRect next)
        {
            if (displays.Length < 2) return;
            var rect = PixelRect.FromLTRB(next.Left, next.Top, next.Right, next.Bottom);
            Screen destination = null;
            long largest = 0, second = 0;
            foreach (var display in displays)
            {
                var part = PixelRect.Intersect(display.Bounds, rect);
                long area = (long)part.Width * part.Height;
                // Equal coverage keeps the current HWND DPI.
                if (area == largest) destination = null;
                if (area <= largest) { second = Math.Max(second, area); continue; }
                second = largest;
                largest = area;
                destination = display;
            }
            if (destination == null) return;
            if (measuredDisplay != destination)
            {
                measuredDisplay = destination;
                displayDpi = NotePlacement.DpiAt(destination.Bounds.Location, window);
            }
            // Keep the last preview scale when the two largest visible areas
            // differ by at most 2%. The minimum size still changes immediately.
            if (largest - second > largest / 50) previewDpi = displayDpi;
            if (displayDpi.DpiScaleX <= dpi.DpiScaleX && displayDpi.DpiScaleY <= dpi.DpiScaleY) return;
            var work = destination.WorkingArea;
            Grow(ref next.Left, ref next.Right, (int)Math.Ceiling(window.MinWidth * displayDpi.DpiScaleX),
                left, right, work.Left, work.Right);
            Grow(ref next.Top, ref next.Bottom, (int)Math.Ceiling(window.MinHeight * displayDpi.DpiScaleY),
                top, bottom, work.Top, work.Bottom);
        }

        private static void Grow(ref int first, ref int last, int minimum, bool moveFirst, bool moveLast,
            int workStart, int workEnd)
        {
            if (last - first >= minimum) return;
            if (moveFirst) first = last - minimum;
            else
            {
                // A horizontal drag can increase the required height, and
                // vice versa. Keep the untouched axis within the work area.
                if (!moveLast && first >= workStart && first < workEnd)
                    first = Math.Max(workStart, Math.Min(first, workEnd - minimum));
                last = first + minimum;
            }
        }

        private void BeginPreview()
        {
            host = VisualTreeHelper.GetParent(frame) as UIElement;
            if (host == null) return;
            previews++;
            opacity = host.Opacity;
            // The captured pointer cannot click the unused paper. Avoid
            // rasterizing the editor's transparent hit area across millions
            // of blank pixels. Long documents still get the full viewport.
            if (window is NoteWindow note && note.EditorHost.VerticalAlignment == VerticalAlignment.Stretch &&
                note.EditorHost.ReadLocalValue(FrameworkElement.VerticalAlignmentProperty) == DependencyProperty.UnsetValue)
            {
                fittedEditor = note.EditorHost;
                fittedEditor.VerticalAlignment = VerticalAlignment.Top;
            }
            desktopBounds = PixelRect.Union(System.Windows.Forms.SystemInformation.VirtualScreen,
                PixelRect.FromLTRB(start.Left, start.Top, start.Right, start.Bottom));
            if (!(window is NoteWindow))
                brush = new VisualBrush(frame)
                {
                    AutoLayoutContent = false, ViewboxUnits = BrushMappingMode.Absolute
                };
            frame.SizeChanged += Paint;
            ExtendPreview();
        }

        // Work in physical pixels. Cover a jump in one step and start the
        // handover slightly early, without moving a visible layered HWND.
        private int Reserve(int distance)
        {
            const int step = 384, lead = 48, maxSteps = 3;
            int reach = Math.Max(0, distance) + lead;
            if (reach > maxSteps * step) reach += step / 2;
            int required = (reach + step - 1) / step * step;
            // Longer drags outpace a single reserve while software windows are
            // being handed over. Grow in pairs beyond the initial three steps.
            if (required > maxSteps * step && (required / step) % 2 == 0) required += step;

            // A narrow note can cover a long, single-edge drag with one HWND.
            // Only preallocate extra steps when the whole 32-bit surface fits
            // in 3 MiB. Corners and larger windows grow only as needed.
            const int pixelBudget = 3 * 1024 * 1024 / 4;
            bool horizontal = left || right;
            if (distance <= 0 || required >= maxSteps * step || (horizontal && (top || bottom))) return required;
            int width = start.Right - start.Left, height = start.Bottom - start.Top;
            int span = horizontal ? width : height;
            int cross = horizontal ? height : width;
            int spareSteps = (pixelBudget / Math.Max(1, cross) - span) / step;
            return Math.Max(required, Math.Min(maxSteps, spareSteps) * step);
        }

        private void ExtendPreview()
        {
            var next = PixelRect.FromLTRB(
                left ? Math.Max(desktopBounds.Left, start.Left - Reserve(start.Left - target.Left)) : Math.Min(start.Left, target.Left),
                top ? Math.Max(desktopBounds.Top, start.Top - Reserve(start.Top - target.Top)) : Math.Min(start.Top, target.Top),
                right ? Math.Min(desktopBounds.Right, start.Right + Reserve(target.Right - start.Right)) : Math.Max(start.Right, target.Right),
                bottom ? Math.Min(desktopBounds.Bottom, start.Bottom + Reserve(target.Bottom - start.Bottom)) : Math.Max(start.Bottom, target.Bottom));
            if (surface != null)
            {
                if (surfaceBounds.Contains(next)) return;
                next = PixelRect.Union(surfaceBounds, next);
            }

            // The old surface stays stationary underneath the new one. Express
            // both in the new surface's coordinates, even across a DPI boundary.
            outgoing = surface;
            if (outgoing != null)
            {
                outgoingOffset = new Vector((next.X - surfaceBounds.X) / dpi.DpiScaleX,
                    (next.Y - surfaceBounds.Y) / dpi.DpiScaleY);
                outgoingContent = previewContent;
                outgoingContent.Offset(-outgoingOffset.X, -outgoingOffset.Y);
            }
            surface = null;
            surfaceBounds = next;
            try
            {
                surface = new HwndSource(new HwndSourceParameters("KimNotes Resize", next.Width, next.Height)
                {
                    WindowStyle = Popup, ParentWindow = source.Handle, PositionX = next.Left, PositionY = next.Top,
                    ExtendedWindowStyle = Transparent | ToolWindow | NoActivate, UsesPerPixelOpacity = true
                });
                // Only the temporary surface changes size while tracking the pointer.
                surface.CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
                surface.DpiChanged += (sender, args) => args.Handled = true;
                var scale = surface.CompositionTarget.TransformFromDevice;
                visual = new DrawingVisual
                {
                    Opacity = window.Opacity,
                    Transform = new ScaleTransform(scale.M11 * dpi.DpiScaleX, scale.M22 * dpi.DpiScaleY)
                };
                Paint(null, null);
                nextDrawAt = 0; // Allow the first layout at the new size immediately.
                surface.RootVisual = visual;
                if (!NotePlacement.SetWindowPos(surface.Handle, IntPtr.Zero, 0, 0, 0, 0, ShowOnly))
                {
                    EndPreview();
                    return;
                }
            }
            catch (Win32Exception error)
            {
                EndPreview();
                Program.LogError(error);
                return;
            }
            WaitForPaint();
        }

        private void Paint(object sender, SizeChangedEventArgs args)
        {
            // When two very large software layers overlap, queuing every draw
            // can starve the latest size. Keep layout live and replay the most
            // recent one on Rendering, before releasing the previous layer.
            const int largeLayerPixels = 2_400_000, pixelsPerMillisecond = 69_000;
            long pixels = (long)surfaceBounds.Width * surfaceBounds.Height;
            long now = Stopwatch.GetTimestamp();
            if (args != null && frames > 0 && pixels > largeLayerPixels && now < nextDrawAt && host.Opacity == 0)
            {
                pendingPaint = true;
                return;
            }
            pendingPaint = false;
            nextDrawAt = now + Stopwatch.Frequency * Math.Min(128, pixels / pixelsPerMillisecond) / 1000;
            var size = frame.RenderSize;
            var origin = new Point((left ? start.Right : target.Left) - surfaceBounds.Left,
                (top ? start.Bottom : target.Top) - surfaceBounds.Top);
            origin.X = origin.X / dpi.DpiScaleX - (left ? size.Width : 0);
            origin.Y = origin.Y / dpi.DpiScaleY - (top ? size.Height : 0);
            previewContent = new Rect(origin, size);
            using (var drawing = visual.RenderOpen()) DrawFrame(drawing, origin, size);

            // Redraw the fallback only on reversal. Otherwise its old, wider
            // edge could stick out behind the new frame until we retire it.
            if (outgoing?.RootVisual is DrawingVisual previous && !previewContent.Contains(outgoingContent))
            {
                outgoingContent = previewContent;
                using var fallback = previous.RenderOpen();
                fallback.PushTransform(new TranslateTransform(outgoingOffset.X, outgoingOffset.Y));
                fallback.DrawDrawing(visual.Drawing);
                fallback.Pop();
            }
        }

        private void DrawFrame(DrawingContext drawing, Point origin, Size size)
        {
            if (brush != null)
            {
                brush.Viewbox = new Rect(size);
                drawing.DrawRectangle(brush, null, new Rect(origin, size));
                return;
            }

            // Software VisualBrush composites the glyphs against an intermediate
            // transparent surface. Replay the laid-out note directly on its paper
            // so text coverage stays the same when the preview is removed.
            drawing.PushTransform(new TranslateTransform(origin.X, origin.Y));
            DrawNote(drawing, (NoteWindow)window, frame);
            drawing.Pop();
        }

        private static void DrawNote(DrawingContext drawing, NoteWindow note, Visual node)
        {
            int pushed = 0;
            if (node != note.NoteFrame)
            {
                double alpha = VisualTreeHelper.GetOpacity(node);
                if (alpha == 0) return;
                var offset = VisualTreeHelper.GetOffset(node);
                if (offset.X != 0 || offset.Y != 0)
                {
                    drawing.PushTransform(new TranslateTransform(offset.X, offset.Y));
                    pushed++;
                }
                var transform = VisualTreeHelper.GetTransform(node);
                if (transform != null) { drawing.PushTransform(transform); pushed++; }
                if (alpha != 1) { drawing.PushOpacity(alpha); pushed++; }
                var mask = VisualTreeHelper.GetOpacityMask(node);
                if (mask != null) { drawing.PushOpacityMask(mask); pushed++; }
                var clip = VisualTreeHelper.GetClip(node);
                if (clip != null) { drawing.PushClip(clip); pushed++; }
            }

            var horizontal = VisualTreeHelper.GetXSnappingGuidelines(node);
            var vertical = VisualTreeHelper.GetYSnappingGuidelines(node);
            if (horizontal != null || vertical != null)
            {
                var guides = new GuidelineSet();
                if (horizontal != null) guides.GuidelinesX = horizontal;
                if (vertical != null) guides.GuidelinesY = vertical;
                drawing.PushGuidelineSet(guides);
                pushed++;
            }

            // Keep blending the toolbar and glyphs local to their own bounds.
            if (node is FrameworkElement element &&
                (node == note.ToolsChrome || node == note.ToolbarButtons || node == note.ToolbarDivider ||
                 node == note.TitleLayer || node == note.TitleChrome || node == note.Editor ||
                 node is System.Windows.Controls.Primitives.ButtonBase))
            {
                drawing.PushClip(new RectangleGeometry(new Rect(element.RenderSize)));
                pushed++;
            }
            var content = VisualTreeHelper.GetDrawing(node);
            if (content != null) drawing.DrawDrawing(content);
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
                if (VisualTreeHelper.GetChild(node, i) is Visual child) DrawNote(drawing, note, child);
            while (pushed-- > 0) drawing.Pop();
        }

        private void Layout()
        {
            // Wait only to allocate another surface, never to follow the pointer.
            // A burst can outrun the reserve. Fill what fits and keep the full
            // target for the next handover or an immediate button-up.
            if (frames == 0) ExtendPreview();
            if (surface == null) { SetBounds(target); return; }
            var bounds = PixelRect.FromLTRB(target.Left, target.Top, target.Right, target.Bottom);
            bounds.Intersect(surfaceBounds);
            if (bounds.IsEmpty) return;
            UpdateNotePreviewDpi();
            // Only invalidate layout. WPF coalesces pointer samples before the next frame.
            frame.Margin = new Thickness(
                margin.Left + (bounds.Left - start.Left) / dpi.DpiScaleX,
                margin.Top + (bounds.Top - start.Top) / dpi.DpiScaleY,
                margin.Right + (start.Right - bounds.Right) / dpi.DpiScaleX,
                margin.Bottom + (start.Bottom - bounds.Bottom) / dpi.DpiScaleY);
        }

        private void UpdateNotePreviewDpi()
        {
            if (measuredDisplay == null || !(window is NoteWindow note)) return;
            double x = previewDpi.DpiScaleX / dpi.DpiScaleX;
            double y = previewDpi.DpiScaleY / dpi.DpiScaleY;
            if (x == 1 && y == 1) { ResetNotePreviewDpi(); return; }
            if (contentScale != null && contentScale.ScaleX == x && contentScale.ScaleY == y) return;

            // The owner keeps its original DPI until button-up. Reflow live
            // text at the destination width, without mutating the document.
            var layout = note.NoteLayout;
            layout.UseLayoutRounding = false;
            // Round the border and header in destination pixels. Rounding the
            // grid at the source DPI can shift glyph baselines on button-up.
            var border = note.NoteFrame.BorderThickness;
            double dx = Math.Round(border.Left * previewDpi.DpiScaleX) - Math.Round(border.Left * dpi.DpiScaleX);
            double dy = Math.Round(border.Top * previewDpi.DpiScaleY) - Math.Round(border.Top * dpi.DpiScaleY);
            double title = note.TitleRow.Height.Value * previewDpi.DpiScaleY;
            dy += Math.Round(title, MidpointRounding.AwayFromZero) - title;
            dx /= dpi.DpiScaleX;
            dy /= dpi.DpiScaleY;
            layout.Margin = new Thickness(dx, dy, dx, dy);
            layout.LayoutTransform = contentScale = new ScaleTransform(x, y);
        }

        private void ResetNotePreviewDpi()
        {
            if (contentScale == null) return;
            contentScale = null;
            var layout = ((NoteWindow)window).NoteLayout;
            layout.ClearValue(FrameworkElement.LayoutTransformProperty);
            layout.ClearValue(FrameworkElement.UseLayoutRoundingProperty);
            layout.ClearValue(FrameworkElement.MarginProperty);
        }

        private bool SetBounds(NativeRect rect) => NotePlacement.SetPixelBounds(source,
            PixelRect.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom));

        private void StopTracking()
        {
            if (!dragging) return;
            dragging = false;
            if (!source.IsDisposed && GetCapture() == source.Handle) ReleaseCapture();
        }

        private void RestoreEditorViewport()
        {
            var editor = fittedEditor;
            fittedEditor = null;
            editor?.ClearValue(FrameworkElement.VerticalAlignmentProperty);
        }

        private void Finish(bool apply)
        {
            // ReleaseCapture and SetWindowPos can pump messages. A pending preview
            // frame must not tear down its host while we commit the final bounds.
            var preview = surface;
            CancelPaintWait();
            StopTracking();
            if (!apply && sizing != window.SizeToContent) window.SizeToContent = sizing;
            if (surface != preview) return;
            if (preview == null)
            {
                if (!apply) SetBounds(start);
                resizing?.Invoke(false);
                return;
            }
            // SetWindowPos can lay out the new HWND synchronously. Remove the
            // drag margins first or a large resize applies its size delta twice.
            // The frozen preview covers the owner throughout this handover.
            pendingPaint = false;
            frame.SizeChanged -= Paint;
            RestoreEditorViewport();
            frame.Margin = margin;
            // A cross-DPI move can lay out the HWND at both scales. Keep the
            // preview transform until the destination DPI has been applied.
            bool deferredRepaint = contentScale != null;
            if (!deferredRepaint) host.Opacity = opacity;
            bool applied = !apply || SetBounds(target);
            // A visibility/state change during placement may have reset this drag.
            if (surface != preview || host == null) return;
            ResetNotePreviewDpi();
            host.Opacity = opacity;
            if (!applied)
            {
                EndPreview();
                return;
            }
            WaitForPaint(deferredRepaint && apply);
        }

        // Rendering callbacks precede presentation. Several can run while a
        // large layered window is still being rasterized. Overlap the two
        // surfaces without sleeping, blocking input or allocating a third one.
        private void WaitForPaint(bool deferredRepaint = false)
        {
            lastRenderTime = TimeSpan.MinValue;
            if (frames == 0) CompositionTarget.Rendering += OnRendering;
            frames = outgoing == null ? 3 : 4;
            // After a DPI switch the paper can be ready one frame before
            // RichTextBox paints its glyphs. Keep the preview for that frame.
            guardFrame = deferredRepaint || (dragging && outgoing != null) ? 2 : 1;

            // Guard times measured on the 60 Hz mixed-DPI desktop. Scale the
            // budget by physical pixels, not DIPs. A same-DPI owner can paint
            // during SetBounds, so it needs only the short handover on release.
            bool notePreview = window is NoteWindow;
            int maxOverlapMs = notePreview ? 300 : 450;
            long overlapMs = 67;
            if (dragging)
            {
                long pixels = (long)surfaceBounds.Width * surfaceBounds.Height;
                overlapMs = Math.Max(outgoing == null ? 50 : 100, pixels / (notePreview ? 21500 : 15000));
            }
            else if (deferredRepaint)
            {
                long pixels = (long)(target.Right - target.Left) * (target.Bottom - target.Top);
                overlapMs = Math.Max(100, pixels / 46000);
            }
            previewReadyAt = Stopwatch.GetTimestamp() + Stopwatch.Frequency * Math.Min(overlapMs, maxOverlapMs) / 1000;
        }

        private void CancelPaintWait()
        {
            if (frames == 0) return;
            CompositionTarget.Rendering -= OnRendering;
            frames = 0;
        }

        private void OnRendering(object sender, EventArgs e)
        {
            if (frames == 0) return;
            if (e is RenderingEventArgs args)
            {
                if (args.RenderingTime == lastRenderTime) return;
                lastRenderTime = args.RenderingTime;
            }
            long now = Stopwatch.GetTimestamp();
            if (pendingPaint && (now >= nextDrawAt || (frames <= 2 && now >= previewReadyAt))) Paint(null, null);
            // Rendering precedes display. Keep the outgoing layer for one
            // more distinct frame after the final coalesced draw.
            if (frames == guardFrame && now < previewReadyAt) return;
            if (--frames != 0) return;
            CompositionTarget.Rendering -= OnRendering;
            if (!dragging) { Reset(); return; }
            var previous = outgoing;
            outgoing = null;
            previous?.Dispose();
            if (!dragging || host == null) return;
            host.Opacity = 0;
            Layout();
        }

        private void Reset()
        {
            StopTracking();
            EndPreview();
        }

        private void EndPreview()
        {
            CancelPaintWait();
            pendingPaint = false;
            frame.SizeChanged -= Paint;
            RestoreEditorViewport();
            ResetNotePreviewDpi();
            visual = null;
            brush = null;
            if (host != null)
            {
                frame.Margin = margin;
                host.Opacity = opacity;
                host = null;
                previews--;
            }
            bool released = surface != null || outgoing != null;
            surface?.Dispose();
            surface = null;
            outgoing?.Dispose();
            outgoing = null;
            if (!dragging) resizing?.Invoke(false);
            if (released) MemoryReclaimer.SurfacesReleased();
        }
    }
}
