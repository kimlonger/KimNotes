using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using KimNotes.Windows.Capture;
using KimNotes.Windows.Notes;

namespace KimNotes.Windows.Runtime
{
    internal sealed class BossKeyController : IDisposable
    {
        private const uint GwHwndNext = 2;

        private sealed class HiddenEntry
        {
            internal Window Window;
            internal WindowState State;
            internal bool WasActive;
            internal bool WasTopmost;
            internal EventHandler ClosedHandler;
        }

        private readonly Application app;
        private readonly Action prepareHide;
        private readonly Action afterRestore;
        private readonly List<HiddenEntry> hidden = new List<HiddenEntry>();
        private bool disposed;

        internal bool IsHidden => hidden.Count > 0;

        internal BossKeyController(Application app, Action prepareHide = null, Action afterRestore = null)
        {
            this.app = app ?? throw new ArgumentNullException(nameof(app));
            this.prepareHide = prepareHide;
            this.afterRestore = afterRestore;
        }

        internal void Toggle()
        {
            if (disposed) return;
            if (IsHidden) Restore();
            else Hide();
        }

        internal void Hide()
        {
            if (disposed || IsHidden) return;
            prepareHide?.Invoke();

            var visible = app.Windows.OfType<Window>()
                .Where(w => w.IsVisible && !(w is CaptureNotice) && !string.Equals(w.GetType().Name, "TransferNotice", StringComparison.Ordinal))
                .ToList();
            if (visible.Count == 0) return;

            var zOrder = CaptureZOrder();
            visible.Sort((a, b) => CompareBottomToTop(a, b, zOrder));

            // Finish transient animations and teardown zoom surfaces cleanly before hiding.
            foreach (var window in visible)
            {
                if (window is NoteWindow note) note.FinishRollAnimation();
                else if (window is PinnedImageWindow pin) pin.StopZoomForHide();
            }

            foreach (var window in visible)
            {
                var entry = new HiddenEntry
                {
                    Window = window,
                    State = window.WindowState,
                    WasActive = window.IsActive,
                    WasTopmost = window.Topmost
                };
                entry.ClosedHandler = (sender, args) => RemoveClosedEntry(entry);
                window.Closed += entry.ClosedHandler;
                hidden.Add(entry);
            }

            // Hide top-to-bottom (and owned windows before owners) to avoid owner activation flicker.
            for (int i = hidden.Count - 1; i >= 0; i--)
            {
                var window = hidden[i].Window;
                if (window.IsVisible) window.Hide();
            }
        }

        internal void Restore()
        {
            if (disposed || !IsHidden) return;
            var entries = hidden.ToArray();
            hidden.Clear();
            foreach (var entry in entries)
                entry.Window.Closed -= entry.ClosedHandler;

            Window activeTarget = null;
            foreach (var entry in entries)
            {
                var window = entry.Window;
                if (window.IsVisible) continue;
                bool previousShowActivated = window.ShowActivated;
                window.ShowActivated = false;
                try
                {
                    window.WindowState = entry.State;
                    window.Show();
                    window.Topmost = entry.WasTopmost;
                    if (entry.WasActive && entry.State != WindowState.Minimized && !IsClickThroughWindow(window))
                        activeTarget = window;
                }
                catch (InvalidOperationException)
                {
                    // Guard against a window closed between snapshot cleanup and Show().
                }
                finally
                {
                    window.ShowActivated = previousShowActivated;
                }
            }

            if (activeTarget != null && activeTarget.IsVisible)
                activeTarget.Activate();

            afterRestore?.Invoke();
        }

        private void RemoveClosedEntry(HiddenEntry entry)
        {
            entry.Window.Closed -= entry.ClosedHandler;
            hidden.Remove(entry);
        }

        private static bool IsClickThroughWindow(Window window) =>
            (window is NoteWindow note && note.IsClickThrough) ||
            (window is PinnedImageWindow pin && pin.IsClickThrough) ||
            window is Presentation.ClickThroughEarWindow;

        private static Dictionary<IntPtr, int> CaptureZOrder()
        {
            var order = new Dictionary<IntPtr, int>();
            IntPtr current = GetTopWindow(IntPtr.Zero);
            int index = 0;
            while (current != IntPtr.Zero && index < 10000)
            {
                if (!order.ContainsKey(current)) order.Add(current, index++);
                current = GetWindow(current, GwHwndNext);
            }
            return order;
        }

        private static int CompareBottomToTop(Window a, Window b, Dictionary<IntPtr, int> zOrder)
        {
            if (ReferenceEquals(a, b)) return 0;
            if (IsOwnedBy(a, b)) return 1;
            if (IsOwnedBy(b, a)) return -1;
            if (a.Topmost != b.Topmost) return a.Topmost ? 1 : -1;

            int za = ZIndex(a, zOrder);
            int zb = ZIndex(b, zOrder);
            return zb.CompareTo(za);
        }

        private static bool IsOwnedBy(Window child, Window potentialAncestor)
        {
            for (var owner = child.Owner; owner != null; owner = owner.Owner)
                if (ReferenceEquals(owner, potentialAncestor)) return true;
            return false;
        }

        private static int ZIndex(Window window, Dictionary<IntPtr, int> zOrder)
        {
            var handle = new WindowInteropHelper(window).Handle;
            return handle != IntPtr.Zero && zOrder.TryGetValue(handle, out int index) ? index : int.MaxValue;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            foreach (var entry in hidden)
                entry.Window.Closed -= entry.ClosedHandler;
            hidden.Clear();
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetTopWindow(IntPtr parent);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr window, uint cmd);
    }
}
