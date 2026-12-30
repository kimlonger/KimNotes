using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using KimNotes.utils;
using KimNotes.Windows.Notes;
using KimNotes.Windows.Presentation;
using static KimNotes.Windows.Summary.WorkSummaryControls;

namespace KimNotes.Windows.Summary
{
    internal sealed partial class WorkSummaryWindow
    {
        private sealed class ImageDisplaySnapshot
        {
            internal double MaxWidth, MaxHeight;
            internal Thickness Margin;
            internal InlineUIContainer Container;
            internal BaselineAlignment Baseline;
        }

        private readonly Border materialOverlay = new Border
        {
            CornerRadius = new CornerRadius(0, 0, WindowFrame.NoteRadius, WindowFrame.NoteRadius),
            Visibility = Visibility.Collapsed,
            Padding = new Thickness(24, 16, 24, 16)
        };
        private readonly Dictionary<Image, ImageDisplaySnapshot> imageSnapshots = new Dictionary<Image, ImageDisplaySnapshot>();
        private bool materialHadImages;
        private CheckBox materialSync;
        private Button materialSave;
        private Button todoStatusTrigger;
        private Border todoStatusFace;
        private Border todoStatusEdge;
        private Ellipse todoStatusDot;
        private TextBlock todoStatusLabel;
        private System.Windows.Shapes.Path todoStatusChevron;
        private Popup todoStatusPopup;
        private Border materialWarningBanner;
        private TextBlock materialWarning;
        private string initialDocumentHash;
        private bool noteEdited;
        private bool committingMaterial;
        private IInputElement previousFocus;
        private const string CheckGlyph = "M5,12.5 L10,17.5 L19,7";

        private void OpenNoteEditor(SummarySourceNote note)
        {
            if (materialOverlay.Visibility == Visibility.Visible) return;
            try
            {
                FlowDocument doc;
                if (materials.NoteOverrides.TryGetValue(note.Key, out var draft))
                {
                    doc = WorkSummaryCollector.LoadNoteDocument(session.Workspace, note.FilePath, draft.Rtf);
                    editingSourceHash = draft.SourceHash;
                }
                else doc = WorkSummaryCollector.OpenSourceNote(session.Workspace, note.FilePath, out editingSourceHash);

                editingNote = note;
                const double editorFontSize = 14;
                doc.PagePadding = new Thickness(0);
                editingNoteRichBox = new RichTextBox
                {
                    Document = doc, FontFamily = NoteFormatting.BodyFontFamily, FontSize = editorFontSize,
                    Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                    AcceptsReturn = true
                };
                ApplyNoteDocumentStyles(editingNoteRichBox, editorFontSize);
                editingNoteRichBox.SetResourceReference(Control.ForegroundProperty, DesktopCardTheme.Ink);
                editingNoteRichBox.SetResourceReference(TextBoxBase.CaretBrushProperty, DesktopCardTheme.Ink);
                NoteFormatting.ApplyRunTheme(editingNoteRichBox, DesktopCardTheme.Current);
                initialDocumentHash = CloudStore.Hash(WorkSummaryCollector.SerializeDocumentToRtf(doc));
                LimitImages(doc, true);
                editingNoteRichBox.TextChanged += OnMaterialTextChanged;
                ShowMaterial(editingNoteRichBox, draft != null);
            }
            catch (Exception error)
            {
                Program.LogError(error);
                CloseMaterial();
                ShowToast("无法读取便签，请刷新后再试。");
            }
        }

