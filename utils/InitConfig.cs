using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

namespace KimNotes.utils
{
    internal class InitConfig
    {
        internal const string LatestNoteHotkeyKey = "latestNoteKey";
        internal const string BossKeyHotkeyKey = "bossKey";
        internal const string ClickThroughHotkeyKey = "clickThroughKey";
        internal const string NoteEdgeDockKey = "noteEdgeDock";
        internal const string TodoEdgeDockKey = "todoEdgeDock";
        internal const string NoteBackgroundOpacityKey = "noteBackgroundOpacity";
        internal const string ReminderPopupKey = "reminderPopup";
        internal const string TodoDefaultReminderKey = "todoDefaultReminder";
        internal const string TodoDefaultPriorityKey = "todoDefaultPriority";
        internal const string TodoViewTabKey = "todoViewTab";
        internal const string TodoTomorrowTimeKey = "todoTomorrowTime";
        internal const string TodosPathKey = "todosPath";

        private const Keys DefaultLatestNoteKey = Keys.N;
        private const Keys DefaultBossKey = Keys.D3;
        private const Keys DefaultClickThroughKey = Keys.D2;
        internal const int DefaultTodoReminderMinutes = 15;
        internal const int CustomTodoReminderMinutes = 45;

        private static string appDataPath = Storage.Root;
        private static string noteConfig = Path.Combine(appDataPath, "config.txt");
        private static Dictionary<string, string> configMap = new Dictionary<string, string>();

        public static void InitSettings()
        {
            if (!File.Exists(noteConfig) && !File.Exists(noteConfig + ".bak"))
            {
                Directory.CreateDirectory(appDataPath);
                InitData();
            }

            LoadConfigToMap();
        }

        public static void InitData()
        {
            SaveMap(DefaultValues());
        }

        internal static Dictionary<string, string> DefaultValues() => new Dictionary<string, string>
        {
            { "checkBox1", "True" },
            { "checkBox3", "False" },
            { "showInTaskbar", "True" },
            { NoteEdgeDockKey, "True" },
            { TodoEdgeDockKey, "True" },
            { "shortcutKey", "D1" },
            { "notesPath", Path.Combine(appDataPath, "notes") },
            { TodosPathKey, appDataPath },
            { "imagesPath", Path.Combine(appDataPath, "images") },
            { "theme", "10" },
            { NoteBackgroundOpacityKey, "100" },
            { "windowOpacity", "100" },
            { ReminderPopupKey, "True" },
            { "remindMode", "0" },
            { TodoDefaultReminderKey, DefaultTodoReminderMinutes.ToString(CultureInfo.InvariantCulture) },
            { TodoDefaultPriorityKey, "normal" },
            { "recallKey", "Up" },
            { "previousImageKey", "Left" },
            { "nextImageKey", "Right" },
            { LatestNoteHotkeyKey, DefaultLatestNoteKey.ToString() },
            { BossKeyHotkeyKey, DefaultBossKey.ToString() },
            { ClickThroughHotkeyKey, DefaultClickThroughKey.ToString() },
            { "pasteShortcutVersion", "3" }
        };

        internal static bool ShowTaskbarIcons => !bool.TryParse(GetConfigValue("showInTaskbar"), out bool show) || show;
        internal static bool NoteEdgeDock => !bool.TryParse(GetConfigValue(NoteEdgeDockKey), out bool on) || on;
        internal static bool TodoEdgeDock => !bool.TryParse(GetConfigValue(TodoEdgeDockKey), out bool on) || on;
        internal static bool ReminderPopupEnabled => !bool.TryParse(GetConfigValue(ReminderPopupKey), out bool on) || on;
        internal static bool ReminderSoundEnabled => int.TryParse(GetConfigValue("remindMode"), out int mode) && mode == 1;

        internal static int NoteBackgroundOpacity
        {
            get
            {
                string raw = GetConfigValue(NoteBackgroundOpacityKey);
                if (int.TryParse(raw, out int value)) return Math.Max(20, Math.Min(100, value));
                if (int.TryParse(GetConfigValue("windowOpacity"), out int legacy)) return Math.Max(20, Math.Min(100, legacy));
                return 100;
            }
        }

