using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using KimNotes.utils;
using KimNotes.Windows.Notes;

namespace KimNotes.Windows.Summary
{
    internal sealed class DimensionDraftJob
    {
        public bool Running { get; set; }
        public string Phase { get; set; } = "";
        public int Seconds { get; set; }
        internal SummaryTicket Pending;
        internal string ResultTicket;
        public string StartIso { get; set; } = "";
        public string EndIso { get; set; } = "";
        public string TemplateId { get; set; } = "";
        public string TemplateName { get; set; } = "";
        public string Result { get; set; } = "";
        public bool Dirty { get; set; }
        public bool UserEdited { get; set; }
        public string SavedId { get; set; }
        public CancellationTokenSource CancelSource { get; set; }
    }

    internal sealed class NoteOverrideEntry
    {
        internal string Text;
        internal byte[] Rtf;
        internal string SourceHash;
        internal int ImageCount;
    }

    internal sealed class TodoOverrideEntry
    {
        public string Text { get; set; } = "";
        public bool Done { get; set; }
        internal SummarySourceTodo Source;
    }

    // Window-local, never serialized. Each date range has its own optional material edits.
    internal sealed class SummaryMaterials
    {
        internal readonly (string Dimension, DateTime Start, DateTime End) Scope;
        internal SummaryTicket Submitted;
        private string supplement = "";
        internal string Supplement
        {
            get => supplement;
            set { supplement = value ?? ""; Submitted = null; }
        }
        internal Dictionary<string, NoteOverrideEntry> NoteOverrides { get; } = new Dictionary<string, NoteOverrideEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<(int Id, DateTime Created), TodoOverrideEntry> todoOverrides =
            new Dictionary<(int, DateTime), TodoOverrideEntry>();

        internal SummaryMaterials(string dimension, DateTime start, DateTime end) =>
            Scope = (dimension, start.Date, end.Date);

        internal bool IsEmpty => NoteOverrides.Count == 0 && todoOverrides.Count == 0 && Supplement.Length == 0;

        internal string EffectiveNoteText(SummarySourceNote note) =>
            NoteOverrides.TryGetValue(note.Key, out var edit) ? edit.Text : (note.OriginalText ?? "");

        internal byte[] EffectiveNoteRtf(SummarySourceNote note) =>
            NoteOverrides.TryGetValue(note.Key, out var edit) ? edit.Rtf : null;

        internal int EffectiveNoteImageCount(SummarySourceNote note) =>
            NoteOverrides.TryGetValue(note.Key, out var edit) ? edit.ImageCount : note.ImageCount;

        internal bool HasNoteOverride(SummarySourceNote note) => NoteOverrides.ContainsKey(note.Key);
        internal void ClearNoteOverride(SummarySourceNote note) => NoteOverrides.Remove(note.Key);

        private TodoOverrideEntry TodoDraft(SummarySourceTodo todo) =>
            todoOverrides.TryGetValue((todo.Id, todo.Created), out var draft) ? draft : null;

        internal SummarySourceTodo OriginalTodo(SummarySourceTodo todo) => TodoDraft(todo)?.Source ?? todo;
        internal string EffectiveTodoText(SummarySourceTodo todo) => TodoDraft(todo)?.Text ?? todo.Text ?? "";
        internal bool EffectiveTodoDone(SummarySourceTodo todo) => TodoDraft(todo)?.Done ?? todo.Done;

        internal string EffectiveTodoStatus(SummarySourceTodo todo, DateTime now) =>
            todo.StatusKey(now, EffectiveTodoDone(todo));

        internal bool HasTodoOverride(SummarySourceTodo todo) => TodoDraft(todo) != null;
        internal void ClearTodoOverride(SummarySourceTodo todo) => todoOverrides.Remove((todo.Id, todo.Created));

        internal void SetTodoOverride(SummarySourceTodo todo, string text, bool done)
        {
            todoOverrides[(todo.Id, todo.Created)] = new TodoOverrideEntry { Text = text, Done = done, Source = OriginalTodo(todo) };
            Submitted = null;
        }
    }

    internal sealed partial class WorkSummarySession : IDisposable
    {
        private readonly Dispatcher dispatcher;
        private readonly DispatcherTimer clock;
        private bool quotaLoading;
        private bool libraryLoading;
        private int libraryRevision;
        internal bool QuotaReady { get; private set; }
        internal bool GenerationAvailable { get; private set; }
        internal bool SupportsRecovery { get; private set; }
        internal Dictionary<string, string> HistoryEdits { get; } = new Dictionary<string, string>();
        private string lastQuotaUserId;
        private bool disposed;

