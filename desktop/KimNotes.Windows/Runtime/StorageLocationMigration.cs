using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using KimNotes.utils;
using KimNotes.Windows.Notes;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace KimNotes.Windows.Runtime
{
    internal sealed class StorageLocationMigration : IDisposable
    {
        private readonly List<Copy> copies = new List<Copy>();
        private bool completed;

        internal static string[] ReadSource(string directory)
        {
            try { return Directory.GetFiles(directory); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                throw new IOException("无法读取旧保存目录。请恢复目录后重试，或取消勾选「迁移数据」，仅切换位置。\n" + directory, error);
            }
        }

        internal static void CheckWritableDirectory(string directory)
        {
            Directory.CreateDirectory(directory);
            string probe = Path.Combine(directory, Path.GetRandomFileName());
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
        }

        internal void Prepare(string source, string destination, bool isNoteDirectory)
        {
            var files = ReadSource(source);
            foreach (string file in files)
            {
                string name = Path.GetFileName(file);
                if (isNoteDirectory ? !Storage.IsNoteFile(name) : !IsExportedImage(name)) continue;
                string target = Path.Combine(destination, name);
                if (Directory.Exists(target))
                    throw new IOException("目标位置已有同名文件夹，请移开该文件夹后重试：" + target);
                if (File.Exists(target) && Storage.SameContents(file, target)) continue;
                Stage(file, target, overwriteExisting: true);
            }
            if (!isNoteDirectory) return;
            var sourceFiles = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
            var accounts = Directory.Exists(CloudStore.Root)
                ? Directory.GetDirectories(CloudStore.Root).Select(Path.GetFileName).Where(id => Guid.TryParse(id, out _)).ToList()
                : new List<string>();
            if (CloudStore.UserId != null) accounts.Add(CloudStore.UserId);
            foreach (string file in files.Where(p => p.EndsWith(".rtf", StringComparison.OrdinalIgnoreCase)))
            {
                foreach (string suffix in Storage.NoteFileSuffixes)
                {
                    if (sourceFiles.Contains(file + suffix)) continue;
                    string target = Path.Combine(destination, Path.GetFileName(file) + suffix);
                    if (Directory.Exists(target))
                        throw new IOException("目标位置已有同名文件夹，请移开该文件夹后重试：" + target);
                    if (File.Exists(target)) copies.Add(new Copy(target, overwriteExisting: true) { Remove = true });
                }
                PreserveLegacyHistory(file, destination, accounts);
            }
        }

        // Old builds stored history by basename. Carry that association into the copied sidecar
        // only when there is existing history, keeping the source and rollback backups untouched.
        private void PreserveLegacyHistory(string source, string destination, List<string> accounts)
        {
            string key = NoteLocalHistory.DocumentKey(source, new NoteMetadata());
            if (!NoteLocalHistory.HasStoredVersions(key, accounts)) return;
            string sidecar = source + ".meta.json";
            JObject metadata = Storage.ReadJson(sidecar,
                () => JObject.FromObject(new NoteMetadata { ThemeId = NoteTheme.Current().Id }), restoreBackup: false);
            if (!string.IsNullOrEmpty(metadata.Value<string>("LocalHistoryKey"))) return;
            metadata["LocalHistoryKey"] = key;
            string target = Path.Combine(destination, Path.GetFileName(sidecar));
            string content = metadata.ToString(Formatting.None);
            var staged = copies.Find(copy => string.Equals(copy.Target, target, StringComparison.OrdinalIgnoreCase));
            if (staged == null) StageText(target, content);
            else
            {
                File.WriteAllText(staged.Staged, content);
                staged.Remove = false;
                staged.Digest = Digest(staged.Staged);
            }
        }

        internal static void InitializeTodoDirectory(string source, string destination)
        {
            using var migration = new StorageLocationMigration();
            try
            {
                TodoStore.ValidateMigrationData(source);
                var originals = new HashSet<string>(ReadSource(source), StringComparer.OrdinalIgnoreCase);
                bool hasLegacyData = TodoStore.StorageFiles.Any(name => originals.Contains(Path.Combine(source, name)));
                CheckWritableDirectory(destination);
                if (hasLegacyData)
                {
                    migration.PrepareTodos(source, destination);
                    migration.Apply();
                    foreach (string name in TodoStore.StorageFiles)
                    {
                        string from = Path.Combine(source, name);
                        string to = Path.Combine(destination, name);
                        if (originals.Contains(from) ? !Storage.SameContents(from, to) : File.Exists(from) || File.Exists(to))
                            throw new IOException("迁移期间待办文件发生变化，已保留原目录。");
                    }
                }
                // If only the new folder exists (for example after restoring a profile), use its actual data.
                TodoStore.ValidateMigrationData(destination);
                InitConfig.CommitDefaultTodoDirectory(destination);
                migration.Complete();
            }
            catch (Exception error) when (error is IOException || error is InvalidDataException ||
                error is UnauthorizedAccessException || error is System.Security.SecurityException || error is JsonException)
            {
                string rollback = migration.RollBack();
                Program.LogError(new IOException("待办目录未切换，下次启动将重试。" + rollback, error));
            }
        }

        internal void PrepareTodos(string source, string destination)
        {
            var sourceFiles = new HashSet<string>(ReadSource(source), StringComparer.OrdinalIgnoreCase);
            foreach (string name in TodoStore.StorageFiles)
            {
                string file = Path.Combine(source, name);
                string target = Path.Combine(destination, name);
                bool hasSource = sourceFiles.Contains(file);
                if (File.Exists(target) && hasSource && Storage.SameContents(file, target)) continue;
                if (File.Exists(target) || Directory.Exists(target))
                    throw new IOException("目标位置已有不同的待办数据。请选择其他目录，或取消勾选「迁移数据」以使用目标目录的数据。\n" + destination);
                if (hasSource) Stage(file, target, overwriteExisting: false);
            }
        }

        internal void PrepareNoteSync(string source, string destination, string original)
        {
            string[] accounts;
            try { accounts = Directory.GetDirectories(CloudStore.Root); }
            catch (DirectoryNotFoundException) { return; }
            var names = new HashSet<string>(Directory.GetFiles(source, "*.rtf").Select(Path.GetFileName), StringComparer.OrdinalIgnoreCase);
            foreach (string account in accounts)
            {
                string id = Path.GetFileName(account);
                if (!Guid.TryParse(id, out _)) continue;
                string sourceFile = CloudStore.StateFile(id, source, original);
                string targetFile = CloudStore.StateFile(id, destination, original);
                bool hasSource = CloudStore.StateFileExists(sourceFile) || CloudStore.StateFileExists(sourceFile + ".bak");
                bool hasTarget = CloudStore.StateFileExists(targetFile) || CloudStore.StateFileExists(targetFile + ".bak");
                if (!hasSource && !hasTarget) continue;
                var from = CloudStore.ReadState(id, source, original, restoreBackup: false);
                var to = CloudStore.ReadState(id, destination, original, restoreBackup: false);
                var imported = new HashSet<string>(from.Notes.Where(p => names.Contains(p.Key)).Select(p => p.Value.RemoteId));
                foreach (var entry in to.Notes.ToArray())
                {
                    // Overwriting a destination file also replaces its filename-to-cloud binding.
                    // A note which has never synced in the source must be discovered as new.
                    if (!names.Contains(entry.Key))
                    {
                        if (string.IsNullOrWhiteSpace(entry.Value.RemoteId) || !imported.Contains(entry.Value.RemoteId)) continue;
                        if (entry.Value.Pending != null || entry.Value.DeleteRequested || File.Exists(Path.Combine(destination, entry.Key)))
                            throw new IOException("目标目录已有同一张云端便签的不同文件名，无法合并两份编辑记录。请选择空目录迁移，或仅切换位置。\n" + entry.Key);
                    }
                    to.Notes.Remove(entry.Key);
                }
                foreach (string name in names)
                    if (from.Notes.TryGetValue(name, out var record)) to.Notes.Add(name, record);
                // A deletion has no RTF to copy. Carry it only where it cannot delete a different destination note.
                foreach (var entry in from.Notes)
                    if ((entry.Value.DeleteRequested || entry.Value.Pending?.Value<string>("action") == "delete") &&
                        !to.Notes.ContainsKey(entry.Key) && !File.Exists(Path.Combine(destination, entry.Key)))
                        to.Notes.Add(entry.Key, entry.Value);
                foreach (var image in from.Images) to.Images[image.Key] = image.Value;
                // The union may contain bindings last seen at different cursors. Bootstrap once,
                // leaving deferred changes and pending uploads available for their normal retries.
                to.Cursor = "0";
                to.BootstrapAfter = to.BootstrapCursor = null;
                to.BootstrapComplete = false;
                string content = JsonConvert.SerializeObject(to);
                Directory.CreateDirectory(Path.GetDirectoryName(targetFile));
                StageText(targetFile, content);
                if (File.Exists(targetFile + ".bak")) StageText(targetFile + ".bak", content);
            }
        }

        private void StageText(string target, string content)
        {
            var copy = new Copy(target, overwriteExisting: true);
            copies.Add(copy);
            File.WriteAllText(copy.Staged, content);
            copy.Digest = Digest(copy.Staged);
        }

        private void Stage(string file, string target, bool overwriteExisting)
        {
            var copy = new Copy(target, overwriteExisting);
            copies.Add(copy);
            File.Copy(file, copy.Staged);
            var attributes = File.GetAttributes(copy.Staged);
            if ((attributes & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(copy.Staged, attributes & ~FileAttributes.ReadOnly);
            using (var stream = new FileStream(copy.Staged, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            using (var hash = SHA256.Create())
            {
                stream.Flush(true);
                copy.Digest = hash.ComputeHash(stream);
            }
        }

        internal void Apply()
        {
            foreach (var copy in copies)
            {
                if (copy.Remove)
                {
                    // The source lacks this sidecar/backup. Never attach the overwritten note's
                    // cloud identity, history identity, theme, or document backup to the incoming RTF.
                    File.Move(copy.Target, copy.Backup);
                    copy.Installed = true;
                    continue;
                }
                copy.ReplacesExisting = copy.OverwriteExisting && File.Exists(copy.Target);
                if (copy.ReplacesExisting) File.Replace(copy.Staged, copy.Target, copy.Backup);
                else File.Move(copy.Staged, copy.Target);
                copy.Installed = true;
            }
        }

        internal void Complete() => completed = true;

        internal string RollBack()
        {
            string failedTarget = null;
            for (int i = copies.Count - 1; i >= 0; i--)
            {
                var copy = copies[i];
                try
                {
                    bool hasBackup = File.Exists(copy.Backup);
                    if (!copy.Installed && !hasBackup) continue;
                    if (copy.Remove)
                    {
                        // File.Move deliberately refuses to overwrite a file created after the switch.
                        File.Move(copy.Backup, copy.Target);
                        continue;
                    }
                    if (copy.Installed && copy.ReplacesExisting && !hasBackup)
                        throw new IOException("找不到迁移前的文件备份：" + copy.Backup);

                    if (!File.Exists(copy.Target))
                    {
                        if (hasBackup) File.Move(copy.Backup, copy.Target);
                        continue;
                    }
                    if (!Digest(copy.Target).SequenceEqual(copy.Digest))
                        throw new IOException("目标文件在迁移期间发生变化：" + copy.Target);
                    if (hasBackup) File.Replace(copy.Backup, copy.Target, null);
                    else File.Delete(copy.Target);
                }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
                {
                    Program.LogError(error);
                    failedTarget = copy.Target;
                }
            }
            return failedTarget == null ? "" : "\n部分迁移文件未能恢复，请检查目标目录：" + Path.GetDirectoryName(failedTarget);
        }

        public void Dispose()
        {
            foreach (var copy in copies)
            {
                DeleteTemporary(copy.Staged);
                if (completed) DeleteTemporary(copy.Backup);
            }
        }

        private static bool IsExportedImage(string name) =>
            name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase);

        private static byte[] Digest(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var hash = SHA256.Create())
                return hash.ComputeHash(stream);
        }

        private static void DeleteTemporary(string path)
        {
            try { File.Delete(path); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { Program.LogError(error); }
        }

        private sealed class Copy
        {
            internal readonly string Target;
            internal readonly string Staged;
            internal readonly string Backup;
            internal readonly bool OverwriteExisting;
            internal byte[] Digest;
            internal bool ReplacesExisting;
            internal bool Installed;
            internal bool Remove;

            internal Copy(string target, bool overwriteExisting)
            {
                Target = target;
                OverwriteExisting = overwriteExisting;
                Staged = Storage.TemporaryPath(target);
                Backup = Path.ChangeExtension(Staged, ".migration-backup");
            }
        }
    }
}
