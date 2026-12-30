using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;
using KimNotes.utils;

namespace KimNotes
{
    /// <summary>
    /// 对应 WPF NoteQuickPanel：178 DIP 悬浮圆角面板（5x2 主题色板 + 透明度滑块 + 列表/设置）。
    /// </summary>
    internal sealed class NoteQuickPanel : Form
    {
        private const int PanelWidth = 178;
        private const int SwatchCols = 5;
        private const int SwatchCell = 28;
        private const int RowHeight = 30;

        private readonly Dictionary<int, SwatchButton> swatches = new Dictionary<int, SwatchButton>();
        private readonly Panel divider1 = new Panel();
        private readonly Panel divider2 = new Panel();
        private readonly Label opacityLabel = new Label();
        private readonly ValueResetButton opacityValueBtn = new ValueResetButton();
        private readonly WindowOpacityControl opacitySlider;
        private readonly ActionRowButton listRow;
        private readonly ActionRowButton settingsRow;
        private readonly ToolTip tip = new ToolTip { InitialDelay = 160, ReshowDelay = 160, ShowAlways = true };
        private readonly Font uiFont = new Font("Microsoft YaHei UI", 9.5f);
        private readonly Font smallFont = new Font("Microsoft YaHei UI", 8.6f);
        private readonly Font boldSmallFont = new Font("Microsoft YaHei UI", 8.6f, FontStyle.Bold);

        private NoteTheme theme;
        private DesktopPalette palette;
        private int activeThemeId = -1;
        private bool isCustomOpacity;
        private int defaultOpacity = 100;

        internal event Action ClosedPanel;

