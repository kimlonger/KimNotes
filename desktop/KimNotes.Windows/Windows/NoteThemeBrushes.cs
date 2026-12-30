using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DrawingColor = System.Drawing.Color;

namespace KimNotes.Windows.Presentation
{
    internal static class NoteThemeBrushes
    {
        internal static IReadOnlyList<int> SelectableThemeIds { get; } =
            Array.AsReadOnly(new[] { 12, 10, 11, 13, 15, 4, 5, 6, 9, 14 });

        private static readonly Dictionary<int, ThemePalette> Palettes = new Dictionary<int, ThemePalette>
        {
            [10] = Classic(NoteTheme.All[10], activeIcon: 0x105C2E),
            [11] = Classic(NoteTheme.All[11], activeIcon: 0x704008),
            [12] = Classic(NoteTheme.All[12], activeIcon: 0x0E4C96),
            [13] = Classic(NoteTheme.All[13], activeIcon: 0x8E1A4C),
            [14] = Classic(NoteTheme.All[14], activeIcon: 0xA5D2FF),
            [15] = Classic(NoteTheme.All[15], activeIcon: 0x134EB1),
                [4] = Artwork("远山", "distant-mountains", 0xF5F3EB, 0xEAECE3, new Inks(0x2F3630, 0x5E7066, 0x2D7258, 0xDBDED3),
                activeIcon: 0x0E543D, preview: (546, 707, 350, 3.5)),
            [5] = Artwork("海雾", "sea-mist", 0xEEF4F2, 0xE1EDEA, new Inks(0x24363A, 0x587177, 0x227488, 0xD1E0DE),
                activeIcon: 0x06526A, preview: (562, 659, 102, 5.5)),
            [6] = Artwork("云鲸", "cloud-whale", 0xE8ECF6, 0xDAE1F0, new Inks(0x293147, 0x5C6988, 0x445EBA, 0xCBD2E4),
                activeIcon: 0x2B3A8E, preview: (122, 588, 606, 2.4)),
            [9] = Artwork("暗夜", "night", 0x1B2435, 0x243046,
                new Inks(0xEEF3FB, 0x9AADCC, 0x7CB8FF, 0x303E56, barTint: 0x0B1424, barRule: 0xA5BCD8),
                activeIcon: 0x86D8FF, preview: (140, 380, 710, 1),
                cards: (0x1D2738, new Inks(0xE9EEF7, 0x98ABC9, 0x7CB8FF, 0x384961)), shadeFactory: NightShade)
        };

        internal static int DisplayThemeId(int id)
        {
            int current = NoteTheme.ResolveLegacyId(id);
            return Palettes.ContainsKey(current) ? current : 10;
        }

        private static ThemePalette Palette(NoteTheme theme) => Palettes[DisplayThemeId(theme.Id)];

        internal static Brush Body(NoteTheme theme) => Palette(theme).Body;
        internal static Brush NoteEdge(NoteTheme theme) => Palette(theme).NoteEdge;
        internal static Brush Swatch(NoteTheme theme) => Palette(theme).Swatch;
        internal static Brush Chrome(NoteTheme theme) => Palette(theme).Chrome;
        internal static Brush EdgeChrome(NoteTheme theme) => Palette(theme).EdgeChrome;
        internal static Brush Surface(NoteTheme theme) => Palette(theme).Surface;
        internal static Brush SelectedBody(NoteTheme theme) => Palette(theme).Selected;
        internal static Brush Text(NoteTheme theme) => Palette(theme).Text;
        internal static Brush ChromeText(NoteTheme theme) => Palette(theme).ChromeText;
        internal static Brush Icon(NoteTheme theme) => Palette(theme).Icon;
        internal static Brush Accent(NoteTheme theme) => Palette(theme).Accent;
        internal static Brush Divider(NoteTheme theme) => Palette(theme).Divider;
        internal static string Name(NoteTheme theme) => Palette(theme).Name;
        internal static bool HasArtwork(NoteTheme theme) => Palette(theme).IsArtwork;
        internal static bool IsDark(NoteTheme theme) => Palette(theme).IsDark;
        internal static (Brush Wool, Brush Outline) LogoColors(NoteTheme theme) => Palette(theme).LogoColors;
        internal static (DrawingColor BaseColor, Brush Text, Brush Icon, Brush Accent, Brush Divider) CardColors(NoteTheme theme) =>
            Palette(theme).CardColors;

