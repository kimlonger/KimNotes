using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using KimNotes.utils;
using KimNotes.Windows.Presentation;
using static KimNotes.Windows.Settings.FeatureWindow;
using static KimNotes.Windows.Todos.TodoAppearance;

namespace KimNotes.Windows.Todos
{
    internal enum CardGroupPosition
    {
        Single,
        First,
        Middle,
        Last
    }

    internal sealed class TodoCard : Border
    {
        private const string Checkmark = "M5,12.5 L9.5,17 L19,7.5";
        private const string Pencil = "M4,20 L5,15 L16,4 L20,8 L9,19 Z M13,7 L17,11";
        private const string Trash = "M4,7 H20 M9,7 V4 H15 V7 M6,7 L7.5,20 H16.5 L18,7 M10,10.5 L10.5,16.5 M14,10.5 L13.5,16.5";
        private static readonly Geometry MoreDots = CreateMoreDots();
        private const double BodyLineHeight = 19;
        private const int BodyLineLimit = 4;
        private static readonly ControlTemplate QuietButtonTemplate = CreateQuietButtonTemplate();

        private readonly TodoItem item;
        private readonly bool inTodayGroup;
        private readonly Button more;
        private readonly Border priorityMarker;
        private readonly TextBlock timestamp;
        private readonly Border overduePill;
        private readonly FrameworkElement timeClockIcon;
        private readonly Action<TodoItem> onToggleDone;
        private readonly Action<TodoItem> onTogglePin;
        private bool isSelected;

        internal event Action<bool> HoverChanged;

        internal TodoCard(TodoItem item, bool highlighted, Action edit, Action<string> openNote, Action<int> select)
            : this(item, highlighted, edit, openNote, select, CardGroupPosition.Single, false, null, null) { }

        internal TodoCard(TodoItem item, bool highlighted, Action edit, Action<string> openNote, Action<int> select,
            CardGroupPosition position, bool inTodayGroup,
            Action<TodoItem> onToggleDone, Action<TodoItem> onTogglePin)
        {
            this.item = item;
            this.inTodayGroup = inTodayGroup;
            this.onToggleDone = onToggleDone;
            this.onTogglePin = onTogglePin;

            Focusable = true;
            FocusVisualStyle = null;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            SetResourceReference(BorderBrushProperty, DesktopCardTheme.TodoCardLine);
            ApplyGroupChrome(position);

            var root = new Grid();
            Child = root;

            if (position == CardGroupPosition.Middle || position == CardGroupPosition.Last)
            {
                var sep = new Border
                {
                    Height = 1,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(36, 0, 10, 0),
                    IsHitTestVisible = false
                };
                sep.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.TodoRowSeparator);
                root.Children.Add(sep);
            }

            if (!item.Done && item.Priority != TodoPriority.Normal)
            {
                var rail = new Border
                {
                    Width = 3,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(3, 7, 0, 7),
                    CornerRadius = new CornerRadius(1.5),
                    IsHitTestVisible = false
                };
                rail.SetResourceReference(Border.BackgroundProperty,
                    item.Priority == TodoPriority.Urgent ? DesktopCardTheme.TodoUrgentRail : DesktopCardTheme.TodoImportantRail);
                root.Children.Add(rail);
            }

            more = CompactButton(CreateMoreDotsIcon(), "待办操作", null);
            more.Width = 22;
            more.Height = 18;
            timestamp = Text("", Subtle);

