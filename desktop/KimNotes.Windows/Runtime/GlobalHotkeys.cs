using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using KimNotes.utils;
using Forms = System.Windows.Forms;

namespace KimNotes.Windows.Runtime
{
    internal sealed class GlobalHotkeys : IDisposable
    {
        internal const uint ModAlt = 0x0001;
        internal const uint ModControl = 0x0002;
        internal const uint ModShift = 0x0004;
        private const uint ModNoRepeat = 0x4000;

        private static readonly string[] Settings = { "shortcutKey", "recallKey", "previousImageKey", "nextImageKey", InitConfig.LatestNoteHotkeyKey, InitConfig.BossKeyHotkeyKey, InitConfig.ClickThroughHotkeyKey };
        private readonly HwndSource sink = new HwndSource(new HwndSourceParameters("KimNotes Hotkeys")
            { ParentWindow = new IntPtr(-3) });
        private readonly Action[] commands;
        private readonly List<int> active = new List<int>();
        private Dictionary<string, string> current;
        private bool suspended;

        internal GlobalHotkeys(params Action[] commands)
        {
            this.commands = commands;
            // A default WPF target keeps the graphics device alive even on a message-only HWND.
            sink.CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
            sink.AddHook(Receive);
        }

        internal static Dictionary<string, string> Read()
        {
            var keys = new Dictionary<string, string>();
            foreach (var setting in Settings) keys[setting] = InitConfig.GetConfigValue(setting);
            return keys;
        }

        internal static bool TryParse(string raw, out uint modifiers, out Forms.Keys key)
        {
            modifiers = 0;
            key = Forms.Keys.None;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string trimmed = raw.Trim();
            if (string.Equals(trimmed, "None", StringComparison.OrdinalIgnoreCase)) return true;

            string[] parts = trimmed.Split('+');
            if (parts.Length == 1)
            {
                if (!Enum.TryParse(parts[0].Trim(), true, out key) || key == Forms.Keys.None ||
                    (key & Forms.Keys.Modifiers) != Forms.Keys.None || !Enum.IsDefined(typeof(Forms.Keys), key))
                {
                    key = Forms.Keys.None;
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
            if (!Enum.TryParse(keyToken, true, out key) || key == Forms.Keys.None ||
                (key & Forms.Keys.Modifiers) != Forms.Keys.None || !Enum.IsDefined(typeof(Forms.Keys), key))
            {
                modifiers = 0;
                key = Forms.Keys.None;
                return false;
            }
            return true;
        }

        internal static string Normalize(uint modifiers, Forms.Keys key)
        {
            if (key == Forms.Keys.None) return "None";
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
            if (!TryParse(raw, out uint mods, out var key) || key == Forms.Keys.None) return new[] { "Ctrl" };
            var labels = new List<string>(3);
            if ((mods & ModControl) != 0) labels.Add("Ctrl");
            if ((mods & ModAlt) != 0) labels.Add("Alt");
            if ((mods & ModShift) != 0) labels.Add("Shift");
            return labels.Count == 0 ? new[] { "Ctrl" } : labels.ToArray();
        }

        internal static string KeyPart(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "None";
            if (TryParse(raw, out _, out var key)) return key.ToString();
            return raw.Trim();
        }

        internal static string FormatDisplay(string raw)
        {
            if (!TryParse(raw, out _, out var key) || key == Forms.Keys.None) return "";
            string keyName = key.ToString();
            string label = keyName switch
            {
                "Left" => "←",
                "Right" => "→",
                "Up" => "↑",
                "Down" => "↓",
                _ when keyName.Length == 2 && keyName[0] == 'D' && char.IsDigit(keyName[1]) => keyName.Substring(1),
                _ => keyName
            };
            return string.Join("+", ModifierLabels(raw)) + "+" + label;
        }

        internal void Apply(Dictionary<string, string> keys)
        {
            var previous = current;
            try
            {
                Restore(keys);
            }
            catch
            {
                Unregister();
                current = previous;
                if (previous != null) Program.LogError(RegisterAvailable(previous));
                throw;
            }
        }

        internal void Restore(Dictionary<string, string> keys)
        {
            Unregister();
            suspended = false;
            current = keys;
            var error = RegisterAvailable(keys);
            if (error != null) throw error;
        }

        internal void SetSuspended(bool value)
        {
            if (value == suspended) return;
            suspended = value;
            if (value) Unregister();
            else if (current != null) Restore(current);
        }

        private InvalidOperationException RegisterAvailable(Dictionary<string, string> keys)
        {
            var used = new HashSet<(uint Modifiers, Forms.Keys Key)>();
            var errors = new List<string>();
            for (int i = 0; i < Settings.Length; i++)
            {
                if (!keys.TryGetValue(Settings[i], out var text) || !TryParse(text, out uint mods, out Forms.Keys key))
                    errors.Add("快捷键无效。");
                else if (key == Forms.Keys.None) continue;
                else if (!used.Add((mods, key)))
                    errors.Add("快捷键重复或包含额外修饰键。");
                else if (!RegisterHotKey(sink.Handle, i + 1, ModNoRepeat | mods, (uint)key))
                    errors.Add(FormatDisplay(text).Replace("+", " + ") + " 已被占用。");
                else active.Add(i + 1);
            }
            return errors.Count == 0 ? null : new InvalidOperationException(string.Join(Environment.NewLine, errors));
        }

        private void Unregister()
        {
            foreach (int id in active) UnregisterHotKey(sink.Handle, id);
            active.Clear();
        }

        private IntPtr Receive(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message != 0x0312) return IntPtr.Zero;
            int id = wParam.ToInt32();
            if (!suspended && id >= 1 && id <= commands.Length && active.Contains(id))
                sink.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                {
                    if (!suspended && !sink.IsDisposed) commands[id - 1]();
                }));
            handled = true;
            return IntPtr.Zero;
        }

        public void Dispose()
        {
            Unregister();
            sink.RemoveHook(Receive);
            sink.Dispose();
        }

        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr handle, int id, uint modifiers, uint key);

        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr handle, int id);
    }
}
