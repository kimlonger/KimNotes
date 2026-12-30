using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using KimNotes.utils;
using KimNotes.Windows.Presentation;
using KimNotes.Windows.Runtime;
using DrawingPoint = System.Drawing.Point;
using DrawingRect = System.Drawing.Rectangle;

namespace KimNotes.Windows.Notes
{
    internal partial class NoteWindow : ICloudNote
    {
        private NoteWorkspace workspace;
        private const int FirstDraftDelayMs = 150;
        private DispatcherTimer autoSave;
        private NoteEdgeTab edgeTab;
        private WindowTitleDrag titleDrag;
        private string path;
        private bool dirty;
        private bool saving;
        private bool replacingDocument;
        private bool discarding;
        private bool composing;
        private bool isClosed;
        private int themeId;
        private bool independentTheme;
        private int? independentOpacity;
        private bool opacityPendingSave;
        private DateTime? retryOpacityAfterUtc;
        private readonly DateTime createdAtUtc = DateTime.UtcNow;
        private DateTime saveAfterUtc;
        private DateTime saveDeadlineUtc;
        private DateTime retrySaveAfterUtc;
        private DateTime savedStatusUntilUtc;
        private bool chromeVisible = true;
        private bool toolsFit = true;
        private int chromeTransition;
        private bool? topmostBeforeClickThrough;
        private ClickThroughEarWindow clickThroughEar;
        private bool earResizing;

        public string FilePath => path;
        public bool IsImeComposing => composing;
        internal bool HasPendingEdits => dirty || composing || saving || replacingDocument;
        private bool IsMovingNote => titleDrag?.IsActive == true;
        internal int EffectiveBackgroundOpacity => independentOpacity ?? InitConfig.NoteBackgroundOpacity;
        internal bool HasIndependentOpacity => independentOpacity.HasValue;
        internal bool IsClickThrough { get; private set; }
        internal bool ShouldShowClickThroughEar => !isClosed && (EffectiveBackgroundOpacity < 100 || IsClickThrough);
        internal ClickThroughEarWindow ClickThroughEar => clickThroughEar;
        internal NoteTheme CurrentTheme => NoteTheme.All[NoteThemeBrushes.DisplayThemeId(themeId)];

