using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;
using KimNotes.utils;

namespace KimNotes
{
    public partial class note
    {
        internal static Rectangle AdjacentTo(Rectangle anchor, Size size, Rectangle work, int gap)
        {
            int x = anchor.Right + gap;
            if (x + size.Width > work.Right) x = anchor.Left - gap - size.Width;
            x = Math.Max(work.Left, Math.Min(x, work.Right - size.Width));
            int y = Math.Max(work.Top, Math.Min(anchor.Top, work.Bottom - size.Height));
            return new Rectangle(x, y, Math.Min(size.Width, work.Width), Math.Min(size.Height, work.Height));
        }

        /// <summary>
        /// 对应 WPF NoteFormatPanel + NoteColorPicker：218 DIP 宽圆角面板、内联自选色视图、50 DIP 列表预览、开关样式。
        /// </summary>
        private sealed class FormatPalette : Form
        {
            private readonly note source;
            private readonly Font ui = new Font("Microsoft YaHei UI", 9f);
            private readonly Font boldUi = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            private readonly Font semiBoldUi = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            private readonly Panel header;
            private readonly Panel pageContainer;
            private readonly Panel mainView;
            private InlineColorView colorView;

            private readonly Label sizeLabel;
            private readonly FormatChoiceButton smallerBtn, largerBtn, boldBtn, clearBtn;
            private readonly SwatchTile[] swatches = new SwatchTile[8];
            private readonly PillSwitch listSwitch;
            private readonly FormatChoiceButton[] lists = new FormatChoiceButton[5];
            private readonly PillSwitch carrySwitch;
            private readonly Panel rule1 = new Panel(), rule2 = new Panel(), rule3 = new Panel();
            private readonly Label sizeCaption = new Label { Text = "字体大小", AutoSize = true };
            private readonly Label listCaption = new Label { Text = "项目符号", AutoSize = true };
            private readonly Label carryCaption = new Label { Text = "换行沿用格式", AutoSize = true };
            private readonly ToolTip tip = new ToolTip { InitialDelay = 160, ReshowDelay = 160, ShowAlways = true };

            private bool changing;
            private bool followQueued;
            private bool moving;
            private Size? manualOffset;
            private Point previousLocation;
            private readonly int gap;

