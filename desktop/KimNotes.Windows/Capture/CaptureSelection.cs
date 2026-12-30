using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using KimNotes.Windows.Presentation;
using DrawingPoint = System.Drawing.Point;
using DrawingRect = System.Drawing.Rectangle;

namespace KimNotes.Windows.Capture
{
    // Coordinates for region selection stay in physical desktop pixels, including negative origins.
    internal sealed class CaptureSelection : IDisposable
    {
        [Flags]
        private enum DragEdge { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8, Move = 16 }

        private ScreenSnapshot snapshot;
        private readonly IReadOnlyList<CaptureDisplay> displays;
        private readonly List<SelectionOverlay> overlays = new List<SelectionOverlay>();
        private readonly Action<BitmapSource, DrawingRect, CaptureTool, Action> complete;
        private CaptureMagnifier magnifier;
        private Action<CaptureTool> editorInvoke;
        private DrawingRect area;
        private DrawingRect initial;
        private DrawingPoint origin;
        private SelectionOverlay dragOverlay;
        private CaptureToolbar sharedToolbar;
        private DragEdge edge;
        private bool submitting;
        private bool closed;
        private bool captureEntered;

        internal CaptureSelection(
            IReadOnlyList<CaptureDisplay> displays,
            Action<BitmapSource, DrawingRect, CaptureTool, Action> complete)
        {
            this.displays = displays;
            this.complete = complete;
        }

        internal void Prepare()
        {
            if (!captureEntered)
            {
                captureEntered = true;
                MemoryReclaimer.EnterCapture();
            }
            // The grab worker can read the desktop while these HWNDs are still hidden.
            foreach (var display in displays)
                overlays.Add(new SelectionOverlay(this, display));
        }

        internal void Show(ScreenSnapshot snapshot)
        {
            if (closed) return;
            this.snapshot = snapshot;
            if (sharedToolbar == null) sharedToolbar = new CaptureToolbar(Submit, false);
            foreach (var overlay in overlays) overlay.SetFrame(snapshot.MonitorImage(overlay.Display.Bounds));
            bool staged = false;
            for (int i = 0; i < overlays.Count; i++)
            {
                if (overlays[i].Stage()) staged = true;
                else UseTransparentFallback(i);
            }
            // Pre-mount and pre-measure the toolbar while the overlay is still hidden/cloaked
            // so releasing a drag never pays cold template/layout cost on MouseUp.
            if (overlays.Count > 0) overlays[0].PrewarmToolbar(sharedToolbar);
            // Loaded runs after WPF has submitted the initial layout and drawing pass for every monitor.
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Loaded,
                new Action(() => _ = RevealWhenReadyAsync(staged)));
        }

        private async Task RevealWhenReadyAsync(bool staged)
        {
            if (closed) return;
            try
            {
                if (staged)
                    await Task.WhenAny(Task.Run(SelectionOverlay.WaitForDesktopFrame), Task.Delay(80));
                if (!closed && !submitting) Reveal();
            }
            catch (Exception error)
            {
                Program.LogError(error);
                Dispose();
                DesktopDialog.Show("无法截图", error.Message);
            }
        }

        private void Reveal()
        {
            var current = displays[0];
            DrawingPoint? cursor = null;
            try
            {
                cursor = CaptureScreen.Cursor;
                current = CaptureScreen.DisplayNear(cursor.Value, displays);
            }
            catch (InvalidOperationException) { } // Input can be unavailable if the desktop just changed.
            for (int i = 0; i < overlays.Count; i++)
            {
                if (overlays[i].Reveal()) continue;
                UseTransparentFallback(i).Reveal();
            }
            overlays.First(view => ReferenceEquals(view.Display, current)).Activate();
            if (cursor.HasValue && area.IsEmpty) ShowMagnifier(cursor.Value);
        }