        internal static (Brush Title, Brush Tools, Brush TitleRule, Brush ToolsRule) NoteBars(NoteTheme theme) =>
            Palette(theme).NoteBars;

        internal static (Brush Title, Brush Tools) TranslucentNoteBars(NoteTheme theme) =>
            Palette(theme).TranslucentNoteBars;

        internal static (Brush Hover, Brush Pressed, Brush Focus, Brush Disabled, Brush Active) ToolStates(NoteTheme theme) =>
            Palette(theme).ToolStates;

        private static ThemePalette Classic(NoteTheme theme, int activeIcon)
        {
            int accent = theme.IconHover.ToArgb();
            var body = Rgb(theme.Body.ToArgb());
            var bodyBrush = Solid(body);
            var chrome = Solid(Rgb(theme.Chrome.ToArgb()));
            var inks = new Inks(theme.Text.ToArgb(), theme.Icon.ToArgb(), accent, theme.Divider.ToArgb());
            return new ThemePalette(theme.Name, body, inks, activeIcon, bodyBrush, chrome,
                theme.Body.GetBrightness() < 0.5f ? chrome : Solid(Mix(body, Colors.White, 0.32)),
                Solid(Mix(body, Rgb(accent), 0.10)),
                chromeText: Solid(Rgb(theme.ChromeText.ToArgb())));
        }

        private const int ArtworkDecodeWidth = 560;

        private static ThemePalette Artwork(string name, string file, int baseColor, int chrome, Inks inks,
            int activeIcon, (int X, int Y, int Size, double Contrast) preview,
            (int Base, Inks Inks)? cards = null, Func<Brush> shadeFactory = null)
        {
            var surface = cards.HasValue ? Rgb(cards.Value.Base) : Mix(Rgb(baseColor), Colors.White, 0.32);
            WeakReference<ImageSource> shared = null;
            Rect bounds = default;
            ImageSource LoadSource()
            {
                if (shared != null && shared.TryGetTarget(out var cached)) return cached;
                var image = LoadArtworkBitmap(file, ArtworkDecodeWidth);
                bounds = new Rect(0, 0, image.PixelWidth, image.PixelHeight);
                ImageSource source = image;
                if (shadeFactory != null)
                {
                    var graded = new DrawingImage(new DrawingGroup
                    {
                        Children =
                        {
                            new ImageDrawing(image, bounds),
                            new GeometryDrawing(shadeFactory(), null, new RectangleGeometry(bounds))
                        }
                    });
                    graded.Freeze();
                    source = graded;
                }

                shared = new WeakReference<ImageSource>(source);
                return source;
            }

            Brush BuildBrush(bool selected)
            {
                var source = LoadSource();
                TileBrush brush = selected ? new DrawingBrush(new DrawingGroup
                {
                    Children =
                    {
                        new ImageDrawing(source, bounds),
                        new GeometryDrawing(Solid(Rgb(inks.Accent, 22)), null, new RectangleGeometry(bounds))
                    }
                }) : new ImageBrush(source);
                brush.Stretch = Stretch.UniformToFill;
                brush.AlignmentY = AlignmentY.Bottom;
                brush.Freeze();
                return brush;
            }

            Brush BuildSwatch()
            {
                var uri = new Uri("pack://application:,,,/KimNotes.WpfPreview;component/Resources/ThemeArt/" + file + ".jpg");
                var resource = Application.GetResourceStream(uri);
                if (resource?.Stream != null)
                {
                    using (resource.Stream)
                    {
                        var decoder = BitmapDecoder.Create(resource.Stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                        return ArtworkSwatch(decoder.Frames[0], preview);
                    }
                }
                var full = LoadArtworkBitmap(file, decodeWidth: 0);
                return ArtworkSwatch(full, preview);
            }

            return new ThemePalette(name, Rgb(baseColor), inks, activeIcon,
                body: null, Solid(Rgb(chrome)), Solid(surface), selected: null,
                cards, isArtwork: true, artworkFactory: BuildBrush, swatchFactory: BuildSwatch);
        }

        private static BitmapImage LoadArtworkBitmap(string file, int decodeWidth)
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            image.CacheOption = BitmapCacheOption.OnLoad;
            if (decodeWidth > 0) image.DecodePixelWidth = decodeWidth;
            image.UriSource = new Uri("pack://application:,,,/KimNotes.WpfPreview;component/Resources/ThemeArt/" + file + ".jpg");
            image.EndInit();
            image.Freeze();
            return image;
        }

