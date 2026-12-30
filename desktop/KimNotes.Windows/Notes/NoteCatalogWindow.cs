using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using KimNotes.utils;
using KimNotes.Windows.Presentation;
using static KimNotes.Windows.Notes.NoteCatalogVisuals;
using Path = System.IO.Path;

namespace KimNotes.Windows.Notes
{
    internal sealed partial class NoteCatalogWindow : CardWindow
    {
        private const int PageSize = 50;
        private readonly NoteWorkspace workspace;
        private readonly CloudSync cloud;
        private readonly DockPanel catalog = new DockPanel();
        private readonly TextBox search = new TextBox();
        private readonly ListBox results = new ListBox();
        private readonly TextBlock status = new TextBlock
        {
            Margin = new Thickness(3, 8, 3, 3), TextWrapping = TextWrapping.Wrap
        };
        private readonly TextBlock entryCount = new TextBlock();
        private readonly DispatcherTimer refresh = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        private List<PreviewRecord> entries = new List<PreviewRecord>();
        private CancellationTokenSource searchCancellation;
        private Task searchTask = Task.CompletedTask;
        private ContextMenu openMenu;
        private bool refreshAfterMenu;
        private NoteVersionsPanel history;
        private string displayedUserId = CloudStore.UserId;
        private bool displayedIncognito = Storage.Incognito;
        private string displayedDirectory;
        private string unavailableDirectory;
        private bool closed;

        internal NoteCatalogWindow(NoteWorkspace workspace) : base("便签列表")
        {
            this.workspace = workspace;
            cloud = CloudSync.Current;
            status.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.Icon);
            ApplyCatalogHeader();
            AddCatalogContents();
            Body.Children.Add(catalog);

            ConfigureList(results);
            // Recycle all but a few offscreen cards.
            VirtualizingPanel.SetCacheLengthUnit(results, VirtualizationCacheLengthUnit.Item);
            VirtualizingPanel.SetCacheLength(results, new VirtualizationCacheLength(2));
            results.ItemContainerStyle = new Style(typeof(ListBoxItem), results.ItemContainerStyle)
            {
                Setters =
                {
                    // Build the themed visual only on hover. Clear it before the row is reused.
                    new Setter(FrameworkElement.ToolTipProperty, string.Empty),
                    new EventSetter(ToolTipService.ToolTipOpeningEvent, new ToolTipEventHandler((sender, args) =>
                    {
                        if (sender is ListBoxItem row && row.Content is Entry item) row.ToolTip = item.TimeTip;
                    })),
                    new EventSetter(ToolTipService.ToolTipClosingEvent, new ToolTipEventHandler((sender, args) =>
                        ((ListBoxItem)sender).ClearValue(FrameworkElement.ToolTipProperty))),
                    new EventSetter(Control.MouseDoubleClickEvent, new MouseButtonEventHandler(OpenEntryOnDoubleClick)),
                    new Setter(AutomationProperties.HelpTextProperty, new Binding(nameof(Entry.Details)) { Mode = BindingMode.OneTime }),
                    new Setter(ToolTipService.InitialShowDelayProperty, 400)
                },
                Triggers =
                {
                    new DataTrigger
                    {
                        Binding = new Binding(nameof(Entry.Path)) { Mode = BindingMode.OneTime }, Value = null,
                        Setters = { new Setter(UIElement.IsEnabledProperty, false) }
                    }
                }
            };
            AutomationProperties.SetName(results, "便签列表");
            results.ItemTemplate = CardTemplate();
            search.TextChanged += (sender, args) => { DismissMenu(); _ = ApplySearch(false); };
            results.KeyDown += (sender, args) =>
            {
                if (!args.Handled && args.Key == Key.Enter && results.SelectedItem is Entry entry)
                {
                    args.Handled = true;
                    OpenEntry(entry);
                }
            };
            Storage.NotesChanged += QueueReload;
            if (cloud != null)
            {
                cloud.Changed += QueueReload;
                cloud.NoteProgress += QueueReload;
            }
            refresh.Tick += (sender, args) =>
            {
                refresh.Stop();
                if (openMenu?.IsOpen == true) refreshAfterMenu = true;
                else if (history == null) _ = Reload();
            };
            Closed += (sender, args) =>
            {
                closed = true;
                refresh.Stop();
                CancelLoad();
                searchCancellation?.Cancel();
                DismissMenu();
                Storage.NotesChanged -= QueueReload;
                if (cloud != null)
                {
                    cloud.Changed -= QueueReload;
                    cloud.NoteProgress -= QueueReload;
                }
                history?.Dispose();
                history = null;
                if (results.ItemsSource is Entry[] rows)
                    foreach (var row in rows) row?.Detach();
                results.ItemsSource = null;
                results.ItemTemplate = null;
                results.ItemContainerStyle = null;
                entries.Clear();
            };
            Loaded += (sender, args) =>
            {
                _ = Reload();
                // An inactive catalog has no activation change to move keyboard focus back on close.
                if (IsActive) search.Focus();
            };
        }

