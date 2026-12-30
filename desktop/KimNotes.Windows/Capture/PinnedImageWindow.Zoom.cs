using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using KimNotes.Windows.Notes;
using KimNotes.Windows.Presentation;
using DrawingPoint = System.Drawing.Point;
using DrawingRect = System.Drawing.Rectangle;
using DrawingSize = System.Drawing.Size;

namespace KimNotes.Windows.Capture
{
    internal sealed partial class PinnedImageWindow
    {
        private enum HandoffState { None, ReplacingSurface, FinishingToOwner }

        private const double WheelTauMs = 34;
        private const double PrecisionWheelTauMs = 18;
        private const int PivotJitterPixels = 2;
        private const int SurfaceRetireMinFrames = 2;
        private const int SurfaceRetireMinMsGpu = 40;
        private const int SurfaceRetireMinMsSoft = 95;
        private const int OwnerRetireMinFrames = 3;
        private const int OwnerRetireMinMsGpu = 65;
        private const int OwnerRetireMinMsSoft = 130;

        private readonly DispatcherTimer zoomIdle = new DispatcherTimer(DispatcherPriority.Input)
            { Interval = TimeSpan.FromMilliseconds(280) };
        private readonly Stopwatch handoffClock = new Stopwatch();
        private DrawingRect zoomArea, zoomOrigin, surfaceBounds, ownerBounds, previousBounds;
        private DrawingPoint zoomPivot;
        private DrawingSize zoomSource;
        private int dragWheelDelta;
        private double wheelStart, wheelGoal;
        private double zoomTauMs = WheelTauMs;
        private TimeSpan lastZoomFrame;
        private bool animatingZoom;
        private HwndSource zoomSurface, previousSurface;
        private MatrixTransform ownerZoom;
        private HandoffState handoffState;
        private int handoffFrames;

        private double WheelTarget(int delta, double fit)
        {
            if (!zoomIdle.IsEnabled) wheelStart = wheelGoal = Math.Min(zoom, fit);
            double previous = wheelGoal;
            wheelGoal = FittedWheelZoom(previous, delta, fit);
            if (fit >= 1 && Math.Abs(delta) >= 120 && Math.Abs(wheelGoal - 1) < 0.015) wheelGoal = 1;

            // A second reversal can cross the origin while the visible frame is
            // still on the other side. Start a fresh burst at that frame.
            bool wrongWay = (wheelGoal - displayedZoom) * delta < 0;
            if (wrongWay && (displayedZoom - wheelStart) * delta > 0)
            {
                wheelStart = displayedZoom;
                wheelGoal = FittedWheelZoom(wheelStart, delta, fit);
                return wheelGoal;
            }

            // Unwind only the visible part of a burst. Keep the wheel goal
            // independent so equal forward/backward steps return to the start.
            bool returning = (previous - wheelGoal) * (wheelGoal - wheelStart) > 0;
            if (!returning || (!wrongWay && zoom == previous)) return wheelGoal;
            double from = delta < 0 ? Math.Min(zoom, displayedZoom) : Math.Max(zoom, displayedZoom);
            return wheelStart + (from - wheelStart) * ((wheelGoal - wheelStart) / (previous - wheelStart));
        }

        private void QueueZoom(int delta, DrawingPoint pivot)
        {
            if (!zoomIdle.IsEnabled)
            {
                if (zoomSurface == null) ownerBounds = surfaceBounds = positionedBounds;
                zoomArea = CaptureScreen.DisplayNear(pivot, CaptureScreen.GetDisplays()).WorkArea;
                zoomSource = new DrawingSize(document.Source.PixelWidth, document.Source.PixelHeight);
            }

            double target = WheelTarget(delta, FitZoom(zoomArea, zoomSource));
            if (target == zoom) return;

            zoom = target;
            zoomTauMs = Math.Abs(delta) < 100 ? PrecisionWheelTauMs : WheelTauMs;
            // Ignore tiny 1-2px hand jitter on the mouse while scrolling so the
            // unrounded anchor doesn't walk by rounding error between notches.
            if (zoomOrigin.IsEmpty ||
                Math.Abs(pivot.X - zoomPivot.X) > PivotJitterPixels ||
                Math.Abs(pivot.Y - zoomPivot.Y) > PivotJitterPixels)
            {
                zoomOrigin = positionedBounds;
                zoomPivot = pivot;
            }

            if (zoomSurface != null && !zoomIdle.IsEnabled)
            {
                // More input arrived during the owner handover. Reuse the warm
                // preview surface seamlessly without tearing it down.
                SetZoomOwnerVisible(false);
                if (previousSurface != null)
                {
                    handoffState = HandoffState.ReplacingSurface;
                    handoffFrames = 0;
                    handoffClock.Restart();
                }
                else
                {
                    handoffState = HandoffState.None;
                    handoffFrames = 0;
                    handoffClock.Reset();
                }
            }
            zoomIdle.Stop();
            zoomIdle.Start();
            StartZoomFrames();
        }

