using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace KimNotes.utils
{
    internal static class WindowClickThrough
    {
        private const int GwlExStyle = -20;
        private const int WsExTransparent = 0x00000020;
        private const int WsExLayered = 0x00080000;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpFrameChanged = 0x0020;

        internal static bool IsEnabled(Form form)
        {
            if (form == null || form.IsDisposed || !form.IsHandleCreated) return false;
            return (GetWindowLong(form.Handle, GwlExStyle) & WsExTransparent) != 0;
        }

        internal static bool Set(Form form, bool enabled)
        {
            if (form == null || form.IsDisposed || !form.IsHandleCreated) return false;
            int exStyle = GetWindowLong(form.Handle, GwlExStyle);
            int target = enabled ? (exStyle | WsExTransparent | WsExLayered) : (exStyle & ~WsExTransparent);
            if (target != exStyle)
            {
                SetWindowLong(form.Handle, GwlExStyle, target);
                SetWindowPos(form.Handle, IntPtr.Zero, 0, 0, 0, 0,
                    SwpNoSize | SwpNoMove | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
            }
            return IsEnabled(form) == enabled;
        }

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr handle, int index);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr handle, int index, int value);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr handle, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    }

    /// <summary>
    /// 对应 WPF ClickThroughEarWindow：38x26 DIP 透明分层窗口，右上角探头小羊点击开关鼠标穿透。
    /// </summary>
    internal sealed class ClickThroughEarForm : Form
    {
        internal const double EarWidth = 32;
        internal const double ProtrudeHeight = 16;
        internal const double EarHeight = 20;
        internal const double SidePadding = 3;
        internal const double TopPadding = 4;
        internal const double BottomPadding = 2;
        internal const double PinRightInset = 3;
        internal const double NoteRightInset = 12;
        internal const double WindowWidth = EarWidth + SidePadding * 2;
        internal const double WindowHeight = TopPadding + EarHeight + BottomPadding;
        internal const double TopAnchorOffset = TopPadding + ProtrudeHeight;
        internal const double BottomAnchorOffset = BottomPadding + (EarHeight - ProtrudeHeight);

        private static readonly Color PawShadowColor = Color.FromArgb(68, 12, 18, 28);
        private static readonly Color MiniNoteFill = Color.FromArgb(254, 227, 122);
        private static readonly Color BlushColor = Color.FromArgb(255, 178, 162);

        private static readonly Color LightWoolRest = Color.FromArgb(249, 242, 226);
        private static readonly Color LightWoolHover = Color.FromArgb(255, 249, 238);
        private static readonly Color DarkWoolRest = Color.FromArgb(43, 53, 71);
        private static readonly Color DarkWoolHover = Color.FromArgb(53, 65, 86);

        private static readonly Color LightOutlineRest = Color.FromArgb(77, 55, 39);
        private static readonly Color DarkOutlineRest = Color.FromArgb(122, 136, 162);
        private static readonly Color LightEyeRest = Color.FromArgb(70, 48, 33);
        private static readonly Color DarkEyeRest = Color.FromArgb(34, 42, 57);

        private static readonly Color LightFaceRest = Color.White;
        private static readonly Color DarkFaceRest = Color.FromArgb(221, 230, 242);
        private static readonly Color DarkFaceHover = Color.FromArgb(233, 240, 250);
        private static readonly Color LightFaceActive = Color.FromArgb(255, 254, 250);
        private static readonly Color DarkFaceActive = Color.FromArgb(244, 248, 255);

        private static readonly Color LightPawFill = Color.FromArgb(250, 244, 230);
        private static readonly Color DarkPawFill = Color.FromArgb(229, 236, 246);
        private static readonly Color ActivePawFill = Color.FromArgb(255, 252, 244);

        private readonly Action onToggle;
        private readonly double rightInset;
        private NoteTheme overrideTheme;
        private bool isActive;
        private bool isHover;
        private bool isFlipped;
        private string toolTipText = "点击开启鼠标穿透";
        private Rectangle currentBounds;
        private EarToolTipPopup tipPopup;
        private readonly Timer tipTimer = new Timer { Interval = 320 };

        internal bool IsActiveState => isActive;
        internal bool IsFlipped => isFlipped;
        internal string ToolTipText => toolTipText;

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00080000 | 0x08000000 | 0x00000080 | 0x00000008; // LAYERED | NOACTIVATE | TOOLWINDOW | TOPMOST
                return cp;
            }
        }

        internal ClickThroughEarForm(Action onToggle, double rightInset = PinRightInset)
        {
            this.onToggle = onToggle;
            this.rightInset = rightInset;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Cursor = Cursors.Hand;
            Size = new Size(38, 26);

            tipTimer.Tick += (s, e) =>
            {
                tipTimer.Stop();
                if (isHover && Visible && !IsDisposed) ShowTip();
            };

            UpdateState(false, null);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            if (!isHover)
            {
                isHover = true;
                RenderLayered();
            }
            tipTimer.Stop();
            tipTimer.Start();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            tipTimer.Stop();
            HideTip();
            if (isHover)
            {
                isHover = false;
                RenderLayered();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left && ClientRectangle.Contains(e.Location))
            {
                tipTimer.Stop();
                HideTip();
                onToggle?.Invoke();
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0021) // WM_MOUSEACTIVATE
            {
                m.Result = (IntPtr)3; // MA_NOACTIVATE
                return;
            }
            if (m.Msg == 0x02E4 && m.LParam != IntPtr.Zero) // WM_GETDPISCALEDSIZE
            {
                Marshal.WriteInt32(m.LParam, 0, Width);
                Marshal.WriteInt32(m.LParam, 4, Height);
                m.Result = (IntPtr)1;
                return;
            }
            if (m.Msg == 0x02E0) // WM_DPICHANGED
            {
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        internal void ApplyNoteTheme(NoteTheme theme)
        {
            overrideTheme = theme == null ? null : NoteTheme.Resolve(theme.Id);
            if (IsHandleCreated && Visible) RenderLayered();
        }

        internal void HideTemporarily()
        {
            tipTimer.Stop();
            HideTip();
            if (!IsDisposed && Visible) Hide();
        }

        internal void UpdateState(bool active, string shortcut)
        {
            isActive = active;
            string prefix = active ? "点击关闭鼠标穿透" : "点击开启鼠标穿透";
            toolTipText = string.IsNullOrEmpty(shortcut) ? prefix : $"{prefix}（{shortcut}）";
            if (IsHandleCreated && Visible) RenderLayered();
        }

        internal void Follow(Form owner, Rectangle imageBounds)
        {
            if (IsDisposed || Disposing) return;
            bool targetTopmost = owner == null || owner.TopMost;
            if (Owner == null && owner != null && !owner.IsDisposed && owner.Visible && owner.IsHandleCreated)
            {
                try { Owner = owner; }
                catch { }
            }

            float ownerScale = owner != null ? owner.DeviceDpi / 96f : UiDpi.Factor;
            var anchor = new Point(imageBounds.Right - (int)Math.Round((rightInset + EarWidth / 2) * ownerScale), imageBounds.Top);
            var screen = Screen.FromPoint(anchor);
            var workArea = screen.WorkingArea;
            float scale = UiDpi.FactorForScreen(screen);

            var bounds = Place(imageBounds, workArea, scale, scale, rightInset, Screen.AllScreens, out bool flipped);
            isFlipped = flipped;

            bool needShow = !Visible;
            bool sizeChanged = bounds.Size != currentBounds.Size;
            currentBounds = bounds;

            if (needShow)
            {
                Bounds = bounds;
                TopMost = targetTopmost;
                Show();
                SetWindowPos(Handle, targetTopmost ? (IntPtr)(-1) : (IntPtr)(-2),
                    bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0010 | 0x0040);
                RenderLayered();
            }
            else if (sizeChanged)
            {
                SetWindowPos(Handle, targetTopmost ? (IntPtr)(-1) : (IntPtr)(-2),
                    bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0010);
                RenderLayered();
            }
            else
            {
                SetWindowPos(Handle, targetTopmost ? (IntPtr)(-1) : (IntPtr)(-2),
                    bounds.X, bounds.Y, 0, 0, 0x0001 | 0x0010);
            }
        }

        internal static Rectangle Place(Rectangle image, Rectangle workArea, double scaleX, double scaleY,
            double rightInset, Screen[] screens, out bool flipped)
        {
            int winW = Math.Max(1, (int)Math.Round(WindowWidth * scaleX));
            int winH = Math.Max(1, (int)Math.Round(WindowHeight * scaleY));
            int earW = Math.Max(1, (int)Math.Round(EarWidth * scaleX));
            int protrudeH = Math.Max(1, (int)Math.Round(ProtrudeHeight * scaleY));
            int topAnchor = (int)Math.Round(TopAnchorOffset * scaleY);
            int bottomAnchor = (int)Math.Round(BottomAnchorOffset * scaleY);
            int sidePad = (int)Math.Round(SidePadding * scaleX);
            int inset = (int)Math.Round(rightInset * scaleX);
            int desiredLeft = image.Right - inset - earW - sidePad;
            int left = Math.Max(workArea.Left, Math.Min(desiredLeft, Math.Max(workArea.Left, workArea.Right - winW)));

            bool fitsAbove = image.Top - protrudeH >= workArea.Top;
            bool fitsBelow = image.Bottom + protrudeH <= workArea.Bottom;
            int top;
            if (fitsAbove)
            {
                flipped = false;
                top = image.Top - topAnchor;
            }
            else if (fitsBelow)
            {
                flipped = true;
                top = image.Bottom - bottomAnchor;
            }
            else
            {
                flipped = false;
                top = workArea.Top;
            }

            if (left != desiredLeft && screens != null && screens.Length > 1)
            {
                var overhang = desiredLeft < left
                    ? Rectangle.FromLTRB(desiredLeft, top, left, top + winH)
                    : Rectangle.FromLTRB(left + winW, top, desiredLeft + winW, top + winH);
                foreach (var s in screens)
                {
                    if (s.WorkingArea.Contains(overhang)) { left = desiredLeft; break; }
                }
            }
            return new Rectangle(left, top, winW, winH);
        }

        private void RenderLayered()
        {
            if (!IsHandleCreated || IsDisposed || currentBounds.Width <= 0 || currentBounds.Height <= 0) return;

            var theme = overrideTheme ?? NoteTheme.Current();
            var palette = DesktopPalette.For(theme);
            bool dark = palette.Dark;
            Color accent = palette.Accent;

            Color woolFill;
            Color outlineColor;
            Color eyeColor;
            Color faceFill;
            Color pawFill;

            if (isActive)
            {
                woolFill = isHover
                    ? Color.FromArgb((int)(accent.R * 0.84f), (int)(accent.G * 0.84f), (int)(accent.B * 0.84f))
                    : accent;
                outlineColor = woolFill;
                eyeColor = woolFill;
                faceFill = dark ? DarkFaceActive : LightFaceActive;
                pawFill = ActivePawFill;
            }
            else
            {
                woolFill = dark ? (isHover ? DarkWoolHover : DarkWoolRest) : (isHover ? LightWoolHover : LightWoolRest);
                outlineColor = isHover ? accent : (dark ? DarkOutlineRest : LightOutlineRest);
                eyeColor = dark ? DarkEyeRest : LightEyeRest;
                faceFill = dark ? (isHover ? DarkFaceHover : DarkFaceRest) : LightFaceRest;
                pawFill = dark ? DarkPawFill : LightPawFill;
            }

            float strokeW = isHover ? 1.45f : 1.25f;

            using (var bmp = new Bitmap(currentBounds.Width, currentBounds.Height, PixelFormat.Format32bppPArgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.Clear(Color.Transparent);

                    float scaleX = currentBounds.Width / (float)WindowWidth;
                    float scaleY = currentBounds.Height / (float)WindowHeight;
                    g.TranslateTransform((float)SidePadding * scaleX, (float)TopPadding * scaleY);
                    g.ScaleTransform((float)(EarWidth / 40.0) * scaleX, (float)(EarHeight / 25.0) * scaleY);

                    using (var hit = new SolidBrush(Color.FromArgb(2, 0, 0, 0)))
                        g.FillRectangle(hit, 0f, 0f, 40f, 23f);

                    var headState = g.Save();
                    if (isFlipped) g.TranslateTransform(0f, 5.0f);

                    using (var earL = BuildEarL())
                    using (var earR = BuildEarR())
                    using (var face = BuildFaceFill())
                    using (var wool = BuildWoolCloud())
                    {
                        float shadowDy = isFlipped ? -0.8f : 0.8f;
                        int shadowAlpha = isHover ? 54 : 36;
                        using (var shadowBrush = new SolidBrush(Color.FromArgb(shadowAlpha, 16, 22, 32)))
                        {
                            var shState = g.Save();
                            g.TranslateTransform(0f, shadowDy);
                            g.FillPath(shadowBrush, earL);
                            g.FillPath(shadowBrush, earR);
                            g.FillPath(shadowBrush, face);
                            g.FillPath(shadowBrush, wool);
                            g.Restore(shState);
                        }

                        if (isHover)
                        {
                            using (var glowPen = new Pen(Color.FromArgb(72, accent), 3.2f) { LineJoin = LineJoin.Round })
                            {
                                g.DrawPath(glowPen, earL);
                                g.DrawPath(glowPen, earR);
                                g.DrawPath(glowPen, wool);
                            }
                        }

                        using (var woolBrush = new SolidBrush(woolFill))
                        using (var faceBrush = new SolidBrush(faceFill))
                        using (var outlinePen = new Pen(outlineColor, strokeW) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
                        {
                            g.FillPath(woolBrush, earL);
                            g.DrawPath(outlinePen, earL);
                            g.FillPath(woolBrush, earR);
                            g.DrawPath(outlinePen, earR);

                            g.FillPath(faceBrush, face);
                            using (var faceSide = BuildFaceSideStroke())
                                g.DrawPath(outlinePen, faceSide);

                            using (var blushBrush = new SolidBrush(BlushColor))
                            {
                                g.FillEllipse(blushBrush, 12.0f, 16.2f, 3.2f, 1.7f);
                                g.FillEllipse(blushBrush, 24.6f, 16.2f, 3.2f, 1.7f);
                            }

                            if (isActive)
                            {
                                using (var eyePen = new Pen(eyeColor, 1.35f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                                {
                                    DrawQuad(g, eyePen, 13.7f, 15.8f, 15.3f, 13.9f, 16.9f, 15.8f);
                                    DrawQuad(g, eyePen, 23.1f, 15.8f, 24.7f, 13.9f, 26.3f, 15.8f);
                                }
                            }
                            else
                            {
                                using (var eyeBrush = new SolidBrush(eyeColor))
                                {
                                    g.FillEllipse(eyeBrush, 14.0f, 13.8f, 2.6f, 2.8f);
                                    g.FillEllipse(eyeBrush, 23.4f, 13.8f, 2.6f, 2.8f);
                                }
                            }

                            using (var smilePen = new Pen(eyeColor, 1.15f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                                DrawQuad(g, smilePen, 18.6f, 16.5f, 20.0f, 18.1f, 21.4f, 16.5f);

                            g.FillPath(woolBrush, wool);
                            g.DrawPath(outlinePen, wool);

                            var noteState = g.Save();
                            g.TranslateTransform(25.0f + 3.1f, 1.8f + 2.9f);
                            g.RotateTransform(24f);
                            g.TranslateTransform(-3.1f, -2.9f);
                            using (var noteFill = new SolidBrush(MiniNoteFill))
                            using (var notePen = new Pen(outlineColor, 1.05f))
                            using (var squigglePen = new Pen(outlineColor, 0.85f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                            {
                                g.FillRectangle(noteFill, 0f, 0f, 6.2f, 5.8f);
                                g.DrawRectangle(notePen, 0f, 0f, 6.2f, 5.8f);
                                g.DrawLines(squigglePen, new[]
                                {
                                    new PointF(1.2f, 2.2f), new PointF(2.5f, 1.2f),
                                    new PointF(3.4f, 2.8f), new PointF(4.5f, 1.7f)
                                });
                            }
                            g.Restore(noteState);
                        }
                    }

                    g.Restore(headState);

                    using (var pawL = isFlipped ? BuildHoldPawL() : BuildTopPawL())
                    using (var pawR = isFlipped ? BuildHoldPawR() : BuildTopPawR())
                    using (var pawShadowBrush = new SolidBrush(PawShadowColor))
                    using (var pawBrush = new SolidBrush(pawFill))
                    using (var pawPen = new Pen(outlineColor, strokeW) { LineJoin = LineJoin.Round })
                    {
                        var pSh = g.Save();
                        g.TranslateTransform(0f, isFlipped ? -0.9f : 1.0f);
                        g.FillPath(pawShadowBrush, pawL);
                        g.FillPath(pawShadowBrush, pawR);
                        g.Restore(pSh);

                        g.FillPath(pawBrush, pawL);
                        g.DrawPath(pawPen, pawL);
                        g.FillPath(pawBrush, pawR);
                        g.DrawPath(pawPen, pawR);
                    }
                }

                UploadLayeredBitmap(bmp);
            }
        }

        private void UploadLayeredBitmap(Bitmap bmp)
        {
            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr memDc = CreateCompatibleDC(screenDc);
            IntPtr hBitmap = IntPtr.Zero;
            IntPtr oldBitmap = IntPtr.Zero;
            try
            {
                hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
                oldBitmap = SelectObject(memDc, hBitmap);
                var dstPt = new NativePoint(currentBounds.Left, currentBounds.Top);
                var dstSize = new NativeSize(bmp.Width, bmp.Height);
                var srcPt = new NativePoint(0, 0);
                var blend = new BlendFunction { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
                UpdateLayeredWindow(Handle, screenDc, ref dstPt, ref dstSize, memDc, ref srcPt, 0, ref blend, 2);
            }
            finally
            {
                if (oldBitmap != IntPtr.Zero) SelectObject(memDc, oldBitmap);
                if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
                DeleteDC(memDc);
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        private void ShowTip()
        {
            if (IsDisposed || !Visible) return;
            if (tipPopup == null || tipPopup.IsDisposed) tipPopup = new EarToolTipPopup();
            var theme = overrideTheme ?? NoteTheme.Current();
            tipPopup.ShowTip(this, currentBounds, isFlipped, theme, toolTipText);
        }

        private void HideTip()
        {
            if (tipPopup != null && !tipPopup.IsDisposed && tipPopup.Visible) tipPopup.Hide();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                tipTimer.Stop();
                tipTimer.Dispose();
                tipPopup?.Dispose();
            }
            base.Dispose(disposing);
        }

        private static void DrawQuad(Graphics g, Pen pen, float x0, float y0, float cx, float cy, float x1, float y1)
        {
            float c1x = x0 + (2f / 3f) * (cx - x0), c1y = y0 + (2f / 3f) * (cy - y0);
            float c2x = x1 + (2f / 3f) * (cx - x1), c2y = y1 + (2f / 3f) * (cy - y1);
            g.DrawBezier(pen, x0, y0, c1x, c1y, c2x, c2y, x1, y1);
        }

        private static GraphicsPath BuildEarL()
        {
            var p = new GraphicsPath();
            p.AddBezier(10.6f, 10.8f, 7.0f, 10.6f, 2.2f, 12.2f, 2.0f, 14.5f);
            p.AddBezier(2.0f, 14.5f, 1.8f, 16.2f, 6.2f, 16.7f, 10.6f, 15.3f);
            p.CloseFigure();
            return p;
        }

        private static GraphicsPath BuildEarR()
        {
            var p = new GraphicsPath();
            p.AddBezier(29.4f, 10.8f, 33.0f, 10.6f, 37.8f, 12.2f, 38.0f, 14.5f);
            p.AddBezier(38.0f, 14.5f, 38.2f, 16.2f, 33.8f, 16.7f, 29.4f, 15.3f);
            p.CloseFigure();
            return p;
        }

        private static GraphicsPath BuildFaceFill()
        {
            var p = new GraphicsPath();
            p.AddBezier(8.8f, 20f, 8.6f, 14.2f, 10.8f, 9.6f, 20.0f, 9.6f);
            p.AddBezier(20.0f, 9.6f, 29.2f, 9.6f, 31.4f, 14.2f, 31.2f, 20f);
            p.CloseFigure();
            return p;
        }

        private static GraphicsPath BuildFaceSideStroke()
        {
            var p = new GraphicsPath();
            p.AddBezier(8.8f, 20f, 8.6f, 14.6f, 10.3f, 11.4f, 11.4f, 10.6f);
            p.StartFigure();
            p.AddBezier(31.2f, 20f, 31.4f, 14.6f, 29.7f, 11.4f, 28.6f, 10.6f);
            return p;
        }

        private static GraphicsPath BuildWoolCloud()
        {
            var p = new GraphicsPath();
            p.AddBezier(9.2f, 12.0f, 6.6f, 10.8f, 6.8f, 6.8f, 9.8f, 5.6f);
            p.AddBezier(9.8f, 5.6f, 10.6f, 2.8f, 14.4f, 1.9f, 16.6f, 3.6f);
            p.AddBezier(16.6f, 3.6f, 18.2f, 1.2f, 21.8f, 1.2f, 23.4f, 3.6f);
            p.AddBezier(23.4f, 3.6f, 25.6f, 1.9f, 29.4f, 2.8f, 30.2f, 5.6f);
            p.AddBezier(30.2f, 5.6f, 33.2f, 6.8f, 33.4f, 10.8f, 30.8f, 12.0f);
            p.AddBezier(30.8f, 12.0f, 28.6f, 13.1f, 26.1f, 12.5f, 24.6f, 11.3f);
            p.AddBezier(24.6f, 11.3f, 22.6f, 12.6f, 17.4f, 12.6f, 15.4f, 11.3f);
            p.AddBezier(15.4f, 11.3f, 13.9f, 12.5f, 11.4f, 13.1f, 9.2f, 12.0f);
            p.CloseFigure();
            return p;
        }

        private static GraphicsPath BuildTopPawL()
        {
            var p = new GraphicsPath();
            p.AddBezier(9.4f, 20.1f, 9.2f, 18.5f, 10.2f, 18.0f, 11.7f, 18.0f);
            p.AddBezier(11.7f, 18.0f, 13.2f, 18.0f, 14.0f, 18.7f, 14.0f, 20.1f);
            p.AddBezier(14.0f, 20.1f, 14.0f, 21.4f, 13.1f, 22.4f, 11.7f, 22.4f);
            p.AddBezier(11.7f, 22.4f, 10.3f, 22.4f, 9.6f, 21.4f, 9.4f, 20.1f);
            p.CloseFigure();
            return p;
        }

        private static GraphicsPath BuildTopPawR()
        {
            var p = new GraphicsPath();
            p.AddBezier(26.0f, 20.1f, 26.0f, 18.7f, 26.8f, 18.0f, 28.3f, 18.0f);
            p.AddBezier(28.3f, 18.0f, 29.8f, 18.0f, 30.8f, 18.5f, 30.6f, 20.1f);
            p.AddBezier(30.6f, 20.1f, 30.4f, 21.4f, 29.7f, 22.4f, 28.3f, 22.4f);
            p.AddBezier(28.3f, 22.4f, 26.9f, 22.4f, 26.0f, 21.4f, 26.0f, 20.1f);
            p.CloseFigure();
            return p;
        }

        private static GraphicsPath BuildHoldPawL()
        {
            var p = new GraphicsPath();
            p.AddBezier(6.0f, 5.9f, 5.8f, 4.2f, 6.8f, 3.0f, 8.3f, 3.0f);
            p.AddBezier(8.3f, 3.0f, 9.8f, 3.0f, 10.6f, 4.2f, 10.6f, 5.9f);
            p.AddBezier(10.6f, 5.9f, 10.6f, 7.6f, 9.6f, 8.5f, 8.3f, 8.5f);
            p.AddBezier(8.3f, 8.5f, 7.0f, 8.5f, 6.2f, 7.6f, 6.0f, 5.9f);
            p.CloseFigure();
            return p;
        }

        private static GraphicsPath BuildHoldPawR()
        {
            var p = new GraphicsPath();
            p.AddBezier(29.4f, 5.9f, 29.4f, 4.2f, 30.2f, 3.0f, 31.7f, 3.0f);
            p.AddBezier(31.7f, 3.0f, 33.2f, 3.0f, 34.2f, 4.2f, 34.0f, 5.9f);
            p.AddBezier(34.0f, 5.9f, 33.8f, 7.6f, 33.0f, 8.5f, 31.7f, 8.5f);
            p.AddBezier(31.7f, 8.5f, 30.4f, 8.5f, 29.4f, 7.6f, 29.4f, 5.9f);
            p.CloseFigure();
            return p;
        }

        private sealed class EarToolTipPopup : Form
        {
            private readonly Font tipFont = new Font("Microsoft YaHei UI", 8.6f);
            private DesktopPalette palette;
            private string caption = "";

            protected override bool ShowWithoutActivation => true;
            protected override CreateParams CreateParams
            {
                get
                {
                    var cp = base.CreateParams;
                    cp.ExStyle |= 0x08000000 | 0x00000080 | 0x00000008;
                    return FormChrome.WithShadow(cp);
                }
            }

            internal EarToolTipPopup()
            {
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                TopMost = true;
                StartPosition = FormStartPosition.Manual;
                DoubleBuffered = true;
                FormChrome.ApplyWindowCorners(this, 6);
            }

            internal void ShowTip(Form owner, Rectangle earBounds, bool flipped, NoteTheme theme, string text)
            {
                palette = DesktopPalette.For(theme);
                caption = text ?? "";
                BackColor = palette.Surface;
                float scale = UiDpi.FactorForScreen(Screen.FromRectangle(earBounds));
                int padX = (int)Math.Round(8 * scale);
                int padY = (int)Math.Round(4 * scale);
                Size sz = TextRenderer.MeasureText(caption, tipFont, Size.Empty, TextFormatFlags.NoPadding);
                ClientSize = new Size(sz.Width + padX * 2, sz.Height + padY * 2);

                Rectangle wa = Screen.FromRectangle(earBounds).WorkingArea;
                int x = Math.Max(wa.Left + 4, Math.Min(earBounds.Left + (earBounds.Width - Width) / 2, wa.Right - Width - 4));
                int gap = (int)Math.Round(4 * scale);
                int y = flipped ? earBounds.Bottom + gap : earBounds.Top - Height - gap;
                if (y < wa.Top + 4) y = earBounds.Bottom + gap;
                if (y + Height > wa.Bottom - 4) y = earBounds.Top - Height - gap;
                Location = new Point(x, Math.Max(wa.Top + 4, y));

                TopMost = owner == null || owner.TopMost;
                if (!Visible) Show(owner);
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                if (palette == null) return;
                float scale = DeviceDpi / 96f;
                int padX = (int)Math.Round(8 * scale);
                int padY = (int)Math.Round(4 * scale);
                TextRenderer.DrawText(e.Graphics, caption, tipFont, new Point(padX, padY), palette.ChromeText, TextFormatFlags.NoPadding);
                using (var pen = new Pen(palette.Line))
                    e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) tipFont.Dispose();
                base.Dispose(disposing);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint { public int X, Y; public NativePoint(int x, int y) { X = x; Y = y; } }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeSize { public int Width, Height; public NativeSize(int w, int h) { Width = w; Height = h; } }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BlendFunction { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref NativePoint pptDst, ref NativeSize psize,
            IntPtr hdcSrc, ref NativePoint pprSrc, int crKey, ref BlendFunction pblend, int dwFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr hDC);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr handle, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    }
}
