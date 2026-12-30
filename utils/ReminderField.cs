using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace KimNotes.utils
{
    /// <summary>
    /// 对应 WPF 日期/时间输入栏与自定义 7x6 日历弹窗 + 双列快捷时间弹窗。
    /// </summary>
    internal sealed class ReminderField : UserControl
    {
        private readonly bool dateMode;
        private readonly TextBox input;
        private readonly ToolIconButton picker;
        private readonly NoteTheme theme;
        private readonly DesktopPalette palette;
        private readonly Font inputFont;
        private readonly Font smallFont;
        private ToolStripDropDown popup;
        private readonly System.Collections.Generic.List<ToolStripDropDown> menus = new System.Collections.Generic.List<ToolStripDropDown>();
        private bool releasing;
        private DateTime value;
        private bool syncing, invalid;

        public event EventHandler ValueChanged;
        private float S => IsHandleCreated ? DeviceDpi / 96f : UiDpi.Factor;

        public ReminderField(bool dateMode, NoteTheme theme)
        {
            this.dateMode = dateMode;
            this.theme = NoteTheme.Resolve((theme ?? NoteTheme.Current()).Id);
            palette = DesktopPalette.For(this.theme);
            value = DateTime.Now;
            BackColor = palette.Field;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);

            inputFont = new Font("Microsoft YaHei UI", 9f);
            smallFont = new Font("Microsoft YaHei UI", 8.2f);
            input = new TextBox
            {
                BorderStyle = BorderStyle.None,
                BackColor = palette.TodoSubField,
                ForeColor = palette.Ink,
                Font = inputFont,
                AccessibleName = dateMode ? "提醒日期，格式为年-月-日" : "提醒时间，24小时制",
                TabStop = true
            };
            picker = new ToolIconButton
            {
                IconId = dateMode ? "calendar" : "clock",
                Theme = this.theme,
                BackColor = palette.TodoSubField,
                AccessibleName = dateMode ? "打开日历" : "选择时间"
            };
            picker.Click += (s, e) => OpenPicker();

            input.TextChanged += (s, e) =>
            {
                if (!syncing && TryRead(out var parsed)) Accept(parsed);
            };
            input.GotFocus += (s, e) => Invalidate();
            input.LostFocus += (s, e) => { Commit(); Invalidate(); };
            input.KeyDown += InputKeyDown;

            Controls.Add(input);
            Controls.Add(picker);
            Resize += (s, e) => LayoutInput();
            EnabledChanged += (s, e) => Invalidate();
            Height = 32;
            SyncText();
        }

        public DateTime Value
        {
            get => value;
            set
            {
                if (this.value == value) return;
                this.value = value;
                SyncText();
            }
        }

        public void SyncText()
        {
            syncing = true;
            try
            {
                input.Text = value.ToString(dateMode ? "yyyy-MM-dd" : "HH:mm", CultureInfo.InvariantCulture);
                invalid = false;
            }
            finally { syncing = false; }
            Invalidate();
        }

        private bool TryRead(out DateTime parsed)
        {
            string raw = (input.Text ?? "").Trim();
            if (dateMode)
                return TryParseFlexibleDate(raw, out parsed);
            return TryParseFlexibleTime(raw, value.Date, out parsed);
        }

        internal static bool TryParseFlexibleDate(string raw, out DateTime parsed)
        {
            parsed = default;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            raw = raw.Trim().Replace('/', '-');
            string[] formats = { "yyyy-MM-dd", "yyyy-M-d", "yyyyMMdd" };
            if (!DateTime.TryParseExact(raw, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
                return false;
            return parsed >= DateTimePicker.MinimumDateTime && parsed <= DateTimePicker.MaximumDateTime;
        }

        internal static bool TryParseFlexibleTime(string raw, DateTime baseDate, out DateTime parsed)
        {
            parsed = default;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string clean = raw.Trim().Replace('：', ':');
            int hour, minute;
            if (clean.Contains(":"))
            {
                string[] parts = clean.Split(':');
                if (parts.Length != 2) return false;
                if (!int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out hour)) return false;
                if (!int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out minute)) return false;
            }
            else
            {
                foreach (char ch in clean) if (!char.IsDigit(ch)) return false;
                if (clean.Length == 1 || clean.Length == 2)
                {
                    hour = int.Parse(clean, CultureInfo.InvariantCulture);
                    minute = 0;
                }
                else if (clean.Length == 3)
                {
                    hour = clean[0] - '0';
                    minute = int.Parse(clean.Substring(1), CultureInfo.InvariantCulture);
                }
                else if (clean.Length == 4)
                {
                    hour = int.Parse(clean.Substring(0, 2), CultureInfo.InvariantCulture);
                    minute = int.Parse(clean.Substring(2, 2), CultureInfo.InvariantCulture);
                }
                else
                {
                    return false;
                }
            }
            if (hour < 0 || hour > 23 || minute < 0 || minute > 59) return false;
            parsed = baseDate.Date.AddHours(hour).AddMinutes(minute);
            return true;
        }

        public bool Commit()
        {
            if (!Enabled) return true;
            if (!TryRead(out var parsed)) { invalid = true; Invalidate(); return false; }
            Accept(parsed);
            SyncText();
            return true;
        }

        private void Accept(DateTime parsed)
        {
            bool changed = dateMode ? parsed.Date != value.Date : parsed.TimeOfDay != value.TimeOfDay;
            value = parsed;
            invalid = false;
            Invalidate();
            if (changed) ValueChanged?.Invoke(this, EventArgs.Empty);
        }

        private void InputKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.F4 || (e.Alt && e.KeyCode == Keys.Down))
            {
                e.SuppressKeyPress = true;
                OpenPicker();
                return;
            }
            if (e.KeyCode == Keys.Enter && !e.Control)
            {
                Commit();
                return;
            }
            if (e.KeyCode != Keys.Up && e.KeyCode != Keys.Down) return;
            int direction = e.KeyCode == Keys.Up ? 1 : -1;
            int start = input.SelectionStart;
            try
            {
                DateTime next = dateMode
                    ? (start < 4 ? value.AddYears(direction) : start < 7 ? value.AddMonths(direction) : value.AddDays(direction))
                    : (start < 3 ? value.AddHours(direction) : value.AddMinutes(direction));
                if (dateMode && (next < DateTimePicker.MinimumDateTime || next > DateTimePicker.MaximumDateTime)) return;
                Accept(next);
                SyncText();
                input.Select(dateMode ? (start < 4 ? 0 : start < 7 ? 5 : 8) : (start < 3 ? 0 : 3), dateMode && start < 4 ? 4 : 2);
            }
            catch (ArgumentOutOfRangeException) { }
            finally { e.SuppressKeyPress = true; }
        }

        private void LayoutInput()
        {
            int buttonSize = (int)Math.Round(22 * S);
            int inset = (int)Math.Round(8 * S);
            picker.IconSize = 15;
            picker.IconScaleOverride = S;
            picker.Bounds = new Rectangle(Width - buttonSize - (int)Math.Round(4 * S), (Height - buttonSize) / 2, buttonSize, buttonSize);
            input.SetBounds(inset, Math.Max(0, (Height - input.PreferredHeight) / 2), Math.Max(30, picker.Left - inset - (int)Math.Round(3 * S)), input.PreferredHeight);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var background = Enabled ? palette.TodoSubField : palette.Surface;
            input.BackColor = picker.BackColor = background;
            input.ForeColor = Enabled ? palette.Ink : palette.SettingsMuted;
            using (var path = TodoListForm.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), Math.Max(5, (int)Math.Round(7 * S))))
            {
                using (var brush = new SolidBrush(background)) e.Graphics.FillPath(brush, path);
                Color edge = invalid ? palette.Danger : ContainsFocus ? palette.Accent : palette.Line;
                using (var pen = new Pen(edge)) e.Graphics.DrawPath(pen, path);
            }
        }

        internal void OpenPicker()
        {
            if (!Enabled) return;
            if (popup != null) { popup.Close(); return; }

            var menu = new ToolStripDropDown
            {
                Padding = Padding.Empty,
                Margin = Padding.Empty,
                BackColor = palette.Surface,
                DropShadowEnabled = false,
                AutoClose = true
            };
            menus.Add(menu);
            popup = menu;

            Control content = dateMode
                ? (Control)new CustomCalendarControl(this, value.Date, pickedDate =>
                {
                    Accept(pickedDate.Date);
                    SyncText();
                    menu.Close();
                })
                : new CustomTimeControl(this, value.Hour, value.Minute, (h, m, closeNow) =>
                {
                    Accept(value.Date.AddHours(h).AddMinutes(m));
                    SyncText();
                    if (closeNow) menu.Close();
                });

            var host = new ToolStripControlHost(content)
            {
                AutoSize = false,
                Size = content.Size,
                Margin = Padding.Empty,
                Padding = Padding.Empty
            };
            menu.AutoSize = false;
            menu.Items.Add(host);
            menu.ClientSize = content.Size;

            menu.Opened += (s, e) =>
            {
                if (!menu.IsHandleCreated || menu.Width < 8 || menu.Height < 8) return;
                using (var p = ToolIconButton.RoundedPath(new Rectangle(Point.Empty, menu.Size), (int)Math.Round(8 * S)))
                {
                    var old = menu.Region;
                    menu.Region = new Region(p);
                    old?.Dispose();
                }
            };
            menu.Closed += (s, e) =>
            {
                if (popup == menu) popup = null;
                if (!releasing && IsHandleCreated)
                    BeginInvoke((Action)(() => { menus.Remove(menu); menu.Dispose(); }));
            };

            Point showPos = new Point(0, Height + (int)Math.Round(4 * S));
            menu.Show(this, showPos);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                releasing = true;
                foreach (var menu in menus.ToArray()) menu.Dispose();
                menus.Clear();
                popup = null;
            }
            base.Dispose(disposing);
            if (disposing)
            {
                inputFont.Dispose();
                smallFont.Dispose();
            }
        }

        private sealed class CustomCalendarControl : Control
        {
            private static readonly string[] WeekHeaders = { "一", "二", "三", "四", "五", "六", "日" };
            private readonly ReminderField field;
            private DateTime viewMonth;
            private DateTime selectedDate;
            private readonly Action<DateTime> onPick;
            private int hoveredCell = -1;
            private bool hoverPrev, hoverNext, hoverToday;

            internal CustomCalendarControl(ReminderField field, DateTime initial, Action<DateTime> onPick)
            {
                this.field = field;
                selectedDate = initial.Date;
                viewMonth = new DateTime(initial.Year, initial.Month, 1);
                this.onPick = onPick;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                    ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                DoubleBuffered = true;
                Size = new Size(Px(236), Px(250));
            }

            private int Px(int v) => (int)Math.Round(v * field.S);
            private Rectangle PrevRect => new Rectangle(Px(10), Px(9), Px(26), Px(24));
            private Rectangle NextRect => new Rectangle(Width - Px(36), Px(9), Px(26), Px(24));
            private Rectangle TodayRect => new Rectangle((Width - Px(74)) / 2, Height - Px(31), Px(74), Px(23));

            private DateTime FirstGridDay()
            {
                int offset = ((int)viewMonth.DayOfWeek + 6) % 7; // Mon=0..Sun=6
                return viewMonth.AddDays(-offset);
            }

            private Rectangle CellRect(int index)
            {
                int col = index % 7;
                int row = index / 7;
                int padX = Px(10);
                int gridTop = Px(62);
                int cellW = (Width - padX * 2) / 7;
                int cellH = Px(25);
                return new Rectangle(padX + col * cellW, gridTop + row * cellH, cellW, cellH);
            }

            private int HitCell(Point pt)
            {
                for (int i = 0; i < 42; i++)
                    if (CellRect(i).Contains(pt)) return i;
                return -1;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                int cell = HitCell(e.Location);
                bool prev = PrevRect.Contains(e.Location);
                bool next = NextRect.Contains(e.Location);
                bool today = TodayRect.Contains(e.Location);
                Cursor = cell >= 0 || prev || next || today ? Cursors.Hand : Cursors.Default;
                if (cell != hoveredCell || prev != hoverPrev || next != hoverNext || today != hoverToday)
                {
                    hoveredCell = cell; hoverPrev = prev; hoverNext = next; hoverToday = today;
                    Invalidate();
                }
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                hoveredCell = -1; hoverPrev = hoverNext = hoverToday = false;
                Invalidate();
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left) return;
                if (PrevRect.Contains(e.Location))
                {
                    viewMonth = viewMonth.AddMonths(-1);
                    Invalidate();
                    return;
                }
                if (NextRect.Contains(e.Location))
                {
                    viewMonth = viewMonth.AddMonths(1);
                    Invalidate();
                    return;
                }
                if (TodayRect.Contains(e.Location))
                {
                    onPick?.Invoke(DateTime.Today);
                    return;
                }
                int idx = HitCell(e.Location);
                if (idx >= 0) onPick?.Invoke(FirstGridDay().AddDays(idx));
            }

            protected override void OnMouseWheel(MouseEventArgs e)
            {
                if (e.Delta != 0)
                {
                    viewMonth = viewMonth.AddMonths(e.Delta > 0 ? -1 : 1);
                    Invalidate();
                }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                var p = field.palette;
                g.Clear(p.Surface);
                g.SmoothingMode = SmoothingMode.AntiAlias;

                string monthTitle = viewMonth.ToString("yyyy年 M月", CultureInfo.InvariantCulture);
                TextRenderer.DrawText(g, monthTitle, field.inputFont, new Rectangle(Px(38), Px(9), Width - Px(76), Px(24)),
                    p.Ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

                DrawNavBtn(g, PrevRect, "<", hoverPrev, p);
                DrawNavBtn(g, NextRect, ">", hoverNext, p);

                int padX = Px(10);
                int cellW = (Width - padX * 2) / 7;
                for (int c = 0; c < 7; c++)
                {
                    var wr = new Rectangle(padX + c * cellW, Px(38), cellW, Px(20));
                    TextRenderer.DrawText(g, WeekHeaders[c], field.smallFont, wr, p.SettingsMuted,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                }

                DateTime start = FirstGridDay();
                DateTime today = DateTime.Today;
                int circleSize = Px(22);

                for (int i = 0; i < 42; i++)
                {
                    DateTime day = start.AddDays(i);
                    Rectangle cr = CellRect(i);
                    var pill = new Rectangle(cr.X + (cr.Width - circleSize) / 2, cr.Y + (cr.Height - circleSize) / 2, circleSize, circleSize);
                    bool inMonth = day.Month == viewMonth.Month;
                    bool isSel = day.Date == selectedDate.Date;
                    bool isToday = day.Date == today;
                    bool isHov = i == hoveredCell;

                    if (isSel)
                    {
                        using (var b = new SolidBrush(p.Accent)) g.FillEllipse(b, pill);
                    }
                    else if (isHov)
                    {
                        using (var b = new SolidBrush(DesktopPalette.Over(p.Surface, p.ToolHover))) g.FillEllipse(b, pill);
                    }
                    if (isToday && !isSel)
                    {
                        using (var pen = new Pen(p.Accent, 1f)) g.DrawEllipse(pen, pill);
                    }

                    Color fg = isSel ? p.PrimaryInk : isToday ? p.Accent : inMonth ? p.Ink : Color.FromArgb(130, p.SettingsMuted);
                    TextRenderer.DrawText(g, day.Day.ToString(CultureInfo.InvariantCulture), field.smallFont, pill, fg,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                }

                using (var sepPen = new Pen(p.Line)) g.DrawLine(sepPen, Px(10), Height - Px(37), Width - Px(10), Height - Px(37));
                using (var todayPath = ToolIconButton.RoundedPath(TodayRect, Px(6)))
                using (var fill = new SolidBrush(hoverToday ? p.Tint : p.Field))
                using (var border = new Pen(p.Line))
                {
                    g.FillPath(fill, todayPath);
                    g.DrawPath(border, todayPath);
                }
                TextRenderer.DrawText(g, "今天", field.smallFont, TodayRect, p.Accent,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

                using (var edge = ToolIconButton.RoundedPath(new Rectangle(0, 0, Width - 1, Height - 1), Px(8)))
                using (var edgePen = new Pen(p.WindowEdge))
                    g.DrawPath(edgePen, edge);
            }

            private void DrawNavBtn(Graphics g, Rectangle rect, string glyph, bool hover, DesktopPalette p)
            {
                if (hover)
                {
                    using (var path = ToolIconButton.RoundedPath(rect, Px(5)))
                    using (var b = new SolidBrush(DesktopPalette.Over(p.Surface, p.ToolHover)))
                        g.FillPath(b, path);
                }
                TextRenderer.DrawText(g, glyph, field.inputFont, rect, p.Icon,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }

        private sealed class CustomTimeControl : Control
        {
            private readonly ReminderField field;
            private int selHour, selMinute;
            private int hourScroll;
            private int hovHour = -1, hovMinute = -1;
            private readonly Action<int, int, bool> onPick;

            internal CustomTimeControl(ReminderField field, int hour, int minute, Action<int, int, bool> onPick)
            {
                this.field = field;
                selHour = Math.Max(0, Math.Min(23, hour));
                selMinute = Math.Max(0, Math.Min(55, (minute / 5) * 5));
                this.onPick = onPick;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                    ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                DoubleBuffered = true;
                Size = new Size(Px(112), Px(216));
                int itemH = RowH;
                hourScroll = Math.Max(0, Math.Min(24 * itemH - ListHeight, selHour * itemH - ListHeight / 2 + itemH / 2));
            }

            private int Px(int v) => (int)Math.Round(v * field.S);
            private int HeaderH => Px(24);
            private int ListHeight => Height - HeaderH - Px(4);
            private int RowH => Px(24);

            private (int HourIdx, int MinIdx) HitTest(Point pt)
            {
                if (pt.Y < HeaderH) return (-1, -1);
                int half = Width / 2;
                int yInList = pt.Y - HeaderH;
                if (pt.X < half)
                {
                    int idx = (yInList + hourScroll) / RowH;
                    return idx >= 0 && idx < 24 ? (idx, -1) : (-1, -1);
                }
                else
                {
                    int idx = yInList / Math.Max(1, ListHeight / 12);
                    return idx >= 0 && idx < 12 ? (-1, idx * 5) : (-1, -1);
                }
            }

            protected override void OnMouseWheel(MouseEventArgs e)
            {
                if (e.Delta == 0) return;
                int maxScroll = Math.Max(0, 24 * RowH - ListHeight);
                hourScroll = Math.Max(0, Math.Min(maxScroll, hourScroll - Math.Sign(e.Delta) * RowH * 2));
                Invalidate();
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                var (h, m) = HitTest(e.Location);
                Cursor = h >= 0 || m >= 0 ? Cursors.Hand : Cursors.Default;
                if (h != hovHour || m != hovMinute) { hovHour = h; hovMinute = m; Invalidate(); }
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                hovHour = hovMinute = -1;
                Invalidate();
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left) return;
                var (h, m) = HitTest(e.Location);
                if (h >= 0)
                {
                    selHour = h;
                    Invalidate();
                    onPick?.Invoke(selHour, selMinute, false);
                }
                else if (m >= 0)
                {
                    selMinute = m;
                    Invalidate();
                    onPick?.Invoke(selHour, selMinute, true);
                }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                var p = field.palette;
                g.Clear(p.Surface);
                g.SmoothingMode = SmoothingMode.AntiAlias;

                int half = Width / 2;
                TextRenderer.DrawText(g, "时", field.smallFont, new Rectangle(0, 0, half, HeaderH), p.SettingsMuted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, "分", field.smallFont, new Rectangle(half, 0, Width - half, HeaderH), p.SettingsMuted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

                using (var sep = new Pen(p.Line))
                {
                    g.DrawLine(sep, Px(4), HeaderH, Width - Px(4), HeaderH);
                    g.DrawLine(sep, half, Px(4), half, Height - Px(4));
                }

                var listRect = new Rectangle(0, HeaderH, half, ListHeight);
                var save = g.Save();
                g.SetClip(listRect);
                int itemH = RowH;
                for (int h = 0; h < 24; h++)
                {
                    int y = HeaderH + h * itemH - hourScroll;
                    if (y + itemH < HeaderH || y > Height) continue;
                    var row = new Rectangle(Px(5), y + Px(1), half - Px(10), itemH - Px(2));
                    bool isSel = h == selHour;
                    bool isHov = h == hovHour;
                    if (isSel || isHov)
                    {
                        using (var path = ToolIconButton.RoundedPath(row, Px(4)))
                        using (var fill = new SolidBrush(isSel ? p.Accent : DesktopPalette.Over(p.Surface, p.ToolHover)))
                            g.FillPath(fill, path);
                    }
                    TextRenderer.DrawText(g, h.ToString("00", CultureInfo.InvariantCulture), field.smallFont, row,
                        isSel ? p.PrimaryInk : p.Ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                }
                g.Restore(save);

                int minRowH = Math.Max(1, ListHeight / 12);
                for (int i = 0; i < 12; i++)
                {
                    int minute = i * 5;
                    var row = new Rectangle(half + Px(5), HeaderH + i * minRowH + Px(1), Width - half - Px(10), minRowH - Px(2));
                    bool isSel = minute == selMinute;
                    bool isHov = minute == hovMinute;
                    if (isSel || isHov)
                    {
                        using (var path = ToolIconButton.RoundedPath(row, Px(4)))
                        using (var fill = new SolidBrush(isSel ? p.Accent : DesktopPalette.Over(p.Surface, p.ToolHover)))
                            g.FillPath(fill, path);
                    }
                    TextRenderer.DrawText(g, minute.ToString("00", CultureInfo.InvariantCulture), field.smallFont, row,
                        isSel ? p.PrimaryInk : p.Ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                }

                using (var edge = ToolIconButton.RoundedPath(new Rectangle(0, 0, Width - 1, Height - 1), Px(8)))
                using (var edgePen = new Pen(p.WindowEdge))
                    g.DrawPath(edgePen, edge);
            }
        }
    }
}
