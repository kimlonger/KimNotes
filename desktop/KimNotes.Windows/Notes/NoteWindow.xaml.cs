using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Documents;
using System.Windows.Input;
using KimNotes.utils;
using KimNotes.Windows.Presentation;
using Microsoft.Win32;

namespace KimNotes.Windows.Notes
{
    internal partial class NoteWindow : Window
    {
        private TextPointer typingEnd;
        private NoteFormatting.TypingStyle typingStyle;
        private bool preferTypedRun;
        private FlowDocument formattingDocument;
        private int formattingTheme = -1;
        private readonly GridLength toolsRowHeight;

        public NoteWindow()
        {
            InitializeComponent();
            Editor.Document.PagePadding = NoteEditor.DocumentPagePadding;
            appliedDefaultListStyle = InitConfig.GetConfigValue(InitConfig.EditorListStyleKey);
            Editor.FontFamily = NoteFormatting.BodyFontFamily;
            ApplyBodyFormatting(NoteTheme.Current());
            toolsRowHeight = ToolsRow.Height;
            NoteFrame.SizeChanged += (sender, args) =>
            {
                if (args.WidthChanged) UpdateToolsWidth(args.NewSize.Width);
                if (!args.HeightChanged || IsCollapsed || IsRolling) return;
                // Keep a full line at minimum height, even when both toolbars fit.
                double extra = Math.Min(2, Math.Max(0, (args.NewSize.Height - MinHeight) / 2));
                var margin = new Thickness(10, 10 + extra, 10, 4 + extra);
                if (Editor.Margin != margin) Editor.Margin = margin;
            };
            ApplyToolbarToolTips(NoteTheme.All[0]);
            Editor.ContextMenu = CreateEditorMenu();
            ConnectFormattingPanel();
            ConnectSearch();
            NoteChecklist.Attach(Editor);
            NoteFrame.AttachNoteChrome(this, () => !IsCollapsed, SetEarResizing);
            CommandBindings.Add(new CommandBinding(ApplicationCommands.Open, OpenSample));
            CommandBindings.Add(new CommandBinding(ApplicationCommands.Save, SaveCopy));
            Editor.SelectionChanged += (sender, args) =>
            {
                DismissImageResize();
                PreferTypedRun();
                RefreshFormattingSelection();
            };
            Editor.TextChanged += (sender, args) =>
            {
                if (!composing && typingEnd != null && typingStyle?.ApplyInput(Editor) == true)
                {
                    typingEnd = Editor.Selection.End.GetPositionAtOffset(0, LogicalDirection.Forward);
                    preferTypedRun = true;
                    PreferTypedRun();
                }
                RefreshFormattingSelection();
                if (IsSearchOpen && !replacingDocument) RefreshSearchMatches(keepIndex: true);
            };
            TextCompositionManager.AddPreviewTextInputStartHandler(Editor, PrepareEmphasisInput);
            TextCompositionManager.AddPreviewTextInputHandler(Editor, PrepareEmphasisInput);
            Editor.PreviewKeyDown += (sender, args) =>
            {
                if (!composing && args.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.None &&
                    NoteChecklist.TryToggleAtCaret(Editor))
                {
                    args.Handled = true;
                    return;
                }
                if (args.Key == Key.ImeProcessed ||
                    (args.Key == Key.Space && (Keyboard.Modifiers == ModifierKeys.None || Keyboard.Modifiers == ModifierKeys.Shift)))
                    PrepareContinuingText();
            };
            CommandManager.AddPreviewExecutedHandler(Editor, (sender, args) =>
            {
                if ((args.Command == ApplicationCommands.Copy || args.Command == ApplicationCommands.Cut) &&
                    NoteListLayout.GetScaleBullets(Editor.Document) && NoteChecklist.SelectionContainsNativeList(Editor))
                {
                    args.Handled = true;
                    NoteListLayout.WithoutBulletScaling(Editor.Document, () => ((RoutedCommand)args.Command).Execute(args.Parameter, Editor));
                    return;
                }
                if (composing || Editor.IsReadOnly) return;
                if (IsLineBreak(args.Command))
                {
                    typingEnd = null;
                    typingStyle = null;
                    if (args.Command == EditingCommands.EnterParagraphBreak && NoteChecklist.TryEnter(Editor, keepLineFormat))
                    {
                        args.Handled = true;
                        ContinueLineFormat();
                    }
                    else if (!keepLineFormat) NoteFormatting.PrepareBodyContinuation(Editor, lineBreak: true);
                }
                else if (args.Command == EditingCommands.Backspace && NoteChecklist.TryBackspace(Editor))
                {
                    args.Handled = true;
                }
            });
            Editor.AddHandler(CommandManager.ExecutedEvent, new ExecutedRoutedEventHandler((sender, args) =>
            {
                if (IsLineBreak(args.Command)) ContinueLineFormat();
                if (args.Command == EditingCommands.ToggleBold)
                {
                    typingStyle = null;
                    // An explicit Ctrl+B at the caret is still a typing mode.
                    typingEnd = Editor.Selection.IsEmpty &&
                        FontWeights.Bold.Equals(Editor.Selection.GetPropertyValue(TextElement.FontWeightProperty))
                        ? Editor.CaretPosition.GetPositionAtOffset(0, LogicalDirection.Forward) : null;
                }
                if (args.Command == EditingCommands.ToggleBold || args.Command == EditingCommands.ToggleBullets ||
                    args.Command == EditingCommands.ToggleNumbering) RefreshFormattingSelection();
            }), true);
            RefreshFormattingSelection();
            Loaded += (sender, args) =>
            {
                if (ShowActivated && IsActive) Editor.Focus();
                SetChromeVisible(IsActive);
                SyncClickThroughEar();
            };
            IsVisibleChanged += (sender, args) => SyncClickThroughEar();
            StateChanged += (sender, args) => SyncClickThroughEar();
            LocationChanged += (sender, args) => { if (clickThroughEar != null || ShouldShowClickThroughEar) SyncClickThroughEar(); };
            SizeChanged += (sender, args) => { if (clickThroughEar != null || ShouldShowClickThroughEar) SyncClickThroughEar(); };
            DpiChanged += (sender, args) => { if (clickThroughEar != null || ShouldShowClickThroughEar) SyncClickThroughEar(); };
            Activated += (sender, args) => TransitionChrome(true);
            Deactivated += (sender, args) => TransitionChrome(false);
        }