        private SelectionOverlay UseTransparentFallback(int index)
        {
            // Transparency keeps an unpainted HWND invisible when DWM cannot cloak it.
            var previous = overlays[index];
            var fallback = new SelectionOverlay(this, previous.Display, transparentFallback: true);
            overlays[index] = fallback;
            previous.Dispose();
            fallback.SetFrame(snapshot.MonitorImage(fallback.Display.Bounds));
            return fallback;
        }

        private void Down(SelectionOverlay overlay, MouseButtonEventArgs args)
        {
            if (submitting) return;
            var point = overlay.PointerPixel(args);
            if (args.ClickCount == 2 && area.Contains(point))
            {
                Submit(CaptureTool.Edit);
                return;
            }

            origin = point;
            initial = area;
            edge = Hit(point, overlay);
            if (edge == DragEdge.None) area = DrawingRect.Empty;
            if (overlay.Surface.CaptureMouse()) dragOverlay = overlay;
            if (!overlay.Surface.IsKeyboardFocused) overlay.Surface.Focus();
            if (edge != DragEdge.Move && (dragOverlay != null || area.IsEmpty)) ShowMagnifier(point);
            Redraw();
        }

        private void Move(SelectionOverlay overlay, MouseEventArgs args)
        {
            if (submitting) return;
            var point = overlay.PointerPixel(args);
            if (dragOverlay != null)
            {
                Update(point);
                if (edge != DragEdge.Move) ShowMagnifier(point);
            }
            else
            {
                if (area.IsEmpty) ShowMagnifier(point);
                var cursor = CursorFor(Hit(point, overlay));
                if (overlay.Surface.Cursor != cursor) overlay.Surface.Cursor = cursor;
            }
        }

        private void ShowMagnifier(DrawingPoint point)
        {
            // During a drag the mouse capture can belong to a different monitor.
            foreach (var overlay in overlays)
            {
                var bounds = overlay.Display.Bounds;
                if (!bounds.Contains(point)) continue;
                var surface = overlay.Surface;
                if (magnifier != surface.Magnifier) HideMagnifier();
                magnifier = surface.Magnifier;
                magnifier.Show(snapshot.MonitorImage(bounds), point, area, surface.RenderSize);
                return;
            }
            HideMagnifier();
        }

        private void HideMagnifier()
        {
            magnifier?.Hide();
            magnifier = null;
        }

        private void CopySelection()
        {
            if (!submitting && dragOverlay == null && !area.IsEmpty) Submit(CaptureTool.Copy);
        }

        private void Up(SelectionOverlay overlay, MouseButtonEventArgs args)
        {
            if (submitting || !ReferenceEquals(dragOverlay, overlay)) return;
            ApplyArea(overlay.PointerPixel(args));
            dragOverlay = null;
            overlay.Surface.ReleaseMouseCapture();
            Redraw();
        }

        private void Update(DrawingPoint point)
        {
            if (ApplyArea(point)) Redraw();
        }

        private bool ApplyArea(DrawingPoint point)
        {
            var bounds = snapshot.Bounds;
            DrawingRect updated;
            if (edge == DragEdge.Move)
            {
                int left = Clamp(initial.Left + point.X - origin.X, bounds.Left, bounds.Right - initial.Width);
                int top = Clamp(initial.Top + point.Y - origin.Y, bounds.Top, bounds.Bottom - initial.Height);
                updated = new DrawingRect(left, top, initial.Width, initial.Height);
            }
            else if (edge == DragEdge.None)
                updated = point == origin ? DrawingRect.Empty : DrawingRect.Intersect(bounds, DrawingRect.FromLTRB(
                    Math.Min(origin.X, point.X), Math.Min(origin.Y, point.Y),
                    Math.Max(origin.X, point.X) + 1, Math.Max(origin.Y, point.Y) + 1));
            else
            {
                int left = initial.Left, top = initial.Top, right = initial.Right, bottom = initial.Bottom;
                if (edge.HasFlag(DragEdge.Left)) left = Clamp(point.X, bounds.Left, right - 1);
                if (edge.HasFlag(DragEdge.Top)) top = Clamp(point.Y, bounds.Top, bottom - 1);
                if (edge.HasFlag(DragEdge.Right)) right = Clamp(point.X + 1, left + 1, bounds.Right);
                if (edge.HasFlag(DragEdge.Bottom)) bottom = Clamp(point.Y + 1, top + 1, bounds.Bottom);
                updated = DrawingRect.FromLTRB(left, top, right, bottom);
            }
            if (area == updated) return false;
            area = updated;
            return true;
        }

