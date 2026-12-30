using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using KimNotes.utils;

namespace KimNotes.settings
{
    /// <summary>
    /// 对应 WPF SettingsStyles.xaml：自定义侧边栏导航项、圆角分组卡片、复选框、分段选择器、下拉菜单、组合键帽输入与按钮。
    /// </summary>
    internal sealed class SettingsNavButton : Control
    {
        private readonly string iconId;
        private DesktopPalette palette;
        private bool selected;
        private bool hover;
        private int errorCount;
        private readonly Font fBold;

        internal string Title { get; }
        internal string Subtitle { get; }
        internal bool Selected { get => selected; set { if (selected == value) return; selected = value; Invalidate(); } }
        internal int ErrorCount { get => errorCount; set { if (errorCount == value) return; errorCount = value; Invalidate(); } }

        internal SettingsNavButton(string iconId, string title, string subtitle, DesktopPalette palette)
        {
            this.iconId = iconId;
            Title = title;
            Subtitle = subtitle;
            Text = title;
            AccessibleName = title;
            this.palette = palette;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
            Font = new Font("Microsoft YaHei UI", 9.2f);
            fBold = new Font("Microsoft YaHei UI", 9.2f, FontStyle.Bold);
            MouseEnter += (s, e) => { hover = true; Invalidate(); };
            MouseLeave += (s, e) => { hover = false; Invalidate(); };
        }

