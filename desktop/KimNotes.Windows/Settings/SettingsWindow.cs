using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using KimNotes.utils;
using KimNotes.Windows.Notes;
using KimNotes.Windows.Presentation;
using Forms = System.Windows.Forms;

namespace KimNotes.Windows.Settings
{
    internal sealed partial class SettingsWindow : FeatureWindow
    {
        private const string ReminderMode = "remindMode";
        private const string ListStyle = InitConfig.EditorListStyleKey;
        private const string EmphasisColor = InitConfig.EditorEmphasisColorKey;
        private const string NotesPath = "notesPath";
        private const string TodosPath = InitConfig.TodoDirectoryKey;
        private const string ImagesPath = "imagesPath";
        private static readonly string[] HotkeyNames = { "快速截屏", "唤回贴图", "唤起便签", "上一张贴图", "下一张贴图", "显隐便签", "鼠标穿透" };
        private static readonly string[] HotkeyKeys = { "shortcutKey", "recallKey", InitConfig.LatestNoteHotkeyKey, "previousImageKey", "nextImageKey", InitConfig.BossKeyHotkeyKey, InitConfig.ClickThroughHotkeyKey };
        private static readonly string[] ToggleKeys =
            { "checkBox1", "showInTaskbar", "checkBox3", InitConfig.NoteEdgeDockKey, InitConfig.TodoEdgeDockKey };
        private static readonly string[] ToggleLabels = { "开机启动", "显示任务栏图标", "无痕模式", "便签贴边", "待办贴边" };
        private static readonly string[] ToggleDescriptions =
        {
            "登录 Windows 后自动启动", "在任务栏显示应用窗口", "仅临时保留内容，暂停同步",
            "将便签拖到屏幕边缘时收起", "将待办拖到屏幕边缘时收起"
        };
        private const int PrivacyToggleIndex = 2;
        private static readonly string[] EditablePages = { "general", "keys", "format", "paths" };
        private static readonly Dictionary<string, string[]> Fields = new Dictionary<string, string[]>
        {
            ["general"] = ToggleKeys.Concat(new[]
            {
                ReminderMode, InitConfig.ReminderPopupKey,
                InitConfig.TodoDefaultReminderKey, InitConfig.TodoDefaultPriorityKey
            }).ToArray(),
            ["format"] = new[] { InitConfig.EditorFontSizeKey, InitConfig.EditorFontColorKey,
                InitConfig.NoteBackgroundOpacityKey, InitConfig.ReuseNoteSizeKey, ListStyle, EmphasisColor,
                InitConfig.EditorEmphasisBoldKey },
            ["keys"] = HotkeyKeys,
            ["paths"] = new[] { NotesPath, TodosPath, ImagesPath }
        };

        private readonly Func<Dictionary<string, string>, string> applySettings;
        private readonly Action<bool> captureHotkeys;
        private readonly CheckBox[] toggles = new CheckBox[ToggleKeys.Length];
        private readonly Button[] keyButtons = new Button[HotkeyKeys.Length];
        private readonly string[] keyValues = new string[HotkeyKeys.Length];
        private readonly TextBox notesPath = new TextBox();
        private readonly TextBox todosPath = new TextBox();
        private readonly TextBox imagesPath = new TextBox();
        private readonly Dictionary<string, string> pathErrors = new Dictionary<string, string>();
        private readonly Dictionary<string, (string Path, bool Migrate)> pathMigrationChoices =
            new Dictionary<string, (string, bool)>();
        private readonly DispatcherTimer statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        private Dictionary<string, string> saved;
        private readonly Dictionary<string, (Dictionary<string, string> Values, Dictionary<string, string> PathErrors, double FontPreviewSize)> beforeReset =
            new Dictionary<string, (Dictionary<string, string>, Dictionary<string, string>, double)>();
        private int capture = -1;
        private bool loading;
        private bool allowClose;
        private string activePage;
        private string feedback;
        private bool feedbackIsError;

