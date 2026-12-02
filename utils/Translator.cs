using System;
using System.Text;
using System.Net;
using System.IO;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using KimNotes.utils;

namespace KimNotes
{
    public class Translator
    {
        public string Translate(string text, string fromLanguage, string toLanguage)
        {
            string appId = ServiceCredentials.Get("TRANSLATE_APP_ID");
            string secretKey = ServiceCredentials.Get("TRANSLATE_SECRET");
            HttpWebResponse response = null;
            Stream myResponseStream = null;
            StreamReader myStreamReader = null;

            try
            {
                string salt = new Random().Next(100000).ToString();
                string sign = GenerateMD5(appId + text + salt + secretKey);
                string url = BuildUrl(text, fromLanguage, toLanguage, appId, salt, sign);

                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
                request.Method = "GET";
                request.ContentType = "text/html;charset=UTF-8";
                request.Timeout = 6000;
                request.ReadWriteTimeout = 6000;
                request.AllowAutoRedirect = false;

                response = (HttpWebResponse)request.GetResponse();
                myResponseStream = response.GetResponseStream();
                myStreamReader = new StreamReader(myResponseStream, Encoding.UTF8);

                string jsonResult = myStreamReader.ReadToEnd();

                // 解析 JSON 并提取翻译结果
                var transResultArray = JObject.Parse(jsonResult)["trans_result"];
                if (transResultArray == null)
                    return null;

                // 使用 StringBuilder 来构建所有翻译结果的字符串
                StringBuilder translationsBuilder = new StringBuilder();

                foreach (JToken translation in transResultArray)
                {
                    translationsBuilder.AppendLine(translation["dst"]?.ToString());
                }

                return translationsBuilder.ToString().Trim(); // 返回所有翻译结果
            }
            catch (Exception error) when (error is WebException || error is IOException || error is Newtonsoft.Json.JsonException)
            {
                return null;
            }
            finally
            {
                if (myStreamReader != null)
                    myStreamReader.Close();
                if (myResponseStream != null)
                    myResponseStream.Close();
                if (response != null)
                    response.Close();
            }
        }

        private static string BuildUrl(string text, string fromLanguage, string toLanguage, string appId, string salt, string sign)
        {
            return $"https://fanyi-api.baidu.com/api/trans/vip/translate?q={WebUtility.UrlEncode(text)}&from={WebUtility.UrlEncode(fromLanguage)}&to={WebUtility.UrlEncode(toLanguage)}&appid={WebUtility.UrlEncode(appId)}&salt={salt}&sign={sign}";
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
