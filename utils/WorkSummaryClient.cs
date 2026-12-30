using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace KimNotes.utils
{
    internal sealed class WorkSummaryJobResponse
    {
        public SummaryJobState Job { get; set; }
        public SummaryQuotaSnapshot Quota { get; set; }
    }

    internal sealed class SummaryLibrarySnapshot
    {
        public Dictionary<string, string> DefaultTemplates { get; set; } = new Dictionary<string, string>();
        public List<SummaryTemplate> CustomTemplates { get; set; } = new List<SummaryTemplate>();
        public List<SavedWorkSummary> Histories { get; set; } = new List<SavedWorkSummary>();
    }

    internal sealed class WorkSummaryClient
    {
        private readonly CloudSync cloud;

        internal WorkSummaryClient(CloudSync cloud)
        {
            this.cloud = cloud;
        }

        internal bool IsSignedIn => cloud?.CanUseWorkSummary == true;
        internal string CurrentUserId => cloud?.Session?.UserId;

        internal async Task<SummaryQuotaSnapshot> GetQuotaAsync(CancellationToken cancel)
        {
            var json = await cloud.WorkSummaryRequest(HttpMethod.Get, "/summaries/quota", null, cancel);
            var quota = ParseQuota(json["quota"] as JObject);
            quota.GenerationAvailable = json.Value<bool?>("generationAvailable") ?? true;
            quota.JobRecovery = json.Value<bool?>("jobRecovery") ?? false;
            return quota;
        }

        internal async Task<WorkSummaryJobResponse> CreateJobAsync(
            string dimension,
            string startDate,
            string endDate,
            SummaryTemplate template,
            IReadOnlyList<(string Date, string Text, int ImageCount)> notes,
            IReadOnlyList<(string Status, string Date, string Text)> todos,
            string supplement,
            IReadOnlyList<SummaryCompressedImage> images,
            string requestId, CancellationToken cancel)
        {
            var body = new
            {
                dimension,
                startDate,
                endDate,
                template = new
                {
                    name = template.Name,
                    sections = template.Sections.Select(s => new
                    {
                        heading = s.Heading,
                        format = s.Format,
                        tip = s.Tip ?? ""
                    }).ToArray()
                },
                notes = notes.Select(n => new { date = n.Date, text = n.Text ?? "", imageCount = n.ImageCount }).ToArray(),
                todos = todos.Select(t => new { status = t.Status, date = t.Date ?? "", text = t.Text ?? "" }).ToArray(),
                supplement = supplement ?? "",
                images = (images ?? Array.Empty<SummaryCompressedImage>())
                    .Select(img => new { mimeType = img.MimeType, base64 = img.Base64, noteIndex = img.NoteIndex })
                    .ToArray()
            };
            var request = JObject.FromObject(body);
            if (!string.IsNullOrEmpty(requestId)) request["requestId"] = requestId;
            var json = await cloud.WorkSummaryRequest(HttpMethod.Post, "/summaries/jobs", request, cancel);
            return ParseJobResponse(json);
        }

        internal async Task<WorkSummaryJobResponse> GetJobAsync(string jobId, CancellationToken cancel)
        {
            if (!Guid.TryParse(jobId, out var g))
                throw new ArgumentException("任务编号无效。", nameof(jobId));
            var json = await cloud.WorkSummaryRequest(HttpMethod.Get, "/summaries/jobs/" + g.ToString("D"), null, cancel);
            return ParseJobResponse(json);
        }

        internal async Task<WorkSummaryJobResponse> CancelJobAsync(string jobId, CancellationToken cancel)
        {
            if (!Guid.TryParse(jobId, out var g))
                throw new ArgumentException("任务编号无效。", nameof(jobId));
            var json = await cloud.WorkSummaryRequest(HttpMethod.Delete, "/summaries/jobs/" + g.ToString("D"), null, cancel);
            return ParseJobResponse(json);
        }

        internal async Task<SummaryLibrarySnapshot> GetLibraryAsync(CancellationToken cancel)
        {
            JObject json;
            try { json = await cloud.WorkSummaryRequest(HttpMethod.Get, "/summaries/library/index", null, cancel); }
            catch (CloudApiException e) when (e.Status == 404)
            {
                json = await cloud.WorkSummaryRequest(HttpMethod.Get, "/summaries/library", null, cancel);
            }
            if (!(json?["histories"] is JArray) || !(json["customTemplates"] is JArray))
                throw new System.IO.InvalidDataException("总结列表加载不完整，已保留缓存。");
            return ParseLibrary(json);
        }

        internal async Task<HashSet<string>> SearchRecordsAsync(string query, CancellationToken cancel)
        {
            var json = await cloud.WorkSummaryRequest(HttpMethod.Post, "/summaries/records/search", new { query }, cancel);
            if (!(json?["ids"] is JArray ids))
                throw new System.IO.InvalidDataException("无法获取全文搜索结果。");
            return new HashSet<string>(ids.Values<string>(), StringComparer.OrdinalIgnoreCase);
        }

        internal async Task<SavedWorkSummary> GetRecordAsync(string recordId, CancellationToken cancel)
        {
            string id = Guid.Parse(recordId).ToString("D");
            var json = await cloud.WorkSummaryRequest(HttpMethod.Get, "/summaries/records/" + id, null, cancel);
            var record = ParseRecord(json?["record"] as JObject);
            if (record?.Id != id || record.PreviewOnly || string.IsNullOrWhiteSpace(record.Content))
                throw new System.IO.InvalidDataException("无法读取完整总结，请稍后再试。");
            return record;
        }

        internal async Task<SavedWorkSummary> CreateRecordAsync(
            string dimension, string templateName, string startDate, string endDate, string content, CancellationToken cancel)
        {
            var body = new { dimension, templateName, startDate, endDate, content = content ?? "" };
            var json = await cloud.WorkSummaryRequest(HttpMethod.Post, "/summaries/records", body, cancel);
            return ParseRecord(json?["record"] as JObject);
        }

        internal async Task<SavedWorkSummary> UpdateRecordAsync(
            string recordId, string templateName, string content, CancellationToken cancel)
        {
            if (!Guid.TryParse(recordId, out var g))
                throw new ArgumentException("记录编号无效。", nameof(recordId));
            var body = new { templateName = templateName ?? "", content = content ?? "" };
            var json = await cloud.WorkSummaryRequest(HttpMethod.Put, "/summaries/records/" + g.ToString("D"), body, cancel);
            return ParseRecord(json?["record"] as JObject);
        }

        internal async Task DeleteRecordAsync(string recordId, CancellationToken cancel)
        {
            if (!Guid.TryParse(recordId, out var g))
                throw new ArgumentException("记录编号无效。", nameof(recordId));
            await cloud.WorkSummaryRequest(HttpMethod.Delete, "/summaries/records/" + g.ToString("D"), null, cancel);
        }

        internal async Task<SummaryTemplate> CreateTemplateAsync(SummaryTemplate draft, CancellationToken cancel)
        {
            var body = new
            {
                dimension = draft.Dimension,
                name = (draft.Name ?? "").Trim(),
                sections = (draft.Sections ?? new List<SummaryTemplateSection>()).Select(s => new
                {
                    heading = (s.Heading ?? "").Trim(),
                    format = string.IsNullOrEmpty(s.Format) ? SummaryFormats.Numbered : s.Format,
                    tip = (s.Tip ?? "").Trim()
                }).ToArray()
            };
            var json = await cloud.WorkSummaryRequest(HttpMethod.Post, "/summaries/templates", body, cancel);
            return ParseTemplate(json?["template"] as JObject);
        }

        internal async Task<SummaryTemplate> UpdateTemplateAsync(SummaryTemplate draft, CancellationToken cancel)
        {
            if (!Guid.TryParse(draft?.Id, out var g))
                throw new ArgumentException("模板编号无效。", nameof(draft));
            var body = new
            {
                dimension = draft.Dimension,
                name = (draft.Name ?? "").Trim(),
                sections = (draft.Sections ?? new List<SummaryTemplateSection>()).Select(s => new
                {
                    heading = (s.Heading ?? "").Trim(),
                    format = string.IsNullOrEmpty(s.Format) ? SummaryFormats.Numbered : s.Format,
                    tip = (s.Tip ?? "").Trim()
                }).ToArray()
            };
            var json = await cloud.WorkSummaryRequest(HttpMethod.Put, "/summaries/templates/" + g.ToString("D"), body, cancel);
            return ParseTemplate(json?["template"] as JObject);
        }

        internal async Task<Dictionary<string, string>> DeleteTemplateAsync(string templateId, CancellationToken cancel)
        {
            if (!Guid.TryParse(templateId, out var g))
                throw new ArgumentException("模板编号无效。", nameof(templateId));
            var json = await cloud.WorkSummaryRequest(HttpMethod.Delete, "/summaries/templates/" + g.ToString("D"), null, cancel);
            return ParseDefaultTemplates(json?["defaultTemplates"] as JObject);
        }

        internal async Task<Dictionary<string, string>> SetDefaultTemplateAsync(string dimension, string templateId, CancellationToken cancel)
        {
            var body = new { dimension, templateId };
            var json = await cloud.WorkSummaryRequest(HttpMethod.Put, "/summaries/preferences/default-template", body, cancel);
            return ParseDefaultTemplates(json?["defaultTemplates"] as JObject);
        }

        private static SummaryLibrarySnapshot ParseLibrary(JObject json)
        {
            var snap = new SummaryLibrarySnapshot
            {
                DefaultTemplates = ParseDefaultTemplates(json?["defaultTemplates"] as JObject)
            };
            if (json?["customTemplates"] is JArray tArr)
            {
                foreach (var token in tArr.OfType<JObject>())
                {
                    var tpl = ParseTemplate(token);
                    if (tpl != null) snap.CustomTemplates.Add(tpl);
                }
            }
            if (json?["histories"] is JArray hArr)
            {
                foreach (var token in hArr.OfType<JObject>())
                {
                    var rec = ParseRecord(token);
                    if (rec != null) snap.Histories.Add(rec);
                }
            }
            return snap;
        }

        private static Dictionary<string, string> ParseDefaultTemplates(JObject obj)
        {
            var defs = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string dim in SummaryDimensions.All)
                defs[dim] = obj?.Value<string>(dim) ?? WorkSummaryTemplates.DefaultBuiltInId(dim);
            return defs;
        }

        private static SummaryTemplate ParseTemplate(JObject obj)
        {
            if (obj == null) return null;
            var sections = new List<SummaryTemplateSection>();
            if (obj["sections"] is JArray sArr)
            {
                foreach (var sObj in sArr.OfType<JObject>())
                {
                    sections.Add(new SummaryTemplateSection
                    {
                        Heading = sObj.Value<string>("heading") ?? "",
                        Format = sObj.Value<string>("format") ?? SummaryFormats.Numbered,
                        Tip = sObj.Value<string>("tip") ?? ""
                    });
                }
            }
            return new SummaryTemplate
            {
                Id = obj.Value<string>("id"),
                Dimension = obj.Value<string>("dimension") ?? SummaryDimensions.Weekly,
                Name = obj.Value<string>("name") ?? "",
                IsBuiltIn = false,
                Sections = sections
            };
        }

        private static SavedWorkSummary ParseRecord(JObject obj)
        {
            if (obj == null) return null;
            var savedAt = obj["savedAtUtc"]?.ToObject<DateTime?>() ?? DateTime.UtcNow;
            if (savedAt.Kind == DateTimeKind.Unspecified)
                savedAt = DateTime.SpecifyKind(savedAt, DateTimeKind.Utc);
            return new SavedWorkSummary
            {
                Id = obj.Value<string>("id"),
                UserId = obj.Value<string>("userId"),
                Dimension = obj.Value<string>("dimension") ?? SummaryDimensions.Weekly,
                TemplateName = obj.Value<string>("templateName") ?? "",
                StartDate = obj.Value<string>("startDate") ?? "",
                EndDate = obj.Value<string>("endDate") ?? "",
                SavedAtUtc = savedAt.ToUniversalTime(),
                PreviewOnly = obj.Value<bool?>("previewOnly") ?? false,
                Content = obj.Value<string>("content") ?? ""
            };
        }

        internal static SummaryQuotaSnapshot TryExtractQuotaFromError(CloudApiException error)
        {
            var qObj = error?.Payload?["quota"] as JObject;
            return qObj != null ? ParseQuota(qObj) : null;
        }

        internal static WorkSummaryJobResponse ParseJobResponse(JObject json)
        {
            var jobObj = json?["job"] as JObject;
            var quotaObj = json?["quota"] as JObject;
            return new WorkSummaryJobResponse
            {
                Job = jobObj == null ? null : new SummaryJobState
                {
                    Id = jobObj.Value<string>("id"),
                    Dimension = jobObj.Value<string>("dimension"),
                    Status = jobObj.Value<string>("status"),
                    Result = jobObj.Value<string>("result") ?? "",
                    ErrorCode = jobObj.Value<string>("errorCode") ?? "",
                    ErrorMessage = jobObj.Value<string>("errorMessage") ?? "",
                    CostPool = jobObj.Value<string>("costPool") ?? "",
                    CostType = jobObj.Value<string>("costType") ?? "",
                    Refunded = jobObj.Value<bool?>("refunded") ?? false
                },
                Quota = quotaObj == null ? null : ParseQuota(quotaObj)
            };
        }

        internal static SummaryQuotaSnapshot ParseQuota(JObject obj)
        {
            if (obj == null) return new SummaryQuotaSnapshot();
            SummaryQuotaPool Pool(string key, int defaultCycle)
            {
                var p = obj[key] as JObject;
                return p == null
                    ? new SummaryQuotaPool { Available = 1, CycleDays = defaultCycle }
                    : new SummaryQuotaPool
                    {
                        Available = p.Value<int?>("available") ?? 1,
                        CycleDays = p.Value<int?>("cycleDays") ?? defaultCycle,
                        ResetOn = p.Value<string>("resetOn")
                    };
            }
            return new SummaryQuotaSnapshot
            {
                Today = obj.Value<string>("today") ?? DateTime.Today.ToString("yyyy-MM-dd"),
                Daily = Pool("daily", 1),
                Weekly = Pool("weekly", 6),
                Monthly = Pool("monthly", 25),
                Bonus = obj.Value<int?>("bonus") ?? 0
            };
        }
    }
}