        internal void Connect(NoteWorkspace owner, string filePath, string text)
        {
            workspace = owner;
            MoreButton.IsEnabled = TranslateButton.IsEnabled = CaptureButton.IsEnabled =
                TodoButton.IsEnabled = DesktopToolsButton.IsEnabled = true;
            ShowInTaskbar = InitConfig.ShowTaskbarIcons;
            path = filePath;
            if (path != null)
            {
                if (!File.Exists(path)) throw new FileNotFoundException("找不到这张便签。", path);
                var metadata = LoadSavedDocument();
                NotePlacement.Restore(this, metadata);
                Topmost = metadata.Pinned == true;
            }
            else
            {
                ApplyNoteTheme(NoteThemeBrushes.DisplayThemeId(NoteTheme.Current().Id));
                if (!string.IsNullOrWhiteSpace(text))
                {
                    Editor.Document.Blocks.Clear();
                    foreach (var line in SplitLines(text))
                        Editor.Document.Blocks.Add(new Paragraph(line.Length > 0 ? new Run(line) : null) { Margin = new Thickness(0) });
                    MarkEdited();
                }
            }

            Editor.TextChanged += (sender, args) => { if (!replacingDocument) MarkEdited(); };
            TextCompositionManager.AddPreviewTextInputStartHandler(Editor, (sender, args) => composing = true);
            TextCompositionManager.AddPreviewTextInputUpdateHandler(Editor, (sender, args) =>
            {
                // IMEs may cancel with a final empty update instead of committing text.
                var input = args.TextComposition;
                if (string.IsNullOrEmpty(input.CompositionText) && string.IsNullOrEmpty(input.SystemCompositionText) &&
                    string.IsNullOrEmpty(args.Text)) EndComposition();
                else composing = true;
            });
            TextCompositionManager.AddPreviewTextInputHandler(Editor, (sender, args) => EndComposition());
            Editor.LostKeyboardFocus += (sender, args) => EndComposition();
            DataObject.AddPastingHandler(Editor, PasteImage);
            ConnectMorePanel();
            ConnectToolsPopup();
            AddHandler(Hyperlink.RequestNavigateEvent, new System.Windows.Navigation.RequestNavigateEventHandler(OpenNoteLink));
            Closing += SaveBeforeClosing;
            Closed += (sender, args) =>
            {
                isClosed = true;
                replacingDocument = true;
                bool wasClickThrough = IsClickThrough;
                IsClickThrough = false;
                topmostBeforeClickThrough = null;
                if (wasClickThrough) workspace?.NotifyClickThroughChanged(this, false);
                FinishRollAnimation();
                CloseSearch();
                autoSave?.Stop();
                autoSave = null;
                CloseClickThroughEar();
                CloseEdgeTab();
                DismissImageResize();
                if (morePopup != null) morePopup.PopupAnimation = PopupAnimation.None;
                HideMorePanel();
                CloseToolsPopup();
                CloseFormatPanel();
                if (morePopup != null)
                {
                    morePopup.Child = null;
                    morePopup.PlacementTarget = null;
                    morePopup = null;
                }
                if (toolsPopup != null)
                {
                    toolsPopup.Child = null;
                    toolsPopup.PlacementTarget = null;
                    toolsPopup = null;
                }
                Editor.UndoLimit = 0;
                MemoryReclaimer.ImagesReleased(NoteBitmap.ReleaseDocumentImages(Editor.Document));
            };
            autoSave = new DispatcherTimer();
            autoSave.Tick += (sender, args) => CheckAutoSave(DateTime.UtcNow);
            ScheduleSave();
        }

        private void EndComposition()
        {
            if (!composing) return;
            composing = false;
            if (!dirty) return;
            saveAfterUtc = DateTime.UtcNow.AddMilliseconds(700);
            ScheduleSave();
        }

        private void ScheduleSave()
        {
            if (autoSave == null || isClosed) return;
            autoSave.Stop();
            DateTime due;
            if (dirty && !composing && !Storage.Incognito)
            {
                due = saveAfterUtc < saveDeadlineUtc ? saveAfterUtc : saveDeadlineUtc;
                if (due < retrySaveAfterUtc) due = retrySaveAfterUtc;
            }
            // A pending document save already includes the current opacity.
            else if (!dirty && retryOpacityAfterUtc.HasValue && !Storage.Incognito) due = retryOpacityAfterUtc.Value;
            else if (saveStatusText == "已保存") due = savedStatusUntilUtc;
            else return;

            double delay = (due - DateTime.UtcNow).TotalMilliseconds;
            if (IsMovingNote && delay <= 0) delay = 250;
            autoSave.Interval = TimeSpan.FromMilliseconds(Math.Max(1, Math.Min(15000, Math.Ceiling(delay))));
            autoSave.Start();
        }

        private void CheckAutoSave(DateTime now)
        {
            if (dirty && !composing && !IsMovingNote && !Storage.Incognito && now >= retrySaveAfterUtc &&
                (now >= saveAfterUtc || now >= saveDeadlineUtc))
            {
                SaveCurrentNoteSafe();
                return;
            }
            if (!dirty && now >= retryOpacityAfterUtc && !IsMovingNote) PersistOpacityMetadata();
            if (saveStatusText == "已保存" && now >= savedStatusUntilUtc) SetSaveStatus("");
            ScheduleSave();
        }

