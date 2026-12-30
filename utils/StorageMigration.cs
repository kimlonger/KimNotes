using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace KimNotes.utils
{
    internal enum StorageKind { Notes, Todos, Images }

    /// <summary>
    /// 对应 WPF StorageMigration：安全校验与分阶段数据目录迁移（便签/待办/贴图），支持冲突检查与回滚。
    /// </summary>
    internal static class StorageMigration
    {
        internal sealed class MigrationTask
        {
            internal StorageKind Kind;
            internal string Source;
            internal string Destination;
            internal bool CopyFiles;
        }

        internal static bool ValidateDirectory(string rawPath, out string normalized, out string error)
        {
            normalized = null;
            error = null;
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                error = "目录路径不能为空。";
                return false;
            }
            string candidate = rawPath.Trim();
            try
            {
                normalized = Path.GetFullPath(candidate);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                error = "目录路径格式无效。";
                return false;
            }

            try
            {
                Directory.CreateDirectory(normalized);
                string probe = Path.Combine(normalized, ".kn-write-probe-" + Guid.NewGuid().ToString("N") + ".tmp");
                using (File.Create(probe, 64, FileOptions.DeleteOnClose)) { }
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                error = "目录不可写：" + ex.Message;
                return false;
            }
        }

        internal static string ComparablePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try { path = Path.GetFullPath(path.Trim()); }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) { }
            return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToUpperInvariant();
        }

        internal static bool IsSamePath(string a, string b) =>
            string.Equals(ComparablePath(a), ComparablePath(b), StringComparison.OrdinalIgnoreCase);

        internal static bool IsNestedInside(string parent, string child)
        {
            string p = ComparablePath(parent);
            string c = ComparablePath(child);
            if (p.Length == 0 || c.Length == 0) return false;
            if (string.Equals(p, c, StringComparison.OrdinalIgnoreCase)) return false;
            string prefix = p + Path.DirectorySeparatorChar;
            return c.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool HasMigratableFiles(string source, StorageKind kind)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(source) || !Directory.Exists(source)) return false;
                return EnumerateRelativeFiles(source, kind).Any();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return false;
            }
        }

        internal static void Execute(IReadOnlyList<MigrationTask> tasks)
        {
            if (tasks == null || tasks.Count == 0) return;

            foreach (var open in Application.OpenForms.OfType<note>().ToArray())
            {
                if (!open.IsDisposed && !open.SaveCurrentNoteSafe())
                    throw new IOException("请先解决便签保存问题，再迁移目录。");
            }
            if (!TodoStore.TryFlush())
                throw new IOException("待办尚未保存成功，无法迁移目录。");

            var createdFiles = new List<string>();
            var createdDirs = new List<string>();
            try
            {
                var plannedCopies = new List<(string Src, string Dst)>();
                foreach (var task in tasks)
                {
                    if (!ValidateDirectory(task.Destination, out string destFull, out string err))
                        throw new IOException(err);
                    if (!task.CopyFiles || IsSamePath(task.Source, destFull)) continue;
                    if (IsNestedInside(task.Source, destFull))
                        throw new IOException("目标目录不能位于原目录内部：" + destFull);
                    if (!Directory.Exists(task.Source)) continue;

                    string srcFull = Path.GetFullPath(task.Source);
                    foreach (string rel in EnumerateRelativeFiles(srcFull, task.Kind))
                    {
                        string srcFile = Path.Combine(srcFull, rel);
                        string dstFile = Path.Combine(destFull, rel);
                        if (File.Exists(dstFile) && !SameFile(srcFile, dstFile))
                            throw new IOException("目标目录已存在不同内容的文件：" + dstFile);
                        if (!File.Exists(dstFile))
                            plannedCopies.Add((srcFile, dstFile));
                    }
                }

                foreach (var (src, dst) in plannedCopies)
                {
                    string dir = Path.GetDirectoryName(dst);
                    if (!Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                        createdDirs.Add(dir);
                    }
                    string tmp = dst + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        File.Copy(src, tmp, true);
                        using (var fs = new FileStream(tmp, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                            fs.Flush(true);
                        File.Move(tmp, dst);
                        createdFiles.Add(dst);
                    }
                    finally
                    {
                        if (File.Exists(tmp)) try { File.Delete(tmp); } catch { }
                    }
                }
            }
            catch
            {
                for (int i = createdFiles.Count - 1; i >= 0; i--)
                    try { if (File.Exists(createdFiles[i])) File.Delete(createdFiles[i]); } catch { }
                for (int i = createdDirs.Count - 1; i >= 0; i--)
                    try { if (Directory.Exists(createdDirs[i]) && !Directory.EnumerateFileSystemEntries(createdDirs[i]).Any()) Directory.Delete(createdDirs[i]); } catch { }
                throw;
            }
        }

        private static IEnumerable<string> EnumerateRelativeFiles(string root, StorageKind kind)
        {
            if (kind == StorageKind.Notes)
            {
                foreach (var f in Directory.EnumerateFiles(root))
                {
                    if (f.EndsWith(".rtf", StringComparison.OrdinalIgnoreCase) ||
                        f.EndsWith(".rtf.bak", StringComparison.OrdinalIgnoreCase) ||
                        f.EndsWith(".rtf.meta.json", StringComparison.OrdinalIgnoreCase) ||
                        f.EndsWith(".rtf.meta.json.bak", StringComparison.OrdinalIgnoreCase))
                    {
                        yield return Path.GetFileName(f);
                    }
                }
            }
            else if (kind == StorageKind.Todos)
            {
                string[] names = { "todos.json", "todos.json.bak", "reminders-fired.json", "reminders-fired.json.bak" };
                foreach (var name in names)
                {
                    string p = Path.Combine(root, name);
                    if (File.Exists(p)) yield return name;
                }
            }
            else if (kind == StorageKind.Images)
            {
                foreach (var f in Directory.EnumerateFiles(root))
                {
                    string ext = Path.GetExtension(f);
                    if (string.Equals(ext, ".png", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(ext, ".jpg", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(ext, ".jpeg", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(ext, ".bmp", StringComparison.OrdinalIgnoreCase))
                    {
                        yield return Path.GetFileName(f);
                    }
                }
            }
        }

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
    }
}
