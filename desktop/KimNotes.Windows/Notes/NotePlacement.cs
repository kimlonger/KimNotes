using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using KimNotes.utils;
using KimNotes.Windows.Presentation;
using DrawingPoint = System.Drawing.Point;
using DrawingRectangle = System.Drawing.Rectangle;
using WinForms = System.Windows.Forms;

namespace KimNotes.Windows.Notes
{
    internal static class NotePlacement
    {
        internal const string LastSizeKey = "lastNoteSize";

        internal static Size? NormalSize(Window note)
        {
            if (note == null || note.WindowState != WindowState.Normal || note.ActualWidth <= 0) return null;
            double height = note is NoteWindow window && (window.IsCollapsed || window.IsRolling)
                ? window.ExpandedHeight : note.ActualHeight;
            return height > 0 ? new Size(note.ActualWidth, height) : null;
        }

        internal static Size? ReadLastSize()
        {
            var parts = InitConfig.GetConfigValue(LastSizeKey)?.Split(',');
            if (parts?.Length != 2 ||
                !double.TryParse(parts[0], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double width) ||
                !double.TryParse(parts[1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double height) ||
                !(width > 0 && height > 0)) return null;
            return new Size(width, height);
        }

        internal static void ApplyNewSize(Window window, Size size)
        {
            // Store logical units only. A smaller display must still fit the whole new card.
            var point = WinForms.Cursor.Position;
            var work = WinForms.Screen.FromPoint(point).WorkingArea;
            var dpi = DpiAt(point, window);
            window.Width = Math.Max(window.MinWidth, Math.Min(size.Width, work.Width / dpi.DpiScaleX));
            window.Height = Math.Max(window.MinHeight, Math.Min(size.Height, work.Height / dpi.DpiScaleY));
        }

        // Before Show there is no HWND to query. A dragged card can also still be
        // mostly on its old display when the pointer is already over the new one.
        internal static DpiScale DpiAt(DrawingPoint point, Visual fallback)
        {
            try
            {
                const uint nearest = 2;
                const int effective = 0;
                var monitor = MonitorFromPoint(point, nearest);
                if (monitor != IntPtr.Zero && GetDpiForMonitor(monitor, effective, out var x, out var y) == 0 && x > 0 && y > 0)
                    return new DpiScale(x / 96.0, y / 96.0);
            }
            catch (DllNotFoundException) { } // Before Windows 8.1.
            catch (EntryPointNotFoundException) { }
            return VisualTreeHelper.GetDpi(fallback);
        }

        // First move the hidden HWND without resizing it. Let Windows finish any
        // DPI transition before applying final pixel bounds on the target screen.
        internal static void MoveToScreen(IntPtr handle, WinForms.Screen screen)
        {
            if (WinForms.Screen.FromHandle(handle).DeviceName == screen.DeviceName) return;
            var work = screen.WorkingArea;
            SetWindowPos(handle, IntPtr.Zero, work.Left, work.Top, 0, 0, 0x15);
        }

        internal static NoteMetadata CaptureState(Window window, int theme, int? backgroundOpacity)
        {
            var metadata = Capture(window, theme);
            metadata.BackgroundOpacity = backgroundOpacity;
            return metadata;
        }

        internal static NoteMetadata Capture(Window window, int theme)
        {
            var handle = new WindowInteropHelper(window).Handle;
            // A legacy callback can virtualize GetWindowRect. Match the HWND's coordinate system.
            using var dpi = new PhysicalDpiScope(handle);
            var metadata = new NoteMetadata { ThemeId = theme, Pinned = window.Topmost, Dpi = WindowDpi(window, handle) };
            if (handle == IntPtr.Zero) return metadata;
            if (window.WindowState == WindowState.Normal)
            {
                if (GetWindowRect(handle, out var rect))
                {
                    int bottom = rect.Bottom;
                    if (window is NoteWindow note && (note.IsCollapsed || note.IsRolling))
                    {
                        var visualDpi = VisualTreeHelper.GetDpi(window);
                        int minHeightPx = (int)Math.Ceiling(NoteWindow.DefaultMinHeight * visualDpi.DpiScaleY);
                        bottom = rect.Top + Math.Max(minHeightPx, (int)Math.Round(note.ExpandedHeight * visualDpi.DpiScaleY));
                    }
                    metadata.Bounds = System.Drawing.Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, bottom);
                }
            }
            else if (HwndSource.FromHwnd(handle)?.CompositionTarget is CompositionTarget target)
            {
                // RestoreBounds already includes the monitor's work-area offset. Persist screen pixels
                // just like the normal-window path so reopening can use the same SetWindowPos call.
                var bounds = window.RestoreBounds;
                if (!bounds.IsEmpty)
                {
                    bounds.Transform(target.TransformToDevice);
                    metadata.Bounds = System.Drawing.Rectangle.FromLTRB((int)Math.Round(bounds.Left), (int)Math.Round(bounds.Top),
                        (int)Math.Round(bounds.Right), (int)Math.Round(bounds.Bottom));
                }
            }
            if (metadata.Bounds.HasValue) metadata.Monitor = WinForms.Screen.FromRectangle(metadata.Bounds.Value).DeviceName;
            return metadata;
        }

        private static int WindowDpi(Window window, IntPtr handle)
        {
            if (handle != IntPtr.Zero)
            {
                try
                {
                    var dpi = GetDpiForWindow(handle);
                    if (dpi > 0) return (int)dpi;
                }
                catch (EntryPointNotFoundException) { } // Windows versions before 10, version 1607.
            }
            return (int)Math.Round(VisualTreeHelper.GetDpi(window).PixelsPerInchX);
        }