        internal SettingsWindow(Func<Dictionary<string, string>, string> applySettings, CloudSync accountSync = null, Action<bool> captureHotkeys = null)
            : base("设置", 750, 530, radius: 12, titleHeight: 36)
        {
            this.applySettings = applySettings ?? throw new ArgumentNullException(nameof(applySettings));
            this.captureHotkeys = captureHotkeys;
            MinWidth = 680;
            MinHeight = 500;
            BuildLayout(accountSync);
            LoadDraft(Fields.Values.SelectMany(keys => keys).ToDictionary(key => key, InitConfig.GetConfigValue));
            saved = ReadDraft();
            SelectPage("general");
            PreviewKeyDown += HandleKey;
            Deactivated += (sender, args) => EndCapture();
            Closing += HandleClosing;
            Closed += (sender, args) =>
            {
                EndCapture();
                statusTimer.Stop();
                if (todoReminderMenu != null) todoReminderMenu.IsOpen = false;
                if (resetPrompt != null) resetPrompt.IsOpen = false;
                if (modalPrompt != null)
                {
                    settingsSurface.Children.Remove(modalPrompt);
                    modalPrompt = null;
                }
                pages.Clear();
                noticeRows.Clear();
                beforeReset.Clear();
                pathMigrationChoices.Clear();
                if (scroll != null) scroll.Content = null;
                if (pageActions != null) pageActions.Child = null;
                Resources.MergedDictionaries.Clear();
                Body.Content = null;
            };
            statusTimer.Tick += (sender, args) =>
            {
                statusTimer.Stop();
                feedback = null;
                RefreshDraft();
            };
        }

        private Dictionary<string, string> ReadDraft()
        {
            var values = new Dictionary<string, string>
            {
                [ReminderMode] = reminder.IsChecked == true ? "1" : "0",
                [InitConfig.ReminderPopupKey] = (reminderPopup.IsChecked == true || reminder.IsChecked != true).ToString(),
                [InitConfig.TodoDefaultReminderKey] = TodoDefaultReminderSetting(),
                [InitConfig.TodoDefaultPriorityKey] = ChoiceValue(todoDefaultPriority, InitConfig.DefaultTodoPriority),
                [InitConfig.EditorFontSizeKey] = FontSizeSetting(),
                [InitConfig.EditorFontColorKey] = ChoiceValue(bodyColors, "theme"),
                [InitConfig.NoteBackgroundOpacityKey] = backgroundOpacity.ToString(CultureInfo.InvariantCulture),
                [InitConfig.ReuseNoteSizeKey] = ChoiceValue(noteSizeMode, bool.FalseString),
                [ListStyle] = ChoiceValue(listStyle, "bullet"),
                [EmphasisColor] = ChoiceValue(colorStrip, "theme"),
                [InitConfig.EditorEmphasisBoldKey] = (markBold.IsChecked == true).ToString(),
                [NotesPath] = notesPath.Text.Trim(),
                [TodosPath] = todosPath.Text.Trim(),
                [ImagesPath] = imagesPath.Text.Trim()
            };
            for (int i = 0; i < toggles.Length; i++) values[ToggleKeys[i]] = (toggles[i].IsChecked == true).ToString();
            for (int i = 0; i < keyValues.Length; i++) values[HotkeyKeys[i]] = keyValues[i];
            return values;
        }

        internal void AcceptCurrentStorageLocations()
        {
            foreach (string field in Fields["paths"]) saved[field] = InitConfig.GetConfigValue(field);
            pathMigrationChoices.Clear();
            beforeReset.Remove("paths");
            LoadDraftValues(saved, "paths");
            RefreshDraft();
        }

        private void LoadDraft(IReadOnlyDictionary<string, string> values) => LoadDraftValues(values);

