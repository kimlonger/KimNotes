using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace KimNotes.utils
{
    internal sealed class InkPicker : Form
    {
        private readonly Font ui = new Font("Microsoft YaHei UI", 9.5f);
        private readonly Rectangle field, hueBar;
        private readonly Label sample;
        private readonly TextBox hex;
        private readonly NoteTheme theme;
        private float hue, saturation, brightness;
        private bool sliding, dragging, updating;
        internal Action<Color?> Preview;
        internal Color Value { get; private set; }

        internal InkPicker(NoteTheme palette, Color initial, string example)
        {
            theme = palette;
            Font = ui;
            Text = "自选色";
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            DoubleBuffered = true;
            BackColor = theme.Card;
            ForeColor = theme.Text;
            int P(int px) => (int)Math.Round(px * UiDpi.Factor);
            Rectangle R(int x, int y, int w, int h) => new Rectangle(P(x), P(y), P(w), P(h));
            ClientSize = new Size(P(254), P(303));
            var header = FormChrome.Apply(this, Text, false, null, theme.Chrome, theme.ChromeText, null, false);
            header.Height = P(34);
            FormChrome.ApplyHeaderTheme(header, theme);
            field = R(14, 43, 226, 125);
            hueBar = R(14, 182, 226, 14);
            hex = new TextBox { MaxLength = 7, AccessibleName = "十六进制色值", Bounds = R(14, 214, 81, 28),
                TextAlign = HorizontalAlignment.Center, BackColor = theme.Body, ForeColor = theme.Text, BorderStyle = BorderStyle.FixedSingle };
            if (example != null && example.Length > 80)
                example = example.Substring(0, char.IsHighSurrogate(example[79]) ? 79 : 80);
            sample = new Label { Text = string.IsNullOrWhiteSpace(example) ? "小羊便签 Aa" : example.Replace('\n', ' '),
                AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleCenter,
                Bounds = R(104, 210, 136, 32), BackColor = theme.Body };
            var cancel = new SoftButton("取消", theme, () => DialogResult = DialogResult.Cancel) { Bounds = R(14, 258, 106, 30) };
            var accept = new SoftButton("确定", theme, () => DialogResult = DialogResult.OK) { Primary = true, Bounds = R(132, 258, 108, 30) };
            Controls.AddRange(new Control[] { hex, sample, cancel, accept });
            AcceptButton = accept;
            CancelButton = cancel;
            hex.TextChanged += (s, e) =>
            {
                if (updating) return;
                var c = NoteStyle.Parse(hex.Text);
                accept.Enabled = !c.IsEmpty;
                if (!c.IsEmpty) Set(c);
            };
            Set(initial);
            FormChrome.ApplyWindowCorners(this, 10);
        }

        private void Set(Color c)
        {
            hue = c.GetHue() / 360f;
            float high = Math.Max(Math.Max(c.R, c.G), c.B);
            brightness = high / 255f;
            saturation = high == 0 ? 0 : 1 - Math.Min(Math.Min(c.R, c.G), c.B) / high;
            Publish(c);
        }

        private static Color Hue(float h)
        {
            int Channel(float offset) => (int)Math.Round(255 * Math.Min(1, Math.Max(0, Math.Abs((h * 6 + offset) % 6 - 3) - 1)));
            return Color.FromArgb(Channel(0), Channel(4), Channel(2));
        }

        private void Publish(Color c)
        {
            Value = c;
            updating = true;
            hex.Text = NoteStyle.Hex(c);
            updating = false;
            ((Control)AcceptButton).Enabled = true;
            sample.ForeColor = c;
            Preview?.Invoke(c);
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            sliding = Rectangle.Inflate(hueBar, 0, 4).Contains(e.Location);
            dragging = field.Contains(e.Location);
            if (sliding || dragging) { Capture = true; Pick(e.Location); }
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (Capture && (sliding || dragging)) Pick(e.Location);
        }
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture) dragging = sliding = false;
            base.OnMouseCaptureChanged(e);
        }

        private void Pick(Point p)
        {
            float Clamp(float t) => Math.Max(0f, Math.Min(t, 1f));
            if (sliding) hue = Clamp((p.X - hueBar.Left) / (float)(hueBar.Width - 1));
            else
            {
                saturation = Clamp((p.X - field.Left) / (float)(field.Width - 1));
                brightness = 1 - Clamp((p.Y - field.Top) / (float)(field.Height - 1));
            }
            Publish(NoteTheme.Mix(Color.Black, NoteTheme.Mix(Color.White, Hue(hue), saturation), brightness));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            using (var shade = new LinearGradientBrush(field, Color.White, Hue(hue), 0f))
            using (var dark = new LinearGradientBrush(field, Color.FromArgb(0, 0, 0, 0), Color.Black, 90f))
            {
                g.FillRectangle(shade, field);
                g.FillRectangle(dark, field);
            }
            StyleColors.Rainbow(g, hueBar);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float x = field.Left + saturation * (field.Width - 1);
            float y = field.Top + (1 - brightness) * (field.Height - 1);
            float point = hueBar.Left + hue * (hueBar.Width - 1);
            float r = Math.Max(5, hueBar.Height * .42f);
            using (var pen = new Pen(Color.Black, 3f))
            {
                g.DrawEllipse(pen, x - r, y - r, r * 2, r * 2);
                g.DrawRectangle(pen, point - 2, hueBar.Top - 2, 4, hueBar.Height + 4);
                pen.Color = Color.White;
                pen.Width = 1.5f;
                g.DrawEllipse(pen, x - r, y - r, r * 2, r * 2);
                g.DrawRectangle(pen, point - 2, hueBar.Top - 2, 4, hueBar.Height + 4);
            }
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) ui?.Dispose();
        }
    }
}
