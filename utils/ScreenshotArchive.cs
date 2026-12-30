using System;
using System.Collections.Generic;
using System.Windows.Media.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace KimNotes.utils
{
    // Separate from exported screenshots: closing a floating window is reversible.
    internal static class ScreenshotArchive
    {
        private sealed class PrivateFrame
        {
            internal BitmapSource Image;
            internal byte[] Png;
            internal bool Pending = true;
            internal long Bytes;
        }

        private static readonly Dictionary<string, PrivateFrame> temporary = new Dictionary<string, PrivateFrame>();
        private static Task privateEncoder;
        private static string latestPrivateEdit;
        private static string Folder => Path.Combine(Storage.Root, "screenshot-history");

        private static long lastTicks;
        internal static string NewId()
        {
            // Windows can return the same clock tick for a burst of captures.
            lock (temporary)
            {
                lastTicks = Math.Max(lastTicks + 1, DateTime.UtcNow.Ticks);
                return lastTicks.ToString("D19") + "-" + Guid.NewGuid().ToString("N") + ".png";
            }
        }
        internal static string[] List(bool incognito)
        {
            if (incognito)
            {
                lock (temporary) return temporary.Keys.OrderByDescending(k => k, StringComparer.Ordinal).ToArray();
            }
            return Directory.Exists(Folder) ? Directory.GetFiles(Folder, "*.png").Select(Path.GetFileName).OrderByDescending(k => k, StringComparer.Ordinal).ToArray() : new string[0];
        }

        internal static void ClearPrivate()
        {
            lock (temporary)
            {
                temporary.Clear();
                latestPrivateEdit = null;
            }
        }

        internal static void SavePrivate(string id, BitmapSource image)
        {
            if (string.IsNullOrEmpty(id) || Path.GetFileName(id) != id)
                throw new InvalidDataException("无效的贴图记录。");
            if (!image.IsFrozen)
            {
                image = image.CloneCurrentValue();
                image.Freeze();
            }
            lock (temporary)
            {
                latestPrivateEdit = id;
                temporary[id] = new PrivateFrame
                {
                    Image = image,
                    Bytes = (long)image.PixelWidth * image.PixelHeight * Math.Max(4, (image.Format.BitsPerPixel + 7) / 8)
                };
                TrimPrivate();
                // The history itself is the queue: replacing or evicting an entry also
                // releases its pending image. Only one encoder can hold an extra frame.
                privateEncoder ??= Task.Run(EncodePrivate);
            }
        }

        private static void TrimPrivate()
        {
            const long limit = 24L * 1024 * 1024;
            long pending = 0, stored = 0;
            int count = 0;
            foreach (var key in temporary.Keys.OrderByDescending(k => k == latestPrivateEdit)
                .ThenByDescending(k => k, StringComparer.Ordinal).ToArray())
            {
                var entry = temporary[key];
                // Bound raw frames separately so a single large capture doesn't evict
                // prior compressed history before its PNG size is known.
                long bytes = entry.Pending ? (pending += entry.Bytes) : (stored += entry.Bytes);
                if (++count > 20 || (count > 1 && bytes > limit)) temporary.Remove(key);
            }
        }

        private static void EncodePrivate()
        {
            while (true)
            {
                KeyValuePair<string, PrivateFrame> work;
                lock (temporary)
                {
                    work = temporary.FirstOrDefault(pair => pair.Value.Pending);
                    if (work.Value == null) { privateEncoder = null; return; }
                }
                byte[] png = null;
                try
                {
                    using var stream = new MemoryStream();
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(work.Value.Image));
                    encoder.Save(stream);
                    png = stream.ToArray();
                }
                catch (Exception) { /* Keep the frozen image and count its full size. */ }
                lock (temporary)
                {
                    if (!temporary.TryGetValue(work.Key, out var current) || current != work.Value) continue;
                    current.Pending = false;
                    if (png != null)
                    {
                        current.Png = png;
                        current.Bytes = png.Length;
                        current.Image = null;
                    }
                    TrimPrivate();
                }
            }
        }

        internal static bool Contains(string id, bool incognito)
        {
            if (!incognito) return File.Exists(Path.Combine(Folder, id));
            lock (temporary) return temporary.ContainsKey(id);
        }

        internal static void SavePng(string id, Action<Stream> encode)
        {
            if (string.IsNullOrEmpty(id) || Path.GetFileName(id) != id)
                throw new InvalidDataException("无效的贴图记录。");
            WriteFile(id, temporaryPath =>
            {
                using (var stream = File.Create(temporaryPath)) encode(stream);
            });
        }

        private static void WriteFile(string id, Action<string> write)
        {
            Storage.Write(Path.Combine(Folder, id), write);
            // Cache is bounded. The user's exported files are never removed.
            long bytes = 0; int count = 0;
            // A queued write may have outlived its previous cache entry.
            foreach (string key in List(false).OrderByDescending(key => key == id))
            {
                string path = Path.Combine(Folder, key);
                try { bytes += new FileInfo(path).Length; }
                catch (FileNotFoundException) { continue; } // A different pin was deleted during eviction.
                if (++count > 50 || (count > 1 && bytes > 256L * 1024 * 1024))
                { File.Delete(path); if (File.Exists(path + ".bak")) File.Delete(path + ".bak"); }
            }
        }

        internal static void Delete(string id, bool incognito)
        {
            if (string.IsNullOrEmpty(id) || Path.GetFileName(id) != id)
                throw new InvalidDataException("无效的贴图记录。");
            if (incognito)
            {
                lock (temporary) temporary.Remove(id);
                return;
            }
            // Only remove our history cache, never the user's exported image.
            if (!Directory.Exists(Folder)) return;
            string path = Path.Combine(Folder, id);
            File.Delete(path + ".bak");
            File.Delete(path);
        }

        internal static BitmapSource Load(string id, bool incognito)
        {
            if (string.IsNullOrEmpty(id) || Path.GetFileName(id) != id)
                throw new InvalidDataException("无效的贴图记录。");
            if (incognito)
            {
                byte[] pngBytes;
                lock (temporary)
                {
                    if (!temporary.TryGetValue(id, out var frame)) return null;
                    if (frame.Image != null) return frame.Image;
                    pngBytes = frame.Png;
                }
                using var ms = new MemoryStream(pngBytes, writable: false);
                var memFrame = BitmapFrame.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                memFrame.Freeze();
                return memFrame;
            }
            foreach (var suffix in new[] { "", ".bak" })
            {
                try
                {
                    using var stream = new FileStream(Path.Combine(Folder, id) + suffix, FileMode.Open,
                        FileAccess.Read, FileShare.Read | FileShare.Delete);
                    var frame = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    frame.Freeze();
                    return frame;
                }
                catch (Exception e) when (e is IOException || e is FileFormatException ||
                    e is ArgumentException || e is NotSupportedException || e is System.Runtime.InteropServices.COMException) { }
            }
            return null;
        }
    }
}