        private void ApplyCatalogHeader() => SetHeaderStyle(branded: false);

        private void AddCatalogContents()
        {
            var tools = SearchField.Create(search, "搜索便签内容", entryCount);
            tools.Margin = new Thickness(9, 10, 9, 10);
            DockPanel.SetDock(tools, Dock.Top);
            catalog.Children.Add(tools);

            status.Margin = new Thickness(13, 7, 13, 3);
            DockPanel.SetDock(status, Dock.Top);
            catalog.Children.Add(status);
            results.Margin = new Thickness(9, 0, 9, 6);
            catalog.Children.Add(results);
        }

        private void QueueReload()
        {
            if (!Dispatcher.CheckAccess())
            {
                if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(new Action(QueueReload));
                return;
            }
            if (closed) return;
            UpdateScope();
            refresh.Stop();
            refresh.Start();
        }

        private void UpdateScope()
        {
            string directory = workspace.Repository.DirectoryPath;
            bool accountChanged = displayedUserId != CloudStore.UserId || displayedIncognito != Storage.Incognito;
            if (!accountChanged && string.Equals(directory, displayedDirectory, StringComparison.OrdinalIgnoreCase)) return;
            displayedDirectory = directory;
            displayedUserId = CloudStore.UserId;
            displayedIncognito = Storage.Incognito;
            CancelLoad();
            DismissMenu();
            entries = new List<PreviewRecord>();
            indexComplete = false;
            unavailableDirectory = null;
            if (accountChanged) search.Clear();
            CloseVersions();
            _ = ApplySearch(false);
        }

        private PreviewRecord ReadPreview(NoteIndex index, FileInfo file)
        {
            if (!file.Exists) return null;
            string path = file.FullName;
            string name = file.Name;
            DateTime modified = file.LastWriteTime;
            string title, summary, text;
            if (index.TryGet(path, modified, file.Length, out var existing) && existing.IncludesImageMarkers)
            {
                title = existing.Title; summary = existing.Summary; text = existing.SearchText;
            }
            else
            {
                try
                {
                    text = workspace.Repository.ReadPreview(path);
                    var known = NoteIndex.FromText(text, modified, file.Length, includesImageMarkers: true);
                    title = known.Title; summary = known.Summary; text = known.SearchText;
                    index.Set(path, known);
                }
                catch (FileNotFoundException) { return null; }
                catch (DirectoryNotFoundException) { return null; }
                catch (Exception error) { Program.LogError(error); title = name; summary = ""; text = ""; }
            }

            index.Remove(name); // Retire the old filename-only entry after resolving the actual file.
            return new PreviewRecord(file, modified, title, summary, text);
        }

        private Entry CreateEntry(PreviewRecord preview) => new Entry(this, preview);