        private static int Clamp(int value, int low, int high) => Math.Max(low, Math.Min(value, high));

        private DragEdge Hit(DrawingPoint point, SelectionOverlay overlay)
        {
            if (area.Width <= 0 || area.Height <= 0) return DragEdge.None;
            var dpi = VisualTreeHelper.GetDpi(overlay.Surface);
            int margin = (int)Math.Ceiling(6 * dpi.DpiScaleX);
            var outer = area;
            outer.Inflate(margin, margin);
            if (!outer.Contains(point)) return DragEdge.None;

            var horizontal = Math.Abs(point.X - area.Left) <= margin ? DragEdge.Left :
                Math.Abs(point.X - area.Right) <= margin ? DragEdge.Right : DragEdge.None;
            var vertical = Math.Abs(point.Y - area.Top) <= margin ? DragEdge.Top :
                Math.Abs(point.Y - area.Bottom) <= margin ? DragEdge.Bottom : DragEdge.None;
            return horizontal != DragEdge.None || vertical != DragEdge.None
                ? horizontal | vertical : area.Contains(point) ? DragEdge.Move : DragEdge.None;
        }

        private static Cursor CursorFor(DragEdge part)
        {
            switch (part)
            {
                case DragEdge.Left | DragEdge.Top:
                case DragEdge.Right | DragEdge.Bottom: return Cursors.SizeNWSE;
                case DragEdge.Right | DragEdge.Top:
                case DragEdge.Left | DragEdge.Bottom: return Cursors.SizeNESW;
                case DragEdge.Top:
                case DragEdge.Bottom: return Cursors.SizeNS;
                case DragEdge.Left:
                case DragEdge.Right: return Cursors.SizeWE;
                case DragEdge.Move: return Cursors.SizeAll;
                default: return Cursors.Cross;
            }
        }

        private CaptureToolbar EnsureSharedToolbar() =>
            sharedToolbar ??= new CaptureToolbar(Submit, false);

        private void Redraw()
        {
            CaptureDisplay target = null;
            if (area.Width > 0 && area.Height > 0 && dragOverlay == null)
            {
                HideMagnifier();
                var visible = displays.Where(display => display.Bounds.IntersectsWith(area)).ToArray();
                if (visible.Length > 0)
                    target = CaptureScreen.DisplayNear(new DrawingPoint(area.Right - 1, area.Bottom - 1), visible);
            }
            foreach (var overlay in overlays)
            {
                bool withTools = ReferenceEquals(overlay.Display, target);
                overlay.ShowArea(area, withTools, withTools ? EnsureSharedToolbar() : null);
            }
        }

        private void Submit(CaptureTool choice)
        {
            if (closed) return;
            if (editorInvoke != null)
            {
                editorInvoke(choice);
                return;
            }
            if (choice == CaptureTool.Cancel)
            {
                Dispose();
                return;
            }
            if (submitting) return;
            if (area.Width <= 0 || area.Height <= 0) return;
            submitting = true;
            HideMagnifier();
            var selectedArea = area;
            var mouseCapture = dragOverlay;
            dragOverlay = null;
            if (mouseCapture?.Surface.IsMouseCaptured == true) mouseCapture.Surface.ReleaseMouseCapture();
            // Crossing monitors or saving a large area can copy tens of megabytes.
            var currentSnapshot = snapshot;
            if (currentSnapshot == null) return;
            var crop = Task.Run(() => currentSnapshot.Copy(selectedArea));
            _ = CompleteAsync(crop, selectedArea, choice);
        }

