using System;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace KimNotes.utils
{
    internal static class DesktopEndpoints
    {
        internal const string MissingMessage = "此版本未配置服务地址，仅可使用本地功能。";
        private const string ResourceName = "KimNotes.desktop-endpoints.json";
        private const int RendezvousPort = 43763;
        private static readonly byte[] LoopbackCertSha256;

        internal static Uri WebsiteRoot { get; }
        internal static Uri ApiBase { get; }
        internal static string RendezvousEndpoint { get; }
        internal static Uri LegacyUpdateApi { get; }

        static DesktopEndpoints()
        {
            using (var resource = typeof(DesktopEndpoints).Assembly.GetManifestResourceStream(ResourceName))
            {
                if (resource == null) return;
                using (var reader = new StreamReader(resource))
                {
                    JObject settings;
                    try { settings = JObject.Parse(reader.ReadToEnd()); }
                    catch (JsonException) { return; }

                    var website = ReadHttpsUrl(settings, "websiteRoot");
                    var api = ReadHttpsUrl(settings, "apiBase");
                    if (website == null || website.AbsolutePath != "/" || api == null) return;

                    WebsiteRoot = website;
                    ApiBase = new Uri(api.AbsoluteUri.TrimEnd('/') + "/");
                    RendezvousEndpoint = ReadRendezvous(settings, website);
                    LegacyUpdateApi = ReadHttpsUrl(settings, "legacyUpdateApi");

                    if (WebsiteRoot.IsLoopback && ApiBase.IsLoopback &&
                        string.Equals(WebsiteRoot.Authority, ApiBase.Authority, StringComparison.OrdinalIgnoreCase))
                    {
                        LoopbackCertSha256 = ReadSha256Hex(settings, "loopbackCertSha256");
                        if (LoopbackCertSha256 != null)
                            ServicePointManager.ServerCertificateValidationCallback += ValidateLoopbackCertificate;
                    }
                }
            }
        }

        private static bool ValidateLoopbackCertificate(
            object sender, X509Certificate certificate, X509Chain chain, SslPolicyErrors sslPolicyErrors)
        {
            if (sslPolicyErrors == SslPolicyErrors.None) return true;
            if (LoopbackCertSha256 == null || certificate == null) return false;
            var request = sender as HttpWebRequest;
            var uri = request?.RequestUri;
            if (uri == null || !uri.IsLoopback ||
                !string.Equals(uri.Authority, WebsiteRoot.Authority, StringComparison.OrdinalIgnoreCase))
                return false;

            byte[] actual;
            using (var sha = SHA256.Create())
                actual = sha.ComputeHash(certificate.GetRawCertData());
            if (actual.Length != LoopbackCertSha256.Length) return false;
            int diff = 0;
            for (int i = 0; i < actual.Length; i++)
                diff |= actual[i] ^ LoopbackCertSha256[i];
            return diff == 0;
        }

        private static byte[] ReadSha256Hex(JObject settings, string name)
        {
            string raw = ReadString(settings, name);
            if (string.IsNullOrEmpty(raw)) return null;
            raw = raw.Replace(":", "").Replace(" ", "");
            if (raw.Length != 64) return null;
            var bytes = new byte[32];
            for (int i = 0; i < 32; i++)
            {
                if (!byte.TryParse(raw.Substring(i * 2, 2), System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out bytes[i]))
                    return null;
            }
            return bytes;
        }

        private static Uri ReadHttpsUrl(JObject settings, string name)
        {
            string value = ReadString(settings, name);
            if (!Uri.TryCreate(value, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps ||
                string.IsNullOrEmpty(url.Host) || url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0)
                return null;
            return url;
        }

        private static string ReadRendezvous(JObject settings, Uri website)
        {
            string value = ReadString(settings, "rendezvousEndpoint");
            if (string.IsNullOrEmpty(value))
                return new UriBuilder("udp", website.Host, RendezvousPort).Uri.Authority;
            if (!Uri.TryCreate("udp://" + value, UriKind.Absolute, out var endpoint) || string.IsNullOrEmpty(endpoint.Host) ||
                endpoint.Port <= 0 || endpoint.UserInfo.Length != 0 || endpoint.AbsolutePath != "/" ||
                endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0)
                return null;
            return endpoint.Authority;
        }

        private static string ReadString(JObject settings, string name) =>
            settings[name]?.Type == JTokenType.String ? ((string)settings[name]).Trim() : null;
    }
}
