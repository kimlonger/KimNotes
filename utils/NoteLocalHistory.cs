using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace KimNotes.utils
{
    internal sealed class NoteLocalVersion
    {
        internal string Key { get; }
        internal DateTimeOffset SavedAt { get; }

        internal NoteLocalVersion(string key, DateTimeOffset savedAt)
        {
            Key = key;
            SavedAt = savedAt;
        }
    }

    /// <summary>
    /// 对应 WPF NoteLocalHistory：每次保存自动归档超过 10 分钟的编辑快照，支持预览与安全回滚。
    /// </summary>
    internal static class NoteLocalHistory
    {
        internal const int PageSize = 25;
        private const string TimestampFormat = "yyyyMMddHHmmssfffffff";
        private const int TimestampLength = 21;
        private static readonly TimeSpan EditGroup = TimeSpan.FromMinutes(10);
        private static readonly Dictionary<string, DateTimeOffset> latestByDirectory =
            new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);

        internal static NoteLocalVersion[] Read(string notePath, string before)
        {
            if (string.IsNullOrEmpty(notePath)) return Array.Empty<NoteLocalVersion>();
            return ReadDirectory(CurrentDirectory(notePath))
                .Where(version => before == null || string.CompareOrdinal(version.Key, before) < 0)
                .OrderByDescending(version => version.Key, StringComparer.Ordinal)
                .Take(PageSize)
                .ToArray();
        }

        internal static string Resolve(string notePath, string key)
        {
            if (Parse(key) == null) throw new InvalidDataException("本机历史版本编号无效。");
            string path = Path.Combine(CurrentDirectory(notePath), key);
            if (File.Exists(path)) return path;
            throw new FileNotFoundException("找不到这个本机历史版本。");
        }

        internal static void CaptureAfterSave(string notePath)
        {
            if (Storage.Incognito || string.IsNullOrEmpty(notePath)) return;
            string directory = CurrentDirectory(notePath);
            DateTimeOffset now = DateTimeOffset.UtcNow;
            DateTimeOffset latest = LatestCapture(directory);
            if (now - latest < EditGroup) return;

            string previous = notePath + ".bak";
            if (!File.Exists(previous) || !File.Exists(notePath) || Storage.SameContents(previous, notePath)) return;
            Capture(directory, previous, now);
        }

        internal static void PreserveBeforeRestore(string notePath)
        {
            if (Storage.Incognito || string.IsNullOrEmpty(notePath) || !File.Exists(notePath)) return;
            Capture(CurrentDirectory(notePath), notePath, DateTimeOffset.UtcNow);
        }

        internal static void ApplyRestore(string notePath, string source, Action replace)
        {
            string directory = CurrentDirectory(notePath);
            if (File.Exists(notePath)) Capture(directory, notePath, DateTimeOffset.UtcNow);
            DateTimeOffset beforeRestore = latestByDirectory.TryGetValue(directory, out var prev) ? prev : default;
            string restored = Capture(directory, source, DateTimeOffset.UtcNow);
            try { replace(); }
            catch
            {
                try
                {
                    if (File.Exists(restored)) File.Delete(restored);
                    latestByDirectory[directory] = beforeRestore;
                }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
                {
                    Program.LogError(error);
                }
                throw;
            }
        }

        private static DateTimeOffset LatestCapture(string directory)
        {
            if (!latestByDirectory.TryGetValue(directory, out DateTimeOffset latest))
            {
                latest = ReadDirectory(directory).Select(version => version.SavedAt).DefaultIfEmpty().Max();
                latestByDirectory[directory] = latest;
            }
            return latest;
        }

        private static string Capture(string directory, string source, DateTimeOffset now)
        {
            DateTimeOffset latest = LatestCapture(directory);
            if (now <= latest) now = latest.AddTicks(1);
            string key = now.ToString(TimestampFormat, CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N") + ".rtf";
            string path = Path.Combine(directory, key);
            Storage.Write(path, temp => File.Copy(source, temp, true));
            latestByDirectory[directory] = now;
            return path;
        }

        internal static string DocumentKey(string path, NoteMetadata metadata)
        {
            if (metadata != null && !string.IsNullOrEmpty(metadata.LocalHistoryKey)) return metadata.LocalHistoryKey;
            string full = Path.GetFullPath(path);
            string defaultNotes = Path.GetFullPath(Path.Combine(Storage.Root, "notes"));
            if (string.Equals(Path.GetDirectoryName(full), defaultNotes, StringComparison.OrdinalIgnoreCase))
                return Path.GetFileName(full).ToUpperInvariant();
            return HashHex(Encoding.UTF8.GetBytes(full.ToUpperInvariant()));
        }

        private static string CurrentDirectory(string notePath)
        {
            string docKey = DocumentKey(notePath, Storage.Metadata(notePath));
            string hash = HashHex(Encoding.UTF8.GetBytes("|" + docKey));
            return Path.Combine(Storage.Root, "note-history", hash.Substring(0, 32));
        }

        private static string HashHex(byte[] bytes)
        {
            using (var sha = SHA256.Create())
            {
                byte[] digest = sha.ComputeHash(bytes);
                var sb = new StringBuilder(digest.Length * 2);
                foreach (byte b in digest) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        private static IEnumerable<NoteLocalVersion> ReadDirectory(string directory) =>
            Directory.Exists(directory)
                ? Directory.EnumerateFiles(directory, "*.rtf").Select(Path.GetFileName).Select(Parse).Where(version => version != null)
                : Enumerable.Empty<NoteLocalVersion>();

        private static NoteLocalVersion Parse(string key)
        {
            if (key == null || key.Length != TimestampLength + 37 || key[TimestampLength] != '-' ||
                !key.EndsWith(".rtf", StringComparison.Ordinal) ||
                !Guid.TryParseExact(key.Substring(TimestampLength + 1, 32), "N", out _) ||
                !DateTimeOffset.TryParseExact(key.Substring(0, TimestampLength), TimestampFormat, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out DateTimeOffset savedAt)) return null;
            return new NoteLocalVersion(key, savedAt);
        }
    }
}
