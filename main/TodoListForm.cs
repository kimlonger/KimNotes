using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using KimNotes.utils;

namespace KimNotes
{
    internal enum CardSlot { Single, First, Middle, Last }

    /// <summary>
    /// 对应 WPF TodoWindow：316x456 无边框圆角清单窗，支持分组 iOS 容器、置顶/优先级排序、撤销提示条与屏幕贴边预览。
    /// </summary>
    public partial class TodoListForm : AppWindow
    {
        private float s;
        private NoteTheme th;
        private DesktopPalette dp;
        private Color accent, accentDeep, accentSoft, accentLine;
        private Color cardBg, cardLine, mutedFg, hair, doneChipBg, emptyBg, chipFg;
        private Color warnBg, warnLine, warnFg;

        private Panel chromeBar, topPanel, body, content;
        private ToolIconButton pinBtn, addBtn;
        private SearchBox searchBox;
        private ScrollIndicator indicator;
        private ViewTab allTab, todayTab;
        private UndoToast undoToast;
        private Action activeUndoAction;

        private bool todayOnly, completedExpanded, renderPending;
        private double wheelRemainder;
        private Font fCard, fChip, fHdr, fCnt, fEmpty;
        private readonly List<TodoCard> cards = new List<TodoCard>();
        private readonly Timer searchDebounce = new Timer { Interval = 120 };
        private readonly ToolTip actionTips = new ToolTip { AutoPopDelay = 12000 };
        private readonly Timer flashTimer = new Timer { Interval = 900 };
        private readonly Timer statusTimer = new Timer { Interval = 30000 };
        private readonly Timer hoverTipTimer = new Timer { Interval = 400 };
        private readonly Timer undoTimer = new Timer { Interval = 4000 };
        private RecordedTimeTip timeTip;
        private TodoCard pendingTipCard;
        private bool resourcesDisposed;
        private int flashId = -1;
        private int scrollOffset;
        private string keyword = "";

        protected override int CornerRadius => 8;

        public TodoListForm()
        {
            s = UiDpi.Factor;
            Font = new Font("Microsoft YaHei UI", 9f);
            Padding = new Padding(Dpi(5));
            TopMost = false; // WPF 默认非置顶，由标题栏 Pin 按钮切换
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;

            var wa = Screen.PrimaryScreen.WorkingArea;
            MinimumSize = new Size(Dpi(CompactLayout.TodoMinWidth), Dpi(CompactLayout.TodoMinHeight));
            ClientSize = new Size(Dpi(CompactLayout.TodoWidth), Dpi(CompactLayout.TodoHeight));

            todayOnly = string.Equals(InitConfig.GetConfigValue(InitConfig.TodoViewTabKey), "today", StringComparison.OrdinalIgnoreCase);

            ApplyPalette(NoteTheme.Current());

            fCard = new Font("Microsoft YaHei UI", 9.8f); // ~13.5 DIP
            fChip = new Font("Microsoft YaHei UI", 8.2f);
            fHdr = new Font("Microsoft YaHei UI", 8.6f, FontStyle.Bold);
            fCnt = new Font("Microsoft YaHei UI", 7.6f, FontStyle.Bold);
            fEmpty = new Font("Microsoft YaHei UI", 9f);

            pinBtn = new ToolIconButton { IconId = "pin", Size = new Size(26, 26), Selected = false, Theme = th, AccessibleName = "置顶窗口" };
            pinBtn.Click += (sd, e) => SetTopMost(!TopMost);
            Text = "待办清单";
            Icon = FormChrome.AppIcon;
            addBtn = new ActionIconButton(AddNew)
            {
                IconId = "add", IconSize = 16, IconScaleOverride = s, AccessibleName = "新增待办", Theme = th
            };
            actionTips.SetToolTip(addBtn, addBtn.AccessibleName);
            actionTips.SetToolTip(pinBtn, pinBtn.AccessibleName);
            chromeBar = FormChrome.ApplyStandardHeader(this, "待办清单", th, pinBtn, addBtn,
                showIcon: true, logicalHeight: FormChrome.HeaderHeight, drawBottomRule: false);

            Location = new Point(wa.Left + Math.Max(0, (wa.Width - Width) / 2), wa.Top + Math.Max(0, (wa.Height - Height) / 2));

            InitEdgeDock();
            BuildBody();

            searchDebounce.Tick += (sd, e) => { searchDebounce.Stop(); keyword = searchBox.Text.Trim(); scrollOffset = 0; Render(); };
            flashTimer.Tick += (sd, e) => { flashTimer.Stop(); flashId = -1; Invalidate(true); };
            statusTimer.Tick += (sd, e) => { statusTimer.Stop(); Render(); };
            undoTimer.Tick += (sd, e) => HideUndoToast();
            hoverTipTimer.Tick += (sd, e) =>
            {
                hoverTipTimer.Stop();
                if (resourcesDisposed || IsDisposed || pendingTipCard == null || pendingTipCard.IsDisposed) return;
                var c = pendingTipCard;
                if (!c.Visible || !c.ClientRectangle.Contains(c.PointToClient(Cursor.Position))) return;
                if (timeTip == null || timeTip.IsDisposed) timeTip = new RecordedTimeTip();
                var item = c.Item;
                if (item.Done)
                {
                    timeTip.ShowTip(this, Cursor.Position, th,
                        ("创建时间", item.Created),
                        ("完成时间", item.DoneAt));
                }
                else if (item.Due.HasValue)
                {
                    timeTip.ShowTip(this, Cursor.Position, th,
                        ("创建时间", item.Created),
                        ("到期时间", item.Due));
                }
                else
                {
                    timeTip.ShowTip(this, Cursor.Position, th,
                        ("创建时间", item.Created));
                }
            };

            TodoStore.Changed += OnStoreChanged;
            Deactivate += (sd, e) => HideTimeTip();
            FormClosed += (sd, e) => { TodoStore.Changed -= OnStoreChanged; DisposeEdgeDock(); };
            Render();
        }

