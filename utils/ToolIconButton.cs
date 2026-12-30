using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using KimNotes.utils;

namespace KimNotes
{
    /// <summary>
    /// 自绘矢量图标按钮：按 WPF NoteStyles.xaml 样式绘制（24x24 悬停底板 + 20x20 选中态柔底 + 1.8px 矢量线稿）。
    /// </summary>
    public class ToolIconButton : Control
    {
        private bool hover;
        private bool pressed;
        private bool selected;
        private string iconId = "";
        public NoteTheme Theme { get; set; }
        private int iconSize;
        public Color GlyphColor { get; set; } = Color.Empty;
        internal float IconScaleOverride { get; set; }
        internal bool UseDangerClose { get; set; }
        internal bool FilledBold { get; set; }

        [DefaultValue(0)]
        public int IconSize
        {
            get => iconSize;
            set { iconSize = Math.Max(0, value); Invalidate(); }
        }

        public static Color IconColor = Color.FromArgb(85, 96, 107);
        public static Color IconHoverColor = Color.FromArgb(74, 127, 193);
        public static Color HoverBackColor = Color.FromArgb(221, 231, 243);
        public static Color PressedBackColor = Color.FromArgb(203, 216, 232);
        public static Color HoverBorderColor = Color.FromArgb(168, 196, 230);
        public static Color SelectedBackColor = Color.FromArgb(232, 240, 249);
        public static Color SelectedBorderColor = Color.FromArgb(168, 196, 230);
        public static Color AccentColor = Color.FromArgb(74, 127, 193);
        public static Color AccentHoverColor = Color.FromArgb(63, 111, 174);
        public static Color AccentPressedColor = Color.FromArgb(53, 96, 156);

        [Category("外观")]
        [Description("矢量图标标识")]
        public string IconId
        {
            get { return iconId; }
            set { iconId = value; Invalidate(); }
        }

        [Category("外观")]
        [Description("开关型按钮的持久选中态")]
        public bool Selected
        {
            get { return selected; }
            set { if (selected == value) return; selected = value; Invalidate(); }
        }

        [Category("外观")]
        [Description("强调色实心背景，用于主操作按钮")]
        public bool Accent
        {
            get { return accent; }
            set { if (accent == value) return; accent = value; Invalidate(); }
        }
        private bool accent;

