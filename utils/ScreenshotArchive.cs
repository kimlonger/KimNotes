using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace KimNotes.utils
{
    // Separate from exported screenshots: closing a floating window is reversible.
    internal static class ScreenshotArchive
    {
        private static readonly Dictionary<string, TemporaryFrame> temporary = new Dictionary<string, TemporaryFrame>();
        private static string Folder => Path.Combine(Storage.Root, "screenshot-history");
        private static readonly object queueLock = new object();
        private static string pendingId;
        private static Task<bool> pendingWrite;
        private static long lastTicks;
        private const long PrivateBudget = 32L * 1024 * 1024;
        private static bool compressing;
        private static string lastPrivateEdit;

        private static string NewId()
        {
            long ticks;
            lock (queueLock) ticks = lastTicks = Math.Max(lastTicks + 1, DateTime.UtcNow.Ticks);
            return ticks.ToString("D19") + "-" + Guid.NewGuid().ToString("N") + ".png";
        }

        private static string[] FilesOnDisk()
            => Directory.Exists(Folder) ? Directory.GetFiles(Folder, "*.png").Select(Path.GetFileName)
                .OrderByDescending(k => k, StringComparer.Ordinal).ToArray() : Array.Empty<string>();

        internal static string[] List(bool incognito)
        {
            if (incognito) lock (temporary) return temporary.Keys.OrderByDescending(k => k, StringComparer.Ordinal).ToArray();
            string pending;
            lock (queueLock) pending = pendingId;
            var files = FilesOnDisk();
            if (pending == null || Array.IndexOf(files, pending) >= 0) return files;
            return files.Concat(new[] { pending }).OrderByDescending(k => k, StringComparer.Ordinal).ToArray();
        }

        // At most one independent GDI+ snapshot, only for ordinary pins. Tiny
        // images and images over 36 MiB stay on the direct path. Never hand a
        // bitmap still owned by a control to a worker, or queue large copies.
        internal static Task<bool> TrySaveNew(Image image, out string id)
        {
            id = null;
            if (!(image is Bitmap source)) return null;
            long pixels = (long)source.Width * source.Height;
            if (pixels < 256 * 1024 || pixels > 9 * 1024 * 1024) return null;
            lock (queueLock)
            {
                if (pendingWrite != null) return null;
                string key = NewId();
                Bitmap copy;
                try { copy = (Bitmap)source.Clone(); }
                catch (OutOfMemoryException) { return null; }
                try
                {
                    var task = Task.Run(() =>
                    {
                        try
                        {
                            using (copy) WritePng(copy, key);
                            return true;
                        }
                        catch (Exception error) { Program.LogError(error); return false; }
                        finally
                        {
                            lock (queueLock) { pendingId = null; pendingWrite = null; }
                        }
                    });
                    id = pendingId = key;
                    return pendingWrite = task;
                }
                catch { copy.Dispose(); throw; }
            }
        }

        private static void WaitForWrite(string id)
        {
            Task<bool> writing;
            lock (queueLock) writing = pendingId == id ? pendingWrite : null;
            writing?.GetAwaiter().GetResult();
        }

        // A single encoder drains at most 32 MiB of immutable pending pixels.
        // Until it finishes, the user can reopen, edit or delete the pin.
        internal static string SavePrivatePin(Image image, string id)
        {
            if (id != null && Path.GetFileName(id) != id) throw new InvalidDataException("无效的贴图记录。");
            long pixels = (long)image.Width * image.Height;
            if (image is Bitmap && pixels >= 256 * 1024 && pixels <= PrivateBudget / 4)
            {
                lock (temporary)
                {
                    long queued = temporary.Where(pair => pair.Key != id && pair.Value.Pending)
                        .Sum(pair => pair.Value.StoredBytes);
                    var rawBytes = TemporaryFrame.BufferBytes(pixels * 4);
                    if (queued + rawBytes <= PrivateBudget)
                    {
                        string key = id ?? NewId();
                        var snapshot = new TemporaryFrame(image, true);
                        if (!compressing)
                        {
                            // Worker waits for this lock before picking up any work.
                            try { Task.Run(CompressPrivate); }
                            catch { snapshot.Release(); throw; }
                            compressing = true;
                        }
                        StorePrivate(key, snapshot);
                        return key;
                    }
                }
            }
            // Don't queue more uncompressed copies when a burst fills the budget.
            return Save(image, true, id);
        }

        private static void CompressPrivate()
        {
            while (true)
            {
                KeyValuePair<string, TemporaryFrame> job;
                lock (temporary)
                {
                    job = temporary.FirstOrDefault(pair => pair.Value.Pending);
                    if (job.Value == null) { compressing = false; return; }
                    job.Value.Retain();
                }
                TemporaryFrame result = null;
                try { result = job.Value.Compressed(); }
                catch (Exception error) { Program.LogError(error); } // the raw entry stays usable
                finally { job.Value.Release(); }
                lock (temporary)
                {
                    // A later edit, deletion or eviction wins over this completion.
                    if (!temporary.TryGetValue(job.Key, out var current) || current != job.Value)
                    {
                        result?.Release();
                        continue;
                    }
                    if (result == null) current.Finish();
                    else
                    {
                        temporary[job.Key] = result;
                        current.Retire();
                    }
                    TrimPrivate();
                }
            }
        }

        private static void StorePrivate(string id, TemporaryFrame frame)
        {
            if (temporary.TryGetValue(id, out var previous)) previous.Retire();
            temporary[id] = frame;
            lastPrivateEdit = id;
            TrimPrivate();
        }

        private static void RemovePrivate(string key)
        {
            if (temporary.TryGetValue(key, out var frame)) frame.Retire();
            temporary.Remove(key);
            if (key == lastPrivateEdit) lastPrivateEdit = null;
        }

        private static void TrimPrivate()
        {
            // Charging staged pixels against the compressed cache would evict
            // small pins before the size of even a solid-color image is known.
            long bytes = 0;
            int count = 0;
            foreach (string key in List(true).OrderByDescending(key => key == lastPrivateEdit))
            {
                var frame = temporary[key];
                if (!frame.Pending) bytes += frame.StoredBytes;
                if (++count > 20 || (count > 1 && bytes > PrivateBudget)) RemovePrivate(key);
            }
        }

        internal static string Save(Image image, bool incognito, string id = null)
        {
            if (image == null) return id;
            if (id == null) id = NewId();
            if (Path.GetFileName(id) != id) throw new InvalidDataException("无效的贴图记录。");
            if (incognito)
            {
                var entry = new TemporaryFrame(image);
                lock (temporary) StorePrivate(id, entry);
            }
            else
            {
                WaitForWrite(id);
                WritePng(image, id);
            }
            return id;
        }

        private static void WritePng(Image image, string id)
        {
            Storage.Write(Path.Combine(Folder, id), temp => image.Save(temp, ImageFormat.Png));
            // Cache is bounded. The user's exported files are never removed.
            long bytes = 0; int count = 0;
            foreach (string key in FilesOnDisk())
            {
                string path = Path.Combine(Folder, key);
                try
                {
                    bytes += new FileInfo(path).Length;
                    var backup = new FileInfo(path + ".bak");
                    if (backup.Exists) bytes += backup.Length;
                    count++;
                    if (key != id && (count > 50 || (count > 1 && bytes > 256L * 1024 * 1024)))
                        DeleteFile(path);
                }
                catch (FileNotFoundException) { } // Another window already removed this entry.
                catch (DirectoryNotFoundException) { }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
                {
                    // Pruning an older, locked image must not turn a successful save into a retry.
                    Program.LogError(error);
                }
            }
        }

        internal static void Delete(string id, bool incognito)
        {
            if (string.IsNullOrEmpty(id) || Path.GetFileName(id) != id)
                throw new InvalidDataException("无效的贴图记录。");
            if (incognito)
            {
                lock (temporary) RemovePrivate(id);
                return;
            }
            // Only remove our history cache, never the user's exported image.
            WaitForWrite(id);
            DeleteFile(Path.Combine(Folder, id));
        }

        private static void DeleteFile(string path)
        {
            File.Delete(path + ".bak");
            File.Delete(path);
        }

        internal static Bitmap Load(string id, bool incognito)
        {
            if (Path.GetFileName(id) != id) throw new InvalidDataException("无效的贴图记录。");
            if (incognito)
            {
                TemporaryFrame entry;
                lock (temporary)
                {
                    if (!temporary.TryGetValue(id, out entry)) return null;
                    entry.Retain();
                }
                try { return entry.Open(); }
                finally { entry.Release(); }
            }
            WaitForWrite(id);
            foreach (var suffix in new[] { "", ".bak" })
            {
                try { using (var image = Image.FromFile(Path.Combine(Folder, id) + suffix)) return new Bitmap(image); }
                catch (Exception e) when (e is IOException || e is ArgumentException || e is OutOfMemoryException) { }
            }
            return null;
        }
    }
}
