using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using KimNotes.utils;

namespace KimNotes
{
    /// <summary>
    /// 统一窗体 chrome：无边框圆角卡片 + 标题条（小羊图标+标题+操作按钮）+ 1px 描边 + 边缘拉伸命中。
    /// </summary>
    public static class FormChrome
    {
        internal const int HeaderHeight = 32;
        internal const int NoteHeaderHeight = 31;
        internal const int SettingsHeaderHeight = 36;
        internal const int NoteHeaderButtonSize = 26;
        internal const int NoteHeaderLogoSize = 18;
        private const int WindowCornerPreference = 33;
        private const int RoundedCornerPreference = 2;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        private static bool TryEnableSmoothCorners(Form form)
        {
            if (Environment.OSVersion.Version.Build < 22000 || SystemInformation.TerminalServerSession) return false;
            int preference = RoundedCornerPreference;
            return DwmSetWindowAttribute(form.Handle, WindowCornerPreference, ref preference, sizeof(int)) == 0;
        }

        internal static void ApplyWindowCorners(Form form, int logicalRadius = 8, float? fixedScale = null)
        {
            Size previousSize = Size.Empty;
            int previousRadius = 0;
            bool smoothCorners = false;

            void UpdateRegion()
            {
                if (smoothCorners || !form.IsHandleCreated || form.IsDisposed || form.Disposing) return;
                Size size = form.Size;
                int limit = Math.Min(size.Width, size.Height) / 2;
                if (limit == 0) return;

                float scale = fixedScale ?? form.DeviceDpi / 96f;
                int radius = Math.Min(limit, Math.Max(1, (int)Math.Round(logicalRadius * scale)));
                if (previousSize == size && previousRadius == radius) return;

                previousSize = size;
                previousRadius = radius;
                using (var outline = ToolIconButton.RoundedPath(new Rectangle(Point.Empty, size), radius))
                {
                    var previous = form.Region;
                    form.Region = new Region(outline);
                    previous?.Dispose();
                }
            }

            void ApplyForHandle()
            {
                previousSize = Size.Empty;
                smoothCorners = TryEnableSmoothCorners(form);
                if (smoothCorners && form.Region is Region previous)
                {
                    form.Region = null;
                    previous.Dispose();
                }
                UpdateRegion();
            }

            form.HandleCreated += (s, e) => ApplyForHandle();
            form.SizeChanged += (s, e) => UpdateRegion();
            form.DpiChanged += (s, e) => UpdateRegion();
            if (form.IsHandleCreated) ApplyForHandle();
        }

        private static Icon _appIcon;
        public static Icon AppIcon =>
            _appIcon ?? (_appIcon = Icon.ExtractAssociatedIcon(typeof(FormChrome).Assembly.Location));

        internal static Bitmap CreateIconImage(Icon icon)
        {
            if (icon == null) return null;
            using (var decoded = Icon.FromHandle(icon.Handle))
                return decoded.ToBitmap();
        }

        public static CreateParams WithShadow(CreateParams cp)
        {
            cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW
            return cp;
        }

        internal static Panel ApplyStandardHeader(Form form, string title, NoteTheme theme,
            ToolIconButton extraButton = null, ToolIconButton primaryButton = null,
            bool showIcon = true, int logicalHeight = HeaderHeight, bool drawBottomRule = false)
        {
            float scale = UiDpi.Factor;
            var padding = form.Padding;
            form.Padding = new Padding(padding.Left, 0, padding.Right, padding.Bottom);
            var chrome = ApplyCore(form, title, false, null, theme, extraButton, showIcon, scale,
                primaryButton, logicalHeight, drawBottomRule);
            ApplyHeaderTheme(chrome, theme);
            return chrome;
        }

        internal static void ApplyHeaderTheme(Panel chrome, NoteTheme theme)
        {
            if (chrome == null || chrome.IsDisposed) return;
            var resolved = NoteTheme.Resolve(theme?.Id ?? NoteTheme.Current().Id);
            var palette = DesktopPalette.For(resolved);
            chrome.BackColor = palette.Chrome;
            if (chrome.Tag is HeaderState state)
            {
                state.Theme = resolved;
                state.Palette = palette;
                if (state.Title != null) state.Title.ForeColor = palette.ChromeText;
                if (state.IconBox != null && !state.IconBox.IsDisposed)
                {
                    var prev = state.IconBox.Image;
                    state.IconBox.Image = TitleLogo.CreateUnowned(resolved, Math.Max(16, state.IconBox.Width));
                    prev?.Dispose();
                }
            }
            else if (chrome.Tag is Label title)
            {
                title.ForeColor = palette.ChromeText;
            }
            foreach (Control control in chrome.Controls)
            {
                if (!(control is ToolIconButton button)) continue;
                button.Theme = resolved;
                button.Invalidate();
            }
            chrome.Invalidate();
        }

