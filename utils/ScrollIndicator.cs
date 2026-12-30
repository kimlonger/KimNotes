using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace KimNotes.utils
{
    // A narrow painted thumb with a wider target. Keep the track in the list's
    // own gutter so the card layout doesn't jump when overflow starts or stops.
    internal sealed class ScrollIndicator : Control
    {
        private readonly Action<int> scroll;
        private int extent, viewport, offset, unit, dragStart;
        private bool over;
        private Color ink;

        internal ScrollIndicator(Action<int> scrollTo)
        {
            scroll = scrollTo;
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            AccessibleName = "滚动列表";
            AccessibleRole = AccessibleRole.ScrollBar;
            TabStop = false;
            Visible = false;
        }

        internal void Sync(int total, int page, int position, NoteTheme theme, Color background)
        {
            int size = Math.Max(2, (int)Math.Round(3 * DeviceDpi / 96.0));
            if (extent != total || viewport != page || position != offset || unit != size ||
                background != BackColor || ink != theme.Icon)
            {
                extent = total;
                viewport = page;
                offset = Math.Min(Math.Max(0, position), Math.Max(0, total - page));
                BackColor = background;
                unit = size;
                ink = theme.Icon;
                Invalidate();
            }
            bool needed = total > page && page > 0;
            if (!needed && Capture) Capture = false;
            if (Visible != needed) Visible = needed;
        }

        private int ThumbHeight
        {
            get
            {
                int minimum = Math.Min(Height, unit * 7);
                int maximum = Math.Max(minimum, Math.Min(unit * 32, Height * 2 / 3));
                return Math.Max(minimum, Math.Min(maximum, (int)((long)Height * viewport / Math.Max(1, extent))));
            }
        }

        private int ThumbTop => (int)Math.Round(offset * (double)(Height - ThumbHeight) / Math.Max(1, extent - viewport));

        protected override void OnPaint(PaintEventArgs e)
        {
            if (extent <= viewport || Width < 2 || ThumbHeight < 2) return;
            int w = Math.Min(Width - 1, unit + (over || Capture ? Math.Max(1, unit / 2) : 0));
            var bounds = new Rectangle((Width - w) / 2, ThumbTop, w, ThumbHeight - 1);
            var color = NoteTheme.Mix(BackColor, ink, Capture ? .88f : over ? .69f : .42f);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = ToolIconButton.RoundedPath(bounds, Math.Max(1, w / 2)))
            using (var b = new SolidBrush(color)) e.Graphics.FillPath(b, path);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            dragStart = e.Y - ThumbTop;
            if (dragStart < 0 || dragStart >= ThumbHeight) dragStart = ThumbHeight / 2;
            Capture = true;
            MoveTo(e.Y);
        }

        private void MoveTo(int y)
        {
            int range = Height - ThumbHeight;
            if (range <= 0 || extent <= viewport) return;
            double fraction = Math.Max(0, Math.Min(1, (y - dragStart) / (double)range));
            scroll((int)Math.Round((extent - viewport) * fraction));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (Capture && e.Button == MouseButtons.Left) MoveTo(e.Y);
        }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); over = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); over = false; Invalidate(); }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); Invalidate(); }
    }
}