        internal bool AttachEditor(Action<CaptureTool> invoke, out CaptureToolbar toolbar, out DrawingRect toolbarBounds, out IntPtr owner)
        {
            toolbar = null;
            toolbarBounds = DrawingRect.Empty;
            owner = IntPtr.Zero;
            if (closed || !submitting || editorInvoke != null) return false;
            foreach (var overlay in overlays)
            {
                if (!overlay.TryGetToolbar(out toolbar, out toolbarBounds, out owner)) continue;
                editorInvoke = invoke;
                return true;
            }
            return false;
        }

        private async Task CompleteAsync(Task<BitmapSource> crop, DrawingRect selectedArea, CaptureTool choice)
        {
            BitmapSource image;
            try
            {
                image = await crop;
            }
            catch (Exception error)
            {
                if (closed) return;
                Dispose();
                DesktopDialog.Show("截图未完成", error.Message);
                return;
            }
            if (closed)
            {
                if (image != null) MemoryReclaimer.ImagesReleased((long)image.PixelWidth * image.PixelHeight);
                return;
            }
            // Leave the composed monitor frames visible until the next surface has opened.
            complete(image, selectedArea, choice, Stop);
        }

        public void Dispose()
        {
            if (closed) return;
            // The editor must detach its native owner before these monitor HWNDs are destroyed.
            closed = true;
            editorInvoke = null;
            try { complete(null, DrawingRect.Empty, CaptureTool.Cancel, CloseOverlays); }
            finally { CloseOverlays(); }
        }

        private void Stop()
        {
            if (closed) return;
            closed = true;
            editorInvoke = null;
            CloseOverlays();
        }

        private void CloseOverlays()
        {
            long pixels = 0;
            if (snapshot != null)
                foreach (var display in displays) pixels += (long)display.Bounds.Width * display.Bounds.Height;
            HideMagnifier();
            dragOverlay = null;
            sharedToolbar = null;
            snapshot = null;
            foreach (var overlay in overlays)
                if (overlay.Surface.IsMouseCaptured) overlay.Surface.ReleaseMouseCapture();
            if (overlays.Count > 0)
            {
                foreach (var overlay in overlays) overlay.Dispose();
                overlays.Clear();
                MemoryReclaimer.SurfacesReleased();
            }
            if (captureEntered)
            {
                captureEntered = false;
                MemoryReclaimer.ExitCapture();
            }
            if (pixels > 0) MemoryReclaimer.ImagesReleased(pixels);
        }

        private static HwndSourceParameters BuildOverlayParameters(DrawingRect bounds)
        {
            const int Popup = unchecked((int)0x80000000);
            const int TopmostToolWindow = 0x00000008 | 0x00000080;
            // HWND creation accepts physical screen coordinates and picks the DPI for this monitor.
            var parameters = new HwndSourceParameters("选取截图区域", bounds.Width, bounds.Height)
            {
                WindowStyle = Popup,
                ExtendedWindowStyle = TopmostToolWindow
            };
            parameters.SetPosition(bounds.Left, bounds.Top);
            return parameters;
        }

        private sealed class SelectionOverlay : IDisposable
        {
            private const int DisableTransitions = 3;
            private const int Cloak = 13;
            private readonly HwndSource source;
            private readonly Grid root;
            private readonly Image backdrop;
            private readonly Canvas toolHost;
            private CaptureToolbar toolbar;
            private DrawingRect selected;
            private bool showTools;
            private bool staged;

