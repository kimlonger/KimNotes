using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using KimNotes.Windows.Capture;
using KimNotes.Windows.Notes;
using KimNotes.Windows.Settings;
using KimNotes.Windows.Summary;
using KimNotes.Windows.Transfer;

namespace KimNotes.Windows.Presentation
{
    // Marker for lightweight/transient windows and static form dialogs that should stay
    // on SoftwareOnly in hybrid mode instead of spinning up a ~25-40 MiB D3D9 device.
    internal interface ISoftwareSurfaceWindow { }

    // Only the UI dispatcher changes the process renderer. Never retain a
    // window in a timer: decide from the current windows when the timer fires.
    internal static class MemoryReclaimer
    {
        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr minSize, IntPtr maxSize);

        [DllImport("kernel32.dll")]
        private static extern bool K32GetProcessMemoryInfo(IntPtr process, ref MemoryCounters counters, uint size);

        // PROCESS_MEMORY_COUNTERS_EX2. Total working set also includes shared framework pages.
        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryCounters
        {
            internal uint Size, PageFaults;
            internal UIntPtr PeakWorkingSet, WorkingSet, PeakPaged, Paged, PeakNonPaged, NonPaged;
            internal UIntPtr Pagefile, PeakPagefile, PrivateUsage, PrivateWorkingSet;
            internal ulong SharedCommit;
        }

        private const int ReadDelay = 4000, ReleaseDelay = 650, RevealDelay = 230;
        private const int IdleReclaimDelay = 2700, MaxBatchDelay = 3600, ReclaimCooldown = 1500;
        private const int ImageDelay = 1200, LargeImageDelay = 600, FullBatchDelay = 300;
        private const int TrayTrimDelay = 30000;
        private const ulong TrayPrivateLimit = 20 * 1024 * 1024;
        // A single full HD frame is already ~8 MiB of native pixels.
        private const long LargeImagePixels = 1920L * 1080;
        private const long ImageBatchPixels = 8_000_000;
        [ThreadStatic] private static DispatcherTimer renderCheck;
        [ThreadStatic] private static DispatcherTimer reclaimTimer;
        [ThreadStatic] private static DispatcherTimer trayTrimTimer;
        [ThreadStatic] private static int firstRelease;
        [ThreadStatic] private static int? lastReclaim;
        [ThreadStatic] private static int? lastInteraction;
        [ThreadStatic] private static long releasedPixels;
        [ThreadStatic] private static bool surfaceReleasePending;
        [ThreadStatic] private static bool zoomFlushPending;
        [ThreadStatic] private static bool windowsClosedSinceReclaim;
        [ThreadStatic] private static bool parked;
        [ThreadStatic] private static int captureActive;
        internal static bool HybridRendering { get; private set; }

        internal static void ConfigureRendering(string[] args)
        {
            // Normal launches (including the previous --hybrid-rendering shortcut)
            // share one policy. Keep both overrides for comparisons and fallback.
            bool software = args.Contains("--software-rendering", StringComparer.OrdinalIgnoreCase);
            HybridRendering = !software && !args.Contains("--default-rendering", StringComparer.OrdinalIgnoreCase);
            // Start reading without allocating a device just for the first frame.
            parked = HybridRendering;
            if (software || parked) RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        }

        private static bool SoftwareSurface(Window window) =>
            window is WorkSummaryWindow || (HybridRendering && window is (NoteEdgeTab or CaptureNotice or ISoftwareSurfaceWindow));

        private static bool CanRest(Window window) =>
            window is NoteWindow or CardWindow or FeatureWindow or TransferWindow
                or PinnedImageWindow { IsCaptureEditor: false, BusyEditing: false };

        internal static void NotifyRestStateChanged() => CheckLater();

        // The transient zoom surface receives wheel events instead of the window.
        // Wake the GPU renderer for smooth 60fps scaling and defer parking for the
        // normal reading window; idle memory reclamation still runs once resting.
        internal static void MarkZoomInput()
        {
            lastInteraction = Environment.TickCount;
            Resume();
            CheckLater();
        }

