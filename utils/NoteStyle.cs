using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;

namespace KimNotes.utils
{
    // Logical pixels are converted to RichEdit twips at the document boundary.
    internal sealed class NoteStyle
    {
        internal const int MinSize = 10, MaxSize = 36;
        internal static readonly string[] ListNames = { "圆点", "编号", "中文编号", "括号编号", "勾选清单" };
        internal static readonly string[] ListShortNames = { "圆点", "1.", "一、", "(1)", "清单" };
        internal static readonly string[] ColorNames = { "正文颜色", "红色", "金黄", "绿色", "蓝色", "紫色", "黑色", "自选颜色" };
        internal static readonly string[] ColorKeys = { "theme", "red", "yellow", "green", "blue", "purple", "black" };
        internal static readonly string[] ListKeys = { "bullet", "number", "comma", "parentheses", "checklist" };

        // WPF NoteFormatting exact ink colors
        internal static readonly Color[] Colors =
        {
            Color.Empty,
            Color.FromArgb(0xBC, 0x12, 0x33), // red
            Color.FromArgb(0x8A, 0x5C, 0x00), // yellow
            Color.FromArgb(0x00, 0x6E, 0x3A), // green
            Color.FromArgb(0x05, 0x4F, 0xC2), // blue
            Color.FromArgb(0x78, 0x32, 0xAD), // purple
            Color.Black
        };

        internal static readonly Color[] DarkColors =
        {
            Color.Empty,
            Color.FromArgb(0xFF, 0xAA, 0xB1), // red
            Color.FromArgb(0xFF, 0xDA, 0x66), // yellow
            Color.FromArgb(0x84, 0xEA, 0xB0), // green
            Color.FromArgb(0x99, 0xCF, 0xFF), // blue
            Color.FromArgb(0xDA, 0xB9, 0xFF), // purple
            Color.Black
        };

        internal int TextPreset, MarkPreset = 1;
        internal Color BodyInk(NoteTheme theme) => Resolve(TextColor, TextPreset, theme);
        internal Color MarkInk(NoteTheme theme) => Resolve(MarkColor, MarkPreset, theme);

        internal static Color Resolve(Color literal, int preset, NoteTheme theme)
        {
            if (literal.IsEmpty) return theme.Text;
            if (theme.Dark && preset >= 1 && preset <= 5 &&
                (literal.ToArgb() == Colors[preset].ToArgb() || IsLegacyLightPreset(preset, literal)))
                return DarkColors[preset];
            return literal;
        }

        private static bool IsLegacyLightPreset(int preset, Color c)
        {
            switch (preset)
            {
                case 1: return c.ToArgb() == Color.FromArgb(193, 24, 51).ToArgb();
                case 2: return c.ToArgb() == Color.FromArgb(153, 101, 0).ToArgb();
                case 3: return c.ToArgb() == Color.FromArgb(0, 116, 64).ToArgb();
                case 4: return c.ToArgb() == Color.FromArgb(19, 84, 191).ToArgb();
                case 5: return c.ToArgb() == Color.FromArgb(126, 53, 174).ToArgb();
                default: return false;
            }
        }

        internal int Size = 14;
        internal int WindowOpacity = 100;
        internal int ListStyle;
        internal Color TextColor = Color.Empty;
        internal Color MarkColor = Colors[1];
        internal bool MarkBold = true;
        internal bool Continue = true;
        internal bool ReuseSize;

        internal static NoteStyle Load()
        {
            int Number(string key, int min, int max, int fallback)
                => int.TryParse(InitConfig.GetConfigValue(key), out int v) && v >= min && v <= max ? v : fallback;
            bool Flag(string key, bool fallback)
                => bool.TryParse(InitConfig.GetConfigValue(key), out bool v) ? v : fallback;

            int size = ParseSize(InitConfig.GetConfigValue("editorFontSize"), Number("textSize", MinSize, MaxSize, 14));
            int opacity = Number(InitConfig.NoteBackgroundOpacityKey, WindowOpacityControl.Minimum, 100,
                Number("windowOpacity", WindowOpacityControl.Minimum, 100, 100));
            int listStyle = ParseListStyle(InitConfig.GetConfigValue("editorListStyle"), Number("listStyle", 0, ListNames.Length - 1, 0));

            int textPreset = Number("textPreset", 0, 5, 0);
            Color textColor = ParseColorChoice(InitConfig.GetConfigValue("editorFontColor"), ref textPreset,
                Parse(InitConfig.GetConfigValue("textColor")));

            int markPreset = Number("markPreset", 0, 5, InitConfig.GetConfigValue("markColor") == null && InitConfig.GetConfigValue("editorEmphasisColor") == null ? 0 : 0);
            Color markColor = ParseColorChoice(InitConfig.GetConfigValue("editorEmphasisColor"), ref markPreset,
                Parse(InitConfig.GetConfigValue("markColor")));
            if (InitConfig.GetConfigValue("editorEmphasisColor") == null && InitConfig.GetConfigValue("markColor") == null)
            {
                markPreset = 0;
                markColor = Color.Empty;
            }

            bool markBold = Flag("editorEmphasisBold", Flag("markBold", true));

            return new NoteStyle
            {
                Size = size,
                WindowOpacity = opacity,
                ListStyle = listStyle,
                TextPreset = textPreset,
                MarkPreset = markPreset,
                TextColor = textColor,
                MarkColor = markColor,
                MarkBold = markBold,
                Continue = Flag("continueStyle", true),
                ReuseSize = Flag("reuseNoteSize", false)
            };
        }

