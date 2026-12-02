using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Web;
using Newtonsoft.Json.Linq;

namespace KimNotes.utils
{
    internal static class RemoteCallUtils
    {
        private const string ServiceRoot = "https://aip.baidubce.com";

        internal static string generalBasic(string base64)
        {
            var credentials = new Dictionary<string, string>
            {
                { "grant_type", "client_credentials" },
                { "client_id", ServiceCredentials.Get("OCR_API_KEY") },
                { "client_secret", ServiceCredentials.Get("OCR_SECRET") }
            };
            using (var handler = new HttpClientHandler { AllowAutoRedirect = false })
            using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) })
            {
                string tokenResponse = PostForm(client, ServiceRoot + "/oauth/2.0/token", credentials);
                string token = JObject.Parse(tokenResponse).Value<string>("access_token");
                if (string.IsNullOrEmpty(token))
                    throw new InvalidOperationException("百度授权失败，请检查本机 OCR 凭证。");

                string endpoint = ServiceRoot + "/rest/2.0/ocr/v1/general_basic?access_token=" + Uri.EscapeDataString(token);
                using (var image = new StringContent("image=" + HttpUtility.UrlEncode(base64), Encoding.UTF8, "application/x-www-form-urlencoded"))
                    return PostForm(client, endpoint, image);
            }
        }

        private static string PostForm(HttpClient client, string endpoint, Dictionary<string, string> fields)
        {
            using (var content = new FormUrlEncodedContent(fields))
                return PostForm(client, endpoint, content);
        }

        private static string PostForm(HttpClient client, string endpoint, HttpContent content)
        {
            using (var response = client.PostAsync(endpoint, content).GetAwaiter().GetResult())
            {
                response.EnsureSuccessStatusCode();
                return response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            }
        }
    }
}
