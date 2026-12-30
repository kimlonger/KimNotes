using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace KimNotes.utils
{
    public enum RepeatRule { None, Daily, Weekdays, Weekly }
    public enum TodoPriority { Normal, Important, Urgent }
    // Only dirty tasks need a baseline. Keep it through an offline restart.
    internal sealed class TodoValues
    {
        public string Text;
        public DateTime? Due, DoneAt;
        public bool Done, Pinned;
        public RepeatRule Repeat;
        public TodoPriority Priority;

        public TodoValues() { }

        internal TodoValues(TodoItem item)
        {
            Text = item.Text;
            Due = item.Due;
            DoneAt = item.DoneAt;
            Done = item.Done;
            Pinned = item.Pinned;
            Repeat = item.Repeat;
            Priority = item.Priority;
        }
    }

    /// <summary>
    /// 一条待办。待办、提醒及同步状态保存在待办目录的 JSON 文件中。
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
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public TodoPriority Priority { get; set; }
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public bool Pinned { get; set; }

        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        internal string CloudId { get; set; }
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        internal string CloudOwnerId { get; set; }
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        internal long CloudRevision { get; set; }
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        internal long CloudSyncedRevision { get; set; }
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        internal bool DownloadedFromCloud { get; set; }
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        internal bool CloudRevisionUnknown { get; set; }
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        internal bool CloudDetailsPending { get; set; }
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        internal bool SavedWithDetails { get; set; }

        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        internal TodoValues CloudBase { get; set; }
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        internal bool LocalRecovery { get; set; }

        internal void RememberCloudBase()
        {
            if (CloudId != null && CloudBase == null && CloudRevision == CloudSyncedRevision)
                CloudBase = new TodoValues(this);
        }

        internal TodoItem Copy() => (TodoItem)MemberwiseClone();

        /// <summary>提醒时间已过但还没完成。</summary>
        public bool IsOverdue => !Done && HasReachedDueTime(Due, DateTime.Now);

        internal static bool HasReachedDueTime(DateTime? due, DateTime now) => due.HasValue && due.Value <= now;
    }

    /// <summary>
    /// 待办存储：内存单份 + JSON 落盘，任何改动都通过这里走，改完触发 Changed 让各界面刷新。
    /// </summary>
    internal static partial class TodoStore
    {
        private const string StoreFile = "todos.json";
        private const string DetailsFile = "todo-details.json";
        private const string FiredFile = "reminders-fired.json";
        internal static string DirectoryPath => Path.GetFullPath(Path.Combine(InitConfig.GetConfigValue(InitConfig.TodoDirectoryKey), "."));
        internal static readonly string[] StorageFiles =
            { StoreFile, StoreFile + ".bak", DetailsFile, DetailsFile + ".bak", FiredFile, FiredFile + ".bak" };

        internal static void ValidateStorageDirectory(string directory)
        {
            foreach (string name in StorageFiles)
                if (Directory.Exists(Path.Combine(directory, name)))
                    throw new IOException("待办保存位置有与数据文件同名的文件夹：" + Path.Combine(directory, name));
            Storage.ReadJson(Path.Combine(directory, StoreFile), () => new List<TodoItem>(), restoreBackup: false);
        }

        internal static void ValidateMigrationData(string directory)
        {
            ValidateStorageDirectory(directory);
            Storage.ReadJson(Path.Combine(directory, DetailsFile), () => new Dictionary<int, SavedDetails>(), restoreBackup: false);
            Storage.ReadJson(Path.Combine(directory, FiredFile), () => new List<string>(), restoreBackup: false);
        }

        private static void EnsureStorageDirectoryAvailable()
        {
            string directory = DirectoryPath;
            if (!Directory.Exists(directory))
                throw new IOException("无法访问待办保存位置，请在设置中检查目录。\n" + directory);
        }
        private static string StorePath => Path.Combine(DirectoryPath, StoreFile);
        private static string DetailsPath => Path.Combine(DirectoryPath, DetailsFile);
        private static string FiredPath => Path.Combine(DirectoryPath, FiredFile);

        private static List<TodoItem> items;
        private static int nextId;
        private static bool itemsDirty, firedDirty;
        private static string writtenDetails;

        private sealed class SavedDetails
        {
            public DateTime Created { get; set; }
            public TodoPriority Priority { get; set; }
            public bool Pinned { get; set; }
            public bool Pending { get; set; }
        }

        /// <summary>数据变化（增/改/删/完成）后触发，供便签角标与待办清单刷新。</summary>
        public static event Action Changed;
        internal static event Action LocalChanged;
        internal static event Action ScopeChanged;
        private static readonly object scopeLock = new object();
        private static (string User, bool Incognito, string Directory) lastScope;
        private static long scopeVersion;

        internal static long CurrentScopeVersion()
        {
            lock (scopeLock)
            {
                var current = (CloudStore.UserId, Storage.Incognito, DirectoryPath);
                if (current != lastScope)
                {
                    lastScope = current;
                    scopeVersion++;
                }
                return scopeVersion;
            }
        }

        public static List<TodoItem> All
        {
            get { return VisibleItems().ToList(); }
        }

        public static int ActiveCount
        {
            get { return VisibleItems().Count(t => !t.Done); }
        }

        internal static int CompletedCount => VisibleItems().Count(t => t.Done);

        /// <summary>未完成：提醒时间早的在前，没设提醒的排最后；同一时间新加的在前。</summary>
        public static List<TodoItem> Active()
        {
            return VisibleItems().Where(t => !t.Done)
                        .OrderByDescending(t => t.Pinned)
                        .ThenByDescending(t => t.Priority)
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

        public static TodoItem Find(int id)
        {
            return VisibleItems().FirstOrDefault(t => t.Id == id);
        }

        public static TodoItem Add(string text, DateTime? due, string fromNote, string fromNoteTitle) =>
            AddDetailed(text, due, RepeatRule.None, TodoPriority.Normal, false, fromNote, fromNoteTitle);

        internal static TodoItem AddDetailed(string text, DateTime? due, RepeatRule repeat, TodoPriority priority,
            bool pinned, string fromNote = null, string fromNoteTitle = null)
        {
            NormalizeSchedule(ref due, ref repeat);
            priority = NormalizePriority(priority);
            EnsureLoaded();
            var item = new TodoItem
            {
                Id = nextId++,
                Text = (text ?? "").Trim(),
                Due = due,
                Repeat = repeat,
                Priority = priority,
                Pinned = pinned,
                CloudDetailsPending = priority != TodoPriority.Normal || pinned,
                Done = false,
                FromNote = string.IsNullOrEmpty(fromNote) ? null : fromNote,
                FromNoteTitle = string.IsNullOrEmpty(fromNoteTitle) ? null : fromNoteTitle,
                Created = DateTime.Now
            };
            items.Add(item);
            MarkCloudChanged(item);
            // 建的时候就已经过点了（比如晚上八点选「今天 18:00」）：卡片标红即可，不再立刻弹窗
            if (item.Due.HasValue && item.Due.Value <= DateTime.Now) MarkFired(item);
            Save();
            return item;
        }

        internal static void SaveDetails(TodoItem item, string text, DateTime? due, RepeatRule repeat,
            TodoPriority priority, bool pinned)
        {
            if (!CanEdit(item)) return;
            NormalizeSchedule(ref due, ref repeat);
            text = (text ?? "").Trim();
            priority = NormalizePriority(priority);
            bool scheduleChanged = item.Due != due || item.Repeat != repeat;
            bool detailsChanged = item.Priority != priority || item.Pinned != pinned;
            if (!scheduleChanged && !detailsChanged && item.Text == text) return;
            item.RememberCloudBase();
            item.Text = text;
            item.Due = due;
            item.Repeat = repeat;
            item.Priority = priority;
            item.Pinned = pinned;
            item.CloudDetailsPending |= detailsChanged;
            if (scheduleChanged) Unfire(item);
            MarkCloudChanged(item);
            Save();
        }

        private static TodoPriority NormalizePriority(TodoPriority priority) =>
            priority >= TodoPriority.Normal && priority <= TodoPriority.Urgent ? priority : TodoPriority.Normal;

        public static void SetText(TodoItem item, string text)
        {
            if (!CanEdit(item)) return;
            text = (text ?? "").Trim();
            if (item.Text == text) return;
            item.RememberCloudBase();
            item.Text = text;
            MarkCloudChanged(item);
            Save();
        }

        public static void SetDue(TodoItem item, DateTime? due)
        {
            if (!CanEdit(item)) return;
            if (item.Due == due) return;
            item.RememberCloudBase();
            item.Due = due;
            if (!due.HasValue) item.Repeat = RepeatRule.None;
            if (due.HasValue) Unfire(item);   // 换了时间要重新提醒
            MarkCloudChanged(item);
            Save();
        }

        public static bool SetDone(TodoItem item, bool done)
        {
            if (!CanEdit(item)) return false;
            bool advance = done && item.Repeat != RepeatRule.None && item.Due.HasValue;
            if (!advance && item.Done == done) return true;

            var before = item.Copy();
            item.RememberCloudBase();
            bool previouslyDirty = itemsDirty;
            var now = DateTime.Now;
            if (advance) item.Due = NextOccurrence(item.Due.Value, item.Repeat, now);
            item.Done = done && !advance;
            item.DoneAt = done ? (DateTime?)now : null;
            MarkCloudChanged(item);
            itemsDirty = true;
            try
            {
                PersistItems();
            }
            catch (Exception ex)
            {
                item.Done = before.Done;
                item.DoneAt = before.DoneAt;
                item.Due = before.Due;
                item.CloudId = before.CloudId;
                item.CloudOwnerId = before.CloudOwnerId;
                item.CloudBase = before.CloudBase;
                item.LocalRecovery = before.LocalRecovery;
                item.CloudDetailsPending = before.CloudDetailsPending;
                item.CloudRevision = before.CloudRevision;
                item.CloudSyncedRevision = before.CloudSyncedRevision;
                itemsDirty = previouslyDirty;
                Program.LogError(ex);
                ShowSaveFailure("未能更改完成状态，已保留原状态。", ex);
                return false;
            }

            if (advance || (!done && item.Due > now)) Unfire(item);
            else if (done && item.Due.HasValue) MarkFired(item);
            if (firedDirty) TryFlush();
            LocalChanged?.Invoke();
            Changed?.Invoke();
            return true;
        }

        public static void DeleteCompleted(TodoItem item)
        {
            if (item?.Done == true) Delete(item);
        }

        internal static void Delete(TodoItem item)
        {
            if (!CanEdit(item)) return;
            Unfire(item);
            if (item.CloudId == null)
            {
                items.Remove(item);
                Save();
                return;
            }
            item.RememberCloudBase();
            item.DeletedAt = DateTime.UtcNow;
            MarkCloudChanged(item);
            Save();
        }

        private static void ClaimForCloud(TodoItem item, string userId)
        {
            item.CloudOwnerId = userId;
            item.CloudId = Guid.NewGuid().ToString();
            item.CloudRevision = 1;
            item.CloudSyncedRevision = 0;
        }

        private static void MarkCloudChanged(TodoItem item)
        {
            if (item.LocalRecovery && !item.DeletedAt.HasValue)
            {
                item.LocalRecovery = false;
                item.CloudDetailsPending = true;
            }
            if (item.CloudId != null) item.CloudRevision++;
            else if (CloudStore.UserId != null && !Storage.Incognito && !item.DeletedAt.HasValue)
                ClaimForCloud(item, CloudStore.UserId);
        }

        private static bool NeedsCloudUpload(TodoItem item, string userId, bool includeDetails) =>
            !item.LocalRecovery && (item.CloudOwnerId == null ? !item.DeletedAt.HasValue :
            item.CloudOwnerId == userId && !item.CloudRevisionUnknown && (item.CloudRevision > item.CloudSyncedRevision ||
                includeDetails && item.CloudDetailsPending && !item.DeletedAt.HasValue));

        internal static bool HasPendingCloudChanges(string userId, bool includeDetails)
        {
            EnsureLoaded();
            return items.Any(item => NeedsCloudUpload(item, userId, includeDetails));
        }

        internal static List<TodoItem> PrepareCloudChanges(string userId, bool includeDetails)
        {
            EnsureLoaded();
            var pending = items.Where(item => NeedsCloudUpload(item, userId, includeDetails)).ToList();
            foreach (var item in pending)
            {
                if (item.CloudOwnerId == null)
                {
                    ClaimForCloud(item, userId);
                    itemsDirty = true;
                }
                if (item.CloudRevision <= item.CloudSyncedRevision)
                {
                    item.CloudRevision = item.CloudSyncedRevision + 1;
                    itemsDirty = true;
                }
            }
            // Both the record identity and the revision must survive a failed request or a restart.
            if (!TryFlush()) throw new IOException("待办尚未保存，暂缓同步。");
            return pending.Select(item => item.Copy()).ToList();
        }

        internal static void AcknowledgeCloudChanges(string userId, IReadOnlyList<TodoItem> sent, bool includedDetails)
        {
            var revisions = sent.ToDictionary(item => item.CloudId);
            foreach (var item in items)
            {
                if (item.CloudOwnerId != userId || item.CloudId == null ||
                    !revisions.TryGetValue(item.CloudId, out var accepted) || accepted.CloudRevision <= item.CloudSyncedRevision)
                    continue;
                // A newer edit may already exist while the request is in flight.
                long revision = accepted.CloudRevision;
                item.CloudBase = item.CloudRevision == revision ? null : new TodoValues(accepted);
                item.CloudSyncedRevision = revision;
                if (includedDetails && item.CloudRevision == revision) item.CloudDetailsPending = false;
                itemsDirty = true;
            }
            if (!TryFlush()) throw new IOException("待办同步状态尚未保存。");
        }

        private static IEnumerable<TodoItem> VisibleItems()
        {
            EnsureLoaded();
            string owner = CloudStore.UserId;
            return items.Where(item => !item.DeletedAt.HasValue && (owner == null
                ? !item.DownloadedFromCloud
                : item.CloudOwnerId == null || item.CloudOwnerId == owner));
        }

        private static bool CanEdit(TodoItem item) => item != null && ReferenceEquals(Find(item.Id), item);

        internal static void AccountChanged() => NotifyScopeChanged();

        private static void NotifyScopeChanged()
        {
            // Record each transition even if the UI receives both notifications after a switch back.
            CurrentScopeVersion();
            ScopeChanged?.Invoke();
            Changed?.Invoke();
        }

        private static void EnsureLoaded()
        {
            if (items != null) return;
            if (!Storage.Incognito) EnsureStorageDirectoryAvailable();
            items = Storage.Incognito ? new List<TodoItem>() :
                Storage.ReadJson(StorePath, () => new List<TodoItem>()).Where(t => t != null).ToList();
            nextId = items.Count == 0 ? 1 : items.Max(t => t.Id) + 1;
            if (!Storage.Incognito) RestoreDetails();
        }

        private static void RestoreDetails()
        {
            // A previously released client still rewrites the common todo file without the new fields.
            if (items.All(item => item.SavedWithDetails)) return;
            Dictionary<int, SavedDetails> saved;
            try { saved = Storage.ReadJson(DetailsPath, () => new Dictionary<int, SavedDetails>()); }
            catch (Exception error) when (error is IOException || error is InvalidDataException ||
                error is UnauthorizedAccessException || error is JsonException)
            {
                Program.LogError(error);
                return;
            }
            foreach (var item in items)
            {
                if (item.SavedWithDetails || !saved.TryGetValue(item.Id, out var detail) || !SameTime(detail?.Created, item.Created)) continue;
                item.Priority = NormalizePriority(detail.Priority);
                item.Pinned = detail.Pinned;
                item.CloudDetailsPending = detail.Pending;
            }
        }

        private static void PersistDetails()
        {
            var details = items.Where(item => !item.DeletedAt.HasValue && (item.Priority != TodoPriority.Normal ||
                item.Pinned || item.CloudDetailsPending)).ToDictionary(item => item.Id, item => new SavedDetails
                {
                    Created = item.Created, Priority = item.Priority,
                    Pinned = item.Pinned, Pending = item.CloudDetailsPending
                });
            string json = JsonConvert.SerializeObject(details, Formatting.Indented);
            string hash = CloudStore.Hash(System.Text.Encoding.UTF8.GetBytes(json));
            if (hash != writtenDetails)
            {
                Storage.WriteText(DetailsPath, json);
                writtenDetails = hash;
            }
            foreach (var item in items) item.SavedWithDetails = true;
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
                // A reminder ledger write may fail after the task and its sync revision are already durable.
                if (itemsDirty) ShowSaveFailure("当前内容仅保留在内存中。", ex);
            }
            LocalChanged?.Invoke();
            Changed?.Invoke();
        }

        private static void ShowSaveFailure(string message, Exception error)
        {
            KimNotes.Windows.Presentation.DesktopDialog.Show("待办保存失败", message + Environment.NewLine + error.Message);
        }

        private static void Persist()
        {
            PersistItems();
            if (firedDirty) SaveFired();
        }

        private static void PersistItems()
        {
            // Persist task contents before dedupe state: a failed task write must
            // never mark the old on-disk reminder as already handled.
            if (!Storage.Incognito)
            {
                EnsureStorageDirectoryAvailable();
                PersistDetails();
                Storage.WriteText(StorePath, JsonConvert.SerializeObject(items, Formatting.Indented));
            }
            itemsDirty = false;
        }

        /// <summary>重试尚未落盘的数据。退出和应用配置前也使用同一写盘顺序。</summary>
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
                // Background retries must not show a new warning every thirty seconds.
                Program.LogError(ex);
                return false;
            }
        }

        internal static void ResetForPrivacyChange() => ReloadStorage();

        private static long storageGeneration;
        internal static long StorageGeneration => storageGeneration;

        internal static void ReloadStorage()
        {
            storageGeneration++;
            items = null;
            nextId = 0;
            fired = null;
            pendingFired.Clear();
            writtenDetails = null;
            itemsDirty = firedDirty = false;
            NotifyScopeChanged();
        }

        // ---- 到点提醒去重：同一条待办的同一个提醒时间只弹一次 ----
        private static HashSet<string> fired;
        // Changes made before the first reminder scan must not require reading a sidecar to edit a task.
        private static readonly List<(int Id, string Occurrence)> pendingFired = new List<(int, string)>();

        public static string FiredKey(TodoItem item) => item.Id + "|" + (item.Due?.Ticks.ToString() ?? "");

        private static HashSet<string> LoadFired()
        {
            if (fired == null)
            {
                try
                {
                    fired = Storage.Incognito ? new HashSet<string>() :
                        new HashSet<string>(Storage.ReadJson(FiredPath, () => new List<string>()));
                }
                catch (InvalidDataException error) when (error.InnerException is JsonException || error.InnerException is InvalidDataException)
                {
                    // Preserve both unreadable ledgers before rebuilding delivery history. A locked or
                    // inaccessible file must still be retried instead of being replaced.
                    foreach (var path in new[] { FiredPath, FiredPath + ".bak" })
                        if (File.Exists(path)) File.Copy(path, Storage.DamagedCopyPath(path));
                    Program.LogError(error);
                    fired = new HashSet<string>();
                    firedDirty = true;
                }
                foreach (var change in pendingFired) ApplyFiredChange(change.Id, change.Occurrence);
                pendingFired.Clear();
            }
            return fired;
        }

        private static void SaveFired()
        {
            if (!Storage.Incognito)
            {
                EnsureStorageDirectoryAvailable();
                Storage.WriteText(FiredPath, JsonConvert.SerializeObject(LoadFired().ToList()));
            }
            firedDirty = false;
        }

        /// <summary>取出到点且没提醒过的未完成待办。弹窗成功后再调用 MarkReminded。</summary>
        public static List<TodoItem> TakeDue()
            => TakeDueAt(DateTime.Now);

        internal static List<TodoItem> TakeDueAt(DateTime now)
        {
            var visible = VisibleItems().Where(t => !t.LocalRecovery);
            TryFlush();
            var set = LoadFired();
            bool changed = false;
            foreach (var item in visible.Where(t => !t.Done && t.Due.HasValue && t.Repeat != RepeatRule.None && t.Due.Value <= now))
            {
                var latest = LatestOccurrence(item.Due.Value, item.Repeat, now);
                if (latest != item.Due.Value)
                {
                    item.RememberCloudBase();
                    item.Due = latest;
                    Unfire(item);
                    MarkCloudChanged(item);
                    changed = true;
                }
            }
            if (changed) Save();
            var due = visible.Where(t => !t.Done && t.Due.HasValue && t.Due.Value <= now && !set.Contains(FiredKey(t)))
                           .OrderBy(t => t.Due.Value)
                           .ToList();
            return due;
        }

        public static void SetSchedule(TodoItem item, DateTime? due, RepeatRule repeat)
        {
            if (!CanEdit(item)) return;
            NormalizeSchedule(ref due, ref repeat);
            if (item.Due == due && item.Repeat == repeat) return;
            item.RememberCloudBase();
            item.Due = due; item.Repeat = repeat;
            MarkCloudChanged(item);
            Unfire(item); Save();
        }

        private static void NormalizeSchedule(ref DateTime? due, ref RepeatRule repeat)
        {
            if (!due.HasValue || repeat < RepeatRule.None || repeat > RepeatRule.Weekly) repeat = RepeatRule.None;
            if (repeat == RepeatRule.Weekdays)
                while (IsWeekend(due.Value)) due = due.Value.AddDays(1);
        }

        private static bool IsWeekend(DateTime date) => date.DayOfWeek == DayOfWeek.Saturday || date.DayOfWeek == DayOfWeek.Sunday;

        internal static DateTime NextOccurrence(DateTime anchor, RepeatRule repeat, DateTime now)
        {
            int step = repeat == RepeatRule.Weekly ? 7 : 1;
            long jumps = Math.Max(1L, (long)Math.Floor((now - anchor).TotalDays / step) + 1);
            var next = anchor.AddDays(jumps * step);
            if (repeat == RepeatRule.Weekdays) while (IsWeekend(next)) next = next.AddDays(1);
            return next;
        }

        private static DateTime LatestOccurrence(DateTime anchor, RepeatRule repeat, DateTime now)
        {
            int step = repeat == RepeatRule.Weekly ? 7 : 1;
            int jumps = Math.Max(0, (int)Math.Floor((now - anchor).TotalDays / step));
            var latest = anchor.AddDays(jumps * step);
            if (repeat == RepeatRule.Weekdays) while (IsWeekend(latest) && latest > anchor) latest = latest.AddDays(-1);
            return latest;
        }

        internal static int NextCheckInterval(DateTime now)
        {
            DateTime next = now.AddSeconds(30);
            foreach (var item in VisibleItems().Where(t => !t.LocalRecovery && !t.Done && t.Due.HasValue))
            {
                var time = item.Due.Value;
                if (LoadFired().Contains(FiredKey(item)))
                {
                    if (item.Repeat == RepeatRule.None) continue;
                    time = NextOccurrence(time, item.Repeat, now);
                }
                if (time < next) next = time;
            }
            return (int)Math.Max(1000, Math.Min(30000, (next - now).TotalMilliseconds));
        }

        public static string RepeatLabel(RepeatRule repeat)
        {
            switch (repeat) { case RepeatRule.Daily: return "每天"; case RepeatRule.Weekdays: return "工作日"; case RepeatRule.Weekly: return "每周"; default: return "不重复"; }
        }

        public static void MarkReminded(IEnumerable<TodoItem> reminders)
        {
            foreach (var item in reminders) MarkFired(item);
            if (!itemsDirty) SaveFired();
        }

        private static void MarkFired(TodoItem item) => ChangeFired(item.Id, FiredKey(item));

        private static void Unfire(TodoItem item) => ChangeFired(item.Id, null);

        private static void ChangeFired(int id, string occurrence)
        {
            if (fired == null) pendingFired.Add((id, occurrence));
            else ApplyFiredChange(id, occurrence);
            firedDirty = true;
        }

        private static void ApplyFiredChange(int id, string occurrence)
        {
            if (occurrence != null) fired.Add(occurrence);
            else fired.RemoveWhere(key => key != null && key.StartsWith(id + "|", StringComparison.Ordinal));
        }
    }
}
