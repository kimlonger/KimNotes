using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Newtonsoft.Json;

namespace KimNotes.utils
{
    /// <summary>Disposable text previews; the original RTF remains the source of truth.</summary>
    internal class NoteIndex
    {
        public class Entry
        {
            public long Mtime { get; set; }
            public long Length { get; set; } = -1;
            public string Title { get; set; }
            public string Summary { get; set; }
            public string SearchText { get; set; }
            [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
            public bool VerifiedEmpty { get; set; }
            [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
            public bool IncludesImageMarkers { get; set; }
        }

        private static readonly object cacheLock = new object();
        private static volatile NoteIndex current;
        private readonly string indexPath;
        private readonly object gate = new object();
        private readonly object saveGate = new object();
        private readonly Dictionary<string, Entry> map = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        private bool dirty;
        private long version;

        private NoteIndex(string path) { indexPath = path; }

        public static NoteIndex Load()
        {
            string path = Path.Combine(Storage.Root, "index.json");
            lock (cacheLock)
            {
                if (current != null && string.Equals(current.indexPath, path, StringComparison.OrdinalIgnoreCase)) return current;
                var index = new NoteIndex(path);
                try
                {
                    if (File.Exists(path))
                    {
                        using var reader = new StreamReader(path);
                        using var json = new JsonTextReader(reader);
                        JsonSerializer.CreateDefault().Populate(json, index.map);
                    }
                }
                catch { index = new NoteIndex(path); } // Never expose a partially populated cache.
                return current = index;
            }
        }

        public bool TryGet(string fileName, DateTime mtime, out string title, out string summary, out string searchText)
        {
            Entry entry;
            bool found = TryGet(fileName, mtime, -1, out entry);
            title = entry?.Title; summary = entry?.Summary; searchText = entry?.SearchText;
            return found;
        }

        internal bool TryGet(string fileName, DateTime mtime, long length, out Entry entry)
        {
            lock (gate)
            {
                // Older caches and plain-text saves can omit pictures from the preview.
                if (map.TryGetValue(fileName, out entry) && entry != null && entry.Mtime == mtime.Ticks
                    && (length < 0 || entry.Length == length) && entry.SearchText != null
                    && (entry.VerifiedEmpty || !string.IsNullOrWhiteSpace(entry.SearchText))) return true;
                entry = null;
                return false;
            }
        }

        public void Set(string fileName, DateTime mtime, string title, string summary, string searchText)
        {
            long length;
            try { length = new FileInfo(fileName).Length; } catch { length = -1; }
            Set(fileName, new Entry { Mtime = mtime.Ticks, Length = length, Title = title, Summary = summary, SearchText = searchText });
        }

        internal void Set(string fileName, Entry entry)
        {
            lock (gate) { map[fileName] = entry; dirty = true; version++; }
        }

        // Called only after a note has been saved atomically. Keep this memory-only so
        // typing/autosave never rewrites or serializes the full index on the UI thread.
        internal static void UpdateFromText(string path, string plainText, bool includesImageMarkers = false)
        {
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists) return;
                Load().Set(path, FromText(plainText, file.LastWriteTime, file.Length, includesImageMarkers));
            }
            catch { /* Indexing must not turn a successful save into an error. */ }
        }

        internal static Entry FromText(string text, DateTime modified, long length, bool includesImageMarkers = false)
        {
            text = text ?? "";
            var lines = new List<string>();
            using (var reader = new StringReader(text))
            {
                string line;
                while (lines.Count < 5 && (line = reader.ReadLine()) != null)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    line = line.TrimEnd();
                    // Native previews must stay small even for a pasted single-line document.
                    if (line.Length > 256)
                    {
                        int end = char.IsHighSurrogate(line[255]) ? 255 : 256;
                        line = line.Substring(0, end) + "…";
                    }
                    lines.Add(line);
                }
            }
            return new Entry {
                Mtime = modified.Ticks, Length = length, IncludesImageMarkers = includesImageMarkers,
                VerifiedEmpty = includesImageMarkers && string.IsNullOrWhiteSpace(text),
                Title = lines.Count > 0 ? lines[0] : "（空便签）",
                Summary = string.Join("\n", lines.Skip(1)), SearchText = text.ToLowerInvariant()
            };
        }

        public void Remove(string fileName) { lock (gate) if (map.Remove(fileName)) { dirty = true; version++; } }

        // A batch of remote deletes must not load or serialize every note on the UI thread.
        internal static void ForgetDeleted(string path) => current?.Remove(path);

        internal void PruneMissing(string directory, FileInfo[] files, CancellationToken token)
        {
            if (!Directory.Exists(directory)) return;
            // Use the full scan, not the account-filtered list or a page of previews.
            var present = new HashSet<string>(files.Select(file => file.FullName), StringComparer.OrdinalIgnoreCase);
            KeyValuePair<string, Entry>[] candidates;
            lock (gate) candidates = map.Where(pair => !present.Contains(pair.Key)).ToArray();
            foreach (var pair in candidates)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (!pair.Key.EndsWith(".rtf", StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(Path.GetDirectoryName(pair.Key), directory, StringComparison.OrdinalIgnoreCase)) continue;
                    // A save may have happened after enumeration. File.Exists would also
                    // report false for inaccessible files or a disconnected directory.
                    File.GetAttributes(pair.Key);
                }
                catch (FileNotFoundException)
                {
                    lock (gate)
                        if (map.TryGetValue(pair.Key, out var value) && ReferenceEquals(value, pair.Value)) Remove(pair.Key);
                }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
                    error is ArgumentException || error is NotSupportedException || error is System.Security.SecurityException) { }
            }
        }

        public void Save()
        {
            lock (saveGate)
            {
                if (Storage.Incognito) return;
                Dictionary<string, Entry> snapshot;
                long savedVersion;
                lock (gate)
                {
                    if (!dirty) return;
                    snapshot = new Dictionary<string, Entry>(map, StringComparer.OrdinalIgnoreCase);
                    savedVersion = version;
                }
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(indexPath));
                    Storage.Write(indexPath, temp =>
                    {
                        using var writer = new StreamWriter(temp, false, new System.Text.UTF8Encoding(false));
                        using var json = new JsonTextWriter(writer);
                        JsonSerializer.CreateDefault().Serialize(json, snapshot);
                    });
                    lock (gate) if (version == savedVersion) dirty = false;
                }
                catch { /* Rebuild later; original documents remain intact. */ }
            }
        }
    }
}