        protected override bool ShowWithoutActivation => false;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW
                return FormChrome.WithShadow(cp);
            }
        }

        internal NoteQuickPanel(Action<int> selectTheme, Action<int> previewOpacity, Action<int> commitOpacity,
            Action resetOpacity, Action showNotes, Action showSettings)
        {
            theme = NoteTheme.Current();
            palette = DesktopPalette.For(theme);

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            Font = uiFont;
            AccessibleName = "便签菜单";
            KeyPreview = true;

            foreach (int id in NoteTheme.SelectableIds)
            {
                var t = NoteTheme.All[id];
                var btn = new SwatchButton(t) { AccessibleName = t.Name };
                tip.SetToolTip(btn, t.Name);
                btn.Click += (s, e) => selectTheme(t.Id);
                swatches[id] = btn;
                Controls.Add(btn);
            }

            Controls.Add(divider1);

            opacityLabel.Text = "背景透明度";
            opacityLabel.AutoSize = true;
            opacityLabel.Font = smallFont;
            Controls.Add(opacityLabel);

            opacityValueBtn.Font = smallFont;
            opacityValueBtn.Click += (s, e) => { if (isCustomOpacity) resetOpacity?.Invoke(); };
            Controls.Add(opacityValueBtn);

            opacitySlider = new WindowOpacityControl(theme)
            {
                SliderOnly = true,
                AccessibleName = "背景透明度",
                Preview = v => previewOpacity?.Invoke(v),
                Commit = v => commitOpacity?.Invoke(v)
            };
            Controls.Add(opacitySlider);

            Controls.Add(divider2);

            listRow = new ActionRowButton("notes", "列表", () => { HidePanel(); showNotes?.Invoke(); }) { Font = uiFont };
            settingsRow = new ActionRowButton("gear", "设置", () => { HidePanel(); showSettings?.Invoke(); }) { Font = uiFont };
            Controls.Add(listRow);
            Controls.Add(settingsRow);

            KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape)
                {
                    e.Handled = true;
                    HidePanel();
                }
            };
            Deactivate += (s, e) => HidePanel();

            FormChrome.ApplyWindowCorners(this, 12);
            ApplyTheme(theme.Id);
            LayoutContents();
        }

        internal void ShowBelow(Form owner, Rectangle titleBarScreenRect)
        {
            if (IsDisposed) return;
            TopMost = owner == null || owner.TopMost;
            LayoutContents();
            float scale = owner != null ? owner.DeviceDpi / 96f : UiDpi.Factor;
            int inset = (int)Math.Round(7 * scale);
            int gap = (int)Math.Round(4 * scale);

            Rectangle wa = Screen.FromRectangle(titleBarScreenRect).WorkingArea;
            int x = titleBarScreenRect.Right - Width - inset;
            x = Math.Max(wa.Left + 4, Math.Min(x, wa.Right - Width - 4));
            int y = titleBarScreenRect.Bottom + gap;
            if (y + Height > wa.Bottom - 4)
                y = Math.Max(wa.Top + 4, titleBarScreenRect.Top - Height - gap);

            Location = new Point(x, y);
            if (!Visible)
            {
                if (owner != null && !owner.IsDisposed && owner.Visible) Show(owner);
                else Show();
            }
            Activate();
        }

        internal void HidePanel()
        {
            if (IsDisposed || !Visible) return;
            Hide();
            ClosedPanel?.Invoke();
        }

        internal void ApplyTheme(int themeId)
        {
            var resolved = NoteTheme.Resolve(themeId);
            if (activeThemeId == resolved.Id && palette != null) return;
            activeThemeId = resolved.Id;
            theme = resolved;
            palette = DesktopPalette.For(theme);

            BackColor = palette.Surface;
            Color hoverBg = theme.IsArtwork ? palette.Chrome : theme.Highlight;
            divider1.BackColor = palette.Line;
            divider2.BackColor = palette.Line;
            opacityLabel.ForeColor = palette.Icon;
            opacityLabel.BackColor = palette.Surface;

            opacityValueBtn.UpdateColors(palette.Surface, hoverBg, palette.Icon, palette.Accent);
            opacitySlider.Palette = theme;
            opacitySlider.SurfaceBackColor = palette.Surface;
            opacitySlider.Invalidate();

            foreach (var pair in swatches)
            {
                bool selected = pair.Key == resolved.Id;
                pair.Value.SetColors(palette.Surface, hoverBg, palette.Line, palette.Ink, selected);
            }

            listRow.SetColors(palette.Surface, hoverBg, palette.Icon, palette.Ink);
            settingsRow.SetColors(palette.Surface, hoverBg, palette.Icon, palette.Ink);
            Invalidate();
        }

        internal void UpdateOpacity(int effectiveOpacity, int fallbackOpacity, bool custom)
        {
            opacitySlider.ResetValue = fallbackOpacity;
            opacitySlider.SetValue(effectiveOpacity);
            string label = effectiveOpacity.ToString(CultureInfo.InvariantCulture) + "%";
            opacityValueBtn.Text = label;

            isCustomOpacity = custom;
            defaultOpacity = fallbackOpacity;
            opacityValueBtn.IsCustom = custom;
            opacityValueBtn.Font = custom ? boldSmallFont : smallFont;
            opacityValueBtn.Cursor = custom ? Cursors.Hand : Cursors.Arrow;
            tip.SetToolTip(opacityValueBtn, custom ? $"点击恢复默认（{fallbackOpacity}%）" : null);
            LayoutOpacityHeader();
        }

        private void LayoutContents()
        {
            float s = DeviceDpi / 96f;
            int P(int v) => (int)Math.Round(v * s);

            int w = P(PanelWidth);
            int pad = P(6);
            int gridPad = P(2);
            int cellW = (w - pad * 2 - gridPad * 2) / SwatchCols;
            int cellH = P(SwatchCell);

            int y = pad;
            int idx = 0;
            foreach (int id in NoteTheme.SelectableIds)
            {
                int col = idx % SwatchCols;
                int row = idx / SwatchCols;
                swatches[id].Bounds = new Rectangle(pad + gridPad + col * cellW, y + row * cellH, cellW, cellH);
                idx++;
            }
            y += cellH * 2 + P(4);

            divider1.Bounds = new Rectangle(pad + P(4), y, w - (pad + P(4)) * 2, 1);
            y += 1 + P(8);

            int opLeft = pad + P(10);
            int opWidth = w - opLeft * 2;
            opacityLabel.Location = new Point(opLeft, y);
            LayoutOpacityHeader(opLeft, opWidth, y);
            y += Math.Max(opacityLabel.Height, opacityValueBtn.Height) + P(2);

            opacitySlider.Bounds = new Rectangle(opLeft, y, opWidth, P(20));
            y += P(20) + P(9);

            divider2.Bounds = new Rectangle(pad + P(4), y, w - (pad + P(4)) * 2, 1);
            y += 1 + P(4);

            int rowH = P(RowHeight);
            listRow.Bounds = new Rectangle(pad, y, w - pad * 2, rowH);
            y += rowH + P(2);
            settingsRow.Bounds = new Rectangle(pad, y, w - pad * 2, rowH);
            y += rowH + pad;

            ClientSize = new Size(w, y);
        }

        private void LayoutOpacityHeader(int opLeft = -1, int opWidth = -1, int y = -1)
        {
            float s = DeviceDpi / 96f;
            int P(int v) => (int)Math.Round(v * s);
            if (opLeft < 0)
            {
                int w = ClientSize.Width > 0 ? ClientSize.Width : P(PanelWidth);
                opLeft = P(6 + 10);
                opWidth = w - opLeft * 2;
                y = opacityLabel.Top;
            }
            Size sz = TextRenderer.MeasureText(opacityValueBtn.Text, opacityValueBtn.Font, Size.Empty, TextFormatFlags.NoPadding);
            int bw = sz.Width + P(6);
            int bh = Math.Max(opacityLabel.Height, sz.Height + P(2));
            opacityValueBtn.Bounds = new Rectangle(opLeft + opWidth - bw, y, bw, bh);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            FormChrome.DrawWindowEdge(e.Graphics, ClientSize, theme);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                tip.Dispose();
                uiFont.Dispose();
                smallFont.Dispose();
                boldSmallFont.Dispose();
            }
            base.Dispose(disposing);
        }

        private sealed class SwatchButton : Control
        {
            private readonly NoteTheme swatchTheme;
            private Color surfaceBg, hoverBg, borderCol, checkCol;
            private bool selected, hovering;

            internal SwatchButton(NoteTheme swatchTheme)
            {
                this.swatchTheme = swatchTheme;
                Cursor = Cursors.Hand;
                TabStop = true;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
                MouseEnter += (s, e) => { hovering = true; Invalidate(); };
                MouseLeave += (s, e) => { hovering = false; Invalidate(); };
            }

            internal void SetColors(Color surface, Color hover, Color border, Color check, bool isSelected)
            {
                surfaceBg = surface;
                hoverBg = hover;
                borderCol = border;
                checkCol = check;
                selected = isSelected;
                BackColor = surface;
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(surfaceBg);
                g.SmoothingMode = SmoothingMode.AntiAlias;

                float s = DeviceDpi / 96f;
                int outer = Math.Min(Math.Min(Width, Height), (int)Math.Round(26 * s));
                int fillSize = (int)Math.Round(20 * s);
                int ox = (Width - outer) / 2;
                int oy = (Height - outer) / 2;

                if (hovering || Focused)
                {
                    using (var hp = ToolIconButton.RoundedPath(new Rectangle(ox, oy, outer - 1, outer - 1), (int)Math.Round(6 * s)))
                    using (var hb = new SolidBrush(hoverBg))
                        g.FillPath(hb, hp);
                }

                int fx = (Width - fillSize) / 2;
                int fy = (Height - fillSize) / 2;
                var fillRect = new Rectangle(fx, fy, fillSize, fillSize);
                int r = swatchTheme.IsArtwork ? (int)Math.Round(5 * s) : fillSize / 2;

                using (var path = ToolIconButton.RoundedPath(fillRect, r))
                {
                    if (swatchTheme.IsArtwork)
                    {
                        var bmp = ThemeArt.GetSwatchBitmap(swatchTheme);
                        if (bmp != null)
                        {
                            var st = g.Save();
                            g.SetClip(path);
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.DrawImage(bmp, fillRect);
                            g.Restore(st);
                        }
                    }
                    else
                    {
                        using (var fb = new SolidBrush(swatchTheme.Body)) g.FillPath(fb, path);
                    }
                    using (var pen = new Pen(borderCol)) g.DrawPath(pen, path);
                }

                if (selected)
                {
                    var st = g.Save();
                    g.TranslateTransform(ox, oy);
                    float sc = outer / 26f;
                    g.ScaleTransform(sc, sc);
                    Color markCol = swatchTheme.IsArtwork ? swatchTheme.Text : checkCol;
                    using (var pen = new Pen(markCol, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                        g.DrawLines(pen, new[] { new PointF(8f, 13f), new PointF(11.5f, 16.25f), new PointF(18f, 9.75f) });
                    g.Restore(st);
                }
            }
        }

        private sealed class ValueResetButton : Control
        {
            private Color bg, hoverBg, mutedFg, accentFg;
            private bool hovering;
            internal bool IsCustom;

            internal ValueResetButton()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
                MouseEnter += (s, e) => { hovering = true; Invalidate(); };
                MouseLeave += (s, e) => { hovering = false; Invalidate(); };
            }

            internal void UpdateColors(Color surface, Color hover, Color muted, Color accent)
            {
                bg = surface;
                hoverBg = hover;
                mutedFg = muted;
                accentFg = accent;
                BackColor = surface;
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(bg);
                if (IsCustom && hovering)
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    int r = Math.Max(2, (int)Math.Round(4 * DeviceDpi / 96f));
                    using (var path = ToolIconButton.RoundedPath(new Rectangle(0, 0, Width - 1, Height - 1), r))
                    using (var b = new SolidBrush(hoverBg))
                        g.FillPath(b, path);
                }
                TextRenderer.DrawText(g, Text, Font, ClientRectangle, IsCustom ? accentFg : mutedFg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }

        private sealed class ActionRowButton : Control
        {
            private readonly string iconId;
            private readonly Action onClick;
            private Color bg, hoverBg, iconFg, textFg;
            private bool hovering;

            internal ActionRowButton(string iconId, string label, Action onClick)
            {
                this.iconId = iconId;
                Text = label;
                AccessibleName = label;
                this.onClick = onClick;
                Cursor = Cursors.Hand;
                TabStop = true;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
                MouseEnter += (s, e) => { hovering = true; Invalidate(); };
                MouseLeave += (s, e) => { hovering = false; Invalidate(); };
                MouseUp += (s, e) => { if (e.Button == MouseButtons.Left && ClientRectangle.Contains(e.Location)) this.onClick?.Invoke(); };
            }

            internal void SetColors(Color surface, Color hover, Color icon, Color ink)
            {
                bg = surface;
                hoverBg = hover;
                iconFg = icon;
                textFg = ink;
                BackColor = surface;
                Invalidate();
            }

            protected override void OnKeyUp(KeyEventArgs e)
            {
                base.OnKeyUp(e);
                if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) onClick?.Invoke();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(bg);
                float s = DeviceDpi / 96f;
                if (hovering || Focused)
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var path = ToolIconButton.RoundedPath(new Rectangle(0, 0, Width - 1, Height - 1), (int)Math.Round(6 * s)))
                    using (var hb = new SolidBrush(hoverBg))
                        g.FillPath(hb, path);
                }
                int iconSize = (int)Math.Round(18 * s);
                int ix = (int)Math.Round(10 * s);
                int iy = (Height - iconSize) / 2;
                ToolIconButton.DrawVectorGlyph(g, iconId, new RectangleF(ix, iy, iconSize, iconSize), iconFg, 1.8f);

                int tx = ix + (int)Math.Round(28 * s);
                TextRenderer.DrawText(g, Text, Font, new Rectangle(tx, 0, Width - tx - ix, Height), textFg,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            }
        }
    }
}
