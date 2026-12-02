using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;

namespace KimNotes.utils
{
    internal sealed class ServiceConfigurationException : InvalidOperationException
    {
        internal ServiceConfigurationException(string message) : base(message) { }
    }

    internal static class ServiceCredentials
    {
        public static string Get(string key)
        {
            var value = Environment.GetEnvironmentVariable("KIMNOTES_" + key);
            if (!string.IsNullOrWhiteSpace(value)) return value.Trim();

            string path = Path.Combine(Storage.Root, "baidu-credentials.local.json");
            try
            {
                if (File.Exists(path))
                {
                    var config = JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(path));
                    if (config != null && config.TryGetValue(key, out value) && !string.IsNullOrWhiteSpace(value))
                        return value.Trim();
                }
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is JsonException)
            {
                throw new ServiceConfigurationException("无法读取本机 OCR / 翻译配置，请检查 baidu-credentials.local.json。");
            }
            throw new ServiceConfigurationException("请先在本机配置 " + key + "，配置方法见项目说明。");
        }
    }
}
