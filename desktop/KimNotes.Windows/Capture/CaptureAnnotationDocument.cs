using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KimNotes.Windows.Presentation;

namespace KimNotes.Windows.Capture
{
    internal sealed class CaptureAnnotationDocument
    {
        internal static readonly FontFamily TextFont = new FontFamily("Segoe UI");
        private static readonly Typeface TextTypeface = new Typeface(TextFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        private static readonly Pen MosaicOutline = CreatePen(Color.FromRgb(222, 66, 74), 2.5);
        private static readonly Brush MosaicPreview = CreateInk(Color.FromArgb(116, 126, 137, 149));
        private readonly DrawingGroup marks = new DrawingGroup();
        private readonly List<(long Pixels, bool FullReplacement)> markMeta = new List<(long, bool)>();
        private WeakReference<BitmapSource> composition;
        private WeakReference<BitmapSource> colorSample;
        private long markPixels;
        private long compositionPixels;

        internal CaptureAnnotationDocument(BitmapSource source)
        {
            Source = source ?? throw new ArgumentNullException(nameof(source));
        }

        internal BitmapSource Source { get; }
        internal bool CanUndo => marks.Children.Count != 0;
        internal Rect Bounds => new Rect(0, 0, Source.PixelWidth, Source.PixelHeight);
        internal long TotalPixels => (long)Source.PixelWidth * Source.PixelHeight + markPixels +
            (composition != null && composition.TryGetTarget(out _) ? compositionPixels : 0);

        internal void DrawMarks(DrawingContext drawing)
        {
            int start = 0;
            for (int i = markMeta.Count - 1; i >= 0; i--)
            {
                if (markMeta[i].FullReplacement) { start = i; break; }
            }
            for (int i = start; i < marks.Children.Count; i++)
                drawing.DrawDrawing(marks.Children[i]);
        }

        internal bool Add(CaptureTool tool, Point start, Point end, Pen pen, bool filled)
        {
            if ((end - start).Length < 1) return false;
            if (tool == CaptureTool.Mosaic)
            {
                var bounds = Rect.Intersect(Bounds, new Rect(start, end));
                if (bounds.IsEmpty || bounds.Width < 1 || bounds.Height < 1) return false;
                var mosaic = Mosaic(bounds);
                long pixels = (long)mosaic.Item1.PixelWidth * mosaic.Item1.PixelHeight;
                AddMark(drawing => drawing.DrawImage(mosaic.Item1, mosaic.Item2), pixels, fullReplacement: false);
            }
            else if (tool == CaptureTool.Rectangle || tool == CaptureTool.Arrow)
                AddMark(drawing => DrawGesture(drawing, tool, start, end, pen, filled));
            else return false;
            return true;
        }

        internal void AddStroke(IReadOnlyList<Point> points, Pen pen)
        {
            if (points.Count == 0) return;
            AddMark(drawing => DrawStroke(drawing, points, pen));
        }

        internal void AddText(Point at, string text, double fontSize, double width, Brush foreground)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var lettering = FormatText(text, fontSize, width, foreground);
            AddMark(drawing => drawing.DrawText(lettering, at));
        }

        internal void AddReplacement(BitmapSource image) =>
            AddMark(drawing => drawing.DrawImage(image, Bounds), (long)image.PixelWidth * image.PixelHeight, fullReplacement: true);

        internal static Size MeasureText(string text, double fontSize, double width)
        {
            // A trailing newline creates a line for the caret even before anything is typed on it.
            if (string.IsNullOrEmpty(text) || text.EndsWith("\n", StringComparison.Ordinal)) text += "\u200B";
            var lettering = FormatText(text, fontSize, width, Brushes.Black);
            return new Size(lettering.WidthIncludingTrailingWhitespace, lettering.Height);
        }

        private static FormattedText FormatText(string text, double fontSize, double width, Brush foreground) =>
            new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                TextTypeface, fontSize, foreground, 1.0) { MaxTextWidth = Math.Max(1, width), Trimming = TextTrimming.None };