            internal FormatPalette(note owner)
            {
                source = owner;
                var t = owner.Palette;
                var screen = Screen.FromControl(owner);
                float scale = UiDpi.FactorForScreen(screen);
                int P(int px) => (int)Math.Round(px * scale);

                Font = ui;
                Text = "文本格式";
                AutoScaleMode = AutoScaleMode.None;
                TopMost = owner.TopMost;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                DoubleBuffered = true;
                gap = P(6);

                header = FormChrome.Apply(this, Text, false, null, t.Chrome, t.ChromeText, null, false);
                header.Height = P(31);

                pageContainer = new Panel { Dock = DockStyle.Fill };
                mainView = new Panel { Dock = DockStyle.Fill };
                pageContainer.Controls.Add(mainView);
                Controls.Add(pageContainer);
                pageContainer.BringToFront();

                smallerBtn = new FormatChoiceButton("−", () => { owner.ChangeSize(owner.CurrentFontPixels() - 1); RefreshFromEditor(); })
                    { Font = new Font("Microsoft YaHei UI", 12f), AccessibleName = "减小字号" };
                largerBtn = new FormatChoiceButton("+", () => { owner.ChangeSize(owner.CurrentFontPixels() + 1); RefreshFromEditor(); })
                    { Font = new Font("Microsoft YaHei UI", 12f), AccessibleName = "增大字号" };
                sizeLabel = new Label { TextAlign = ContentAlignment.MiddleCenter, Font = ui, AccessibleName = "字体大小" };

                mainView.Controls.Add(sizeCaption);
                mainView.Controls.Add(smallerBtn);
                mainView.Controls.Add(sizeLabel);
                mainView.Controls.Add(largerBtn);
                mainView.Controls.Add(rule1);

                for (int i = 0; i < 7; i++)
                {
                    int idx = i;
                    var tile = new SwatchTile(idx, false) { AccessibleName = NoteStyle.ColorNames[idx] };
                    tip.SetToolTip(tile, NoteStyle.ColorNames[idx]);
                    tile.Click += (s, e) =>
                    {
                        var sw = owner.Palette.Dark ? NoteStyle.DarkColors : NoteStyle.Colors;
                        owner.ChangeInk(idx == 0 ? owner.DefaultInk : sw[idx]);
                        RefreshFromEditor();
                    };
                    swatches[i] = tile;
                    mainView.Controls.Add(tile);
                }

                var customTile = new SwatchTile(7, true) { AccessibleName = "自选颜色" };
                tip.SetToolTip(customTile, "自选颜色");
                customTile.Click += (s, e) => OpenInlineColorPicker();
                swatches[7] = customTile;
                mainView.Controls.Add(customTile);

                boldBtn = new FormatChoiceButton("加粗", () => { owner.ToggleEffect(BoldFlag); RefreshFromEditor(); })
                    { Font = boldUi, IsActionPill = true };
                clearBtn = new FormatChoiceButton("清除文字格式", () => { owner.ClearFormatting(); RefreshFromEditor(); })
                    { Font = ui, IsActionPill = true };
                mainView.Controls.Add(boldBtn);
                mainView.Controls.Add(clearBtn);
                mainView.Controls.Add(rule2);

                listSwitch = new PillSwitch { AccessibleName = "项目符号" };
                listSwitch.Toggled += () =>
                {
                    owner.ToggleList(listSwitch.Checked ? owner.style.ListStyle : -1);
                    RefreshFromEditor();
                };
                mainView.Controls.Add(listCaption);
                mainView.Controls.Add(listSwitch);

                string[][] previews =
                {
                    new[] { "•", "•", "•" },
                    new[] { "1.", "2.", "3." },
                    new[] { "一、", "二、", "三、" },
                    new[] { "(1)", "(2)", "(3)" },
                    new[] { "☐", "☐", "☐" }
                };
                for (int i = 0; i < 5; i++)
                {
                    int idx = i;
                    lists[i] = new FormatChoiceButton(NoteStyle.ListNames[i], () => { owner.ToggleList(idx); RefreshFromEditor(); })
                    {
                        PreviewMarkers = previews[i],
                        IsCommaPreview = i == 2,
                        AccessibleName = NoteStyle.ListNames[i]
                    };
                    tip.SetToolTip(lists[i], NoteStyle.ListNames[i]);
                    mainView.Controls.Add(lists[i]);
                }

                mainView.Controls.Add(rule3);
                carrySwitch = new PillSwitch { AccessibleName = "换行沿用格式" };
                carrySwitch.Toggled += () => { if (!changing) owner.continueStyle = carrySwitch.Checked; };
                string carryHint = "开启后，回车沿用上一行的字号、颜色、加粗等文字格式。\n关闭后，回车恢复普通正文样式（列表仍会继续）。";
                tip.SetToolTip(carryCaption, carryHint);
                tip.SetToolTip(carrySwitch, carryHint);
                mainView.Controls.Add(carryCaption);
                mainView.Controls.Add(carrySwitch);

                LayoutControls(scale);
                Bounds = AdjacentTo(owner.Bounds, Size, screen.WorkingArea, gap);
                ApplyPalette(t);
                FormChrome.ApplyWindowCorners(this, 9, scale);
                Shown += (s, e) => source.UpdateFormatButtons();
                source.LocationChanged += QueueFollow;
                source.SizeChanged += QueueFollow;
                source.VisibleChanged += QueueFollow;
            }

            protected override bool ShowWithoutActivation => true;
            protected override CreateParams CreateParams => FormChrome.WithShadow(base.CreateParams);

