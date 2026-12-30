using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using KimNotes.utils;
using KimNotes.Windows.Presentation;
using static KimNotes.Windows.Settings.FeatureWindow;

namespace KimNotes.Windows.Settings
{
    internal sealed partial class AccountPanel
    {
        private const double CardInset = 14;
        private const double ActionHeight = 36;
        private const string ProfilePencil = "M4,20 L5,15 L16,4 L20,8 L9,19 Z M13,7 L17,11";
        private const string OpenEye = "M2,12 Q6,6 12,6 Q18,6 22,12 Q18,18 12,18 Q6,18 2,12 Z M9,12 A3,3 0 1 1 15,12 A3,3 0 1 1 9,12";
        private const string ClosedEye = "M3,10 Q12,20 21,10 M7,14 L5,17 M12,15 V19 M17,14 L19,17";
        private static readonly Style CredentialFrameStyle = CreateCredentialFrameStyle();
        private readonly RowDefinition secondaryActions = new RowDefinition();
        private readonly Button passwordToggle = IconAction("显示密码", ClosedEye);
        private readonly StackPanel accountContent = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        private readonly Border accountSummary = new Border { CornerRadius = new CornerRadius(8) };
        private readonly Border summaryDivider = new Border { Height = 1, Margin = new Thickness(0, 0, 0, 10) };
        private readonly TextBlock syncContentLabel = Text("同步内容：");
        private readonly TextBlock syncContent = Text("便签（含附图）、待办", Muted);

        private static (FrameworkElement Content, Func<AccountStorageLocations> ReadLocations) BuildStorageConfirmation(
            string explanation, string address, AccountStorageLocations locations, Func<Window, string, string, string> editDirectory)
        {
            var content = new StackPanel();
            if (explanation != null)
            {
                var summary = Text(explanation);
                summary.TextWrapping = TextWrapping.Wrap;
                summary.FontSize = 13.5;
                summary.LineHeight = 22;
                summary.Margin = new Thickness(0, 0, 0, 12);
                content.Children.Add(summary);
            }

            var account = Text($"新账号：{address}");
            account.FontWeight = FontWeights.SemiBold;
            account.TextWrapping = TextWrapping.Wrap;
            account.Margin = new Thickness(0, 0, 0, 10);
            content.Children.Add(account);

            var heading = Text(editDirectory == null ? "原账号使用的目录" : "新账号的保存位置");
            heading.Margin = new Thickness(0, 0, 0, 5);
            content.Children.Add(heading);
            var notes = Text(locations.Notes);
            var todos = Text(locations.Todos);
            var images = Text(locations.Images);
            content.Children.Add(SettingsWindow.Group(PathRow("便签", notes), PathRow("待办", todos), PathRow("贴图", images)));
            return (content, () => new AccountStorageLocations(notes.Text, todos.Text, images.Text));

            Grid PathRow(string name, TextBlock value)
            {
                var label = Text(name);
                value.FontSize = 12;
                value.TextTrimming = TextTrimming.CharacterEllipsis;
                value.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.SettingsMuted);

                var fullPath = Text("");
                fullPath.TextWrapping = TextWrapping.Wrap;
                fullPath.MaxWidth = 400;
                fullPath.SetBinding(TextBlock.TextProperty, new Binding(nameof(TextBlock.Text)) { Source = value });
                value.ToolTip = SettingsWindow.SettingTip(fullPath);

                var fields = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                fields.Children.Add(label);
                fields.Children.Add(value);
                var row = new Grid { MinHeight = 52, Margin = new Thickness(14, 0, 14, 0) };
                row.Children.Add(fields);
                if (editDirectory != null)
                {
                    const string pencil = "M4,20 L5,15 L16,4 L20,8 L9,19 Z M13,7 L17,11";
                    string action = "更改" + name + "目录";
                    var edit = SettingsWindow.PathAction(action, pencil, () =>
                    {
                        string path = editDirectory(Window.GetWindow(row), value.Text, action + "，请选择空目录");
                        if (!string.IsNullOrEmpty(path)) value.Text = path;
                    });
                    edit.Margin = new Thickness(8, 0, 0, 0);
                    edit.VerticalAlignment = VerticalAlignment.Center;
                    row.ColumnDefinitions.Add(new ColumnDefinition());
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    Grid.SetColumn(edit, 1);
                    row.Children.Add(edit);
                }
                return row;
            }
        }