        internal NoteWorkspace Workspace { get; }
        internal CloudSync Cloud { get; }
        internal Action ShowAccount { get; }
        internal WorkSummaryStore Store { get; } = new WorkSummaryStore();
        internal WorkSummaryClient Client { get; }
        internal SummaryQuotaSnapshot Quota { get; private set; } = new SummaryQuotaSnapshot();
        internal bool LibraryLoaded { get; private set; }
        internal bool LibraryOffline { get; private set; }

        internal Dictionary<string, DimensionDraftJob> Jobs { get; } = new Dictionary<string, DimensionDraftJob>
        {
            [SummaryDimensions.Daily] = new DimensionDraftJob(),
            [SummaryDimensions.Weekly] = new DimensionDraftJob(),
            [SummaryDimensions.Monthly] = new DimensionDraftJob(),
            [SummaryDimensions.Custom] = new DimensionDraftJob()
        };

        internal Dictionary<string, string> SelectedTemplates { get; } = new Dictionary<string, string>();
        private (string Notes, string Todos, bool Incognito) sourceContext;
        internal int SourceRevision { get; private set; }

        internal event Action StateChanged;
        internal event Action<int> ElapsedTicked;
        internal event Action<SummaryTicket, string, bool> NotificationRaised;

        internal WorkSummarySession(NoteWorkspace workspace, CloudSync cloud, Action showAccount)
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            Workspace = workspace;
            Cloud = cloud;
            ShowAccount = showAccount;
            Client = new WorkSummaryClient(cloud);
            sourceContext = (workspace.Repository.DirectoryPath, TodoStore.DirectoryPath, IsIncognito);
            lastQuotaUserId = IsSignedIn ? CurrentUserId : null;
            Store.SwitchUserAndLoadCache(lastQuotaUserId);

            foreach (string dim in SummaryDimensions.All)
                SelectedTemplates[dim] = Store.GetDefaultTemplateId(dim);

            clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            clock.Tick += (sender, args) =>
            {
                bool anyRunning = false;
                foreach (var job in Jobs.Values)
                {
                    if (job.Running)
                    {
                        job.Seconds++;
                        anyRunning = true;
                    }
                }
                if (!anyRunning) clock.Stop();
                ElapsedTicked?.Invoke(0);
            };

            if (cloud != null) cloud.Changed += OnCloudChanged;
        }

        internal bool IsSignedIn => Client.IsSignedIn;
        internal bool IsIncognito => Storage.Incognito;
        internal string CurrentUserId => Client.CurrentUserId;

        private void OnCloudChanged()
        {
            if (!dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(new Action(OnCloudChanged));
                return;
            }
            string curUser = IsSignedIn ? CurrentUserId : null;
            if (!string.Equals(curUser, lastQuotaUserId, StringComparison.Ordinal))
            {
                lastQuotaUserId = curUser;
                ResetUserScopedState();
                Store.SwitchUserAndLoadCache(curUser);
                SyncSelectedTemplatesWithStore();
                if (IsSignedIn)
                {
                    _ = RefreshQuotaAsync();
                    _ = RefreshLibraryAsync();
                }
                StateChanged?.Invoke();
            }
        }

        private void ResetUserScopedState()
        {
            LibraryLoaded = false;
            libraryRevision++;
            quotaLoading = libraryLoading = false;
            QuotaReady = GenerationAvailable = SupportsRecovery = false;
            HistoryEdits.Clear();
            LibraryOffline = false;
            Quota = new SummaryQuotaSnapshot();
            SourceRevision++;
            foreach (string dim in SummaryDimensions.All)
            {
                CancelLocal(Jobs[dim]);
                Jobs[dim] = new DimensionDraftJob();
            }
        }

        private void SyncSelectedTemplatesWithStore()
        {
            foreach (string dim in SummaryDimensions.All)
            {
                if (Store.FindTemplate(SelectedTemplates.TryGetValue(dim, out string id) ? id : null) == null)
                    SelectedTemplates[dim] = Store.GetDefaultTemplateId(dim);
            }
        }

