using System;
using System.Windows;
using System.Windows.Interop;

namespace KimNotes.Windows.Presentation
{
    internal sealed class NoteWindowChrome
    {
        private const int HitTestMessage = 0x0084;
        private const double ResizeMargin = 5;
        private const int Left = 10;
        private const int Right = 11;
        private const int Top = 12;
        private const int TopLeft = 13;
        private const int TopRight = 14;
        private const int Bottom = 15;
        private const int BottomLeft = 16;
        private const int BottomRight = 17;

        private readonly Window window;
        private readonly Action<bool> resizing;
        private readonly Func<bool> allowVerticalResize;
        private HwndSource source;

        internal NoteWindowChrome(Window window, Action<bool> resizing = null, Func<bool> allowVerticalResize = null)
        {
            this.window = window;
            this.resizing = resizing;
            this.allowVerticalResize = allowVerticalResize;
            MemoryReclaimer.TrackWindow(window);
            window.SourceInitialized += Connect;
            window.Closed += Disconnect;
        }

        private void Connect(object sender, EventArgs e)
        {
            // EnsureHandle can raise SourceInitialized before the window is attached to its visual tree.
            source = HwndSource.FromHwnd(new WindowInteropHelper(window).Handle);
            if (source == null) return;
            source.AddHook(HandleMessage);
            if (window.AllowsTransparency && window.ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip &&
                window.Content is FrameworkElement frame)
                new WindowResize(window, source, frame, resizing);
        }

        private void Disconnect(object sender, EventArgs e)
        {
            if (source == null) return;
            if (!source.IsDisposed) source.RemoveHook(HandleMessage);
        }

        private IntPtr HandleMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message != HitTestMessage || !window.IsVisible || source == null || source.IsDisposed ||
                source.RootVisual != window || window.WindowState != WindowState.Normal ||
                window.ResizeMode == ResizeMode.NoResize || window.ResizeMode == ResizeMode.CanMinimize)
                return IntPtr.Zero;

            long coordinates = lParam.ToInt64();
            var screenPoint = new Point(unchecked((short)coordinates), unchecked((short)(coordinates >> 16)));
            var point = window.PointFromScreen(screenPoint);
            int edge = ResizeEdge(point, window.ActualWidth, window.ActualHeight, allowVerticalResize?.Invoke() ?? true);
            if (edge == 0) return IntPtr.Zero;
            handled = true;
            return new IntPtr(edge);
        }

        private static int ResizeEdge(Point point, double width, double height, bool allowVertical)
        {
            if (point.X < 0 || point.Y < 0 || point.X >= width || point.Y >= height) return 0;
            bool left = point.X < ResizeMargin;
            bool right = width - point.X <= ResizeMargin;
            if (allowVertical)
            {
                if (point.Y < ResizeMargin) return left ? TopLeft : right ? TopRight : Top;
                if (height - point.Y <= ResizeMargin) return left ? BottomLeft : right ? BottomRight : Bottom;
            }
            if (left) return Left;
            return right ? Right : 0;
        }
    }
}
