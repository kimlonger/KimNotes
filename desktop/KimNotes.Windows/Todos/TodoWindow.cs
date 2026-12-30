using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using KimNotes.utils;
using KimNotes.Windows.Presentation;
using KimNotes.Windows.Settings;
using static KimNotes.Windows.Todos.TodoAppearance;

namespace KimNotes.Windows.Todos
{
    internal sealed partial class TodoWindow : FeatureWindow
    {
        private readonly DispatcherTimer searchDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        private readonly DispatcherTimer toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        private readonly TextBox search = new TextBox();
        private readonly ViewTab allTabButton;
        private readonly ViewTab todayTabButton;
        private readonly Border toastBar;
        private readonly TextBlock toastMessage;
        private readonly TodoRows cards;
        private readonly ScrollViewer viewport;
        private readonly Dictionary<int, TodoCard> visibleCards = new Dictionary<int, TodoCard>();
        private readonly Dictionary<int, (CardGroupPosition Position, bool InTodayGroup)> rowLayout = new Dictionary<int, (CardGroupPosition, bool)>();
        private readonly Action<string> openSourceNote;
        private readonly DispatcherTimer statusTimer;
        private List<object> currentRows;
        private Action undoAction;
        private bool closed, refreshQueued, locatingItem;
        private bool completedExpanded;
        private bool todayTabActive;
        private int highlighted = -1;
        private TodoCard hoveredCard;
        private long displayedScope = TodoStore.CurrentScopeVersion();

        internal TodoWindow(Action<string> openSourceNote = null) : base("待办清单", 316, 456, titleHeight: 32)
        {
            this.openSourceNote = openSourceNote;
            MinWidth = 300;
            MinHeight = 340;
            todayTabActive = string.Equals(InitConfig.TodoViewTab, "today", StringComparison.OrdinalIgnoreCase);

            var pin = TitleBarButtons.CreatePin("置顶待办清单");
            AddCaptionButton(pin);
            AutomationProperties.SetItemStatus(pin, "未置顶");
            pin.Click += (sender, args) =>
            {
                bool pinned = !(topmostBeforePreview ?? Topmost);
                if (topmostBeforePreview.HasValue) topmostBeforePreview = pinned;
                else Topmost = pinned;
                pin.IsChecked = pinned;
                AutomationProperties.SetItemStatus(pin, pinned ? "已置顶" : "未置顶");
            };

            var addButton = TitleBarButtons.CreateAdd("新增待办", () => AddTodo());
            addButton.ToolTip = "新增待办（Ctrl + Enter）";
            AddCaptionButton(addButton);

            var host = new Grid();
            var layout = new DockPanel { Margin = new Thickness(10, 9, 10, 9) };
            var searchBar = SearchField.Create(search, "搜索待办");
            searchBar.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.TodoCardLine);
            DockPanel.SetDock(searchBar, Dock.Top);
            layout.Children.Add(searchBar);