        // A layered HWND temporarily shows its previous pixels at the new origin
        // during SetWindowPos. Do not move one containing a visible bitmap.
        private void ExtendZoomPreview()
        {
            const int popup = unchecked((int)0x80000000), noActivate = 0x08000000, toolWindow = 0x80;
            const uint showOnly = 0x0040 | 0x0010 | 0x0004 | 0x0002 | 0x0001;
            // Only allocate around the pin. If the cursor moves or a longer burst
            // outgrows this area, paint its replacement before retiring this one.
            double reserve = Math.Min(4, Math.Max(zoom * 1.25, displayedZoom * 1.55));
            var area = DrawingRect.Union(surfaceBounds, ZoomBounds(zoomArea, zoomOrigin, zoomPivot, zoomSource, reserve));
            HwndSource next = null;
            try
            {
                next = new HwndSource(new HwndSourceParameters("KimNotes Zoom", area.Width, area.Height)
                {
                    WindowStyle = popup, ExtendedWindowStyle = noActivate | toolWindow,
                    ParentWindow = host.Handle, PositionX = area.Left, PositionY = area.Top,
                    UsesPerPixelOpacity = true
                });
                next.DpiChanged += KeepRenderScale;
                next.AddHook(OnWindowMessage);
                var view = new ZoomView(this, area.Location);
                next.RootVisual = view;
                view.SyncScene(positionedBounds);
                if (!NotePlacement.SetWindowPos(next.Handle, IntPtr.Zero, 0, 0, 0, 0, showOnly))
                    throw new System.ComponentModel.Win32Exception();
                previousSurface = zoomSurface;
                previousBounds = positionedBounds;
                zoomSurface = next;
                surfaceBounds = area;
                handoffState = HandoffState.ReplacingSurface;
                handoffFrames = 0;
                handoffClock.Restart();
            }
            catch (System.ComponentModel.Win32Exception error)
            {
                next?.Dispose();
                StopZoomFrames();
                Program.LogError(error);
            }
        }

        private void StartZoomFrames()
        {
            if (animatingZoom) return;
            lastZoomFrame = TimeSpan.MinValue;
            animatingZoom = true;
            CompositionTarget.Rendering += RenderZoom;
        }

