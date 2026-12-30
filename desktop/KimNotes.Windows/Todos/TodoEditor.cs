using System;
using System.IO;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using KimNotes.utils;
using KimNotes.Windows.Presentation;
using static KimNotes.Windows.Todos.TodoAppearance;
using KimNotes.Windows.Settings;

namespace KimNotes.Windows.Todos
{
    internal sealed class TodoEditor : FeatureWindow
    {
        private const int Later = 0, Tomorrow = 1, NoReminder = 2, Custom = 3;
        private const double CreationTimeHeight = 20;
        private readonly bool timeOnly;
        private readonly bool placeNextToAnchor;
        private readonly bool showCreationTime;
        private readonly long scopeAtOpen = TodoStore.CurrentScopeVersion();
        private bool closed;
        private bool updatingFields;
        private readonly TextBox content;
        private readonly Button dateButton;
        private readonly TextBlock dateLabel;
        private readonly TextBox time = new TextBox
        {
            MaxLength = 5,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(0)
        };
        private readonly TodoCalendarPopup calendarPopup;
        private readonly TodoTimePickerPopup timePopup;
        private readonly TextBlock status = Text("", Alert);
        private readonly RadioButton[] presets = new RadioButton[4];
        private readonly Grid customFields = new Grid();
        private readonly Border scheduleCard;
        private readonly TextBlock reminderValue = Text("", Accent);
        private readonly Button repeatButton;
        private DateTime selectedDate = DateTime.Today.AddDays(1);
        private RepeatRule repeatChoice;
        private int presetChoice;

        internal string TodoText => content.Text.Trim();
        internal DateTime? Due { get; private set; }
        internal RepeatRule Repeat { get; private set; }
        internal TodoPriority Priority { get; private set; }
        internal int? EditingId { get; set; }
        internal bool AppliesToCurrentScope => scopeAtOpen == TodoStore.CurrentScopeVersion();
        internal event EventHandler<CancelEventArgs> Confirmed;

        internal TodoEditor(string initialText, DateTime? due = null, RepeatRule repeat = RepeatRule.None,
            bool editing = false, bool timeOnly = false)
            : this(initialText, due, repeat, editing, timeOnly,
                editing || timeOnly ? TodoPriority.Normal : InitConfig.TodoDefaultPriority, null) { }

        internal TodoEditor(string initialText, DateTime? due, RepeatRule repeat, bool editing, bool timeOnly,
            TodoPriority priority, DateTime? created)
            : base(timeOnly ? "设置提醒" : editing ? "编辑待办" : "新增待办", 316,
                ComputeHeight(timeOnly, editing && !timeOnly && created.HasValue && created.Value != default), titleHeight: 32)
        {
            this.timeOnly = timeOnly;
            placeNextToAnchor = !editing && !timeOnly;
            showCreationTime = editing && !timeOnly && created.HasValue && created.Value != default;
            WindowStartupLocation = placeNextToAnchor ? WindowStartupLocation.Manual : WindowStartupLocation.CenterOwner;
            MinWidth = Width;
            MinHeight = Height;
            Priority = priority;
            repeatChoice = repeat;

            var layout = new DockPanel { Margin = new Thickness(12, 10, 12, 12) };
            var footer = CreateFooter(editing, created);
            DockPanel.SetDock(footer, Dock.Bottom);
            layout.Children.Add(footer);

            var controls = new StackPanel();
            content = new TextBox
            {
                Text = initialText ?? "", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };

            if (!timeOnly) controls.Children.Add(CreatePriorityOptions());
            controls.Children.Add(CreateReminderHeader());
            controls.Children.Add(CreateReminderOptions());

            repeatButton = CreateRepeatMenu();
            (dateButton, dateLabel) = CreateDateField();
            calendarPopup = new TodoCalendarPopup(dateButton, OnCalendarDatePicked);
            var timeField = CreateTimeField(out var timeTrigger);
            timePopup = new TodoTimePickerPopup(timeTrigger, OnTimePicked);

            scheduleCard = CreateScheduleCard(dateButton, timeField, repeatButton);
            controls.Children.Add(scheduleCard);

            if (!timeOnly)
            {
                DockPanel.SetDock(controls, Dock.Bottom);
                layout.Children.Add(controls);

                var field = Field(content, "要做什么？", 112, true);
                content.Padding = new Thickness(8, 7, 7, 6);
                field.Height = double.NaN;
                field.MinHeight = 108;
                field.CornerRadius = new CornerRadius(9);
                field.Margin = new Thickness(0, 0, 0, 14);
                layout.Children.Add(field);
            }
            else
            {
                layout.Children.Add(controls);
            }

            Body.Content = layout;

            var tomorrowDefault = DateTime.Today.AddDays(1) + InitConfig.TodoTomorrowTime;
            SetDateAndTime(due ?? tomorrowDefault);
            int selected = due.HasValue
                ? (due.Value == tomorrowDefault ? Tomorrow : Custom)
                : (editing ? NoReminder : (!timeOnly && InitConfig.TodoDefaultReminderDisabled ? NoReminder : Later));
            presets[selected].IsChecked = true;
            ApplyPreset(selected);

            PreviewKeyDown += (sender, args) =>
            {
                if (args.Key == Key.Escape)
                {
                    if (calendarPopup.IsOpen) { calendarPopup.Close(); args.Handled = true; return; }
                    if (timePopup.IsOpen) { timePopup.Close(); args.Handled = true; return; }
                    if (!repeatButton.ContextMenu.IsOpen)
                    {
                        args.Handled = true;
                        Close();
                    }
                    return;
                }
                if (args.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.Control) return;
                args.Handled = true;
                Commit();
            };
            Loaded += (sender, args) =>
            {
                if (timeOnly) presets[selected].Focus();
                else { content.Focus(); content.CaretIndex = content.Text.Length; }
            };
            TodoStore.ScopeChanged += CloseIfScopeChanged;
            Closed += (sender, args) =>
            {
                closed = true;
                calendarPopup.Close();
                timePopup.Close();
                TodoStore.ScopeChanged -= CloseIfScopeChanged;
            };
        }