            if (item.Done)
            {
                MinHeight = 34;
                var doneLayout = new DockPanel { Margin = new Thickness(10, 6, 8, 6) };
                root.Children.Add(doneLayout);

                var toggle = CreateCompletionButton(item);
                toggle.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(toggle, Dock.Left);
                doneLayout.Children.Add(toggle);

                var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
                DockPanel.SetDock(right, Dock.Right);
                timestamp.FontSize = 11;
                timestamp.VerticalAlignment = VerticalAlignment.Center;
                timestamp.Margin = new Thickness(0, 0, 2, 0);
                right.Children.Add(timestamp);
                right.Children.Add(more);
                doneLayout.Children.Add(right);

                string singleLine = ((item.LocalRecovery ? "［离线副本］" : "") + (item.Text ?? ""))
                    .Replace("\r\n", " ").Replace("\r", " ").Replace("\n", " ");
                var body = Text(singleLine, Subtle);
                body.FontSize = 12.5;
                body.TextWrapping = TextWrapping.NoWrap;
                body.TextTrimming = TextTrimming.CharacterEllipsis;
                body.Margin = new Thickness(6, 0, 0, 0);
                body.VerticalAlignment = VerticalAlignment.Center;
                doneLayout.Children.Add(body);
            }
            else
            {
                MinHeight = 38;
                var layout = new DockPanel { Margin = new Thickness(11, 8, 8, 8) };
                root.Children.Add(layout);

                var toggle = CreateCompletionButton(item);
                toggle.VerticalAlignment = VerticalAlignment.Top;
                toggle.Margin = new Thickness(0, 0, 0, 0);
                DockPanel.SetDock(toggle, Dock.Left);
                layout.Children.Add(toggle);

                var stack = new StackPanel { Margin = new Thickness(6, 0, 0, 0) };
                layout.Children.Add(stack);

                var titleRow = new DockPanel();
                var trailing = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(4, 1, 0, 0) };
                DockPanel.SetDock(trailing, Dock.Right);
                if (item.Pinned)
                {
                    var pin = VectorIcon(TitleBarButtons.PinnedGeometry, Accent, 11);
                    pin.VerticalAlignment = VerticalAlignment.Center;
                    pin.Margin = new Thickness(0, 0, 3, 0);
                    pin.ToolTip = CardTip("已置顶");
                    trailing.Children.Add(pin);
                    AutomationProperties.SetHelpText(this, "已置顶");
                }
                var actionSlot = new Grid { Width = 22, Height = 18 };
                if (item.Priority != TodoPriority.Normal)
                {
                    var pIcon = VectorIcon(PriorityGlyph(item.Priority), PriorityTone(item.Priority), 12.5, PriorityInkResource(item.Priority));
                    priorityMarker = new Border
                    {
                        Child = pIcon,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        ToolTip = CardTip(PriorityName(item.Priority))
                    };
                    AutomationProperties.SetName(priorityMarker, PriorityName(item.Priority));
                    actionSlot.Children.Add(priorityMarker);
                }
                actionSlot.Children.Add(more);
                trailing.Children.Add(actionSlot);
                titleRow.Children.Add(trailing);

                string content = (item.LocalRecovery ? "［离线副本］" : "") + (item.Text ?? "");
                var body = Text(content, Ink);
                body.FontSize = 13.5;
                body.FontWeight = item.Priority == TodoPriority.Urgent ? FontWeights.Medium : FontWeights.Normal;
                body.TextWrapping = TextWrapping.Wrap;
                body.TextTrimming = TextTrimming.CharacterEllipsis;
                body.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
                body.LineHeight = BodyLineHeight;
                body.MaxHeight = BodyLineHeight * BodyLineLimit;
                body.ClipToBounds = true;
                titleRow.Children.Add(body);
                stack.Children.Add(titleRow);