        internal static void DrawWindowEdge(Graphics g, Size size, NoteTheme theme, bool useNoteEdge = false)
        {
            if (size.Width < 4 || size.Height < 4) return;
            var palette = DesktopPalette.For(theme);
            Color edge = useNoteEdge ? palette.NoteEdge : palette.WindowEdge;
            using (var pen = new Pen(edge))
                g.DrawRectangle(pen, 0, 0, size.Width - 1, size.Height - 1);
        }

        public static Panel Apply(Form f, string title, bool showGear, EventHandler onGear, Color chromeColor, Color chromeTextColor)
            => Apply(f, title, showGear, onGear, chromeColor, chromeTextColor, null);

        public static Panel Apply(Form f, string title, bool showGear, EventHandler onGear, Color chromeColor, Color chromeTextColor, ToolIconButton extraButton)
            => Apply(f, title, showGear, onGear, chromeColor, chromeTextColor, extraButton, true);

        public static Panel Apply(Form f, string title, bool showGear, EventHandler onGear, Color chromeColor, Color chromeTextColor, ToolIconButton extraButton, bool showIcon)
            => ApplyCore(f, title, showGear, onGear, NoteTheme.Current(), extraButton, showIcon, UiDpi.Factor, null, HeaderHeight, false, chromeColor, chromeTextColor);

        private sealed class HeaderState
        {
            internal Label Title;
            internal PictureBox IconBox;
            internal NoteTheme Theme;
            internal DesktopPalette Palette;
            internal bool DrawBottomRule;
        }

        private sealed class ChromeHeaderPanel : Panel
        {
            private readonly Form host;
            private readonly int resizeBorder;

            internal ChromeHeaderPanel(Form host, int resizeBorder)
            {
                this.host = host;
                this.resizeBorder = resizeBorder;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == 0x0084 && resizeBorder > 0 && host != null && host.WindowState == FormWindowState.Normal) // WM_NCHITTEST
                {
                    var pt = PointToClient(Cursor.Position);
                    if (pt.Y <= resizeBorder || pt.X <= resizeBorder || pt.X >= Width - resizeBorder)
                    {
                        m.Result = (IntPtr)(-1); // HTTRANSPARENT so owner form handles resize edges
                        return;
                    }
                }
                base.WndProc(ref m);
            }
        }

        private static Panel ApplyCore(Form f, string title, bool showGear, EventHandler onGear, NoteTheme theme,
            ToolIconButton extraButton, bool showIcon, float scale, ToolIconButton primaryButton,
            int logicalHeight, bool drawBottomRule, Color? overrideChrome = null, Color? overrideText = null)
        {
            f.FormBorderStyle = FormBorderStyle.None;
            var resolved = NoteTheme.Resolve(theme?.Id ?? NoteTheme.Current().Id);
            var palette = DesktopPalette.For(resolved);
            Color chromeColor = overrideChrome ?? palette.Chrome;
            Color chromeTextColor = overrideText ?? palette.ChromeText;

            int headerHeight = (int)Math.Round(logicalHeight * scale);
            int iconSize = (int)Math.Round(NoteHeaderLogoSize * scale);
            int buttonSize = (int)Math.Round(NoteHeaderButtonSize * scale);
            int resizeRing = Math.Max(4, (int)Math.Round(CompactLayout.NoteFramePadding * scale));

            var chrome = new ChromeHeaderPanel(f, resizeRing)
            {
                Dock = DockStyle.Top,
                Height = headerHeight,
                BackColor = chromeColor
            };

            PictureBox icon = null;
            if (showIcon)
            {
                icon = new PictureBox { Size = new Size(iconSize, iconSize), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Transparent };
                var logoBmp = TitleLogo.CreateUnowned(resolved, Math.Max(16, iconSize));
                icon.Image = logoBmp;
                icon.Disposed += (s, e) =>
                {
                    if (icon.Image is Image img)
                    {
                        icon.Image = null;
                        img.Dispose();
                    }
                };
            }

            var lbl = new Label
            {
                Text = title,
                AutoSize = true,
                ForeColor = chromeTextColor,
                BackColor = Color.Transparent,
                Font = new Font("Microsoft YaHei UI", 9.5f)
            };
            var labelFont = lbl.Font;
            lbl.Disposed += (s, e) => labelFont.Dispose();

            var state = new HeaderState
            {
                Title = lbl,
                IconBox = icon,
                Theme = resolved,
                Palette = palette,
                DrawBottomRule = drawBottomRule
            };
            chrome.Tag = state;

            chrome.Paint += (s, e) =>
            {
                if (state.DrawBottomRule)
                {
                    using (var pen = new Pen(state.Palette?.Line ?? NoteTheme.Mix(chrome.BackColor, chrome.BackColor.GetBrightness() < .45f ? Color.White : Color.Black, .09f)))
                        e.Graphics.DrawLine(pen, 0, chrome.Height - 1, chrome.Width, chrome.Height - 1);
                }
                if (state.Palette != null)
                {
                    using (var edge = new Pen(state.Palette.WindowEdge))
                    {
                        e.Graphics.DrawLine(edge, 0, 0, chrome.Width - 1, 0);
                        e.Graphics.DrawLine(edge, 0, 0, 0, chrome.Height - 1);
                        e.Graphics.DrawLine(edge, chrome.Width - 1, 0, chrome.Width - 1, chrome.Height - 1);
                    }
                }
            };

            MouseEventHandler drag = (s, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    Win32ApiHelper.ReleaseCapture();
                    Win32ApiHelper.SendMessage(f.Handle, Win32ApiHelper.WM_NCLBUTTONDOWN, Win32ApiHelper.HT_CAPTION, 0);
                }
            };
            chrome.MouseDown += drag;
            lbl.MouseDown += drag;
            if (icon != null) icon.MouseDown += drag;

