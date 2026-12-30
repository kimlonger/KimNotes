using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using KimNotes.utils;

namespace KimNotes
{
    /// <summary>
    /// 对应 WPF NoteVersionsPanel：嵌入在便签列表窗口内的本地历史版本时间线、纯文本预览与安全恢复视图。
    /// </summary>
    internal sealed class NoteVersionsView : UserControl
    {
        private NoteTheme theme;
        private DesktopPalette palette;
        private string notePath;
        private string noteTitle;

        private readonly List<NoteLocalVersion> versions = new List<NoteLocalVersion>();
        private readonly Dictionary<string, string> textCache = new Dictionary<string, string>(StringComparer.Ordinal);
        private NoteLocalVersion selectedVersion;
        private bool hasMore;
        private int timelineScroll;
        private int hoveredIndex = -1;

        private readonly Panel headerBar;
        private readonly Label lblHeader;
        private readonly Label lblSubTitle;
        private readonly Button btnLoadMore;
        private readonly TimelinePanel timelinePanel;
        private readonly ScrollIndicator timelineIndicator;
        private readonly PreviewCard previewCard;
        private readonly Label lblPreviewHeader;
        private readonly Button btnCopyFull;
        private readonly TextBox txtPreview;
        private readonly Panel footerBar;
        private readonly FlatActionButton btnBack;
        private readonly FlatActionButton btnRestore;
        private readonly ToolTip tip = new ToolTip { InitialDelay = 250, AutoPopDelay = 12000 };

        private Font fTitle, fSub, fRow, fSmall, fBtn;
        private int tooltipIndex = -1;

        internal event Action CloseRequested;
        internal event Action<string> Restored;

        internal NoteVersionsView(NoteTheme theme)
        {
            this.theme = NoteTheme.Resolve((theme ?? NoteTheme.Current()).Id);
            palette = DesktopPalette.For(this.theme);

            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            DoubleBuffered = true;

            fTitle = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
            fSub = new Font("Microsoft YaHei UI", 8.5f);
            fRow = new Font("Microsoft YaHei UI", 9f);
            fSmall = new Font("Microsoft YaHei UI", 8.2f);
            fBtn = new Font("Microsoft YaHei UI", 9f);

            headerBar = new Panel { Height = Dpi(42) };
            lblHeader = new Label
            {
                Text = "历史版本",
                AutoSize = false,
                Font = fTitle,
                TextAlign = ContentAlignment.MiddleLeft
            };
            lblSubTitle = new Label
            {
                Text = "",
                AutoSize = false,
                Font = fSub,
                AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft
            };
            btnLoadMore = new Button
            {
                Text = "加载更早版本",
                AutoSize = false,
                FlatStyle = FlatStyle.Flat,
                Font = fSmall,
                Cursor = Cursors.Hand,
                TabStop = true,
                Visible = false
            };
            btnLoadMore.FlatAppearance.BorderSize = 0;
            btnLoadMore.Click += (s, e) => LoadMore();
            headerBar.Controls.AddRange(new Control[] { lblHeader, lblSubTitle, btnLoadMore });

            timelinePanel = new TimelinePanel(this);
            timelineIndicator = new ScrollIndicator(pos =>
            {
                timelineScroll = pos;
                SyncTimelineScroll();
                timelinePanel.Invalidate();
            });
            timelineIndicator.MouseWheel += (s, e) => HandleTimelineWheel(e.Delta);

            previewCard = new PreviewCard(this);
            lblPreviewHeader = new Label
            {
                Text = "版本内容",
                AutoSize = false,
                Font = fSmall,
                TextAlign = ContentAlignment.MiddleLeft
            };
            btnCopyFull = new Button
            {
                Text = "复制全文",
                AutoSize = false,
                FlatStyle = FlatStyle.Flat,
                Font = fSmall,
                Cursor = Cursors.Hand,
                TabStop = true
            };
            btnCopyFull.FlatAppearance.BorderSize = 0;
            btnCopyFull.Click += (s, e) => CopyPreviewText();
            txtPreview = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                WordWrap = true,
                ScrollBars = ScrollBars.Vertical,
                BorderStyle = BorderStyle.None,
                Font = fRow,
                TabStop = true
            };
            previewCard.Controls.AddRange(new Control[] { lblPreviewHeader, btnCopyFull, txtPreview });

            footerBar = new Panel { Height = Dpi(38) };
            btnBack = new FlatActionButton("返回列表", false, fBtn, () => CloseRequested?.Invoke());
            btnRestore = new FlatActionButton("恢复此版本", true, fBtn, RestoreSelected);
            footerBar.Controls.AddRange(new Control[] { btnBack, btnRestore });

