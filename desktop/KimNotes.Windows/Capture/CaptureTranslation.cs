using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace KimNotes.Windows.Capture
{
    internal sealed class CaptureTranslationItem
    {
        internal CaptureTranslationItem(Int32Rect bounds, string translation) { Bounds = bounds; Translation = translation; }
        internal Int32Rect Bounds { get; }
        internal string Translation { get; }
    }

    internal sealed class CaptureTranslationResult
    {
        internal CaptureTranslationResult(BitmapSource image, string originalText, string translatedText)
        {
            Image = image;
            OriginalText = originalText;
            TranslatedText = translatedText;
        }

        internal BitmapSource Image { get; }
        internal string OriginalText { get; }
        internal string TranslatedText { get; }
    }

    internal static class CaptureTranslation
    {
        private static readonly Typeface TranslationTypeface = new Typeface("Microsoft YaHei UI");
        private static readonly Brush LightInk = CreateBrush(Colors.White);
        private static readonly Brush DarkInk = CreateBrush(Color.FromRgb(25, 25, 25));

        private static Brush CreateBrush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        internal static async Task<BitmapSource> TranslateAsync(BitmapSource source, CancellationToken cancellation) =>
            (await TranslateWithTextAsync(source, cancellation))?.Image;

        internal static async Task<CaptureTranslationResult> TranslateWithTextAsync(BitmapSource source, CancellationToken cancellation)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            // Capture may be a live, thread-affine bitmap. Freeze an independent snapshot
            // before OCR encoding leaves the caller's thread.
            if (!source.IsFrozen) { source = source.Clone(); source.Freeze(); }
            var regions = await CaptureOcr.RecognizeLocatedAsync(source, cancellation);
            var pending = regions.Select((r, index) => new { Index = index, Region = r, Text = Normalize(r.Text) })
                .Where(x => HasLetters(x.Text)).ToList();
            if (pending.Count == 0) return null;

            var translated = new List<CaptureTranslationItem>();
            var originalLines = new string[pending.Count];
            var translatedLines = new string[pending.Count];
            for (int i = 0; i < pending.Count; i++)
                originalLines[i] = pending[i].Text;
            var orderByRegion = pending.Select((x, order) => new { x.Index, Order = order })
                .ToDictionary(x => x.Index, x => x.Order);
            var translator = new Translator();
            bool firstRequest = true;
            foreach (var direction in pending.GroupBy(x => ContainsChinese(x.Text) ? "en" : "zh"))
            {
                var group = direction.ToList();
                for (int offset = 0; offset < group.Count;)
                {
                    int end = offset, size = 0;
                    // Keep well below the API's request-size limits while batching lines.
                    while (end < group.Count && end - offset < 40)
                    {
                        int next = Encoding.UTF8.GetByteCount(group[end].Text) + 1;
                        if (next > 4500) throw new InvalidOperationException("识别到的单行文字过长，无法翻译。");
                        if (size + next > 4500) break;
                        size += next;
                        end++;
                    }
                    cancellation.ThrowIfCancellationRequested();
                    if (!firstRequest) await Task.Delay(1100, cancellation);
                    firstRequest = false;
                    var batch = group.GetRange(offset, end - offset);
                    var result = await translator.TranslateLinesAsync(batch.Select(x => x.Text).ToArray(), direction.Key, cancellation);
                    for (int i = 0; i < batch.Count; i++)
                    {
                        translated.Add(new CaptureTranslationItem(batch[i].Region.Bounds, result[i]));
                        translatedLines[orderByRegion[batch[i].Index]] = result[i];
                    }
                    offset = end;
                }
            }
            cancellation.ThrowIfCancellationRequested();
            var composed = Compose(source, translated, regions);
            return new CaptureTranslationResult(composed,
                string.Join(Environment.NewLine, originalLines),
                string.Join(Environment.NewLine, translatedLines));
        }

        // Kept independent of services so rendering can be checked with synthetic images.
        internal static BitmapSource Compose(BitmapSource source, IReadOnlyList<CaptureTranslationItem> items, IReadOnlyList<CaptureTextRegion> allRegions)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            int width = source.PixelWidth, height = source.PixelHeight;
            bool hasAlpha = source.Format != PixelFormats.Bgr32;
            BitmapSource pixelsSource = source.Format == PixelFormats.Bgra32 || source.Format == PixelFormats.Bgr32 || source.Format == PixelFormats.Pbgra32
                ? source
                : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            // Sample only 1px perimeter strips around each box instead of copying the entire 8-33 MiB frame.
            var strip = new byte[Math.Max(width, height) * 4];
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawImage(source, new Rect(0, 0, width, height));
                foreach (var item in items)
                {
                    var b = item.Bounds;
                    if (b.Width <= 0 || b.Height <= 0 || b.X < 0 || b.Y < 0 ||
                        (long)b.X + b.Width > width || (long)b.Y + b.Height > height || string.IsNullOrWhiteSpace(item.Translation))
                        continue;
                    Color background = SampleBackground(pixelsSource, hasAlpha, strip, width, height, b, allRegions);
                    double lightness = (0.2126 * background.R + 0.7152 * background.G + 0.0722 * background.B) / 255.0;
                    var ink = lightness < 0.48 ? LightInk : DarkInk;
                    var rect = new Rect(b.X, b.Y, b.Width, b.Height);
                    var clip = new RectangleGeometry(rect);
                    clip.Freeze();
                    dc.DrawRectangle(CreateBrush(background), null, rect);
                    dc.PushClip(clip);
                    var formatted = FitText(item.Translation, Math.Max(1, b.Width - 2), Math.Max(1, b.Height - 2), ink);
                    dc.DrawText(formatted, new Point(b.X + 1, b.Y + Math.Max(0, (b.Height - formatted.Height) / 2)));
                    dc.Pop();
                }
            }
            var result = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            result.Render(visual);
            result.Freeze();
            return result;
        }

        private static FormattedText FitText(string text, double width, double height, Brush ink)
        {
            // Allow line wrapping, then binary-search the largest complete text that fits.
            double low = 0.5, high = Math.Max(1, height), best = low;
            for (int i = 0; i < 14; i++)
            {
                double size = (low + high) / 2;
                var probe = MakeText(text, size, width, ink);
                if (probe.Height <= height && probe.WidthIncludingTrailingWhitespace <= width + 0.01) { best = size; low = size; }
                else high = size;
            }
            return MakeText(text, best, width, ink);
        }

        private static FormattedText MakeText(string text, double size, double width, Brush ink)
        {
            var result = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                TranslationTypeface, size, ink, 1.0);
            result.MaxTextWidth = width;
            return result;
        }

        private static Color SampleBackground(BitmapSource source, bool hasAlpha, byte[] strip, int width, int height, Int32Rect box, IReadOnlyList<CaptureTextRegion> regions)
        {
            var rs = new List<byte>(); var gs = new List<byte>(); var bs = new List<byte>();
            bool InsideOther(int x, int y) => regions != null && regions.Any(r =>
                x >= r.Bounds.X && x < r.Bounds.X + r.Bounds.Width && y >= r.Bounds.Y && y < r.Bounds.Y + r.Bounds.Height);
            void CollectPixel(int offset)
            {
                if (hasAlpha && strip[offset + 3] < 128) return;
                bs.Add(strip[offset]); gs.Add(strip[offset + 1]); rs.Add(strip[offset + 2]);
            }
            int stepX = Math.Max(1, box.Width / 40), stepY = Math.Max(1, box.Height / 20);
            void SampleRow(int y)
            {
                if (y < 0 || y >= height) return;
                source.CopyPixels(new Int32Rect(box.X, y, box.Width, 1), strip, box.Width * 4, 0);
                for (int dx = 0; dx < box.Width; dx += stepX)
                    if (!InsideOther(box.X + dx, y)) CollectPixel(dx * 4);
            }
            void SampleCol(int x)
            {
                if (x < 0 || x >= width) return;
                source.CopyPixels(new Int32Rect(x, box.Y, 1, box.Height), strip, 4, 0);
                for (int dy = 0; dy < box.Height; dy += stepY)
                    if (!InsideOther(x, box.Y + dy)) CollectPixel(dy * 4);
            }
            SampleRow(box.Y - 1);
            SampleRow(box.Y + box.Height);
            SampleCol(box.X - 1);
            SampleCol(box.X + box.Width);
            if (rs.Count == 0)
            {
                source.CopyPixels(new Int32Rect(Math.Min(width - 1, box.X), Math.Min(height - 1, box.Y), 1, 1), strip, 4, 0);
                return Color.FromRgb(strip[2], strip[1], strip[0]);
            }
            rs.Sort(); gs.Sort(); bs.Sort();
            return Color.FromRgb(rs[rs.Count / 2], gs[gs.Count / 2], bs[bs.Count / 2]);
        }

        private static string Normalize(string text) => string.Join(" ", (text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)).Trim();
        private static bool HasLetters(string text) => text.Any(char.IsLetter);
        private static bool ContainsChinese(string text) => text.Any(c => c >= '\u3400' && c <= '\u9fff');
    }
}
