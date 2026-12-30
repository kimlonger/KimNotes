using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using KimNotes.utils;
using KimNotes.Windows.Notes;
using KimNotes.Windows.Presentation;

namespace KimNotes.Windows.Settings
{
    internal sealed partial class SettingsWindow
    {
        private const double PageInset = 20;
        private const double PageTopInset = 16;
        private static readonly Dictionary<string, string> PageNames = new Dictionary<string, string>
        {
            ["account"] = "账号", ["general"] = "常规", ["format"] = "便签样式", ["keys"] = "快捷键",
            ["paths"] = "保存位置", ["notify"] = "通知中心", ["changelog"] = "更新记录", ["about"] = "关于"
        };
        private static readonly Dictionary<string, string> PageIcons = new Dictionary<string, string>
        {
            ["general"] = "M10,3 H14 L15,6 L19,7 L21,10 L19,12 L21,14 L19,17 L15,18 L14,21 H10 L9,18 L5,17 L3,14 L5,12 L3,10 L5,7 L9,6 Z M15,12 A3,3 0 1 0 9,12 A3,3 0 1 0 15,12",
            ["format"] = "M4,6 V4 H15 V6 M9.5,4 V19 M7,19 H12 M14,12 V10 H21 V12 M17.5,10 V20 M16,20 H19",
            ["keys"] = "M3,6 H21 V18 H3 Z M6,10 H7 M10,10 H11 M14,10 H15 M17,10 H18 M7,14 H17",
            ["paths"] = "M3,7 H9 L11,9 H21 V19 H3 Z",
            ["notify"] = "M6,16 V11 A6,6 0 0 1 18,11 V16 L20,19 H4 Z M10,21 Q12,23 14,21",
            ["changelog"] = "M4,5 V11 H10 M4,11 A8,8 0 1 1 5,17 M12,8 V12 L15,14",
            ["about"] = "M21,12 A9,9 0 1 1 3,12 A9,9 0 1 1 21,12 M12,11 V17 M12,7 H12.1"
        };
        private readonly Dictionary<string, FrameworkElement> pages = new Dictionary<string, FrameworkElement>();
        private readonly Dictionary<string, RadioButton> nav = new Dictionary<string, RadioButton>();
        private readonly Dictionary<string, TextBlock> badges = new Dictionary<string, TextBlock>();
        private readonly Dictionary<string, TextBlock> fieldNotes = new Dictionary<string, TextBlock>();
        private readonly Grid settingsSurface = new Grid();
        private readonly DockPanel sectionHeader = new DockPanel { Margin = new Thickness(PageInset, PageTopInset, PageInset, 6) };
        private readonly TextBlock sectionTitle = FormatHeading("");
        private readonly Border pageActions = new Border { HorizontalAlignment = HorizontalAlignment.Right };
        private readonly Border sectionDivider = new Border
        {
            Height = 1, Margin = new Thickness(PageInset, 0, PageInset, 8), IsHitTestVisible = false
        };
        private readonly TextBlock status = Text("", Muted);
        private CheckBox reminder;
        private CheckBox reminderPopup;
        private static readonly (string Value, string Label)[] TodoReminderOptions =
        {
            ("5", "5 分钟后"),
            ("15", "15 分钟后"),
            ("30", "30 分钟后"),
            ("custom", "自定义"),
            ("none", "不提醒")
        };
        private static string TodoReminderHint =>
            $"请输入 {InitConfig.MinTodoReminderMinutes}–{InitConfig.MaxTodoReminderMinutes} 分钟（仅限当日，不跨天）";
        private string todoReminderChoice = InitConfig.DefaultTodoReminder;
        private Button todoReminderButton;
        private TextBlock todoReminderLabel;
        private ContextMenu todoReminderMenu;
        private StackPanel todoCustomReminderWrap;
        private readonly TextBox todoCustomReminderInput = new TextBox
        {
            Text = InitConfig.DefaultTodoCustomReminderMinutes.ToString(CultureInfo.InvariantCulture)
        };
        private UniformGrid todoDefaultPriority;
        private WrapPanel listStyle;
        private StackPanel colorStrip;
        private ScrollViewer scroll;
        private Border footer;
        private Button saveButton;
        private Button undoButton;
        private Button resetButton;
        private TextBlock privacyHint;
        private Popup resetPrompt;
        private Border modalPrompt;

