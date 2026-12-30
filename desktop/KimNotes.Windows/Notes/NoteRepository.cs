using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Documents;
using KimNotes.utils;
using Newtonsoft.Json;

namespace KimNotes.Windows.Notes
{
    internal sealed class NoteRepository
    {
        internal string DirectoryPath => Path.GetFullPath(Path.Combine(InitConfig.GetConfigValue("notesPath"), "."));

        internal string[] VisibleFiles()
        {
            if (Storage.Incognito || !Directory.Exists(DirectoryPath)) return Array.Empty<string>();
            return Directory.EnumerateFiles(DirectoryPath, "*.rtf")
                .Where(CloudStore.CanShow).OrderByDescending(File.GetLastWriteTime).ToArray();
        }

        internal string Resolve(string file)
        {
            var full = Path.GetFullPath(Path.IsPathRooted(file) ? file : Path.Combine(DirectoryPath, file));
            if (Storage.Incognito || !string.Equals(Path.GetDirectoryName(full), DirectoryPath, StringComparison.OrdinalIgnoreCase)
                || !full.EndsWith(".rtf", StringComparison.OrdinalIgnoreCase) || !CloudStore.CanShow(full))
                throw new InvalidOperationException("当前无法打开这张便签。");
            return full;
        }

        internal FlowDocument Load(string path, bool repair = true) => Read(path, repair, NoteDocumentRtf.Read);

        internal FlowDocument LoadTextOnly(string path) => Read(path, false, NoteDocumentRtf.ReadTextOnlyDocument);

        internal string ReadPreview(string path) => Read(path, false, NoteDocumentRtf.ReadPreviewText);

