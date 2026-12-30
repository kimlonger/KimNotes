using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using KimNotes.utils;
using KimNotes.Windows.Capture;
using KimNotes.Windows.Notes;
using KimNotes.Windows.Presentation;
using KimNotes.Windows.Settings;
using KimNotes.Windows.Summary;
using KimNotes.Windows.Todos;
using KimNotes.Windows.Transfer;

namespace KimNotes.Windows.Runtime
{
    internal sealed class DesktopRuntime : IDisposable
    {
        private readonly Application app;
        private readonly NoteWorkspace notes = new NoteWorkspace();
        private SettingsActivity activity;
        private CloudSync cloud;
        private CaptureWorkspace capture;
        private TransferWorkspace transfer;
        private WorkSummarySession workSummary;
        private TodoReminderService reminders;
        private DesktopUpdates updates;
        private GlobalHotkeys hotkeys;
        private DesktopTray tray;
        private DesktopSettings settings;
        private StartupLoginNotice loginNotice;
        private BossKeyController bossKey;
        private CaptureNotice statusNotice;
        private bool trayExitRequested;

        internal DesktopRuntime(Application app) { this.app = app; }

        internal void Start(bool manualLaunch)
        {
            InitConfig.InitSettings();
            CloudStore.MigrateLegacyLocalNotes();
            activity = new SettingsActivity();
            DesktopCardTheme.Ensure();
            cloud = new CloudSync(openNotes: () => notes.OpenNotes);
            bossKey = new BossKeyController(app, PrepareBossKeyHide, () => reminders?.ResumeFromSuppression());
            capture = new CaptureWorkspace(notes.InsertImage, CreateNoteFromCaptureText, AppendNoteFromCaptureText);
            transfer = new TransferWorkspace(cloud, ShowAccount);
            workSummary = new WorkSummarySession(notes, cloud, ShowAccount);
            reminders = new TodoReminderService(ShowTodo, () => bossKey.IsHidden);
            updates = new DesktopUpdates(TryExit);
            updates.Checking += () => _ = activity.RefreshAnnouncementsAsync();
            updates.VersionChecked += activity.RecordUpdateCheck;
            hotkeys = new GlobalHotkeys(capture.StartCapture, capture.Recall, capture.Previous, capture.Next,
                Recall, ToggleBossKey, ToggleClickThrough);
            settings = new DesktopSettings(notes, hotkeys, cloud, ApplyTaskbar, () =>
            {
                capture.ApplyPrivacyMode();
                activity.ApplyPrivacyMode();
                transfer.ApplyBackgroundPreference();
                workSummary.NotifyPrivacyOrStorageChanged();
            });
            notes.ClickThroughChanged += (note, enabled) => OnClickThroughChanged("便签", enabled);
            capture.ClickThroughChanged += (pin, enabled) => OnClickThroughChanged("贴图", enabled);
            notes.CaptureRequested += capture.StartCapture;
            notes.ImagePreviewRequested += capture.Preview;
            notes.ToolsRequested += transfer.Show;
            notes.SummaryRequested += ShowWorkSummary;
            notes.ToolsAvailable = () => true;
            notes.TodoRequested += () => ShowTodo(-1);
            notes.SettingsRequested += ShowSettings;
            notes.TodoCreated += todo => ShowTodo(todo.Id);
            try { hotkeys.Restore(GlobalHotkeys.Read()); }
            catch (InvalidOperationException error) { Program.LogError(error); }
            tray = new DesktopTray(Recall,
                new[]
                {
                    ("新建便签", (Action)(() => notes.New())),
                    ("便签列表", (Action)(() => OpenFromTray(notes.ShowCatalog))),
                    ("待办清单", (Action)(() => OpenFromTray(() => ShowTodo(-1))))
                },
                new[]
                {
                    ("检查更新", (Action)(() => OpenFromTray(() => updates.Check(true)))),
                    ("设置", (Action)(() => OpenFromTray(ShowSettings))),
                    ("退出", (Action)Exit)
                });
            tray.BeforeOpen(RefreshTrayMenu);
            notes.Restore();
            Storage.NotesChanged += RetryNoteRestoration;
            reminders.Start();
            updates.Start();
            DesktopSettings.RefreshStartupCommand(manualLaunch);
            if (manualLaunch) ShowStartupLogin();
        }

        internal void Recall()
        {
            if (bossKey?.IsHidden == true) bossKey.Restore();
            else notes.Recall();
        }

