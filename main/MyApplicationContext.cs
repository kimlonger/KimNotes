using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using KimNotes.settings;
using KimNotes.utils;
using Microsoft.Win32;

namespace KimNotes
{
    internal class MyApplicationContext : ApplicationContext
    {
        private const string RestartEventName = "KimNotes_WinForms_RestartSignal";
        private static history historyForm = null;
        private static ConfigForm configForm = null;
        private static TodoListForm todoForm = null;
        private NotifyIcon trayIcon;
        private TrayMenu trayMenu;
        private HotKeyHandlerForm hotkeyHandler;
        private BossKeyController bossKey;
        private EventWaitHandle restartEvent;
        private System.Windows.Forms.Timer reminderTimer;
        private bool checkingReminders;
        private bool reminderCheckQueued;
        private List<ReminderPopup> reminders;
        private List<ReminderPopup> Reminders => reminders ?? (reminders = new List<ReminderPopup>());
        private bool stopping;

        internal void SetShortcutCapture(bool capturing) => hotkeyHandler?.SetSuspended(capturing);
        public MyApplicationContext()
        {
            // 防止程序重复启动的检查
            PreventMultipleInstances();
            //初始化配置
            InitConfig.InitSettings();
            // 监听配置更新重启信号，收到后优雅退出（触发各窗体保存）
            ListenForRestartSignal();
            // 读取配置并设置开机启动
            SetStartup();
            bossKey = new BossKeyController(PrepareBossHide, QueueReminderCheck);
            hotkeyHandler = new HotKeyHandlerForm(); // 初始化热键处理
            SetupTray(); // 托盘常驻：关掉所有窗口只是缩回托盘，进程不退出
            SetupReminders(); // 待办到点提醒（置顶小窗）
            // 创建并显示初始窗体
            var session = DesktopSession.Read();
            if (session != null && session.Count > 0)
            {
                DesktopSession.Restoring = true;
                try
                {
                    foreach (string path in session)
                        try { AddNewForm(Path.GetFileName(path)); } catch (Exception e) { Program.LogError(e); }
                }
                finally { DesktopSession.Restoring = false; DesktopSession.Remember(); }
            }
            if (!Application.OpenForms.OfType<note>().Any()) AddNewForm(restoreLatest: session == null);
        }

        // 托盘图标 + 右键菜单；左键单击 = 唤回已开的便签窗，全关了才新建
        private void SetupTray()
        {
            Icon icon;
            try
            {
                icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch
            {
                icon = SystemIcons.Application;
            }

            trayIcon = new NotifyIcon
            {
                Icon = icon,
                Text = "小羊便签",
                Visible = true
            };
            trayMenu = CreateTrayMenu();
            trayIcon.ContextMenuStrip = trayMenu;
            trayIcon.MouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Left) RecallLatestNote();
            };
        }

        internal void RecallLatestNote()
        {
            if (DesktopSession.Exiting) return;
            if (bossKey != null && bossKey.IsHidden)
            {
                bossKey.Restore();
                return;
            }
            var latest = Application.OpenForms.OfType<note>()
                .Where(window => !window.IsDisposed && !window.Disposing && (window.Visible || window.IsEdgeDocked))
                .OrderByDescending(window => window.LastUsedOrder)
                .FirstOrDefault();
            if (latest == null) AddNewForm();
            else latest.ShowNoteWindow();
        }

        internal void ToggleBossKey()
        {
            if (DesktopSession.Exiting || stopping) return;
            bossKey?.Toggle();
        }

