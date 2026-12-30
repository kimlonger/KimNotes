using System;
using System.Runtime.InteropServices;

namespace KimNotes.Windows.Presentation
{
    internal sealed class PhysicalDpiScope : IDisposable
    {
        private readonly IntPtr previous;

        internal PhysicalDpiScope(IntPtr window = default)
        {
            try
            {
                if (window != IntPtr.Zero)
                {
                    var context = GetWindowDpiAwarenessContext(window);
                    if (context != IntPtr.Zero) previous = SetThreadDpiAwarenessContext(context);
                    return;
                }
                previous = SetThreadDpiAwarenessContext(new IntPtr(-4)); // Per-monitor v2
                if (previous == IntPtr.Zero) previous = SetThreadDpiAwarenessContext(new IntPtr(-3));
            }
            catch (EntryPointNotFoundException) { } // Older systems use the process manifest.
        }

        public void Dispose()
        {
            if (previous != IntPtr.Zero) SetThreadDpiAwarenessContext(previous);
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindowDpiAwarenessContext(IntPtr window);

        [DllImport("user32.dll")]
        private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    }
}
