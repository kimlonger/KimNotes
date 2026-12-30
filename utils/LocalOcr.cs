using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Text;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace KimNotes.utils
{
    // Windows' installed language packs only. Never download a model or fall
    // back to a remote provider when a language pack is missing.
    internal static class LocalOcr
    {
        internal static Bitmap Snapshot(Bitmap source)
        {
            // Own the input while the source pin can be edited/closed. Limit the
            // extra allocation even for a full multi-monitor virtual desktop.
            const int maxPixels = 10 * 1024 * 1024;
            double scale = Math.Min(1, Math.Min(Math.Sqrt(maxPixels / ((double)source.Width * source.Height)),
                8192.0 / Math.Max(source.Width, source.Height)));
            int w = Math.Max(1, (int)(source.Width * scale)), h = Math.Max(1, (int)(source.Height * scale));
            var frame = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            try
            {
                using (var g = Graphics.FromImage(frame))
                {
                    g.Clear(Color.White);
                    g.DrawImage(source, new Rectangle(0, 0, w, h), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel);
                }
                return frame;
            }
            catch { frame.Dispose(); throw; }
        }

        private static void WriteGrayscale(Bitmap source, SoftwareBitmap target, CancellationToken token)
        {
            int w = source.Width, h = source.Height;
            var bgra = new byte[checked(w * 4)];
            var line = new byte[w];
            using (var writer = new DataWriter())
            {
                var data = source.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    for (int y = 0; y < h; y++)
                    {
                        token.ThrowIfCancellationRequested();
                        Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), bgra, 0, bgra.Length);
                        for (int x = 0, pos = 0; x < w; x++, pos += 4)
                            line[x] = (byte)((29 * bgra[pos] + 150 * bgra[pos + 1] + 77 * bgra[pos + 2] + 128) >> 8);
                        writer.WriteBytes(line);
                    }
                }
                finally { source.UnlockBits(data); }
                target.CopyFromBuffer(writer.DetachBuffer());
            }
        }

        internal static async Task<string> ReadAsync(Bitmap image, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var engine = OcrEngine.TryCreateFromUserProfileLanguages();
            if (engine == null)
            {
                var language = OcrEngine.AvailableRecognizerLanguages.FirstOrDefault();
                if (language == null) throw new NotSupportedException("未找到 Windows 文字识别语言包。");
                engine = OcrEngine.TryCreateFromLanguage(language);
            }
            if (engine == null || image.Width > OcrEngine.MaxImageDimension || image.Height > OcrEngine.MaxImageDimension)
                throw new NotSupportedException("此图片尺寸或语言无法在当前系统上识别。");

            var lines = (await RecognizeAsync(engine, image, token).ConfigureAwait(false)).Lines.ToArray();
            var split = Array.FindIndex(lines, MayContainSplitCharacter);
            if (split >= 0)
            {
                // Large Han characters are sometimes read as two narrow glyphs.
                // Try one smaller pass, accepting only a local 2-to-1 correction
                // where all other text on that line was recognized identically.
                double scale = Math.Min(.7, 27.0 / lines[split].Words.Max(w => w.BoundingRect.Height));
                using (var small = new Bitmap(Math.Max(1, (int)Math.Round(image.Width * scale)),
                    Math.Max(1, (int)Math.Round(image.Height * scale))))
                {
                    using (var g = Graphics.FromImage(small))
                    {
                        g.Clear(Color.White);
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        g.DrawImage(image, new Rectangle(Point.Empty, small.Size), 0, 0, image.Width, image.Height, GraphicsUnit.Pixel);
                    }
                    try
                    {
                        var retry = (await RecognizeAsync(engine, small, token).ConfigureAwait(false)).Lines;
                        if (retry.Count == lines.Length)
                            for (int i = split; i < lines.Length; i++)
                                if (CorrectsSplit(lines[i], retry[i])) lines[i] = retry[i];
                    }
                    catch (COMException) { /* The first pass is still valid. */ }
                }
            }
            token.ThrowIfCancellationRequested();
            return string.Join(Environment.NewLine, lines.Select(JoinWords).Where(s => !string.IsNullOrWhiteSpace(s)));
        }

        private static bool Han(string text) => text.Length == 1 && text[0] >= '\u3400' && text[0] <= '\u9fff';

        private static string JoinWords(OcrLine line)
        {
            // Windows inserts a space between every Chinese character. Keep
            // visible word/column gaps and the recognizer's Latin spacing.
            if (!line.Words.Any(w => Han(w.Text))) return line.Text;
            var text = new StringBuilder();
            OcrWord previous = null;
            foreach (var word in line.Words)
            {
                if (previous != null)
                {
                    var a = previous.BoundingRect;
                    var b = word.BoundingRect;
                    if (!Han(previous.Text) || !Han(word.Text) || b.X - a.Right > .25 * Math.Max(a.Height, b.Height))
                        text.Append(' ');
                }
                text.Append(word.Text);
                previous = word;
            }
            return text.ToString();
        }

        private static bool Split(OcrWord left, OcrWord right)
        {
            if (!Han(left.Text) || !Han(right.Text)) return false;
            var a = left.BoundingRect;
            var b = right.BoundingRect;
            double height = Math.Max(a.Height, b.Height);
            return height >= 32 && a.Width < height * .7 && b.Width < height * .7 &&
                b.X >= a.X && b.Right - a.X <= height * 1.2;
        }

        private static bool MayContainSplitCharacter(OcrLine line)
        {
            for (int i = 1; i < line.Words.Count; i++)
                if (Split(line.Words[i - 1], line.Words[i])) return true;
            return false;
        }

        private static bool CorrectsSplit(OcrLine first, OcrLine retry)
        {
            var a = first.Words;
            var b = retry.Words;
            if (a.Count != b.Count + 1 || b.Count < 3) return false;
            for (int i = 0; i < b.Count; i++)
            {
                if (Split(a[i], a[i + 1]) && Han(b[i].Text) &&
                    a.Skip(i + 2).Select(w => w.Text).SequenceEqual(b.Skip(i + 1).Select(w => w.Text)))
                    return true;
                if (a[i].Text != b[i].Text) return false;
            }
            return false;
        }

        private static async Task<OcrResult> RecognizeAsync(OcrEngine engine, Bitmap image, CancellationToken token)
        {
            using (var input = new SoftwareBitmap(BitmapPixelFormat.Gray8, image.Width, image.Height))
            {
                WriteGrayscale(image, input, token);
                var completion = new TaskCompletionSource<OcrResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                var operation = engine.RecognizeAsync(input);
                try
                {
                    operation.Completed = (result, status) =>
                    {
                        if (status == Windows.Foundation.AsyncStatus.Canceled) { completion.TrySetCanceled(); return; }
                        try { completion.TrySetResult(result.GetResults()); }
                        catch (Exception error) { completion.TrySetException(error); }
                    };
                    using (token.Register(() => operation.Cancel()))
                    {
                        var text = await completion.Task.ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        return text;
                    }
                }
                finally { operation.Close(); }
            }
        }
    }
}