        internal void ToggleClickThrough()
        {
            if (DesktopSession.Exiting || stopping) return;
            if (bossKey != null && bossKey.IsHidden) bossKey.Restore();

            bool anyCleared = ScreenshotHelper.ClearAllClickThrough();
            foreach (var n in Application.OpenForms.OfType<note>().ToArray())
            {
                if (!n.IsDisposed && n.IsClickThrough)
                {
                    n.SetClickThrough(false);
                    anyCleared = true;
                }
            }
            foreach (var form in Application.OpenForms.Cast<Form>().ToArray())
            {
                if (!form.IsDisposed && !(form is note) && WindowClickThrough.IsEnabled(form))
                {
                    WindowClickThrough.Set(form, false);
                    anyCleared = true;
                }
            }
            if (anyCleared)
            {
                FloatingNotice.ShowNotice("已恢复鼠标交互");
                return;
            }

            var active = Form.ActiveForm;
            if (active != null && !active.IsDisposed)
            {
                if (active is note activeNote)
                {
                    activeNote.SetClickThrough(true);
                    string shortcut = GlobalHotkeys.FormatDisplay(InitConfig.GetConfigValue(InitConfig.ClickThroughHotkeyKey));
                    string hint = string.IsNullOrEmpty(shortcut)
                        ? "便签已开启鼠标穿透，点击右上角小羊恢复"
                        : $"便签已开启鼠标穿透，点击右上角小羊或按 {shortcut} 恢复";
                    FloatingNotice.ShowNotice(hint, activeNote);
                    return;
                }
                ScreenshotHelper.TryEnableClickThrough(active);
            }
        }

        private void PrepareBossHide()
        {
            FloatingNotice.CloseAll();
            foreach (var overlay in Application.OpenForms.OfType<ScreenOverlay>().ToArray())
            {
                if (!overlay.IsDisposed && overlay.Visible) overlay.Close();
            }
        }

        internal void ApplyHotkeySettings(Dictionary<string, string> keys)
        {
            hotkeyHandler?.ApplyKeys(keys);
        }

        internal void ApplyStartupSetting() => SetStartup();

        internal void ApplyTaskbarSetting()
        {
            bool show = InitConfig.ShowTaskbarIcons;
            foreach (Form f in Application.OpenForms.Cast<Form>().ToArray())
            {
                if (f.IsDisposed || f is HotKeyHandlerForm || f is ClickThroughEarForm || f is FloatingNotice || f is RecordedTimeTip) continue;
                if (f.ShowInTaskbar != show) f.ShowInTaskbar = show;
            }
        }

        internal void ApplyLiveTheme(NoteTheme theme)
        {
            if (historyForm != null && !historyForm.IsDisposed) historyForm.ApplyTheme(theme);
            if (todoForm != null && !todoForm.IsDisposed) todoForm.ApplyTheme(theme);
        }

        internal void RestoreEdgeDockedTodo()
        {
            if (todoForm != null && !todoForm.IsDisposed && todoForm.IsEdgeDocked)
                todoForm.RestoreFromEdge(activate: false);
        }

        private TrayMenu CreateTrayMenu()
        {
            var menu = new TrayMenu();
            menu.AddItem("新建便签", () => AddNewForm());
            menu.AddItem("便签列表", () => AddNewForm2(InitConfig.GetConfigValue("notesPath")));
            menu.AddItem("待办清单", () => ShowTodoList(), true);
            menu.AddItem("设置", () => AddNewForm3());
            menu.AddItem("退出", () => ExitApplication());
            return menu;
        }

        // One independent window per occurrence. Undelivered items stay eligible.
        private void SetupReminders()
        {
            reminderTimer = new System.Windows.Forms.Timer { Interval = 30 * 1000 };
            reminderTimer.Tick += (s, e) => CheckReminders();
            reminderTimer.Start();
            TodoStore.Changed += OnReminderDataChanged;
            SystemEvents.PowerModeChanged += OnReminderPowerChanged;
            SystemEvents.SessionSwitch += OnReminderSessionSwitch;
            SystemEvents.DisplaySettingsChanged += OnReminderDisplayChange;
            SystemEvents.TimeChanged += OnReminderDisplayChange;
            QueueReminderCheck();
        }