            private void LayoutControls(float scale)
            {
                int P(int px) => (int)Math.Round(px * scale);
                int w = P(218);
                int padX = P(9);
                int innerW = w - padX * 2;
                int y = P(6);

                sizeCaption.Font = semiBoldUi;
                sizeCaption.Location = new Point(padX + P(5), y + P(4));
                largerBtn.Bounds = new Rectangle(w - padX - P(24), y + P(1), P(24), P(26));
                sizeLabel.Bounds = new Rectangle(largerBtn.Left - P(26), y + P(1), P(26), P(26));
                smallerBtn.Bounds = new Rectangle(sizeLabel.Left - P(24), y + P(1), P(24), P(26));
                y += P(28) + P(5);

                rule1.Bounds = new Rectangle(padX + P(4), y, innerW - P(8), 1);
                y += 1 + P(5);

                int swW = innerW / 8;
                int swX = padX + (innerW - swW * 8) / 2;
                for (int i = 0; i < 8; i++)
                    swatches[i].Bounds = new Rectangle(swX + i * swW, y, swW, P(27));
                y += P(27) + P(5);

                int halfGap = P(6);
                int btnW = (innerW - P(6) - halfGap) / 2;
                boldBtn.Bounds = new Rectangle(padX + P(3), y, btnW, P(24));
                clearBtn.Bounds = new Rectangle(boldBtn.Right + halfGap, y, btnW, P(24));
                y += P(24) + P(6);

                rule2.Bounds = new Rectangle(padX + P(4), y, innerW - P(8), 1);
                y += 1 + P(5);

                listCaption.Font = semiBoldUi;
                listCaption.Location = new Point(padX + P(5), y + P(5));
                listSwitch.Bounds = new Rectangle(w - padX - P(44), y, P(44), P(28));
                y += P(28) + P(2);

                int symW = (innerW - P(4) * 4) / 5;
                int symX = padX + (innerW - (symW * 5 + P(4) * 4)) / 2;
                for (int i = 0; i < 5; i++)
                    lists[i].Bounds = new Rectangle(symX + i * (symW + P(4)), y, symW, P(50));
                y += P(50) + P(6);

                rule3.Bounds = new Rectangle(padX + P(4), y, innerW - P(8), 1);
                y += 1 + P(5);

                carryCaption.Font = semiBoldUi;
                carryCaption.Location = new Point(padX + P(5), y + P(5));
                carrySwitch.Bounds = new Rectangle(w - padX - P(44), y, P(44), P(28));
                y += P(28) + P(8);

                ClientSize = new Size(w, header.Height + y);
            }

            private void RefreshFromEditor() => source.UpdateFormatButtons();

            private void OpenInlineColorPicker()
            {
                var current = source.richTextBox1.SelectionColor;
                if (current.IsEmpty) current = source.DefaultInk;

                colorView?.Dispose();
                colorView = new InlineColorView(source.Palette, current,
                    chosen =>
                    {
                        CloseInlineColorPicker();
                        source.ChangeInk(chosen);
                        RefreshFromEditor();
                    },
                    CloseInlineColorPicker,
                    preview => source.PreviewInk(preview));
                mainView.Visible = false;
                colorView.Dock = DockStyle.Fill;
                pageContainer.Controls.Add(colorView);
                colorView.BringToFront();
            }

            private void CloseInlineColorPicker()
            {
                source.PreviewInk(null);
                if (colorView != null)
                {
                    pageContainer.Controls.Remove(colorView);
                    colorView.Dispose();
                    colorView = null;
                }
                mainView.Visible = true;
            }

            private void QueueFollow(object sender, EventArgs e)
            {
                if (IsDisposed || Disposing || source.IsDisposed || source.Disposing) return;
                if (!source.Visible || source.WindowState == FormWindowState.Minimized || source.IsCollapsed)
                {
                    if (Visible) Hide();
                    return;
                }
                if (moving || followQueued || !source.IsHandleCreated) return;
                followQueued = true;
                source.BeginInvoke(new Action(() =>
                {
                    followQueued = false;
                    if (moving || IsDisposed || Disposing || source.IsDisposed || source.Disposing ||
                        !source.Visible || source.WindowState == FormWindowState.Minimized || source.IsCollapsed) return;
                    var work = Screen.FromControl(source).WorkingArea;
                    var next = manualOffset.HasValue
                        ? CardPlacement.StayInside(new Rectangle(source.Location + manualOffset.Value, Size), work)
                        : AdjacentTo(source.Bounds, Size, work, gap);
                    if (Location != next.Location) Location = next.Location;
                    if (!Visible) Show(source);
                }));
            }

            protected override void OnResizeBegin(EventArgs e)
            {
                moving = true;
                previousLocation = Location;
                base.OnResizeBegin(e);
            }

            protected override void OnResizeEnd(EventArgs e)
            {
                base.OnResizeEnd(e);
                moving = false;
                if (Location != previousLocation) manualOffset = new Size(Left - source.Left, Top - source.Top);
            }

