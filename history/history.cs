using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using KimNotes.utils;

namespace KimNotes
{
    public partial class history : AppWindow
    {
        private Color formBackColor = Color.White;
        private NoteTheme palette;
        private DesktopPalette desktopPalette;
        private ScrollIndicator indicator;
        private double wheelRemainder;
        private readonly Dictionary<string, HistoryCardMeta> byName =
            new Dictionary<string, HistoryCardMeta>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<HistoryCardMeta> realized = new HashSet<HistoryCardMeta>();
        private readonly List<HistoryCardMeta> filtered = new List<HistoryCardMeta>();
        private Panel chromeBar;
        private SearchBox searchBox;
        private Panel incognitoBanner;
        private Label emptyStatusLabel;
        private NoteVersionsView versionsView;
        private string selectedFileName;

        private string folderPath = InitConfig.GetConfigValue("notesPath") ?? "";

        private const int CARD_GAP = 4;

        private readonly List<HistoryCardMeta> allCards = new List<HistoryCardMeta>();
        private readonly Timer searchDebounceTimer = new Timer();
        private readonly Timer refreshTimer = new Timer { Interval = 250 };
        private readonly Timer hoverTipTimer = new Timer { Interval = 400 };
        private RecordedTimeTip timeTip;
        private HistoryCardMeta pendingTipCard;
        private int scrollOffset;
        private int contentHeight;
        private string currentKeyword = "";
        private bool resourcesReleased;
        private readonly ToolTip actionTips = new ToolTip { AutoPopDelay = 15000 };
        private System.Threading.CancellationTokenSource indexingCancel;
        private int indexGeneration;
        private NoteIndex activeIndex;
        private bool previewLoading;
        private bool refreshAfterIndexing;
        private bool versionsActive;

        private Font fTitle, fDate, fPreview, fStatus;

        protected override int CornerRadius => 8;

        private sealed class HistoryFile
        {
            public string Path, Name, MetadataStamp;
            public DateTime Created, Modified;
            public long Length;
            public NoteIndex.Entry Preview;
            public NoteTheme Theme;
        }

        private sealed class HistoryCardMeta
        {
            public HistoryCard Card { get; set; }
            public string FileName { get; set; }
            public string SearchText { get; set; }
            public string DisplayTitle { get; set; }
            public string SummaryText { get; set; }
            public List<string> WrappedLines { get; } = new List<string>();
            public int MeasuredWidth { get; set; } = -1;
            public int CardHeight { get; set; }
            public int RowTop;
            public bool IsFilteredIn { get; set; }
            public NoteTheme Theme { get; set; }
            public HistoryFile File { get; set; }
        }

        private sealed class CardMoreButton : ToolIconButton
        {
            private NoteTheme cardTheme;
            private Color solidSurface;
            private bool hoveredOrSelected;

            internal void SetCardSurface(NoteTheme theme, Color fill, bool activeSurface)
            {
                cardTheme = theme;
                solidSurface = fill;
                hoveredOrSelected = activeSurface;
                Theme = theme;
                BackColor = theme.IsArtwork ? theme.EffectiveCardBase : fill;
                Invalidate();
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                if (cardTheme != null && cardTheme.IsArtwork && Parent != null && Parent.Width > 8 && Parent.Height > 8)
                {
                    var save = e.Graphics.Save();
                    e.Graphics.TranslateTransform(-Left, -Top);
                    ThemeArt.DrawArtwork(e.Graphics, new Rectangle(0, 0, Parent.Width, Parent.Height), cardTheme, hoveredOrSelected);
                    e.Graphics.Restore(save);
                    return;
                }
                e.Graphics.Clear(solidSurface.IsEmpty ? (Parent?.BackColor ?? Color.White) : solidSurface);
            }
        }

        private sealed class HistoryCard : Panel
        {
            private readonly history owner;
            private readonly HistoryCardMeta meta;
            private readonly CardMoreButton moreButton;
            private bool hovered, selected;
            private NoteTheme theme;

            internal CardMoreButton MoreButton => moreButton;

            internal HistoryCard(history owner, HistoryCardMeta meta)
            {
                this.owner = owner;
                this.meta = meta;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                    ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                DoubleBuffered = true;
                Cursor = Cursors.Default;
                Margin = Padding.Empty;
                Padding = Padding.Empty;

                moreButton = new CardMoreButton
                {
                    IconId = "more",
                    IconSize = 15,
                    AccessibleName = "更多操作",
                    Visible = false,
                    TabStop = false
                };
                moreButton.MouseEnter += (s, e) => SetHovered(true);
                moreButton.MouseLeave += (s, e) =>
                {
                    if (!IsHandleCreated || IsDisposed) return;
                    SetHovered(ClientRectangle.Contains(PointToClient(Cursor.Position)));
                };
                moreButton.MouseWheel += owner.GlobalMouseWheel;
                moreButton.Click += (s, e) =>
                {
                    owner.HideTimeTip();
                    owner.SelectCard(this, meta.FileName);
                    ContextMenuStrip?.Show(moreButton, new Point(0, moreButton.Height + owner.Dpi(2)));
                };
                Controls.Add(moreButton);
            }

            public void ApplyTheme(NoteTheme value)
            {
                theme = NoteTheme.Resolve((value ?? owner.palette).Id);
                SyncMoreSurface();
                Invalidate();
            }

            public void SetHovered(bool value)
            {
                if (hovered == value) return;
                hovered = value;
                SyncMoreVisibility();
                SyncMoreSurface();
                Invalidate();
            }

            public void SetSelected(bool value)
            {
                if (selected == value) return;
                selected = value;
                SyncMoreVisibility();
                SyncMoreSurface();
                Invalidate();
            }

