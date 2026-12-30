using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json;

namespace KimNotes.utils
{
    internal static class Storage
    {
        private static readonly System.Collections.Generic.HashSet<string> damagedMetadata =
            new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        internal static readonly string[] NoteFileSuffixes = { "", ".bak", ".meta.json", ".meta.json.bak" };
        // Override is also used by the regression runner; real user data is never touched by tests.
        public static string Root => Environment.GetEnvironmentVariable("KIMNOTES_DATA_DIR") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KimNotes");

        public static bool Incognito => bool.TryParse(InitConfig.GetConfigValue("checkBox3"), out var value) && value;

        public static event Action NotesChanged;
        public static void NotifyNotesChanged() => NotesChanged?.Invoke();

        // Only serialize the final install, never the (possibly slow) encoding of a note.
        private static readonly object installLock = new object();

        public static void Write(string path, Action<string> writer, bool keepBackup = true) =>
            WriteCore(path, writer, keepBackup ? path + ".bak" : null);

        internal static void WriteChecked(string path, Action<string> writer, Action beforeInstall) =>
            WriteCore(path, writer, path + ".bak", beforeInstall: beforeInstall);

        private static void WriteCore(string path, Action<string> writer, string backup, bool createOnly = false, Action beforeInstall = null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            string temp = TemporaryPath(path);
            try
            {
                writer(temp);
                using (var stream = new FileStream(temp, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    stream.Flush(true);
                lock (installLock)
                {
                    beforeInstall?.Invoke();
                    if (!createOnly && File.Exists(path)) File.Replace(temp, path, backup);
                    else File.Move(temp, path);
                }
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        public static void WriteText(string path, string text) => Write(path, temp => File.WriteAllText(temp, text));

        // Keep replacements on the same volume without appending to an already long filename.
        internal static string TemporaryPath(string target) =>
            Path.Combine(Path.GetDirectoryName(Path.GetFullPath(target)), Path.GetRandomFileName() + ".tmp");

        internal static string DamagedCopyPath(string path)
        {
            string suffix = ".damaged-" + Guid.NewGuid().ToString("N");
            string full = Path.GetFullPath(path);
            if (full.Length + suffix.Length < 260 && Path.GetFileName(full).Length + suffix.Length <= 255)
                return full + suffix;
            // Preserve the file type so a recovered note or sidecar is still included in directory migration.
            string type = NoteFileSuffixes.Select(ext => ".rtf" + ext)
                .FirstOrDefault(ext => full.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) ?? Path.GetExtension(full);
            return Path.Combine(Path.GetDirectoryName(full), "r" + type + suffix);
        }

        public static T ReadJson<T>(string path, Func<T> empty, bool restoreBackup = true)
        {
            // A sharing violation, permission failure or offline volume must never select stale data.
            string ReadExisting(string file)
            {
                try
                {
                    // Background catalog reads must not prevent an atomic save.
                    using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                    using var reader = new StreamReader(stream);
                    return reader.ReadToEnd();
                }
                catch (FileNotFoundException) { return null; }
                catch (DirectoryNotFoundException) when (Directory.Exists(Path.GetPathRoot(Path.GetFullPath(file)))) { return null; }
            }

            T Decode(string text) => JsonConvert.DeserializeObject<T>(text) ??
                throw new InvalidDataException("文件内容为空：" + path);

            string original = ReadExisting(path);
            Exception failure = null;
            if (original != null)
            {
                try { return Decode(original); }
                catch (Exception ex) when (ex is JsonException || ex is InvalidDataException) { failure = ex; }
            }

            string backup = ReadExisting(path + ".bak");
            if (backup == null && failure == null) return empty();
            if (backup != null)
            {
                T restored;
                try { restored = Decode(backup); }
                catch (Exception ex) when (ex is JsonException || ex is InvalidDataException)
                {
                    throw new InvalidDataException("数据文件和备份均损坏，已保留原文件：" + path, ex);
                }
                if (restoreBackup && !Incognito)
                {
                    lock (installLock)
                    {
                        // Don't replace a newer write that won the race with recovery.
                        if (ReadExisting(path) != original) throw new IOException("数据文件已更改，请重试：" + path);
                        WriteCore(path, temp => File.WriteAllText(temp, backup),
                            original == null ? null : DamagedCopyPath(path), createOnly: original == null);
                    }
                }
                return restored;
            }
            throw new InvalidDataException("数据文件损坏，已保留原文件，请从备份恢复：" + path, failure);
        }

        public static NoteMetadata Metadata(string notePath) => ReadMetadata(notePath, false);
        internal static NoteMetadata MetadataForUpdate(string notePath) => ReadMetadata(notePath, true);

        private static NoteMetadata ReadMetadata(string notePath, bool updating)
        {
            string path = notePath + ".meta.json";
            Func<NoteMetadata> fallback = () => new NoteMetadata { ThemeId = NoteTheme.Current().Id };
            try
            {
                var result = ReadJson(path, fallback);
                lock(damagedMetadata)damagedMetadata.Remove(path);
                return result;
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is JsonException)
            {
                // A transient failure must not turn a display fallback into a new sync identity.
                if (updating && (ex is IOException || ex is UnauthorizedAccessException)) throw;
                // A color sidecar must not prevent opening intact note contents.
                // Keep evidence before a later explicit color change replaces it.
                bool firstFailure;
                lock(damagedMetadata)firstFailure=damagedMetadata.Add(path);
                if (firstFailure)
                {
                    Program.LogError(ex);
                    if (ex is InvalidDataException && !Incognito && File.Exists(path))
                        try { File.Copy(path, DamagedCopyPath(path)); }
                        catch (Exception copyError) { Program.LogError(copyError); }
                }
                return fallback();
            }
        }

        internal static DateTime? NoteCreatedAtUtc(string notePath, NoteMetadata metadata = null)
        {
            var saved = (metadata ?? Metadata(notePath)).CreatedAtUtc;
            if (saved.HasValue)
                return saved.Value.Kind == DateTimeKind.Unspecified
                    ? DateTime.SpecifyKind(saved.Value, DateTimeKind.Utc)
                    : saved.Value.ToUniversalTime();

            return NoteCreationTimeFromName(notePath);
        }

        internal static DateTime? NoteCreationTimeFromName(string notePath)
        {
            // Both desktop generations used a local timestamp and a GUID when first saving a new note.
            string name = Path.GetFileNameWithoutExtension(notePath);
            const int timestampLength = 17;
            if (name.Length == timestampLength + 1 + 32 && name[timestampLength] == '-' &&
                Guid.TryParseExact(name.Substring(timestampLength + 1), "N", out _) &&
                DateTime.TryParseExact(name.Substring(0, timestampLength), "yyyyMMddHHmmssfff",
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal | DateTimeStyles.AdjustToUniversal, out var created))
                return created;
            return null;
        }

        public static void CopyNotes(string source, string destination) => CopyFiles(source, destination, IsNoteFile);

        internal static bool IsNoteFile(string file)
        {
            const string recoveryMarker = ".damaged-";
            int marker = file.LastIndexOf(recoveryMarker, StringComparison.OrdinalIgnoreCase);
            if (marker >= 0 && Guid.TryParseExact(file.Substring(marker + recoveryMarker.Length), "N", out _))
                file = file.Substring(0, marker);
            return NoteFileSuffixes.Any(suffix => file.EndsWith(".rtf" + suffix, StringComparison.OrdinalIgnoreCase));
        }

        private static void CopyFiles(string source, string destination, Func<string, bool> matches)
        {
            source = Path.GetFullPath(Path.Combine(source, "."));
            destination = Path.GetFullPath(Path.Combine(destination, "."));
            if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase)) return;
            Directory.CreateDirectory(destination);
            string[] files;
            try { files = Directory.GetFiles(source).Where(matches).ToArray(); }
            catch (DirectoryNotFoundException) when (Directory.Exists(Path.GetPathRoot(source))) { return; }
            foreach (var file in files)
            {
                var target = Path.Combine(destination, Path.GetFileName(file));
                if (Directory.Exists(target) || File.Exists(target) && !SameContents(file, target))
                    throw new IOException("目标目录已有同名文件，请选择其他目录：" + target);
            }
            foreach (var file in files)
            {
                var target = Path.Combine(destination, Path.GetFileName(file));
                if (File.Exists(target))
                {
                    if (!SameContents(file, target)) throw new IOException("目标目录已有同名文件，请选择其他目录：" + target);
                    continue;
                }
                string temporary = TemporaryPath(target);
                try
                {
                    File.Copy(file, temporary);
                    try { File.Move(temporary, target); }
                    catch (IOException) when (File.Exists(target) && SameContents(temporary, target)) { }
                }
                finally { File.Delete(temporary); }
            }
        }

        internal static bool SameContents(string left, string right)
        {
            using (var first = File.OpenRead(left))
            using (var second = File.OpenRead(right))
            using (var hash = SHA256.Create())
                return first.Length == second.Length && hash.ComputeHash(first).SequenceEqual(hash.ComputeHash(second));
        }
    }

    internal sealed class NoteMetadata
    {
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string LocalHistoryKey { get; set; }
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string SyncId { get; set; }
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string RecoveredHash { get; set; }
        public int ThemeId { get; set; }
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string UnknownThemeKey { get; set; }
        // Directory scans and normal opens must both recognize a newly installed theme.
        [System.Runtime.Serialization.OnDeserialized]
        private void ResolveTheme(System.Runtime.Serialization.StreamingContext context)
        {
            if (NoteTheme.FromSyncKey(UnknownThemeKey) is not NoteTheme theme) return;
            ThemeId = theme.Id;
            UnknownThemeKey = null;
        }

        public System.Drawing.Rectangle? Bounds { get; set; }
        public string Monitor { get; set; }
        public int Dpi { get; set; }
        public bool? Pinned { get; set; }
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public int? BackgroundOpacity { get; set; }
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string CreatedOnMachine { get; set; }
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public DateTime? CreatedAtUtc { get; set; }
    }
}