            var tabBar = new Grid { Height = 31, Margin = new Thickness(0, 7, 0, 8) };
            var rule = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom };
            rule.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.TodoRowSeparator);
            tabBar.Children.Add(rule);
            var tabs = new UniformGrid { Columns = 2 };
            allTabButton = new ViewTab("全部", () => SetTab(false));
            todayTabButton = new ViewTab("今日", () => SetTab(true));
            tabs.Children.Add(allTabButton);
            tabs.Children.Add(todayTabButton);
            tabBar.Children.Add(tabs);
            DockPanel.SetDock(tabBar, Dock.Top);
            layout.Children.Add(tabBar);

            cards = new TodoRows(this);
            viewport = cards.Viewport;
            viewport.ScrollChanged += (sender, args) =>
            {
                if (!closed && !locatingItem && displayedScope != TodoStore.CurrentScopeVersion()) ResetScope();
            };
            layout.Children.Add(cards);
            host.Children.Add(layout);

            (toastBar, toastMessage) = CreateUndoToast();
            host.Children.Add(toastBar);
            Body.Content = host;

            var add = new RoutedCommand();
            InputBindings.Add(new KeyBinding(add, Key.Enter, ModifierKeys.Control));
            CommandBindings.Add(new CommandBinding(add, (sender, args) => AddTodo()));

            PreviewKeyDown += (sender, args) =>
            {
                if (args.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control &&
                    !search.IsKeyboardFocusWithin && undoAction != null)
                {
                    args.Handled = true;
                    ExecuteUndo();
                }
            };

            searchDelay.Tick += (sender, args) =>
            {
                searchDelay.Stop();
                if (!closed) Render(false);
            };
            toastTimer.Tick += (sender, args) => HideToast();
            search.TextChanged += (sender, args) =>
            {
                searchDelay.Stop();
                if (search.IsKeyboardFocusWithin && search.Text.Length != 0 && !locatingItem) searchDelay.Start();
                else Render(false);
            };
            TodoStore.Changed += QueueRefresh;
            TodoStore.ScopeChanged += ResetScope;
            statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            statusTimer.Tick += (sender, args) =>
            {
                foreach (var card in visibleCards.Values) card.RefreshTime();
            };
            void UpdateStatusTimer()
            {
                if (closed) return;
                bool active = IsVisible && WindowState != WindowState.Minimized;
                if (active)
                {
                    if (!statusTimer.IsEnabled)
                    {
                        foreach (var card in visibleCards.Values) card.RefreshTime();
                        statusTimer.Start();
                    }
                }
                else statusTimer.Stop();
            }
            IsVisibleChanged += (sender, args) => UpdateStatusTimer();
            StateChanged += (sender, args) => UpdateStatusTimer();
            statusTimer.Start();
            ConnectEdgeDock();
            Closed += (sender, args) =>
            {
                closed = true;
                statusTimer.Stop();
                searchDelay.Stop();
                toastTimer.Stop();
                undoAction = null;
                TodoStore.Changed -= QueueRefresh;
                TodoStore.ScopeChanged -= ResetScope;
                cards.ItemsSource = null;
                currentRows?.Clear();
                currentRows = null;
                cards.Detach();
                visibleCards.Clear();
                rowLayout.Clear();
                hoveredCard = null;
                CommandBindings.Clear();
                InputBindings.Clear();
                Body.Content = null;
            };
            Render(false);
        }

        private sealed class ViewTab : Button
        {
            private readonly TextBlock number = new TextBlock { FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center };
            private readonly Border badge = new Border
            {
                MinWidth = 16, Height = 16, CornerRadius = new CornerRadius(8), Padding = new Thickness(4.5, 0, 4.5, 0),
                Margin = new Thickness(4.5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center
            };
            private readonly Border marker = new Border
            {
                Height = 2, CornerRadius = new CornerRadius(1), VerticalAlignment = VerticalAlignment.Bottom, Opacity = 0.65
            };

            internal ViewTab(string label, Action click)
            {
                Cursor = Cursors.Hand;
                AutomationProperties.SetName(this, label + "待办");
                Click += (sender, args) => click();

                // Make the entire half clickable, while the indicator follows the label width.
                Template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
                var hitArea = new Grid { Background = Brushes.Transparent };
                var group = new Grid { HorizontalAlignment = HorizontalAlignment.Center };
                var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var caption = new TextBlock { Text = label, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
                badge.Child = number;
                row.Children.Add(caption);
                row.Children.Add(badge);
                marker.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.Accent);
                group.Children.Add(row);
                group.Children.Add(marker);
                hitArea.Children.Add(group);
                Content = hitArea;
                MouseEnter += (sender, args) => caption.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.Accent);
                MouseLeave += (sender, args) => caption.ClearValue(TextBlock.ForegroundProperty);
            }

            internal void Update(int count, bool selected)
            {
                SetResourceReference(ForegroundProperty, selected ? DesktopCardTheme.Accent : DesktopCardTheme.Icon);
                FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
                marker.Visibility = selected ? Visibility.Visible : Visibility.Hidden;
                badge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
                badge.SetResourceReference(Border.BackgroundProperty, selected ? DesktopCardTheme.Accent : DesktopCardTheme.TodoRowSeparator);
                number.SetResourceReference(TextBlock.ForegroundProperty, selected ? DesktopCardTheme.PrimaryInk : DesktopCardTheme.Icon);
                number.Text = count.ToString(CultureInfo.CurrentCulture);
                AutomationProperties.SetItemStatus(this, selected ? "已选中" : "");
            }
        }

        private void SetTab(bool today)
        {
            if (todayTabActive == today) return;
            todayTabActive = today;
            InitConfig.SaveTodoViewTab(today ? "today" : "all");
            Render(false);
        }

        private (Border Bar, TextBlock Message) CreateUndoToast()
        {
            var dock = new DockPanel();
            var undo = new Button
            {
                Content = "撤销",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand,
                FocusVisualStyle = null,
                Padding = new Thickness(8, 2, 2, 2),
                Template = TodoCalendarPopup.CreateHoverCellTemplate(5)
            };
            undo.SetResourceReference(Control.ForegroundProperty, DesktopCardTheme.TodoToastAction);
            undo.Click += (sender, args) => ExecuteUndo();
            DockPanel.SetDock(undo, Dock.Right);
            dock.Children.Add(undo);

            var msg = Text("", Ink);
            msg.FontSize = 12;
            msg.TextTrimming = TextTrimming.CharacterEllipsis;
            msg.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.TodoToastInk);
            dock.Children.Add(msg);

            var bar = new Border
            {
                Visibility = Visibility.Collapsed,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(12, 0, 12, 12),
                Padding = new Thickness(11, 7, 9, 7),
                CornerRadius = new CornerRadius(9),
                Child = dock
            };
            bar.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.TodoToastSurface);
            return (bar, msg);
        }

        private void ShowToast(string message, Action undo)
        {
            if (closed) return;
            undoAction = undo;
            toastMessage.Text = message;
            toastBar.Visibility = Visibility.Visible;
            toastTimer.Stop();
            toastTimer.Start();
        }

        private void HideToast()
        {
            toastTimer.Stop();
            undoAction = null;
            toastBar.Visibility = Visibility.Collapsed;
        }

        private void ExecuteUndo()
        {
            var action = undoAction;
            HideToast();
            action?.Invoke();
        }

        internal void ShowTodo(int id)
        {
            Reveal();
            if (id < 0) return;
            if (visibleCards.TryGetValue(id, out var visible))
            {
                OnCardSelected(id);
                visible.BringIntoView();
                return;
            }

            locatingItem = true;
            try
            {
                highlighted = id;
                var target = TodoStore.Find(id);
                if (target != null)
                {
                    if (target.Done) completedExpanded = true;
                    if (todayTabActive && !IsInTodayBucket(target)) todayTabActive = false;
                }
                if (search.Text.Length != 0) search.Clear();
                else Render(true);
                cards.Reveal(id);
                viewport.UpdateLayout();
                SelectedCard()?.BringIntoView();
            }
            finally { locatingItem = false; }
        }

        private static bool IsInTodayBucket(TodoItem item)
        {
            if (item.Done) return item.DoneAt?.Date == DateTime.Today;
            return item.IsOverdue || item.Due?.Date == DateTime.Today;
        }

        private void OnCardSelected(int id)
        {
            if (id == highlighted || !visibleCards.ContainsKey(id)) return;
            var previousHighlight = VisibleHighlight();
            var previousSelection = SelectedCard();
            highlighted = id;
            previousSelection?.CloseActions();
            UpdateHighlight(previousHighlight);
        }

        private void OnCardHoverChanged(int id, TodoCard card, bool isHovered)
        {
            if (!visibleCards.TryGetValue(id, out var current) || current != card || (!isHovered && hoveredCard != card))
                return;
            var previous = VisibleHighlight();
            hoveredCard = isHovered ? card : null;
            UpdateHighlight(previous);
        }

        private TodoCard SelectedCard() => visibleCards.TryGetValue(highlighted, out var card) ? card : null;

        private TodoCard VisibleHighlight() => hoveredCard ?? SelectedCard();

        private void UpdateHighlight(TodoCard previous)
        {
            var current = VisibleHighlight();
            if (previous == current) return;
            previous?.SetSelected(false);
            current?.SetSelected(true);
        }

        private void QueueRefresh()
        {
            if (closed || refreshQueued) return;
            refreshQueued = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                refreshQueued = false;
                if (!closed) Render(true);
            }));
        }

        private void ResetScope()
        {
            if (!Dispatcher.CheckAccess())
            {
                if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(new Action(ResetScope));
                return;
            }
            var current = TodoStore.CurrentScopeVersion();
            if (closed || displayedScope == current) return;
            displayedScope = current;
            HideToast();
            foreach (var card in visibleCards.Values) card.CloseActions();
            highlighted = -1;
            completedExpanded = false;
            if (search.Text.Length != 0) search.Clear();
            else Render(false);
        }

        private void Render(bool preservePosition)
        {
            if (searchDelay.IsEnabled) return;
            double offset = preservePosition ? viewport.VerticalOffset : 0;
            string term = search.Text.Trim();
            var rows = new List<object>();
            rowLayout.Clear();
            int allActiveTotal = 0;
            int todayActiveTotal = 0;
            try
            {
                var allActive = TodoStore.Active();
                allActiveTotal = allActive.Count;
                todayActiveTotal = allActive.Count(t => t.IsOverdue || t.Due?.Date == DateTime.Today);

                var filteredActive = term.Length > 0
                    ? allActive.Where(t => Matches(t, term)).ToList()
                    : allActive;

                if (todayTabActive)
                {
                    var overdue = filteredActive.Where(t => t.IsOverdue).ToList();
                    var today = filteredActive.Where(t => !t.IsOverdue && t.Due?.Date == DateTime.Today).ToList();

                    if (overdue.Count > 0)
                        AppendGroup(rows, "已逾期 " + overdue.Count, DesktopCardTheme.Danger, overdue, false,
                            new Action(() => MoveOverdueToToday(overdue)));
                    if (today.Count > 0)
                        AppendGroup(rows, "今天 " + today.Count, DesktopCardTheme.Accent, today, true);
                    if (overdue.Count == 0 && today.Count == 0)
                        rows.Add(new EmptyStateRow(term.Length == 0 ? "今天已全部清零" : "没有匹配的今日待办"));

                    var doneToday = TodoStore.Done().Where(t => t.DoneAt?.Date == DateTime.Today).ToList();
                    if (term.Length > 0) doneToday.RemoveAll(t => !Matches(t, term));
                    if (doneToday.Count > 0)
                    {
                        rows.Add(new GroupHeaderRow("今日完成 " + doneToday.Count, DesktopCardTheme.Icon, true, null));
                        if (completedExpanded) AppendCards(rows, doneToday, false);
                    }
                }
                else
                {
                    var overdue = filteredActive.Where(t => t.IsOverdue).ToList();
                    var today = filteredActive.Where(t => !t.IsOverdue && t.Due?.Date == DateTime.Today).ToList();
                    var upcoming = filteredActive.Where(t => !t.IsOverdue && t.Due.HasValue && t.Due.Value.Date > DateTime.Today).ToList();
                    var backlog = filteredActive.Where(t => !t.Due.HasValue).ToList();

                    if (overdue.Count > 0)
                        AppendGroup(rows, "已逾期 " + overdue.Count, DesktopCardTheme.Danger, overdue, false,
                            new Action(() => MoveOverdueToToday(overdue)));
                    if (today.Count > 0)
                        AppendGroup(rows, "今天 " + today.Count, DesktopCardTheme.Accent, today, true);
                    if (upcoming.Count > 0)
                        AppendGroup(rows, "即将到来 " + upcoming.Count, DesktopCardTheme.Icon, upcoming, false);
                    if (backlog.Count > 0)
                        AppendGroup(rows, "待安排 " + backlog.Count, DesktopCardTheme.Icon, backlog, false);

                    if (filteredActive.Count == 0)
                        rows.Add(new EmptyStateRow(term.Length == 0 ? "暂无进行中的待办" : "没有匹配的进行中待办"));

                    int completedCount = TodoStore.CompletedCount;
                    if (completedCount > 0)
                    {
                        var completed = completedExpanded ? TodoStore.Done() : null;
                        if (term.Length > 0)
                        {
                            completed?.RemoveAll(t => !Matches(t, term));
                            completedCount = completed?.Count ?? TodoStore.All.Count(t => t.Done && Matches(t, term));
                        }
                        rows.Add(new GroupHeaderRow("已完成 " + completedCount, DesktopCardTheme.Icon, true, null));
                        if (completed != null)
                        {
                            if (completed.Count > 0) AppendCards(rows, completed, false);
                            else rows.Add(new EmptyStateRow(term.Length == 0 ? "暂无已完成待办" : "没有匹配的已完成待办"));
                        }
                    }
                }
            }
            catch (Exception error) when (error is IOException || error is InvalidDataException || error is UnauthorizedAccessException)
            {
                rows.Clear();
                rows.Add(new EmptyStateRow(error.Message));
            }

            allTabButton.Update(allActiveTotal, !todayTabActive);
            todayTabButton.Update(todayActiveTotal, todayTabActive);
            foreach (var card in visibleCards.Values) card.CloseActions();
            hoveredCard = null;
            visibleCards.Clear();
            var previousRows = currentRows;
            currentRows = rows;
            cards.ItemsSource = rows;
            previousRows?.Clear();
            viewport.ScrollToVerticalOffset(offset);
        }

        private void AppendGroup(List<object> rows, string title, string colorKey, List<TodoItem> items,
            bool inTodayGroup, Action headerAction = null)
        {
            rows.Add(new GroupHeaderRow(title, colorKey, false, headerAction));
            AppendCards(rows, items, inTodayGroup);
        }

        private void AppendCards(List<object> rows, List<TodoItem> items, bool inTodayGroup)
        {
            int count = items.Count;
            for (int i = 0; i < count; i++)
            {
                var pos = count == 1 ? CardGroupPosition.Single
                    : i == 0 ? CardGroupPosition.First
                    : i == count - 1 ? CardGroupPosition.Last
                    : CardGroupPosition.Middle;
                rowLayout[items[i].Id] = (pos, inTodayGroup);
                rows.Add(items[i]);
            }
        }

        private void HandleToggleDone(TodoItem item)
        {
            bool wasDone = item.Done;
            DateTime? previousDue = item.Due;
            bool wasRepeating = item.Repeat != RepeatRule.None && item.Due.HasValue;
            int id = item.Id;
            string preview = ShortText(item.Text);
            if (!TodoStore.SetDone(item, !wasDone)) return;
            if (!wasDone)
            {
                if (wasRepeating)
                {
                    DateTime? advancedDue = item.Due;
                    ShowToast("已完成本次「" + preview + "」", () =>
                    {
                        var current = TodoStore.Find(id);
                        if (current != null && current.Due == advancedDue)
                            TodoStore.SetDue(current, previousDue);
                    });
                }
                else
                {
                    ShowToast("已完成「" + preview + "」", () =>
                    {
                        var current = TodoStore.Find(id);
                        if (current != null && current.Done) TodoStore.SetDone(current, false);
                    });
                }
            }
        }

        private void TogglePin(TodoItem item)
        {
            TodoStore.SaveDetails(item, item.Text, item.Due, item.Repeat, item.Priority, !item.Pinned);
        }

        private void MoveOverdueToToday(List<TodoItem> overdue)
        {
            var snapshots = new List<(int Id, DateTime? OldDue, DateTime NewDue)>();
            var candidate = TodoEditor.NextRoundedTime(DateTime.Now.AddHours(1));
            var endOfToday = DateTime.Today.AddHours(23).AddMinutes(55);
            if (candidate.Date > DateTime.Today) candidate = endOfToday;

            foreach (var item in overdue)
            {
                var current = TodoStore.Find(item.Id);
                if (current == null || current.Done || !current.IsOverdue) continue;
                var oldDue = current.Due;
                TodoStore.SetDue(current, candidate);
                snapshots.Add((current.Id, oldDue, candidate));
            }
            if (snapshots.Count == 0) return;
            ShowToast(string.Format(CultureInfo.InvariantCulture, "已将 {0} 条移至今日 {1:HH:mm}", snapshots.Count, candidate), () =>
            {
                foreach (var snap in snapshots)
                {
                    var current = TodoStore.Find(snap.Id);
                    if (current != null && current.Due == snap.NewDue) TodoStore.SetDue(current, snap.OldDue);
                }
            });
        }

        private static string ShortText(string text)
        {
            string clean = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            return clean.Length <= 11 ? clean : clean.Substring(0, 11) + "…";
        }

        private static bool Matches(TodoItem item, string term) =>
            Contains(item.Text, term) || Contains(item.FromNoteTitle, term);

        private static bool Contains(string value, string term) =>
            value?.IndexOf(term, StringComparison.CurrentCultureIgnoreCase) >= 0;

        private sealed class GroupHeaderRow
        {
            internal readonly string Label;
            internal readonly string ColorKey;
            internal readonly bool WithCompletedToggle;
            internal readonly Action HeaderAction;
            internal GroupHeaderRow(string label, string colorKey, bool withCompletedToggle, Action headerAction)
            {
                Label = label;
                ColorKey = colorKey;
                WithCompletedToggle = withCompletedToggle;
                HeaderAction = headerAction;
            }
        }

        private sealed class EmptyStateRow
        {
            internal readonly string Label;
            internal EmptyStateRow(string label) => Label = label;
        }

        private UIElement BuildGroupHeader(GroupHeaderRow row)
        {
            Button rightButton = row.WithCompletedToggle
                ? CreateCompletedToggle()
                : row.HeaderAction != null ? CreateHeaderActionButton("移至今日", row.HeaderAction) : null;
            return GroupHeader(row.Label, row.ColorKey, rightButton, row.WithCompletedToggle);
        }

        private static UIElement GroupHeader(string label, string colorKey, Button rightAction = null, bool topSpacer = false)
        {
            var header = new DockPanel { Margin = new Thickness(2, topSpacer ? 7 : 2, 2, 4), Height = 22 };
            if (rightAction != null) header.Children.Add(rightAction);
            var title = Text(label, Muted);
            title.SetResourceReference(TextBlock.ForegroundProperty, colorKey);
            title.FontSize = 11.5;
            title.FontWeight = FontWeights.SemiBold;
            header.Children.Add(title);
            return header;
        }

        private static Button CreateHeaderActionButton(string label, Action action)
        {
            var btn = new Button
            {
                Content = label,
                FontSize = 11.5,
                FontWeight = FontWeights.Medium,
                Height = 22,
                Padding = new Thickness(5, 0, 2, 0),
                Cursor = Cursors.Hand,
                FocusVisualStyle = null,
                Template = TodoCalendarPopup.CreateHoverCellTemplate(5)
            };
            btn.SetResourceReference(Control.ForegroundProperty, DesktopCardTheme.Accent);
            btn.Click += (sender, args) => action();
            AutomationProperties.SetName(btn, label);
            DockPanel.SetDock(btn, Dock.Right);
            return btn;
        }

        private static UIElement EmptyState(string label)
        {
            var info = Text(label, Muted);
            info.FontSize = 12.5;
            info.HorizontalAlignment = HorizontalAlignment.Center;
            var card = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 22, 12, 22),
                Margin = new Thickness(0, 2, 0, 8),
                Child = info
            };
            card.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.TodoCardSurface);
            card.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.TodoCardLine);
            return card;
        }

        private TodoCard CreateCard(TodoItem item)
        {
            var meta = rowLayout.TryGetValue(item.Id, out var info) ? info : (CardGroupPosition.Single, false);
            var card = new TodoCard(item, item.Id == highlighted && hoveredCard == null,
                () => EditTodo(item), openSourceNote, OnCardSelected,
                meta.Item1, meta.Item2, HandleToggleDone, TogglePin);
            card.HoverChanged += isHovered => OnCardHoverChanged(item.Id, card, isHovered);
            visibleCards[item.Id] = card;
            return card;
        }

        private void ReleaseCard(int id, TodoCard card)
        {
            card.CloseActions();
            if (hoveredCard == card)
            {
                hoveredCard = null;
                SelectedCard()?.SetSelected(true);
            }
            if (visibleCards.TryGetValue(id, out var current) && current == card) visibleCards.Remove(id);
        }

        private Button CreateCompletedToggle()
        {
            var toggle = Button("", () =>
            {
                completedExpanded = !completedExpanded;
                Render(true);
            });
            string label = completedExpanded ? "收起" : "展开";
            string glyph = completedExpanded ? "M7,15 L12,10 L17,15" : Chevron;
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(Text(label, Subtle));
            var chevron = VectorIcon(glyph, Subtle, 10);
            chevron.Margin = new Thickness(3, 0, 0, 0);
            content.Children.Add(chevron);
            toggle.Content = content;
            toggle.FontSize = 11.5;
            toggle.Background = toggle.BorderBrush = Brushes.Transparent;
            toggle.Height = 22;
            toggle.Padding = new Thickness(4, 0, 0, 0);
            AutomationProperties.SetName(toggle, label + "已完成待办");
            DockPanel.SetDock(toggle, Dock.Right);
            return toggle;
        }

        private void AddTodo()
        {
            CloseEdgeTab();
            var editor = new TodoEditor("");
            editor.Confirmed += (sender, args) =>
            {
                var item = TodoStore.AddDetailed(editor.TodoText, editor.Due, editor.Repeat, editor.Priority, false);
                if (!closed)
                {
                    highlighted = item.Id;
                    if (todayTabActive && !IsInTodayBucket(item))
                    {
                        todayTabActive = false;
                        InitConfig.SaveTodoViewTab("all");
                    }
                }
            };
            editor.ShowBeside(this);
        }

        private void EditTodo(TodoItem item)
        {
            var id = item.Id;
            if (!ReferenceEquals(item, TodoStore.Find(id))) return;
            CloseEdgeTab();
            var existing = Application.Current.Windows.OfType<TodoEditor>()
                .FirstOrDefault(editor => editor.EditingId == id && editor.AppliesToCurrentScope);
            if (existing != null)
            {
                if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
                existing.Activate();
                return;
            }

            var original = (item.Created, item.Text, item.Due, item.Repeat, item.Priority);
            var editorWindow = new TodoEditor(item.Text, item.Due, item.Repeat, true, false, item.Priority, item.Created) { EditingId = id };
            editorWindow.Confirmed += (sender, args) =>
            {
                var current = TodoStore.Find(id);
                if (current == null || (current.Created, current.Text, current.Due, current.Repeat, current.Priority) != original)
                {
                    args.Cancel = true;
                    editorWindow.ReportFailure("这条待办已更新，请从清单重新打开。");
                    return;
                }
                TodoStore.SaveDetails(current, editorWindow.TodoText, editorWindow.Due, editorWindow.Repeat,
                    editorWindow.Priority, current.Pinned);
            };
            editorWindow.ShowBeside(this);
        }
    }
}