            internal SelectionOverlay(CaptureSelection selection, CaptureDisplay display, bool transparentFallback = false)
            {
                Display = display;
                root = new Grid { ClipToBounds = true, SnapsToDevicePixels = true };
                backdrop = new Image { Stretch = Stretch.Fill, IsHitTestVisible = false };
                RenderOptions.SetBitmapScalingMode(backdrop, BitmapScalingMode.NearestNeighbor);
                root.Children.Add(backdrop);
                Surface = new SelectionSurface(display.Bounds);
                root.Children.Add(Surface);
                toolHost = new Canvas { Visibility = Visibility.Collapsed };
                root.Children.Add(toolHost);
                root.SizeChanged += (sender, args) => PlaceTools();

                Surface.MouseLeftButtonDown += (sender, args) => { selection.Down(this, args); args.Handled = true; };
                Surface.MouseMove += (sender, args) => selection.Move(this, args);
                Surface.MouseLeftButtonUp += (sender, args) => { selection.Up(this, args); args.Handled = true; };
                Surface.LostMouseCapture += (sender, args) =>
                {
                    if (!ReferenceEquals(selection.dragOverlay, this)) return;
                    selection.dragOverlay = null;
                    selection.Redraw();
                };
                root.PreviewMouseRightButtonDown += (sender, args) => { args.Handled = true; selection.Submit(CaptureTool.Cancel); };
                root.PreviewKeyDown += (sender, args) =>
                {
                    if (args.Key == Key.Escape) { args.Handled = true; selection.Submit(CaptureTool.Cancel); }
                    if (args.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && !selection.submitting)
                    {
                        args.Handled = true;
                        if (!args.IsRepeat) selection.CopySelection();
                    }
                    if (args.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None && !(args.OriginalSource is Button))
                    {
                        args.Handled = true;
                        selection.Submit(CaptureTool.Confirm);
                    }
                };
                var parameters = BuildOverlayParameters(display.Bounds);
                parameters.UsesPerPixelOpacity = transparentFallback;
                using (new PhysicalDpiScope()) source = new HwndSource(parameters);
                try
                {
                    // Avoid retaining full-screen GPU buffers after selection. Only this
                    // monitor's temporary overlay changes renderer, including the fallback.
                    source.CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
                    source.AddHook((IntPtr handle, int message, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                    {
                        const int CloseMessage = 0x0010;
                        const int DisplayChangeMessage = 0x007E;
                        if ((message == CloseMessage || message == DisplayChangeMessage) && !selection.closed)
                        {
                            handled = message == CloseMessage;
                            source.Dispatcher.BeginInvoke(new Action(selection.Dispose));
                        }
                        return IntPtr.Zero;
                    });
                    SetDwmFlag(DisableTransitions, true);
                }
                catch
                {
                    source.Dispose();
                    throw;
                }
            }

            internal CaptureDisplay Display { get; }
            internal SelectionSurface Surface { get; }

            internal void SetFrame(BitmapSource frame)
            {
                // Bind the frozen pixels before the visual can submit any frame to its HWND.
                backdrop.Source = frame;
                source.RootVisual = root;
                var transform = source.CompositionTarget.TransformFromDevice;
                var size = transform.Transform(new Vector(Display.Bounds.Width, Display.Bounds.Height));
                var layout = new Size(size.X, size.Y);
                root.Measure(layout);
                root.Arrange(new Rect(layout));
            }

            [DllImport("user32.dll")]
            private static extern bool ShowWindow(IntPtr window, int command);

            [DllImport("user32.dll")]
            private static extern bool SetForegroundWindow(IntPtr window);

            [DllImport("dwmapi.dll")]
            private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

            [DllImport("dwmapi.dll")]
            private static extern int DwmFlush();

            private bool SetDwmFlag(int attribute, bool enabled)
            {
                int value = enabled ? 1 : 0;
                return DwmSetWindowAttribute(source.Handle, attribute, ref value, sizeof(int)) >= 0;
            }

            internal bool Stage()
            {
                // Cloaked HWNDs still get composed, but their initial backing surfaces stay hidden.
                staged = SetDwmFlag(Cloak, true);
                if (staged) ShowWindow(source.Handle, 4); // SW_SHOWNOACTIVATE
                return staged;
            }

            internal static void WaitForDesktopFrame() => DwmFlush();

            internal bool Reveal()
            {
                if (staged) return SetDwmFlag(Cloak, false);
                ShowWindow(source.Handle, 4); // SW_SHOWNOACTIVATE
                return true;
            }

            internal DrawingPoint PointerPixel(MouseEventArgs args)
            {
                var point = Surface.PointToScreen(args.GetPosition(Surface));
                return new DrawingPoint((int)Math.Round(point.X), (int)Math.Round(point.Y));
            }

            internal void Activate()
            {
                SetForegroundWindow(source.Handle);
                Surface.Focus();
            }

            public void Dispose()
            {
                backdrop.Source = null;
                toolHost.Children.Clear();
                root.Children.Clear();
                if (!source.IsDisposed)
                {
                    source.RootVisual = null;
                    source.Dispose();
                }
            }

            internal bool TryGetToolbar(out CaptureToolbar control, out DrawingRect bounds, out IntPtr owner)
            {
                control = null;
                bounds = DrawingRect.Empty;
                owner = IntPtr.Zero;
                if (!showTools || toolbar == null) return false;
                root.UpdateLayout();
                if (toolbar.ActualWidth <= 0 || toolbar.ActualHeight <= 0) return false;
                var start = toolbar.PointToScreen(new Point());
                var end = toolbar.PointToScreen(new Point(toolbar.ActualWidth, toolbar.ActualHeight));
                control = toolbar;
                bounds = DrawingRect.FromLTRB((int)Math.Round(start.X), (int)Math.Round(start.Y),
                    (int)Math.Round(end.X), (int)Math.Round(end.Y));
                owner = source.Handle;
                return true;
            }

            internal void PrewarmToolbar(CaptureToolbar control)
            {
                if (control == null) return;
                MountToolbar(control);
                control.MaxWidth = Math.Max(1, Math.Max(Surface.ActualWidth, root.RenderSize.Width) - 12);
                control.Measure(new Size(control.MaxWidth, double.PositiveInfinity));
                control.Arrange(new Rect(control.DesiredSize));
            }

            private void MountToolbar(CaptureToolbar control)
            {
                if (ReferenceEquals(toolbar, control) && ReferenceEquals(control.Parent, toolHost)) return;
                if (control.Parent is Panel previous && !ReferenceEquals(previous, toolHost))
                    previous.Children.Remove(control);
                if (!toolHost.Children.Contains(control))
                {
                    toolHost.Children.Clear();
                    toolHost.Children.Add(control);
                }
                toolbar = control;
            }

            internal void ShowArea(DrawingRect area, bool withTools, CaptureToolbar control)
            {
                Surface.ShowArea(area);
                if (withTools && control != null) MountToolbar(control);
                if (selected == area && showTools == withTools) return;
                selected = area;
                showTools = withTools;
                var visibility = showTools ? Visibility.Visible : Visibility.Collapsed;
                if (toolHost.Visibility != visibility) toolHost.Visibility = visibility;
                if (showTools) PlaceTools();
            }

            private void PlaceTools()
            {
                if (!showTools || toolbar == null || Surface.ActualWidth <= 0 || Surface.ActualHeight <= 0) return;
                double maxWidth = Math.Max(1, Surface.ActualWidth - 12);
                if (toolbar.MaxWidth != maxWidth) toolbar.MaxWidth = maxWidth;
                if (!toolbar.IsMeasureValid || toolbar.DesiredSize.Width <= 0 || toolbar.DesiredSize.Height <= 0)
                    toolbar.Measure(new Size(maxWidth, double.PositiveInfinity));
                var position = ToolbarPosition(Surface.ToLocal(selected), Surface.RenderSize, toolbar.DesiredSize);
                Canvas.SetLeft(toolbar, position.X);
                Canvas.SetTop(toolbar, position.Y);
            }
        }