            private void SyncMoreVisibility()
            {
                bool show = hovered || selected;
                if (moreButton.Visible != show) moreButton.Visible = show;
            }

            private Color CardFillColor()
            {
                var resolved = theme ?? owner.palette;
                if (!selected && !hovered) return resolved.EffectiveCardBase;
                return DesktopPalette.Mix(resolved.EffectiveCardBase, resolved.EffectiveCardIcon, selected ? 0.14f : 0.08f);
            }

            private void SyncMoreSurface()
            {
                var resolved = theme ?? owner.palette;
                moreButton.SetCardSurface(resolved, CardFillColor(), selected || hovered);
            }

            protected override void OnLayout(LayoutEventArgs levent)
            {
                base.OnLayout(levent);
                int padRight = owner.Dpi(11);
                int padTop = owner.Dpi(8);
                int btnW = owner.Dpi(22);
                int btnH = owner.Dpi(18);
                int y = padTop + Math.Max(0, (owner.fTitle.Height - btnH) / 2);
                moreButton.IconScaleOverride = DeviceDpi / 96f;
                moreButton.SetBounds(Math.Max(0, Width - padRight - btnW), y, btnW, btnH);
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(owner.formBackColor);
                var resolved = theme ?? owner.palette;
                if (resolved == null || Width < 6 || Height < 6) return;

                var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
                int radius = Math.Min(owner.Dpi(6), Math.Min(bounds.Width, bounds.Height) / 2);
                g.SmoothingMode = SmoothingMode.AntiAlias;

                using (var path = ToolIconButton.RoundedPath(bounds, radius))
                {
                    if (resolved.IsArtwork)
                    {
                        var save = g.Save();
                        g.SetClip(path, CombineMode.Intersect);
                        ThemeArt.DrawArtwork(g, bounds, resolved, selected || hovered);
                        g.Restore(save);
                        if (selected)
                        {
                            using (var selPen = new Pen(Color.FromArgb(140, resolved.EffectiveCardAccent), 1.4f))
                                g.DrawPath(selPen, path);
                        }
                    }
                    else
                    {
                        using (var fill = new SolidBrush(CardFillColor()))
                            g.FillPath(fill, path);
                        if (selected)
                        {
                            using (var selPen = new Pen(Color.FromArgb(130, resolved.EffectiveCardAccent), 1.2f))
                                g.DrawPath(selPen, path);
                        }
                    }
                }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                var resolved = theme ?? owner.palette;
                if (resolved == null || Width < 20 || Height < 12) return;

                int padLeft = owner.Dpi(14);
                int padTop = owner.Dpi(8);
                int padRight = owner.Dpi(11);
                int titleH = owner.fTitle.Height;

                string dateText = meta.File.Modified.Year == DateTime.Today.Year
                    ? meta.File.Modified.ToString("MM-dd", CultureInfo.InvariantCulture)
                    : meta.File.Modified.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

                int rightReserve = (hovered || selected)
                    ? owner.Dpi(22) + owner.Dpi(6)
                    : TextRenderer.MeasureText(g, dateText, owner.fDate, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width + owner.Dpi(8);

                int titleW = Math.Max(20, Width - padLeft - padRight - rightReserve);
                var titleRect = new Rectangle(padLeft, padTop, titleW, titleH);

                Color titleInk = resolved.EffectiveCardText;
                Color summaryInk = DesktopPalette.Mix(resolved.EffectiveCardBase, resolved.EffectiveCardText, resolved.Dark ? 0.72f : 0.76f);
                Color matchInk = resolved.Dark ? resolved.EffectiveCardAccent : resolved.ActiveIcon;

                owner.DrawHighlightedLine(g, meta.DisplayTitle ?? "", owner.fTitle, titleRect, titleInk, matchInk, owner.currentKeyword, ellipsis: true);

                if (!hovered && !selected)
                {
                    int dateW = Math.Max(10, rightReserve - owner.Dpi(6));
                    var dateRect = new Rectangle(Width - padRight - dateW, padTop + Math.Max(0, (titleH - owner.fDate.Height) / 2), dateW, owner.fDate.Height);
                    TextRenderer.DrawText(g, dateText, owner.fDate, dateRect, resolved.Muted,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                }

                if (meta.WrappedLines.Count > 0)
                {
                    int lineH = owner.PreviewLineHeight();
                    int y = padTop + titleH + owner.Dpi(3);
                    int previewW = Math.Max(20, Width - padLeft - padRight);
                    for (int i = 0; i < meta.WrappedLines.Count && i < 3; i++)
                    {
                        var lineRect = new Rectangle(padLeft, y + i * lineH, previewW, lineH);
                        owner.DrawHighlightedLine(g, meta.WrappedLines[i], owner.fPreview, lineRect, summaryInk, matchInk, owner.currentKeyword, ellipsis: i == 2);
                    }
                }
            }
        }

        protected override CreateParams CreateParams => FormChrome.WithShadow(base.CreateParams);

        public history(string path)
        {
            folderPath = path;
            InitializeComponent();

            fTitle = new Font("Microsoft YaHei UI", 9.75f, FontStyle.Bold);
            fDate = new Font("Microsoft YaHei UI", 8.25f, FontStyle.Regular);
            fPreview = new Font("Microsoft YaHei UI", 9f, FontStyle.Regular);
            fStatus = new Font("Microsoft YaHei UI", 9f, FontStyle.Regular);

            palette = NoteTheme.Current();
            desktopPalette = DesktopPalette.For(palette);
            formBackColor = desktopPalette.Surface;
            BackColor = formBackColor;
            Padding = new Padding(Dpi(5));

            chromeBar = FormChrome.ApplyStandardHeader(this, "便签列表", palette,
                showIcon: false, logicalHeight: FormChrome.HeaderHeight, drawBottomRule: false);

            var wa = Screen.PrimaryScreen.WorkingArea;
            MinimumSize = new Size(Dpi(CompactLayout.CatalogMinWidth), Dpi(CompactLayout.CatalogMinHeight));
            ClientSize = new Size(Dpi(CompactLayout.CatalogWidth), Dpi(CompactLayout.CatalogHeight));
            CenterOnWorkArea(wa);

            searchDebounceTimer.Interval = 120;
            searchDebounceTimer.Tick += (s, e) =>
            {
                searchDebounceTimer.Stop();
                ApplySearchFilter();
            };

            hoverTipTimer.Tick += (s, e) =>
            {
                hoverTipTimer.Stop();
                if (resourcesReleased || IsDisposed || versionsActive || pendingTipCard == null) return;
                var card = pendingTipCard.Card;
                if (card == null || card.IsDisposed || !card.Visible) return;
                if (!card.ClientRectangle.Contains(card.PointToClient(Cursor.Position))) return;
                if (timeTip == null || timeTip.IsDisposed) timeTip = new RecordedTimeTip();
                timeTip.ShowTip(this, Cursor.Position, pendingTipCard.Theme,
                    ("创建时间", pendingTipCard.File.Created),
                    ("修改时间", pendingTipCard.File.Modified));
            };

            MouseWheel += GlobalMouseWheel;
            panel1.MouseWheel += GlobalMouseWheel;

            refreshTimer.Tick += (s, e) => { refreshTimer.Stop(); RefreshCardList(); };
            Storage.NotesChanged += QueueRefresh;
            Activated += (s, e) => QueueRefresh();
            Deactivate += (s, e) => HideTimeTip();
            FormClosed += (s, e) => ReleaseResources();
        }

        private void CenterOnWorkArea(Rectangle wa)
        {
            StartPosition = FormStartPosition.Manual;
            int x = wa.Left + Math.Max(0, (wa.Width - Width) / 2);
            int y = wa.Top + Math.Max(0, (wa.Height - Height) / 2);
            Location = new Point(x, y);
        }

        internal void ApplyTheme(NoteTheme next)
        {
            if (IsDisposed || resourcesReleased) return;
            palette = NoteTheme.Resolve((next ?? NoteTheme.Current()).Id);
            desktopPalette = DesktopPalette.For(palette);
            formBackColor = desktopPalette.Surface;
            BackColor = formBackColor;

            FormChrome.ApplyHeaderTheme(chromeBar, palette);
            searchBox?.UseWpfTheme(palette);
            if (incognitoBanner != null) incognitoBanner.Invalidate();
            if (emptyStatusLabel != null)
            {
                emptyStatusLabel.BackColor = formBackColor;
                emptyStatusLabel.ForeColor = desktopPalette.SettingsMuted;
            }
            if (panel1 != null) panel1.BackColor = formBackColor;
            versionsView?.ApplyTheme(palette);
            foreach (var item in realized) item.Card?.ApplyTheme(item.Theme);
            indicator?.Sync(contentHeight, panel1 != null ? panel1.ClientSize.Height : 0, -scrollOffset, palette, formBackColor);
            Invalidate(true);
        }

        private void ReleaseResources()
        {
            if (resourcesReleased) return;
            resourcesReleased = true;
            Storage.NotesChanged -= QueueRefresh;
            indexingCancel?.Cancel();
            indexingCancel?.Dispose();
            indexingCancel = null;
            indexGeneration++;
            activeIndex = null;
            hoverTipTimer.Stop();
            hoverTipTimer.Dispose();
            HideTimeTip();
            timeTip?.Dispose();
            timeTip = null;
            actionTips.Dispose();
            refreshTimer.Stop();
            searchDebounceTimer.Stop();
            refreshTimer.Dispose();
            searchDebounceTimer.Dispose();
            foreach (var font in new[] { fTitle, fDate, fPreview, fStatus }) font?.Dispose();
        }

        private void HideTimeTip()
        {
            hoverTipTimer.Stop();
            pendingTipCard = null;
            if (timeTip != null && !timeTip.IsDisposed && timeTip.Visible)
                timeTip.Hide();
        }

        private void QueueRefresh()
        {
            if (IsDisposed || !IsHandleCreated || resourcesReleased) return;
            if (InvokeRequired) { PostToUi(QueueRefresh); return; }
            refreshTimer.Stop();
            refreshTimer.Start();
        }

        private int Dpi(int value) => (int)Math.Round(value * (IsHandleCreated ? DeviceDpi / 96f : UiDpi.Factor));
        private bool dpiRefreshQueued;
        private int historyLayoutDpi;

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            if (!IsHandleCreated || searchBox == null || dpiRefreshQueued) return;
            dpiRefreshQueued = true;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    dpiRefreshQueued = false;
                    if (IsDisposed || resourcesReleased) return;
                    int newDpi = DeviceDpi > 0 ? DeviceDpi : 96;
                    if (historyLayoutDpi > 0 && historyLayoutDpi != newDpi)
                        scrollOffset = (int)Math.Round(scrollOffset * (double)newDpi / historyLayoutDpi);
                    historyLayoutDpi = newDpi;
                    MinimumSize = new Size(Dpi(CompactLayout.CatalogMinWidth), Dpi(CompactLayout.CatalogMinHeight));
                    foreach (var item in allCards) item.MeasuredWidth = -1;
                    AdjustLayoutForDpi();
                }));
            }
            catch (InvalidOperationException) { dpiRefreshQueued = false; }
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == 0x84)
            {
                int lp = m.LParam.ToInt32();
                int x = unchecked((short)(lp & 0xFFFF));
                int y = unchecked((short)((lp >> 16) & 0xFFFF));
                int code = FormChrome.HitTest(this, PointToClient(new Point(x, y)), Math.Max(Padding.Left, 4));
                if (code != 0) m.Result = (IntPtr)code;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            FormChrome.DrawWindowEdge(e.Graphics, ClientSize, palette);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (versionsActive)
            {
                if (keyData == Keys.Escape)
                {
                    CloseVersions();
                    return true;
                }
                return base.ProcessCmdKey(ref msg, keyData);
            }

            if (keyData == Keys.Escape)
            {
                Close();
                return true;
            }

            if (keyData == Keys.Enter && selectedFileName != null)
            {
                OpenNote(selectedFileName);
                return true;
            }

            if ((keyData == Keys.Down || keyData == Keys.Up) && filtered.Count > 0 && !searchBox.Input.ContainsFocus)
            {
                int cur = filtered.FindIndex(c => string.Equals(c.FileName, selectedFileName, StringComparison.OrdinalIgnoreCase));
                int next = keyData == Keys.Down
                    ? (cur < 0 ? 0 : Math.Min(filtered.Count - 1, cur + 1))
                    : (cur <= 0 ? 0 : cur - 1);
                var target = filtered[next];
                SelectCard(target.Card, target.FileName);
                EnsureCardVisible(target);
                return true;
            }

            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void EnsureCardVisible(HistoryCardMeta item)
        {
            if (item == null || panel1 == null) return;
            int top = item.RowTop + scrollOffset;
            int bottom = top + item.CardHeight;
            if (top < 0) scrollOffset -= top;
            else if (bottom > panel1.ClientSize.Height) scrollOffset -= bottom - panel1.ClientSize.Height;
            LayoutViewport();
        }

        private void Form2_Load(object sender, EventArgs e)
        {
            historyLayoutDpi = DeviceDpi > 0 ? DeviceDpi : 96;
            EnableDoubleBuffer(panel1);

            searchBox = new SearchBox { Placeholder = "搜索便签内容", AccessibleName = "搜索便签内容" };
            searchBox.Input.AccessibleName = searchBox.AccessibleName;
            searchBox.UseWpfTheme(palette);
            searchBox.TextChanged += SearchTextChanged;
            searchBox.Input.MouseWheel += GlobalMouseWheel;
            Controls.Add(searchBox);
            searchBox.BringToFront();

            incognitoBanner = new Panel { Visible = false, Height = Dpi(24) };
            incognitoBanner.Paint += (s, ev) =>
            {
                ev.Graphics.Clear(formBackColor);
                var b = new Rectangle(0, 0, incognitoBanner.Width - 1, incognitoBanner.Height - 1);
                if (b.Width < 10 || b.Height < 6) return;
                ev.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = ToolIconButton.RoundedPath(b, Dpi(6)))
                using (var fill = new SolidBrush(desktopPalette.Tint))
                using (var pen = new Pen(desktopPalette.Line))
                {
                    ev.Graphics.FillPath(fill, path);
                    ev.Graphics.DrawPath(pen, path);
                }
                TextRenderer.DrawText(ev.Graphics, "无痕模式 · 新内容与历史不写入磁盘", fStatus, b, desktopPalette.SettingsMuted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            };
            Controls.Add(incognitoBanner);

            indicator = new ScrollIndicator(position =>
            {
                HideTimeTip();
                scrollOffset = -position;
                LayoutViewport();
            });
            indicator.MouseWheel += GlobalMouseWheel;
            Controls.Add(indicator);
            indicator.BringToFront();

            panel1.AutoScroll = false;
            panel1.HorizontalScroll.Enabled = false;
            panel1.HorizontalScroll.Visible = false;
            panel1.VerticalScroll.Enabled = false;
            panel1.VerticalScroll.Visible = false;
            panel1.BorderStyle = BorderStyle.None;
            panel1.Padding = new Padding(0);
            panel1.BackColor = formBackColor;
            panel1.Anchor = AnchorStyles.None;

            emptyStatusLabel = new Label
            {
                AutoSize = false,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                Font = fStatus,
                BackColor = formBackColor,
                ForeColor = desktopPalette.SettingsMuted,
                Visible = false
            };
            panel1.Controls.Add(emptyStatusLabel);

            AdjustLayoutForDpi();
            LoadHistoryItems();
            ActiveControl = searchBox.Input;
        }

        private void AdjustLayoutForDpi()
        {
            if (searchBox == null || panel1 == null) return;
            int left = Dpi(10);
            int availW = Math.Max(0, ClientSize.Width - left * 2);
            int top = (chromeBar != null ? chromeBar.Bottom : 0) + Dpi(10);
            int bottomPad = Dpi(10);

            if (versionsActive && versionsView != null)
            {
                versionsView.SetBounds(left, top, availW, Math.Max(40, ClientSize.Height - bottomPad - top));
                return;
            }

            searchBox.SetBounds(left, top, availW, Dpi(32));

            int contentTop = searchBox.Bottom + Dpi(8);
            bool incognito = Storage.Incognito;
            incognitoBanner.Visible = incognito;
            if (incognito)
            {
                incognitoBanner.SetBounds(left, contentTop, availW, Dpi(24));
                contentTop = incognitoBanner.Bottom + Dpi(6);
            }

            int panelH = Math.Max(0, ClientSize.Height - bottomPad - contentTop);
            panel1.SetBounds(left, contentTop, availW, panelH);
            indicator?.SetBounds(panel1.Right - Dpi(2), contentTop + Dpi(2), Dpi(8), Math.Max(0, panelH - Dpi(4)));

            RelayoutCards();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            AdjustLayoutForDpi();
        }

        private void GlobalMouseWheel(object sender, MouseEventArgs e)
        {
            if (e is HandledMouseEventArgs handled)
            {
                if (handled.Handled) return;
                handled.Handled = true;
            }
            if (e.Delta == 0 || versionsActive) return;
            ScrollPanelByWheel(e.Delta);
        }

        private void ScrollPanelByWheel(int delta)
        {
            if (delta == 0) return;
            HideTimeTip();
            wheelRemainder += Dpi(42) * delta / 120.0;
            int pixels = (int)wheelRemainder;
            wheelRemainder -= pixels;
            scrollOffset += pixels;
            LayoutViewport();
        }

        private void PostToUi(Action action)
        {
            try
            {
                if (!resourcesReleased && !IsDisposed && IsHandleCreated)
                    BeginInvoke((Action)(() => { if (!resourcesReleased && !IsDisposed) action(); }));
            }
            catch (InvalidOperationException) { }
        }

        private void LoadHistoryItems()
        {
            if (previewLoading) { refreshAfterIndexing = true; return; }
            previewLoading = true;
            refreshAfterIndexing = false;
            UpdateStatusText();

            int generation = ++indexGeneration;
            indexingCancel?.Dispose();
            indexingCancel = new System.Threading.CancellationTokenSource();
            var cancel = indexingCancel.Token;

            string activeFolder = !string.IsNullOrWhiteSpace(folderPath)
                ? folderPath
                : (InitConfig.GetConfigValue("notesPath") ?? "");
            folderPath = activeFolder;

            var known = allCards.ToDictionary(c => c.FileName, c => c.File, StringComparer.OrdinalIgnoreCase);
            var currentPalette = palette;
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                bool handedOff = false;
                try
                {
                    Directory.CreateDirectory(activeFolder);
                    var index = NoteIndex.Load();
                    long revision = index.Revision;
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var snapshots = new List<HistoryFile>();
                    foreach (var path in Directory.EnumerateFiles(activeFolder, "*.rtf"))
                    {
                        if (cancel.IsCancellationRequested) return;
                        seen.Add(path);
                        try
                        {
                            var info = new FileInfo(path);
                            var meta = new FileInfo(path + ".meta.json");
                            NoteIndex.Entry preview;
                            index.TryGet(path, info.LastWriteTime, info.Length, out preview);
                            var stamp = meta.Exists ? meta.LastWriteTimeUtc.Ticks + ":" + meta.Length : "";
                            NoteTheme theme;
                            if (known.TryGetValue(info.Name, out var previous) && stamp != "" && previous.MetadataStamp == stamp)
                                theme = previous.Theme;
                            else if (meta.Exists || File.Exists(meta.FullName + ".bak"))
                                theme = ReadCardTheme(info.FullName, currentPalette);
                            else theme = currentPalette;

                            snapshots.Add(new HistoryFile
                            {
                                Path = path,
                                Name = info.Name,
                                Created = info.CreationTime,
                                Modified = info.LastWriteTime,
                                Length = info.Length,
                                Preview = preview,
                                MetadataStamp = stamp,
                                Theme = NoteTheme.Resolve((theme ?? currentPalette).Id)
                            });
                        }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException error) { Program.LogError(error); }
                    }

                    var files = snapshots.OrderByDescending(file => file.Modified).ToArray();
                    if (cancel.IsCancellationRequested) return;
                    index.PruneFolder(activeFolder, seen, revision);
                    PostToUi(() =>
                    {
                        if (generation != indexGeneration) return;
                        activeIndex = index;
                        ApplyFileSnapshot(files);
                    });
                    if (files.All(file => file.Preview != null))
                    {
                        index.Save();
                        return;
                    }
                    var worker = new System.Threading.Thread(() => ReadUncached(index, files, generation, cancel))
                        { IsBackground = true, Name = "KimNotes history preview" };
                    worker.SetApartmentState(System.Threading.ApartmentState.STA);
                    worker.Start();
                    handedOff = true;
                }
                catch (Exception error) { Program.LogError(error); }
                finally { if (!handedOff) FinishIndex(generation); }
            });
        }

        private void FinishIndex(int generation)
        {
            PostToUi(() =>
            {
                if (generation != indexGeneration) return;
                previewLoading = false;
                UpdateStatusText();
                if (refreshAfterIndexing) QueueRefresh();
            });
        }

        private void ReadUncached(NoteIndex index, HistoryFile[] files, int generation,
            System.Threading.CancellationToken cancel)
        {
            try
            {
                using (var reader = new RichTextBox())
                {
                    var completed = new List<KeyValuePair<HistoryFile, NoteIndex.Entry>>();
                    var lastPublish = DateTime.UtcNow;
                    bool first = true;
                    Action publish = () =>
                    {
                        if (completed.Count == 0) return;
                        var batch = completed.ToArray();
                        completed.Clear();
                        lastPublish = DateTime.UtcNow;
                        PostToUi(() =>
                        {
                            if (generation != indexGeneration) return;
                            foreach (var result in batch) ApplyPreview(result.Key, result.Value);
                            UpdateSearchFilter(false);
                        });
                    };
                    foreach (var file in files)
                    {
                        if (cancel.IsCancellationRequested) return;
                        if (file.Preview != null) continue;
                        NoteIndex.Entry result;
                        try
                        {
                            result = NoteIndex.ReadPreview(reader, file.Path, file.Modified, file.Length);
                            var latest = new FileInfo(file.Path);
                            if (!latest.Exists || latest.LastWriteTime != file.Modified || latest.Length != file.Length)
                            { PostToUi(QueueRefresh); continue; }
                            index.Set(file.Path, result);
                        }
                        catch (Exception error)
                        {
                            Program.LogError(error);
                            result = NoteIndex.FromText("（读取失败）", file.Modified, file.Length);
                        }
                        completed.Add(new KeyValuePair<HistoryFile, NoteIndex.Entry>(file, result));
                        if (first || completed.Count >= 16 || DateTime.UtcNow - lastPublish >= TimeSpan.FromMilliseconds(50))
                        { publish(); first = false; }
                    }
                    publish();
                }
                if (!cancel.IsCancellationRequested) index.Save();
            }
            catch (Exception error) { Program.LogError(error); }
            finally
            {
                try { Application.ExitThread(); }
                finally { FinishIndex(generation); }
            }
        }

        private void ApplyFileSnapshot(HistoryFile[] files)
        {
            var previous = new Dictionary<string, HistoryCardMeta>(byName, StringComparer.OrdinalIgnoreCase);
            byName.Clear();
            var next = new List<HistoryCardMeta>();
            foreach (var file in files)
            {
                HistoryCardMeta item;
                if (!previous.TryGetValue(file.Name, out item)) item = new HistoryCardMeta { FileName = file.Name, IsFilteredIn = true };
                else previous.Remove(file.Name);
                byName[file.Name] = item;
                item.File = file;
                item.Theme = NoteTheme.Resolve((file.Theme ?? palette).Id);
                SetPreviewContent(item);
                next.Add(item);
            }
            foreach (var removed in previous.Values) ReleaseCard(removed);
            if (selectedFileName != null && previous.ContainsKey(selectedFileName)) selectedFileName = null;
            allCards.Clear();
            allCards.AddRange(next);
            UpdateSearchFilter(false);
        }

        private void ApplyPreview(HistoryFile file, NoteIndex.Entry preview)
        {
            if (!byName.TryGetValue(file.Name, out var item) || !ReferenceEquals(item.File, file)) return;
            item.File.Preview = preview;
            SetPreviewContent(item);
        }

        private void SetPreviewContent(HistoryCardMeta item)
        {
            var preview = item.File.Preview;
            item.DisplayTitle = preview == null ? "正在加载…" : preview.Title;
            item.SummaryText = preview?.Summary ?? "";
            item.SearchText = preview?.SearchText ?? "";
            item.MeasuredWidth = -1;
            MeasureCardLayout(item, Math.Max(Dpi(80), panel1.ClientSize.Width - Dpi(6)));
            if (item.Card != null)
            {
                item.Card.ApplyTheme(item.Theme);
                item.Card.Invalidate();
            }
        }

        private int PreviewLineHeight() => Math.Max(fPreview.Height + Dpi(2), Dpi(18));

        private void MeasureCardLayout(HistoryCardMeta item, int cardWidth)
        {
            if (item.MeasuredWidth == cardWidth && item.CardHeight > 0) return;
            item.MeasuredWidth = cardWidth;
            item.WrappedLines.Clear();

            int textW = Math.Max(40, cardWidth - Dpi(14) - Dpi(11));
            if (!string.IsNullOrEmpty(item.SummaryText))
                WrapIntoLines(item.SummaryText, fPreview, textW, 3, item.WrappedLines);

            int titleH = fTitle.Height;
            int padTop = Dpi(8);
            int padBottom = Dpi(9);
            int previewH = item.WrappedLines.Count > 0 ? Dpi(3) + item.WrappedLines.Count * PreviewLineHeight() : 0;
            item.CardHeight = padTop + titleH + previewH + padBottom;
        }

        private static void WrapIntoLines(string text, Font font, int maxWidth, int maxLines, List<string> output)
        {
            if (string.IsNullOrEmpty(text) || maxWidth <= 0 || maxLines <= 0) return;
            string[] paragraphs = text.Replace("\r\n", "\n").Split('\n');
            for (int p = 0; p < paragraphs.Length && output.Count < maxLines; p++)
            {
                string para = paragraphs[p];
                if (string.IsNullOrEmpty(para)) continue;
                int start = 0;
                while (start < para.Length && output.Count < maxLines)
                {
                    int remaining = para.Length - start;
                    if (output.Count == maxLines - 1)
                    {
                        output.Add(para.Substring(start));
                        return;
                    }
                    int len = FitLineLength(para, start, remaining, font, maxWidth);
                    output.Add(para.Substring(start, len));
                    start += len;
                    while (start < para.Length && para[start] == ' ') start++;
                }
            }
        }

        private static int FitLineLength(string text, int start, int maxLen, Font font, int maxWidth)
        {
            int fullW = TextRenderer.MeasureText(text.Substring(start, maxLen), font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width;
            if (fullW <= maxWidth) return maxLen;

            int lo = 1, hi = maxLen;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                int w = TextRenderer.MeasureText(text.Substring(start, mid), font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width;
                if (w <= maxWidth) lo = mid;
                else hi = mid - 1;
            }
            if (char.IsHighSurrogate(text[start + lo - 1]) && lo > 1) lo--;
            return Math.Max(1, lo);
        }

        private void DrawHighlightedLine(Graphics g, string text, Font font, Rectangle rect, Color ink, Color matchInk, string keyword, bool ellipsis)
        {
            var flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
            if (ellipsis) flags |= TextFormatFlags.EndEllipsis;

            if (string.IsNullOrEmpty(keyword) || string.IsNullOrEmpty(text) || text.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) < 0)
            {
                TextRenderer.DrawText(g, text ?? "", font, rect, ink, flags);
                return;
            }

            var clipSave = g.Save();
            g.SetClip(rect, CombineMode.Intersect);
            int x = rect.Left;
            int idx = 0;
            while (idx < text.Length && x < rect.Right)
            {
                int hit = text.IndexOf(keyword, idx, StringComparison.OrdinalIgnoreCase);
                if (hit < 0)
                {
                    string tail = text.Substring(idx);
                    var r = new Rectangle(x, rect.Top, Math.Max(0, rect.Right - x), rect.Height);
                    TextRenderer.DrawText(g, tail, font, r, ink, flags);
                    break;
                }
                if (hit > idx)
                {
                    string before = text.Substring(idx, hit - idx);
                    int bw = MeasureExactWidth(g, before, font);
                    TextRenderer.DrawText(g, before, font, new Rectangle(x, rect.Top, Math.Max(0, rect.Right - x), rect.Height), ink,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                    x += bw;
                }
                if (x >= rect.Right) break;
                string match = text.Substring(hit, keyword.Length);
                int mw = MeasureExactWidth(g, match, font);
                TextRenderer.DrawText(g, match, font, new Rectangle(x, rect.Top, Math.Max(0, rect.Right - x), rect.Height), matchInk,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                x += mw;
                idx = hit + keyword.Length;
            }
            g.Restore(clipSave);
        }

        private static int MeasureExactWidth(Graphics g, string text, Font font)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            return TextRenderer.MeasureText(g, text, font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
        }

        private void CreateHistoryCard(HistoryCardMeta item)
        {
            string fileName = item.FileName;
            realized.Add(item);
            int cardWidth = Math.Max(Dpi(80), panel1.ClientSize.Width - Dpi(6));
            MeasureCardLayout(item, cardWidth);

            var card = new HistoryCard(this, item)
            {
                Width = cardWidth,
                Height = item.CardHeight,
                Tag = fileName
            };
            card.ApplyTheme(item.Theme);
            card.SetSelected(string.Equals(selectedFileName, fileName, StringComparison.OrdinalIgnoreCase));

            var menu = new ThemedMenu(() => item.Theme);
            menu.AddAction("打开便签", () => OpenNote(fileName), "open-note");
            menu.AddAction("历史版本", () => OpenVersions(item), "history");
            menu.AddAction("删除便签", () => ConfirmAndDeleteNote(fileName), "trash", danger: true, separatorBefore: true);
            menu.Opening += (s, e) => HideTimeTip();
            card.ContextMenuStrip = menu;
            card.Disposed += (s, e) => menu.Dispose();

            card.MouseEnter += (s, e) =>
            {
                card.SetHovered(true);
                pendingTipCard = item;
                hoverTipTimer.Stop();
                hoverTipTimer.Start();
            };
            card.MouseLeave += (s, e) =>
            {
                if (!card.ClientRectangle.Contains(card.PointToClient(Cursor.Position)))
                {
                    card.SetHovered(false);
                    if (pendingTipCard == item) HideTimeTip();
                }
            };
            card.MouseMove += (s, e) =>
            {
                if (pendingTipCard != item && !card.IsDisposed)
                {
                    pendingTipCard = item;
                    hoverTipTimer.Stop();
                    hoverTipTimer.Start();
                }
            };
            card.MouseClick += (s, e) =>
            {
                HideTimeTip();
                if (e.Button == MouseButtons.Left) SelectCard(card, fileName);
            };
            card.MouseDoubleClick += (s, e) =>
            {
                HideTimeTip();
                if (e.Button == MouseButtons.Left) OpenNote(fileName);
            };
            card.MouseWheel += GlobalMouseWheel;

            item.Card = card;
            panel1.Controls.Add(card);
        }

        private void ConfirmAndDeleteNote(string fileName)
        {
            HideTimeTip();
            if (ThemedDialog.Confirm(this, "删除便签", "确定删除这条便签吗？删除后无法恢复。",
                confirmLabel: "删除", destructive: true, cancelLabel: "取消", theme: palette))
            {
                DeleteNote(fileName);
            }
        }

        private void OpenVersions(HistoryCardMeta item)
        {
            if (item == null || item.File == null || resourcesReleased) return;
            HideTimeTip();
            versionsActive = true;
            if (versionsView == null)
            {
                versionsView = new NoteVersionsView(palette);
                versionsView.CloseRequested += CloseVersions;
                versionsView.Restored += _ =>
                {
                    CloseVersions();
                    QueueRefresh();
                };
                Controls.Add(versionsView);
            }

            searchBox.Visible = false;
            incognitoBanner.Visible = false;
            panel1.Visible = false;
            indicator.Visible = false;
            versionsView.ApplyTheme(palette);
            versionsView.LoadNote(item.File.Path, item.DisplayTitle);
            versionsView.Visible = true;
            versionsView.BringToFront();
            AdjustLayoutForDpi();
            versionsView.Focus();
        }

        private void CloseVersions()
        {
            versionsActive = false;
            if (versionsView != null) versionsView.Visible = false;
            searchBox.Visible = true;
            panel1.Visible = true;
            AdjustLayoutForDpi();
            indicator?.Sync(contentHeight, panel1.ClientSize.Height, -scrollOffset, palette, formBackColor);
        }

        private static NoteTheme ReadCardTheme(string path, NoteTheme fallback)
        {
            int themeId = Storage.PreviewThemeId(path, fallback.Id);
            return NoteTheme.Resolve(themeId);
        }

        private void SelectCard(HistoryCard card, string fileName)
        {
            if (string.Equals(selectedFileName, fileName, StringComparison.OrdinalIgnoreCase)) return;
            allCards.FirstOrDefault(item => string.Equals(item.FileName, selectedFileName, StringComparison.OrdinalIgnoreCase))?.Card?.SetSelected(false);
            selectedFileName = fileName;
            card?.SetSelected(true);
        }

        private void OpenNote(string fileName)
        {
            HideTimeTip();
            Program.AppContext.AddNewForm(fileName);
        }

        private void DeleteNote(string fileName)
        {
            try
            {
                string filePath = Path.Combine(folderPath, fileName);
                foreach (var opened in Application.OpenForms.OfType<note>().Where(n =>
                    string.Equals(n.FilePath, Path.GetFullPath(filePath), StringComparison.OrdinalIgnoreCase)).ToArray())
                    opened.DiscardAndClose();
                if (File.Exists(filePath)) File.Delete(filePath);
                foreach (var suffix in new[] { ".bak", ".meta.json", ".meta.json.bak" })
                    if (File.Exists(filePath + suffix)) File.Delete(filePath + suffix);
                var index = activeIndex;
                if (index != null)
                {
                    index.Remove(filePath);
                    System.Threading.ThreadPool.QueueUserWorkItem(_ => index.Save());
                }
                indexingCancel?.Cancel();
                indexGeneration++;
                previewLoading = false;
                var removed = allCards.FirstOrDefault(item => item.FileName == fileName);
                if (removed != null) { allCards.Remove(removed); byName.Remove(fileName); ReleaseCard(removed); }
                if (string.Equals(selectedFileName, fileName, StringComparison.OrdinalIgnoreCase)) selectedFileName = null;
                UpdateSearchFilter(false);
                RefreshCardList();
            }
            catch (Exception ex)
            {
                ThemedDialog.ShowInfo("删除失败", "删除文件时发生错误: " + ex.Message, this, palette);
            }
        }

        private void RefreshCardList() => LoadHistoryItems();

        private void ReleaseCard(HistoryCardMeta item)
        {
            if (item.Card == null) return;
            realized.Remove(item);
            item.Card.Dispose();
            item.Card = null;
        }

        private void RelayoutCards()
        {
            if (panel1 == null || panel1.IsDisposed) return;
            int cardWidth = Math.Max(Dpi(80), panel1.ClientSize.Width - Dpi(6));
            filtered.Clear();
            int top = 0, gap = Dpi(CARD_GAP);
            foreach (var item in allCards)
            {
                if (!item.IsFilteredIn) continue;
                MeasureCardLayout(item, cardWidth);
                filtered.Add(item);
                item.RowTop = top;
                top += item.CardHeight + gap;
            }
            contentHeight = Math.Max(0, top - gap);
            UpdateStatusText();
            LayoutViewport();
        }

        private void LayoutViewport()
        {
            if (panel1 == null || panel1.IsDisposed || resourcesReleased) return;
            int height = panel1.ClientSize.Height;
            scrollOffset = Math.Max(Math.Min(0, height - contentHeight), Math.Min(0, scrollOffset));
            int width = Math.Max(Dpi(80), panel1.ClientSize.Width - Dpi(6));
            indicator?.Sync(contentHeight, height, -scrollOffset, palette, formBackColor);
            int buffer = Dpi(100);

            panel1.SuspendLayout();
            try
            {
                foreach (var item in realized.ToArray())
                {
                    int y = item.RowTop + scrollOffset;
                    if (!item.IsFilteredIn || y + item.CardHeight < -buffer || y > height + buffer)
                        ReleaseCard(item);
                    else if (y + item.CardHeight < 0 || y > height)
                        item.Card.Visible = false;
                }

                int lo = 0, hi = filtered.Count;
                while (lo < hi)
                {
                    int m = lo + (hi - lo) / 2;
                    var item = filtered[m];
                    if (item.RowTop + item.CardHeight + scrollOffset < 0) lo = m + 1;
                    else hi = m;
                }
                for (int i = lo; i < filtered.Count; i++)
                {
                    var item = filtered[i];
                    int y = item.RowTop + scrollOffset;
                    if (y > height) break;
                    if (item.Card == null) CreateHistoryCard(item);
                    item.Card.SetBounds(0, y, width, item.CardHeight);
                    item.Card.Visible = true;
                }
            }
            finally { panel1.ResumeLayout(false); }
        }

        private void UpdateStatusText()
        {
            if (searchBox != null)
            {
                searchBox.CountText = previewLoading && allCards.Count == 0
                    ? "搜索中…"
                    : filtered.Count + " 条便签";
            }
            if (emptyStatusLabel != null)
            {
                bool showEmpty = filtered.Count == 0;
                emptyStatusLabel.Visible = showEmpty;
                if (showEmpty)
                {
                    emptyStatusLabel.Text = previewLoading && allCards.Count == 0 ? "正在读取便签…" : "没有找到便签";
                    emptyStatusLabel.BringToFront();
                }
            }
        }

        private void ApplySearchFilter() => UpdateSearchFilter(true);

        private void UpdateSearchFilter(bool resetScroll)
        {
            string kw = (searchBox != null ? searchBox.Text : string.Empty) ?? string.Empty;
            kw = kw.Trim();
            string kwLower = kw.ToLowerInvariant();
            currentKeyword = kw;

            panel1.SuspendLayout();
            foreach (var item in allCards)
            {
                item.IsFilteredIn = item.File.Preview?.VerifiedEmpty != true
                    && (string.IsNullOrEmpty(kwLower) || (item.SearchText ?? "").Contains(kwLower));
            }
            panel1.ResumeLayout();

            if (resetScroll) scrollOffset = 0;
            RelayoutCards();
            foreach (var item in realized) item.Card?.Invalidate();
        }

        private void SearchTextChanged(object sender, EventArgs e)
        {
            searchDebounceTimer.Stop();
            searchDebounceTimer.Start();
        }

        private static void EnableDoubleBuffer(Control control)
        {
            control.GetType()
                .GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?.SetValue(control, true, null);
        }
    }
}