        internal void Undo()
        {
            if (!CanUndo) return;
            int last = marks.Children.Count - 1;
            long dropped = markMeta[last].Pixels;
            markPixels -= dropped;
            markMeta.RemoveAt(last);
            marks.Children.RemoveAt(last);
            InvalidateSnapshots(dropped);
        }

        private void AddMark(Action<DrawingContext> draw, long rasterPixels = 0, bool fullReplacement = false)
        {
            var mark = new DrawingGroup();
            using (var drawing = mark.Open()) draw(drawing);
            mark.Freeze();
            marks.Children.Add(mark);
            markMeta.Add((rasterPixels, fullReplacement));
            markPixels += rasterPixels;
            InvalidateSnapshots();
        }

        private void InvalidateSnapshots(long extraReleasedPixels = 0)
        {
            long released = extraReleasedPixels;
            if (composition != null && composition.TryGetTarget(out _)) released += compositionPixels;
            composition = null;
            colorSample = null;
            compositionPixels = 0;
            if (released >= 512 * 512) MemoryReclaimer.ImagesReleased(released);
        }

        internal BitmapSource Render()
        {
            if (!CanUndo) return Source;
            if (composition != null && composition.TryGetTarget(out var cached))
                return cached;
            var rendered = Rasterize(new Int32Rect(0, 0, Source.PixelWidth, Source.PixelHeight));
            compositionPixels = (long)rendered.PixelWidth * rendered.PixelHeight;
            composition = new WeakReference<BitmapSource>(rendered);
            return rendered;
        }

        private BitmapSource Rasterize(Int32Rect region)
        {
            var visual = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.NearestNeighbor);
            using (var drawing = visual.RenderOpen())
            {
                drawing.PushClip(new RectangleGeometry(new Rect(0, 0, region.Width, region.Height)));
                if (region.X != 0 || region.Y != 0) drawing.PushTransform(new TranslateTransform(-region.X, -region.Y));
                drawing.DrawImage(Source, Bounds);
                DrawMarks(drawing);
                if (region.X != 0 || region.Y != 0) drawing.Pop();
                drawing.Pop();
            }
            var bitmap = new RenderTargetBitmap(region.Width, region.Height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            return bitmap;
        }

        internal BitmapSource ColorSource
        {
            get
            {
                if (colorSample != null && colorSample.TryGetTarget(out var cached))
                    return cached;
                var readable = ReadableColors(Render());
                colorSample = new WeakReference<BitmapSource>(readable);
                return readable;
            }
        }

