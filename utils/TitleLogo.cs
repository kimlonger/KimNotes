using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace KimNotes.utils
{
    /// <summary>
    /// 按主题对小羊图标做羊毛/描边调色与尺寸缓存，对应 WPF TitleLogo。
    /// </summary>
    internal static class TitleLogo
    {
        private const int MaxCache = 32;
        private static readonly object Sync = new object();
        private static readonly Dictionary<(int ThemeId, int Pixels, bool Monochrome), Bitmap> Cache =
            new Dictionary<(int, int, bool), Bitmap>();

        internal static Bitmap Get(NoteTheme theme, int pixels, bool monochrome = false)
        {
            int size = Math.Max(12, pixels);
            var resolved = NoteTheme.Resolve(theme?.Id ?? NoteTheme.Current().Id);
            var key = (resolved.Id, size, monochrome);
            lock (Sync)
            {
                if (Cache.TryGetValue(key, out var cached)) return cached;
                if (Cache.Count >= MaxCache) Cache.Clear();
                var created = CreateTinted(resolved, size, monochrome);
                Cache[key] = created;
                return created;
            }
        }

        internal static Bitmap CreateUnowned(NoteTheme theme, int pixels, bool monochrome = false)
        {
            var resolved = NoteTheme.Resolve(theme?.Id ?? NoteTheme.Current().Id);
            return CreateTinted(resolved, Math.Max(12, pixels), monochrome);
        }

        private static Bitmap CreateTinted(NoteTheme theme, int size, bool monochrome)
        {
            var palette = DesktopPalette.For(theme);
            Color wool = palette.LogoWool;
            Color ink = palette.LogoOutline;

            var icon = FormChrome.AppIcon;
            Bitmap rendered;
            if (icon == null)
            {
                rendered = new Bitmap(size, size, PixelFormat.Format32bppArgb);
                return rendered;
            }

            using (var raw = new Icon(icon, new Size(Math.Max(32, size), Math.Max(32, size))))
            using (var rawBmp = FormChrome.CreateIconImage(raw))
            {
                rendered = new Bitmap(size, size, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(rendered))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.Clear(Color.Transparent);
                    g.DrawImage(rawBmp, new Rectangle(0, 0, size, size));
                }
            }

            var data = rendered.LockBits(new Rectangle(0, 0, size, size), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                int bytes = Math.Abs(data.Stride) * size;
                var px = new byte[bytes];
                Marshal.Copy(data.Scan0, px, 0, bytes);
                for (int y = 0; y < size; y++)
                {
                    int row = y * data.Stride;
                    for (int x = 0; x < size; x++)
                    {
                        int i = row + x * 4;
                        byte a = px[i + 3];
                        if (monochrome)
                        {
                            byte gray = (byte)((722 * px[i] + 7152 * px[i + 1] + 2126 * px[i + 2] + 5000) / 10000);
                            px[i] = gray;
                            px[i + 1] = gray;
                            px[i + 2] = gray;
                            continue;
                        }
                        if (a == 0) continue;
                        byte b = px[i], g = px[i + 1], r = px[i + 2];
                        byte low = Math.Min(b, Math.Min(g, r));
                        byte high = Math.Max(b, Math.Max(g, r));
                        int chroma = high - low;
                        if (low >= 205 && chroma < 25)
                        {
                            double w = 0.5 * (1.0 - chroma / 25.0);
                            px[i] = BlendByte(b, wool.B, w);
                            px[i + 1] = BlendByte(g, wool.G, w);
                            px[i + 2] = BlendByte(r, wool.R, w);
                        }
                        else if (high < 120)
                        {
                            px[i] = BlendByte(b, ink.B, 0.28);
                            px[i + 1] = BlendByte(g, ink.G, 0.28);
                            px[i + 2] = BlendByte(r, ink.R, 0.28);
                        }
                    }
                }
                Marshal.Copy(px, 0, data.Scan0, bytes);
            }
            finally
            {
                rendered.UnlockBits(data);
            }
            return rendered;
        }

        private static byte BlendByte(byte from, byte to, double w) =>
            (byte)Math.Round(from + (to - from) * w);
    }
}