        private void LoadDraftValues(IReadOnlyDictionary<string, string> values, string page = null, double? fontPreviewSize = null)
        {
            string Value(string key) => values.TryGetValue(key, out var value) ? value : null;
            loading = true;
            try
            {
                if (page == null || page == "general")
                {
                    for (int i = 0; i < toggles.Length; i++)
                    {
                        string key = ToggleKeys[i];
                        string value = Value(key);
                        toggles[i].IsChecked = key == InitConfig.NoteEdgeDockKey || key == InitConfig.TodoEdgeDockKey
                            ? InitConfig.IsEdgeDockEnabled(value)
                            : bool.TryParse(value, out var enabled) && enabled;
                    }
                    reminder.IsChecked = Value(ReminderMode) == "1";
                    reminderPopup.IsChecked = InitConfig.UsesReminderPopup(Value(InitConfig.ReminderPopupKey), reminder.IsChecked == true);
                    LoadTodoDefaults(Value(InitConfig.TodoDefaultReminderKey), Value(InitConfig.TodoDefaultPriorityKey));
                }
                if (page == null || page == "format")
                {
                    var size = Value(InitConfig.EditorFontSizeKey);
                    LoadBodyFont(size, Value(InitConfig.EditorFontColorKey));
                    LoadBackgroundOpacity(Value(InitConfig.NoteBackgroundOpacityKey));
                    PickChoice(noteSizeMode,
                        bool.TryParse(Value(InitConfig.ReuseNoteSizeKey), out var reuseSize) && reuseSize
                            ? bool.TrueString
                            : bool.FalseString);
                    if (fontPreviewSize.HasValue && size?.StartsWith(NoteFormatting.CustomSizePrefix, StringComparison.Ordinal) == true)
                    {
                        bodySample.FontSize = fontPreviewSize.Value;
                        sizeInput.Text = size.Substring(NoteFormatting.CustomSizePrefix.Length);
                    }
                    PickChoice(listStyle, Value(ListStyle));
                    PickInk(colorStrip, Value(EmphasisColor));
                    markBold.IsChecked = !bool.TryParse(Value(InitConfig.EditorEmphasisBoldKey), out var bold) || bold ||
                        (page == null && NoteFormatting.NeedsBold(Value(InitConfig.EditorFontColorKey), Value(EmphasisColor)));
                    UpdateStylePreview();
                }
                if (page == null || page == "paths")
                {
                    notesPath.Text = Value(NotesPath) ?? "";
                    todosPath.Text = Value(TodosPath) ?? Storage.Root;
                    imagesPath.Text = Value(ImagesPath) ?? "";
                    pathErrors.Clear();
                }
                if (page == null || page == "keys")
                {
                    for (int i = 0; i < keyValues.Length; i++) keyValues[i] = Value(HotkeyKeys[i]) ?? "None";
                }
                EndCapture();
            }
            finally { loading = false; }
        }

        private string[] DirtyPages(Dictionary<string, string> current) => EditablePages
            .Where(page => Fields[page].Any(key => !string.Equals(current[key], saved[key], StringComparison.Ordinal))).ToArray();

        private Dictionary<string, string> DraftErrors()
        {
            var errors = new Dictionary<string, string>(pathErrors);
            if (todoReminderChoice == "custom" && !InitConfig.TryParseTodoReminderMinutes(todoCustomReminderInput.Text, out _))
                errors[InitConfig.TodoDefaultReminderKey] = TodoReminderHint;
            if (!NoteFormatting.TryBodySize(sizeInput.Text, out _)) errors[InitConfig.EditorFontSizeKey] = SizeHint;
            if (markBold.IsChecked != true && NoteFormatting.NeedsBold(ChoiceValue(bodyColors, "theme"), ChoiceValue(colorStrip, "theme")))
                errors[EmphasisColor] = "请选择不同的标注颜色或勾选加粗";
            var assigned = new Dictionary<(uint Mods, Forms.Keys Key), int>();
            for (int i = 0; i < keyValues.Length; i++)
            {
                if (!KimNotes.Windows.Runtime.GlobalHotkeys.TryParse(keyValues[i], out uint mods, out Forms.Keys key) ||
                    key == Forms.Keys.None)
                    continue;
                var binding = (mods, key);
                if (assigned.TryGetValue(binding, out int earlier))
                    errors[HotkeyKeys[i]] = "与「" + HotkeyNames[earlier] + "」重复";
                else assigned.Add(binding, i);
            }
            return errors;
        }

        private void DraftChanged(string path = null)
        {
            if (loading || saved == null) return;
            statusTimer.Stop();
            if (path != null) pathErrors.Remove(path);
            if (activePage != null) beforeReset.Remove(activePage);
            feedback = null;
            RefreshDraft();
        }