        private void QueueReminderCheck()
        {
            if (stopping || reminderCheckQueued || hotkeyHandler == null || hotkeyHandler.IsDisposed || !hotkeyHandler.IsHandleCreated) return;
            reminderCheckQueued = true;
            try { hotkeyHandler.BeginInvoke((Action)(() => { reminderCheckQueued = false; if (reminderTimer != null && !hotkeyHandler.IsDisposed) CheckReminders(); })); }
            catch (InvalidOperationException) { reminderCheckQueued = false; }
        }
        private void OnReminderDisplayChange(object sender, EventArgs e) => QueueReminderCheck();
        private void OnReminderDataChanged() { if (!checkingReminders) QueueReminderCheck(); }
        private void OnReminderPowerChanged(object s, PowerModeChangedEventArgs e) { if (e.Mode == PowerModes.Resume) QueueReminderCheck(); }
        private void OnReminderSessionSwitch(object s, SessionSwitchEventArgs e) { if (e.Reason == SessionSwitchReason.SessionUnlock) QueueReminderCheck(); }

        private void CheckReminders()
        {
            if (checkingReminders || stopping || (bossKey != null && bossKey.IsHidden)) return;
            checkingReminders = true;
            bool waiting = false;
            try
            {
                var due = TodoStore.TakeDue();
                foreach (var popup in Reminders.ToArray())
                {
                    var item = popup.Occurrence();
                    if (item == null) popup.Close();
                    else popup.UpdateBody(item.Text);
                }
                PositionReminders();
                bool allowPopup = InitConfig.ReminderPopupEnabled;
                var shown = new List<TodoItem>();
                foreach (var item in due)
                {
                    if (!allowPopup)
                    {
                        shown.Add(item);
                        continue;
                    }
                    if (Reminders.Count >= 3) { waiting = true; break; }
                    if (Reminders.Any(p => p.Occurrence() == item)) continue;
                    try
                    {
                        if (ShowReminderPopup(item.Text, item.Id) == null) { waiting = true; break; }
                        shown.Add(item);
                    }
                    catch (Exception error) { Program.LogError(error); waiting = true; }
                }
                if (shown.Count > 0)
                {
                    PlayReminderSound();
                    TodoStore.MarkReminded(shown);
                }
            }
            catch (Exception error)
            {
                Program.LogError(error);
            }
            finally
            {
                checkingReminders = false;
                if (reminderTimer != null)
                {
                    try
                    {
                        int interval = waiting ? 30000 : TodoStore.NextCheckInterval(DateTime.Now);
                        reminderTimer.Stop();
                        if (interval > 0) { reminderTimer.Interval = interval; reminderTimer.Start(); }
                    }
                    catch (Exception error)
                    {
                        reminderTimer.Interval = 30000;
                        reminderTimer.Start();
                        Program.LogError(error);
                    }
                }
            }
        }

        private Rectangle ReminderArea()
        {
            var first = Reminders.FirstOrDefault(f => !f.Dragged);
            return first == null ? Screen.FromPoint(Cursor.Position).WorkingArea : Screen.FromControl(first).WorkingArea;
        }