        private static Point ToolbarPosition(Rect selection, Size viewport, Size tools)
        {
            const double edge = 6, gap = 6, inset = 12;
            double maxX = Math.Max(edge, viewport.Width - tools.Width - edge);
            double bottom = Math.Min(selection.Bottom, viewport.Height);
            if (bottom + gap + tools.Height + edge <= viewport.Height)
            {
                double x = Math.Max(edge, Math.Min(selection.Right - tools.Width, maxX));
                return new Point(x, bottom + gap);
            }
            if (selection.Top >= tools.Height + gap + edge)
            {
                double x = Math.Max(edge, Math.Min(selection.Right - tools.Width, maxX));
                return new Point(x, selection.Top - tools.Height - gap);
            }
            // Full-height selection: keep the toolbar inside the bottom-right corner, clear of the border handle.
            double insideMaxX = Math.Max(edge, viewport.Width - tools.Width - inset);
            double insideX = Math.Max(edge, Math.Min(selection.Right - tools.Width - inset, insideMaxX));
            double insideY = Math.Max(edge, Math.Min(bottom - tools.Height - inset, viewport.Height - tools.Height - inset));
            return new Point(insideX, insideY);
        }

        private sealed class SelectionSurface : FrameworkElement
        {
            private static readonly Brush Shade = FrozenBrush(Color.FromArgb(124, 12, 18, 28));
            private static readonly Brush BorderBrush = FrozenBrush(Color.FromRgb(56, 128, 214));
            private static readonly Pen Outline = CreateOutline();
            private static readonly Typeface LabelTypeface = new Typeface("Segoe UI");
            private readonly DrawingRect bounds;
            private readonly DrawingVisual topShade = new DrawingVisual();
            private readonly DrawingVisual bottomShade = new DrawingVisual();
            private readonly DrawingVisual leftShade = new DrawingVisual();
            private readonly DrawingVisual rightShade = new DrawingVisual();
            private readonly DrawingVisual chromeLayer = new DrawingVisual();
            internal CaptureMagnifier Magnifier { get; }
            private DrawingRect selection;
            private DispatcherOperation renderRequest;
            private Rect topRect, bottomRect, leftRect, rightRect;
            private DrawingRect labelDimensions;
            private double labelPixelsPerDip;
            private FormattedText label;

