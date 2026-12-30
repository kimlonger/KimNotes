using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using KimNotes.utils;

namespace KimNotes.Windows.Capture
{
    // The UI owns the queue. Workers only encode frozen images and update the disk archive in order.
    internal sealed class CaptureArchiveWrites
    {
        private readonly Dictionary<string, Task<Exception>> pending = new Dictionary<string, Task<Exception>>();
        private Task tail = Task.CompletedTask;

        internal void Queue(string id, BitmapSource image)
        {
            if (!image.IsFrozen)
            {
                image = image.CloneCurrentValue();
                image.Freeze();
            }

            PruneCompleted(id);
            var write = tail.ContinueWith(_ => Write(id, image), CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.Default);
            pending[id] = write;
            // Chain a zero-capture continuation on tail so completed image closures can be garbage collected.
            tail = write.ContinueWith(_ => { }, CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        private void PruneCompleted(string keepId)
        {
            if (pending.Count < 4) return;
            List<string> done = null;
            foreach (var pair in pending)
            {
                if (pair.Key == keepId) continue;
                var task = pair.Value;
                if (task.Status == TaskStatus.RanToCompletion && task.Result == null)
                {
                    if (done == null) done = new List<string>();
                    done.Add(pair.Key);
                }
            }
            if (done != null)
                foreach (string key in done) pending.Remove(key);
        }

        internal bool IsWriting(string id) => pending.TryGetValue(id, out var write) && !write.IsCompleted;

        internal Exception Wait(string id)
        {
            if (!pending.TryGetValue(id, out var write)) return null;
            pending.Remove(id);
            return write.GetAwaiter().GetResult();
        }

        internal void Drain() => tail.GetAwaiter().GetResult();

        private static Exception Write(string id, BitmapSource image)
        {
            try
            {
                ScreenshotArchive.SavePng(id, stream => CaptureBitmap.Write(stream, image, false));
                return null;
            }
            catch (Exception failure)
            {
                Program.LogError(failure);
                return failure;
            }
        }
    }
}