        private static void ApplyNoteDocumentStyles(RichTextBox editor, double fontSize)
        {
            var paragraphStyle = new Style(typeof(Paragraph));
            paragraphStyle.Setters.Add(new Setter(Block.MarginProperty, new Thickness(0)));
            paragraphStyle.Setters.Add(new Setter(Block.LineHeightProperty, NoteFormatting.BodyLineHeight(fontSize)));
            paragraphStyle.Setters.Add(new Setter(Block.LineStackingStrategyProperty, LineStackingStrategy.MaxHeight));
            editor.Resources[typeof(Paragraph)] = paragraphStyle;

            var listStyle = new Style(typeof(List));
            listStyle.Setters.Add(new Setter(Block.MarginProperty, new Thickness(0)));
            var disc = new Trigger { Property = List.MarkerStyleProperty, Value = TextMarkerStyle.Disc };
            disc.Setters.Add(new Setter(Block.PaddingProperty, NoteChecklist.BulletIndent(fontSize)));
            disc.Setters.Add(new Setter(List.MarkerOffsetProperty, 4.0));
            listStyle.Triggers.Add(disc);
            var dec = new Trigger { Property = List.MarkerStyleProperty, Value = TextMarkerStyle.Decimal };
            dec.Setters.Add(new Setter(Block.PaddingProperty, NoteChecklist.ListIndent(fontSize)));
            dec.Setters.Add(new Setter(List.MarkerOffsetProperty, 2.0));
            listStyle.Triggers.Add(dec);
            editor.Resources[typeof(List)] = listStyle;
        }

        private void OnMaterialTextChanged(object sender, TextChangedEventArgs e)
        {
            if (committingMaterial || sender != editingNoteRichBox) return;
            noteEdited = true;
            UpdateMaterialActions();
        }

        private void LimitImages(FlowDocument doc, bool limit)
        {
            var images = new List<(Image Img, InlineUIContainer Container)>();
            for (var p = doc.ContentStart; p != null; p = p.GetNextContextPosition(LogicalDirection.Forward))
            {
                if (p.GetPointerContext(LogicalDirection.Forward) != TextPointerContext.EmbeddedElement ||
                    !(p.GetAdjacentElement(LogicalDirection.Forward) is Image image)) continue;
                images.Add((image, image.Parent as InlineUIContainer));
            }
            // Restore-on-save empties imageSnapshots before CloseMaterial runs.
            materialHadImages |= images.Count > 0;
            bool multi = images.Count > 1;
            foreach (var entry in images)
            {
                var image = entry.Img;
                if (limit)
                {
                    if (!imageSnapshots.ContainsKey(image))
                    {
                        imageSnapshots[image] = new ImageDisplaySnapshot
                        {
                            MaxWidth = image.MaxWidth,
                            MaxHeight = image.MaxHeight,
                            Margin = image.Margin,
                            Container = entry.Container,
                            Baseline = entry.Container != null ? entry.Container.BaselineAlignment : BaselineAlignment.Baseline
                        };
                    }
                    image.MaxWidth = multi ? 228 : 472;
                    image.MaxHeight = multi ? 160 : 204;
                    image.Margin = multi ? new Thickness(0, 4, 8, 4) : new Thickness(0, 4, 0, 4);
                    if (entry.Container != null) entry.Container.BaselineAlignment = BaselineAlignment.Center;
                }
                else if (imageSnapshots.TryGetValue(image, out var snap))
                {
                    image.MaxWidth = snap.MaxWidth;
                    image.MaxHeight = snap.MaxHeight;
                    image.Margin = snap.Margin;
                    if (snap.Container != null) snap.Container.BaselineAlignment = snap.Baseline;
                    imageSnapshots.Remove(image);
                }
                else
                {
                    image.ClearValue(FrameworkElement.MaxWidthProperty);
                    image.ClearValue(FrameworkElement.MaxHeightProperty);
                }
            }
            if (!limit) imageSnapshots.Clear();
        }

        private void OpenTodoEditor(SummarySourceTodo todo)
        {
            if (materialOverlay.Visibility == Visibility.Visible) return;
            // Keep the original snapshot across scope reloads, just like a note's source hash.
            editingTodo = materials.OriginalTodo(todo);
            editingTodoText = materials.EffectiveTodoText(todo);
            editingTodoDone = materials.EffectiveTodoDone(todo);
            var (content, input) = TextInputContent(editingTodoText, "输入待办内容…", multiline: true);
            input.TextChanged += (s, e) => { editingTodoText = input.Text; UpdateMaterialActions(); };
            ShowMaterial(input, materials.HasTodoOverride(todo), content);
        }

