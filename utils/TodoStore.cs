using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace KimNotes.utils
{
    public enum RepeatRule { None, Daily, Weekdays, Weekly, Monthly }
    public enum TodoPriority { Normal = 0, Important = 1, Urgent = 2 }

    /// <summary>
    /// 一条待办。数据独立存放在 %AppData%\KimNotes-WinForms\todos.json，便签正文里不再写待办行。
    /// </summary>
    public class TodoItem
    {
        public int Id { get; set; }
        public string Text { get; set; }
        public DateTime? Due { get; set; }
        public bool Done { get; set; }
        public DateTime? DoneAt { get; set; }
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public DateTime? DeletedAt { get; set; }
        public string FromNote { get; set; }        // 来源便签文件名，null=手记
        public string FromNoteTitle { get; set; }   // 来源便签标题（首行），供列表显示
        public DateTime Created { get; set; }
        public RepeatRule Repeat { get; set; }
        public TodoPriority Priority { get; set; }
        public bool Pinned { get; set; }

        /// <summary>提醒时间已过但还没完成。</summary>
        public bool IsOverdue => !Done && Due.HasValue && Due.Value <= DateTime.Now;
    }

    internal sealed class TodoUndoToken
    {
        internal int ItemId;
        internal bool PrevDone;
        internal DateTime? PrevDoneAt;
        internal DateTime? PrevDue;
        internal bool WasFired;
        internal bool RepeatingAdvance;
        internal string Message;
    }

    /// <summary>
    /// 待办存储：内存单份 + JSON 落盘，任何改动都通过这里走，改完触发 Changed 让各界面刷新。
    /// </summary>
    internal static class TodoStore
    {
        private static string ActiveDir
        {
            get
            {
                string configured = InitConfig.GetConfigValue(InitConfig.TodosPathKey);
                return string.IsNullOrWhiteSpace(configured) ? Storage.Root : configured;
            }
        }

        private static string StorePath => Path.Combine(ActiveDir, "todos.json");
        private static string FiredPath => Path.Combine(ActiveDir, "reminders-fired.json");

        private static List<TodoItem> items;
        private static int nextId;
        private static bool itemsDirty, firedDirty;

        /// <summary>数据变化（增/改/删/完成）后触发，供便签角标与待办清单刷新。</summary>
        public static event Action Changed;

        public static List<TodoItem> All => VisibleItems().ToList();

        public static int ActiveCount => VisibleItems().Count(t => !t.Done);

        /// <summary>未完成：置顶优先，其次紧急/重要优先级，再按提醒时间早的在前（无提醒排后），最后按新加在前。</summary>
        public static List<TodoItem> Active()
        {
            return VisibleItems().Where(t => !t.Done)
                .OrderByDescending(t => t.Pinned)
                .ThenByDescending(t => (int)t.Priority)
                .ThenBy(t => t.Due.HasValue ? 0 : 1)
                .ThenBy(t => t.Due ?? DateTime.MaxValue)
                .ThenByDescending(t => t.Id)
                .ToList();
        }

        /// <summary>已完成：最近完成的在前。</summary>
        public static List<TodoItem> Done()
        {
            return VisibleItems().Where(t => t.Done)
                .OrderByDescending(t => t.DoneAt ?? t.Created)
                .ThenByDescending(t => t.Id)
                .ToList();
        }

        public static TodoItem Find(int id) => VisibleItems().FirstOrDefault(t => t.Id == id);

        public static TodoItem Add(string text, DateTime? due, string fromNote, string fromNoteTitle)
            => Add(text, due, fromNote, fromNoteTitle, TodoPriority.Normal);

        public static TodoItem Add(string text, DateTime? due, string fromNote, string fromNoteTitle, TodoPriority priority)
        {
            EnsureLoaded();
            var item = new TodoItem
            {
                Id = nextId++,
                Text = (text ?? "").Trim(),
                Due = due,
                Done = false,
                FromNote = string.IsNullOrEmpty(fromNote) ? null : fromNote,
                FromNoteTitle = string.IsNullOrEmpty(fromNoteTitle) ? null : fromNoteTitle,
                Created = DateTime.Now,
                Priority = Enum.IsDefined(typeof(TodoPriority), priority) ? priority : TodoPriority.Normal
            };
            items.Add(item);
            if (item.Due.HasValue && item.Due.Value <= DateTime.Now) MarkFired(item);
            Save();
            return item;
        }

        public static void SetText(TodoItem item, string text)
        {
            if (item == null || item.DeletedAt.HasValue) return;
            text = (text ?? "").Trim();
            if (item.Text == text) return;
            item.Text = text;
            Save();
        }

        public static void SetDue(TodoItem item, DateTime? due)
        {
            if (item == null || item.DeletedAt.HasValue) return;
            if (item.Due == due) return;
            item.Due = due;
            if (!due.HasValue) item.Repeat = RepeatRule.None;
            if (due.HasValue) Unfire(item);
            Save();
        }

        internal static void SetPinned(TodoItem item, bool pinned)
        {
            if (item == null || item.DeletedAt.HasValue || item.Pinned == pinned) return;
            item.Pinned = pinned;
            Save();
        }

        internal static void SetPriority(TodoItem item, TodoPriority priority)
        {
            if (item == null || item.DeletedAt.HasValue) return;
            if (!Enum.IsDefined(typeof(TodoPriority), priority)) priority = TodoPriority.Normal;
            if (item.Priority == priority) return;
            item.Priority = priority;
            Save();
        }

        internal static void Update(TodoItem item, string text, DateTime? due, RepeatRule repeat, TodoPriority priority)
        {
            if (item == null || item.DeletedAt.HasValue) return;
            string clean = (text ?? "").Trim();
            if (!Enum.IsDefined(typeof(RepeatRule), repeat)) repeat = RepeatRule.None;
            if (!due.HasValue) repeat = RepeatRule.None;
            if (due.HasValue && repeat == RepeatRule.Weekdays)
                while (IsWeekend(due.Value)) due = due.Value.AddDays(1);
            if (!Enum.IsDefined(typeof(TodoPriority), priority)) priority = TodoPriority.Normal;

            bool scheduleChanged = item.Due != due || item.Repeat != repeat;
            bool changed = (clean.Length > 0 && item.Text != clean) || scheduleChanged || item.Priority != priority;
            if (!changed) return;

            if (clean.Length > 0) item.Text = clean;
            item.Due = due;
            item.Repeat = repeat;
            item.Priority = priority;
            if (scheduleChanged) Unfire(item);
            Save();
        }

        internal static void Reschedule(Dictionary<TodoItem, DateTime> changes)
        {
            bool changed = false;
            foreach (var item in VisibleItems())
            {
                if (item.Done || !changes.TryGetValue(item, out var due) || item.Due == due) continue;
                item.Due = due;
                if (due <= DateTime.Now) MarkFired(item);
                else Unfire(item);
                changed = true;
            }
            if (changed) Save();
        }

        internal static TodoUndoToken CompleteWithUndo(TodoItem item)
        {
            if (item == null || item.DeletedAt.HasValue || item.Done) return null;
            var token = new TodoUndoToken
            {
                ItemId = item.Id,
                PrevDone = item.Done,
                PrevDoneAt = item.DoneAt,
                PrevDue = item.Due,
                WasFired = LoadFired().Contains(FiredKey(item)),
                RepeatingAdvance = item.Repeat != RepeatRule.None && item.Due.HasValue
            };
            SetDone(item, true);
            token.Message = token.RepeatingAdvance
                ? "已完成本次，下次提醒 " + item.Due?.ToString("M月d日 HH:mm")
                : "已完成 1 条待办";
            return token;
        }

        internal static bool UndoComplete(TodoUndoToken token)
        {
            if (token == null) return false;
            var item = Find(token.ItemId);
            if (item == null) return false;
            item.Done = token.PrevDone;
            item.DoneAt = token.PrevDoneAt;
            item.Due = token.PrevDue;
            if (token.WasFired) MarkFired(item);
            else Unfire(item);
            Save();
            return true;
        }

        public static void SetDone(TodoItem item, bool done)
        {
            if (item == null || item.DeletedAt.HasValue) return;
            if (done && item.Repeat != RepeatRule.None && item.Due.HasValue)
            {
                item.Due = NextOccurrence(item.Due.Value, item.Repeat, DateTime.Now);
                item.Done = false;
                item.DoneAt = DateTime.Now;
                Unfire(item);
                Save();
                return;
            }
            if (item.Done == done) return;
            item.Done = done;
            item.DoneAt = done ? (DateTime?)DateTime.Now : null;
            if (done) MarkFired(item);
            else if (item.Due.HasValue && item.Due.Value > DateTime.Now) Unfire(item);
            Save();
        }

        internal static void Delete(TodoItem item)
        {
            if (item == null || item.DeletedAt.HasValue) return;
            item.DeletedAt = DateTime.UtcNow;
            Save();
        }

        public static void DeleteCompleted(TodoItem item)
        {
            if (item == null || !item.Done || item.DeletedAt.HasValue) return;
            item.DeletedAt = DateTime.UtcNow;
            Save();
        }

        private static IEnumerable<TodoItem> VisibleItems()
        {
            EnsureLoaded();
            return items.Where(t => !t.DeletedAt.HasValue);
        }

        internal static void Reload()
        {
            items = null;
            fired = null;
            itemsDirty = false;
            firedDirty = false;
            deferredFired.Clear();
            TryLoad(false);
            Changed?.Invoke();
        }

        internal static bool TryLoad(bool notify)
        {
            try { EnsureLoaded(); return true; }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is InvalidDataException)
            {
                Program.LogError(error);
                if (notify) ThemedDialog.ShowInfo("待办清单", "暂时无法读取待办，原文件已保留。\n" + error.Message);
                return false;
            }
        }

        private static void EnsureLoaded()
        {
            if (items != null) return;
            items = Storage.Incognito ? new List<TodoItem>() :
                Storage.ReadJson(StorePath, () => new List<TodoItem>()).Where(t => t != null).ToList();
            nextId = items.Count == 0 ? 1 : items.Max(t => t.Id) + 1;
        }

        private static void Save()
        {
            itemsDirty = true;
            try
            {
                Persist();
            }
            catch (Exception ex)
            {
                Program.LogError(ex);
                ThemedDialog.ShowInfo("保存失败", "待办保存失败，当前内容仅保留在内存中：" + ex.Message);
            }
            Changed?.Invoke();
        }

        private static void Persist()
        {
            if (!Storage.Incognito)
                Storage.WriteText(StorePath, JsonConvert.SerializeObject(items, Formatting.Indented));
            itemsDirty = false;
            if (firedDirty) SaveFired();
        }

        internal static bool TryFlush()
        {
            try
            {
                if (itemsDirty) Persist();
                else if (firedDirty) SaveFired();
                return true;
            }
            catch (Exception ex)
            {
                Program.LogError(ex);
                return false;
            }
        }

        // ---- 到点提醒去重：同一条待办的同一个提醒时间只弹一次 ----
        private static HashSet<string> fired;

        public static string FiredKey(TodoItem item) => item.Id + "|" + (item.Due?.Ticks.ToString() ?? "");

        private static readonly Dictionary<int, string> deferredFired = new Dictionary<int, string>();

        private static HashSet<string> LoadFired()
        {
            if (fired != null) return fired;
            try
            {
                fired = Storage.Incognito ? new HashSet<string>() :
                    new HashSet<string>(Storage.ReadJson(FiredPath, () => new List<string>()).Where(k => !string.IsNullOrEmpty(k)));
            }
            catch (InvalidDataException error)
            {
                Program.LogError(error);
                if (File.Exists(FiredPath)) File.Copy(FiredPath, FiredPath + ".damaged-" + Guid.NewGuid().ToString("N"));
                fired = new HashSet<string>();
            }
            foreach (var update in deferredFired) UpdateFired(fired, update.Key, update.Value);
            deferredFired.Clear();
            return fired;
        }

        private static void UpdateFired(HashSet<string> set, int id, string value)
        {
            string prefix = id + "|";
            set.RemoveWhere(k => k.StartsWith(prefix, StringComparison.Ordinal));
            if (value != null) set.Add(value);
        }

        private static void SaveFired()
        {
            if (!Storage.Incognito)
                Storage.WriteText(FiredPath, JsonConvert.SerializeObject(LoadFired().ToList()));
            firedDirty = false;
        }

        public static List<TodoItem> TakeDue() => TakeDueAt(DateTime.Now);

        internal static List<TodoItem> TakeDueAt(DateTime now)
        {
            var visible = VisibleItems();
            TryFlush();
            var set = LoadFired();
            bool changed = false;
            foreach (var item in visible.Where(t => !t.Done && t.Due.HasValue && t.Repeat != RepeatRule.None && t.Due.Value <= now))
            {
                var latest = LatestOccurrence(item.Due.Value, item.Repeat, now);
                if (latest != item.Due.Value)
                {
                    item.Due = latest;
                    Unfire(item);
                    changed = true;
                }
            }
            if (changed) Save();
            return visible.Where(t => !t.Done && t.Due.HasValue && t.Due.Value <= now && !set.Contains(FiredKey(t)))
                .OrderBy(t => t.Due.Value)
                .ToList();
        }

        public static void SetSchedule(TodoItem item, DateTime? due, RepeatRule repeat)
        {
            if (item == null || item.DeletedAt.HasValue) return;
            if (!Enum.IsDefined(typeof(RepeatRule), repeat)) repeat = RepeatRule.None;
            if (!due.HasValue) repeat = RepeatRule.None;
            if (due.HasValue && repeat == RepeatRule.Weekdays)
                while (IsWeekend(due.Value)) due = due.Value.AddDays(1);
            if (item.Due == due && item.Repeat == repeat) return;
            item.Due = due;
            item.Repeat = repeat;
            Unfire(item);
            Save();
        }

        private static bool IsWeekend(DateTime date) => date.DayOfWeek == DayOfWeek.Saturday || date.DayOfWeek == DayOfWeek.Sunday;

        internal static DateTime NextOccurrence(DateTime anchor, RepeatRule repeat, DateTime now)
        {
            if (repeat == RepeatRule.Monthly)
            {
                DateTime nextMonth = anchor.AddMonths(1);
                while (nextMonth <= now) nextMonth = nextMonth.AddMonths(1);
                return nextMonth;
            }
            int step = repeat == RepeatRule.Weekly ? 7 : 1;
            long jumps = Math.Max(1L, (long)Math.Floor((now - anchor).TotalDays / step) + 1);
            var next = anchor.AddDays(jumps * step);
            if (repeat == RepeatRule.Weekdays) while (IsWeekend(next)) next = next.AddDays(1);
            return next;
        }

        private static DateTime LatestOccurrence(DateTime anchor, RepeatRule repeat, DateTime now)
        {
            if (repeat == RepeatRule.Monthly)
            {
                DateTime latestMonth = anchor;
                while (latestMonth.AddMonths(1) <= now) latestMonth = latestMonth.AddMonths(1);
                return latestMonth;
            }
            int step = repeat == RepeatRule.Weekly ? 7 : 1;
            int jumps = Math.Max(0, (int)Math.Floor((now - anchor).TotalDays / step));
            var latest = anchor.AddDays(jumps * step);
            if (repeat == RepeatRule.Weekdays) while (IsWeekend(latest) && latest > anchor) latest = latest.AddDays(-1);
            return latest;
        }

        internal static int NextCheckInterval(DateTime now)
        {
            DateTime next = now.AddMinutes(15);
            bool scheduled = itemsDirty || firedDirty;
            if (scheduled) next = now.AddSeconds(30);
            foreach (var item in VisibleItems().Where(t => !t.Done && t.Due.HasValue))
            {
                var time = item.Due.Value;
                if (LoadFired().Contains(FiredKey(item)))
                {
                    if (item.Repeat == RepeatRule.None) continue;
                    time = NextOccurrence(time, item.Repeat, now);
                }
                scheduled = true;
                if (time < next) next = time;
            }
            return scheduled ? (int)Math.Max(250, (next - now).TotalMilliseconds) : 0;
        }

        public static string RepeatLabel(RepeatRule repeat)
        {
            switch (repeat)
            {
                case RepeatRule.Daily: return "每天";
                case RepeatRule.Weekdays: return "工作日";
                case RepeatRule.Weekly: return "每周";
                case RepeatRule.Monthly: return "每月";
                default: return "不重复";
            }
        }

        public static void MarkReminded(IEnumerable<TodoItem> reminders)
        {
            foreach (var item in reminders) LoadFired().Add(FiredKey(item));
            firedDirty = true;
            if (!itemsDirty) SaveFired();
        }

        private static void MarkFired(TodoItem item) => ChangeFired(item.Id, FiredKey(item));
        private static void Unfire(TodoItem item) => ChangeFired(item.Id, null);

        private static void ChangeFired(int id, string key)
        {
            firedDirty = true;
            if (fired == null) deferredFired[id] = key;
            else UpdateFired(fired, id, key);
        }
    }
}