        private static int ParseSize(string raw, int fallback)
        {
            if (string.IsNullOrWhiteSpace(raw)) return fallback;
            string t = raw.Trim();
            if (t.StartsWith("custom:", StringComparison.OrdinalIgnoreCase)) t = t.Substring(7).Trim();
            return int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) && v >= MinSize && v <= MaxSize ? v : fallback;
        }

        private static int ParseListStyle(string raw, int fallback)
        {
            if (string.IsNullOrWhiteSpace(raw)) return fallback;
            string t = raw.Trim().ToLowerInvariant();
            for (int i = 0; i < ListKeys.Length; i++) if (ListKeys[i] == t) return i;
            return fallback;
        }

        private static Color ParseColorChoice(string raw, ref int preset, Color fallback)
        {
            if (string.IsNullOrWhiteSpace(raw)) return fallback;
            string t = raw.Trim().ToLowerInvariant();
            if (t == "theme" || t == "auto") { preset = 0; return Color.Empty; }
            for (int i = 1; i < ColorKeys.Length; i++)
            {
                if (ColorKeys[i] == t)
                {
                    preset = i <= 5 ? i : 0;
                    return Colors[i];
                }
            }
            if (t == "orange") { preset = 2; return Colors[2]; }
            if (t == "gray") { preset = 0; return Color.FromArgb(0x58, 0x5B, 0x60); }
            Color parsed = Parse(raw);
            if (!parsed.IsEmpty)
            {
                preset = 0;
                return parsed;
            }
            return fallback;
        }

        internal static string ColorKey(Color color, int preset)
        {
            if (color.IsEmpty) return "theme";
            if (preset >= 1 && preset <= 5 && color.ToArgb() == Colors[preset].ToArgb()) return ColorKeys[preset];
            for (int i = 1; i < Colors.Length; i++)
                if (color.ToArgb() == Colors[i].ToArgb()) return ColorKeys[i];
            return Hex(color);
        }

        internal void WriteTo(Dictionary<string, string> values)
        {
            values["textSize"] = Size.ToString(CultureInfo.InvariantCulture);
            values["editorFontSize"] = (Size == 12 || Size == 14 || Size == 18) ? Size.ToString(CultureInfo.InvariantCulture) : "custom:" + Size.ToString(CultureInfo.InvariantCulture);
            values[InitConfig.NoteBackgroundOpacityKey] = WindowOpacity.ToString(CultureInfo.InvariantCulture);
            values["windowOpacity"] = WindowOpacity.ToString(CultureInfo.InvariantCulture);
            values["textPreset"] = TextPreset.ToString(CultureInfo.InvariantCulture);
            values["markPreset"] = MarkPreset.ToString(CultureInfo.InvariantCulture);
            values["textColor"] = Hex(TextColor);
            values["editorFontColor"] = ColorKey(TextColor, TextPreset);
            values["listStyle"] = ListStyle.ToString(CultureInfo.InvariantCulture);
            values["editorListStyle"] = ListKeys[Math.Max(0, Math.Min(ListKeys.Length - 1, ListStyle))];
            values["markColor"] = Hex(MarkColor);
            values["editorEmphasisColor"] = ColorKey(MarkColor, MarkPreset);
            values["markBold"] = MarkBold.ToString();
            values["editorEmphasisBold"] = MarkBold.ToString();
            values["continueStyle"] = Continue.ToString();
            values["reuseNoteSize"] = ReuseSize.ToString();
        }

        internal static Color Parse(string value)
        {
            if (value == null || value.Length != 7 || value[0] != '#' ||
                !int.TryParse(value.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb))
                return Color.Empty;
            return Color.FromArgb(255, Color.FromArgb(rgb));
        }

        internal static string Hex(Color color) => color.IsEmpty ? "auto" : "#" + (color.ToArgb() & 0xffffff).ToString("X6");
    }
}
