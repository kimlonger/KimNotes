using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using KimNotes.utils;

namespace KimNotes
{
    /// <summary>
    /// 统一搜索框（对应 WPF SearchField）：32 DIP 高、8px 圆角、左侧 13x13 放大镜、右侧可选统计标签。
    /// </summary>
    public class SearchBox : Control
    {
        private readonly TextBox _txt = new TextBox();
        private readonly Label _count = new Label();
        private bool _showingPlaceholder;
        private string _placeholder = "搜索";
        private string _lastText = "";

        private static readonly Color BgIdle = Color.FromArgb(241, 243, 246);
        private static readonly Color BgFocus = Color.White;
        private Color TextColor = Color.FromArgb(43, 47, 54);
        private Color IconColor = Color.FromArgb(85, 96, 107);
        private Color CountColor = Color.FromArgb(85, 96, 107);
        private static readonly Color PlaceholderColor = Color.FromArgb(138, 146, 158);

        private Color _idle = BgIdle;
        private Color _focus = BgFocus;
        private Color _line = Color.Empty;
        private Color _lineFocus = Color.Empty;
        private Color _phColor = PlaceholderColor;

        public Color IdleColor { get { return _idle; } set { _idle = value; SyncSurface(); } }
        public Color FocusColor { get { return _focus; } set { _focus = value; SyncSurface(); } }
        public Color LineColor { get { return _line; } set { _line = value; Invalidate(); } }
        public Color FocusLineColor { get { return _lineFocus; } set { _lineFocus = value; Invalidate(); } }
        public Color PlaceholderForeColor { get { return _phColor; } set { _phColor = value; ApplyPlaceholder(); } }

        internal string CountText
        {
            get => _count.Text;
            set
            {
                string next = value ?? string.Empty;
                if (_count.Text == next) return;
                _count.Text = next;
                _count.Visible = next.Length > 0;
                LayoutInner();
            }
        }

        internal void UseOutlineTheme(NoteTheme theme, Color surface)
        {
            var p = DesktopPalette.For(theme);
            _idle = _focus = surface;
            _line = p.SearchBorder;
            _lineFocus = p.Accent;
            TextColor = p.Ink;
            IconColor = p.Icon;
            CountColor = p.Icon;
            _phColor = Color.FromArgb(168, p.Icon);
            _txt.ForeColor = _showingPlaceholder ? _phColor : TextColor;
            _count.ForeColor = CountColor;
            SyncSurface();
        }

        internal void UseSoftTheme(NoteTheme theme)
        {
            var p = DesktopPalette.For(theme);
            _idle = p.SearchSurface;
            _focus = p.SearchSurface;
            _line = p.TodoCardLine;
            _lineFocus = p.Accent;
            TextColor = p.Ink;
            IconColor = p.Icon;
            CountColor = p.Icon;
            _phColor = Color.FromArgb(168, p.Icon);
            _txt.ForeColor = _showingPlaceholder ? _phColor : TextColor;
            _count.ForeColor = CountColor;
            SyncSurface();
        }

        internal void UseWpfTheme(NoteTheme theme, bool todoStyle = false)
        {
            var p = DesktopPalette.For(theme);
            _idle = _focus = p.SearchSurface;
            _line = todoStyle ? p.TodoCardLine : p.SearchBorder;
            _lineFocus = p.Accent;
            TextColor = p.Ink;
            IconColor = p.Icon;
            CountColor = p.Icon;
            _phColor = Color.FromArgb(168, p.Icon);
            _txt.ForeColor = _showingPlaceholder ? _phColor : TextColor;
            _count.ForeColor = CountColor;
            SyncSurface();
        }

        private void SyncSurface()
        {
            Color bg = _txt.Focused ? _focus : _idle;
            BackColor = bg;
            _txt.BackColor = bg;
            _count.BackColor = bg;
            Invalidate();
        }

        public SearchBox()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = BgIdle;
            Height = (int)Math.Round(32 * UiDpi.Factor);

            _txt.BorderStyle = BorderStyle.None;
            _txt.BackColor = BgIdle;
            _txt.ForeColor = PlaceholderColor;
            _txt.Font = new Font("Microsoft YaHei UI", 9.5f);
            _txt.Cursor = Cursors.IBeam;
            _txt.TabStop = true;