        private static double ComputeHeight(bool timeOnly, bool hasCreated)
        {
            double baseHeight = timeOnly ? 262 : 456;
            if (hasCreated) baseHeight += CreationTimeHeight;
            return baseHeight;
        }

        private void UpdateHeight()
        {
            double target = ComputeHeight(timeOnly, showCreationTime);
            if (status.Visibility == Visibility.Visible) target += 18;
            MinHeight = target;
            Height = target;
        }

        private void CloseIfScopeChanged()
        {
            if (AppliesToCurrentScope) return;
            if (!Dispatcher.CheckAccess())
            {
                if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(new Action(CloseIfScopeChanged));
                return;
            }
            if (!closed) Close();
        }

        internal void ShowBeside(Window anchor)
        {
            WindowStartupLocation = anchor == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.Manual;
            if (anchor != null)
            {
                Topmost = anchor.Topmost;
                EventHandler place = null;
                place = (sender, args) =>
                {
                    SourceInitialized -= place;
                    TodoEditorPlacement.PlaceByAnchor(this, anchor, placeNextToAnchor);
                };
                SourceInitialized += place;
            }
            Show();
            Activate();
        }

        internal void ReportFailure(string message) => SetStatus(message);

        private UIElement CreateFooter(bool editing, DateTime? created)
        {
            var footer = new StackPanel();
            status.TextWrapping = TextWrapping.Wrap;
            status.FontSize = 11.5;
            status.Margin = new Thickness(1, 0, 0, 4);
            SetStatus("");
            footer.Children.Add(status);
            if (showCreationTime)
            {
                var creation = Text("创建于 " + RecordedTimeTip.Format(created.Value), Muted);
                creation.FontSize = 11.5;
                creation.Height = CreationTimeHeight;
                creation.Padding = new Thickness(1, 1, 0, 0);
                footer.Children.Add(creation);
            }

            var actions = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38, GridUnitType.Star) });
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62, GridUnitType.Star) });

            double height = timeOnly ? 30 : 32;
            var cancel = Button("取消", Close);
            cancel.Height = height;
            Grid.SetColumn(cancel, 0);
            actions.Children.Add(cancel);

            var accept = Button(timeOnly || editing ? "保存" : "加入待办", Commit, true);
            accept.Height = height;
            accept.FontWeight = FontWeights.SemiBold;
            Grid.SetColumn(accept, 2);
            actions.Children.Add(accept);

            footer.Children.Add(actions);
            return footer;
        }

        private UIElement CreatePriorityOptions()
        {
            var group = new StackPanel { Margin = new Thickness(0, 0, 0, 15) };
            var heading = Text("优先级", Muted);
            heading.FontSize = 12;
            heading.FontWeight = FontWeights.SemiBold;
            heading.Margin = new Thickness(1, 0, 0, 6);
            group.Children.Add(heading);

            var grid = new UniformGrid { Columns = 3 };
            var values = (TodoPriority[])Enum.GetValues(typeof(TodoPriority));
            for (int i = 0; i < values.Length; i++)
            {
                var priority = values[i];
                var tone = PriorityTone(priority);
                var option = Pill(PriorityName(priority), "TodoPriority", priority == TodoPriority.Normal ? Accent : tone,
                    PriorityTint(priority), PriorityGlyph(priority), tone, height: 29, cornerRadius: 7.5);
                option.Margin = new Thickness(i == 0 ? 0 : 3, 0, i == values.Length - 1 ? 0 : 3, 0);
                option.HorizontalAlignment = HorizontalAlignment.Stretch;
                option.IsChecked = priority == Priority;
                option.Checked += (sender, args) => Priority = priority;
                grid.Children.Add(option);
            }
            group.Children.Add(grid);
            return group;
        }

        private UIElement CreateReminderHeader()
        {
            var header = new DockPanel { Margin = new Thickness(1, 0, 1, 6) };
            reminderValue.FontSize = 11.5;
            reminderValue.FontWeight = FontWeights.Medium;
            reminderValue.HorizontalAlignment = HorizontalAlignment.Right;
            DockPanel.SetDock(reminderValue, Dock.Right);
            header.Children.Add(reminderValue);

            var heading = Text("提醒", Muted);
            heading.FontSize = 12;
            heading.FontWeight = FontWeights.SemiBold;
            header.Children.Add(heading);
            return header;
        }

        private UIElement CreateReminderOptions()
        {
            var grid = new UniformGrid { Columns = 4, Margin = new Thickness(0, 0, 0, 10) };
            string[] names = { "稍后", "明天", "不提醒", "自定义" };
            for (int i = 0; i < names.Length; i++)
            {
                int index = i;
                var option = Pill(names[i], "ReminderPreset", Accent, BlueTint, height: 29, cornerRadius: 7.5);
                option.Margin = new Thickness(i == 0 ? 0 : 2, 0, i == names.Length - 1 ? 0 : 2, 0);
                option.HorizontalAlignment = HorizontalAlignment.Stretch;
                if (index == Later)
                    option.ToolTip = SettingsWindow.SettingTip($"当前时间起 {InitConfig.TodoDefaultReminderMinutes} 分钟后（不跨天）");
                option.Checked += (sender, args) => ApplyPreset(index);
                presets[index] = option;
                grid.Children.Add(option);
            }
            return grid;
        }

        private (Button Button, TextBlock Label) CreateDateField()
        {
            var row = new DockPanel { Margin = new Thickness(8, 0, 7, 0) };
            var icon = VectorIcon(CalendarGlyph, Muted, 12);
            DockPanel.SetDock(icon, Dock.Right);
            row.Children.Add(icon);

            var label = Text("", Ink);
            label.FontSize = 12.5;
            row.Children.Add(label);

            var btn = new Button
            {
                Height = 28,
                Cursor = Cursors.Hand,
                FocusVisualStyle = null,
                Content = row,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Template = CreateSubFieldButtonTemplate()
            };
            AutomationProperties.SetName(btn, "提醒日期");
            btn.Click += (sender, args) =>
            {
                timePopup.Close();
                if (calendarPopup.IsOpen) calendarPopup.Close();
                else calendarPopup.Open(selectedDate);
            };
            return (btn, label);
        }

        private Border CreateTimeField(out Button triggerButton)
        {
            time.FontSize = 12.5;
            time.SetResourceReference(Control.ForegroundProperty, DesktopCardTheme.Ink);
            AutomationProperties.SetName(time, "提醒时间");
            time.TextChanged += (sender, args) =>
            {
                if (!updatingFields) RefreshReminderValue();
            };
            time.LostFocus += (sender, args) =>
            {
                if (TryParseTime(time.Text, out var parsed))
                {
                    SetTimeText(parsed);
                    RememberTomorrowIfApplicable(parsed);
                    RefreshReminderValue();
                }
            };

            var clockBtn = new Button
            {
                Width = 22,
                Height = 22,
                Cursor = Cursors.Hand,
                FocusVisualStyle = null,
                Content = VectorIcon(Clock, Muted, 12),
                Template = TodoCalendarPopup.CreateHoverCellTemplate(5)
            };
            AutomationProperties.SetName(clockBtn, "选择提醒时间");
            clockBtn.Click += (sender, args) =>
            {
                calendarPopup.Close();
                if (timePopup.IsOpen) timePopup.Close();
                else timePopup.Open(TryParseTime(time.Text, out var parsed) ? parsed : InitConfig.TodoTomorrowTime);
            };
            triggerButton = clockBtn;

            var dock = new DockPanel { Margin = new Thickness(8, 0, 3, 0) };
            DockPanel.SetDock(clockBtn, Dock.Right);
            dock.Children.Add(clockBtn);
            dock.Children.Add(time);

            var shell = new Border
            {
                Height = 28,
                CornerRadius = new CornerRadius(6.5),
                Child = dock
            };
            shell.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.TodoSubField);
            return shell;
        }

        private Border CreateScheduleCard(UIElement dateField, UIElement timeField, Button repeat)
        {
            customFields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
            customFields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            customFields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            customFields.Margin = new Thickness(7, 7, 7, 7);
            Grid.SetColumn(dateField, 0);
            customFields.Children.Add(dateField);
            Grid.SetColumn(timeField, 2);
            customFields.Children.Add(timeField);

            var repeatRowPanel = new DockPanel { LastChildFill = true, Margin = new Thickness(9, 0, 7, 0) };
            var label = IconText(RepeatArrows, "重复", Muted, 12.5);
            DockPanel.SetDock(label, Dock.Left);
            repeatRowPanel.Children.Add(label);
            repeat.HorizontalAlignment = HorizontalAlignment.Right;
            repeat.VerticalAlignment = VerticalAlignment.Center;
            repeatRowPanel.Children.Add(repeat);

            var repeatRow = new Border
            {
                Height = 34,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Child = repeatRowPanel
            };
            repeatRow.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.TodoRowSeparator);

            var stack = new StackPanel();
            stack.Children.Add(customFields);
            stack.Children.Add(repeatRow);

            var card = new Border
            {
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(1),
                Child = stack,
                Margin = new Thickness(0, 0, 0, 8)
            };
            card.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.TodoCardSurface);
            card.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.TodoCardLine);
            return card;
        }

        private Button CreateRepeatMenu()
        {
            var button = FlatButton(RepeatLabel(repeatChoice), null);
            var options = CardActionMenu.Create(button, "重复提醒");
            options.MinWidth = 91;
            button.Click += (sender, args) =>
            {
                calendarPopup.Close();
                timePopup.Close();
                options.IsOpen = true;
            };
            button.ContextMenu = options;
            AutomationProperties.SetName(button, "重复提醒");
            foreach (RepeatRule rule in Enum.GetValues(typeof(RepeatRule)))
            {
                string label = RepeatLabel(rule);
                var menuItem = CardActionMenu.Item(label, null, () =>
                {
                    repeatChoice = rule;
                    button.Content = ChoiceLabel(label);
                    UpdateRepeatChecks(options);
                });
                menuItem.Tag = rule;
                menuItem.IsCheckable = true;
                var row = new DockPanel();
                var check = VectorIcon("M5,12 L10,17 L19,7", Accent, 13);
                CardActionMenu.BindIcon(menuItem, check);
                check.Margin = new Thickness(10, 0, 0, 0);
                check.SetBinding(VisibilityProperty, new Binding(nameof(MenuItem.IsChecked))
                {
                    Source = menuItem, Converter = new BooleanToVisibilityConverter()
                });
                DockPanel.SetDock(check, Dock.Right);
                row.Children.Add(check);
                row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
                menuItem.Header = row;
                options.Items.Add(menuItem);
            }
            options.Opened += (sender, args) =>
            {
                UpdateRepeatChecks(options);
                foreach (MenuItem item in options.Items)
                    if (item.IsChecked) { item.Focus(); break; }
            };
            UpdateRepeatChecks(options);
            return button;
        }

        private void UpdateRepeatChecks(ContextMenu menu)
        {
            foreach (MenuItem item in menu.Items)
                item.IsChecked = (RepeatRule)item.Tag == repeatChoice;
        }

        private static ControlTemplate CreateSubFieldButtonTemplate()
        {
            var border = new FrameworkElementFactory(typeof(Border), "Shell");
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
            border.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.TodoSubField);
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(presenter);
            var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension(DesktopCardTheme.Tint), "Shell"));
            template.Triggers.Add(hover);
            return template;
        }

        private static Button FlatButton(string title, Action click)
        {
            var button = Button("", click);
            button.Content = ChoiceLabel(title);
            button.Height = 24;
            button.Padding = new Thickness(4, 0, 2, 0);
            button.Background = button.BorderBrush = Brushes.Transparent;
            return button;
        }

        private static StackPanel ChoiceLabel(string label)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            var text = Text(label, Ink);
            text.FontWeight = FontWeights.Medium;
            content.Children.Add(text);
            var arrow = VectorIcon(Chevron, Subtle, 12);
            arrow.Margin = new Thickness(4, 0, 0, 0);
            content.Children.Add(arrow);
            return content;
        }

        private static string RepeatLabel(RepeatRule repeat) => repeat == RepeatRule.None ? "不重复" : TodoStore.RepeatLabel(repeat);

        private void OnCalendarDatePicked(DateTime date)
        {
            selectedDate = date.Date;
            dateLabel.Text = selectedDate.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture);
            if (presetChoice != Custom)
            {
                presetChoice = Custom;
                presets[Custom].IsChecked = true;
            }
            RefreshReminderValue();
        }

        private void OnTimePicked(TimeSpan picked)
        {
            SetTimeText(picked);
            RememberTomorrowIfApplicable(picked);
            RefreshReminderValue();
        }

        private void RememberTomorrowIfApplicable(TimeSpan picked)
        {
            if (presetChoice == Tomorrow && selectedDate == DateTime.Today.AddDays(1))
                InitConfig.SaveTodoTomorrowTime(picked);
            else if (presetChoice != Custom && presetChoice != NoReminder)
            {
                presetChoice = Custom;
                presets[Custom].IsChecked = true;
            }
        }

        private void ApplyPreset(int index)
        {
            presetChoice = index;
            SetStatus("");
            calendarPopup.Close();
            timePopup.Close();

            bool hasSchedule = index != NoReminder;
            scheduleCard.Visibility = Visibility.Visible;
            scheduleCard.IsEnabled = hasSchedule;
            scheduleCard.Opacity = hasSchedule ? 1.0 : 0.48;
            scheduleCard.SetResourceReference(Border.BackgroundProperty,
                hasSchedule ? DesktopCardTheme.TodoCardSurface : DesktopCardTheme.Surface);
            customFields.IsEnabled = hasSchedule;
            repeatButton.IsEnabled = hasSchedule;
            time.SetResourceReference(Control.ForegroundProperty, hasSchedule ? DesktopCardTheme.Ink : DesktopCardTheme.Icon);
            dateLabel.SetResourceReference(TextBlock.ForegroundProperty, hasSchedule ? DesktopCardTheme.Ink : DesktopCardTheme.Icon);

            if (index == Later)
            {
                var target = ComputeLaterTime(DateTime.Now, InitConfig.TodoDefaultReminderMinutes);
                SetDateAndTime(target);
            }
            else if (index == Tomorrow)
            {
                SetDateAndTime(DateTime.Today.AddDays(1) + InitConfig.TodoTomorrowTime);
            }

            RefreshReminderValue();
        }

        internal static DateTime ComputeLaterTime(DateTime now, int delayMinutes)
        {
            int clamped = Math.Max(InitConfig.MinTodoReminderMinutes, Math.Min(InitConfig.MaxTodoReminderMinutes, delayMinutes));
            int wholeMinutes = clamped + (now.Second >= 30 ? 1 : 0);
            var baseMinute = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, now.Kind);
            var candidate = baseMinute.AddMinutes(wholeMinutes);
            var endOfToday = new DateTime(now.Year, now.Month, now.Day, 23, 59, 0, now.Kind);
            return candidate > endOfToday ? endOfToday : candidate;
        }

        internal static DateTime NextRoundedTime(DateTime raw)
        {
            int mins = ((raw.Minute + 4) / 5) * 5;
            var baseHour = new DateTime(raw.Year, raw.Month, raw.Day, raw.Hour, 0, 0, raw.Kind);
            return baseHour.AddMinutes(mins);
        }

        private void RefreshReminderValue()
        {
            if (presetChoice == NoReminder)
            {
                reminderValue.Text = "未设置";
                reminderValue.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.Icon);
                return;
            }
            if (ReadDue() is DateTime due)
            {
                bool past = due <= DateTime.Now;
                reminderValue.Text = due.ToString("M月d日 ddd HH:mm", CultureInfo.GetCultureInfo("zh-CN")) + (past ? " · 已过" : "");
                reminderValue.SetResourceReference(TextBlock.ForegroundProperty, past ? DesktopCardTheme.Danger : DesktopCardTheme.Accent);
            }
            else
            {
                reminderValue.Text = "时间格式如 09:30";
                reminderValue.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.Danger);
            }
        }

        private DateTime? ReadDue()
        {
            if (!TryParseTime(time.Text, out var clock)) return null;
            return selectedDate.Date + clock;
        }

        internal static bool TryParseTime(string raw, out TimeSpan parsed)
        {
            parsed = default;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string clean = raw.Trim().Replace('：', ':');
            if (DateTime.TryParseExact(clean, new[] { "H:mm", "HH:mm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            {
                parsed = dt.TimeOfDay;
                return true;
            }
            if ((clean.Length == 3 || clean.Length == 4) && int.TryParse(clean, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            {
                string padded = clean.PadLeft(4, '0');
                int h = int.Parse(padded.Substring(0, 2), CultureInfo.InvariantCulture);
                int m = int.Parse(padded.Substring(2, 2), CultureInfo.InvariantCulture);
                if (h >= 0 && h <= 23 && m >= 0 && m <= 59)
                {
                    parsed = new TimeSpan(h, m, 0);
                    return true;
                }
            }
            return false;
        }

        private void SetDateAndTime(DateTime value)
        {
            selectedDate = value.Date;
            dateLabel.Text = selectedDate.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture);
            SetTimeText(value.TimeOfDay);
        }

        private void SetTimeText(TimeSpan value)
        {
            updatingFields = true;
            try { time.Text = string.Format(CultureInfo.InvariantCulture, "{0:D2}:{1:D2}", value.Hours, value.Minutes); }
            finally { updatingFields = false; }
        }

        private void SetStatus(string message)
        {
            status.Text = message;
            status.Visibility = message.Length != 0 ? Visibility.Visible : Visibility.Collapsed;
            if (IsLoaded) UpdateHeight();
        }

        private void Commit()
        {
            if (!AppliesToCurrentScope)
            {
                SetStatus("待办的数据范围已切换，请重新打开。");
                return;
            }
            if (!timeOnly && TodoText.Length == 0)
            {
                SetStatus("请输入待办内容。");
                content.Focus();
                return;
            }
            Due = null;
            Repeat = RepeatRule.None;
            if (presetChoice != NoReminder)
            {
                Due = ReadDue();
                if (!Due.HasValue)
                {
                    SetStatus("请填写有效时间，例如 09:30。");
                    time.Focus();
                    return;
                }
                if (presetChoice == Tomorrow && selectedDate == DateTime.Today.AddDays(1))
                    InitConfig.SaveTodoTomorrowTime(Due.Value.TimeOfDay);
                Repeat = repeatChoice;
            }
            SetStatus("");
            var confirmation = new CancelEventArgs();
            try { Confirmed?.Invoke(this, confirmation); }
            catch (Exception error) when (error is IOException || error is InvalidDataException || error is UnauthorizedAccessException)
            {
                SetStatus(error.Message);
                return;
            }
            if (!confirmation.Cancel) Close();
            else if (status.Text.Length == 0) SetStatus("暂时无法保存，请重试。");
        }
    }
}