            var close = new ToolIconButton { IconId = "close", Size = new Size(buttonSize, buttonSize), Theme = resolved };
            close.Click += (s, e) => f.Close();

            ToolIconButton gear = primaryButton;
            if (gear != null)
            {
                gear.Size = close.Size;
                gear.Theme = resolved;
            }
            if (showGear)
            {
                gear = new ToolIconButton { IconId = "gear", Size = new Size(buttonSize, buttonSize), Theme = resolved };
                if (onGear != null) gear.Click += onGear;
            }

            if (icon != null) chrome.Controls.Add(icon);
            chrome.Controls.Add(lbl);
            if (extraButton != null)
            {
                extraButton.Size = close.Size;
                extraButton.Theme = resolved;
                chrome.Controls.Add(extraButton);
            }
            if (gear != null) chrome.Controls.Add(gear);
            chrome.Controls.Add(close);

            Action layout = () =>
            {
                int left = (int)Math.Round((showIcon ? 10 : 12) * scale);
                int right = (int)Math.Round(6 * scale);
                Layout(chrome, icon, lbl, extraButton, gear, close, left, right, (int)Math.Round(7 * scale), 0);
            };
            chrome.Resize += (s, e) => layout();
            f.Controls.Add(chrome);
            layout();

            return chrome;
        }

        private static void Layout(Panel chrome, PictureBox icon, Label lbl, ToolIconButton extra, ToolIconButton gear,
            ToolIconButton close, int left, int right, int labelGap, int buttonGap)
        {
            int cy = (chrome.Height - close.Height) / 2;
            close.Location = new Point(chrome.Width - right - close.Width, cy);
            int x = close.Left - buttonGap;
            if (gear != null)
            {
                gear.Location = new Point(x - gear.Width, cy);
                x = gear.Left - buttonGap;
            }
            if (extra != null)
            {
                extra.Location = new Point(x - extra.Width, cy);
            }
            if (icon != null)
            {
                icon.Location = new Point(left, (chrome.Height - icon.Height) / 2);
                lbl.Location = new Point(icon.Right + labelGap, (chrome.Height - lbl.Height) / 2);
            }
            else
            {
                lbl.Location = new Point(left, (chrome.Height - lbl.Height) / 2);
            }
        }

        public static int HitTest(Form f, Point clientPt, int border)
        {
            bool l = clientPt.X <= border, r = clientPt.X >= f.ClientSize.Width - border;
            bool t = clientPt.Y <= border, b = clientPt.Y >= f.ClientSize.Height - border;
            if (l && t) return 13;
            if (r && t) return 14;
            if (l && b) return 16;
            if (r && b) return 17;
            if (l) return 10;
            if (r) return 11;
            if (t) return 12;
            if (b) return 15;
            return 0;
        }
    }
}