        internal static Brush CreateInk(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        internal static Pen CreatePen(Color color, double width)
        {
            var pen = new Pen(CreateInk(color), width)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            pen.Freeze();
            return pen;
        }

        internal static void DrawGesture(DrawingContext drawing, CaptureTool tool, Point start, Point end, Pen pen, bool filled)
        {
            if (tool == CaptureTool.Rectangle)
                drawing.DrawRectangle(filled ? pen.Brush : null, pen, new Rect(start, end));
            else if (tool == CaptureTool.Mosaic)
                drawing.DrawRectangle(MosaicPreview, MosaicOutline, new Rect(start, end));
            else if (tool == CaptureTool.Arrow)
                DrawArrow(drawing, start, end, pen);
        }

        private static void DrawArrow(DrawingContext drawing, Point start, Point end, Pen pen)
        {
            var delta = end - start;
            double length = delta.Length;
            if (length < 1) return;
            var axis = delta / length;
            var normal = new Vector(-axis.Y, axis.X);
            // Work in image pixels. Scale short arrows down to leave room for the tapered shaft.
            double width = Math.Min(length / 8, pen.Thickness * Math.Min(4, 1.5 + length / 160));
            var neck = end - axis * (3.5 * width);
            var tail = normal * Math.Min(0.6, width * 0.06);
            var shaft = normal * (width * 0.5);
            var wing = normal * (width * 1.5);
            var arrow = new StreamGeometry();
            using (var path = arrow.Open())
            {
                path.BeginFigure(start + tail, true, true);
                path.LineTo(neck + shaft, false, false);
                path.LineTo(neck + wing, false, false);
                path.LineTo(end, false, false);
                path.LineTo(neck - wing, false, false);
                path.LineTo(neck - shaft, false, false);
                path.LineTo(start - tail, false, false);
            }
            arrow.Freeze();
            drawing.DrawGeometry(pen.Brush, null, arrow);
        }

        internal static void DrawStroke(DrawingContext drawing, IReadOnlyList<Point> points, Pen pen)
        {
            if (points.Count == 1)
            {
                double radius = pen.Thickness / 2;
                drawing.DrawEllipse(pen.Brush, null, points[0], radius, radius);
                return;
            }

            var path = new StreamGeometry();
            using (var curve = path.Open())
            {
                curve.BeginFigure(points[0], false, false);
                for (int i = 1; i < points.Count - 1; i++)
                {
                    var adjust = (points[i + 1] - points[i]) * 0.5;
                    curve.QuadraticBezierTo(points[i], points[i] + adjust, true, true);
                }
                curve.LineTo(points[points.Count - 1], true, true);
            }
            path.Freeze();
            drawing.DrawGeometry(null, pen, path);
        }

        private Tuple<BitmapSource, Rect> Mosaic(Rect bounds)
        {
            const int BlockSize = 12;
            int left = (int)Math.Floor(bounds.Left);
            int top = (int)Math.Floor(bounds.Top);
            int width = Math.Min(Source.PixelWidth - left, (int)Math.Ceiling(bounds.Right) - left);
            int height = Math.Min(Source.PixelHeight - top, (int)Math.Ceiling(bounds.Bottom) - top);
            var sourceArea = new Int32Rect(left, top, width, height);
            var input = Source;
            bool tempRaster = false;
            if (CanUndo)
            {
                if (composition != null && composition.TryGetTarget(out var cached))
                {
                    input = cached;
                }
                else
                {
                    // Include any earlier marks, using just the pixels covered by this mosaic.
                    input = Rasterize(sourceArea);
                    sourceArea = new Int32Rect(0, 0, width, height);
                    tempRaster = true;
                }
            }
            int stride = checked(width * 4);
            var pixel = new byte[checked(stride * height)];
            ReadableColors(input).CopyPixels(sourceArea, pixel, stride, 0);
            if (tempRaster && (long)width * height >= 512 * 512)
                MemoryReclaimer.ImagesReleased((long)width * height);

            // Average each source block, then fill exactly its extent, including partial edge blocks.
            for (int y = 0; y < height; y += BlockSize)
                for (int x = 0; x < width; x += BlockSize)
                {
                    int bottom = Math.Min(y + BlockSize, height), right = Math.Min(x + BlockSize, width);
                    int red = 0, green = 0, blue = 0, count = (bottom - y) * (right - x);
                    for (int row = y; row < bottom; row++)
                        for (int col = x; col < right; col++)
                        {
                            int i = row * stride + col * 4;
                            blue += pixel[i]; green += pixel[i + 1]; red += pixel[i + 2];
                        }
                    for (int row = y; row < bottom; row++)
                        for (int col = x; col < right; col++)
                        {
                            int i = row * stride + col * 4;
                            pixel[i] = (byte)(blue / count);
                            pixel[i + 1] = (byte)(green / count);
                            pixel[i + 2] = (byte)(red / count);
                        }
                }
            var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixel, stride);
            result.Freeze();
            return Tuple.Create(result, new Rect(left, top, width, height));
        }

        private static BitmapSource ReadableColors(BitmapSource image) =>
            image.Format == PixelFormats.Bgra32 || image.Format == PixelFormats.Bgr32 || image.Format == PixelFormats.Pbgra32 ? image :
                new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
    }
}
