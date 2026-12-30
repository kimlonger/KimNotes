using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using KimNotes.utils;

namespace KimNotes
{
    public partial class TodoListForm
    {
        private static bool Matches(TodoItem item, string term)
            => string.IsNullOrEmpty(term) || (item.Text ?? "").IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0
                || (item.FromNoteTitle ?? "").IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0;

        private static bool InToday(TodoItem item, DateTime today)
            => item.Done ? item.DoneAt?.Date == today : item.Due?.Date <= today;

        private void SetTab(bool today)
        {
            if (todayOnly == today) return;
            todayOnly = today;
            InitConfig.SetConfigValue(InitConfig.TodoViewTabKey, today ? "today" : "all");
            scrollOffset = 0;
            Render();
        }

        private sealed class ViewTab : Button
        {
            private readonly TodoListForm owner;
            private readonly bool today;
            private int count;

            internal ViewTab(TodoListForm owner, string caption, bool today)
            {
                this.owner = owner;
                this.today = today;
                Text = caption;
                DoubleBuffered = true;
                SetStyle(ControlStyles.ResizeRedraw, true);
                Cursor = Cursors.Hand;
                FlatStyle = FlatStyle.Flat;
                FlatAppearance.BorderSize = 0;
                AccessibleRole = AccessibleRole.PageTab;
                Click += (s, e) => owner.SetTab(today);
            }