            internal void ApplyPalette(NoteTheme t)
            {
                var p = DesktopPalette.For(t);
                BackColor = p.Surface;
                ForeColor = p.Ink;
                pageContainer.BackColor = p.Surface;
                mainView.BackColor = p.Surface;
                FormChrome.ApplyHeaderTheme(header, t);

                sizeCaption.ForeColor = listCaption.ForeColor = carryCaption.ForeColor = sizeLabel.ForeColor = p.Ink;
                rule1.BackColor = rule2.BackColor = rule3.BackColor = Color.FromArgb(165, p.Line);

                smallerBtn.ApplyPalette(t, p);
                largerBtn.ApplyPalette(t, p);
                boldBtn.ApplyPalette(t, p);
                clearBtn.ApplyPalette(t, p);
                listSwitch.ApplyPalette(p);
                carrySwitch.ApplyPalette(p);
                foreach (var sw in swatches) sw.ApplyPalette(t, p, source.DefaultInk);
                foreach (var l in lists) l.ApplyPalette(t, p);
                colorView?.ApplyPalette(t, p);
                Invalidate(true);
            }

            internal void Sync(int pixels, Color ink, bool heavy, int list, bool follow)
            {
                changing = true;
                try
                {
                    sizeLabel.Text = pixels > 0 ? pixels.ToString(CultureInfo.InvariantCulture) : "—";
                    smallerBtn.Enabled = pixels <= 0 || pixels > NoteStyle.MinSize;
                    largerBtn.Enabled = pixels <= 0 || pixels < NoteStyle.MaxSize;
                    boldBtn.Selected = heavy;
                    for (int i = 0; i < lists.Length; i++) lists[i].Selected = list == i;
                    listSwitch.Checked = list >= 0;
                    carrySwitch.Checked = follow;

                    var t = source.Palette;
                    var swColors = t.Dark ? NoteStyle.DarkColors : NoteStyle.Colors;
                    int activeIdx = ink.IsEmpty || ink.ToArgb() == source.DefaultInk.ToArgb() ? 0 : -1;
                    if (activeIdx < 0)
                    {
                        for (int i = 1; i < swColors.Length; i++)
                            if (swColors[i].ToArgb() == ink.ToArgb()) { activeIdx = i; break; }
                    }
                    if (activeIdx < 0) activeIdx = 7;
                    for (int i = 0; i < swatches.Length; i++) swatches[i].Selected = i == activeIdx;
                }
                finally { changing = false; }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                FormChrome.DrawWindowEdge(e.Graphics, ClientSize, source.Palette);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    source.PreviewInk(null);
                    if (source != null)
                    {
                        source.LocationChanged -= QueueFollow;
                        source.SizeChanged -= QueueFollow;
                        source.VisibleChanged -= QueueFollow;
                    }
                    tip.Dispose();
                    ui.Dispose();
                    boldUi.Dispose();
                    semiBoldUi.Dispose();
                    smallerBtn.Font?.Dispose();
                    largerBtn.Font?.Dispose();
                }
                base.Dispose(disposing);
            }

            private sealed class FormatChoiceButton : Control
            {
                private readonly Action click;
                private DesktopPalette palette;
                private NoteTheme theme;
                private bool hovered, pressed, selected;
                internal bool IsActionPill;
                internal string[] PreviewMarkers;
                internal bool IsCommaPreview;

                internal bool Selected
                {
                    get => selected;
                    set { if (selected == value) return; selected = value; Invalidate(); }
                }

                internal FormatChoiceButton(string label, Action click)
                {
                    Text = label;
                    this.click = click;
                    Cursor = Cursors.Hand;
                    TabStop = true;
                    SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
                    MouseEnter += (s, e) => { hovered = true; Invalidate(); };
                    MouseLeave += (s, e) => { hovered = false; pressed = false; Invalidate(); };
                    MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) { pressed = true; Invalidate(); } };
                    MouseUp += (s, e) =>
                    {
                        bool fire = pressed && ClientRectangle.Contains(e.Location);
                        pressed = false;
                        Invalidate();
                        if (fire && Enabled) this.click?.Invoke();
                    };
                }

                internal void ApplyPalette(NoteTheme t, DesktopPalette p)
                {
                    theme = t;
                    palette = p;
                    Invalidate();
                }

