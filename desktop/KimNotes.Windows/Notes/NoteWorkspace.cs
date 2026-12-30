using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media.Imaging;
using KimNotes.utils;
using KimNotes.Windows.Presentation;

namespace KimNotes.Windows.Notes
{
    internal sealed class NoteWorkspace
    {
        private readonly List<NoteWindow> windows = new List<NoteWindow>();
        private readonly List<string> pendingRestore = new List<string>();
        private NoteWindow recent;
        private Size? pendingSize;
        private NoteCatalogWindow catalog;
        internal NoteRepository Repository { get; } = new NoteRepository();
        internal Func<bool> ToolsAvailable { get; set; }
        internal bool CanOpenTools => ToolsAvailable?.Invoke() == true;
        internal IEnumerable<ICloudNote> OpenNotes => windows.ToArray();
        internal event Action CaptureRequested;
        internal event Action<BitmapSource, System.Drawing.Point> ImagePreviewRequested;
        internal event Action ToolsRequested;
        internal event Action SummaryRequested;
        internal event Action TodoRequested;
        internal event Action SettingsRequested;
        internal event Action<TodoItem> TodoCreated;
        internal event Action<NoteWindow, bool> ClickThroughChanged;
        internal int ClickThroughCount => windows.Count(note => note.IsClickThrough);
        internal void NotifyClickThroughChanged(NoteWindow note, bool enabled) => ClickThroughChanged?.Invoke(note, enabled);

        internal int ClearAllClickThrough()
        {
            int count = 0;
            foreach (var note in windows.ToArray())
                if (note.IsClickThrough && note.SetClickThrough(false)) count++;
            return count;
        }

        internal NoteWindow ActiveNote() =>
            windows.FirstOrDefault(note => note.IsActive && note.IsVisible && !note.IsClickThrough);
        internal Action Capture => () => CaptureRequested?.Invoke();
        internal void PreviewImage(BitmapSource image, System.Drawing.Point anchor) => ImagePreviewRequested?.Invoke(image, anchor);
        internal Action ShowTools => () => ToolsRequested?.Invoke();
        internal Action ShowSummary => () => SummaryRequested?.Invoke();
        internal Action ShowTodos => () => TodoRequested?.Invoke();
        internal Action ShowSettings => () => SettingsRequested?.Invoke();

        internal NoteWindow New(string text = null, NoteWindow source = null)
        {
            if (InitConfig.ReuseNoteSize && NotePlacement.NormalSize(source) is Size size) pendingSize = size;
            return OpenWindow(null, text);
        }

        internal void IncludeCurrentSize(Dictionary<string, string> changes)
        {
            if (!InitConfig.ReuseNoteSize && !Storage.Incognito &&
                changes.TryGetValue(InitConfig.ReuseNoteSizeKey, out var value) && value == bool.TrueString &&
                NotePlacement.NormalSize(recent) is Size size)
                changes[NotePlacement.LastSizeKey] = size.ToString(CultureInfo.InvariantCulture);
        }

        private void RememberSize()
        {
            if (pendingSize is not Size size || DesktopSession.Restoring) return;
            pendingSize = null;
            if (!InitConfig.ReuseNoteSize || Storage.Incognito || DesktopSession.Exiting) return;
            string value = size.ToString(CultureInfo.InvariantCulture);
            if (value == InitConfig.GetConfigValue(NotePlacement.LastSizeKey)) return;
            try { InitConfig.SetConfigValue(NotePlacement.LastSizeKey, value); }
            catch (Exception error) { Program.LogError(error); }
        }

        internal NoteWindow Open(string file)
        {
            var path = Repository.Resolve(file);
            var existing = windows.FirstOrDefault(note => string.Equals(note.FilePath, path, StringComparison.OrdinalIgnoreCase));
            var opened = existing == null ? OpenWindow(path, null) : Reveal(existing);
            ForgetPending(path);
            return opened;
        }

