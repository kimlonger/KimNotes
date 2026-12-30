using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using KimNotes.utils;
using KimNotes.Windows.Presentation;
using KimNotes.Windows.Settings;
using Microsoft.Win32;
using static KimNotes.Windows.Summary.WorkSummaryControls;

namespace KimNotes.Windows.Summary
{
    internal sealed partial class WorkSummaryWindow : FeatureWindow
    {
        private readonly WorkSummarySession session;
        private readonly Dictionary<string, RadioButton> navButtons = new Dictionary<string, RadioButton>();
        private readonly Dictionary<string, ContentControl> navMarks = new Dictionary<string, ContentControl>();

        private readonly Grid shellGrid = new Grid();
        private readonly Grid rootOverlay = new Grid();
        private readonly DockPanel headerHost = new DockPanel { Margin = new Thickness(20, 14, 20, 10), Height = 32 };
        private readonly StackPanel headerLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        private readonly StackPanel headerRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        private readonly ScrollViewer contentScroll = new ScrollViewer
        {
            // Keep the 10-DIP track in the outer gutter so both tabs align with the header.
            VerticalScrollBarVisibility = ScrollBarVisibility.Visible,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(20, 0, 10, 0)
        };
        private Border contentScrollFade;
        private Border footerBorder;
        private readonly Border contentFill = new Border { Padding = new Thickness(20, 0, 20, 16), Visibility = Visibility.Collapsed };
        private readonly DockPanel footerInner = new DockPanel();
        private readonly StackPanel footerLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        private readonly StackPanel footerRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        private readonly SummarySurface templatePopover = new SummarySurface
        {
            Width = 516,
            Height = 336,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 48, 20, 0),
            Visibility = Visibility.Collapsed
        };

        private readonly SummarySurface quotaPopover = new SummarySurface
        {
            Width = 376,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(20, 0, 20, 54),
            Padding = new Thickness(14, 12, 14, 12),
            Visibility = Visibility.Collapsed
        };