        private Task ApplySearch(bool preserveOffset)
        {
            searchCancellation?.Cancel();
            searchCancellation = null;
            string query = search.Text.Trim();
            if (query.Length == 0)
            {
                SetMatches(entries, preserveOffset);
                return searchTask = Task.CompletedTask;
            }

            var cancellation = new CancellationTokenSource();
            searchCancellation = cancellation;
            if (!preserveOffset) SetMatches(new List<PreviewRecord>(), preserveOffset: false);
            entryCount.Text = "搜索中…";
            return searchTask = SearchAsync(entries, query, preserveOffset, cancellation);
        }

        private async Task SearchAsync(List<PreviewRecord> source, string query, bool preserveOffset, CancellationTokenSource cancellation)
        {
            var token = cancellation.Token;
            try
            {
                if (!preserveOffset) await Task.Delay(120, token).ConfigureAwait(false);
                var found = await Task.Run(() => source.Where(item =>
                {
                    token.ThrowIfCancellationRequested();
                    return item.Title.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0 ||
                        item.SearchText.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0;
                }).ToList(), token).ConfigureAwait(false);
                if (Dispatcher.HasShutdownStarted) return;
                await Dispatcher.InvokeAsync(() =>
                {
                    if (closed || token.IsCancellationRequested) return;
                    UpdateScope();
                    if (token.IsCancellationRequested) return;
                    searchCancellation = null;
                    SetMatches(found, preserveOffset);
                });
            }
            catch (OperationCanceledException) { }
            finally
            {
                if (Dispatcher.HasShutdownStarted) cancellation.Dispose();
                else await Dispatcher.InvokeAsync(() =>
                {
                    if (searchCancellation == cancellation) searchCancellation = null;
                    cancellation.Dispose();
                });
            }
        }

        private void SetMatches(List<PreviewRecord> found, bool preserveOffset)
        {
            var scroll = ResultScroll();
            double offset = preserveOffset ? scroll?.VerticalOffset ?? 0 : 0;
            bool atEnd = offset > 0 && scroll.ScrollableHeight - offset < 1;
            var selection = (results.SelectedItem as Entry)?.Path;
            // The file scan already knows the range, even while later previews are being read.
            int total = !indexComplete && string.IsNullOrWhiteSpace(search.Text)
                ? Math.Max(found.Count, visibleFileCount) : found.Count;
            if (results.ItemsSource is Entry[] previousRows)
                foreach (var row in previousRows) row?.Detach();
            var rows = new Entry[total];
            for (int i = 0; i < total; i++) rows[i] = CreateEntry(i < found.Count ? found[i] : null);
            results.ItemsSource = rows;
            if (selection != null)
                results.SelectedIndex = found.FindIndex(item => string.Equals(item.Path, selection, StringComparison.OrdinalIgnoreCase));
            if (atEnd) scroll.ScrollToBottom();
            else scroll?.ScrollToVerticalOffset(offset);
            UpdateResultStatus();
        }

        private void UpdateResultStatus()
        {
            bool searching = !string.IsNullOrWhiteSpace(search.Text);
            if (Storage.Incognito) SetStatus("无痕模式");
            else if (unavailableDirectory != null) SetStatus($"保存位置暂时不可用，原设置已保留。\n{unavailableDirectory}");
            else if (loadError != null) SetStatus(loadError);
            else if (cloud?.NeedsLogin == true && cloud.Session == null) SetStatus(cloud.Status);
            else if (results.HasItems || searchCancellation != null) SetStatus("");
            else SetStatus(indexComplete ? "没有找到便签" : "正在读取便签…");
            entryCount.Text = !indexComplete && searching ? "搜索中…" : $"{(searching ? results.Items.Count : Math.Max(visibleFileCount, entries.Count))} 条便签";
        }

        private ScrollViewer ResultScroll()
        {
            if (VisualTreeHelper.GetChildrenCount(results) == 0) return null;
            var root = VisualTreeHelper.GetChild(results, 0);
            return root as ScrollViewer ?? (VisualTreeHelper.GetChildrenCount(root) > 0
                ? VisualTreeHelper.GetChild(root, 0) as ScrollViewer : null);
        }