        private void RefreshDraft()
        {
            RefreshReminderChoices();
            var current = ReadDraft();
            var dirty = DirtyPages(current);
            var errors = DraftErrors();
            privacyHint.Text = saved[ToggleKeys[PrivacyToggleIndex]] == bool.TrueString
                ? "仅临时保留内容，同步已暂停" : ToggleDescriptions[PrivacyToggleIndex];
            AutomationProperties.SetHelpText(toggles[PrivacyToggleIndex], privacyHint.Text);
            foreach (var field in fieldNotes)
            {
                errors.TryGetValue(field.Key, out string error);
                field.Value.Text = error ?? "";
                field.Value.Visibility = error == null ? Visibility.Collapsed : Visibility.Visible;
            }
            foreach (var page in EditablePages)
            {
                int count = Fields[page].Count(errors.ContainsKey);
                UpdateBadge(page, count > 0 ? count.ToString() : null, count > 0);
            }
            saveButton.IsEnabled = dirty.Length > 0 && errors.Count == 0;
            bool hasReset = activePage != null && beforeReset.ContainsKey(activePage);
            status.Text = feedback ?? (activePage == "format" && errors.ContainsKey(InitConfig.EditorFontSizeKey) ? SizeHint :
                activePage == "format" && errors.TryGetValue(EmphasisColor, out var inkHint) ? inkHint :
                activePage == "general" && errors.TryGetValue(InitConfig.TodoDefaultReminderKey, out var reminderHint) ? reminderHint :
                errors.Count > 0 ? errors.Count + " 项需要处理" :
                hasReset ? "已恢复默认，保存后生效" : string.Empty);
            status.SetResourceReference(TextBlock.ForegroundProperty, (feedbackIsError && feedback != null) || errors.Count > 0
                ? DesktopCardTheme.Danger : DesktopCardTheme.SettingsMuted);
            undoButton.Visibility = hasReset ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BeginCapture(int index)
        {
            if (capture < 0) captureHotkeys?.Invoke(true);
            capture = index;
            UpdateKeycaps();
        }

        private void EndCapture()
        {
            if (capture >= 0)
            {
                capture = -1;
                captureHotkeys?.Invoke(false);
            }
            UpdateKeycaps();
        }

        private void HandleKey(object sender, KeyEventArgs args)
        {
            if (capture < 0)
            {
                if (args.Key == Key.Escape && DismissPrompt()) args.Handled = true;
                return;
            }
            args.Handled = true;
            var key = args.Key == Key.System ? args.SystemKey :
                args.Key == Key.ImeProcessed ? args.ImeProcessedKey : args.Key;
            if (key == Key.Escape) { EndCapture(); return; }
            if (key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftAlt || key == Key.RightAlt ||
                key == Key.LeftShift || key == Key.RightShift || key == Key.LWin || key == Key.RWin) return;
            int virtualKey = KeyInterop.VirtualKeyFromKey(key);
            if (virtualKey == 0 || virtualKey == (int)Forms.Keys.ProcessKey) return;
            ModifierKeys modifiers = Keyboard.Modifiers;
            if ((key == Key.Back || key == Key.Delete) &&
                (modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == ModifierKeys.None)
            {
                keyValues[capture] = "None";
            }
            else
            {
                var formKey = (Forms.Keys)virtualKey;
                bool multiModifier = (modifiers & ModifierKeys.Alt) != ModifierKeys.None ||
                    ((modifiers & ModifierKeys.Control) != ModifierKeys.None && (modifiers & ModifierKeys.Shift) != ModifierKeys.None);
                if (multiModifier)
                {
                    uint nativeMods = 0;
                    if ((modifiers & ModifierKeys.Control) != ModifierKeys.None) nativeMods |= KimNotes.Windows.Runtime.GlobalHotkeys.ModControl;
                    if ((modifiers & ModifierKeys.Alt) != ModifierKeys.None) nativeMods |= KimNotes.Windows.Runtime.GlobalHotkeys.ModAlt;
                    if ((modifiers & ModifierKeys.Shift) != ModifierKeys.None) nativeMods |= KimNotes.Windows.Runtime.GlobalHotkeys.ModShift;
                    keyValues[capture] = KimNotes.Windows.Runtime.GlobalHotkeys.Normalize(nativeMods, formKey);
                }
                else
                {
                    keyValues[capture] = formKey.ToString();
                }
            }
            EndCapture();
            DraftChanged();
        }

        private void StageDefaults()
        {
            var page = activePage;
            if (page == null || !Fields.TryGetValue(page, out var fields)) return;

            var previous = ReadDraft();
            var previousPathErrors = page == "paths" ? new Dictionary<string, string>(pathErrors) : null;
            double previousFontPreviewSize = bodySample.FontSize;
            LoadDraftValues(InitConfig.DefaultValues(), page);
            var current = ReadDraft();
            if (!beforeReset.ContainsKey(page) && fields.Any(key => current[key] != previous[key]))
                beforeReset.Add(page, (previous, previousPathErrors, previousFontPreviewSize));
            SetFeedback(null);
        }

        private void UndoDefaults()
        {
            var page = activePage;
            if (page == null || !beforeReset.TryGetValue(page, out var previous)) return;
            beforeReset.Remove(page);
            LoadDraftValues(previous.Values, page, previous.FontPreviewSize);
            if (previous.PathErrors != null)
            {
                foreach (var error in previous.PathErrors) pathErrors.Add(error.Key, error.Value);
            }
            SetFeedback(null);
        }

        private void SaveSettings(bool closeAfter = false)
        {
            EndCapture();
            var current = ReadDraft();
            pathErrors.Clear();
            foreach (string field in Fields["paths"])
            {
                if (TryDirectoryPath(current[field], out var folder)) current[field] = folder;
                else pathErrors[field] = "请选择有效的文件夹";
            }
            var errors = DraftErrors();
            if (errors.Count > 0)
            {
                SelectPage(EditablePages.First(page => Fields[page].Any(errors.ContainsKey)));
                SetFeedback(errors.Count + " 项有问题，未保存任何修改", isError: true);
                return;
            }
            var draft = ReadDraft();
            var dirty = DirtyPages(draft);
            if (dirty.Length > 0)
            {
                var changes = current.Where(pair => !string.Equals(draft[pair.Key], saved[pair.Key], StringComparison.Ordinal))
                    .ToDictionary(pair => pair.Key, pair => pair.Value);
                foreach (string field in Fields["paths"])
                {
                    if (!changes.TryGetValue(field, out var path)) continue;
                    if (SameDirectory(saved[field], path)) { changes.Remove(field); continue; }
                    if (!pathMigrationChoices.TryGetValue(field, out var choice) || !SameDirectory(choice.Path, path))
                    {
                        SelectPage("paths");
                        ShowPathMigrationPrompt(field, path, () => SaveSettings(closeAfter));
                        return;
                    }
                    string migrateKey = field switch
                    {
                        NotesPath => "migrateNotesPath",
                        TodosPath => "migrateTodosPath",
                        _ => "migrateImagesPath"
                    };
                    changes[migrateKey] = choice.Migrate.ToString();
                }
                string error = changes.Count == 0 ? null : applySettings(changes);
                if (!string.IsNullOrEmpty(error))
                {
                    SelectPage(dirty[0]);
                    SetFeedback(error, isError: true);
                    return;
                }
                LoadDraft(current);
                saved = ReadDraft();
                pathMigrationChoices.Clear();
            }
            beforeReset.Clear();
            if (closeAfter) { allowClose = true; Close(); return; }
            SetFeedback("已保存");
            statusTimer.Start();
        }

        private static bool TryDirectoryPath(string path, out string folder)
        {
            folder = null;
            try
            {
                if (!Path.IsPathRooted(path) || !Directory.Exists(Path.GetPathRoot(path)) || File.Exists(path)) return false;
                folder = Path.GetFullPath(Path.Combine(path, "."));
                return true;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException || error is NotSupportedException)
            {
                return false;
            }
        }

        private static bool SameDirectory(string current, string fullPath) =>
            string.Equals(current, fullPath, StringComparison.OrdinalIgnoreCase) ||
            (TryDirectoryPath(current, out var currentPath) && string.Equals(currentPath, fullPath, StringComparison.OrdinalIgnoreCase));

        private void SetFeedback(string message, bool isError = false)
        {
            statusTimer.Stop();
            feedback = message;
            feedbackIsError = isError;
            RefreshDraft();
        }

        private void HandleClosing(object sender, CancelEventArgs args)
        {
            EndCapture();
            if (allowClose || !IsVisible || Dispatcher.HasShutdownStarted) return;
            if (modalPrompt != null)
            {
                args.Cancel = true;
                DismissPrompt();
                return;
            }
            var dirty = DirtyPages(ReadDraft());
            if (dirty.Length == 0) return;
            args.Cancel = true;
            ShowClosePrompt(string.Join("、", dirty.Select(page => "「" + PageNames[page] + "」")) + "有未保存的修改。",
                () => { allowClose = true; Close(); }, () => SaveSettings(closeAfter: true));
        }
    }
}