        private void BuildLayout(CloudSync accountSync)
        {
            ((Border)Content).SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsSurface);
            CloseControl.SetResourceReference(Control.ForegroundProperty, DesktopCardTheme.SettingsMuted);
            CloseControl.ToolTip = SettingTip("关闭");
            Resources.MergedDictionaries.Add(DesktopCardTheme.SettingsStyles);
            var layout = new Grid();
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(178) });
            layout.ColumnDefinitions.Add(new ColumnDefinition());
            settingsSurface.Children.Add(layout);
            Body.Content = settingsSurface;

            var sidebar = new Border
            {
                CornerRadius = new CornerRadius(0, 0, 0, 11), BorderThickness = new Thickness(0, 0, 1, 0),
                Padding = new Thickness(0, 7, 0, 7)
            };
            sidebar.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsSidebar);
            sidebar.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);
            var navigation = new StackPanel();
            if (accountSync != null) navigation.Children.Add(BuildAccount(accountSync));
            foreach (string page in EditablePages.Concat(new[] { "notify", "changelog", "about" }))
                navigation.Children.Add(BuildNav(page));
            var sidebarDock = new DockPanel();
            var sidebarGuide = BuildSidebarGuideAction();
            DockPanel.SetDock(sidebarGuide, Dock.Bottom);
            sidebarDock.Children.Add(sidebarGuide);
            sidebarDock.Children.Add(Scroll(navigation));
            sidebar.Child = sidebarDock;
            layout.Children.Add(sidebar);

            var main = new DockPanel();
            Grid.SetColumn(main, 1);
            layout.Children.Add(main);
            footer = BuildFooter();
            DockPanel.SetDock(footer, Dock.Bottom);
            main.Children.Add(footer);
            DockPanel.SetDock(pageActions, Dock.Right);
            sectionHeader.Children.Add(pageActions);
            sectionTitle.Margin = new Thickness(0);
            sectionTitle.VerticalAlignment = VerticalAlignment.Center;
            sectionHeader.Children.Add(sectionTitle);
            DockPanel.SetDock(sectionHeader, Dock.Top);
            main.Children.Add(sectionHeader);
            sectionDivider.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsLine);
            DockPanel.SetDock(sectionDivider, Dock.Top);
            main.Children.Add(sectionDivider);
            scroll = Scroll(null);
            scroll.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            main.Children.Add(scroll);

            pages["general"] = BuildGeneral();
            pages["format"] = BuildFormat();
            pages["keys"] = BuildHotkeys();
            pages["paths"] = BuildPaths();
        }

        private FrameworkElement BuildNav(string page)
        {
            var badge = Text("", Accent);
            badge.FontSize = 11;
            badge.FontWeight = FontWeights.SemiBold;
            badge.HorizontalAlignment = HorizontalAlignment.Center;
            var bubble = new Border { CornerRadius = new CornerRadius(9), VerticalAlignment = VerticalAlignment.Center, Child = badge };
            var content = NavigationContent(PageNames[page], PageIcons[page], bubble);
            badges.Add(page, badge);
            var entry = NavButton(page, content);
            entry.Margin = new Thickness(8, 0, 8, page == "paths" ? 6 : 0);
            return entry;
        }

        private RadioButton NavButton(string page, FrameworkElement content)
        {
            var button = new RadioButton { Style = (Style)Resources["Settings.Nav"], GroupName = "SettingsPages", Content = content };
            AutomationProperties.SetName(button, PageNames[page]);
            button.Checked += (sender, args) =>
            {
                if (saved != null && activePage != page) SelectPage(page);
            };
            nav.Add(page, button);
            return button;
        }

        private FrameworkElement BuildSidebarGuideAction()
        {
            const string helpIcon = "M21,12 A9,9 0 1 1 3,12 A9,9 0 1 1 21,12 M9.5,9.5 A2.5,2.5 0 1 1 13.8,11.2 C13,11.9 12,12.4 12,14 M12,17.2 H12.1";
            const string externalIconPath = "M13,5 H19 V11 M19,5 L11,13 M11,7 H5 V19 H17 V13";
            var divider = new Border { Height = 1, Margin = new Thickness(14, 6, 14, 6), IsHitTestVisible = false };
            divider.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsLine);
            var externalIcon = VectorIcon(externalIconPath, Muted, 12);
            externalIcon.VerticalAlignment = VerticalAlignment.Center;
            externalIcon.Opacity = 0.78;
            var button = new Button
            {
                Style = (Style)Resources["Settings.SidebarAction"],
                Content = NavigationContent("使用帮助", helpIcon, externalIcon),
                Margin = new Thickness(8, 0, 8, 2),
                ToolTip = SettingTip("在官网查看各功能使用说明书")
            };
            AutomationProperties.SetName(button, "使用帮助");
            AutomationProperties.SetAutomationId(button, "SidebarOpenGuide");
            button.Click += (sender, args) => OpenInformationWebsite("guide/");
            var panel = new StackPanel();
            panel.Children.Add(divider);
            panel.Children.Add(button);
            return panel;
        }

        private void SelectPage(string page)
        {
            if (activePage != page)
            {
                EndCapture();
                if (resetPrompt?.IsOpen == true) resetPrompt.IsOpen = false;
            }
            activePage = page;
            nav[page].IsChecked = true;
            pageActions.Child = BuildInformationActions(page);
            bool hasActions = pageActions.Child != null;
            pageActions.Visibility = hasActions ? Visibility.Visible : Visibility.Collapsed;
            sectionTitle.Text = page switch
            {
                "account" => "账号与同步",
                "general" => "应用行为",
                "paths" => "本地目录",
                "notify" => "通知",
                "changelog" => "版本迭代",
                "about" => "关于",
                _ => ""
            };
            bool hasHeader = sectionTitle.Text.Length > 0 || hasActions;
            sectionHeader.Visibility = hasHeader ? Visibility.Visible : Visibility.Collapsed;
            sectionDivider.Visibility = page == "changelog" || page == "notify" ? Visibility.Visible : Visibility.Collapsed;
            bool centered = page == "account";
            scroll.VerticalContentAlignment = centered ? VerticalAlignment.Center : VerticalAlignment.Top;
            scroll.Margin = new Thickness(PageInset, hasHeader ? 0 : PageTopInset, PageInset, centered ? 0 : 7);
            AutomationProperties.SetName(scroll, PageNames[page]);
            footer.Visibility = Fields.ContainsKey(page) ? Visibility.Visible : Visibility.Collapsed;
            scroll.Content = pages.TryGetValue(page, out var view) ? view : BuildInformationPage(page);
            scroll.ScrollToTop();
            RefreshDraft();
            RefreshInformationBadges();
        }

        private void RefreshInformation()
        {
            if (activePage == "notify" || activePage == "changelog" || activePage == "about")
                SelectPage(activePage);
            else RefreshInformationBadges();
        }

        private void RefreshInformationBadges()
        {
            UpdateBadge("notify", InformationBadge("notify"));
            UpdateBadge("changelog", InformationBadge("changelog"));
        }

        private void UpdateBadge(string page, string label, bool isError = false)
        {
            var badge = badges[page];
            badge.Text = label ?? "";
            var bubble = (Border)badge.Parent;
            bool isCount = !string.IsNullOrEmpty(label) && label.All(char.IsDigit);
            bubble.MinWidth = isCount ? 18 : 0;
            bubble.Padding = isCount ? new Thickness(5, 1, 5, 1) : new Thickness(0);
            if (isCount) bubble.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.DangerTint);
            else bubble.ClearValue(Border.BackgroundProperty);
            badge.SetResourceReference(TextBlock.ForegroundProperty, isCount || isError ? DesktopCardTheme.Danger : DesktopCardTheme.SettingsAccent);
            AutomationProperties.SetHelpText(nav[page], isError ? label + " 项需要处理" : label ?? "");
        }

        private Border BuildFooter()
        {
            var row = new DockPanel();
            resetButton = Button("恢复默认", ShowResetPrompt);
            saveButton = Button("保存", () => SaveSettings(), primary: true);
            saveButton.IsEnabledChanged += (sender, args) =>
            {
                bool enabled = saveButton.IsEnabled;
                saveButton.SetResourceReference(Control.BackgroundProperty, enabled ? DesktopCardTheme.SettingsAccent : DesktopCardTheme.SettingsInput);
                saveButton.SetResourceReference(Control.BorderBrushProperty, enabled ? DesktopCardTheme.SettingsAccent : DesktopCardTheme.SettingsLine);
                saveButton.SetResourceReference(Control.ForegroundProperty, enabled ? DesktopCardTheme.PrimaryInk : DesktopCardTheme.SettingsMuted);
            };
            foreach (var button in new[] { saveButton, resetButton })
            {
                button.MinWidth = 86;
                button.Height = 32;
                button.Margin = new Thickness(8, 0, 0, 0);
                DockPanel.SetDock(button, Dock.Right);
                row.Children.Add(button);
            }
            var message = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
            undoButton = Button("撤销", UndoDefaults);
            undoButton.Background = Brushes.Transparent;
            undoButton.BorderBrush = Brushes.Transparent;
            undoButton.SetResourceReference(Control.ForegroundProperty, DesktopCardTheme.SettingsAccent);
            DockPanel.SetDock(undoButton, Dock.Right);
            message.Children.Add(undoButton);
            status.TextWrapping = TextWrapping.Wrap;
            status.FontSize = 12;
            message.Children.Add(status);
            row.Children.Add(message);
            var surface = new Border { Height = 52, Padding = new Thickness(20, 0, 20, 0), BorderThickness = new Thickness(0, 1, 0, 0), Child = row };
            surface.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);
            surface.CornerRadius = new CornerRadius(0, 0, 11, 0);
            return surface;
        }

        private FrameworkElement BuildGeneral()
        {
            for (int i = 0; i < toggles.Length; i++)
            {
                var toggle = GeneralCheckBox(ToggleLabels[i]);
                toggle.MinHeight = 40;
                var description = Text(ToggleDescriptions[i], Muted);
                description.FontSize = 12;
                description.HorizontalAlignment = HorizontalAlignment.Right;
                description.Margin = new Thickness(10, 0, 0, 0);
                description.TextAlignment = TextAlignment.Right;
                description.TextTrimming = TextTrimming.CharacterEllipsis;
                var option = new Grid();
                option.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                option.ColumnDefinitions.Add(new ColumnDefinition());
                var label = (FrameworkElement)toggle.Content;
                toggle.Content = option;
                option.Children.Add(label);
                Grid.SetColumn(description, 1);
                option.Children.Add(description);
                AutomationProperties.SetHelpText(toggle, description.Text);
                if (i == PrivacyToggleIndex) privacyHint = description;
                toggles[i] = toggle;
            }
            reminderPopup = GeneralCheckBox("弹窗");
            reminder = GeneralCheckBox("铃声");
            var title = FormatHeading("待办");
            title.Margin = new Thickness(0, 10, 0, 5);
            var channels = new StackPanel { Orientation = Orientation.Horizontal };
            AutomationProperties.SetLabeledBy(channels, title);
            foreach (var channel in new[] { reminderPopup, reminder })
            {
                channel.MinHeight = 34;
                channel.Padding = new Thickness(0, 2, 0, 2);
                channel.ToolTip = SettingTip("至少选择一种提醒");
                AutomationProperties.SetHelpText(channel, "待办提醒，至少选择一种");
                ToolTipService.SetShowOnDisabled(channel, true);
                channels.Children.Add(channel);
            }
            reminder.Margin = new Thickness(14, 0, 0, 0);
            Grid Row(FrameworkElement content)
            {
                var row = new Grid();
                row.Children.Add(content);
                return row;
            }
            var page = new StackPanel();
            page.Children.Add(Group(toggles.Select(toggle => Row(toggle)).ToArray()));
            page.Children.Add(title);
            page.Children.Add(Group(
                SettingRow(SettingLabel("提醒方式"), channels, 38),
                SettingRow(SettingLabel("新建默认提醒", InitConfig.TodoDefaultReminderKey), BuildTodoReminderControl(), 38),
                SettingRow(SettingLabel("新建默认优先级"), BuildTodoPriorityControl(), 38)));
            return page;
        }

        private FrameworkElement BuildTodoReminderControl()
        {
            const string chevronGlyph = "M6,9 L12,15 L18,9";
            const string checkGlyph = "M5,12 L10,17 L19,7";

            void StepCustomMinutes(int delta)
            {
                int seed = InitConfig.TryParseTodoReminderMinutes(todoCustomReminderInput.Text, out int current)
                    ? current : InitConfig.DefaultTodoCustomReminderMinutes;
                int next = Math.Max(InitConfig.MinTodoReminderMinutes, Math.Min(InitConfig.MaxTodoReminderMinutes, seed + delta));
                todoCustomReminderInput.Text = next.ToString(CultureInfo.InvariantCulture);
            }

            todoCustomReminderInput.Width = 48;
            todoCustomReminderInput.Height = 27;
            todoCustomReminderInput.FontSize = 12.5;
            todoCustomReminderInput.MaxLength = 3;
            todoCustomReminderInput.Style = (Style)Resources["Settings.FontSizeInput"];
            todoCustomReminderInput.ToolTip = SettingTip(TodoReminderHint);
            AutomationProperties.SetName(todoCustomReminderInput, "自定义提醒分钟数");
            AutomationProperties.SetHelpText(todoCustomReminderInput, TodoReminderHint);
            todoCustomReminderInput.GotKeyboardFocus += (sender, args) => todoCustomReminderInput.SelectAll();
            todoCustomReminderInput.PreviewKeyDown += (sender, args) =>
            {
                if (Keyboard.Modifiers != ModifierKeys.None || (args.Key != Key.Up && args.Key != Key.Down)) return;
                StepCustomMinutes(args.Key == Key.Up ? 1 : -1);
                args.Handled = true;
            };
            todoCustomReminderInput.TextChanged += (sender, args) => DraftChanged();

            var unitLabel = Text("分钟后", Muted);
            unitLabel.FontSize = 12.5;
            unitLabel.Margin = new Thickness(5, 0, 0, 0);
            todoCustomReminderWrap = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                Visibility = Visibility.Collapsed,
                Children = { todoCustomReminderInput, unitLabel }
            };

            todoReminderLabel = Text(TodoReminderLabel(todoReminderChoice));
            todoReminderLabel.FontSize = 13;
            todoReminderLabel.FontWeight = FontWeights.Medium;
            var chevron = VectorIcon(chevronGlyph, Muted, 12);
            chevron.Margin = new Thickness(5, 0, 0, 0);
            chevron.VerticalAlignment = VerticalAlignment.Center;
            var triggerContent = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { todoReminderLabel, chevron } };

            todoReminderButton = new Button
            {
                Content = triggerContent,
                Style = (Style)Resources["Settings.FlatSelect"]
            };
            AutomationProperties.SetName(todoReminderButton, "新建默认提醒");

            todoReminderMenu = CardActionMenu.Create(todoReminderButton, "新建默认提醒");
            todoReminderMenu.MinWidth = 116;
            todoReminderButton.Click += (sender, args) =>
            {
                todoReminderMenu.IsOpen = !todoReminderMenu.IsOpen;
            };
            todoReminderButton.ContextMenu = todoReminderMenu;
            foreach (var choice in TodoReminderOptions)
            {
                string value = choice.Value;
                string label = choice.Label;
                var item = CardActionMenu.Item(label, null, () => SelectTodoReminder(value, focusCustom: value == "custom"));
                item.Tag = value;
                item.IsCheckable = true;
                var row = new DockPanel();
                var check = VectorIcon(checkGlyph, Accent, 13);
                CardActionMenu.BindIcon(item, check);
                check.Margin = new Thickness(10, 0, 0, 0);
                check.SetBinding(VisibilityProperty, new Binding(nameof(MenuItem.IsChecked))
                {
                    Source = item,
                    Converter = new BooleanToVisibilityConverter()
                });
                DockPanel.SetDock(check, Dock.Right);
                row.Children.Add(check);
                row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
                item.Header = row;
                todoReminderMenu.Items.Add(item);
            }
            todoReminderMenu.Opened += (sender, args) =>
            {
                UpdateTodoReminderMenu();
                foreach (MenuItem item in todoReminderMenu.Items)
                    if (item.IsChecked) { item.Focus(); break; }
            };
            UpdateTodoReminderMenu();

            return new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { todoCustomReminderWrap, todoReminderButton }
            };
        }

        private void SelectTodoReminder(string choice, bool focusCustom)
        {
            todoReminderChoice = choice;
            todoReminderLabel.Text = TodoReminderLabel(choice);
            todoCustomReminderWrap.Visibility = choice == "custom" ? Visibility.Visible : Visibility.Collapsed;
            UpdateTodoReminderMenu();
            DraftChanged();
            if (focusCustom && IsLoaded)
            {
                todoCustomReminderInput.Focus();
                todoCustomReminderInput.SelectAll();
            }
        }

        private void UpdateTodoReminderMenu()
        {
            if (todoReminderMenu == null) return;
            foreach (MenuItem item in todoReminderMenu.Items)
                item.IsChecked = Equals(item.Tag, todoReminderChoice);
        }

        private static string TodoReminderLabel(string choice)
        {
            foreach (var option in TodoReminderOptions)
                if (option.Value == choice) return option.Label;
            return "15 分钟后";
        }

        private FrameworkElement BuildTodoPriorityControl()
        {
            todoDefaultPriority = new UniformGrid { Rows = 1, Columns = 3 };
            AutomationProperties.SetName(todoDefaultPriority, "新建默认优先级");
            foreach (var choice in new[] { ("normal", "普通"), ("important", "重要"), ("urgent", "紧急") })
            {
                var tile = new RadioButton
                {
                    Style = (Style)Resources["Settings.Segment"],
                    Content = choice.Item2,
                    Tag = choice.Item1,
                    GroupName = "SettingsTodoDefaultPriority",
                    Padding = new Thickness(10, 0, 10, 0),
                    ToolTip = SettingTip(choice.Item2)
                };
                AutomationProperties.SetName(tile, choice.Item2);
                tile.Checked += (sender, args) => DraftChanged();
                todoDefaultPriority.Children.Add(tile);
            }
            return todoDefaultPriority;
        }

        private string TodoDefaultReminderSetting()
        {
            if (todoReminderChoice != "custom") return todoReminderChoice;
            if (InitConfig.TryParseTodoReminderMinutes(todoCustomReminderInput.Text, out int minutes))
                return InitConfig.TodoReminderCustomPrefix + minutes.ToString(CultureInfo.InvariantCulture);
            return InitConfig.TodoReminderCustomPrefix + todoCustomReminderInput.Text.Trim();
        }

        private void LoadTodoDefaults(string reminderRaw, string priorityRaw)
        {
            string trimmed = reminderRaw?.Trim() ?? "";
            if (string.Equals(trimmed, "none", StringComparison.OrdinalIgnoreCase))
            {
                todoReminderChoice = "none";
            }
            else if (trimmed == "5" || trimmed == "15" || trimmed == "30")
            {
                todoReminderChoice = trimmed;
            }
            else if (trimmed.StartsWith(InitConfig.TodoReminderCustomPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string rest = trimmed.Substring(InitConfig.TodoReminderCustomPrefix.Length).Trim();
                todoReminderChoice = "custom";
                todoCustomReminderInput.Text = rest;
            }
            else if (InitConfig.TryParseTodoReminderMinutes(trimmed, out int bareMinutes))
            {
                todoReminderChoice = "custom";
                todoCustomReminderInput.Text = bareMinutes.ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                todoReminderChoice = InitConfig.DefaultTodoReminder;
            }

            todoReminderLabel.Text = TodoReminderLabel(todoReminderChoice);
            todoCustomReminderWrap.Visibility = todoReminderChoice == "custom" ? Visibility.Visible : Visibility.Collapsed;
            UpdateTodoReminderMenu();
            PickChoice(todoDefaultPriority, InitConfig.NormalizeTodoDefaultPriority(priorityRaw));
        }

        private void RefreshReminderChoices()
        {
            reminder.IsEnabled = reminderPopup.IsChecked == true;
            reminderPopup.IsEnabled = reminder.IsChecked == true;
        }

        private CheckBox GeneralCheckBox(string name)
        {
            var toggle = new CheckBox { Content = SettingLabel(name), Style = (Style)Resources["Settings.CheckBox"] };
            AutomationProperties.SetName(toggle, name);
            toggle.Checked += (sender, args) => DraftChanged();
            toggle.Unchecked += (sender, args) => DraftChanged();
            return toggle;
        }

        private FrameworkElement BuildFormat()
        {
            fontSizes = new UniformGrid { Rows = 1, Columns = 3 };
            FormatChoices(fontSizes, "正文字号", "Settings.Segment",
                (NoteFormatting.SmallBodyFontSize.ToString(CultureInfo.InvariantCulture), "小"),
                (InitConfig.DefaultEditorFontSizeValue, "中"),
                (NoteFormatting.LargeBodyFontSize.ToString(CultureInfo.InvariantCulture), "大"));
            listStyle = new WrapPanel();
            FormatChoices(listStyle, "项目符号", "Settings.FormatRadio",
                NoteChecklist.Options.Select(o => (o.Key, o.Label)).ToArray());
            // The full-width ideographic comma already has half a character of trailing space.
            foreach (RadioButton option in listStyle.Children)
                option.Margin = new Thickness(0, 0, Equals(option.Tag, "comma") ? 6 : 12, 0);
            AutomationProperties.SetName(bodyColors, "正文颜色");
            foreach (var color in NoteFormatting.InkChoices)
                bodyColors.Children.Add(InkSwatch(color.Key, color.Name, DesktopCardTheme.BodyInk(color.Key)));
            var bodyRow = InkRow(bodyColors, "自选文字颜色");
            colorStrip = new StackPanel { Orientation = Orientation.Horizontal };
            AutomationProperties.SetName(colorStrip, "一键标注");
            foreach (var color in NoteFormatting.InkChoices)
                colorStrip.Children.Add(InkSwatch(color.Key, color.Key == "theme" ? "保留原色" : color.Name, DesktopCardTheme.EditorInk(color.Key)));
            var markRow = new WrapPanel { Children = { InkRow(colorStrip, "自选标注颜色") } };
            markBold = new CheckBox { Content = Text("加粗"), IsChecked = true, Margin = new Thickness(8, 0, 0, 0),
                MinHeight = 30, Padding = new Thickness(4, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center, Style = (Style)Resources["Settings.CheckBox"] };
            AutomationProperties.SetName(markBold, "标注时加粗");
            markBold.Checked += FormatChoiceChanged;
            markBold.Unchecked += FormatChoiceChanged;
            markRow.Children.Add(markBold);
            var page = new StackPanel();
            var previewTitle = FormatHeading("预览");
            previewTitle.Margin = new Thickness(0);
            var preview = BuildStylePreview();
            AutomationProperties.SetLabeledBy(preview, previewTitle);
            var hint = Text("在便签内右键选择「文本格式」", Muted);
            hint.HorizontalAlignment = HorizontalAlignment.Right;
            hint.FontSize = 12;
            page.Children.Add(new DockPanel { Margin = new Thickness(0, 0, 0, 6), Children = { previewTitle, hint } });
            page.Children.Add(preview);
            void Section(string title, params Grid[] rows)
            {
                var heading = FormatHeading(title);
                heading.Margin = new Thickness(0, 8, 0, 5);
                var group = Group(rows);
                AutomationProperties.SetLabeledBy(group, heading);
                page.Children.Add(heading);
                page.Children.Add(group);
            }
            Section("新便签默认样式",
                FormatRow("正文字号", BuildFontSizeControl()),
                FormatRow("正文颜色", bodyRow),
                FormatRow("背景透明度", BuildOpacityControl()),
                FormatRow("窗口大小", BuildNoteSizeControl()));
            Section("快捷编辑",
                FormatRow("默认项目符号", listStyle),
                FormatRow("一键标注", markRow));
            return page;
        }

        private static Grid FormatRow(string label, FrameworkElement control)
        {
            var row = new Grid { MinHeight = 38, Margin = new Thickness(14, 0, 14, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(Text(label));
            Grid.SetColumn(control, 1);
            control.HorizontalAlignment = HorizontalAlignment.Left;
            control.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(control);
            return row;
        }

        private static TextBlock FormatHeading(string title)
        {
            var heading = Text(title);
            heading.FontWeight = FontWeights.SemiBold;
            heading.FontSize = 14;
            heading.Margin = new Thickness(0, 0, 0, 8);
            return heading;
        }

        private void FormatChoices(Panel selector, string name, string styleKey, params (string Value, string Label)[] choices)
        {
            AutomationProperties.SetName(selector, name);
            foreach (var choice in choices)
            {
                string accessibleName = styleKey == "Settings.FormatRadio" ? NoteChecklist.Option(choice.Value).Name : choice.Label;
                var tile = new RadioButton
                {
                    Style = (Style)Resources[styleKey], Content = choice.Label,
                    Tag = choice.Value, ToolTip = SettingTip(accessibleName)
                };
                AutomationProperties.SetName(tile, accessibleName);
                tile.Checked += FormatChoiceChanged;
                selector.Children.Add(tile);
            }
        }

        private FrameworkElement BuildHotkeys()
        {
            Grid Shortcut(int index)
            {
                var button = Button("", () => BeginCapture(index));
                button.Height = 36;
                button.MinWidth = 96;
                button.Padding = new Thickness(4, 0, 4, 0);
                button.Background = Brushes.Transparent;
                button.BorderBrush = Brushes.Transparent;
                button.Template = (ControlTemplate)Resources["Settings.KeyButtonContent"];
                button.FocusVisualStyle = (Style)Resources["Settings.KeyFocus"];
                AutomationProperties.SetName(button, HotkeyNames[index]);
                AutomationProperties.SetHelpText(button, "按新键修改，Delete 停用，Esc 取消。");
                keyButtons[index] = button;
                return SettingRow(SettingLabel(HotkeyNames[index], HotkeyKeys[index]), button, 44);
            }

            var content = new StackPanel();
            var heading = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var common = FormatHeading("常用");
            common.Margin = new Thickness(0, 0, 12, 0);
            DockPanel.SetDock(common, Dock.Left);
            heading.Children.Add(common);
            var hint = Text("点击后按单键（Ctrl+）或组合键，Delete 停用，Esc 取消", Muted);
            hint.FontSize = 12;
            hint.HorizontalAlignment = HorizontalAlignment.Right;
            hint.VerticalAlignment = VerticalAlignment.Center;
            hint.TextWrapping = TextWrapping.Wrap;
            heading.Children.Add(hint);
            content.Children.Add(heading);
            content.Children.Add(Group(Shortcut(0), Shortcut(2), Shortcut(5), Shortcut(6)));

            var images = FormatHeading("贴图");
            images.Margin = new Thickness(0, 12, 0, 6);
            content.Children.Add(images);
            content.Children.Add(Group(Shortcut(1), Shortcut(3), Shortcut(4)));
            return content;
        }

        private void UpdateKeycaps()
        {
            for (int i = 0; i < keyButtons.Length; i++)
            {
                var button = keyButtons[i];
                if (button == null) continue;
                bool listening = capture == i;
                string[] modifiers = listening ? new[] { "Ctrl" } : KimNotes.Windows.Runtime.GlobalHotkeys.ModifierLabels(keyValues[i]);
                string rawKey = listening ? "请按键" : KimNotes.Windows.Runtime.GlobalHotkeys.KeyPart(keyValues[i]);
                bool assigned = !listening && !string.IsNullOrEmpty(rawKey) && rawKey != "None";
                string value = listening ? "请按键" : assigned ? KeyLabel(rawKey) : "未设置";
                var pair = new StackPanel { Orientation = Orientation.Horizontal };
                foreach (string modifier in modifiers)
                {
                    pair.Children.Add(Keycap(modifier));
                    var plus = Text("+", Muted);
                    plus.Margin = new Thickness(4, 0, 4, 0);
                    pair.Children.Add(plus);
                }
                var key = Keycap(value, listening, minWidth: 60);
                if (!listening && !assigned)
                    ((TextBlock)key.Child).SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.SettingsMuted);
                pair.Children.Add(key);
                button.Content = pair;
                AutomationProperties.SetItemStatus(button, listening
                    ? "等待输入"
                    : assigned ? string.Join(" + ", modifiers) + " + " + value : "已停用");
            }
        }

        private static string KeyLabel(string key)
        {
            switch (key)
            {
                case "Left": return "←";
                case "Right": return "→";
                case "Up": return "↑";
                case "Down": return "↓";
                case "Oemtilde": return "~";
                case "OemMinus": return "-";
                case "Oemplus": return "=";
                case "Space": return "Space";
                default: return key.Length == 2 && key[0] == 'D' && char.IsDigit(key[1]) ? key.Substring(1) : key;
            }
        }

        private static Border Keycap(string value, bool listening = false, double minWidth = 34)
        {
            var text = Text(value);
            text.FontSize = 12.5;
            text.HorizontalAlignment = HorizontalAlignment.Center;
            if (listening) text.FontWeight = FontWeights.Medium;
            var cap = new Border
            {
                MinWidth = minWidth, Height = 27, Padding = new Thickness(7, 0, 7, 0),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Child = text
            };
            cap.SetResourceReference(Border.BackgroundProperty, listening ? DesktopCardTheme.KeycapRecording : DesktopCardTheme.SettingsPopup);
            cap.SetResourceReference(Border.BorderBrushProperty, listening ? DesktopCardTheme.KeycapRecordingEdge : DesktopCardTheme.SettingsLine);
            return cap;
        }

        internal static Border Group(params Grid[] rows)
        {
            var content = new StackPanel();
            foreach (var row in rows)
            {
                if (content.Children.Count > 0)
                {
                    var line = new Border { Height = 1, Margin = new Thickness(14, 0, 0, 0) };
                    line.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsLine);
                    content.Children.Add(line);
                }
                content.Children.Add(row);
            }
            var border = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Child = content, VerticalAlignment = VerticalAlignment.Top };
            border.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsGroup);
            border.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);
            return border;
        }

        private new static TextBlock Text(string value, Brush brush = null)
        {
            var text = FeatureWindow.Text(value, brush);
            if (brush == Muted) text.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.SettingsMuted);
            if (brush == Accent) text.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.SettingsAccent);
            return text;
        }

        private new static Button Button(string label, Action click, bool primary = false)
        {
            var button = FeatureWindow.Button(label, click, primary);
            button.SetResourceReference(Control.BackgroundProperty, primary ? DesktopCardTheme.SettingsAccent : DesktopCardTheme.SettingsInput);
            button.SetResourceReference(Control.BorderBrushProperty, primary ? DesktopCardTheme.SettingsAccent : DesktopCardTheme.SettingsLine);
            return button;
        }

        internal static RoundedToolTip SettingTip(object content = null)
        {
            var tip = new RoundedToolTip { Content = content };
            DesktopCardTheme.UseOn(tip);
            tip.SetResourceReference(Control.BackgroundProperty, DesktopCardTheme.SettingsPopup);
            tip.SetResourceReference(Control.BorderBrushProperty, DesktopCardTheme.SettingsLine);
            tip.SetResourceReference(Control.ForegroundProperty, DesktopCardTheme.Ink);
            return tip;
        }

        private StackPanel SettingLabel(string title, string errorKey = null)
        {
            var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            label.Children.Add(Text(title));
            if (errorKey != null)
            {
                var error = Text("", Warning);
                error.FontSize = 11.5;
                error.TextWrapping = TextWrapping.Wrap;
                fieldNotes.Add(errorKey, error);
                label.Children.Add(error);
            }
            return label;
        }

        private static Grid SettingRow(FrameworkElement label, FrameworkElement control, double height = 42)
        {
            var row = new Grid { MinHeight = height, Margin = new Thickness(14, 0, 14, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            control.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(control, 1);
            row.Children.Add(control);
            row.Children.Add(label);
            return row;
        }


        private static string ChoiceValue(Panel choice, string fallback) =>
            choice.Children.OfType<RadioButton>().FirstOrDefault(option => option.IsChecked == true)?.Tag as string ??
                choice.Tag as string ?? fallback;

        private static void PickChoice(Panel choice, string value)
        {
            var options = choice.Children.OfType<RadioButton>();
            (options.FirstOrDefault(option => Equals(option.Tag, value)) ?? options.First()).IsChecked = true;
        }
    }
}