            internal void UpdateCount(int value)
            {
                count = value;
                AccessibleName = Text + (count > 0 ? " " + count : "") + (today == owner.todayOnly ? "，已选择" : "");
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                var p = owner.dp;
                bool selected = owner.todayOnly == today;
                var font = selected ? owner.fHdr : owner.fEmpty;
                var flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
                    TextFormatFlags.NoPrefix | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;

                g.Clear(p.Surface);
                g.SmoothingMode = SmoothingMode.AntiAlias;

                using (var sep = new Pen(p.Line))
                    g.DrawLine(sep, 0, Height - 1, Width, Height - 1);

                int textWidth = TextRenderer.MeasureText(Text, font, Size.Empty, flags).Width;
                if (count <= 0)
                {
                    int xOnly = (Width - textWidth) / 2;
                    TextRenderer.DrawText(g, Text, font, new Rectangle(xOnly, 0, textWidth, Height), selected ? p.Accent : p.SettingsMuted, flags);
                    if (selected)
                    {
                        int bar = owner.Dpi(2);
                        using (var b = new SolidBrush(p.Accent))
                            g.FillRectangle(b, xOnly, Height - bar, textWidth, bar);
                    }
                }
                else
                {
                    string value = count.ToString();
                    int badgeH = Math.Min(Height - 4, owner.fCnt.Height + owner.Dpi(3));
                    int badgeW = Math.Max(badgeH, TextRenderer.MeasureText(value, owner.fCnt, Size.Empty, flags).Width + owner.Dpi(8));
                    int totalWidth = textWidth + owner.Dpi(5) + badgeW;
                    int x = (Width - totalWidth) / 2;
                    var badge = new Rectangle(x + totalWidth - badgeW, (Height - badgeH) / 2, badgeW, badgeH);
                    using (var path = Rounded(badge, badgeH / 2))
                    using (var b = new SolidBrush(selected ? p.Accent : p.Tint))
                        g.FillPath(b, path);
                    TextRenderer.DrawText(g, Text, font, new Rectangle(x, 0, textWidth, Height), selected ? p.Accent : p.SettingsMuted, flags);
                    TextRenderer.DrawText(g, value, owner.fCnt, badge, selected ? p.PrimaryInk : p.SettingsMuted, flags);
                    if (selected)
                    {
                        int bar = owner.Dpi(2);
                        using (var b = new SolidBrush(p.Accent))
                            g.FillRectangle(b, x, Height - bar, totalWidth, bar);
                    }
                }

                if (Focused && ShowFocusCues)
                    ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -2, -2));
            }
        }

        private sealed class GroupHeader : Button
        {
            private readonly TodoListForm owner;
            private readonly Color ink;
            private readonly string actionLabel;
            private readonly Action action;

            internal GroupHeader(TodoListForm owner, string title, Color color, string label, Action invoke)
            {
                this.owner = owner;
                ink = color;
                actionLabel = label;
                action = invoke;
                Text = title;
                AccessibleName = (title + " " + label).Trim();
                DoubleBuffered = true;
                SetStyle(ControlStyles.Selectable, invoke != null);
                SetStyle(ControlStyles.ResizeRedraw, true);
                FlatStyle = FlatStyle.Flat;
                FlatAppearance.BorderSize = 0;
                TabStop = invoke != null;
                Cursor = Cursors.Default;
                AccessibleRole = invoke != null ? AccessibleRole.PushButton : AccessibleRole.StaticText;
                Height = owner.fHdr.Height + owner.Dpi(7);
                MouseWheel += owner.GlobalMouseWheel;
            }

            private int ActionWidth => action == null ? 0 : TextRenderer.MeasureText(actionLabel, owner.fChip).Width + owner.Dpi(5);
            private bool InAction(Point p) => action != null && ClientRectangle.Contains(p) && p.X >= Width - ActionWidth;

            protected override void OnMouseMove(MouseEventArgs e)
            {
                Cursor = InAction(e.Location) ? Cursors.Hand : Cursors.Default;
                base.OnMouseMove(e);
            }

            private bool mousePress;
            private bool actionPress;
            protected override void OnMouseDown(MouseEventArgs e)
            {
                mousePress = true;
                actionPress = InAction(e.Location);
                base.OnMouseDown(e);
            }
            protected override void OnMouseUp(MouseEventArgs e)
            {
                try { actionPress &= InAction(e.Location); base.OnMouseUp(e); }
                finally { mousePress = actionPress = false; }
            }
            protected override void OnClick(EventArgs e)
            {
                if (mousePress && !actionPress) return;
                action?.Invoke();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(owner.dp.Surface);
                var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
                int labelWidth = 0;
                if (action != null)
                {
                    labelWidth = ActionWidth;
                    TextRenderer.DrawText(g, actionLabel, owner.fChip, ClientRectangle, owner.accent, flags | TextFormatFlags.Right);
                    if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -2, -2));
                }
                TextRenderer.DrawText(g, Text, owner.fHdr, new Rectangle(0, 0, Width - labelWidth, Height), ink,
                    flags | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            }
        }

        private sealed class Rescheduled
        {
            internal TodoItem Item;
            internal DateTime Before;
            internal DateTime After;
        }
        private readonly List<Rescheduled> moved = new List<Rescheduled>();

        private void MoveToToday(List<TodoItem> overdue)
        {
            var now = DateTime.Now;
            var latest = now.Date.AddDays(1).AddMinutes(-1);
            if (now >= latest) return;
            var due = now.Date.AddMinutes(Math.Min(1439, Math.Ceiling((now.TimeOfDay.TotalMinutes + 60) / 5) * 5));
            moved.Clear();
            foreach (var item in overdue.Where(t => t.IsOverdue && t.DeletedAt == null))
            {
                if (item.Repeat == RepeatRule.Weekdays && (now.DayOfWeek == DayOfWeek.Saturday || now.DayOfWeek == DayOfWeek.Sunday)) continue;
                moved.Add(new Rescheduled { Item = item, Before = item.Due.Value, After = due });
            }
            if (moved.Count == 0) return;
            TodoStore.Reschedule(moved.ToDictionary(m => m.Item, m => m.After));
            ShowUndoToast($"已将 {moved.Count} 条移至今日 {due:HH:mm}", UndoMove);
        }

        private void UndoMove()
        {
            var changes = moved.Where(m => m.Item.Due == m.After).ToDictionary(m => m.Item, m => m.Before);
            moved.Clear();
            TodoStore.Reschedule(changes);
            OnStoreChanged();
        }

        private void Render()
        {
            if (content == null || content.IsDisposed || resourcesDisposed) return;
            statusTimer.Stop();
            content.SuspendLayout();
            try
            {
                foreach (var old in content.Controls.Cast<Control>().ToArray()) old.Dispose();
                rows.Clear();
                fixedRows.Clear();
                realized.Clear();
                cards.Clear();
                var now = DateTime.Now;
                var active = TodoStore.Active();
                allTab.UpdateCount(active.Count);
                todayTab.UpdateCount(active.Count(t => InToday(t, now.Date)));
                var upcoming = active.Where(t => t.Due > now).OrderBy(t => t.Due.Value).FirstOrDefault();
                DateTime refreshAt = now.Date.AddDays(1);
                if (upcoming?.Due < refreshAt) refreshAt = upcoming.Due.Value;

                var matching = active.Where(t => Matches(t, keyword) && (!todayOnly || InToday(t, now.Date))).ToList();
                var overdue = matching.Where(t => t.Due <= now).ToList();
                bool weekend = now.DayOfWeek == DayOfWeek.Saturday || now.DayOfWeek == DayOfWeek.Sunday;
                bool move = now.TimeOfDay.TotalMinutes < 1439 && overdue.Any(t => !weekend || t.Repeat != RepeatRule.Weekdays);
                AddGroup("已逾期", overdue, dp.Danger, move ? "移至今日" : null, move ? (Action)(() => MoveToToday(overdue)) : null);
                AddGroup("今天", matching.Where(t => t.Due > now && t.Due?.Date == now.Date).ToList(), dp.Accent);
                if (!todayOnly)
                {
                    AddGroup("即将到来", matching.Where(t => t.Due?.Date > now.Date).ToList(), dp.SettingsMuted);
                    AddGroup("待安排", matching.Where(t => !t.Due.HasValue).ToList(), dp.SettingsMuted);
                }

                bool expanded = completedExpanded || keyword.Length != 0;
                var completed = TodoStore.All.Where(t => t.Done && Matches(t, keyword) && (!todayOnly || InToday(t, now.Date))).ToList();
                if (matching.Count == 0 && (keyword.Length == 0 || completed.Count == 0))
                    Fixed(new EmptyBox(this, keyword.Length != 0 ? "没有匹配的待办" : todayOnly ? "今天已全部清零" : "暂无进行中的待办"));

                if (completed.Count > 0)
                {
                    var title = (todayOnly ? "今日完成 " : "已完成 ") + completed.Count;
                    if (keyword.Length != 0) Header(title, dp.SettingsMuted);
                    else Header(title, dp.SettingsMuted, expanded ? "收起  ︿" : "展开  ﹀", () =>
                    {
                        completedExpanded = !completedExpanded;
                        OnStoreChanged();
                    });
                    if (expanded)
                    {
                        var sortedCompleted = completed.OrderByDescending(t => t.DoneAt ?? t.Created).ToList();
                        AddGroupedRows(sortedCompleted);
                    }
                }

                layoutWidth = -1;
                Relayout();
                statusTimer.Interval = (int)Math.Max(100, (refreshAt - DateTime.Now).TotalMilliseconds + 10);
                statusTimer.Start();
            }
            finally { content.ResumeLayout(false); }
        }

        private void Fixed(Control control)
        {
            var row = new Row { Widget = control, Slot = CardSlot.Single };
            fixedRows.Add(row);
            rows.Add(row);
            content.Controls.Add(control);
        }

        private void Header(string title, Color ink, string label = null, Action action = null)
            => Fixed(new GroupHeader(this, title, ink, label, action));

        private void AddGroup(string title, List<TodoItem> group, Color ink, string label = null, Action action = null)
        {
            if (group.Count == 0) return;
            Header(title + " " + group.Count, ink, label, action);
            AddGroupedRows(group);
        }

        private void AddGroupedRows(List<TodoItem> group)
        {
            int count = group.Count;
            for (int i = 0; i < count; i++)
            {
                CardSlot slot = count == 1 ? CardSlot.Single
                    : i == 0 ? CardSlot.First
                    : i == count - 1 ? CardSlot.Last
                    : CardSlot.Middle;
                rows.Add(new Row { Item = group[i], Slot = slot });
            }
        }
    }
}
