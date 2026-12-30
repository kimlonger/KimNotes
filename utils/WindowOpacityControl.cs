using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace KimNotes.utils
{
    /// <summary>
    /// 透明度滑块（复刻 WPF OpacitySlider）：4px 轨道 + 13px 描边空心拇指 + 21px 悬停光环 + 滚轮微调。
    /// 支持内联标签模式（兼容现有调用）与纯滑块模式（NoteQuickPanel / SettingsWindow）。
    /// </summary>
    internal sealed class WindowOpacityControl : Control
    {
        internal const int Minimum = 20;
        internal int Value { get; private set; } = 100;
        internal int ResetValue { get; set; } = 100;
        internal NoteTheme Palette { get; set; }
        internal Color? SurfaceBackColor { get; set; }
        internal bool SliderOnly { get; set; }
        internal Action<int> Preview;
        internal Action<int> Commit;

        private bool dragging;
        private bool hovering;
        private int start;

        internal WindowOpacityControl(NoteTheme theme)
        {
            Palette = theme;
            Cursor = Cursors.Hand;
            AccessibleName = "背景透明度";
            AccessibleRole = AccessibleRole.Slider;
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            MouseEnter += (s, e) => { hovering = true; Invalidate(); };
            MouseLeave += (s, e) => { hovering = false; Invalidate(); };
        }

        internal void SetValue(int percent)
        {
            Value = Math.Max(Minimum, Math.Min(100, percent));
            AccessibleDescription = Value + "%";
            Invalidate();
        }

        private int Px(double n) => (int)Math.Round(n * DeviceDpi / 96.0);
        private int LeftEdge => SliderOnly ? Px(10.5) : Math.Min(Px(92), Math.Max(Px(58), RightEdge - Px(48)));
        private int RightEdge => SliderOnly ? Width - Px(10.5) : Width - Px(51);

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var p = DesktopPalette.For(Palette);
            Color surface = SurfaceBackColor ?? (Parent?.BackColor.A == 255 ? Parent.BackColor : p.Surface);
            g.Clear(surface);

            int l = LeftEdge, r = RightEdge, cy = Height / 2;
            if (r <= l) return;
            int x = l + (int)Math.Round((r - l) * (Value - Minimum) / (double)(100 - Minimum));

            if (!SliderOnly)
            {
                var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding |
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
                TextRenderer.DrawText(g, l < Px(89) ? "不透明度" : AccessibleName, Font,
                    new Rectangle(Px(7), 0, l - Px(12), Height), p.Ink, flags);
                TextRenderer.DrawText(g, Value + "%", Font, new Rectangle(r + Px(5), 0, Width - r - Px(12), Height),
                    Value == ResetValue ? p.Icon : p.Accent, flags | TextFormatFlags.Right);
            }

            g.SmoothingMode = SmoothingMode.AntiAlias;

            int trackH = Math.Max(2, Px(4));
            using (var inactiveBrush = new SolidBrush(Color.FromArgb(115, p.Line)))
            using (var activeBrush = new SolidBrush(p.Accent))
            using (var inactivePath = ToolIconButton.RoundedPath(new Rectangle(l, cy - trackH / 2, r - l, trackH), trackH / 2))
            {
                g.FillPath(inactiveBrush, inactivePath);
                if (x > l)
                {
                    using (var activePath = ToolIconButton.RoundedPath(new Rectangle(l, cy - trackH / 2, Math.Max(trackH, x - l), trackH), trackH / 2))
                        g.FillPath(activeBrush, activePath);
                }
            }

            if (hovering || dragging || Focused)
            {
                float halo = (float)(21 * DeviceDpi / 96.0);
                using (var haloBrush = new SolidBrush(Color.FromArgb(41, p.Accent)))
                    g.FillEllipse(haloBrush, x - halo / 2f, cy - halo / 2f, halo, halo);
            }

            float thumbSize = (float)(13 * DeviceDpi / 96.0);
            float borderW = Math.Max(1.5f, (float)(2 * DeviceDpi / 96.0));
            using (var fill = new SolidBrush(surface))
            using (var pen = new Pen(p.Accent, borderW))
            {
                g.FillEllipse(fill, x - thumbSize / 2f, cy - thumbSize / 2f, thumbSize, thumbSize);
                g.DrawEllipse(pen, x - thumbSize / 2f + borderW / 2f, cy - thumbSize / 2f + borderW / 2f,
                    thumbSize - borderW, thumbSize - borderW);
            }
        }

        private void Scrub(int x)
        {
            int width = Math.Max(1, RightEdge - LeftEdge);
            int next = Minimum + (int)Math.Round((100 - Minimum) * (x - LeftEdge) / (double)width);
            SetValue(next);
            Preview?.Invoke(Value);
        }

        private void Apply(int next)
        {
            int clamped = Math.Max(Minimum, Math.Min(100, next));
            if (clamped == Value) return;
            SetValue(clamped);
            Preview?.Invoke(Value);
            Commit?.Invoke(Value);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (!SliderOnly && e.X < LeftEdge - Px(6)) return;
            Focus();
            if (!SliderOnly && e.X > RightEdge + Px(6)) { Apply(ResetValue); return; }
            start = Value;
            dragging = true;
            Capture = true;
            Scrub(e.X);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragging) Scrub(e.X);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (dragging && e.Button == MouseButtons.Left) { Scrub(e.X); Finish(); }
            base.OnMouseUp(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture) Finish();
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (e.Delta == 0) return;
            Apply(Value + (e.Delta > 0 ? 5 : -5));
        }

        private void Finish()
        {
            if (!dragging) return;
            dragging = false;
            Capture = false;
            Invalidate();
            if (start != Value) Commit?.Invoke(Value);
        }

        protected override bool IsInputKey(Keys key)
        {
            switch (key)
            {
                case Keys.Left:
                case Keys.Right:
                case Keys.Up:
                case Keys.Down:
                case Keys.Home:
                case Keys.End:
                    return true;
                default:
                    return base.IsInputKey(key);
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (!dragging && e.Modifiers == Keys.None)
            {
                switch (e.KeyCode)
                {
                    case Keys.Left:
                    case Keys.Down:
                        Apply(Value - 5);
                        break;
                    case Keys.Right:
                    case Keys.Up:
                        Apply(Value + 5);
                        break;
                    case Keys.Home:
                        Apply(Minimum);
                        break;
                    case Keys.End:
                        Apply(100);
                        break;
                    default:
                        base.OnKeyDown(e);
                        return;
                }
                e.SuppressKeyPress = true;
            }
            else base.OnKeyDown(e);
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    }
}