        private void MarkEdited()
        {
            DateTime now = DateTime.UtcNow;
            bool firstEdit = !dirty;
            if (firstEdit)
            {
                // Only the first draft is urgent. Later writes retain the normal
                // idle/deadline policy and the cloud scheduler still coalesces edits.
                bool firstDraft = path == null && !Storage.Incognito;
                saveDeadlineUtc = firstDraft ? now.AddMilliseconds(FirstDraftDelayMs) : now.AddSeconds(15);
                retrySaveAfterUtc = DateTime.MinValue;
            }
            dirty = true;
            SetSaveStatus(Storage.Incognito ? "仅本次保留" : "未保存");
            saveAfterUtc = now.AddSeconds(2);
            // A pending tick recalculates the idle deadline, even during continuous typing.
            if (firstEdit || autoSave?.IsEnabled == false) ScheduleSave();
        }

        private void OpacitySaved()
        {
            opacityPendingSave = false;
            retryOpacityAfterUtc = null;
            if (saveStatusText == "透明度未保存") SetSaveStatus("");
        }

        private void SaveWindowMetadata()
        {
            workspace.Repository.SaveMetadata(path, NotePlacement.CaptureState(this, themeId, independentOpacity));
            OpacitySaved();
        }

        private void SaveBeforeClosing(object sender, CancelEventArgs e)
        {
            if (discarding || Storage.Incognito) return;
            if (!SaveCurrentNoteSafe()) { e.Cancel = true; return; }
            try
            {
                if (path != null) SaveWindowMetadata();
            }
            catch (Exception error)
            {
                Program.LogError(error);
                if (path != null) SetSaveStatus("窗口位置未保存");
            }
        }

        public bool SaveCurrentNoteSafe()
        {
            if (workspace == null || Storage.Incognito || !dirty || saving) return true;
            if (composing) return false;
            string target = path;
            saving = true;
            try
            {
                string text = NoteDocumentRtf.PreviewText(Editor.Document);
                if (target == null && string.IsNullOrWhiteSpace(text) && !ContainsEmbeddedContent())
                {
                    dirty = false;
                    SetSaveStatus("");
                    return true;
                }
                var metadata = NotePlacement.CaptureState(this, themeId, independentOpacity);
                if (target == null)
                {
                    target = workspace.Repository.NewPath(createdAtUtc);
                    metadata.CreatedAtUtc = createdAtUtc;
                }
                workspace.Repository.Save(target, Editor.Document, text, metadata);
                path = target;
                OpacitySaved();
                independentTheme = true;
                dirty = false;
                savedStatusUntilUtc = DateTime.UtcNow.AddSeconds(4);
                SetSaveStatus("已保存");
                workspace.Remember();
                return true;
            }
            catch (Exception error)
            {
                if (File.Exists(target)) path = target;
                retrySaveAfterUtc = DateTime.UtcNow.AddSeconds(5);
                Program.LogError(error);
                SetSaveStatus("保存失败");
                return false;
            }
            finally
            {
                saving = false;
                ScheduleSave();
            }
        }

        private bool ContainsEmbeddedContent()
        {
            for (var cursor = Editor.Document.ContentStart; cursor != null; cursor = cursor.GetNextContextPosition(LogicalDirection.Forward))
                if (cursor.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.EmbeddedElement) return true;
            return false;
        }

        public void ReloadCloud()
        {
            if (workspace == null || path == null || !File.Exists(path)) return;
            LoadSavedDocument();
        }

        private NoteMetadata LoadSavedDocument()
        {
            var document = workspace.Repository.Load(path);
            var metadata = Storage.Metadata(path);
            replacingDocument = true;
            try
            {
                DismissImageResize();
                UseDocument(document);
                if (!opacityPendingSave)
                    independentOpacity = metadata.BackgroundOpacity.HasValue
                        ? InitConfig.ClampNoteBackgroundOpacity(metadata.BackgroundOpacity.Value) : (int?)null;
                ApplyNoteTheme(metadata.ThemeId);
                independentTheme = true;
                dirty = false;
                RefreshCollapsedCaption();
            }
            finally { replacingDocument = false; }
            return metadata;
        }

