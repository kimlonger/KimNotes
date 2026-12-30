using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using KimNotes.utils;

namespace KimNotes.Windows.Notes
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
            return VisibleDirectories(notePath)
                .SelectMany(ReadDirectory)
                .Where(version => before == null || string.CompareOrdinal(version.Key, before) < 0)
                .OrderByDescending(version => version.Key, StringComparer.Ordinal)
                .Take(PageSize)
                .ToArray();
        }

        internal static string Resolve(string notePath, string key)
        {
            if (Parse(key) == null) throw new InvalidDataException("本机历史版本编号无效。");
            foreach (string directory in VisibleDirectories(notePath))
            {
                string path = Path.Combine(directory, key);
                if (File.Exists(path)) return path;
            }
            throw new FileNotFoundException("找不到这个本机历史版本。");
        }

        internal static void CaptureAfterSave(string notePath)
        {
            if (Storage.Incognito) return;
            string directory = CurrentDirectory(notePath);
            DateTimeOffset now = DateTimeOffset.UtcNow;
            DateTimeOffset latest = LatestCapture(directory);
            if (now - latest < EditGroup) return;

            string previous = notePath + ".bak";
            if (!File.Exists(previous) || Storage.SameContents(previous, notePath)) return;
            Capture(directory, previous, now);
        }

        internal static void PreserveBeforeRestore(string notePath)
        {
            Capture(CurrentDirectory(notePath), notePath, DateTimeOffset.UtcNow);
        }

        internal static void ApplyRestore(string notePath, string source, Action replace)
        {
            string directory = CurrentDirectory(notePath);
            Capture(directory, notePath, DateTimeOffset.UtcNow);
            DateTimeOffset beforeRestore = latestByDirectory[directory];
            // Commit the recovery points before replacing the live note so a full history disk can't report a failed restore after a successful write.
            string restored = Capture(directory, source, DateTimeOffset.UtcNow);
            try { replace(); }
            catch
            {
                try
                {
                    File.Delete(restored);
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
            // A restore creates two consecutive points even when the Windows clock returns the same tick.
            if (now <= latest) now = latest.AddTicks(1);
            string key = now.ToString(TimestampFormat, CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N") + ".rtf";
            string path = Path.Combine(directory, key);
            Storage.Write(path, temp => File.Copy(source, temp));
            latestByDirectory[directory] = now;
            return path;
        }

        internal static string DocumentKey(string path, NoteMetadata metadata)
        {
            if (!string.IsNullOrEmpty(metadata.LocalHistoryKey)) return metadata.LocalHistoryKey;
            string full = Path.GetFullPath(path);
            if (string.Equals(Path.GetDirectoryName(full), CloudStore.OriginalNotesDirectory, StringComparison.OrdinalIgnoreCase))
                return Path.GetFileName(full).ToUpperInvariant();
            return CloudStore.Hash(Encoding.UTF8.GetBytes(full.ToUpperInvariant()));
        }

        internal static bool HasStoredVersions(string documentKey, IEnumerable<string> accounts) =>
            Directory.Exists(ScopeDirectory(documentKey, null)) ||
            accounts.Any(owner => Directory.Exists(ScopeDirectory(documentKey, owner)));

        private static string ScopeDirectory(string documentKey, string owner)
        {
            string scope = owner == null ? "" : Guid.Parse(owner).ToString("N");
            string key = CloudStore.Hash(Encoding.UTF8.GetBytes(scope + "|" + documentKey));
            return Path.Combine(Storage.Root, "note-history", key.Substring(0, 32));
        }

        private static string CurrentDirectory(string notePath) =>
            ScopeDirectory(DocumentKey(notePath, Storage.Metadata(notePath)), CloudStore.UserId);

        private static IEnumerable<string> VisibleDirectories(string notePath)
        {
            string owner = CloudStore.UserId;
            string key = DocumentKey(notePath, Storage.Metadata(notePath));
            yield return ScopeDirectory(key, null);
            if (owner != null) yield return ScopeDirectory(key, owner);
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
