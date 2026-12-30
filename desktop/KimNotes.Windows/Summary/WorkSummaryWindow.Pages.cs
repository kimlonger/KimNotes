using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using KimNotes.utils;
using KimNotes.Windows.Notes;
using KimNotes.Windows.Presentation;
using static KimNotes.Windows.Summary.WorkSummaryControls;

namespace KimNotes.Windows.Summary
{
    internal sealed partial class WorkSummaryWindow
    {
        private void SetCustomRange(DateTime start, DateTime end)
        {
            var latest = WorkSummaryRanges.LatestCustomEnd(start);
            customStart = start;
            customEnd = end < start ? start : end > latest ? latest : end;
            ReloadScope(resetSelection: true);
            RenderAll();
        }

        private void RenderHeader()
        {
            headerLeft.Children.Clear();
            headerRight.Children.Clear();

            var (start, end) = CurrentRange();
            string startIso = WorkSummaryRanges.FormatIso(start), endIso = WorkSummaryRanges.FormatIso(end);

            if (page == "gen")
            {
                if (dimension == SummaryDimensions.Custom)
                {
                    headerLeft.Children.Add(DatePickerButton(customStart, picked => SetCustomRange(picked, customEnd)));
                    var dash = Label("–", 12.5, false, DesktopCardTheme.SettingsMuted);
                    dash.Margin = new Thickness(6, 0, 6, 0);
                    headerLeft.Children.Add(dash);
                    headerLeft.Children.Add(DatePickerButton(customEnd, picked => SetCustomRange(customStart, picked),
                        customStart, WorkSummaryRanges.LatestCustomEnd(customStart)));
                }
                else
                {
                    var prevBtn = IconButton(IconLeft, "上一周期", () =>
                    {
                        periodOffset--;
                        ReloadScope(resetSelection: true);
                        RenderAll();
                    });
                    prevBtn.Margin = new Thickness(-4, 0, 0, 0);
                    headerLeft.Children.Add(prevBtn);
                    var rangeLbl = Label(WorkSummaryRanges.FormatRangeLabel(start, end), 12.5, true);
                    rangeLbl.MinWidth = 92;
                    rangeLbl.TextAlignment = TextAlignment.Center;
                    headerLeft.Children.Add(rangeLbl);
                    headerLeft.Children.Add(IconButton(IconRight, "下一周期", () =>
                    {
                        if (periodOffset >= 0) return;
                        periodOffset++;
                        ReloadScope(resetSelection: true);
                        RenderAll();
                    }, enabled: periodOffset < 0));

                    if (periodOffset < 0)
                    {
                        var resetBtn = LinkChip(SummaryDimensions.ResetActionLabel(dimension), () =>
                        {
                            periodOffset = 0;
                            ReloadScope(resetSelection: true);
                            RenderAll();
                        });
                        resetBtn.Margin = new Thickness(4, 0, 0, 0);
                        headerLeft.Children.Add(resetBtn);
                    }
                }

                var savedForPeriod = session.Store.FindForPeriod(session.CurrentUserId, dimension, startIso, endIso);
                if (savedForPeriod.Count > 0)
                {
                    string savedText = savedForPeriod.Count > 1 ? $"已保存 {savedForPeriod.Count} 份" : "已保存";
                    var savedRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                    var savedLbl = Label(savedText, 12, false, DesktopCardTheme.SettingsMuted);
                    savedRow.Children.Add(savedLbl);
                    var savedArrow = Vector(IconRight, 11, DesktopCardTheme.SettingsMuted, 1.8);
                    savedArrow.Margin = new Thickness(2, 0, 0, 0);
                    savedRow.Children.Add(savedArrow);

                    var viewSaved = ChromeLessButton(savedRow, () => OpenHistoryDetail(savedForPeriod[0]), new Thickness(6, 3, 5, 3), 5);
                    viewSaved.Margin = new Thickness(8, 0, 0, 0);
                    viewSaved.ToolTip = "查看已保存的总结";
                    viewSaved.MouseEnter += (s, e) => savedLbl.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.Ink);
                    viewSaved.MouseLeave += (s, e) => savedLbl.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.SettingsMuted);
                    headerLeft.Children.Add(viewSaved);
                }

                var activeTpl = session.GetActiveTemplate(dimension);
                var pickRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                if (dimension == SummaryDimensions.Custom && activeTpl.Dimension != dimension)
                {
                    var stg = Badge(SummaryDimensions.StageLabel(activeTpl.Dimension), "dim");
                    stg.Margin = new Thickness(0, 0, 6, 0);
                    pickRow.Children.Add(stg);
                }
                pickRow.Children.Add(Label(activeTpl.Name, 12.5));
                var chev = Vector(IconDown, 12, DesktopCardTheme.SettingsMuted, 2.0);
                chev.Margin = new Thickness(6, 0, 0, 0);
                pickRow.Children.Add(chev);

