using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KimNotes.utils;
using Newtonsoft.Json;

namespace KimNotes.Windows.Summary
{
    // Only the lookup key and presentation metadata survive a restart. Never cache
    // raw notes, images, prompts, or access tokens in the pending-task file.
    internal sealed class SummaryTicket
    {
        public string Id, Dimension, StartIso, EndIso, TemplateId, TemplateName;
        public bool CancelRequested;
        [JsonIgnore] internal string FileName;
        [JsonIgnore] internal bool Submitted;

        internal static string FileFor(string user, string dimension, string notes, string todos)
        {
            string key = CloudStore.Hash(Encoding.UTF8.GetBytes(string.Join("\n", user, notes, todos, dimension)));
            return Path.Combine(WorkSummaryStore.CacheDirectory, "job-" + key + ".json");
        }

        internal void Write() => Storage.Write(FileName, temp =>
            File.WriteAllText(temp, JsonConvert.SerializeObject(this)), keepBackup: false);

        internal static SummaryTicket Load(string path, string dimension)
        {
            if (!File.Exists(path)) return null;
            var ticket = JsonConvert.DeserializeObject<SummaryTicket>(File.ReadAllText(path));
            if (ticket?.Dimension != dimension || !Guid.TryParse(ticket.Id, out _))
                throw new InvalidDataException("待查询的总结任务信息不完整。");
            ticket.FileName = path;
            ticket.Submitted = true;
            return ticket;
        }

        // Do not overwrite the last successful lookup when a replacement is
        // still pending. A failed replacement must leave that result recoverable.
        internal string KeepResult(string destination)
        {
            if (FileName == destination) return destination;
            try
            {
                if (File.Exists(destination)) File.Replace(FileName, destination, null);
                else File.Move(FileName, destination);
                return destination;
            }
            catch (Exception error)
            {
                Program.LogError(error);
                return FileName;
            }
        }

        internal static void Clear(string file)
        {
            if (string.IsNullOrEmpty(file)) return;
            try { File.Delete(file); }
            catch (Exception error) { Program.LogError(error); }
        }
    }

    internal sealed partial class WorkSummarySession
    {
        private string TicketPath(string dim) =>
            SummaryTicket.FileFor(CurrentUserId, dim, sourceContext.Notes, sourceContext.Todos);

        internal void ResumePendingJobs()
        {
            if (!IsSignedIn || disposed) return;
            foreach (var dim in SummaryDimensions.All)
            {
                var job = Jobs[dim];
                if (job.Running || job.ResultTicket != null || job.Dirty) continue;
                try
                {
                    string path = TicketPath(dim);
                    job.Pending = job.Pending ?? SummaryTicket.Load(path, dim)
                        ?? SummaryTicket.Load(Path.ChangeExtension(path, "result.json"), dim);
                    if (job.Pending != null) ResumeGeneration(dim);
                }
                catch (Exception error) { Program.LogError(error); }
            }
        }

        internal void ResumeGeneration(string dimension)
        {
            var job = Jobs[dimension];
            if (job.Running || job.Pending == null || !IsSignedIn || disposed) return;
            BeginAttempt(job);
            _ = FollowJobAsync(job, job.Pending, CurrentUserId, null);
        }

        private void BeginAttempt(DimensionDraftJob job)
        {
            CancelLocal(job);
            job.CancelSource = new CancellationTokenSource();
            job.Running = true;
            job.Phase = job.Pending.CancelRequested ? "canceling" : "queued";
            job.Seconds = 0;
            if (!clock.IsEnabled) clock.Start();
            StateChanged?.Invoke();
        }

