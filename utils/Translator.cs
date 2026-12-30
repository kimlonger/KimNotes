using System;
using System.Text;
using System.IO;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace KimNotes
{
    public class Translator
    {
        private static readonly HttpClient BatchClient = new HttpClient { Timeout = TimeSpan.FromSeconds(35) };
        private string appId => KimNotes.utils.ServiceCredentials.Get("TRANSLATE_APP_ID");
        private string secretKey => KimNotes.utils.ServiceCredentials.Get("TRANSLATE_SECRET");

        // Each OCR line must remain associated with its own rectangle. Never guess
        // the association if the service merges, splits or reorders the result.
        internal async Task<IReadOnlyList<string>> TranslateLinesAsync(IReadOnlyList<string> lines, string toLanguage, CancellationToken cancellation)
        {
            if (lines == null || lines.Count == 0) return new string[0];
            string query = string.Join("\n", lines);
            string salt = Guid.NewGuid().ToString("N");
            string id = appId;
            string sign = GenerateMD5(id + query + salt + secretKey);
            using (var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["q"] = query, ["from"] = "auto", ["to"] = toLanguage,
                ["appid"] = id, ["salt"] = salt, ["sign"] = sign
            }))
            using (var response = await BatchClient.PostAsync("https://fanyi-api.baidu.com/api/trans/vip/translate", content, cancellation).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var json = JObject.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                return ReadTranslationLines(json, lines);
            }
        }

        internal static IReadOnlyList<string> ReadTranslationLines(JObject json, IReadOnlyList<string> lines)
        {
            if (json["error_code"] != null)
                throw new InvalidOperationException("翻译服务返回错误：" + (string)json["error_code"] + " " + (string)json["error_msg"]);
            var result = json["trans_result"] as JArray;
            if (result == null || result.Count != lines.Count)
                throw new InvalidOperationException("翻译结果与识别文字数量不一致，无法准确替换。");
            var translated = new string[lines.Count];
            for (int i = 0; i < lines.Count; i++)
            {
                if (!string.Equals((string)result[i]["src"], lines[i], StringComparison.Ordinal) ||
                    string.IsNullOrWhiteSpace((string)result[i]["dst"]))
                    throw new InvalidOperationException("翻译结果与识别文字不匹配，无法准确替换。");
                translated[i] = ((string)result[i]["dst"]).Trim();
            }
            return translated;
        }

        internal async Task<string> TranslateAsync(string text, string fromLanguage, string toLanguage, CancellationToken cancellation = default)
        {
            if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("待翻译文本为空。", nameof(text));
            string salt = Guid.NewGuid().ToString("N");
            string id = appId;
            string sign = GenerateMD5(id + text + salt + secretKey);
            using (var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["q"] = text, ["from"] = fromLanguage, ["to"] = toLanguage,
                ["appid"] = id, ["salt"] = salt, ["sign"] = sign
            }))
            using (var response = await BatchClient.PostAsync("https://fanyi-api.baidu.com/api/trans/vip/translate", content, cancellation).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var json = JObject.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                return ReadTranslationText(json);
            }
        }

        private static string ReadTranslationText(JObject json)
        {
            if (json["error_code"] != null)
                throw new InvalidOperationException("翻译服务返回错误：" + (string)json["error_code"] + " " + (string)json["error_msg"]);
            var result = json["trans_result"] as JArray;
            if (result == null || result.Count == 0)
                throw new InvalidDataException("翻译服务未返回结果。");
            var builder = new StringBuilder();
            foreach (JToken translation in result)
                builder.AppendLine(translation["dst"]?.ToString());
            string text = builder.ToString().Trim();
            if (text.Length == 0) throw new InvalidDataException("翻译服务未返回结果。");
            return text;
        }

        private static string GenerateMD5(string input)
        {
            using (MD5 md5 = MD5.Create())
            {
                byte[] hashBytes = md5.ComputeHash(Encoding.UTF8.GetBytes(input));

                StringBuilder sb = new StringBuilder();
                foreach (byte b in hashBytes)
                {
                    sb.Append(b.ToString("x2"));
                }
                return sb.ToString();
            }
        }
    }
}