                protected override void OnPaint(PaintEventArgs e)
                {
                    if (palette == null) return;
                    var g = e.Graphics;
                    g.Clear(palette.Surface);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    float s = DeviceDpi / 96f;

                    Color fill = Color.Transparent;
                    if (selected) fill = Color.FromArgb(palette.Dark ? 56 : 38, palette.Accent);
                    else if (IsActionPill) fill = palette.ToolHover;

                    if (Enabled && (hovered || pressed))
                        fill = pressed ? palette.ToolPressed : DesktopPalette.Over(fill.A == 0 ? palette.Surface : fill, palette.ToolHover);

                    var rect = new Rectangle(0, 0, Width - 1, Height - 1);
                    using (var path = ToolIconButton.RoundedPath(rect, (int)Math.Round(5 * s)))
                    {
                        if (fill.A > 0) using (var fb = new SolidBrush(fill)) g.FillPath(fb, path);
                        if (Focused) using (var pen = new Pen(palette.Accent)) g.DrawPath(pen, path);
                        else if (IsActionPill) using (var pen = new Pen(Color.FromArgb(140, palette.Line))) g.DrawPath(pen, path);
                    }

                    Color fg = !Enabled ? Color.FromArgb(115, palette.Ink)
                        : selected ? palette.Accent : palette.Ink;

                    if (PreviewMarkers != null)
                    {
                        using (var linePen = new Pen(Color.FromArgb(215, palette.Icon), Math.Max(1f, 1.2f * s)))
                        using (var previewFont = new Font("Microsoft YaHei UI", IsCommaPreview ? 7f : 7.5f))
                        {
                            int rowH = (int)Math.Round(14 * s);
                            int top = (Height - rowH * 3) / 2;
                            int padX = (int)Math.Round(4 * s);
                            for (int i = 0; i < 3; i++)
                            {
                                int ry = top + i * rowH;
                                string m = PreviewMarkers[i];
                                Size mSz = TextRenderer.MeasureText(g, m, previewFont, Size.Empty, TextFormatFlags.NoPadding);
                                int mW = Math.Min((int)Math.Round(17 * s), mSz.Width);
                                TextRenderer.DrawText(g, m, previewFont, new Rectangle(padX, ry, mW + 2, rowH), fg,
                                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                                int lx = padX + mW + (IsCommaPreview ? 0 : (int)Math.Round(2 * s));
                                int lr = Width - padX - (i == 2 ? (int)Math.Round(4 * s) : 0);
                                if (lr > lx + 3) g.DrawLine(linePen, lx, ry + rowH / 2f, lr, ry + rowH / 2f);
                            }
                        }
                        return;
                    }

                    TextRenderer.DrawText(g, Text, Font, ClientRectangle, fg,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                }
            }

            private sealed class SwatchTile : Control
            {
                private readonly int index;
                private readonly bool isRainbow;
                private NoteTheme theme;
                private DesktopPalette palette;
                private Color defaultInk;
                private bool hovered, selected;

                internal bool Selected
                {
                    get => selected;
                    set { if (selected == value) return; selected = value; Invalidate(); }
                }

                internal SwatchTile(int index, bool isRainbow)
                {
                    this.index = index;
                    this.isRainbow = isRainbow;
                    Cursor = Cursors.Hand;
                    TabStop = true;
                    SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
                    MouseEnter += (s, e) => { hovered = true; Invalidate(); };
                    MouseLeave += (s, e) => { hovered = false; Invalidate(); };
                }

                internal void ApplyPalette(NoteTheme t, DesktopPalette p, Color defInk)
                {
                    theme = t;
                    palette = p;
                    defaultInk = defInk;
                    Invalidate();
                }

                protected override void OnPaint(PaintEventArgs e)
                {
                    if (palette == null) return;
                    var g = e.Graphics;
                    g.Clear(palette.Surface);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    float s = DeviceDpi / 96f;

                    if ((index == 0 && selected) || hovered || Focused)
                    {
                        Color bg = index == 0 && selected ? Color.FromArgb(palette.Dark ? 56 : 38, palette.Accent) : palette.ToolHover;
                        using (var hp = ToolIconButton.RoundedPath(new Rectangle(0, 0, Width - 1, Height - 1), (int)Math.Round(5 * s)))
                        using (var hb = new SolidBrush(bg))
                            g.FillPath(hb, hp);
                    }

                    int sz = (int)Math.Round((isRainbow ? 21 : 16) * s);
                    var rect = new Rectangle((Width - sz) / 2, (Height - sz) / 2, sz, sz);

                    if (index == 0)
                    {
                        using (var f = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold))
                            TextRenderer.DrawText(g, "A", f, ClientRectangle, selected ? palette.Accent : defaultInk,
                                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                        return;
                    }

                    if (isRainbow)
                    {
                        using (var ring = ToolIconButton.RoundedPath(rect, (int)Math.Round(6 * s)))
                        {
                            if (selected) using (var pen = new Pen(palette.Accent)) g.DrawPath(pen, ring);
                            int inSz = (int)Math.Round(16 * s);
                            var inRect = new Rectangle((Width - inSz) / 2, (Height - inSz) / 2, inSz, inSz);
                            using (var path = ToolIconButton.RoundedPath(inRect, (int)Math.Round(4 * s)))
                            {
                                var st = g.Save();
                                g.SetClip(path);
                                StyleColors.Rainbow(g, Rectangle.Inflate(inRect, 1, 1));
                                g.Restore(st);
                            }
                        }
                        return;
                    }

                    var sw = (theme?.Dark == true ? NoteStyle.DarkColors : NoteStyle.Colors)[index];
                    using (var path = ToolIconButton.RoundedPath(rect, (int)Math.Round(4 * s)))
                    using (var fb = new SolidBrush(sw))
                        g.FillPath(fb, path);

                    if (selected)
                    {
                        Color mark = index != 6 && palette.Dark ? palette.Surface : Color.White;
                        using (var f = new Font("Segoe UI Symbol", 8.5f, FontStyle.Bold))
                            TextRenderer.DrawText(g, "✓", f, rect, mark,
                                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    }
                }
            }

            private sealed class PillSwitch : Control
            {
                private DesktopPalette palette;
                private bool isChecked, hovering, pressed;
                internal event Action Toggled;

                internal bool Checked
                {
                    get => isChecked;
                    set { if (isChecked == value) return; isChecked = value; Invalidate(); }
                }

                internal PillSwitch()
                {
                    Cursor = Cursors.Hand;
                    TabStop = true;
                    SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
                    MouseEnter += (s, e) => { hovering = true; Invalidate(); };
                    MouseLeave += (s, e) => { hovering = false; pressed = false; Invalidate(); };
                    MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) { pressed = true; Invalidate(); } };
                    MouseUp += (s, e) =>
                    {
                        bool fire = pressed && ClientRectangle.Contains(e.Location);
                        pressed = false;
                        Invalidate();
                        if (fire) { Checked = !Checked; Toggled?.Invoke(); }
                    };
                }

                internal void ApplyPalette(DesktopPalette p) { palette = p; Invalidate(); }

                protected override void OnPaint(PaintEventArgs e)
                {
                    if (palette == null) return;
                    var g = e.Graphics;
                    g.Clear(palette.Surface);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    float s = DeviceDpi / 96f;

                    if (hovering || pressed || Focused)
                    {
                        var focusRect = new Rectangle(1, 1, Width - 3, Height - 3);
                        using (var fp = ToolIconButton.RoundedPath(focusRect, (int)Math.Round(13 * s)))
                        {
                            if (hovering || pressed)
                                using (var fb = new SolidBrush(pressed ? palette.ToolPressed : palette.ToolHover)) g.FillPath(fb, fp);
                            if (Focused)
                                using (var pen = new Pen(palette.Accent)) g.DrawPath(pen, fp);
                        }
                    }

                    int tw = (int)Math.Round(34 * s);
                    int th = (int)Math.Round(18 * s);
                    int tx = (Width - tw) / 2;
                    int ty = (Height - th) / 2;
                    using (var trackPath = ToolIconButton.RoundedPath(new Rectangle(tx, ty, tw, th), th / 2))
                    using (var trackBrush = new SolidBrush(isChecked ? palette.Accent : Color.FromArgb(102, palette.Icon)))
                        g.FillPath(trackBrush, trackPath);

                    int knob = (int)Math.Round(14 * s);
                    int margin = (th - knob) / 2;
                    int kx = isChecked ? tx + tw - knob - margin : tx + margin;
                    int ky = ty + margin;
                    using (var kb = new SolidBrush(palette.Surface))
                        g.FillEllipse(kb, kx, ky, knob, knob);
                }
            }