        internal void StartGeneration(SummaryMaterials materials, SummaryTemplate template,
            IReadOnlyList<SummarySourceNote> selectedNotes, IReadOnlyList<SummarySourceTodo> selectedTodos)
        {
            var (dimension, startDate, endDate) = materials.Scope;
            var job = Jobs[dimension];
            if (disposed || !IsSignedIn || !GenerationAvailable || job.Running || job.Pending != null) return;
            var ticket = new SummaryTicket
            {
                Dimension = dimension, StartIso = WorkSummaryRanges.FormatIso(startDate), EndIso = WorkSummaryRanges.FormatIso(endDate),
                TemplateId = template.Id, TemplateName = template.Name, FileName = TicketPath(dimension)
            };
            // Snapshot the selected scope before events, navigation or background image processing.
            var supplement = materials.Supplement;
            var now = DateTime.Now;
            var notes = selectedNotes.Select(n => (n.DateIso, materials.EffectiveNoteText(n), materials.EffectiveNoteImageCount(n))).ToList();
            var todos = selectedTodos.Select(t =>
            {
                string status = materials.EffectiveTodoStatus(t, now);
                return (status, date: t.DateForStatus(status), materials.EffectiveTodoText(t));
            }).ToList();
            var imagesFrom = selectedNotes.ToList();
            var overrides = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in selectedNotes)
                if (materials.NoteOverrides.TryGetValue(n.Key, out var entry) && entry?.Rtf != null)
                    overrides[n.Key] = entry.Rtf;
            var tpl = template.Clone();
            materials.Submitted = job.Pending = ticket;
            string user = CurrentUserId;
            BeginAttempt(job);
            _ = FollowJobAsync(job, ticket, user, async token =>
            {
                var images = await Task.Run(() => WorkSummaryCollector.ExtractCompressedImages(imagesFrom, overrides), token);
                token.ThrowIfCancellationRequested();
                if (!IsCurrent(job, ticket, user)) throw new OperationCanceledException();
                if (images.Count != Math.Min(WorkSummaryCollector.MaxTotalImages, notes.Sum(n => n.Item3)))
                    throw new InvalidDataException("有图片读取失败，请检查所选便签后再生成。");
                if (SupportsRecovery)
                {
                    ticket.Id = Guid.NewGuid().ToString("D");
                    try { ticket.Write(); }
                    catch { ticket.Id = null; throw; }
                }
                ticket.Submitted = true;
                return await Client.CreateJobAsync(dimension, ticket.StartIso, ticket.EndIso, tpl, notes, todos,
                    supplement ?? "", images, ticket.Id, token);
            });
        }

        private bool IsCurrent(DimensionDraftJob job, SummaryTicket ticket, string user) =>
            !disposed && IsSignedIn && CurrentUserId == user && ReferenceEquals(Jobs[ticket.Dimension], job)
            && ReferenceEquals(job.Pending, ticket);

        // Once a POST may have reached the server, only GET/DELETE the same ID.
        // Neither a lost response nor pressing "继续查询" starts a second billable job.
        private async Task FollowJobAsync(DimensionDraftJob job, SummaryTicket ticket, string user,
            Func<CancellationToken, Task<WorkSummaryJobResponse>> submit)
        {
            var token = job.CancelSource.Token;
            int attempts = 0;
            bool first = true;
            while (IsCurrent(job, ticket, user))
            {
                bool creating = first && submit != null;
                first = false;
                try
                {
                    WorkSummaryJobResponse response;
                    if (creating)
                    {
                        var submitNow = submit;
                        submit = null;
                        response = await submitNow(token);
                    }
                    else if (ticket.CancelRequested) response = await Client.CancelJobAsync(ticket.Id, token);
                    else response = await Client.GetJobAsync(ticket.Id, token);
                    if (!IsCurrent(job, ticket, user)) return;
                    var state = response?.Job;
                    if (state == null || state.Dimension != ticket.Dimension || !Guid.TryParse(state.Id, out _) ||
                        (ticket.Id != null && ticket.Id != state.Id)) throw new IOException("任务信息与请求不符。");
                    if (ticket.Id == null)
                    {
                        ticket.Id = state.Id;
                        ticket.Write();
                    }
                    if (response.Quota != null) Quota = response.Quota;
                    if (ApplyJobState(job, ticket, state)) return;
                    attempts = 0;
                    if (ticket.CancelRequested && creating) continue;
                    await Task.Delay(job.Seconds < 10 ? 1200 : 2500, token);
                }
                catch (Exception e)
                {
                    if (!IsCurrent(job, ticket, user) || token.IsCancellationRequested) return;
                    var api = e as CloudApiException;
                    if (api != null) Quota = WorkSummaryClient.TryExtractQuotaFromError(api) ?? Quota;
                    bool rejected = creating && api != null && api.Status >= 400 && api.Status < 500 && api.Status != 408;
                    if (ticket.Id == null || rejected || (creating && e is InvalidDataException))
                    {
                        FinishAttempt(job, ticket, e.Message, true);
                        return;
                    }
                    if (++attempts >= 4)
                    {
                        if (api?.Status == 404 && api.Code == "not_found")
                            FinishAttempt(job, ticket, "未找到该任务，请核对剩余次数。", true);
                        else
                        {
                            CancelLocal(job);
                            job.Running = false;
                            job.Phase = "retry";
                            StateChanged?.Invoke();
                            NotificationRaised?.Invoke(ticket, "未确认生成状态，联网后可继续查询。", true);
                        }
                        return;
                    }
                    try { await Task.Delay(1000 * attempts, token); }
                    catch (OperationCanceledException) { return; }
                }
            }
        }