        internal void NotifyPrivacyOrStorageChanged()
        {
            var next = (Workspace.Repository.DirectoryPath, TodoStore.DirectoryPath, IsIncognito);
            if (sourceContext != next)
            {
                sourceContext = next;
                ResetUserScopedState();
                if (IsSignedIn) _ = RefreshQuotaAsync();
            }
            Store.SwitchUserAndLoadCache(IsSignedIn ? CurrentUserId : null);
            SyncSelectedTemplatesWithStore();
            if (IsSignedIn) _ = RefreshLibraryAsync();
            StateChanged?.Invoke();
        }

        internal SummaryTemplate GetActiveTemplate(string dimension)
        {
            if (SelectedTemplates.TryGetValue(dimension, out string id) && Store.FindTemplate(id) is SummaryTemplate found)
                return found;
            var fallback = Store.GetDefaultTemplate(dimension);
            SelectedTemplates[dimension] = fallback.Id;
            return fallback;
        }

        internal void SetActiveTemplate(string dimension, string templateId)
        {
            if (Store.FindTemplate(templateId) != null)
                SelectedTemplates[dimension] = templateId;
        }

        internal async Task RefreshQuotaAsync()
        {
            if (disposed || quotaLoading || !IsSignedIn) return;
            quotaLoading = true;
            string expectedUser = CurrentUserId;
            int revision = SourceRevision;
            try
            {
                var latest = await Client.GetQuotaAsync(CancellationToken.None);
                if (!disposed && latest != null && revision == SourceRevision && expectedUser == CurrentUserId)
                {
                    Quota = latest;
                    QuotaReady = true;
                    GenerationAvailable = latest.GenerationAvailable;
                    SupportsRecovery = latest.JobRecovery;
                    ResumePendingJobs();
                    StateChanged?.Invoke();
                }
            }
            catch (Exception error)
            {
                Program.LogError(error);
            }
            finally
            {
                if (!disposed && revision == SourceRevision)
                {
                    quotaLoading = false;
                    if (!QuotaReady) StateChanged?.Invoke();
                }
            }
        }

        internal async Task RefreshLibraryAsync()
        {
            if (disposed || libraryLoading || !IsSignedIn) return;
            libraryLoading = true;
            int revision = SourceRevision, before = libraryRevision;
            string expectedUser = CurrentUserId;
            try
            {
                var snap = await Client.GetLibraryAsync(CancellationToken.None);
                if (disposed || !string.Equals(CurrentUserId, expectedUser, StringComparison.Ordinal)) return;
                if (SourceRevision != revision || libraryRevision != before) return;
                Store.ApplyCloudLibrary(expectedUser, snap);
                SyncSelectedTemplatesWithStore();
                LibraryLoaded = true;
                LibraryOffline = false;
                StateChanged?.Invoke();
            }
            catch (Exception error)
            {
                Program.LogError(error);
                if (!disposed && revision == SourceRevision && expectedUser == CurrentUserId)
                {
                    LibraryOffline = true;
                    StateChanged?.Invoke();
                }
            }
            finally
            {
                if (revision == SourceRevision) libraryLoading = false;
            }
        }

        internal async Task<SavedWorkSummary> SaveRecordAsync(
            string existingId, string dimension, string templateName, string startDate, string endDate, string content)
        {
            EnsureCloudWritable();
            string expectedUser = CurrentUserId;
            int revision = SourceRevision;
            SavedWorkSummary saved = !string.IsNullOrEmpty(existingId)
                ? await Client.UpdateRecordAsync(existingId, templateName, content, CancellationToken.None)
                : await Client.CreateRecordAsync(dimension, templateName, startDate, endDate, content, CancellationToken.None);
            if (disposed || revision != SourceRevision || !string.Equals(CurrentUserId, expectedUser, StringComparison.Ordinal)) return null;
            if (saved != null)
            {
                libraryRevision++;
                Store.ApplyUpsertedRecord(saved);
                LibraryOffline = false;
                StateChanged?.Invoke();
            }
            return saved;
        }

        internal async Task<SavedWorkSummary> UpdateRecordContentAsync(string recordId, string content)
        {
            EnsureCloudWritable();
            string expectedUser = CurrentUserId;
            int revision = SourceRevision;
            var saved = await Client.UpdateRecordAsync(recordId, "", content, CancellationToken.None);
            if (disposed || revision != SourceRevision || !string.Equals(CurrentUserId, expectedUser, StringComparison.Ordinal)) return null;
            if (saved != null)
            {
                libraryRevision++;
                Store.ApplyUpsertedRecord(saved);
                LibraryOffline = false;
                StateChanged?.Invoke();
            }
            return saved;
        }