        private void RenderZoom(object sender, EventArgs args)
        {
            var now = ((RenderingEventArgs)args).RenderingTime;
            if (now == lastZoomFrame) return;
            double elapsed = lastZoomFrame == TimeSpan.MinValue ? 14 : (now - lastZoomFrame).TotalMilliseconds;
            lastZoomFrame = now;
            elapsed = Math.Max(1, Math.Min(32, elapsed));

            bool software = RenderOptions.ProcessRenderMode == RenderMode.SoftwareOnly;
            if (handoffState == HandoffState.FinishingToOwner)
            {
                handoffFrames++;
                int minMs = software ? OwnerRetireMinMsSoft : OwnerRetireMinMsGpu;
                if (handoffFrames >= OwnerRetireMinFrames && handoffClock.ElapsedMilliseconds >= minMs)
                    StopZoom();
                return;
            }

            if (zoomSurface == null)
            {
                // Size the first surface for all wheel messages received before
                // this frame, so a fast burst doesn't need an immediate replacement.
                if (!IsVisible) { StopZoomFrames(); return; }
                ExtendZoomPreview();
                if (zoomSurface == null) return;
            }

            bool waitingToRetire = handoffState == HandoffState.ReplacingSurface;
            if (waitingToRetire)
            {
                handoffFrames++;
                int minMs = software ? SurfaceRetireMinMsSoft : SurfaceRetireMinMsGpu;
                if (handoffFrames >= SurfaceRetireMinFrames && handoffClock.ElapsedMilliseconds >= minMs)
                {
                    if (!zoomIdle.IsEnabled) { StopZoom(); return; }
                    previousSurface?.Dispose();
                    previousSurface = null;
                    SetZoomOwnerVisible(false);
                    handoffState = HandoffState.None;
                    handoffFrames = 0;
                    handoffClock.Reset();
                    waitingToRetire = false;
                }
            }

            double nextZoom;
            if (Math.Abs(zoom - displayedZoom) <= 0.001)
            {
                nextZoom = zoom;
            }
            else
            {
                double factor = 1 - Math.Exp(-elapsed / zoomTauMs);
                nextZoom = displayedZoom + (zoom - displayedZoom) * factor;
                if (Math.Abs(zoom - nextZoom) <= 0.001) nextZoom = zoom;
            }

            var bounds = ZoomBounds(zoomArea, zoomOrigin, zoomPivot, zoomSource, nextZoom);
            // A burst can outgrow the preview long before its next frame does.
            // Present every frame that fits, keeping at most two preview HWNDs.
            if (!surfaceBounds.Contains(bounds))
            {
                if (waitingToRetire) return;
                ExtendZoomPreview();
                if (!surfaceBounds.Contains(bounds)) return;
                waitingToRetire = true;
            }
            displayedZoom = nextZoom;
            if (bounds != positionedBounds)
            {
                if (waitingToRetire && !bounds.Contains(previousBounds)) SyncOutgoingFrame(bounds);
                positionedBounds = bounds;
                ((ZoomView)zoomSurface.RootVisual).SyncScene(bounds);
                FollowToolbar();
            }
            if (displayedZoom == zoom && !waitingToRetire) StopZoomFrames();
        }

        // The first handoff covers the original pin; later ones cover another
        // preview. Either can show a stale rim on shrink or a change of pivot.
        // Keep the fallback in step without moving its HWND or delaying input.
        private void SyncOutgoingFrame(DrawingRect bounds)
        {
            previousBounds = bounds;
            if (previousSurface != null)
            {
                ((ZoomView)previousSurface.RootVisual).SyncScene(bounds);
                return;
            }

            var dpi = VisualTreeHelper.GetDpi(imagePanel);
            if (ownerZoom == null) imagePanel.RenderTransform = ownerZoom = new MatrixTransform();
            ownerZoom.Matrix = new Matrix(
                (double)bounds.Width / ownerBounds.Width, 0, 0, (double)bounds.Height / ownerBounds.Height,
                (bounds.X - ownerBounds.X) / dpi.DpiScaleX, (bounds.Y - ownerBounds.Y) / dpi.DpiScaleY);
        }

        private void SetZoomOwnerVisible(bool visible)
        {
            if (ownerZoom != null)
            {
                imagePanel.ClearValue(RenderTransformProperty);
                ownerZoom = null;
            }
            imagePanel.Opacity = visible ? 1 : 0;
        }

        private void FinishZoom(bool complete)
        {
            if (!zoomIdle.IsEnabled) return;
            zoomIdle.Stop();
            if (complete)
            {
                displayedZoom = zoom;
                positionedBounds = ZoomBounds(zoomArea, zoomOrigin, zoomPivot, zoomSource, zoom);
            }
            else zoom = displayedZoom;

            UpdateScalingMode(positionedBounds.Size, zoomSource);
            if (ownerBounds != positionedBounds)
            {
                CaptureScreen.Position(this, positionedBounds);
                ownerBounds = positionedBounds;
            }
            SetZoomOwnerVisible(true);
            FollowToolbar();
            if (zoomSurface == null) { StopZoom(); return; }
            // Keep the replacement surface still without an extra full repaint while
            // the owner resizes and commits underneath; only adjust if bounds snapped.
            ((ZoomView)zoomSurface.RootVisual).SyncScene(positionedBounds);
            handoffState = HandoffState.FinishingToOwner;
            handoffFrames = 0;
            handoffClock.Restart();
            StartZoomFrames();
        }

        private void StopZoomFrames()
        {
            if (!animatingZoom) return;
            animatingZoom = false;
            CompositionTarget.Rendering -= RenderZoom;
        }