            Controls.AddRange(new Control[] { headerBar, timelinePanel, timelineIndicator, previewCard, footerBar });

            ApplyPalette();
            Resize += (s, e) => ArrangeLayout();
            ArrangeLayout();
        }

        private int Dpi(int v) => (int)Math.Round(v * (IsHandleCreated ? DeviceDpi / 96f : UiDpi.Factor));

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                CloseRequested?.Invoke();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        internal void ApplyTheme(NoteTheme next)
        {
            theme = NoteTheme.Resolve((next ?? NoteTheme.Current()).Id);
            palette = DesktopPalette.For(theme);
            ApplyPalette();
        }

        private void ApplyPalette()
        {
            BackColor = palette.Surface;
            headerBar.BackColor = palette.Surface;
            footerBar.BackColor = palette.Surface;

            lblHeader.ForeColor = palette.Ink;
            lblSubTitle.ForeColor = palette.SettingsMuted;
            btnLoadMore.BackColor = palette.Surface;
            btnLoadMore.ForeColor = palette.Accent;
            btnLoadMore.FlatAppearance.MouseOverBackColor = palette.Tint;

            timelinePanel.BackColor = palette.Surface;
            previewCard.BackColor = palette.Surface;
            lblPreviewHeader.ForeColor = palette.SettingsMuted;
            btnCopyFull.BackColor = palette.Field;
            btnCopyFull.ForeColor = palette.Accent;
            btnCopyFull.FlatAppearance.MouseOverBackColor = palette.Tint;
            txtPreview.BackColor = palette.Field;
            txtPreview.ForeColor = palette.Ink;

            btnBack.ApplyPalette(palette);
            btnRestore.ApplyPalette(palette);
            SyncTimelineScroll();
            Invalidate(true);
        }

        internal void LoadNote(string path, string title)
        {
            notePath = path;
            noteTitle = string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(path) : title;
            lblSubTitle.Text = noteTitle;
            versions.Clear();
            textCache.Clear();
            selectedVersion = null;
            hasMore = false;
            timelineScroll = 0;
            hoveredIndex = -1;
            tooltipIndex = -1;

            LoadPage(null);
            if (versions.Count > 0) SelectVersion(versions[0]);
            else
            {
                txtPreview.Text = "";
                UpdateButtons();
            }
            ArrangeLayout();
            timelinePanel.Invalidate();
        }

        private void LoadMore()
        {
            if (versions.Count == 0 || string.IsNullOrEmpty(notePath)) return;
            LoadPage(versions[versions.Count - 1].Key);
            ArrangeLayout();
            timelinePanel.Invalidate();
        }

        private void LoadPage(string before)
        {
            var batch = NoteLocalHistory.Read(notePath, before);
            versions.AddRange(batch);
            if (batch.Length == NoteLocalHistory.PageSize)
            {
                string lastKey = batch[batch.Length - 1].Key;
                hasMore = NoteLocalHistory.Read(notePath, lastKey).Length > 0;
            }
            else
            {
                hasMore = false;
            }
            btnLoadMore.Visible = hasMore;
        }

        private void SelectVersion(NoteLocalVersion version)
        {
            selectedVersion = version;
            if (version != null)
            {
                if (!textCache.TryGetValue(version.Key, out string text))
                {
                    text = ReadSnapshotPlainText(version.Key);
                    textCache[version.Key] = text;
                }
                txtPreview.Text = text.Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
                txtPreview.SelectionStart = 0;
                txtPreview.SelectionLength = 0;
            }
            else
            {
                txtPreview.Text = "";
            }
            UpdateButtons();
            timelinePanel.Invalidate();
        }

        private string ReadSnapshotPlainText(string key)
        {
            try
            {
                string snapshotPath = NoteLocalHistory.Resolve(notePath, key);
                using (var rtf = new RichTextBox { Visible = false })
                {
                    try
                    {
                        using (var previewStream = new MemoryStream())
                        {
                            using (var source = Storage.OpenSnapshot(snapshotPath))
                                new RtfPreview(source).CopyTo(previewStream);
                            previewStream.Position = 0;
                            rtf.LoadFile(previewStream, RichTextBoxStreamType.RichText);
                            return rtf.Text;
                        }
                    }
                    catch (ArgumentException)
                    {
                        return File.ReadAllText(snapshotPath);
                    }
                }
            }
            catch (Exception error)
            {
                Program.LogError(error);
                return "（无法读取此版本内容）";
            }
        }