        private bool ApplyJobState(DimensionDraftJob job, SummaryTicket ticket, SummaryJobState state)
        {
            switch (state.Status)
            {
                case "succeeded":
                    // Keep the previous draft and its dates untouched until a new result really exists.
                    if (string.IsNullOrWhiteSpace(state.Result)) throw new IOException("未收到完整的总结。");
                    job.StartIso = ticket.StartIso;
                    job.EndIso = ticket.EndIso;
                    job.TemplateId = ticket.TemplateId;
                    job.TemplateName = ticket.TemplateName;
                    job.SavedId = null;
                    job.Dirty = true;
                    job.UserEdited = false;
                    job.Result = state.Result;
                    job.ResultTicket = ticket.KeepResult(Path.ChangeExtension(TicketPath(ticket.Dimension), "result.json"));
                    FinishAttempt(job, ticket, SummaryDimensions.Label(ticket.Dimension) + "已生成", false);
                    return true;
                case "canceled":
                    FinishAttempt(job, ticket, state.Refunded ? "已取消生成，次数已退回" : "已取消生成，次数未退回", true);
                    return true;
                case "failed":
                    FinishAttempt(job, ticket, string.IsNullOrEmpty(state.ErrorMessage) ? "生成未完成，请稍后重试。" : state.ErrorMessage, true);
                    return true;
                case "queued":
                case "running":
                case "fallback":
                    string phase = ticket.CancelRequested ? "canceling" : state.Status;
                    if (job.Phase != phase) { job.Phase = phase; StateChanged?.Invoke(); }
                    return false;
                default: throw new IOException("未知的生成状态。");
            }
        }

        private void FinishAttempt(DimensionDraftJob job, SummaryTicket ticket, string message, bool failed)
        {
            if (failed && ticket.Id != null) SummaryTicket.Clear(ticket.FileName);
            job.Running = false;
            job.Pending = null;
            job.Phase = failed ? "error" : "done";
            CancelLocal(job);
            StateChanged?.Invoke();
            NotificationRaised?.Invoke(ticket, message, failed);
        }

        internal void CancelGeneration(string dimension)
        {
            var job = Jobs[dimension];
            var ticket = job.Pending;
            if (ticket == null || ticket.CancelRequested) return;
            if (!ticket.Submitted)
            {
                FinishAttempt(job, ticket, "已取消，任务未提交", true);
                return;
            }
            ticket.CancelRequested = true;
            if (ticket.Id != null)
            {
                try { ticket.Write(); }
                catch (Exception error) { Program.LogError(error); }
            }
            job.Phase = "canceling";
            StateChanged?.Invoke();
            if (!job.Running) ResumeGeneration(dimension);
        }
    }
}
