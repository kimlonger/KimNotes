using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using KimNotes.utils;
using Newtonsoft.Json;

namespace KimNotes.Windows.Runtime
{
    internal sealed class SettingsActivity : IDisposable
    {
        [JsonObject(MemberSerialization.OptIn)]
        internal sealed class Notice
        {
            [JsonProperty("id", Required = Required.Always)] public string Id { get; private set; }
            [JsonProperty("title", Required = Required.Always)] public string Title { get; private set; }
            [JsonProperty("body", Required = Required.Always)] public string Detail { get; private set; }
            [JsonProperty("publishedAt", Required = Required.Always)] public DateTimeOffset PublishedAt { get; private set; }
            internal DateTime LocalTime => PublishedAt.LocalDateTime;
            internal bool Unread { get; set; }
        }

        private class Feed
        {
            [JsonProperty("announcements", Required = Required.Always)]
            public List<Notice> Announcements { get; set; } = new List<Notice>();
        }

        private sealed class Inbox : Feed
        {
            public HashSet<string> Read { get; set; } = new HashSet<string>();
            public HashSet<string> Dismissed { get; set; } = new HashSet<string>();
        }

        private readonly string inboxPath = Path.Combine(Storage.Root, "announcements.json");
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private Inbox inbox;
        private List<Notice> visible;
        private bool privateMode;
        private bool fetching;
        private DateTime nextFetchUtc;
        private string seenUpdate;

        internal SettingsActivity() => ApplyPrivacyMode();

        internal static string InstalledVersion => typeof(App).Assembly.GetName().Version.ToString(3);
        internal IReadOnlyList<Notice> Notices => visible;
        internal int UnreadCount => visible.Count(notice => notice.Unread);
        internal bool HasCheckedVersion { get; private set; }
        internal string AvailableVersion { get; private set; }
        internal bool HasUnseenUpdate => AvailableVersion != null && !SameVersion(seenUpdate, AvailableVersion);
        internal event Action Changed;

        internal void ApplyPrivacyMode()
        {
            if (inbox != null && privateMode == Storage.Incognito) return;
            privateMode = Storage.Incognito;
            nextFetchUtc = DateTime.MinValue;
            try
            {
                inbox = privateMode ? new Inbox() : Storage.ReadJson(inboxPath, () => new Inbox());
                Validate(inbox);
                if (inbox.Read == null || inbox.Dismissed == null) throw new InvalidDataException("公告状态无效。");
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is JsonException || error is InvalidDataException)
            {
                Program.LogError(error);
                inbox = new Inbox();
            }
            RebuildList();
            Changed?.Invoke();
        }

        private static readonly HttpClient AnnouncementClient = new HttpClient(
            new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(10),
            MaxResponseContentBufferSize = 2 * 1024 * 1024
        };

        internal async Task RefreshAnnouncementsAsync()
        {
            var api = DesktopEndpoints.ApiBase;
            var website = DesktopEndpoints.WebsiteRoot;
            if ((api == null && website == null) || lifetime.IsCancellationRequested || fetching || DateTime.UtcNow < nextFetchUtc) return;
            fetching = true;
            var target = inbox;
            nextFetchUtc = DateTime.UtcNow.AddMinutes(1);
            try
            {
                string contents = await DownloadAnnouncements(AnnouncementClient, api, website, lifetime.Token);
                if (!lifetime.IsCancellationRequested && target == inbox)
                    ApplyAnnouncements(contents);
            }
            catch (Exception error) when (error is HttpRequestException || error is OperationCanceledException ||
                error is IOException || error is JsonException || error is InvalidDataException)
            {
                // Keep the last successful inbox available offline.
                System.Diagnostics.Trace.TraceWarning("公告刷新失败：" + error.GetType().Name);
            }
            finally { fetching = false; }
        }

