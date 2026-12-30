using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using KimNotes.utils;

namespace KimNotes
{
    internal sealed class ThemedMenuEntry : ToolStripMenuItem
    {
        internal string IconId { get; set; }
        internal bool Danger { get; set; }

        internal ThemedMenuEntry(string text) : base(text) { }
    }

    /// <summary>
    /// 复刻 WPF DesktopTrayMenu / CardActionMenu 样式的右键与托盘菜单。
    /// 8px 圆角外框、WindowEdge 1px 描边、5px 圆角悬停条、支持危险红字与矢量小图标。
    /// </summary>
    internal class ThemedMenu : ContextMenuStrip
    {
        private readonly Font menuFont = new Font("Microsoft YaHei UI", 9.4f);
        private readonly Func<NoteTheme> theme;
        private readonly MenuRenderer painter = new MenuRenderer();
        private bool showIcons;

        internal int MinMenuWidth { get; set; }

        internal ThemedMenu(Func<NoteTheme> getTheme = null, bool checks = false, int minWidth = 0)
        {
            theme = getTheme ?? NoteTheme.Current;
            MinMenuWidth = minWidth;
            Font = menuFont;
            ShowImageMargin = false;
            ShowCheckMargin = checks;
            DropShadowEnabled = false;
            Renderer = painter;
            ApplyPalette();
        }

        internal void AddAction(string text, Action onClick, string iconId = null, bool danger = false,
            bool enabled = true, bool separatorBefore = false, string shortcut = null)
        {
            if (separatorBefore && Items.Count > 0) Items.Add(new ToolStripSeparator());
            var item = new ThemedMenuEntry(text)
            {
                IconId = iconId,
                Danger = danger,
                Enabled = enabled
            };
            if (!string.IsNullOrEmpty(shortcut)) item.ShortcutKeyDisplayString = shortcut;
            if (!string.IsNullOrEmpty(iconId)) showIcons = true;
            if (onClick != null) item.Click += (s, e) => onClick();
            Items.Add(item);
        }

        protected override void OnOpening(CancelEventArgs e)
        {
            ApplyPalette();
            base.OnOpening(e);
            UpdateCornerRegion();
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            UpdateCornerRegion();
        }

        private void UpdateCornerRegion()
        {
            if (!IsHandleCreated || Width < 8 || Height < 8) return;
            float scale = DeviceDpi / 96f;
            int radius = Math.Min((int)Math.Round(8 * scale), Math.Min(Width, Height) / 2);
            using (var path = ToolIconButton.RoundedPath(new Rectangle(0, 0, Width, Height), radius))
            {
                var prev = Region;
                Region = new Region(path);
                prev?.Dispose();
            }
        }

        private void ApplyPalette()
        {
            var resolved = NoteTheme.Resolve((theme() ?? NoteTheme.Current()).Id);
            var palette = DesktopPalette.For(resolved);
            painter.Theme = resolved;
            painter.Palette = palette;
            painter.HasIcons = showIcons;
            BackColor = SystemInformation.HighContrast ? SystemColors.Menu : palette.Surface;
            ForeColor = SystemInformation.HighContrast ? SystemColors.MenuText : palette.Ink;

            float scale = DeviceDpi / 96f;
            int pad = Math.Max(3, (int)Math.Round(4 * scale));
            Padding = new Padding(pad);
            MinimumSize = MinMenuWidth > 0 ? new Size((int)Math.Round(MinMenuWidth * scale), 0) : Size.Empty;

            int leftPad = showIcons ? (int)Math.Round(27 * scale) : (int)Math.Round(9 * scale);
            int rightPad = (int)Math.Round(11 * scale);
            int vertPad = Math.Max(2, (int)Math.Round(4 * scale));
            foreach (ToolStripItem item in Items)
            {
                if (item is ToolStripMenuItem menuItem)
                {
                    menuItem.Padding = new Padding(leftPad, vertPad, rightPad, vertPad);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) menuFont?.Dispose();
        }

        private sealed class MenuRenderer : ToolStripProfessionalRenderer
        {
            internal NoteTheme Theme;
            internal DesktopPalette Palette;
            internal bool HasIcons;

            internal MenuRenderer() { RoundedEdges = false; }

            protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
            {
                e.Graphics.Clear(e.ToolStrip.BackColor);
            }

            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
            {
                float scale = e.ToolStrip.DeviceDpi / 96f;
                int radius = Math.Min((int)Math.Round(8 * scale), Math.Min(e.ToolStrip.Width, e.ToolStrip.Height) / 2);
                var bounds = new Rectangle(0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
                var old = e.Graphics.SmoothingMode;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                Color border = SystemInformation.HighContrast ? SystemColors.MenuText : Palette.WindowEdge;
                using (var path = ToolIconButton.RoundedPath(bounds, radius))
                using (var pen = new Pen(border))
                    e.Graphics.DrawPath(pen, path);
                e.Graphics.SmoothingMode = old;
            }

            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
            {
                float scale = e.ToolStrip.DeviceDpi / 96f;
                int inset = (int)Math.Round(4 * scale);
                var rect = new Rectangle(inset, 0, e.Item.Width - inset * 2 - 1, e.Item.Height - 1);
                if (rect.Width <= 2 || rect.Height <= 2) return;

                if (e.Item.Enabled && e.Item.Selected)
                {
                    var old = e.Graphics.SmoothingMode;
                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    int r = Math.Max(3, (int)Math.Round(5 * scale));
                    using (var path = ToolIconButton.RoundedPath(rect, r))
                    using (var fill = new SolidBrush(SystemInformation.HighContrast ? SystemColors.Highlight : Palette.Accent))
                        e.Graphics.FillPath(fill, path);
                    e.Graphics.SmoothingMode = old;
                }

                if (HasIcons && e.Item is ThemedMenuEntry entry && !string.IsNullOrEmpty(entry.IconId))
                {
                    Color fg = ItemColor(e.Item, e.ToolStrip.ForeColor);
                    float iconSize = 12f * scale;
                    float ix = inset + 9f * scale;
                    float iy = (e.Item.Height - iconSize) / 2f;
                    ToolIconButton.DrawVectorGlyph(e.Graphics, entry.IconId, new RectangleF(ix, iy, iconSize, iconSize), fg, 1.6f);
                }
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = ItemColor(e.Item, e.ToolStrip.ForeColor);
                base.OnRenderItemText(e);
            }

            private Color ItemColor(ToolStripItem item, Color defaultText)
            {
                bool danger = item is ThemedMenuEntry entry && entry.Danger;
                if (!item.Enabled)
                    return SystemInformation.HighContrast ? SystemColors.GrayText : Color.FromArgb(140, danger ? Palette.Danger : defaultText);
                if (item.Selected)
                    return SystemInformation.HighContrast ? SystemColors.HighlightText : Palette.PrimaryInk;
                if (danger)
                    return Palette.Danger;
                return defaultText;
            }

            protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
            {
                float scale = e.ToolStrip.DeviceDpi / 96f;
                int x = (int)Math.Round(9 * scale);
                using (var pen = new Pen(SystemInformation.HighContrast ? SystemColors.GrayText : Palette.Line))
                    e.Graphics.DrawLine(pen, x, e.Item.Height / 2, e.Item.Width - x, e.Item.Height / 2);
            }

            protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }
        }
    }
}