                bool hasDue = item.Due.HasValue;
                bool hasRepeat = item.Repeat != RepeatRule.None;
                bool hasSource = !string.IsNullOrWhiteSpace(item.FromNoteTitle);
                if (hasDue || hasRepeat || hasSource)
                {
                    var meta = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
                    if (hasDue)
                    {
                        var timePanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                        timeClockIcon = VectorIcon(Clock, Subtle, 10.5);
                        timeClockIcon.Margin = new Thickness(0, 0, 3, 0);
                        timePanel.Children.Add(timeClockIcon);
                        timestamp.FontSize = 11.5;
                        timePanel.Children.Add(timestamp);
                        overduePill = new Border
                        {
                            CornerRadius = new CornerRadius(4),
                            Margin = new Thickness(0, 0, 8, 1),
                            VerticalAlignment = VerticalAlignment.Center,
                            Child = timePanel
                        };
                        meta.Children.Add(overduePill);
                    }
                    if (hasRepeat)
                    {
                        var repeatRow = new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(0, 0, 8, 1),
                            ToolTip = CardTip(TodoStore.RepeatLabel(item.Repeat))
                        };
                        var rIcon = VectorIcon(RepeatArrows, Subtle, 10.5);
                        rIcon.Margin = new Thickness(0, 0, 3, 0);
                        repeatRow.Children.Add(rIcon);
                        var rText = Text(TodoStore.RepeatLabel(item.Repeat), Subtle);
                        rText.FontSize = 11.5;
                        repeatRow.Children.Add(rText);
                        meta.Children.Add(repeatRow);
                    }
                    if (hasSource)
                    {
                        var noteRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                        var nIcon = VectorIcon(Note, Subtle, 10.5);
                        nIcon.Margin = new Thickness(0, 0, 3, 0);
                        noteRow.Children.Add(nIcon);
                        var nText = Text(item.FromNoteTitle.Trim(), Subtle);
                        nText.FontSize = 11.5;
                        nText.MaxWidth = 140;
                        nText.TextTrimming = TextTrimming.CharacterEllipsis;
                        noteRow.Children.Add(nText);
                        if (openNote != null && !string.IsNullOrWhiteSpace(item.FromNote))
                        {
                            var sourceBtn = CompactButton(noteRow, "打开来源便签", () => openNote(item.FromNote));
                            sourceBtn.Height = 18;
                            sourceBtn.Margin = new Thickness(0, 0, 4, 1);
                            sourceBtn.ToolTip = CardTip("打开来源便签：" + item.FromNoteTitle.Trim());
                            meta.Children.Add(sourceBtn);
                        }
                        else
                        {
                            noteRow.Margin = new Thickness(0, 0, 4, 1);
                            meta.Children.Add(noteRow);
                        }
                    }
                    stack.Children.Add(meta);
                }
            }

            ContextMenu menu = null;
            ContextMenu EnsureMenu()
            {
                if (menu != null) return menu;
                menu = CardActionMenu.Create(more, "待办操作");
                if (!item.Done && this.onTogglePin != null)
                {
                    menu.Items.Add(CardActionMenu.Item(item.Pinned ? "取消置顶" : "置顶待办",
                        VectorIcon(TitleBarButtons.PinnedGeometry, Muted, 13), () => this.onTogglePin(item)));
                }
                menu.Items.Add(CardActionMenu.Item("编辑待办", VectorIcon(Pencil, Muted, 14), edit));
                if (openNote != null && !string.IsNullOrWhiteSpace(item.FromNote))
                    menu.Items.Add(CardActionMenu.Item("打开来源便签", VectorIcon(Note, Muted, 14), () => openNote(item.FromNote)));
                menu.Items.Add(CardActionMenu.Item("删除待办", VectorIcon(Trash, Muted, 14),
                    () => TodoStore.Delete(item), danger: true));
                menu.Opened += (sender, args) => { SelectCard(); SetActionsVisible(true); };
                menu.Closed += (sender, args) => SetActionsVisible(IsMouseOver);
                more.ContextMenu = menu;
                return menu;
            }

            ToolTip = CreateDetailsTip(item);
            ToolTipService.SetInitialShowDelay(this, 400);

            void SelectCard() => select?.Invoke(item.Id);
            void ShowActions()
            {
                SelectCard();
                SetActionsVisible(true);
                EnsureMenu().IsOpen = true;
            }
            MouseEnter += (sender, args) =>
            {
                SetActionsVisible(true);
                HoverChanged?.Invoke(true);
            };
            MouseLeave += (sender, args) =>
            {
                SetActionsVisible(menu?.IsOpen == true);
                HoverChanged?.Invoke(false);
            };
            PreviewMouseLeftButtonDown += (sender, args) =>
            {
                SelectCard();
                if (args.ClickCount == 2 && edit != null && !IsInsideButton(args.OriginalSource as DependencyObject))
                {
                    args.Handled = true;
                    CloseActions();
                    Dispatcher.BeginInvoke(edit, System.Windows.Threading.DispatcherPriority.Input);
                }
            };
            MouseLeftButtonDown += (sender, args) => Focus();
            PreviewMouseRightButtonUp += (sender, args) =>
            {
                args.Handled = true;
                ShowActions();
            };
            GotKeyboardFocus += (sender, args) => SelectCard();
            more.Click += (sender, args) => ShowActions();
            KeyDown += (sender, args) =>
            {
                if (!IsKeyboardFocused || (args.Key != Key.Enter && args.Key != Key.Apps)) return;
                args.Handled = true;
                ShowActions();
            };
            SetSelected(highlighted);
            RefreshTime();
            SetActionsVisible(false);
        }

        private void ApplyGroupChrome(CardGroupPosition position)
        {
            switch (position)
            {
                case CardGroupPosition.First:
                    CornerRadius = new CornerRadius(10, 10, 0, 0);
                    BorderThickness = new Thickness(1, 1, 1, 0);
                    Margin = new Thickness(0);
                    break;
                case CardGroupPosition.Middle:
                    CornerRadius = new CornerRadius(0);
                    BorderThickness = new Thickness(1, 0, 1, 0);
                    Margin = new Thickness(0);
                    break;
                case CardGroupPosition.Last:
                    CornerRadius = new CornerRadius(0, 0, 10, 10);
                    BorderThickness = new Thickness(1, 0, 1, 1);
                    Margin = new Thickness(0, 0, 0, 7);
                    break;
                default:
                    CornerRadius = new CornerRadius(10);
                    BorderThickness = new Thickness(1);
                    Margin = new Thickness(0, 0, 0, 7);
                    break;
            }
        }

        internal void SetSelected(bool value)
        {
            isSelected = value;
            if (!item.Done && item.Priority == TodoPriority.Urgent)
                SetResourceReference(BackgroundProperty, value ? DesktopCardTheme.TodoUrgentRowHover : DesktopCardTheme.TodoUrgentRow);
            else if (!item.Done && item.Priority == TodoPriority.Important)
                SetResourceReference(BackgroundProperty, value ? DesktopCardTheme.TodoImportantRowHover : DesktopCardTheme.TodoImportantRow);
            else
                SetResourceReference(BackgroundProperty, value ? DesktopCardTheme.Tint : DesktopCardTheme.TodoCardSurface);
        }

        internal void CloseActions()
        {
            if (more.ContextMenu != null) more.ContextMenu.IsOpen = false;
        }

        private static bool IsInsideButton(DependencyObject source)
        {
            for (var current = source; current != null;
                current = current is Visual || current is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current))
                if (current is ButtonBase) return true;
            return false;
        }

        private void SetActionsVisible(bool visible)
        {
            // Never hide the due date on hover; swap the compact priority icon with the ellipsis in place.
            more.Visibility = visible ? Visibility.Visible : Visibility.Hidden;
            if (priorityMarker != null) priorityMarker.Visibility = visible ? Visibility.Hidden : Visibility.Visible;
        }

        internal void RefreshTime()
        {
            if (item.Done)
            {
                if (item.DoneAt is DateTime doneAt && doneAt != default)
                {
                    if (doneAt.Date == DateTime.Today) timestamp.Text = doneAt.ToString("HH:mm", CultureInfo.InvariantCulture);
                    else if (doneAt.Year == DateTime.Today.Year) timestamp.Text = doneAt.ToString("MM-dd", CultureInfo.InvariantCulture);
                    else timestamp.Text = doneAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                }
                else timestamp.Text = "";
                timestamp.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.Icon);
                return;
            }

            if (!item.Due.HasValue)
            {
                timestamp.Text = "";
                return;
            }

            bool overdue = item.IsOverdue;
            bool isToday = !overdue && item.Due.Value.Date == DateTime.Today;
            if (overdue)
            {
                timestamp.Text = FormatOverdue(item.Due.Value);
                timestamp.FontWeight = FontWeights.Medium;
                timestamp.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.Danger);
                if (overduePill != null)
                {
                    overduePill.Padding = new Thickness(5, 1, 5, 1);
                    overduePill.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.DangerTint);
                }
                if (timeClockIcon != null) timeClockIcon.Visibility = Visibility.Collapsed;
            }
            else
            {
                timestamp.Text = inTodayGroup && isToday
                    ? item.Due.Value.ToString("HH:mm", CultureInfo.InvariantCulture)
                    : Format(item.Due.Value);
                timestamp.FontWeight = isToday ? FontWeights.Medium : FontWeights.Normal;
                string colorKey = isToday ? DesktopCardTheme.Accent : DesktopCardTheme.Icon;
                timestamp.SetResourceReference(TextBlock.ForegroundProperty, colorKey);
                if (overduePill != null)
                {
                    overduePill.Padding = new Thickness(0);
                    overduePill.Background = Brushes.Transparent;
                }
                if (timeClockIcon != null)
                {
                    timeClockIcon.Visibility = Visibility.Visible;
                    ApplyStroke(timeClockIcon, colorKey);
                }
            }
            SetSelected(isSelected);
        }

        private static void ApplyStroke(UIElement element, string resource)
        {
            if (element is System.Windows.Shapes.Shape shape) shape.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, resource);
            else if (element is Viewbox box && box.Child is Panel panel)
                foreach (var child in panel.Children)
                    if (child is System.Windows.Shapes.Shape childShape)
                        childShape.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, resource);
        }

        private static RoundedToolTip CreateDetailsTip(TodoItem item)
        {
            var rows = new List<(string Label, DateTime? Value)> { ("创建时间", item.Created) };
            if (item.Done) rows.Add(("完成时间", item.DoneAt));
            else
            {
                if (item.Due.HasValue) rows.Add(("提醒时间", item.Due));
                if (item.Repeat != RepeatRule.None && item.DoneAt.GetValueOrDefault() != default)
                    rows.Add(("上次完成", item.DoneAt));
            }
            return RecordedTimeTip.Create(rows);
        }

        private static RoundedToolTip CardTip(object content)
        {
            var tip = new RoundedToolTip { Content = content };
            DesktopCardTheme.UseOn(tip);
            tip.SetResourceReference(Control.BackgroundProperty, DesktopCardTheme.Surface);
            tip.SetResourceReference(Control.BorderBrushProperty, DesktopCardTheme.Line);
            tip.SetResourceReference(Control.ForegroundProperty, DesktopCardTheme.Ink);
            return tip;
        }

        private Button CreateCompletionButton(TodoItem target)
        {
            bool wasDone = target.Done;
            DateTime? previousDue = target.Due;
            var box = new Border
            {
                Width = 15,
                Height = 15,
                CornerRadius = new CornerRadius(3.5),
                BorderThickness = new Thickness(1.25)
            };
            if (wasDone)
            {
                box.SetResourceReference(BackgroundProperty, DesktopCardTheme.TodoCheckDoneFill);
                box.SetResourceReference(BorderBrushProperty, DesktopCardTheme.TodoCheckDoneBorder);
                box.Child = VectorIcon(Checkmark, size: 9.5, themedStroke: DesktopCardTheme.Accent);
            }
            else
            {
                string rim = target.Priority == TodoPriority.Urgent ? DesktopCardTheme.TodoUrgentRail
                    : target.Priority == TodoPriority.Important ? DesktopCardTheme.TodoImportantRail
                    : DesktopCardTheme.TodoCheckBorder;
                box.SetResourceReference(BackgroundProperty, DesktopCardTheme.TodoCardSurface);
                box.SetResourceReference(BorderBrushProperty, rim);
            }
            var toggle = CompactButton(box, wasDone ? "恢复待办" : "完成待办", () =>
            {
                if (target.Done != wasDone || target.Due != previousDue) return;
                if (onToggleDone != null) onToggleDone(target);
                else TodoStore.SetDone(target, !wasDone);
            });
            toggle.Width = 19;
            toggle.Height = 19;
            return toggle;
        }

        private static Geometry CreateMoreDots()
        {
            var geometry = Geometry.Parse(
                "M3,2 A1,1 0 1 0 1,2 A1,1 0 1 0 3,2 Z M7,2 A1,1 0 1 0 5,2 A1,1 0 1 0 7,2 Z M11,2 A1,1 0 1 0 9,2 A1,1 0 1 0 11,2 Z");
            geometry.Freeze();
            return geometry;
        }

        private static Path CreateMoreDotsIcon()
        {
            var path = new Path
            {
                Data = MoreDots,
                Width = 11,
                Height = 4,
                Stretch = Stretch.Uniform,
                IsHitTestVisible = false
            };
            path.SetResourceReference(Shape.FillProperty, DesktopCardTheme.Icon);
            return path;
        }

        private static Button CompactButton(UIElement content, string name, Action action)
        {
            var button = new Button
            {
                Content = content, Height = 18, Padding = new Thickness(0), Template = QuietButtonTemplate,
                FocusVisualStyle = null, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, ToolTip = CardTip(name)
            };
            if (action != null) button.Click += (sender, args) => action();
            AutomationProperties.SetName(button, name);
            return button;
        }

        private static ControlTemplate CreateQuietButtonTemplate()
        {
            var hitArea = new FrameworkElementFactory(typeof(Border), "HitArea");
            hitArea.SetValue(BackgroundProperty, Brushes.Transparent);
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.ContentProperty, new TemplateBindingExtension(ContentControl.ContentProperty));
            presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            hitArea.AppendChild(presenter);
            var template = new ControlTemplate(typeof(Button)) { VisualTree = hitArea };
            var pressed = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
            pressed.Setters.Add(new Setter(OpacityProperty, 0.72d, "HitArea"));
            template.Triggers.Add(pressed);
            return template;
        }

        private static string FormatFull(DateTime value) => value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

        private static string FormatOverdue(DateTime value)
        {
            DateTime today = DateTime.Today;
            if (value.Date == today) return "已过期 " + value.ToString("HH:mm", CultureInfo.InvariantCulture);
            if (value.Date == today.AddDays(-1)) return "昨天 " + value.ToString("HH:mm", CultureInfo.InvariantCulture);
            if (value.Year == today.Year) return value.ToString("M月d日 HH:mm", CultureInfo.InvariantCulture);
            return FormatFull(value);
        }

        private static string Format(DateTime value)
        {
            DateTime today = DateTime.Today;
            if (value.Date == today) return "今天 " + value.ToString("HH:mm", CultureInfo.InvariantCulture);
            if (value.Date == today.AddDays(1)) return "明天 " + value.ToString("HH:mm", CultureInfo.InvariantCulture);
            if (value.Date > today && value.Date < today.AddDays(7))
                return value.ToString("ddd HH:mm", CultureInfo.GetCultureInfo("zh-CN"));
            if (value.Year == today.Year) return value.ToString("M月d日 HH:mm", CultureInfo.InvariantCulture);
            return FormatFull(value);
        }
    }
}
