using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace KimNotes.utils
{
    internal class InitConfig
    {
        internal const string FileTransferBackgroundReceiveKey = "fileTransferBackgroundReceive";
        internal const string LatestNoteHotkeyKey = "latestNoteKey";
        internal const string BossKeyHotkeyKey = "bossKey";
        internal const string ClickThroughHotkeyKey = "clickThroughKey";
        internal const string ReminderPopupKey = "reminderPopup";
        internal static bool UsesReminderPopup(string popup, bool soundEnabled) =>
            !soundEnabled || !bool.TryParse(popup, out bool enabled) || enabled;
        internal const string NoteEdgeDockKey = "noteEdgeDock";
        internal const string TodoEdgeDockKey = "todoEdgeDock";
        internal const string ReuseNoteSizeKey = "reuseNoteSize";
        internal static bool ReuseNoteSize => bool.TryParse(GetConfigValue(ReuseNoteSizeKey), out var enabled) && enabled;
        internal const string TodoDirectoryKey = "todosPath";
        internal const string TodoViewTabKey = "todoViewTab";
        internal const string TodoTomorrowTimeKey = "todoTomorrowTime";
        internal const string TodoDefaultReminderKey = "todoDefaultReminder";
        internal const string TodoDefaultPriorityKey = "todoDefaultPriority";
        internal const string TodoReminderCustomPrefix = "custom:";
        internal const string DefaultTodoReminder = "15";
        internal const string DefaultTodoPriority = "normal";
        internal const int MinTodoReminderMinutes = 1;
        internal const int MaxTodoReminderMinutes = 180;
        internal const int DefaultTodoCustomReminderMinutes = 45;
        internal static string DefaultTodoDirectory => Path.Combine(appDataPath, "todos");
        internal static bool TryParseTodoReminderMinutes(string raw, out int minutes)
        {
            minutes = 0;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string clean = raw.Trim();
            foreach (char ch in clean)
                if (ch < '0' || ch > '9') return false;
            return int.TryParse(clean, NumberStyles.None, CultureInfo.InvariantCulture, out minutes) &&
                minutes >= MinTodoReminderMinutes && minutes <= MaxTodoReminderMinutes;
        }
        internal static bool TodoDefaultReminderDisabled =>
            string.Equals(GetConfigValue(TodoDefaultReminderKey)?.Trim(), "none", StringComparison.OrdinalIgnoreCase);
        internal static int TodoDefaultReminderMinutes
        {
            get
            {
                string raw = GetConfigValue(TodoDefaultReminderKey)?.Trim();
                if (string.IsNullOrEmpty(raw) || string.Equals(raw, "none", StringComparison.OrdinalIgnoreCase))
                    return 15;
                if (raw.StartsWith(TodoReminderCustomPrefix, StringComparison.OrdinalIgnoreCase))
                    return TryParseTodoReminderMinutes(raw.Substring(TodoReminderCustomPrefix.Length), out int custom) ? custom : 15;
                return TryParseTodoReminderMinutes(raw, out int minutes) ? minutes : 15;
            }
        }
        internal static string NormalizeTodoDefaultPriority(string raw)
        {
            string clean = raw?.Trim();
            if (string.Equals(clean, "important", StringComparison.OrdinalIgnoreCase)) return "important";
            if (string.Equals(clean, "urgent", StringComparison.OrdinalIgnoreCase)) return "urgent";
            return DefaultTodoPriority;
        }
        internal static TodoPriority TodoDefaultPriority =>
            NormalizeTodoDefaultPriority(GetConfigValue(TodoDefaultPriorityKey)) switch
            {
                "important" => TodoPriority.Important,
                "urgent" => TodoPriority.Urgent,
                _ => TodoPriority.Normal
            };
        internal static bool NoteEdgeDockEnabled => IsEdgeDockEnabled(GetConfigValue(NoteEdgeDockKey));
        internal static bool TodoEdgeDockEnabled => IsEdgeDockEnabled(GetConfigValue(TodoEdgeDockKey));
        internal static bool IsEdgeDockEnabled(string value) => !bool.TryParse(value, out bool enabled) || enabled;
        internal static string TodoViewTab => string.Equals(GetConfigValue(TodoViewTabKey), "today", StringComparison.OrdinalIgnoreCase) ? "today" : "all";
        internal static TimeSpan TodoTomorrowTime
        {
            get
            {
                string raw = GetConfigValue(TodoTomorrowTimeKey);
                if (!string.IsNullOrWhiteSpace(raw) &&
                    DateTime.TryParseExact(raw.Trim(), new[] { "H:mm", "HH:mm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                    return parsed.TimeOfDay;
                return new TimeSpan(9, 30, 0);
            }
        }
        internal static void SaveTodoViewTab(string tab)
        {
            if (Storage.Incognito) return;
            string normalized = string.Equals(tab, "today", StringComparison.OrdinalIgnoreCase) ? "today" : "all";
            if (string.Equals(GetConfigValue(TodoViewTabKey), normalized, StringComparison.OrdinalIgnoreCase)) return;
            try { SetConfigValue(TodoViewTabKey, normalized); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { Program.LogError(error); }
        }
        internal static void SaveTodoTomorrowTime(TimeSpan time)
        {
            if (Storage.Incognito) return;
            string formatted = string.Format(CultureInfo.InvariantCulture, "{0:D2}:{1:D2}", time.Hours, time.Minutes);
            if (string.Equals(GetConfigValue(TodoTomorrowTimeKey), formatted, StringComparison.Ordinal)) return;
            try { SetConfigValue(TodoTomorrowTimeKey, formatted); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { Program.LogError(error); }
        }

        internal const string EditorListStyleKey = "editorListStyle";
        internal const string EditorEmphasisKey = "editorEmphasis";
        internal const string EditorEmphasisColorKey = "editorEmphasisColor";
        internal const string EditorEmphasisBoldKey = "editorEmphasisBold";
        internal const string EditorFontSizeKey = "editorFontSize";
        internal const string LegacyBodySizeKey = "legacyNoteBodySize";
        internal const string LegacyBodyColorKey = "legacyNoteBodyColor";
        internal const string EditorFontColorKey = "editorFontColor";
        internal const string NoteBackgroundOpacityKey = "noteBackgroundOpacity";
        internal const int MinNoteBackgroundOpacity = 20;
        internal const int MaxNoteBackgroundOpacity = 100;
        internal const int DefaultNoteBackgroundOpacity = 100;
        internal static readonly string DefaultNoteBackgroundOpacityValue = DefaultNoteBackgroundOpacity.ToString(CultureInfo.InvariantCulture);
        internal const int DefaultEditorFontSize = 14;
        internal static readonly string DefaultEditorFontSizeValue = DefaultEditorFontSize.ToString(CultureInfo.InvariantCulture);
        private const Keys DefaultShortcutKey = Keys.D1;
        private const Keys DefaultRecallKey = Keys.Up;
        private const Keys DefaultLatestNoteKey = Keys.N;
        private const Keys DefaultBossKey = Keys.D3;
        private const Keys DefaultClickThroughKey = Keys.D2;
        private static string appDataPath = Storage.Root;
        private static string noteConfig = Path.Combine(appDataPath, "config.txt");
        private static Dictionary<string, string> configMap = new Dictionary<string, string>();

        /// <summary>
        /// 初始化配置文件和加载配置项到字典
        /// </summary>
        public static void InitSettings()
        {
            configMap = LoadOrRecoverConfig();
            if (!configMap.TryGetValue(TodoDirectoryKey, out var todoDirectory) || string.IsNullOrWhiteSpace(todoDirectory))
                KimNotes.Windows.Runtime.StorageLocationMigration.InitializeTodoDirectory(appDataPath, DefaultTodoDirectory);
            // The next normal settings write persists the migration along with the user's changes.
            if (configMap.TryGetValue(EditorEmphasisKey, out var oldMode))
            {
                if (oldMode != "color" && oldMode != "both") configMap[EditorEmphasisColorKey] = "theme";
                else if (!configMap.TryGetValue(EditorEmphasisColorKey, out var ink) || string.IsNullOrWhiteSpace(ink))
                    configMap[EditorEmphasisColorKey] = "red";
                configMap.Remove(EditorEmphasisKey);
            }
        }

        internal static Dictionary<string, string> DefaultValues() => new Dictionary<string, string>
        {
            { "checkBox1", "True" }, { "checkBox2", "False" }, { "checkBox3", "False" },
            { "showInTaskbar", "True" },
            { FileTransferBackgroundReceiveKey, bool.FalseString },
            { "shortcutKey", DefaultShortcutKey.ToString() }, { "notesPath", Path.Combine(appDataPath, "notes") },
            { "imagesPath", Path.Combine(appDataPath, "images") }, { "theme", "0" }, { "remindMode", "0" },
            { "recallKey", DefaultRecallKey.ToString() }, { "previousImageKey", "Left" }, { "nextImageKey", "Right" },
            { LatestNoteHotkeyKey, DefaultLatestNoteKey.ToString() }, { BossKeyHotkeyKey, DefaultBossKey.ToString() },
            { ClickThroughHotkeyKey, DefaultClickThroughKey.ToString() }, { "pasteShortcutVersion", "3" },
            { ReminderPopupKey, bool.TrueString }, { NoteEdgeDockKey, bool.TrueString }, { TodoEdgeDockKey, bool.TrueString },
            { ReuseNoteSizeKey, bool.FalseString },
            { TodoDirectoryKey, DefaultTodoDirectory },
            { TodoDefaultReminderKey, DefaultTodoReminder }, { TodoDefaultPriorityKey, DefaultTodoPriority },
            { EditorListStyleKey, "bullet" }, { EditorEmphasisColorKey, "theme" },
            { EditorEmphasisBoldKey, bool.TrueString },
            { EditorFontSizeKey, DefaultEditorFontSizeValue }, { EditorFontColorKey, "theme" },
            { NoteBackgroundOpacityKey, DefaultNoteBackgroundOpacityValue }
        };

        internal static int ClampNoteBackgroundOpacity(int value) =>
            Math.Max(MinNoteBackgroundOpacity, Math.Min(MaxNoteBackgroundOpacity, value));

        internal static int ParseNoteBackgroundOpacity(string raw) =>
            int.TryParse(raw?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
                ? ClampNoteBackgroundOpacity(parsed)
                : DefaultNoteBackgroundOpacity;

        internal static int NoteBackgroundOpacity => ParseNoteBackgroundOpacity(GetConfigValue(NoteBackgroundOpacityKey));

        internal static bool ShowTaskbarIcons => !bool.TryParse(GetConfigValue("showInTaskbar"), out bool show) || show;
        internal static bool FileTransferBackgroundReceive =>
            bool.TryParse(GetConfigValue(FileTransferBackgroundReceiveKey), out bool enabled) && enabled;

        private static Dictionary<string, string> LoadOrRecoverConfig()
        {
            var primary = ReadConfig(noteConfig);
            if (primary.Values?.ContainsKey("notesPath") == true) return primary.Values;

            var backup = ReadConfig(noteConfig + ".bak");
            if (primary.Values != null && backup.Values?.ContainsKey("notesPath") != true) return primary.Values;
            if (primary.Bytes == null && backup.Bytes == null)
            {
                var defaults = DefaultValues();
                // Even a profile without config.txt may still contain the user's old todo files.
                defaults.Remove(TodoDirectoryKey);
                SaveMap(defaults);
                return defaults;
            }
            if (backup.Values == null || !backup.Values.ContainsKey("notesPath"))
                throw new InvalidDataException("无法读取便签配置，未找到包含原保存位置的有效备份。现有文件已保留。请检查 " + appDataPath);

            if (primary.Bytes != null)
            {
                string damagedPath = noteConfig + ".damaged-" + Guid.NewGuid().ToString("N");
                Storage.Write(damagedPath, temp => File.WriteAllBytes(temp, primary.Bytes));
            }
            if (primary.Values != null)
            {
                // A partially written config can still contain valid, more recent settings.
                primary.Values["notesPath"] = backup.Values["notesPath"];
                if ((!primary.Values.TryGetValue(TodoDirectoryKey, out var current) || string.IsNullOrWhiteSpace(current)) &&
                    backup.Values.TryGetValue(TodoDirectoryKey, out var previous) && !string.IsNullOrWhiteSpace(previous))
                    primary.Values[TodoDirectoryKey] = previous;
                SaveMap(primary.Values, keepBackup: false);
                return primary.Values;
            }
            Storage.Write(noteConfig, temp => File.WriteAllBytes(temp, backup.Bytes), keepBackup: false);
            return backup.Values;
        }

        private static (Dictionary<string, string> Values, byte[] Bytes) ReadConfig(string path)
        {
            byte[] bytes;
            try { bytes = File.ReadAllBytes(path); }
            catch (Exception error) when (error is FileNotFoundException || error is DirectoryNotFoundException) { return default; }

            var values = new Dictionary<string, string>();
            try
            {
                using (var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true)))
                {
                    for (string line = reader.ReadLine(); line != null; line = reader.ReadLine())
                    {
                        if (line.IndexOf('\0') >= 0) return (null, bytes);
                        // Paths and other values can themselves contain '='.
                        int separator = line.IndexOf('=');
                        if (separator <= 0) continue;
                        string key = line.Substring(0, separator).Trim();
                        if (key.Length != 0) values[key] = line.Substring(separator + 1).Trim();
                    }
                }
                if (values.TryGetValue("notesPath", out var notesPath)) Path.GetFullPath(notesPath);
            }
            catch (Exception error) when (error is ArgumentException || error is NotSupportedException || error is PathTooLongException)
            {
                return (null, bytes);
            }
            // A configured directory may be disconnected. Validate its syntax without checking for existence.
            return DefaultValues().Keys.Any(values.ContainsKey) ? (values, bytes) : (null, bytes);
        }

        /// <summary>
        /// 根据键名获取配置值
        /// </summary>
        /// <param name="key">配置项的键名</param>
        /// <returns>返回对应的值，如果键不存在则返回 null</returns>
        public static string GetConfigValue(string key)
        {
            if (configMap.TryGetValue(key, out string value) && !string.IsNullOrWhiteSpace(value))
            {
                // Migrate only the previous release's defaults. Keep custom keys.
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
                case "imagesPath": return Path.Combine(appDataPath, "images");
                case "shortcutKey": return DefaultShortcutKey.ToString();
                case "recallKey": return DefaultRecallKey.ToString();
                case "previousImageKey": return "Left";
                case "nextImageKey": return "Right";
                case LatestNoteHotkeyKey:
                    // Older configurations may already bind Ctrl+N to a different action.
                    foreach (string otherKey in new[] { "shortcutKey", "recallKey", "previousImageKey", "nextImageKey" })
                        if (Enum.TryParse(GetConfigValue(otherKey), true, out Keys assigned) && assigned == DefaultLatestNoteKey)
                            return Keys.None.ToString();
                    return DefaultLatestNoteKey.ToString();
                case BossKeyHotkeyKey:
                    foreach (string otherKey in new[] { "shortcutKey", "recallKey", "previousImageKey", "nextImageKey", LatestNoteHotkeyKey })
                        if (Enum.TryParse(GetConfigValue(otherKey), true, out Keys assigned) && assigned == DefaultBossKey)
                            return Keys.None.ToString();
                    return DefaultBossKey.ToString();
                case ClickThroughHotkeyKey:
                    foreach (string otherKey in new[] { "shortcutKey", "recallKey", "previousImageKey", "nextImageKey", LatestNoteHotkeyKey, BossKeyHotkeyKey })
                        if (Enum.TryParse(GetConfigValue(otherKey), true, out Keys assigned) && assigned == DefaultClickThroughKey)
                            return Keys.None.ToString();
                    return DefaultClickThroughKey.ToString();
                case "checkBox1": case "checkBox2": case "checkBox3": return "False";
                case ReuseNoteSizeKey: return bool.FalseString;
                case "showInTaskbar": return "True";
                case "theme": case "remindMode": return "0";
                case TodoDirectoryKey: return appDataPath; // An uncommitted migration still uses the legacy data.
                case ReminderPopupKey: case NoteEdgeDockKey: case TodoEdgeDockKey: return bool.TrueString;
                case EditorListStyleKey: return "bullet";
                case EditorEmphasisColorKey: return "theme";
                case EditorEmphasisBoldKey: return bool.TrueString;
                case EditorFontSizeKey: return DefaultEditorFontSizeValue;
                case EditorFontColorKey: return "theme";
                case NoteBackgroundOpacityKey: return DefaultNoteBackgroundOpacityValue;
                case TodoViewTabKey: return "all";
                case TodoTomorrowTimeKey: return "09:30";
                case TodoDefaultReminderKey: return DefaultTodoReminder;
                case TodoDefaultPriorityKey: return DefaultTodoPriority;
                default: return null;
            }
        }

        /// <summary>
        /// 设置配置值并保存到文件
        /// </summary>
        /// <param name="key">配置项的键名</param>
        /// <param name="value">要设置的值</param>
        public static void SetConfigValue(string key, string value)
        {
            SetConfigValues(new Dictionary<string, string> { { key, value } });
        }

        /// <summary>
        /// 批量改配置并一次写盘。config.txt 只有这一个写出口：
        /// 整表来自内存字典，任何本程序不认识的键（theme、以后新增的）都不会被冲掉。
        /// </summary>
        public static void SetConfigValues(Dictionary<string, string> values)
        {
            var updated = new Dictionary<string, string>(configMap);
            // Untagged WPF notes used global defaults. Freeze each on its first change without touching the files.
            if (!updated.ContainsKey(LegacyBodySizeKey) && values.TryGetValue(EditorFontSizeKey, out var size) &&
                size != GetConfigValue(EditorFontSizeKey))
                updated[LegacyBodySizeKey] = GetConfigValue(EditorFontSizeKey);
            if (!updated.ContainsKey(LegacyBodyColorKey) && values.TryGetValue(EditorFontColorKey, out var color) &&
                color != GetConfigValue(EditorFontColorKey))
                updated[LegacyBodyColorKey] = GetConfigValue(EditorFontColorKey);
            foreach (var pair in values) updated[pair.Key] = pair.Value;
            SaveMap(updated);
            configMap = updated;
        }

        internal static Dictionary<string, string> Snapshot() => new Dictionary<string, string>(configMap);

        internal static void CommitDefaultTodoDirectory(string directory)
        {
            SetConfigValue(TodoDirectoryKey, directory);
            // Both config copies must reopen the new store after it starts receiving edits.
            // Before this commit they differed only by the newly added path.
            try { Storage.Write(noteConfig + ".bak", temp => File.Copy(noteConfig, temp), keepBackup: false); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is System.Security.SecurityException)
            { Program.LogError(error); }
        }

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

        private static void SaveMap(Dictionary<string, string> values, bool keepBackup = true)
        {
            Storage.Write(noteConfig, temp =>
            {
              using (StreamWriter sw = new StreamWriter(temp))
              {
                foreach (var pair in values)
                {
                    sw.WriteLine($"{pair.Key}={pair.Value}");
                }
              }
            }, keepBackup);
        }
    }
}
