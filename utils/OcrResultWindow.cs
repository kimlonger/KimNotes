using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace KimNotes.utils
{
    /// <summary>
    /// 对应 WPF CaptureTextWaitCard：238x102 圆角等待卡片，支持本机 OCR 异步识别进度展示与手动取消。
    /// </summary>
    internal sealed class CaptureTextWaitCard : Form
    {
        private readonly NoteTheme theme;
        private readonly DesktopPalette palette;
        private readonly Action onCancel;
        private readonly Label lblStatus;
        private readonly Button btnCancel;
        private readonly Timer animTimer = new Timer { Interval = 360 };
        private readonly Font fontMain = new Font("Microsoft YaHei UI", 9.5f);
        private readonly Font fontSmall = new Font("Microsoft YaHei UI", 8.6f);
        private int dotPhase;

        protected override CreateParams CreateParams => FormChrome.WithShadow(base.CreateParams);

        internal CaptureTextWaitCard(Action onCancel)
        {
            this.onCancel = onCancel;
            theme = NoteTheme.Current();
            palette = DesktopPalette.For(theme);

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            BackColor = palette.Surface;
            ForeColor = palette.Ink;

            float s = UiDpi.Factor;
            ClientSize = new Size((int)Math.Round(238 * s), (int)Math.Round(102 * s));
            Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + (wa.Height - Height) / 2);
            FormChrome.ApplyWindowCorners(this, 10, s);

            lblStatus = new Label
            {
                Text = "正在本机识别文字…",
                AutoSize = false,
                Font = fontMain,
                ForeColor = palette.Ink,
                BackColor = palette.Surface,
                TextAlign = ContentAlignment.MiddleCenter,
                Bounds = new Rectangle((int)Math.Round(16 * s), (int)Math.Round(18 * s), ClientSize.Width - (int)Math.Round(32 * s), (int)Math.Round(28 * s))
            };

            int btnW = (int)Math.Round(76 * s);
            int btnH = (int)Math.Round(28 * s);
            btnCancel = new Button
            {
                Text = "取消",
                FlatStyle = FlatStyle.Flat,
                Font = fontSmall,
                BackColor = palette.Field,
                ForeColor = palette.Ink,
                Cursor = Cursors.Hand,
                Bounds = new Rectangle((ClientSize.Width - btnW) / 2, (int)Math.Round(56 * s), btnW, btnH)
            };
            btnCancel.FlatAppearance.BorderColor = palette.Line;
            btnCancel.Click += (s2, e2) => { this.onCancel?.Invoke(); Close(); };

            Controls.AddRange(new Control[] { lblStatus, btnCancel });
            animTimer.Tick += (s2, e2) =>
            {
                dotPhase = (dotPhase + 1) % 4;
                lblStatus.Text = "正在本机识别文字" + new string('.', dotPhase);
            };
            Shown += (s2, e2) => animTimer.Start();
            FormClosing += (s2, e2) =>
            {
                animTimer.Stop();
                if (e2.CloseReason == CloseReason.UserClosing) this.onCancel?.Invoke();
            };
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            FormChrome.DrawWindowEdge(e.Graphics, ClientSize, theme);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                animTimer.Dispose();
                fontMain.Dispose();
                fontSmall.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// 对应 WPF OcrResultWindow（纯单机离线版）：388x272 无边框圆角窗，展示可复制识别结果及 3 项本地动作（复制、追加到便签、新建便签），无在线翻译。
    /// </summary>
    internal sealed class OcrResultWindow : AppWindow
    {
        private readonly NoteTheme theme;
        private readonly DesktopPalette palette;
        private readonly Panel chromeBar;
        private readonly Panel textFrame;
        private readonly TextBox txtResult;
        private readonly ActionBtn btnCopy, btnAppend, btnNewNote;
        private readonly Font fontBody = new Font("Microsoft YaHei UI", 9.4f);
        private readonly Font fontBtn = new Font("Microsoft YaHei UI", 8.8f);
        private readonly Font fontPrimary = new Font("Microsoft YaHei UI", 8.8f, FontStyle.Bold);

        protected override int CornerRadius => 8;
        protected override CreateParams CreateParams => FormChrome.WithShadow(base.CreateParams);

        internal OcrResultWindow(string recognizedText)
        {
            theme = NoteTheme.Current();
            palette = DesktopPalette.For(theme);

            BackColor = palette.Surface;
            ForeColor = palette.Ink;
            ShowInTaskbar = InitConfig.ShowTaskbarIcons;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;

            float s = UiDpi.Factor;
            Padding = new Padding((int)Math.Round(5 * s));
            MinimumSize = new Size((int)Math.Round(320 * s), (int)Math.Round(220 * s));
            ClientSize = new Size((int)Math.Round(388 * s), (int)Math.Round(272 * s));

            var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + (wa.Height - Height) / 2);

            Text = "文字识别";
            Icon = FormChrome.AppIcon;
            chromeBar = FormChrome.ApplyStandardHeader(this, "文字识别", theme,
                showIcon: true, logicalHeight: FormChrome.HeaderHeight, drawBottomRule: false);

            textFrame = new Panel { BackColor = palette.Surface };
            textFrame.Paint += (s2, e2) =>
            {
                float sc = DeviceDpi / 96f;
                e2.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var box = new Rectangle(0, 0, textFrame.Width - 1, textFrame.Height - 1);
                using (var path = ToolIconButton.RoundedPath(box, (int)Math.Round(8 * sc)))
                using (var fill = new SolidBrush(palette.Field))
                using (var pen = new Pen(txtResult.ContainsFocus ? palette.Accent : palette.Line))
                {
                    e2.Graphics.FillPath(fill, path);
                    e2.Graphics.DrawPath(pen, path);
                }
            };

            txtResult = new TextBox
            {
                Multiline = true,
                WordWrap = true,
                ScrollBars = ScrollBars.Vertical,
                BorderStyle = BorderStyle.None,
                Font = fontBody,
                BackColor = palette.Field,
                ForeColor = palette.Ink,
                Text = (recognizedText ?? "").Replace("\r\n", "\n").Replace("\n", Environment.NewLine)
            };
            txtResult.GotFocus += (s2, e2) => textFrame.Invalidate();
            txtResult.LostFocus += (s2, e2) => textFrame.Invalidate();
            textFrame.Controls.Add(txtResult);

            btnCopy = new ActionBtn("复制", false, fontBtn, palette, () =>
            {
                string val = txtResult.Text ?? "";
                if (val.Length == 0) return;
                try
                {
                    Clipboard.SetText(val);
                    FloatingNotice.ShowNotice("已复制到剪贴板", this);
                }
                catch (System.Runtime.InteropServices.ExternalException) { }
            });

            btnAppend = new ActionBtn("追加到便签", false, fontBtn, palette, () =>
            {
                string val = txtResult.Text ?? "";
                if (string.IsNullOrWhiteSpace(val)) return;
                var target = Application.OpenForms.OfType<note>()
                    .Where(n => !n.IsDisposed && n.Visible)
                    .OrderByDescending(n => n.OpenedOrder)
                    .FirstOrDefault() ?? Program.AppContext.AddNewForm();
                target.ShowNoteWindow(true);
                target.AppendText(val);
                FloatingNotice.ShowNotice("已追加到便签", target);
            });

            btnNewNote = new ActionBtn("新建便签", true, fontPrimary, palette, () =>
            {
                string val = txtResult.Text ?? "";
                var created = Program.AppContext.AddNewForm();
                created.SetText(val);
                created.ShowNoteWindow(true);
                Close();
            });

            Controls.AddRange(new Control[] { textFrame, btnCopy, btnAppend, btnNewNote });
            LayoutChildren();
            Resize += (s2, e2) => LayoutChildren();
        }

        private int Dpi(int v) => (int)Math.Round(v * (IsHandleCreated ? DeviceDpi / 96f : UiDpi.Factor));

        private void LayoutChildren()
        {
            if (textFrame == null) return;
            int pad = Dpi(12);
            int top = (chromeBar != null ? chromeBar.Bottom : 0) + Dpi(10);
            int btnH = Dpi(30);
            int footY = ClientSize.Height - pad - btnH;
            int availW = Math.Max(80, ClientSize.Width - pad * 2);

            textFrame.SetBounds(pad, top, availW, Math.Max(60, footY - Dpi(10) - top));
            int innerPad = Dpi(10);
            txtResult.SetBounds(innerPad, innerPad, Math.Max(40, textFrame.Width - innerPad * 2),
                Math.Max(30, textFrame.Height - innerPad * 2));

            int gap = Dpi(8);
            int w1 = Dpi(74), w2 = Dpi(96), w3 = Dpi(88);
            btnNewNote.SetBounds(pad + availW - w3, footY, w3, btnH);
            btnAppend.SetBounds(btnNewNote.Left - gap - w2, footY, w2, btnH);
            btnCopy.SetBounds(btnAppend.Left - gap - w1, footY, w1, btnH);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { Close(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            FormChrome.DrawWindowEdge(e.Graphics, ClientSize, theme);
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == 0x84)
            {
                int lp = m.LParam.ToInt32();
                int x = unchecked((short)(lp & 0xFFFF));
                int y = unchecked((short)((lp >> 16) & 0xFFFF));
                int code = FormChrome.HitTest(this, PointToClient(new Point(x, y)), Math.Max(Padding.Left, 4));
                if (code != 0) m.Result = (IntPtr)code;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                fontBody.Dispose();
                fontBtn.Dispose();
                fontPrimary.Dispose();
            }
            base.Dispose(disposing);
        }

        private sealed class ActionBtn : Button
        {
            private readonly bool primary;
            private readonly DesktopPalette p;
            private bool hover, pressed;

            internal ActionBtn(string text, bool primary, Font font, DesktopPalette palette, Action onClick)
            {
                Text = text;
                this.primary = primary;
                Font = font;
                p = palette;
                FlatStyle = FlatStyle.Flat;
                FlatAppearance.BorderSize = 0;
                Cursor = Cursors.Hand;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
                MouseEnter += (s, e) => { hover = true; Invalidate(); };
                MouseLeave += (s, e) => { hover = false; pressed = false; Invalidate(); };
                MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) { pressed = true; Invalidate(); } };
                MouseUp += (s, e) => { pressed = false; Invalidate(); };
                Click += (s, e) => onClick?.Invoke();
            }

            protected override void OnPaintBackground(PaintEventArgs e) => e.Graphics.Clear(p.Surface);

            protected override void OnPaint(PaintEventArgs e)
            {
                float s = IsHandleCreated ? DeviceDpi / 96f : UiDpi.Factor;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                int r = (int)Math.Round(7 * s);
                Color fill = primary
                    ? (pressed ? DesktopPalette.Mix(p.Accent, Color.Black, 0.14f) : hover ? DesktopPalette.Mix(p.Accent, Color.Black, 0.06f) : p.Accent)
                    : (pressed ? p.Tint : hover ? DesktopPalette.Over(p.Field, p.ToolHover) : p.Field);
                Color fg = primary ? p.PrimaryInk : p.Ink;
                using (var path = ToolIconButton.RoundedPath(new Rectangle(0, 0, Width - 1, Height - 1), r))
                {
                    using (var brush = new SolidBrush(fill)) e.Graphics.FillPath(brush, path);
                    if (!primary) using (var pen = new Pen(p.Line)) e.Graphics.DrawPath(pen, path);
                }
                TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, fg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }
    }
}