        private void SetStatus(string message)
        {
            status.Text = message;
            status.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void OpenEntry(Entry entry)
        {
            if (entry.Path == null) return;
            try { workspace.Open(entry.Path); }
            catch (Exception error) { DesktopDialog.Show("无法打开便签", error.Message, this); }
        }

        private void OpenEntryOnDoubleClick(object sender, MouseButtonEventArgs args)
        {
            if (args.ChangedButton != MouseButton.Left || IsInsideButton(args.OriginalSource as DependencyObject)) return;
            if (sender is ListBoxItem row && row.Content is Entry entry)
            {
                args.Handled = true;
                DismissMenu();
                OpenEntry(entry);
            }
        }

        private static bool IsInsideButton(DependencyObject source)
        {
            for (var current = source; current != null;
                current = current is Visual || current is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current))
                if (current is ButtonBase) return true;
            return false;
        }

        private void OpenEntryMenu(object sender, RoutedEventArgs args)
        {
            if (!(sender is Button anchor) || !(anchor.DataContext is Entry entry) || entry.Path == null) return;
            args.Handled = true;
            DismissMenu();
            results.SelectedItem = entry;
            var menu = NoteCatalogMenu.Create(anchor, entry.Theme, entry.OpenAction, entry.HistoryAction, entry.DeleteAction);
            openMenu = menu;
            menu.Closed += (source, closedArgs) =>
            {
                menu.PlacementTarget = null;
                menu.Items.Clear();
                MemoryReclaimer.SurfacesReleased();
                if (openMenu != menu) return;
                openMenu = null;
                if (refreshAfterMenu && !closed) refresh.Start();
                refreshAfterMenu = false;
            };
            menu.IsOpen = true;
        }

        private void DismissMenu()
        {
            if (openMenu != null) openMenu.IsOpen = false;
        }

        private void DeleteEntry(Entry entry)
        {
            if (!DesktopDialog.Confirm(this, "删除便签", "确定删除这条便签吗？", "删除便签", destructive: true) || closed) return;
            try { workspace.Delete(entry.Path); _ = Reload(); }
            catch (Exception error) { DesktopDialog.Show("无法删除便签", error.Message, this); }
        }

        private void ShowVersions(Entry entry)
        {
            if (!entry.CanShowHistory || history != null || Storage.Incognito || !CloudStore.CanShow(entry.Path)) return;
            results.SelectedItem = entry;
            double offset = ResultScroll()?.VerticalOffset ?? 0;
            history = new NoteVersionsPanel(cloud, Path.GetFileName(entry.Path), entry.Name, entry.Theme, () =>
            {
                CloseVersions();
                _ = Reload();
                ResultScroll()?.ScrollToVerticalOffset(offset);
                search.Focus();
            }, workspace);
            catalog.Visibility = Visibility.Collapsed;
            Body.Children.Add(history);
            Title = "历史版本";
            SetHeaderStyle();
        }

        private void CloseVersions()
        {
            if (history == null) return;
            history.Dispose();
            Body.Children.Remove(history);
            history = null;
            catalog.Visibility = Visibility.Visible;
            Title = "便签列表";
            ApplyCatalogHeader();
        }

        // WPF can visit every item to estimate the height of variable-sized rows.
        // Resolve the expensive fields only when it binds a card, and the commands
        // only when the user opens that card's menu. Implement INotifyPropertyChanged
        // so WPF does not register static PropertyDescriptor.AddValueChanged hooks.
        private sealed class Entry : INotifyPropertyChanged
        {
            private NoteCatalogWindow owner;
            private PreviewRecord record;
            private bool checkedAccess;
            private NoteTheme theme;
            private string name, details;
            private ICommand open, delete, history;

            public event PropertyChangedEventHandler PropertyChanged { add { } remove { } }

            internal Entry(NoteCatalogWindow owner, PreviewRecord record)
            {
                this.owner = owner;
                this.record = record;
            }

            internal void Detach()
            {
                owner = null;
                open = delete = history = null;
            }