        private void HideTimeTip()
        {
            hoverTipTimer.Stop();
            pendingTipCard = null;
            if (timeTip != null && !timeTip.IsDisposed && timeTip.Visible) timeTip.Hide();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !resourcesDisposed)
            {
                resourcesDisposed = true;
                TodoStore.Changed -= OnStoreChanged;
                DisposeEdgeDock();
                hoverTipTimer.Stop();
                hoverTipTimer.Dispose();
                HideTimeTip();
                timeTip?.Dispose();
                timeTip = null;
                undoTimer.Stop();
                undoTimer.Dispose();
                searchDebounce.Dispose();
                flashTimer.Dispose();
                statusTimer.Dispose();
                base.Dispose(disposing);
                actionTips.Dispose();
                foreach (var font in new[] { fCard, fChip, fHdr, fCnt, fEmpty, Font }) font?.Dispose();
                return;
            }
            base.Dispose(disposing);
        }

        private void OnStoreChanged()
        {
            if (renderPending || IsDisposed || !IsHandleCreated) return;
            renderPending = true;
            BeginInvoke((Action)(() => { renderPending = false; if (!IsDisposed) Render(); }));
        }

        private int Dpi(int v) => (int)Math.Round(v * s);

        private bool dpiLayoutQueued;
        private int dpiScrollBeforeChange;
        private float dpiScaleBeforeChange;

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            if (!IsHandleCreated || IsDisposed || dpiLayoutQueued) return;
            dpiLayoutQueued = true;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    dpiLayoutQueued = false;
                    if (IsDisposed || Disposing || body == null || content == null) return;
                    float oldScale = dpiScaleBeforeChange > 0 ? dpiScaleBeforeChange : (s > 0 ? s : 1f);
                    int oldScroll = dpiScrollBeforeChange;
                    dpiScaleBeforeChange = 0;
                    s = DeviceDpi / 96f;
                    Padding = new Padding(Dpi(5));
                    MinimumSize = new Size(Dpi(CompactLayout.TodoMinWidth), Dpi(CompactLayout.TodoMinHeight));
                    addBtn.IconScaleOverride = s;
                    pinBtn.IconScaleOverride = s;
                    foreach (var card in cards) card.PrepareDpiLayout();
                    layoutWidth = -1;
                    AdjustLayout();
                    SetScrollOffset((int)Math.Round(oldScroll * s / oldScale));
                    Invalidate(true);
                }));
            }
            catch (InvalidOperationException) { dpiLayoutQueued = false; }
        }

        protected override CreateParams CreateParams => FormChrome.WithShadow(base.CreateParams);

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WmMoving)
            {
                isMovingWindow = true;
                TrackEdgeDrag();
            }
            else if (m.Msg == WmExitSizeMove || m.Msg == WmCancelMode)
            {
                isMovingWindow = false;
                FinishEdgeDrag();
            }
            else if (m.Msg == 0x02E0 && !IsPixelLayoutLocked && body != null && !IsDisposed)
            {
                if (!dpiLayoutQueued)
                {
                    dpiScrollBeforeChange = scrollOffset;
                    dpiScaleBeforeChange = s;
                }
                MinimumSize = Size.Empty;
            }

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

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.Enter))
            {
                AddNew();
                return true;
            }
            if (keyData == (Keys.Control | Keys.Z) && undoToast != null && undoToast.Visible && !searchBox.Input.ContainsFocus)
            {
                TriggerUndo();
                return true;
            }
            if (keyData == Keys.Escape && searchBox.Input.ContainsFocus && !string.IsNullOrEmpty(searchBox.Text))
            {
                searchBox.Text = "";
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            FormChrome.DrawWindowEdge(e.Graphics, ClientSize, th);
        }

        private void ApplyPalette(NoteTheme t)
        {
            th = NoteTheme.Resolve((t ?? NoteTheme.Current()).Id);
            dp = DesktopPalette.For(th);
            BackColor = dp.Surface;
            accent = dp.Accent;
            accentDeep = dp.Accent;
            accentSoft = dp.Tint;
            accentLine = NoteTheme.Mix(dp.TodoCardSurface, accent, .20f);
            cardBg = dp.TodoCardSurface;
            cardLine = dp.TodoCardLine;
            mutedFg = dp.SettingsMuted;
            hair = dp.TodoRowSeparator;
            doneChipBg = dp.Surface;
            emptyBg = dp.TodoCardSurface;
            chipFg = dp.SettingsMuted;
            warnFg = dp.Danger;
            warnBg = dp.DangerTint;
            warnLine = NoteTheme.Mix(dp.TodoCardSurface, dp.Danger, .24f);
        }

        public void ApplyTheme(NoteTheme t)
        {
            ApplyPalette(t);
            if (chromeBar != null)
            {
                FormChrome.ApplyHeaderTheme(chromeBar, th);
                Invalidate(new Rectangle(0, 0, ClientSize.Width, chromeBar.Bottom));
            }
            BackColor = topPanel.BackColor = body.BackColor = content.BackColor = dp.Surface;
            searchBox.UseWpfTheme(th, todoStyle: true);
            undoToast?.Invalidate();
            UpdateEdgeTheme();
            Render();
        }

        private void BuildBody()
        {
            BackColor = dp.Surface;
            searchBox = new SearchBox { Placeholder = "搜索待办", AccessibleName = "搜索待办" };
            searchBox.Input.AccessibleName = searchBox.AccessibleName;
            searchBox.UseWpfTheme(th, todoStyle: true);
            searchBox.TextChanged += (sd, e) => { searchDebounce.Stop(); searchDebounce.Start(); };

            topPanel = new Panel { BackColor = dp.Surface };
            topPanel.Controls.Add(searchBox);
            topPanel.Controls.Add(allTab = new ViewTab(this, "全部", false));
            topPanel.Controls.Add(todayTab = new ViewTab(this, "今日", true));
            Controls.Add(topPanel);

            body = new WheelPanel(this) { BackColor = dp.Surface };
            content = new Panel { BackColor = dp.Surface, Location = new Point(0, 0) };
            body.Controls.Add(content);
            Controls.Add(body);

            undoToast = new UndoToast(this) { Visible = false };
            Controls.Add(undoToast);
            undoToast.BringToFront();

            MouseWheel += GlobalMouseWheel;
            content.MouseWheel += GlobalMouseWheel;
            searchBox.Input.MouseWheel += GlobalMouseWheel;

            indicator = new ScrollIndicator(pos => { HideTimeTip(); SetScrollOffset(pos); });
            indicator.MouseWheel += GlobalMouseWheel;
            Controls.Add(indicator);
            indicator.BringToFront();

            AdjustLayout();
            Resize += (sd, e) => AdjustLayout();
        }

        private void AdjustLayout()
        {
            if (topPanel == null || body == null) return;
            int left = Dpi(10);
            int availW = Math.Max(1, ClientSize.Width - left * 2);
            int rowHeight = Dpi(32);
            int tabTop = rowHeight + Dpi(5);
            topPanel.SetBounds(left, chromeBar.Bottom + Dpi(10), availW, tabTop + Dpi(30));
            searchBox.SetBounds(0, 0, availW, rowHeight);
            allTab.SetBounds(0, tabTop, availW / 2, Dpi(30));
            todayTab.SetBounds(availW / 2, tabTop, availW - availW / 2, Dpi(30));

            int bodyTop = topPanel.Bottom + Dpi(6);
            bool widthChanged = body.Width != availW;
            body.SetBounds(left, bodyTop, availW, Math.Max(Dpi(40), ClientSize.Height - bodyTop - Dpi(10)));
            indicator.SetBounds(body.Right - Dpi(1), body.Top + Dpi(2), Dpi(8), body.Height - Dpi(4));
            LayoutUndoToast();
            Relayout();
            if (widthChanged) body.Invalidate(true);
        }

        private void LayoutUndoToast()
        {
            if (undoToast == null) return;
            undoToast.Arrange();
            int x = Math.Max(Dpi(12), (ClientSize.Width - undoToast.Width) / 2);
            int y = ClientSize.Height - undoToast.Height - Dpi(14);
            undoToast.Location = new Point(x, Math.Max(Dpi(40), y));
        }

        private void ShowUndoToast(string message, Action onUndo)
        {
            activeUndoAction = onUndo;
            undoToast.SetMessage(message);
            LayoutUndoToast();
            undoToast.Visible = true;
            undoToast.BringToFront();
            undoTimer.Stop();
            undoTimer.Start();
        }

        private void HideUndoToast()
        {
            undoTimer.Stop();
            activeUndoAction = null;
            if (undoToast != null && undoToast.Visible) undoToast.Visible = false;
        }

        private void TriggerUndo()
        {
            var action = activeUndoAction;
            HideUndoToast();
            action?.Invoke();
        }

        /// <summary>激活窗口；highlightId 指定的待办会滚到可见并闪一下。</summary>
        public void BringForward(int highlightId = -1)
        {
            if (IsDisposed) return;
            if (IsEdgeDocked) RestoreFromEdge(activate: true);
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            BringToFront();
            if (TopMost) { TopMost = false; TopMost = true; }
            if (highlightId < 0) return;
            flashId = highlightId;
            flashTimer.Stop();
            flashTimer.Start();
            BeginInvoke((Action)(() =>
            {
                if (IsDisposed) return;
                var item = TodoStore.Find(highlightId);
                if (item == null) return;
                if (!InToday(item, DateTime.Today))
                {
                    todayOnly = false;
                    InitConfig.SetConfigValue(InitConfig.TodoViewTabKey, "all");
                }
                if (item.Done) completedExpanded = true;
                if (!Matches(item, keyword))
                {
                    searchBox.Text = keyword = "";
                    searchDebounce.Stop();
                }
                Render();
                ScrollTo(highlightId);
            }));
        }

        private void SetTopMost(bool on)
        {
            TopMost = on;
            pinBtn.Selected = on;
            pinBtn.IconId = on ? "pinned" : "pin";
        }

        // ---- 操作 ----
        private void AddNew()
        {
            var dlg = new TodoEditDialog("", false);
            if (!dlg.ShowBeside(this, committed =>
            {
                var item = TodoStore.Add(committed.TodoText, committed.Due, null, null, committed.Priority);
                TodoStore.SetSchedule(item, committed.Due, committed.Repeat);
                BringForward(item.Id);
            }))
            {
                using (dlg)
                {
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    var item = TodoStore.Add(dlg.TodoText, dlg.Due, null, null, dlg.Priority);
                    TodoStore.SetSchedule(item, dlg.Due, dlg.Repeat);
                    BringForward(item.Id);
                }
            }
        }

        private void AskDue(TodoItem item)
        {
            var dlg = new TodoEditDialog(item.Due);
            dlg.SetRepeat(item.Repeat);
            if (!dlg.ShowBeside(this, committed => TodoStore.SetSchedule(item, committed.Due, committed.Repeat)))
            {
                using (dlg)
                {
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    TodoStore.SetSchedule(item, dlg.Due, dlg.Repeat);
                }
            }
        }

        private void EditItem(TodoItem item)
        {
            if (item == null || item.DeletedAt.HasValue) return;
            var dlg = new TodoEditDialog(item.Text, item.Due);
            dlg.PrepareForEdit(item);
            dlg.SetRepeat(item.Repeat);
            if (!dlg.ShowBeside(this, committed => TodoStore.Update(item, committed.TodoText, committed.Due, committed.Repeat, committed.Priority)))
            {
                using (dlg)
                {
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    TodoStore.Update(item, dlg.TodoText, dlg.Due, dlg.Repeat, dlg.Priority);
                }
            }
        }

        private void CompleteWithToast(TodoItem item)
        {
            if (item == null) return;
            if (item.Done)
            {
                TodoStore.SetDone(item, false);
                return;
            }
            var token = TodoStore.CompleteWithUndo(item);
            if (token != null)
                ShowUndoToast(token.Message, () => TodoStore.UndoComplete(token));
        }

        private void ConfirmDeleteItem(TodoItem item)
        {
            HideTimeTip();
            if (item == null) return;
            if (ThemedDialog.Confirm(this, "删除待办", "确定删除这条待办吗？删除后无法恢复。",
                confirmLabel: "删除", destructive: true, cancelLabel: "取消", theme: th))
            {
                TodoStore.Delete(item);
            }
        }

        internal static GraphicsPath Rounded(Rectangle r, int rad)
        {
            var path = new GraphicsPath();
            int d = Math.Max(1, Math.Min(rad * 2, Math.Min(r.Width, r.Height)));
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        internal static GraphicsPath ContainerPath(Rectangle r, int rad, bool roundTop, bool roundBottom)
        {
            if (roundTop && roundBottom) return Rounded(r, rad);
            var path = new GraphicsPath();
            int d = Math.Max(2, Math.Min(rad * 2, Math.Min(r.Width, r.Height)));
            if (roundTop)
            {
                path.AddArc(r.X, r.Y, d, d, 180, 90);
                path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            }
            else
            {
                path.AddLine(r.X, r.Y, r.Right, r.Y);
            }
            if (roundBottom)
            {
                path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            }
            else
            {
                path.AddLine(r.Right, r.Bottom, r.X, r.Bottom);
            }
            path.CloseFigure();
            return path;
        }

        private sealed class UndoToast : Control
        {
            private readonly TodoListForm owner;
            private string text = "";
            private Rectangle undoRect;
            private bool hoverUndo;

            internal UndoToast(TodoListForm owner)
            {
                this.owner = owner;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                    ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                DoubleBuffered = true;
            }

            internal void SetMessage(string message)
            {
                text = message ?? "";
                Arrange();
                Invalidate();
            }

            internal void Arrange()
            {
                int msgW = TextRenderer.MeasureText(text, owner.fChip, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width;
                int actW = TextRenderer.MeasureText("撤销", owner.fHdr, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width;
                int padX = owner.Dpi(13);
                int gap = owner.Dpi(12);
                int maxW = Math.Max(owner.Dpi(160), owner.ClientSize.Width - owner.Dpi(24));
                int w = Math.Min(maxW, padX * 2 + msgW + gap + actW + owner.Dpi(4));
                int h = owner.Dpi(34);
                Size = new Size(w, h);
                undoRect = new Rectangle(w - padX - actW - owner.Dpi(4), 0, actW + owner.Dpi(8), h);
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                bool h = undoRect.Contains(e.Location);
                Cursor = h ? Cursors.Hand : Cursors.Default;
                if (hoverUndo != h) { hoverUndo = h; Invalidate(); }
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                if (hoverUndo) { hoverUndo = false; Invalidate(); }
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button == MouseButtons.Left && undoRect.Contains(e.Location))
                    owner.TriggerUndo();
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                e.Graphics.Clear(owner.dp.Surface);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var p = owner.dp;
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var rect = new Rectangle(0, 0, Width - 1, Height - 1);
                using (var path = Rounded(rect, owner.Dpi(8)))
                using (var fill = new SolidBrush(p.TodoToastSurface))
                    g.FillPath(fill, path);

                int padX = owner.Dpi(13);
                var textRect = new Rectangle(padX, 0, Math.Max(20, undoRect.Left - padX - owner.Dpi(6)), Height);
                TextRenderer.DrawText(g, text, owner.fChip, textRect, p.TodoToastInk,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

                TextRenderer.DrawText(g, "撤销", owner.fHdr, undoRect,
                    hoverUndo ? Color.White : p.TodoToastAction,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }

        private sealed class EmptyBox : Control
        {
            private readonly TodoListForm owner;

            public EmptyBox(TodoListForm o, string text)
            {
                owner = o;
                Text = text;
                DoubleBuffered = true;
                SetStyle(ControlStyles.ResizeRedraw, true);
                TabStop = false;
                Font = o.fEmpty;
                Height = o.Dpi(64);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(owner.dp.Surface);
                using (var path = Rounded(new Rectangle(0, 0, Width - 1, Height - 1), owner.Dpi(10)))
                {
                    using (var b = new SolidBrush(owner.emptyBg)) g.FillPath(b, path);
                    using (var p = new Pen(owner.cardLine)) g.DrawPath(p, path);
                }
                TextRenderer.DrawText(g, Text, Font, new Rectangle(0, 0, Width, Height), owner.mutedFg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }

        private sealed class TodoCard : Panel
        {
            private readonly TodoListForm owner;
            private CardSlot slot;
            private readonly string previewText;
            private readonly List<string> wrappedLines = new List<string>();
            private int measuredTextW = -1;
            private bool truncated;
            private readonly ToolIconButton moreButton;
            private Rectangle checkBoxRect, checkHitRect, dueHitRect, sourceHitRect;
            private bool hovered, hoverCheck, hoverDue, hoverSource;
            private ThemedMenu context;

            public TodoItem Item { get; }

            public TodoCard(TodoListForm owner, TodoItem item, CardSlot slot)
            {
                this.owner = owner;
                Item = item;
                this.slot = slot;
                DoubleBuffered = true;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                    ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                BackColor = owner.dp.Surface;

                string source = item.Text ?? "";
                int limit = Math.Min(source.Length, 2048);
                if (limit < source.Length && char.IsHighSurrogate(source[limit - 1])) limit--;
                previewText = source.Substring(0, limit).Replace("\r\n", "\n");
                if (limit < source.Length) previewText += "…";

                moreButton = new ToolIconButton
                {
                    IconId = "more",
                    IconSize = 15,
                    AccessibleName = "更多操作",
                    Theme = owner.th,
                    Visible = false,
                    TabStop = false
                };
                moreButton.MouseEnter += (s, e) => SetHover(true);
                moreButton.MouseLeave += (s, e) =>
                {
                    if (!IsDisposed && IsHandleCreated) SetHover(ClientRectangle.Contains(PointToClient(Cursor.Position)));
                };
                moreButton.MouseWheel += owner.GlobalMouseWheel;
                moreButton.Click += (s, e) =>
                {
                    owner.HideTimeTip();
                    context.Show(moreButton, new Point(0, moreButton.Height + owner.Dpi(2)));
                };
                Controls.Add(moreButton);

                context = new ThemedMenu(() => owner.th);
                if (!item.Done)
                {
                    context.AddAction(item.Pinned ? "取消置顶" : "置顶待办", () => TodoStore.SetPinned(item, !item.Pinned), "pin");
                }
                else
                {
                    context.AddAction("恢复待办", () => TodoStore.SetDone(item, false), "todo");
                }
                context.AddAction("编辑待办", () => owner.EditItem(item), "edit");
                if (!string.IsNullOrEmpty(item.FromNote))
                    context.AddAction("打开来源便签", () => Program.AppContext.AddNewForm(item.FromNote), "open-note");
                context.AddAction("删除待办", () => owner.ConfirmDeleteItem(item), "trash", danger: true, separatorBefore: true);
                context.Opening += (s, e) => owner.HideTimeTip();
                ContextMenuStrip = context;

                MouseWheel += owner.GlobalMouseWheel;
            }

            internal void UpdateSlot(CardSlot next)
            {
                if (slot == next) return;
                slot = next;
                Invalidate();
            }

            internal void PrepareDpiLayout()
            {
                measuredTextW = -1;
                moreButton.IconScaleOverride = owner.s;
            }

            private void SetHover(bool value)
            {
                if (hovered == value) return;
                hovered = value;
                if (moreButton.Visible != value) moreButton.Visible = value;
                SyncMoreBackColor();
                Invalidate();
            }

            private Color ActiveRowFill()
            {
                var p = owner.dp;
                if (Item.Done) return hovered ? DesktopPalette.Mix(p.Surface, p.TodoCardSurface, 0.7f) : DesktopPalette.Mix(p.Surface, p.TodoCardSurface, 0.48f);
                if (Item.Priority == TodoPriority.Urgent) return hovered ? p.TodoUrgentRowHover : p.TodoUrgentRow;
                if (Item.Priority == TodoPriority.Important) return hovered ? p.TodoImportantRowHover : p.TodoImportantRow;
                return hovered ? DesktopPalette.Mix(p.TodoCardSurface, p.Accent, 0.035f) : p.TodoCardSurface;
            }

            private void SyncMoreBackColor()
            {
                moreButton.Theme = owner.th;
                moreButton.BackColor = ActiveRowFill();
            }

            public void FitWidth(int w, int y)
            {
                if (Item.Done)
                {
                    int compactH = owner.Dpi(34);
                    int cbSize = owner.Dpi(15);
                    checkBoxRect = new Rectangle(owner.Dpi(12), (compactH - cbSize) / 2, cbSize, cbSize);
                    checkHitRect = Rectangle.Inflate(checkBoxRect, owner.Dpi(6), owner.Dpi(6));
                    dueHitRect = Rectangle.Empty;
                    sourceHitRect = Rectangle.Empty;
                    moreButton.IconScaleOverride = owner.s;
                    moreButton.SetBounds(Math.Max(0, w - owner.Dpi(11) - owner.Dpi(22)), (compactH - owner.Dpi(18)) / 2, owner.Dpi(22), owner.Dpi(18));
                    SyncMoreBackColor();
                    SetBounds(0, y, w, compactH);
                    return;
                }

                int padTop = owner.Dpi(10);
                int padBottom = owner.Dpi(10);
                int textLeft = owner.Dpi(36);
                int rightReserve = owner.Dpi(44);
                int textW = Math.Max(owner.Dpi(60), w - textLeft - rightReserve);

                if (textW != measuredTextW)
                {
                    measuredTextW = textW;
                    wrappedLines.Clear();
                    truncated = WrapMaxLines(previewText, owner.fCard, textW, 4, wrappedLines);
                    owner.actionTips.SetToolTip(this, truncated ? "双击查看完整待办" : null);
                }

                int cb = owner.Dpi(15);
                checkBoxRect = new Rectangle(owner.Dpi(12), padTop + Math.Max(0, (owner.fCard.Height - cb) / 2), cb, cb);
                checkHitRect = Rectangle.Inflate(checkBoxRect, owner.Dpi(6), owner.Dpi(6));

                moreButton.IconScaleOverride = owner.s;
                moreButton.SetBounds(Math.Max(0, w - owner.Dpi(10) - owner.Dpi(22)), padTop - owner.Dpi(1), owner.Dpi(22), owner.Dpi(18));
                SyncMoreBackColor();

                int lineH = owner.fCard.Height;
                int linesH = Math.Max(1, wrappedLines.Count) * lineH;
                int curY = padTop + linesH;

                bool hasMeta = Item.Due.HasValue || Item.Repeat != RepeatRule.None || !string.IsNullOrEmpty(Item.FromNoteTitle);
                dueHitRect = Rectangle.Empty;
                sourceHitRect = Rectangle.Empty;

                if (hasMeta)
                {
                    int metaTop = curY + owner.Dpi(5);
                    int metaH = owner.fChip.Height + owner.Dpi(4);
                    int mx = textLeft;
                    int maxRight = w - owner.Dpi(12);

                    if (Item.Due.HasValue)
                    {
                        string dueStr = FormatDueText(Item);
                        int dw = TextRenderer.MeasureText(dueStr, owner.fChip, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width + (Item.IsOverdue ? owner.Dpi(10) : 0);
                        dueHitRect = new Rectangle(mx, metaTop, Math.Min(dw, Math.Max(20, maxRight - mx)), metaH);
                        mx = dueHitRect.Right + owner.Dpi(8);
                    }
                    if (Item.Repeat != RepeatRule.None)
                    {
                        string rep = TodoStore.RepeatLabel(Item.Repeat);
                        int rw = owner.Dpi(14) + TextRenderer.MeasureText(rep, owner.fChip, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width;
                        mx += rw + owner.Dpi(8);
                    }
                    if (!string.IsNullOrEmpty(Item.FromNoteTitle) && mx < maxRight - owner.Dpi(20))
                    {
                        string src = Item.FromNoteTitle;
                        int sw = Math.Min(owner.Dpi(13) + TextRenderer.MeasureText(src, owner.fChip, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width, maxRight - mx);
                        sourceHitRect = new Rectangle(mx, metaTop, sw, metaH);
                    }
                    curY = metaTop + metaH;
                }

                SetBounds(0, y, w, curY + padBottom);
            }

            private static string FormatDueText(TodoItem item)
            {
                if (!item.Due.HasValue) return "";
                DateTime d = item.Due.Value;
                string prefix = item.IsOverdue ? "已逾期 " : "";
                if (d.Date == DateTime.Today) return prefix + "今天 " + d.ToString("HH:mm", CultureInfo.InvariantCulture);
                if (d.Date == DateTime.Today.AddDays(1)) return prefix + "明天 " + d.ToString("HH:mm", CultureInfo.InvariantCulture);
                if (d.Year == DateTime.Today.Year) return prefix + d.ToString("M月d日 HH:mm", CultureInfo.InvariantCulture);
                return prefix + d.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            }

            private static bool WrapMaxLines(string text, Font font, int maxWidth, int maxLines, List<string> output)
            {
                if (string.IsNullOrEmpty(text) || maxWidth <= 0)
                {
                    output.Add("");
                    return false;
                }
                string[] paras = text.Split('\n');
                for (int p = 0; p < paras.Length; p++)
                {
                    string para = paras[p];
                    if (para.Length == 0)
                    {
                        if (output.Count < maxLines) output.Add("");
                        continue;
                    }
                    int start = 0;
                    while (start < para.Length)
                    {
                        if (output.Count >= maxLines) return true;
                        if (output.Count == maxLines - 1)
                        {
                            string rem = para.Substring(start);
                            int fit = FitLen(rem, 0, rem.Length, font, maxWidth);
                            bool overflow = fit < rem.Length || p < paras.Length - 1;
                            if (overflow)
                            {
                                int stop = Math.Max(1, fit - 1);
                                if (char.IsHighSurrogate(rem[stop - 1]) && stop > 1) stop--;
                                output.Add(rem.Substring(0, stop).TrimEnd() + "…");
                                return true;
                            }
                            output.Add(rem);
                            return false;
                        }
                        int len = FitLen(para, start, para.Length - start, font, maxWidth);
                        output.Add(para.Substring(start, len));
                        start += len;
                        while (start < para.Length && para[start] == ' ') start++;
                    }
                }
                return false;
            }

            private static int FitLen(string text, int start, int maxLen, Font font, int maxWidth)
            {
                if (TextRenderer.MeasureText(text.Substring(start, maxLen), font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width <= maxWidth)
                    return maxLen;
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

            protected override void OnMouseEnter(EventArgs e)
            {
                base.OnMouseEnter(e);
                SetHover(true);
                owner.pendingTipCard = this;
                owner.hoverTipTimer.Stop();
                owner.hoverTipTimer.Start();
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                if (!ClientRectangle.Contains(PointToClient(Cursor.Position)))
                {
                    SetHover(false);
                    if (owner.pendingTipCard == this) owner.HideTimeTip();
                }
                hoverCheck = hoverDue = hoverSource = false;
                Cursor = Cursors.Default;
                Invalidate();
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (owner.pendingTipCard != this)
                {
                    owner.pendingTipCard = this;
                    owner.hoverTipTimer.Stop();
                    owner.hoverTipTimer.Start();
                }
                bool hc = checkHitRect.Contains(e.Location);
                bool hd = !Item.Done && !dueHitRect.IsEmpty && dueHitRect.Contains(e.Location);
                bool hs = !sourceHitRect.IsEmpty && sourceHitRect.Contains(e.Location);
                Cursor = hc || hd || hs ? Cursors.Hand : Cursors.Default;
                if (hc != hoverCheck || hd != hoverDue || hs != hoverSource)
                {
                    hoverCheck = hc;
                    hoverDue = hd;
                    hoverSource = hs;
                    Invalidate();
                }
            }

            protected override void OnMouseClick(MouseEventArgs e)
            {
                base.OnMouseClick(e);
                owner.HideTimeTip();
                if (e.Button != MouseButtons.Left) return;
                if (checkHitRect.Contains(e.Location))
                {
                    owner.CompleteWithToast(Item);
                    return;
                }
                if (!Item.Done && !dueHitRect.IsEmpty && dueHitRect.Contains(e.Location))
                {
                    owner.AskDue(Item);
                    return;
                }
                if (!sourceHitRect.IsEmpty && sourceHitRect.Contains(e.Location) && !string.IsNullOrEmpty(Item.FromNote))
                {
                    Program.AppContext.AddNewForm(Item.FromNote);
                }
            }

            protected override void OnMouseDoubleClick(MouseEventArgs e)
            {
                base.OnMouseDoubleClick(e);
                owner.HideTimeTip();
                if (e.Button != MouseButtons.Left) return;
                if (checkHitRect.Contains(e.Location) || dueHitRect.Contains(e.Location) || sourceHitRect.Contains(e.Location)) return;
                owner.EditItem(Item);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                var p = owner.dp;
                g.Clear(p.Surface);
                if (Width < 8 || Height < 8) return;

                g.SmoothingMode = SmoothingMode.AntiAlias;
                bool roundTop = slot == CardSlot.Single || slot == CardSlot.First;
                bool roundBottom = slot == CardSlot.Single || slot == CardSlot.Last;
                int rad = owner.Dpi(10);
                var rect = new Rectangle(0, 0, Width - 1, Height - (roundBottom ? 1 : 0));

                Color fillCol = ActiveRowFill();
                using (var path = ContainerPath(rect, rad, roundTop, roundBottom))
                {
                    using (var fill = new SolidBrush(fillCol)) g.FillPath(fill, path);

                    if (!Item.Done && (Item.Priority == TodoPriority.Urgent || Item.Priority == TodoPriority.Important))
                    {
                        var save = g.Save();
                        g.SetClip(path, CombineMode.Intersect);
                        Color railCol = Item.Priority == TodoPriority.Urgent ? p.TodoUrgentRail : p.TodoImportantRail;
                        using (var railBrush = new SolidBrush(railCol))
                            g.FillRectangle(railBrush, 0, 0, owner.Dpi(3), Height);
                        g.Restore(save);
                    }

                    // Perimeter lines for iOS grouped look
                    using (var linePen = new Pen(Item.Id == owner.flashId ? p.Accent : (hovered ? p.TodoHoverBorder : p.TodoCardLine), Item.Id == owner.flashId ? 1.8f : 1f))
                    {
                        if (roundTop && roundBottom)
                        {
                            g.DrawPath(linePen, path);
                        }
                        else
                        {
                            g.DrawPath(linePen, path);
                            if (!roundBottom)
                            {
                                using (var innerFill = new SolidBrush(fillCol))
                                    g.FillRectangle(innerFill, 1, Height - 1, Width - 2, 1);
                                using (var sep = new Pen(p.TodoRowSeparator))
                                    g.DrawLine(sep, owner.Dpi(12), Height - 1, Width - owner.Dpi(12), Height - 1);
                            }
                            if (!roundTop)
                            {
                                using (var innerFill = new SolidBrush(fillCol))
                                    g.FillRectangle(innerFill, 1, 0, Width - 2, 1);
                            }
                        }
                    }
                }

                // Draw checkbox
                float cbRad = Math.Max(2f, 3.5f * owner.s);
                using (var cbPath = ToolIconButton.RoundedPath(checkBoxRect, (int)Math.Round(cbRad)))
                {
                    if (Item.Done)
                    {
                        using (var fill = new SolidBrush(p.TodoCheckDoneFill)) g.FillPath(fill, cbPath);
                        using (var pen = new Pen(p.TodoCheckDoneBorder, 1.2f)) g.DrawPath(pen, cbPath);
                        var inner = RectangleF.Inflate(checkBoxRect, -2.5f * owner.s, -2.5f * owner.s);
                        ToolIconButton.DrawVectorGlyph(g, "check", inner, p.Accent, 1.8f);
                    }
                    else
                    {
                        if (hoverCheck)
                        {
                            using (var hoverFill = new SolidBrush(p.Tint)) g.FillPath(hoverFill, cbPath);
                        }
                        using (var pen = new Pen(hoverCheck ? p.Accent : p.TodoCheckBorder, 1.4f)) g.DrawPath(pen, cbPath);
                    }
                }

                if (Item.Done)
                {
                    string doneTime = (Item.DoneAt ?? Item.Created).Date == DateTime.Today
                        ? (Item.DoneAt ?? Item.Created).ToString("HH:mm", CultureInfo.InvariantCulture)
                        : (Item.DoneAt ?? Item.Created).ToString("M月d日", CultureInfo.InvariantCulture);
                    int timeW = hovered ? owner.Dpi(26) : TextRenderer.MeasureText(g, doneTime, owner.fChip, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width + owner.Dpi(6);
                    var txtRect = new Rectangle(owner.Dpi(36), 0, Math.Max(20, Width - owner.Dpi(36) - owner.Dpi(12) - timeW), Height);
                    TextRenderer.DrawText(g, previewText.Replace("\n", " "), owner.fCard, txtRect, p.SettingsMuted,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
                    if (!hovered)
                    {
                        var tmRect = new Rectangle(Width - owner.Dpi(12) - timeW, 0, timeW, Height);
                        TextRenderer.DrawText(g, doneTime, owner.fChip, tmRect, p.SettingsMuted,
                            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                    }
                    return;
                }

                // Active task lines (max 4, no strikethrough)
                int padTop = owner.Dpi(10);
                int lineH = owner.fCard.Height;
                int textLeft = owner.Dpi(36);
                int textW = Math.Max(owner.Dpi(40), Width - textLeft - owner.Dpi(44));
                for (int i = 0; i < wrappedLines.Count && i < 4; i++)
                {
                    var lr = new Rectangle(textLeft, padTop + i * lineH, textW, lineH);
                    TextRenderer.DrawText(g, wrappedLines[i], owner.fCard, lr, p.Ink,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                }

                // Top-right priority & pin glyphs (hidden when hovered so '...' button occupies corner cleanly)
                if (!hovered)
                {
                    int gx = Width - owner.Dpi(12);
                    int gy = padTop + Math.Max(0, (lineH - owner.Dpi(13)) / 2);
                    int gs = owner.Dpi(13);
                    if (Item.Priority != TodoPriority.Normal)
                    {
                        gx -= gs;
                        Color priCol = Item.Priority == TodoPriority.Urgent ? p.Danger : p.Caution;
                        string priGlyph = Item.Priority == TodoPriority.Urgent ? "urgent" : "flag";
                        ToolIconButton.DrawVectorGlyph(g, priGlyph, new RectangleF(gx, gy, gs, gs), priCol, 1.7f);
                        gx -= owner.Dpi(4);
                    }
                    if (Item.Pinned)
                    {
                        gx -= gs;
                        ToolIconButton.DrawVectorGlyph(g, "pinned", new RectangleF(gx, gy, gs, gs), p.Accent, 1.7f);
                    }
                }

                // Meta line: due date / repeat / source note
                if (!dueHitRect.IsEmpty)
                {
                    string dueText = FormatDueText(Item);
                    if (Item.IsOverdue)
                    {
                        using (var pill = Rounded(dueHitRect, owner.Dpi(4)))
                        using (var fill = new SolidBrush(p.DangerTint))
                            g.FillPath(fill, pill);
                        TextRenderer.DrawText(g, dueText, owner.fChip, dueHitRect, p.Danger,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                    }
                    else
                    {
                        Color dueInk = hoverDue || Item.Due.Value.Date == DateTime.Today ? p.Accent : p.SettingsMuted;
                        TextRenderer.DrawText(g, dueText, owner.fChip, dueHitRect, dueInk,
                            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                    }
                }

                if (Item.Repeat != RepeatRule.None)
                {
                    int rx = dueHitRect.IsEmpty ? textLeft : dueHitRect.Right + owner.Dpi(8);
                    int ry = padTop + Math.Max(1, wrappedLines.Count) * lineH + owner.Dpi(5);
                    int rh = owner.fChip.Height + owner.Dpi(4);
                    int iconSz = owner.Dpi(11);
                    ToolIconButton.DrawVectorGlyph(g, "repeat", new RectangleF(rx, ry + (rh - iconSz) / 2f, iconSz, iconSz), p.SettingsMuted, 1.4f);
                    TextRenderer.DrawText(g, TodoStore.RepeatLabel(Item.Repeat), owner.fChip,
                        new Rectangle(rx + iconSz + owner.Dpi(3), ry, owner.Dpi(60), rh), p.SettingsMuted,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                }

                if (!sourceHitRect.IsEmpty)
                {
                    int iconSz = owner.Dpi(11);
                    Color srcInk = hoverSource ? p.Accent : p.SettingsMuted;
                    ToolIconButton.DrawVectorGlyph(g, "open-note", new RectangleF(sourceHitRect.X, sourceHitRect.Y + (sourceHitRect.Height - iconSz) / 2f, iconSz, iconSz), srcInk, 1.3f);
                    var labelRect = new Rectangle(sourceHitRect.X + iconSz + owner.Dpi(3), sourceHitRect.Y, Math.Max(10, sourceHitRect.Width - iconSz - owner.Dpi(3)), sourceHitRect.Height);
                    TextRenderer.DrawText(g, Item.FromNoteTitle, owner.fChip, labelRect, srcInk,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && !IsDisposed)
                {
                    context?.Dispose();
                    owner.actionTips.SetToolTip(this, null);
                }
                base.Dispose(disposing);
            }
        }

        private void GlobalMouseWheel(object sender, MouseEventArgs e)
        {
            if (e is HandledMouseEventArgs handled)
            {
                if (handled.Handled) return;
                handled.Handled = true;
            }
            if (e.Delta == 0) return;
            HideTimeTip();
            wheelRemainder -= e.Delta * Dpi(42) / 120.0;
            int pixels = (int)wheelRemainder;
            wheelRemainder -= pixels;
            SetScrollOffset(scrollOffset + pixels);
        }

        private sealed class WheelPanel : Panel
        {
            private readonly TodoListForm owner;
            public WheelPanel(TodoListForm owner)
            {
                this.owner = owner;
                DoubleBuffered = true;
                SetStyle(ControlStyles.ResizeRedraw, true);
            }
            protected override void OnMouseWheel(MouseEventArgs e) => owner.GlobalMouseWheel(this, e);
        }
    }
}
