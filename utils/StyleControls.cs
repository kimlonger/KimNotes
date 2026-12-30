using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace KimNotes.utils
{
    internal sealed class SoftButton : Button
    {
        internal NoteTheme Palette;
        internal bool Selected, Primary;
        private bool over, pressed;

        internal SoftButton(string text, NoteTheme theme, Action click)
        {
            Text = AccessibleName = text;
            Palette = theme;
            Cursor = Cursors.Hand;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            DoubleBuffered = true;
            Click += (s, e) => click();
        }

        protected override void OnMouseEnter(EventArgs e) { over = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { over = pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { pressed = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var t = Palette;
            Color bg = Primary ? t.IconHover : Selected ? t.Highlight : t.Body;
            if (Enabled && (pressed || over)) bg = NoteTheme.Mix(bg, Primary ? t.Text : t.IconHover, pressed ? .2f : .09f);
            var rect = Rectangle.Inflate(ClientRectangle, -1, -1);
            e.Graphics.Clear(Parent?.BackColor ?? t.Card);
            if (rect.Width < 2 || rect.Height < 2) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = ToolIconButton.RoundedPath(rect, Math.Max(2, Math.Min(rect.Width, rect.Height) / 4)))
            using (var fill = new SolidBrush(bg))
            {
                e.Graphics.FillPath(fill, path);
                if (Focused && ShowFocusCues)
                    using (var pen = new Pen(t.IconHover)) e.Graphics.DrawPath(pen, path);
            }
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle,
                !Enabled ? t.Icon : Primary ? t.Contrast : Selected ? t.IconHover : t.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding |
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }
    }

    internal sealed class StyleColors : Control
    {
        private readonly ToolTip tip = new ToolTip();
        private readonly Font badgeFont = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold);
        private int hover = -1;
        private int cursor;
        internal NoteTheme Palette;
        internal NoteTheme InkTheme;
        internal int ChosenPreset { get; private set; }
        private Color[] Swatches => (InkTheme ?? Palette).Dark ? NoteStyle.DarkColors : NoteStyle.Colors;
        internal Color Value;
        internal event Action<Color> Chosen;
        internal Func<string> Sample;
        internal Action<Color?> Preview;

        internal StyleColors(NoteTheme theme)
        {
            Palette = theme;
            DoubleBuffered = true;
            TabStop = true;
            AccessibleName = "文字颜色";
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                badgeFont.Dispose();
                tip.Dispose();
            }
            base.Dispose(disposing);
        }

        private int Index(int x) => Math.Max(0, Math.Min(7, x * 8 / Math.Max(1, Width)));
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int next = Index(e.X);
            if (next == hover) return;
            hover = next;
            tip.SetToolTip(this, NoteStyle.ColorNames[hover]);
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; Invalidate(); }

        protected override bool IsInputKey(Keys keyData) =>
            keyData == Keys.Left || keyData == Keys.Right || base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right)
            {
                cursor = (cursor + (e.KeyCode == Keys.Left ? 7 : 1)) % 8;
                Invalidate();
            }
            else if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) Choose(cursor);
            else return;
            e.SuppressKeyPress = true;
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button == MouseButtons.Left) Choose(Index(e.X));
        }

        private void Choose(int index)
        {
            cursor = index;
            Color color;
            if (index < Swatches.Length) color = Swatches[index];
            else
            {
                using (var picker = new InkPicker(InkTheme ?? Palette, Value.IsEmpty ? (InkTheme ?? Palette).Text : Value, Sample?.Invoke()))
                {
                    picker.Preview = Preview;
                    DialogResult result;
                    try { result = picker.ShowDialog(FindForm()); }
                    finally { Preview?.Invoke(null); }
                    if (result != DialogResult.OK) return;
                    color = picker.Value;
                }
            }
            ChosenPreset = index >= 1 && index <= 5 ? index : 0;
            Value = color;
            Invalidate();
            Chosen?.Invoke(color);
        }

        internal static void Rainbow(Graphics g, Rectangle bounds)
        {
            using (var gradient = new LinearGradientBrush(bounds, Color.Red, Color.Red, 0f))
            {
                gradient.InterpolationColors = new ColorBlend
                {
                    Colors = new[] { Color.Red, Color.Yellow, Color.Lime, Color.Cyan, Color.Blue, Color.Magenta, Color.Red },
                    Positions = new[] { 0f, 1/6f, 2/6f, .5f, 4/6f, 5/6f, 1f }
                };
                g.FillRectangle(gradient, bounds);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var dp = DesktopPalette.For(Palette);
            g.Clear(Parent?.BackColor ?? dp.SettingsGroup);
            float s = IsHandleCreated ? DeviceDpi / 96f : UiDpi.Factor;
            int d = Math.Min(Width / 8 - (int)Math.Round(6 * s), Math.Min((int)Math.Round(22 * s), Height - (int)Math.Round(8 * s)));
            if (d <= 2) return;
            int active = Array.FindIndex(Swatches,
                c => Value.IsEmpty ? c.IsEmpty : !c.IsEmpty && c.ToArgb() == Value.ToArgb());
            if (active < 0) active = 7;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int r = Math.Max(3, (int)Math.Round(5.5f * s));
            for (int i = 0; i < 8; i++)
            {
                var rect = new Rectangle((2 * i + 1) * Width / 16 - d / 2, (Height - d) / 2, d, d);
                using (var path = ToolIconButton.RoundedPath(rect, r))
                {
                    if (i == 0)
                    {
                        using (var fill = new SolidBrush(dp.SettingsInput)) g.FillPath(fill, path);
                        using (var pen = new Pen(dp.SettingsLine)) g.DrawPath(pen, path);
                        TextRenderer.DrawText(g, "A", badgeFont, rect, dp.SettingsAccent,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                    }
                    else if (i < 7)
                    {
                        using (var b = new SolidBrush(Swatches[i])) g.FillPath(b, path);
                        using (var pen = new Pen(Color.FromArgb(dp.Dark ? 120 : 64, dp.Icon))) g.DrawPath(pen, path);
                    }
                    else
                    {
                        var save = g.Save();
                        g.SetClip(path);
                        Rainbow(g, Rectangle.Inflate(rect, 1, 1));
                        g.Restore(save);
                        using (var pen = new Pen(Color.FromArgb(dp.Dark ? 120 : 64, dp.Icon))) g.DrawPath(pen, path);
                    }
                }
                if (active == i || hover == i || (Focused && ShowFocusCues && cursor == i))
                {
                    int pad = Math.Max(2, (int)Math.Round(2.2f * s));
                    using (var path = ToolIconButton.RoundedPath(Rectangle.Inflate(rect, pad, pad), Math.Max(4, r + pad)))
                    using (var pen = new Pen(active == i ? dp.Accent : dp.SettingsMuted, active == i ? 1.8f : 1.0f))
                        g.DrawPath(pen, path);
                }
            }
        }
    }
}
