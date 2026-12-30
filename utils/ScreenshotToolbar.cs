using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace KimNotes.utils
{
    /// <summary>
    /// 对应 WPF ScreenshotToolbar：固定离线工具顺序 + 主题色 r=5 悬停选中底板 + 窄屏自动折行 2 行 + 全屏选区右下内嵌定位。
    /// </summary>
    internal sealed class ScreenshotToolbarPanel : Panel
    {
        internal readonly Dictionary<string, ToolIconButton> Buttons = new Dictionary<string, ToolIconButton>();
        private readonly ToolTip tips = new ToolTip();
        private readonly List<Control> items = new List<Control>();
        private readonly Action<string> invoke;
        private DesktopPalette palette;
        private NoteTheme theme;
        private int cornerRadius = 8;
        private int lastWidth;
        private float lastScale;

        internal ScreenshotToolbarPanel(Action<string> invoke)
        {
            this.invoke = invoke;
            DoubleBuffered = true;
            theme = NoteTheme.Current();
            palette = DesktopPalette.For(theme);
            BackColor = palette.Surface;
            Cursor = Cursors.Default;

            Add("rect", "矩形标注");
            Add("arrow", "箭头标注");
            Add("pen", "画笔标注");
            Add("text", "文字标注");
            Add("mosaic", "马赛克");
            Separator();
            Add("ocr", "文字识别");
            Add("eyedropper", "取色 · 单击锁定，右键退出");
            Add("notes", "插入最近打开的便签");
            Add("undo", "撤销标注 (Ctrl+Z)");
            Add("save", "保存图片 (Ctrl+S)");
            Add("copy", "复制图片 (Ctrl+C)");
            Separator();
            Add("close", "取消 / 关闭");
            Add("check", "复制并贴图");

            Buttons["close"].GlyphColor = palette.Danger;
            Buttons["check"].GlyphColor = palette.SettingsOk;
            Buttons["undo"].Enabled = false;
        }

        private void Add(string id, string label)
        {
            var button = new ToolIconButton
            {
                IconId = id,
                IconSize = 18,
                AccessibleName = label,
                Theme = theme,
                BackColor = palette.Surface
            };
            button.Click += (s, e) => invoke(id);
            tips.SetToolTip(button, label);
            Buttons.Add(id, button);
            items.Add(button);
            Controls.Add(button);
        }

        private void Separator()
        {
            var line = new Panel { BackColor = palette.Line, Tag = "separator" };
            items.Add(line);
            Controls.Add(line);
        }

        internal void SetHint(string id, string text)
        {
            if (!Buttons.TryGetValue(id, out var btn)) return;
            btn.AccessibleName = text;
            tips.SetToolTip(btn, text);
        }

        internal void Arrange(float scale, int maximumWidth)
        {
            if (lastWidth == maximumWidth && Math.Abs(lastScale - scale) < 0.001f) return;
            lastWidth = maximumWidth;
            lastScale = scale;

            int available = Math.Max(60, maximumWidth);
            int pad = Math.Max(3, (int)Math.Round(6 * scale));
            int gap = Math.Max(1, (int)Math.Round(2 * scale));
            int divider = Math.Max(4, (int)Math.Round(8 * scale));
            int side = Math.Max(18, (int)Math.Round(26 * scale));
            int singleRowW = pad * 2 + Buttons.Count * side + (Buttons.Count - 1) * gap + 2 * divider;

            SuspendLayout();
            if (singleRowW <= available)
            {
                int x = pad, y = pad;
                foreach (var item in items)
                {
                    bool separator = item.Tag as string == "separator";
                    if (item is ToolIconButton button) button.IconScaleOverride = side / 26f * scale / Math.Max(0.5f, scale);
                    item.Visible = true;
                    item.Bounds = separator
                        ? new Rectangle(x + divider / 2, y + side / 5, Math.Max(1, (int)Math.Round(scale)), side * 3 / 5)
                        : new Rectangle(x, y, side, side);
                    x += separator ? divider : side + gap;
                }
                Size = new Size(singleRowW, y + side + pad);
            }
            else
            {
                // Wrap cleanly into 2 balanced rows on narrow displays
                int cols = (Buttons.Count + 1) / 2;
                float sRatio = Math.Min(1f, (available - pad * 2) / (float)(cols * side + (cols - 1) * gap + divider));
                int wSide = Math.Max(14, (int)Math.Round(side * sRatio));
                int x = pad, y = pad, btnCount = 0, maxX = pad;
                int splitAt = 6; // Split after mosaic+ocr separator or before action group
                foreach (var item in items)
                {
                    bool separator = item.Tag as string == "separator";
                    if (separator)
                    {
                        if (btnCount >= splitAt && y == pad)
                        {
                            item.Visible = false;
                            y = pad + wSide + gap * 2;
                            x = pad;
                            continue;
                        }
                        item.Visible = true;
                        item.Bounds = new Rectangle(x + divider / 2, y + wSide / 5, Math.Max(1, (int)Math.Round(scale)), wSide * 3 / 5);
                        x += divider;
                        continue;
                    }
                    if (item is ToolIconButton button) button.IconScaleOverride = wSide / 26f;
                    item.Visible = true;
                    item.Bounds = new Rectangle(x, y, wSide, wSide);
                    x += wSide + gap;
                    btnCount++;
                    maxX = Math.Max(maxX, x - gap);
                }
                Size = new Size(maxX + pad, y + wSide + pad);
            }

            cornerRadius = Math.Max(3, Math.Min(Height / 2, (int)Math.Round(8 * scale)));
            using (var path = ToolIconButton.RoundedPath(new Rectangle(0, 0, Width, Height), cornerRadius))
            {
                var previous = Region;
                Region = new Region(path);
                previous?.Dispose();
            }
            ResumeLayout();
            Invalidate();
        }

        internal static Point Place(Rectangle target, Size toolbar, Rectangle workArea, int gap, int insideInset = 12)
        {
            int x = target.Right - toolbar.Width;
            x = Math.Max(workArea.Left + 4, Math.Min(x, workArea.Right - toolbar.Width - 4));

            int yBelow = target.Bottom + gap;
            if (yBelow + toolbar.Height <= workArea.Bottom - 2)
                return new Point(x, Math.Max(workArea.Top + 2, yBelow));

            int yAbove = target.Top - gap - toolbar.Height;
            if (yAbove >= workArea.Top + 2)
                return new Point(x, yAbove);

            // Selection covers vertical screen span: place inside bottom-right corner with 12 DIP inset
            int inX = Math.Max(workArea.Left + insideInset, Math.Min(target.Right - toolbar.Width - insideInset, workArea.Right - toolbar.Width - insideInset));
            int inY = Math.Max(workArea.Top + insideInset, Math.Min(target.Bottom - toolbar.Height - insideInset, workArea.Bottom - toolbar.Height - insideInset));
            return new Point(inX, inY);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = ToolIconButton.RoundedPath(new Rectangle(0, 0, Width - 1, Height - 1), cornerRadius))
            using (var pen = new Pen(palette.WindowEdge))
                e.Graphics.DrawPath(pen, path);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tips.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed class ScreenshotToolbarForm : AppWindow
    {
        protected override bool KeepPixelLayout => false;
        internal readonly ScreenshotToolbarPanel Tools;

        internal ScreenshotToolbarForm(Action<string> invoke)
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            Tools = new ScreenshotToolbarPanel(invoke);
            BackColor = Tools.BackColor;
            Controls.Add(Tools);
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ExStyle |= 0x08000000; cp.ClassStyle |= 0x00020000; return cp; }
        }

        internal void Follow(Form owner)
        {
            if (IsDisposed || owner.IsDisposed) return;
            var screen = Screen.FromRectangle(owner.Bounds);
            var wa = screen.WorkingArea;
            if (!IsHandleCreated || Screen.FromControl(this).DeviceName != screen.DeviceName)
                Location = new Point(wa.Left + 4, wa.Top + 4);
            var handle = Handle;
            float scale = UiDpi.FactorFor(owner.Handle);
            Tools.Arrange(scale, wa.Width - 8);
            ClientSize = Tools.Size;
            Location = ScreenshotToolbarPanel.Place(owner.Bounds, Size, wa, (int)Math.Round(8 * scale), (int)Math.Round(12 * scale));
        }
    }
}