        private void ToggleBossKey() => bossKey?.Toggle();

        private void PrepareBossKeyHide()
        {
            capture?.CancelSelection();
            capture?.CloseTransientCards();
            transfer?.CloseTransientNotice();
            statusNotice?.Close();
            foreach (var todo in app.Windows.OfType<TodoWindow>().ToArray())
                todo.CollapseHoverPreview();
        }

        private void CreateNoteFromCaptureText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            if (bossKey?.IsHidden == true) bossKey.Restore();
            notes.New(text);
        }

        private void AppendNoteFromCaptureText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            if (bossKey?.IsHidden == true) bossKey.Restore();
            notes.AppendText(text);
        }

        private int ClickThroughCount() => notes.ClickThroughCount + (capture?.ClickThroughCount ?? 0);

        private void ToggleClickThrough()
        {
            if (ClickThroughCount() > 0)
            {
                ClearClickThrough(announce: true);
                return;
            }
            var pin = capture?.ActivePin();
            if (pin != null)
            {
                pin.SetClickThrough(true);
                return;
            }
            var note = notes.ActiveNote();
            if (note != null) note.SetClickThrough(true);
        }

        private void ClearClickThrough(bool announce)
        {
            int cleared = notes.ClearAllClickThrough() + (capture?.ClearAllClickThrough() ?? 0);
            if (announce && cleared > 0) ShowStatusNotice("已恢复鼠标交互");
        }

        private void OnClickThroughChanged(string label, bool enabled)
        {
            if (!enabled || app.Dispatcher.HasShutdownStarted || DesktopSession.Exiting) return;
            string shortcut = FormatHotkeyGesture(InitConfig.GetConfigValue(InitConfig.ClickThroughHotkeyKey));
            ShowStatusNotice(string.IsNullOrEmpty(shortcut)
                ? $"{label}已开启鼠标穿透，点击右上角小羊恢复"
                : $"{label}已开启鼠标穿透，点击右上角小羊或按 {shortcut} 恢复");
        }

        private static string FormatHotkeyGesture(string raw) => GlobalHotkeys.FormatDisplay(raw);

        private void ShowStatusNotice(string message)
        {
            if (app.Dispatcher.HasShutdownStarted || DesktopSession.Exiting) return;
            statusNotice?.Close();
            var next = new CaptureNotice(message, null);
            statusNotice = next;
            next.Closed += (sender, args) => { if (ReferenceEquals(statusNotice, next)) statusNotice = null; };
            next.Show();
        }

        private void RefreshTrayMenu(System.Windows.Controls.ContextMenu menu) => notes.ApplyRecentCardTheme();

        private void RetryNoteRestoration()
        {
            if (!app.Dispatcher.HasShutdownStarted) app.Dispatcher.BeginInvoke(new Action(notes.RestorePending));
        }

        internal void RecallFromLaunch()
        {
            Recall();
            if (loginNotice?.IsVisible == true) loginNotice.Activate();
            else ShowStartupLogin();
        }

        private void OpenFromTray(Action open)
        {
            notes.ApplyRecentCardTheme();
            open();
        }

        private T Show<T>(Func<T> create) where T : Window
        {
            var window = app.Windows.OfType<T>().FirstOrDefault();
            if (window == null)
            {
                window = create();
                window.Show();
            }
            else
            {
                if (!window.IsVisible) window.Show();
                if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                window.Activate();
            }
            return window;
        }

        private void ShowSettings()
        {
            _ = activity.RefreshAnnouncementsAsync();
            Show(() =>
            {
                var window = new SettingsWindow(ApplySettings, cloud, active =>
                {
                    try { hotkeys.SetSuspended(active); }
                    catch (InvalidOperationException error) { Program.LogError(error); }
                });
                window.ConnectInformation(activity, () => updates.Check(true));
                return window;
            });
        }

        private string ApplySettings(Dictionary<string, string> changes)
        {
            string error = settings.Apply(changes);
            if (!string.IsNullOrEmpty(error)) return error;

            notes.RefreshClickThroughEars();
            capture?.RefreshClickThroughEars();

            if (changes.ContainsKey(InitConfig.NoteEdgeDockKey) && !InitConfig.NoteEdgeDockEnabled)
                foreach (var note in app.Windows.OfType<NoteWindow>().ToArray()) note.RestoreFromEdge();
            if (changes.ContainsKey(InitConfig.TodoEdgeDockKey) && !InitConfig.TodoEdgeDockEnabled)
                foreach (var todo in app.Windows.OfType<TodoWindow>().ToArray()) todo.RestoreFromEdge();
            return null;
        }

        private void ShowAccount() => Show(() => new AccountWindow(cloud, changes =>
        {
            string error = ApplySettings(changes);
            if (string.IsNullOrEmpty(error))
                foreach (var window in app.Windows.OfType<SettingsWindow>()) window.AcceptCurrentStorageLocations();
            return error;
        }));

        private void ShowWorkSummary() => Show(() => new WorkSummaryWindow(workSummary));

        private void ShowStartupLogin()
        {
            if (loginNotice != null || !StartupLoginNotice.ShouldShowOnFirstLaunch(cloud)) return;
            loginNotice = new StartupLoginNotice(() =>
            {
                if (StartupLoginNotice.ShouldShow(cloud)) ShowAccount();
            });
            var visibleNotes = app.Windows.OfType<NoteWindow>()
                .Where(window => window.IsVisible && window.WindowState != WindowState.Minimized)
                .ToArray();
            var owner = visibleNotes.FirstOrDefault(window => window.IsActive) ?? visibleNotes.LastOrDefault();
            if (owner != null)
            {
                loginNotice.Owner = owner;
                loginNotice.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            loginNotice.Closed += (sender, args) =>
            {
                cloud.Changed -= UpdateStartupLogin;
                loginNotice = null;
            };
            cloud.Changed += UpdateStartupLogin;
            loginNotice.Show();
        }

        private void UpdateStartupLogin()
        {
            if (!app.Dispatcher.CheckAccess())
            {
                app.Dispatcher.BeginInvoke(new Action(UpdateStartupLogin));
                return;
            }
            if (!StartupLoginNotice.ShouldShow(cloud)) loginNotice?.Close();
        }

        private void ShowTodo(int id)
        {
            var window = app.Windows.OfType<TodoWindow>().FirstOrDefault() ?? new TodoWindow(file =>
            {
                try { notes.Open(file); }
                catch (Exception error) { DesktopDialog.Show("无法打开便签", error.Message); }
            });
            window.ShowTodo(id);
        }

        private void ApplyTaskbar(bool show)
        {
            foreach (var window in app.Windows.OfType<Window>().Where(window => window is SettingsWindow ||
                window is AccountWindow || window is TodoWindow || window is TodoEditor || window is NoteCatalogWindow ||
                window is WorkSummaryWindow).ToArray())
                window.ShowInTaskbar = show;
            notes.ChangeTaskbarVisibility(show);
        }

        private async void Exit()
        {
            if (trayExitRequested || DesktopSession.Exiting) return;
            if (!CloudSync.FlushOpen() || !TodoStore.TryFlush())
            {
                DesktopDialog.Show("内容尚未保存", "仍有内容未保存，请处理后再退出。");
                return;
            }

            trayExitRequested = true;
            try
            {
                if (cloud != null)
                {
                    using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
                    {
                        var upload = cloud.SyncBeforeExit(timeout.Token);
                        if (await Task.WhenAny(upload, Task.Delay(Timeout.Infinite, timeout.Token)) == upload)
                            await upload;
                    }
                }
            }
            catch (Exception error) { Program.LogError(error); }
            finally { trayExitRequested = false; }

            if (!DesktopSession.Exiting && !TryExit(null))
                DesktopDialog.Show("内容尚未保存", "仍有内容未保存，请处理后再退出。");
        }

        internal bool Replace(Func<bool> authorize) => TryExit(authorize);

        private bool TryExit(Func<bool> authorize)
        {
            if (DesktopSession.Exiting || !CloudSync.FlushOpen() || !TodoStore.TryFlush()) return false;
            notes.Remember();
            if (authorize != null && !authorize()) return false;
            DesktopSession.Exiting = true;
            app.Shutdown();
            return true;
        }

        public void Dispose()
        {
            Storage.NotesChanged -= RetryNoteRestoration;
            if (cloud != null) cloud.Changed -= UpdateStartupLogin;
            statusNotice?.Close();
            bossKey?.Dispose();
            tray?.Dispose();
            hotkeys?.Dispose();
            updates?.Dispose();
            activity?.Dispose();
            reminders?.Dispose();
            workSummary?.Dispose();
            transfer?.Dispose();
            capture?.Dispose();
            cloud?.Dispose();
        }
    }
}