        public ToolIconButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor, true);
            Cursor = Cursors.Hand;
            TabStop = false;
            Size = new Size(26, 26);
            MouseEnter += (s, e) => { hover = true; Invalidate(); };
            MouseLeave += (s, e) => { hover = false; pressed = false; Invalidate(); };
            MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) { pressed = true; Invalidate(); } };
            MouseUp += (s, e) => { pressed = false; Invalidate(); };
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Control surface = this;
            while (surface != null && surface.BackColor.A != 255) surface = surface.Parent;
            e.Graphics.Clear(surface?.BackColor ?? (BackColor.A == 255 ? BackColor : Color.White));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;

            float dpiScale = IconScaleOverride > 0 ? IconScaleOverride : DeviceDpi / 96f;
            var resolved = Theme != null ? NoteTheme.Resolve(Theme.Id) : null;
            var palette = resolved != null ? DesktopPalette.For(resolved) : null;
            bool dangerClose = UseDangerClose && iconId == "close";

            if (accent)
            {
                var rect = new Rectangle(0, 0, Width - 1, Height - 1);
                int r = Math.Max(4, (int)Math.Round(6 * dpiScale));
                using (var path = RoundedPath(rect, r))
                {
                    Color bg = palette == null
                        ? (pressed ? AccentPressedColor : (hover ? AccentHoverColor : AccentColor))
                        : (pressed ? ControlPaint.Dark(palette.Accent, 0.28f)
                            : hover ? ControlPaint.Dark(palette.Accent, 0.08f) : palette.Accent);
                    using (var brush = new SolidBrush(bg)) g.FillPath(brush, path);
                    if (TabStop && Focused)
                        using (var pen = new Pen(ControlPaint.Dark(bg))) g.DrawPath(pen, path);
                }
            }
            else if (Enabled)
            {
                // WPF NoteToolButton: 20x20 SelectionSurface at 0.10 opacity when checked;
                // 24x24 ButtonSurface with CornerRadius=6 on hover/pressed.
                if (selected)
                {
                    int inset = Math.Max(1, (int)Math.Round((Width - Math.Min(Width, 20 * dpiScale)) / 2f));
                    var selRect = new Rectangle(inset, inset, Math.Max(4, Width - inset * 2 - 1), Math.Max(4, Height - inset * 2 - 1));
                    int r = Math.Max(3, (int)Math.Round(6 * dpiScale));
                    using (var path = RoundedPath(selRect, r))
                    {
                        Color selColor = palette == null
                            ? SelectedBackColor
                            : iconId == "pin" ? Color.FromArgb(26, palette.Icon) : Color.FromArgb(26, palette.Accent);
                        using (var brush = new SolidBrush(selColor)) g.FillPath(brush, path);
                    }
                }

                if (hover || pressed || (TabStop && Focused))
                {
                    int pad = Math.Max(0, (int)Math.Round((Width - Math.Min(Width, 24 * dpiScale)) / 2f));
                    var surfRect = new Rectangle(pad, pad, Math.Max(4, Width - pad * 2 - 1), Math.Max(4, Height - pad * 2 - 1));
                    int r = Math.Max(3, (int)Math.Round(6 * dpiScale));
                    using (var path = RoundedPath(surfRect, r))
                    {
                        if (palette == null)
                        {
                            Color bg = pressed ? PressedBackColor : HoverBackColor;
                            using (var brush = new SolidBrush(bg)) g.FillPath(brush, path);
                            using (var pen = new Pen(HoverBorderColor)) g.DrawPath(pen, path);
                        }
                        else
                        {
                            if (hover || pressed)
                            {
                                Color bg = dangerClose
                                    ? (pressed ? palette.NoteClosePressed : palette.NoteCloseHover)
                                    : (pressed ? palette.ToolPressed : palette.ToolHover);
                                using (var brush = new SolidBrush(bg)) g.FillPath(brush, path);
                            }
                            if (TabStop && Focused)
                                using (var pen = new Pen(palette.ToolFocus)) g.DrawPath(pen, path);
                        }
                    }
                }
            }

            Color color;
            if (accent)
                color = palette?.PrimaryInk ?? Color.White;
            else if (!GlyphColor.IsEmpty)
                color = GlyphColor;
            else if (!Enabled)
                color = palette?.ToolDisabled ?? Color.FromArgb(155, IconColor);
            else if (dangerClose && (hover || pressed))
                color = palette?.NoteCloseIcon ?? Color.FromArgb(220, 38, 38);
            else if (selected)
                color = iconId == "pin" ? (palette?.Icon ?? IconColor) : (palette?.ToolActive ?? IconHoverColor);
            else
                color = palette?.Icon ?? IconColor;

            if (!Enabled && (!GlyphColor.IsEmpty || accent)) color = Color.FromArgb(100, color);

            float gridSize = Math.Min(Width, Height) * 0.72f;
            if (iconSize > 0) gridSize = Math.Min(Math.Min(Width, Height), iconSize * dpiScale);
            float scale = gridSize / 24f;
            var transform = g.Save();
            g.TranslateTransform(Width / 2f, Height / 2f);
            g.ScaleTransform(scale, scale);
            g.TranslateTransform(-12f, -12f);
            DrawVectorIcon(g, iconId, color);
            g.Restore(transform);
        }

        internal static GraphicsPath RoundedPath(Rectangle rect, int r)
        {
            var path = new GraphicsPath();
            if (r <= 0 || rect.Width <= 0 || rect.Height <= 0)
            {
                path.AddRectangle(rect);
                return path;
            }
            int d = Math.Min(r * 2, Math.Min(rect.Width, rect.Height));
            if (d <= 0) { path.AddRectangle(rect); return path; }
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        internal static void DrawVectorGlyph(Graphics g, string id, RectangleF bounds, Color color, float strokeWidth = 1.8f, bool filled = false)
        {
            float size = Math.Min(bounds.Width, bounds.Height);
            float scale = size / 24f;
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(bounds.X + bounds.Width / 2f, bounds.Y + bounds.Height / 2f);
            g.ScaleTransform(scale, scale);
            g.TranslateTransform(-12f, -12f);
            DrawVectorIconCore(g, id, color, strokeWidth, filled, filled);
            g.Restore(state);
        }

        private void DrawVectorIcon(Graphics g, string id, Color color) =>
            DrawVectorIconCore(g, id, color, 1.8f, selected, FilledBold);

        private static void DrawVectorIconCore(Graphics g, string id, Color color, float strokeWidth, bool isSelected, bool filledBold)
        {
            using (var pen = new Pen(color, strokeWidth) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var brush = new SolidBrush(color))
            {
                switch (id)
                {
                    case "copy":
                    case "copy-doc":
                        g.DrawRectangle(pen, 8, 8, 12, 12);
                        g.DrawLines(pen, new[] { new PointF(15, 5), new PointF(5, 5), new PointF(5, 15) });
                        break;
                    case "save":
                        g.DrawLines(pen, new[] { new PointF(5, 12), new PointF(5, 20), new PointF(19, 20), new PointF(19, 12) });
                        g.DrawLine(pen, 12, 4, 12, 15);
                        g.DrawLines(pen, new[] { new PointF(8, 11), new PointF(12, 15), new PointF(16, 11) });
                        break;
                    case "ocr":
                        g.DrawLines(pen, new[] { new PointF(4, 9), new PointF(4, 4), new PointF(9, 4) });
                        g.DrawLines(pen, new[] { new PointF(15, 4), new PointF(20, 4), new PointF(20, 9) });
                        g.DrawLines(pen, new[] { new PointF(4, 15), new PointF(4, 20), new PointF(9, 20) });
                        g.DrawLines(pen, new[] { new PointF(15, 20), new PointF(20, 20), new PointF(20, 15) });
                        g.DrawLine(pen, 8, 9, 16, 9);
                        g.DrawLine(pen, 12, 9, 12, 16);
                        break;
                    case "eyedropper":
                        using (var path = new GraphicsPath())
                        {
                            path.AddLine(14, 7, 17.2f, 3.8f);
                            path.AddArc(16.8f, 3.2f, 4.0f, 4.0f, 225, 180);
                            path.AddLine(20.2f, 6.8f, 17, 10);
                            g.DrawPath(pen, path);
                        }
                        g.DrawLine(pen, 12.2f, 5.8f, 18.2f, 11.8f);
                        g.DrawLines(pen, new[] { new PointF(13.5f, 7.1f), new PointF(6.5f, 14.1f), new PointF(5.5f, 18.5f), new PointF(9.9f, 17.5f), new PointF(16.9f, 10.5f) });
                        g.DrawLine(pen, 7.5f, 12.5f, 14.5f, 12.5f);
                        break;
                    case "calendar":
                        g.DrawRectangle(pen, 4, 6, 16, 14);
                        g.DrawLine(pen, 4, 10, 20, 10);
                        g.DrawLine(pen, 8, 4, 8, 8);
                        g.DrawLine(pen, 16, 4, 16, 8);
                        g.DrawLine(pen, 8, 14, 10, 14);
                        g.DrawLine(pen, 14, 14, 16, 14);
                        break;
                    case "clock":
                        g.DrawEllipse(pen, 4, 4, 16, 16);
                        g.DrawLine(pen, 12, 7.5f, 12, 12);
                        g.DrawLine(pen, 12, 12, 15.5f, 14);
                        break;
                    case "repeat":
                        g.DrawLines(pen, new[] { new PointF(16, 4.5f), new PointF(19, 7.5f), new PointF(16, 10.5f) });
                        g.DrawLine(pen, 6, 7.5f, 19, 7.5f);
                        g.DrawLine(pen, 6, 7.5f, 6, 11);
                        g.DrawLines(pen, new[] { new PointF(8, 13.5f), new PointF(5, 16.5f), new PointF(8, 19.5f) });
                        g.DrawLine(pen, 18, 16.5f, 5, 16.5f);
                        g.DrawLine(pen, 18, 13, 18, 16.5f);
                        break;
                    case "flag":
                        g.DrawLine(pen, 6, 4.5f, 6, 19.5f);
                        g.DrawPolygon(pen, new[] { new PointF(6, 5), new PointF(18.5f, 5), new PointF(15.5f, 9), new PointF(18.5f, 13), new PointF(6, 13) });
                        break;
                    case "urgent":
                        g.DrawPolygon(pen, new[] { new PointF(12, 4.5f), new PointF(20.5f, 19), new PointF(3.5f, 19) });
                        g.DrawLine(pen, 12, 9.5f, 12, 14);
                        g.FillEllipse(brush, 11, 15.8f, 2, 2);
                        break;
                    case "chevron-up":
                        g.DrawLines(pen, new[] { new PointF(7, 14.5f), new PointF(12, 9.5f), new PointF(17, 14.5f) });
                        break;
                    case "chevron-down":
                        g.DrawLines(pen, new[] { new PointF(7, 9.5f), new PointF(12, 14.5f), new PointF(17, 9.5f) });
                        break;
                    case "chevron-right":
                        g.DrawLines(pen, new[] { new PointF(9.5f, 7), new PointF(14.5f, 12), new PointF(9.5f, 17) });
                        break;
                    case "folder":
                        g.DrawPolygon(pen, new[] { new PointF(3.5f, 6.5f), new PointF(9.5f, 6.5f), new PointF(11.5f, 8.8f), new PointF(20.5f, 8.8f), new PointF(20.5f, 18.5f), new PointF(3.5f, 18.5f) });
                        break;
                    case "folder-open":
                        g.DrawLines(pen, new[] { new PointF(3.5f, 18), new PointF(3.5f, 6.5f), new PointF(9.5f, 6.5f), new PointF(11.5f, 8.5f), new PointF(19.5f, 8.5f), new PointF(19.5f, 11) });
                        g.DrawPolygon(pen, new[] { new PointF(5.5f, 11), new PointF(21.5f, 11), new PointF(19, 18.5f), new PointF(3.5f, 18.5f) });
                        break;
                    case "keyboard":
                        g.DrawRectangle(pen, 3, 6, 18, 12);
                        g.DrawLine(pen, 6, 10, 7, 10);
                        g.DrawLine(pen, 10, 10, 11, 10);
                        g.DrawLine(pen, 14, 10, 15, 10);
                        g.DrawLine(pen, 17, 10, 18, 10);
                        g.DrawLine(pen, 7, 14, 17, 14);
                        break;
                    case "typography":
                        g.DrawLines(pen, new[] { new PointF(4, 6), new PointF(4, 4), new PointF(15, 4), new PointF(15, 6) });
                        g.DrawLine(pen, 9.5f, 4, 9.5f, 19);
                        g.DrawLine(pen, 7, 19, 12, 19);
                        g.DrawLines(pen, new[] { new PointF(14, 12), new PointF(14, 10), new PointF(21, 10), new PointF(21, 12) });
                        g.DrawLine(pen, 17.5f, 10, 17.5f, 20);
                        g.DrawLine(pen, 16, 20, 19, 20);
                        break;
                    case "history":
                        g.DrawLines(pen, new[] { new PointF(4, 5), new PointF(4, 11), new PointF(10, 11) });
                        g.DrawArc(pen, 4.5f, 4.5f, 15, 15, 155, 295);
                        g.DrawLines(pen, new[] { new PointF(12, 8), new PointF(12, 12), new PointF(15, 14) });
                        break;
                    case "info":
                        g.DrawEllipse(pen, 3.5f, 3.5f, 17, 17);
                        g.DrawLine(pen, 12, 11, 12, 16.5f);
                        g.FillEllipse(brush, 11, 6.8f, 2, 2);
                        break;
                    case "help":
                        g.DrawEllipse(pen, 3f, 3f, 18f, 18f);
                        using (var q = new GraphicsPath())
                        {
                            q.AddArc(9.5f, 7f, 5f, 5f, 180f, 225f);
                            q.AddBezier(13.77f, 11.27f, 13f, 11.9f, 12f, 12.4f, 12f, 14f);
                            g.DrawPath(pen, q);
                        }
                        g.FillEllipse(brush, 11f, 16.2f, 2f, 2f);
                        break;
                    case "bullet":
                        foreach (float y in new[] { 5.5f, 12f, 18.5f })
                        {
                            g.FillEllipse(brush, 3.5f, y - 1.2f, 2.4f, 2.4f);
                            g.DrawLine(pen, 9, y, y > 15f ? 16 : 20, y);
                        }
                        break;
                    case "format":
                        g.DrawLines(pen, new[] { new PointF(2, 18.5f), new PointF(7, 5.5f), new PointF(12, 18.5f) });
                        g.DrawLine(pen, 4, 14, 10, 14);
                        g.DrawEllipse(pen, 14, 10, 7, 8);
                        g.DrawLine(pen, 21, 10, 21, 18);
                        break;
                    case "bold":
                        if (filledBold)
                        {
                            using (var path = new GraphicsPath(FillMode.Alternate))
                            {
                                path.AddLine(6.8f, 5f, 12.6f, 5f);
                                path.AddBezier(12.6f, 5f, 15.3f, 5f, 17.0f, 6.4f, 17.0f, 8.5f);
                                path.AddBezier(17.0f, 8.5f, 17.0f, 10.0f, 16.1f, 11.1f, 14.8f, 11.6f);
                                path.AddBezier(14.8f, 11.6f, 16.5f, 12.0f, 17.6f, 13.3f, 17.6f, 15.2f);
                                path.AddBezier(17.6f, 15.2f, 17.6f, 17.6f, 15.7f, 19f, 12.8f, 19f);
                                path.AddLine(12.8f, 19f, 6.8f, 19f);
                                path.CloseFigure();

                                path.AddLine(9.1f, 7f, 12.3f, 7f);
                                path.AddBezier(12.3f, 7f, 13.9f, 7f, 14.7f, 7.7f, 14.7f, 8.85f);
                                path.AddBezier(14.7f, 8.85f, 14.7f, 10f, 13.9f, 10.7f, 12.3f, 10.7f);
                                path.AddLine(12.3f, 10.7f, 9.1f, 10.7f);
                                path.CloseFigure();

                                path.AddLine(9.1f, 12.7f, 12.6f, 12.7f);
                                path.AddBezier(12.6f, 12.7f, 14.4f, 12.7f, 15.3f, 13.5f, 15.3f, 14.85f);
                                path.AddBezier(15.3f, 14.85f, 15.3f, 16.2f, 14.4f, 17f, 12.6f, 17f);
                                path.AddLine(12.6f, 17f, 9.1f, 17f);
                                path.CloseFigure();
                                g.FillPath(brush, path);
                            }
                        }
                        else
                        {
                            g.DrawLine(pen, 7, 5, 7, 19);
                            using (var path = new GraphicsPath())
                            {
                                path.AddLine(7, 5, 12, 5);
                                path.AddBezier(12, 5, 20, 5, 20, 12, 12, 12);
                                path.AddLine(12, 12, 7, 12);
                                path.StartFigure();
                                path.AddLine(7, 12, 12, 12);
                                path.AddBezier(12, 12, 21, 12, 21, 19, 12, 19);
                                path.AddLine(12, 19, 7, 19);
                                g.DrawPath(pen, path);
                            }
                        }
                        break;
                    case "strike":
                        g.DrawEllipse(pen, 4, 10, 6, 8);
                        g.DrawLine(pen, 10, 10, 10, 18);
                        g.DrawLine(pen, 14, 5, 14, 18);
                        g.DrawEllipse(pen, 14, 10, 6, 8);
                        g.DrawLine(pen, 2, 13, 22, 13);
                        break;
                    case "mark":
                        g.DrawPolygon(pen, new[] { new PointF(5, 14), new PointF(15.5f, 3.5f),
                            new PointF(20.5f, 8.5f), new PointF(10, 19), new PointF(5, 19) });
                        g.DrawLine(pen, 8, 11, 13, 16);
                        g.DrawLine(pen, 3.5f, 20.5f, 9, 20.5f);
                        g.DrawLine(pen, 14, 20.5f, 21, 20.5f);
                        break;
                    case "add":
                        g.DrawLine(pen, 12, 4.5f, 12, 19.5f);
                        g.DrawLine(pen, 4.5f, 12, 19.5f, 12);
                        break;
                    case "pin":
                    case "pinned":
                        var pinHead = new[] { new PointF(14.5f, 5.5f), new PointF(11f, 9.5f), new PointF(7f, 11f),
                            new PointF(13f, 17f), new PointF(14.5f, 13f), new PointF(18.5f, 9.5f) };
                        if (isSelected || id == "pinned") g.FillPolygon(brush, pinHead);
                        g.DrawLine(pen, 13.5f, 4.5f, 19.5f, 10.5f);
                        g.DrawLines(pen, pinHead);
                        if (isSelected || id == "pinned") g.DrawPolygon(pen, pinHead);
                        g.DrawLine(pen, 10f, 14f, 4.5f, 19.5f);
                        break;
                    case "scissors":
                        g.DrawEllipse(pen, 4, 4.5f, 5, 5);
                        g.DrawEllipse(pen, 4, 14.5f, 5, 5);
                        g.DrawLine(pen, 8.5f, 8.5f, 20, 18.5f);
                        g.DrawLine(pen, 8.5f, 15.5f, 20, 5.5f);
                        break;
                    case "notes":
                        g.DrawRectangle(pen, 5, 4, 14, 16);
                        g.DrawLine(pen, 8.5f, 8, 15.5f, 8);
                        g.DrawLine(pen, 8.5f, 12, 15.5f, 12);
                        g.DrawLine(pen, 8.5f, 16, 13, 16);
                        break;
                    case "toolbox":
                        g.DrawRectangle(pen, 4, 8, 16, 12);
                        g.DrawLines(pen, new[] { new PointF(9, 8), new PointF(9, 5), new PointF(15, 5), new PointF(15, 8) });
                        g.DrawLine(pen, 4, 13, 20, 13);
                        g.DrawLine(pen, 12, 12, 12, 15);
                        break;
                    case "todo":
                    case "check-open":
                        g.DrawRectangle(pen, 4, 4, 16, 16);
                        if (id == "todo")
                            g.DrawLines(pen, new[] { new PointF(8, 12), new PointF(11, 15), new PointF(16, 9) });
                        break;
                    case "more":
                        foreach (float x in new[] { 5f, 12f, 19f }) g.FillEllipse(brush, x - 1.5f, 10.5f, 3f, 3f);
                        break;
                    case "search":
                        g.DrawEllipse(pen, 4.5f, 4.5f, 11, 11);
                        g.DrawLine(pen, 14, 14, 20, 20);
                        break;
                    case "close":
                        g.DrawLine(pen, 5.5f, 5.5f, 18.5f, 18.5f);
                        g.DrawLine(pen, 18.5f, 5.5f, 5.5f, 18.5f);
                        break;
                    case "rect":
                        g.DrawRectangle(pen, 4, 5, 16, 14);
                        break;
                    case "arrow":
                        g.DrawLine(pen, 5, 19, 19, 5);
                        g.DrawLines(pen, new[] { new PointF(10, 5), new PointF(19, 5), new PointF(19, 14) });
                        break;
                    case "pen":
                        g.DrawPolygon(pen, new[] { new PointF(4, 20), new PointF(5.5f, 14.5f),
                            new PointF(16.5f, 3.5f), new PointF(20.5f, 7.5f), new PointF(9.5f, 18.5f) });
                        g.DrawLine(pen, 14, 6, 18, 10);
                        break;
                    case "mosaic":
                        for (int y = 0; y < 4; y++)
                        for (int x = 0; x < 4; x++)
                        {
                            int mod = (x * 3 + y * 5) % 3;
                            int alpha = mod == 0 ? 61 : mod == 1 ? 148 : 255;
                            using (var tile = new SolidBrush(Color.FromArgb((int)(color.A * (alpha / 255f)), color)))
                                g.FillRectangle(tile, 4.5f + x * 3.8f, 4.5f + y * 3.8f, 3.6f, 3.6f);
                        }
                        break;
                    case "text":
                        g.DrawLines(pen, new[] { new PointF(4, 7), new PointF(4, 5), new PointF(20, 5), new PointF(20, 7) });
                        g.DrawLine(pen, 12, 5, 12, 19);
                        g.DrawLine(pen, 8.5f, 19, 15.5f, 19);
                        break;
                    case "undo":
                        g.DrawLines(pen, new[] { new PointF(9, 5), new PointF(4, 10), new PointF(9, 15) });
                        g.DrawLine(pen, 4, 10, 13, 10);
                        g.DrawBezier(pen, 13, 10, 22, 10, 22, 19, 13, 19);
                        g.DrawLine(pen, 13, 19, 9, 19);
                        break;
                    case "check":
                        g.DrawLines(pen, new[] { new PointF(4, 12), new PointF(10, 18), new PointF(20, 6) });
                        break;
                    case "edit":
                        g.DrawPolygon(pen, new[] { new PointF(4, 20), new PointF(5, 15), new PointF(16, 4),
                            new PointF(20, 8), new PointF(9, 19) });
                        g.DrawLine(pen, 13, 7, 17, 11);
                        break;
                    case "open-note":
                        g.DrawLines(pen, new[] { new PointF(19, 13), new PointF(19, 20), new PointF(4, 20),
                            new PointF(4, 5), new PointF(11, 5) });
                        g.DrawLine(pen, 10, 14, 20, 4);
                        g.DrawLines(pen, new[] { new PointF(14, 4), new PointF(20, 4), new PointF(20, 10) });
                        break;
                    case "trash":
                        g.DrawLine(pen, 4, 7, 20, 7);
                        g.DrawLines(pen, new[] { new PointF(9, 7), new PointF(9, 4), new PointF(15, 4), new PointF(15, 7) });
                        g.DrawLines(pen, new[] { new PointF(6, 7), new PointF(7.5f, 20), new PointF(16.5f, 20), new PointF(18, 7) });
                        g.DrawLine(pen, 10, 10.5f, 10.5f, 16.5f);
                        g.DrawLine(pen, 14, 10.5f, 13.5f, 16.5f);
                        break;
                    case "gear":
                        var points = new PointF[32];
                        for (int i = 0; i < points.Length; i++)
                        {
                            double angle = i * Math.PI / 16;
                            float radius = i % 4 < 2 ? 8f : 6.4f;
                            points[i] = new PointF(12 + (float)Math.Cos(angle) * radius, 12 + (float)Math.Sin(angle) * radius);
                        }
                        g.DrawPolygon(pen, points);
                        g.DrawEllipse(pen, 9, 9, 6, 6);
                        break;
                }
            }
        }
    }

    internal sealed class ActionIconButton : ToolIconButton
    {
        private readonly Action action;

        public ActionIconButton(Action action)
        {
            this.action = action;
            TabStop = true;
            AccessibleRole = AccessibleRole.PushButton;
            GotFocus += (s, e) => Invalidate();
            LostFocus += (s, e) => Invalidate();
        }

        protected override bool IsInputKey(Keys keyData)
            => keyData == Keys.Enter || base.IsInputKey(keyData);

        protected override void OnPaintBackground(PaintEventArgs e) => e.Graphics.Clear(BackColor);

        protected override void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            if (e.KeyData != Keys.Enter && e.KeyData != Keys.Space) return;
            e.Handled = true;
            action();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button == MouseButtons.Left) action();
        }
    }
}