        private void CloseClick(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void NewNoteClick(object sender, RoutedEventArgs e)
        {
            if (workspace != null) workspace.New(source: this);
            else new NoteWindow().Show();
        }

        private void TogglePinClick(object sender, RoutedEventArgs e)
        {
            Topmost = !Topmost;
            SyncClickThroughEar();
            if (workspace != null && path != null && !KimNotes.utils.Storage.Incognito)
                try
                {
                    SaveWindowMetadata();
                    KimNotes.utils.Storage.NotifyNotesChanged();
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                { Program.LogError(error); SetSaveStatus("置顶状态未保存"); }
        }

        private void ToggleStrikeClick(object sender, RoutedEventArgs e)
        {
            NoteFormatting.ToggleStrikethrough(Editor);
            Editor.Focus();
            RefreshFormattingSelection();
        }

        private void ToggleEmphasisClick(object sender, RoutedEventArgs e)
        {
            if (Editor.IsReadOnly) return;
            Editor.Focus();
            string color = InitConfig.GetConfigValue(InitConfig.EditorEmphasisColorKey);
            bool bold = NoteFormatting.BoldMarkFor(NoteTheme.All[themeId]);
            var target = NoteFormatting.EmphasisTarget(Editor);
            if (target == null)
            {
                SetSaveStatus("本行无文字");
                RefreshFormattingSelection();
                return;
            }

            var selection = Editor.Selection;
            var caret = selection.IsEmpty ? Editor.CaretPosition : null;
            typingEnd = null;
            try
            {
                if (caret != null) selection.Select(target.Start, target.End);
                NoteFormatting.ToggleEmphasis(Editor, NoteTheme.All[themeId], color, bold);
            }
            finally
            {
                if (caret != null) Editor.CaretPosition = caret;
                RefreshFormattingSelection();
            }
        }

        private void PrepareEmphasisInput(object sender, TextCompositionEventArgs args)
        {
            PrepareContinuingText();
            if (typingEnd != null && Editor.Selection.IsEmpty)
                typingStyle?.PrepareInput(Editor.CaretPosition, args.Text);
        }

        private static bool IsLineBreak(ICommand command) =>
            command == EditingCommands.EnterParagraphBreak || command == EditingCommands.EnterLineBreak;

        private void ContinueLineFormat()
        {
            if (!keepLineFormat || composing || Editor.IsReadOnly || !Editor.Selection.IsEmpty) return;
            var caret = Editor.CaretPosition;
            var line = caret.Paragraph;
            if (line == null || caret.GetNextInsertionPosition(LogicalDirection.Forward)?.Paragraph == line) return;

            // WPF splits off an empty run with the original typing style. A new checklist or
            // custom number can leave the caret in the prefix instead of that run.
            if (line.Inlines.LastInline is Run run && run.Text.Length == 0)
            {
                caret = run.ContentStart.GetPositionAtOffset(0, LogicalDirection.Forward);
                Editor.Selection.Select(caret, caret);
            }
            typingEnd = caret.GetPositionAtOffset(0, LogicalDirection.Forward);
        }

        private bool AtTypingEnd() => typingEnd != null && Editor.Selection.IsEmpty &&
            Editor.CaretPosition.IsInSameDocument(typingEnd) && Editor.CaretPosition.GetInsertionPosition(LogicalDirection.Backward)
                .CompareTo(typingEnd.GetInsertionPosition(LogicalDirection.Backward)) == 0;

        private void PreferTypedRun()
        {
            if (!preferTypedRun || !Editor.Selection.IsEmpty) return;
            preferTypedRun = false;
            if (!AtTypingEnd()) return;
            // Keep the caret on the inserted word's side of a run boundary.
            var caret = Editor.CaretPosition.GetInsertionPosition(LogicalDirection.Backward)
                .GetPositionAtOffset(0, LogicalDirection.Backward);
            Editor.Selection.Select(caret, caret);
        }

        private void PrepareContinuingText()
        {
            if (composing || AtTypingEnd()) return;
            typingEnd = null;
            typingStyle = null;
            NoteFormatting.PrepareBodyContinuation(Editor);
        }

        private void ToggleListClick(object sender, RoutedEventArgs e)
        {
            ApplyList(NoteChecklist.SelectedStyle(Editor) == NoteListStyle.None ? null : NoteListStyle.None);
        }

        private void ApplyList(NoteListStyle? choice)
        {
            if (Editor.IsReadOnly || composing) return;
            Editor.Focus();
            var previous = NoteChecklist.SelectedStyle(Editor);
            var next = choice ?? recentListStyle ?? NoteChecklist.DefaultOption.Style;
            NoteChecklist.ApplyStyle(Editor, next, false);
            var remember = next == NoteListStyle.None ? previous : next;
            if (remember.HasValue && remember != NoteListStyle.None) recentListStyle = remember;
            RefreshFormattingSelection();
        }

        private void RefreshFormattingSelection()
        {
            var listStyle = NoteChecklist.SelectedStyle(Editor);
            string label;
            if (!listStyle.HasValue) label = "项目符号（混合）";
            else
            {
                var preferred = listStyle == NoteListStyle.None ? recentListStyle : listStyle;
                var option = preferred.HasValue ? NoteChecklist.Options.First(item => item.Style == preferred) : NoteChecklist.DefaultOption;
                label = "项目符号（" + option.Name + "）";
            }
            if (AutomationProperties.GetName(BulletButton) != label) AutomationProperties.SetName(BulletButton, label);

            string color = InitConfig.GetConfigValue(InitConfig.EditorEmphasisColorKey);
            bool followsTheme = color == "theme";
            bool boldMark = NoteFormatting.BoldMarkFor(NoteTheme.All[themeId]);

            BulletButton.IsChecked = listStyle != NoteListStyle.None;
            BoldButton.IsEnabled = !Editor.IsReadOnly;
            var markTarget = BoldButton.IsEnabled ? NoteFormatting.EmphasisTarget(Editor) : null;
            BoldButton.IsChecked = markTarget != null && (followsTheme
                ? boldMark && FontWeights.Bold.Equals(markTarget.GetPropertyValue(TextElement.FontWeightProperty))
                : NoteFormatting.IsEmphasisActive(markTarget, color, boldMark));
            StrikeButton.IsChecked = NoteFormatting.IsStrikethrough(Editor.Selection);
            if (formatPopup?.Child is NoteFormatPanel panel)
            {
                panel.KeepFormatSwitch.IsChecked = keepLineFormat;
                panel.Refresh(Editor.Selection, listStyle);
            }
        }

        private void RefreshFormattingTheme(NoteTheme theme)
        {
            if (formattingDocument != Editor.Document || formattingTheme != theme.Id)
            {
                if (formattingDocument != Editor.Document)
                {
                    typingEnd = null;
                    typingStyle = null;
                    preferTypedRun = false;
                }
                formattingDocument = Editor.Document;
                formattingTheme = theme.Id;
                NoteFormatting.ApplyEmphasisTheme(Editor.Document, theme);
                if (formatPopup != null) SetFormatContent(formatPopup);
            }
            RefreshFormattingSelection();
        }

        private void OpenSample(object sender, ExecutedRoutedEventArgs e)
        {
            if (workspace != null)
            {
                ApplyCardTheme();
                workspace.ShowCatalog();
                return;
            }
            var dialog = new OpenFileDialog
            {
                Title = "打开测试便签",
                Filter = "RTF 便签 (*.rtf)|*.rtf",
                CheckFileExists = true
            };
            if (dialog.ShowDialog(this) != true) return;

            try
            {
                using (var input = File.OpenRead(dialog.FileName))
                {
                    UseDocument(NoteDocumentRtf.Read(input));
                    RefreshFormattingTheme(NoteTheme.All[themeId]);
                }
                Editor.Focus();
            }
            catch (Exception error) when (IsFileError(error))
            {
                DesktopDialog.Show("打开测试便签", "无法打开这份便签。请检查文件是否为有效的 RTF。", this);
            }
        }

        private void SaveCopy(object sender, ExecutedRoutedEventArgs e)
        {
            if (workspace != null) { SaveCurrentNoteSafe(); return; }
            var dialog = new SaveFileDialog
            {
                Title = "保存测试副本",
                Filter = "RTF 便签 (*.rtf)|*.rtf",
                DefaultExt = ".rtf",
                FileName = "便签副本.rtf",
                InitialDirectory = Path.GetTempPath(),
                OverwritePrompt = false
            };
            if (dialog.ShowDialog(this) != true) return;

            try
            {
                using (var content = new MemoryStream())
                {
                    NoteDocumentRtf.Write(Editor.Document, content);
                    content.Position = 0;
                    using (var file = new FileStream(dialog.FileName, FileMode.CreateNew, FileAccess.Write))
                        content.CopyTo(file);
                }
            }
            catch (Exception error) when (IsFileError(error))
            {
                DesktopDialog.Show("无法保存测试副本", "请另选可写入的位置或文件名。原文件会保留。", this);
            }
        }

        private static bool IsFileError(Exception error)
        {
            return error is IOException || error is InvalidDataException || error is UnauthorizedAccessException ||
                error is ArgumentException || error is FormatException;
        }
    }
}
