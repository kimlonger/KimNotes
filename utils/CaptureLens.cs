using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace KimNotes.utils
{
    /// <summary>
    /// 对应 WPF CaptureLens / Eyedropper：136x186 选区放大镜 + 112x114 取色浮窗（支持 HTTRANSPARENT、避让工具栏、就地"已复制"状态及重取/退出）。
    /// </summary>
    internal static class CaptureLens
    {
        private static readonly Color CrosshairGreen = Color.FromArgb(0x00, 0xBE, 0x84);
        private static readonly Color DividerColor = Color.FromArgb(0xE7, 0xEB, 0xF0);
        private static readonly Color LabelInk = Color.FromArgb(0x55, 0x60, 0x6B);
        private static readonly Color ValueInk = Color.FromArgb(0x20, 0x2B, 0x36);

        internal static Point SourcePixel(Point local, Size display, Size image)
        {
            int Map(int n, int rendered, int pixels) =>
                Math.Max(0, Math.Min(pixels - 1, (int)Math.Floor((n + .5) * pixels / Math.Max(1, rendered))));
            return new Point(Map(local.X, display.Width, image.Width), Map(local.Y, display.Height, image.Height));
        }

        internal static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

        internal static Rectangle Place(Point at, Size size, Rectangle work, int gap, Rectangle obstacle = default)
        {
            int Axis(int point, int length, int min, int max, bool preferBefore = false)
            {
                int n = preferBefore ? point - gap - length : point + gap;
                if (!preferBefore && n + length > max) n = point - gap - length;
                else if (preferBefore && n < min) n = point + gap;
                return Math.Max(min, Math.Min(n, max - length));
            }
            var rect = new Rectangle(Axis(at.X, size.Width, work.Left, work.Right),
                Axis(at.Y, size.Height, work.Top, work.Bottom), size.Width, size.Height);
            if (!obstacle.IsEmpty && rect.IntersectsWith(obstacle))
            {
                var flippedY = new Rectangle(rect.X, Axis(at.Y, size.Height, work.Top, work.Bottom, true), size.Width, size.Height);
                if (!flippedY.IntersectsWith(obstacle)) return flippedY;
                var flippedX = new Rectangle(Axis(at.X, size.Width, work.Left, work.Right, true), rect.Y, size.Width, size.Height);
                if (!flippedX.IntersectsWith(obstacle)) return flippedX;
            }
            return rect;
        }

        internal static void Draw(Graphics g, Bitmap source, Point pixel, Rectangle bounds, float scale, Point? coordinates)
        {
            int Px(int n) => (int)Math.Round(n * scale);
            bool selection = coordinates.HasValue;
            int h = Px(selection ? 136 : 58);
            var color = source.GetPixel(pixel.X, pixel.Y);
            var saved = g.Save();
            try
            {
                g.TranslateTransform(bounds.X, bounds.Y);
                var box = new Rectangle(0, 0, bounds.Width - 1, bounds.Height - 1);
                using (var outline = ToolIconButton.RoundedPath(box, Px(8)))
                {
                    g.SetClip(outline, CombineMode.Intersect);
                    g.FillRectangle(Brushes.White, box);
                    var lens = new Rectangle(0, 0, box.Width, h);
                    g.FillRectangle(Brushes.DimGray, lens);

                    int step = Math.Max(3, Px(selection ? 3 : 6));
                    int dx = box.Width / 2 - step / 2, dy = h / 2 - step / 2;
                    int rx = box.Width / (step * 2) + 2, ry = h / (step * 2) + 2;
                    var src = Rectangle.Intersect(new Rectangle(pixel.X - rx, pixel.Y - ry, rx * 2 + 1, ry * 2 + 1),
                        new Rectangle(Point.Empty, source.Size));
                    var dest = new Rectangle(dx + (src.Left - pixel.X) * step, dy + (src.Top - pixel.Y) * step,
                        src.Width * step, src.Height * step);
                    var zoom = g.Save();
                    g.SetClip(lens, CombineMode.Intersect);
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(source, dest, src, GraphicsUnit.Pixel);
                    g.Restore(zoom);

                    using (var cross = new Pen(CrosshairGreen, Math.Max(1.5f, 2f * scale)))
                    {
                        g.DrawLine(cross, 0, h / 2, dx - 1, h / 2);
                        g.DrawLine(cross, dx + step, h / 2, box.Width, h / 2);
                        g.DrawLine(cross, box.Width / 2, 0, box.Width / 2, dy - 1);
                        g.DrawLine(cross, box.Width / 2, dy + step, box.Width / 2, h);
                        var centerRect = new Rectangle(dx, dy, step, step);
                        g.DrawRectangle(Pens.White, centerRect);
                    }

                    using (var div = new Pen(DividerColor)) g.DrawLine(div, 0, h, box.Width, h);

                    if (selection)
                    {
                        using (var font = new Font("Microsoft YaHei UI", 11.5f * scale, GraphicsUnit.Pixel))
                        using (var mono = new Font("Segoe UI", 12f * scale, GraphicsUnit.Pixel))
                        {
                            TextRenderer.DrawText(g, "坐标", font, new Rectangle(Px(8), h + Px(4), Px(32), Px(20)), LabelInk,
                                TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.Left |
                                TextFormatFlags.PreserveGraphicsTranslateTransform | TextFormatFlags.PreserveGraphicsClipping);
                            TextRenderer.DrawText(g, $"{coordinates.Value.X}, {coordinates.Value.Y}", mono, new Rectangle(Px(38), h + Px(4), Px(90), Px(20)), ValueInk,
                                TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.Right |
                                TextFormatFlags.PreserveGraphicsTranslateTransform | TextFormatFlags.PreserveGraphicsClipping);

                            TextRenderer.DrawText(g, "色值", font, new Rectangle(Px(8), h + Px(25), Px(32), Px(20)), LabelInk,
                                TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.Left |
                                TextFormatFlags.PreserveGraphicsTranslateTransform | TextFormatFlags.PreserveGraphicsClipping);

                            int swSz = Px(11);
                            using (var fill = new SolidBrush(color))
                            using (var chip = ToolIconButton.RoundedPath(new Rectangle(Px(44), h + Px(30), swSz, swSz), Px(2)))
                            {
                                g.FillPath(fill, chip);
                                using (var cpen = new Pen(DividerColor)) g.DrawPath(cpen, chip);
                            }
                            TextRenderer.DrawText(g, Hex(color), mono, new Rectangle(Px(58), h + Px(25), Px(70), Px(20)), ValueInk,
                                TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.Right |
                                TextFormatFlags.PreserveGraphicsTranslateTransform | TextFormatFlags.PreserveGraphicsClipping);
                        }
                    }
                    else
                    {
                        using (var mono = new Font("Segoe UI", 12.5f * scale, GraphicsUnit.Pixel))
                        {
                            int swSz = Px(13);
                            using (var fill = new SolidBrush(color))
                            using (var chip = ToolIconButton.RoundedPath(new Rectangle(Px(10), h + Px(7), swSz, swSz), Px(2)))
                            {
                                g.FillPath(fill, chip);
                                using (var cpen = new Pen(DividerColor)) g.DrawPath(cpen, chip);
                            }
                            TextRenderer.DrawText(g, Hex(color), mono, new Rectangle(Px(28), h + Px(4), Px(76), Px(20)), ValueInk,
                                TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.Left |
                                TextFormatFlags.PreserveGraphicsTranslateTransform | TextFormatFlags.PreserveGraphicsClipping);
                        }
                    }

                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var pen = new Pen(Color.FromArgb(0x14, 0x17, 0x19, 0x1D), Math.Max(1f, scale)))
                        g.DrawPath(pen, outline);
                }
            }
            finally { g.Restore(saved); }
        }
    }

    internal sealed class ColorLensWindow : Form
    {
        private Bitmap image;
        private Point pixel;
        private float scale = 1f;
        private readonly LensBtn copyBtn, retryBtn, closeBtn;
        private readonly Font hintFont = new Font("Microsoft YaHei UI", 8f);
        private readonly Font btnFont = new Font("Microsoft YaHei UI", 7.8f);
        internal bool Locked { get; private set; }

        internal ColorLensWindow(Action cancel)
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            TopMost = DoubleBuffered = true;
            BackColor = Color.White;

            copyBtn = new LensBtn("复制", btnFont, Color.FromArgb(240, 245, 251), Color.FromArgb(32, 91, 158));
            retryBtn = new LensBtn("重取", btnFont, Color.FromArgb(244, 246, 249), Color.FromArgb(65, 76, 88));
            closeBtn = new LensBtn("退出", btnFont, Color.FromArgb(253, 241, 242), Color.FromArgb(188, 62, 50));

            copyBtn.Click += (s, e) =>
            {
                try
                {
                    Clipboard.SetDataObject(CaptureLens.Hex(image.GetPixel(pixel.X, pixel.Y)), true, 10, 30);
                    copyBtn.Text = "已复制";
                    copyBtn.Invalidate();
                }
                catch (System.Runtime.InteropServices.ExternalException) { }
            };
            retryBtn.Click += (s, e) => { Locked = false; Hide(); };
            closeBtn.Click += (s, e) => cancel?.Invoke();

            Controls.AddRange(new Control[] { copyBtn, retryBtn, closeBtn });
            MouseDown += (s, e) => { if (e.Button == MouseButtons.Right) cancel?.Invoke(); };
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x08000080; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
                return FormChrome.WithShadow(cp);
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0084 && !Locked) // WM_NCHITTEST: pass through when unlocked for jitter-free pixel tracking
            {
                m.Result = (IntPtr)(-1);
                return;
            }
            base.WndProc(ref m);
        }

        internal void Follow(Form owner, Bitmap source, Point sample, Point cursor, bool locked, Rectangle toolbarObstacle = default)
        {
            if (Locked && !locked) return;
            var screen = Screen.FromPoint(cursor);
            image = source;
            pixel = sample;
            Locked = locked;
            scale = UiDpi.FactorForScreen(screen);
            int Px(int n) => (int)Math.Round(n * scale);
            var size = new Size(Px(112), Px(114));
            var rect = CaptureLens.Place(cursor, size, screen.WorkingArea, Px(14), toolbarObstacle);
            if (Size != rect.Size)
            {
                Size = rect.Size;
                using (var path = ToolIconButton.RoundedPath(ClientRectangle, Px(8)))
                {
                    var old = Region;
                    Region = new Region(path);
                    old?.Dispose();
                }
            }

            int bw = Px(32), bh = Px(22), gap = Px(3), by = Height - Px(27);
            int sx = (Width - (bw * 3 + gap * 2)) / 2;
            copyBtn.Bounds = new Rectangle(sx, by, bw, bh);
            retryBtn.Bounds = new Rectangle(copyBtn.Right + gap, by, bw, bh);
            closeBtn.Bounds = new Rectangle(retryBtn.Right + gap, by, bw, bh);

            copyBtn.Visible = retryBtn.Visible = closeBtn.Visible = locked;
            if (locked) copyBtn.Text = "复制";
            Location = rect.Location;
            if (!Visible) Show(owner);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (image == null) return;
            CaptureLens.Draw(e.Graphics, image, pixel, ClientRectangle, scale, null);
            if (!Locked)
            {
                int Px(int n) => (int)Math.Round(n * scale);
                var footRect = new Rectangle(Px(4), Height - Px(28), Width - Px(8), Px(22));
                TextRenderer.DrawText(e.Graphics, "单击锁定 · 右键退出", hintFont, footRect, Color.FromArgb(0x55, 0x60, 0x6B),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { hintFont.Dispose(); btnFont.Dispose(); }
            base.Dispose(disposing);
        }

        private sealed class LensBtn : Control
        {
            private readonly Color bg, fg;
            private bool hover;
            internal LensBtn(string text, Font font, Color bg, Color fg)
            {
                Text = text;
                Font = font;
                this.bg = bg;
                this.fg = fg;
                DoubleBuffered = true;
                Cursor = Cursors.Hand;
                MouseEnter += (s, e) => { hover = true; Invalidate(); };
                MouseLeave += (s, e) => { hover = false; Invalidate(); };
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.Clear(Color.White);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var col = hover ? ControlPaint.Dark(bg, 0.04f) : bg;
                using (var path = ToolIconButton.RoundedPath(new Rectangle(0, 0, Width - 1, Height - 1), 4))
                using (var fill = new SolidBrush(col))
                    e.Graphics.FillPath(fill, path);
                TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, fg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            }
        }
    }
}
