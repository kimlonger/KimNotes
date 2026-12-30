using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace KimNotes.utils
{
    /// <summary>
    /// 对应 WPF 截屏文字标注框：支持自动换行、Enter 换行、Ctrl+Enter 提交、Esc 取消、Ctrl+Wheel 8-72 DIP 缩放、
    /// 以及 WPF 双描边（外 #DE424A + 内 #D9FFFFFF）与四角白心锚点。
    /// </summary>
    public partial class TransparentInputBox : Control
    {
        private string _text = "";
        private bool _isDragging;
        private Point _dragOffset;
        private int _caretIndex;
        private Timer _caretTimer;
        private bool _caretVisible;
        private bool _imeComposing;
        private float fontSizeDip = 14f;
        private int maxBoxWidth = 420;

        public float _scale = 1.0f;
        private const int MinFontDip = 8;
        private const int MaxFontDip = 72;

        private const int WM_IME_STARTCOMPOSITION = 0x010D;
        private const int WM_IME_ENDCOMPOSITION = 0x010E;
        private const int WM_IME_COMPOSITION = 0x010F;

        internal event Action ConfirmRequested;
        internal event Action CancelRequested;
        internal event Action<float> FontSizeChanged;

        internal int MaxBoxWidth
        {
            get => maxBoxWidth;
            set { maxBoxWidth = Math.Max(80, value); UpdateSize(); Invalidate(); }
        }

        internal float FontSizeDip
        {
            get => fontSizeDip;
            set
            {
                fontSizeDip = Math.Max(MinFontDip, Math.Min(MaxFontDip, value));
                UpdateSize();
                Invalidate();
            }
        }

        internal Color TextColor
        {
            get => ForeColor;
            set { ForeColor = value; Invalidate(); }
        }

        public TransparentInputBox()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor |
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer, true);
            PreviewKeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right ||
                    e.KeyCode == Keys.Up || e.KeyCode == Keys.Down)
                    e.IsInputKey = true;
            };
            BackColor = Color.Transparent;
            Font = new Font("Microsoft YaHei UI", 14f, GraphicsUnit.Pixel);
            ForeColor = Color.FromArgb(0xDE, 0x42, 0x4A);
            Cursor = Cursors.IBeam;
            ImeMode = ImeMode.On;

            _caretTimer = new Timer { Interval = 500 };
            _caretTimer.Tick += (s, e) => { _caretVisible = !_caretVisible; Invalidate(); };
            GotFocus += (s, e) => UpdateCaret();
            LostFocus += (s, e) => { _imeComposing = false; UpdateCaret(); };
            VisibleChanged += (s, e) => UpdateCaret();

            MouseWheel += (s, e) =>
            {
                if (ModifierKeys != Keys.Control) return;
                if (e is HandledMouseEventArgs handled)
                {
                    if (handled.Handled) return;
                    handled.Handled = true;
                }
                if (e.Delta == 0) return;
                float step = e.Delta > 0 ? 2f : -2f;
                FontSizeDip = Math.Max(MinFontDip, Math.Min(MaxFontDip, fontSizeDip + step));
                FontSizeChanged?.Invoke(fontSizeDip);
            };
            UpdateSize();
        }

        private float DpiScale => IsHandleCreated ? DeviceDpi / 96f : UiDpi.Factor;

        internal Font CreateActiveFont(float renderScale = 1f)
        {
            float px = Math.Max(6f, fontSizeDip * renderScale);
            return new Font("Microsoft YaHei UI", px, GraphicsUnit.Pixel);
        }

        private void UpdateCaret()
        {
            if (_caretTimer == null || IsDisposed || Disposing) return;
            _caretVisible = Focused && Visible;
            _caretTimer.Enabled = _caretVisible;
            Invalidate();
        }

        internal static List<string> WrapTextLines(string text, Font font, int maxTextWidth)
        {
            var result = new List<string>();
            string normalized = (text ?? "").Replace("\r\n", "\n");
            string[] paras = normalized.Split('\n');
            int limitW = Math.Max(40, maxTextWidth);
            foreach (string para in paras)
            {
                if (para.Length == 0)
                {
                    result.Add("");
                    continue;
                }
                int start = 0;
                while (start < para.Length)
                {
                    int len = FitLine(para, start, para.Length - start, font, limitW);
                    result.Add(para.Substring(start, len));
                    start += len;
                }
            }
            if (result.Count == 0) result.Add("");
            return result;
        }

        private static int FitLine(string text, int start, int maxLen, Font font, int maxWidth)
        {
            if (MeasureWidth(text.Substring(start, maxLen), font) <= maxWidth) return maxLen;
            int lo = 1, hi = maxLen;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (MeasureWidth(text.Substring(start, mid), font) <= maxWidth) lo = mid;
                else hi = mid - 1;
            }
            if (char.IsHighSurrogate(text[start + lo - 1]) && lo > 1) lo--;
            return Math.Max(1, lo);
        }

        private static int MeasureWidth(string text, Font font)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            return TextRenderer.MeasureText(text, font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width;
        }

        private void UpdateSize()
        {
            using (var font = CreateActiveFont(DpiScale * _scale))
            {
                int pad = Math.Max(8, (int)Math.Round(12 * DpiScale));
                int maxTextW = Math.Max(60, maxBoxWidth - pad * 2);
                var lines = WrapTextLines(string.IsNullOrEmpty(_text) ? "默认" : _text, font, maxTextW);
                int maxW = 0;
                foreach (var l in lines) maxW = Math.Max(maxW, MeasureWidth(l, font));
                int minW = Math.Max(MeasureWidth("输入文字", font) + pad, (int)Math.Round(72 * DpiScale));
                int lineH = Math.Max(font.Height, (int)Math.Round(font.Size * 1.32f));
                int w = Math.Max(minW, Math.Min(maxBoxWidth, maxW + pad));
                int h = Math.Max(lineH + pad / 2, lines.Count * lineH + pad / 2);
                Size = new Size(w, h);
            }
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case WM_IME_STARTCOMPOSITION: _imeComposing = true; break;
                case WM_IME_ENDCOMPOSITION: _imeComposing = false; break;
                case WM_IME_COMPOSITION:
                    if ((m.LParam.ToInt32() & 0x0001) != 0) _imeComposing = false;
                    break;
            }
            base.WndProc(ref m);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            int padX = Math.Max(4, (int)Math.Round(5 * DpiScale));
            int padY = Math.Max(2, (int)Math.Round(3 * DpiScale));

            using (var font = CreateActiveFont(DpiScale * _scale))
            {
                int lineH = Math.Max(font.Height, (int)Math.Round(font.Size * 1.32f));
                var lines = WrapTextLines(_text, font, Math.Max(30, Width - padX * 2));
                for (int i = 0; i < lines.Count; i++)
                {
                    var lr = new Rectangle(padX, padY + i * lineH, Math.Max(20, Width - padX * 2), lineH);
                    TextRenderer.DrawText(g, lines[i], font, lr, ForeColor,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                }

                // Double outline: outer 1px #DE424A, inner 1px #D9FFFFFF + 4 corner 6x6 white squares
                var outer = new Rectangle(2, 2, Math.Max(4, Width - 5), Math.Max(4, Height - 5));
                var inner = Rectangle.Inflate(outer, -1, -1);
                using (var pInner = new Pen(Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF), 1f))
                using (var pOuter = new Pen(Color.FromArgb(0xDE, 0x42, 0x4A), 1f))
                {
                    g.DrawRectangle(pInner, inner);
                    g.DrawRectangle(pOuter, outer);
                    int hs = Math.Max(4, (int)Math.Round(5 * DpiScale));
                    Point[] corners =
                    {
                        new Point(outer.Left, outer.Top),
                        new Point(outer.Right, outer.Top),
                        new Point(outer.Left, outer.Bottom),
                        new Point(outer.Right, outer.Bottom)
                    };
                    foreach (var pt in corners)
                    {
                        var hr = new Rectangle(pt.X - hs / 2, pt.Y - hs / 2, hs, hs);
                        g.FillRectangle(Brushes.White, hr);
                        g.DrawRectangle(pOuter, hr);
                    }
                }

                if (Focused && _caretVisible)
                {
                    var (caretRow, caretPrefix) = CaretLineAndPrefix(Math.Max(30, Width - padX * 2), font);
                    int caretX = padX + MeasureWidth(caretPrefix, font);
                    int caretY = padY + caretRow * lineH + 2;
                    using (var caretPen = new Pen(ForeColor, 1.5f))
                        g.DrawLine(caretPen, caretX, caretY, caretX, caretY + lineH - 4);
                }
            }
        }

        private (int Row, string Prefix) CaretLineAndPrefix(int maxTextW, Font font)
        {
            string before = _text.Substring(0, Math.Max(0, Math.Min(_caretIndex, _text.Length))).Replace("\r\n", "\n");
            var lines = WrapTextLines(before, font, maxTextW);
            return (Math.Max(0, lines.Count - 1), lines[lines.Count - 1]);
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            if (_imeComposing) return;
            if (e.KeyChar == '\r') return;
            if (char.IsControl(e.KeyChar)) return;

            _text = _text.Insert(_caretIndex, e.KeyChar.ToString());
            _caretIndex++;
            UpdateSize();
            Invalidate();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Control && e.KeyCode == Keys.Enter)
            {
                e.Handled = e.SuppressKeyPress = true;
                ConfirmRequested?.Invoke();
                return;
            }
            if (e.KeyCode == Keys.Escape)
            {
                e.Handled = e.SuppressKeyPress = true;
                CancelRequested?.Invoke();
                return;
            }
            if (e.KeyCode == Keys.Enter)
            {
                e.Handled = e.SuppressKeyPress = true;
                _text = _text.Insert(_caretIndex, "\n");
                _caretIndex++;
                UpdateSize();
                Invalidate();
                return;
            }
            if (e.Control && e.KeyCode == Keys.V)
            {
                if (Clipboard.ContainsText())
                {
                    string text = Clipboard.GetText().Replace("\r\n", "\n");
                    _text = _text.Insert(_caretIndex, text);
                    _caretIndex += text.Length;
                    UpdateSize();
                    Invalidate();
                }
                e.Handled = e.SuppressKeyPress = true;
                return;
            }
            switch (e.KeyCode)
            {
                case Keys.Back:
                    if (_caretIndex > 0)
                    {
                        int previous = PreviousTextElement(_caretIndex);
                        _text = _text.Remove(previous, _caretIndex - previous);
                        _caretIndex = previous;
                        UpdateSize();
                        Invalidate();
                    }
                    break;
                case Keys.Delete when _caretIndex < _text.Length:
                    _text = _text.Remove(_caretIndex, NextTextElement(_caretIndex) - _caretIndex);
                    UpdateSize();
                    Invalidate();
                    break;
                case Keys.Home:
                    _caretIndex = 0;
                    Invalidate();
                    break;
                case Keys.End:
                    _caretIndex = _text.Length;
                    Invalidate();
                    break;
                case Keys.Left when _caretIndex > 0:
                    _caretIndex = PreviousTextElement(_caretIndex);
                    Invalidate();
                    break;
                case Keys.Right when _caretIndex < _text.Length:
                    _caretIndex = NextTextElement(_caretIndex);
                    Invalidate();
                    break;
            }
        }

        private int PreviousTextElement(int index)
        {
            int previous = 0;
            foreach (int boundary in StringInfo.ParseCombiningCharacters(_text))
            {
                if (boundary >= index) break;
                previous = boundary;
            }
            return previous;
        }

        private int NextTextElement(int index)
        {
            foreach (int boundary in StringInfo.ParseCombiningCharacters(_text))
                if (boundary > index) return boundary;
            return _text.Length;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if (e.Button == MouseButtons.Left)
            {
                _isDragging = true;
                _dragOffset = e.Location;
                Cursor = Cursors.SizeAll;
            }
            else if (e.Button == MouseButtons.Right)
            {
                ConfirmRequested?.Invoke();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_isDragging && Parent != null)
            {
                var newPos = Parent.PointToClient(PointToScreen(e.Location));
                Location = new Point(newPos.X - _dragOffset.X, newPos.Y - _dragOffset.Y);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            _isDragging = false;
            Cursor = Cursors.IBeam;
        }

        public string GetText() => _text;

        internal static void DrawWrappedText(Graphics g, string text, Font font, Color color, RectangleF bounds)
        {
            int maxW = Math.Max(20, (int)Math.Floor(bounds.Width));
            int lineH = Math.Max(font.Height, (int)Math.Ceiling(font.Size * 1.32f));
            var lines = WrapTextLines(text, font, maxW);
            for (int i = 0; i < lines.Count; i++)
            {
                var lr = new Rectangle((int)Math.Round(bounds.X), (int)Math.Round(bounds.Y + i * lineH), maxW, lineH);
                TextRenderer.DrawText(g, lines[i], font, lr, color,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsTranslateTransform | TextFormatFlags.PreserveGraphicsClipping);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _caretTimer?.Stop();
                _caretTimer?.Dispose();
                _caretTimer = null;
                Font?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