            private sealed class InlineColorView : Panel
            {
                private readonly NoteTheme theme;
                private DesktopPalette palette;
                private readonly Action<Color> apply;
                private readonly Action cancel;
                private readonly Action<Color?> preview;
                private readonly TextBox hexBox;
                private readonly FormatChoiceButton backBtn, okBtn;
                private Rectangle fieldRect, hueRect, chipRect;
                private float hue, sat, val;
                private bool draggingField, draggingHue, updating;
                private Color chosen;

                internal InlineColorView(NoteTheme theme, Color initial, Action<Color> apply, Action cancel, Action<Color?> preview)
                {
                    this.theme = theme;
                    palette = DesktopPalette.For(theme);
                    this.apply = apply;
                    this.cancel = cancel;
                    this.preview = preview;
                    DoubleBuffered = true;

                    hexBox = new TextBox
                    {
                        BorderStyle = BorderStyle.None,
                        MaxLength = 7,
                        CharacterCasing = CharacterCasing.Upper,
                        Font = new Font("Consolas", 10f),
                        AccessibleName = "颜色值 #RRGGBB"
                    };
                    hexBox.TextChanged += (s, e) =>
                    {
                        if (updating) return;
                        Color parsed = NoteStyle.Parse(hexBox.Text.StartsWith("#", StringComparison.Ordinal) ? hexBox.Text : "#" + hexBox.Text);
                        okBtn.Enabled = !parsed.IsEmpty;
                        if (!parsed.IsEmpty) SetFromRgb(parsed, updateCode: false);
                        else preview?.Invoke(null);
                    };
                    hexBox.KeyDown += (s, e) =>
                    {
                        if (e.KeyCode == Keys.Enter && okBtn.Enabled) { e.Handled = true; e.SuppressKeyPress = true; apply(chosen); }
                        else if (e.KeyCode == Keys.Escape) { e.Handled = true; e.SuppressKeyPress = true; cancel(); }
                    };

                    backBtn = new FormatChoiceButton("取消", cancel) { IsActionPill = true, Font = new Font("Microsoft YaHei UI", 9f) };
                    okBtn = new FormatChoiceButton("确定", () => apply(chosen)) { IsActionPill = true, Font = new Font("Microsoft YaHei UI", 9f) };
                    Controls.Add(hexBox);
                    Controls.Add(backBtn);
                    Controls.Add(okBtn);

                    LayoutParts();
                    SetFromRgb(initial, updateCode: true);
                    ApplyPalette(theme, palette);
                }