            internal SelectionSurface(DrawingRect bounds)
            {
                this.bounds = bounds;
                Focusable = true;
                Cursor = Cursors.Cross;
                AddVisualChild(topShade);
                AddVisualChild(bottomShade);
                AddVisualChild(leftShade);
                AddVisualChild(rightShade);
                AddVisualChild(chromeLayer);
                Magnifier = new CaptureMagnifier(bounds);
                AddVisualChild(Magnifier);
            }

            protected override int VisualChildrenCount => 6;
            protected override Visual GetVisualChild(int index)
            {
                switch (index)
                {
                    case 0: return topShade;
                    case 1: return bottomShade;
                    case 2: return leftShade;
                    case 3: return rightShade;
                    case 4: return chromeLayer;
                    case 5: return Magnifier;
                    default: throw new ArgumentOutOfRangeException(nameof(index));
                }
            }

            internal void ShowArea(DrawingRect area)
            {
                var visible = DrawingRect.Intersect(bounds, area);
                var updated = visible.Width > 0 && visible.Height > 0 ? area : DrawingRect.Empty;
                if (selection == updated) return;
                selection = updated;
                if (renderRequest == null)
                    renderRequest = Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(Paint));
            }

            internal Rect ToLocal(DrawingRect rect)
            {
                double x = ActualWidth / bounds.Width;
                double y = ActualHeight / bounds.Height;
                return new Rect((rect.Left - bounds.Left) * x, (rect.Top - bounds.Top) * y,
                    rect.Width * x, rect.Height * y);
            }

            protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
            {
                base.OnRenderSizeChanged(sizeInfo);
                // Size is arranged before the prepaint. Later pointer updates keep layout untouched.
                renderRequest?.Abort();
                Paint();
            }

            protected override HitTestResult HitTestCore(PointHitTestParameters hit)
            {
                return new Rect(RenderSize).Contains(hit.HitPoint) ? new PointHitTestResult(this, hit.HitPoint) : null;
            }

