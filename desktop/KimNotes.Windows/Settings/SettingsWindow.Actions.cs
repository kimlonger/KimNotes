using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using KimNotes.utils;
using KimNotes.Windows.Presentation;
using Forms = System.Windows.Forms;

namespace KimNotes.Windows.Settings
{
    internal sealed partial class SettingsWindow
    {
        private static readonly ControlTemplate PathInputTemplate = CreatePathInputTemplate();

        private FrameworkElement BuildPaths() => Group(PathRow("便签", NotesPath, notesPath),
            PathRow("待办", TodosPath, todosPath),
            PathRow("贴图", ImagesPath, imagesPath));

        private Grid PathRow(string name, string key, TextBox field)
        {
            var label = SettingLabel(name, key);
            field.Template = PathInputTemplate;
            field.FontSize = 12;
            field.MaxLength = 32767;
            field.SetResourceReference(Control.ForegroundProperty, DesktopCardTheme.SettingsMuted);
            var pathText = Text("");
            pathText.TextWrapping = TextWrapping.Wrap;
            pathText.MaxWidth = 400;
            pathText.SetBinding(TextBlock.TextProperty, new Binding(nameof(TextBox.Text)) { Source = field });
            field.ToolTip = SettingTip(pathText);
            field.TextChanged += (sender, args) => DraftChanged(key);
            AutomationProperties.SetName(field, name + "目录");
            label.Children.Insert(1, field);

            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            var browse = PathAction("更改" + name + "目录", "M4,20 L5,15 L16,4 L20,8 L9,19 Z M13,7 L17,11", () =>
            {
                using (var picker = new Forms.FolderBrowserDialog { SelectedPath = field.Text, Description = "选择" + name + "目录" })
                {
                    if (picker.ShowDialog() != Forms.DialogResult.OK) return;
                    StagePathChange(key, field, picker.SelectedPath);
                }
            });
            actions.Children.Add(browse);
            var open = PathAction("在资源管理器中打开" + name + "目录",
                "M3,7 H9 L11,9 H21 V11 M3,7 V20 H19 L22,12 H7 L3,20", () => OpenFolder(field.Text));
            open.Margin = new Thickness(5, 0, 0, 0);
            actions.Children.Add(open);
            return SettingRow(label, actions, 56);
        }

        private void StagePathChange(string key, TextBox field, string proposed)
        {
            if (!TryDirectoryPath(proposed, out var selected))
            {
                SetFeedback("请选择有效的文件夹", isError: true);
                return;
            }
            if (SameDirectory(saved[key], selected))
            {
                field.Text = saved[key];
                return;
            }
            ShowPathMigrationPrompt(key, selected, () => field.Text = selected);
        }

        private void ShowPathMigrationPrompt(string key, string path, Action accepted)
        {
            if (modalPrompt != null) return;
            var (name, message) = key switch
            {
                NotesPath => ("便签", "勾选后，将复制原目录的全部便签和备份，包括其他账号的便签。原文件会保留，目标同名文件会被覆盖。请选择私人目录。\n取消勾选后，已打开的旧便签会先保存再关闭。切回原目录可查看旧便签。"),
                TodosPath => ("待办", "勾选后，将复制待办、备份和提醒记录，原文件会保留。\n取消勾选后，将使用新目录的待办，原文件留在原目录。"),
                _ => ("贴图", "勾选后，将复制已保存的图片。原文件会保留，目标同名文件会被覆盖。\n取消勾选后，旧图片留在原目录，新保存的图片使用新目录。")
            };
            var frame = PromptContents("更改" + name + "保存位置", message + "\n\n点击设置中的「保存」后生效。", out var buttons);
            frame.Width = 384;
            var migration = new CheckBox
            {
                Content = Text("迁移数据"), IsChecked = true,
                Style = (Style)Resources["Settings.CheckBox"], HorizontalAlignment = HorizontalAlignment.Left,
                MinHeight = 28, Padding = new Thickness(0), Margin = new Thickness(0, 6, 0, 0)
            };
            AutomationProperties.SetName(migration, "迁移数据");
            ((StackPanel)frame.Child).Children.Insert(1, migration);

            var cancel = PromptButton("取消", () => DismissPrompt());
            buttons.Children.Add(cancel);
            buttons.Children.Add(PromptButton("确认", () =>
            {
                DismissPrompt();
                pathMigrationChoices[key] = (path, migration.IsChecked == true);
                accepted();
            }, primary: true));
            ShowModalPrompt(frame, cancel);
        }

