using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace KimNotes.Windows.Notes
{
    // A click-through halo. No extra pixels in the note's HWND, so
    // hit testing, saved bounds and docking all use the visible card as before.
    internal sealed class NoteShadow
    {
        private const int Popup = unchecked((int)0x80000000);
        private const int Transparent = 0x20, ToolWindow = 0x80, NoActivate = 0x08000000;
        private const int WindowPosChanged = 0x0047, Moving = 0x0216, EnterSizeMove = 0x0231, ExitSizeMove = 0x0232, NextWindow = 2;
        private const uint NoZOrder = 0x0004, KeepOwnerAndFocus = 0x0210, Show = 0x0040, HideOnly = 0x0080 | 0x0003;
        private const double Padding = 22;

        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, int command);
        [DllImport("user32.dll")] private static extern IntPtr BeginDeferWindowPos(int count);
        [DllImport("user32.dll")] private static extern IntPtr DeferWindowPos(IntPtr batch, IntPtr hwnd, IntPtr after,
            int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] private static extern bool EndDeferWindowPos(IntPtr batch);

        private readonly Window note;
        private readonly Border frame;
        private readonly ContainerVisual halo = new ContainerVisual();
        private readonly DrawingVisual shape = new DrawingVisual();
        private HwndSource source, layer;
        private int drawnWidth, drawnHeight, padX, padY;
        private Tiles drawnTiles;
        private double surfaceOpacity = 1;
        private bool resizing, dragging, inSizeMove, shown, disabled, movingTogether;

        internal static DropShadowEffect CreateEffect() => new DropShadowEffect
        {
            Color = Color.FromRgb(8, 13, 23), Opacity = 0.18,
            BlurRadius = 21, ShadowDepth = 3, Direction = 270
        };

        internal NoteShadow(Window note, Border frame)
        {
            this.note = note;
            this.frame = frame;
            halo.Children.Add(shape);
            RenderOptions.SetBitmapScalingMode(shape, BitmapScalingMode.NearestNeighbor);
            note.SourceInitialized += (sender, args) =>
            {
                source = HwndSource.FromHwnd(new WindowInteropHelper(note).Handle);
                source?.AddHook(OnMessage);
            };
            note.Loaded += (sender, args) => Update();
            note.DpiChanged += (sender, args) => Update();
            note.StateChanged += (sender, args) => Update();
            note.IsVisibleChanged += (sender, args) => Update();
            note.Closed += (sender, args) => DisposeLayer();
        }

        private IntPtr OnMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message == EnterSizeMove)
            {
                inSizeMove = true;
                return IntPtr.Zero;
            }
            if (message == Moving && inSizeMove)
            {
                // Native DragMove updates only the note HWND inside win32k/DWM; hide the
                // separate shadow HWND once movement begins so the two HWNDs never ghost.
                if (!dragging)
                {
                    dragging = true;
                    Update();
                }
                return IntPtr.Zero;
            }
            if (message == ExitSizeMove)
            {
                inSizeMove = false;
                if (dragging)
                {
                    dragging = false;
                    Update();
                }
                return IntPtr.Zero;
            }
            // Pinning can change the stacking order without moving the window.
            if (message == WindowPosChanged && !resizing && !dragging && !movingTogether) Update();
            return IntPtr.Zero;
        }

        // During a title drag only the origin changes. Submit both HWNDs in
        // one operation instead of moving the shadow inside the owner's move.
        internal bool TryMoveTogether(IntPtr hwnd, int x, int y)
        {
            if (!shown || resizing || dragging || disabled || layer == null || layer.IsDisposed ||
                GetWindow(hwnd, NextWindow) != layer.Handle) return false;

            const uint noSize = 0x0001, moveOnly = KeepOwnerAndFocus | NoZOrder | noSize;
            var batch = BeginDeferWindowPos(2);
            if (batch == IntPtr.Zero) return false;
            batch = DeferWindowPos(batch, hwnd, IntPtr.Zero, x, y, 0, 0, moveOnly);
            if (batch == IntPtr.Zero) return false;
            batch = DeferWindowPos(batch, layer.Handle, IntPtr.Zero, x - padX, y - padY, 0, 0, moveOnly);
            if (batch == IntPtr.Zero) return false;

            movingTogether = true;
            try { return EndDeferWindowPos(batch); }
            finally { movingTogether = false; }
        }

        // Live edge drags can draw on a stationary preview while the real
        // window hasn't moved yet. Only paint the shadow at the final bounds.
        internal void SetSurfaceOpacity(double value)
        {
            double clamped = Math.Max(0, Math.Min(1, value));
            if (Math.Abs(surfaceOpacity - clamped) < 0.0001) return;
            surfaceOpacity = clamped;
            double factor = SurfaceFactor();
            if (factor <= 0.01 || note.Opacity == 0)
            {
                if (shown) Update();
                return;
            }
            if (shown && layer != null && !layer.IsDisposed) halo.Opacity = note.Opacity * factor;
            else Update();
        }

        private double SurfaceFactor() =>
            surfaceOpacity >= 0.999 ? 1.0 : surfaceOpacity <= 0.22 ? 0.0 : Math.Pow((surfaceOpacity - 0.20) / 0.80, 1.35);

        private double EffectiveOpacity() => note.Opacity * SurfaceFactor();

        internal void SetResizing(bool value)
        {
            if (resizing == value) return;
            resizing = value;
            Update();
        }

        private void Update()
        {
            if (disabled || source == null || source.IsDisposed) return;
            double factor = SurfaceFactor();
            if (resizing || dragging || !note.IsLoaded || !note.IsVisible || note.WindowState != WindowState.Normal ||
                note.Opacity == 0 || factor <= 0.01 || SystemParameters.HighContrast)
            {
                if (shown && layer != null && !layer.IsDisposed)
                    NotePlacement.SetWindowPos(layer.Handle, IntPtr.Zero, 0, 0, 0, 0, KeepOwnerAndFocus | NoZOrder | HideOnly);
                shown = false;
                return;
            }

            var hwnd = source.Handle;
            if (!NotePlacement.GetWindowRect(hwnd, out var bounds) ||
                bounds.Right <= bounds.Left || bounds.Bottom <= bounds.Top) return;
            var dpi = VisualTreeHelper.GetDpi(note);
            padX = (int)Math.Ceiling(Padding * dpi.DpiScaleX);
            padY = (int)Math.Ceiling(Padding * dpi.DpiScaleY);
            int x = bounds.Left - padX, y = bounds.Top - padY;
            int width = bounds.Right - bounds.Left + 2 * padX, height = bounds.Bottom - bounds.Top + 2 * padY;
            if (layer == null)
            {
                try
                {
                    layer = new HwndSource(new HwndSourceParameters("KimNotes Shadow", width, height)
                    {
                        WindowStyle = Popup, PositionX = x, PositionY = y,
                        ExtendedWindowStyle = Transparent | ToolWindow | NoActivate, UsesPerPixelOpacity = true
                    });
                    // The shadow has its own HWND and does not inherit its owner's rendering mode.
                    if (source.CompositionTarget.RenderMode == RenderMode.SoftwareOnly)
                        layer.CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
                    layer.DpiChanged += (sender, args) => args.Handled = true;
                    var scale = layer.CompositionTarget.TransformFromDevice;
                    // Both the shared tiles and the HWND bounds use device pixels.
                    halo.Transform = new ScaleTransform(scale.M11, scale.M22);
                    layer.RootVisual = halo;
                }
                catch (Win32Exception error)
                {
                    DisposeLayer();
                    Program.LogError(error);
                    return;
                }
            }

            if (layer.IsDisposed) return;
            if (drawnTiles == null || !drawnTiles.Matches(dpi, frame.CornerRadius.TopLeft))
            {
                drawnTiles = Tiles.Get(dpi, frame.CornerRadius.TopLeft);
                drawnWidth = 0;
            }
            if (width != drawnWidth || height != drawnHeight)
            {
                using (var drawing = shape.RenderOpen()) drawnTiles.Draw(drawing, width, height);
                drawnWidth = width;
                drawnHeight = height;
            }
            halo.Opacity = note.Opacity * factor;
            // An owned popup must sit above its owner and can be raised alone
            // on pinning. Place this non-activating layer immediately below the note.
            var flags = KeepOwnerAndFocus | (shown ? 0 : Show);
            if (GetWindow(hwnd, NextWindow) == layer.Handle) flags |= NoZOrder;
            shown = NotePlacement.SetWindowPos(layer.Handle, hwnd, x, y, width, height, flags);
        }

        // Blur one small sample per DPI/radius. Never cache a full-window
        // surface or let the cache grow with the number of windows or resizes.
        internal sealed class Tiles
        {
            [ThreadStatic] private static List<Tiles> cache;
            private readonly BitmapSource[] parts = new BitmapSource[9];
            private readonly DpiScale dpi;
            private readonly double radius;
            private readonly int cornerX, cornerY;

            internal bool Matches(DpiScale scale, double r) =>
                dpi.DpiScaleX == scale.DpiScaleX && dpi.DpiScaleY == scale.DpiScaleY && radius == r;

            internal static Tiles Get(DpiScale scale, double r)
            {
                cache ??= new List<Tiles>();
                foreach (var item in cache)
                    if (item.Matches(scale, r)) return item;
                var tiles = new Tiles(scale, r);
                if (cache.Count == 8) cache.RemoveAt(0);
                cache.Add(tiles);
                return tiles;
            }

            private Tiles(DpiScale scale, double r)
            {
                dpi = scale;
                radius = r;
                var effect = CreateEffect();
                var sample = new DrawingVisual { Effect = effect };
                double x = dpi.DpiScaleX, y = dpi.DpiScaleY;
                int padX = (int)Math.Ceiling(Padding * x), padY = (int)Math.Ceiling(Padding * y);
                double reach = radius + effect.BlurRadius + effect.ShadowDepth;
                cornerX = padX + (int)Math.Ceiling(reach * x);
                cornerY = padY + (int)Math.Ceiling(reach * y);
                int w = cornerX * 2 + 1, h = cornerY * 2 + 1;
                var card = new Rect(padX / x, padY / y, (w - padX * 2) / x, (h - padY * 2) / y);
                var mask = new ContainerVisual
                {
                    Clip = new CombinedGeometry(GeometryCombineMode.Exclude,
                        new RectangleGeometry(new Rect(0, 0, w / x, h / y)), new RectangleGeometry(card, r, r))
                };
                card.Inflate(-1, -1);
                using (var dc = sample.RenderOpen())
                    dc.DrawRoundedRectangle(Brushes.Black, null, card, r - 1, r - 1);
                mask.Children.Add(sample);
                var bitmap = new RenderTargetBitmap(w, h, 96 * x, 96 * y, PixelFormats.Pbgra32);
                bitmap.Render(mask);
                bitmap.Freeze();
                for (int i = 0; i < parts.Length; i++)
                {
                    if (i == 4) continue; // Leave the entire center transparent.
                    int col = i % 3, row = i / 3;
                    var rect = new Int32Rect(col == 0 ? 0 : cornerX + col - 1, row == 0 ? 0 : cornerY + row - 1,
                        col == 1 ? 1 : cornerX, row == 1 ? 1 : cornerY);
                    var part = new CroppedBitmap(bitmap, rect);
                    part.Freeze();
                    parts[i] = part;
                }
            }

            internal void Draw(DrawingContext drawing, int width, int height)
            {
                if (width >= 2 * cornerX && height >= 2 * cornerY)
                {
                    for (int i = 0; i < parts.Length; i++)
                    {
                        if (i == 4) continue;
                        int col = i % 3, row = i / 3;
                        drawing.DrawImage(parts[i], new Rect(col == 0 ? 0 : col == 1 ? cornerX : width - cornerX,
                            row == 0 ? 0 : row == 1 ? cornerY : height - cornerY,
                            col == 1 ? width - 2 * cornerX : cornerX, row == 1 ? height - 2 * cornerY : cornerY));
                    }
                    return;
                }

                // Crop inner tile edges instead of scaling down the rounded cutout when a note is rolled up.
                int x = Math.Min(cornerX, width / 2), y = Math.Min(cornerY, height / 2);
                int midW = Math.Max(0, width - 2 * x), midH = Math.Max(0, height - 2 * y);
                for (int i = 0; i < parts.Length; i++)
                {
                    if (i == 4) continue;
                    int col = i % 3, row = i / 3;
                    double destX = col == 0 ? 0 : col == 1 ? x : width - x;
                    double destY = row == 0 ? 0 : row == 1 ? y : height - y;
                    double destW = col == 1 ? midW : x;
                    double destH = row == 1 ? midH : y;
                    if (destW <= 0 || destH <= 0) continue;

                    double drawX = col == 0 ? 0 : col == 1 ? x : width - cornerX;
                    double drawY = row == 0 ? 0 : row == 1 ? y : height - cornerY;
                    double drawW = col == 1 ? midW : cornerX;
                    double drawH = row == 1 ? midH : cornerY;
                    drawing.PushClip(new RectangleGeometry(new Rect(destX, destY, destW, destH)));
                    drawing.DrawImage(parts[i], new Rect(drawX, drawY, drawW, drawH));
                    drawing.Pop();
                }
            }
        }

        private void ReleaseLayer()
        {
            shown = false;
            drawnWidth = drawnHeight = 0;
            if (layer == null) return;
            layer.Dispose();
            layer = null;
            Presentation.MemoryReclaimer.SurfacesReleased();
        }

        private void DisposeLayer()
        {
            disabled = true;
            if (source != null && !source.IsDisposed) source.RemoveHook(OnMessage);
            ReleaseLayer();
        }
    }
}
