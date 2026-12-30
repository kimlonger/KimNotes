using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using KimNotes.utils;

namespace KimNotes
{
    /// <summary>
    /// 便签主题：定义正文/文字/标题栏/图标及水彩壁纸与语义配色，与 WPF 版统一。
    /// </summary>
    public class NoteTheme
    {
        public int Id;
        public string Name;
        public Color Body;        // 正文/底色
        public Color Text;        // 正文文字
        public Color Chrome;      // 标题栏底色
        public Color ChromeText;  // 标题栏文字
        public Color Icon;        // 工具栏图标默认色
        public Color IconHover;   // 主题强调色 / 悬停色
        public Color Divider;     // 分隔线

        internal Color ActiveIcon;
        internal bool IsArtwork;
        internal string ArtworkFile;
        internal Color BarTint;
        internal Color BarRule;
        internal bool HasNightShade;
        internal int SwatchCropX, SwatchCropY, SwatchCropSize;
        internal double SwatchContrast;
        internal Color CardBase;
        internal Color CardText;
        internal Color CardIcon;
        internal Color CardAccent;
        internal Color CardDivider;
        internal bool HasCardOverride;

        internal static readonly int[] SelectableIds = { 12, 10, 11, 13, 15, 4, 5, 6, 9, 14 };

        public bool Dark => (HasCardOverride ? CardBase : Body).GetBrightness() < 0.5f;

        internal Color EffectiveCardBase => HasCardOverride ? CardBase : Body;
        internal Color EffectiveCardText => HasCardOverride ? CardText : Text;
        internal Color EffectiveCardIcon => HasCardOverride ? CardIcon : Icon;
        internal Color EffectiveCardAccent => HasCardOverride ? CardAccent : IconHover;
        internal Color EffectiveCardDivider => HasCardOverride ? CardDivider : Divider;
        internal int DisplayId => DisplayThemeId(Id);
        internal bool IsBookPaper => DisplayId == 11;

        public Color Surface => IsArtwork
            ? (HasCardOverride ? CardBase : Mix(Body, Color.White, 0.32f))
            : (Dark ? Chrome : Mix(Body, Color.White, 0.32f));

        public Color Card => Mix(EffectiveCardBase, Color.White, Dark ? 0.055f : (IsBookPaper ? 0.34f : 0.72f));
        public Color Muted => Mix(EffectiveCardIcon, EffectiveCardText, Dark ? 0.38f : 0.56f);
        public Color Highlight => Mix(EffectiveCardBase, EffectiveCardAccent, Dark ? 0.19f : 0.10f);
        public Color Contrast => Dark ? Color.FromArgb(24, 35, 52) : Color.White;

        public Color Danger
        {
            get
            {
                if (Dark) return Color.FromArgb(255, 168, 160);
                int display = DisplayId;
                return display == 3 || display == 13
                    ? Color.FromArgb(182, 42, 62)
                    : Color.FromArgb(188, 62, 50);
            }
        }

        public Color Success => Dark ? Color.FromArgb(120, 205, 150) : Color.FromArgb(31, 122, 74);

        public static Color Mix(Color background, Color foreground, float ratio)
        {
            ratio = Math.Max(0f, Math.Min(1f, ratio));
            return Color.FromArgb((int)Math.Round(background.R + (foreground.R - background.R) * ratio),
                (int)Math.Round(background.G + (foreground.G - background.G) * ratio),
                (int)Math.Round(background.B + (foreground.B - background.B) * ratio));
        }

        internal static int ResolveLegacyId(int id)
        {
            switch (id)
            {
                case 0: return 10;
                case 1: return 11;
                case 2: return 12;
                case 3:
                case 7: return 13;
                case 8: return 4;
                default: return id;
            }
        }

        internal static int DisplayThemeId(int id)
        {
            int mapped = ResolveLegacyId(id);
            return Array.IndexOf(SelectableIds, mapped) >= 0 ? mapped : 10;
        }

        internal static NoteTheme Resolve(int id)
        {
            int display = DisplayThemeId(id);
            return All.FirstOrDefault(t => t.Id == display) ?? All[10];
        }

        internal static IReadOnlyList<NoteTheme> SelectableThemes =>
            SelectableIds.Select(id => All.First(t => t.Id == id)).ToArray();