        private Grid BuildCard()
        {
            var details = accountContent;
            if (embedded)
            {
                details = new StackPanel();
                accountSummary.Child = details;
                accountSummary.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);
                summaryDivider.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsLine);
                accountContent.Children.Add(accountSummary);
            }
            details.Children.Add(BuildIdentity());
            AddCredentials();
            details.Children.Add(fields);
            if (embedded) details.Children.Add(summaryDivider);
            details.Children.Add(BuildStatus());
            accountContent.Children.Add(BuildActions());
            var viewport = new Grid();
            if (embedded) accountContent.MaxWidth = 396;
            viewport.Children.Add(accountContent);
            return viewport;
        }

        private Grid BuildIdentity()
        {
            var identity = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            if (!embedded)
            {
                identity.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                identity.ColumnDefinitions.Add(new ColumnDefinition());
                var portrait = new Grid
                {
                    Width = 46, Height = 46, Margin = new Thickness(0, 0, 10, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Clip = new EllipseGeometry(new Point(23, 23), 23, 23)
                };
                portrait.SetResourceReference(Panel.BackgroundProperty, DesktopCardTheme.Field);
                portrait.Children.Add(avatar);
                portrait.Children.Add(fallback);
                identity.Children.Add(portrait);
                Grid.SetColumn(names, 1);
            }

            var title = new DockPanel { HorizontalAlignment = HorizontalAlignment.Left };
            profile.Width = profile.Height = 26;
            profile.Margin = new Thickness(3, 0, 0, 0);
            DockPanel.SetDock(profile, Dock.Right);
            title.Children.Add(profile);
            accountName.FontSize = 16;
            accountName.FontWeight = FontWeights.SemiBold;
            accountName.VerticalAlignment = VerticalAlignment.Center;
            accountName.TextTrimming = TextTrimming.CharacterEllipsis;
            title.Children.Add(accountName);
            names.Children.Add(title);
            accountInfo.FontSize = 12.5;
            accountInfo.TextTrimming = TextTrimming.CharacterEllipsis;
            accountInfo.Margin = new Thickness(0, 3, 0, 0);
            names.Children.Add(accountInfo);
            identity.Children.Add(names);
            return identity;
        }

        private void AddCredentials()
        {
            StyleCredential(email, "邮箱");
            fields.Children.Add(Text("邮箱", Muted));
            var emailFrame = CredentialFrame(email);
            emailFrame.Margin = new Thickness(0, 4, 0, 8);
            fields.Children.Add(emailFrame);

            fields.Children.Add(Text("密码", Muted));
            var passwordRow = new Grid();
            passwordRow.ColumnDefinitions.Add(new ColumnDefinition());
            passwordRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            passwordToggle.Margin = new Thickness(0, 0, 3, 0);
            passwordToggle.Click += (sender, args) => SetPasswordVisibility(!reveal, focus: true);
            var inputs = new Grid();
            StyleCredential(password, "密码");
            StyleCredential(visiblePassword, "密码");
            inputs.Children.Add(password);
            inputs.Children.Add(visiblePassword);
            passwordRow.Children.Add(inputs);
            Grid.SetColumn(passwordToggle, 1);
            passwordRow.Children.Add(passwordToggle);
            fields.Children.Add(CredentialFrame(passwordRow));
            fields.Children.Add(rememberPassword);
            AttachRememberedLoginMenu(emailFrame);
        }

        private void SetPasswordVisibility(bool visible, bool focus)
        {
            reveal = visible;
            if (reveal) visiblePassword.Text = password.Password;
            else
            {
                password.Password = visiblePassword.Text;
                visiblePassword.Clear();
            }
            string action = reveal ? "隐藏密码" : "显示密码";
            passwordToggle.Content = VectorIcon(reveal ? OpenEye : ClosedEye, Muted, 16);
            ((RoundedToolTip)passwordToggle.ToolTip).Content = action;
            AutomationProperties.SetName(passwordToggle, action);
            visiblePassword.Visibility = reveal ? Visibility.Visible : Visibility.Collapsed;
            password.Visibility = reveal ? Visibility.Collapsed : Visibility.Visible;
            if (!focus) return;
            if (reveal)
            {
                visiblePassword.Focus();
                visiblePassword.CaretIndex = visiblePassword.Text.Length;
            }
            else password.Focus();
        }

        private static Button IconAction(string label, string glyph, Action click = null)
        {
            var button = Button(label, click);
            button.Content = VectorIcon(glyph, Muted, 16);
            button.Width = 28;
            button.Height = 26;
            button.Padding = new Thickness(0);
            button.FocusVisualStyle = null;
            button.Background = button.BorderBrush = Brushes.Transparent;
            AutomationProperties.SetName(button, label);
            var hint = new RoundedToolTip { Content = label };
            hint.SetResourceReference(BackgroundProperty, DesktopCardTheme.Surface);
            hint.SetResourceReference(BorderBrushProperty, DesktopCardTheme.Line);
            hint.SetResourceReference(ForegroundProperty, DesktopCardTheme.Ink);
            button.ToolTip = hint;
            return button;
        }

        private static void StyleCredential(Control input, string label)
        {
            input.Padding = new Thickness(9, 0, 7, 0);
            input.BorderThickness = new Thickness(0);
            input.Background = Brushes.Transparent;
            input.FocusVisualStyle = null;
            input.VerticalContentAlignment = VerticalAlignment.Center;
            input.SetResourceReference(ForegroundProperty, DesktopCardTheme.Ink);
            AutomationProperties.SetName(input, label);
        }

        private static Border CredentialFrame(UIElement input) => new Border
        {
            Style = CredentialFrameStyle, Height = 36, Margin = new Thickness(0, 4, 0, 0), Child = input
        };

        private static Style CreateCredentialFrameStyle()
        {
            var style = new Style(typeof(Border));
            style.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension(DesktopCardTheme.SearchSurface)));
            style.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension(DesktopCardTheme.SearchBorder)));
            style.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(1)));
            style.Setters.Add(new Setter(Border.CornerRadiusProperty, new CornerRadius(6)));
            var focus = new Trigger { Property = IsKeyboardFocusWithinProperty, Value = true };
            focus.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension(DesktopCardTheme.Accent)));
            style.Triggers.Add(focus);
            return style;
        }

        private Border BuildStatus()
        {
            statusSurface.Padding = new Thickness(11, 7, 11, 8);
            statusSurface.Margin = new Thickness(0, 10, 0, 0);
            statusSurface.CornerRadius = new CornerRadius(8);
            statusSurface.BorderThickness = new Thickness(1);
            statusSurface.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.Field);
            statusSurface.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.Line);
            var details = new Grid();
            details.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            details.ColumnDefinitions.Add(new ColumnDefinition());
            syncLabel.VerticalAlignment = VerticalAlignment.Top;
            syncLabel.LineHeight = status.LineHeight = 20;
            syncLabel.LineStackingStrategy = status.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            status.TextWrapping = TextWrapping.Wrap;
            status.TextTrimming = TextTrimming.CharacterEllipsis;
            status.MaxHeight = status.LineHeight * 3;
            var fullStatus = Text("", Muted);
            fullStatus.MaxWidth = 290;
            fullStatus.TextWrapping = TextWrapping.Wrap;
            fullStatus.SetBinding(TextBlock.TextProperty, new Binding(nameof(TextBlock.Text)) { Source = status });
            var hint = new RoundedToolTip { Content = fullStatus };
            hint.SetResourceReference(BackgroundProperty, DesktopCardTheme.Surface);
            hint.SetResourceReference(BorderBrushProperty, DesktopCardTheme.Line);
            hint.SetResourceReference(ForegroundProperty, DesktopCardTheme.Ink);
            status.ToolTip = hint;

            void AddSyncRow(TextBlock label, TextBlock value, Thickness margin)
            {
                int row = details.RowDefinitions.Count;
                details.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                label.FontWeight = FontWeights.SemiBold;
                label.Margin = value.Margin = margin;
                Grid.SetRow(label, row);
                Grid.SetRow(value, row);
                Grid.SetColumn(value, 1);
                details.Children.Add(label);
                details.Children.Add(value);
            }

            if (embedded)
            {
                syncContent.TextWrapping = TextWrapping.Wrap;
                AddSyncRow(syncContentLabel, syncContent, new Thickness(0, 0, 0, 4));
            }
            AddSyncRow(syncLabel, status, new Thickness(0));
            AddSyncRow(syncTimeLabel, lastSync, new Thickness(0, 4, 0, 0));
            statusSurface.Child = details;
            return statusSurface;
        }

        private Grid BuildActions()
        {
            var buttons = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            buttons.ColumnDefinitions.Add(new ColumnDefinition());
            buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            buttons.ColumnDefinitions.Add(new ColumnDefinition());
            buttons.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ActionHeight) });
            buttons.RowDefinitions.Add(secondaryActions);
            login.Height = synchronize.Height = signOut.Height = ActionHeight;
            Grid.SetColumnSpan(login, 3);
            Grid.SetColumn(synchronize, 2);
            Grid.SetRow(register, 1);
            register.Background = Brushes.Transparent;
            register.BorderBrush = Brushes.Transparent;
            register.SetResourceReference(ForegroundProperty, DesktopCardTheme.Accent);
            buttons.Children.Add(login);
            buttons.Children.Add(register);
            buttons.Children.Add(signOut);
            buttons.Children.Add(synchronize);
            return buttons;
        }

        private void SetAccountLayout(bool signedIn, bool hasSession)
        {
            accountContent.Margin = embedded
                ? new Thickness(0, 0, 0, signedIn ? 36 : 0)
                : new Thickness(CardInset, signedIn ? 8 : 11, CardInset, signedIn ? 28 : 11);
            if (embedded)
            {
                var visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
                summaryDivider.Visibility = syncContentLabel.Visibility = syncContent.Visibility = visibility;
                accountSummary.Padding = signedIn ? new Thickness(12, 10, 12, 11) : new Thickness(0);
                accountSummary.BorderThickness = new Thickness(signedIn ? 1 : 0);
                statusSurface.Padding = signedIn ? new Thickness(0) : new Thickness(11, 7, 11, 8);
                statusSurface.Margin = signedIn ? new Thickness(0) : new Thickness(0, 10, 0, 0);
                statusSurface.BorderThickness = new Thickness(signedIn ? 0 : 1);
                if (signedIn)
                {
                    accountSummary.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsGroup);
                    statusSurface.ClearValue(Border.BackgroundProperty);
                }
                else
                {
                    accountSummary.ClearValue(Border.BackgroundProperty);
                    statusSurface.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.Field);
                }
            }
            secondaryActions.Height = new GridLength(signedIn ? 0 : ActionHeight + 6);
            Grid.SetRow(signOut, signedIn ? 0 : 1);
            Grid.SetColumn(signOut, signedIn ? 0 : 2);
            Grid.SetColumnSpan(register, hasSession ? 1 : 3);
            register.Height = hasSession ? ActionHeight : 30;
        }
    }
}