        private int PositionReminders()
        {
            var area = ReminderArea();
            int bottom = area.Bottom - 16;
            foreach (var popup in Reminders)
            {
                if (popup.Dragged && Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(popup.Bounds))) continue;
                popup.Dragged = false;
                bottom -= popup.Height;
                popup.StackOrigin = new Point(Math.Max(area.Left, area.Right - popup.Width - 16), Math.Max(area.Top, bottom));
                popup.Location = popup.StackOrigin;
                bottom -= 8;
            }
            return bottom - area.Top - 16;
        }

        private ReminderPopup ShowReminderPopup(string body, int id)
        {
            var occurrence = TodoStore.Find(id);
            var created = occurrence?.Created;
            var due = occurrence?.Due;
            var th = NoteTheme.Current();
            var dp = DesktopPalette.For(th);
            var wa = ReminderArea();
            float s = UiDpi.FactorForScreen(Screen.FromRectangle(wa));
            int room = PositionReminders();
            if (Reminders.Count > 0 && room < (int)Math.Ceiling(148 * s)) return null;
            int pad = (int)Math.Round(13 * s);
            int wide = (int)Math.Round(CompactLayout.Width * s) - pad * 2;
            wide = Math.Min(wide, Math.Max(120, wa.Width - pad * 2 - 32));

            var f = new ReminderPopup
            {
                Text = "待办提醒",
                Icon = FormChrome.AppIcon,
                BackColor = dp.Surface,
                Font = new Font("Microsoft YaHei UI", 9f),
                MaximizeBox = false,
                MinimizeBox = false,
                ShowInTaskbar = false,
                TopMost = true,
                StartPosition = FormStartPosition.Manual
            };
            f.Occurrence = () =>
            {
                var item = TodoStore.Find(id);
                return item != null && !item.Done && item.Created == created && item.Due == due ? item : null;
            };
            f.ResizeBegin += (sender, args) => f.Dragged = true;
            f.Paint += (sender, args) => FormChrome.DrawWindowEdge(args.Graphics, f.ClientSize, th);
            var chromeBar = FormChrome.ApplyStandardHeader(f, "待办提醒", th,
                showIcon: true, logicalHeight: FormChrome.NoteHeaderHeight, drawBottomRule: false);
            f.OwnFont(f.Font);

            var lbl = new Label
            {
                AutoSize = false,
                ForeColor = dp.Ink,
                BackColor = dp.Surface,
                Font = new Font("Microsoft YaHei UI", 10f), // ~13.5 DIP
                UseMnemonic = false,
                Text = body
            };
            int textWidth = wide - SystemInformation.VerticalScrollBarWidth;
            int textH = TextRenderer.MeasureText(lbl.Text, lbl.Font, new Size(textWidth, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            var view = MakePopupButton("查看", true, dp, s);
            var done = MakePopupButton("完成", false, dp, s);
            f.OwnFont(lbl.Font);
            f.OwnFont(view.Font);
            f.OwnFont(done.Font);
            int bodyTop = chromeBar.Bottom + pad;
            int available = Math.Min(room, Math.Max((int)Math.Ceiling(148 * s), (wa.Height - 40) / 2));
            int maxBodyHeight = Math.Max(lbl.Font.Height * 2, available - bodyTop - pad - view.Height - pad);
            maxBodyHeight = Math.Min(maxBodyHeight, (int)Math.Round(CompactLayout.Height * s) - bodyTop - pad - view.Height - pad);
            var scroll = new Panel
            {
                Name = "reminderBody",
                AutoScroll = true,
                BackColor = dp.Surface,
                Bounds = new Rectangle(pad, bodyTop, wide, Math.Min(Math.Max(textH, lbl.Font.Height * 2), maxBodyHeight))
            };
            lbl.Bounds = new Rectangle(0, 0, textWidth, Math.Max(textH, lbl.Font.Height * 2));
            scroll.Controls.Add(lbl);
            f.UpdateBody = text =>
            {
                if (lbl.Text == text) return;
                lbl.Text = text;
                lbl.Height = Math.Max(scroll.Height, TextRenderer.MeasureText(text, lbl.Font, new Size(textWidth, int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height);
            };
            int by = scroll.Bottom + pad;
            view.Location = new Point(pad + wide - view.Width, by);
            done.Location = new Point(view.Left - (int)Math.Round(9 * s) - done.Width, by);

            f.Controls.Add(scroll);
            f.Controls.Add(done);
            f.Controls.Add(view);
            f.ClientSize = new Size(wide + pad * 2, by + view.Height + pad);
            f.AcceptButton = view;

            done.Click += (s2, e2) =>
            {
                var item = f.Occurrence();
                if (item != null) TodoStore.SetDone(item, true);
                f.Close();
            };
            view.Click += (s2, e2) =>
            {
                var item = f.Occurrence();
                f.Close();
                if (item != null) ShowTodoList(item.Id);
            };
            f.Disposed += (sender, args) =>
            {
                Reminders.Remove(f);
                if (stopping || checkingReminders) return;
                PositionReminders();
                QueueReminderCheck();
            };
            Reminders.Add(f);
            try
            {
                PositionReminders();
                f.Show();
                ShakeWindow(f);
                return f;
            }
            catch { f.Dispose(); throw; }
        }

        // 设置页「待办提醒」：remindMode=1 才响铃；老配置没这个键按 0（仅弹窗）
        private static bool ReminderSoundEnabled() => InitConfig.ReminderSoundEnabled;

        // 内嵌铃声：不依赖 Windows 声音方案与注册表事件（那些在不少机器上根本没配图录，等于没声）
        private const string ReminderSoundResource = "KimNotes.remind.wav";
        private static System.Media.SoundPlayer reminderPlayer;

        private static void PlayReminderSound()
        {
            if (!ReminderSoundEnabled()) return;
            try
            {
                if (reminderPlayer == null)
                {
                    using (var res = Assembly.GetExecutingAssembly().GetManifestResourceStream(ReminderSoundResource))
                    {
                        if (res == null) throw new FileNotFoundException(ReminderSoundResource);
                        var ms = new MemoryStream();
                        res.CopyTo(ms);
                        ms.Position = 0;
                        reminderPlayer = new System.Media.SoundPlayer(ms);
                    }
                }
                reminderPlayer.Play();
                return;
            }
            catch
            {
                // 内嵌资源读不到才退回系统声音
            }
            System.Media.SystemSounds.Exclamation.Play();
        }

        // 提醒窗按钮：圆角自绘 32 DIP 按钮，适配明暗与主题
        private static Button MakePopupButton(string text, bool primary, DesktopPalette dp, float s)
        {
            var font = new Font("Microsoft YaHei UI", 9f, primary ? FontStyle.Bold : FontStyle.Regular);
            var b = new RoundedReminderButton(primary, dp, s)
            {
                Text = text,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand,
                TabStop = false,
                Font = font,
                Size = new Size(Math.Max((int)Math.Round(72 * s), TextRenderer.MeasureText(text, font).Width + (int)Math.Round(24 * s)),
                    (int)Math.Round(32 * s))
            };
            b.FlatAppearance.BorderSize = 0;
            return b;
        }

        private sealed class RoundedReminderButton : Button
        {
            private readonly bool primary;
            private readonly DesktopPalette dp;
            private readonly float s;
            private bool hover;

            internal RoundedReminderButton(bool primary, DesktopPalette dp, float s)
            {
                this.primary = primary;
                this.dp = dp;
                this.s = s;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
                MouseEnter += (sd, e) => { hover = true; Invalidate(); };
                MouseLeave += (sd, e) => { hover = false; Invalidate(); };
            }

            protected override void OnPaintBackground(PaintEventArgs e) => e.Graphics.Clear(dp.Surface);

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                int r = (int)Math.Round(7 * s);
                Color bg = primary
                    ? (hover ? DesktopPalette.Mix(dp.Accent, Color.Black, 0.08f) : dp.Accent)
                    : (hover ? dp.Tint : dp.Field);
                Color fg = primary ? dp.PrimaryInk : dp.Ink;
                using (var path = ToolIconButton.RoundedPath(new Rectangle(0, 0, Width - 1, Height - 1), r))
                {
                    using (var fill = new SolidBrush(bg)) e.Graphics.FillPath(fill, path);
                    if (!primary) using (var pen = new Pen(dp.Line)) e.Graphics.DrawPath(pen, path);
                }
                TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, fg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }

        // 无边框提醒卡片保留柔和投影与 8px 圆角
        private sealed class ReminderPopup : AppWindow
        {
            internal Func<TodoItem> Occurrence;
            internal Action<string> UpdateBody;
            internal Point StackOrigin;
            internal bool Dragged;
            protected override int CornerRadius => 8;
            protected override bool ShowWithoutActivation => true;
            private readonly List<Font> ownedFonts = new List<Font>();
            internal void OwnFont(Font font) => ownedFonts.Add(font);
            protected override void Dispose(bool disposing)
            {
                base.Dispose(disposing);
                if (!disposing) return;
                foreach (var font in ownedFonts) font.Dispose();
                ownedFonts.Clear();
            }
            protected override CreateParams CreateParams
            {
                get { return FormChrome.WithShadow(base.CreateParams); }
            }
        }

        // 提醒小窗抖动：左右衰减摆动约 1 秒，抓眼球但不吵
        private static void ShakeWindow(ReminderPopup f)
        {
            if (!SystemInformation.IsMenuAnimationEnabled) return;
            int tick = 0;
            var shake = new System.Windows.Forms.Timer { Interval = 18 };
            bool stopped = false;
            EventHandler stop = null;
            stop = (s, e) =>
            {
                if (stopped) return;
                stopped = true;
                shake.Stop();
                shake.Dispose();
                f.ResizeBegin -= stop;
                f.Disposed -= stop;
            };
            // Once the user takes hold of the card, the attention animation
            // must stop writing Location or it pulls the window back mid-drag.
            f.ResizeBegin += stop;
            f.Disposed += stop;
            shake.Tick += (s, e) =>
            {
                tick++;
                if (f.IsDisposed || tick > 55)
                {
                    if (!f.IsDisposed) f.Location = f.StackOrigin;
                    stop(s, e);
                    return;
                }
                int amp = Math.Max(2, 12 - tick / 5);
                Point origin = f.StackOrigin;
                f.Location = new Point(origin.X + (int)Math.Round(Math.Sin(tick * 1.1) * amp), origin.Y);
            };
            shake.Start();
        }

        // 真正退出：Application.Exit 会触发各窗体 FormClosing 保存
        internal void ExitApplication()
        {
            if (!TodoStore.TryFlush())
            {
                MessageBox.Show("待办尚未保存成功，已保留程序和当前内容。请检查数据目录后重试。", "保存失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            foreach (var n in Application.OpenForms.OfType<note>().ToArray()) if (!n.SaveCurrentNoteSafe()) return;
            DesktopSession.Remember();
            DesktopSession.Exiting = true;
            Application.Exit();
            if (Application.OpenForms.OfType<note>().Any(n => !n.IsDisposed)) DesktopSession.Exiting = false;
        }

        private void ListenForRestartSignal()
        {
            try
            {
                // 在 UI 线程上捕获上下文，供回调切回 UI 线程
                var uiContext = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
                restartEvent = new EventWaitHandle(false, EventResetMode.ManualReset, RestartEventName);
                // 上一轮重启遗留的触发状态要清掉，否则本实例启动即收到退出信号
                restartEvent.Reset();
                ThreadPool.RegisterWaitForSingleObject(restartEvent, (state, timedOut) =>
                {
                    // Application.Exit 会走 FormClosing 保存流程
                    uiContext.Post(_ => ExitApplication(), null);
                }, null, -1, true);
            }
            catch
            {
                // 信号量创建失败时忽略，仅失去优雅重启能力
            }
        }

        /// <summary>
        /// 通知旧实例优雅退出并重启（由当前实例调用，随后自行 Application.Exit）
        /// </summary>
        internal static void RestartApplication()
        {
            RestartCore(() => Process.Start(Application.ExecutablePath, "--config-update"), () => SignalRestart());
        }

        private static void RestartCore(Action launch, Action signal)
        {
            launch(); // If launch fails, keep the running instance and its windows alive.
            signal();
        }

        private static void SignalRestart()
        {
            try
            {
                using (var evt = new EventWaitHandle(false, EventResetMode.ManualReset, RestartEventName))
                {
                    evt.Set();
                }
            }
            catch
            {
            }

        }

        private void SetStartup()
        {
            bool enable = bool.TryParse(InitConfig.GetConfigValue("checkBox1"), out var enabled) && enabled;
            string appName = "小羊便签 WinForms";
            string exePath = Application.ExecutablePath;

            using (var key = Registry.CurrentUser.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"))
            {
                if (key == null) return;
                if (enable)
                {
                    key.SetValue(appName, StartupCommand(exePath));
                }
                else
                {
                    key.DeleteValue(appName, false);
                }
            }
        }

        private static string StartupCommand(string exePath) => "\"" + exePath + "\"";

        private void PreventMultipleInstances()
        {
            string appName = "小羊便签";
            Process currentProcess = Process.GetCurrentProcess();
            var runningProcess = Process.GetProcessesByName(currentProcess.ProcessName);

            foreach (var process in runningProcess)
            {
                if (process.Id == currentProcess.Id) continue;

                string processPath;
                try
                {
                    processPath = process.MainModule?.FileName;
                }
                catch
                {
                    // 无法访问其他进程（如权限不同）时跳过
                    continue;
                }

                if (processPath == currentProcess.MainModule.FileName)
                {
                    // 配置更新重启：新实例已发信号让旧实例优雅退出，等待其结束
                    if (Environment.GetCommandLineArgs().Contains("--config-update"))
                    {
                        try
                        {
                            process.WaitForExit(5000);
                            if (!process.HasExited)
                            {
                                MessageBox.Show("旧窗口尚未退出，请先处理保存提示，再重新启动程序。", "小羊便签", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                                Environment.Exit(0);
                            }
                        }
                        catch { }
                        return;
                    }
                    else
                    {
                        MessageBox.Show($"{appName} 已经在运行中！", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        Environment.Exit(0); // 退出当前进程
                    }
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                TodoStore.Changed -= OnReminderDataChanged;
                SystemEvents.PowerModeChanged -= OnReminderPowerChanged;
                SystemEvents.SessionSwitch -= OnReminderSessionSwitch;
                SystemEvents.DisplaySettingsChanged -= OnReminderDisplayChange;
                SystemEvents.TimeChanged -= OnReminderDisplayChange;
                stopping = true;
                foreach (var popup in Reminders.ToArray()) popup.Dispose();
            }
            // 先隐形再释放，否则进程结束后任务栏会留一个点不动的死图标
            if (trayIcon != null)
            {
                trayIcon.Visible = false;
                trayIcon.Dispose();
                trayIcon = null;
            }
            hotkeyHandler?.Dispose();
            trayMenu?.Dispose();
            bossKey?.Dispose();
            restartEvent?.Dispose();
            reminderTimer?.Stop();
            reminderTimer?.Dispose();
            base.Dispose(disposing);
        }
        public note AddNewForm(string fileName = null, bool restoreLatest = false)
        {
            if (!string.IsNullOrEmpty(fileName))
            {
                var path = Path.GetFullPath(Path.Combine(InitConfig.GetConfigValue("notesPath"), fileName));
                var existing = Application.OpenForms.OfType<note>().FirstOrDefault(n =>
                    string.Equals(n.FilePath, path, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    existing.ShowNoteWindow();
                    return existing;
                }
            }
            note form = new note(fileName, restoreLatest);
            form.Show();
            return form;
        }

        public void AddNewForm2(string path)
        {
            // 检查history窗体实例是否已存在
            if (historyForm == null || historyForm.IsDisposed)
            {
                historyForm = new history(path);
                historyForm.FormClosed += (sender, e) => historyForm = null; // 确保再次可以打开
                historyForm.Show();
            }
            else
            {
                historyForm.Focus(); // 如果已经打开，则让它获得焦点
            }
        }

        public void AddNewForm3()
        {            // 检查ConfigForm窗体实例是否已存在
            if (configForm == null || configForm.IsDisposed)
            {
                configForm = new ConfigForm();
                configForm.FormClosed += (sender, e) => configForm = null; // 确保再次可以打开
                configForm.Show();
            }
            else
            {
                configForm.Focus(); // 如果已经打开，则让它获得焦点
            }
        }

        /// <summary>待办清单：全局只有一张，任何入口都是激活+置前；可指定要高亮闪一下的待办。</summary>
        public void ShowTodoList(int highlightId = -1)
        {
            if (todoForm == null || todoForm.IsDisposed)
            {
                if (!TodoStore.TryLoad(true)) return;
                todoForm = new TodoListForm();
                todoForm.FormClosed += (sender, e) => todoForm = null; // 确保再次可以打开
                todoForm.Show();
            }
            todoForm.BringForward(highlightId);
        }
    }
}
