using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace KimNotes.utils
{
    public partial class HotKeyHandlerForm : Form
    {
        private const int HOTKEY_ID = 1;
        private const int RecallHotkeyId = 2;
        private const int PreviousImageHotkeyId = 3;
        private const int NextImageHotkeyId = 4;
        private const int LatestNoteHotkeyId = 5;
        private const int BossKeyHotkeyId = 6;
        private const int ClickThroughHotkeyId = 7;
        private const uint HistoryModifiers = GlobalHotkeys.ModControl | GlobalHotkeys.ModNoRepeat;

        private volatile bool isCapturing;
        private bool captureQueued;
        private bool suspended;
        private readonly Func<IntPtr, bool> register;
        private readonly Action<IntPtr> unregister;
        private IntPtr registeredHandle;
        private readonly bool manageAllHotkeys;
        private readonly List<int> registeredExtra = new List<int>();
        private Dictionary<string, string> activeMap;

        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        public HotKeyHandlerForm() : this(null, null) { }

        internal HotKeyHandlerForm(Func<IntPtr, bool> register, Action<IntPtr> unregister)
        {
            manageAllHotkeys = register == null;
            this.register = register ?? RegisterCaptureHotKey;
            this.unregister = unregister ?? (hwnd => UnregisterHotKey(hwnd, HOTKEY_ID));
            this.Load += (s, e) => this.Visible = false;
            var createdHandle = Handle;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (!suspended && manageAllHotkeys)
                ApplyKeys(GlobalHotkeys.ReadAll(), showErrors: true, rollback: false);
            else if (!suspended && register != null && register(Handle))
                registeredHandle = Handle;
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            captureQueued = false;
            ReleaseHotkeys();
            base.OnHandleDestroyed(e);
        }

        private void ReleaseHotkeys()
        {
            if (registeredExtra != null)
            {
                foreach (int id in registeredExtra) UnregisterHotKey(Handle, id);
                registeredExtra.Clear();
            }
            if (registeredHandle != IntPtr.Zero)
            {
                unregister(registeredHandle);
                registeredHandle = IntPtr.Zero;
            }
        }

        internal void SetSuspended(bool value)
        {
            if (suspended == value || IsDisposed || Disposing) return;
            suspended = value;
            captureQueued = false;
            if (!IsHandleCreated) return;
            if (suspended) ReleaseHotkeys();
            else if (manageAllHotkeys)
                ApplyKeys(activeMap ?? GlobalHotkeys.ReadAll(), showErrors: false, rollback: false);
            else if (register(Handle))
                registeredHandle = Handle;
        }

        internal void ApplyKeys(Dictionary<string, string> keys)
        {
            ApplyKeys(keys, showErrors: false, rollback: true);
        }

        private void ApplyKeys(Dictionary<string, string> keys, bool showErrors, bool rollback)
        {
            if (!IsHandleCreated || IsDisposed || Disposing) return;
            var previous = activeMap;
            ReleaseHotkeys();
            suspended = false;
            activeMap = new Dictionary<string, string>(keys);

            var used = new HashSet<(uint Modifiers, Keys Key)>();
            var errors = new List<string>();
            for (int i = 0; i < GlobalHotkeys.AllKeys.Length; i++)
            {
                string setting = GlobalHotkeys.AllKeys[i];
                if (!keys.TryGetValue(setting, out string raw) || !GlobalHotkeys.TryParse(raw, out uint mods, out Keys key))
                {
                    errors.Add("快捷键无效。");
                    continue;
                }
                if (key == Keys.None) continue;
                if (!used.Add((mods, key)))
                {
                    errors.Add("快捷键重复：" + GlobalHotkeys.FormatDisplay(raw));
                    continue;
                }
                int id = i + 1;
                if (!RegisterHotKey(Handle, id, GlobalHotkeys.ModNoRepeat | mods, (uint)key))
                {
                    errors.Add(GlobalHotkeys.FormatDisplay(raw) + " 已被占用。");
                    continue;
                }
                if (id == HOTKEY_ID) registeredHandle = Handle;
                else registeredExtra.Add(id);
            }

            if (errors.Count > 0)
            {
                if (rollback && previous != null)
                {
                    ReleaseHotkeys();
                    activeMap = previous;
                    TryRegisterSilent(previous);
                    throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
                }
                if (showErrors)
                {
                    FloatingNotice.ShowNotice(string.Join("\n", errors) + "\n快捷键已被占用，可在设置中修改。");
                }
            }
        }

        private void TryRegisterSilent(Dictionary<string, string> keys)
        {
            var used = new HashSet<(uint Modifiers, Keys Key)>();
            for (int i = 0; i < GlobalHotkeys.AllKeys.Length; i++)
            {
                string setting = GlobalHotkeys.AllKeys[i];
                if (!keys.TryGetValue(setting, out string raw) || !GlobalHotkeys.TryParse(raw, out uint mods, out Keys key)) continue;
                if (key == Keys.None || !used.Add((mods, key))) continue;
                int id = i + 1;
                if (RegisterHotKey(Handle, id, GlobalHotkeys.ModNoRepeat | mods, (uint)key))
                {
                    if (id == HOTKEY_ID) registeredHandle = Handle;
                    else registeredExtra.Add(id);
                }
            }
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);

            if (m.Msg == 0x0312 && suspended) return;

            if (m.Msg == 0x0312 && m.WParam.ToInt32() >= RecallHotkeyId && m.WParam.ToInt32() <= ClickThroughHotkeyId && !IsDisposed && IsHandleCreated)
            {
                int id = m.WParam.ToInt32();
                BeginInvoke((Action)(() =>
                {
                    if (IsDisposed || !IsHandleCreated || isCapturing || suspended) return;
                    switch (id)
                    {
                        case RecallHotkeyId:
                            ScreenshotHelper.RecallLatest();
                            break;
                        case PreviousImageHotkeyId:
                            ScreenshotHelper.NavigateHistory(1);
                            break;
                        case NextImageHotkeyId:
                            ScreenshotHelper.NavigateHistory(-1);
                            break;
                        case LatestNoteHotkeyId:
                            Program.AppContext?.RecallLatestNote();
                            break;
                        case BossKeyHotkeyId:
                            Program.AppContext?.ToggleBossKey();
                            break;
                        case ClickThroughHotkeyId:
                            Program.AppContext?.ToggleClickThrough();
                            break;
                    }
                }));
                return;
            }

            if (m.Msg == 0x0312 && m.WParam.ToInt32() == HOTKEY_ID)
            {
                if (isCapturing || captureQueued || IsDisposed || Disposing || !IsHandleCreated) return;
                captureQueued = true;

                this.BeginInvoke((Action)(() =>
                {
                    captureQueued = false;
                    if (isCapturing || suspended || IsDisposed || Disposing || !IsHandleCreated) return;
                    isCapturing = true;
                    try
                    {
                        var screenshotForm = ScreenshotHelper.CaptureInteractive(InitConfig.GetConfigValue("imagesPath"), Storage.Incognito);
                        if (screenshotForm != null && !screenshotForm.Visible) screenshotForm.Show();
                    }
                    finally
                    {
                        isCapturing = false;
                    }
                }));
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) components?.Dispose();
            base.Dispose(disposing);
        }

        private bool RegisterCaptureHotKey(IntPtr hwnd)
        {
            string raw = InitConfig.GetConfigValue("shortcutKey");
            if (!GlobalHotkeys.TryParse(raw, out uint mods, out Keys parsedKey) || parsedKey == Keys.None) return false;
            return RegisterHotKey(hwnd, HOTKEY_ID, GlobalHotkeys.ModNoRepeat | mods, (uint)parsedKey);
        }
    }
}