        private void StopZoom()
        {
            zoomIdle.Stop();
            StopZoomFrames();
            handoffState = HandoffState.None;
            handoffFrames = 0;
            handoffClock.Reset();
            SetZoomOwnerVisible(true);
            if (zoomSurface == null) return;
            previousSurface?.Dispose();
            previousSurface = null;
            zoomSurface.Dispose();
            zoomSurface = null;
            if (IsVisible) MemoryReclaimer.ZoomSurfaceReleased();
            else MemoryReclaimer.SurfacesReleased();
        }

        // Retained visual tree drawing the source image and vector marks once per
        // preview surface. Each animation frame updates only transforms, clip and
        // the 1px frame edges with zero per-frame geometry or bitmap allocations.
        private sealed class ZoomView : FrameworkElement
        {
            private readonly PinnedImageWindow owner;
            private readonly DrawingPoint origin;
            private readonly ContainerVisual root = new ContainerVisual();
            private readonly DrawingVisual imageLayer = new DrawingVisual();
            private readonly DrawingVisual frameLayer = new DrawingVisual();
            private readonly RectangleGeometry clip = new RectangleGeometry();
            private readonly ScaleTransform imageScale = new ScaleTransform(1, 1);
            private readonly TranslateTransform imageShift = new TranslateTransform();
            private DpiScale lastDpi;
            private DrawingRect lastPixels;
            private BitmapScalingMode lastMode = BitmapScalingMode.Unspecified;

            internal ZoomView(PinnedImageWindow owner, DrawingPoint origin)
            {
                this.owner = owner;
                this.origin = origin;
                Opacity = owner.Opacity;

                var transforms = new TransformGroup();
                transforms.Children.Add(imageScale);
                transforms.Children.Add(imageShift);
                imageLayer.Transform = transforms;
                imageLayer.Clip = clip;

                var document = owner.document;
                if (document != null)
                {
                    var bounds = document.Bounds;
                    clip.Rect = bounds;
                    using (var drawing = imageLayer.RenderOpen())
                    {
                        drawing.DrawRectangle(owner.imagePanel.Background, null, bounds);
                        drawing.DrawImage(document.Source, bounds);
                        if (document.CanUndo) document.DrawMarks(drawing);
                    }
                }

                root.Children.Add(imageLayer);
                root.Children.Add(frameLayer);
                AddVisualChild(root);

                MouseWheel += owner.OnZoom;
                MouseLeftButtonDown += owner.BeginGesture;
                MouseRightButtonDown += (sender, args) =>
                {
                    owner.FinishZoom(false);
                    var menu = owner.imagePanel.ContextMenu;
                    menu.PlacementTarget = owner.imagePanel;
                    menu.Placement = PlacementMode.MousePoint;
                    menu.IsOpen = true;
                    args.Handled = true;
                };
            }

            protected override int VisualChildrenCount => 1;

            protected override Visual GetVisualChild(int index)
            {
                if (index != 0) throw new ArgumentOutOfRangeException(nameof(index));
                return root;
            }

            internal void SyncScene(DrawingRect pixels)
            {
                var document = owner.document;
                if (document == null) return;
                var dpi = VisualTreeHelper.GetDpi(this);
                if (dpi.DpiScaleX != lastDpi.DpiScaleX || dpi.DpiScaleY != lastDpi.DpiScaleY)
                {
                    lastDpi = dpi;
                    root.Transform = new ScaleTransform(1 / dpi.DpiScaleX, 1 / dpi.DpiScaleY);
                }
                if (pixels == lastPixels) return;
                lastPixels = pixels;

                var mode = ScalingModeFor(pixels.Size, new DrawingSize(document.Source.PixelWidth, document.Source.PixelHeight));
                if (mode != lastMode)
                {
                    lastMode = mode;
                    RenderOptions.SetBitmapScalingMode(imageLayer, mode);
                }

                double left = pixels.Left - origin.X;
                double top = pixels.Top - origin.Y;
                double srcW = Math.Max(1, document.Bounds.Width);
                double srcH = Math.Max(1, document.Bounds.Height);
                imageScale.ScaleX = pixels.Width / srcW;
                imageScale.ScaleY = pixels.Height / srcH;
                imageShift.X = left;
                imageShift.Y = top;

                var rect = new Rect(left, top, pixels.Width, pixels.Height);
                using (var drawing = frameLayer.RenderOpen())
                    ImageFrame.Draw(drawing, rect, 1, 1);
            }
        }
    }
}