        private static (string Label, string Foreground, string Background) TodoCompletionChoice(bool done) =>
            done ? ("已完成", DesktopCardTheme.SettingsOk, DesktopCardTheme.SettingsOkTint)
                 : ("未完成", DesktopCardTheme.SettingsAccent, DesktopCardTheme.SettingsSelected);

        private UIElement BuildTodoStatusPill()
        {
            todoStatusDot = new Ellipse
            {
                Width = 6.5,
                Height = 6.5,
                Margin = new Thickness(0, 0.5, 6.5, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            todoStatusLabel = new TextBlock
            {
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            };
            var chevBox = Vector(IconDown, 12, DesktopCardTheme.SettingsMuted, 1.9);
            chevBox.Margin = new Thickness(6, 0.5, 0, 0);
            todoStatusChevron = (System.Windows.Shapes.Path)((Canvas)chevBox.Child).Children[0];
            var inner = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            inner.Children.Add(todoStatusDot);
            inner.Children.Add(todoStatusLabel);
            inner.Children.Add(chevBox);

            todoStatusFace = new Border
            {
                Height = 24,
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(9, 0, 8, 0),
                Child = inner
            };
            todoStatusEdge = new Border
            {
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false
            };
            var triggerSurface = new Grid { Children = { todoStatusFace, todoStatusEdge } };
            todoStatusTrigger = RawButton(triggerSurface, ToggleTodoStatusPopup);
            todoStatusTrigger.HorizontalAlignment = HorizontalAlignment.Left;
            todoStatusTrigger.Margin = new Thickness(10, 0, 0, 0);
            todoStatusTrigger.VerticalAlignment = VerticalAlignment.Center;
            todoStatusTrigger.ToolTip = "切换待办状态";
            todoStatusTrigger.MouseEnter += (s, e) => RefreshTodoStatusTrigger();
            todoStatusTrigger.MouseLeave += (s, e) => RefreshTodoStatusTrigger();
            todoStatusTrigger.IsKeyboardFocusedChanged += (s, e) => RefreshTodoStatusTrigger();
            RefreshTodoStatusTrigger();
            return todoStatusTrigger;
        }

        private void RefreshTodoStatusTrigger()
        {
            if (todoStatusTrigger == null || todoStatusFace == null) return;
            var (text, fgKey, bgKey) = TodoCompletionChoice(editingTodoDone);
            todoStatusDot.SetResourceReference(Shape.FillProperty, fgKey);
            todoStatusLabel.Text = text;
            todoStatusLabel.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
            todoStatusChevron.SetResourceReference(Shape.StrokeProperty, fgKey);
            todoStatusChevron.Opacity = 0.78;
            todoStatusFace.SetResourceReference(Border.BackgroundProperty, bgKey);
            bool hot = todoStatusTrigger.IsMouseOver || todoStatusTrigger.IsKeyboardFocused || todoStatusPopup?.IsOpen == true;
            todoStatusEdge.SetResourceReference(Border.BorderBrushProperty, fgKey);
            todoStatusEdge.Opacity = hot ? 0.42 : 0.0;
            AutomationProperties.SetName(todoStatusTrigger, "待办状态：" + text);
        }

        private void SelectTodoStatus(bool done)
        {
            editingTodoDone = done;
            CloseTodoStatusPopup();
            RefreshTodoStatusTrigger();
            UpdateMaterialActions();
        }

        private bool CloseTodoStatusPopup()
        {
            if (todoStatusPopup == null || !todoStatusPopup.IsOpen) return false;
            todoStatusPopup.IsOpen = false;
            RefreshTodoStatusTrigger();
            return true;
        }

        private void ToggleTodoStatusPopup()
        {
            if (CloseTodoStatusPopup()) return;
            var menu = BuildTodoStatusMenu();
            var popup = new Popup
            {
                PlacementTarget = todoStatusTrigger,
                Placement = PlacementMode.Bottom,
                VerticalOffset = PopupGap - PopupPadding.Top,
                HorizontalOffset = -PopupPadding.Left,
                StaysOpen = false,
                AllowsTransparency = true,
                Child = menu
            };
            todoStatusPopup = popup;
            popup.Closed += (s, e) =>
            {
                if (todoStatusPopup == popup) todoStatusPopup = null;
                popup.Child = null;
                popup.PlacementTarget = null;
                RefreshTodoStatusTrigger();
                MemoryReclaimer.SurfacesReleased();
            };
            popup.IsOpen = true;
            RefreshTodoStatusTrigger();
        }

        private Border BuildTodoStatusMenu()
        {
            var stack = new StackPanel();
            foreach (bool done in new[] { false, true })
            {
                bool active = done == editingTodoDone;
                var (text, fgKey, bgKey) = TodoCompletionChoice(done);
                var row = new DockPanel();
                if (active)
                {
                    var check = Vector(CheckGlyph, 13, fgKey, 2.1);
                    DockPanel.SetDock(check, Dock.Right);
                    row.Children.Add(check);
                }
                var dot = new Ellipse
                {
                    Width = 6.5,
                    Height = 6.5,
                    Margin = new Thickness(0, 0.5, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                dot.SetResourceReference(Shape.FillProperty, fgKey);
                DockPanel.SetDock(dot, Dock.Left);
                row.Children.Add(dot);
                row.Children.Add(Label(text, 12.5, active, active ? fgKey : DesktopCardTheme.Ink));

                var face = new Border
                {
                    Height = 30,
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(10, 0, 9, 0),
                    Child = row
                };
                if (active) face.SetResourceReference(Border.BackgroundProperty, bgKey);
                else face.Background = Brushes.Transparent;

                var item = RawButton(face, () => SelectTodoStatus(done));
                AutomationProperties.SetName(item, text);
                item.MouseEnter += (s, e) =>
                {
                    if (!active) face.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsHover);
                };
                item.MouseLeave += (s, e) =>
                {
                    if (!active) face.Background = Brushes.Transparent;
                };
                stack.Children.Add(item);
            }

            var host = PopupHost(stack, 136);
            host.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    CloseTodoStatusPopup();
                    todoStatusTrigger?.Focus();
                }
            };
            return host;
        }

        private static Button CardActionButton(string text, Action onClick, bool primary)
        {
            var lbl = Label(text, 12.5, primary, primary ? DesktopCardTheme.PrimaryInk : DesktopCardTheme.Ink);
            if (!primary) lbl.Opacity = 0.88;
            var face = new Border
            {
                Height = 31,
                MinWidth = primary ? 70 : 62,
                Padding = new Thickness(primary ? 17 : 14, 0, primary ? 17 : 14, 0),
                CornerRadius = new CornerRadius(9),
                Child = new ContentPresenter { Content = lbl, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            var btn = RawButton(face, onClick);
            AutomationProperties.SetName(btn, text);

            void Sync()
            {
                if (!btn.IsEnabled)
                {
                    face.SetResourceReference(Border.BackgroundProperty, primary ? DesktopCardTheme.SettingsSelected : DesktopCardTheme.SettingsSidebar);
                    lbl.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.SettingsMuted);
                    btn.Opacity = 0.62;
                    return;
                }
                btn.Opacity = 1.0;
                if (primary)
                {
                    face.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsAccent);
                    lbl.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.PrimaryInk);
                    face.Opacity = btn.IsMouseOver ? 0.90 : 1.0;
                }
                else
                {
                    face.Opacity = 1.0;
                    face.SetResourceReference(Border.BackgroundProperty, btn.IsMouseOver ? DesktopCardTheme.SettingsHover : DesktopCardTheme.SettingsSidebar);
                    lbl.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.Ink);
                }
            }
            btn.MouseEnter += (s, e) => Sync();
            btn.MouseLeave += (s, e) => Sync();
            btn.IsEnabledChanged += (s, e) => Sync();
            Sync();
            return btn;
        }