        private static T Read<T>(string path, bool repair, Func<Stream, T> read)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("找不到这张便签。", path);
            var candidates = new[] { path, path + ".bak" };
            Exception failure = null;
            foreach (string candidate in candidates)
            {
                if (!File.Exists(candidate)) continue;
                try
                {
                    T document;
                    using (var stream = new FileStream(candidate, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                        document = read(stream);
                    if (candidate != path)
                    {
                        if (!File.Exists(path)) throw new FileNotFoundException("找不到这张便签。", path);
                        if (repair && !Storage.Incognito)
                        {
                            string recovery = Storage.TemporaryPath(path);
                            try
                            {
                                File.Copy(candidate, recovery);
                                // Record the exact fallback before replacing the file. A crash here
                                // must never turn a restored backup into a new cloud edit.
                                var metadata = Storage.MetadataForUpdate(path);
                                metadata.RecoveredHash = CloudStore.ContentHash(recovery) + ":" + metadata.ThemeId;
                                Storage.WriteText(path + ".meta.json", JsonConvert.SerializeObject(metadata));
                                File.Replace(recovery, path, Storage.DamagedCopyPath(path));
                                CloudStore.InvalidateHash(path);
                            }
                            finally { if (File.Exists(recovery)) File.Delete(recovery); }
                        }
                    }
                    return document;
                }
                // Only a parse failure should select an older version. Let file locks
                // and access errors reach the caller without touching either file.
                catch (Exception error) when (error is FileFormatException || error is ArgumentException)
                {
                    failure = error;
                }
            }
            if (!File.Exists(path)) throw new FileNotFoundException("找不到这张便签。", path);
            throw new IOException("无法读取便签，原文件已保留。", failure);
        }

        internal string NewPath(DateTime? createdAtUtc = null)
        {
            var created = createdAtUtc?.ToLocalTime() ?? DateTime.Now;
            string stamp = created.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
            return Path.Combine(DirectoryPath, $"{stamp}-{Guid.NewGuid():N}.rtf");
        }

        internal void Save(string path, FlowDocument document, string plainText, NoteMetadata metadata) =>
            SaveChecked(path, document, plainText, metadata, null);

        internal void SaveChecked(string path, FlowDocument document, string plainText, NoteMetadata metadata, Action beforeInstall)
        {
            CloudStore.ClaimForLocalSave(path);
            bool existing = File.Exists(path);
            if (!existing) metadata.CreatedOnMachine = Environment.MachineName;
            Storage.WriteChecked(path, temp =>
            {
                using (var stream = File.Create(temp)) NoteDocumentRtf.Write(document, stream);
            }, beforeInstall);
            if (existing)
            {
                // Storage.Write has atomically put the exact pre-edit document in the backup.
                try { NoteLocalHistory.CaptureAfterSave(path); }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
                {
                    Program.LogError(error);
                }
            }
            SaveMetadata(path, metadata);
            PublishSaved(path, plainText);
        }

        internal NoteLocalVersion[] ReadLocalVersions(string path, string before = null)
        {
            path = Resolve(path);
            return File.Exists(path) ? NoteLocalHistory.Read(path, before) : Array.Empty<NoteLocalVersion>();
        }

        internal FlowDocument PreviewLocalVersion(string path, string key)
        {
            path = ResolveExisting(path);
            using (var stream = File.OpenRead(NoteLocalHistory.Resolve(path, key)))
                return NoteDocumentRtf.Read(stream);
        }

        internal void PreserveLocalBeforeRestore(string path) =>
            NoteLocalHistory.PreserveBeforeRestore(ResolveExisting(path));

        internal bool RestoreLocalVersion(string path, string key)
        {
            path = ResolveExisting(path);
            string source = NoteLocalHistory.Resolve(path, key);
            if (Storage.SameContents(path, source)) return false;
            using var input = File.OpenRead(source);
            string text = NoteDocumentRtf.ReadPreviewText(input);

            CloudStore.ClaimForLocalSave(path);
            input.Position = 0;
            NoteLocalHistory.ApplyRestore(path, source, () => Storage.Write(path, temp =>
            {
                using (var output = File.Create(temp)) input.CopyTo(output);
            }));
            PublishSaved(path, text);
            return true;
        }

        private string ResolveExisting(string path)
        {
            path = Resolve(path);
            if (!File.Exists(path)) throw new FileNotFoundException("找不到这张便签。", path);
            return path;
        }

        private static void PublishSaved(string path, string plainText)
        {
            NoteIndex.UpdateFromText(path, plainText, includesImageMarkers: true);
            CloudSync.Current?.Saved(path);
            Storage.NotifyNotesChanged();
        }

        internal void SaveMetadata(string path, NoteMetadata metadata)
        {
            var previous = Storage.MetadataForUpdate(path);
            metadata.UnknownThemeKey = previous.ThemeId == metadata.ThemeId ? previous.UnknownThemeKey : null;
            metadata.LocalHistoryKey = NoteLocalHistory.DocumentKey(path, previous);
            metadata.SyncId = previous.SyncId ?? metadata.SyncId;
            metadata.RecoveredHash = previous.RecoveredHash != null && File.Exists(path) &&
                CloudStore.FileHash(path) == previous.RecoveredHash ? previous.RecoveredHash : null;
            if (metadata.CreatedOnMachine == null) metadata.CreatedOnMachine = previous.CreatedOnMachine;
            metadata.CreatedAtUtc = previous.CreatedAtUtc ?? metadata.CreatedAtUtc ?? Storage.NoteCreatedAtUtc(path, previous);
            Storage.WriteText(path + ".meta.json", JsonConvert.SerializeObject(metadata));
        }

        internal void Delete(string path)
        {
            path = Resolve(path);
            if (!File.Exists(path)) return;
            var recycle = Path.Combine(Storage.Root, "recycle", Guid.NewGuid().ToString("N"), Path.GetFileName(path));
            Storage.Write(recycle, temp => File.Copy(path, temp));
            var sidecars = new[] { ".bak", ".meta.json", ".meta.json.bak" }.Where(suffix => File.Exists(path + suffix)).ToArray();
            foreach (var suffix in sidecars)
                Storage.Write(recycle + suffix, temp => File.Copy(path + suffix, temp));

            var cloud = CloudSync.Current;
            if (cloud == null) File.Delete(path);
            else cloud.DeleteFile(path);
            foreach (var suffix in sidecars)
            {
                try { File.Delete(path + suffix); }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { Program.LogError(error); }
            }
            var index = NoteIndex.Load();
            index.Remove(path);
            index.Remove(Path.GetFileName(path));
            index.Save();
            Storage.NotifyNotesChanged();
        }
    }
}
