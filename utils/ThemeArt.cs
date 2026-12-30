using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.InteropServices;

namespace KimNotes.utils
{
    /// <summary>
    /// 主题水彩背景图加载、NightShade 暗夜遮罩与色板缩略图裁剪（对应 WPF NoteThemeBrushes）。
    /// </summary>
    internal static class ThemeArt
    {
        private const int DecodeWidth = 560;
        private const int SwatchSize = 64;
        private static readonly object Sync = new object();
        private static readonly Dictionary<int, WeakReference<Bitmap>> SurfaceCache = new Dictionary<int, WeakReference<Bitmap>>();
        private static readonly Dictionary<int, Bitmap> SwatchCache = new Dictionary<int, Bitmap>();

        internal static Bitmap GetSurfaceBitmap(NoteTheme theme)
        {
            if (theme == null) return null;
            var resolved = NoteTheme.Resolve(theme.Id);
            if (!resolved.IsArtwork || string.IsNullOrEmpty(resolved.ArtworkFile)) return null;

            lock (Sync)
            {
                if (SurfaceCache.TryGetValue(resolved.Id, out var weak) && weak.TryGetTarget(out var cached))
                    return cached;

                using (var raw = LoadRawBitmap(resolved.ArtworkFile))
                {
                    if (raw == null) return null;
                    int targetW = Math.Min(DecodeWidth, raw.Width);
                    int targetH = Math.Max(1, (int)Math.Round(raw.Height * (targetW / (double)raw.Width)));
                    var surface = new Bitmap(targetW, targetH, PixelFormat.Format32bppPArgb);
                    using (var g = Graphics.FromImage(surface))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.DrawImage(raw, new Rectangle(0, 0, targetW, targetH));
                        if (resolved.HasNightShade) DrawNightShade(g, targetW, targetH);
                    }
                    SurfaceCache[resolved.Id] = new WeakReference<Bitmap>(surface);
                    return surface;
                }
            }
        }

        internal static Bitmap GetSwatchBitmap(NoteTheme theme)
        {
            if (theme == null) return null;
            var resolved = NoteTheme.Resolve(theme.Id);
            if (!resolved.IsArtwork || string.IsNullOrEmpty(resolved.ArtworkFile)) return null;

            lock (Sync)
            {
                if (SwatchCache.TryGetValue(resolved.Id, out var cached)) return cached;
                using (var raw = LoadRawBitmap(resolved.ArtworkFile))
                {
                    if (raw == null) return null;
                    var swatch = CreateSwatchCrop(raw, resolved);
                    SwatchCache[resolved.Id] = swatch;
                    return swatch;
                }
            }
        }

        internal static void DrawArtwork(Graphics g, Rectangle targetRect, NoteTheme theme, bool selected = false)
        {
            if (targetRect.Width <= 0 || targetRect.Height <= 0 || theme == null) return;
            var bmp = GetSurfaceBitmap(theme);
            if (bmp == null)
            {
                using (var fill = new SolidBrush(theme.Body)) g.FillRectangle(fill, targetRect);
                return;
            }

            // WPF: Stretch.UniformToFill + AlignmentY.Bottom
            double scale = Math.Max(targetRect.Width / (double)bmp.Width, targetRect.Height / (double)bmp.Height);
            int srcW = (int)Math.Round(targetRect.Width / scale);
            int srcH = (int)Math.Round(targetRect.Height / scale);
            int srcX = Math.Max(0, (bmp.Width - srcW) / 2);
            int srcY = Math.Max(0, bmp.Height - srcH);
            srcW = Math.Min(srcW, bmp.Width - srcX);
            srcH = Math.Min(srcH, bmp.Height - srcY);

            var oldInterp = g.InterpolationMode;
            var oldOffset = g.PixelOffsetMode;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(bmp, targetRect, new Rectangle(srcX, srcY, srcW, srcH), GraphicsUnit.Pixel);
            g.InterpolationMode = oldInterp;
            g.PixelOffsetMode = oldOffset;

            if (selected)
            {
                var resolved = NoteTheme.Resolve(theme.Id);
                using (var wash = new SolidBrush(Color.FromArgb(22, resolved.IconHover)))
                    g.FillRectangle(wash, targetRect);
            }
        }