        private void CopyPreviewText()
        {
            string text = txtPreview.Text ?? "";
            if (text.Length == 0) return;
            try
            {
                Clipboard.SetText(text);
                FloatingNotice.ShowNotice("已复制到剪贴板", FindForm());
            }
            catch (System.Runtime.InteropServices.ExternalException) { }
        }

        private void RestoreSelected()
        {
            if (selectedVersion == null || string.IsNullOrEmpty(notePath)) return;
            Form owner = FindForm();
            bool confirmed = ThemedDialog.Confirm(
                owner,
                "恢复历史版本",
                "将用此历史版本覆盖当前便签内容（当前内容会先自动保留一份备份）。确定恢复吗？",
                confirmLabel: "恢复",
                destructive: false,
                cancelLabel: "取消",
                theme: theme);
            if (!confirmed) return;

            try
            {
                string snapshot = NoteLocalHistory.Resolve(notePath, selectedVersion.Key);
                NoteLocalHistory.ApplyRestore(notePath, snapshot, () =>
                    Storage.Write(notePath, temp => File.Copy(snapshot, temp, true)));

                string fullPath = Path.GetFullPath(notePath);
                foreach (var openNote in Application.OpenForms.OfType<note>().ToArray())
                {
                    if (!openNote.IsDisposed && string.Equals(openNote.FilePath, fullPath, StringComparison.OrdinalIgnoreCase))
                        openNote.ReloadFromDisk();
                }

                Storage.NotifyNotesChanged();
                FloatingNotice.ShowNotice("已恢复历史版本", owner);
                Restored?.Invoke(notePath);
            }
            catch (Exception error)
            {
                Program.LogError(error);
                ThemedDialog.ShowInfo("恢复失败", error.Message, owner, theme);
            }
        }

        private void UpdateButtons()
        {
            bool hasSelection = selectedVersion != null;
            btnCopyFull.Enabled = hasSelection && !string.IsNullOrEmpty(txtPreview.Text);
            btnRestore.Enabled = hasSelection;
        }

        private void ArrangeLayout()
        {
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            if (w <= 0 || h <= 0) return;

            int topH = Dpi(40);
            headerBar.SetBounds(0, 0, w, topH);
            int loadW = hasMore ? Dpi(86) : 0;
            lblHeader.SetBounds(0, 0, Dpi(72), Dpi(22));
            btnLoadMore.SetBounds(Math.Max(Dpi(74), w - loadW), 0, loadW, Dpi(22));
            lblSubTitle.SetBounds(0, Dpi(21), w, Dpi(17));

            int footH = Dpi(34);
            footerBar.SetBounds(0, Math.Max(topH + Dpi(60), h - footH), w, footH);
            int btnGap = Dpi(8);
            int backW = Math.Max(Dpi(82), (w - btnGap) * 42 / 100);
            int restoreW = Math.Max(Dpi(82), w - btnGap - backW);
            btnBack.SetBounds(0, Dpi(2), backW, Dpi(30));
            btnRestore.SetBounds(backW + btnGap, Dpi(2), restoreW, Dpi(30));

            int middleTop = headerBar.Bottom + Dpi(6);
            int middleAvail = Math.Max(Dpi(80), footerBar.Top - Dpi(8) - middleTop);
            int previewH = Math.Min(Dpi(124), Math.Max(Dpi(92), middleAvail * 46 / 100));
            int gap = Dpi(8);
            int timelineH = Math.Max(Dpi(56), middleAvail - previewH - gap);

            int indW = Dpi(8);
            timelinePanel.SetBounds(0, middleTop, Math.Max(40, w - indW), timelineH);
            timelineIndicator.SetBounds(timelinePanel.Right, middleTop + Dpi(4), indW, Math.Max(10, timelineH - Dpi(8)));

            previewCard.SetBounds(0, timelinePanel.Bottom + gap, w, Math.Max(Dpi(60), footerBar.Top - Dpi(8) - (timelinePanel.Bottom + gap)));
            int padX = Dpi(10);
            lblPreviewHeader.SetBounds(padX, Dpi(7), Dpi(80), Dpi(18));
            btnCopyFull.SetBounds(previewCard.Width - padX - Dpi(60), Dpi(5), Dpi(60), Dpi(22));
            int textTop = Dpi(28);
            txtPreview.SetBounds(padX, textTop, Math.Max(20, previewCard.Width - padX * 2),
                Math.Max(Dpi(24), previewCard.Height - textTop - Dpi(8)));

            SyncTimelineScroll();
        }

