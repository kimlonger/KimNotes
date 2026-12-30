using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using KimNotes;
using KimNotes.utils;

internal static class OfflineRegression
{
    const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    static readonly Assembly App = typeof(note).Assembly;
    static T Field<T>(object value, string name) => (T)value.GetType().GetField(name, Flags).GetValue(value);
    static object Call(object value, string name, params object[] args) =>
        value.GetType().GetMethod(name, Flags).Invoke(value, args);
    static Action<bool, string> Check;
    static string root;

    internal static void Run(string dir, Action<bool, string> check)
    {
        root = dir;
        Check = check;
        TestRecovery();
        TestIndexPruning();
        TestCatalogIsolation();
        TestEditorShutdown();
        TestQuietNote();
        TestRichText();
        TestMarkRecovery();
        TestSettings();
        TestOpenPreferences();
        TestMonitors();
        TestStream();
        TestImages();
        TestTemporaryHistory();
        TestPrivateEncoder();
        TestBackgroundHistory();
        TestReminders();
        TestTodoList();
        TestTodoLongContent();
        TestWpfAlignments();
    }

    private static void WithTodos(List<TodoItem> todos, Action action)
    {
        var store = App.GetType("KimNotes.utils.TodoStore");
        var fields = new[] { "items", "fired", "itemsDirty", "firedDirty", "nextId" }
            .Select(name => store.GetField(name, Flags)).ToDictionary(f => f, f => f.GetValue(null));
        var config = App.GetType("KimNotes.utils.InitConfig").GetField("configMap", Flags);
        var old = (Dictionary<string, string>)config.GetValue(null);
        try
        {
            config.SetValue(null, new Dictionary<string, string>(old) { ["checkBox3"] = "True", ["remindMode"] = "0" });
            store.GetField("items", Flags).SetValue(null, todos);
            store.GetField("fired", Flags).SetValue(null, new HashSet<string>());
            store.GetField("nextId", Flags).SetValue(null, todos.Max(t => t.Id) + 1);
            store.GetField("itemsDirty", Flags).SetValue(null, false);
            store.GetField("firedDirty", Flags).SetValue(null, false);
            action();
        }
        finally
        {
            config.SetValue(null, old);
            foreach (var pair in fields) pair.Key.SetValue(null, pair.Value);
        }
    }

    private static void TestTodoLongContent()
    {
        var value = string.Join("\r\n", Enumerable.Range(0, 700).Select(i => "外接显示器回归测试 " + i + " 📷"));
        var longTask = new TodoItem { Id = 707, Due = DateTime.Now.AddHours(-1), Created = DateTime.Now, Text = value };
        WithTodos(new List<TodoItem> { longTask }, () =>
        {
            var config = (Dictionary<string,string>)App.GetType("KimNotes.utils.InitConfig").GetField("configMap", Flags).GetValue(null);
            config["theme"] = "9";
            using (var list = new TodoListForm())
            {
                list.Show();
                Application.DoEvents();
                var content = Field<Panel>(list, "content");
                var card = content.Controls.Cast<Control>().Single(c => c.GetType().Name == "TodoCard");
                var lines = (System.Collections.IList)card.GetType().GetField("wrappedLines", Flags).GetValue(card);
                Check(lines.Count == 4 && ((string)lines[3]).EndsWith("…") && card.Height < list.Height / 2 && longTask.Text == value,
                    "700 pasted lines produce a bounded 4-line GDI+ preview without losing the full task");
                var header = content.Controls.Cast<Control>().Single(c => c.Text.StartsWith("已逾期"));
                var press = new MouseEventArgs(MouseButtons.Left, 1, 10, 8, 0);
                var due = longTask.Due;
                Call(header, "OnMouseDown", press);
                Call(header, "OnClick", EventArgs.Empty);
                Call(header, "OnMouseUp", press);
                Check(longTask.Due == due, "pressing the overdue group title does not change any schedule");
                Picture(list, "todo-extended-night");
                using (var edit = (Form)App.GetType("KimNotes.utils.TodoEditDialog").GetConstructor(
                    new[] { typeof(string), typeof(DateTime?) }).Invoke(new object[] { value, due }))
                {
                    edit.Show(list);
                    Application.DoEvents();
                    var field = Field<TextBox>(edit, "txtContent");
                    Check(field.Text == value && field.ForeColor.GetBrightness() > .6f && field.BackColor.GetBrightness() < .4f,
                        "dark todo editor retains all 700 lines and uses readable input colors");
                    Picture(edit, "todo-editor-night");
                }
            }
        });
    }

    private static void TestTodoList()
    {
        var now = DateTime.Now;
        var todos = Enumerable.Range(1, 1500).Select(i => new TodoItem
        {
            Text = "清单 " + i + (i % 3 == 0 ? "\r\n第二行文字" : ""), Id = i, Created = now,
            Due = i == 1 ? now.AddMinutes(-1) : i == 2 ? now.AddDays(2) : (DateTime?)null
        }).ToList();
        todos[2].Done = true;
        todos[2].DoneAt = now;
        WithTodos(todos, () =>
        {
            using (var f = new TodoListForm())
            {
                f.Show();
                Application.DoEvents();
                Func<int> count = () => Field<System.Collections.ICollection>(f, "cards").Count;
                var body = Field<Panel>(f, "body");
                var content = Field<Panel>(f, "content");
                var bar = Field<Control>(f, "indicator");
                int peak = count();
                for (int i = 0; i <= 16; i++)
                {
                    Call(f, "SetScrollOffset", (int)(Field<int>(f, "extent") * (i / 16.0)));
                    peak = Math.Max(peak, count());
                    Check(content.Controls.Cast<Control>().Any(c => c.Visible && c.Bottom + content.Top > 0 &&
                        c.Top + content.Top < body.Height), "no blank rows in virtualized scroll sample " + i);
                }
                Check(peak <= 22 && peak > 0 && bar.Visible && Field<int>(f, "scrollOffset") == Field<int>(f, "extent") - body.Height,
                    "1,500 tasks use a bounded number of native cards, with the last row reachable, peak=" + peak);
                Call(f, "ScrollTo", 1495);
                Check(content.Controls.Cast<Control>().Any(c => c.GetType().Name == "TodoCard" &&
                    ((TodoItem)c.GetType().GetProperty("Item").GetValue(c)).Id == 1495 &&
                    c.Bottom + content.Top > 0 && c.Top + content.Top < body.Height),
                    "an off-screen reminder can bring its card into view");
                Call(f, "SetTab", true);
                Check(count() == 1 && content.Controls.Cast<Control>().Any(c => c.Text == "今日完成 1") &&
                    !bar.Visible && Field<int>(f, "scrollOffset") == 0, "today shows overdue rows and today's completions and hides a redundant scrollbar");
                f.ApplyTheme(NoteTheme.All[9]);
                using (var image = new Bitmap(f.Width, f.Height))
                {
                    f.DrawToBitmap(image, f.ClientRectangle);
                    image.Save(Path.Combine(root, "todo-dark.png"));
                }
                var due = todos[0].Due;
                if (DateTime.Now.TimeOfDay.TotalMinutes < 1439)
                {
                    Call(f, "MoveToToday", new List<TodoItem> { todos[0] });
                    Application.DoEvents();
                    Check(todos[0].Due > DateTime.Now && todos[0].Due?.Date == DateTime.Today,
                        "move to today always selects a future time");
                    Call(f, "UndoMove");
                    Application.DoEvents();
                    Check(todos[0].Due == due && !todos[0].Done, "undo restores a rescheduled task without completing it");
                }
            }
        });
    }