            private PreviewRecord Record
            {
                get
                {
                    if (!checkedAccess && record != null && !CloudStore.CanShow(record.Path)) record = null;
                    checkedAccess = true;
                    return record;
                }
            }

            public string Path => Record?.Path;
            private string FileName => System.IO.Path.GetFileName(Path);
            private bool Empty => Record?.Title == "（空便签）";
            public string Name
            {
                get
                {
                    if (Record == null) return "正在读取便签…";
                    string title = Empty ? "空便签" : Record.Title;
                    return name ??= owner?.cloud?.DisplayTitle(FileName, title) ?? title;
                }
            }
            public NoteTheme Theme => theme ??= NoteTheme.All.FirstOrDefault(t => t.Id == Record?.Metadata.ThemeId) ?? NoteTheme.Current();
            public string Preview => Record?.Summary?.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
            public Visibility PreviewVisibility => string.IsNullOrEmpty(Preview) ? Visibility.Collapsed : Visibility.Visible;
            public DateTime? Created
            {
                get
                {
                    if (Record == null) return null;
                    var local = Storage.NoteCreatedAtUtc(Path, Record.Metadata);
                    return owner?.cloud?.NoteCreatedAtUtc(FileName, local) ?? local;
                }
            }
            public DateTime Modified => Record?.Modified ?? default;
            public string Date => Record?.Modified.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            public string Details => Record == null ? "" : details ??= Describe();
            private string Describe()
            {
                string file = FileName;
                var cloud = owner?.cloud;
                string sync = cloud?.NoteStatus(file, Record.Stamp);
                string source = cloud?.NoteSourceDevice(file) ?? Record.Metadata.CreatedOnMachine;
                return string.Join(" · ", new[]
                {
                    "创建时间 " + RecordedTimeTip.Format(Created),
                    "更新时间 " + RecordedTimeTip.Format(Modified),
                    string.IsNullOrWhiteSpace(source) ? null : "来自 " + source,
                    sync == "同步失败" ? cloud?.NoteError(file, Record.Stamp) ?? sync : sync
                }.Where(part => !string.IsNullOrWhiteSpace(part)));
            }
            public RoundedToolTip TimeTip
            {
                get
                {
                    if (Path == null) return null;
                    var tip = RecordedTimeTip.Create(new[] { ("创建时间", Created), ("更新时间", (DateTime?)Modified) });
                    var colors = NoteThemeBrushes.CardColors(Theme);
                    tip.Resources[DesktopCardTheme.Surface] = NoteThemeBrushes.Surface(Theme);
                    tip.Resources[DesktopCardTheme.Line] = colors.Divider;
                    tip.Resources[DesktopCardTheme.Icon] = colors.Icon;
                    tip.Resources[DesktopCardTheme.Ink] = colors.Text;
                    return tip;
                }
            }
            public Brush Fill => NoteThemeBrushes.Body(Theme);
            public Brush SelectedFill => NoteThemeBrushes.SelectedBody(Theme);
            public Brush TitleInk => Empty ? MutedInk : NoteThemeBrushes.Text(Theme);
            public Brush MutedInk => NoteThemeBrushes.Icon(Theme);
            public bool CanShowHistory => Path != null && !Storage.Incognito;
            public ICommand OpenAction => open ??= new EntryAction(() => owner?.OpenEntry(this));
            public ICommand DeleteAction => delete ??= new EntryAction(() => owner?.DeleteEntry(this));
            public ICommand HistoryAction => history ??= new EntryAction(() => owner?.ShowVersions(this), CanShowHistory);
        }

        private sealed class EntryAction : ICommand
        {
            private readonly Action action;
            private readonly bool enabled;
            internal EntryAction(Action action, bool enabled = true) { this.action = action; this.enabled = enabled; }
            public event EventHandler CanExecuteChanged { add { } remove { } }
            public bool CanExecute(object parameter) => enabled;
            public void Execute(object parameter) { if (enabled) action(); }
        }
    }
}
