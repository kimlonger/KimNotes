using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace KimNotes.utils
{
    internal static class UpdateNotice
    {
        internal static Uri VersionUrl => DesktopEndpoints.WebsiteRoot == null ? null : new Uri(DesktopEndpoints.WebsiteRoot, "update.json");
        internal static string DownloadPage => DesktopEndpoints.WebsiteRoot?.AbsoluteUri;

        internal static bool IsNewer(string candidate, string current)
        {
            if (!Version.TryParse(candidate, out var a) || !Version.TryParse(current, out var b)) return false;
            return Normalize(a).CompareTo(Normalize(b)) > 0;
        }
        internal static bool IsSkipped(string candidate, string skipped)
        {
            if (!Version.TryParse(candidate, out var candidateVersion) || !Version.TryParse(skipped, out var skippedVersion)) return false;
            return Normalize(candidateVersion).CompareTo(Normalize(skippedVersion)) <= 0;
        }

        internal static bool ShouldNotify(string candidate, string current, string skipped, string lastVersion, string lastDate, string today)
        {
            if (!IsNewer(candidate, current) || IsSkipped(candidate, skipped)) return false;
            // Treat 1.2.3 and 1.2.3.0 as the same version, even if the server changes formatting.
            bool sameVersion = Version.TryParse(candidate, out var candidateVersion) &&
                Version.TryParse(lastVersion, out var previousVersion) &&
                Normalize(candidateVersion).Equals(Normalize(previousVersion));
            return !sameVersion || !string.Equals(lastDate, today, StringComparison.Ordinal);
        }
        private static Version Normalize(Version v) => new Version(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

        internal static async Task<string> FetchVersionAsync() =>
            (await FetchReleaseAsync().ConfigureAwait(false)).Version;

        private static readonly HttpClient ReleaseClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(10),
            MaxResponseContentBufferSize = 16384
        };

        internal static async Task<(string Version, IReadOnlyList<string> Summary)> FetchReleaseAsync()
        {
            var url = VersionUrl;
            if (url == null) throw new InvalidOperationException("本构建未配置更新地址。");
            using (var response = await ReleaseClient.GetAsync(url).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                return ParseRelease(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
            }
        }
        internal static string ParseVersion(string body) => ReadVersion(JObject.Parse(body));

        internal static (string Version, IReadOnlyList<string> Summary) ParseRelease(string body)
        {
            var json = JObject.Parse(body);
            string version = ReadVersion(json);
            var summary = new List<string>(3);
            if (json["summary"] is JArray items)
                foreach (var item in items)
                {
                    if (item.Type != JTokenType.String) continue;
                    string text = string.Join(" ", ((string)item).Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
                    if (text.Length == 0 || text.Length > 96 || summary.Contains(text)) continue;
                    summary.Add(text);
                    if (summary.Count == 3) break;
                }
            return (version, summary);
        }

        private static string ReadVersion(JObject json)
        {
            if (json["version"]?.Type != JTokenType.String) throw new FormatException("版本信息无效。");
            string version = (string)json["version"];
            if (string.IsNullOrEmpty(version) || version.Length > 32 || !Version.TryParse(version, out _))
                throw new FormatException("版本信息无效。");
            return version;
        }
    }
}