            _count.AutoSize = true;
            _count.Visible = false;
            _count.Font = new Font("Microsoft YaHei UI", 8.25f);
            _count.ForeColor = CountColor;
            _count.BackColor = BgIdle;
            _count.Cursor = Cursors.IBeam;
            _count.Click += (s, e) => _txt.Focus();

            _txt.GotFocus += (s, e) => { SyncSurface(); ClearPlaceholder(); };
            _txt.LostFocus += (s, e) => { SyncSurface(); ApplyPlaceholder(); };
            _txt.TextChanged += (s, e) => RaiseTextChanged();

            Controls.Add(_txt);
            Controls.Add(_count);
            MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) _txt.Focus(); };
            Resize += (s, e) => LayoutInner();
            ApplyPlaceholder();
            LayoutInner();
        }

        public string Placeholder
        {
            get { return _placeholder; }
            set { _placeholder = value; ApplyPlaceholder(); }
        }

        public override string Text
        {
            get { return _showingPlaceholder ? string.Empty : _txt.Text; }
            set
            {
                _showingPlaceholder = false;
                _txt.ForeColor = TextColor;
                _txt.Text = value;
                RaiseTextChanged();
            }
        }

        private void RaiseTextChanged()
        {
            string text = Text;
            if (_lastText == text) return;
            _lastText = text;
            OnTextChanged(EventArgs.Empty);
        }

        public TextBox Input => _txt;

        public void FocusInput() => _txt.Focus();

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            using (var surround = new SolidBrush(Parent?.BackColor ?? BackColor))
                e.Graphics.FillRectangle(surround, e.ClipRectangle);
            if (Width < 5 || Height < 5) return;

            float s = DeviceDpi / 96f;
            var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
            int radius = Math.Min((int)Math.Round(8 * s), Math.Min(bounds.Width, bounds.Height) / 2);
            Color line = _txt.Focused ? _lineFocus : _line;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = ToolIconButton.RoundedPath(bounds, radius))
            using (var surface = new SolidBrush(BackColor))
            {
                e.Graphics.FillPath(surface, path);
                if (!line.IsEmpty)
                    using (var pen = new Pen(line)) e.Graphics.DrawPath(pen, path);
            }

            // 13x13 left magnifier icon (WPF SearchField: Margin 9,0,0,0)
            float iconSize = 13f * s;
            float iconX = 9f * s;
            float iconY = (Height - iconSize) / 2f;
            ToolIconButton.DrawVectorGlyph(e.Graphics, "search", new RectangleF(iconX, iconY, iconSize, iconSize), IconColor, 1.6f);
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            LayoutInner();
        }

        private void LayoutInner()
        {
            float s = DeviceDpi / 96f;
            int left = (int)Math.Round(28 * s);
            int rightMargin = (int)Math.Round(10 * s);
            int countGap = (int)Math.Round(8 * s);

            int textRight = Width - rightMargin;
            if (_count.Visible)
            {
                int cw = _count.PreferredWidth;
                _count.Location = new Point(Math.Max(left, Width - rightMargin - cw), (Height - _count.Height) / 2);
                textRight = _count.Left - countGap;
            }

            _txt.Height = Math.Max(18, _txt.Font.Height + 2);
            _txt.Location = new Point(left, (Height - _txt.Height) / 2);
            _txt.Width = Math.Max(32, textRight - left);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed)
            {
                _txt.Font.Dispose();
                _count.Font.Dispose();
            }
            base.Dispose(disposing);
        }

        private void ApplyPlaceholder()
        {
            if (!string.IsNullOrEmpty(_txt.Text) && !_showingPlaceholder) return;
            if (_txt.Focused) return;
            _showingPlaceholder = true;
            _txt.Text = _placeholder;
            _txt.ForeColor = _phColor;
        }

        private void ClearPlaceholder()
        {
            if (!_showingPlaceholder) return;
            _showingPlaceholder = false;
            _txt.Text = string.Empty;
            _txt.ForeColor = TextColor;
        }
    }
}