                var pickFace = new Border
                {
                    Height = 28,
                    Padding = new Thickness(11, 0, 9, 0),
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(1),
                    Child = pickRow
                };
                pickFace.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsInput);
                pickFace.SetResourceReference(Border.BorderBrushProperty, templateMenuOpen ? DesktopCardTheme.SettingsAccent : DesktopCardTheme.SettingsLine);
                var pickBtn = RawButton(pickFace, () =>
                {
                    templateMenuOpen = !templateMenuOpen;
                    if (templateMenuOpen)
                    {
                        quotaPopupOpen = false;
                        quotaPopover.Visibility = Visibility.Collapsed;
                        var cur = session.GetActiveTemplate(dimension);
                        templateMenuStage = cur.Dimension;
                        templateMenuHotId = cur.Id;
                    }
                    RenderHeader();
                    RenderFooter();
                    RenderTemplatePopover();
                });
                pickBtn.ToolTip = "选择总结模板";
                pickBtn.MouseEnter += (s, e) => pickFace.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsAccent);
                pickBtn.MouseLeave += (s, e) =>
                {
                    if (!templateMenuOpen) pickFace.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);
                };
                headerRight.Children.Add(pickBtn);
            }
            else if (page == "result")
            {
                AddBackButton();
                var j = CurrentJob;
                headerLeft.Children.Add(Label(SummaryDimensions.Label(dimension), 13.5, true));
                var pending = j.Running ? j.Pending : null;
                DateTime rs = DateTime.TryParse(pending?.StartIso ?? j.StartIso, out var ps) ? ps : start;
                DateTime re = DateTime.TryParse(pending?.EndIso ?? j.EndIso, out var pe) ? pe : end;
                string tplName = pending?.TemplateName ?? j.TemplateName ?? session.GetActiveTemplate(dimension).Name;
                var sub = Label($"{WorkSummaryRanges.FormatRangeLabel(rs, re)} · {tplName}", 11, false, DesktopCardTheme.SettingsMuted);
                sub.Margin = new Thickness(8, 0, 0, 0);
                headerLeft.Children.Add(sub);

                if (j.Running)
                {
                    var phases = new StackPanel { Orientation = Orientation.Horizontal };
                    int idx = j.Phase == "queued" ? 0 : 1;
                    string[] names = { "提交", "生成", "完成" };
                    for (int i = 0; i < 3; i++)
                    {
                        string color = i < idx ? DesktopCardTheme.SettingsOk
                                     : i == idx ? (j.Phase == "fallback" ? DesktopCardTheme.Caution : DesktopCardTheme.SettingsAccent)
                                     : DesktopCardTheme.SettingsMuted;
                        var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(i == 0 ? 0 : 12, 0, 0, 0) };
                        var dot = Dot(i <= idx ? color : DesktopCardTheme.SettingsLine, 6);
                        dot.Margin = new Thickness(0, 0, 5, 0);
                        item.Children.Add(dot);
                        item.Children.Add(Label(names[i], 12, i == idx, color));
                        phases.Children.Add(item);
                    }
                    headerRight.Children.Add(phases);
                }
                else
                {
                    var toggleEditBtn = ActionButton(
                        resultEditing ? "完成" : "编辑",
                        () =>
                        {
                            resultEditing = !resultEditing;
                            RenderHeader();
                            RenderContent();
                        },
                        kind: resultEditing ? "primary" : "normal",
                        small: true,
                        leadingIcon: resultEditing ? null : IconPen);
                    headerRight.Children.Add(toggleEditBtn);
                }
            }
            else if (page == "history")
            {
                headerLeft.Children.Add(HeaderFilters(historyFilterDim, val =>
                {
                    historyRequest++;
                    historyFilterDim = val;
                    contentScroll.ScrollToTop();
                    PopulateHistoryList();
                }, includeAll: true));

                var (searchFrame, searchBox) = InputBox(historyQuery, "搜索内容", multiline: false, height: 28);
                searchFrame.Width = 172;
                historySearchInput = searchBox;
                searchBox.TextChanged += (s, e) =>
                {
                    historyRequest++;
                    historyQuery = searchBox.Text;
                    contentScroll.ScrollToTop();
                    PopulateHistoryList();
                };
                headerRight.Children.Add(searchFrame);
            }
            else if (page == "hdetail")
            {
                AddBackButton();
                var item = session.Store.ListHistories(session.CurrentUserId).FirstOrDefault(h => h.Id == selectedHistoryId);
                if (item != null)
                {
                    headerLeft.Children.Add(Label(SummaryDimensions.Label(item.Dimension), 13.5, true));
                    DateTime hs = DateTime.TryParse(item.StartDate, out var d1) ? d1 : DateTime.Today;
                    DateTime he = DateTime.TryParse(item.EndDate, out var d2) ? d2 : hs;
                    var sub = Label($"{WorkSummaryRanges.FormatRangeLabel(hs, he)} · {item.TemplateName}", 11, false, DesktopCardTheme.SettingsMuted);
                    sub.Margin = new Thickness(8, 0, 0, 0);
                    headerLeft.Children.Add(sub);
                }
            }
            else if (page == "templates")
            {
                headerLeft.Children.Add(HeaderFilters(templatePageDim, val =>
                {
                    templatePageDim = val;
                    selectedTemplateId = null;
                    RenderContent();
                    RenderFooter();
                }));
            }
            else if (page == "tedit")
            {
                AddBackButton();
                string title = string.IsNullOrEmpty(editingTemplateDraft?.Id) ? "新建模板" : "编辑模板";
                headerLeft.Children.Add(Label(title, 13.5, true));
            }
        }

        private void AddBackButton()
        {
            var btn = IconButton(IconLeft, "返回 (Esc)", NavigateBack);
            btn.Margin = new Thickness(-5, 0, 5, 0);
            headerLeft.Children.Add(btn);
        }

        private void RenderTemplatePopover()
        {
            bool show = templateMenuOpen && page == "gen";
            templatePopover.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show) return;

            bool isCustom = dimension == SummaryDimensions.Custom;
            templatePopover.Width = isCustom ? 530 : 496;
            templatePopover.Height = isCustom ? 348 : 330;

            var cur = session.GetActiveTemplate(dimension);
            string activeStage = isCustom ? (templateMenuStage ?? cur.Dimension) : dimension;
            var stageTemplates = session.Store.TemplatesForStage(activeStage);
            var hot = session.Store.FindTemplate(templateMenuHotId)
                      ?? (stageTemplates.Any(t => t.Id == cur.Id) ? cur : stageTemplates.FirstOrDefault())
                      ?? cur;

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(isCustom ? 196 : 168) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var leftDock = new DockPanel { Margin = new Thickness(6) };
            var leftDivider = new Border { BorderThickness = new Thickness(0, 0, 1, 0), Child = leftDock };
            leftDivider.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);

            if (isCustom)
            {
                var stageBar = ChoiceTabs(
                    SummaryDimensions.All.Select(d => (d, SummaryDimensions.StageLabel(d))),
                    activeStage,
                    pickedStage =>
                    {
                        templateMenuStage = pickedStage;
                        var nextList = session.Store.TemplatesForStage(pickedStage);
                        templateMenuHotId = nextList.Any(t => t.Id == cur.Id) ? cur.Id : nextList.FirstOrDefault()?.Id;
                        RenderTemplatePopover();
                    },
                    compact: true);
                stageBar.HorizontalAlignment = HorizontalAlignment.Stretch;
                stageBar.Margin = new Thickness(2, 2, 2, 6);
                DockPanel.SetDock(stageBar, Dock.Top);
                leftDock.Children.Add(stageBar);
            }

            var manageFoot = new Border
            {
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(0, 5, 0, 0),
                Margin = new Thickness(0, 4, 0, 0)
            };
            manageFoot.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);
            var manageLbl = Label("管理模板", 12.5, false, DesktopCardTheme.SettingsAccent);
            manageLbl.HorizontalAlignment = HorizontalAlignment.Center;
            var manageBtn = ChromeLessButton(manageLbl, () =>
            {
                templatePageDim = activeStage;
                selectedTemplateId = null;
                templateMenuOpen = false;
                page = "templates";
                RenderAll();
            }, new Thickness(8, 6, 8, 6), 6);
            manageFoot.Child = manageBtn;
            DockPanel.SetDock(manageFoot, Dock.Bottom);
            leftDock.Children.Add(manageFoot);

            var listStack = new StackPanel();
            var previewContainer = new Border();

            void AddTemplateGroup(string groupTitle, IReadOnlyList<SummaryTemplate> items)
            {
                if (items.Count == 0) return;
                var grpHeader = Label(groupTitle, 12, false, DesktopCardTheme.SettingsMuted);
                grpHeader.Margin = new Thickness(8, 5, 8, 3);
                listStack.Children.Add(grpHeader);

                foreach (var tpl in items)
                {
                    bool selected = tpl.Id == cur.Id;
                    var itemRow = new StackPanel { Orientation = Orientation.Horizontal };
                    var radioOuter = new Border
                    {
                        Width = 14, Height = 14, CornerRadius = new CornerRadius(7),
                        BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 8, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    radioOuter.SetResourceReference(Border.BorderBrushProperty, selected ? DesktopCardTheme.Accent : DesktopCardTheme.SettingsMuted);
                    if (selected)
                        radioOuter.Child = Dot(DesktopCardTheme.Accent, 6);
                    itemRow.Children.Add(radioOuter);
                    itemRow.Children.Add(Label(tpl.Name, 12.5, selected, selected ? DesktopCardTheme.Accent : DesktopCardTheme.Ink));

                    var tCopy = tpl;
                    var btn = ChromeLessButton(itemRow, () =>
                    {
                        session.SetActiveTemplate(dimension, tCopy.Id);
                        templateMenuOpen = false;
                        RenderHeader();
                        RenderTemplatePopover();
                        ShowToast($"已切换为「{tCopy.Name}」");
                    }, new Thickness(8, 6.5, 8, 6.5), 6);
                    btn.MouseEnter += (s, e) =>
                    {
                        if (templateMenuHotId != tCopy.Id)
                        {
                            templateMenuHotId = tCopy.Id;
                            previewContainer.Child = BuildPopoverPreviewBody(tCopy, cur, isCustom);
                        }
                    };
                    listStack.Children.Add(btn);
                }
            }

            AddTemplateGroup("内置", stageTemplates.Where(t => t.IsBuiltIn).ToList());
            AddTemplateGroup("自定义", stageTemplates.Where(t => !t.IsBuiltIn).ToList());

            var popLeftScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = listStack
            };
            leftDock.Children.Add(AttachBottomFade(popLeftScroll, DesktopCardTheme.SettingsPopup, height: 14));
            grid.Children.Add(leftDivider);

            previewContainer.Child = BuildPopoverPreviewBody(hot, cur, isCustom);
            var rightScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(15, 13, 15, 0),
                Content = previewContainer
            };
            previewContainer.Margin = new Thickness(0, 0, 0, 13);
            var rightFadeHost = AttachBottomFade(rightScroll, DesktopCardTheme.SettingsPopup, height: 24, bottomRadius: new CornerRadius(0, 0, InnerRadius, 0));
            Grid.SetColumn(rightFadeHost, 1);
            grid.Children.Add(rightFadeHost);

            templatePopover.Child = grid;
        }

        private static UIElement BuildPopoverPreviewBody(SummaryTemplate hot, SummaryTemplate current, bool showStage)
        {
            var stack = new StackPanel();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            if (hot.Id == current.Id)
            {
                var curTag = Badge("当前", "dim");
                DockPanel.SetDock(curTag, Dock.Right);
                head.Children.Add(curTag);
            }
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
            titleRow.Children.Add(Label(hot.Name, 13.5, true));
            if (showStage && hot.Dimension != SummaryDimensions.Custom)
            {
                var stg = Badge(SummaryDimensions.StageLabel(hot.Dimension), "neutral");
                stg.Margin = new Thickness(6, 0, 0, 0);
                titleRow.Children.Add(stg);
            }
            head.Children.Add(titleRow);
            stack.Children.Add(head);
            stack.Children.Add(FormatPreview(hot.Sections));
            return stack;
        }

        private void RenderQuotaPopover()
        {
            bool show = quotaPopupOpen && page == "gen";
            quotaPopover.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show) return;

            var q = session.Quota;
            var root = new StackPanel();

            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 9) };
            var closeBtn = IconButton(IconClose, "关闭", () =>
            {
                quotaPopupOpen = false;
                quotaPopover.Visibility = Visibility.Collapsed;
                RenderFooter();
            }, boxSize: 20, iconSize: 12);
            DockPanel.SetDock(closeBtn, Dock.Right);
            head.Children.Add(closeBtn);
            head.Children.Add(Label("生成额度与重置规则", 13.5, true));
            root.Children.Add(head);

            var rowsPanel = new StackPanel();
            void AddQuotaPoolRow(string poolKey, string cycleDesc)
            {
                var pool = q.Pool(poolKey);
                var r = new DockPanel { Margin = new Thickness(11, 7, 11, 7) };
                var statusLbl = pool.Available > 0
                    ? Label("可用 1 次", 12, true, DesktopCardTheme.SettingsOk)
                    : Label($"{pool.ShortResetDate} 00:00 恢复", 12, true, DesktopCardTheme.Caution);
                DockPanel.SetDock(statusLbl, Dock.Right);
                r.Children.Add(statusLbl);

                var left = new StackPanel { Orientation = Orientation.Horizontal };
                left.Children.Add(Label(SummaryDimensions.Label(poolKey), 12.5, true));
                var cyc = Label(cycleDesc, 12, false, DesktopCardTheme.SettingsMuted);
                cyc.Margin = new Thickness(7, 0, 0, 0);
                left.Children.Add(cyc);
                r.Children.Add(left);
                AddRowWithDivider(rowsPanel, r, leftInset: 0);
            }

            AddQuotaPoolRow(SummaryDimensions.Daily, "每 1 天恢复 1 次");
            AddQuotaPoolRow(SummaryDimensions.Weekly, "每 6 天恢复 1 次");
            AddQuotaPoolRow(SummaryDimensions.Monthly, "每 25 天恢复 1 次");

            var bonusRow = new DockPanel { Margin = new Thickness(11, 7, 11, 7) };
            var bonusVal = Label($"{q.Bonus} 次", 12, true, q.Bonus > 0 ? DesktopCardTheme.SettingsAccent : DesktopCardTheme.SettingsMuted);
            DockPanel.SetDock(bonusVal, Dock.Right);
            bonusRow.Children.Add(bonusVal);
            var bonusLeft = new StackPanel { Orientation = Orientation.Horizontal };
            bonusLeft.Children.Add(Label("赠送次数", 12.5, true));
            var bonusDesc = Label("长期有效 · 不随周期刷新", 12, false, DesktopCardTheme.SettingsMuted);
            bonusDesc.Margin = new Thickness(7, 0, 0, 0);
            bonusLeft.Children.Add(bonusDesc);
            bonusRow.Children.Add(bonusLeft);
            AddRowWithDivider(rowsPanel, bonusRow, leftInset: 0);

            var tableCard = GroupCard(rowsPanel);
            tableCard.CornerRadius = new CornerRadius(8);
            root.Children.Add(tableCard);

            var rules = new StackPanel { Margin = new Thickness(1, 9, 1, 0) };
            foreach (string rule in new[]
            {
                "• 周期额度用完后，于到期日 00:00 恢复为 1 次（不累加）",
                "• 优先扣周期额度，冷却期内自动扣赠送次数；生成失败不扣次",
                $"• 自定义：1 天扣日报，2–7 天扣周报，8–{SummaryDimensions.MaxCustomSpanDays} 天扣月报"
            })
            {
                var line = Label(rule, 12, false, DesktopCardTheme.SettingsMuted);
                line.Margin = new Thickness(0, 1.5, 0, 1.5);
                rules.Children.Add(line);
            }
            root.Children.Add(rules);
            quotaPopover.Child = root;
        }

        private static Panel HeaderFilters(string selected, Action<string> select, bool includeAll = false)
        {
            var options = SummaryDimensions.All.Select(d => (d, SummaryDimensions.Label(d))).ToList();
            if (includeAll) options.Insert(0, ("all", "全部"));
            return ChoiceTabs(options, selected, select);
        }

        private static CornerRadius RowCornerRadius(bool isFirst, bool isLast) =>
            isFirst && isLast ? new CornerRadius(9)
            : isFirst ? new CornerRadius(9, 9, 0, 0)
            : isLast ? new CornerRadius(0, 0, 9, 9)
            : new CornerRadius(0);

        private void OpenImageLightbox(SummarySourceNote note, int index)
        {
            if (note == null) return;
            int count = materials.EffectiveNoteImageCount(note);
            if (count <= 0) return;
            lightboxNote = note;
            lightboxIndex = Math.Max(0, Math.Min(count - 1, index));
            imageLightbox.Visibility = Visibility.Visible;
            RenderImageLightbox();
        }

        private long DetachLightboxImage()
        {
            long pixels = 0;
            if (lightboxImage != null)
            {
                if (lightboxImage.Source is System.Windows.Media.Imaging.BitmapSource bmp)
                    pixels = (long)bmp.PixelWidth * bmp.PixelHeight;
                lightboxImage.Source = null;
                lightboxImage = null;
            }
            imageLightbox.Child = null;
            return pixels;
        }

        private void CloseImageLightbox()
        {
            if (imageLightbox.Visibility != Visibility.Visible && lightboxNote == null) return;
            imageLightbox.Visibility = Visibility.Collapsed;
            long released = DetachLightboxImage();
            lightboxNote = null;
            MemoryReclaimer.ImagesReleased(Math.Max(released, 512L * 512));
        }

        private void RenderImageLightbox()
        {
            if (lightboxNote == null) return;
            long previousPixels = DetachLightboxImage();
            if (previousPixels > 0) MemoryReclaimer.ImagesReleased(previousPixels);
            int imgCount = materials.EffectiveNoteImageCount(lightboxNote);
            byte[] overrideRtf = materials.EffectiveNoteRtf(lightboxNote);
            var imgSource = overrideRtf != null
                ? WorkSummaryCollector.ExtractSinglePreviewImageFromRtf(overrideRtf, lightboxIndex, maxEdgePx: 720)
                : WorkSummaryCollector.ExtractSinglePreviewImage(lightboxNote.FilePath, lightboxIndex, maxEdgePx: 720);

            var cardDock = new DockPanel();
            var topBar = new DockPanel { Margin = new Thickness(12, 8, 8, 8) };
            var closeBtn = IconButton(IconClose, "关闭 (Esc)", CloseImageLightbox, boxSize: 24, iconSize: 13);
            DockPanel.SetDock(closeBtn, Dock.Right);
            topBar.Children.Add(closeBtn);
            var title = Label($"便签图片 · {lightboxIndex + 1} / {Math.Max(1, imgCount)}", 12.5, true);
            topBar.Children.Add(title);
            DockPanel.SetDock(topBar, Dock.Top);
            cardDock.Children.Add(topBar);

            if (imgCount > 1)
            {
                var navBar = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(12, 0, 12, 10)
                };
                var prevBtn = ActionButton("上一张", () =>
                {
                    if (lightboxIndex > 0) { lightboxIndex--; RenderImageLightbox(); }
                }, enabled: lightboxIndex > 0, small: true);
                prevBtn.Margin = new Thickness(0, 0, 8, 0);
                navBar.Children.Add(prevBtn);
                navBar.Children.Add(ActionButton("下一张", () =>
                {
                    if (lightboxIndex < imgCount - 1) { lightboxIndex++; RenderImageLightbox(); }
                }, enabled: lightboxIndex < imgCount - 1, small: true));
                DockPanel.SetDock(navBar, Dock.Bottom);
                cardDock.Children.Add(navBar);
            }

            var imgHost = new Border
            {
                Margin = new Thickness(12, 0, 12, 12),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6)
            };
            imgHost.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsInput);
            imgHost.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);
            if (imgSource != null)
            {
                lightboxImage = new Image
                {
                    Source = imgSource,
                    Stretch = Stretch.Uniform,
                    MaxWidth = 540,
                    MaxHeight = 360
                };
                imgHost.Child = lightboxImage;
            }
            else
            {
                imgHost.Child = Label("无法加载图片预览", 12.5, false, DesktopCardTheme.SettingsMuted);
            }
            cardDock.Children.Add(imgHost);

            var card = new SummarySurface
            {
                MaxWidth = 580,
                MaxHeight = 450,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = cardDock
            };
            imageLightbox.Child = card;
        }

        private void RenderContent()
        {
            if (page == "gen" && pendingChanges != SummaryChanges.None) LoadSources(pendingChanges);
            todoDueTimer.Stop();
            bool useFill = page == "result" || page == "hdetail" || page == "templates" || page == "tedit";
            // The material lists and history share the viewport, but not their scroll positions.
            if (renderedTodos == true) todosOffset = contentScroll.VerticalOffset;
            if (renderedTodos == false) notesOffset = contentScroll.VerticalOffset;
            if (renderedTodos.HasValue && page == "history") contentScroll.ScrollToTop();
            renderedTodos = page == "gen" ? (bool?)showingTodos : null;
            materialHeader.Visibility = page == "gen" ? Visibility.Visible : Visibility.Collapsed;
            supplementHost.Visibility = page == "gen" && supplementOpen ? Visibility.Visible : Visibility.Collapsed;
            materialRows = null;
            if (page != "history" && historyListContainer != null) ReleaseHistoryList();
            if (useFill) contentScroll.Content = null;
            else contentFill.Child = null;
            contentScroll.Visibility = useFill ? Visibility.Collapsed : Visibility.Visible;
            contentFill.Visibility = useFill ? Visibility.Visible : Visibility.Collapsed;

            if (page == "gen")
            {
                contentScroll.Content = BuildGenerateContent();
                contentScroll.ScrollToVerticalOffset(showingTodos ? todosOffset : notesOffset);
            }
            else if (page == "result")
            {
                contentFill.Child = BuildResultContent();
            }
            else if (page == "history")
            {
                contentScroll.Content = BuildHistoryListContent();
            }
            else if (page == "hdetail")
            {
                contentFill.Child = BuildHistoryDetailContent();
            }
            else if (page == "templates")
            {
                contentFill.Child = BuildTemplatesContent();
            }
            else if (page == "tedit")
            {
                contentFill.Child = BuildTemplateEditContent();
            }
        }

        private void BuildMaterialHeader()
        {
            void AddTab(string caption, TextBlock count, bool todos)
            {
                var label = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                label.Children.Add(new TextBlock { Text = caption, VerticalAlignment = VerticalAlignment.Center });
                label.Children.Add(CountBadge(count));
                var tab = new RadioButton
                {
                    Style = (Style)Resources["Settings.Tab"], Content = label,
                    // Anchor the caption to the list inset even when the selected count changes.
                    MinWidth = 124, Padding = new Thickness(13, 0, 2, 0),
                    HorizontalContentAlignment = HorizontalAlignment.Left
                };
                AutomationProperties.SetName(tab, caption);
                KeyboardNavigation.SetAcceptsReturn(tab, true);
                tab.Checked += (s, e) =>
                {
                    if (showingTodos == todos) return;
                    showingTodos = todos;
                    RenderContent();
                };
                materialTabs.Children.Add(tab);
            }

            KeyboardNavigation.SetDirectionalNavigation(materialTabs, KeyboardNavigationMode.Cycle);
            AddTab("便签", noteCount, false);
            AddTab("待办", todoCount, true);
            materialSelectAll.Style = (Style)Resources["Settings.CheckBox"];
            materialSelectAll.Content = Label("全选", 12.5);
            materialSelectAll.MinHeight = 28;
            materialSelectAll.Padding = new Thickness(6, 0, 6, 0);
            AutomationProperties.SetName(materialSelectAll, "全选");
            KeyboardNavigation.SetAcceptsReturn(materialSelectAll, true);
            materialSelectAll.Click += (s, e) =>
            {
                // Selection belongs to the entire tab, including rows outside the viewport.
                bool select;
                if (showingTodos)
                {
                    select = checkedTodos.Count < MaterialTodoCount;
                    if (select) checkedTodos.UnionWith(currentScope.AllTodos.Select(t => t.Id));
                    else checkedTodos.Clear();
                }
                else
                {
                    select = checkedNotes.Count < currentScope.Notes.Count;
                    if (select) checkedNotes.UnionWith(currentScope.Notes.Select(n => n.Key));
                    else checkedNotes.Clear();
                }
                materialRows?.SetChecks(select);
                RefreshMaterialSelection();
            };
            materialSelectAll.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(materialSelectAll, Dock.Right);
            var rule = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom };
            rule.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.TodoRowSeparator);
            materialHeader.Children.Add(new Grid
            {
                Children = { rule, new DockPanel { Children = { materialSelectAll, materialTabs } } }
            });
            imageLimit.Margin = new Thickness(2, 5, 0, 0);
            materialHeader.Children.Add(imageLimit);
        }

        private void UpdateMaterialCounts()
        {
            int notes = currentScope.Notes.Count;
            int todos = MaterialTodoCount;
            noteCount.Text = $"{checkedNotes.Count}/{notes}";
            todoCount.Text = $"{checkedTodos.Count}/{todos}";
            int selected = showingTodos ? checkedTodos.Count : checkedNotes.Count;
            int total = showingTodos ? todos : notes;
            bool? state = selected == 0 ? false : selected == total ? (bool?)true : null;
            materialSelectAll.IsChecked = state;
            materialSelectAll.Visibility = total == 0 ? Visibility.Collapsed : Visibility.Visible;
            materialSelectAll.ToolTip = (state == true ? "取消全选" : "全选") + (showingTodos ? "待办" : "便签");

            int images = currentScope.Notes.Where(n => checkedNotes.Contains(n.Key)).Sum(materials.EffectiveNoteImageCount);
            int limit = WorkSummaryCollector.MaxTotalImages;
            imageLimit.Visibility = images > limit ? Visibility.Visible : Visibility.Collapsed;
            imageLimit.Text = images > limit ? $"仅取前 {limit} 张图片，另有 {images - limit} 张未纳入" : "";
        }

        private void RefreshMaterialSelection()
        {
            UpdateMaterialCounts();
            RenderFooter();
        }

        private UIElement BuildGenerateContent()
        {
            ((RadioButton)materialTabs.Children[showingTodos ? 1 : 0]).IsChecked = true;
            UpdateMaterialCounts();
            var notes = currentScope.Notes;
            var todos = showingTodos ? currentScope.AllTodos : null;
            int count = showingTodos ? todos.Count : notes.Count;
            UIElement content;
            if (count == 0)
            {
                var empty = Label(showingTodos ? "暂无待办" : "当前时间范围内暂无便签", 12.5, false, DesktopCardTheme.SettingsMuted);
                empty.Margin = new Thickness(14, 12, 14, 12);
                content = empty;
            }
            else
            {
                if (todos != null) ScheduleTodoDeadline(todos);
                materialRows = new MaterialRows(count, i => todos == null
                    ? BuildNoteRow(notes[i], i == 0, i == count - 1)
                    : BuildTodoRow(todos[i], materials.EffectiveTodoStatus(todos[i], DateTime.Now), i == 0, i == count - 1));
                materialRows.Realize(showingTodos ? todosOffset : notesOffset, contentScroll.ViewportHeight);
                content = materialRows;
            }
            var card = GroupCard(content);
            card.VerticalAlignment = VerticalAlignment.Top;
            card.Margin = new Thickness(0, 0, 0, 12);
            return card;
        }

        private void ScheduleTodoDeadline(List<SummarySourceTodo> todos)
        {
            var now = DateTime.Now;
            DateTime? nextDue = null;
            foreach (var todo in todos)
                if (todo.Due is DateTime due && (!nextDue.HasValue || due < nextDue.Value) && materials.EffectiveTodoStatus(todo, now) == "active")
                    nextDue = due;
            // Recalculate at the next deadline without polling or reloading source files.
            if (nextDue.HasValue)
            {
                double delay = Math.Ceiling((nextDue.Value - DateTime.Now).TotalMilliseconds);
                todoDueTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, Math.Min(int.MaxValue, delay)));
                todoDueTimer.Start();
            }
        }

        private void ToggleSupplement()
        {
            if (liveSupBox == null)
            {
                var (frame, box) = InputBox(materials.Supplement, "补充会议结论、量化数据或下阶段重点…", multiline: true, height: 84);
                liveSupBox = box;
                supplementHost.Child = frame;
                box.TextChanged += (s, e) =>
                {
                    if (box != liveSupBox || closed) return;
                    materials.Supplement = box.Text;
                    RenderFooter();
                };
            }
            supplementOpen = !supplementOpen;
            supplementHost.Visibility = supplementOpen ? Visibility.Visible : Visibility.Collapsed;
            RenderFooter();
            if (supplementOpen) liveSupBox.Focus();
        }

        private static TextBlock PlainMaterialPreview(string text)
        {
            return Label((text ?? "").Replace('\r', ' ').Replace('\n', ' '), 12.5);
        }

        private TextBlock BuildNotePreview(SummarySourceNote note, byte[] overrideRtf, string text, bool pureImg)
        {
            if (pureImg) return Label("图片便签", 12.5);
            var segments = WorkSummaryCollector.ExtractSingleLinePreview(session.Workspace, note.FilePath, overrideRtf);
            if (segments.Count == 0) return PlainMaterialPreview(text);

            var tb = Label("", 12.5);
            foreach (var seg in segments)
            {
                var run = new Run(seg.Text);
                if (seg.Bold) run.FontWeight = FontWeights.SemiBold;
                if (seg.Italic) run.FontStyle = FontStyles.Italic;
                if (seg.Underline || seg.Strikethrough)
                {
                    var decs = new TextDecorationCollection();
                    if (seg.Underline) decs.Add(TextDecorations.Underline);
                    if (seg.Strikethrough) decs.Add(TextDecorations.Strikethrough);
                    run.TextDecorations = decs;
                }
                if (seg.Foreground != null)
                    run.Foreground = seg.Foreground;
                tb.Inlines.Add(run);
            }
            return tb;
        }

        private MaterialEntry BuildNoteRow(SummarySourceNote note, bool isFirst, bool isLast)
        {
            string effText = materials.EffectiveNoteText(note);
            byte[] overrideRtf = materials.EffectiveNoteRtf(note);
            int effImgCount = materials.EffectiveNoteImageCount(note);
            bool hasOverride = materials.HasNoteOverride(note);
            bool pureImg = effImgCount > 0 && string.IsNullOrWhiteSpace(effText);

            Button thumbnail = null;
            if (effImgCount > 0)
            {
                var firstThumb = overrideRtf != null
                    ? WorkSummaryCollector.ExtractPreviewImagesFromRtf(overrideRtf, maxEdgePx: 120, maxCount: 1).FirstOrDefault()
                    : WorkSummaryCollector.ExtractNotePreviewImages(note.FilePath, maxEdgePx: 120, maxCount: 1).FirstOrDefault();
                if (firstThumb != null)
                {
                    var thumbGrid = new Grid();
                    thumbGrid.Children.Add(new Image { Source = firstThumb, Stretch = Stretch.Uniform });
                    if (effImgCount > 1)
                    {
                        var morePill = new Border
                        {
                            CornerRadius = new CornerRadius(3),
                            BorderThickness = new Thickness(1),
                            Padding = new Thickness(2.5, 0, 2.5, 0),
                            Margin = new Thickness(0, 0, -4, -3),
                            HorizontalAlignment = HorizontalAlignment.Right,
                            VerticalAlignment = VerticalAlignment.Bottom,
                            Background = new SolidColorBrush(Color.FromArgb(228, 30, 34, 42)),
                            Child = new TextBlock
                            {
                                Text = $"+{effImgCount - 1}",
                                FontSize = 12,
                                FontWeight = FontWeights.Medium,
                                Foreground = Brushes.White,
                                LineHeight = 12,
                                LineStackingStrategy = LineStackingStrategy.BlockLineHeight
                            }
                        };
                        morePill.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsGroup);
                        thumbGrid.Children.Add(morePill);
                    }
                    var inlineThumbFrame = new Border
                    {
                        Height = 22,
                        MaxWidth = 42,
                        CornerRadius = new CornerRadius(3),
                        BorderThickness = new Thickness(1),
                        Padding = new Thickness(1),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = thumbGrid
                    };
                    inlineThumbFrame.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsInput);
                    inlineThumbFrame.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);
                    inlineThumbFrame.MouseEnter += (s, e) => inlineThumbFrame.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsAccent);
                    inlineThumbFrame.MouseLeave += (s, e) => inlineThumbFrame.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);
                    thumbnail = RawButton(inlineThumbFrame, () => OpenImageLightbox(note, 0));
                    thumbnail.ToolTip = effImgCount > 1 ? $"共 {effImgCount} 张图 · 点击查看" : "点击放大查看图片";
                    AutomationProperties.SetName(thumbnail, "预览图片");
                }
            }

            return MaterialRow(checkedNotes, note.Key, MaterialInfo(hasOverride, note.ShortDate), BuildNotePreview(note, overrideRtf, effText, pureImg),
                isFirst, isLast, "便签", () => OpenNoteEditor(note), thumbnail);
        }

        private MaterialEntry BuildTodoRow(SummarySourceTodo todo, string status, bool isFirst, bool isLast)
        {
            bool hasOverride = materials.HasTodoOverride(todo);
            string effText = materials.EffectiveTodoText(todo);
            var info = MaterialInfo(hasOverride, todo.DateForStatus(status), Badge(SummarySourceTodo.StatusLabel(status), status));
            return MaterialRow(checkedTodos, todo.Id, info, PlainMaterialPreview(effText), isFirst, isLast, "待办", () => OpenTodoEditor(todo));
        }

        private static StackPanel MaterialInfo(bool hasOverride, string date, Border status = null)
        {
            var right = new StackPanel { Orientation = Orientation.Horizontal };
            if (hasOverride)
            {
                var editedBadge = Badge("已改", "edited");
                editedBadge.Margin = new Thickness(0, 0, 6, 0);
                right.Children.Add(editedBadge);
            }
            if (!string.IsNullOrEmpty(date))
            {
                var dateLabel = Label(date, 12, false, DesktopCardTheme.SettingsMuted);
                if (status != null) dateLabel.Margin = new Thickness(0, 0, 6, 0);
                right.Children.Add(dateLabel);
            }
            if (status != null) right.Children.Add(status);
            return right;
        }

        private MaterialEntry MaterialRow<T>(HashSet<T> selection, T key, StackPanel info, TextBlock preview,
            bool first, bool last, string kind, Action edit, Button thumbnail = null)
        {
            var check = new CheckBox
            {
                Style = (Style)Resources["Settings.CheckBox"],
                Padding = new Thickness(12, 0, 2, 0),
                IsChecked = selection.Contains(key)
            };
            AutomationProperties.SetName(check, "选择" + kind);
            check.Checked += (s, e) => selection.Add(key);
            check.Unchecked += (s, e) => selection.Remove(key);
            check.Click += (s, e) => RefreshMaterialSelection();

            // Text, badges and whitespace pass clicks to the row button. Only the
            // checkbox and thumbnail are independent controls above it.
            var surface = new Border { CornerRadius = RowCornerRadius(first, last), Background = Brushes.Transparent };
            var open = RawButton(surface, edit);
            open.FocusVisualStyle = (Style)Resources["Settings.FormatFocus"];
            AutomationProperties.SetName(open, "查看和编辑" + kind);
            var row = new DockPanel { Margin = new Thickness(0, 0, 12, 0) };
            row.Children.Add(check);
            info.Margin = new Thickness(10, 0, 0, 0);
            info.IsHitTestVisible = false;
            DockPanel.SetDock(info, Dock.Right);
            row.Children.Add(info);
            if (thumbnail != null)
            {
                thumbnail.Margin = new Thickness(10, 0, 0, 0);
                DockPanel.SetDock(thumbnail, Dock.Right);
                row.Children.Add(thumbnail);
            }
            preview.TextWrapping = TextWrapping.NoWrap;
            preview.TextTrimming = TextTrimming.CharacterEllipsis;
            preview.IsHitTestVisible = false;
            row.Children.Add(preview);
            var container = new Grid { Height = MaterialEntry.RowHeight, Children = { open, row } };
            container.MouseEnter += (s, e) => surface.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsRowHover);
            container.MouseLeave += (s, e) => surface.Background = Brushes.Transparent;
            return new MaterialEntry(container, check, first);
        }

        private UIElement BuildResultContent()
        {
            var j = CurrentJob;
            if (j.Running)
            {
                var skel = new StackPanel { Margin = new Thickness(16, 18, 16, 18) };
                int[] widths = { 190, 0, 460, 390, 430, 0, 165, 0, 445, 330, 0, 180, 0, 410 };
                foreach (int w in widths)
                {
                    if (w == 0)
                    {
                        skel.Children.Add(new Border { Height = 6 });
                        continue;
                    }
                    var bar = new Border
                    {
                        Width = w,
                        Height = 10,
                        CornerRadius = new CornerRadius(5),
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Margin = new Thickness(0, 5, 0, 5)
                    };
                    bar.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsInput);
                    skel.Children.Add(bar);
                }
                return GroupCard(skel);
            }

            if (resultEditing)
            {
                var (frame, box) = InputBox(j.Result, "生成结果将展示在这里…", multiline: true, height: 220);
                frame.Padding = new Thickness(2);
                box.FontSize = 12.5;
                box.TextChanged += (s, e) =>
                {
                    j.Result = box.Text;
                    j.Dirty = true;
                    j.UserEdited = true;
                    RenderSidebarState();
                    RenderFooter();
                };
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(() =>
                {
                    box.Focus();
                    box.CaretIndex = box.Text.Length;
                }));
                return frame;
            }

            var readDoc = FormatSummaryDocument(j.Result);
            readDoc.Margin = new Thickness(0, 0, 0, 18);
            var readScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(18, 16, 18, 0),
                Content = readDoc
            };
            return GroupCard(AttachBottomFade(readScroll, DesktopCardTheme.SettingsGroup, height: 26, bottomRadius: new CornerRadius(0, 0, 9, 9)));
        }

        private UIElement BuildHistoryListContent()
        {
            historyListContainer = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
            PopulateHistoryList();
            return historyListContainer;
        }

        private CancellationTokenSource historySearch;
        private List<SavedWorkSummary> historyItems;
        private StackPanel historyRows;
        private int nextHistoryRow;

        private void CancelHistorySearch()
        {
            historySearch?.Cancel();
            historySearch = null;
        }

        private void ReleaseHistoryList()
        {
            CancelHistorySearch();
            historyItems = null;
            historyRows = historyListContainer = null;
            historySearchInput = null;
            nextHistoryRow = 0;
        }

        private async void PopulateHistoryList()
        {
            CancelHistorySearch();
            if (historyListContainer == null || page != "history" || closed) return;
            var records = session.Store.ListHistories();
            string query = (historyQuery ?? "").Trim();
            var limit = SummaryText.LimitMessage("搜索内容", SummaryText.Count(query), SummaryText.MaxSearch);
            if (limit != null)
            {
                RenderHistoryRows(Array.Empty<SavedWorkSummary>(), query, null, limit);
                return;
            }
            bool missingText = query.Length > 0 && records.Any(h => h.PreviewOnly);
            bool online = session.IsSignedIn && !session.LibraryOffline;
            RenderHistoryRows(records, query, null, missingText ? (online ? "正在搜索全文…" : "仅搜索已缓存的内容") : null);
            if (!missingText || !online) return;

            int revision = session.SourceRevision;
            using (var request = new CancellationTokenSource())
            {
                historySearch = request;
                try
                {
                    await Task.Delay(320, request.Token);
                    if (revision != session.SourceRevision || closed || page != "history") return;
                    var matches = await session.Client.SearchRecordsAsync(query, request.Token);
                    if (!request.IsCancellationRequested && revision == session.SourceRevision && !closed && page == "history")
                        RenderHistoryRows(records, query, matches, null);
                }
                catch (Exception)
                {
                    if (!request.IsCancellationRequested && revision == session.SourceRevision && !closed && page == "history")
                        RenderHistoryRows(records, query, null, "全文搜索暂不可用，仅显示本地匹配项");
                }
                finally { if (historySearch == request) historySearch = null; }
            }
        }

        private void RenderHistoryRows(IReadOnlyList<SavedWorkSummary> records, string q, HashSet<string> matches, string hint)
        {
            historyListContainer.Children.Clear();
            historyItems = null;
            historyRows = null;
            if (!string.IsNullOrEmpty(hint))
                historyListContainer.Children.Add(Label(hint, 12, false, DesktopCardTheme.SettingsMuted));

            if (session.IsSignedIn && session.LibraryOffline)
            {
                var offBanner = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 0, 8) };
                var dot = Dot(DesktopCardTheme.Caution, 5);
                dot.Margin = new Thickness(0, 0, 6, 0);
                offBanner.Children.Add(dot);
                offBanner.Children.Add(Label("离线只读 · 当前显示本地缓存，联网后可编辑或同步", 12, false, DesktopCardTheme.Caution));
                historyListContainer.Children.Add(offBanner);
            }

            var list = records
                .Where(h => (historyFilterDim == "all" || h.Dimension == historyFilterDim) &&
                            (q.Length == 0 || matches?.Contains(h.Id) == true ||
                             (h.Content != null && h.Content.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
                             (h.TemplateName != null && h.TemplateName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)))
                .ToList();

            if (list.Count == 0)
            {
                if (!string.IsNullOrEmpty(hint)) return;
                var emptyCard = new Border
                {
                    CornerRadius = new CornerRadius(10),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(20),
                    Child = Label("暂无匹配的历史总结记录", 12.5, false, DesktopCardTheme.SettingsMuted)
                };
                emptyCard.Child.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
                emptyCard.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);
                historyListContainer.Children.Add(emptyCard);
                return;
            }

            historyItems = list;
            historyRows = new StackPanel();
            nextHistoryRow = 0;
            AppendHistoryPage();
            historyListContainer.Children.Add(GroupCard(historyRows));
        }

        private static readonly System.Text.RegularExpressions.Regex HistoryHeadingRegex =
            new System.Text.RegularExpressions.Regex(@"【[^】]*】\s*", System.Text.RegularExpressions.RegexOptions.Compiled);
        private static readonly System.Text.RegularExpressions.Regex HistorySpaceRegex =
            new System.Text.RegularExpressions.Regex(@"\s+", System.Text.RegularExpressions.RegexOptions.Compiled);
        private TextBlock liveElapsedLabel;

        private static string FormatRunningStatus(DimensionDraftJob j, bool background)
        {
            string pTxt = j.Phase == "canceling" ? "正在确认取消"
                : j.Phase == "queued" ? "排队中"
                : j.Phase == "fallback" ? "已切换备用通道"
                : (background ? "后台生成中" : "生成中");
            return $"{pTxt} · {j.Seconds}s";
        }

        private void AppendHistoryPage()
        {
            var list = historyItems;
            var rows = historyRows;
            if (rows == null || list == null) return;
            int end = Math.Min(nextHistoryRow + 30, list.Count);
            while (nextHistoryRow < end)
            {
                int i = nextHistoryRow++;
                var item = list[i];
                DateTime s = DateTime.TryParse(item.StartDate, out var d1) ? d1 : DateTime.Today;
                DateTime e = DateTime.TryParse(item.EndDate, out var d2) ? d2 : s;

                var cardStack = new StackPanel();
                var top = new DockPanel();
                var savedTime = Label(item.SavedAtDisplay, 12, false, DesktopCardTheme.SettingsMuted);
                DockPanel.SetDock(savedTime, Dock.Right);
                top.Children.Add(savedTime);

                if (!string.IsNullOrEmpty(item.TemplateName))
                {
                    var tplLbl = Label(item.TemplateName, 12, false, DesktopCardTheme.SettingsMuted);
                    tplLbl.Margin = new Thickness(0, 0, 10, 0);
                    DockPanel.SetDock(tplLbl, Dock.Right);
                    top.Children.Add(tplLbl);
                }

                var leftTop = new StackPanel { Orientation = Orientation.Horizontal };
                var dimTag = Badge(SummaryDimensions.Label(item.Dimension), "dim");
                dimTag.Margin = new Thickness(0, 0, 8, 0);
                leftTop.Children.Add(dimTag);
                leftTop.Children.Add(Label(WorkSummaryRanges.FormatRangeLabel(s, e), 12.5, true));
                top.Children.Add(leftTop);
                cardStack.Children.Add(top);

                string rawContent = item.Content ?? "";
                string head = rawContent.Length > 600 ? rawContent.Substring(0, 600) : rawContent;
                string cleaned = HistoryHeadingRegex.Replace(head, "");
                string snippet = HistorySpaceRegex.Replace(cleaned, " ").Trim();
                if (snippet.Length == 0)
                    snippet = HistorySpaceRegex.Replace(head, " ").Trim();
                if (snippet.Length > 220) snippet = snippet.Substring(0, 220) + "…";
                var prev = new TextBlock
                {
                    Text = snippet,
                    FontSize = 12.5,
                    LineHeight = 19,
                    MaxHeight = 38,
                    Margin = new Thickness(0, 5, 0, 0),
                    TextWrapping = TextWrapping.Wrap,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                prev.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.SettingsMuted);
                cardStack.Children.Add(prev);

                var hCopy = item;
                var rowBtn = ChromeLessButton(cardStack, () => OpenHistoryDetail(hCopy), new Thickness(14, 11, 14, 11),
                    cornerRadius: RowCornerRadius(i == 0, i == list.Count - 1));
                AddRowWithDivider(rows, rowBtn, leftInset: 0);
            }
        }

        private int historyRequest;
        private async void OpenHistoryDetail(SavedWorkSummary item)
        {
            CancelHistorySearch();
            if (item == null) return;
            int request = ++historyRequest;
            if (item.PreviewOnly)
            {
                try
                {
                    int revision = session.SourceRevision;
                    item = await session.Client.GetRecordAsync(item.Id, System.Threading.CancellationToken.None);
                    if (closed || revision != session.SourceRevision || request != historyRequest || session.CurrentUserId != item.UserId) return;
                    session.Store.ApplyUpsertedRecord(item);
                }
                catch (Exception error)
                {
                    if (!closed && request == historyRequest) ShowToast(error.Message);
                    return;
                }
            }
            selectedHistoryId = item.Id;
            historyDirty = session.HistoryEdits.TryGetValue(item.Id, out string draft);
            historyEditContent = historyDirty ? draft : item.Content ?? "";
            page = "hdetail";
            RenderAll();
        }

        private UIElement BuildHistoryDetailContent()
        {
            var (frame, box) = InputBox(historyEditContent, "", multiline: true, height: 220);
            box.FontSize = 12.5;
            box.TextChanged += (s, e) =>
            {
                historyEditContent = box.Text;
                historyDirty = true;
                session.HistoryEdits[selectedHistoryId] = historyEditContent;
                RenderFooter();
            };
            return frame;
        }

        private void SaveHistoryDetail()
        {
            if (!CanSaveHistory() || SummaryText.Count(historyEditContent) > SummaryText.MaxRecord) return;
            _ = SaveHistoryDetailAsync(selectedHistoryId, historyEditContent);
        }

        private async System.Threading.Tasks.Task SaveHistoryDetailAsync(string id, string content)
        {
            cloudActionBusy = true;
            RenderFooter();
            try
            {
                var saved = await session.UpdateRecordContentAsync(id, content);
                if (saved == null) return;
                if (session.HistoryEdits.TryGetValue(id, out string latest) && latest == content)
                    session.HistoryEdits.Remove(id);
                if (selectedHistoryId != id || page != "hdetail") return;
                historyDirty = historyEditContent != content;
                ShowToast(historyDirty ? "已保存，后续修改尚未保存" : "已保存到云端");
            }
            catch (Exception error)
            {
                ShowToast(error.Message);
            }
            finally
            {
                cloudActionBusy = false;
                if (!closed) RenderFooter();
            }
        }

        private UIElement BuildTemplatesContent()
        {
            var list = session.Store.TemplatesForStage(templatePageDim);
            string defId = session.Store.GetDefaultTemplateId(templatePageDim);
            if (string.IsNullOrEmpty(selectedTemplateId) || list.All(t => t.Id != selectedTemplateId))
                selectedTemplateId = defId;
            var sel = list.FirstOrDefault(t => t.Id == selectedTemplateId) ?? list.First();
            bool isDef = sel.Id == defId;

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(196) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var leftRows = new StackPanel();
            foreach (var tpl in list)
            {
                var rDock = new DockPanel();
                if (tpl.Id == defId)
                {
                    var b = Badge("默认", "dim");
                    DockPanel.SetDock(b, Dock.Right);
                    rDock.Children.Add(b);
                }
                else if (!tpl.IsBuiltIn)
                {
                    var b = Badge("自定义", "edited");
                    DockPanel.SetDock(b, Dock.Right);
                    rDock.Children.Add(b);
                }
                rDock.Children.Add(new TextBlock
                {
                    Text = tpl.Name, TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                });
                var option = new RadioButton
                {
                    Style = (Style)Resources["Settings.Nav"], Content = rDock,
                    Height = 37, FontSize = 12.5, Padding = new Thickness(12, 0, 12, 0),
                    IsChecked = tpl.Id == sel.Id
                };
                AutomationProperties.SetName(option, tpl.Name);
                option.Checked += (s, e) =>
                {
                    selectedTemplateId = tpl.Id;
                    RenderContent();
                };
                AddRowWithDivider(leftRows, option, leftInset: 0);
            }

            var leftScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = leftRows
            };
            var leftCard = GroupCard(AttachBottomFade(leftScroll, DesktopCardTheme.SettingsGroup, height: 16, bottomRadius: new CornerRadius(0, 0, 9, 9)));
            leftCard.VerticalAlignment = VerticalAlignment.Top;
            grid.Children.Add(leftCard);

            // Right detail card (actions live in header row to avoid double stacked button bars)
            var detailDock = new DockPanel();
            var dHead = new Border
            {
                Padding = new Thickness(14, 9, 10, 9),
                BorderThickness = new Thickness(0, 0, 0, 1)
            };
            dHead.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);

            var dHeadDock = new DockPanel();
            var dHeadBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            if (sel.IsBuiltIn)
            {
                var copyBtn = ActionButton("复制", () =>
                {
                    var clone = sel.Clone();
                    clone.Id = null;
                    clone.IsBuiltIn = false;
                    clone.Name = sel.Name + " 副本";
                    editingTemplateDraft = clone;
                    page = "tedit";
                    RenderAll();
                }, small: true);
                copyBtn.ToolTip = "复制为自定义模板";
                copyBtn.Margin = new Thickness(0, 0, 6, 0);
                dHeadBtns.Children.Add(copyBtn);
            }
            else
            {
                var delBtn = ActionButton("删除", () =>
                {
                    if (cloudActionBusy) return;
                    _ = DeleteTemplateCloudAsync(sel.Id);
                }, kind: "danger", small: true, enabled: !cloudActionBusy);
                delBtn.Margin = new Thickness(0, 0, 6, 0);
                dHeadBtns.Children.Add(delBtn);

                var editBtn = ActionButton("编辑", () =>
                {
                    editingTemplateDraft = sel.Clone();
                    page = "tedit";
                    RenderAll();
                }, small: true);
                editBtn.Margin = new Thickness(0, 0, 6, 0);
                dHeadBtns.Children.Add(editBtn);
            }

            var setDefBtn = ActionButton(isDef ? "已是默认" : "设为默认", () =>
            {
                if (cloudActionBusy) return;
                _ = SetDefaultTemplateCloudAsync(sel.Dimension, sel.Id);
            }, kind: isDef ? "normal" : "primary", enabled: !isDef && !cloudActionBusy, small: true);
            dHeadBtns.Children.Add(setDefBtn);
            DockPanel.SetDock(dHeadBtns, Dock.Right);
            dHeadDock.Children.Add(dHeadBtns);

            var dHeadLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var dName = Label(sel.Name, 13.5, true);
            dName.TextTrimming = TextTrimming.CharacterEllipsis;
            dName.MaxWidth = 148;
            dHeadLeft.Children.Add(dName);
            var kindTag = Badge(sel.IsBuiltIn ? "内置" : "自定义", "neutral");
            kindTag.Margin = new Thickness(6, 0, 0, 0);
            dHeadLeft.Children.Add(kindTag);
            dHeadDock.Children.Add(dHeadLeft);

            dHead.Child = dHeadDock;
            DockPanel.SetDock(dHead, Dock.Top);
            detailDock.Children.Add(dHead);

            var detailBody = FormatPreview(sel.Sections);
            detailBody.Margin = new Thickness(0, 0, 0, 16);
            var detailScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(16, 13, 16, 0),
                Content = detailBody
            };
            detailDock.Children.Add(AttachBottomFade(detailScroll, DesktopCardTheme.SettingsGroup, height: 24, bottomRadius: new CornerRadius(0, 0, 9, 9)));

            var detailCard = GroupCard(detailDock);
            Grid.SetColumn(detailCard, 2);
            grid.Children.Add(detailCard);
            return grid;
        }

        private UIElement BuildTemplateEditContent()
        {
            var draft = editingTemplateDraft;
            var outer = new DockPanel();

            var topBar = new DockPanel { Margin = new Thickness(12, 7, 12, 7) };
            var typeArea = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 0, 0, 0) };
            var typeLbl = Label("类型", 12.5, false, DesktopCardTheme.SettingsMuted);
            typeLbl.Margin = new Thickness(0, 0, 8, 0);
            typeArea.Children.Add(typeLbl);
            typeArea.Children.Add(ChoiceTabs(
                SummaryDimensions.All.Select(d => (d, SummaryDimensions.Label(d))),
                draft.Dimension,
                val =>
                {
                    draft.Dimension = val;
                    RenderContent();
                }));
            DockPanel.SetDock(typeArea, Dock.Right);
            topBar.Children.Add(typeArea);

            var nameLbl = Label("名称", 12.5, false, DesktopCardTheme.SettingsMuted);
            nameLbl.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(nameLbl, Dock.Left);
            topBar.Children.Add(nameLbl);

            var (nameFrame, nameBox) = InputBox(draft.Name, "输入模板名称", multiline: false, height: 28);
            nameBox.TextChanged += (s, e) =>
            {
                draft.Name = nameBox.Text;
                RenderFooter();
            };
            topBar.Children.Add(nameFrame);

            var topCard = GroupCard(topBar);
            topCard.Margin = new Thickness(0, 0, 0, 10);
            DockPanel.SetDock(topCard, Dock.Top);
            outer.Children.Add(topCard);

            var cols = new Grid();
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.85, GridUnitType.Star) });

            // Left: visual module card editor
            var leftCol = new DockPanel();
            var leftHead = new DockPanel { Margin = new Thickness(2, 0, 2, 6), MinHeight = 22 };
            var addModBtn = LinkChip("+ 添加模块", () =>
            {
                draft.Sections.Add(new SummaryTemplateSection
                {
                    Heading = "",
                    Format = SummaryFormats.Bullet,
                    Tip = ""
                });
                RenderContent();
            });
            addModBtn.IsEnabled = draft.Sections.Count < SummaryText.MaxSections;
            if (!addModBtn.IsEnabled) addModBtn.Opacity = 0.5;
            DockPanel.SetDock(addModBtn, Dock.Right);
            leftHead.Children.Add(addModBtn);
            leftHead.Children.Add(Label($"模块结构（{draft.Sections.Count}）", 12.5, false, DesktopCardTheme.SettingsMuted));
            DockPanel.SetDock(leftHead, Dock.Top);
            leftCol.Children.Add(leftHead);

            var modCards = new StackPanel();
            for (int i = 0; i < draft.Sections.Count; i++)
            {
                int idx = i;
                var sec = draft.Sections[idx];
                var cardStack = new StackPanel { Margin = new Thickness(10, 9, 10, 9) };

                var row1 = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
                var idxBadge = new Border
                {
                    Width = 18, Height = 18, CornerRadius = new CornerRadius(5),
                    Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
                    Child = Label((idx + 1).ToString(CultureInfo.InvariantCulture), 11, true, DesktopCardTheme.SettingsMuted)
                };
                idxBadge.Child.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
                idxBadge.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsInput);
                DockPanel.SetDock(idxBadge, Dock.Left);
                row1.Children.Add(idxBadge);

                var acts = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 0, 0, 0) };
                acts.Children.Add(IconButton(IconUp, "上移", () =>
                {
                    if (idx <= 0) return;
                    var tmp = draft.Sections[idx - 1];
                    draft.Sections[idx - 1] = draft.Sections[idx];
                    draft.Sections[idx] = tmp;
                    RenderContent();
                    RenderFooter();
                }, enabled: idx > 0, boxSize: 21, iconSize: 12));
                acts.Children.Add(IconButton(IconDown, "下移", () =>
                {
                    if (idx >= draft.Sections.Count - 1) return;
                    var tmp = draft.Sections[idx + 1];
                    draft.Sections[idx + 1] = draft.Sections[idx];
                    draft.Sections[idx] = tmp;
                    RenderContent();
                    RenderFooter();
                }, enabled: idx < draft.Sections.Count - 1, boxSize: 21, iconSize: 12));
                acts.Children.Add(IconButton(IconClose, "删除模块", () =>
                {
                    if (draft.Sections.Count <= 1) return;
                    draft.Sections.RemoveAt(idx);
                    RenderContent();
                    RenderFooter();
                }, enabled: draft.Sections.Count > 1, boxSize: 21, iconSize: 12));
                DockPanel.SetDock(acts, Dock.Right);
                row1.Children.Add(acts);

                var fmtTray = ChoiceTabs(
                    SummaryFormats.All.Select(f => (f, SummaryFormats.Label(f))),
                    sec.Format,
                    pickedFmt =>
                    {
                        sec.Format = pickedFmt;
                        RenderContent();
                    },
                    compact: true);
                fmtTray.Margin = new Thickness(6, 0, 0, 0);
                DockPanel.SetDock(fmtTray, Dock.Right);
                row1.Children.Add(fmtTray);

                var (hFrame, hBox) = InputBox(sec.Heading, "模块名称，如：本周完成", multiline: false, height: 27);
                hBox.TextChanged += (s, e) =>
                {
                    sec.Heading = hBox.Text;
                    RefreshLiveTemplatePreview();
                };
                row1.Children.Add(hFrame);
                cardStack.Children.Add(row1);

                var (tipFrame, tipBox) = InputBox(sec.Tip, "写作要求（选填），如：列出完成事项与量化结果", multiline: false, height: 27);
                tipBox.TextChanged += (s, e) =>
                {
                    sec.Tip = tipBox.Text;
                    RefreshLiveTemplatePreview();
                };
                cardStack.Children.Add(tipFrame);

                var mCard = GroupCard(cardStack);
                mCard.Margin = new Thickness(0, 0, 0, 8);
                modCards.Children.Add(mCard);
            }

            var modScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = modCards
            };
            leftCol.Children.Add(AttachBottomFade(modScroll, DesktopCardTheme.SettingsSurface, height: 26));
            cols.Children.Add(leftCol);

            // Right: live format preview
            var rightCol = new DockPanel();
            var rightHead = new DockPanel { Margin = new Thickness(2, 0, 2, 6), MinHeight = 22 };
            rightHead.Children.Add(Label("输出格式预览", 12.5, false, DesktopCardTheme.SettingsMuted));
            DockPanel.SetDock(rightHead, Dock.Top);
            rightCol.Children.Add(rightHead);

            liveTemplatePreviewHost = new Border { Margin = new Thickness(0, 0, 0, 14), Child = FormatPreview(draft.Sections) };
            var previewScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(15, 13, 15, 0),
                Content = liveTemplatePreviewHost
            };
            rightCol.Children.Add(GroupCard(AttachBottomFade(previewScroll, DesktopCardTheme.SettingsGroup, height: 26, bottomRadius: new CornerRadius(0, 0, 9, 9))));
            Grid.SetColumn(rightCol, 2);
            cols.Children.Add(rightCol);

            outer.Children.Add(cols);
            return outer;
        }

        private void RefreshLiveTemplatePreview()
        {
            if (liveTemplatePreviewHost != null && editingTemplateDraft != null)
                liveTemplatePreviewHost.Child = FormatPreview(editingTemplateDraft.Sections);
            RenderFooter();
        }

        private void CommitTemplateEdit()
        {
            if (cloudActionBusy || editingTemplateDraft == null || SummaryText.TemplateLimit(editingTemplateDraft) != null) return;
            _ = CommitTemplateEditAsync(editingTemplateDraft);
        }

        private async System.Threading.Tasks.Task CommitTemplateEditAsync(SummaryTemplate draft)
        {
            cloudActionBusy = true;
            RenderFooter();
            try
            {
                var saved = await session.SaveCustomTemplateAsync(draft);
                if (saved != null)
                {
                    templatePageDim = saved.Dimension;
                    selectedTemplateId = saved.Id;
                    page = "templates";
                    ShowToast("模板已保存到云端");
                }
            }
            catch (Exception error)
            {
                ShowToast(error.Message);
            }
            finally
            {
                cloudActionBusy = false;
                if (!closed) RenderAll();
            }
        }

        private async System.Threading.Tasks.Task DeleteTemplateCloudAsync(string templateId)
        {
            cloudActionBusy = true;
            RenderContent();
            try
            {
                await session.DeleteCustomTemplateAsync(templateId);
                selectedTemplateId = null;
                ShowToast("已删除模板");
            }
            catch (Exception error)
            {
                ShowToast(error.Message);
            }
            finally
            {
                cloudActionBusy = false;
                if (!closed) RenderAll();
            }
        }

        private async System.Threading.Tasks.Task SetDefaultTemplateCloudAsync(string dim, string templateId)
        {
            cloudActionBusy = true;
            RenderContent();
            try
            {
                await session.SetDefaultTemplateAsync(dim, templateId);
                ShowToast("已设为默认模板");
            }
            catch (Exception error)
            {
                ShowToast(error.Message);
            }
            finally
            {
                cloudActionBusy = false;
                if (!closed) RenderAll();
            }
        }

        private async System.Threading.Tasks.Task DeleteHistoryCloudAsync(string recordId)
        {
            cloudActionBusy = true;
            RenderFooter();
            try
            {
                int revision = session.SourceRevision;
                await session.DeleteRecordAsync(recordId);
                if (revision != session.SourceRevision) return;
                session.HistoryEdits.Remove(recordId);
                foreach (var j in session.Jobs.Values)
                {
                    if (j.SavedId == recordId) j.SavedId = null;
                }
                page = "history";
                ShowToast("已删除");
            }
            catch (Exception error)
            {
                ShowToast(error.Message);
            }
            finally
            {
                cloudActionBusy = false;
                if (!closed) RenderAll();
            }
        }

        private Button BuildQuotaTriggerButton(SummaryQuotaResolution qt, bool isCustom)
        {
            if (qt.OverSpan) return null;
            string poolName = SummaryDimensions.Label(qt.CostPool);
            string pre = isCustom ? $"{qt.SpanDays}天·{poolName} · " : "";
            string text;
            string colorKey = DesktopCardTheme.SettingsMuted;
            bool showWarnDot = false;

            if (qt.PeriodicAvailable > 0)
            {
                string bTxt = qt.BonusAvailable > 0 ? $" · 赠 {qt.BonusAvailable}" : "";
                text = $"{pre}余 1{bTxt}";
            }
            else if (qt.BonusAvailable > 0)
            {
                colorKey = DesktopCardTheme.SettingsAccent;
                text = $"{pre}赠送 {qt.BonusAvailable}";
            }
            else
            {
                colorKey = DesktopCardTheme.Caution;
                showWarnDot = true;
                text = $"{pre}{qt.ShortResetDate} 恢复";
            }

            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (showWarnDot)
            {
                var dot = Dot(DesktopCardTheme.Caution, 6);
                dot.Margin = new Thickness(0, 0, 5, 0);
                row.Children.Add(dot);
            }
            row.Children.Add(Label(text, 12, false, colorKey));
            var info = Vector(IconInfo, 13, colorKey, 1.75);
            info.Margin = new Thickness(5, 0, 0, 0);
            info.Opacity = 0.85;
            row.Children.Add(info);

            var border = new Border
            {
                Height = 26,
                Padding = new Thickness(8, 0, 8, 0),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Child = row
            };
            if (quotaPopupOpen)
            {
                border.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsHover);
                border.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);
            }
            else
            {
                border.Background = Brushes.Transparent;
                border.BorderBrush = Brushes.Transparent;
            }

            var btn = RawButton(border, () =>
            {
                quotaPopupOpen = !quotaPopupOpen;
                if (quotaPopupOpen)
                {
                    templateMenuOpen = false;
                    templatePopover.Visibility = Visibility.Collapsed;
                }
                RenderHeader();
                RenderFooter();
                RenderQuotaPopover();
            });
            btn.ToolTip = "查看生成额度与重置规则";
            btn.MouseEnter += (s, e) =>
            {
                border.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsHover);
                border.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);
            };
            btn.MouseLeave += (s, e) =>
            {
                if (!quotaPopupOpen)
                {
                    border.Background = Brushes.Transparent;
                    border.BorderBrush = Brushes.Transparent;
                }
            };
            return btn;
        }

        private void AddExportAndCopy(string dim, string startIso, string endIso, Func<string> getContent)
        {
            var export = ActionButton("导出", () => ExportMarkdownFile(dim, startIso, endIso, getContent()));
            export.Margin = new Thickness(0, 0, 7, 0);
            footerRight.Children.Add(export);

            var copy = ActionButton("复制", () =>
            {
                try { Clipboard.SetText(getContent() ?? ""); ShowToast("已复制到剪贴板"); }
                catch (Exception error) { Program.LogError(error); ShowToast("剪贴板暂时不可用"); }
            });
            copy.Margin = new Thickness(0, 0, 7, 0);
            footerRight.Children.Add(copy);
        }

        private void RenderFooter()
        {
            liveElapsedLabel = null;
            footerLeft.Children.Clear();
            footerRight.Children.Clear();

            bool hideFooter = page == "history";
            if (footerBorder != null)
                footerBorder.Visibility = hideFooter ? Visibility.Collapsed : Visibility.Visible;
            if (contentScrollFade != null)
                contentScrollFade.CornerRadius = hideFooter ? new CornerRadius(0, 0, WindowFrame.NoteRadius, 0) : new CornerRadius(0);
            if (hideFooter) return;

            if (page == "gen")
            {
                var (start, end) = CurrentRange();
                string startIso = WorkSummaryRanges.FormatIso(start), endIso = WorkSummaryRanges.FormatIso(end);
                var (selNotes, selTodos, chars) = SelectionMetrics();
                var j = CurrentJob;
                var qt = WorkSummaryRanges.ResolveQuota(dimension, start, end, session.Quota);
                bool hasSup = !string.IsNullOrWhiteSpace(materials.Supplement);
                string genLabel = dimension == SummaryDimensions.Custom ? "生成总结" : "生成" + SummaryDimensions.Label(dimension);

                var supplement = LinkChip(supplementOpen ? "收起补充" : hasSup ? "已补充" : "+ 补充",
                    ToggleSupplement, !supplementOpen && hasSup ? "accent" : "subtle");
                supplement.Margin = new Thickness(0, 0, 8, 0);
                footerLeft.Children.Add(supplement);

                if (!session.IsSignedIn)
                {
                    var dot = Dot(DesktopCardTheme.Caution);
                    dot.Margin = new Thickness(0, 0, 6, 0);
                    footerLeft.Children.Add(dot);
                    footerLeft.Children.Add(Label(session.IsIncognito ? "无痕模式下不可联网生成总结" : "需登录云账号后生成总结", 12, false, DesktopCardTheme.Caution));

                    if (!session.IsIncognito)
                        footerRight.Children.Add(ActionButton("去登录", () => session.ShowAccount?.Invoke(), kind: "primary"));
                    else
                        footerRight.Children.Add(ActionButton(genLabel, null, kind: "primary", enabled: false));
                }
                else if (j.Running)
                {
                    var sp = Spinner(12);
                    sp.Margin = new Thickness(0, 0, 6, 0);
                    footerLeft.Children.Add(sp);
                    liveElapsedLabel = Label(FormatRunningStatus(j, background: true), 11, false, DesktopCardTheme.SettingsMuted);
                    footerLeft.Children.Add(liveElapsedLabel);

                    var cancelBtn = ActionButton("取消生成", () => session.CancelGeneration(dimension));
                    cancelBtn.Margin = new Thickness(0, 0, 7, 0);
                    footerRight.Children.Add(cancelBtn);
                    footerRight.Children.Add(ActionButton("查看进度", () => { page = "result"; RenderAll(); }, kind: "primary"));
                }
                else if (j.Pending != null)
                {
                    footerLeft.Children.Add(Label("上次生成结果待确认", 12, false, DesktopCardTheme.Caution));
                    footerRight.Children.Add(ActionButton("继续查询", () => session.ResumeGeneration(dimension), kind: "primary"));
                }
                else if (!session.QuotaReady || !session.GenerationAvailable)
                {
                    footerLeft.Children.Add(Label(session.QuotaReady ? "生成服务暂未开放" : "正在确认生成服务", 12, false, DesktopCardTheme.SettingsMuted));
                    footerRight.Children.Add(ActionButton("刷新", () => _ = session.RefreshQuotaAsync()));
                }
                else if (MaterialLimit(selNotes, selTodos) is string reason)
                {
                    footerLeft.Children.Add(Label(reason, 12, false, DesktopCardTheme.Caution));
                    footerRight.Children.Add(ActionButton(genLabel, null, kind: "primary", enabled: false));
                }
                else if (qt.OverSpan)
                {
                    var dot = Dot(DesktopCardTheme.Caution);
                    dot.Margin = new Thickness(0, 0, 6, 0);
                    footerLeft.Children.Add(dot);
                    footerLeft.Children.Add(Label($"已选跨度 {qt.SpanDays} 天，自定义单次最多支持 {SummaryDimensions.MaxCustomSpanDays} 天", 12, false, DesktopCardTheme.Caution));
                    footerRight.Children.Add(ActionButton(genLabel, null, kind: "primary", enabled: false));
                }
                else if (chars > SummaryText.MaxMaterials)
                {
                    var dot = Dot(DesktopCardTheme.Caution);
                    dot.Margin = new Thickness(0, 0, 6, 0);
                    footerLeft.Children.Add(dot);
                    footerLeft.Children.Add(Label(SummaryText.LimitMessage("素材", chars, SummaryText.MaxMaterials), 12, false, DesktopCardTheme.Caution));
                    footerRight.Children.Add(ActionButton(genLabel, null, kind: "primary", enabled: false));
                }
                else
                {
                    if (chars > 15000)
                    {
                        AddFooterSep(footerLeft);
                        footerLeft.Children.Add(Label($"已选 {chars:N0} 字", 12, false, DesktopCardTheme.Caution));
                    }

                    bool hasMatchingDraft = !string.IsNullOrEmpty(j.Result);
                    var qBtn = BuildQuotaTriggerButton(qt, dimension == SummaryDimensions.Custom);
                    if (qBtn != null)
                    {
                        qBtn.Margin = new Thickness(0, 0, 6, 0);
                        footerRight.Children.Add(qBtn);
                    }

                    if (hasMatchingDraft && j.Dirty)
                    {
                        var draftBtn = ActionButton("查看草稿", () =>
                        {
                            ClosePopovers();
                            resultEditing = false;
                            page = "result";
                            RenderAll();
                        });
                        draftBtn.Margin = new Thickness(0, 0, 7, 0);
                        footerRight.Children.Add(draftBtn);
                    }
                    var generate = ActionButton(qt.CanGenerate ? genLabel : "次数已用完", LaunchGeneration, kind: "primary", enabled: CanTriggerGeneration());
                    if (generate.IsEnabled) generate.ToolTip = "所选素材和补充说明将发送至云端 AI";
                    footerRight.Children.Add(generate);
                }
            }
            else if (page == "result")
            {
                var j = CurrentJob;
                if (j.Running)
                {
                    var sp = Spinner(12);
                    sp.Margin = new Thickness(0, 0, 6, 0);
                    footerLeft.Children.Add(sp);
                    liveElapsedLabel = Label(FormatRunningStatus(j, background: false), 11, false, DesktopCardTheme.SettingsMuted);
                    footerLeft.Children.Add(liveElapsedLabel);
                    footerRight.Children.Add(ActionButton("取消生成", () =>
                    {
                        session.CancelGeneration(dimension);
                        page = "gen";
                        RenderAll();
                    }));
                }
                else
                {
                    bool saved = !string.IsNullOrEmpty(j.SavedId) && !j.Dirty;
                    int chars = SummaryText.Count(j.Result);
                    if (!ShowRecordLimit(chars))
                    {
                        var dot = Dot(saved ? DesktopCardTheme.SettingsOk : DesktopCardTheme.Caution);
                        dot.Margin = new Thickness(0, 0, 6, 0);
                        footerLeft.Children.Add(dot);
                        footerLeft.Children.Add(Label(saved ? "已保存" : (j.UserEdited ? "未保存（已编辑）" : "未保存"), 12, false, DesktopCardTheme.SettingsMuted));
                        AddFooterSep(footerLeft);
                        footerLeft.Children.Add(Label($"{chars:N0} 字", 12, false, DesktopCardTheme.SettingsMuted));
                    }

                    AddExportAndCopy(dimension, j.StartIso, j.EndIso, () => j.Result);
                    footerRight.Children.Add(ActionButton("保存", SaveCurrentResult, kind: "primary", enabled: CanSaveResult(j, chars)));
                }
            }
            else if (page == "hdetail")
            {
                var item = session.Store.ListHistories(session.CurrentUserId).FirstOrDefault(h => h.Id == selectedHistoryId);
                if (item != null)
                {
                    bool overLimit = ShowRecordLimit(SummaryText.Count(historyEditContent));
                    if (!overLimit)
                        footerLeft.Children.Add(Label("保存于 " + item.SavedAtDisplay, 12, false, DesktopCardTheme.SettingsMuted));
                    var delBtn = ActionButton("删除", () =>
                    {
                        if (cloudActionBusy || !DesktopDialog.Confirm(this, "删除这份总结？", "删除后无法恢复，原便签和待办不会受到影响。", "删除", destructive: true)) return;
                        if (page == "hdetail" && selectedHistoryId == item.Id) _ = DeleteHistoryCloudAsync(item.Id);
                    }, kind: "danger", enabled: !cloudActionBusy);
                    delBtn.Margin = new Thickness(0, 0, 7, 0);
                    footerRight.Children.Add(delBtn);

                    AddExportAndCopy(item.Dimension, item.StartDate, item.EndDate, () => historyEditContent);
                    footerRight.Children.Add(ActionButton("保存", SaveHistoryDetail, kind: "primary", enabled: !overLimit && CanSaveHistory()));
                }
            }
            else if (page == "templates")
            {
                int count = session.Store.TemplatesForStage(templatePageDim).Count;
                footerLeft.Children.Add(Label($"{count} 个模板", 12, false, DesktopCardTheme.SettingsMuted));
                footerRight.Children.Add(ActionButton("新建模板", () =>
                {
                    editingTemplateDraft = new SummaryTemplate
                    {
                        Id = null,
                        Dimension = templatePageDim,
                        Name = "",
                        IsBuiltIn = false,
                        Sections = new List<SummaryTemplateSection>
                        {
                            new SummaryTemplateSection { Heading = "核心完成", Format = SummaryFormats.Numbered, Tip = "列出本周期完成事项与结果" },
                            new SummaryTemplateSection { Heading = "待跟进", Format = SummaryFormats.Bullet, Tip = "进行中事项与风险" },
                            new SummaryTemplateSection { Heading = "下步计划", Format = SummaryFormats.Numbered, Tip = "下一阶段安排" }
                        }
                    };
                    page = "tedit";
                    RenderAll();
                }, kind: "primary", leadingIcon: IconPlus));
            }
            else if (page == "tedit")
            {
                var limit = SummaryText.TemplateLimit(editingTemplateDraft);
                if (limit != null) footerLeft.Children.Add(Label(limit, 12, false, DesktopCardTheme.Caution));
                var cancel = ActionButton("取消", NavigateBack);
                cancel.Margin = new Thickness(0, 0, 7, 0);
                footerRight.Children.Add(cancel);
                footerRight.Children.Add(ActionButton("保存", CommitTemplateEdit, kind: "primary", enabled: !cloudActionBusy && limit == null));
            }
        }

        private static void AddFooterSep(Panel host)
        {
            var sep = Label("·", 12, false, DesktopCardTheme.SettingsMuted);
            sep.Margin = new Thickness(5, 0, 3, 0);
            sep.Opacity = 0.6;
            host.Children.Add(sep);
        }

        private bool ShowRecordLimit(int chars)
        {
            var reason = SummaryText.LimitMessage("正文", chars, SummaryText.MaxRecord);
            if (reason == null) return false;
            footerLeft.Children.Add(Label(reason, 12, false, DesktopCardTheme.Caution));
            return true;
        }

        private bool CanSaveHistory() => historyDirty && !cloudActionBusy && !string.IsNullOrEmpty(selectedHistoryId)
            && !string.IsNullOrWhiteSpace(historyEditContent);

        private bool CanSaveResult(DimensionDraftJob job, int chars) =>
            chars <= SummaryText.MaxRecord && !job.Running && !cloudActionBusy && !string.IsNullOrWhiteSpace(job.Result)
            && (string.IsNullOrEmpty(job.SavedId) || job.Dirty);

        private void SaveCurrentResult()
        {
            var j = CurrentJob;
            if (!CanSaveResult(j, SummaryText.Count(j.Result))) return;
            string tplName = !string.IsNullOrEmpty(j.TemplateName) ? j.TemplateName : session.GetActiveTemplate(dimension).Name;
            _ = SaveCurrentResultAsync(j, j.SavedId, dimension, tplName, j.StartIso, j.EndIso, j.Result);
        }

        private async System.Threading.Tasks.Task SaveCurrentResultAsync(
            DimensionDraftJob j, string existingId, string dim, string tplName, string startIso, string endIso, string content)
        {
            cloudActionBusy = true;
            RenderFooter();
            try
            {
                var saved = await session.SaveRecordAsync(existingId, dim, tplName, startIso, endIso, content);
                if (saved != null)
                {
                    if (!ReferenceEquals(session.Jobs[dim], j)) return;
                    SummaryTicket.Clear(j.ResultTicket);
                    j.ResultTicket = null;
                    j.SavedId = saved.Id;
                    j.Dirty = j.Result != content;
                    j.UserEdited = j.Dirty;
                    ShowToast(j.Dirty ? "已保存，后续修改尚未保存" : "已保存到云端");
                }
            }
            catch (Exception error)
            {
                ShowToast(error.Message);
            }
            finally
            {
                cloudActionBusy = false;
                if (!closed)
                {
                    RenderSidebarState();
                    RenderFooter();
                }
            }
        }
    }
}