        private readonly Border toastBanner = new Border
        {
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(12, 6, 12, 6),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 58),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        private readonly TextBlock toastText = new TextBlock { FontSize = 13, Foreground = Brushes.White };
        private readonly DispatcherTimer toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1800) };
        private readonly DispatcherTimer externalReloadTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        private SummaryChanges pendingChanges;
        private readonly DispatcherTimer todoDueTimer = new DispatcherTimer();
        private readonly Border imageLightbox = new Border { Visibility = Visibility.Collapsed };
        private SummarySourceNote lightboxNote;
        private int lightboxIndex;
        private Image lightboxImage;
        private bool closed;
        private bool reloadingScope;
        private bool cloudActionBusy;
        private string renderedUserId;

        // UI navigation & selection state
        private string page = "gen"; // gen | result | history | hdetail | templates | tedit
        private string dimension = SummaryDimensions.Weekly;
        private int periodOffset;
        // Keep the displayed period stable across midnight, including automatic source refreshes.
        private DateTime periodAnchor = DateTime.Today;
        private DateTime customStart = DateTime.Today.AddDays(-5);
        private DateTime customEnd = DateTime.Today;

        private SummaryCollectedScope currentScope = new SummaryCollectedScope();
        private readonly HashSet<string> checkedNotes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<int> checkedTodos = new HashSet<int>();
        private readonly StackPanel materialHeader = new StackPanel { Margin = new Thickness(20, 0, 20, 8) };
        private readonly StackPanel materialTabs = new StackPanel { Orientation = Orientation.Horizontal };
        private readonly TextBlock noteCount = new TextBlock();
        private readonly TextBlock todoCount = new TextBlock();
        private MaterialRows materialRows;
        private readonly TextBlock imageLimit = Label("", 12, false, DesktopCardTheme.Caution);
        private readonly CheckBox materialSelectAll = new CheckBox();
        private bool showingTodos;
        private bool? renderedTodos;
        private double notesOffset, todosOffset;
        private readonly Dictionary<(string Dimension, DateTime Start, DateTime End), SummaryMaterials> materialDrafts =
            new Dictionary<(string, DateTime, DateTime), SummaryMaterials>();
        private SummaryMaterials materials;
        private TextBox liveSupBox;
        private readonly Border supplementHost = new Border { Margin = new Thickness(20, 6, 20, 10), Height = 84 };
        private bool supplementOpen;

        // Result sub-page
        private bool resultEditing;

        // Popovers
        private bool templateMenuOpen;
        private string templateMenuStage = SummaryDimensions.Weekly;
        private string templateMenuHotId;
        private bool quotaPopupOpen;

        private int renderedSourceRevision;
        private string editingSourceHash;
        private SummarySourceNote editingNote;
        private RichTextBox editingNoteRichBox;

        private SummarySourceTodo editingTodo;
        private string editingTodoText = "";
        private bool editingTodoDone;

        // History sub-page
        private string historyFilterDim = "all";
        private string historyQuery = "";
        private TextBox historySearchInput;
        private StackPanel historyListContainer;
        private string selectedHistoryId;
        private string historyEditContent = "";
        private bool historyDirty;

        // Templates sub-page
        private string templatePageDim = SummaryDimensions.Weekly;
        private string selectedTemplateId;
        private SummaryTemplate editingTemplateDraft;
        private Border liveTemplatePreviewHost;

        private bool suppressNavChecked;

        internal WorkSummaryWindow(WorkSummarySession session)
            : base("工作总结", 840, 568, titleHeight: 36, useNoteFrame: true)
        {
            this.session = session ?? throw new ArgumentNullException(nameof(session));
            renderedSourceRevision = session.SourceRevision;
            renderedUserId = session.IsSignedIn ? session.CurrentUserId : null;
            MinWidth = 680;
            MinHeight = 480;

            BuildWindowShell();
            if (!WorkSummaryCollector.FlushOpenNotes(session.Workspace))
                ShowToast("有便签正在输入或未能保存，素材可能尚未更新。");
            ReloadScope(resetSelection: true);
            RenderAll();

            session.StateChanged += OnSessionStateChanged;
            session.ElapsedTicked += OnSessionElapsedTicked;
            session.NotificationRaised += OnSessionNotification;
            Storage.NotesChanged += OnNotesChanged;
            TodoStore.Changed += OnTodosChanged;

            toastTimer.Tick += (s, e) => { toastTimer.Stop(); toastBanner.Visibility = Visibility.Collapsed; };
            todoDueTimer.Tick += (s, e) =>
            {
                todoDueTimer.Stop();
                if (!closed && page == "gen" && showingTodos) RenderContent();
            };
            externalReloadTimer.Tick += (s, e) =>
            {
                if (reloadingScope) return;
                externalReloadTimer.Stop();
                if (!closed && page == "gen" && pendingChanges != SummaryChanges.None)
                    RefreshMaterials(SummaryChanges.None);
            };
            PreviewKeyDown += OnWindowPreviewKeyDown;
            PreviewMouseDown += OnWindowPreviewMouseDown;

            Closed += (s, e) =>
            {
                closed = true;
                ReleaseHistoryList();
                toastTimer.Stop();
                todoDueTimer.Stop();
                externalReloadTimer.Stop();
                CloseImageLightbox();
                CloseMaterial();
                materialDrafts.Clear();
                materials = null;
                session.StateChanged -= OnSessionStateChanged;
                session.ElapsedTicked -= OnSessionElapsedTicked;
                session.NotificationRaised -= OnSessionNotification;
                Storage.NotesChanged -= OnNotesChanged;
                TodoStore.Changed -= OnTodosChanged;
                contentScroll.Content = null;
                materialRows = null;
                contentFill.Child = null;
                templatePopover.Child = null;
                quotaPopover.Child = null;
                rootOverlay.Children.Clear();
                shellGrid.Children.Clear();
                Resources.MergedDictionaries.Clear();
                Content = null;
                currentScope = new SummaryCollectedScope();
                WorkSummaryCollector.ClearCaches();
            };

            if (session.IsSignedIn)
            {
                _ = session.RefreshQuotaAsync();
                _ = session.RefreshLibraryAsync();
            }
        }

        private void BuildWindowShell()
        {
            ((Border)Content).SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsSurface);
            CloseControl.SetResourceReference(Control.ForegroundProperty, DesktopCardTheme.SettingsMuted);
            CloseControl.ToolTip = "关闭";

            Resources.MergedDictionaries.Add(DesktopCardTheme.SettingsStyles);

            shellGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(164) });
            shellGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var sidebar = new Border
            {
                CornerRadius = new CornerRadius(0, 0, 0, WindowFrame.NoteRadius),
                BorderThickness = new Thickness(0, 0, 1, 0),
                Padding = new Thickness(0, 7, 0, 7)
            };
            sidebar.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsSidebar);
            sidebar.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);

            var navStack = new StackPanel();
            navStack.Children.Add(CreateNavEntry(SummaryDimensions.Daily, "日报", IconSun));
            navStack.Children.Add(CreateNavEntry(SummaryDimensions.Weekly, "周报", IconWeek));
            navStack.Children.Add(CreateNavEntry(SummaryDimensions.Monthly, "月报", IconMonth));
            navStack.Children.Add(CreateNavEntry(SummaryDimensions.Custom, "自定义", IconCustom));
            var navDivider = new Border
            {
                Height = 1,
                Margin = new Thickness(14, 7, 14, 7),
                IsHitTestVisible = false
            };
            navDivider.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsLine);
            navStack.Children.Add(navDivider);
            navStack.Children.Add(CreateNavEntry("history", "历史记录", IconHistory));
            navStack.Children.Add(CreateNavEntry("templates", "模板", IconTemplate));
            sidebar.Child = navStack;
            shellGrid.Children.Add(sidebar);

            var mainDock = new DockPanel();
            DockPanel.SetDock(headerRight, Dock.Right);
            headerHost.Children.Add(headerRight);
            headerHost.Children.Add(headerLeft);
            DockPanel.SetDock(headerHost, Dock.Top);
            mainDock.Children.Add(headerHost);

            footerBorder = new Border
            {
                Height = 48,
                Padding = new Thickness(20, 0, 20, 0),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Child = footerInner
            };
            footerBorder.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);
            DockPanel.SetDock(footerRight, Dock.Right);
            footerInner.Children.Add(footerRight);
            footerInner.Children.Add(footerLeft);
            DockPanel.SetDock(footerBorder, Dock.Bottom);
            mainDock.Children.Add(footerBorder);

            BuildMaterialHeader();
            DockPanel.SetDock(materialHeader, Dock.Top);
            mainDock.Children.Add(materialHeader);
            DockPanel.SetDock(supplementHost, Dock.Bottom);
            mainDock.Children.Add(supplementHost);

            var contentArea = new Grid();
            contentScroll.ScrollChanged += (sender, e) =>
            {
                if (e.OriginalSource != contentScroll) return;
                if (page == "gen") materialRows?.Realize(e.VerticalOffset, e.ViewportHeight);
                if (page == "history" &&
                    contentScroll.ScrollableHeight - contentScroll.VerticalOffset < 160)
                    AppendHistoryPage();
            };
            contentArea.Children.Add(AttachBottomFade(contentScroll, DesktopCardTheme.SettingsSurface, height: 28, onCreated: f => contentScrollFade = f));
            contentArea.Children.Add(contentFill);
            mainDock.Children.Add(contentArea);

            toastBanner.Background = new SolidColorBrush(Color.FromArgb(232, 35, 38, 44));
            toastBanner.Child = toastText;

            imageLightbox.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsScrim);
            imageLightbox.MouseLeftButtonDown += (s, e) =>
            {
                if (ReferenceEquals(e.OriginalSource, imageLightbox))
                    CloseImageLightbox();
            };

            rootOverlay.Children.Add(mainDock);
            rootOverlay.Children.Add(templatePopover);
            rootOverlay.Children.Add(quotaPopover);


            Grid.SetColumn(rootOverlay, 1);
            shellGrid.Children.Add(rootOverlay);
            materialOverlay.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsScrim);
            KeyboardNavigation.SetTabNavigation(materialOverlay, KeyboardNavigationMode.Cycle);
            KeyboardNavigation.SetControlTabNavigation(materialOverlay, KeyboardNavigationMode.Cycle);
            imageLightbox.CornerRadius = materialOverlay.CornerRadius;
            Body.Content = new Grid { Children = { shellGrid, materialOverlay, imageLightbox, toastBanner } };
        }

        private RadioButton CreateNavEntry(string key, string title, string iconPath, double bottomGap = 0)
        {
            ContentControl mark = null;
            if (SummaryDimensions.All.Contains(key))
            {
                mark = new ContentControl { VerticalAlignment = VerticalAlignment.Center };
                navMarks[key] = mark;
            }

            var rb = new RadioButton
            {
                Style = (Style)Resources["Settings.Nav"],
                GroupName = "WorkSummaryNav",
                FontSize = 12.5,
                Content = NavigationContent(title, iconPath, mark),
                Margin = new Thickness(8, 0, 8, bottomGap)
            };
            AutomationProperties.SetName(rb, title);
            rb.Checked += (s, e) =>
            {
                if (!suppressNavChecked) NavigateSidebar(key);
            };
            navButtons[key] = rb;
            return rb;
        }

        private void NavigateSidebar(string navKey)
        {
            if (materialOverlay.Visibility == Visibility.Visible) { RenderSidebarState(); return; }
            historyRequest++;
            CancelHistorySearch();
            ClosePopovers();
            if (SummaryDimensions.All.Contains(navKey))
            {
                var today = DateTime.Today;
                bool changed = dimension != navKey || periodAnchor != today;
                if (changed)
                {
                    dimension = navKey;
                    periodAnchor = today;
                    periodOffset = 0;
                    ReloadScope(resetSelection: true);
                }
                var job = session.Jobs[navKey];
                if (job.Running || (!string.IsNullOrEmpty(job.Result) && job.Dirty && (changed || page != "result")))
                {
                    if (changed || page != "result") resultEditing = false;
                    page = "result";
                }
                else
                    page = "gen";
                RenderAll();
            }
            else if (navKey == "history")
            {
                page = "history";
                RenderAll();
            }
            else if (navKey == "templates")
            {
                if (page != "templates" && page != "tedit")
                {
                    templatePageDim = dimension;
                    selectedTemplateId = null;
                }
                page = "templates";
                RenderAll();
            }
        }

        private (DateTime Start, DateTime End) CurrentRange() =>
            WorkSummaryRanges.ForDimension(dimension, periodOffset, customStart, customEnd, periodAnchor);

        private DimensionDraftJob CurrentJob => session.Jobs[dimension];

        private void BindMaterials(DateTime start, DateTime end)
        {
            var scope = (dimension, start, end);
            if (!materialDrafts.TryGetValue(scope, out var next))
                materialDrafts[scope] = next = new SummaryMaterials(dimension, start, end);
            if (ReferenceEquals(materials, next)) return;
            if (materials != null && materials.IsEmpty && materials.Scope != scope)
                materialDrafts.Remove(materials.Scope);
            materials = next;
            supplementOpen = false;
            supplementHost.Child = null;
            liveSupBox = null;
        }

        // Explicit range/account changes and the final check before generating always use fresh files.
        private void ReloadScope(bool resetSelection) =>
            LoadSources(SummaryChanges.All, resetSelection, fresh: true);

        private void LoadSources(SummaryChanges changes, bool resetSelection = false, bool fresh = false)
        {
            if (reloadingScope) return;
            reloadingScope = true;
            try
            {
                externalReloadTimer.Stop();
                pendingChanges = SummaryChanges.None;
                var (start, end) = CurrentRange();
                BindMaterials(start, end);
                currentScope = WorkSummaryCollector.Collect(session.Workspace, start, end,
                    previous: fresh ? null : currentScope, changes: changes);
                if (resetSelection)
                {
                    ResetMaterialSelection();
                    return;
                }
                if ((changes & SummaryChanges.Notes) != 0)
                {
                    var validNoteKeys = new HashSet<string>(currentScope.Notes.Select(n => n.Key), StringComparer.OrdinalIgnoreCase);
                    checkedNotes.RemoveWhere(k => !validNoteKeys.Contains(k));
                }
                if ((changes & SummaryChanges.Todos) != 0)
                {
                    var validTodoIds = new HashSet<int>(currentScope.AllTodos.Select(t => t.Id));
                    checkedTodos.RemoveWhere(id => !validTodoIds.Contains(id));
                }
            }
            finally
            {
                reloadingScope = false;
            }
        }

        private int MaterialTodoCount => currentScope.InRangeTodos.Count + currentScope.ExtraTodos.Count;

        private void ResetMaterialSelection()
        {
            checkedNotes.Clear();
            foreach (var n in currentScope.Notes) checkedNotes.Add(n.Key);
            checkedTodos.Clear();
            foreach (var t in currentScope.InRangeTodos) checkedTodos.Add(t.Id);
            showingTodos = currentScope.Notes.Count == 0 && MaterialTodoCount > 0;
            renderedTodos = null;
            notesOffset = todosOffset = 0;
        }

        private (List<SummarySourceNote> SelectedNotes, List<SummarySourceTodo> SelectedTodos, int TotalChars) SelectionMetrics()
        {
            var selNotes = currentScope.Notes.Where(n => checkedNotes.Contains(n.Key)).ToList();
            var selTodos = currentScope.AllTodos.Where(t => checkedTodos.Contains(t.Id)).ToList();
            int chars = selNotes.Sum(n => SummaryText.CountTrimmed(materials.EffectiveNoteText(n)))
                      + selTodos.Sum(t => SummaryText.CountTrimmed(materials.EffectiveTodoText(t)))
                      + SummaryText.CountTrimmed(materials.Supplement);
            return (selNotes, selTodos, chars);
        }

        private string MaterialLimit(List<SummarySourceNote> notes, List<SummarySourceTodo> todos)
        {
            if (notes.Count > 200) return "一次最多选择 200 条便签";
            if (todos.Count > 300) return "一次最多选择 300 条待办";
            foreach (var todo in todos)
            {
                string text = materials.EffectiveTodoText(todo);
                if (string.IsNullOrWhiteSpace(text)) return "选中的待办缺少正文";
                int count = SummaryText.CountTrimmed(text);
                if (count <= SummaryText.MaxTodo) continue;
                int length = char.IsSurrogatePair(text, 7) ? 9 : 8;
                string head = text.Substring(0, length).Replace('\n', ' ').Replace('\r', ' ');
                return SummaryText.LimitMessage($"「{head}…」", count, SummaryText.MaxTodo);
            }
            return null;
        }

        private bool SourceIsCurrent => renderedSourceRevision == session.SourceRevision
            && renderedUserId == (session.IsSignedIn ? session.CurrentUserId : null);

        private bool CanTriggerGeneration()
        {
            if (!SourceIsCurrent || !session.IsSignedIn || !session.GenerationAvailable || CurrentJob.Running || CurrentJob.Pending != null || cloudActionBusy) return false;
            var (start, end) = CurrentRange();
            var qt = WorkSummaryRanges.ResolveQuota(dimension, start, end, session.Quota);
            if (!qt.CanGenerate) return false;
            var (selNotes, selTodos, chars) = SelectionMetrics();
            if (chars > SummaryText.MaxMaterials || MaterialLimit(selNotes, selTodos) != null) return false;
            return selNotes.Count > 0 || selTodos.Count > 0 || !string.IsNullOrWhiteSpace(materials.Supplement);
        }

        private void ClosePopovers()
        {
            CloseImageLightbox();
            bool changed = templateMenuOpen || quotaPopupOpen;
            templateMenuOpen = false;
            quotaPopupOpen = false;
            templatePopover.Visibility = Visibility.Collapsed;
            templatePopover.Child = null;
            quotaPopover.Visibility = Visibility.Collapsed;
            quotaPopover.Child = null;
            if (changed)
            {
                RenderHeader();
                RenderFooter();
            }
        }

        internal void ShowToast(string message)
        {
            if (closed || string.IsNullOrWhiteSpace(message)) return;
            toastText.Text = message;
            toastBanner.Visibility = Visibility.Visible;
            toastTimer.Stop();
            toastTimer.Start();
        }

        private void RenderAll()
        {
            RenderSidebarState();
            RenderHeader();
            RenderContent();
            RenderFooter();
            RenderTemplatePopover();
            RenderQuotaPopover();
        }

        private void RenderSidebarState()
        {
            string activeNav = (page == "gen" || page == "result")
                ? dimension
                : (page == "history" || page == "hdetail") ? "history" : "templates";

            suppressNavChecked = true;
            try
            {
                foreach (var kv in navButtons)
                    kv.Value.IsChecked = kv.Key == activeNav;
            }
            finally { suppressNavChecked = false; }

            foreach (string dim in SummaryDimensions.All)
            {
                if (!navMarks.TryGetValue(dim, out var mark)) continue;
                var j = session.Jobs[dim];
                bool viewingThisResult = page == "result" && dimension == dim;
                if (j.Running)
                {
                    if (!(mark.Content is FrameworkElement existing && Equals(existing.Tag, "spinner")))
                        mark.Content = Spinner(11);
                }
                else if (!string.IsNullOrEmpty(j.Result) && j.Dirty && !viewingThisResult)
                    mark.Content = Dot(DesktopCardTheme.Caution, 6);
                else
                    mark.Content = null;
            }
        }

        private void OnSessionStateChanged()
        {
            if (closed) return;
            if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(OnSessionStateChanged)); return; }
            string curUser = session.IsSignedIn ? session.CurrentUserId : null;
            if (renderedSourceRevision != session.SourceRevision || !string.Equals(curUser, renderedUserId, StringComparison.Ordinal))
            {
                renderedUserId = curUser;
                renderedSourceRevision = session.SourceRevision;
                CloseImageLightbox();
                CloseMaterial();
                ClosePopovers();
                materialDrafts.Clear();
                historyQuery = "";
                historyRequest++;
                ReleaseHistoryList();
                ReloadScope(resetSelection: true);
                selectedHistoryId = null;
                historyEditContent = "";
                historyDirty = false;
                editingTemplateDraft = null;
                resultEditing = false;
                if (page == "hdetail" || page == "result" || page == "tedit")
                    page = page == "hdetail" ? "history" : page == "tedit" ? "templates" : "gen";
                RenderAll();
                return;
            }
            if (page == "result" || page == "gen")
            {
                if (page == "result" && CurrentJob.Running) resultEditing = false;
                RenderSidebarState();
                RenderHeader();
                if (page == "result" && !resultEditing) RenderContent();
                RenderFooter();
                if (quotaPopupOpen) RenderQuotaPopover();
            }
            else if (page == "history" || page == "templates")
            {
                RenderSidebarState();
                RenderContent();
                RenderFooter();
            }
            else
            {
                RenderSidebarState();
                if (quotaPopupOpen) RenderQuotaPopover();
            }
        }

        private void OnSessionElapsedTicked(int _)
        {
            if (closed || !Dispatcher.CheckAccess()) return;
            if ((page == "result" || page == "gen") && CurrentJob.Running)
            {
                if (liveElapsedLabel != null)
                    liveElapsedLabel.Text = FormatRunningStatus(CurrentJob, page == "gen");
                else
                    RenderFooter();
            }
        }

        private void OnSessionNotification(SummaryTicket ticket, string message, bool isError)
        {
            if (closed) return;
            if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => OnSessionNotification(ticket, message, isError))); return; }
            // A recovered or older job must never consume a new draft for the same dates.
            if (!isError)
            {
                var completed = materialDrafts.Values.FirstOrDefault(d => ReferenceEquals(d.Submitted, ticket));
                if (completed != null)
                {
                    materialDrafts.Remove(completed.Scope);
                    if (completed == materials)
                    {
                        BindMaterials(completed.Scope.Start, completed.Scope.End);
                        if (page == "gen") RenderAll();
                    }
                }
            }
            if (isError && page == "result" && dimension == ticket.Dimension && !CurrentJob.Running)
            {
                page = "gen";
                RenderAll();
            }
            ShowToast(message);
        }

        private void OnNotesChanged() => QueueReload(SummaryChanges.Notes);
        private void OnTodosChanged() => QueueReload(SummaryChanges.Todos);

        private void QueueReload(SummaryChanges changes)
        {
            if (!Dispatcher.CheckAccess())
            {
                if (!closed && !Dispatcher.HasShutdownStarted)
                    Dispatcher.BeginInvoke(new Action(() => QueueReload(changes)));
                return;
            }
            if (closed) return;
            pendingChanges |= changes;
            if (page != "gen") return;
            externalReloadTimer.Stop();
            externalReloadTimer.Start();
        }

        private void RefreshMaterials(SummaryChanges edited)
        {
            var changes = edited | pendingChanges;
            if (pendingChanges != SummaryChanges.None) LoadSources(pendingChanges);
            // Rebuilding visible note rows would reopen files for rich-text and image previews.
            if ((changes & (showingTodos ? SummaryChanges.Todos : SummaryChanges.Notes)) != 0) RenderContent();
            else UpdateMaterialCounts();
            RenderFooter();
        }

        private void OnWindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (!templateMenuOpen && !quotaPopupOpen) return;
            var src = e.OriginalSource as DependencyObject;
            if (templateMenuOpen && !IsDescendantOf(src, templatePopover))
            {
                templateMenuOpen = false;
                templatePopover.Visibility = Visibility.Collapsed;
                RenderHeader();
            }
            if (quotaPopupOpen && !IsDescendantOf(src, quotaPopover))
            {
                quotaPopupOpen = false;
                quotaPopover.Visibility = Visibility.Collapsed;
                RenderFooter();
            }
        }

        private static bool IsDescendantOf(DependencyObject node, DependencyObject ancestor)
        {
            while (node != null)
            {
                if (ReferenceEquals(node, ancestor)) return true;
                node = node is Visual || node is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(node)
                    : LogicalTreeHelper.GetParent(node);
            }
            return false;
        }

        private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                if (imageLightbox.Visibility == Visibility.Visible) { e.Handled = true; return; }
                if (materialOverlay.Visibility == Visibility.Visible)
                {
                    e.Handled = true;
                    CommitMaterial();
                }
                else if (page == "gen" && CanTriggerGeneration())
                {
                    e.Handled = true;
                    LaunchGeneration();
                }
                else if (page == "result" && !CurrentJob.Running)
                {
                    e.Handled = true;
                    SaveCurrentResult();
                }
                else if (page == "tedit")
                {
                    e.Handled = true;
                    CommitTemplateEdit();
                }
                else if (page == "hdetail" && historyDirty)
                {
                    e.Handled = true;
                    SaveHistoryDetail();
                }
            }
            else if (e.Key == Key.Escape)
            {
                if (imageLightbox.Visibility == Visibility.Visible)
                {
                    e.Handled = true;
                    CloseImageLightbox();
                }
                else if (materialOverlay.Visibility == Visibility.Visible)
                {
                    e.Handled = true;
                    if (!CloseTodoStatusPopup()) CloseMaterial();
                }
                else if (templateMenuOpen || quotaPopupOpen)
                {
                    e.Handled = true;
                    ClosePopovers();
                }
                else if (page == "result" || page == "hdetail" || page == "tedit")
                {
                    e.Handled = true;
                    NavigateBack();
                }
            }
        }

        private void NavigateBack()
        {
            historyRequest++;
            CancelHistorySearch();
            ClosePopovers();
            if (page == "result") page = "gen";
            else if (page == "hdetail") page = "history";
            else if (page == "tedit") page = "templates";
            else page = "gen";
            RenderAll();
        }

        private void LaunchGeneration()
        {
            if (materialOverlay.Visibility == Visibility.Visible) return;
            if (!WorkSummaryCollector.FlushOpenNotes(session.Workspace))
            {
                ShowToast("请先完成输入并保存便签，再生成总结。");
                return;
            }
            ReloadScope(resetSelection: false);
            if (!CanTriggerGeneration()) { RenderAll(); return; }
            var draft = CurrentJob;
            if (draft.Dirty && !string.IsNullOrWhiteSpace(draft.Result))
            {
                if (!DesktopDialog.Confirm(this, "替换当前草稿？", "继续生成会替换未保存的修改。要保留修改，请先保存草稿。", "继续生成", destructive: true)) return;
                if (closed || !ReferenceEquals(draft, CurrentJob) || !CanTriggerGeneration()) return;
            }
            ClosePopovers();
            var (selNotes, selTodos, _) = SelectionMetrics();
            var tpl = session.GetActiveTemplate(dimension);
            resultEditing = false;
            page = "result";
            session.StartGeneration(materials, tpl, selNotes, selTodos);
            RenderAll();
        }

        private void ExportMarkdownFile(string dim, string startIso, string endIso, string content)
        {
            string suffix = startIso == endIso ? startIso : $"{startIso}_{endIso}";
            var dialog = new SaveFileDialog
            {
                Title = "导出工作总结",
                FileName = $"{SummaryDimensions.Label(dim)}_{suffix}.md",
                Filter = "Markdown 文档 (*.md)|*.md|文本文档 (*.txt)|*.txt",
                DefaultExt = ".md"
            };
            if (dialog.ShowDialog(this) == true)
            {
                try
                {
                    File.WriteAllText(dialog.FileName, content ?? "");
                    ShowToast("已导出 " + Path.GetFileName(dialog.FileName));
                }
                catch (Exception error)
                {
                    Program.LogError(error);
                    ShowToast("导出失败：" + error.Message);
                }
            }
        }
    }
}
