using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace KimNotes.utils
{
    internal static class Storage
    {
        private static readonly System.Collections.Generic.HashSet<string> damagedMetadata =
            new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Override is also used by the regression runner; real user data is never touched by tests.
        public static string Root => Environment.GetEnvironmentVariable("KIMNOTES_DATA_DIR") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KimNotes-WinForms");

        public static bool Incognito => bool.TryParse(InitConfig.GetConfigValue("checkBox3"), out var value) && value;

        public static event Action NotesChanged;
        public static void NotifyNotesChanged() => NotesChanged?.Invoke();

        public static void Write(string path, Action<string> writer) => WriteAtomic(path, writer, path + ".bak");

        private static void WriteAtomic(string path, Action<string> writer, string backup)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                writer(temp);
                using (var stream = new FileStream(temp, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    stream.Flush(true);
                if (backup != null && File.Exists(path)) File.Replace(temp, path, backup);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        public static void WriteText(string path, string text) => Write(path, temp => File.WriteAllText(temp, text));

        internal static FileStream OpenSnapshot(string path)
            => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

        private static T DeserializeFile<T>(string path, bool snapshot = false)
        {
            // File access is deliberately outside the JSON exception handler.
            string json;
            if (snapshot)
            {
                using (var reader = new StreamReader(OpenSnapshot(path))) json = reader.ReadToEnd();
            }
            else json = File.ReadAllText(path);
            var result = JsonConvert.DeserializeObject<T>(json);
            if (result == null) throw new JsonSerializationException("空数据文件：" + path);
            return result;
        }

        // Copy through a fresh file on the same volume. Keep the known-good .bak
        // and let File.Replace preserve the damaged primary in the same operation.
        internal static void Recover(string path, bool missing)
        {
            var damaged = missing ? null : path + ".damaged-" + Guid.NewGuid().ToString("N");
            WriteAtomic(path, temp => File.Copy(path + ".bak", temp), damaged);
        }

        public static T ReadJson<T>(string path, Func<T> empty) => ReadJsonCore(path, empty, false);

        private static T ReadJsonCore<T>(string path, Func<T> empty, bool snapshot)
        {
            Exception corruption = null;
            try { return DeserializeFile<T>(path, snapshot); }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (JsonException error) { corruption = error; }

            T result;
            try { result = DeserializeFile<T>(path + ".bak", snapshot); }
            catch (Exception error) when (error is FileNotFoundException || error is DirectoryNotFoundException || error is JsonException)
            {
                if (corruption == null && !(error is JsonException)) return empty();
                throw new InvalidDataException("数据文件损坏，已保留原文件，请从备份恢复：" + path, corruption ?? error);
            }
            if (!snapshot && !Incognito) Recover(path, corruption == null);
            return result;
        }

        // The list may consult a backup to paint a preview. Only an explicit
        // document open may repair it, never a scan racing a save or delete.
        internal static int PreviewThemeId(string notePath, int fallback)
        {
            try { return ReadJsonCore<NoteMetadata>(notePath + ".meta.json", () => null, true)?.ThemeId ?? fallback; }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is InvalidDataException)
            { return fallback; }
        }

        public static NoteMetadata Metadata(string notePath)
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
                // A color sidecar must not prevent opening intact note contents.
                // Keep evidence before a later explicit color change replaces it.
                bool firstFailure;
                lock(damagedMetadata)firstFailure=damagedMetadata.Add(path);
                if (firstFailure)
                {
                    Program.LogError(ex);
                    if (ex is InvalidDataException && !Incognito && File.Exists(path))
                        try { File.Copy(path, path + ".damaged-" + Guid.NewGuid().ToString("N")); }
                        catch (Exception copyError) { Program.LogError(copyError); }
                }
                return fallback();
            }
        }

        internal static bool SameContents(string first, string second) => SameFile(first, second);

        private static bool SameFile(string first, string second)
        {
            using (var a = File.OpenRead(first))
            using (var b = File.OpenRead(second))
            {
                if (a.Length != b.Length) return false;
                var left = new byte[32768];
                var right = new byte[left.Length];
                int count;
                while ((count = a.Read(left, 0, left.Length)) > 0)
                {
                    int read = 0;
                    while (read < count)
                    {
                        int n = b.Read(right, read, count - read);
                        if (n == 0) return false;
                        read += n;
                    }
                    for (int i = 0; i < count; i++) if (left[i] != right[i]) return false;
                }
                return true;
            }
        }

        public static void CopyNotes(string source, string destination)
        {
            source = Path.GetFullPath(source);
            destination = Path.GetFullPath(destination);
            if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase)) return;
            Directory.CreateDirectory(destination);
            if (!Directory.Exists(source)) return;
            var files = Directory.GetFiles(source).Where(file =>
                file.EndsWith(".rtf", StringComparison.OrdinalIgnoreCase) ||
                file.EndsWith(".rtf.bak", StringComparison.OrdinalIgnoreCase) ||
                file.EndsWith(".rtf.meta.json", StringComparison.OrdinalIgnoreCase) ||
                file.EndsWith(".rtf.meta.json.bak", StringComparison.OrdinalIgnoreCase)).ToArray();
            // Check the entire batch first. A destination note is never silently overwritten.
            foreach (var file in files)
            {
                var target = Path.Combine(destination, Path.GetFileName(file));
                if (File.Exists(target) && !SameFile(file, target))
                    throw new IOException("目标目录已有同名文件，请选择其他目录：" + target);
            }
            foreach (var file in files)
            {
                var target = Path.Combine(destination, Path.GetFileName(file));
                if (!File.Exists(target)) WriteAtomic(target, temp => File.Copy(file, temp), null);
            }
        }
    }

    internal sealed class NoteMetadata
    {
        public int ThemeId { get; set; }
        public int TextSize { get; set; }
        public int? BackgroundOpacity { get; set; }
        public int? WindowOpacity { get; set; }
        public string TextColor { get; set; }
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public int TextPreset { get; set; }
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public TextMarks Marks { get; set; }
        public System.Drawing.Rectangle? Bounds { get; set; }
        public string Monitor { get; set; }
        public System.Drawing.Rectangle? WorkingArea { get; set; }
        public int Dpi { get; set; }
        public bool? Pinned { get; set; }
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string LocalHistoryKey { get; set; }
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double? ExpandedHeight { get; set; }
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public bool Collapsed { get; set; }
    }
}