        internal void Restore()
        {
            var session = DesktopSession.ReadRecordedPaths();
            DesktopSession.Restoring = true;
            try
            {
                pendingRestore.Clear();
                if (session != null)
                {
                    pendingRestore.AddRange(session);
                    RestorePending();
                }
                else if (!Storage.Incognito)
                {
                    try
                    {
                        var file = Repository.VisibleFiles().FirstOrDefault();
                        if (file != null) Open(file);
                    }
                    catch (Exception error) { Program.LogError(error); }
                }
                if (windows.Count == 0) New();
            }
            finally
            {
                DesktopSession.Restoring = false;
                Remember();
            }
        }

        internal void RestorePending()
        {
            if (Storage.Incognito || DesktopSession.Exiting || pendingRestore.Count == 0) return;
            bool wasRestoring = DesktopSession.Restoring;
            int previousCount = pendingRestore.Count;
            DesktopSession.Restoring = true;
            try
            {
                string directory = Repository.DirectoryPath;
                foreach (string path in pendingRestore.ToArray())
                {
                    if (!DesktopSession.CanReopen(path, directory)) continue;
                    try { Open(path); }
                    catch (Exception error) { Program.LogError(error); }
                }
            }
            catch (Exception error) { Program.LogError(error); }
            finally { DesktopSession.Restoring = wasRestoring; }
            if (pendingRestore.Count != previousCount) Remember();
        }

        private void ForgetPending(string path) => pendingRestore.RemoveAll(candidate =>
            string.Equals(candidate, path, StringComparison.OrdinalIgnoreCase));

        private NoteWindow OpenWindow(string path, string text)
        {
            // A native callback can temporarily run at 96 DPI. The new HWND inherits
            // the current thread context at Show(), even in a per-monitor-aware app.
            using var dpi = new PhysicalDpiScope();
            var window = new NoteWindow();
            if (path == null && InitConfig.ReuseNoteSize &&
                (pendingSize ?? NotePlacement.ReadLastSize() ?? NotePlacement.NormalSize(recent)) is Size size)
                NotePlacement.ApplyNewSize(window, size);
            window.Connect(this, path, text);
            windows.Add(window);
            window.Activated += (sender, args) => recent = window;
            window.Closed += (sender, args) =>
            {
                windows.Remove(window);
                if (recent == window) recent = windows.LastOrDefault();
                string closedPath = window.FilePath;
                if (!DesktopSession.Restoring && !DesktopSession.Exiting && !Storage.Incognito && closedPath != null &&
                    File.Exists(closedPath) && !CloudStore.CanShow(closedPath) &&
                    !pendingRestore.Contains(closedPath, StringComparer.OrdinalIgnoreCase))
                    pendingRestore.Add(closedPath);
                Remember();
            };
            recent = window;
            window.ApplyCardTheme();
            window.Show();
            // Subscribe after initial placement so reopening old notes cannot reset the preference.
            window.SizeChanged += (sender, args) =>
            {
                if (InitConfig.ReuseNoteSize && !DesktopSession.Restoring && !DesktopSession.Exiting &&
                    window.IsVisible && window.WindowState == WindowState.Normal &&
                    !window.IsCollapsed && !window.IsRolling &&
                    NotePlacement.NormalSize(window) is Size normalSize)
                    pendingSize = normalSize;
            };
            window.Deactivated += (sender, args) => RememberSize();
            Remember();
            return window;
        }

        private static NoteWindow Reveal(NoteWindow window)
        {
            window.ApplyCardTheme();
            window.Reveal();
            return window;
        }

        internal void Recall()
        {
            RestorePending();
            if (recent == null) New();
            else Reveal(recent);
        }

        internal void ApplyRecentCardTheme()
        {
            if (recent == null) DesktopCardTheme.Apply(NoteTheme.Current().Id);
            else recent.ApplyCardTheme();
        }

        internal void InsertImage(BitmapSource image) => (recent ?? New()).InsertImage(image);