        public void DiscardAndClose()
        {
            discarding = true;
            Close();
        }

        internal void Relocate(string oldDirectory, string newDirectory)
        {
            if (path == null || !string.Equals(Path.GetDirectoryName(path), oldDirectory, StringComparison.OrdinalIgnoreCase) ||
                !CloudStore.CanShow(path)) return;
            string relocated = Path.Combine(newDirectory, Path.GetFileName(path));
            if (File.Exists(relocated)) path = relocated;
        }

        internal void UpdateDefaultTheme()
        {
            string configuredList = InitConfig.GetConfigValue(InitConfig.EditorListStyleKey);
            bool listDefaultChanged = appliedDefaultListStyle != configuredList;
            if (listDefaultChanged)
            {
                appliedDefaultListStyle = configuredList;
                recentListStyle = null;
            }
            if (!independentTheme)
            {
                ApplyNoteTheme(NoteThemeBrushes.DisplayThemeId(NoteTheme.Current().Id));
                if (listDefaultChanged) RefreshFormattingSelection();
            }
            else
            {
                ApplyBodyFormatting(NoteTheme.All[themeId]);
                ApplyBackgroundOpacity();
                NoteChecklist.RefreshAppearance(Editor);
                RefreshFormattingSelection();
            }
        }

        private void UseDocument(FlowDocument document)
        {
            var outgoing = Editor.Document;
            NoteBitmap.Prepare(document);
            SetBodySize(document.ReadLocalValue(FlowDocument.FontSizeProperty) is double saved
                ? saved : NoteFormatting.BodyFontSize(InitConfig.GetConfigValue(InitConfig.EditorFontSizeKey)));
            document.ClearValue(FlowDocument.FontSizeProperty);
            Editor.Document = document;
            if (outgoing != null && !ReferenceEquals(outgoing, document))
                MemoryReclaimer.ImagesReleased(NoteBitmap.ReleaseDocumentImages(outgoing));
            ApplyBodyInk(NoteTheme.All[themeId]);
            // Assigning Document lets RichTextBox reset PagePadding to (5,0,5,0). Keep the tight edge consistently.
            document.PagePadding = NoteEditor.DocumentPagePadding;
            RefreshSearchAfterDocumentSwap();
        }

        private void SetBodySize(double size)
        {
            Editor.FontSize = size;
            Resources["NoteLineHeight"] = NoteFormatting.BodyLineHeight(size);
        }

        private void ApplyBodyFormatting(NoteTheme theme)
        {
            if (path == null && !dirty && !replacingDocument &&
                (NoteFormatting.DocumentInk(Editor.Document) == null || Editor.Document.Blocks.Count == 0 ||
                 Editor.Document.Blocks.Count == 1 && Editor.Document.Blocks.FirstBlock is Paragraph line &&
                 (line.Inlines.Count == 0 || line.Inlines.Count == 1 && line.Inlines.FirstInline is Run run && run.Text.Length == 0)))
            {
                SetBodySize(NoteFormatting.BodyFontSize(InitConfig.GetConfigValue(InitConfig.EditorFontSizeKey)));
                NoteFormatting.SetDocumentInk(Editor.Document, InitConfig.GetConfigValue(InitConfig.EditorFontColorKey));
            }
            Resources["NoteBulletGlyphSize"] = Editor.FontSize + 2;
            Resources["NoteBulletIndent"] = NoteChecklist.BulletIndent(Editor.FontSize);
            ApplyBodyInk(theme);
        }

        private void ApplyBodyInk(NoteTheme theme)
        {
            var ink = NoteFormatting.BodyInk(NoteFormatting.DocumentInk(Editor.Document), theme);
            Resources["NoteTextBrush"] = ink;
            Editor.CaretBrush = NoteThemeBrushes.IsDark(theme) ? NoteThemeBrushes.Text(theme) : ink;
        }