        internal static void Restore(Window window, NoteMetadata metadata)
        {
            if (!metadata.Bounds.HasValue) return;
            var rect = metadata.Bounds.Value;
            if (rect.Width <= 0 || rect.Height <= 0) return;
            var screen = WinForms.Screen.FromRectangle(rect);
            var work = screen.WorkingArea;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.SourceInitialized += (sender, args) =>
            {
                var handle = new WindowInteropHelper(window).Handle;
                using var scope = new PhysicalDpiScope(handle);
                // At a seam Windows can keep the DPI of the screen the note came
                // from even when the other screen already contains more pixels.
                // Start the hidden HWND on the matching side before placing it.
                var spanning = work.Contains(rect) ? null : SpanningDisplay(window, metadata, screen);
                MoveToScreen(handle, spanning ?? screen);
                if (spanning != null && WindowDpi(window, handle) != metadata.Dpi)
                {
                    spanning = null;
                    MoveToScreen(handle, screen);
                }
                var bounds = spanning != null ? rect : RestoreBounds(rect, work, metadata.Dpi, WindowDpi(window, handle));
                // This is a normal move from the saved DPI, including the system's
                // seam tolerance. Only active resizes and overlays fix the pixel size.
                SetWindowPos(handle, IntPtr.Zero, bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x14);
            };
        }

        private static WinForms.Screen SpanningDisplay(Window window, NoteMetadata saved, WinForms.Screen dominant)
        {
            var screens = WinForms.Screen.AllScreens;
            var areas = screens.Select(display => display.WorkingArea);
            return screens.FirstOrDefault(display => display.WorkingArea.IntersectsWith(saved.Bounds.Value) &&
                CanRestoreAcrossScreens(saved, dominant.DeviceName,
                    (int)Math.Round(DpiAt(display.Bounds.Location, window).PixelsPerInchX), areas));
        }

        internal static bool CanRestoreAcrossScreens(NoteMetadata saved, string monitor, int dpi,
            IEnumerable<DrawingRectangle> workAreas)
        {
            if (saved.Bounds is not DrawingRectangle rect || rect.Width <= 0 || rect.Height <= 0 ||
                dpi <= 0 || saved.Dpi != dpi || string.IsNullOrEmpty(saved.Monitor) ||
                !string.Equals(saved.Monitor, monitor, StringComparison.OrdinalIgnoreCase)) return false;

            return CoveredByWorkAreas(rect, workAreas);
        }

        internal static bool CoveredByWorkAreas(DrawingRectangle rect, IEnumerable<DrawingRectangle> workAreas)
        {
            // Extended screens tile the desktop. Don't count taskbars, holes in a staggered
            // layout or the same pixels twice when a driver reports overlapping displays.
            long remaining = (long)rect.Width * rect.Height;
            var pieces = new List<DrawingRectangle>(2);
            foreach (var work in workAreas)
            {
                var piece = DrawingRectangle.Intersect(rect, work);
                if (piece.Width <= 0 || piece.Height <= 0) continue;
                if (pieces.Any(piece.IntersectsWith)) return false;
                remaining -= (long)piece.Width * piece.Height;
                if (remaining == 0) return true;
                pieces.Add(piece);
            }
            return false;
        }

        internal static DrawingRectangle RestoreBounds(DrawingRectangle rect,
            DrawingRectangle work, int savedDpi, int currentDpi)
        {
            // Metadata uses physical screen coordinates. Only the size represents DIPs at
            // the saved DPI. Legacy files without a DPI keep their original pixel bounds.
            double scale = savedDpi > 0 && currentDpi > 0 ? (double)currentDpi / savedDpi : 1;
            int width = (int)Math.Min(work.Width, Math.Max(1, Math.Round(rect.Width * scale)));
            int height = (int)Math.Min(work.Height, Math.Max(1, Math.Round(rect.Height * scale)));
            int x = Math.Max(work.Left, Math.Min(rect.Left, work.Right - width));
            int y = Math.Max(work.Top, Math.Min(rect.Top, work.Bottom - height));
            return new DrawingRectangle(x, y, width, height);
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct NativeRect
        {
            internal int Left, Top, Right, Bottom;
        }

        // Only this synchronous placement supplies a final physical rectangle.
        // Keep its pending SIZE on WM_GETDPISCALEDSIZE, while WPF still handles
        // WM_DPICHANGED. Normal title-bar moves retain the system scaling policy.
        internal static bool SetPixelBounds(HwndSource source, DrawingRectangle bounds)
        {
            if (source == null || source.IsDisposed) return false;
            source.AddHook(KeepPendingSize);
            try
            {
                return SetWindowPos(source.Handle, IntPtr.Zero, bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x14);
            }
            finally { if (!source.IsDisposed) source.RemoveHook(KeepPendingSize); }
        }

        private static IntPtr KeepPendingSize(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message != 0x02E4) return IntPtr.Zero;
            handled = true;
            return new IntPtr(1);
        }

        [DllImport("user32.dll")]
        internal static extern bool GetWindowRect(IntPtr handle, out NativeRect rect);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr handle);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(DrawingPoint point, uint flags);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);

        [DllImport("user32.dll")]
        internal static extern bool SetWindowPos(IntPtr handle, IntPtr after, int x, int y, int width, int height, uint flags);
    }
}
