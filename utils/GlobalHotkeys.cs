using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace KimNotes.utils
{
    /// <summary>
    /// 对应 WPF GlobalHotkeys：支持 Ctrl / Alt / Shift 组合键解析、展示格式化与冲突检测。
    /// </summary>
    internal static class GlobalHotkeys
    {
        internal const uint ModAlt = 0x0001;
        internal const uint ModControl = 0x0002;
        internal const uint ModShift = 0x0004;
        internal const uint ModNoRepeat = 0x4000;

        internal static readonly string[] AllKeys =
        {
            "shortcutKey",
            "recallKey",
            "previousImageKey",
            "nextImageKey",
            InitConfig.LatestNoteHotkeyKey,
            InitConfig.BossKeyHotkeyKey,
            InitConfig.ClickThroughHotkeyKey
        };

        internal static Dictionary<string, string> ReadAll()
        {
            var keys = new Dictionary<string, string>();
            foreach (string k in AllKeys) keys[k] = InitConfig.GetConfigValue(k);
            return keys;
        }

        internal static bool TryParse(string raw, out uint modifiers, out Keys key)
        {
            modifiers = 0;
            key = Keys.None;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string trimmed = raw.Trim();
            if (string.Equals(trimmed, "None", StringComparison.OrdinalIgnoreCase)) return true;

            string[] parts = trimmed.Split('+');
            if (parts.Length == 1)
            {
                if (!Enum.TryParse(parts[0].Trim(), true, out key) || key == Keys.None ||
                    (key & Keys.Modifiers) != Keys.None || !Enum.IsDefined(typeof(Keys), key))
                {
                    key = Keys.None;
                    return false;
                }
                modifiers = ModControl;
                return true;
            }

            for (int i = 0; i < parts.Length - 1; i++)
            {
                string token = parts[i].Trim();
                if (string.Equals(token, "Ctrl", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(token, "Control", StringComparison.OrdinalIgnoreCase)) modifiers |= ModControl;
                else if (string.Equals(token, "Alt", StringComparison.OrdinalIgnoreCase)) modifiers |= ModAlt;
                else if (string.Equals(token, "Shift", StringComparison.OrdinalIgnoreCase)) modifiers |= ModShift;
                else return false;
            }

            if ((modifiers & (ModControl | ModAlt)) == 0) return false;

            string keyToken = parts[parts.Length - 1].Trim();
            if (!Enum.TryParse(keyToken, true, out key) || key == Keys.None ||
                (key & Keys.Modifiers) != Keys.None || !Enum.IsDefined(typeof(Keys), key))
            {
                modifiers = 0;
                key = Keys.None;
                return false;
            }
            return true;
        }

        internal static string Normalize(uint modifiers, Keys key)
        {
            if (key == Keys.None) return "None";
            if (modifiers == ModControl) return key.ToString();
            var parts = new List<string>(4);
            if ((modifiers & ModControl) != 0) parts.Add("Ctrl");
            if ((modifiers & ModAlt) != 0) parts.Add("Alt");
            if ((modifiers & ModShift) != 0) parts.Add("Shift");
            parts.Add(key.ToString());
            return string.Join("+", parts);
        }

        internal static string[] ModifierLabels(string raw)
        {
            if (!TryParse(raw, out uint mods, out Keys key) || key == Keys.None) return new[] { "Ctrl" };
            var labels = new List<string>(3);
            if ((mods & ModControl) != 0) labels.Add("Ctrl");
            if ((mods & ModAlt) != 0) labels.Add("Alt");
            if ((mods & ModShift) != 0) labels.Add("Shift");
            return labels.Count == 0 ? new[] { "Ctrl" } : labels.ToArray();
        }

        internal static string KeyPart(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "None";
            if (TryParse(raw, out _, out Keys key)) return key.ToString();
            return raw.Trim();
        }

        internal static string FormatDisplay(string raw)
        {
            if (!TryParse(raw, out _, out Keys key) || key == Keys.None) return "";
            return string.Join(" + ", ModifierLabels(raw)) + " + " + FormatKeyGlyph(key);
        }

        internal static string FormatCompactDisplay(string raw)
        {
            if (!TryParse(raw, out _, out Keys key) || key == Keys.None) return "";
            return string.Join("+", ModifierLabels(raw)) + "+" + FormatKeyGlyph(key);
        }

        internal static string FormatKeyGlyph(Keys key)
        {
            if (key == Keys.None) return "已禁用";
            switch (key)
            {
                case Keys.Left: return "←";
                case Keys.Right: return "→";
                case Keys.Up: return "↑";
                case Keys.Down: return "↓";
                default:
                    string name = key.ToString();
                    return name.Length == 2 && name[0] == 'D' && char.IsDigit(name[1]) ? name.Substring(1) : name;
            }
        }
    }
}