        private void ShowMaterial(TextBoxBase editor, bool hasOverride, UIElement content = null)
        {
            ClosePopovers();
            toastTimer.Stop();
            toastBanner.Visibility = Visibility.Collapsed;
            previousFocus = Keyboard.FocusedElement;
            bool note = editingNote != null;
            bool hasImages = note && materials.EffectiveNoteImageCount(editingNote) > 0;
            string title = note ? "便签内容" : "待办内容";
            AutomationProperties.SetName(editor, title);
            editor.FontSize = 14;
            editor.Padding = new Thickness(12, 10, 12, 10);
            editor.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            editor.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;

            var layout = new DockPanel();

            var headBg = new Border
            {
                CornerRadius = new CornerRadius(WindowFrame.NoteRadius, WindowFrame.NoteRadius, 0, 0),
                Opacity = 0.55,
                IsHitTestVisible = false
            };
            headBg.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsSidebar);

            var headerContent = new DockPanel { Margin = new Thickness(20, 3, 13, 2) };
            var close = IconButton(IconClose, "关闭", CloseMaterial, boxSize: 26, iconSize: 17);
            DockPanel.SetDock(close, Dock.Right);
            headerContent.Children.Add(close);

            var leftMeta = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            leftMeta.Children.Add(Label(title, 13));
            if (!note) leftMeta.Children.Add(BuildTodoStatusPill());
            if (hasOverride)
            {
                var reset = LinkChip("恢复原内容", () =>
                {
                    var edited = editingNote != null ? SummaryChanges.Notes : SummaryChanges.Todos;
                    if (editingNote != null) materials.ClearNoteOverride(editingNote);
                    else materials.ClearTodoOverride(editingTodo);
                    CloseMaterial();
                    RefreshMaterials(edited);
                });
                reset.Margin = new Thickness(6, 0, 0, 0);
                leftMeta.Children.Add(reset);
            }
            headerContent.Children.Add(leftMeta);