        internal static Button PathAction(string label, string icon, Action click)
        {
            var button = Button("", click);
            button.Content = VectorIcon(icon, size: 16, themedStroke: DesktopCardTheme.SettingsAccent);
            button.Padding = new Thickness(0);
            button.Height = 26;
            button.Width = 28;
            button.ToolTip = SettingTip(label);
            AutomationProperties.SetName(button, label);
            return button;
        }

        private void OpenFolder(string path)
        {
            try
            {
                if (!Directory.Exists(path)) { SetFeedback("该目录尚未创建。", isError: true); return; }
                Process.Start(new ProcessStartInfo(Path.GetFullPath(path)) { UseShellExecute = true });
            }
            catch (Exception error) when (error is IOException || error is ArgumentException || error is Win32Exception || error is UnauthorizedAccessException)
            {
                SetFeedback("无法打开目录。", isError: true);
            }
        }

        private static ControlTemplate CreatePathInputTemplate()
        {
            var layout = new FrameworkElementFactory(typeof(Grid));
            layout.SetValue(Panel.BackgroundProperty, Brushes.Transparent);
            var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
            host.SetValue(FocusableProperty, false);
            host.SetValue(OpacityProperty, 0d);
            host.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
            layout.AppendChild(host);
            var preview = new FrameworkElementFactory(typeof(TextBlock), "PathPreview");
            preview.SetValue(TextBlock.TextProperty, new TemplateBindingExtension(TextBox.TextProperty));
            preview.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            preview.SetValue(TextBlock.TextWrappingProperty, TextWrapping.NoWrap);
            preview.SetValue(IsHitTestVisibleProperty, false);
            layout.AppendChild(preview);
            var template = new ControlTemplate(typeof(TextBox)) { VisualTree = layout };
            var edit = new Trigger { Property = IsKeyboardFocusWithinProperty, Value = true };
            edit.Setters.Add(new Setter(OpacityProperty, 1d, "PART_ContentHost"));
            edit.Setters.Add(new Setter(VisibilityProperty, Visibility.Hidden, "PathPreview"));
            template.Triggers.Add(edit);
            return template;
        }

