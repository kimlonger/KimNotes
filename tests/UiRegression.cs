using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using KimNotes;

internal static class UiRegression
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern uint GetDpiForWindow(IntPtr window);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr GetWindowDpiAwarenessContext(IntPtr window);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool AreDpiAwarenessContextsEqual(IntPtr first, IntPtr second);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr window);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern int GetWindowLong(IntPtr window, int index);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr GetWindow(IntPtr window, uint command);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr GetDlgItem(IntPtr dialog, int controlId);
    const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    static readonly Assembly App = typeof(note).Assembly;
    static MethodInfo PickMethod(Type t, string name, object[] args)
    {
        int count = args == null ? 0 : args.Length;
        var exact = t.GetMethods(Flags).Where(m => m.Name == name && m.GetParameters().Length == count).ToArray();
        if (exact.Length == 1) return exact[0];
        if (exact.Length > 1)
        {
            foreach (var m in exact)
            {
                var ps = m.GetParameters();
                bool ok = true;
                for (int i = 0; i < count; i++)
                    if (args[i] != null && !ps[i].ParameterType.IsInstanceOfType(args[i])) { ok = false; break; }
                if (ok) return m;
            }
            return exact[0];
        }
        return t.GetMethod(name, Flags);
    }
    static object Call(object target, string method, params object[] args) => PickMethod(target.GetType(), method, args).Invoke(target, args);
    static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, Flags).GetValue(target);
    static object Store(string method, params object[] args) => PickMethod(App.GetType("KimNotes.utils.TodoStore"), method, args).Invoke(null, args);

    public static void Run(string root, Action<bool, string> check)
    {
        Taskbar(root, check);
        BrandIcons(root, check);
        Icons(root, check);
        NoteToolbar(root, check);
        CrossMonitorDpi(root, check);
        DragAcrossMonitors(check);
        NoteMenuRegression.Run(root, check);
        EmptyNotes(root, check);
        History(root, check);
        Dialog(root, check);
        List(root, check);
        Tray(root, check);
    }

    static void EmptyNotes(string root, Action<bool, string> check)
    {
        string folder = Path.Combine(root, "empty-note-fixtures");
        Directory.CreateDirectory(folder);
        var config = App.GetType("KimNotes.utils.InitConfig");
        object previous = config.GetMethod("Snapshot", Flags).Invoke(null, null);
        var changed = App.GetType("KimNotes.utils.Storage").GetEvent("NotesChanged", Flags);
        int notified = 0;
        Action countChange = () => notified++;
        var filePath = typeof(note).GetProperty("FilePath", Flags);
        try
        {
            config.GetMethod("SetConfigValue", Flags).Invoke(null, new object[] { "notesPath", folder });
            changed.AddEventHandler(null, countChange);
            try
            {
                var edits = new Action<RichTextBox>[] { editor => { }, editor => editor.Text = " \t\r\n\u00a0\u3000",
                    editor => editor.Rtf = @"{\rtf1\ansi{\fonttbl{\f0 Arial;}}\f0\b\par\i\par}" };
                var descriptions = new[] { "untouched", "whitespace-only", "format-only" };
                for (int i = 0; i < edits.Length; i++)
                using (var draft = new note())
                {
                    draft.Show(); Application.DoEvents();
                    var editor = Field<RichTextBox>(draft, "richTextBox1");
                    edits[i](editor);
                    draft.TopMost = true;
                    var theme = NoteTheme.All[13];
                    draft.ApplyTheme(theme);
                    draft.GetType().GetField("metadataDirty", Flags).SetValue(draft, true);
                    bool saved = (bool)Call(draft, "SaveCurrentNoteSafe");
                    check(saved && filePath.GetValue(draft, null) == null && draft.TopMost && editor.BackColor == theme.Body
                        && !Field<bool>(draft, "metadataDirty")
                        && !Field<bool>(draft, "hasUnsavedChanges") && !editor.Modified,
                        descriptions[i] + " drafts keep their temporary UI without allocating a note or leaving dirty flags");
                    draft.Close();
                }
                using (var reopened = new note(null, true))
                    check(filePath.GetValue(reopened, null) == null && string.IsNullOrWhiteSpace(Field<RichTextBox>(reopened, "richTextBox1").Text)
                        && !Directory.EnumerateFileSystemEntries(folder).Any() && notified == 0,
                        "closing and reopening blank drafts leaves no note, sidecar, backup or save notification");
                string blockedPath = Path.Combine(root, "empty-note-path-blocker");
                File.WriteAllText(blockedPath, "not a writable notes directory");
                using (var draft = new note())
                {
                    var notePath = typeof(note).GetField("notePath", Flags);
                    notePath.SetValue(draft, blockedPath);
                    draft.SetText("temporary attempted first save");
                    check(!(bool)Call(draft, "SaveCurrentNoteSafe") && filePath.GetValue(draft, null) == null,
                        "a failed first write does not assign a persisted note identity");
                    notePath.SetValue(draft, folder);
                    Field<RichTextBox>(draft, "richTextBox1").Clear();
                    check((bool)Call(draft, "SaveCurrentNoteSafe") && filePath.GetValue(draft, null) == null
                        && !Directory.EnumerateFileSystemEntries(folder).Any() && notified == 0,
                        "clearing a draft after its failed first write still leaves no saved note");
                }
            }
            finally { changed.RemoveEventHandler(null, countChange); }

            string photo;
            using (var imageNote = new note())
            using (var image = new Bitmap(18, 12))
            {
                using (var graphics = Graphics.FromImage(image)) graphics.Clear(Color.RoyalBlue);
                imageNote.InsertImage(image);
                photo = (string)filePath.GetValue(imageNote, null);
            }
            check(File.Exists(photo), "a never-saved note with only a real image receives a persisted file");
            if (!File.Exists(photo)) return;
            using (var reopened = new note(Path.GetFileName(photo)))
                check((bool)App.GetType("KimNotes.utils.NoteIndex").GetMethod("HasEmbeddedContent", Flags)
                    .Invoke(null, new object[] { Field<RichTextBox>(reopened, "richTextBox1").Rtf }),
                    "image-only notes reopen with their embedded content");

            string cleared;
            using (var noteToClear = new note())
            {
                noteToClear.SetText("will be cleared intentionally");
                check((bool)Call(noteToClear, "SaveCurrentNoteSafe"), "start with a saved nonempty note");
                cleared = (string)filePath.GetValue(noteToClear, null);
                Field<RichTextBox>(noteToClear, "richTextBox1").Clear();
                check((bool)Call(noteToClear, "SaveCurrentNoteSafe") && File.Exists(cleared),
                    "clearing an existing note still writes the edit without deleting its file");
            }
            using (var reopened = new note(Path.GetFileName(cleared)))
                check(string.IsNullOrWhiteSpace(Field<RichTextBox>(reopened, "richTextBox1").Text),
                    "a saved note that was deliberately cleared stays empty when reopened");

            string legacy = Path.Combine(folder, "legacy-blank.rtf");
            string legacyMetadata = legacy + ".meta.json";
            string text = Path.Combine(folder, "indexed-text.rtf");
            File.WriteAllText(legacy, @"{\rtf1\ansi\b\tab\par}");
            File.WriteAllText(legacyMetadata, "{\"ThemeId\":3}");
            File.WriteAllText(text, @"{\rtf1\ansi EmptyNoteSearchToken}");
            var preserved = new[] { legacy, legacyMetadata, cleared };
            var preservedBytes = preserved.Select(File.ReadAllBytes).ToArray();
            var preservedTimes = preserved.Select(File.GetLastWriteTimeUtc).ToArray();
            SeedLegacyEmptyPreviews(legacy, photo);
            using (var list = new history(folder))
            {
                list.Show(); HistoryLoaded(list);
                var viewport = Field<Panel>(list, "panel1");
                Func<string[]> visibleFiles = () => viewport.Controls.OfType<Panel>().Where(card => card.Visible)
                    .Select(card => (string)card.Tag).OrderBy(name => name, StringComparer.Ordinal).ToArray();
                var expected = new[] { Path.GetFileName(photo), Path.GetFileName(text) }.OrderBy(name => name, StringComparer.Ordinal).ToArray();
                check(visibleFiles().SequenceEqual(expected), "history rechecks old empty previews, hides blank files and retains image-only notes");
                var search = Field<SearchBox>(list, "searchBox");
                search.Text = "EmptyNoteSearchToken";
                Call(list, "ApplySearchFilter");
                check(visibleFiles().SequenceEqual(new[] { Path.GetFileName(text) }), "history still searches the text of nonempty notes");
                search.Text = "no-match-for-empty-note-test";
                Call(list, "ApplySearchFilter");
                var chrome = Field<Panel>(list, "chromeBar");
                check(!visibleFiles().Any() && chrome.Visible && search.Visible && Field<int>(list, "contentHeight") == 0,
                    "empty search results leave the history header and search available with no card space");
                search.Text = "";
                Call(list, "ApplySearchFilter");
                check(visibleFiles().SequenceEqual(expected), "clearing search restores only the nonempty note cards");
                check(preserved.Select((path, index) => File.Exists(path) && File.GetLastWriteTimeUtc(path) == preservedTimes[index]
                    && File.ReadAllBytes(path).SequenceEqual(preservedBytes[index])).All(same => same),
                    "hiding old or deliberately cleared notes does not rewrite or remove their data or metadata");
            }
        }
        finally { config.GetMethod("Restore", Flags).Invoke(null, new[] { previous }); }
    }

    static void SeedLegacyEmptyPreviews(params string[] paths)
    {
        var type = App.GetType("KimNotes.utils.NoteIndex");
        var entryType = type.GetNestedType("Entry", Flags);
        object index = type.GetMethod("Load", Flags).Invoke(null, null);
        var set = type.GetMethod("Set", Flags, null, new[] { typeof(string), entryType }, null);
        foreach (string path in paths)
        {
            var info = new FileInfo(path);
            var entry = Activator.CreateInstance(entryType);
            entryType.GetProperty("Mtime").SetValue(entry, info.LastWriteTime.Ticks, null);
            entryType.GetProperty("Length").SetValue(entry, info.Length, null);
            entryType.GetProperty("Title").SetValue(entry, "（空便签）", null);
            entryType.GetProperty("Summary").SetValue(entry, "", null);
            entryType.GetProperty("SearchText").SetValue(entry, "", null);
            set.Invoke(index, new[] { path, entry });
        }
    }

    static void Taskbar(string root, Action<bool, string> check)
    {
        const string key = "showInTaskbar";
        var config = App.GetType("KimNotes.utils.InitConfig");
        var snapshot = config.GetMethod("Snapshot", Flags);
        var restore = config.GetMethod("Restore", Flags);
        var load = config.GetMethod("InitSettings", Flags);
        var enabled = config.GetProperty("ShowTaskbarIcons", Flags);
        object previous = snapshot.Invoke(null, null);
        var defaults = (System.Collections.Generic.Dictionary<string, string>)config.GetMethod("DefaultValues", Flags).Invoke(null, null);
        string configFile = Path.Combine(root, "config.txt");
        try
        {
            check(defaults.TryGetValue(key, out string defaultValue) && defaultValue == bool.TrueString,
                "new taskbar configurations show normal windows on the taskbar by default");
            defaults[key] = "invalid";
            restore.Invoke(null, new object[] { defaults });
            check((bool)enabled.GetValue(null, null), "an invalid taskbar setting falls back to showing normal window icons");
            defaults.Remove(key);
            defaults["pasteShortcutVersion"] = "2";
            defaults["previousImageKey"] = "F3";
            defaults["nextImageKey"] = "F4";
            restore.Invoke(null, new object[] { defaults });
            check((bool)enabled.GetValue(null, null), "an older configuration without the key also shows normal window icons");
            CheckTaskbarWindowState(root, true, check);

            using (var settings = new KimNotes.settings.ConfigForm())
            {
                settings.Show(); Application.DoEvents();
                var startup = Field<Control>(settings, "chkStartup");
                var incognito = Field<Control>(settings, "chkIncognito");
                var taskbar = Field<Control>(settings, "chkTaskbar");
                Func<Control, bool> isChecked = box => (bool)box.GetType().GetProperty("Checked", Flags).GetValue(box, null);
                var options = new[] { startup, incognito, taskbar };
                check(isChecked(startup) && !isChecked(incognito) && isChecked(taskbar)
                    && options.Select(box => box.Text).SequenceEqual(new[] { "开机启动", "无痕模式", "显示任务栏图标" })
                    && options.All(box => box.Visible && box.TabStop && box.Parent == taskbar.Parent && box.Parent.ClientRectangle.Contains(box.Bounds))
                    && startup.Left == taskbar.Left && incognito.Left == taskbar.Left && startup.Bottom <= taskbar.Top,
                    "the WPF general settings stack checkboxes cleanly inside the grouped card with their defaults");
                var sidebar = Field<Panel>(settings, "sidebarPanel");
                var page = Field<Panel>(settings, "generalPage");
                var footer = Field<Panel>(settings, "footerPanel");
                check(sidebar.Visible && footer.Visible && settings.ClientRectangle.Contains(footer.Bounds)
                    && settings.Height <= Screen.FromControl(settings).WorkingArea.Height && page.AutoScroll,
                    "settings displays sidebar navigation, scrollable page host and fixed save footer within screen height");
                Call(taskbar, "OnClick", EventArgs.Empty);
                check(!isChecked(taskbar) && (bool)enabled.GetValue(null, null),
                    "changing the taskbar checkbox stays in draft until saved");
                Call(startup, "OnClick", EventArgs.Empty);
                Call(incognito, "OnClick", EventArgs.Empty);
                Call(settings, "ApplySaveDraftCore", true, false);
                var saved = File.ReadAllLines(configFile);
                check(!settings.ShowInTaskbar && saved.Contains(key + "=False"),
                    "live save persists the taskbar choice and immediately updates open normal windows");
                check(!isChecked(startup) && isChecked(incognito) && saved.Contains("checkBox1=False") && saved.Contains("checkBox3=True"),
                    "the WPF startup and incognito checkboxes save to their existing configuration keys");
            }

            load.Invoke(null, null);
            check(!(bool)enabled.GetValue(null, null), "reloading the saved settings retains the tray-only preference");
            CheckTaskbarWindowState(root, false, check);
            object customSettings = snapshot.Invoke(null, null);
            using (var settings = new KimNotes.settings.ConfigForm())
            {
                settings.Show(); Application.DoEvents();
                var taskbar = Field<Control>(settings, "chkTaskbar");
                Func<Control, bool> isChecked = box => (bool)box.GetType().GetProperty("Checked", Flags).GetValue(box, null);
                check(!isChecked(taskbar) && !isChecked(Field<Control>(settings, "chkStartup"))
                    && isChecked(Field<Control>(settings, "chkIncognito")),
                    "the WPF settings checkboxes reflect their reloaded preferences");
                Call(taskbar, "OnClick", EventArgs.Empty);
                Call(settings, "ApplySaveDraftCore", true, false);
            }
            load.Invoke(null, null);
            check((bool)enabled.GetValue(null, null) && File.ReadAllLines(configFile).Contains(key + "=True"),
                "turning the taskbar option on again persists the enabled preference without restart");
            CheckTransientTaskbarWindows(check);
            restore.Invoke(null, new[] { customSettings });
            using (var settings = new KimNotes.settings.ConfigForm())
            {
                var draft = Field<object>(settings, "draft");
                draft.GetType().GetMethod("ApplyAllDefaults", Flags).Invoke(draft, null);
                Call(settings, "SyncAllUiFromDraft");
                Call(settings, "ApplySaveDraftCore", true, false);
            }
            load.Invoke(null, null);
            check((bool)enabled.GetValue(null, null), "restoring settings defaults enables the taskbar icons again");
        }
        finally { restore.Invoke(null, new[] { previous }); }
    }

    static void CheckTaskbarWindowState(string root, bool enabled, Action<bool, string> check)
    {
        using (var memo = new note())
        using (var historyWindow = new history(root))
        using (var settings = new KimNotes.settings.ConfigForm())
        using (var todos = new TodoListForm())
        {
            var windows = new Form[] { memo, historyWindow, settings, todos };
            bool initial = windows.All(window => window.ShowInTaskbar == enabled);
            memo.Show(); Application.DoEvents();
            check(initial && memo.Visible && windows.All(window => HasTaskbarWindowStyle(window) == enabled),
                "a note remains visible and the four normal windows apply the native taskbar preference on creation (enabled " + enabled + ")");
        }
    }

    static bool HasTaskbarWindowStyle(Form window)
    {
        const int extendedStyle = -20, appWindow = 0x00040000;
        return (GetWindowLong(window.Handle, extendedStyle) & appWindow) != 0;
    }

    static void CheckTransientTaskbarWindows(Action<bool, string> check)
    {
        var context = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(App.GetType("KimNotes.MyApplicationContext"));
        using (var reminder = (Form)Call(context, "ShowReminderPopup", "任务栏测试提醒", -1))
        using (var editor = (Form)Activator.CreateInstance(App.GetType("KimNotes.utils.TodoEditDialog"), new object[] { "任务栏测试", false }))
        using (var screenshot = (Form)Activator.CreateInstance(App.GetType("KimNotes.utils.ScreenshotToolbarForm"), Flags,
            null, new object[] { (Action<string>)(_ => { }) }, null))
        {
            check(new[] { reminder, editor, screenshot }.All(window => !window.ShowInTaskbar && !HasTaskbarWindowStyle(window)),
                "reminder, editor and screenshot toolbar stay off the taskbar even when the option is enabled");
        }
    }

    static void Tray(string root, Action<bool, string> check)
    {
        var context = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(App.GetType("KimNotes.MyApplicationContext"));
        using (var menu = (ContextMenuStrip)Call(context, "CreateTrayMenu"))
        {
            var labels = menu.Items.OfType<ToolStripMenuItem>().Select(i => i.Text).ToArray();
            check(labels.SequenceEqual(new[] { "新建便签", "便签列表", "待办清单", "设置", "退出" })
                && menu.Items.OfType<ToolStripSeparator>().Count() == 1 && menu.Items[3] is ToolStripSeparator,
                "compact native tray menu shows five actions with one separator after the to-do list");
            foreach (var screen in Screen.AllScreens)
            {
                var wa = screen.WorkingArea;
                menu.Show(new Point(wa.Right - 8, wa.Bottom - 8), ToolStripDropDownDirection.AboveLeft);
                Application.DoEvents();
                var factor = (float)App.GetType("KimNotes.utils.UiDpi").GetMethod("FactorForScreen", Flags).Invoke(null, new object[] { screen });
                check(wa.Contains(menu.Bounds) && menu.Width < 220 * factor && menu.Height < 310 * factor
                    && menu.Items.OfType<ToolStripMenuItem>().All(i => i.Height >= i.Font.Height + 2),
                    "simple tray menu stays compact, readable and on screen at " + screen.DeviceName);
                using (var preview = new Bitmap(menu.Width, menu.Height))
                { menu.DrawToBitmap(preview, new Rectangle(Point.Empty, preview.Size)); preview.Save(Path.Combine(root, "tray-menu-compact-" + (int)(factor * 100) + ".png")); }
                menu.Close(); Application.DoEvents();
            }
        }
    }

    static void History(string root, Action<bool, string> check)
    {
        string folder = Path.Combine(root, "history-boundaries");
        Directory.CreateDirectory(folder);
        using (var editor = new RichTextBox())
        {
            var handle = editor.Handle;
            for (int i = 0; i < 35; i++)
            {
                editor.Text = "audit-task " + i + "\n便签列表刷新和搜索位置检查";
                editor.SaveFile(Path.Combine(folder, i.ToString("00") + ".rtf"));
            }
        }
        var form = new history(folder);
        form.Show(); HistoryLoaded(form);
        var panel = Field<Panel>(form, "panel1");
        CheckTitleBarHeights(form, check);
        HistoryCardAppearance(form, panel, check);
        var wheel = new HandledMouseEventArgs(MouseButtons.None, 0, 10, 10, -120);
        Call(form, "GlobalMouseWheel", panel, wheel);
        int offset = Field<int>(form, "scrollOffset");
        Call(form, "GlobalMouseWheel", form, wheel);
        check(offset < 0 && Field<int>(form, "scrollOffset") == offset && wheel.Handled,
            "history wheel bubbling cannot scroll twice");
        Call(form, "GlobalMouseWheel", panel, new HandledMouseEventArgs(MouseButtons.None, 0, 0, 0, 0));
        check(Field<int>(form, "scrollOffset") == offset, "zero-delta history wheel does not move the list");
        for (int sample = 0; sample < 45; sample++)
            Call(form, "GlobalMouseWheel", panel, new HandledMouseEventArgs(MouseButtons.None, 0, 0, 0, -240));
        var track = Field<Control>(form, "indicator");
        check(track.Visible && panel.Controls.Count < 16 &&
            Field<int>(form, "contentHeight") + Field<int>(form, "scrollOffset") == panel.ClientSize.Height,
            "scrolling to the end releases distant preview handles and lands on the final row");
        form.GetType().GetField("scrollOffset", Flags).SetValue(form, offset);
        Call(form, "RefreshCardList");
        HistoryLoaded(form);
        check(Field<int>(form, "scrollOffset") == offset, "history refresh preserves the current reading position");
        var historySearch = Field<SearchBox>(form, "searchBox");
        historySearch.Text = "audit-task";
        Call(form, "ApplySearchFilter");
        Field<Timer>(form, "searchDebounceTimer").Stop();
        Call(form, "GlobalMouseWheel", panel, new HandledMouseEventArgs(MouseButtons.None, 0, 10, 10, -120));
        int logicalOffset = (int)Math.Round(Field<int>(form, "scrollOffset") * 96.0 / form.DeviceDpi);
        bool historyDpiFits = true, historyDpiState = true;
        for (int round = 0; round < 2; round++)
        foreach (var screen in Screen.AllScreens)
        {
            form.Location = new Point(screen.WorkingArea.Left + 40, screen.WorkingArea.Top + 40);
            Application.DoEvents();
            historyDpiFits &= Field<int>(form, "historyLayoutDpi") == form.DeviceDpi
                && form.ClientRectangle.Contains(historySearch.Bounds)
                && panel.Width > 0 && panel.Height > 0 && panel.Controls.Cast<Control>().Any(c => c.Visible);
            historyDpiState &= historySearch.Text == "audit-task"
                && Math.Abs(Field<int>(form, "scrollOffset") * 96.0 / form.DeviceDpi - logicalOffset) < 8;
        }
        check(historyDpiFits, "note list keeps its search and visible cards in bounds across monitor DPIs");
        check(historyDpiState, "note list preserves search and logical scroll position across monitor DPIs");
        WindowDragRegression.Check(form, "History", check);
        form.GetType().GetField("scrollOffset", Flags).SetValue(form, -100000);
        form.ClientSize = new Size(form.ClientSize.Width + 50, form.ClientSize.Height + 100);
        Application.DoEvents();
        int minimum = Math.Min(0, panel.ClientSize.Height - Field<int>(form, "contentHeight"));
        check(Field<int>(form, "scrollOffset") >= minimum && Field<int>(form, "scrollOffset") <= 0
            && panel.Controls.Cast<Control>().Any(c => c.Visible),
            "resizing history clamps its scroll offset and cannot leave an empty viewport past the last card");
        var search = Field<SearchBox>(form, "searchBox");
        search.Text = "no-match-boundary";
        Call(form, "ApplySearchFilter");
        check(Field<int>(form, "scrollOffset") == 0
                && !panel.Controls.OfType<Panel>().Any(c => c.Visible)
                && Field<Label>(form, "emptyStatusLabel").Visible,
            "history search resets to the top and renders an empty result safely");
        search.Text = "audit-task";
        Call(form, "ApplySearchFilter");
        check(panel.Controls.Cast<Control>().Any(c => c.Visible), "clearing a history filter restores visible cards");
        search.Text = string.Empty;
        search.FocusInput();
        Field<Timer>(form, "searchDebounceTimer").Stop();
        Call(form, "ApplySearchFilter");
        Call(form, "GlobalMouseWheel", panel, new HandledMouseEventArgs(MouseButtons.None, 0, 10, 10, -120));
        var deletionCard = panel.Controls.OfType<Panel>().First(item => item.Visible && item.Top >= 0);
        HistoryDeleteCancellation(form, deletionCard, null, check);
        form.Dispose(); Application.DoEvents();
        var changed = (Delegate)App.GetType("KimNotes.utils.Storage").GetField("NotesChanged", Flags).GetValue(null);
        check(Field<bool>(form, "resourcesReleased") && !Field<Timer>(form, "refreshTimer").Enabled
            && !Field<Timer>(form, "searchDebounceTimer").Enabled
            && (changed == null || !changed.GetInvocationList().Any(handler => ReferenceEquals(handler.Target, form))),
            "disposing history stops refresh timers and removes its static event subscription");
        form.Dispose();
    }

    static void CheckTitleBarHeights(history historyWindow, Action<bool, string> check)
    {
        using (var reference = new note())
        using (var settings = new KimNotes.settings.ConfigForm())
        using (var todos = new TodoListForm())
        {
            Point position = historyWindow.Location;
            foreach (var window in new Form[] { reference, settings, todos })
            {
                window.StartPosition = FormStartPosition.Manual;
                window.Location = position;
                window.Show();
            }
            Application.DoEvents();
            Call(reference, "Touch");
            Call(reference, "AdvanceChromeAnimation", DateTime.UtcNow.AddSeconds(2));

            var settingsHeader = Field<Panel>(settings, "chromeBar");
            var historyHeader = Field<Panel>(historyWindow, "chromeBar");
            var todosHeader = Field<Panel>(todos, "chromeBar");
            var mainHeader = Field<Panel>(reference, "chromePanel");
            var mainClose = Field<ToolIconButton>(reference, "closeBtn");
            var mainLogo = Field<PictureBox>(reference, "captionIcon");

            double dpi = reference.DeviceDpi / 96.0;
            int buttonSize = (int)Math.Round(26 * dpi);
            check(mainHeader.Height == (int)Math.Round(31 * dpi) && mainHeader.Top == (int)Math.Round(5 * dpi)
                && mainClose.Size == new Size(buttonSize, buttonSize),
                "the main note uses the WPF 31-logical-pixel title bar and 26-logical-pixel title actions");
            check(historyWindow.ClientSize == new Size((int)Math.Round(316 * historyWindow.DeviceDpi / 96.0), (int)Math.Round(420 * historyWindow.DeviceDpi / 96.0))
                && todos.ClientSize == new Size((int)Math.Round(316 * todos.DeviceDpi / 96.0), (int)Math.Round(456 * todos.DeviceDpi / 96.0))
                && settings.ClientSize == new Size((int)Math.Round(750 * settings.DeviceDpi / 96.0), (int)Math.Round(530 * settings.DeviceDpi / 96.0)),
                "history (316x420), todo (316x456) and settings (750x530) match the WPF reference window dimensions");
            check(historyHeader.Height == (int)Math.Round(32 * historyWindow.DeviceDpi / 96.0)
                && todosHeader.Height == (int)Math.Round(32 * todos.DeviceDpi / 96.0)
                && settingsHeader.Height == (int)Math.Round(36 * settings.DeviceDpi / 96.0),
                "catalog/todo use 32-DIP headers and settings uses a 36-DIP header");
            check(historyHeader.Controls.OfType<PictureBox>().Count() == 0
                && todosHeader.Controls.OfType<PictureBox>().Any(p => p.Visible && p.Image != null)
                && settingsHeader.Controls.OfType<PictureBox>().Any(p => p.Visible && p.Image != null)
                && mainLogo.Visible && mainLogo.Image != null,
                "catalog omits title sheep icon while note, todo and settings show the app logo");
            var pin = Field<ToolIconButton>(todos, "pinBtn");
            var todosClose = todosHeader.Controls.OfType<ToolIconButton>().Single(b => b.IconId == "close");
            check(pin.Visible && !pin.Selected && !todos.TopMost && pin.Top == todosClose.Top,
                "todo list opens non-topmost with an unselected title pin aligned with close");
            var footer = Field<Panel>(settings, "footerPanel");
            var generalPage = Field<Panel>(settings, "generalPage");
            Call(settings, "SwitchPage", 0);
            Application.DoEvents();
            check(footer.Visible && footer.Height > 0 && generalPage.Bottom <= footer.Top
                && settings.ClientRectangle.Contains(footer.Bounds),
                "settings footer is visible below editable pages and not covered by Dock.Fill page host");
            Call(settings, "SwitchPage", 5);
            Application.DoEvents();
            check(Descendants(settings).Any(c => c.Visible && c.Text != null && c.Text.Contains("https://note.kimlulu.com"))
                && !Descendants(settings).Any(c => c.Text != null && (c.Text.Contains("单机") || c.Text.Contains("离线")))
                && !footer.Visible && settings.ClientRectangle.Contains(footer.Bounds),
                "switching to the about page displays the official website without offline wording while hiding footer");
        }
    }

    static System.Collections.Generic.IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var d in Descendants(child)) yield return d;
        }
    }

    static void HistoryCardAppearance(history form, Panel viewport, Action<bool, string> check)
    {
        var chrome = Field<Panel>(form, "chromeBar");
        check(!chrome.Controls.OfType<ToolIconButton>().Any(button => button.IconId == "gear"),
            "note list omits the settings button");
        var search = Field<SearchBox>(form, "searchBox");
        string countText = (string)search.GetType().GetProperty("CountText", Flags).GetValue(search, null);
        check(search.IdleColor == search.FocusColor && search.LineColor != search.FocusLineColor && !string.IsNullOrEmpty(countText),
            "note list search uses a focus outline over the same surface and displays note count badge");
        search.FocusInput();
        Field<Timer>(form, "searchDebounceTimer").Stop();
        Call(form, "ApplySearchFilter");
        using (var frame = new Bitmap(search.Width, search.Height))
        {
            search.DrawToBitmap(frame, search.ClientRectangle);
            int depth = Math.Min(search.Height / 2, (int)Math.Round(9 * search.DeviceDpi / 96f) + 3);
            var backdrop = search.BackColor.ToArgb();
            var edge = Enumerable.Range(0, depth);
            bool horizontal = Enumerable.Range(1, frame.Width - 2).All(x =>
                edge.Any(y => frame.GetPixel(x, y).ToArgb() != backdrop) &&
                edge.Any(y => frame.GetPixel(x, frame.Height - 1 - y).ToArgb() != backdrop));
            bool vertical = Enumerable.Range(1, frame.Height - 2).All(y =>
                edge.Any(x => frame.GetPixel(x, y).ToArgb() != backdrop) &&
                edge.Any(x => frame.GetPixel(frame.Width - 1 - x, y).ToArgb() != backdrop));
            check(horizontal && vertical, "history search outline is painted across all four corners and edges");
        }
        var card = viewport.Controls.OfType<Panel>().First(item => item.Visible && item.Top == 0);
        var actions = card.Controls.OfType<ToolIconButton>().ToArray();
        check(card.Controls.OfType<RichTextBox>().Count() == 0 && card.Controls.OfType<Label>().Count() == 0
            && actions.Length == 1 && actions[0].IconId == "more" && !actions[0].Visible,
            "history cards use GDI+ painting with a single hover-revealed menu button");
        check(card.ContextMenuStrip != null
            && card.ContextMenuStrip.Items.OfType<ToolStripMenuItem>().Select(i => i.Text).SequenceEqual(new[] { "打开便签", "历史版本", "删除便签" }),
            "history card context menu exposes open, local versions, and delete");
        var surface = ((Color)card.GetType().GetMethod("CardFillColor", Flags).Invoke(card, null)).ToArgb();
        using (var frame = new Bitmap(card.Width, card.Height))
        {
            card.DrawToBitmap(frame, card.ClientRectangle);
            var backdrop = viewport.BackColor.ToArgb();
            check(frame.GetPixel(1, 1).ToArgb() == backdrop && frame.GetPixel(card.Width - 2, 1).ToArgb() == backdrop
                && frame.GetPixel(card.Width / 2, 8).ToArgb() == surface,
                "idle history cards have rounded GDI+ surfaces cleanly separated from backdrop");
        }
        Call(card, "OnMouseClick", new MouseEventArgs(MouseButtons.Left, 1, 8, 8, 0));
        check(Field<string>(form, "selectedFileName") == (string)card.Tag && actions[0].Visible && card.ClientRectangle.Contains(actions[0].Bounds),
            "clicking a history card selects it and reveals the single menu button inside bounds");
        int selectedSurface = ((Color)card.GetType().GetMethod("CardFillColor", Flags).Invoke(card, null)).ToArgb();
        int oldWidth = card.Width;
        form.Width += 50;
        using (var frame = new Bitmap(card.Width, card.Height))
        {
            card.DrawToBitmap(frame, card.ClientRectangle);
            check(card.Width > oldWidth
                    && selectedSurface != surface
                    && frame.GetPixel(card.Width - 20, card.Height - 5).ToArgb() == selectedSurface
                    && frame.GetPixel(card.Width - 20, card.Height - 5).ToArgb() != frame.GetPixel(card.Width / 2, 0).ToArgb(),
                "selecting a history card applies the WPF selected fill and accent border across widths");
        }
        card.ContextMenuStrip.Items.OfType<ToolStripMenuItem>().Single(i => i.Text == "历史版本").PerformClick();
        Application.DoEvents();
        check(Field<bool>(form, "versionsActive") && Field<Control>(form, "versionsView").Visible,
            "invoking history versions menu opens the inline local versions viewer");
        Call(form, "CloseVersions");
        Application.DoEvents();
        check(!Field<bool>(form, "versionsActive"), "closing local versions viewer restores the note catalog");
    }

    static void HistoryDeleteCancellation(history form, Panel card, ToolIconButton delete, Action<bool, string> check)
    {
        string file = Path.Combine(Field<string>(form, "folderPath"), (string)card.Tag);
        int offset = Field<int>(form, "scrollOffset");
        bool confirmationSeen = false;
        using (var dismiss = new Timer { Interval = 30 })
        {
            dismiss.Tick += (sender, args) =>
            {
                var dlg = Application.OpenForms.Cast<Form>().FirstOrDefault(f => f != form && !f.IsDisposed);
                if (dlg == null) return;
                confirmationSeen = true;
                dlg.DialogResult = DialogResult.Cancel;
                dlg.Close();
            };
            dismiss.Start();
            card.ContextMenuStrip.Items.OfType<ToolStripMenuItem>().Single(i => i.Text == "删除便签").PerformClick();
        }
        var searchDebounce = Field<Timer>(form, "searchDebounceTimer");
        if (searchDebounce.Enabled) Call(searchDebounce, "OnTick", EventArgs.Empty);
        check(confirmationSeen && File.Exists(file) && !card.IsDisposed,
            "canceling the themed delete dialog confirmation leaves the note intact");
        check(offset < 0 && Field<int>(form, "scrollOffset") == offset,
            "canceling history deletion with empty search preserves the scroll position");
    }

    static void HistoryLoaded(history form)
    {
        var until=DateTime.UtcNow.AddSeconds(30);
        do {Application.DoEvents();System.Threading.Thread.Sleep(2);if(DateTime.UtcNow>until)throw new Exception("history background loading timed out");}
        while(Field<bool>(form,"previewLoading") || Field<Timer>(form,"refreshTimer").Enabled);
    }

    static void NoteToolbar(string root, Action<bool, string> check)
    {
        using (var form = new note())
        {
            form.SetText("横向拉伸后，工具栏仍紧凑排列在便签左下角。");
            form.Show(); Application.DoEvents();
            var bar = Field<Panel>(form, "toolbarPanel");
            var overlay = Field<Control>(form, "toolsOverlay");
            int needed = (int)Call(form, "ToolbarNeededWidth");
            float scale = form.DeviceDpi / 96f;
            int expectedHeight = (int)Math.Round(31 * scale);
            var workArea = Screen.FromControl(form).WorkingArea;
            int noteWidth = (int)Math.Round(278 * scale);
            int noteHeight = (int)Math.Round(330 * scale);
            check(form.ClientSize == new Size(Math.Min(noteWidth, workArea.Width), Math.Min(noteHeight, workArea.Height)),
                "note window opens at the compact WPF 278x330 logical size");
            int[] positions = null;
            foreach (int width in new[] { 760, 360, 900, 420 })
            {
                form.ClientSize = new Size(width, 440); Application.DoEvents();
                var buttons = bar.Controls.OfType<ToolIconButton>().OrderBy(b => b.Left).ToArray();
                check(bar.Height == expectedHeight && buttons.Select(b => b.IconId).SequenceEqual(new[] { "bold", "strike", "bullet", "todo", "scissors" })
                    && buttons[0].Left >= 0 && buttons[0].Left < bar.Width / 8
                    && buttons.Last().Right < bar.Width && buttons.All(b => b.Top == (bar.Height - b.Height) / 2 && b.Bottom <= bar.Height)
                    && buttons.Zip(buttons.Skip(1), (a, b) => b.Left >= a.Right + 2 && b.Left - a.Right <= 16).All(b => b)
                    && (positions == null || positions.SequenceEqual(buttons.Select(b => b.Left))),
                    "the 31-logical-pixel 5-button toolbar keeps aligned buttons and fixed gaps after resizing to " + width);
                positions = buttons.Select(b => b.Left).ToArray();
                check((int)Call(form, "ToolbarNeededWidth") == needed && overlay.Dock == DockStyle.Fill,
                    "toolbar sizing excludes fade overlay and leaves its docked bounds intact");
            }
            Call(form, "TransitionChrome", false);
            Call(form, "AdvanceChromeAnimation", Field<DateTime>(form, "chromeAnimationStarted").AddMilliseconds(350));
            form.ClientSize = new Size(760, 440); Application.DoEvents();
            Call(form, "AdvanceChromeAnimation", Field<DateTime>(form, "chromeAnimationStarted").AddSeconds(2));
            check(!bar.Controls.OfType<ToolIconButton>().Any(b => b.Visible) && overlay.Bounds == bar.ClientRectangle,
                "resizing during fade preserves hidden toolbar and full-width overlay");
            Call(form, "Touch");
            Call(form, "AdvanceChromeAnimation", Field<DateTime>(form, "chromeAnimationStarted").AddSeconds(2));
            check(bar.Controls.OfType<ToolIconButton>().All(b => b.Visible && b.Right < bar.Width),
                "click reveal after resize restores all toolbar buttons inside the bar");
            using (var bitmap = new Bitmap(bar.Width, bar.Height))
            {
                bar.DrawToBitmap(bitmap, bar.ClientRectangle);
                int topArgb = bitmap.GetPixel(0, 0).ToArgb();
                check(topArgb != bar.BackColor.ToArgb()
                    && Enumerable.Range(0, bar.Width).All(x => bitmap.GetPixel(x, 0).ToArgb() == topArgb),
                    "toolbar separator renders continuously across the full resized width");
            }
            Snapshot(form, Path.Combine(root, "note-wide-toolbar.png"));
            form.Close();
        }
    }

    static void CrossMonitorDpi(string root, Action<bool, string> check)
    {
        using (var form = new note())
        {
            form.ShowInTaskbar = false;
            form.TopMost = false;
            form.SetText("跨屏便签测试\n主屏与副屏反复移动\n正文、配色和精简模式都应保持一致。");
            var theme = NoteTheme.All[10];
            form.ApplyTheme(theme);
            form.Show(); Application.DoEvents();
            check(AreDpiAwarenessContextsEqual(GetWindowDpiAwarenessContext(form.Handle), (IntPtr)(-4)),
                "note uses native per-monitor pixels without automatic bitmap scaling or child resizing");
            var screens = Screen.AllScreens;
            var body = Field<RichTextBox>(form, "richTextBox1");
            var bar = Field<Panel>(form, "toolbarPanel");
            var chrome = Field<Panel>(form, "chromePanel");
            var overlay = Field<Control>(form, "toolsOverlay");
            int dpiEvents = 0;
            form.DpiChanged += (s, e) => dpiEvents++;
            var observedDpis = new System.Collections.Generic.HashSet<int>();
            string text = body.Text;
            body.Select(0, 4);
            using (var emphasis = new Font(body.Font.FontFamily, 15f, FontStyle.Bold | FontStyle.Italic))
                body.SelectionFont = emphasis;
            body.SelectionColor = Color.DarkRed;
            var formatting = ReadCharacterFormatting(body);
            bool geometry = true, colors = true, hidden = true, textStable = true, frames = true, nativeVisibility = true;
            for (int round = 0; round < 12; round++)
            foreach (var screen in screens)
            {
                bool compact = round % 3 == 1;
                Call(form, "TransitionChrome", !compact);
                Call(form, "AdvanceChromeAnimation", Field<DateTime>(form, "chromeAnimationStarted").AddSeconds(2));
                form.Location = new Point(screen.WorkingArea.Left + 32, screen.WorkingArea.Top + 32);
                Application.DoEvents();
                observedDpis.Add((int)GetDpiForWindow(form.Handle));
                int dpi = form.DeviceDpi;
                int expectedHeight = (int)Math.Round(31 * dpi / 96f);
                var buttons = bar.Controls.OfType<ToolIconButton>().ToArray();
                geometry &= Field<int>(form, "layoutDpi") == dpi && bar.Height == expectedHeight
                    && chrome.Height == (int)Math.Round(31 * dpi / 96f)
                    && buttons.All(b => b.Width == (int)Math.Round(26 * dpi / 96f) && b.IconSize == 18
                        && b.Top == (bar.Height - b.Height) / 2 && b.Bottom <= bar.Height && b.Right < bar.Width);
                colors &= bar.BackColor == theme.Body && body.BackColor == theme.Body
                    && buttons.All(b => b.BackColor == theme.Body && b.Theme == theme);
                hidden &= Field<bool>(form, "compact") == compact && overlay.Visible == compact
                    && buttons.All(b => b.Visible == !compact)
                    && (!compact || overlay.Bounds == bar.ClientRectangle);
                nativeVisibility &= IsWindowVisible(bar.Handle) && IsWindowVisible(body.Handle)
                    && IsWindowVisible(overlay.Handle) == compact
                    && buttons.All(b => IsWindowVisible(b.Handle) == !compact);
                textStable &= body.Text == text;
                using (var bitmap = new Bitmap(bar.Width, bar.Height))
                {
                    bar.DrawToBitmap(bitmap, bar.ClientRectangle);
                    frames &= bitmap.GetPixel(1, bar.Height - 2).ToArgb() == theme.Body.ToArgb();
                    foreach (var button in buttons)
                        frames &= bitmap.GetPixel(button.Left, Math.Max(3, button.Top)).ToArgb() == theme.Body.ToArgb();
                }
                if (round == 0 || round == 1)
                    Snapshot(form, Path.Combine(root, "note-dpi-" + dpi + (compact ? "-hidden.png" : "-visible.png")));
            }
            check(geometry, "repeated real monitor moves keep title, toolbar and button geometry aligned to the current DPI");
            check(colors && frames, "repeated real monitor moves render the toolbar and icon backgrounds without white blocks");
            check(hidden, "monitor moves preserve click-only compact state and full-width opaque overlays");
            check(nativeVisibility, "native window visibility matches the compact state after repeated DPI transitions");
            check(textStable, "monitor moves never alter note text");
            if (screens.Length > 1)
            {
                Console.WriteLine("Cross-monitor DPI evidence: " + string.Join(", ", observedDpis.OrderBy(d => d)) + "; notifications=" + dpiEvents);
                check(dpiEvents == 0, "mixed-DPI monitor stress never rescales the note or its children");
            }
            form.Location = new Point(screens[0].WorkingArea.Left + 32, screens[0].WorkingArea.Top + 32);
            Application.DoEvents();
            var afterFormatting = ReadCharacterFormatting(body);
            for (int i = 0; i < formatting.Length; i++)
                if (formatting[i] != afterFormatting[i]) Console.WriteLine("DPI format difference " + i + ": " + formatting[i] + " -> " + afterFormatting[i]);
            check(afterFormatting.SequenceEqual(formatting), "DPI round trips preserve mixed rich-text fonts, sizes, styles and colors");
            form.Close();
        }
    }

    static string[] ReadCharacterFormatting(RichTextBox body)
    {
        int start = body.SelectionStart, length = body.SelectionLength;
        var result = new string[body.TextLength];
        for (int i = 0; i < result.Length; i++)
        {
            body.Select(i, 1);
            using (var font = body.SelectionFont)
                result[i] = font.Name + "|" + font.SizeInPoints + "|" + font.Style + "|" + body.SelectionColor.ToArgb();
        }
        body.Select(start, length);
        return result;
    }

    static void WindowMessage(Form form, int id)
    {
        Call(form, "WndProc", Message.Create(form.Handle, id, IntPtr.Zero, IntPtr.Zero));
    }

    static void DragAcrossMonitors(Action<bool, string> check)
    {
        using (var form = new note())
        {
            form.TopMost = false;
            form.SetText("跨屏拖动仍保留格式\n正文和图片位置不跳动。");
            form.Show(); Application.DoEvents();
            var screens = Screen.AllScreens;
            if (screens.Length < 2) { form.Close(); return; }
            var body = Field<RichTextBox>(form, "richTextBox1");
            body.Select(0, 4);
            using (var font = new Font(body.Font.FontFamily, 16f, FontStyle.Bold | FontStyle.Italic)) body.SelectionFont = font;
            body.SelectionColor = Color.DarkGreen;
            body.Select(body.TextLength, 0); body.SelectedText = "尾";
            string text = body.Text;
            var formatting = ReadCharacterFormatting(body);
            int events = 0;
            form.DpiChanged += (s, e) => events++;
            bool steady = true, dropped = true, palette = true, formats = true;
            for (int round = 0; round < 4; round++)
            {
                var start = screens[round % screens.Length];
                var target = screens[(round + 1) % screens.Length];
                form.Location = new Point(start.WorkingArea.Left + 60, start.WorkingArea.Top + 60);
                Application.DoEvents();
                bool compact = round % 2 == 1;
                Call(form, "TransitionChrome", !compact);
                Call(form, "AdvanceChromeAnimation", Field<DateTime>(form, "chromeAnimationStarted").AddSeconds(2));
                int beforeEvents = events;
                int initialDpi = form.DeviceDpi;
                var initialSize = form.Size;
                WindowMessage(form, 0x0231); // WM_ENTERSIZEMOVE
                WindowMessage(form, 0x0216); // WM_MOVING
                foreach (var screen in new[] { target, start, target })
                {
                    var destination = new Point(screen.WorkingArea.Left + 60, screen.WorkingArea.Top + 60);
                    form.Location = destination;
                    Application.DoEvents();
                    steady &= form.Location == destination && form.Size == initialSize && events == beforeEvents
                        && Field<bool>(form, "interactingWithBounds") && body.Text == text;
                }
                var drop = form.Location;
                int nativeDpi = (int)GetDpiForWindow(form.Handle);
                WindowMessage(form, 0x0232); // WM_EXITSIZEMOVE
                Application.DoEvents();
                var bar = Field<Panel>(form, "toolbarPanel");
                var theme = Field<NoteTheme>(form, "currentTheme");
                dropped &= form.DeviceDpi == initialDpi && Field<int>(form, "layoutDpi") == initialDpi
                    && form.Location == drop && !Field<bool>(form, "interactingWithBounds")
                    && form.Size == initialSize && events == beforeEvents;
                palette &= Field<bool>(form, "compact") == compact
                    && bar.BackColor == theme.Body && body.BackColor == theme.Body
                    && bar.Height == (int)Math.Round(31 * initialDpi / 96f)
                    && bar.Controls.OfType<ToolIconButton>().All(button => button.Visible == !compact && button.BackColor == theme.Body);
                formats &= ReadCharacterFormatting(body).SequenceEqual(formatting);
            }
            check(steady, "live cross-monitor dragging keeps the window under the requested position without mid-drag resizing or full DPI layout");
            check(dropped, "dropping keeps the same pixel size and layout without a delayed monitor rescale");
            check(palette, "deferred drag DPI preserves per-note colors, compact state and toolbar geometry");
            check(formats, "repeated live DPI crossings preserve every character's font, style, size and color");
            WindowDragRegression.Check(form, "Note", check);
            check(body.CanUndo, "cross-monitor dragging retains the native rich-text undo history");
            body.Undo();
            check(body.Text == text.Substring(0, text.Length - 1), "undo after a monitor drag still reverses the user's last text edit");
            form.Close();
        }
    }

    static void BrandIcons(string root, Action<bool, string> check)
    {
        var createIconImg = typeof(FormChrome).GetMethod("CreateIconImage", Flags);
        var createLogo = App.GetType("KimNotes.utils.TitleLogo").GetMethod("CreateUnowned", Flags);
        foreach (string resource in new[] { "KimNotes.note", "KimNotes.history", "KimNotes.settings.ConfigForm" })
        {
            var manager = new System.Resources.ResourceManager(resource, App);
            var icon = (Icon)manager.GetObject("$this.Icon");
            using (var expected = DecodeIconPng(icon))
            using (var decoded = (Bitmap)createIconImg.Invoke(null, new object[] { icon }))
            using (var form = new Form { Icon = icon })
            {
                check(SameIconPixels(decoded, expected), resource + " packaged icon decodes directly from PNG on .NET Framework");
                var chrome = FormChrome.Apply(form, "小羊便签", false, null, Color.White, Color.Black);
                var image = chrome.Controls.OfType<PictureBox>().Single().Image;
                using (var themedLogo = (Bitmap)createLogo.Invoke(null, new object[] { NoteTheme.Current(), image.Width, false }))
                    check(SameIconPixels(image, themedLogo), resource + " title bar displays theme-tinted TitleLogo cleanly");
            }
            manager.ReleaseAllResources();
        }
        using (var n = new note())
        {
            var image = Field<PictureBox>(n, "captionIcon").Image;
            using (var expectedLogo = (Bitmap)createLogo.Invoke(null, new object[] { n.GetType().GetProperty("Palette", Flags).GetValue(n, null), image.Width, false }))
                check(SameIconPixels(image, expectedLogo), "note title icon renders theme-tinted TitleLogo without compressed-data noise");
            using (var sheet = new Bitmap(240, 100))
            using (var graphics = Graphics.FromImage(sheet))
            {
                graphics.Clear(Color.FromArgb(219, 230, 242));
                int left = 16;
                foreach (int size in new[] { 18, 23, 27, 36 })
                {
                    graphics.DrawImage(image, new Rectangle(left, 22, size, size));
                    left += size + 22;
                }
                sheet.Save(Path.Combine(root, "brand-icons.png"));
            }
        }
    }

    // Decode the packaged PNG directly, independently of Icon.ToBitmap and the UI helper.
    static Bitmap DecodeIconPng(Icon icon)
    {
        using (var bytes = new MemoryStream())
        {
            icon.Save(bytes);
            var reader = new BinaryReader(bytes);
            bytes.Position = 4;
            int count = reader.ReadUInt16();
            for (int i = 0; i < count; i++)
            {
                bytes.Position = 6 + i * 16;
                int width = reader.ReadByte(); if (width == 0) width = 256;
                int height = reader.ReadByte(); if (height == 0) height = 256;
                bytes.Position += 6;
                int length = reader.ReadInt32();
                int offset = reader.ReadInt32();
                if (width != icon.Width || height != icon.Height) continue;
                bytes.Position = offset;
                using (var png = new MemoryStream(reader.ReadBytes(length)))
                using (var image = new Bitmap(png)) return new Bitmap(image);
            }
        }
        throw new Exception("Packaged brand icon has no matching PNG frame");
    }

    static bool SameIconPixels(Image actual, Bitmap expected)
    {
        if (actual == null || actual.Size != expected.Size) return false;
        using (var first = new Bitmap(expected.Width, expected.Height))
        using (var second = new Bitmap(expected.Width, expected.Height))
        {
            using (var g = Graphics.FromImage(first)) { g.Clear(Color.White); g.DrawImageUnscaled(actual, 0, 0); }
            using (var g = Graphics.FromImage(second)) { g.Clear(Color.White); g.DrawImageUnscaled(expected, 0, 0); }
            for (int y = 0; y < first.Height; y++) for (int x = 0; x < first.Width; x++)
            {
                var a = first.GetPixel(x, y); var b = second.GetPixel(x, y);
                if (Math.Abs(a.R - b.R) > 2 || Math.Abs(a.G - b.G) > 2 || Math.Abs(a.B - b.B) > 2) return false;
            }
        }
        return true;
    }

    static void Icons(string root, Action<bool, string> check)
    {
        string[] ids = { "format", "pen", "bullet", "bold", "strike", "mark", "add", "pin", "pinned", "scissors", "notes", "todo", "rect", "arrow", "mosaic", "text", "undo", "check", "search", "more", "close", "gear", "calendar", "clock", "copy", "save", "ocr", "eyedropper", "flag", "urgent", "repeat", "history", "folder", "keyboard", "typography", "info" };
        using (var sheet = new Bitmap(ids.Length * 64, 340))
        using (var g = Graphics.FromImage(sheet))
        using (var font = new Font("Segoe UI", 8f))
        {
            g.Clear(Color.White);
            for (int row = 0; row < 4; row++)
            {
                int size = new[] { 32, 40, 48, 64 }[row];
                bool valid = true;
                for (int col = 0; col < ids.Length; col++)
                using (var button = new ToolIconButton { IconId = ids[col], Size = new Size(size, size), BackColor = Color.White })
                using (var bitmap = new Bitmap(size, size))
                {
                    button.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                    int count = 0;
                    for (int x = 0; x < size; x++) for (int y = 0; y < size; y++)
                    {
                        var pixel = bitmap.GetPixel(x, y);
                        if (pixel.R < 220 && pixel.G < 220 && pixel.B < 220)
                        {
                            count++;
                            if (x <= 1 || y <= 1 || x >= size - 2 || y >= size - 2) valid = false;
                        }
                    }
                    valid &= count > 4;
                    g.DrawImageUnscaled(bitmap, col * 64 + (64 - size) / 2, row * 82 + 17);
                    g.DrawString(ids[col], font, Brushes.Gray, col * 64 + 2, row * 82);
                }
                check(valid, "all vector toolbar icons render without clipping at " + new[] { "100%", "125%", "150%", "200%" }[row] + " size");
            }
            sheet.Save(Path.Combine(root, "toolbar-icons.png"));
        }
    }

    static void Snapshot(Form form, string path)
    {
        using (var image = new Bitmap(form.Width, form.Height))
        {
            form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
            image.Save(path);
        }
    }

    static void Dialog(string root, Action<bool, string> check)
    {
        var type = App.GetType("KimNotes.utils.TodoEditDialog");
        using (var dialog = (Form)Activator.CreateInstance(type, new object[] { "整理本周项目反馈\r\n确认截图与贴图的边界行为", false }))
        {
            dialog.Show(); Application.DoEvents();
            var content = Field<TextBox>(dialog, "txtContent");
            var frame = Field<Panel>(dialog, "contentFrame");
            check(Field<Label>(dialog, "lblTime").Visible, "reminder section label is visible in the todo dialog");
            check(content.ScrollBars == ScrollBars.Vertical && !dialog.AutoScroll, "todo editor exposes clean vertical scrollbars inside fixed frame");
            var original = dialog.ClientSize;
            float sFactor = (float)type.GetProperty("S", Flags).GetValue(dialog, null);
            check(Math.Abs(original.Width - (int)Math.Round(316 * sFactor)) <= 1 && original.Height > original.Width,
                "todo editor opens as a narrow WPF 316-DIP portrait card");
            var inputSize = frame.Size;
            content.Text = string.Join("\r\n", Enumerable.Repeat("长内容也保持区域固定，不丢失已输入的文字。", 15));
            check(dialog.ClientSize == original && frame.Size == inputSize && content.Text.Contains("不丢失"), "long todo input preserves text without resizing the dialog");

            var dateField = Field<Control>(dialog, "dateField");
            var timeField = Field<Control>(dialog, "timeField");
            var dateProp = dateField.GetType().GetProperty("Value", Flags);
            var timeProp = timeField.GetType().GetProperty("Value", Flags);
            dateProp.SetValue(dateField, DateTime.Today.AddDays(5), null);
            timeProp.SetValue(timeField, DateTime.Today.AddHours(13).AddMinutes(25), null);
            var due = (DateTime?)type.GetProperty("Due").GetValue(dialog, null);
            check(due == DateTime.Today.AddDays(5).AddHours(13).AddMinutes(25), "editing reminder date and time never resets the user's selection to today");

            var presets = ((Array)Field<object>(dialog, "presets")).Cast<Control>().ToArray();
            foreach (var button in presets) Call(button, "OnClick", EventArgs.Empty);
            check(presets.Length == 4
                && presets[0].Top == presets[1].Top && presets[1].Top == presets[2].Top && presets[2].Top == presets[3].Top
                && presets[0].Right < presets[1].Left && presets[1].Right < presets[2].Left && presets[2].Right < presets[3].Left,
                "reminder presets use the 1x4 WPF pill row");
            check(dialog.ClientSize == original && presets.All(b => dialog.ClientRectangle.Contains(b.Bounds)),
                "reminder preset pills stay inside the dialog without shifting dialog size");

            var prioBtns = ((Array)Field<object>(dialog, "priorityBtns")).Cast<Control>().ToArray();
            check(prioBtns.Length == 3 && prioBtns.All(b => b.Visible && dialog.ClientRectangle.Contains(b.Bounds)),
                "priority selector renders 3 WPF priority pills inside dialog bounds");
            Call(prioBtns[2], "OnClick", EventArgs.Empty);
            check((KimNotes.utils.TodoPriority)type.GetProperty("Priority", Flags).GetValue(dialog, null) == KimNotes.utils.TodoPriority.Urgent,
                "clicking priority pill switches todo priority immediately");

            content.Text = "整理本周项目反馈\r\n确认截图与贴图的边界行为";
            Snapshot(dialog, Path.Combine(root, "todo-new.png"));
            var save = Field<Control>(dialog, "btnOk");
            var cancel = Field<Control>(dialog, "btnCancel");
            check(cancel.Right < save.Left && dialog.ClientRectangle.Contains(cancel.Bounds) && dialog.ClientRectangle.Contains(save.Bounds),
                "todo dialog action buttons sit cleanly inside the bottom footer");

            var dateInput = Field<TextBox>(dateField, "input");
            var timeInput = Field<TextBox>(timeField, "input");
            Call(presets[3], "OnClick", EventArgs.Empty);
            dateInput.Text = "2027-02-30";
            timeInput.Text = "14:37";
            check(dateInput.Text == "2027-02-30" && !(bool)Call(dateField, "Commit"),
                "switching to custom time does not overwrite the unfinished or invalid date");
            timeInput.Text = "29:99";
            dateInput.Text = "2027-05-23";
            check(timeInput.Text == "29:99" && !(bool)Call(timeField, "Commit"),
                "switching to custom date does not silently restore a previous time");

            // Flexible time parser checks ("930" -> 09:30, "14" -> 14:00)
            timeInput.Text = "930";
            check((bool)Call(timeField, "Commit") && ((DateTime)timeProp.GetValue(timeField, null)).Hour == 9 && ((DateTime)timeProp.GetValue(timeField, null)).Minute == 30,
                "flexible time parser accepts compact 3-digit input '930' as 09:30");
            timeInput.Text = "14";
            check((bool)Call(timeField, "Commit") && ((DateTime)timeProp.GetValue(timeField, null)).Hour == 14 && ((DateTime)timeProp.GetValue(timeField, null)).Minute == 0,
                "flexible time parser accepts 2-digit hour input '14' as 14:00");

            dateInput.Text = "2027-05-23";
            timeInput.Text = "14:37";
            Call(dateField, "Commit");
            Call(timeField, "Commit");
            due = (DateTime?)type.GetProperty("Due").GetValue(dialog, null);
            check(due == new DateTime(2027, 5, 23, 14, 37, 0), "custom date and minute input preserves the entered values");

            dateInput.Text = "2027-02-30";
            Call(save, "OnClick", EventArgs.Empty);
            check(dialog.DialogResult != DialogResult.OK && Field<Label>(dialog, "lblTip").Text.Contains("日期"),
                "invalid date input shows inline error and cannot save an invalid reminder");
            dateInput.Text = "2027-05-23";
            Call(dateField, "Commit");

            foreach (var field in new[] { dateField, timeField })
            {
                Call(field, "OpenPicker"); Application.DoEvents();
                var popup = Field<ToolStripDropDown>(field, "popup");
                check(popup != null && popup.Visible, "custom " + (field == dateField ? "calendar" : "time") + " picker opens");
                var host = (ToolStripControlHost)popup.Items[0];
                check(!host.AutoSize && !popup.AutoSize && host.Width == host.Control.Width && host.Height == host.Control.Height
                    && popup.ClientSize.Width >= host.Width && popup.ClientSize.Height >= host.Height,
                    "picker preserves its explicit custom viewport");
                using (var preview = new Bitmap(popup.Width, popup.Height))
                {
                    popup.DrawToBitmap(preview, new Rectangle(Point.Empty, preview.Size));
                    preview.Save(Path.Combine(root, field == dateField ? "calendar-picker.png" : "time-picker.png"));
                }
                if (field == dateField)
                {
                    var todayRect = (Rectangle)host.Control.GetType().GetProperty("TodayRect", Flags).GetValue(host.Control, null);
                    Call(host.Control, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, todayRect.X + 4, todayRect.Y + 4, 0));
                    check(((DateTime)dateProp.GetValue(dateField, null)).Date == DateTime.Today,
                        "clicking Today inside custom calendar selects today's date");
                }
                else
                {
                    int headerH = (int)host.Control.GetType().GetProperty("HeaderH", Flags).GetValue(host.Control, null);
                    int listH = (int)host.Control.GetType().GetProperty("ListHeight", Flags).GetValue(host.Control, null);
                    int minRowH = Math.Max(1, listH / 12);
                    Call(host.Control, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, host.Control.Width * 3 / 4, headerH + minRowH * 9 + 4, 0));
                    check(((DateTime)timeProp.GetValue(timeField, null)).Minute == 45,
                        "clicking a minute row in custom 2-column time picker updates reminder minutes");
                }
                Application.DoEvents();
                check(popup.IsDisposed && Field<ToolStripDropDown>(field, "popup") == null, "picker closes and releases resources safely");
            }

            var inputHeight = frame.Height;
            dialog.ClientSize = new Size(original.Width + 60, original.Height + 70);
            Call(presets[1], "OnClick", EventArgs.Empty); Application.DoEvents();
            check(dialog.ClientSize.Width == original.Width + 60 && dialog.ClientSize.Height == original.Height + 70
                && frame.Height == inputHeight && save.Bottom < dialog.ClientSize.Height,
                "manual resize persists across preset changes while input frame stays stable");
            dialog.ClientSize = original;
            content.Text = "跨屏时保留的待办内容";
            dateInput.Text = "2027-05-23";
            timeInput.Text = "14:37";
            int logicalWidth = (int)Math.Round(dialog.ClientSize.Width * 96.0 / dialog.DeviceDpi);
            bool dpiLayout = true, dpiState = true;
            for (int round = 0; round < 3; round++)
            foreach (var screen in Screen.AllScreens)
            {
                dialog.Location = new Point(screen.WorkingArea.Left + 40, screen.WorkingArea.Top + 40);
                Application.DoEvents();
                float scale = dialog.DeviceDpi / 96f;
                var repeat = Field<Button>(dialog, "repeatBox");
                var sched = Field<Panel>(dialog, "scheduleCard");
                dpiLayout &= Math.Abs((float)type.GetProperty("S", Flags).GetValue(dialog, null) - scale) < 0.001f
                    && Math.Abs(dialog.ClientSize.Width * 96.0 / dialog.DeviceDpi - logicalWidth) < 4
                    && dialog.ClientRectangle.Contains(frame.Bounds) && dialog.ClientRectangle.Contains(sched.Bounds)
                    && sched.ClientRectangle.Contains(repeat.Bounds)
                    && dialog.ClientRectangle.Contains(save.Bounds) && dialog.ClientRectangle.Contains(cancel.Bounds)
                    && presets.All(button => dialog.ClientRectangle.Contains(button.Bounds))
                    && presets[0].Right < presets[1].Left && sched.Bottom < save.Top;
                dpiState &= content.Text == "跨屏时保留的待办内容" && dateInput.Text == "2027-05-23" && timeInput.Text == "14:37";
            }
            check(dpiLayout, "todo editor recomputes its schedule card and action bounds on each monitor DPI");
            check(dpiState, "moving a todo editor between monitors preserves unfinished text and reminder input");
            WindowDragRegression.Check(dialog, "Todo editor", check);
            dialog.Close();
        }
        var oldCulture = System.Threading.Thread.CurrentThread.CurrentCulture;
        try
        {
            System.Threading.Thread.CurrentThread.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("fi-FI");
            using (var dialog = (Form)Activator.CreateInstance(type, new object[] { "区域格式测试", false }))
            {
                dialog.Show(); Application.DoEvents();
                var field = Field<Control>(dialog, "timeField");
                var input = Field<TextBox>(field, "input");
                input.Text = "14:37";
                check(input.Text == "14:37" && (bool)Call(field, "Commit"),
                    "time input keeps its advertised HH:mm format under non-colon regional settings");
                Call(field, "OpenPicker"); Application.DoEvents();
                var menu = Field<ToolStripDropDown>(field, "popup");
                check(menu.Visible, "custom time picker opens cleanly under non-colon regional settings");
                dialog.Close(); Application.DoEvents();
                check(menu.IsDisposed, "closing a dialog with an open time picker releases the popup");
            }
        }
        finally { System.Threading.Thread.CurrentThread.CurrentCulture = oldCulture; }
    }

    static void List(string root, Action<bool, string> check)
    {
        var type = App.GetType("KimNotes.utils.TodoStore");
        type.GetField("items", Flags).SetValue(null, new System.Collections.Generic.List<KimNotes.utils.TodoItem>());
        type.GetField("nextId", Flags).SetValue(null, 1);
        var overdue = (KimNotes.utils.TodoItem)Store("Add", "整理本周项目反馈", DateTime.Today.AddDays(-1).AddHours(19), null, null);
        var next = (KimNotes.utils.TodoItem)Store("Add", "检查截图标注与图片保存", DateTime.Today.AddDays(1).AddHours(9), null, null);
        Store("Add", "准备下一次版本发布\n确认说明与下载包保持一致", null, null, null);
        var done = (KimNotes.utils.TodoItem)Store("Add", "统一工具栏矢量图标", null, null, null);
        Store("SetDone", done, true);
        using (var list = new TodoListForm())
        {
            list.Show(); Application.DoEvents();
            TodoListAppearance(list, check);
            Snapshot(list, Path.Combine(root, "todo-list.png"));
            var cards = (System.Collections.IEnumerable)Field<object>(list, "cards");
            Control nextCard = null;
            Control overdueCard = null;
            bool hasWrappedLines = true;
            foreach (Control card in cards)
            {
                var item = (KimNotes.utils.TodoItem)card.GetType().GetProperty("Item").GetValue(card, null);
                if (item.Id == next.Id) nextCard = card;
                if (item.Id == overdue.Id) overdueCard = card;
                var wrapped = (System.Collections.IList)card.GetType().GetField("wrappedLines", Flags).GetValue(card);
                hasWrappedLines &= item.Done || (wrapped != null && wrapped.Count >= 1 && card.Width > 0 && card.Height > 0);
            }
            check(nextCard != null && overdueCard != null && hasWrappedLines,
                "GDI+ todo cards measure wrapped preview lines cleanly");
            var nextDueHit = (Rectangle)nextCard.GetType().GetField("dueHitRect", Flags).GetValue(nextCard);
            var overdueDueText = (string)overdueCard.GetType().GetMethod("FormatDueText", Flags).Invoke(null, new object[] { overdue });
            check(!nextDueHit.IsEmpty && nextCard.ClientRectangle.Contains(nextDueHit)
                && overdueDueText.StartsWith("已逾期 ")
                && Field<Panel>(list, "content").Controls.Cast<Control>().Any(c => c.Text == "已逾期 1")
                && Field<Panel>(list, "content").Controls.Cast<Control>().Any(c => c.Text == "已完成 1"),
                "todo groups distinguish overdue and completed tasks with interactive due hit rects");

            using (var closeDialog = new Timer { Interval = 30 })
            {
                closeDialog.Tick += (s, e) =>
                {
                    foreach (Form f in Application.OpenForms.Cast<Form>().Where(f => f.GetType().Name == "TodoEditDialog").ToArray())
                        f.Close();
                };
                closeDialog.Start();
                Call(nextCard, "OnMouseClick", new MouseEventArgs(MouseButtons.Left, 1, nextDueHit.X + 4, nextDueHit.Y + 4, 0));
                Application.DoEvents();
                closeDialog.Stop();
            }
            check(!next.Done, "clicking the due date hit region never accidentally completes the todo");

            for (int i = 0; i < 16; i++) Store("Add", "待办滚轮检查 " + i, null, null, null);
            Application.DoEvents();
            var body = Field<Panel>(list, "body");
            var content = Field<Panel>(list, "content");
            var firstCard = content.Controls.Cast<Control>().First(c => c.GetType().Name == "TodoCard");
            var wheel = new HandledMouseEventArgs(MouseButtons.None, 0, 10, 10, -120);
            Call(firstCard, "OnMouseWheel", wheel);
            int offset = content.Top;
            Call(content, "OnMouseWheel", wheel);
            Call(body, "OnMouseWheel", wheel);
            Call(list, "OnMouseWheel", wheel);
            int step = (int)Math.Round(42 * (float)App.GetType("KimNotes.utils.UiDpi").GetProperty("Factor").GetValue(null, null));
            check(wheel.Handled && offset == -step && content.Top == offset,
                "todo card/container wheel bubbling scrolls exactly once (first=" + offset + ", final=" + content.Top + ", step=" + step + ")");
            var zeroWheel = new HandledMouseEventArgs(MouseButtons.None, 0, 0, 0, 0);
            Call(firstCard, "OnMouseWheel", zeroWheel);
            Call(body, "OnMouseWheel", zeroWheel);
            check(zeroWheel.Handled && content.Top == offset,
                "zero-delta todo wheel does not move the list");
            const int scrollBarStyles = 0x00100000 | 0x00200000;
            check(!body.AutoScroll && (GetWindowLong(body.Handle, -16) & scrollBarStyles) == 0
                && content.Left == 0 && content.Width <= body.ClientSize.Width,
                "todo wheel scrolling leaves neither a native scrollbar nor horizontal drift");
            for (int i = 0; i < 200; i++) Call(body, "OnMouseWheel", new HandledMouseEventArgs(MouseButtons.None, 0, 10, 10, -120));
            check(content.Bottom == body.ClientSize.Height, "todo wheel scrolling stops at the final row");
            for (int i = 0; i < 200; i++) Call(body, "OnMouseWheel", new HandledMouseEventArgs(MouseButtons.None, 0, 10, 10, 120));
            check(content.Top == 0, "todo wheel scrolling stops at the top");

            Func<int, Control> findCard = id => content.Controls.Cast<Control>().First(c => c.GetType().Name == "TodoCard"
                && ((KimNotes.utils.TodoItem)c.GetType().GetProperty("Item").GetValue(c, null)).Id == id);
            var completedHeader = content.Controls.OfType<Button>().Single(b => b.Text == "已完成 1");
            check(!Field<bool>(list, "completedExpanded"), "completed tasks start collapsed");
            completedHeader.PerformClick();
            Application.DoEvents();
            TodoListActions(list, findCard, next, done, check);

            var search = Field<KimNotes.SearchBox>(list, "searchBox");
            search.Text = "待办滚轮检查";
            typeof(Timer).GetMethod("OnTick", Flags).Invoke(Field<Timer>(list, "searchDebounce"), new object[] { EventArgs.Empty });
            var dpiCard = content.Controls.Cast<Control>().First(c => c.GetType().Name == "TodoCard");
            var dpiItem = (KimNotes.utils.TodoItem)dpiCard.GetType().GetProperty("Item").GetValue(dpiCard, null);
            Call(list, "SetScrollOffset", (int)Math.Round(100 * list.DeviceDpi / 96f));
            int logicalScroll = (int)Math.Round(-content.Top * 96.0 / list.DeviceDpi);
            int logicalWidth = (int)Math.Round(list.ClientSize.Width * 96.0 / list.DeviceDpi);
            var originalDpiCards = ((System.Collections.IEnumerable)Field<object>(list, "cards")).Cast<Control>().ToArray();
            bool listDpiFits = true, listDpiState = true;
            for (int round = 0; round < 3; round++)
            foreach (var screen in Screen.AllScreens)
            {
                list.Location = new Point(screen.WorkingArea.Left + 40, screen.WorkingArea.Top + 40);
                Application.DoEvents();
                var visibleCards = ((System.Collections.IEnumerable)Field<object>(list, "cards")).Cast<Control>().ToArray();
                listDpiFits &= Math.Abs(Field<float>(list, "s") - list.DeviceDpi / 96f) < 0.001f
                    && Math.Abs(list.ClientSize.Width * 96.0 / list.DeviceDpi - logicalWidth) < 4
                    && visibleCards.Length == 16
                    && visibleCards.SequenceEqual(originalDpiCards)
                    && visibleCards.All(card => card.Controls.Cast<Control>().All(child => child.Right <= card.ClientSize.Width && child.Bottom <= card.ClientSize.Height));
                listDpiState &= search.Text == "待办滚轮检查" && Field<string>(list, "keyword") == "待办滚轮检查"
                    && Math.Abs(-content.Top * 96.0 / list.DeviceDpi - logicalScroll) < 8
                    && !dpiItem.Done;
            }
            check(listDpiFits, "todo list resizes GDI+ cards and controls for each monitor DPI without clipping");
            WindowDragRegression.Check(list, "Todo list", check);
            var dpiCheckRect = (Rectangle)dpiCard.GetType().GetField("checkHitRect", Flags).GetValue(dpiCard);
            Call(dpiCard, "OnMouseClick", new MouseEventArgs(MouseButtons.Left, 1, dpiCheckRect.X + 4, dpiCheckRect.Y + 4, 0));
            check(listDpiState && dpiItem.Done, "todo list preserves search and scroll across monitors and checkbox completion works");
            Application.DoEvents();
            search.Text = "不存在的搜索词";
            typeof(Timer).GetMethod("OnTick", Flags).Invoke(Field<Timer>(list, "searchDebounce"), new object[] { EventArgs.Empty });
            check(((System.Collections.ICollection)Field<object>(list, "cards")).Count == 0, "todo search renders a clean empty state");
            list.Close();
        }
    }

    static void TodoListActions(TodoListForm list, Func<int, Control> findCard, KimNotes.utils.TodoItem active,
        KimNotes.utils.TodoItem done, Action<bool, string> check)
    {
        var activeCard = findCard(active.Id);
        var doneCard = findCard(done.Id);
        var activeMore = Field<ToolIconButton>(activeCard, "moreButton");
        var doneMore = Field<ToolIconButton>(doneCard, "moreButton");
        var activeCheck = (Rectangle)activeCard.GetType().GetField("checkHitRect", Flags).GetValue(activeCard);
        var doneCheck = (Rectangle)doneCard.GetType().GetField("checkHitRect", Flags).GetValue(doneCard);
        float scale = Field<float>(list, "s");

        check(!activeMore.Visible && !doneMore.Visible
            && Math.Abs(doneCard.Height - (int)Math.Round(34 * scale)) <= 1,
            "WPF todo cards hide hover menu until pointer enter and render compact 34-DIP completed rows");
        Call(activeCard, "SetHover", true);
        check(activeMore.Visible && activeCard.ClientRectangle.Contains(activeMore.Bounds) && activeMore.IconId == "more",
            "hovering an active todo card reveals the single more-actions button inside bounds");
        Call(activeCard, "SetHover", false);

        check(activeCard.ContextMenuStrip != null && activeCard.ContextMenuStrip.Items.Cast<ToolStripItem>().Any(i => i.Text == "置顶待办")
            && doneCard.ContextMenuStrip != null && doneCard.ContextMenuStrip.Items.Cast<ToolStripItem>().Any(i => i.Text == "恢复待办"),
            "active and completed todo cards expose contextual pin, restore, edit and delete menu items");

        bool unexpectedEditor = false;
        using (var closeDialog = new Timer { Interval = 30 })
        {
            closeDialog.Tick += (s, e) =>
            {
                foreach (Form editor in Application.OpenForms.Cast<Form>().Where(f => f.GetType().Name == "TodoEditDialog").ToArray())
                {
                    unexpectedEditor = true;
                    editor.Close();
                }
            };
            closeDialog.Start();
            Call(activeCard, "OnMouseClick", new MouseEventArgs(MouseButtons.Left, 1, activeCard.Width / 2, activeCard.Height / 2, 0));
            check(!unexpectedEditor && !active.Done, "a single click on todo body never edits or completes it");
            Call(activeCard, "OnMouseDoubleClick", new MouseEventArgs(MouseButtons.Left, 1, activeCard.Width / 2, activeCard.Height / 2, 0));
            Application.DoEvents();
        }
        check(unexpectedEditor && !active.Done, "double-clicking a todo card opens its editor");

        Call(activeCard, "OnMouseClick", new MouseEventArgs(MouseButtons.Right, 1, activeCheck.X + 4, activeCheck.Y + 4, 0));
        check(!active.Done, "right-clicking the checkbox leaves task state alone");

        Call(activeCard, "OnMouseClick", new MouseEventArgs(MouseButtons.Left, 1, activeCheck.X + 4, activeCheck.Y + 4, 0));
        Application.DoEvents();
        var toast = Field<Control>(list, "undoToast");
        check(active.Done && toast.Visible, "completing an active todo shows the 4s floating undo toast");

        var undoMsg = Message.Create(list.Handle, 0x0100, (IntPtr)Keys.Z, IntPtr.Zero);
        Call(list, "ProcessCmdKey", undoMsg, Keys.Control | Keys.Z);
        Application.DoEvents();
        check(!active.Done && !toast.Visible, "Ctrl+Z during the floating undo toast restores the completed todo immediately");

        string updatedText = done.Text + "（已编辑）";
        bool editorOpened = false;
        using (var submitDialog = new Timer { Interval = 30 })
        {
            submitDialog.Tick += (s, e) =>
            {
                foreach (Form editor in Application.OpenForms.Cast<Form>().Where(f => f.GetType().Name == "TodoEditDialog").ToArray())
                {
                    editorOpened = true;
                    Field<TextBox>(editor, "txtContent").Text = updatedText;
                    Call(editor, "Submit");
                }
            };
            submitDialog.Start();
            findCard(done.Id).ContextMenuStrip.Items.Cast<ToolStripItem>().First(i => i.Text == "编辑待办").PerformClick();
            Application.DoEvents();
        }
        check(editorOpened && done.Text == updatedText && done.Done, "editing a completed todo via context menu updates it without uncompleting");
        Application.DoEvents();
        Store("Delete", done);
        Application.DoEvents();
        check(done.DeletedAt.HasValue && done.Text == updatedText && Store("Find", done.Id) == null,
            "deleting the completed todo hides it while retaining its record");
    }

    static void TodoListAppearance(TodoListForm list, Action<bool, string> check)
    {
        var chrome = Field<Panel>(list, "chromeBar");
        var theme = Field<NoteTheme>(list, "th");
        check(chrome.BackColor == theme.Chrome && chrome.Controls.OfType<PictureBox>().Any(icon => icon.Image != null),
            "todo list uses the shared themed title bar with the app icon");

        var top = Field<Panel>(list, "topPanel");
        var search = Field<SearchBox>(list, "searchBox");
        var add = Field<ToolIconButton>(list, "addBtn");
        int topWidth = top.ClientSize.Width;
        int searchWidth = search.Width;
        int addWidth = add.Width;
        var pin = Field<ToolIconButton>(list, "pinBtn");
        var close = chrome.Controls.OfType<ToolIconButton>().Single(c => c.IconId == "close");
        check(add.Visible && add.IconId == "add" && add.AccessibleName == "新增待办"
            && add.IconSize == 16 && add.Parent == chrome && add.Size == close.Size
            && add.Top == close.Top && add.Right <= close.Left && add.Left >= pin.Right
            && top.Top > chrome.Bottom && search.Top == 0 && search.Width <= topWidth && search.LineColor != Color.Empty,
            "the add icon sits cleanly between pin and close above the outlined WPF search box");

        var allTab = Field<Control>(list, "allTab");
        var todayTab = Field<Control>(list, "todayTab");
        todayTab.GetType().GetMethod("UpdateCount", Flags).Invoke(todayTab, new object[] { 0 });
        check(allTab.Visible && todayTab.Visible, "view tabs support empty count hiding cleanly");

        var card = ((System.Collections.IEnumerable)Field<object>(list, "cards")).Cast<Control>().Last();
        int initialWidth = list.Width;
        int oldCardWidth = card.Width;
        bool repaintsFormerEdge = false;
        InvalidateEventHandler recordRepaint = (sender, args) =>
            repaintsFormerEdge |= args.InvalidRect.Contains(oldCardWidth - 1, card.Height / 2);
        card.Invalidated += recordRepaint;
        list.Width += 80;
        card.Invalidated -= recordRepaint;
        check(card.Width > oldCardWidth && repaintsFormerEdge,
            "widening a todo card invalidates its former right edge");
        check(search.Width - searchWidth == top.ClientSize.Width - topWidth && add.Width == addWidth
            && add.Right <= close.Left && add.Left >= pin.Right,
            "widening the todo window expands the search and keeps the title actions aligned");
        for (int i = 0; i < 12; i++)
        {
            list.Width = initialWidth + (i % 2 == 0 ? 0 : 65);
            Application.DoEvents();
        }
        list.Width = initialWidth;
        var viewport = Field<Panel>(list, "body");
        check(card.Right < viewport.ClientSize.Width && card.Width == oldCardWidth
            && card.Controls.Cast<Control>().All(child => child.Right <= card.ClientSize.Width),
            "repeated horizontal resizing keeps todo cards and their contents within the viewport");
    }
}
