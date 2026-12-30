using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DrawingPoint = System.Drawing.Point;
using DrawingRect = System.Drawing.Rectangle;

namespace KimNotes.Windows.Capture
{
    // The region selector and the eyedropper read the same centered, unfiltered pixel grid.
    internal sealed class CapturePixelLens
    {
        internal const int Side = 136;
        private const int Cells = 45;
        private const double Cell = (double)Side / Cells;
        private const int Stride = Cells * 4;
        private static readonly Pen Guide = CaptureAnnotationDocument.CreatePen(Color.FromRgb(0, 190, 132), 1);
        private readonly byte[] pixels = new byte[Stride * Cells];
        private BitmapSource display;
        private WriteableBitmap zoom;

        internal WriteableBitmap Zoom
        {
            get
            {
                if (zoom == null)
                {
                    zoom = new WriteableBitmap(Cells, Cells, 96, 96, PixelFormats.Bgr32, null);
                    zoom.WritePixels(new Int32Rect(0, 0, Cells, Cells), pixels, Stride, 0);
                }
                return zoom;
            }
        }

        internal Color Sample(BitmapSource frame, int x, int y)
        {
            const int radius = Cells / 2, middle = radius * Stride + radius * 4;
            var bounds = new DrawingRect(0, 0, frame.PixelWidth, frame.PixelHeight);
            x = Math.Max(0, Math.Min(x, bounds.Width - 1));
            y = Math.Max(0, Math.Min(y, bounds.Height - 1));
            var sample = new DrawingRect(x - radius, y - radius, Cells, Cells);
            var visible = DrawingRect.Intersect(bounds, sample);
            if (visible != sample) Array.Clear(pixels, 0, pixels.Length);
            frame.CopyPixels(new Int32Rect(visible.X, visible.Y, visible.Width, visible.Height),
                pixels, Stride, (visible.Top - sample.Top) * Stride + (visible.Left - sample.Left) * 4);
            // A fresh frozen 45x45 bitmap (~8 KB) avoids WriteableBitmap.WritePixels stalling
            // the UI thread on the WPF render thread while the full-screen overlay redraws.
            var frameZoom = BitmapSource.Create(Cells, Cells, 96, 96, PixelFormats.Bgr32, null, pixels, Stride);
            frameZoom.Freeze();
            display = frameZoom;
            zoom?.WritePixels(new Int32Rect(0, 0, Cells, Cells), pixels, Stride, 0);
            return Color.FromRgb(pixels[middle + 2], pixels[middle + 1], pixels[middle]);
        }

        internal void Draw(DrawingContext dc, Brush swatch)
        {
            const int center = Side / 2;
            dc.DrawImage(display, new Rect(0, 0, Side, Side));
            dc.DrawRectangle(Guide.Brush, null, new Rect(0, center - 1, Side, 2));
            dc.DrawRectangle(Guide.Brush, null, new Rect(center - 1, 0, 2, Side));
            dc.DrawRectangle(swatch, Guide, new Rect(center - Cell / 2, center - Cell / 2, Cell, Cell));
        }

        internal static double Place(double cursor, double size, double extent, bool before, double scale = 1)
        {
            double gap = 16 * scale, inset = 4 * scale;
            double first = cursor - gap - size, second = cursor + gap;
            if (first >= inset && (before || second + size + inset > extent)) return first;
            return Math.Max(inset, Math.Min(second, extent - size - inset));
        }
    }

    // A separate visual keeps pointer tracking out of layout and out of the exported bitmap.
    internal sealed class CaptureMagnifier : DrawingVisual
    {
        private const int Side = CapturePixelLens.Side, Height = Side + 50;
        private static readonly Typeface Face = new Typeface("Microsoft YaHei UI");
        private static readonly Brush Ink = CaptureAnnotationDocument.CreateInk(Color.FromRgb(32, 43, 54));
        private static readonly Pen Edge = CaptureAnnotationDocument.CreatePen(Color.FromArgb(55, 0, 0, 0), 1);
        private static readonly RectangleGeometry ClipShape = CreateClip();
        private readonly DrawingRect bounds;
        private readonly CapturePixelLens lens = new CapturePixelLens();
        private DispatcherOperation pending;
        private BitmapSource frame;
        private DrawingPoint point;
        private Vector position;
        private FormattedText coordinatesLabel, colorLabel, coordValue, colorValue;
        private DrawingPoint cachedPoint;
        private Color cachedColor;
        private Brush cachedSwatch;
        private double labelDpi;