        private FrameworkElement BuildAccount(CloudSync sync)
        {
            const double size = 52;
            var logo = new TitleLogo { Width = 36, Height = 36 };
            var portrait = new Image
            {
                Stretch = Stretch.UniformToFill,
                Clip = new EllipseGeometry(new Point(size / 2, size / 2), size / 2, size / 2)
            };
            var avatar = new Grid { Width = size, Height = size };
            var circle = new Border { CornerRadius = new CornerRadius(size / 2), Child = logo };
            avatar.Children.Add(circle);
            avatar.Children.Add(portrait);
            var loginBadge = new Border
            {
                Width = 20, Height = 20, CornerRadius = new CornerRadius(10),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, -1, -1), BorderThickness = new Thickness(1),
                IsHitTestVisible = false,
                Child = VectorIcon("M10,11 A4,4 0 1 1 2,11 A4,4 0 1 1 10,11 M10,11 H22 M17,11 V15 M21,11 V14",
                    size: 14, themedStroke: DesktopCardTheme.SettingsAccent)
            };
            loginBadge.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsPopup);
            loginBadge.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);
            avatar.Children.Add(loginBadge);
            var entry = NavButton("account", avatar);
            entry.Style = (Style)Resources["Settings.AccountNav"];
            var hint = SettingTip();
            entry.ToolTip = hint;

            pages["account"] = new AccountPanel(sync, this, embedded: true, applySettings: changes =>
            {
                string error = applySettings(changes);
                if (string.IsNullOrEmpty(error)) AcceptCurrentStorageLocations();
                return error;
            });
            byte[] sidebarAvatar = null;
            void RefreshAccount()
            {
                var session = sync.Session;
                bool signedIn = session != null && !sync.NeedsLogin;
                var bytes = signedIn ? sync.AvatarImage : null;
                if (!ReferenceEquals(sidebarAvatar, bytes))
                {
                    sidebarAvatar = bytes;
                    portrait.Source = Avatar(bytes);
                }
                logo.IsMonochrome = !signedIn;
                logo.Visibility = portrait.Source == null ? Visibility.Visible : Visibility.Collapsed;
                loginBadge.Visibility = signedIn ? Visibility.Collapsed : Visibility.Visible;
                circle.SetResourceReference(Border.BackgroundProperty, signedIn ? DesktopCardTheme.SettingsSelected : DesktopCardTheme.SettingsGuestAvatar);
                string label = signedIn ? "账号与同步" : session == null ? "登录账号" : "重新登录";
                hint.Content = label;
                AutomationProperties.SetName(entry, label);
                AutomationProperties.SetItemStatus(entry, signedIn ? "已登录" : session == null ? "未登录" : "登录已失效");
            }

            bool closed = false;
            void ScheduleRefresh()
            {
                if (!Dispatcher.HasShutdownStarted)
                    Dispatcher.BeginInvoke(new Action(() => { if (!closed) RefreshAccount(); }));
            }
            sync.Changed += ScheduleRefresh;
            Closed += (sender, args) =>
            {
                closed = true;
                sync.Changed -= ScheduleRefresh;
                portrait.Source = null;
                sidebarAvatar = null;
            };
            RefreshAccount();
            return entry;
        }

        private void ShowResetPrompt()
        {
            if (resetPrompt?.IsOpen == true || activePage == null || !Fields.ContainsKey(activePage)) return;
            var frame = PromptContents("恢复「" + PageNames[activePage] + "」的默认设置？", "点击「保存」后生效。", out var buttons);
            var cancel = Button("取消", () => DismissPrompt());
            buttons.Children.Add(cancel);
            buttons.Children.Add(PromptButton("恢复默认", () => { DismissPrompt(); StageDefaults(); }, primary: true));
            var prompt = new Popup
            {
                Placement = PlacementMode.Top, PlacementTarget = resetButton, VerticalOffset = -5,
                AllowsTransparency = true, StaysOpen = false, Child = frame
            };
            resetPrompt = prompt;
            prompt.Closed += (sender, args) =>
            {
                if (resetPrompt == prompt) resetPrompt = null;
                prompt.Child = null;
                prompt.PlacementTarget = null;
                MemoryReclaimer.SurfacesReleased();
            };
            frame.PreviewKeyDown += (sender, args) =>
            {
                if (args.Key == Key.Escape) { args.Handled = true; DismissPrompt(); resetButton.Focus(); }
            };
            resetPrompt.IsOpen = true;
            cancel.Focus();
        }

        private void ShowClosePrompt(string message, Action discard, Action save)
        {
            if (modalPrompt != null) return;
            if (resetPrompt?.IsOpen == true) resetPrompt.IsOpen = false;
            var frame = PromptContents("要保存修改吗？", message, out var buttons);
            var cancel = PromptButton("取消", () => DismissPrompt());
            buttons.Children.Add(PromptButton("不保存", () => { DismissPrompt(); discard(); }));
            buttons.Children.Add(cancel);
            buttons.Children.Add(PromptButton("保存", () => { DismissPrompt(); save(); }, primary: true));
            ShowModalPrompt(frame, cancel);
        }

        private void ShowModalPrompt(Border frame, Button initialFocus)
        {
            frame.HorizontalAlignment = HorizontalAlignment.Center;
            frame.VerticalAlignment = VerticalAlignment.Center;
            modalPrompt = new Border { Child = frame };
            modalPrompt.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsScrim);
            settingsSurface.Children[0].IsEnabled = false;
            settingsSurface.Children.Add(modalPrompt);
            KeyboardNavigation.SetTabNavigation(modalPrompt, KeyboardNavigationMode.Cycle);
            initialFocus.Focus();
        }

        private bool DismissPrompt()
        {
            if (resetPrompt?.IsOpen == true) { resetPrompt.IsOpen = false; return true; }
            if (modalPrompt == null) return false;
            settingsSurface.Children.Remove(modalPrompt);
            settingsSurface.Children[0].IsEnabled = true;
            modalPrompt = null;
            nav[activePage].Focus();
            return true;
        }

        private static Border PromptContents(string title, string message, out StackPanel buttons)
        {
            var stack = new StackPanel();
            var heading = Text(title);
            heading.FontSize = 15;
            heading.FontWeight = FontWeights.SemiBold;
            stack.Children.Add(heading);
            var description = Text(message, Muted);
            description.TextWrapping = TextWrapping.Wrap;
            description.Margin = new Thickness(0, 8, 0, 14);
            stack.Children.Add(description);
            buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            stack.Children.Add(buttons);
            var border = new Border { Width = 340, Padding = new Thickness(16), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Child = stack };
            DesktopCardTheme.UseOn(border);
            border.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsPopup);
            border.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);
            return border;
        }

        private static Button PromptButton(string label, Action action, bool primary = false)
        {
            var button = Button(label, action, primary);
            button.Margin = new Thickness(6, 0, 0, 0);
            button.MinWidth = 78;
            return button;
        }
    }
}
