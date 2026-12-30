using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace KimNotes.utils
{
    internal static class CardPlacement
    {
        private static int Fit(int value, int start, int length, int size)
            => Math.Max(start, Math.Min(value, start + Math.Max(0, length - size)));

        internal static Rectangle StayInside(Rectangle bounds, Rectangle work)
        {
            int w = Math.Min(work.Width, bounds.Width), h = Math.Min(work.Height, bounds.Height);
            return new Rectangle(Fit(bounds.Left, work.Left, work.Width, w), Fit(bounds.Top, work.Top, work.Height, h), w, h);
        }

        private static int Map(int position, int oldOrigin, int oldSpan, int oldSize, int origin, int span, int size)
        {
            // Anchor the card within its monitor, even when the monitor has
            // moved to the other side of (0,0). Preserve both edge alignments.
            if (oldSpan <= 0) return position;
            double fraction = oldSpan <= oldSize ? 0 : ((double)position - oldOrigin) / (oldSpan - oldSize);
            return origin + (int)Math.Round(Math.Min(1, Math.Max(0, fraction)) * (span - size));
        }

        internal static Rectangle Restore(Rectangle saved, Rectangle previous, int savedDpi,
            Rectangle work, int renderDpi, Size minimum)
        {
            // Live moves retain the editor's pixel layout. Rescale exactly once
            // on reopen, from its saved render DPI to the new handle's DPI.
            double scale = savedDpi >= 72 && savedDpi <= 960 && renderDpi > 0 ? (double)renderDpi / savedDpi : 1;
            int w = (int)Math.Min(work.Width, Math.Max(minimum.Width, Math.Round(saved.Width * scale)));
            int h = (int)Math.Min(work.Height, Math.Max(minimum.Height, Math.Round(saved.Height * scale)));
            int x = Map(saved.Left, previous.Left, previous.Width, saved.Width, work.Left, work.Width, w);
            int y = Map(saved.Top, previous.Top, previous.Height, saved.Height, work.Top, work.Height, h);
            return StayInside(new Rectangle(x, y, w, h), work);
        }

        internal static bool Reachable(Rectangle card, Rectangle[] areas, int dpi)
        {
            // A visible bottom corner is not enough to drag a window back.
            int height = Math.Min(card.Height, Math.Max(18, dpi / 3));
            var title = new Rectangle(card.Left, card.Top, card.Width, height);
            return areas.Any(work =>
            {
                var visible = Rectangle.Intersect(title, work);
                return visible.Height >= height / 2 && visible.Width >= Math.Min(card.Width, Math.Max(64, dpi));
            });
        }

        internal static void Recover(Form card, Rectangle? preferred = null)
        {
            if (card == null || card.IsDisposed || !card.Visible || card.WindowState != FormWindowState.Normal) return;
            var areas = Screen.AllScreens.Select(s => s.WorkingArea).ToArray();
            if (areas.Length == 0 || Reachable(card.Bounds, areas, card.DeviceDpi)) return;
            card.Bounds = StayInside(card.Bounds, preferred ?? Screen.FromRectangle(card.Bounds).WorkingArea);
        }
    }
}
