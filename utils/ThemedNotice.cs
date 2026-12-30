using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace KimNotes.utils
{
    /// <summary>
    /// 对应 WPF CaptureNotice：无焦点圆角悬浮提示（2.5s 自动关闭）。
    /// </summary>
    internal sealed class FloatingNotice : Form
    {
        private readonly Timer timer = new Timer { Interval = 2500 };
        private readonly NoteTheme theme;
        private readonly DesktopPalette palette;
        private readonly string message;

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

        private FloatingNotice(string message, Form owner)
        {
            this.message = message ?? "";
            theme = NoteTheme.Current();
            palette = DesktopPalette.For(theme);

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            BackColor = palette.Surface;
            ForeColor = palette.Ink;
            Font = new Font("Microsoft YaHei UI", 10f);

            float scale = owner != null ? owner.DeviceDpi / 96f : UiDpi.Factor;
            int maxW = (int)Math.Round(280 * scale);
            int padX = (int)Math.Round(15 * scale);
            int padY = (int)Math.Round(9 * scale);
            Size textSize = TextRenderer.MeasureText(this.message, Font, new Size(maxW, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            ClientSize = new Size(textSize.Width + padX * 2, textSize.Height + padY * 2);

            FormChrome.ApplyWindowCorners(this, 9, scale);

            Rectangle area = owner != null && owner.Visible && !owner.IsDisposed
                ? owner.Bounds
                : Screen.FromPoint(Cursor.Position).WorkingArea;
            int x = area.Left + (area.Width - Width) / 2;
            int y = area.Top + (area.Height - Height) / 2;
            Rectangle work = Screen.FromRectangle(area).WorkingArea;
            x = Math.Max(work.Left + 8, Math.Min(x, work.Right - Width - 8));
            y = Math.Max(work.Top + 8, Math.Min(y, work.Bottom - Height - 8));
            Location = new Point(x, y);

            timer.Tick += (s, e) => Close();
            Shown += (s, e) => timer.Start();
            Click += (s, e) => Close();
        }

        internal static void ShowNotice(string message, Form owner = null)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            foreach (var existing in Application.OpenForms.OfType<FloatingNotice>().ToArray())
                existing.Close();

            var notice = new FloatingNotice(message, owner);
            if (owner != null && !owner.IsDisposed && owner.Visible) notice.Show(owner);
            else notice.Show();
        }

        internal static void CloseAll()
        {
            foreach (var existing in Application.OpenForms.OfType<FloatingNotice>().ToArray())
                existing.Close();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            float scale = DeviceDpi / 96f;
            int padX = (int)Math.Round(15 * scale);
            int padY = (int)Math.Round(9 * scale);
            TextRenderer.DrawText(e.Graphics, message, Font,
                new Rectangle(padX, padY, ClientSize.Width - padX * 2, ClientSize.Height - padY * 2),
                palette.Ink, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            FormChrome.DrawWindowEdge(e.Graphics, ClientSize, theme);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                timer.Stop();
                timer.Dispose();
                Font?.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// 对应 WPF DesktopDialog：无边框主题化确认/提示弹窗（替代原生 MessageBox）。
    /// </summary>
    internal sealed class ThemedDialog : AppWindow
    {
        private bool? decision;
        private readonly NoteTheme theme;
        private readonly DesktopPalette palette;
        private readonly Font bodyFont = new Font("Microsoft YaHei UI", 10f);
        private readonly Font buttonFont = new Font("Microsoft YaHei UI", 9.5f);

        protected override CreateParams CreateParams => FormChrome.WithShadow(base.CreateParams);
        protected override bool ShowWithoutActivation => false;

        private ThemedDialog(string title, string message, string confirmLabel, bool destructive, string alternateLabel, NoteTheme themeOverride = null)
        {
            theme = NoteTheme.Resolve((themeOverride ?? NoteTheme.Current()).Id);
            palette = DesktopPalette.For(theme);

            Text = title ?? "提示";
            Icon = FormChrome.AppIcon;
            BackColor = palette.Surface;
            ForeColor = palette.Ink;
            ShowInTaskbar = false;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.Manual;

            float scale = UiDpi.Factor;
            int width = (int)Math.Round(376 * scale);
            int padX = (int)Math.Round(16 * scale);
            int padY = (int)Math.Round(14 * scale);

            var chrome = FormChrome.ApplyStandardHeader(this, Text, theme, showIcon: false, logicalHeight: FormChrome.HeaderHeight);
            int contentWidth = width - padX * 2;
            int textHeight = TextRenderer.MeasureText(message ?? "", bodyFont, new Size(contentWidth, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            int maxBodyH = (int)Math.Round(210 * scale);
            int bodyH = Math.Min(Math.Max(textHeight + 4, bodyFont.Height + 4), maxBodyH);

            var scroll = new Panel
            {
                AutoScroll = textHeight > maxBodyH,
                BackColor = palette.Surface,
                Bounds = new Rectangle(padX, chrome.Bottom + padY, contentWidth, bodyH)
            };
            var lbl = new Label
            {
                Text = message ?? "",
                Font = bodyFont,
                ForeColor = palette.Ink,
                BackColor = palette.Surface,
                UseMnemonic = false,
                Bounds = new Rectangle(0, 0, contentWidth - (textHeight > maxBodyH ? SystemInformation.VerticalScrollBarWidth : 0), textHeight + 2)
            };
            scroll.Controls.Add(lbl);
            Controls.Add(scroll);

            int btnH = (int)Math.Round(32 * scale);
            int btnMinW = (int)Math.Round(76 * scale);
            int btnGap = (int)Math.Round(8 * scale);
            int btnTop = scroll.Bottom + padY;

            var confirmBtn = MakeButton(confirmLabel ?? "确定", !destructive, destructive, btnMinW, btnH);
            confirmBtn.Click += (s, e) => { decision = true; Close(); };

            Button initialFocus = confirmBtn;
            confirmBtn.Location = new Point(width - padX - confirmBtn.Width, btnTop);
            Controls.Add(confirmBtn);

            if (confirmLabel != null)
            {
                var cancelBtn = MakeButton(alternateLabel ?? "取消", false, false, btnMinW, btnH);
                cancelBtn.Location = new Point(confirmBtn.Left - btnGap - cancelBtn.Width, btnTop);
                cancelBtn.Click += (s, e) => { decision = false; Close(); };
                Controls.Add(cancelBtn);
                initialFocus = cancelBtn;
                CancelButton = cancelBtn;
            }
            AcceptButton = initialFocus;
            ActiveControl = initialFocus;

            ClientSize = new Size(width, btnTop + btnH + padY);
            KeyPreview = true;
            KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape)
                {
                    e.Handled = true;
                    Close();
                }
            };
        }

        private Button MakeButton(string text, bool primary, bool destructive, int minW, int height)
        {
            float scale = UiDpi.Factor;
            int w = Math.Max(minW, TextRenderer.MeasureText(text, buttonFont).Width + (int)Math.Round(24 * scale));
            var btn = new RoundedDialogButton(destructive ? palette.Danger : (primary ? palette.Accent : palette.Line),
                (int)Math.Round(6 * scale))
            {
                Text = text,
                Font = buttonFont,
                Size = new Size(w, height),
                Cursor = Cursors.Hand,
                BackColor = destructive ? palette.DangerTint : (primary ? palette.Accent : palette.SettingsInput),
                ForeColor = destructive ? palette.Danger : (primary ? palette.PrimaryInk : palette.Ink)
            };
            return btn;
        }

        private sealed class RoundedDialogButton : Button
        {
            private readonly Color borderColor;
            private readonly int radius;
            private bool hovered;

            internal RoundedDialogButton(Color borderColor, int radius)
            {
                this.borderColor = borderColor;
                this.radius = radius;
                FlatStyle = FlatStyle.Flat;
                FlatAppearance.BorderSize = 0;
                MouseEnter += (s, e) => { hovered = true; Invalidate(); };
                MouseLeave += (s, e) => { hovered = false; Invalidate(); };
            }

            protected override void OnPaint(PaintEventArgs pevent)
            {
                var g = pevent.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Color parentBg = Parent?.BackColor ?? BackColor;
                g.Clear(parentBg);
                Color fill = hovered ? NoteTheme.Mix(BackColor, ForeColor, 0.08f) : BackColor;
                var rect = new Rectangle(0, 0, Width - 1, Height - 1);
                using (var path = ToolIconButton.RoundedPath(rect, radius))
                using (var bg = new SolidBrush(fill))
                using (var pen = new Pen(borderColor))
                {
                    g.FillPath(bg, path);
                    g.DrawPath(pen, path);
                }
                TextRenderer.DrawText(g, Text, Font, ClientRectangle, ForeColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            FormChrome.DrawWindowEdge(e.Graphics, ClientSize, theme);
        }

        internal static void ShowInfo(string title, string message, Form owner = null, NoteTheme theme = null)
        {
            using (var dlg = new ThemedDialog(title, message, null, false, null, theme))
            {
                PositionDialog(dlg, owner);
                if (owner != null && owner.Visible && !owner.IsDisposed) dlg.ShowDialog(owner);
                else dlg.ShowDialog();
            }
        }

        internal static bool Confirm(Form owner, string title, string message, string confirmLabel = "确定",
            bool destructive = false, string cancelLabel = "取消", NoteTheme theme = null)
        {
            using (var dlg = new ThemedDialog(title, message, confirmLabel, destructive, cancelLabel, theme))
            {
                PositionDialog(dlg, owner);
                if (owner != null && owner.Visible && !owner.IsDisposed) dlg.ShowDialog(owner);
                else dlg.ShowDialog();
                return dlg.decision == true;
            }
        }

        private static void PositionDialog(Form dlg, Form owner)
        {
            Rectangle anchor = owner != null && owner.Visible && !owner.IsDisposed
                ? owner.Bounds
                : Screen.FromPoint(Cursor.Position).WorkingArea;
            Rectangle wa = Screen.FromRectangle(anchor).WorkingArea;
            int x = Math.Max(wa.Left + 8, Math.Min(anchor.Left + (anchor.Width - dlg.Width) / 2, wa.Right - dlg.Width - 8));
            int y = Math.Max(wa.Top + 8, Math.Min(anchor.Top + (anchor.Height - dlg.Height) / 2, wa.Bottom - dlg.Height - 8));
            dlg.Location = new Point(x, y);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                bodyFont.Dispose();
                buttonFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// 对应 WPF RecordedTimeTip：延迟 400ms 展示的非激活双列时间悬浮卡。
    /// </summary>
    internal sealed class RecordedTimeTip : Form
    {
        private readonly Font tipFont = new Font("Microsoft YaHei UI", 8.6f);
        private NoteTheme theme;
        private DesktopPalette palette;
        private readonly List<(string Label, string Text)> rows = new List<(string, string)>();

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 | 0x00000080;
                return FormChrome.WithShadow(cp);
            }
        }

        internal RecordedTimeTip()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            FormChrome.ApplyWindowCorners(this, 6);
        }

        internal static string Format(DateTime? value)
        {
            if (value.GetValueOrDefault() == default) return "未记录";
            DateTime local = value.Value.Kind == DateTimeKind.Utc ? value.Value.ToLocalTime() : value.Value;
            string format = local.Year == DateTime.Today.Year ? "M'月'd'日' HH:mm" : "yyyy'年'M'月'd'日' HH:mm";
            return local.ToString(format, CultureInfo.InvariantCulture);
        }

        internal void ShowTip(Form owner, Point screenAnchor, NoteTheme cardTheme, params (string Label, DateTime? Value)[] entries)
        {
            theme = NoteTheme.Resolve((cardTheme ?? NoteTheme.Current()).Id);
            palette = DesktopPalette.For(theme);
            BackColor = palette.Surface;
            rows.Clear();

            float scale = owner != null ? owner.DeviceDpi / 96f : UiDpi.Factor;
            int padX = (int)Math.Round(10 * scale);
            int padY = (int)Math.Round(7 * scale);
            int colGap = (int)Math.Round(10 * scale);
            int rowGap = (int)Math.Round(3 * scale);

            int maxLabel = 0, maxVal = 0;
            foreach (var entry in entries)
            {
                string val = Format(entry.Value);
                rows.Add((entry.Label, val));
                maxLabel = Math.Max(maxLabel, TextRenderer.MeasureText(entry.Label, tipFont, Size.Empty, TextFormatFlags.NoPadding).Width);
                maxVal = Math.Max(maxVal, TextRenderer.MeasureText(val, tipFont, Size.Empty, TextFormatFlags.NoPadding).Width);
            }

            int rowH = tipFont.Height;
            int w = padX * 2 + maxLabel + colGap + maxVal;
            int h = padY * 2 + rows.Count * rowH + Math.Max(0, rows.Count - 1) * rowGap;
            ClientSize = new Size(Math.Min(w, (int)Math.Round(320 * scale)), h);

            Rectangle wa = Screen.FromPoint(screenAnchor).WorkingArea;
            int x = Math.Max(wa.Left + 4, Math.Min(screenAnchor.X, wa.Right - Width - 4));
            int y = screenAnchor.Y + (int)Math.Round(18 * scale);
            if (y + Height > wa.Bottom - 4) y = screenAnchor.Y - Height - (int)Math.Round(6 * scale);
            Location = new Point(x, Math.Max(wa.Top + 4, y));

            TopMost = owner == null || owner.TopMost;
            if (!Visible)
            {
                if (owner != null && owner.Visible && !owner.IsDisposed) Show(owner);
                else Show();
            }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (palette == null || rows.Count == 0) return;
            float scale = DeviceDpi / 96f;
            int padX = (int)Math.Round(10 * scale);
            int padY = (int)Math.Round(7 * scale);
            int colGap = (int)Math.Round(10 * scale);
            int rowGap = (int)Math.Round(3 * scale);
            int rowH = tipFont.Height;

            int maxLabel = 0;
            foreach (var r in rows)
                maxLabel = Math.Max(maxLabel, TextRenderer.MeasureText(r.Label, tipFont, Size.Empty, TextFormatFlags.NoPadding).Width);

            for (int i = 0; i < rows.Count; i++)
            {
                int y = padY + i * (rowH + rowGap);
                TextRenderer.DrawText(e.Graphics, rows[i].Label, tipFont, new Point(padX, y), palette.Icon, TextFormatFlags.NoPadding);
                TextRenderer.DrawText(e.Graphics, rows[i].Text, tipFont, new Point(padX + maxLabel + colGap, y), palette.Ink, TextFormatFlags.NoPadding);
            }
            using (var pen = new Pen(palette.Line))
                e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tipFont.Dispose();
            base.Dispose(disposing);
        }
    }
}
