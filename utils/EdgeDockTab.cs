using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace KimNotes.utils
{
    internal enum EdgeDockSide { Top, Left, Right }

    /// <summary>
    /// 对应 WPF NoteEdgeTab：28x68 / 68x28 DIP 全四角 7px 圆角、支持沿屏幕边缘拖拽与悬停展开预览，供便签与待办复用。
    /// </summary>
    internal sealed class EdgeDockTab : Form
    {
        private const int ShortSide = 28;
        private const int LongSide = 68;
        private const string DefaultCaption = "小羊便签";
        private static readonly char[] LineBreaks = { '\r', '\n', '\u0085', '\u2028', '\u2029' };

        private readonly EdgeDockSide side;
        private readonly bool followCardTheme;
        private NoteTheme theme;
        private string fullTitle;
        private string[] characters;
        private Font titleFont;
        private int lineHeight;
        private int cornerRadius;
        private float scale;
        private readonly Action onClick;
        private readonly Action onHoverEnter;
        private readonly Action onHoverLeave;
        private readonly Func<IEnumerable<Rectangle>> occupiedProvider;

        private bool hovering;
        private bool pressed;
        private bool dragging;
        private Point? pressCursor;
        private Rectangle dragStartBounds;
        private Rectangle dragEdgeSpan;

        internal EdgeDockSide Side => side;
        internal Rectangle TargetWorkArea { get; private set; }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00000080 | 0x08000000; // WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE
                return cp;
            }
        }

        private EdgeDockTab(NoteTheme theme, bool followCardTheme, EdgeDockSide side, Rectangle workArea,
            Rectangle bounds, string title, float scale, Action onClick,
            Action onHoverEnter, Action onHoverLeave, Func<IEnumerable<Rectangle>> occupiedProvider)
        {
            this.theme = NoteTheme.Resolve((theme ?? NoteTheme.Current()).Id);
            this.followCardTheme = followCardTheme;
            this.side = side;
            TargetWorkArea = workArea;
            this.scale = Math.Max(1f, scale);
            this.onClick = onClick;
            this.onHoverEnter = onHoverEnter;
            this.onHoverLeave = onHoverLeave;
            this.occupiedProvider = occupiedProvider;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            DoubleBuffered = true;
            Cursor = Cursors.Hand;

            titleFont = new Font("Microsoft YaHei UI", 13f * this.scale, FontStyle.Regular, GraphicsUnit.Pixel);
            lineHeight = (int)Math.Round(15.5 * this.scale);
            cornerRadius = (int)Math.Round(7 * this.scale);

            SetTitle(title);
            Bounds = bounds;
            ApplyPalette(this.theme);
            FormChrome.ApplyWindowCorners(this, 7, this.scale);
        }

        internal void SetTitle(string title)
        {
            fullTitle = FirstLineCaption(title);
            characters = FormatCharacters(fullTitle);
            AccessibleName = "展开：" + fullTitle;
            Invalidate();
        }

        internal void ApplyPalette(NoteTheme newTheme)
        {
            theme = NoteTheme.Resolve((newTheme ?? NoteTheme.Current()).Id);
            var p = DesktopPalette.For(theme);
            BackColor = followCardTheme ? p.Chrome : p.EdgeChrome;
            Invalidate();
        }

        internal static string FirstLineCaption(string text)
        {
            if (string.IsNullOrEmpty(text)) return DefaultCaption;
            int breakAt = text.IndexOfAny(LineBreaks);
            string first = (breakAt < 0 ? text : text.Substring(0, breakAt)).Trim();
            return first.Length == 0 ? DefaultCaption : first;
        }

        private static string[] FormatCharacters(string heading)
        {
            var elements = StringInfo.GetTextElementEnumerator(FirstLineCaption(heading));
            var visible = new List<string>(4);
            while (visible.Count < 4 && elements.MoveNext())
            {
                string el = elements.GetTextElement();
                if (!string.IsNullOrWhiteSpace(el)) visible.Add(el);
            }
            return visible.ToArray();
        }

        internal static EdgeDockSide? FindDockSide(Point cursor, Rectangle screen, Rectangle workArea,
            IEnumerable<Rectangle> allScreens, int threshold)
        {
            if (!workArea.Contains(cursor)) return null;
            bool leftShared = false, rightShared = false, topShared = false;
            foreach (var other in allScreens)
            {
                if (other == screen) continue;
                bool verticalOverlap = Math.Max(other.Top, screen.Top) < Math.Min(other.Bottom, screen.Bottom);
                bool horizontalOverlap = Math.Max(other.Left, screen.Left) < Math.Min(other.Right, screen.Right);
                leftShared |= verticalOverlap && other.Right == screen.Left;
                rightShared |= verticalOverlap && other.Left == screen.Right;
                topShared |= horizontalOverlap && other.Bottom == screen.Top;
            }
            int fromTop = cursor.Y - workArea.Top;
            int fromLeft = cursor.X - workArea.Left;
            int fromRight = workArea.Right - 1 - cursor.X;
            int nearest = Math.Min(fromTop, Math.Min(fromLeft, fromRight));
            if (nearest > threshold || (topShared && fromTop == nearest) ||
                (leftShared && fromLeft == nearest) || (rightShared && fromRight == nearest)) return null;
            if (fromTop == nearest) return EdgeDockSide.Top;
            return fromLeft == nearest ? EdgeDockSide.Left : EdgeDockSide.Right;
        }

        internal static EdgeDockTab TryCreate(Point cursor, string title, NoteTheme theme, bool followCardTheme,
            Action onClick, Action onHoverEnter = null, Action onHoverLeave = null)
        {
            var screens = Screen.AllScreens;
            var screen = screens.FirstOrDefault(s => s.Bounds.Contains(cursor));
            if (screen == null) return null;
            var work = screen.WorkingArea;
            float scale = UiDpi.FactorForScreen(screen);
            int threshold = Math.Max(12, (int)Math.Round(18 * scale));
            var side = FindDockSide(cursor, screen.Bounds, work, screens.Select(s => s.Bounds), threshold);
            if (!side.HasValue) return null;

            bool horizontal = side.Value == EdgeDockSide.Top;
            int w = Math.Min(work.Width, (int)Math.Round((horizontal ? LongSide : ShortSide) * scale));
            int h = Math.Min(work.Height, (int)Math.Round((horizontal ? ShortSide : LongSide) * scale));
            int gap = Math.Max(2, (int)Math.Round(4 * scale));

            var occupied = Application.OpenForms.OfType<EdgeDockTab>().Where(t => !t.IsDisposed && t.Visible)
                .Select(t => t.Bounds).ToArray();
            var bounds = FindFreeBounds(side.Value, work, cursor, new Size(w, h), gap, occupied);

            return new EdgeDockTab(theme, followCardTheme, side.Value, work, bounds, title, scale,
                onClick, onHoverEnter, onHoverLeave,
                () => Application.OpenForms.OfType<EdgeDockTab>().Where(t => !t.IsDisposed && t.Visible)
                    .Select(t => t.Bounds));
        }

        private static Rectangle FindFreeBounds(EdgeDockSide side, Rectangle work, Point cursor, Size tabSize, int gap, Rectangle[] occupied)
        {
            bool horizontal = side == EdgeDockSide.Top;
            int x = horizontal ? Clamp(cursor.X - tabSize.Width / 2, work.Left, work.Right - tabSize.Width)
                : side == EdgeDockSide.Left ? work.Left : work.Right - tabSize.Width;
            int y = horizontal ? work.Top : Clamp(cursor.Y - tabSize.Height / 2, work.Top, work.Bottom - tabSize.Height);
            var candidate0 = new Rectangle(x, y, tabSize.Width, tabSize.Height);

            int min = horizontal ? work.Left : work.Top;
            int max = horizontal ? work.Right - tabSize.Width : work.Bottom - tabSize.Height;
            int step = (horizontal ? tabSize.Width : tabSize.Height) + gap;
            for (int offset = 0; offset <= max - min + step; offset += step)
            {
                foreach (int shift in new[] { offset, -offset })
                {
                    var candidate = candidate0;
                    if (horizontal) candidate.X = Clamp(x + shift, min, max);
                    else candidate.Y = Clamp(y + shift, min, max);
                    if (!occupied.Any(rect => rect.IntersectsWith(candidate))) return candidate;
                }
            }
            return candidate0;
        }

        internal Rectangle WindowBoundsBeside(Size windowSize, int inset, bool leaveTabVisible)
        {
            var tab = Bounds;
            var work = Screen.FromRectangle(tab).WorkingArea;
            int x = tab.Left;
            if (side == EdgeDockSide.Left) x = (leaveTabVisible ? tab.Right : work.Left) + inset;
            if (side == EdgeDockSide.Right) x = (leaveTabVisible ? tab.Left : work.Right) - windowSize.Width - inset;
            int y = side == EdgeDockSide.Top ? (leaveTabVisible ? tab.Bottom : work.Top) + inset : tab.Top;
            return CardPlacement.StayInside(new Rectangle(x, y, windowSize.Width, windowSize.Height), work);
        }

        internal static int Clamp(int value, int min, int max) => Math.Max(min, Math.Min(value, Math.Max(min, max)));

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int disable = 1;
            DwmSetWindowAttribute(Handle, 3, ref disable, sizeof(int));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var p = DesktopPalette.For(theme);
            Color fill = followCardTheme ? p.Chrome : p.EdgeChrome;
            if (hovering && !pressed) fill = DesktopPalette.Mix(fill, p.Accent, 0.08f);
            e.Graphics.Clear(fill);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

            using (var pen = new Pen(p.WindowEdge))
            using (var path = ToolIconButton.RoundedPath(new Rectangle(0, 0, Width - 1, Height - 1), cornerRadius))
                e.Graphics.DrawPath(pen, path);

            Color textCol = followCardTheme ? p.Ink : p.ChromeText;
            if (pressed) textCol = Color.FromArgb(190, textCol);

            const TextFormatFlags flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            if (side == EdgeDockSide.Top)
            {
                TextRenderer.DrawText(e.Graphics, string.Concat(characters), titleFont, ClientRectangle, textCol, flags);
                return;
            }
            int top = (Height - lineHeight * characters.Length) / 2;
            foreach (string ch in characters)
            {
                TextRenderer.DrawText(e.Graphics, ch, titleFont, new Rectangle(0, top, Width, lineHeight), textCol, flags);
                top += lineHeight;
            }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            hovering = true;
            Invalidate();
            onHoverEnter?.Invoke();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hovering = false;
            Invalidate();
            onHoverLeave?.Invoke();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            pressCursor = Cursor.Position;
            dragStartBounds = Bounds;
            var screen = Screen.FromRectangle(dragStartBounds);
            dragEdgeSpan = screen.WorkingArea;
            pressed = true;
            dragging = false;
            Capture = true;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!pressCursor.HasValue || !Capture) return;
            var cursor = Cursor.Position;
            int dx = cursor.X - pressCursor.Value.X;
            int dy = cursor.Y - pressCursor.Value.Y;
            int threshold = Math.Max(4, (int)Math.Round(4 * scale));
            if (!dragging && Math.Abs(dx) < threshold && Math.Abs(dy) < threshold) return;
            dragging = true;

            bool horizontal = side == EdgeDockSide.Top;
            var next = dragStartBounds;
            if (horizontal)
                next.X = Clamp(dragStartBounds.X + dx, dragEdgeSpan.Left, dragEdgeSpan.Right - next.Width);
            else
                next.Y = Clamp(dragStartBounds.Y + dy, dragEdgeSpan.Top, dragEdgeSpan.Bottom - next.Height);

            var others = occupiedProvider?.Invoke().Where(r => r != Bounds).ToArray() ?? Array.Empty<Rectangle>();
            int gap = Math.Max(2, (int)Math.Round(4 * scale));
            foreach (var r in others)
            {
                if (!next.IntersectsWith(Rectangle.Inflate(r, horizontal ? gap : 0, horizontal ? 0 : gap))) continue;
                if (horizontal)
                {
                    if (dx > 0) next.X = r.Left - next.Width - gap;
                    else next.X = r.Right + gap;
                    next.X = Clamp(next.X, dragEdgeSpan.Left, dragEdgeSpan.Right - next.Width);
                }
                else
                {
                    if (dy > 0) next.Y = r.Top - next.Height - gap;
                    else next.Y = r.Bottom + gap;
                    next.Y = Clamp(next.Y, dragEdgeSpan.Top, dragEdgeSpan.Bottom - next.Height);
                }
            }
            if (next.Location != Location && !others.Any(r => r.IntersectsWith(next)))
                Location = next.Location;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            bool wasDragging = dragging;
            bool inside = ClientRectangle.Contains(e.Location);
            pressCursor = null;
            pressed = false;
            dragging = false;
            Capture = false;
            Invalidate();
            if (!wasDragging && inside)
                BeginInvoke((Action)(() => { if (!IsDisposed && !Disposing) onClick?.Invoke(); }));
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture)
            {
                pressCursor = null;
                pressed = false;
                dragging = false;
                Invalidate();
            }
            base.OnMouseCaptureChanged(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) titleFont?.Dispose();
            base.Dispose(disposing);
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
    }
}