        // Flush disposed preview HWND buffers without shortening the idle window
        // down to ReleaseDelay, avoiding GPU teardown/rebuild between zoom steps.
        internal static void ZoomSurfaceReleased()
        {
            var dispatcher = Dispatcher.FromThread(System.Threading.Thread.CurrentThread);
            if (zoomFlushPending || dispatcher == null || dispatcher.HasShutdownStarted) return;
            zoomFlushPending = true;
            dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                zoomFlushPending = false;
                if (dispatcher.HasShutdownStarted || captureActive > 0) return;
                CommitPendingSurfaces();
            }));
        }

        internal static void EnterCapture()
        {
            captureActive++;
            trayTrimTimer?.Stop();
            reclaimTimer?.Stop();
        }

        internal static void ExitCapture()
        {
            if (captureActive == 0) return;
            captureActive--;
            if (captureActive != 0) return;
            // The previous batch may already be full when capture paused its timer.
            if (releasedPixels > 0 || windowsClosedSinceReclaim) ScheduleReclaim();
            SurfacesReleased();
        }

        private static bool OnScreen(Window window) =>
            window.IsVisible && window.WindowState != WindowState.Minimized;

        private static bool IsTransientHelperWindow(Window window) =>
            window is NoteEdgeTab or CaptureNotice or FloatingCaptureToolbar or CaptureAnnotationPalette;

        private static bool IsImeComposing(Application app) =>
            app.Windows.OfType<NoteWindow>().Any(n => n.IsImeComposing);

        internal static void TrackWindow(Window window)
        {
            bool heavyWindow = !IsTransientHelperWindow(window);
            window.Closed += (sender, args) =>
            {
                if (heavyWindow)
                {
                    windowsClosedSinceReclaim = true;
                    ScheduleReclaim();
                }
                SurfacesReleased();
            };
            window.IsVisibleChanged += (sender, args) => VisibilityChanged(window);
            window.StateChanged += (sender, args) => VisibilityChanged(window);
            if (heavyWindow)
            {
                window.PreviewKeyDown += MarkInteraction;
                window.PreviewTextInput += MarkInteraction;
                window.PreviewMouseWheel += MarkInteraction;
                window.PreviewMouseDown += MarkInteraction;
                window.LocationChanged += (sender, args) =>
                {
                    // Initial placement of a newly constructed card is not a drag.
                    if (window.IsLoaded && window.IsVisible) MarkInteraction(sender, args);
                };
            }
            // Decide before resuming: a summary, its shadow and a temporary
            // notice must not start the graphics device just to turn it off.
            if (SoftwareSurface(window))
            {
                window.SourceInitialized += (sender, args) =>
                {
                    var source = HwndSource.FromHwnd(new WindowInteropHelper(window).Handle);
                    if (source != null) source.CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
                };
                return;
            }

            window.SourceInitialized += (sender, args) =>
            {
                if (!HybridRendering || !CanRest(window)) Resume();
            };
            if (!HybridRendering) return;
            if (!CanRest(window)) return;

            // Visibility can change before SourceInitialized on the first Show.
            window.Loaded += (sender, args) => CheckLater();
            // Moving an existing HWND needs no new device. Hovering, including
            // leaving the pointer over a note, is not an editing operation.
            window.LostMouseCapture += (sender, args) => CheckLater();
            window.PreviewMouseWheel += OnInput;
            window.PreviewKeyDown += OnInput;
            window.PreviewTextInput += OnInput;
        }

        private static void MarkInteraction(object sender, EventArgs args) => lastInteraction = Environment.TickCount;

        private static void VisibilityChanged(Window window)
        {
            if (!OnScreen(window))
            {
                SurfacesReleased();
                return;
            }
            trayTrimTimer?.Stop();
            if (!HybridRendering || SoftwareSurface(window)) return;
            if (parked && !CanRest(window)) CheckLater(RevealDelay);
            else CheckLater();
        }

        private static void OnInput(object sender, EventArgs args)
        {
            // A modifier pressed for a global capture shortcut, or Escape to
            // dismiss a window, should not create a graphics device. Committed
            // text (including IME) is handled separately by PreviewTextInput.
            if (args is KeyEventArgs key && key.Key is not (Key.Back or Key.Delete or Key.Enter or Key.PageDown
                or Key.PageUp or Key.Home or Key.End or Key.Up or Key.Down or Key.Left or Key.Right)) return;
            if (sender is PinnedImageWindow && args is KeyEventArgs { Key: Key.Left or Key.Right }) return;
            // Wake the renderer when wheel-zooming a resting pin so scaling stays
            // GPU-accelerated instead of stalling in software layered compositing.
            if (sender is PinnedImageWindow { IsCaptureEditor: false, BusyEditing: false } && args is MouseWheelEventArgs)
            {
                Resume();
                CheckLater();
                return;
            }
            Resume();
            CheckLater();
        }

        private static void Resume()
        {
            // Only undo our own override. Explicit software rendering remains in effect.
            trayTrimTimer?.Stop();
            if (!parked) return;
            renderCheck?.Stop();
            if (WindowResize.IsPointerBusy) { CheckLater(RevealDelay); return; }
            RenderOptions.ProcessRenderMode = RenderMode.Default;
            parked = false;
            if (HybridRendering) CommitPendingSurfaces();
        }

        private static void CheckLater(int delay = 0)
        {
            if (!HybridRendering || (parked && delay == 0)) return;
            if (renderCheck == null)
            {
                renderCheck = new DispatcherTimer(DispatcherPriority.ApplicationIdle);
                renderCheck.Tick += OnRenderCheck;
            }
            renderCheck.Stop();
            renderCheck.Interval = TimeSpan.FromMilliseconds(delay > 0 ? delay : ReadDelay);
            renderCheck.Start();
        }

        private static void OnRenderCheck(object sender, EventArgs args)
        {
            renderCheck.Stop();
            if (Application.Current is not Application app || app.Dispatcher.HasShutdownStarted) return;
            if (WindowResize.IsPointerBusy || captureActive > 0)
            {
                // Native capture may have no matching WPF LostMouseCapture.
                CheckLater(RevealDelay);
                return;
            }
            foreach (Window window in app.Windows)
            {
                if (!OnScreen(window) || SoftwareSurface(window)) continue;
                if (!CanRest(window))
                {
                    if (parked) Resume();
                    return;
                }
                if (window.IsMouseCaptureWithin) return;
            }
            if (!parked)
            {
                Park();
                CommitPendingSurfaces();
            }
        }

        private static void Park()
        {
            renderCheck?.Stop();
            if (RenderOptions.ProcessRenderMode != RenderMode.Default) return;
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            parked = true;
            if (HybridRendering)
            {
                foreach (Window window in Application.Current.Windows)
                    if (OnScreen(window) && !SoftwareSurface(window)) window.InvalidateVisual();
            }
        }

        internal static void SurfacesReleased()
        {
            var dispatcher = Dispatcher.FromThread(System.Threading.Thread.CurrentThread);
            if (surfaceReleasePending || dispatcher == null || dispatcher.HasShutdownStarted) return;
            surfaceReleasePending = true;
            dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                surfaceReleasePending = false;
                if (dispatcher.HasShutdownStarted) return;
                // A replacement may already be open. A hidden or minimized
                // window can stay alive for restoration without keeping a device.
                if (captureActive == 0 && Application.Current is Application app && app.Dispatcher == dispatcher)
                {
                    if (!app.Windows.Cast<Window>().Any(OnScreen))
                    {
                        if (app.Windows.Count == 0 || HybridRendering) Park();
                        ScheduleTrayTrim(dispatcher);
                    }
                    else if (HybridRendering && !parked)
                    {
                        bool visible = app.Windows.Cast<Window>().Any(w => OnScreen(w) && !SoftwareSurface(w));
                        if (!visible && !WindowResize.IsPointerBusy) Park();
                        else CheckLater(ReleaseDelay);
                    }
                }
                CommitPendingSurfaces();
            }));
        }

        // WPF can leave disposed HWND buffers queued until the next target change.
        private static void CommitPendingSurfaces() => new VisualTarget(new HostVisual()).Dispose();

        // Native pixels can be expensive even when the managed wrapper is small.
        internal static void ImagesReleased(long pixels)
        {
            if (pixels <= 0 || Dispatcher.FromThread(System.Threading.Thread.CurrentThread) == null) return;
            releasedPixels += Math.Min(pixels, ImageBatchPixels - releasedPixels);
            ScheduleReclaim();
        }

        private static int Remaining(int? since, int delay)
        {
            if (!since.HasValue) return 0;
            uint elapsed = unchecked((uint)(Environment.TickCount - since.Value));
            return elapsed >= delay ? 0 : delay - (int)elapsed;
        }

        // One pending batch for closed windows and WIC images. A full batch may
        // shorten a running timer, but must never prevent a stopped timer restarting.
        private static void ScheduleReclaim()
        {
            if (captureActive > 0) return;
            var dispatcher = Dispatcher.FromThread(System.Threading.Thread.CurrentThread);
            if (dispatcher == null || dispatcher.HasShutdownStarted) return;
            if (reclaimTimer == null)
            {
                reclaimTimer = new DispatcherTimer(DispatcherPriority.ApplicationIdle, dispatcher);
                reclaimTimer.Tick += OnReclaim;
            }

            if (!reclaimTimer.IsEnabled) firstRelease = Environment.TickCount;
            else if (releasedPixels >= ImageBatchPixels && reclaimTimer.Interval.TotalMilliseconds <= FullBatchDelay) return;
            int delay = releasedPixels >= ImageBatchPixels ? FullBatchDelay : releasedPixels >= LargeImagePixels ? LargeImageDelay :
                releasedPixels > 0 ? ImageDelay : IdleReclaimDelay;
            delay = Math.Min(delay, Remaining(firstRelease, MaxBatchDelay));
            delay = Math.Max(delay, Remaining(lastReclaim, ReclaimCooldown));
            reclaimTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, delay));
            reclaimTimer.Start();
        }

        private static void OnReclaim(object sender, EventArgs args)
        {
            reclaimTimer.Stop();
            if (captureActive > 0 || reclaimTimer.Dispatcher.HasShutdownStarted) return;
            int quiet = Remaining(lastInteraction, ReleaseDelay);
            if (quiet > 0 || WindowResize.IsPointerBusy || (Application.Current is Application app && IsImeComposing(app)))
            {
                reclaimTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(quiet, RevealDelay));
                reclaimTimer.Start();
                return;
            }

            // Optimized can skip a whole window whose memory is mostly native.
            // Request a single background collection for those batches, without
            // waiting for finalizers or compacting the heap on the dispatcher.
            bool large = windowsClosedSinceReclaim || releasedPixels >= LargeImagePixels;
            releasedPixels = 0;
            windowsClosedSinceReclaim = false;
            lastReclaim = Environment.TickCount;
            GC.Collect(GC.MaxGeneration, large ? GCCollectionMode.Forced : GCCollectionMode.Optimized,
                blocking: false, compacting: false);
        }

        private static void ScheduleTrayTrim(Dispatcher dispatcher)
        {
            if (trayTrimTimer == null)
            {
                trayTrimTimer = new DispatcherTimer(DispatcherPriority.ApplicationIdle, dispatcher)
                {
                    Interval = TimeSpan.FromMilliseconds(TrayTrimDelay)
                };
                trayTrimTimer.Tick += OnTrayTrim;
            }
            trayTrimTimer.Start();
        }

        private static void OnTrayTrim(object sender, EventArgs args)
        {
            trayTrimTimer.Stop();
            if (captureActive > 0 || WindowResize.IsPointerBusy || Application.Current is not Application app ||
                app.Dispatcher.HasShutdownStarted || app.Windows.Cast<Window>().Any(OnScreen)) return;

            // Older systems may not return PrivateWorkingSet. Leave paging to
            // Windows in that case, and never evict a visible note's working set.
            var process = GetCurrentProcess();
            var counters = new MemoryCounters { Size = (uint)Marshal.SizeOf<MemoryCounters>() };
            if (K32GetProcessMemoryInfo(process, ref counters, counters.Size) &&
                counters.PrivateWorkingSet.ToUInt64() >= TrayPrivateLimit)
                SetProcessWorkingSetSize(process, (IntPtr)(-1), (IntPtr)(-1));
        }
    }
}
