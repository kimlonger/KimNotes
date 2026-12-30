using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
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
        }

        private static readonly object cacheLock = new object();
        // Open catalogs hold the strong reference. After the last one closes
        // its full-text index may be reclaimed without waiting for app exit.
        private static volatile WeakReference<NoteIndex> current;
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
                var cache = current;
                if (cache != null && cache.TryGetTarget(out var loadedIndex)
                    && string.Equals(loadedIndex.indexPath, path, StringComparison.OrdinalIgnoreCase)) return loadedIndex;
                var index = new NoteIndex(path);
                try
                {
                    if (File.Exists(path))
                    {
                        using (var stream = File.OpenText(path))
                        using (var json = new JsonTextReader(stream))
                        {
                            var loaded = JsonSerializer.CreateDefault().Deserialize<Dictionary<string, Entry>>(json);
                            if (loaded != null) foreach (var kv in loaded) index.map[kv.Key] = kv.Value;
                        }
                    }
                }
                catch { /* A damaged cache can always be rebuilt from note files. */ }
                current = new WeakReference<NoteIndex>(index);
                return index;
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

        // Saving one note must not wait for a scan or load index.json on the
        // UI thread. A cold catalog compares size and mtime when it next opens.
        internal static void UpdateFromText(string path, RichTextBox editor)
        {
            var cache = current;
            if (cache == null || !cache.TryGetTarget(out var index) ||
                !string.Equals(index.indexPath, Path.Combine(Storage.Root, "index.json"), StringComparison.OrdinalIgnoreCase)) return;
            var file = new FileInfo(path);
            if (file.Exists) index.Set(path, FromText(editor.Text, file.LastWriteTime, file.Length));
        }

        internal static Entry FromText(string text, DateTime modified, long length)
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
                Mtime = modified.Ticks, Length = length,
                Title = lines.Count > 0 ? lines[0] : "（空便签）",
                Summary = string.Join("\n", lines.Skip(1)), SearchText = text.ToLowerInvariant()
            };
        }

        internal static Entry ReadPreview(RichTextBox reader, string path, DateTime modified, long length)
        {
            // Never ask RichEdit to decode bitmaps/OLE objects for a text preview.
            reader.Clear();
            // Keep the original RTF bytes/code page intact; decoding an ANSI RTF as
            // UTF-8 before RichEdit reads \ansicpg corrupts accented/CJK characters.
            using (var text = new MemoryStream())
            {
                // The catalog reads a snapshot. Saving or deleting the note
                // should not be blocked by this background scan.
                using (var source = Storage.OpenSnapshot(path))
                    new RtfPreview(source).CopyTo(text);
                text.Position = 0;
                reader.LoadFile(text, RichTextBoxStreamType.RichText);
            }
            var preview = FromText(reader.Text, modified, length);
            preview.VerifiedEmpty = string.IsNullOrWhiteSpace(preview.SearchText);
            return preview;
        }

        internal static bool HasEmbeddedContent(string rtf)
        {
            if (string.IsNullOrEmpty(rtf)) return false;
            for (int i = 0; i < rtf.Length;)
            {
                if (rtf[i] == '{' && IsEmbeddedContentGroup(rtf, i)) return true;
                if (rtf[i] == '\\') SkipControl(rtf, ref i);
                else i++;
            }
            return false;
        }

        private static bool IsEmbeddedContentGroup(string text, int start)
        {
            int i = start + 1;
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i + 1 < text.Length && text[i] == '\\' && text[i + 1] == '*')
            { i += 2; while (i < text.Length && char.IsWhiteSpace(text[i])) i++; }
            if (i >= text.Length || text[i++] != '\\') return false;
            int word = i;
            while (i < text.Length && char.IsLetter(text[i])) i++;
            var destination = text.Substring(word, i - word);
            return destination == "pict" || destination == "object" || destination == "shppict" || destination == "nonshppict";
        }

        private static void SkipControl(string text, ref int position)
        {
            position++;
            if (position >= text.Length) return;
            if (!char.IsLetter(text[position]))
            {
                if (text[position] == '\'' && position + 2 < text.Length) position += 3;
                else position++;
                return;
            }
            int start = position;
            while (position < text.Length && char.IsLetter(text[position])) position++;
            bool binary = position - start == 3 && string.CompareOrdinal(text, start, "bin", 0, 3) == 0;
            if (position < text.Length && text[position] == '-') position++;
            int numberStart = position;
            while (position < text.Length && char.IsDigit(text[position])) position++;
            int count = 0;
            if (binary) int.TryParse(text.Substring(numberStart, position - numberStart), out count);
            if (position < text.Length && text[position] == ' ') position++;
            if (binary && count > 0) position += Math.Min(count, text.Length - position);
        }

        public void Remove(string fileName) { lock (gate) if (map.Remove(fileName)) { dirty = true; version++; } }

        internal long Revision { get { lock (gate) return version; } }

        // A successful enumeration only proves absence inside that folder.
        // Don't discard a note saved during the scan, or one in another store.
        internal void PruneFolder(string folder, HashSet<string> existing, long revision)
        {
            string root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var separators = new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };
            lock (gate)
            {
                if (version != revision) return;
                foreach (var key in map.Keys.Where(name => name.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                    && name.IndexOfAny(separators, root.Length) < 0 && !existing.Contains(name)).ToArray())
                {
                    map.Remove(key);
                    dirty = true;
                    version++;
                }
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
                        using (var stream = File.CreateText(temp))
                        using (var json = new JsonTextWriter(stream))
                            JsonSerializer.CreateDefault().Serialize(json, snapshot);
                    });
                    lock (gate) if (version == savedVersion) dirty = false;
                }
                catch { /* Rebuild later; original documents remain intact. */ }
            }
        }
    }
}