        private static RectangleGeometry CreateClip()
        {
            var geometry = new RectangleGeometry(new Rect(0, 0, Side, Height), 8, 8);
            geometry.Freeze();
            return geometry;
        }

        internal CaptureMagnifier(DrawingRect bounds)
        {
            this.bounds = bounds;
            VisualBitmapScalingMode = BitmapScalingMode.NearestNeighbor;
        }

        internal void Show(BitmapSource source, DrawingPoint pixel, DrawingRect selection, Size viewport)
        {
            frame = source;
            point = pixel;
            double x = (pixel.X - bounds.X + .5) * viewport.Width / bounds.Width;
            double y = (pixel.Y - bounds.Y + .5) * viewport.Height / bounds.Height;
            position = new Vector(
                CapturePixelLens.Place(x, Side, viewport.Width, selection.Width > 0 && pixel.X < selection.Left + selection.Width / 2),
                CapturePixelLens.Place(y, Height, viewport.Height, selection.Height > 0 && pixel.Y < selection.Top + selection.Height / 2));
            if (pending == null) pending = Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(Paint));
        }

        internal void Hide()
        {
            if (frame == null) return;
            pending?.Abort();
            pending = null;
            frame = null;
            using (RenderOpen()) { }
        }

        private void Paint()
        {
            pending = null;
            var color = lens.Sample(frame, point.X - bounds.X, point.Y - bounds.Y);
            Draw(color);
        }

        private void Draw(Color color)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            FormattedText Text(string value, Brush brush) =>
                new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, 12, brush, dpi.PixelsPerDip);
            bool dpiChanged = labelDpi != dpi.PixelsPerDip;
            if (dpiChanged)
            {
                labelDpi = dpi.PixelsPerDip;
                coordinatesLabel = Text("坐标", CaptureToolbar.Icon);
                colorLabel = Text("色值", CaptureToolbar.Icon);
                coordValue = null;
                colorValue = null;
            }
            if (cachedSwatch == null || cachedColor != color)
            {
                cachedColor = color;
                cachedSwatch = CaptureAnnotationDocument.CreateInk(color);
                colorValue = null;
            }
            if (coordValue == null || cachedPoint != point)
            {
                cachedPoint = point;
                coordValue = Text($"{point.X}, {point.Y}", Ink);
            }
            if (colorValue == null)
                colorValue = Text($"#{color.R:X2}{color.G:X2}{color.B:X2}", Ink);
            Offset = new Vector(Math.Round(position.X * dpi.DpiScaleX) / dpi.DpiScaleX,
                Math.Round(position.Y * dpi.DpiScaleY) / dpi.DpiScaleY);
            using (var dc = RenderOpen())
            {
                dc.PushClip(ClipShape);
                dc.DrawRectangle(Brushes.White, null, ClipShape.Rect);
                lens.Draw(dc, cachedSwatch);
                dc.DrawRectangle(CaptureToolbar.Divider, null, new Rect(0, Side, Side, 1));
                dc.DrawText(coordinatesLabel, new Point(10, Side + 7));
                dc.DrawText(coordValue, new Point(Side - 10 - coordValue.Width, Side + 7));
                dc.DrawText(colorLabel, new Point(10, Side + 27));
                dc.DrawText(colorValue, new Point(Side - 10 - colorValue.Width, Side + 27));
                dc.DrawRoundedRectangle(cachedSwatch, Edge, new Rect(45, Side + 30, 11, 11), 2, 2);
                dc.Pop();
                dc.DrawGeometry(null, Edge, ClipShape);
            }
        }
    }
}
