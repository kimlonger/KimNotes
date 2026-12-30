using System;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using KimNotes.utils;
using KimNotes.Windows.Presentation;
using KimNotes.Windows.Runtime;

namespace KimNotes.Windows.Settings
{
    internal sealed partial class SettingsWindow
    {
        private static readonly (string Version, string Date, string[] Changes)[] ReleaseNotes =
        {
            ("1.4.28", "2026-12-30", new[]
            {
                "新增便签与贴图透明度调节及小羊鼠标穿透按钮，透明状态下可一键切换鼠标穿透并继续拖动或右键操作。",
                "新增便签双击标题栏动态卷起、便签内搜索（Ctrl+F）与全局显隐便签快捷键，升级后优先保留已有快捷键配置。",
                "设置页新增「待办」新建默认提醒（5/15/30 分钟、自定义当日不跨天、不提醒）与默认优先级，联动新建待办弹窗。",
                "设置侧栏与关于页新增官网使用说明书入口；工作总结支持按日期区间保留素材编辑与快照刷新。",
                "优化多屏混合 DPI 定位、跨屏失焦与显示器断开恢复、贴图滚轮缩放流畅度、输入中暂缓云同步及待办排队提醒。"
            }),
            ("1.4.27", "2026-12-25", new[]
            {
                "新增「工作总结」工具，可按日/周/月或自定义区间汇总便签图文与待办，支持自定义模板与云端历史。",
                "深度优化内存占用，空闲自动释放图形资源，主题水彩与关闭窗口及时回收内存。",
                "新增「墨灰」「素纸」共 10 套主题，全面优化全局字号、窗口排版、待办拆分提醒及列表双击打开。",
                "便签支持局部排版、实时试色、选中翻译与新建尺寸记忆；截屏新增放大镜取色，贴图支持高清平滑滚轮缩放。",
                "文件互传新增局域网与 IPv6 直连提速，并保持兼容旧版传输。"
            }),
            ("1.4.26", "2026-12-08", new[]
            {
                "安装版可在应用内下载并安装更新。",
                "设置页支持调整主题和待办保存目录，升级后保留已选目录。",
                "改进便签历史版本的恢复，以及多设备之间的同步。"
            }),
            ("1.4.25", "2026-12-01", new[]
            {
                "新版启动时会先尝试让旧版保存并退出，首次启动会提示登录。",
                "在网页完成桌面发起的注册后会自动登录，也可记住账号和密码。",
                "便签贴边后可以拖动页签，确认和错误提示会随当前主题显示。",
                "安装包内附启动检测脚本。"
            }),
            ("1.4.24", "2026-11-26", new[]
            {
                "新增主题，便签贴边页签显示正文开头四个字。",
                "便签图片支持滚轮缩放，截图新增画笔、文字与箭头样式。",
                "新增待办独立窗口和优先级标记，支持在官网编辑账号资料。"
            }),
            ("1.4.23", "2026-11-24", new[]
            {
                "文件互传支持 8 位取件码、多文件与文件夹，发送和接收可在后台进行。",
                "便签支持贴边收起，便签列表可查看和恢复历史版本。"
            })
        };

        private SettingsActivity settingsActivity;
        private static Uri InformationWebsite => DesktopEndpoints.WebsiteRoot ?? new Uri("https://notes.example.com/");
        private Action checkForUpdates;
        private DispatcherOperation informationRefresh;
        private readonly Dictionary<string, Button> noticeRows = new Dictionary<string, Button>();
        private SettingsActivity.Notice readingNotice;
        private double noticeListOffset;

        internal void ConnectInformation(SettingsActivity activity, Action checkUpdates)
        {
            settingsActivity = activity;
            checkForUpdates = checkUpdates;
            settingsActivity.Changed += QueueInformationRefresh;
            nav["notify"].Unchecked += (sender, args) => readingNotice = null;
            PreviewKeyDown += (sender, args) =>
            {
                if (activePage != "notify" || readingNotice == null || args.Key != Key.Escape || args.Handled) return;
                args.Handled = true;
                ReturnToNotices();
            };
            Closed += (sender, args) =>
            {
                settingsActivity.Changed -= QueueInformationRefresh;
                informationRefresh?.Abort();
            };
            RefreshInformation();
        }