    private static void TestReminders()
    {
        var now = DateTime.Now;
        var todos = Enumerable.Range(1, 5).Select(i => new TodoItem
        {
            Text = "提醒 " + i, Id = i, Created = now.AddHours(-1), Due = now.AddMinutes(-1)
        }).ToList();
        WithTodos(todos, () =>
        {
            var store = App.GetType("KimNotes.utils.TodoStore");
            Func<List<TodoItem>> pending = () => (List<TodoItem>)store.GetMethod("TakeDue", Flags).Invoke(null, null);
            var type = App.GetType("KimNotes.MyApplicationContext");
            using (var context = (ApplicationContext)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(type))
            {
                Func<Form[]> shown = () => ((System.Collections.IEnumerable)type.GetProperty("Reminders", Flags).GetValue(context)).Cast<Form>().ToArray();
                Func<Form, string> text = f => f.Controls["reminderBody"].Controls[0].Text;
                Call(context, "CheckReminders");
                var first = shown();
                Check(first.Length >= 2 && first.Length <= 3 && first.Length + pending().Count == 5,
                    "simultaneous reminders open separate cards and leave overflow pending");
                Check(first.All(f => first.All(g => f == g || !f.Bounds.IntersectsWith(g.Bounds))) && text(first[0]) == todos[0].Text,
                    "reminders stack without overlap or a leading bullet");
                todos[0].Text = "更新后的标题";
                todos[1].Due = now.AddHours(1);
                Call(context, "CheckReminders");
                Check(text(first[0]) == todos[0].Text && first[1].IsDisposed && shown().Length == first.Length,
                    "edited titles refresh, a rescheduled occurrence leaves the stack and a queued card replaces it");
                first[0].Controls.OfType<Button>().Single(b => b.Text == "完成").PerformClick();
                Call(context, "CheckReminders");
                Check(todos[0].Done && todos.Skip(1).All(item => !item.Done) && first[0].IsDisposed,
                    "the completion button affects only its own occurrence");
                for (int i = 0; i < 5 && shown().Length != 0; i++)
                {
                    foreach (var popup in shown()) popup.Close();
                    Call(context, "CheckReminders");
                }
                Check(shown().Length == 0 && pending().Count == 0, "dismissed reminders stay dismissed");
                todos[1].Due = null;
                Check((int)store.GetMethod("NextCheckInterval", Flags).Invoke(null, new object[] { now }) == 0,
                    "the reminder timer sleeps when nothing is scheduled");
            }
        });
    }

    private static void TestIndexPruning()
    {
        var type = App.GetType("KimNotes.utils.NoteIndex");
        var current = type.GetField("current", Flags);
        var previous = current.GetValue(null);
        try
        {
            current.SetValue(null, null);
            using (var n = new note())
            {
                n.SetText("a single cold save");
                Check((bool)Call(n, "SaveCurrentNoteSafe") && current.GetValue(null) == null,
                    "a cold autosave never initializes the full-text index");
            }
        }
        finally { current.SetValue(null, previous); }
        var index = type.GetMethod("Load", Flags).Invoke(null, null);
        var entries = Field<System.Collections.IDictionary>(index, "map");
        var set = type.GetMethods(Flags).Single(m => m.Name == "Set" && m.GetParameters().Length == 5);
        var revision = type.GetProperty("Revision", Flags);
        string folder = Path.Combine(root, "index-scope");
        string[] paths = { Path.Combine(folder, "keep.rtf"), Path.Combine(folder, "gone.rtf"),
            Path.Combine(folder, "other", "keep.rtf"), Path.Combine(folder + "-other", "keep.rtf"),
            Path.Combine(folder, "new.rtf") };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { paths[0].ToUpperInvariant() };
        try
        {
            object before = null;
            foreach (string path in paths)
            {
                before = revision.GetValue(index);
                set.Invoke(index, new object[] { path, DateTime.Now, "Test", "", "text" });
            }
            Call(index, "PruneFolder", folder, seen, before);
            Check(paths.All(entries.Contains), "A scan cannot prune the index after a concurrent note save");
            seen.Add(paths[4]);
            Call(index, "PruneFolder", folder, seen, revision.GetValue(index));
            Check(!entries.Contains(paths[1]) && paths.Where(x => x != paths[1]).All(entries.Contains),
                "Catalog prunes missing entries in its folder only, ignoring case and nested stores");
        }
        finally { foreach (string path in paths) Call(index, "Remove", path); }
    }

    private static void TestEditorShutdown()
    {
        using (var n = new note())
        {
            n.Show();
            var editor = Field<RichTextBox>(n, "richTextBox1");
            editor.Text = "未关闭";
            bool stop = true, disposedWithOwner = false, availableAtClose = false;
            editor.Disposed += (s, e) => disposedWithOwner = n.IsHandleCreated;
            n.FormClosing += (s, e) => { if (stop) e.Cancel = true; };
            n.FormClosed += (s, e) => availableAtClose = !editor.IsDisposed && editor.Text == "未关闭，继续编辑";
            n.Close();
            Check(!n.IsDisposed && !editor.IsDisposed && editor.Text == "未关闭",
                "a cancelled close keeps the RichEdit and its content available");
            editor.AppendText("，继续编辑");
            stop = false;
            n.Close();
            Check(availableAtClose && editor.IsDisposed && disposedWithOwner && n.IsDisposed,
                "RichEdit is released after FormClosed and before destruction of the owner handle");
        }
    }

    private static void TestCatalogIsolation()
    {
        var storage = App.GetType("KimNotes.utils.Storage");
        var metadata = Path.Combine(root, "preview-only.rtf");
        File.WriteAllText(metadata + ".meta.json.bak", "{\"ThemeId\":7}");
        var theme = storage.GetMethod("PreviewThemeId", Flags);
        Check((int)theme.Invoke(null, new object[] { metadata, 3 }) == 7 && !File.Exists(metadata + ".meta.json"),
            "catalog reads the backup theme without recreating a deleted sidecar");
        File.WriteAllText(metadata + ".meta.json", "{damaged");
        Check((int)theme.Invoke(null, new object[] { metadata, 3 }) == 7 &&
            File.ReadAllText(metadata + ".meta.json") == "{damaged" &&
            Directory.GetFiles(root, "preview-only.rtf.meta.json.damaged-*").Length == 0,
            "catalog scans leave damaged metadata unchanged until an explicit open");

        using (var n = new note())
        {
            n.Show();
            var box = Field<RichTextBox>(n, "richTextBox1");
            box.Text = "stored";
            Call(n, "SaveCurrentNoteSafe");
            var file = (string)n.GetType().GetProperty("FilePath", Flags).GetValue(n);
            byte[] before = File.ReadAllBytes(file);
            box.AppendText(" pending");
            Exception failure = null;
            bool accepted = true;
            var worker = new System.Threading.Thread(() =>
            {
                try
                {
                    // A background STA releasing WinForms can raise this event
                    // even though the main note is still open and being edited.
                    Call(n, "OnApplicationExit", null, EventArgs.Empty);
                    Call(n, "OnProcessExit", null, EventArgs.Empty);
                    accepted = (bool)Call(n, "SaveCurrentNoteSafe");
                }
                catch (Exception error) { failure = error; }
            }) { IsBackground = true };
            worker.SetApartmentState(System.Threading.ApartmentState.STA);
            worker.Start();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (!worker.Join(5) && watch.ElapsedMilliseconds < 5000) Application.DoEvents();
            Check(!worker.IsAlive && failure == null && !accepted && before.SequenceEqual(File.ReadAllBytes(file)),
                "preview-thread exit cannot publish an incomplete RichEdit or race note deletion");
            using (var snapshot = (FileStream)storage.GetMethod("OpenSnapshot", Flags).Invoke(null, new object[] { file }))
            {
                Check((bool)Call(n, "SaveCurrentNoteSafe") && !before.SequenceEqual(File.ReadAllBytes(file)),
                    "the note owner saves edits while a previous RTF snapshot is being indexed");
                using (var old = new MemoryStream())
                {
                    snapshot.CopyTo(old);
                    Check(before.SequenceEqual(old.ToArray()), "the index reader sees one consistent version through replacement");
                }
            }
            using (var snapshot = (FileStream)storage.GetMethod("OpenSnapshot", Flags).Invoke(null, new object[] { file }))
            {
                File.Delete(file);
                Call(n, "DiscardAndClose");
            }
            Application.DoEvents();
            Check(n.IsDisposed && !File.Exists(file), "a catalog snapshot never resurrects a discarded note");
        }
    }