            var header = new Grid { Children = { headBg, headerContent } };
            DockPanel.SetDock(header, Dock.Top);
            layout.Children.Add(header);

            var footerContent = new DockPanel { LastChildFill = false, Margin = new Thickness(20, 0, 20, 13) };
            bool canSync = !session.IsIncognito;
            string syncLabel = note ? "同步修改原便签" : "同步修改原待办";
            materialSync = new CheckBox
            {
                Style = (Style)Resources["Settings.CheckBox"],
                Content = Label("同步修改", 12, false, DesktopCardTheme.SettingsMuted),
                IsChecked = canSync,
                IsEnabled = canSync,
                MinHeight = 31,
                Padding = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = canSync ? $"勾选后，保存时{syncLabel}。取消勾选只改本次总结。" : "无痕模式下，修改只用于本次总结"
            };
            AutomationProperties.SetName(materialSync, syncLabel);
            ToolTipService.SetShowOnDisabled(materialSync, true);
            DockPanel.SetDock(materialSync, Dock.Left);
            footerContent.Children.Add(materialSync);

            materialSave = CardActionButton("保存", CommitMaterial, primary: true);
            DockPanel.SetDock(materialSave, Dock.Right);
            footerContent.Children.Add(materialSave);

            var cancel = CardActionButton("取消", CloseMaterial, primary: false);
            cancel.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(cancel, Dock.Right);
            footerContent.Children.Add(cancel);

            DockPanel.SetDock(footerContent, Dock.Bottom);
            layout.Children.Add(footerContent);

            var bodyPanel = new DockPanel { Margin = new Thickness(20, 9, 20, 12) };