                internal void ApplyPalette(NoteTheme t, DesktopPalette p)
                {
                    palette = p;
                    BackColor = p.Surface;
                    hexBox.BackColor = p.Surface;
                    hexBox.ForeColor = p.Ink;
                    backBtn.ApplyPalette(t, p);
                    okBtn.ApplyPalette(t, p);
                    Invalidate();
                }

                private void LayoutParts()
                {
                    float s = DeviceDpi / 96f;
                    int P(int v) => (int)Math.Round(v * s);
                    int padX = P(9);
                    int w = P(218) - padX * 2;
                    int y = P(6);

                    fieldRect = new Rectangle(padX, y, w, P(102));
                    y = fieldRect.Bottom + P(8);
                    hueRect = new Rectangle(padX, y, w, P(12));
                    y = hueRect.Bottom + P(8);

                    chipRect = new Rectangle(padX, y, P(25), P(25));
                    int boxX = chipRect.Right + P(7);
                    hexBox.Bounds = new Rectangle(boxX + P(6), y + (P(26) - hexBox.Font.Height) / 2, w - (boxX - padX) - P(10), hexBox.Font.Height);
                    y = chipRect.Bottom + P(10);

                    int btnW = (w - P(8)) / 2;
                    backBtn.Bounds = new Rectangle(padX, y, btnW, P(26));
                    okBtn.Bounds = new Rectangle(backBtn.Right + P(8), y, btnW, P(26));
                }

                private void SetFromRgb(Color c, bool updateCode)
                {
                    hue = c.GetHue() / 360f;
                    float max = Math.Max(c.R, Math.Max(c.G, c.B));
                    float min = Math.Min(c.R, Math.Min(c.G, c.B));
                    sat = max == 0 ? 0 : 1f - min / max;
                    val = max / 255f;
                    RefreshColor(updateCode);
                }

                private void RefreshColor(bool updateCode)
                {
                    Color hueColor = InkPickerHue(hue);
                    chosen = NoteTheme.Mix(Color.Black, NoteTheme.Mix(Color.White, hueColor, sat), val);
                    preview?.Invoke(chosen);
                    if (updateCode)
                    {
                        updating = true;
                        hexBox.Text = NoteStyle.Hex(chosen);
                        updating = false;
                        okBtn.Enabled = true;
                    }
                    Invalidate();
                }