    private static void TestRecovery()
    {
        var storage = App.GetType("KimNotes.utils.Storage");
        var read = storage.GetMethod("ReadJson", Flags).MakeGenericMethod(typeof(List<string>));
        string path = Path.Combine(root, "read-lock.json");
        Func<List<string>> load = () => (List<string>)read.Invoke(null,
            new object[] { path, new Func<List<string>>(() => new List<string>()) });
        File.WriteAllText(path, "[\"latest\"]");
        File.WriteAllText(path + ".bak", "[\"previous\"]");
        bool blocked = false;
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            try { load(); }
            catch (TargetInvocationException e) { blocked = e.InnerException is IOException; }
        }
        Check(blocked && load().Single() == "latest" && !Directory.GetFiles(root, "read-lock.json.damaged-*").Any(),
            "a temporary JSON lock neither rolls back the latest data nor creates a damaged copy");
        File.WriteAllText(path, "{bad");
        Check(load().Single() == "previous" && File.ReadAllText(path + ".bak") == File.ReadAllText(path) &&
            File.ReadAllText(Directory.GetFiles(root, "read-lock.json.damaged-*").Single()) == "{bad",
            "a confirmed JSON error atomically restores the good backup while keeping the damaged bytes");
        File.Delete(path);
        Check(load().Single() == "previous" && File.Exists(path), "a missing primary is restored from a valid backup");
        File.WriteAllText(path, "null");
        File.WriteAllText(path + ".bak", "null");
        bool refused = false;
        try { load(); }
        catch (TargetInvocationException e) { refused = e.InnerException is InvalidDataException; }
        Check(refused && File.ReadAllText(path) == "null", "two invalid copies are preserved without creating empty data");
    }

    private static bool Key(RichTextBox box, Keys key)
    {
        var args = new KeyEventArgs(key);
        Call(box, "OnKeyDown", args);
        return args.SuppressKeyPress;
    }

    static void Picture(Form f, string name)
    {
        using (var b = new Bitmap(f.Width, f.Height))
        {
            f.DrawToBitmap(b, f.ClientRectangle);
            b.Save(Path.Combine(root, name + ".png"));
        }
    }

    private static void TestMonitors()
    {
        var t = App.GetType("KimNotes.utils.CardPlacement");
        var target = new Rectangle(0, 0, 1920, 1040);
        var old = new Rectangle(-2560, -150, 2560, 1440);
        var top = new Rectangle(320, -1512, 2688, 1512);
        Rectangle Restore(Rectangle rect, Rectangle from, int before, Rectangle to, int after) =>
            (Rectangle)t.GetMethod("Restore", Flags).Invoke(null, new object[] { rect, from, before, to, after, new Size(250, 200) });
        bool Visible(Rectangle bounds, params Rectangle[] displays) =>
            (bool)t.GetMethod("Reachable", Flags).Invoke(null, new object[] { bounds, displays, 144 });
        var corner = new Rectangle(old.Right - 600, old.Bottom - 800, 600, 800);
        Check(Restore(corner, old, 192, target, 96) == new Rectangle(1620, 640, 300, 400),
            "unplugging a 200% left display preserves the bottom-right anchor on the 100% main screen");
        var above = Restore(corner, old, 192, top, 144);
        Check(above.Right == top.Right && above.Bottom == top.Bottom && above.Size == new Size(450, 600) &&
            Restore(above, top, 144, old, 192) == corner, "top and left monitor origins round-trip without DPI drift");
        var single = new Rectangle(410, 301, 450, 600);
        Check(Restore(single, Rectangle.Empty, 144, target, 144) == single, "old metadata without a work area keeps a visible position");
        Check(!Visible(corner, target) && Visible(corner, target, old) && !Visible(new Rectangle(30,-300,500,440), target),
            "an off-screen title with a visible bottom corner still needs recovery");
        var small = new Rectangle(-820, 20, 820, 520);
        bool valid = true;
        int cases = 0;
        foreach (var area in new[] { target, old, top, small })
            foreach (int dpi in new[] { 96, 120, 144, 168, 192 })
                foreach (int savedDpi in new[] { 96, 120, 144, 168, 192 })
                    foreach (var saved in new[] { corner, single, new Rectangle(-2200, 414, 420, 530),
                        new Rectangle(-4400, -1220, 8000, 4800) })
                    {
                        var result = Restore(saved, old, savedDpi, area, dpi);
                        valid &= area.Contains(result) && Visible(result, area) &&
                            Restore(result, area, dpi, area, dpi) == result;
                        cases++;
                    }
        Check(valid, cases + " simulated monitor and DPI restores stay on screen without repeated scaling");
    }

    private static void TestOpacity(note n)
    {
        n.SetText("Opacity regression");
        Call(n, "SaveCurrentNoteSafe");
        var file = (string)n.GetType().GetProperty("FilePath", Flags).GetValue(n);
        var stamp = File.GetLastWriteTimeUtc(file);
        Call(n, "ToggleMore");
        Application.DoEvents();
        var panel = Field<Form>(n, "quickPanel");
        var slider = Field<Control>(panel, "opacitySlider");
        int x = slider.Width / 2;
        Call(slider, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, x, slider.Height / 2, 0));
        Check(n.Opacity < .95 && Field<int?>(n, "windowOpacity") == null,
            "opacity dragging previews without changing the value on disk");
        Call(slider, "OnMouseMove", new MouseEventArgs(MouseButtons.Left, 0, -100, slider.Height / 2, 0));
        Call(slider, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, -100, slider.Height / 2, 0));
        Check(Field<int?>(n, "windowOpacity") == 20 && Math.Abs(n.Opacity - .2) < .01,
            "opacity is bounded and committed on mouse release");
        Call(n, "HideMore");
        using (var locked = new FileStream(file + ".meta.json", FileMode.Open, FileAccess.Read, FileShare.None))
            Check(!(bool)Call(n, "SaveCurrentNoteSafe") && Field<bool>(n, "metadataDirty"),
                "a locked opacity file stays pending for retry");
        Check((bool)Call(n, "SaveCurrentNoteSafe") && File.GetLastWriteTimeUtc(file) == stamp,
            "retry saves the opacity without rewriting a clean RTF");
        using (var restored = new note(Path.GetFileName(file)))
        {
            restored.Show(); Application.DoEvents();
            Check(Math.Abs(restored.Opacity - .20) < .01, "per-note opacity survives a reopen");
            Call(restored, "ToggleMore");
            Application.DoEvents();
            var resetPanel = Field<Form>(restored, "quickPanel");
            var valueBtn = Field<Control>(resetPanel, "opacityValueBtn");
            Call(valueBtn, "OnClick", EventArgs.Empty);
            Check(Math.Abs(restored.Opacity - .95) < .01 && Field<int?>(restored, "windowOpacity") == null,
                "clicking the custom percentage resets opacity to the configured default");
            Call(restored, "HideMore");
        }
    }

    private static void TestOpenPreferences()
    {
        var init = App.GetType("KimNotes.utils.InitConfig");
        object before = init.GetMethod("Snapshot", Flags).Invoke(null, null);
        var write = init.GetMethod("SetConfigValues", Flags);
        try
        {
            write.Invoke(null, new object[] { new Dictionary<string, string> {
                { "reuseNoteSize", "False" }, { "textSize", "14" }, { "editorFontSize", "14" },
                { "continueStyle", "True" }, { "markBold", "True" }, { "editorEmphasisBold", "True" },
                { "lastNoteWidth", "" }, { "lastNoteHeight", "" }, { "lastNoteSize", "" }
            }});
            using (var existing = new note())
            {
                existing.Show(); existing.SetText("already styled");
                existing.ClientSize = new Size(existing.Width + 42, existing.Height + 21);
                existing.Activate(); Application.DoEvents();
                var desired = existing.ClientSize;
                var editor = Field<RichTextBox>(existing, "richTextBox1");
                editor.SelectAll();
                Call(existing, "ChangeSize", 24);
                Call(existing, "ChangeInk", Color.DarkViolet);
                var rtf = editor.Rtf;
                using (var settings = new KimNotes.settings.ConfigForm())
                {
                    settings.Show();
                    Call(settings, "SwitchPage", 2);
                    var reuseSeg = Field<Control>(settings, "reuseSizeSegment");
                    reuseSeg.GetType().GetProperty("SelectedIndex", Flags).SetValue(reuseSeg, 1, null);
                    Call(Field<Control>(settings, "chkMarkBold"), "OnClick", EventArgs.Empty);
                    Call(Field<Control>(settings, "chkContinueStyle"), "OnClick", EventArgs.Empty);
                    Call(settings, "SetDraftFontSize", 18);
                    Call(settings, "ApplySaveDraftCore", true, false);
                    var style = Field<object>(existing, "style");
                    Check(!Field<bool>(existing, "continueStyle") && !Field<bool>(style, "MarkBold")
                        && Field<bool>(style, "ReuseSize"), "editing preferences reach an open note cleanly via hot-apply without restarting");
                    Check(editor.Rtf == rtf && existing.ClientSize == desired && Field<int>(existing, "bodySize") == 14,
                        "editing preferences leave the open document, body size and dimensions untouched");
                    settings.Dispose();
                }
                using (var fresh = new note())
                {
                    fresh.Show(); Application.DoEvents();
                    Check(Math.Abs(fresh.ClientSize.Width - desired.Width) <= 1 &&
                        Math.Abs(fresh.ClientSize.Height - desired.Height) <= 1 && Field<int>(fresh, "bodySize") == 18,
                        "enabling size reuse takes the current note, even if it was resized before opening settings");
                }
                existing.Close();
            }
        }
        finally { init.GetMethod("Restore", Flags).Invoke(null, new[] { before }); }
    }

    private static void TestSettings()
    {
        var init = App.GetType("KimNotes.utils.InitConfig");
        var before = (Dictionary<string, string>)init.GetMethod("Snapshot", Flags).Invoke(null, null);
        string Get(string key) => (string)init.GetMethod("GetConfigValue", Flags).Invoke(null, new object[] { key });
        try
        {
            var originalSize = Get("textSize");
            var originalOpacity = Get("windowOpacity");
            using (var settings = new KimNotes.settings.ConfigForm())
            {
                settings.Show(); Application.DoEvents();
                Picture(settings, "settings-general");
                Call(settings, "SwitchPage", 2);
                Application.DoEvents();
                var page = Field<Panel>(settings, "stylePage");
                var card = Field<Panel>(settings, "styleDefaultCard");
                var body = Field<Control>(settings, "bodyColors");
                var mark = Field<Control>(settings, "markColors");
                var preview = Field<Control>(settings, "stylePreview");
                var opacity = Field<Control>(settings, "bgOpacitySlider");
                Call(opacity, "OnKeyDown", new KeyEventArgs(Keys.Left));
                Check(Get("windowOpacity") == originalOpacity && settings.Opacity == 1, "opacity preview stays local to the settings sample");
                var initial = card.Controls.Cast<Control>().ToDictionary(c => c, c => c.Bounds);
                Call(settings, "SetDraftFontSize", 36);
                Call(body, "Choose", 4);
                Call(mark, "Choose", 3);
                bool markBoldChecked = (bool)Field<Control>(settings, "chkMarkBold").GetType().GetProperty("Checked", Flags).GetValue(Field<Control>(settings, "chkMarkBold"), null);
                Check(page.Visible && initial.All(pair => pair.Value == pair.Key.Bounds) && Get("textSize") == originalSize && markBoldChecked,
                    "the largest sample leaves controls and unsaved preferences unchanged");
                var customPreview = Field<Action<Color?>>(body, "Preview");
                customPreview(Color.Magenta);
                Check(Field<Color?>(preview, "BodyPreview") == Color.Magenta && Get("textSize") == originalSize,
                    "live color preview changes only the example");
                customPreview(null);
                Picture(settings, "settings-style-large");
                Call(settings, "SetDraftFontSize", 16);
                Call(opacity, "Apply", 95);
                Call(Field<Control>(settings, "chkMarkBold"), "OnClick", EventArgs.Empty);
                var reuseSeg = Field<Control>(settings, "reuseSizeSegment");
                reuseSeg.GetType().GetProperty("SelectedIndex", Flags).SetValue(reuseSeg, 1, null);
                Call(Field<Control>(settings, "chkContinueStyle"), "OnClick", EventArgs.Empty);
                var listBtns = ((Array)Field<object>(settings, "listStyleBtns")).Cast<Control>().ToArray();
                Call(listBtns[2], "OnClick", EventArgs.Empty);
                var swatches = ((Array)Field<object>(settings, "themeSwatches")).Cast<Control>().ToArray();
                var darkSwatch = swatches.Single(sw => ((NoteTheme)Field<object>(sw, "themeChoice")).Id == 9);
                Call(darkSwatch, "OnClick", EventArgs.Empty);
                Check(Field<Color>(body, "Value").ToArgb() == Color.FromArgb(0x99, 0xCF, 0xFF).ToArgb() &&
                    Field<Color>(mark, "Value").ToArgb() == Color.FromArgb(0x84, 0xEA, 0xB0).ToArgb(),
                    "switching to a dark preview updates the preset colors in both swatch rows");
                var resolve = App.GetType("KimNotes.utils.NoteStyle").GetMethod("Resolve", Flags);
                var custom = Color.FromArgb(0x05, 0x4F, 0xC2);
                Check(((Color)resolve.Invoke(null, new object[] { custom, 0, NoteTheme.All[9] })).ToArgb() == custom.ToArgb(),
                    "literal RGB matching a preset remains literal in a dark theme");
                page.ScrollControlIntoView(reuseSeg);
                Picture(settings, "settings-style-bottom");
                Call(settings, "ApplySaveDraftCore", true, false);
                Check(Get("windowOpacity") == "95" && Get("noteBackgroundOpacity") == "95" && Get("textSize") == "16"
                    && Get("theme") == "9" && Get("listStyle") == "2" &&
                    Get("textColor") == "#054FC2" && Get("markColor") == "#006E3A" && Get("markBold") == "False" &&
                    Get("textPreset") == "4" && Get("markPreset") == "3" &&
                    Get("reuseNoteSize") == "True" && Get("continueStyle") == "False", "saving applies all writing preferences together");
                settings.Dispose();
            }
            using (var settings = new KimNotes.settings.ConfigForm())
            {
                settings.Show();
                Picture(settings, "settings-dark");
                Call(settings, "SwitchPage", 2);
                Application.DoEvents();
                Picture(settings, "settings-dark-style");
                bool markBoldSaved = (bool)Field<Control>(settings, "chkMarkBold").GetType().GetProperty("Checked", Flags).GetValue(Field<Control>(settings, "chkMarkBold"), null);
                Check(Field<TextBox>(settings, "txtFontSize").Text == "16" && !markBoldSaved,
                    "the style panel reopens with saved settings");
                settings.Dispose();
            }
            using (var a = new note())
            {
                a.Show(); Application.DoEvents();
                Check(Field<int>(a, "bodySize") == 16 && !Field<bool>(a, "continueStyle") &&
                    Field<NoteTheme>(a, "currentTheme").Id == 9, "default style reaches new notes");
                Check(((Color)a.GetType().GetProperty("DefaultInk", Flags).GetValue(a)).ToArgb() ==
                    Color.FromArgb(0x99, 0xCF, 0xFF).ToArgb(), "a new dark note uses the same blue as the settings preview");
                Check(Math.Abs(a.Opacity - .95) < .01, "new notes use the selected opacity");
                TestOpacity(a);
                Call(a, "OnResizeBegin", EventArgs.Empty);
                a.ClientSize = new Size(a.ClientSize.Width + 48, a.ClientSize.Height + 60);
                Call(a, "OnResizeEnd", EventArgs.Empty);
                var desired = a.ClientSize;
                using (var b = new note())
                {
                    b.Show(); Application.DoEvents();
                    Check(Math.Abs(b.ClientSize.Width - desired.Width) <= 1 && Math.Abs(b.ClientSize.Height - desired.Height) <= 1,
                        "a new note inherits the most recent manual size at the current DPI");
                    Call(b, "OnResizeBegin", EventArgs.Empty);
                    b.ClientSize = new Size(desired.Width + 31, desired.Height);
                    Call(b, "OnResizeEnd", EventArgs.Empty);
                    desired = b.ClientSize;
                    b.Close();
                }
                init.GetMethod("InitSettings", Flags).Invoke(null, null);
                using (var next = new note())
                {
                    next.Show(); Application.DoEvents();
                    Check(Math.Abs(next.ClientSize.Width - desired.Width) <= 1 && Math.Abs(next.ClientSize.Height - desired.Height) <= 1,
                        "the newest size survives configuration reload");
                    next.Close();
                }
                a.Close();
            }
        }
        finally { init.GetMethod("Restore", Flags).Invoke(null, new object[] { before }); }
    }

    private static void TestMarkRecovery()
    {
        string file;
        bool Has(RichTextBox editor, int index, Color color, bool bold)
        {
            editor.Select(index, 1);
            using (var font = editor.SelectionFont)
                return font != null && font.Bold == bold && editor.SelectionColor.ToArgb() == color.ToArgb();
        }
        void Toggle(note n, RichTextBox box, int start, int length)
        {
            box.Select(start, length);
            Call(n, "MarkSelection");
        }
        using (var n = new note())
        {
            n.Show(); n.SetText("ABCDE\nFG");
            var box = Field<RichTextBox>(n, "richTextBox1");
            var style = Field<object>(n, "style");
            style.GetType().GetField("MarkColor", Flags).SetValue(style, Color.Firebrick);
            style.GetType().GetField("MarkBold", Flags).SetValue(style, true);
            box.Select(0, 2); box.SelectionColor = Color.DarkBlue;
            using (var bold = new Font(box.Font, FontStyle.Bold)) box.SelectionFont = bold;
            box.Select(2, 6); box.SelectionColor = Color.DarkGreen;
            using (var regular = new Font(box.Font, FontStyle.Regular)) box.SelectionFont = regular;
            Toggle(n, box, 0, 4);
            Toggle(n, box, 2, 6);
            Check(Has(box, 0, Color.Firebrick, true) && Has(box, 6, Color.Firebrick, true),
                "overlapping marks extend across differently colored paragraphs");
            Toggle(n, box, 0, 8);
            Check(Has(box, 0, Color.DarkBlue, true) && Has(box, 2, Color.DarkGreen, false)
                && Has(box, 7, Color.DarkGreen, false), "removing overlapping marks restores each original color and bold run");
            box.Undo();
            Check(Has(box, 0, Color.Firebrick, true) && Has(box, 7, Color.Firebrick, true),
                "one undo restores the complete multi-run mark");
            Toggle(n, box, 1, 3);
            Check(Has(box, 0, Color.Firebrick, true) && Has(box, 1, Color.DarkBlue, true)
                && Has(box, 2, Color.DarkGreen, false) && Has(box, 4, Color.Firebrick, true),
                "undo keeps mark origins, and removing part leaves both sides intact");
            box.Select(0, 0); box.SelectedText = "prefix ";
            Check((bool)Call(n, "SaveCurrentNoteSafe"), "a marked note is saved normally after a prefix is inserted");
            file = (string)n.GetType().GetProperty("FilePath", Flags).GetValue(n);
            Check(File.ReadAllText(file + ".meta.json").Contains("Marks")
                && !File.ReadAllText(file + ".meta.json").Contains("prefix"), "mark offsets persist without a copy of the text");
            n.Close();
        }
        using (var restored = new note(Path.GetFileName(file)))
        {
            restored.Show(); Application.DoEvents();
            var box = Field<RichTextBox>(restored, "richTextBox1");
            Toggle(restored, box, 7, 1);
            Toggle(restored, box, 11, 4);
            Check(Has(box, 7, Color.DarkBlue, true) && Has(box, 11, Color.DarkGreen, false)
                && Has(box, 14, Color.DarkGreen, false), "mark recovery follows earlier text edits and survives closing and reopening");
            restored.Close();
        }
    }

    private static void TestRichText()
    {
        using (var n = new note())
        {
            n.Show(); Application.DoEvents();
            var box = Field<RichTextBox>(n, "richTextBox1");
            n.SetText("Small Large");
            box.Select(6, 5);
            Call(n, "ChangeSize", 28);
            Call(n, "ChangeInk", Color.DarkRed);
            Key(box, Keys.Control | Keys.B);
            box.Select(6, 1);
            using (var f = box.SelectionFont)
                Check(Math.Abs(f.SizeInPoints - 21) < .15 && f.Bold && box.SelectionColor.ToArgb() == Color.DarkRed.ToArgb(),
                    "mixed text accepts logical 28px, color and bold without replacing adjacent runs");
            box.Select(0, 1);
            using (var f = box.SelectionFont) Check(!f.Bold && f.SizeInPoints < 20, "unselected text retains original body size");
            var previousTheme = Field<NoteTheme>(n, "currentTheme");
            var initialColor = box.SelectionColor;
            box.Select(0, 11);
            Call(n,"PreviewInk", (Color?)Color.Crimson);
            Check(box.SelectionColor.ToArgb() == Color.Crimson.ToArgb(), "clicking a custom color immediately previews the complete range");
            Call(n,"PreviewInk", new object[] { null });
            box.Select(0, 1);
            Check(box.SelectionColor.ToArgb() == initialColor.ToArgb(), "canceling restores the original body color");
            n.ApplyTheme(NoteTheme.All[9]);
            Check(box.SelectionColor.ToArgb() == NoteTheme.All[9].Text.ToArgb(),
                "changing the theme updates automatic ink for contrast");
            box.Select(6, 1);
            Check(box.SelectionColor.ToArgb() == Color.DarkRed.ToArgb(),
                "switching to a dark theme never overwrites explicitly colored runs");
            n.ApplyTheme(previousTheme);
            box.Select(6, 5);
            Call(n, "ShowFormatting");
            Application.DoEvents();
            var panel = Field<Form>(n, "formats");
            Check(panel.Visible && panel.TopMost == n.TopMost && panel.Owner == n && Field<Label>(panel, "sizeLabel").Text == "28",
                "format palette is an owned tool that stays open and reads the selected size");
            n.Activate(); Application.DoEvents();
            Check(panel.Visible && box.SelectionLength == 5, "activation changes preserve both the style palette and original selection");
            using (var b = new Bitmap(panel.Width, panel.Height))
            { panel.DrawToBitmap(b, panel.ClientRectangle); b.Save(Path.Combine(root, "format.png")); }
            var work = Screen.FromControl(n).WorkingArea;
            n.Location = new Point(work.Left + 24, work.Top + 18);
            Application.DoEvents();
            if (work.Width > n.Width + panel.Width + 60)
            {
                Check(panel.Left > n.Right && panel.Top == n.Top, "the palette follows its owner to the right");
                n.Left = work.Right - n.Width - 4;
                Application.DoEvents();
                Check(panel.Right < n.Left && work.Contains(panel.Bounds), "the palette moves to the left at the screen edge");
                Call(panel, "OnResizeBegin", EventArgs.Empty);
                panel.Location = new Point(work.Left + 60, work.Top + 48);
                Call(panel, "OnResizeEnd", EventArgs.Empty);
                n.Left -= 25;
                Application.DoEvents();
                Check(panel.Left == work.Left + 35 && panel.Top == work.Top + 48,
                    "a dragged palette keeps its own offset on the next note move");
            }
            n.Hide(); Application.DoEvents();
            Check(!panel.Visible, "a hidden note never strands a topmost format palette");
            n.Show(); Application.DoEvents();
            Check(panel.Visible && box.SelectionLength == 5, "showing the note restores the same palette without losing the selection");
            panel.Close();
            n.Left -= 10;
            Application.DoEvents();
            Check(panel.IsDisposed && Field<Form>(n,"formats")==null, "closing the palette detaches owner callbacks");
            Call(n,"SaveCurrentNoteSafe");
            string file = (string)n.GetType().GetProperty("FilePath", Flags).GetValue(n);
            var init = App.GetType("KimNotes.utils.InitConfig");
            var set = init.GetMethod("SetConfigValue", Flags);
            var get = init.GetMethod("GetConfigValue", Flags);
            var prevTextSize = (string)get.Invoke(null, new object[] { "textSize" });
            var prevEditorFontSize = (string)get.Invoke(null, new object[] { "editorFontSize" });
            set.Invoke(null, new object[] { "textSize", "32" });
            set.Invoke(null, new object[] { "editorFontSize", "32" });
            try
            {
                using (var reopened = new note(Path.GetFileName(file)))
                using (var fresh = new note())
                {
                    reopened.Show(); fresh.Show(); Application.DoEvents();
                    var old = Field<RichTextBox>(reopened, "richTextBox1");
                    old.Select(6, 1);
                    using (var f = old.SelectionFont) Check(f.Bold && Math.Abs(f.SizeInPoints - 21) < .2 &&
                        old.SelectionColor.ToArgb() == Color.DarkRed.ToArgb(), "new defaults do not rewrite styled text in saved notes");
                    var freshBox = Field<RichTextBox>(fresh, "richTextBox1");
                    freshBox.SelectedText = "new";
                    freshBox.Select(0, 3);
                    using (var f = freshBox.SelectionFont) Check(Math.Abs(f.SizeInPoints - 24) < .2, "the new default applies to the next empty note");
                }
            }
            finally
            {
                set.Invoke(null, new object[] { "textSize", prevTextSize ?? "14" });
                set.Invoke(null, new object[] { "editorFontSize", prevEditorFontSize ?? "14" });
            }
            string[] markers = {"•","1.","一、","(1)","☐"};
            for (int i = 0; i < markers.Length; i++)
            {
                n.SetText("first\nsecond");
                box.SelectAll();
                Call(n, "ToggleList", i);
                Check(box.Text.StartsWith(markers[i] + "\tfirst") && (int)Call(n, "CurrentList") == i,
                    "consistent marker and tab spacing for style " + i);
                Call(n, "ToggleList", i);
                Check(box.Text == "first\nsecond", "toggling a style off retains both paragraphs " + i);
            }
            n.SetText("first");
            box.Select(box.TextLength, 0);
            Call(n,"ToggleList", 2);
            Check(Key(box,Keys.Enter) && box.Text == "一、\tfirst\n二、\t", "Enter continues a Chinese list");
            Check(Key(box,Keys.Enter) && box.Text == "一、\tfirst\n", "Enter on a blank list paragraph ends the list");
            n.SetText("not a number");
            box.Select(box.TextLength, 0); Call(n,"ToggleList", 1);
            n.GetType().GetField("continueStyle",Flags).SetValue(n,false);
            Key(box,Keys.Enter);
            Check(box.Text.EndsWith("\n"), "a disabled continuation switch ends the list and resets text style");
            var adjacent = typeof(note).GetMethod("AdjacentTo",Flags);
            var side = (Rectangle)adjacent.Invoke(null,new object[]{new Rectangle(-340,100,320,340),new Size(246,273),new Rectangle(-1920,0,1920,1040),6});
            Check(side.Right == -346 && side.Top == 100,"palette switches to the left on a negative-coordinate monitor");
        }
    }

    private static void TestStream()
    {
        var type = App.GetType("KimNotes.utils.RtfPreview");
        var encoding = System.Text.Encoding.GetEncoding(28591);
        string before = @"{\rtf1\ansi C:\\pict\\bin\\Debug é \{" + new string('x',32730);
        string input = before + @"{\*\shppict{\pict\bin4 }}\\ " + new string('f',1024*1024) + "}}tail}";
        using (var stream = new MemoryStream(encoding.GetBytes(input)))
        using (var output = new MemoryStream())
        {
            var filter = Activator.CreateInstance(type, Flags, null, new object[]{stream}, null);
            Call(filter,"CopyTo",output);
            string result = encoding.GetString(output.ToArray());
            Check(result == before + @"{\uc1 [\u22270?\u29255?]}tail}", "streaming preview skips nested binary pictures and retains ANSI paths across block boundaries");
        }
    }

    private static void TestBackgroundHistory()
    {
        var archive = App.GetType("KimNotes.utils.ScreenshotArchive");
        object Archive(string method, params object[] args) => archive.GetMethod(method, Flags).Invoke(null, args);
        object Pin(string method, params object[] args) => typeof(ScreenshotHelper).GetMethod(method, Flags).Invoke(null, args);
        var before = (string[])Archive("List", false);
        for (int step=0; step<3; step++)
        {
            var bitmap = new Bitmap(991, 641);
            using (var g = Graphics.FromImage(bitmap)) g.Clear(Color.Teal);
            using (var pin = (Form)Pin("CreateScreenshotForm", bitmap, new Rectangle(41,73,bitmap.Width,bitmap.Height)))
            {
                pin.Tag.GetType().GetProperty("Incognito").SetValue(pin.Tag,false);
                pin.Show();
                Application.DoEvents();
                string id = (string)pin.Tag.GetType().GetProperty("HistoryId").GetValue(pin.Tag);
                var task = Field<System.Threading.Tasks.Task<bool>>(pin.Tag, "PendingHistory");
                Check(task != null && ((string[])Archive("List",false)).Contains(id),
                    "a large pin is immediately listed during background encoding");
                bitmap.SetPixel(22, 40, Color.HotPink);
                if (step == 0)
                {
                    Pin("DestroyScreenshot",pin);
                    Check(pin.IsDisposed && task.IsCompleted && !File.Exists(Path.Combine(root, "screenshot-history", id)),
                        "destroy waits for a pending snapshot and prevents a late write from restoring it");
                }
                else
                {
                    if (step == 2) pin.Tag.GetType().GetProperty("HistoryDirty").SetValue(pin.Tag,true);
                    pin.Close();
                    using (var history = (Bitmap)Archive("Load", id, false))
                        Check(task.IsCompleted && history.GetPixel(22, 40).ToArgb() ==
                            (step == 2 ? Color.HotPink : Color.Teal).ToArgb(),
                            step == 1 ? "a background copy is independent of a changed original"
                                : "a subsequent edit wins over a pending history snapshot");
                    Archive("Delete", id, false);
                }
            }
        }
        Check(before.SequenceEqual((string[])Archive("List",false)), "no hidden or late pin survives deletion");
    }

    private static void TestPrivateEncoder()
    {
        var archive = App.GetType("KimNotes.utils.ScreenshotArchive");
        object Archive(string method, params object[] args) => archive.GetMethod(method, Flags).Invoke(null, args);
        var history = (System.Collections.IDictionary)archive.GetField("temporary", Flags).GetValue(null);
        var initial = (string[])Archive("List", false);
        var ids = new List<string>();
        try
        {
            using (var original = new Bitmap(961, 540))
            {
                // Keep the encoder out until all pending-entry paths were exercised.
                lock (history)
                {
                    using (var g = Graphics.FromImage(original)) g.Clear(Color.DarkOrange);
                    for (int i = 0; i < 3; i++)
                        ids.Add((string)Archive("SavePrivatePin", original, null));
                    original.SetPixel(950, 501, Color.MidnightBlue);
                    using (var opened = (Bitmap)Archive("Load", ids[0], true))
                        Check(opened.GetPixel(950, 501).ToArgb() == Color.DarkOrange.ToArgb(),
                            "a staged private snapshot opens independently of the source before compression");
                    Archive("SavePrivatePin", original, ids[0]);
                    var held = history[ids[1]];
                    Call(held, "Retain");
                    try
                    {
                        Archive("Delete", ids[1], true);
                        using (var opened = (Bitmap)Call(held, "Open"))
                            Check(opened.GetPixel(950, 501).ToArgb() == Color.DarkOrange.ToArgb(),
                                "deleting private history does not invalidate a reader that already owns the frame");
                    }
                    finally { Call(held, "Release"); }
                    Check((long)held.GetType().GetProperty("StoredBytes", Flags).GetValue(held) == 0,
                        "the last reader immediately frees deleted private pixel pages");
                    Check(((string[])Archive("List", true)).SequenceEqual(new[] { ids[2], ids[0] }),
                        "private history can edit and delete pending pins without blocking the viewer");
                }
            }
            var active = archive.GetField("compressing", Flags);
            Check(System.Threading.SpinWait.SpinUntil(() =>
            {
                lock (history) return !(bool)active.GetValue(null);
            }, 8000), "the private encoder drains and exits");
            using (var replacement = (Bitmap)Archive("Load", ids[0], true))
            using (var missing = (Bitmap)Archive("Load", ids[1], true))
            using (var other = (Bitmap)Archive("Load", ids[2], true))
                Check(missing == null && replacement.GetPixel(950,501).ToArgb() == Color.MidnightBlue.ToArgb()
                    && other.GetPixel(950,501).ToArgb() == Color.DarkOrange.ToArgb(),
                    "no destroyed or superseded private snapshot resurfaces when the encoder finishes");
            Check(initial.SequenceEqual((string[])Archive("List", false)),
                "staged history does not create on-disk screenshots");
        }
        finally { foreach (string id in ids) Archive("Delete", id, true); }
    }

    private static void TestTemporaryHistory()
    {
        var archive = App.GetType("KimNotes.utils.ScreenshotArchive");
        object Archive(string method, params object[] args) => archive.GetMethod(method, Flags).Invoke(null, args);
        var history = (System.Collections.IDictionary)archive.GetField("temporary", Flags).GetValue(null);
        var initial = (string[])Archive("List", false);
        var ids = new List<string>();
        try
        {
            using (var original = new Bitmap(1921, 1080))
            {
                using (var g = Graphics.FromImage(original)) g.Clear(Color.AliceBlue);
                original.SetPixel(35, 39, Color.FromArgb(128, 0, 64, 128));
                original.SetPixel(1920, 1079, Color.Crimson);
                string id = (string)Archive("Save", original, true, null);
                ids.Add(id);
                original.SetPixel(1920, 1079, Color.Gold);
                using (var copy = (Bitmap)Archive("Load", id, true))
                {
                    Check(copy.GetPixel(1920, 1079).ToArgb() == Color.Crimson.ToArgb() &&
                        copy.GetPixel(35, 39).ToArgb() == original.GetPixel(35, 39).ToArgb(),
                        "compressed history preserves alpha, edges and odd strides independently of the viewer");
                    copy.SetPixel(1920, 1079, Color.Black);
                }
                using (var restored = (Bitmap)Archive("Load", id, true))
                    Check(restored.GetPixel(1920, 1079).ToArgb() == Color.Crimson.ToArgb(), "history can be opened repeatedly");
                long bytes = (long)history[id].GetType().GetProperty("StoredBytes", Flags).GetValue(history[id]);
                Check(bytes < 1024 * 1024, "a mostly solid 1921x1080 incognito pin needs no full-size bitmap, stored bytes=" + bytes);
                Archive("Save", original, true, id);
                using (var copy = (Bitmap)Archive("Load", id, true))
                    Check(copy.GetPixel(1920, 1079).ToArgb() == Color.Gold.ToArgb(), "updating a pin replaces that history entry");
            }
            using (var tiny = new Bitmap(7, 12))
                for (int i = 0; i < 20; i++) ids.Add((string)Archive("Save", tiny, true, null));
            var latest = (string[])Archive("List", true);
            Check(latest.Length == 20 && !latest.Contains(ids[0]) && latest.Contains(ids.Last()),
                "incognito history evicts old entries and retains the newest");
            Check(initial.SequenceEqual((string[])Archive("List", false)), "incognito history writes no files");
        }
        finally { foreach (var id in ids) Archive("Delete", id, true); }
    }

    private static void TestImages()
    {
        using (var n = new note())
        using (var b = new Bitmap(961, 540))
        {
            using (var g = Graphics.FromImage(b)) g.Clear(Color.Green);
            n.Show();
            var box = Field<RichTextBox>(n, "richTextBox1");
            for (int i = 0; i < 5; i++)
            {
                box.Select(0,0); n.InsertImage(b);
                box.Select(0,1);
                box.SelectedText = "";
            }
            Check(box.TextLength == 0 && box.CanUndo, "a burst of large pictures leaves the last deletion undoable");
            box.Undo(); Application.DoEvents();
            Check(box.TextLength == 1, "undo restores the last embedded picture");
            box.Select(0,1);
            var message = Message.Create(box.Handle,0x0100,(IntPtr)Keys.X,IntPtr.Zero);
            Check((bool)Call(box,"ProcessCmdKey",message,Keys.Control|Keys.X) && box.TextLength==0 && Clipboard.ContainsImage(),
                "Ctrl+X copies original pixels before removing the picture");
            box.Undo();
            Check(box.TextLength == 1, "cutting a picture is undoable");
            var ni = App.GetType("KimNotes.utils.NoteImages");
            object ImageCall(string method, params object[] args) => ni.GetMethod(method, Flags).Invoke(null, args);
            box.Select(1, 0);
            box.SelectedText = " A ";
            n.InsertImage(b);
            int lastImage = box.TextLength - 1;
            bool changed = true;
            for (int i = 0; i < 10; i++)
                changed &= (bool)ImageCall("ResizeTo", box, lastImage, new Size(270 + i * 6, 160 + i * 3));
            Check(changed && box.Text.Contains(" A ") && box.CanUndo, "a burst of resizes leaves text and native undo intact");
            box.Undo(); box.Redo(); box.Select(1, 3);
            using (var copy = (Bitmap)ImageCall("ReadPicture", box, lastImage))
                Check(copy.Size == b.Size && copy.GetPixel(960, 539).ToArgb() == Color.Green.ToArgb() &&
                    box.SelectionStart == 1 && box.SelectionLength == 3, "reading a resized picture leaves the current text selection alone");
            Check(!(bool)ImageCall("ResizeTo", box, 2, new Size(20, 16)), "resizing never replaces a neighboring text character");
        }
    }

    private static void TestQuietNote()
    {
        using (var n = new note())
        {
            n.Show();
            Application.DoEvents();
            var timer = Field<Timer>(n, "autoSaveTimer");
            n.SetText("save once");
            Check(timer.Enabled, "an edit schedules a save");
            Call(n, "AutoSaveTick", DateTime.UtcNow.AddSeconds(3));
            Call(n, "AutoSaveTick", DateTime.UtcNow.AddSeconds(10));
            Check(!timer.Enabled, "clean notes stop save polling after the saved indicator clears");
            string path = (string)n.GetType().GetProperty("FilePath", Flags).GetValue(n);
            File.WriteAllText(path + ".bak", @"{\rtf1\ansi older}");
            bool busy = false;
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                try { Call(n, "LoadRtfWithBackup", path); }
                catch (TargetInvocationException error) { busy = error.InnerException is IOException; }
            }
            Check(busy && File.ReadAllText(path).Contains("save once"), "locked RTF never reverts to the backup");
        }
    }

    private static void TestWpfAlignments()
    {
        // 1. ThemeArt artwork themes & DesktopPalette contrast tokens
        var artThemeIds = new[] { 4, 5, 6 };
        var artMethod = App.GetType("KimNotes.utils.ThemeArt").GetMethod("GetSurfaceBitmap", Flags);
        var swatchMethod = App.GetType("KimNotes.utils.ThemeArt").GetMethod("GetSwatchBitmap", Flags);
        foreach (int id in artThemeIds)
        {
            var t = NoteTheme.All[id];
            bool isArt = (bool)typeof(NoteTheme).GetField("IsArtwork", Flags).GetValue(t);
            Check(isArt && artMethod.Invoke(null, new object[] { t }) != null
                && swatchMethod.Invoke(null, new object[] { t }) != null,
                "artwork theme " + t.Name + " loads surface and swatch wallpaper cleanly");
        }

        // 2. NoteCollapse (33 DIP strip) & NoteSearchBar
        using (var n = new note())
        {
            n.Show();
            n.SetText("alpha beta alpha\ngamma alpha");
            Application.DoEvents();
            int expandedH = n.Height;
            Call(n, "SetCollapsed", true, false);
            Application.DoEvents();
            int expectedCollapsed = (int)Math.Round(33 * n.DeviceDpi / 96f);
            var isSearchOpenProp = typeof(note).GetProperty("IsSearchOpen", Flags);
            Check(Field<bool>(n, "isCollapsed") && Math.Abs(n.Height - expectedCollapsed) <= 2,
                "collapsed note reduces to a compact 33-DIP bar");
            Call(n, "SetCollapsed", false, false);
            Application.DoEvents();
            Check(!Field<bool>(n, "isCollapsed") && n.Height == expandedH, "expanding collapsed note restores previous height");

            Call(n, "OpenSearch");
            Application.DoEvents();
            Call(n, "SetSearchText", "alpha");
            Call(n, "StepSearch", 1);
            Check((bool)isSearchOpenProp.GetValue(n, null) && Field<RichTextBox>(n, "richTextBox1").SelectionLength == 5,
                "Ctrl+F search bar highlights matching text inside note");
            Call(n, "CloseSearch", false);
            Check(!(bool)isSearchOpenProp.GetValue(n, null), "closing search bar hides search strip cleanly");
            n.Close();
        }

        // 3. CaptureAnnotationPalette per-tool memory
        var palType = App.GetType("KimNotes.utils.CaptureAnnotationPalette");
        var toolEnum = App.GetType("KimNotes.utils.CaptureAnnotationTool");
        var rectTool = Enum.Parse(toolEnum, "Rect");
        var penTool = Enum.Parse(toolEnum, "Pen");
        palType.GetMethod("SetTextSize", Flags).Invoke(null, new object[] { 22 });
        Check((int)palType.GetMethod("CurrentTextSize", Flags).Invoke(null, null) == 22
            && !((Color)palType.GetMethod("CurrentColor", Flags).Invoke(null, new object[] { rectTool })).IsEmpty
            && (float)palType.GetMethod("CurrentWidth", Flags).Invoke(null, new object[] { penTool }) > 0f,
            "CaptureAnnotationPalette preserves per-tool color, width and text size");

        // 4. Offline OcrResultWindow
        using (var ocr = (Form)Activator.CreateInstance(App.GetType("KimNotes.utils.OcrResultWindow"), Flags, null, new object[] { "离线识别文本\r\n第二行" }, null))
        {
            ocr.Show();
            Application.DoEvents();
            var btns = ocr.Controls.OfType<Button>().ToArray();
            Check(btns.Select(b => b.Text).Any(t => t == "复制")
                && btns.Select(b => b.Text).Any(t => t == "追加到便签")
                && btns.Select(b => b.Text).Any(t => t == "新建便签")
                && !btns.Any(b => b.Text.Contains("翻译")),
                "offline OCR result window exposes copy/append/new-note actions without translation");
            ocr.Close();
        }
    }
}