        internal static bool TodoDefaultReminderDisabled =>
            string.Equals(GetConfigValue(TodoDefaultReminderKey), "none", StringComparison.OrdinalIgnoreCase);

        internal static int TodoDefaultReminderMinutes
        {
            get
            {
                if (TryParseTodoReminder(GetConfigValue(TodoDefaultReminderKey), out int minutes, out _, out bool none) && !none)
                    return minutes;
                return DefaultTodoReminderMinutes;
            }
        }

        internal static bool TryParseTodoReminder(string raw, out int minutes, out bool isCustom, out bool isNone)
        {
            minutes = DefaultTodoReminderMinutes;
            isCustom = false;
            isNone = false;
            string trimmed = (raw ?? "").Trim();
            if (trimmed.Length == 0) return true;
            if (string.Equals(trimmed, "none", StringComparison.OrdinalIgnoreCase))
            {
                isNone = true;
                return true;
            }
            if (trimmed.StartsWith("custom:", StringComparison.OrdinalIgnoreCase))
            {
                isCustom = true;
                return int.TryParse(trimmed.Substring(7).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out minutes)
                    && minutes >= 1 && minutes <= 180;
            }
            if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int preset)
                && (preset == 5 || preset == 15 || preset == 30))
            {
                minutes = preset;
                return true;
            }
            return false;
        }

        internal static TodoPriority TodoDefaultPriority
        {
            get
            {
                string raw = (GetConfigValue(TodoDefaultPriorityKey) ?? "").Trim().ToLowerInvariant();
                if (raw == "important") return TodoPriority.Important;
                if (raw == "urgent") return TodoPriority.Urgent;
                return TodoPriority.Normal;
            }
        }

        internal static string TodoTomorrowTime
        {
            get
            {
                string raw = GetConfigValue(TodoTomorrowTimeKey);
                if (TimeSpan.TryParseExact(raw ?? "", "hh\\:mm", CultureInfo.InvariantCulture, out var parsed)
                    && parsed >= TimeSpan.Zero && parsed < TimeSpan.FromDays(1))
                    return parsed.ToString("hh\\:mm", CultureInfo.InvariantCulture);
                return "09:30";
            }
        }

        internal static void SaveTodoTomorrowTime(TimeSpan time)
        {
            string normalized = time.ToString("hh\\:mm", CultureInfo.InvariantCulture);
            if (TodoTomorrowTime == normalized) return;
            SetConfigValue(TodoTomorrowTimeKey, normalized);
        }

        private static void LoadConfigToMap()
        {
            configMap.Clear();
            string[] lines = null;
            try
            {
                if (File.Exists(noteConfig)) lines = File.ReadAllLines(noteConfig);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                Program.LogError(error);
            }

            if (lines == null || lines.Length == 0)
            {
                string bak = noteConfig + ".bak";
                if (File.Exists(bak))
                {
                    try
                    {
                        lines = File.ReadAllLines(bak);
                        if (!Storage.Incognito && File.Exists(noteConfig))
                            try { File.Copy(noteConfig, noteConfig + ".damaged-" + Guid.NewGuid().ToString("N")); } catch { }
                    }
                    catch (Exception error)
                    {
                        Program.LogError(error);
                    }
                }
            }

            if (lines == null) return;
            foreach (string line in lines)
            {
                int idx = line.IndexOf('=');
                if (idx <= 0) continue;
                string key = line.Substring(0, idx).Trim();
                string value = line.Substring(idx + 1).Trim();
                configMap[key] = value;
            }
        }

        public static string GetConfigValue(string key)
        {
            if (configMap.TryGetValue(key, out string value) && !string.IsNullOrWhiteSpace(value))
            {
                if (IsHotkeySetting(key) &&
                    GlobalHotkeys.TryParse(value, out _, out Keys stored) &&
                    (stored == Keys.ProcessKey || stored == Keys.Packet))
                    return "None";
                if (configMap.TryGetValue("pasteShortcutVersion", out var shortcutVersion) && shortcutVersion == "2")
                {
                    if (key == "previousImageKey" && string.Equals(value, "F3", StringComparison.OrdinalIgnoreCase)) return "Left";
                    if (key == "nextImageKey" && string.Equals(value, "F4", StringComparison.OrdinalIgnoreCase)) return "Right";
                }
                return value;
            }

            switch (key)
            {
                case "notesPath": return Path.Combine(appDataPath, "notes");
                case TodosPathKey: return appDataPath;
                case "imagesPath": return Path.Combine(appDataPath, "images");
                case "shortcutKey": return "D1";
                case "recallKey": return "Up";
                case "previousImageKey": return "Left";
                case "nextImageKey": return "Right";
                case LatestNoteHotkeyKey: return ResolveFallbackHotkey(DefaultLatestNoteKey, LatestNoteHotkeyKey);
                case BossKeyHotkeyKey: return ResolveFallbackHotkey(DefaultBossKey, BossKeyHotkeyKey);
                case ClickThroughHotkeyKey: return ResolveFallbackHotkey(DefaultClickThroughKey, ClickThroughHotkeyKey);
                case "checkBox1":
                case "checkBox3": return "False";
                case "showInTaskbar":
                case NoteEdgeDockKey:
                case TodoEdgeDockKey:
                case ReminderPopupKey: return "True";
                case "theme": return "10";
                case NoteBackgroundOpacityKey:
                case "windowOpacity": return "100";
                case "remindMode": return "0";
                case TodoDefaultReminderKey: return DefaultTodoReminderMinutes.ToString(CultureInfo.InvariantCulture);
                case TodoDefaultPriorityKey: return "normal";
                case TodoViewTabKey: return "all";
                case TodoTomorrowTimeKey: return "09:30";
                default: return null;
            }
        }

        private static bool IsHotkeySetting(string key) =>
            key == "shortcutKey" || key == "recallKey" || key == "previousImageKey" ||
            key == "nextImageKey" || key == LatestNoteHotkeyKey || key == BossKeyHotkeyKey ||
            key == ClickThroughHotkeyKey;

        private static string ResolveFallbackHotkey(Keys candidate, string currentKey)
        {
            foreach (string otherKey in GlobalHotkeys.AllKeys)
            {
                if (otherKey == currentKey) continue;
                if (configMap.TryGetValue(otherKey, out string raw) &&
                    GlobalHotkeys.TryParse(raw, out uint mods, out Keys assigned) &&
                    mods == GlobalHotkeys.ModControl && assigned == candidate)
                    return Keys.None.ToString();
            }
            return candidate.ToString();
        }

        public static void SetConfigValue(string key, string value)
        {
            SetConfigValues(new Dictionary<string, string> { { key, value } });
        }

        public static void SetConfigValues(Dictionary<string, string> values)
        {
            var updated = new Dictionary<string, string>(configMap);
            foreach (var pair in values) updated[pair.Key] = pair.Value;
            SaveMap(updated);
            configMap = updated;
        }

        internal static Dictionary<string, string> Snapshot() => new Dictionary<string, string>(configMap);

        internal static void Restore(Dictionary<string, string> snapshot)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            bool unchanged = configMap.Count == snapshot.Count;
            foreach (var pair in snapshot)
                if (!configMap.TryGetValue(pair.Key, out var value) || value != pair.Value) unchanged = false;
            if (unchanged) return;
            var restored = new Dictionary<string, string>(snapshot);
            SaveMap(restored);
            configMap = restored;
        }

        private static void SaveMap(Dictionary<string, string> values)
        {
            Storage.Write(noteConfig, temp =>
            {
                using (StreamWriter sw = new StreamWriter(temp))
                {
                    foreach (var pair in values)
                        sw.WriteLine($"{pair.Key}={pair.Value}");
                }
            });
        }
    }
}