        internal void AppendText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            if (recent == null) New(text);
            else recent.AppendText(text);
        }
        internal void OnTodoCreated(TodoItem item) => TodoCreated?.Invoke(item);
        internal void Remember()
        {
            RememberSize();
            DesktopSession.RememberOpenPaths(windows.Select(note => note.FilePath)
                .Where(path => path != null).Concat(pendingRestore).Distinct(StringComparer.OrdinalIgnoreCase));
        }

        internal void ChangeTaskbarVisibility(bool show)
        {
            foreach (var window in windows.ToArray()) window.ShowInTaskbar = show;
        }

        internal void UpdateDefaultTheme()
        {
            foreach (var window in windows.ToArray()) window.UpdateDefaultTheme();
        }

        internal void RefreshClickThroughEars()
        {
            foreach (var window in windows.ToArray()) window.RefreshClickThroughEar();
        }

        internal void CloseNotesWithoutSaving()
        {
            foreach (var window in windows.ToArray()) window.DiscardAndClose();
        }

        internal void RelocateNotes(string fromDirectory, string destination)
        {
            foreach (var window in windows.ToArray()) window.Relocate(fromDirectory, destination);
            for (int i = 0; i < pendingRestore.Count; i++)
            {
                string previous = pendingRestore[i];
                if (!string.Equals(Path.GetDirectoryName(previous), fromDirectory, StringComparison.OrdinalIgnoreCase) ||
                    !File.Exists(previous)) continue;
                string moved = Path.Combine(destination, Path.GetFileName(previous));
                if (File.Exists(moved)) pendingRestore[i] = moved;
            }
            Remember();
        }

        internal void ParkNotes(string directory)
        {
            foreach (var window in windows.ToArray())
            {
                string path = window.FilePath;
                if (path == null || !string.Equals(Path.GetDirectoryName(path), directory, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!pendingRestore.Contains(path, StringComparer.OrdinalIgnoreCase)) pendingRestore.Add(path);
                window.DiscardAndClose();
            }
            Remember();
        }

        internal void ShowCatalog()
        {
            RestorePending();
            if (catalog == null)
            {
                catalog = new NoteCatalogWindow(this);
                catalog.Closed += (sender, args) => catalog = null;
                catalog.Show();
            }
            else
            {
                if (catalog.WindowState == WindowState.Minimized) catalog.WindowState = WindowState.Normal;
                catalog.Activate();
            }
        }

        internal void Delete(string path)
        {
            var open = windows.FirstOrDefault(note => string.Equals(note.FilePath, path, StringComparison.OrdinalIgnoreCase));
            if (open != null && !open.SaveCurrentNoteSafe()) throw new InvalidOperationException("便签尚未保存，请完成输入或保存后再删除。");
            Repository.Delete(path);
            ForgetPending(path);
            open?.DiscardAndClose();
            Remember();
        }

        internal bool RestoreLocalVersion(string file, string key)
        {
            string path = Repository.Resolve(file);
            var open = PrepareHistoryRestore(path);
            bool restored = Repository.RestoreLocalVersion(path, key);
            if (restored) open?.ReloadCloud();
            return restored;
        }

        internal void PreserveLocalBeforeRestore(string file)
        {
            string path = Repository.Resolve(file);
            PrepareHistoryRestore(path);
            Repository.PreserveLocalBeforeRestore(path);
        }

        private NoteWindow PrepareHistoryRestore(string path)
        {
            if (CloudSync.Current?.IsCloudOperationActive == true)
                throw new InvalidOperationException("正在同步便签，请稍后再恢复。");
            var open = windows.FirstOrDefault(note => string.Equals(note.FilePath, path, StringComparison.OrdinalIgnoreCase));
            if (open != null && !open.SaveCurrentNoteSafe())
                throw new InvalidOperationException("便签尚未保存，请完成输入或保存后再恢复。");
            return open;
        }
    }
}