        private static async Task<string> DownloadAnnouncements(HttpClient client, Uri api, Uri website, CancellationToken cancel)
        {
            if (api != null)
            {
                using (var request = new HttpRequestMessage(HttpMethod.Get, new Uri(api, "announcements")))
                {
                    var reported = NoteClientActivity.Attach(request, false);
                    using (var response = await client.SendAsync(request, cancel))
                    {
                        if (website == null || (response.StatusCode != HttpStatusCode.NotFound && response.StatusCode != HttpStatusCode.NotImplemented))
                        {
                            response.EnsureSuccessStatusCode();
                            reported?.Invoke();
                            return await response.Content.ReadAsStringAsync();
                        }
                    }
                }
            }
            using (var response = await client.GetAsync(new Uri(website, "announcements.json"), cancel))
            {
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStringAsync();
            }
        }

        private static void Validate(Feed feed)
        {
            if (feed?.Announcements == null || feed.Announcements.Count > 40)
                throw new InvalidDataException("公告清单无效。");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var notice in feed.Announcements)
                if (notice == null || string.IsNullOrWhiteSpace(notice.Id) || notice.Id.Length > 96 || !ids.Add(notice.Id) ||
                    string.IsNullOrWhiteSpace(notice.Title) || notice.Title.Length > 120 ||
                    string.IsNullOrWhiteSpace(notice.Detail) || notice.Detail.Length > 8000 || notice.PublishedAt == default)
                    throw new InvalidDataException("公告条目无效。");
        }

        internal void ApplyAnnouncements(string json)
        {
            var feed = JsonConvert.DeserializeObject<Feed>(json);
            Validate(feed);
            var current = feed.Announcements.Where(item => item.PublishedAt <= DateTimeOffset.UtcNow)
                .OrderByDescending(item => item.PublishedAt).ThenBy(item => item.Id, StringComparer.Ordinal).ToList();
            if (current.Count == inbox.Announcements.Count && current.Zip(inbox.Announcements, (a, b) =>
                a.Id == b.Id && a.Title == b.Title && a.Detail == b.Detail && a.PublishedAt == b.PublishedAt).All(equal => equal)) return;
            inbox.Announcements = current;
            var activeIds = new HashSet<string>(current.Select(a => a.Id), StringComparer.Ordinal);
            inbox.Read.IntersectWith(activeIds);
            inbox.Dismissed.IntersectWith(activeIds);
            UpdateInbox();
        }

        internal void MarkRead(string id)
        {
            if (!visible.Any(n => n.Id == id && n.Unread) || !inbox.Read.Add(id)) return;
            UpdateInbox();
        }

        internal void MarkRead()
        {
            if (UnreadCount == 0) return;
            inbox.Read.UnionWith(visible.Select(n => n.Id));
            UpdateInbox();
        }

        internal void Clear()
        {
            if (visible.Count == 0) return;
            inbox.Dismissed.UnionWith(visible.Select(n => n.Id));
            UpdateInbox();
        }

        private void RebuildList()
        {
            visible = inbox.Announcements.Where(n => !inbox.Dismissed.Contains(n.Id)).ToList();
            foreach (var item in visible) item.Unread = !inbox.Read.Contains(item.Id);
        }

        private void UpdateInbox()
        {
            RebuildList();
            if (!privateMode)
            {
                try { Storage.WriteText(inboxPath, JsonConvert.SerializeObject(inbox)); }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
                { Program.LogError(error); }
            }
            Changed?.Invoke();
        }

        internal void RecordUpdateCheck(string version)
        {
            var available = UpdateNotice.IsNewer(version, InstalledVersion) ? version : null;
            if (HasCheckedVersion && SameVersion(AvailableVersion, available)) return;
            HasCheckedVersion = true;
            AvailableVersion = available;
            Changed?.Invoke();
        }

        internal void SeeUpdate()
        {
            if (!HasUnseenUpdate) return;
            seenUpdate = AvailableVersion;
            Changed?.Invoke();
        }

        public void Dispose()
        {
            lifetime.Cancel();
            lifetime.Dispose();
        }

        private static bool SameVersion(string first, string second) => first == null || second == null
            ? first == second : !UpdateNotice.IsNewer(first, second) && !UpdateNotice.IsNewer(second, first);
    }
}