        internal async Task DeleteRecordAsync(string recordId)
        {
            EnsureCloudWritable();
            string expectedUser = CurrentUserId;
            int revision = SourceRevision;
            await Client.DeleteRecordAsync(recordId, CancellationToken.None);
            if (disposed || revision != SourceRevision || !string.Equals(CurrentUserId, expectedUser, StringComparison.Ordinal)) return;
            libraryRevision++;
            Store.ApplyDeletedRecord(recordId);
            LibraryOffline = false;
            StateChanged?.Invoke();
        }

        internal async Task<SummaryTemplate> SaveCustomTemplateAsync(SummaryTemplate draft)
        {
            EnsureCloudWritable();
            string expectedUser = CurrentUserId;
            int revision = SourceRevision;
            string name = (draft?.Name ?? "").Trim();
            if (name.Length == 0) throw new InvalidOperationException("请填写模板名称。");
            var validSections = (draft.Sections ?? new List<SummaryTemplateSection>())
                .Where(s => !string.IsNullOrWhiteSpace(s.Heading))
                .ToList();
            if (validSections.Count == 0) throw new InvalidOperationException("请至少保留一个模块并填写模块名称。");

            var cleanDraft = draft.Clone();
            cleanDraft.Name = name;
            cleanDraft.Sections = validSections;

            SummaryTemplate saved = !string.IsNullOrEmpty(cleanDraft.Id)
                ? await Client.UpdateTemplateAsync(cleanDraft, CancellationToken.None)
                : await Client.CreateTemplateAsync(cleanDraft, CancellationToken.None);
            if (disposed || revision != SourceRevision || !string.Equals(CurrentUserId, expectedUser, StringComparison.Ordinal)) return null;
            if (saved != null)
            {
                libraryRevision++;
                Store.ApplyUpsertedTemplate(saved);
                LibraryOffline = false;
                StateChanged?.Invoke();
            }
            return saved;
        }

        internal async Task DeleteCustomTemplateAsync(string templateId)
        {
            EnsureCloudWritable();
            string expectedUser = CurrentUserId;
            int revision = SourceRevision;
            var defs = await Client.DeleteTemplateAsync(templateId, CancellationToken.None);
            if (disposed || revision != SourceRevision || !string.Equals(CurrentUserId, expectedUser, StringComparison.Ordinal)) return;
            libraryRevision++;
            Store.ApplyDeletedTemplate(templateId, defs);
            foreach (string dim in SummaryDimensions.All)
            {
                if (SelectedTemplates.TryGetValue(dim, out string cur) && cur == templateId)
                    SelectedTemplates[dim] = Store.GetDefaultTemplateId(dim);
            }
            LibraryOffline = false;
            StateChanged?.Invoke();
        }

        internal async Task SetDefaultTemplateAsync(string dimension, string templateId)
        {
            EnsureCloudWritable();
            string expectedUser = CurrentUserId;
            int revision = SourceRevision;
            var defs = await Client.SetDefaultTemplateAsync(dimension, templateId, CancellationToken.None);
            if (disposed || revision != SourceRevision || !string.Equals(CurrentUserId, expectedUser, StringComparison.Ordinal)) return;
            libraryRevision++;
            Store.ApplyDefaultTemplates(defs);
            SetActiveTemplate(dimension, templateId);
            LibraryOffline = false;
            StateChanged?.Invoke();
        }

        private void EnsureCloudWritable()
        {
            if (!IsSignedIn)
                throw new InvalidOperationException(IsIncognito ? "无痕模式下不可写入云端。" : "请先登录小羊账号后再保存到云端。");
        }

        private static void CancelLocal(DimensionDraftJob job)
        {
            var prev = job.CancelSource;
            job.CancelSource = null;
            if (prev != null)
            {
                try { prev.Cancel(); } catch { }
                prev.Dispose();
            }
        }

        public void Dispose()
        {
            disposed = true;
            clock.Stop();
            if (Cloud != null) Cloud.Changed -= OnCloudChanged;
            foreach (var job in Jobs.Values) CancelLocal(job);
        }
    }
}