        internal static void DrawArtworkBar(Graphics g, Rectangle rect, NoteTheme theme, bool top, float opacity = 1f)
        {
            if (rect.Width <= 0 || rect.Height <= 0 || theme == null || opacity <= 0.001f) return;
            var resolved = NoteTheme.Resolve(theme.Id);
            if (!resolved.IsArtwork) return;

            int alpha = Math.Max(0, Math.Min(255, (int)Math.Round(19 * opacity)));
            Color c1 = Color.FromArgb(alpha, resolved.BarTint);
            Color c2 = Color.FromArgb(0, resolved.BarTint);
            using (var brush = new LinearGradientBrush(
                new Point(rect.X, top ? rect.Top : rect.Bottom),
                new Point(rect.X, top ? rect.Bottom : rect.Top),
                c1, c2))
            {
                g.FillRectangle(brush, rect);
            }
        }

        private static Bitmap LoadRawBitmap(string file)
        {
            string name = "KimNotes.ThemeArt." + file + ".jpg";
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                if (stream == null) return null;
                using (var temp = Image.FromStream(stream))
                    return new Bitmap(temp);
            }
        }

        private static void DrawNightShade(Graphics g, int width, int height)
        {
            using (var brush = new LinearGradientBrush(new Point(0, 0), new Point(0, height), Color.Transparent, Color.Transparent))
            {
                brush.InterpolationColors = new ColorBlend
                {
                    Positions = new[] { 0f, 0.25f, 0.45f, 0.60f, 0.70f, 0.78f, 0.90f, 1f },
                    Colors = new[]
                    {
                        Color.FromArgb(0, 0, 0, 0),
                        Color.FromArgb(20, 0, 0, 0),
                        Color.FromArgb(50, 0, 0, 0),
                        Color.FromArgb(89, 0, 0, 0),
                        Color.FromArgb(118, 0, 0, 0),
                        Color.FromArgb(107, 0, 0, 0),
                        Color.FromArgb(43, 0, 0, 0),
                        Color.FromArgb(16, 0, 0, 0)
                    }
                };
                g.FillRectangle(brush, 0, 0, width, height);
            }
        }

        private static Bitmap CreateSwatchCrop(Bitmap source, NoteTheme theme)
        {
            int x = Math.Max(0, Math.Min(source.Width - 1, theme.SwatchCropX));
            int y = Math.Max(0, Math.Min(source.Height - 1, theme.SwatchCropY));
            int size = Math.Max(1, Math.Min(theme.SwatchCropSize, Math.Min(source.Width - x, source.Height - y)));

            var result = new Bitmap(SwatchSize, SwatchSize, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(result))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(source, new Rectangle(0, 0, SwatchSize, SwatchSize), new Rectangle(x, y, size, size), GraphicsUnit.Pixel);
            }

            if (Math.Abs(theme.SwatchContrast - 1.0) > 0.001)
            {
                var data = result.LockBits(new Rectangle(0, 0, SwatchSize, SwatchSize), ImageLockMode.ReadWrite, PixelFormat.Format24bppRgb);
                try
                {
                    int bytes = Math.Abs(data.Stride) * SwatchSize;
                    var buffer = new byte[bytes];
                    Marshal.Copy(data.Scan0, buffer, 0, bytes);
                    double c = theme.SwatchContrast;
                    for (int row = 0; row < SwatchSize; row++)
                    {
                        int offset = row * data.Stride;
                        for (int col = 0; col < SwatchSize * 3; col++)
                        {
                            int idx = offset + col;
                            double v = 245.0 + (buffer[idx] - 245.0) * c;
                            buffer[idx] = (byte)Math.Max(0, Math.Min(255, Math.Round(v)));
                        }
                    }
                    Marshal.Copy(buffer, 0, data.Scan0, bytes);
                }
                finally
                {
                    result.UnlockBits(data);
                }
            }
            return result;
        }
    }
}