        private void ApplyNoteTheme(int id)
        {
            var theme = NoteTheme.All.FirstOrDefault(item => item.Id == id) ?? NoteTheme.Current();
            themeId = theme.Id;
            var bars = NoteThemeBrushes.NoteBars(theme);
            var logo = NoteThemeBrushes.LogoColors(theme);
            var tools = NoteThemeBrushes.ToolStates(theme);
            Resources["NoteBodyBrush"] = NoteThemeBrushes.Body(theme);
            Resources["NoteWindowEdgeBrush"] = NoteThemeBrushes.NoteEdge(theme);
            Resources["NoteLogoTintBrush"] = logo.Wool;
            Resources["NoteLogoOutlineBrush"] = logo.Outline;
            NoteFormatting.ApplyRunTheme(Editor, theme);
            ApplyBodyFormatting(theme);
            Resources["NoteTitleRuleBrush"] = bars.TitleRule;
            Resources["NoteToolsRuleBrush"] = bars.ToolsRule;
            Resources["NoteTitleTextBrush"] = NoteThemeBrushes.ChromeText(theme);
            Resources["NoteIconBrush"] = NoteThemeBrushes.Icon(theme);
            Resources["NoteIconHoverBrush"] = NoteThemeBrushes.Accent(theme);
            Resources["NoteToolActiveBrush"] = tools.Active;
            Resources["NoteIconDisabledBrush"] = tools.Disabled;
            Resources["NoteToolHoverBrush"] = tools.Hover;
            Resources["NoteToolPressedBrush"] = tools.Pressed;
            Resources["NoteToolFocusBrush"] = tools.Focus;
            var dark = NoteThemeBrushes.IsDark(theme);
            CloseButton.Resources["NoteCloseIconBrush"] = CardWindow.Brush(dark ? "#FCA5A5" : "#DC2626");
            CloseButton.Resources["NoteToolHoverBrush"] = CardWindow.Brush(dark ? "#2EF43F5E" : "#1EE11D48");
            CloseButton.Resources["NoteToolPressedBrush"] = CardWindow.Brush(dark ? "#44F43F5E" : "#33E11D48");
            NoteChecklist.RefreshAppearance(Editor);
            ApplyToolbarToolTips(theme);
            RefreshFormattingTheme(theme);
            edgeTab?.ApplyTheme(theme);
            ApplyBackgroundOpacity(theme);
            RefreshSearchTheme();
            SyncClickThroughEar();
            if (IsActive) ApplyCardTheme();
        }

        internal void ApplyBackgroundOpacity(NoteTheme theme = null)
        {
            double alpha = EffectiveBackgroundOpacity / 100.0;
            bool refreshBars = theme != null || (NoteFrame.SurfaceOpacity < 1) != (alpha < 1);
            NoteFrame.SurfaceOpacity = alpha;
            NoteFrame.Shadow?.SetSurfaceOpacity(alpha);
            if (refreshBars)
            {
                theme ??= NoteTheme.All.FirstOrDefault(item => item.Id == themeId) ?? NoteTheme.Current();
                var bars = NoteThemeBrushes.NoteBars(theme);
                var (title, tools) = alpha < 1 ? NoteThemeBrushes.TranslucentNoteBars(theme) : (bars.Title, bars.Tools);
                Resources["NoteTitleBrush"] = title;
                Resources["NoteToolsBrush"] = tools;
            }
            SyncClickThroughEar();
            RefreshMorePanel();
        }

        private static void SetPopupButtonSelected(ButtonBase button, bool selected)
        {
            if (selected)
            {
                button.SetResourceReference(Control.BackgroundProperty, "NoteIconHoverBrush");
                button.SetResourceReference(Control.ForegroundProperty, "NoteToolActiveBrush");
            }
            else
            {
                button.ClearValue(Control.BackgroundProperty);
                button.ClearValue(Control.ForegroundProperty);
            }
        }

