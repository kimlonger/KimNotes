using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using KimNotes.utils;
using KimNotes.Windows.Presentation;

namespace KimNotes.Windows.Runtime
{
    internal sealed class DesktopUpdates : IDisposable
    {
        private readonly DispatcherTimer clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        private readonly Func<Func<bool>, bool> exitForUpdate;
        private bool checking;
        private bool disposed;
        private UpdateWindow shown;
        internal event Action Checking;
        internal event Action<string> VersionChecked;

        internal DesktopUpdates(Func<Func<bool>, bool> exitForUpdate) => this.exitForUpdate = exitForUpdate;

        internal void Start()
        {
            if (UpdateNotice.VersionUrl == null) return;
            clock.Tick += CheckScheduledUpdate;
            clock.Start();
        }

        private void CheckScheduledUpdate(object sender, EventArgs args)
        {
            clock.Interval = TimeSpan.FromHours(1);
            Check(false);
        }

        internal async void Check(bool manual)
        {
            if (checking || disposed) return;
            if (UpdateNotice.VersionUrl == null)
            {
                if (manual) DesktopDialog.Show("检查更新", "此版本未配置更新地址。");
                return;
            }
            checking = true;
            try
            {
                Checking?.Invoke();
                var release = await UpdateNotice.FetchReleaseAsync();
                string candidate = release.Version;
                if (disposed) return;
                VersionChecked?.Invoke(candidate);
                string current = typeof(App).Assembly.GetName().Version.ToString(3);
                if (!UpdateNotice.IsNewer(candidate, current))
                {
                    if (manual) DesktopDialog.Show("检查更新", "当前已是最新版本。");
                    return;
                }
                string day = DateTime.Now.ToString("yyyy-MM-dd");
                string skipped = InitConfig.GetConfigValue("skippedUpdateVersion");
                if (!manual && !UpdateNotice.ShouldNotify(candidate, current, skipped,
                    InitConfig.GetConfigValue("lastUpdateNoticeVersion"), InitConfig.GetConfigValue("lastUpdateNoticeDate"), day)) return;
                if (shown != null) { shown.Activate(); return; }
                shown = new UpdateWindow(candidate, current, UpdateNotice.IsSkipped(candidate, skipped), release.Summary,
                    InstalledUpdatePackage.UsesOfficialFeed && InstalledUpdate.IsInstalled ? exitForUpdate : null);
                shown.Closed += (sender, args) => shown = null;
                shown.Show();
                if (!manual) InitConfig.SetConfigValues(new Dictionary<string, string>
                    { { "lastUpdateNoticeVersion", candidate }, { "lastUpdateNoticeDate", day } });
            }
            catch (Exception error)
            {
                Program.LogError(error);
                if (manual && !disposed) DesktopDialog.Show("检查更新失败", "请稍后重试。");
            }
            finally { checking = false; }
        }

        public void Dispose()
        {
            disposed = true;
            clock.Stop();
        }

        private sealed class UpdateWindow : CardWindow, ISoftwareSurfaceWindow
        {
            private CancellationTokenSource updateCancellation;

            internal UpdateWindow(string version, string current, bool skipped, IReadOnlyList<string> summary,
                Func<Func<bool>, bool> exitForUpdate) : base("小羊便签更新")
            {
                MinHeight = 0;
                Height = double.NaN;
                SizeToContent = SizeToContent.Height;
                Topmost = true;
                ResizeMode = ResizeMode.NoResize;
                ShowInTaskbar = false;

                var layout = new StackPanel { Margin = new Thickness(14, 13, 14, 14) };
                layout.Children.Add(new TextBlock
                {
                    Text = "发现新版本 " + version,
                    FontSize = 17,
                    FontWeight = FontWeights.SemiBold
                });
                var installed = new TextBlock
                {
                    Text = "当前版本 " + current,
                    FontSize = 13,
                    Margin = new Thickness(0, 4, 0, 0)
                };
                installed.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.Icon);
                layout.Children.Add(installed);
                if (summary.Count > 0) layout.Children.Add(CreateSummary(summary));

                var progress = new TextBlock
                {
                    Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 10, 0, 0)
                };
                progress.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.Icon);
                layout.Children.Add(progress);

                var actions = new UniformGrid { Columns = 2, Margin = new Thickness(0, 13, 0, 0) };
                var skip = Settings.FeatureWindow.Button(skipped ? "取消跳过" : "跳过此版本", () =>
                {
                    InitConfig.SetConfigValue("skippedUpdateVersion", skipped ? "" : version);
                    Close();
                });
                skip.Margin = new Thickness(0, 0, 4, 0);
                actions.Children.Add(skip);
                var download = Settings.FeatureWindow.Button(exitForUpdate == null ? "前往下载" : "升级", null, primary: true);
                download.Click += async (sender, args) =>
                {
                    if (exitForUpdate == null)
                    {
                        Process.Start(new ProcessStartInfo(UpdateNotice.DownloadPage) { UseShellExecute = true });
                        Close();
                        return;
                    }
                    await UpgradeAsync(version, exitForUpdate, progress, skip, download);
                };
                download.Margin = new Thickness(4, 0, 0, 0);
                actions.Children.Add(download);
                layout.Children.Add(actions);
                Body.Children.Add(layout);
                Closed += (sender, args) => updateCancellation?.Cancel();
            }

            private async Task UpgradeAsync(string version, Func<Func<bool>, bool> exitForUpdate, TextBlock progress,
                Button skip, Button upgrade)
            {
                if (updateCancellation != null) return;
                using var cancellation = updateCancellation = new CancellationTokenSource();
                string staging = null;
                bool started = false;
                skip.IsEnabled = upgrade.IsEnabled = false;
                progress.Visibility = Visibility.Visible;
                progress.Text = "正在下载并校验更新…";
                try
                {
                    staging = InstalledUpdate.CreateStagingDirectory();
                    await InstalledUpdatePackage.DownloadAsync(version, staging, cancellation.Token);
                    cancellation.Token.ThrowIfCancellationRequested();
                    progress.Text = "正在保存便签并升级…";
                    started = exitForUpdate(() => InstalledUpdate.Start(staging));
                    if (!started) progress.Text = "升级未开始。请确认内容已保存，再重试。";
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
                catch (Exception error)
                {
                    Program.LogError(error);
                    progress.Text = "更新未完成，请稍后重试。";
                }
                finally
                {
                    if (!started && staging != null) InstalledUpdate.DiscardStagingDirectory(staging);
                    updateCancellation = null;
                    if (!started && !cancellation.IsCancellationRequested) skip.IsEnabled = upgrade.IsEnabled = true;
                }
            }

            private static Border CreateSummary(IReadOnlyList<string> summary)
            {
                var content = new StackPanel();
                content.Children.Add(new TextBlock
                {
                    Text = "更新简要",
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold
                });
                foreach (string item in summary)
                {
                    var row = new DockPanel { Margin = new Thickness(0, 5, 0, 0) };
                    var bullet = new TextBlock { Text = "•", FontSize = 13, Margin = new Thickness(0, 0, 7, 0) };
                    bullet.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.Icon);
                    row.Children.Add(bullet);
                    row.Children.Add(new TextBlock { Text = item, FontSize = 13, TextWrapping = TextWrapping.Wrap });
                    content.Children.Add(row);
                }

                var card = new Border
                {
                    Child = content, Margin = new Thickness(0, 11, 0, 0), Padding = new Thickness(10, 8, 10, 9),
                    CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1)
                };
                card.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.Field);
                card.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.Line);
                return card;
            }
        }
    }
}