        // The full-size watercolors leave room for writing. Frame the subject separately for the 20 DIP menu.
        private static ImageBrush ArtworkSwatch(BitmapSource source, (int X, int Y, int Size, double Contrast) preview)
        {
            const int size = 64;
            var crop = new CroppedBitmap(source, new Int32Rect(preview.X, preview.Y, preview.Size, preview.Size));
            double scale = (double)size / preview.Size;
            var thumbnail = new FormatConvertedBitmap(new TransformedBitmap(crop, new ScaleTransform(scale, scale)),
                PixelFormats.Bgr24, null, 0);
            int stride = thumbnail.PixelWidth * 3;
            var pixels = new byte[stride * thumbnail.PixelHeight];
            thumbnail.CopyPixels(pixels, stride, 0);
            // Increase contrast around the paper white only after downsampling.
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = (byte)Math.Max(0, Math.Min(255, 245 + (pixels[i] - 245) * preview.Contrast));
            var bitmap = BitmapSource.Create(thumbnail.PixelWidth, thumbnail.PixelHeight, 96, 96, PixelFormats.Bgr24,
                null, pixels, stride);
            bitmap.Freeze();
            var brush = new ImageBrush(bitmap);
            brush.Freeze();
            MemoryReclaimer.ImagesReleased((long)source.PixelWidth * source.PixelHeight);
            return brush;
        }

