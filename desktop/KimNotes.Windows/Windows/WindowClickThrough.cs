using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace KimNotes.Windows.Presentation
{
    internal static class WindowClickThrough
    {
        private const int GwlExStyle = -20;
        private const int WsExTransparent = 0x00000020;
        private const int WsExLayered = 0x00080000;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpFrameChanged = 0x0020;

        internal static bool IsEnabled(Window window)
        {
            if (window == null) return false;
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return false;
            return (GetWindowLong(handle, GwlExStyle) & WsExTransparent) != 0;
        }

        internal static bool Set(Window window, bool enabled)
        {
            if (window == null) return false;
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return false;

            int exStyle = GetWindowLong(handle, GwlExStyle);
            int target = enabled ? (exStyle | WsExTransparent | WsExLayered) : (exStyle & ~WsExTransparent);
            if (target != exStyle)
            {
                SetWindowLong(handle, GwlExStyle, target);
                SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0,
                    SwpNoSize | SwpNoMove | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
            }
            return IsEnabled(window) == enabled;
        }

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr handle, int index);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr handle, int index, int value);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr handle, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    }
}