            materialWarning = Label("", 12, false, DesktopCardTheme.Danger);
            materialWarning.TextWrapping = TextWrapping.Wrap;
            materialWarningBanner = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 10, 0, 0),
                Visibility = Visibility.Collapsed,
                Child = materialWarning
            };
            materialWarningBanner.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.DangerTint);
            DockPanel.SetDock(materialWarningBanner, Dock.Bottom);
            bodyPanel.Children.Add(materialWarningBanner);

            var wellFill = new Border
            {
                CornerRadius = new CornerRadius(12),
                Child = content ?? editor
            };
            wellFill.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsInput);
            var wellEdge = new Border
            {
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                Opacity = 0.38,
                IsHitTestVisible = false
            };
            wellEdge.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);
            var field = new Grid
            {
                MinHeight = 112,
                Children = { wellFill, wellEdge }
            };
            void RefreshWellEdge()
            {
                if (editor.IsKeyboardFocused)
                {
                    wellEdge.Opacity = SystemParameters.HighContrast ? 1.0 : 0.36;
                    wellEdge.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsAccent);
                }
                else
                {
                    wellEdge.Opacity = field.IsMouseOver ? 0.68 : 0.38;
                    wellEdge.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);
                }
            }
            field.MouseEnter += (s, e) => RefreshWellEdge();
            field.MouseLeave += (s, e) => RefreshWellEdge();
            editor.GotKeyboardFocus += (s, e) => RefreshWellEdge();
            editor.LostKeyboardFocus += (s, e) => RefreshWellEdge();
            bodyPanel.Children.Add(field);
            layout.Children.Add(bodyPanel);

            materialOverlay.Child = new SummarySurface(DesktopCardTheme.SettingsGroup, inset: 0)
            {
                Width = hasImages ? 536 : 464,
                MaxHeight = 388,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = layout
            };
            shellGrid.IsHitTestVisible = false;
            materialOverlay.Visibility = Visibility.Visible;
            UpdateMaterialActions();
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (editor.IsVisible) editor.Focus();
            }));
        }

        private void UpdateMaterialActions()
        {
            if (materialSave == null) return;
            bool changed = editingNote != null ? noteEdited : editingTodo != null &&
                (editingTodoText != materials.EffectiveTodoText(editingTodo) ||
                 editingTodoDone != materials.EffectiveTodoDone(editingTodo));
            if (editingTodo != null)
            {
                var limit = SummaryText.LimitMessage("待办", SummaryText.CountTrimmed(editingTodoText), SummaryText.MaxTodo);
                materialWarning.Text = limit ?? "";
                materialWarningBanner.Visibility = limit == null ? Visibility.Collapsed : Visibility.Visible;
                if (limit != null) changed = false;
            }
            materialSave.IsEnabled = changed;
        }

        private void CloseMaterial()
        {
            CloseTodoStatusPopup();
            todoStatusPopup = null;
            todoStatusTrigger = null;
            todoStatusFace = null;
            todoStatusEdge = null;
            todoStatusDot = null;
            todoStatusLabel = null;
            todoStatusChevron = null;
            long releasedPixels = 0;
            if (editingNoteRichBox != null)
            {
                editingNoteRichBox.TextChanged -= OnMaterialTextChanged;
                editingNoteRichBox.UndoLimit = 0;
                releasedPixels = NoteBitmap.ReleaseDocumentImages(editingNoteRichBox.Document);
            }
            imageSnapshots.Clear();
            shellGrid.IsHitTestVisible = true;
            materialOverlay.Visibility = Visibility.Collapsed;
            materialOverlay.Child = null;
            editingNote = null;
            editingNoteRichBox = null;
            editingSourceHash = initialDocumentHash = null;
            noteEdited = false;
            editingTodo = null;
            editingTodoText = "";
            materialSave = null;
            materialSync = null;
            materialWarningBanner = null;
            materialWarning = null;
            if (previousFocus is UIElement element && element.IsVisible) element.Focus();
            previousFocus = null;
            if (releasedPixels > 0 || materialHadImages)
                MemoryReclaimer.ImagesReleased(Math.Max(releasedPixels, 512L * 512));
            materialHadImages = false;
        }

        private void CommitMaterial()
        {
            if (materialSave?.IsEnabled != true || committingMaterial) return;
            if (!SourceIsCurrent)
            {
                OnSessionStateChanged();
                return;
            }
            committingMaterial = true;
            try
            {
                bool sync = materialSync.IsChecked == true && !session.IsIncognito;
                var edited = editingNote != null ? SummaryChanges.Notes : SummaryChanges.Todos;
                if (editingNote != null) CommitNoteEdit(sync);
                else CommitTodoEdit(sync);
                if (sync) pendingChanges |= edited;
                CloseMaterial();
                RefreshMaterials(edited);
            }
            catch (Exception error)
            {
                Program.LogError(error);
                if (materialWarning == null) return;
                materialWarning.Text = error is InvalidOperationException ? error.Message : "保存失败，已保留当前编辑，请重试。";
                if (materialWarningBanner != null) materialWarningBanner.Visibility = Visibility.Visible;
            }
            finally { committingMaterial = false; }
        }

        private void CommitNoteEdit(bool sync)
        {
            var doc = editingNoteRichBox.Document;
            var bytes = WorkSummaryCollector.SerializeDocumentToRtf(doc);
            string currentHash = CloudStore.Hash(bytes);
            bytes = null;
            if (currentHash == initialDocumentHash) return;
            LimitImages(doc, false);
            try
            {
                if (sync)
                {
                    WorkSummaryCollector.UpdateSourceNoteDocument(session.Workspace, editingNote.FilePath, doc, editingSourceHash);
                    materials.ClearNoteOverride(editingNote);
                    ShowToast("已同步原便签");
                }
                else
                {
                    bytes = WorkSummaryCollector.SerializeDocumentToRtf(doc);
                    int count = WorkSummaryCollector.CountPicturesInRtf(bytes);
                    var text = NoteDocumentRtf.PreviewText(doc).Replace("\r\n", "\n").Replace('\r', '\n');
                    materials.NoteOverrides[editingNote.Key] = new NoteOverrideEntry
                    {
                        Rtf = bytes, SourceHash = editingSourceHash, ImageCount = count,
                        Text = (count > 0 ? text.Replace("[图片]", "") : text).Trim()
                    };
                    materials.Submitted = null;
                    ShowToast("已用于本次总结");
                }
            }
            catch { LimitImages(doc, true); throw; }
        }

        private void CommitTodoEdit(bool sync)
        {
            string text = editingTodoText.Trim();
            if (text.Length == 0) throw new InvalidOperationException("待办内容不能为空。");
            var source = editingTodo;
            if (!sync)
            {
                materials.SetTodoOverride(source, text, editingTodoDone);
                ShowToast("已用于本次总结");
                return;
            }
            var item = TodoStore.All.FirstOrDefault(t => t.Id == source.Id && t.Created == source.Created);
            if (item == null || item.DeletedAt.HasValue || item.Text.Trim() != source.Text ||
                item.Done != source.Done || item.Due != source.Due || item.DoneAt != source.DoneAt)
                throw new InvalidOperationException("原待办已变化，请取消勾选，仅用于本次总结。");
            if (text != source.Text)
                TodoStore.SaveDetails(item, text, item.Due, item.Repeat, item.Priority, item.Pinned);
            if ((item.Done != editingTodoDone && !TodoStore.SetDone(item, editingTodoDone)) || item.Text != text || !TodoStore.TryFlush())
                throw new InvalidOperationException("待办未能完整保存，请检查原待办后再试。");
            materials.ClearTodoOverride(source);
            ShowToast("已同步原待办");
        }
    }
}