        private static Brush NightShade()
        {
            // Subdue the brighter horizon so white text remains legible into the lower half.
            var shade = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop(Rgb(0, 0), 0),
                    new GradientStop(Rgb(0, 20), 0.25),
                    new GradientStop(Rgb(0, 50), 0.45),
                    new GradientStop(Rgb(0, 89), 0.60),
                    new GradientStop(Rgb(0, 118), 0.70),
                    new GradientStop(Rgb(0, 107), 0.78),
                    new GradientStop(Rgb(0, 43), 0.90),
                    new GradientStop(Rgb(0, 16), 1)
                }
            };
            shade.Freeze();
            return shade;
        }

        private static Brush ArtworkBar(int tint, bool top)
        {
            var brush = new LinearGradientBrush(Rgb(tint, 19), Rgb(tint, 0),
                new Point(0, top ? 0 : 1), new Point(0, top ? 1 : 0));
            brush.Freeze();
            return brush;
        }

        private static Color Rgb(int hex) => Rgb(hex, byte.MaxValue);

        private static Color Rgb(int hex, byte alpha) =>
            Color.FromArgb(alpha, (byte)(hex >> 16), (byte)(hex >> 8), (byte)hex);

        private static Color Mix(Color first, Color second, double weight) => Color.FromRgb(
            (byte)(first.R + (second.R - first.R) * weight),
            (byte)(first.G + (second.G - first.G) * weight),
            (byte)(first.B + (second.B - first.B) * weight));

        private static Brush Solid(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        private readonly struct Inks
        {
            internal Inks(int text, int icon, int accent, int divider, int? barTint = null, int? barRule = null)
            {
                Text = text;
                Icon = icon;
                Accent = accent;
                Divider = divider;
                BarTint = barTint ?? accent;
                BarRule = barRule ?? accent;
            }

            internal readonly int Text;
            internal readonly int Icon;
            internal readonly int Accent;
            internal readonly int Divider;
            internal readonly int BarTint;
            internal readonly int BarRule;
        }

        private sealed class ThemePalette
        {
            private readonly object sync = new object();
            private readonly Brush fixedBody;
            private readonly Brush fixedSelected;
            private readonly Func<bool, Brush> artworkFactory;
            private readonly Func<Brush> swatchFactory;
            private WeakReference<Brush> cachedBody;
            private WeakReference<Brush> cachedSelected;
            private Brush cachedSwatch;

            internal ThemePalette(string name, Color baseColor, Inks inks, int activeIcon, Brush body, Brush chrome, Brush surface, Brush selected,
                (int Base, Inks Inks)? cards = null,
                Brush chromeText = null, Brush swatch = null,
                bool isArtwork = false, Func<bool, Brush> artworkFactory = null, Func<Brush> swatchFactory = null)
            {
                Name = name;
                IsArtwork = isArtwork;
                BaseColor = DrawingColor.FromArgb(baseColor.R, baseColor.G, baseColor.B);
                Text = Solid(Rgb(inks.Text));
                NoteEdge = Solid(Rgb(inks.Text, IsDark ? (byte)14 : (byte)12));
                ChromeText = chromeText ?? Text;
                Icon = Solid(Rgb(inks.Icon));
                Accent = Solid(Rgb(inks.Accent));
                Divider = Solid(Rgb(inks.Divider));
                fixedBody = body;
                fixedSelected = selected;
                cachedSwatch = swatch ?? body;
                this.artworkFactory = artworkFactory;
                this.swatchFactory = swatchFactory;
                Chrome = chrome;
                EdgeChrome = cards.HasValue ? Solid(baseColor) : chrome;
                Surface = surface;
                LogoColors = IsDark
                    ? (Solid(Rgb(0xFFF7E9)), Solid(Rgb(0x51453D)))
                    : (Solid(baseColor), Text);
                if (cards.HasValue)
                {
                    var color = Rgb(cards.Value.Base);
                    var card = cards.Value.Inks;
                    CardColors = (DrawingColor.FromArgb(color.R, color.G, color.B), Solid(Rgb(card.Text)),
                        Solid(Rgb(card.Icon)), Solid(Rgb(card.Accent)), Solid(Rgb(card.Divider)));
                }
                else CardColors = (BaseColor, Text, Icon, Accent, Divider);
                NoteBars = isArtwork
                    ? (ArtworkBar(inks.BarTint, true), ArtworkBar(inks.BarTint, false),
                        Solid(Rgb(inks.BarRule, 15)), Solid(Rgb(inks.BarRule, 17)))
                    : (chrome, body, Solid(Rgb(inks.Divider, 68)), Solid(Rgb(inks.Divider, 85)));
                TranslucentNoteBars = isArtwork
                    ? (NoteBars.Title, NoteBars.Tools)
                    : (Solid(IsDark ? Rgb(0xFFFFFF, 16) : Rgb(inks.Divider, 48)), Brushes.Transparent);
                ToolStates = (Solid(Rgb(inks.Accent, 17)), Solid(Rgb(inks.Accent, 36)),
                    Solid(Rgb(inks.Accent, 153)), Solid(Rgb(inks.Icon, 155)), Solid(Rgb(activeIcon)));
            }

            // A catalog selection can disappear while the body is still painted
            // by many notes. Rebuild only the missing brush, sharing its image.
            private Brush ArtworkBrush(ref WeakReference<Brush> cache, bool selected)
            {
                lock (sync)
                {
                    if (cache != null && cache.TryGetTarget(out var brush)) return brush;
                    var created = artworkFactory(selected);
                    cache = new WeakReference<Brush>(created);
                    return created;
                }
            }

            internal string Name { get; }
            internal bool IsArtwork { get; }
            internal DrawingColor BaseColor { get; }
            internal bool IsDark => BaseColor.GetBrightness() < 0.5f;
            internal Brush NoteEdge { get; }
            internal Brush Text { get; }
            internal Brush ChromeText { get; }
            internal Brush Icon { get; }
            internal Brush Accent { get; }
            internal Brush Divider { get; }
            internal Brush Body => fixedBody ?? ArtworkBrush(ref cachedBody, false);
            internal Brush Swatch
            {
                get
                {
                    if (cachedSwatch != null) return cachedSwatch;
                    lock (sync)
                    {
                        return cachedSwatch ?? (cachedSwatch = swatchFactory());
                    }
                }
            }
            internal Brush Chrome { get; }
            internal Brush EdgeChrome { get; }
            internal Brush Surface { get; }
            internal Brush Selected => fixedSelected ?? ArtworkBrush(ref cachedSelected, true);
            internal (Brush Wool, Brush Outline) LogoColors { get; }
            internal (DrawingColor BaseColor, Brush Text, Brush Icon, Brush Accent, Brush Divider) CardColors { get; }
            internal (Brush Title, Brush Tools, Brush TitleRule, Brush ToolsRule) NoteBars { get; }
            internal (Brush Title, Brush Tools) TranslucentNoteBars { get; }
            internal (Brush Hover, Brush Pressed, Brush Focus, Brush Disabled, Brush Active) ToolStates { get; }
        }
    }
}