        private void QueueInformationRefresh()
        {
            if (Dispatcher.HasShutdownStarted || informationRefresh?.Status == DispatcherOperationStatus.Pending) return;
            informationRefresh = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (activePage != "notify") { RefreshInformation(); return; }
                if (readingNotice != null) { RefreshInformationBadges(); return; }
                double offset = scroll.VerticalOffset;
                string focusedId = (Keyboard.FocusedElement as Button)?.Tag as string;
                RefreshInformation();
                if (focusedId != null && noticeRows.TryGetValue(focusedId, out var row)) row.Focus();
                scroll.ScrollToVerticalOffset(offset);
            }));
        }

        private string InformationBadge(string page)
        {
            if (page == "notify" && settingsActivity?.UnreadCount > 0)
                return settingsActivity.UnreadCount.ToString(CultureInfo.CurrentCulture);
            return page == "changelog" && settingsActivity?.HasUnseenUpdate == true ? "新" : null;
        }

        private FrameworkElement BuildInformationPage(string page)
        {
            switch (page)
            {
                case "notify": return readingNotice == null ? BuildNotifications() : BuildNoticeDetail(readingNotice);
                case "changelog": return BuildChangelog();
                case "about": return BuildAbout();
                default: throw new ArgumentOutOfRangeException(nameof(page));
            }
        }

        private FrameworkElement BuildInformationActions(string page)
        {
            if (page != "notify" || settingsActivity == null) return null;
            if (readingNotice != null) return InformationLink("返回列表", ReturnToNotices);
            if (settingsActivity.Notices.Count == 0) return null;
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            if (settingsActivity.UnreadCount > 0)
            {
                var markRead = InformationLink("全部已读", settingsActivity.MarkRead);
                markRead.Margin = new Thickness(0, 0, 12, 0);
                actions.Children.Add(markRead);
            }
            actions.Children.Add(InformationLink("清空", settingsActivity.Clear, muted: true));
            return actions;
        }

        private FrameworkElement BuildNotifications()
        {
            noticeRows.Clear();
            if (settingsActivity == null || settingsActivity.Notices.Count == 0)
            {
                var empty = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 65, 0, 0) };
                empty.Children.Add(VectorIcon("M5,16 L7,14 V10 A5,5 0 0 1 17,10 V14 L19,16 Z M9,19 Q12,22 15,19", Muted, 24));
                var caption = Text("暂无通知", Muted);
                caption.Margin = new Thickness(0, 7, 0, 0);
                empty.Children.Add(caption);
                return empty;
            }

            var rows = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
            var today = DateTime.Now.Date;
            int count = settingsActivity.Notices.Count;
            for (int index = 0; index < count; index++)
            {
                var notice = settingsActivity.Notices[index];
                var content = new Grid();
                content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(13) });
                content.ColumnDefinitions.Add(new ColumnDefinition());
                content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(23) });
                content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                var dot = new Border
                {
                    Width = 6, Height = 6, CornerRadius = new CornerRadius(3),
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                    Visibility = notice.Unread ? Visibility.Visible : Visibility.Hidden
                };
                dot.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsAccent);
                content.Children.Add(dot);

                var heading = Text(notice.Title, notice.Unread ? null : Muted);
                heading.FontSize = 14;
                heading.FontWeight = notice.Unread ? FontWeights.SemiBold : FontWeights.Normal;
                heading.TextTrimming = TextTrimming.CharacterEllipsis;
                heading.VerticalAlignment = VerticalAlignment.Center;
                AutomationProperties.SetItemStatus(heading, notice.Unread ? "未读" : "已读");
                Grid.SetColumn(heading, 1);
                content.Children.Add(heading);

                var time = Text(NoticeTime(notice.LocalTime, today), Muted);
                time.FontSize = 12;
                time.Margin = new Thickness(12, 0, 0, 0);
                time.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(time, 2);
                content.Children.Add(time);

                var summary = Text(string.Join(" ", notice.Detail.Split(new[] { '\r', '\n' },
                    StringSplitOptions.RemoveEmptyEntries).Select(line => line.Trim())), Muted);
                summary.FontSize = 12.5;
                summary.Margin = new Thickness(0, 5, 0, 0);
                summary.TextWrapping = TextWrapping.Wrap;
                summary.ClipToBounds = true;
                summary.LineHeight = 20;
                summary.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
                summary.MaxHeight = 40;
                Grid.SetColumn(summary, 1);
                Grid.SetColumnSpan(summary, 2);
                Grid.SetRow(summary, 1);
                content.Children.Add(summary);

                var arrow = VectorIcon("M9,5 L16,12 L9,19", Muted, 12);
                arrow.HorizontalAlignment = HorizontalAlignment.Right;
                arrow.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(arrow, 3);
                Grid.SetRowSpan(arrow, 2);
                content.Children.Add(arrow);

                var open = new Button { Content = content, Tag = notice.Id, Style = (Style)Resources["Settings.NoticeRow"] };
                AutomationProperties.SetName(open, notice.Title);
                AutomationProperties.SetItemStatus(open, notice.Unread ? "未读" : "已读");
                AutomationProperties.SetAutomationId(open, "NoticeRow_" + notice.Id);
                open.Click += (sender, args) => OpenNotice(notice);
                noticeRows[notice.Id] = open;

                var item = new Border
                {
                    Child = open, CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(1),
                    Margin = new Thickness(0, 0, 0, index + 1 < count ? 7 : 0)
                };
                item.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);
                item.SetResourceReference(Border.BackgroundProperty,
                    notice.Unread ? DesktopCardTheme.SettingsNoticeUnread : DesktopCardTheme.SettingsGroup);
                rows.Children.Add(item);
            }

            return rows;
        }

        private void OpenNotice(SettingsActivity.Notice notice)
        {
            noticeListOffset = scroll.VerticalOffset;
            readingNotice = notice;
            settingsActivity.MarkRead(notice.Id);
            SelectPage("notify");
            ((FrameworkElement)scroll.Content).Focus();
        }

        private void ReturnToNotices()
        {
            var previous = readingNotice;
            readingNotice = null;
            SelectPage("notify");
            if (previous != null && noticeRows.TryGetValue(previous.Id, out var row)) row.Focus();
            else nav["notify"].Focus();
            scroll.ScrollToVerticalOffset(noticeListOffset);
        }

        private static FrameworkElement BuildNoticeDetail(SettingsActivity.Notice notice)
        {
            var content = new StackPanel();
            var heading = Text(notice.Title);
            heading.FontSize = 17;
            heading.FontWeight = FontWeights.SemiBold;
            heading.TextWrapping = TextWrapping.Wrap;
            content.Children.Add(heading);
            var time = Text(notice.LocalTime.ToString("yyyy-MM-dd HH:mm"), Muted);
            time.FontSize = 12;
            time.Margin = new Thickness(0, 5, 0, 0);
            content.Children.Add(time);
            if (!string.IsNullOrWhiteSpace(notice.Detail))
            {
                var body = Text(notice.Detail);
                body.TextWrapping = TextWrapping.Wrap;
                body.LineHeight = 23;
                body.Margin = new Thickness(0, 14, 0, 0);
                AutomationProperties.SetAutomationId(body, "NoticeDetail");
                content.Children.Add(body);
            }
            var panel = new Border
            {
                Child = content, Padding = new Thickness(16), CornerRadius = new CornerRadius(10), Focusable = true,
                BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Top
            };
            panel.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsGroup);
            panel.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);
            AutomationProperties.SetName(panel, notice.Title);
            return panel;
        }

        private FrameworkElement BuildChangelog()
        {
            settingsActivity?.SeeUpdate();
            var releases = new StackPanel();
            if (settingsActivity?.AvailableVersion is string version)
            {
                var available = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
                var visit = InformationLink("查看官网更新", () => OpenInformationWebsite("changelog/"));
                DockPanel.SetDock(visit, Dock.Right);
                available.Children.Add(visit);
                var label = Text("发现新版本 " + version, Accent);
                label.FontWeight = FontWeights.SemiBold;
                available.Children.Add(label);
                releases.Children.Add(available);
            }
            foreach (var item in ReleaseNotes)
            {
                var block = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
                var date = Text(item.Date, Muted);
                date.FontSize = 12;
                DockPanel.SetDock(date, Dock.Right);
                row.Children.Add(date);
                var number = Text(item.Version);
                number.FontSize = 15;
                number.FontWeight = FontWeights.SemiBold;
                if (item.Version == SettingsActivity.InstalledVersion)
                {
                    DockPanel.SetDock(number, Dock.Left);
                    row.Children.Add(number);
                    var installed = Text("当前版本", Accent);
                    installed.FontSize = 11;
                    var badge = new Border
                    {
                        Child = installed, CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1.5, 6, 1.5),
                        Margin = new Thickness(8, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    badge.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsSelected);
                    row.Children.Add(badge);
                }
                else row.Children.Add(number);
                block.Children.Add(row);
                foreach (var line in item.Changes)
                {
                    var change = Text("•  " + line, Muted);
                    change.TextWrapping = TextWrapping.Wrap;
                    change.FontSize = 12.5;
                    change.Margin = new Thickness(0, 0, 0, 4);
                    block.Children.Add(change);
                }
                var divider = new Border { Child = block, BorderThickness = new Thickness(0, 0, 0, 1), Margin = new Thickness(0, 0, 0, 7) };
                divider.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);
                releases.Children.Add(divider);
            }

            var more = Button("查看更多", () => OpenInformationWebsite("changelog/"));
            more.HorizontalAlignment = HorizontalAlignment.Left;
            releases.Children.Add(more);
            return releases;
        }

        private FrameworkElement BuildAbout()
        {
            var product = Text("小羊便签");
            product.FontSize = 22;
            product.FontWeight = FontWeights.SemiBold;
            var message = Text("随手落笔的此刻，便是未来的浮木", Muted);
            message.FontSize = 13;
            message.TextWrapping = TextWrapping.Wrap;
            message.Margin = new Thickness(0, 3, 0, 0);
            var introduction = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            introduction.Children.Add(product);
            introduction.Children.Add(message);

            var logo = new Border
            {
                Width = 54, Height = 54, CornerRadius = new CornerRadius(14),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0),
                Child = new TitleLogo { Width = 38, Height = 38 }
            };
            logo.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsSelected);
            DockPanel.SetDock(logo, Dock.Left);
            var header = new DockPanel { Margin = new Thickness(0, 10, 0, 18) };
            header.Children.Add(logo);
            header.Children.Add(introduction);

            var number = Text(SettingsActivity.InstalledVersion);
            var versionInfo = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            versionInfo.Children.Add(number);
            if (settingsActivity?.HasCheckedVersion == true)
            {
                var label = Text(settingsActivity.AvailableVersion == null ? "已是最新" : "有新版本", Accent);
                label.FontSize = 11;
                var badge = new Border
                {
                    CornerRadius = new CornerRadius(8), Padding = new Thickness(7, 1.5, 7, 1.5),
                    Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Child = label
                };
                badge.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsSelected);
                versionInfo.Children.Add(badge);
            }
            var check = AboutAction("检查更新", "AboutCheckUpdates", "M20,4 V10 H14 M20,10 A8,8 0 1 0 19,17",
                () => checkForUpdates?.Invoke());
            check.IsEnabled = checkForUpdates != null;
            var versionRow = AboutRow("版本", versionInfo, check);

            var website = Text(InformationWebsite.GetLeftPart(UriPartial.Authority));
            website.TextWrapping = TextWrapping.Wrap;
            website.HorizontalAlignment = HorizontalAlignment.Left;
            var open = AboutAction("打开", "AboutOpenWebsite", "M13,5 H19 V11 M19,5 L11,13 M11,7 H5 V19 H17 V13",
                () => OpenInformationWebsite(""));
            AutomationProperties.SetName(open, "打开官网");

            var guide = Text("各功能操作说明与快捷键", Muted);
            guide.FontSize = 12.5;
            guide.TextWrapping = TextWrapping.Wrap;
            var openGuide = AboutAction("查看", "AboutOpenGuide", "M13,5 H19 V11 M19,5 L11,13 M11,7 H5 V19 H17 V13",
                () => OpenInformationWebsite("guide/"));
            AutomationProperties.SetName(openGuide, "查看使用帮助");

            var group = CommunityGroup.CreateEntry(this, website, header, versionRow);
            group.FontSize = 13;
            var confirmation = Text("", Muted);
            confirmation.FontSize = 11.5;
            confirmation.TextWrapping = TextWrapping.Wrap;
            confirmation.Visibility = Visibility.Collapsed;
            var groupInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            groupInfo.Children.Add(group);
            groupInfo.Children.Add(confirmation);
            void CopyGroup()
            {
                try { Clipboard.SetText(CommunityGroup.Number); confirmation.Text = "已复制群号"; }
                catch (ExternalException) { confirmation.Text = "剪贴板正忙，请稍后重试。"; }
                confirmation.Visibility = Visibility.Visible;
            }
            const string copyIcon = "M8,8 H20 V20 H8 Z M16,5 V4 H4 V16 H5";
            var copy = AboutAction("复制", "AboutCopyGroup", copyIcon, CopyGroup);
            AutomationProperties.SetName(copy, "复制群号");
            var copyMenu = CardActionMenu.Create(group, "QQ群操作", anchorBelow: false);
            copyMenu.Items.Add(CardActionMenu.Item("复制群号", VectorIcon(copyIcon, Muted, 14), CopyGroup));
            group.ContextMenu = copyMenu;
            group.PreviewKeyDown += (sender, args) =>
            {
                if (args.Key != Key.C || Keyboard.Modifiers != ModifierKeys.Control) return;
                args.Handled = true;
                CopyGroup();
            };

            var thanks = Text("小羊便签 · 倾听与共创，感谢朋友们的每一份建议", Muted);
            thanks.FontSize = 11.5;
            thanks.TextWrapping = TextWrapping.Wrap;
            thanks.Margin = new Thickness(2, 14, 0, 0);
            var page = new StackPanel();
            page.Children.Add(header);
            page.Children.Add(Group(AboutRow("官网", website, open), AboutRow("使用帮助", guide, openGuide),
                AboutRow("QQ群", groupInfo, copy), versionRow));
            page.Children.Add(thanks);
            return page;
        }

        private Button AboutAction(string label, string id, string path, Action action)
        {
            var icon = VectorIcon(path, size: 13, themedStroke: DesktopCardTheme.SettingsAccent);
            icon.Margin = new Thickness(0, 0, 5, 0);
            icon.VerticalAlignment = VerticalAlignment.Center;
            var text = Text(label, Accent);
            text.FontSize = 12.5;
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(icon);
            content.Children.Add(text);
            var button = new Button
            {
                Content = content, Style = (Style)Resources["Settings.NoticeRow"],
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(button, label);
            AutomationProperties.SetAutomationId(button, id);
            button.Click += (sender, args) => action();
            return button;
        }

        private static Grid AboutRow(string label, FrameworkElement value, Button action)
        {
            var row = new Grid { MinHeight = 48, Margin = new Thickness(14, 0, 6, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(68) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(Text(label, Muted));
            value.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(value, 1);
            row.Children.Add(value);
            Grid.SetColumn(action, 2);
            row.Children.Add(action);
            return row;
        }

        private static TextBlock InformationLink(string caption, Action action, bool muted = false)
        {
            var link = Link(caption, action);
            link.SetResourceReference(TextElement.ForegroundProperty, muted ? DesktopCardTheme.SettingsMuted : DesktopCardTheme.SettingsAccent);
            return new TextBlock(link) { VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5 };
        }

        private void OpenInformationWebsite(string page)
        {
            string error = OpenBrowser(new Uri(InformationWebsite, page));
            if (error != null) DesktopDialog.Show("无法打开官网", error, this);
        }

        private static string NoticeTime(DateTime time, DateTime today)
        {
            if (time.Date == today) return time.ToString("今天 HH:mm");
            if (time.Date == today.AddDays(-1)) return time.ToString("昨天 HH:mm");
            return time.Year == today.Year ? time.ToString("M月d日 HH:mm") : time.ToString("yyyy-MM-dd HH:mm");
        }
    }
}