        private void ApplyToolbarToolTips(NoteTheme theme)
        {
            foreach (var button in ToolbarButtons.Children.OfType<ButtonBase>().Concat(new ButtonBase[] { PinButton, NewButton, MoreButton, CloseButton }))
            {
                if (!(button.ToolTip is RoundedToolTip tip))
                {
                    tip = new RoundedToolTip { Content = button.ToolTip };
                    button.ToolTip = tip;
                }
                tip.Background = NoteThemeBrushes.Surface(theme);
                tip.BorderBrush = NoteThemeBrushes.Divider(theme);
                tip.Foreground = NoteThemeBrushes.ChromeText(theme);
            }
        }

        private static string[] SplitLines(string text) =>
            (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

        internal void AppendText(string text)
        {
            if (isClosed || string.IsNullOrWhiteSpace(text) || Editor.IsReadOnly || composing) return;
            Reveal();
            var lines = SplitLines(text.Trim('\r', '\n'));
            if (lines.Length == 0) return;

            bool emptyNote = Editor.Document.Blocks.Count == 1 && Editor.Document.Blocks.FirstBlock is Paragraph &&
                string.IsNullOrEmpty(NoteDocumentRtf.PreviewText(Editor.Document)) && !ContainsEmbeddedContent();

            Editor.BeginChange();
            try
            {
                TextPointer cursor;
                if (emptyNote)
                {
                    cursor = Editor.Document.ContentStart.GetInsertionPosition(LogicalDirection.Forward);
                }
                else
                {
                    cursor = Editor.Document.ContentEnd.GetInsertionPosition(LogicalDirection.Backward);
                    bool trailingEmpty = Editor.Document.Blocks.LastBlock is Paragraph lastPara &&
                        string.IsNullOrEmpty(new TextRange(lastPara.ContentStart, lastPara.ContentEnd).Text);
                    if (!trailingEmpty)
                        cursor = cursor.InsertParagraphBreak().GetInsertionPosition(LogicalDirection.Forward);
                }

                for (int i = 0; i < lines.Length; i++)
                {
                    if (i > 0) cursor = cursor.InsertParagraphBreak().GetInsertionPosition(LogicalDirection.Forward);
                    if (lines[i].Length > 0) cursor.InsertTextInRun(lines[i]);
                }
                cursor = cursor.GetInsertionPosition(LogicalDirection.Forward);
                Editor.CaretPosition = cursor;
            }
            finally { Editor.EndChange(); }

            Editor.ScrollToEnd();
            MarkEdited();
            RefreshCollapsedCaption();
        }

        internal bool SetClickThrough(bool enabled)
        {
            if (isClosed) return false;
            if (IsClickThrough == enabled) return true;
            if (enabled)
            {
                RestoreFromEdge();
                FinishRollAnimation();
                HideMorePanel();
                CloseToolsPopup();
                CloseFormatPanel();
                DismissImageResize();
                CloseSearch();
                topmostBeforeClickThrough = Topmost;
                Topmost = true;
                if (!IsCollapsed) SetChromeVisible(false);
            }
            if (!WindowClickThrough.Set(this, enabled))
            {
                if (enabled && topmostBeforeClickThrough.HasValue)
                {
                    Topmost = topmostBeforeClickThrough.Value;
                    topmostBeforeClickThrough = null;
                }
                return false;
            }
            IsClickThrough = enabled;
            if (!enabled && topmostBeforeClickThrough.HasValue)
            {
                Topmost = topmostBeforeClickThrough.Value;
                topmostBeforeClickThrough = null;
            }
            if (!enabled && IsActive && !IsCollapsed) SetChromeVisible(true);
            SyncClickThroughEar();
            workspace?.NotifyClickThroughChanged(this, enabled);
            return true;
        }

        internal void RefreshClickThroughEar() => SyncClickThroughEar();

        private void SetEarResizing(bool active)
        {
            if (earResizing == active) return;
            earResizing = active;
            SyncClickThroughEar();
        }

        private bool CanDisplayClickThroughEar =>
            ShouldShowClickThroughEar && IsLoaded && IsVisible && WindowState == WindowState.Normal &&
            edgeTab == null && !IsRolling && !earResizing;

        private static string ClickThroughShortcutText() =>
            GlobalHotkeys.FormatDisplay(InitConfig.GetConfigValue(InitConfig.ClickThroughHotkeyKey));

        private void ToggleClickThroughFromEar()
        {
            bool next = !IsClickThrough;
            if (!SetClickThrough(next)) return;
            if (!next && IsVisible && !IsCollapsed) Activate();
        }

        private bool TryGetPhysicalBounds(out DrawingRect bounds)
        {
            if (PresentationSource.FromVisual(this) is not System.Windows.Interop.HwndSource source)
            {
                bounds = DrawingRect.Empty;
                return false;
            }
            using var scope = new PhysicalDpiScope(source.Handle);
            if (!NotePlacement.GetWindowRect(source.Handle, out var rect))
            {
                bounds = DrawingRect.Empty;
                return false;
            }
            bounds = DrawingRect.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
            return bounds.Width > 0 && bounds.Height > 0;
        }

        internal void SyncClickThroughEar()
        {
            if (!ShouldShowClickThroughEar)
            {
                CloseClickThroughEar();
                return;
            }
            string shortcut = ClickThroughShortcutText();
            if (!CanDisplayClickThroughEar)
            {
                if (clickThroughEar != null)
                {
                    clickThroughEar.Opacity = Opacity;
                    clickThroughEar.ApplyNoteTheme(CurrentTheme);
                    clickThroughEar.UpdateState(IsClickThrough, shortcut);
                    clickThroughEar.HideTemporarily();
                }
                return;
            }
            if (!TryGetPhysicalBounds(out var bounds)) return;
            if (clickThroughEar == null)
                clickThroughEar = new ClickThroughEarWindow(ToggleClickThroughFromEar, ClickThroughEarWindow.NoteRightInset);
            clickThroughEar.Opacity = Opacity;
            clickThroughEar.ApplyNoteTheme(CurrentTheme);
            clickThroughEar.UpdateState(IsClickThrough, shortcut);
            clickThroughEar.Follow(this, bounds);
        }

        private void CloseClickThroughEar()
        {
            var ear = clickThroughEar;
            clickThroughEar = null;
            ear?.CloseWithOwner();
        }

        internal void InsertImage(BitmapSource source)
        {
            if (source == null) return;
            Reveal();
            InsertBitmap(source, Editor.CaretPosition.GetInsertionPosition(LogicalDirection.Forward));
        }

        internal void Reveal()
        {
            if (IsClickThrough) SetClickThrough(false);
            if (IsCollapsed || rollAnimating)
            {
                FinishRollAnimation();
                if (IsCollapsed) SetCollapsed(false, animate: false);
            }
            RestoreFromEdge();
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Editor.Focus();
        }

        internal void RestoreFromEdge()
        {
            if (edgeTab == null) return;
            edgeTab.ShowWindowBeside(this);
            CloseEdgeTab();
        }

        private void CloseEdgeTab()
        {
            var tab = edgeTab;
            edgeTab = null;
            tab?.Close();
        }

        internal bool DockAtEdge(DrawingPoint cursor, DrawingPoint travel)
        {
            if (!InitConfig.NoteEdgeDockEnabled || workspace == null || !IsVisible || edgeTab != null || WindowState != WindowState.Normal)
                return false;
            FinishRollAnimation();
            var theme = NoteTheme.All.FirstOrDefault(item => item.Id == themeId) ?? NoteTheme.Current();
            string heading = NoteEdgeTab.FirstLineCaption(NoteChecklist.FirstLineText(Editor.Document));
            edgeTab = NoteEdgeTab.TryCreate(this, cursor, travel, heading, Reveal, theme);
            if (edgeTab == null) return false;
            edgeTab.Show();
            Hide();
            return true;
        }

        private void TitleBarMouseLeftButtonDown(object sender, MouseButtonEventArgs args)
        {
            if (args.ClickCount == 2 && args.ButtonState == MouseButtonState.Pressed &&
                WindowState == WindowState.Normal &&
                !WindowTitleDrag.IsTitleButton(args.OriginalSource as DependencyObject, (UIElement)sender))
            {
                ToggleCollapsed();
                args.Handled = true;
                return;
            }
            if (titleDrag == null) titleDrag = new WindowTitleDrag(this, (cursor, travel) => DockAtEdge(cursor, travel));
            titleDrag.Begin((UIElement)sender, args);
        }

        private void TransitionChrome(bool visible)
        {
            if (IsCollapsed)
            {
                ApplyCollapsedChrome();
                return;
            }
            if (chromeVisible == visible) return;
            if (!IsLoaded || !IsVisible || !SystemParameters.ClientAreaAnimation)
            {
                SetChromeVisible(visible);
                return;
            }

            // A click can also start a drag. Keep the controls under the pointer
            // stationary even if focus reverses halfway through the fade.
            double opacity = TitleLayer.Opacity;
            int transition = ++chromeTransition;
            chromeVisible = visible;
            TitleChrome.Visibility = Visibility.Visible;
            TitleChrome.IsHitTestVisible = visible;
            UpdateToolsVisibility();

            var duration = TimeSpan.FromMilliseconds(visible ? 140 : 110);
            var easing = new QuadraticEase { EasingMode = visible ? EasingMode.EaseOut : EasingMode.EaseIn };
            var fade = new DoubleAnimation(opacity, visible ? 1 : 0, duration) { EasingFunction = easing };
            fade.Completed += (sender, args) =>
            {
                if (transition == chromeTransition) SetChromeVisible(visible);
            };
            TitleLayer.BeginAnimation(OpacityProperty, fade);
        }

        private void SetChromeVisible(bool visible)
        {
            if (IsCollapsed)
            {
                ApplyCollapsedChrome();
                return;
            }
            ++chromeTransition;
            chromeVisible = visible;
            TitleChrome.Visibility = visible ? Visibility.Visible : Visibility.Hidden;
            TitleChrome.IsHitTestVisible = visible;
            // Keep the resting values in sync with the last frame. Otherwise showing
            // the layer can flash the fully visible title before the first animation tick.
            TitleLayer.Opacity = visible ? 1 : 0;
            TitleLayer.BeginAnimation(OpacityProperty, null);
            UpdateToolsVisibility();
        }

        private void UpdateToolsVisibility()
        {
            if (IsCollapsed)
            {
                if (ToolsChrome.Visibility != Visibility.Collapsed) ToolsChrome.Visibility = Visibility.Collapsed;
                return;
            }
            var state = chromeVisible ? Visibility.Visible : Visibility.Hidden;
            var toolsState = toolsFit ? state : Visibility.Collapsed;
            if (ToolsChrome.Visibility != toolsState) ToolsChrome.Visibility = toolsState;
        }

        private void UpdateToolsWidth(double width)
        {
            double required = ToolbarButtons.Width + NoteFrame.BorderThickness.Left + NoteFrame.BorderThickness.Right +
                ToolsChrome.Padding.Left + ToolsChrome.Padding.Right +
                ToolsChrome.BorderThickness.Left + ToolsChrome.BorderThickness.Right;
            bool fits = width >= required;
            if (toolsFit == fits) return;
            toolsFit = fits;
            if (IsCollapsed || IsRolling) return;
            ToolsRow.Height = fits ? toolsRowHeight : new GridLength(0);
            if (!fits) CloseToolsPopup();
            UpdateToolsVisibility();
        }
    }
}
