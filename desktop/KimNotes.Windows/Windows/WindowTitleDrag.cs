using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using KimNotes.Windows.Capture;
using KimNotes.Windows.Notes;
using DrawingPoint = System.Drawing.Point;

namespace KimNotes.Windows.Presentation
{
    internal sealed class WindowTitleDrag
    {
        private const int GwlStyle = -16;
        private const int WsMaximizeBox = 0x00010000;
        private const int WsThickFrame = 0x00040000;

        private readonly Window window;
        private readonly Action<DrawingPoint, DrawingPoint> released;
        private UIElement surface;

        internal WindowTitleDrag(Window window, Action<DrawingPoint, DrawingPoint> released)
        {
            this.window = window;
            this.released = released;
        }

        internal bool IsActive => surface != null;

        internal void Begin(UIElement title, MouseButtonEventArgs args)
        {
            if (IsActive || window.WindowState != WindowState.Normal || args.ClickCount != 1 ||
                args.ButtonState != MouseButtonState.Pressed || IsTitleButton(args.OriginalSource as DependencyObject, title))
                return;

            var windowHandle = new WindowInteropHelper(window).Handle;
            if (windowHandle == IntPtr.Zero || !NotePlacement.GetWindowRect(windowHandle, out var startBounds)) return;
            bool hasOrigin = TryReadCursor(out var origin);

            args.Handled = true;
            surface = title;
            // Temporarily clear WS_THICKFRAME | WS_MAXIMIZEBOX so Windows native DragMove
            // tracks the cursor inside win32k/DWM without triggering Aero Snap at screen edges.
            int originalStyle = GetWindowLong(windowHandle, GwlStyle);
            int dragStyle = originalStyle & ~(WsThickFrame | WsMaximizeBox);
            if (dragStyle != originalStyle) SetWindowLong(windowHandle, GwlStyle, dragStyle);
            try
            {
                window.DragMove();
            }
            catch (InvalidOperationException)
            {
                // The mouse button may already be released before the native move loop starts.
            }
            finally
            {
                if (dragStyle != originalStyle && IsWindow(windowHandle))
                    SetWindowLong(windowHandle, GwlStyle, originalStyle);
                surface = null;
            }

            if (!IsWindow(windowHandle) || !NotePlacement.GetWindowRect(windowHandle, out var endBounds)) return;
            if ((endBounds.Left == startBounds.Left && endBounds.Top == startBounds.Top) || !TryReadCursor(out var cursor)) return;
            // A DPI change can move the window's left edge against the direction of the drag.
            var travel = hasOrigin ? new DrawingPoint(cursor.X - origin.X, cursor.Y - origin.Y)
                : new DrawingPoint(endBounds.Left - startBounds.Left, endBounds.Top - startBounds.Top);
            if (!travel.IsEmpty) released(cursor, travel);
        }

        internal static bool IsTitleButton(DependencyObject source, UIElement title)
        {
            for (var current = source; current != null && current != title;
                 current = current is Visual ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current))
                if (current is ButtonBase) return true;
            return false;
        }

        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);

        private static bool TryReadCursor(out DrawingPoint cursor)
        {
            try
            {
                cursor = CaptureScreen.Cursor;
                return true;
            }
            catch (InvalidOperationException)
            {
                cursor = default;
                return false;
            }
        }
    }
}
