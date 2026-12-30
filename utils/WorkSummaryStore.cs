using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;

namespace KimNotes.utils
{
    /// <summary>
    /// Cloud-authoritative in-memory store backed by a lightweight per-user read-only snapshot cache.
    /// Signed-out and incognito sessions never write cache files to disk.
    /// </summary>
    internal sealed class WorkSummaryStore
    {
        private readonly object gate = new object();
        private string activeUserId;
        private Dictionary<string, string> defaultTemplates = BuiltInDefaults();
        private List<SummaryTemplate> customTemplates = new List<SummaryTemplate>();
        private List<SavedWorkSummary> histories = new List<SavedWorkSummary>();

        internal static string CacheDirectory => Path.Combine(Storage.Root, "summaries");

        internal static string CacheFilePathForUser(string userId)
        {
            if (string.IsNullOrEmpty(userId)) return null;
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(userId.Trim().ToLowerInvariant()));
                var sb = new StringBuilder(16);
                for (int i = 0; i < 8; i++) sb.Append(hash[i].ToString("x2"));
                return Path.Combine(CacheDirectory, "cache-" + sb.ToString() + ".json");
            }
        }

        private static Dictionary<string, string> BuiltInDefaults()
        {
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string dim in SummaryDimensions.All)
                dict[dim] = WorkSummaryTemplates.DefaultBuiltInId(dim);
            return dict;
        }

        private void NormalizeLocked()
        {
            if (defaultTemplates == null) defaultTemplates = BuiltInDefaults();
            if (customTemplates == null) customTemplates = new List<SummaryTemplate>();
            if (histories == null) histories = new List<SavedWorkSummary>();

            foreach (var t in customTemplates) t.IsBuiltIn = false;
            var validIds = new HashSet<string>(
                WorkSummaryTemplates.BuiltIn.Select(t => t.Id).Concat(customTemplates.Select(t => t.Id)),
                StringComparer.Ordinal);

            foreach (string dim in SummaryDimensions.All)
            {
                if (!defaultTemplates.TryGetValue(dim, out string id) || string.IsNullOrEmpty(id) || !validIds.Contains(id))
                    defaultTemplates[dim] = WorkSummaryTemplates.DefaultBuiltInId(dim);
            }
        }

        private void SaveReadOnlyCacheLocked()
        {
            if (Storage.Incognito || string.IsNullOrEmpty(activeUserId)) return;
            string path = CacheFilePathForUser(activeUserId);
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                var snapshot = new SummaryLibrarySnapshot
                {
                    DefaultTemplates = new Dictionary<string, string>(defaultTemplates, StringComparer.Ordinal),
                    CustomTemplates = customTemplates.Select(t => t.Clone()).ToList(),
                    Histories = histories.ToList()
                };
                Storage.WriteText(path, JsonConvert.SerializeObject(snapshot, Formatting.None));
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                // Read-only cache write failure must not block authoritative cloud state.
            }
        }

        internal void SwitchUserAndLoadCache(string userId)
        {
            lock (gate)
            {
                activeUserId = string.IsNullOrEmpty(userId) ? null : userId;
                defaultTemplates = BuiltInDefaults();
                customTemplates = new List<SummaryTemplate>();
                histories = new List<SavedWorkSummary>();

                if (Storage.Incognito || string.IsNullOrEmpty(activeUserId))
                    return;

                string path = CacheFilePathForUser(activeUserId);
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                    return;

                try
                {
                    var cached = Storage.ReadJson(path, () => new SummaryLibrarySnapshot(), restoreBackup: false);
                    if (cached != null)
                    {
                        defaultTemplates = cached.DefaultTemplates ?? BuiltInDefaults();
                        customTemplates = cached.CustomTemplates ?? new List<SummaryTemplate>();
                        histories = cached.Histories ?? new List<SavedWorkSummary>();
                        NormalizeLocked();
                    }
                }
                catch (Exception error) when (error is InvalidDataException || error is IOException || error is JsonException)
                {
                    defaultTemplates = BuiltInDefaults();
                    customTemplates = new List<SummaryTemplate>();
                    histories = new List<SavedWorkSummary>();
                }
            }
        }

        internal void ApplyCloudLibrary(string userId, SummaryLibrarySnapshot snapshot)
        {
            lock (gate)
            {
                var cached = activeUserId == userId
                    ? histories.Where(h => !h.PreviewOnly && !string.IsNullOrEmpty(h.Id)).ToLookup(h => h.Id)
                    : null;
                activeUserId = string.IsNullOrEmpty(userId) ? null : userId;
                if (snapshot == null)
                {
                    defaultTemplates = BuiltInDefaults();
                    customTemplates = new List<SummaryTemplate>();
                    histories = new List<SavedWorkSummary>();
                }
                else
                {
                    defaultTemplates = snapshot.DefaultTemplates != null
                        ? new Dictionary<string, string>(snapshot.DefaultTemplates, StringComparer.Ordinal)
                        : BuiltInDefaults();
                    customTemplates = snapshot.CustomTemplates != null
                        ? snapshot.CustomTemplates.Where(t => t != null).Select(t => t.Clone()).ToList()
                        : new List<SummaryTemplate>();
                    histories = snapshot.Histories != null
                        ? snapshot.Histories.Where(h => h != null).Select(h =>
                            h.PreviewOnly && cached != null
                                ? cached[h.Id].FirstOrDefault(old => old.SavedAtUtc == h.SavedAtUtc) ?? h : h)
                            .OrderByDescending(h => h.SavedAtUtc).ToList()
                        : new List<SavedWorkSummary>();
                }
                NormalizeLocked();
                SaveReadOnlyCacheLocked();
            }
        }

        internal void ApplyUpsertedRecord(SavedWorkSummary record)
        {
            if (record == null) return;
            lock (gate)
            {
                histories.RemoveAll(h => string.Equals(h.Id, record.Id, StringComparison.OrdinalIgnoreCase));
                histories.Insert(0, record);
                histories = histories.OrderByDescending(h => h.SavedAtUtc).ToList();
                SaveReadOnlyCacheLocked();
            }
        }

        internal void ApplyDeletedRecord(string recordId)
        {
            if (string.IsNullOrEmpty(recordId)) return;
            lock (gate)
            {
                histories.RemoveAll(h => string.Equals(h.Id, recordId, StringComparison.OrdinalIgnoreCase));
                SaveReadOnlyCacheLocked();
            }
        }

        internal void ApplyUpsertedTemplate(SummaryTemplate template)
        {
            if (template == null) return;
            lock (gate)
            {
                var copy = template.Clone();
                copy.IsBuiltIn = false;
                customTemplates.RemoveAll(t => string.Equals(t.Id, copy.Id, StringComparison.OrdinalIgnoreCase));
                customTemplates.Insert(0, copy);
                NormalizeLocked();
                SaveReadOnlyCacheLocked();
            }
        }

        internal void ApplyDeletedTemplate(string templateId, Dictionary<string, string> serverDefaults)
        {
            lock (gate)
            {
                customTemplates.RemoveAll(t => string.Equals(t.Id, templateId, StringComparison.OrdinalIgnoreCase));
                if (serverDefaults != null && serverDefaults.Count > 0)
                    defaultTemplates = new Dictionary<string, string>(serverDefaults, StringComparer.Ordinal);
                NormalizeLocked();
                SaveReadOnlyCacheLocked();
            }
        }

        internal void ApplyDefaultTemplates(Dictionary<string, string> serverDefaults)
        {
            if (serverDefaults == null) return;
            lock (gate)
            {
                defaultTemplates = new Dictionary<string, string>(serverDefaults, StringComparer.Ordinal);
                NormalizeLocked();
                SaveReadOnlyCacheLocked();
            }
        }

        internal IReadOnlyList<SummaryTemplate> AllTemplates()
        {
            lock (gate)
            {
                return WorkSummaryTemplates.BuiltIn
                    .Concat(customTemplates.Select(t => t.Clone()))
                    .ToList();
            }
        }

        internal IReadOnlyList<SummaryTemplate> TemplatesForStage(string stageDim) =>
            AllTemplates().Where(t => t.Dimension == stageDim).ToList();

        internal SummaryTemplate FindTemplate(string id) =>
            AllTemplates().FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.Ordinal));

        internal string GetDefaultTemplateId(string dimension)
        {
            lock (gate)
            {
                return defaultTemplates.TryGetValue(dimension, out string id)
                    ? id
                    : WorkSummaryTemplates.DefaultBuiltInId(dimension);
            }
        }

        internal SummaryTemplate GetDefaultTemplate(string dimension)
        {
            string id = GetDefaultTemplateId(dimension);
            return FindTemplate(id)
                ?? TemplatesForStage(dimension).FirstOrDefault()
                ?? WorkSummaryTemplates.BuiltIn[0];
        }

        internal IReadOnlyList<SavedWorkSummary> ListHistories(string _ = null)
        {
            lock (gate)
            {
                return histories.OrderByDescending(h => h.SavedAtUtc).ToList();
            }
        }

        internal IReadOnlyList<SavedWorkSummary> FindForPeriod(string _, string dimension, string startDate, string endDate) =>
            ListHistories()
                .Where(h => h.Dimension == dimension && h.StartDate == startDate && h.EndDate == endDate)
                .ToList();
    }
}