        internal void ApplyPalette(DesktopPalette p)
        {
            palette = p;
            Invalidate();
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(palette.SettingsSidebar);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            float s = IsHandleCreated ? DeviceDpi / 96f : UiDpi.Factor;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new Rectangle(0, 0, Width - 1, Height - 1);
            int r = (int)Math.Round(8 * s);

            if (selected || hover)
            {
                Color fill = selected ? palette.SettingsSelected : DesktopPalette.Over(palette.SettingsSidebar, palette.SettingsNavHover);
                using (var path = ToolIconButton.RoundedPath(rect, r))
                using (var brush = new SolidBrush(fill))
                    g.FillPath(brush, path);
            }

            if (selected)
            {
                int barW = Math.Max(2, (int)Math.Round(3 * s));
                int barH = (int)Math.Round(16 * s);
                var bar = new Rectangle((int)Math.Round(3 * s), (Height - barH) / 2, barW, barH);
                using (var bpath = ToolIconButton.RoundedPath(bar, Math.Max(1, barW / 2)))
                using (var bfill = new SolidBrush(palette.Accent))
                    g.FillPath(bfill, bpath);
            }

            int iconSize = (int)Math.Round(16 * s);
            var iconRect = new RectangleF((int)Math.Round(12 * s), (Height - iconSize) / 2f, iconSize, iconSize);
            Color fg = selected ? palette.SettingsAccent : palette.Ink;
            ToolIconButton.DrawVectorGlyph(g, iconId, iconRect, fg, selected ? 1.85f : 1.5f);

            int rightReserve = errorCount > 0 ? (int)Math.Round(26 * s) : (int)Math.Round(10 * s);
            var txtRect = new Rectangle((int)Math.Round(35 * s), 0, Math.Max(10, Width - (int)Math.Round(35 * s) - rightReserve), Height);
            TextRenderer.DrawText(g, Title, selected ? fBold : Font, txtRect, fg,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

            if (errorCount > 0)
            {
                int bh = (int)Math.Round(16 * s);
                int bw = Math.Max(bh, (int)Math.Round(18 * s));
                var badge = new Rectangle(Width - bw - (int)Math.Round(8 * s), (Height - bh) / 2, bw, bh);
                using (var bpath = ToolIconButton.RoundedPath(badge, bh / 2))
                using (var bfill = new SolidBrush(palette.Danger))
                    g.FillPath(bfill, bpath);
                using (var fnt = new Font("Microsoft YaHei UI", 7.4f, FontStyle.Bold))
                    TextRenderer.DrawText(g, errorCount.ToString(), fnt, badge, Color.White,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Font.Dispose();
                fBold.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class SettingsSidebarLink : Control
    {
        private readonly string iconId;
        private readonly string trailingIconId;
        private DesktopPalette palette;
        private bool hover;

        internal SettingsSidebarLink(string iconId, string title, string trailingIconId, DesktopPalette palette)
        {
            this.iconId = iconId;
            this.trailingIconId = trailingIconId;
            this.palette = palette;
            Text = title;
            AccessibleName = title;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
            TabStop = true;
            Font = new Font("Microsoft YaHei UI", 9.0f);
            MouseEnter += (s, e) => { hover = true; Invalidate(); };
            MouseLeave += (s, e) => { hover = false; Invalidate(); };
        }

        internal void ApplyPalette(DesktopPalette p)
        {
            palette = p;
            Invalidate();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                e.Handled = true;
                InvokeOnClick(this, EventArgs.Empty);
            }
            base.OnKeyDown(e);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(palette.SettingsSidebar);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            float s = IsHandleCreated ? DeviceDpi / 96f : UiDpi.Factor;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new Rectangle(0, 0, Width - 1, Height - 1);

            if (hover)
            {
                using (var path = ToolIconButton.RoundedPath(rect, (int)Math.Round(8 * s)))
                using (var brush = new SolidBrush(DesktopPalette.Over(palette.SettingsSidebar, palette.SettingsNavHover)))
                    g.FillPath(brush, path);
            }

            Color fg = hover ? palette.Ink : palette.SettingsMuted;
            int iconSize = (int)Math.Round(15 * s);
            ToolIconButton.DrawVectorGlyph(g, iconId,
                new RectangleF((int)Math.Round(12 * s), (Height - iconSize) / 2f, iconSize, iconSize),
                fg, 1.5f);

            int trailSz = (int)Math.Round(12 * s);
            int trailX = Width - trailSz - (int)Math.Round(10 * s);
            if (!string.IsNullOrEmpty(trailingIconId))
            {
                ToolIconButton.DrawVectorGlyph(g, trailingIconId,
                    new RectangleF(trailX, (Height - trailSz) / 2f, trailSz, trailSz),
                    palette.SettingsMuted, 1.5f);
            }

            var txtRect = new Rectangle((int)Math.Round(34 * s), 0, Math.Max(10, trailX - (int)Math.Round(38 * s)), Height);
            TextRenderer.DrawText(g, Text, Font, txtRect, fg,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Font.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed class SettingsGroupCard : Panel
    {
        private DesktopPalette palette;
        private readonly List<int> dividerOffsets = new List<int>();

        internal SettingsGroupCard(DesktopPalette palette)
        {
            this.palette = palette;
            BackColor = palette.SettingsGroup;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            DoubleBuffered = true;
        }

        internal void ApplyPalette(DesktopPalette p)
        {
            palette = p;
            BackColor = p.SettingsGroup;
            Invalidate(true);
        }

        internal void SetDividers(IEnumerable<int> yPositions)
        {
            dividerOffsets.Clear();
            dividerOffsets.AddRange(yPositions);
            Invalidate();
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(palette.SettingsSurface);
            if (Width < 8 || Height < 8) return;
            float s = IsHandleCreated ? DeviceDpi / 96f : UiDpi.Factor;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = ToolIconButton.RoundedPath(rect, (int)Math.Round(10 * s)))
            {
                using (var fill = new SolidBrush(palette.SettingsGroup)) e.Graphics.FillPath(fill, path);
                using (var pen = new Pen(palette.SettingsLine)) e.Graphics.DrawPath(pen, path);
            }
            int inset = (int)Math.Round(14 * s);
            using (var line = new Pen(palette.SettingsLine))
            {
                foreach (int y in dividerOffsets)
                    if (y > 2 && y < Height - 2) e.Graphics.DrawLine(line, inset, y, Width - inset, y);
            }
        }
    }

    internal sealed class SettingsCheckBox : Control
    {
        private DesktopPalette palette;
        private bool isChecked;
        private bool hover;
        private readonly string title;
        private readonly string description;
        private readonly Font fTitle, fDesc;

        internal bool Compact { get; set; }
        internal event EventHandler CheckedChanged;
        internal Func<bool, bool> BeforeToggle;

        internal bool Checked
        {
            get => isChecked;
            set
            {
                if (isChecked == value) return;
                isChecked = value;
                Invalidate();
                CheckedChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        internal void SetCheckedSilent(bool value)
        {
            if (isChecked == value) return;
            isChecked = value;
            Invalidate();
        }

        internal SettingsCheckBox(string title, string description, DesktopPalette palette)
        {
            this.title = title;
            this.description = description;
            this.palette = palette;
            Text = title;
            AccessibleName = title;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
            TabStop = true;
            fTitle = new Font("Microsoft YaHei UI", 9.2f);
            fDesc = new Font("Microsoft YaHei UI", 8.1f);
            MouseEnter += (s, e) => { hover = true; Invalidate(); };
            MouseLeave += (s, e) => { hover = false; Invalidate(); };
            Click += (s, e) => Toggle();
        }

        private void Toggle()
        {
            bool next = !isChecked;
            if (BeforeToggle != null && !BeforeToggle(next)) return;
            Checked = next;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                Toggle();
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        internal void ApplyPalette(DesktopPalette p)
        {
            palette = p;
            Invalidate();
        }

        internal int PreferredRowHeight(float scale) => (int)Math.Round(40 * scale);

        internal int PreferredCompactWidth(float scale)
        {
            int textW = TextRenderer.MeasureText(title, fTitle, Size.Empty, TextFormatFlags.NoPadding).Width;
            return textW + (int)Math.Round(34 * scale);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent?.BackColor ?? palette.SettingsGroup);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            float s = IsHandleCreated ? DeviceDpi / 96f : UiDpi.Factor;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color hostBg = Parent?.BackColor ?? palette.SettingsGroup;

            if (hover)
            {
                var hRect = Compact
                    ? new Rectangle(0, 1, Math.Max(4, Width - 1), Math.Max(4, Height - 3))
                    : new Rectangle((int)Math.Round(3 * s), (int)Math.Round(2 * s), Math.Max(4, Width - (int)Math.Round(6 * s)), Math.Max(4, Height - (int)Math.Round(4 * s)));
                using (var hoverPath = ToolIconButton.RoundedPath(hRect, (int)Math.Round(6 * s)))
                using (var hoverFill = new SolidBrush(DesktopPalette.Over(hostBg, palette.SettingsRowHover)))
                    g.FillPath(hoverFill, hoverPath);
            }

            int boxSz = (int)Math.Round(16 * s);
            int padLeft = Compact ? (int)Math.Round(4 * s) : (int)Math.Round(13 * s);
            int boxGap = Compact ? (int)Math.Round(7 * s) : (int)Math.Round(10 * s);
            int boxY = (Height - boxSz) / 2;
            var box = new Rectangle(padLeft, boxY, boxSz, boxSz);

            using (var boxPath = ToolIconButton.RoundedPath(box, (int)Math.Round(4 * s)))
            {
                if (isChecked)
                {
                    using (var fill = new SolidBrush(palette.SettingsCheckFill)) g.FillPath(fill, boxPath);
                    var inner = RectangleF.Inflate(box, -2.5f * s, -2.5f * s);
                    ToolIconButton.DrawVectorGlyph(g, "check", inner, Color.White, 1.9f);
                }
                else
                {
                    using (var fill = new SolidBrush(palette.SettingsInput)) g.FillPath(fill, boxPath);
                    using (var pen = new Pen(hover ? palette.Accent : palette.SettingsLine)) g.DrawPath(pen, boxPath);
                }
            }

            int textX = box.Right + boxGap;
            bool hasDesc = !Compact && !string.IsNullOrEmpty(description);
            if (!hasDesc)
            {
                int availW = Compact ? Math.Max(10, Width - textX - (int)Math.Round(2 * s)) : Math.Max(40, Width - textX - padLeft);
                TextRenderer.DrawText(g, title, fTitle, new Rectangle(textX, 0, availW, Height), palette.Ink,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
                    (Compact ? TextFormatFlags.Default : TextFormatFlags.EndEllipsis));
            }
            else
            {
                int titleW = TextRenderer.MeasureText(g, title, fTitle, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width + (int)Math.Round(6 * s);
                int maxTitleW = Math.Max(40, Width - textX - padLeft);
                titleW = Math.Min(titleW, maxTitleW);
                TextRenderer.DrawText(g, title, fTitle, new Rectangle(textX, 0, titleW, Height), palette.Ink,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);

                int descX = textX + titleW + (int)Math.Round(12 * s);
                int descW = Width - padLeft - descX;
                if (descW > (int)Math.Round(24 * s))
                {
                    TextRenderer.DrawText(g, description, fDesc, new Rectangle(descX, 0, descW, Height), palette.SettingsMuted,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { fTitle.Dispose(); fDesc.Dispose(); }
            base.Dispose(disposing);
        }
    }

    internal sealed class SettingsSegmentBar : Control
    {
        private readonly string[] labels;
        private DesktopPalette palette;
        private int selectedIndex;
        private int hoverIndex = -1;
        private readonly Font font;

        internal event EventHandler SelectedIndexChanged;

        internal int SelectedIndex
        {
            get => selectedIndex;
            set
            {
                int clamped = Math.Max(0, Math.Min(labels.Length - 1, value));
                if (selectedIndex == clamped) return;
                selectedIndex = clamped;
                Invalidate();
                SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        internal void SetIndexSilent(int value)
        {
            int clamped = Math.Max(0, Math.Min(labels.Length - 1, value));
            if (selectedIndex == clamped) return;
            selectedIndex = clamped;
            Invalidate();
        }

        internal SettingsSegmentBar(string[] labels, DesktopPalette palette)
        {
            this.labels = labels;
            this.palette = palette;
            font = new Font("Microsoft YaHei UI", 8.6f);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
            TabStop = true;
        }

        internal void ApplyPalette(DesktopPalette p)
        {
            palette = p;
            Invalidate();
        }

        private Rectangle SegmentRect(int i)
        {
            float s = IsHandleCreated ? DeviceDpi / 96f : UiDpi.Factor;
            int pad = (int)Math.Round(2 * s);
            int innerW = Math.Max(10, Width - pad * 2);
            int x0 = pad + i * innerW / labels.Length;
            int x1 = pad + (i + 1) * innerW / labels.Length;
            return new Rectangle(x0, pad, x1 - x0, Math.Max(4, Height - pad * 2));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int idx = Math.Max(0, Math.Min(labels.Length - 1, e.X * labels.Length / Math.Max(1, Width)));
            if (hoverIndex != idx) { hoverIndex = idx; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hoverIndex != -1) { hoverIndex = -1; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            int idx = Math.Max(0, Math.Min(labels.Length - 1, e.X * labels.Length / Math.Max(1, Width)));
            SelectedIndex = idx;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent?.BackColor ?? palette.SettingsGroup);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            float s = IsHandleCreated ? DeviceDpi / 96f : UiDpi.Factor;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var outer = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var outerPath = ToolIconButton.RoundedPath(outer, (int)Math.Round(7 * s)))
            {
                using (var bg = new SolidBrush(palette.SettingsInput)) g.FillPath(bg, outerPath);
                using (var border = new Pen(palette.SettingsLine)) g.DrawPath(border, outerPath);
            }

            for (int i = 0; i < labels.Length; i++)
            {
                var r = SegmentRect(i);
                bool sel = i == selectedIndex;
                bool hov = i == hoverIndex;
                if (sel || hov)
                {
                    Color fill = sel ? palette.SettingsGroup : DesktopPalette.Over(palette.SettingsInput, palette.SettingsRowHover);
                    using (var sp = ToolIconButton.RoundedPath(r, (int)Math.Round(5 * s)))
                    using (var fb = new SolidBrush(fill))
                    {
                        g.FillPath(fb, sp);
                        if (sel) using (var pen = new Pen(palette.SettingsAccent)) g.DrawPath(pen, sp);
                    }
                }
                TextRenderer.DrawText(g, labels[i], font, r, sel ? palette.SettingsAccent : palette.Ink,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) font.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed class SettingsDropdown : Control
    {
        private DesktopPalette palette;
        private readonly NoteTheme theme;
        private readonly string[] items;
        private int selectedIndex;
        private bool hover;
        private readonly Font font;
        private ThemedMenu menu;

        internal event EventHandler SelectedIndexChanged;

        internal int SelectedIndex
        {
            get => selectedIndex;
            set
            {
                int clamped = Math.Max(0, Math.Min(items.Length - 1, value));
                if (selectedIndex == clamped) return;
                selectedIndex = clamped;
                Invalidate();
                SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        internal void SetIndexSilent(int value)
        {
            int clamped = Math.Max(0, Math.Min(items.Length - 1, value));
            if (selectedIndex == clamped) return;
            selectedIndex = clamped;
            Invalidate();
        }

        internal SettingsDropdown(string[] items, DesktopPalette palette, NoteTheme theme)
        {
            this.items = items;
            this.palette = palette;
            this.theme = theme;
            font = new Font("Microsoft YaHei UI", 8.8f);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
            TabStop = true;
            MouseEnter += (s, e) => { hover = true; Invalidate(); };
            MouseLeave += (s, e) => { hover = false; Invalidate(); };
            Click += (s, e) => OpenMenu();
        }

        internal void ApplyPalette(DesktopPalette p)
        {
            palette = p;
            Invalidate();
        }

        private void OpenMenu()
        {
            menu?.Dispose();
            menu = new ThemedMenu(() => palette.Theme, checks: true, minWidth: Width * 96 / Math.Max(96, DeviceDpi));
            for (int i = 0; i < items.Length; i++)
            {
                int idx = i;
                var mi = new ToolStripMenuItem(items[i], null, (s, e) => SelectedIndex = idx) { Checked = idx == selectedIndex };
                menu.Items.Add(mi);
            }
            menu.Show(this, new Point(0, Height + 2));
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent?.BackColor ?? palette.SettingsGroup);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            float s = IsHandleCreated ? DeviceDpi / 96f : UiDpi.Factor;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var box = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = ToolIconButton.RoundedPath(box, (int)Math.Round(7 * s)))
            using (var fill = new SolidBrush(hover ? DesktopPalette.Over(palette.SettingsInput, palette.SettingsRowHover) : palette.SettingsInput))
            using (var pen = new Pen(hover ? palette.Accent : palette.SettingsLine))
            {
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
            }
            int iconSz = (int)Math.Round(12 * s);
            TextRenderer.DrawText(g, items[selectedIndex], font, new Rectangle((int)Math.Round(10 * s), 0, Math.Max(20, Width - (int)Math.Round(28 * s)), Height),
                palette.Ink, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            ToolIconButton.DrawVectorGlyph(g, "chevron-down",
                new RectangleF(Width - iconSz - (int)Math.Round(8 * s), (Height - iconSz) / 2f, iconSz, iconSz),
                palette.Icon, 1.5f);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { menu?.Dispose(); font.Dispose(); }
            base.Dispose(disposing);
        }
    }

    internal sealed class SettingsKeycapRow : Control
    {
        private DesktopPalette palette;
        private string value = "None";
        private string conflictError;
        private bool recording;
        private bool hover;
        private readonly Font fTitle, fCap, fErr;

        internal string KeyName { get; }
        internal string LabelText { get; }
        internal event EventHandler RecordingRequested;

        internal string ShortcutValue
        {
            get => value;
            set { this.value = string.IsNullOrWhiteSpace(value) ? "None" : value; Invalidate(); }
        }

        internal string ConflictError
        {
            get => conflictError;
            set { if (conflictError == value) return; conflictError = value; Invalidate(); }
        }

        internal bool Recording
        {
            get => recording;
            set { if (recording == value) return; recording = value; Invalidate(); }
        }

        internal SettingsKeycapRow(string keyName, string labelText, DesktopPalette palette)
        {
            KeyName = keyName;
            LabelText = labelText;
            AccessibleName = labelText;
            this.palette = palette;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
            TabStop = true;
            fTitle = new Font("Microsoft YaHei UI", 9.2f);
            fCap = new Font("Segoe UI", 8.6f);
            fErr = new Font("Microsoft YaHei UI", 7.8f);
            MouseEnter += (s, e) => { hover = true; Invalidate(); };
            MouseLeave += (s, e) => { hover = false; Invalidate(); };
            Click += (s, e) => RecordingRequested?.Invoke(this, EventArgs.Empty);
        }

        internal void ApplyPalette(DesktopPalette p)
        {
            palette = p;
            Invalidate();
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent?.BackColor ?? palette.SettingsGroup);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            float s = IsHandleCreated ? DeviceDpi / 96f : UiDpi.Factor;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int pad = (int)Math.Round(13 * s);

            if (hover)
            {
                using (var hoverPath = ToolIconButton.RoundedPath(
                    new Rectangle((int)Math.Round(3 * s), (int)Math.Round(2 * s), Math.Max(4, Width - (int)Math.Round(6 * s)), Math.Max(4, Height - (int)Math.Round(4 * s))),
                    (int)Math.Round(6 * s)))
                using (var hoverFill = new SolidBrush(DesktopPalette.Over(Parent?.BackColor ?? palette.SettingsGroup, palette.SettingsRowHover)))
                    g.FillPath(hoverFill, hoverPath);
            }

            if (!string.IsNullOrEmpty(conflictError))
            {
                TextRenderer.DrawText(g, LabelText, fTitle, new Rectangle(pad, (int)Math.Round(4 * s), Width / 2, fTitle.Height),
                    palette.Ink, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, conflictError, fErr, new Rectangle(pad, (int)Math.Round(5 * s) + fTitle.Height, Width / 2, fErr.Height),
                    palette.Danger, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
            else
            {
                TextRenderer.DrawText(g, LabelText, fTitle, new Rectangle(pad, 0, Width / 2, Height),
                    palette.Ink, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }

            // Draw right-aligned split keycaps or recording indicator
            int pillH = (int)Math.Round(26 * s);
            int y = (Height - pillH) / 2;
            int rightX = Width - pad;

            if (recording)
            {
                string recText = "请按键…";
                int w = Math.Max((int)Math.Round(74 * s), TextRenderer.MeasureText(g, recText, fCap, Size.Empty, TextFormatFlags.NoPadding).Width + (int)Math.Round(18 * s));
                var pill = new Rectangle(rightX - w, y, w, pillH);
                using (var path = ToolIconButton.RoundedPath(pill, (int)Math.Round(5 * s)))
                using (var fill = new SolidBrush(palette.KeycapRecording))
                using (var pen = new Pen(palette.KeycapRecordingEdge))
                {
                    g.FillPath(fill, path);
                    g.DrawPath(pen, path);
                }
                TextRenderer.DrawText(g, recText, fCap, pill, palette.SettingsAccent,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                return;
            }

            if (!GlobalHotkeys.TryParse(value, out uint mods, out Keys key) || key == Keys.None)
            {
                string disText = "未设置";
                int w = Math.Max((int)Math.Round(60 * s), TextRenderer.MeasureText(g, disText, fCap, Size.Empty, TextFormatFlags.NoPadding).Width + (int)Math.Round(16 * s));
                var pill = new Rectangle(rightX - w, y, w, pillH);
                DrawCapPill(g, pill, disText, true, s);
                return;
            }

            var tokens = new List<string>(GlobalHotkeys.ModifierLabels(value));
            tokens.Add(GlobalHotkeys.FormatKeyGlyph(key));

            int x = rightX;
            int plusW = (int)Math.Round(12 * s);
            for (int i = tokens.Count - 1; i >= 0; i--)
            {
                string tok = tokens[i];
                int capW = Math.Max((int)Math.Round(30 * s), TextRenderer.MeasureText(g, tok, fCap, Size.Empty, TextFormatFlags.NoPadding).Width + (int)Math.Round(14 * s));
                x -= capW;
                DrawCapPill(g, new Rectangle(x, y, capW, pillH), tok, false, s);
                if (i > 0)
                {
                    x -= plusW;
                    TextRenderer.DrawText(g, "+", fCap, new Rectangle(x, y, plusW, pillH), palette.SettingsMuted,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                }
            }
        }

        private void DrawCapPill(Graphics g, Rectangle rect, string text, bool muted, float s)
        {
            Color bg = hover ? DesktopPalette.Over(palette.SettingsPopup, palette.SettingsRowHover) : palette.SettingsPopup;
            Color edge = !string.IsNullOrEmpty(conflictError) ? palette.Danger : hover ? palette.Accent : palette.SettingsLine;
            using (var path = ToolIconButton.RoundedPath(rect, (int)Math.Round(5 * s)))
            using (var fill = new SolidBrush(bg))
            using (var pen = new Pen(edge))
            {
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
            }
            TextRenderer.DrawText(g, text, fCap, rect, muted ? palette.SettingsMuted : palette.Ink,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { fTitle.Dispose(); fCap.Dispose(); fErr.Dispose(); }
            base.Dispose(disposing);
        }
    }

    internal enum SettingsButtonKind { Primary, Secondary, Ghost }

    internal sealed class SettingsButton : Button
    {
        private DesktopPalette palette;
        private readonly SettingsButtonKind kind;
        private bool hover, pressed;

        internal SettingsButton(string text, SettingsButtonKind kind, DesktopPalette palette)
        {
            Text = text;
            this.kind = kind;
            this.palette = palette;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
            Font = new Font("Microsoft YaHei UI", 8.8f, kind == SettingsButtonKind.Primary ? FontStyle.Bold : FontStyle.Regular);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            MouseEnter += (s, e) => { hover = true; Invalidate(); };
            MouseLeave += (s, e) => { hover = false; pressed = false; Invalidate(); };
            MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) { pressed = true; Invalidate(); } };
            MouseUp += (s, e) => { pressed = false; Invalidate(); };
        }

        internal void ApplyPalette(DesktopPalette p)
        {
            palette = p;
            Invalidate();
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent?.BackColor ?? palette.SettingsSurface);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            float s = IsHandleCreated ? DeviceDpi / 96f : UiDpi.Factor;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new Rectangle(0, 0, Width - 1, Height - 1);
            int r = (int)Math.Round(7 * s);

            Color fill, fg, border = Color.Empty;
            if (kind == SettingsButtonKind.Primary)
            {
                if (!Enabled)
                {
                    fill = palette.SettingsInput;
                    border = palette.SettingsLine;
                    fg = palette.SettingsMuted;
                }
                else
                {
                    fill = pressed ? DesktopPalette.Mix(palette.SettingsAccent, Color.Black, 0.14f)
                        : hover ? DesktopPalette.Mix(palette.SettingsAccent, Color.Black, 0.06f)
                        : palette.SettingsAccent;
                    fg = palette.PrimaryInk;
                }
            }
            else if (kind == SettingsButtonKind.Secondary)
            {
                fill = pressed ? palette.Tint : hover ? DesktopPalette.Over(palette.SettingsInput, palette.SettingsRowHover) : palette.SettingsInput;
                border = palette.SettingsLine;
                fg = Enabled ? palette.Ink : palette.SettingsMuted;
            }
            else
            {
                Color baseBg = Parent?.BackColor ?? palette.SettingsSurface;
                fill = pressed ? palette.Tint : hover ? DesktopPalette.Over(baseBg, palette.SettingsRowHover) : baseBg;
                fg = Enabled ? palette.SettingsAccent : palette.SettingsMuted;
            }

            using (var path = ToolIconButton.RoundedPath(rect, r))
            {
                using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                if (!border.IsEmpty) using (var pen = new Pen(border)) g.DrawPath(pen, path);
            }
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Font.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed class SettingsPathField : Control
    {
        private DesktopPalette palette;
        private readonly TextBox input;
        private string errorText;

        internal string PathText
        {
            get => input.Text;
            set => input.Text = value ?? "";
        }

        internal string ErrorText
        {
            get => errorText;
            set { if (errorText == value) return; errorText = value; Invalidate(); }
        }

        internal event EventHandler PathChanged;

        internal SettingsPathField(DesktopPalette palette)
        {
            this.palette = palette;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            DoubleBuffered = true;
            input = new TextBox
            {
                BorderStyle = BorderStyle.None,
                BackColor = palette.SettingsInput,
                ForeColor = palette.Ink,
                Font = new Font("Microsoft YaHei UI", 8.6f)
            };
            input.GotFocus += (s, e) => Invalidate();
            input.LostFocus += (s, e) => Invalidate();
            input.TextChanged += (s, e) => PathChanged?.Invoke(this, EventArgs.Empty);
            Controls.Add(input);
            Resize += (s, e) => LayoutInput();
            LayoutInput();
        }

        internal void ApplyPalette(DesktopPalette p)
        {
            palette = p;
            input.BackColor = p.SettingsInput;
            input.ForeColor = p.Ink;
            Invalidate();
        }

        private void LayoutInput()
        {
            float s = IsHandleCreated ? DeviceDpi / 96f : UiDpi.Factor;
            int padX = (int)Math.Round(9 * s);
            input.SetBounds(padX, Math.Max(1, (Height - input.PreferredHeight) / 2), Math.Max(40, Width - padX * 2), input.PreferredHeight);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent?.BackColor ?? palette.SettingsGroup);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            float s = IsHandleCreated ? DeviceDpi / 96f : UiDpi.Factor;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var box = new Rectangle(0, 0, Width - 1, Height - 1);
            Color edge = !string.IsNullOrEmpty(errorText) ? palette.Danger : input.ContainsFocus ? palette.Accent : palette.SettingsLine;
            using (var path = ToolIconButton.RoundedPath(box, (int)Math.Round(7 * s)))
            using (var fill = new SolidBrush(palette.SettingsInput))
            using (var pen = new Pen(edge))
            {
                e.Graphics.FillPath(fill, path);
                gDraw(e.Graphics, pen, path);
            }
        }

        private static void gDraw(Graphics g, Pen pen, GraphicsPath path) => g.DrawPath(pen, path);

        protected override void Dispose(bool disposing)
        {
            if (disposing) input.Font.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed class SettingsInputHost : Control
    {
        private DesktopPalette palette;
        private readonly TextBox inner;

        internal SettingsInputHost(TextBox inner, DesktopPalette palette)
        {
            this.inner = inner;
            this.palette = palette;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            DoubleBuffered = true;

            inner.BorderStyle = BorderStyle.None;
            inner.BackColor = palette.SettingsInput;
            inner.ForeColor = palette.Ink;
            inner.GotFocus += (s, e) => Invalidate();
            inner.LostFocus += (s, e) => Invalidate();
            Controls.Add(inner);
            Resize += (s, e) => LayoutInner();
            LayoutInner();
        }

        internal void ApplyPalette(DesktopPalette p)
        {
            palette = p;
            inner.BackColor = p.SettingsInput;
            inner.ForeColor = p.Ink;
            Invalidate();
        }

        private void LayoutInner()
        {
            float s = IsHandleCreated ? DeviceDpi / 96f : UiDpi.Factor;
            int padX = (int)Math.Round(6 * s);
            int h = inner.PreferredHeight;
            inner.SetBounds(padX, Math.Max(1, (Height - h) / 2), Math.Max(12, Width - padX * 2), h);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            inner.Focus();
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent?.BackColor ?? palette.SettingsGroup);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            float s = IsHandleCreated ? DeviceDpi / 96f : UiDpi.Factor;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var box = new Rectangle(0, 0, Width - 1, Height - 1);
            Color edge = inner.ContainsFocus ? palette.Accent : palette.SettingsLine;
            using (var path = ToolIconButton.RoundedPath(box, (int)Math.Round(7 * s)))
            using (var fill = new SolidBrush(palette.SettingsInput))
            using (var pen = new Pen(edge))
            {
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(pen, path);
            }
        }
    }

    internal sealed class SettingsBadgeLabel : Control
    {
        private DesktopPalette palette;
        private readonly Font badgeFont;

        internal SettingsBadgeLabel(string text, DesktopPalette palette)
        {
            Text = text;
            this.palette = palette;
            badgeFont = new Font("Microsoft YaHei UI", 7.8f, FontStyle.Bold);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            DoubleBuffered = true;
        }

        internal void ApplyPalette(DesktopPalette p)
        {
            palette = p;
            Invalidate();
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent?.BackColor ?? palette.SettingsGroup);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            float s = IsHandleCreated ? DeviceDpi / 96f : UiDpi.Factor;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var box = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = ToolIconButton.RoundedPath(box, (int)Math.Round(5 * s)))
            using (var fill = new SolidBrush(palette.SettingsSelected))
                e.Graphics.FillPath(fill, path);
            TextRenderer.DrawText(e.Graphics, Text, badgeFont, ClientRectangle, palette.SettingsAccent,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) badgeFont.Dispose();
            base.Dispose(disposing);
        }
    }
}