            private void Paint()
            {
                renderRequest = null;
                var viewport = new Rect(RenderSize);
                var visible = DrawingRect.Intersect(bounds, selection);
                if (visible.Width <= 0 || visible.Height <= 0)
                {
                    UpdateShade(topShade, ref topRect, viewport);
                    UpdateShade(bottomShade, ref bottomRect, Rect.Empty);
                    UpdateShade(leftShade, ref leftRect, Rect.Empty);
                    UpdateShade(rightShade, ref rightRect, Rect.Empty);
                    using (chromeLayer.RenderOpen()) { }
                    return;
                }

                var hole = ToLocal(visible);
                UpdateShade(topShade, ref topRect, ShadeRect(0, 0, viewport.Width, hole.Top));
                UpdateShade(bottomShade, ref bottomRect, ShadeRect(0, hole.Bottom, viewport.Width, viewport.Bottom - hole.Bottom));
                UpdateShade(leftShade, ref leftRect, ShadeRect(0, hole.Top, hole.Left, hole.Height));
                UpdateShade(rightShade, ref rightRect, ShadeRect(hole.Right, hole.Top, viewport.Right - hole.Right, hole.Height));

                using (var drawing = chromeLayer.RenderOpen())
                {
                    var local = ToLocal(selection);
                    DrawOutline(drawing, hole, visible);
                    for (int x = 0; x < 3; x++)
                        for (int y = 0; y < 3; y++)
                            if (x != 1 || y != 1)
                                drawing.DrawRectangle(Brushes.White, Outline,
                                    new Rect(local.Left + x * local.Width / 2 - 2.5, local.Top + y * local.Height / 2 - 2.5, 5, 5));

                    if (bounds.Contains(selection.Location))
                        PaintLabel(drawing, local);
                }
            }

            private static Rect ShadeRect(double x, double y, double width, double height) =>
                width > 0 && height > 0 ? new Rect(x, y, width, height) : Rect.Empty;

            private static void UpdateShade(DrawingVisual layer, ref Rect current, Rect next)
            {
                if (current == next) return;
                current = next;
                using (var drawing = layer.RenderOpen())
                    if (!next.IsEmpty) drawing.DrawRectangle(Shade, null, next);
            }

            private void PaintLabel(DrawingContext drawing, Rect local)
            {
                var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
                if (label == null || labelDimensions.Width != selection.Width || labelDimensions.Height != selection.Height || labelPixelsPerDip != dpi)
                {
                    label = new FormattedText(selection.Width + " × " + selection.Height,
                        CultureInfo.CurrentCulture, FlowDirection.LeftToRight, LabelTypeface, 12, Brushes.White, dpi);
                    labelDimensions = selection;
                    labelPixelsPerDip = dpi;
                }

                var start = new Point(local.Left + 6, (local.Top > label.Height + 10 ? local.Top - label.Height - 7 : local.Top + 5));
                drawing.DrawRoundedRectangle(Shade, null, new Rect(start.X - 4, start.Y - 2, label.Width + 8, label.Height + 4), 3, 3);
                drawing.DrawText(label, start);
            }

            private void DrawOutline(DrawingContext drawing, Rect hole, DrawingRect visible)
            {
                // Keep the outline inside the crop, including the outermost pixel of a monitor.
                double vertical = Math.Min(1.5, hole.Width);
                double horizontal = Math.Min(1.5, hole.Height);
                if (visible.Left == selection.Left)
                    drawing.DrawRectangle(BorderBrush, null, new Rect(hole.Left, hole.Top, vertical, hole.Height));
                if (visible.Right == selection.Right)
                    drawing.DrawRectangle(BorderBrush, null, new Rect(hole.Right - vertical, hole.Top, vertical, hole.Height));
                if (visible.Top == selection.Top)
                    drawing.DrawRectangle(BorderBrush, null, new Rect(hole.Left, hole.Top, hole.Width, horizontal));
                if (visible.Bottom == selection.Bottom)
                    drawing.DrawRectangle(BorderBrush, null, new Rect(hole.Left, hole.Bottom - horizontal, hole.Width, horizontal));
            }

            private static Brush FrozenBrush(Color color)
            {
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                return brush;
            }

            private static Pen CreateOutline()
            {
                var pen = new Pen(FrozenBrush(Color.FromRgb(86, 159, 246)), 1);
                pen.Freeze();
                return pen;
            }
        }
    }
}
