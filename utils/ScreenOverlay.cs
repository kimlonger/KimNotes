using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace KimNotes.utils
{
    internal partial class ScreenOverlay : Form
    {
        private static readonly Color ShadeColor = Color.FromArgb(0x7C, 0x0C, 0x12, 0x1C);
        private static readonly Color BorderBlue = Color.FromArgb(0x38, 0x80, 0xD6);
        private static readonly Color HandleBlue = Color.FromArgb(0x56, 0x9F, 0xF6);

        private Point selectionStart;
        private Rectangle selectionRect;
        private Bitmap screenSnapshot;
        public Bitmap ScreenSnapshot => screenSnapshot;
        public Rectangle SnapshotBounds { get; private set; }
        private bool selecting;
        private Rectangle lensBounds;
        private Point lensPixel;
        private float lensScale;
        private Screen lensScreen;
        private Rectangle dragOriginal;
        private int dragMode;
        private ScreenshotToolbarPanel selectionTools;
        internal string SelectedAction { get; private set; } = "toolbar";
        internal Action<string> ActionRequested { get; set; }
        internal Func<Keys, bool> EditorCommand { get; set; }
        internal ScreenshotToolbarPanel SelectionTools => selectionTools;
        internal bool IsEditingSelection { get; set; }

        private const int LeftEdge = 1, RightEdge = 2, TopEdge = 4, BottomEdge = 8, MoveArea = 16;
        private int Grip => Math.Max(5, (int)Math.Round(UiDpi.FactorFor(IsHandleCreated ? Handle : IntPtr.Zero) * 6));
        public Rectangle SelectedArea { get; private set; }
        public Rectangle SelectedAreaLocal { get; private set; }

        public ScreenOverlay() : this(SystemInformation.VirtualScreen, null) { }

        internal ScreenOverlay(Rectangle bounds, Bitmap snapshot)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) throw new ArgumentOutOfRangeException(nameof(bounds));
            if (snapshot != null && snapshot.Size != bounds.Size) throw new ArgumentException("快照尺寸与屏幕边界不一致。");
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            KeyPreview = true;
            Cursor = Cursors.Cross;
            SnapshotBounds = bounds;
            StartPosition = FormStartPosition.Manual;
            Bounds = bounds;
            screenSnapshot = snapshot ?? new Bitmap(bounds.Width, bounds.Height);
            try
            {
                if (snapshot == null)
                    using (var graphics = Graphics.FromImage(screenSnapshot))
                        graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
            }
            catch { screenSnapshot.Dispose(); screenSnapshot = null; throw; }
            Paint += OverlayPaint;
            MouseDown += OverlayMouseDown;
            MouseMove += OverlayMouseMove;
            MouseUp += OverlayMouseUp;
            MouseDoubleClick += (s, e) => { if (e.Button == MouseButtons.Left && selectionRect.Contains(e.Location)) ConfirmSelection(copyOnly: true); };
            BuildSelectionTools();
            if (snapshot == null) Shown += (s, e) => UpdateLens(PointToClient(Cursor.Position));
            MouseLeave += (s, e) => HideLens();
        }

        protected override bool ProcessCmdKey(ref Message message, Keys keys)
        {
            if (EditorCommand?.Invoke(keys) == true) return true;
            if (!selectionRect.IsEmpty && !selecting)
            {
                if (keys == Keys.Enter || keys == (Keys.Control | Keys.C))
                {
                    if (ActionRequested != null) ActionRequested("copy-close");
                    else ConfirmSelection(copyOnly: true);
                    return true;
                }
                if (keys == (Keys.Control | Keys.S) && ActionRequested != null)
                {
                    ActionRequested("save");
                    return true;
                }
            }
            if (keys == Keys.Escape)
            {
                if (ActionRequested != null) { ActionRequested("close"); return true; }
                selecting = false;
                Capture = false;
                DialogResult = DialogResult.Cancel;
                Close();
                return true;
            }
            return base.ProcessCmdKey(ref message, keys);
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_NCHITTEST = 0x84;
            if (m.Msg == WM_NCHITTEST)
            {
                m.Result = (IntPtr)1;
                return;
            }
            base.WndProc(ref m);
        }

        private void OverlayMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
            {
                if (ActionRequested != null) { ActionRequested("close"); return; }
                selecting = false;
                Capture = false;
                DialogResult = DialogResult.Cancel;
                Close();
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            if (IsEditingSelection) return;
            if (e.Clicks > 1 && selectionRect.Contains(e.Location)) { ConfirmSelection(copyOnly: true); return; }
            selectionStart = e.Location;
            dragOriginal = selectionRect;
            dragMode = HitSelection(e.Location);
            if (dragMode == 0) selectionRect = Rectangle.Empty;
            selecting = true;
            selectionTools.Visible = false;
            UpdateLens(e.Location);
            Capture = true;
            Invalidate();
        }

        private void UpdateSelection(Point end)
        {
            var previous = selectionRect;
            if (dragMode == MoveArea)
            {
                int x = Math.Max(0, Math.Min(SnapshotBounds.Width - dragOriginal.Width, dragOriginal.X + end.X - selectionStart.X));
                int y = Math.Max(0, Math.Min(SnapshotBounds.Height - dragOriginal.Height, dragOriginal.Y + end.Y - selectionStart.Y));
                selectionRect = new Rectangle(x, y, dragOriginal.Width, dragOriginal.Height);
            }
            else if (dragMode != 0)
            {
                int left = dragOriginal.Left, right = dragOriginal.Right, top = dragOriginal.Top, bottom = dragOriginal.Bottom;
                if ((dragMode & LeftEdge) != 0) left = Math.Max(0, Math.Min(right - 1, end.X));
                if ((dragMode & RightEdge) != 0) right = Math.Min(SnapshotBounds.Width, Math.Max(left + 1, end.X + 1));
                if ((dragMode & TopEdge) != 0) top = Math.Max(0, Math.Min(bottom - 1, end.Y));
                if ((dragMode & BottomEdge) != 0) bottom = Math.Min(SnapshotBounds.Height, Math.Max(top + 1, end.Y + 1));
                selectionRect = Rectangle.FromLTRB(left, top, right, bottom);
            }
            else
            {
                int sx = Math.Max(0, Math.Min(SnapshotBounds.Width - 1, selectionStart.X));
                int sy = Math.Max(0, Math.Min(SnapshotBounds.Height - 1, selectionStart.Y));
                int ex = Math.Max(0, Math.Min(SnapshotBounds.Width - 1, end.X));
                int ey = Math.Max(0, Math.Min(SnapshotBounds.Height - 1, end.Y));
                int x0 = Math.Min(sx, ex);
                int y0 = Math.Min(sy, ey);
                int x1 = Math.Max(sx, ex) + 1;
                int y1 = Math.Max(sy, ey) + 1;
                selectionRect = Rectangle.Intersect(Rectangle.FromLTRB(x0, y0, x1, y1), new Rectangle(Point.Empty, SnapshotBounds.Size));
            }

            SelectedAreaLocal = selectionRect;
            SelectedArea = new Rectangle(SnapshotBounds.X + selectionRect.X, SnapshotBounds.Y + selectionRect.Y, selectionRect.Width, selectionRect.Height);
            var dirty = previous.Width > 0 && previous.Height > 0 ? Rectangle.Union(previous, selectionRect) : selectionRect;
            dirty.Inflate(Grip + Font.Height + 28, Grip + Font.Height + 28);
            Invalidate(dirty);
        }

        private void OverlayMouseMove(object sender, MouseEventArgs e)
        {
            UpdateLens(e.Location);
            if (selecting && e.Button == MouseButtons.Left) UpdateSelection(e.Location);
            else
            {
                int hit = HitSelection(e.Location);
                Cursor = hit == MoveArea ? Cursors.SizeAll : hit == (LeftEdge | TopEdge) || hit == (RightEdge | BottomEdge) ? Cursors.SizeNWSE :
                    hit == (RightEdge | TopEdge) || hit == (LeftEdge | BottomEdge) ? Cursors.SizeNESW :
                    (hit & (LeftEdge | RightEdge)) != 0 ? Cursors.SizeWE : (hit & (TopEdge | BottomEdge)) != 0 ? Cursors.SizeNS : Cursors.Cross;
            }
        }

        private void OverlayMouseUp(object sender, MouseEventArgs e)
        {
            if (!selecting || e.Button != MouseButtons.Left) return;
            UpdateSelection(e.Location);
            HideLens();
            selecting = false;
            Capture = false;
            if (selectionRect.Width <= 0 || selectionRect.Height <= 0) return;
            ShowSelectionTools();
        }

        private void ConfirmSelection(bool copyOnly = false)
        {
            if (IsDisposed || selectionRect.Width <= 0 || selectionRect.Height <= 0) return;
            selecting = false;
            Capture = false;
            SelectedAreaLocal = selectionRect;
            SelectedArea = new Rectangle(SnapshotBounds.X + selectionRect.X, SnapshotBounds.Y + selectionRect.Y,
                selectionRect.Width, selectionRect.Height);
            if (ActionRequested != null)
            {
                ActionRequested(copyOnly ? "copy-close" : "toolbar");
                return;
            }
            FinishCapture(true);
        }

        internal void FinishCapture(bool accepted)
        {
            if (IsDisposed || Disposing) return;
            selecting = false;
            Capture = false;
            DialogResult = accepted ? DialogResult.OK : DialogResult.Cancel;
            Close();
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!selecting || Capture || IsDisposed || Disposing) return;
            HideLens();
            selecting = false;
            if (selectionRect.Width > 0 && selectionRect.Height > 0) ShowSelectionTools();
        }

        private void HideLens()
        {
            if (lensBounds.IsEmpty) return;
            Invalidate(lensBounds);
            lensBounds = Rectangle.Empty;
        }

        private void UpdateLens(Point point)
        {
            if (IsEditingSelection || screenSnapshot == null || !ClientRectangle.Contains(point) ||
                (selecting ? dragMode == MoveArea : !selectionRect.IsEmpty))
            {
                HideLens();
                return;
            }
            var absolute = new Point(SnapshotBounds.X + point.X, SnapshotBounds.Y + point.Y);
            if (lensScreen == null || !lensScreen.Bounds.Contains(absolute))
            {
                lensScreen = Screen.FromPoint(absolute);
                lensScale = UiDpi.FactorForScreen(lensScreen);
            }
            var area = Rectangle.Intersect(lensScreen.Bounds, SnapshotBounds);
            if (area.IsEmpty) area = SnapshotBounds;
            var size = new Size((int)Math.Round(136 * lensScale), (int)Math.Round(186 * lensScale));
            var next = CaptureLens.Place(absolute, size, area, (int)Math.Round(16 * lensScale));
            next.Offset(-SnapshotBounds.X, -SnapshotBounds.Y);
            if (lensBounds == next && lensPixel == point) return;
            HideLens();
            lensPixel = point;
            lensBounds = next;
            Invalidate(next);
        }

        private int HitSelection(Point point)
        {
            if (selectionRect.Width <= 0 || selectionRect.Height <= 0) return 0;
            var hit = selectionRect; hit.Inflate(Grip, Grip);
            if (!hit.Contains(point)) return 0;
            int edge = 0;
            if (Math.Abs(point.X - selectionRect.Left) <= Grip) edge |= LeftEdge;
            else if (Math.Abs(point.X - selectionRect.Right) <= Grip) edge |= RightEdge;
            if (Math.Abs(point.Y - selectionRect.Top) <= Grip) edge |= TopEdge;
            else if (Math.Abs(point.Y - selectionRect.Bottom) <= Grip) edge |= BottomEdge;
            return edge != 0 ? edge : selectionRect.Contains(point) ? MoveArea : 0;
        }

        private void BuildSelectionTools()
        {
            selectionTools = new ScreenshotToolbarPanel(action =>
            {
                if (IsDisposed || Disposing) return;
                if (ActionRequested != null) { SelectedAction = action; ActionRequested(action); return; }
                if (action == "close") { selecting = false; Capture = false; DialogResult = DialogResult.Cancel; Close(); return; }
                SelectedAction = action;
                ConfirmSelection();
            }) { Visible = false };
            Controls.Add(selectionTools);
        }

        private void ShowSelectionTools()
        {
            var anchorPt = new Point(SnapshotBounds.Left + Math.Max(0, selectionRect.Right - 1),
                SnapshotBounds.Top + Math.Max(0, selectionRect.Bottom - 1));
            var screen = Screen.FromPoint(anchorPt);
            var wa = screen.WorkingArea;
            wa.Offset(-SnapshotBounds.Left, -SnapshotBounds.Top);
            wa = Rectangle.Intersect(wa, ClientRectangle);
            if (wa.Width <= 0 || wa.Height <= 0) wa = ClientRectangle;
            float scale = UiDpi.FactorForScreen(screen);
            selectionTools.Arrange(scale, wa.Width - (int)Math.Round(16 * scale));
            int gap = Grip + (int)Math.Round(3 * scale);
            int inset = (int)Math.Round(12 * scale);
            selectionTools.Location = ScreenshotToolbarPanel.Place(selectionRect, selectionTools.Size, wa, gap, inset);
            selectionTools.Visible = true;
            selectionTools.BringToFront();
            Invalidate();
        }

        private void OverlayPaint(object sender, PaintEventArgs e)
        {
            if (screenSnapshot == null) return;

            var clip = Rectangle.Intersect(e.ClipRectangle, new Rectangle(Point.Empty, screenSnapshot.Size));
            if (clip.Width > 0 && clip.Height > 0) e.Graphics.DrawImage(screenSnapshot, clip, clip, GraphicsUnit.Pixel);

            using (Region region = new Region(ClientRectangle))
            using (SolidBrush dimBrush = new SolidBrush(ShadeColor))
            {
                if (!selectionRect.IsEmpty) region.Exclude(selectionRect);
                e.Graphics.FillRegion(dimBrush, region);
            }

            if (!selectionRect.IsEmpty)
            {
                float scale = UiDpi.FactorFor(IsHandleCreated ? Handle : IntPtr.Zero);
                float borderW = Math.Max(1.5f, 1.5f * scale);
                using (Pen borderPen = new Pen(BorderBlue, borderW))
                using (Pen handlePen = new Pen(HandleBlue, Math.Max(1f, scale)))
                {
                    e.Graphics.DrawRectangle(borderPen, selectionRect.X, selectionRect.Y, Math.Max(1, selectionRect.Width - 1), Math.Max(1, selectionRect.Height - 1));
                    int size = Math.Max(5, (int)Math.Round(5 * scale));
                    int[] xs = { selectionRect.Left, selectionRect.Left + selectionRect.Width / 2, selectionRect.Right };
                    int[] ys = { selectionRect.Top, selectionRect.Top + selectionRect.Height / 2, selectionRect.Bottom };
                    foreach (int x in xs)
                    foreach (int y in ys)
                    {
                        if (x == selectionRect.Left + selectionRect.Width / 2 && y == selectionRect.Top + selectionRect.Height / 2) continue;
                        var handle = new Rectangle(x - size / 2, y - size / 2, size, size);
                        e.Graphics.FillRectangle(Brushes.White, handle);
                        e.Graphics.DrawRectangle(handlePen, handle);
                    }
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);

            if (!selectionRect.IsEmpty)
            {
                float scale = UiDpi.FactorFor(IsHandleCreated ? Handle : IntPtr.Zero);
                string info = $"{selectionRect.Width} × {selectionRect.Height}";
                using (var badgeFont = new Font("Segoe UI", 12f * scale, GraphicsUnit.Pixel))
                {
                    var size = TextRenderer.MeasureText(e.Graphics, info, badgeFont, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                    int padX = (int)Math.Round(6 * scale);
                    int padY = (int)Math.Round(3 * scale);
                    int bw = size.Width + padX * 2;
                    int bh = size.Height + padY * 2;
                    int margin = (int)Math.Round(5 * scale);
                    int bx = Math.Max(0, Math.Min(selectionRect.X, Width - bw));
                    int by = selectionRect.Top - bh - margin;
                    if (by < 0) by = Math.Min(Height - bh, selectionRect.Top + margin);
                    var box = new Rectangle(bx, Math.Max(0, by), bw, bh);

                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var path = ToolIconButton.RoundedPath(box, Math.Max(2, (int)Math.Round(3 * scale))))
                    using (var brush = new SolidBrush(ShadeColor))
                        e.Graphics.FillPath(brush, path);

                    TextRenderer.DrawText(e.Graphics, info, badgeFont, box, Color.White,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                }
            }

            if (screenSnapshot != null && !lensBounds.IsEmpty && e.ClipRectangle.IntersectsWith(lensBounds))
                CaptureLens.Draw(e.Graphics, screenSnapshot, lensPixel, lensBounds, lensScale,
                    new Point(SnapshotBounds.X + lensPixel.X, SnapshotBounds.Y + lensPixel.Y));
        }
    }
}
