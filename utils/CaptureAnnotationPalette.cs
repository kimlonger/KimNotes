using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace KimNotes.utils
{
    internal enum CaptureAnnotationTool { None, Rect, Arrow, Pen, Text, Mosaic }

    /// <summary>
    /// 对应 WPF 截图标注调色浮点面板：记住各工具的颜色/粗细/填充/字号，贴靠工具栏展开（马赛克工具隐藏）。
    /// </summary>
    internal sealed class CaptureAnnotationPalette : Form
    {
        internal static readonly Color[] PaletteColors =
        {
            Color.FromArgb(0x0E, 0xAE, 0xF3),
            Color.FromArgb(0x8D, 0xD5, 0x00),
            Color.FromArgb(0xFF, 0xC0, 0x00),
            Color.FromArgb(0x46, 0x46, 0x46),
            Color.FromArgb(0xFF, 0xFF, 0xFF),
            Color.FromArgb(0xDE, 0x42, 0x4A)
        };
        internal static readonly float[] StrokeWidths = { 1.5f, 2.5f, 5.0f };
        internal static readonly int[] TextPresetSizes = { 11, 14, 22 };

        private static readonly Dictionary<CaptureAnnotationTool, int> colorByTool = new Dictionary<CaptureAnnotationTool, int>
        {
            [CaptureAnnotationTool.Rect] = 5,
            [CaptureAnnotationTool.Arrow] = 5,
            [CaptureAnnotationTool.Pen] = 5,
            [CaptureAnnotationTool.Text] = 5
        };
        private static readonly Dictionary<CaptureAnnotationTool, int> widthByTool = new Dictionary<CaptureAnnotationTool, int>
        {
            [CaptureAnnotationTool.Rect] = 1,
            [CaptureAnnotationTool.Arrow] = 1,
            [CaptureAnnotationTool.Pen] = 1
        };
        private static bool rectFilled;
        private static int textFontSize = 14;

        private CaptureAnnotationTool currentTool = CaptureAnnotationTool.None;
        private float scale = 1f;
        private DesktopPalette themePalette;
        private readonly Font smallFont = new Font("Microsoft YaHei UI", 8.2f);
        private int hoverHit = -1;

        internal event Action Changed;

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 | 0x00000080; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
                return FormChrome.WithShadow(cp);
            }
        }

        internal CaptureAnnotationPalette()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
            themePalette = DesktopPalette.For(NoteTheme.Current());
            BackColor = themePalette.Surface;
        }

        internal static Color CurrentColor(CaptureAnnotationTool tool)
        {
            int idx = colorByTool.TryGetValue(tool, out int saved) ? saved : 5;
            return PaletteColors[Math.Max(0, Math.Min(PaletteColors.Length - 1, idx))];
        }

        internal static float CurrentWidth(CaptureAnnotationTool tool)
        {
            int idx = widthByTool.TryGetValue(tool, out int saved) ? saved : 1;
            return StrokeWidths[Math.Max(0, Math.Min(StrokeWidths.Length - 1, idx))];
        }

        internal static bool CurrentRectFilled() => rectFilled;
        internal static int CurrentTextSize() => textFontSize;

        internal static void SetTextSize(int size)
        {
            textFontSize = Math.Max(8, Math.Min(72, size));
        }

        internal void ShowForTool(Form owner, Control anchorToolbar, CaptureAnnotationTool tool)
        {
            if (tool == CaptureAnnotationTool.None || tool == CaptureAnnotationTool.Mosaic ||
                anchorToolbar == null || anchorToolbar.IsDisposed || !anchorToolbar.Visible)
            {
                currentTool = tool;
                if (Visible) Hide();
                return;
            }

            currentTool = tool;
            themePalette = DesktopPalette.For(NoteTheme.Current());
            BackColor = themePalette.Surface;
            var screen = Screen.FromControl(anchorToolbar);
            scale = UiDpi.FactorForScreen(screen);

            int h = Px(32);
            int width = ComputeWidth();
            Size = new Size(width, h);
            using (var p = ToolIconButton.RoundedPath(new Rectangle(Point.Empty, Size), Px(7)))
            {
                var old = Region;
                Region = new Region(p);
                old?.Dispose();
            }

            Rectangle barRect = anchorToolbar is Form ? anchorToolbar.Bounds : anchorToolbar.RectangleToScreen(anchorToolbar.ClientRectangle);
            Rectangle wa = screen.WorkingArea;
            int gap = Px(6);
            int x = barRect.Left;
            if (x + Width > wa.Right - 4) x = wa.Right - Width - 4;
            x = Math.Max(wa.Left + 4, x);

            int y = barRect.Bottom + gap;
            if (y + Height > wa.Bottom - 4) y = barRect.Top - gap - Height;
            y = Math.Max(wa.Top + 4, Math.Min(y, wa.Bottom - Height - 4));

            Location = new Point(x, y);
            if (!Visible)
            {
                if (owner != null && !owner.IsDisposed && owner.Visible) Show(owner);
                else Show();
            }
            Invalidate();
        }

        private int Px(double v) => (int)Math.Round(v * scale);

        private int ComputeWidth()
        {
            int leftPad = Px(8);
            int swGroup = PaletteColors.Length * Px(20) + Px(4);
            int sep = Px(8);
            int rightGroup = currentTool == CaptureAnnotationTool.Text ? (3 * Px(26) + Px(6))
                : currentTool == CaptureAnnotationTool.Rect ? (3 * Px(22) + Px(26) + Px(8))
                : (3 * Px(22) + Px(6));
            return leftPad * 2 + swGroup + sep + rightGroup;
        }

        private IEnumerable<(int Code, Rectangle Bounds)> HitRegions()
        {
            int x = Px(8);
            int cy = Height / 2;
            int swSz = Px(20);
            for (int i = 0; i < PaletteColors.Length; i++)
            {
                yield return (i, new Rectangle(x, cy - swSz / 2, swSz, swSz));
                x += swSz;
            }
            x += Px(12);

            if (currentTool == CaptureAnnotationTool.Text)
            {
                int bw = Px(26), bh = Px(22);
                for (int i = 0; i < TextPresetSizes.Length; i++)
                {
                    yield return (100 + i, new Rectangle(x, cy - bh / 2, bw, bh));
                    x += bw + Px(2);
                }
            }
            else
            {
                int bw = Px(22), bh = Px(22);
                for (int i = 0; i < StrokeWidths.Length; i++)
                {
                    yield return (200 + i, new Rectangle(x, cy - bh / 2, bw, bh));
                    x += bw;
                }
                if (currentTool == CaptureAnnotationTool.Rect)
                {
                    x += Px(4);
                    yield return (300, new Rectangle(x, cy - bh / 2, Px(22), bh));
                }
            }
        }

        private int HitAt(Point pt)
        {
            foreach (var item in HitRegions())
                if (item.Bounds.Contains(pt)) return item.Code;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int hit = HitAt(e.Location);
            Cursor = hit >= 0 ? Cursors.Hand : Cursors.Default;
            if (hit != hoverHit) { hoverHit = hit; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hoverHit != -1) { hoverHit = -1; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            int hit = HitAt(e.Location);
            if (hit < 0) return;

            if (hit < PaletteColors.Length)
            {
                colorByTool[currentTool] = hit;
            }
            else if (hit >= 100 && hit < 103)
            {
                textFontSize = TextPresetSizes[hit - 100];
            }
            else if (hit >= 200 && hit < 203)
            {
                widthByTool[currentTool] = hit - 200;
            }
            else if (hit == 300)
            {
                rectFilled = !rectFilled;
            }
            Invalidate();
            Changed?.Invoke();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var p = themePalette;
            g.Clear(p.Surface);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            int selColorIdx = colorByTool.TryGetValue(currentTool, out int ci) ? ci : 5;
            int selWidthIdx = widthByTool.TryGetValue(currentTool, out int wi) ? wi : 1;

            int sepX = Px(8) + PaletteColors.Length * Px(20) + Px(6);
            using (var sepPen = new Pen(p.Line))
                g.DrawLine(sepPen, sepX, Px(7), sepX, Height - Px(7));

            foreach (var item in HitRegions())
            {
                bool isHover = item.Code == hoverHit;
                var r = item.Bounds;

                if (item.Code < PaletteColors.Length)
                {
                    bool sel = item.Code == selColorIdx;
                    if (isHover && !sel)
                    {
                        using (var hp = ToolIconButton.RoundedPath(r, Px(4)))
                        using (var hb = new SolidBrush(p.Tint))
                            g.FillPath(hb, hp);
                    }
                    int dot = Px(13);
                    var dr = new Rectangle(r.X + (r.Width - dot) / 2, r.Y + (r.Height - dot) / 2, dot, dot);
                    using (var fill = new SolidBrush(PaletteColors[item.Code])) g.FillEllipse(fill, dr);
                    if (PaletteColors[item.Code] == Color.White)
                    {
                        using (var wpen = new Pen(p.Line)) g.DrawEllipse(wpen, dr);
                    }
                    if (sel)
                    {
                        var ring = Rectangle.Inflate(dr, Px(2), Px(2));
                        using (var rpen = new Pen(p.Accent, Math.Max(1.4f, 1.6f * scale))) g.DrawEllipse(rpen, ring);
                    }
                }
                else if (item.Code >= 100 && item.Code < 103)
                {
                    int szVal = TextPresetSizes[item.Code - 100];
                    bool sel = textFontSize == szVal;
                    if (sel || isHover)
                    {
                        using (var bp = ToolIconButton.RoundedPath(r, Px(4)))
                        using (var bb = new SolidBrush(sel ? p.Accent : p.Tint))
                            g.FillPath(bb, bp);
                    }
                    string lbl = item.Code == 100 ? "小" : item.Code == 101 ? "中" : "大";
                    TextRenderer.DrawText(g, lbl, smallFont, r, sel ? p.PrimaryInk : p.Ink,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                }
                else if (item.Code >= 200 && item.Code < 203)
                {
                    int idx = item.Code - 200;
                    bool sel = idx == selWidthIdx;
                    if (sel || isHover)
                    {
                        using (var bp = ToolIconButton.RoundedPath(r, Px(4)))
                        using (var bb = new SolidBrush(sel ? p.Tint : DesktopPalette.Over(p.Surface, p.ToolHover)))
                            g.FillPath(bb, bp);
                    }
                    float dotD = (idx == 0 ? 4f : idx == 1 ? 6.5f : 9.5f) * scale;
                    var dotRect = new RectangleF(r.X + (r.Width - dotD) / 2f, r.Y + (r.Height - dotD) / 2f, dotD, dotD);
                    using (var fill = new SolidBrush(sel ? p.Accent : p.Icon))
                        g.FillEllipse(fill, dotRect);
                }
                else if (item.Code == 300)
                {
                    bool sel = rectFilled;
                    if (sel || isHover)
                    {
                        using (var bp = ToolIconButton.RoundedPath(r, Px(4)))
                        using (var bb = new SolidBrush(sel ? p.Tint : DesktopPalette.Over(p.Surface, p.ToolHover)))
                            g.FillPath(bb, bp);
                    }
                    var sq = new Rectangle(r.X + (r.Width - Px(11)) / 2, r.Y + (r.Height - Px(11)) / 2, Px(11), Px(11));
                    if (rectFilled)
                    {
                        using (var fill = new SolidBrush(p.Accent)) g.FillRectangle(fill, sq);
                    }
                    else
                    {
                        using (var pen = new Pen(p.Icon, Math.Max(1.4f, 1.5f * scale))) g.DrawRectangle(pen, sq);
                    }
                }
            }

            using (var borderPath = ToolIconButton.RoundedPath(new Rectangle(0, 0, Width - 1, Height - 1), Px(7)))
            using (var pen = new Pen(p.WindowEdge))
                g.DrawPath(pen, borderPath);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) smallFont.Dispose();
            base.Dispose(disposing);
        }
    }
}