        public static readonly List<NoteTheme> All = new List<NoteTheme>
        {
            Classic(0, "浅蓝",   0xEAF0F7, 0x2B2F36, 0xDBE6F2, 0x3A4654, 0x55606B, 0x4A7FC1, 0xCDD8E4, 0x0E4C96),
            Classic(1, "柠檬黄", 0xFDF7D1, 0x3F3A2A, 0xF7ECB4, 0x5A502C, 0x70663C, 0xB09028, 0xE2D6A0, 0x704008),
            Classic(2, "薄荷绿", 0xDDF0E3, 0x28362E, 0xC9E6D3, 0x345042, 0x4A6658, 0x2E8C66, 0xBAD6C6, 0x0E4C96),
            Classic(3, "樱花粉", 0xFBE3EE, 0x402C36, 0xF5CFE0, 0x683C52, 0x7A5968, 0xCC5A8C, 0xE4C0D0, 0x8E1A4C),
            Artwork(4, "远山",   0xF5F3EB, 0x2F3630, 0xEAECE3, 0x2F3630, 0x5E7066, 0x2D7258, 0xDBDED3, 0x0E543D,
                "distant-mountains", 546, 707, 350, 3.5),
            Artwork(5, "海雾",   0xEEF4F2, 0x24363A, 0xE1EDEA, 0x24363A, 0x587177, 0x227488, 0xD1E0DE, 0x06526A,
                "sea-mist", 562, 659, 102, 5.5),
            Artwork(6, "云鲸",   0xE8ECF6, 0x293147, 0xDAE1F0, 0x293147, 0x5C6988, 0x445EBA, 0xCBD2E4, 0x2B3A8E,
                "cloud-whale", 122, 588, 606, 2.4),
            Classic(7, "暖橙",   0xFCEBDB, 0x5A4636, 0xF6D6B8, 0x7A583C, 0x966946, 0xD67832, 0xECC9AB, 0x8E1A4C),
            Classic(8, "米白",   0xF6F3EB, 0x2D2722, 0xEFE8D9, 0x2D2722, 0x6D5946, 0x775C44, 0xE7DED0, 0x0E543D),
            Artwork(9, "暗夜",   0x1B2435, 0xEEF3FB, 0x243046, 0xEEF3FB, 0x9AADCC, 0x7CB8FF, 0x303E56, 0x86D8FF,
                "night", 140, 380, 710, 1.0, barTint: 0x0B1424, barRule: 0xA5BCD8, nightShade: true,
                cardBase: 0x1D2738, cardText: 0xE9EEF7, cardIcon: 0x98ABC9, cardAccent: 0x7CB8FF, cardDivider: 0x384961),
            Classic(10, "新绿",  0xEDF5EA, 0x243A26, 0xDEEDDA, 0x344D36, 0x597257, 0x2B7841, 0xC9DDC4, 0x105C2E),
            Classic(11, "书页",  0xF4EDDE, 0x3E3624, 0xEBE1CC, 0x544932, 0x73674E, 0x8F5D20, 0xDBCFB7, 0x704008),
            Classic(12, "浅蓝",  0xECF3FA, 0x263646, 0xDFEBF7, 0x384A5C, 0x5E6F80, 0x236BBF, 0xCEDCEA, 0x0E4C96),
            Classic(13, "樱花",  0xFAF0F4, 0x422C38, 0xF5E3EB, 0x593D4C, 0x805D6C, 0xB53E70, 0xE8D3DD, 0x8E1A4C),
            Classic(14, "墨灰",  0x1F2228, 0xE6EAF0, 0x272B33, 0xE6EAF0, 0x96A0AF, 0x72B4FF, 0x323844, 0xA5D2FF),
            Classic(15, "素纸",  0xFAF9F6, 0x292824, 0xF2F0EB, 0x3E3C37, 0x726F68, 0x2E6BE6, 0xE4E1DA, 0x134EB1)
        };

        private static Color Rgb(int rgb) => Color.FromArgb(255, Color.FromArgb(rgb));

        private static NoteTheme Classic(int id, string name, int body, int text, int chrome, int chromeText,
            int icon, int accent, int divider, int activeIcon)
        {
            return new NoteTheme
            {
                Id = id,
                Name = name,
                Body = Rgb(body),
                Text = Rgb(text),
                Chrome = Rgb(chrome),
                ChromeText = Rgb(chromeText),
                Icon = Rgb(icon),
                IconHover = Rgb(accent),
                Divider = Rgb(divider),
                ActiveIcon = Rgb(activeIcon)
            };
        }

        private static NoteTheme Artwork(int id, string name, int body, int text, int chrome, int chromeText,
            int icon, int accent, int divider, int activeIcon, string file,
            int cropX, int cropY, int cropSize, double contrast,
            int? barTint = null, int? barRule = null, bool nightShade = false,
            int? cardBase = null, int? cardText = null, int? cardIcon = null, int? cardAccent = null, int? cardDivider = null)
        {
            var theme = Classic(id, name, body, text, chrome, chromeText, icon, accent, divider, activeIcon);
            theme.IsArtwork = true;
            theme.ArtworkFile = file;
            theme.SwatchCropX = cropX;
            theme.SwatchCropY = cropY;
            theme.SwatchCropSize = cropSize;
            theme.SwatchContrast = contrast;
            theme.BarTint = Rgb(barTint ?? accent);
            theme.BarRule = Rgb(barRule ?? accent);
            theme.HasNightShade = nightShade;
            if (cardBase.HasValue)
            {
                theme.HasCardOverride = true;
                theme.CardBase = Rgb(cardBase.Value);
                theme.CardText = Rgb(cardText.Value);
                theme.CardIcon = Rgb(cardIcon.Value);
                theme.CardAccent = Rgb(cardAccent.Value);
                theme.CardDivider = Rgb(cardDivider.Value);
            }
            return theme;
        }

        public static NoteTheme Current()
        {
            int id;
            int.TryParse(InitConfig.GetConfigValue("theme"), out id);
            return Resolve(id);
        }

        public static void Save(int id)
        {
            InitConfig.SetConfigValue("theme", DisplayThemeId(id).ToString());
        }
    }
}