                private static Color InkPickerHue(float h)
                {
                    int Channel(float offset) => (int)Math.Round(255 * Math.Min(1, Math.Max(0, Math.Abs((h * 6 + offset) % 6 - 3) - 1)));
                    return Color.FromArgb(Channel(0), Channel(4), Channel(2));
                }

                protected override void OnMouseDown(MouseEventArgs e)
                {
                    base.OnMouseDown(e);
                    if (e.Button != MouseButtons.Left) return;
                    if (fieldRect.Contains(e.Location)) { draggingField = true; Capture = true; Pick(e.Location); }
                    else if (Rectangle.Inflate(hueRect, 0, 4).Contains(e.Location)) { draggingHue = true; Capture = true; Pick(e.Location); }
                }

                protected override void OnMouseMove(MouseEventArgs e)
                {
                    base.OnMouseMove(e);
                    if (Capture && (draggingField || draggingHue)) Pick(e.Location);
                }

                protected override void OnMouseUp(MouseEventArgs e)
                {
                    draggingField = draggingHue = false;
                    Capture = false;
                    base.OnMouseUp(e);
                }

                private void Pick(Point pt)
                {
                    float Clamp(float v) => Math.Max(0f, Math.Min(1f, v));
                    if (draggingHue) hue = Clamp((pt.X - hueRect.Left) / (float)Math.Max(1, hueRect.Width - 1));
                    else
                    {
                        sat = Clamp((pt.X - fieldRect.Left) / (float)Math.Max(1, fieldRect.Width - 1));
                        val = 1f - Clamp((pt.Y - fieldRect.Top) / (float)Math.Max(1, fieldRect.Height - 1));
                    }
                    RefreshColor(true);
                }

                protected override void OnPaint(PaintEventArgs e)
                {
                    base.OnPaint(e);
                    var g = e.Graphics;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    float s = DeviceDpi / 96f;

                    using (var shade = new LinearGradientBrush(fieldRect, Color.White, InkPickerHue(hue), 0f))
                    using (var dark = new LinearGradientBrush(fieldRect, Color.FromArgb(0, 0, 0, 0), Color.Black, 90f))
                    {
                        g.FillRectangle(shade, fieldRect);
                        g.FillRectangle(dark, fieldRect);
                    }
                    using (var huePath = ToolIconButton.RoundedPath(hueRect, hueRect.Height / 2))
                    {
                        var st = g.Save();
                        g.SetClip(huePath);
                        StyleColors.Rainbow(g, hueRect);
                        g.Restore(st);
                    }

                    using (var chipPath = ToolIconButton.RoundedPath(chipRect, (int)Math.Round(5 * s)))
                    using (var cb = new SolidBrush(chosen))
                    using (var pen = new Pen(palette.Line))
                    {
                        g.FillPath(cb, chipPath);
                        g.DrawPath(pen, chipPath);
                    }

                    var hexFrame = new Rectangle(chipRect.Right + (int)Math.Round(7 * s), chipRect.Top,
                        fieldRect.Right - (chipRect.Right + (int)Math.Round(7 * s)) - 1, chipRect.Height);
                    using (var hexPath = ToolIconButton.RoundedPath(hexFrame, (int)Math.Round(5 * s)))
                    using (var pen = new Pen(palette.Line))
                        g.DrawPath(pen, hexPath);

                    float px = fieldRect.Left + sat * (fieldRect.Width - 1);
                    float py = fieldRect.Top + (1f - val) * (fieldRect.Height - 1);
                    float hx = hueRect.Left + hue * (hueRect.Width - 1);
                    float r = 5f * s;
                    using (var black = new Pen(Color.Black, 2f))
                    using (var white = new Pen(Color.White, 1.5f))
                    {
                        g.DrawEllipse(black, px - r, py - r, r * 2, r * 2);
                        g.DrawEllipse(white, px - r, py - r, r * 2, r * 2);
                        g.DrawRectangle(black, hx - 3, hueRect.Top - 2, 6, hueRect.Height + 4);
                        g.DrawRectangle(white, hx - 3, hueRect.Top - 2, 6, hueRect.Height + 4);
                    }
                }

                protected override void Dispose(bool disposing)
                {
                    if (disposing)
                    {
                        hexBox.Font?.Dispose();
                        backBtn.Font?.Dispose();
                        okBtn.Font?.Dispose();
                    }
                    base.Dispose(disposing);
                }
            }
        }
    }
}