        private int RowHeight => Dpi(28);
        private int TimelineExtent => versions.Count * RowHeight + Dpi(8);

        private void SyncTimelineScroll()
        {
            int page = Math.Max(0, timelinePanel.Height - Dpi(2));
            int extent = TimelineExtent;
            int max = Math.Max(0, extent - page);
            timelineScroll = Math.Max(0, Math.Min(timelineScroll, max));
            timelineIndicator.Sync(extent, page, timelineScroll, theme, palette.Surface);
        }

        private void HandleTimelineWheel(int delta)
        {
            if (delta == 0) return;
            timelineScroll -= (int)Math.Round(Dpi(42) * delta / 120.0);
            SyncTimelineScroll();
            timelinePanel.Invalidate();
        }

        private int RowIndexAt(Point pt)
        {
            int padY = Dpi(4);
            int relY = pt.Y - padY + timelineScroll;
            if (relY < 0) return -1;
            int idx = relY / RowHeight;
            return idx >= 0 && idx < versions.Count ? idx : -1;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                tip.Dispose();
                foreach (var font in new[] { fTitle, fSub, fRow, fSmall, fBtn }) font?.Dispose();
            }
            base.Dispose(disposing);
        }

        private sealed class TimelinePanel : Control
        {
            private readonly NoteVersionsView owner;

            internal TimelinePanel(NoteVersionsView owner)
            {
                this.owner = owner;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                    ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                DoubleBuffered = true;
            }

            protected override void OnMouseWheel(MouseEventArgs e) => owner.HandleTimelineWheel(e.Delta);

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                int idx = owner.RowIndexAt(e.Location);
                Cursor = idx >= 0 ? Cursors.Hand : Cursors.Default;
                if (owner.hoveredIndex != idx)
                {
                    owner.hoveredIndex = idx;
                    Invalidate();
                }
                if (idx != owner.tooltipIndex)
                {
                    owner.tooltipIndex = idx;
                    if (idx >= 0)
                    {
                        var v = owner.versions[idx];
                        string full = v.SavedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                        owner.tip.SetToolTip(this, full);
                    }
                    else
                    {
                        owner.tip.SetToolTip(this, null);
                    }
                }
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                if (owner.hoveredIndex != -1)
                {
                    owner.hoveredIndex = -1;
                    Invalidate();
                }
                owner.tooltipIndex = -1;
                owner.tip.SetToolTip(this, null);
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left) return;
                int idx = owner.RowIndexAt(e.Location);
                if (idx >= 0 && idx < owner.versions.Count)
                    owner.SelectVersion(owner.versions[idx]);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                var p = owner.palette;
                g.Clear(p.Surface);
                if (Width < 8 || Height < 8) return;

                g.SmoothingMode = SmoothingMode.AntiAlias;
                var box = new Rectangle(0, 0, Width - 1, Height - 1);
                int r = owner.Dpi(8);
                using (var outline = ToolIconButton.RoundedPath(box, r))
                {
                    using (var fill = new SolidBrush(p.Field)) g.FillPath(fill, outline);
                    using (var border = new Pen(p.Line)) g.DrawPath(border, outline);

                    if (owner.versions.Count == 0)
                    {
                        string empty = Storage.Incognito ? "无痕模式下不保留历史版本" : "暂无本地历史版本";
                        TextRenderer.DrawText(g, empty, owner.fSub, box, p.SettingsMuted,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                        return;
                    }

                    var clipSave = g.Save();
                    g.SetClip(outline, CombineMode.Intersect);
                    int padY = owner.Dpi(4);
                    int rowH = owner.RowHeight;
                    int railX = owner.Dpi(16);
                    int dotSize = Math.Max(5, owner.Dpi(7));
                    Color selBg = DesktopPalette.Mix(p.Field, p.Accent, p.Dark ? 0.24f : 0.12f);
                    Color hovBg = p.SettingsRowHover;

                    int firstTop = padY - owner.timelineScroll;
                    int lastCenter = firstTop + (owner.versions.Count - 1) * rowH + rowH / 2;
                    int firstCenter = firstTop + rowH / 2;
                    if (owner.versions.Count > 1)
                    {
                        using (var railPen = new Pen(p.Line, 1f))
                            g.DrawLine(railPen, railX, Math.Max(0, firstCenter), railX, Math.Min(Height, lastCenter));
                    }

                    for (int i = 0; i < owner.versions.Count; i++)
                    {
                        int y = firstTop + i * rowH;
                        if (y + rowH < 0) continue;
                        if (y > Height) break;

                        var ver = owner.versions[i];
                        bool isSel = ReferenceEquals(ver, owner.selectedVersion);
                        bool isHov = i == owner.hoveredIndex;

                        var rowBounds = new Rectangle(owner.Dpi(4), y + owner.Dpi(1), Width - owner.Dpi(8), rowH - owner.Dpi(2));
                        if (isSel || isHov)
                        {
                            using (var rowPath = ToolIconButton.RoundedPath(rowBounds, owner.Dpi(5)))
                            using (var fill = new SolidBrush(isSel ? selBg : DesktopPalette.Over(p.Field, hovBg)))
                                g.FillPath(fill, rowPath);
                        }

                        int cy = y + rowH / 2;
                        var dotRect = new RectangleF(railX - dotSize / 2f, cy - dotSize / 2f, dotSize, dotSize);
                        using (var dotBrush = new SolidBrush(isSel || i == 0 ? p.Accent : p.Line))
                            g.FillEllipse(dotBrush, dotRect);

                        string label = ver.SavedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                        if (i == 0) label += "  ·  最新";
                        var textRect = new Rectangle(railX + owner.Dpi(12), y, Width - railX - owner.Dpi(20), rowH);
                        TextRenderer.DrawText(g, label, owner.fRow, textRect, isSel ? p.Ink : (i == 0 ? p.Ink : p.SettingsMuted),
                            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                    }
                    g.Restore(clipSave);
                    using (var border = new Pen(p.Line)) g.DrawPath(border, outline);
                }
            }
        }

        private sealed class PreviewCard : Panel
        {
            private readonly NoteVersionsView owner;

            internal PreviewCard(NoteVersionsView owner)
            {
                this.owner = owner;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                    ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                DoubleBuffered = true;
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                var p = owner.palette;
                e.Graphics.Clear(p.Surface);
                if (Width < 6 || Height < 6) return;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var box = new Rectangle(0, 0, Width - 1, Height - 1);
                using (var outline = ToolIconButton.RoundedPath(box, owner.Dpi(8)))
                {
                    using (var fill = new SolidBrush(p.Field)) e.Graphics.FillPath(fill, outline);
                    using (var pen = new Pen(p.Line)) e.Graphics.DrawPath(pen, outline);
                }
            }
        }

        private sealed class FlatActionButton : Control
        {
            private readonly bool primary;
            private readonly Action click;
            private DesktopPalette palette;
            private bool hover, pressed;

            internal FlatActionButton(string text, bool primary, Font font, Action onClick)
            {
                Text = text;
                this.primary = primary;
                Font = font;
                click = onClick;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                    ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                DoubleBuffered = true;
                Cursor = Cursors.Hand;
                TabStop = true;
                MouseEnter += (s, e) => { hover = true; Invalidate(); };
                MouseLeave += (s, e) => { hover = false; pressed = false; Invalidate(); };
                MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) { pressed = true; Invalidate(); } };
                MouseUp += (s, e) =>
                {
                    bool fire = pressed && Enabled && ClientRectangle.Contains(e.Location);
                    pressed = false;
                    Invalidate();
                    if (fire) click?.Invoke();
                };
            }

            internal void ApplyPalette(DesktopPalette p)
            {
                palette = p;
                Invalidate();
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                e.Graphics.Clear(palette?.Surface ?? Color.White);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                if (palette == null || Width < 4 || Height < 4) return;
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int r = Math.Min((int)Math.Round(7 * (DeviceDpi / 96f)), Math.Min(Width, Height) / 2);
                var box = new Rectangle(0, 0, Width - 1, Height - 1);

                Color fill, fg, border;
                if (primary)
                {
                    fill = !Enabled ? DesktopPalette.Mix(palette.Surface, palette.Accent, 0.35f)
                        : pressed ? DesktopPalette.Mix(palette.Accent, Color.Black, 0.14f)
                        : hover ? DesktopPalette.Mix(palette.Accent, Color.Black, 0.06f)
                        : palette.Accent;
                    fg = palette.PrimaryInk;
                    border = fill;
                }
                else
                {
                    fill = pressed ? palette.Tint : hover ? DesktopPalette.Over(palette.Field, palette.ToolHover) : palette.Field;
                    fg = Enabled ? palette.Ink : palette.SettingsMuted;
                    border = palette.Line;
                }

                using (var path = ToolIconButton.RoundedPath(box, r))
                {
                    using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                    if (!primary) using (var pen = new Pen(border)) g.DrawPath(pen, path);
                }
                TextRenderer.DrawText(g, Text, Font, ClientRectangle, fg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }
    }
}
