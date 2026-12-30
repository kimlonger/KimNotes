using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KimNotes.utils;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace KimNotes.Windows.Runtime
{
    internal static class InstalledUpdatePackage
    {
        private const int MaxManifestBytes = 16 * 1024;
        private const int MaxArchiveBytes = 32 * 1024 * 1024;
        private const int MaxExtractedBytes = 64 * 1024 * 1024;
        private static readonly Uri Website = new Uri("https://notes.example.com/");
        private static readonly Uri Downloads = new Uri(Website, "downloads/");

        internal const string ExecutableName = "KimNotes.exe";
        private static readonly string[] Dependencies = { ExecutableName + ".config", "LiteNetLib.dll", "Newtonsoft.Json.dll" };
        internal static readonly string[] WorkerFiles = Dependencies.Concat(new[] { ExecutableName }).ToArray();
        // Replace the live executable last, after all dependencies and support files.
        internal static readonly string[] Files = Dependencies.Concat(new[]
            { "LICENSE", "双击exe无法启动 请尝试双击此脚本检测.cmd", ExecutableName }).ToArray();

        internal static bool UsesOfficialFeed => Website.Equals(DesktopEndpoints.WebsiteRoot);

        internal static async Task DownloadAsync(string version, string stagingDirectory, CancellationToken cancellation)
        {
            if (!UsesOfficialFeed) throw new InvalidOperationException("未配置官网升级地址。");
            if (!Version.TryParse(version, out var expectedVersion) || expectedVersion.Build < 0 ||
                version != expectedVersion.ToString(3) || expectedVersion <= NotesProcess.CurrentVersion)
                throw new InvalidDataException("升级版本无效，请重新检查更新。");

            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            using (var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            using (var client = new HttpClient(handler))
            using (var manifest = new MemoryStream())
            {
                timeout.CancelAfter(TimeSpan.FromMinutes(2));
                await ReadDownloadAsync(client, new Uri(Downloads, "release.json"), manifest,
                    MaxManifestBytes, null, timeout.Token).ConfigureAwait(false);
                string body;
                manifest.Position = 0;
                using (var reader = new StreamReader(manifest, new UTF8Encoding(false, true)))
                    body = reader.ReadToEnd();
                var release = ParseRelease(body, expectedVersion);

                using (var archive = new MemoryStream((int)release.ByteCount))
                {
                    await ReadDownloadAsync(client, new Uri(Downloads, release.FileName), archive,
                        release.ByteCount, release.ByteCount, timeout.Token).ConfigureAwait(false);
                    VerifyArchive(archive, release.Sha256);
                    archive.Position = 0;
                    await ExtractAsync(archive, stagingDirectory, expectedVersion, timeout.Token).ConfigureAwait(false);
                }
            }
        }

        internal static (string FileName, long ByteCount, string Sha256) ParseRelease(string body, Version expectedVersion)
        {
            var json = JObject.Parse(body, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            string version = expectedVersion.ToString(3);
            string name = "KimNotes-v" + version + ".zip";
            string digest = json["sha256"]?.Type == JTokenType.String ? (string)json["sha256"] : null;
            var size = json["bytes"];
            if (json["version"]?.Type != JTokenType.String || (string)json["version"] != version ||
                json["file"]?.Type != JTokenType.String || (string)json["file"] != name ||
                size?.Type != JTokenType.Integer ||
                !long.TryParse(size.ToString(Formatting.None), NumberStyles.None, CultureInfo.InvariantCulture, out long length) ||
                length <= 0 || length > MaxArchiveBytes ||
                digest == null || digest.Length != 64 || !HasOnlyHexDigits(digest))
                throw new InvalidDataException("官网升级信息不完整或版本已变更，请重新检查更新。");
            return (name, length, digest);
        }

        private static bool HasOnlyHexDigits(string text)
        {
            foreach (char character in text)
                if (!Uri.IsHexDigit(character)) return false;
            return true;
        }

        private static async Task ReadDownloadAsync(HttpClient client, Uri url, Stream destination,
            long limit, long? expectedLength, CancellationToken cancellation)
        {
            using (var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                long? length = response.Content.Headers.ContentLength;
                if (length > limit || (length.HasValue && expectedLength.HasValue && length != expectedLength))
                    throw new InvalidDataException("升级包大小与官网记录不符。");
                using (var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                {
                    long copied = await CopyBoundedAsync(source, destination, limit, cancellation).ConfigureAwait(false);
                    if (expectedLength.HasValue && copied != expectedLength.Value)
                        throw new InvalidDataException("升级包下载不完整，请重试。");
                }
            }
        }

        internal static void VerifyArchive(Stream bytes, string sha256)
        {
            bytes.Position = 0;
            string actual;
            using (var hash = SHA256.Create())
                actual = BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "");
            if (!string.Equals(actual, sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("升级包校验失败，请重新下载。");
        }

        internal static async Task ExtractAsync(Stream bytes, string stagingDirectory, Version expectedVersion, CancellationToken cancellation)
        {
            string prefix = "KimNotes-v" + expectedVersion.ToString(3) + "/";
            string destination = Path.Combine(stagingDirectory, "payload");
            using (var archive = new ZipArchive(bytes, ZipArchiveMode.Read, leaveOpen: true))
            {
                var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
                long size = 0;
                bool foundRoot = false;
                foreach (var entry in archive.Entries)
                {
                    string path = entry.FullName.Replace('\\', '/');
                    if (!foundRoot && path == prefix && entry.Length == 0)
                    {
                        foundRoot = true;
                        continue;
                    }
                    string name = path.StartsWith(prefix, StringComparison.Ordinal) ? path.Substring(prefix.Length) : "";
                    if (Array.IndexOf(Files, name) < 0 || entries.ContainsKey(name) ||
                        entry.Length <= 0 || entry.Length > MaxExtractedBytes - size)
                        throw new InvalidDataException("升级包包含无效或重复的文件。");
                    entries.Add(name, entry);
                    size += entry.Length;
                }
                if (entries.Count != Files.Length || Directory.Exists(destination))
                    throw new InvalidDataException("升级包文件不完整或暂存目录已存在。");

                Directory.CreateDirectory(destination);
                foreach (string name in Files)
                {
                    var entry = entries[name];
                    using (var source = entry.Open())
                    using (var output = new FileStream(Path.Combine(destination, name), FileMode.CreateNew,
                        FileAccess.Write, FileShare.None, 65536, useAsync: true))
                    {
                        if (await CopyBoundedAsync(source, output, entry.Length, cancellation).ConfigureAwait(false) != entry.Length)
                            throw new InvalidDataException("升级包文件损坏。");
                    }
                }
            }
            var installedVersion = NotesProcess.GetExecutableVersion(Path.Combine(destination, ExecutableName), NotesProcess.CurrentAssembly);
            if (installedVersion != new Version(expectedVersion.Major, expectedVersion.Minor, expectedVersion.Build, 0))
                throw new InvalidDataException("升级包程序身份或版本与官网记录不符。");
        }

        private static async Task<long> CopyBoundedAsync(Stream source, Stream destination, long limit, CancellationToken cancellation)
        {
            var buffer = new byte[64 * 1024];
            long total = 0;
            int count;
            while ((count = await source.ReadAsync(buffer, 0, buffer.Length, cancellation).ConfigureAwait(false)) != 0)
            {
                if (count > limit - total) throw new InvalidDataException("升级文件超出允许大小。");
                await destination.WriteAsync(buffer, 0, count, cancellation).ConfigureAwait(false);
                total += count;
            }
            return total;
        }
    }
}
