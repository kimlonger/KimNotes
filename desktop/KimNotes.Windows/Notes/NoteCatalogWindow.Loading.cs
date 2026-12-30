using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using KimNotes.utils;

namespace KimNotes.Windows.Notes
{
    internal sealed partial class NoteCatalogWindow
    {
        private CancellationTokenSource loadCancellation;
        private Task loadTask = Task.CompletedTask;
        private bool reloadRequested;
        private bool indexComplete;
        private int visibleFileCount;
        private string loadError;

        private Task Reload()
        {
            if (closed) return Task.CompletedTask;
            UpdateScope();
            if (loadCancellation != null)
            {
                reloadRequested = true;
                return loadTask;
            }

            if (displayedIncognito)
            {
                indexComplete = true;
                return ApplySearch(false);
            }

            loadError = null;
            UpdateResultStatus();
            var request = new CancellationTokenSource();
            loadCancellation = request;
            return loadTask = LoadAsync(displayedDirectory, request);
        }

        private void CancelLoad()
        {
            loadCancellation?.Cancel();
            loadCancellation = null;
            reloadRequested = false;
            visibleFileCount = 0;
            loadError = null;
        }

        // Ownership and pending deletes belong to the UI thread. Stay on that
        // dispatcher, but let input and painting through during a long scan.
        private async Task<FileInfo[]> VisibleFiles(FileInfo[] files, bool available, string directory,
            CancellationTokenSource request)
        {
            if (!CanPresent(request)) return null;
            var visible = new List<FileInfo>(files.Length);
            var slice = Stopwatch.StartNew();
            foreach (var file in files)
            {
                if (CloudStore.CanShow(file.FullName)) visible.Add(file);
                if (slice.ElapsedMilliseconds < 8) continue;
                await Dispatcher.Yield(DispatcherPriority.Background);
                if (!CanPresent(request)) return null;
                slice.Restart();
            }
            unavailableDirectory = available ? null : directory;
            visibleFileCount = visible.Count;
            return visible.ToArray();
        }

        private async Task LoadAsync(string directory, CancellationTokenSource request)
        {
            var token = request.Token;
            try
            {
                var scan = await Task.Run(() => ScanDirectory(directory, token), token).ConfigureAwait(false);
                var files = await Dispatcher.InvokeAsync(() => VisibleFiles(scan.Files, scan.Available, directory, request),
                    DispatcherPriority.Normal, token).Task.Unwrap().ConfigureAwait(false);
                if (files == null) return;
                var index = await Task.Run(NoteIndex.Load, token).ConfigureAwait(false);
                int firstCount = Math.Min(PageSize, files.Length);
                var initial = await ReadPreviews(index, files, 0, firstCount, token).ConfigureAwait(false);
                if (firstCount < files.Length)
                {
                    await Dispatcher.InvokeAsync(async () =>
                    {
                        if (!CanPresent(request) || indexComplete) return;
                        entries = initial;
                        _ = ApplySearch(true);
                        // Let the first page lay out before competing for WPF resources.
                        await Dispatcher.Yield(DispatcherPriority.Background);
                    }, DispatcherPriority.Normal, token).Task.Unwrap().ConfigureAwait(false);
                    // Show the first range progressively. Merge in file order regardless
                    // of which background reader finishes first.
                    int remaining = files.Length - firstCount;
                    int workers = Math.Max(1, Math.Min(Math.Min(4, Environment.ProcessorCount / 2), remaining / (PageSize * 3)));
                    var tasks = new Task<List<PreviewRecord>>[workers];
                    var prefix = initial;
                    void ShowProgress(List<PreviewRecord> partial)
                    {
                        if (Dispatcher.HasShutdownStarted || token.IsCancellationRequested) return;
                        var scanned = prefix.Concat(partial).ToList();
                        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                        {
                            if (!CanPresent(request) || indexComplete) return;
                            entries = scanned;
                            if (!string.IsNullOrWhiteSpace(search.Text) || (ResultScroll()?.VerticalOffset ?? 0) > 0)
                                _ = ApplySearch(true);
                        }));
                    }
                    for (int i = 0; i < workers; i++)
                    {
                        int start = firstCount + remaining * i / workers;
                        int end = firstCount + remaining * (i + 1) / workers;
                        tasks[i] = ReadPreviews(index, files, start, end, token, i == 0 ? ShowProgress : null);
                    }
                    var batches = await Task.WhenAll(tasks).ConfigureAwait(false);
                    initial = prefix.Concat(batches.SelectMany(batch => batch)).ToList();
                }

                token.ThrowIfCancellationRequested();
                var final = initial;
                Task update = await Dispatcher.InvokeAsync(() =>
                {
                    if (!CanPresent(request)) return Task.CompletedTask;
                    entries = final;
                    visibleFileCount = entries.Count;
                    indexComplete = true;
                    return ApplySearch(true);
                });
                await update.ConfigureAwait(false);
                await Task.Run(() =>
                {
                    if (scan.Available) index.PruneMissing(directory, scan.Files, token);
                    index.Save();
                }, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                Program.LogError(error);
                await Dispatcher.InvokeAsync(() =>
                {
                    if (!CanPresent(request)) return;
                    loadError = error.Message;
                    entries = new List<PreviewRecord>();
                    visibleFileCount = 0;
                    indexComplete = true;
                    _ = ApplySearch(false);
                });
            }
            finally
            {
                if (Dispatcher.HasShutdownStarted) request.Dispose();
                else await Dispatcher.InvokeAsync(() =>
                {
                    if (loadCancellation == request)
                    {
                        loadCancellation = null;
                        if (reloadRequested && !closed)
                        {
                            reloadRequested = false;
                            refresh.Stop();
                            refresh.Start();
                        }
                    }
                    request.Dispose();
                });
            }
        }

        private bool CanPresent(CancellationTokenSource request)
        {
            if (closed || loadCancellation != request || request.IsCancellationRequested) return false;
            UpdateScope();
            if (loadCancellation != request) return false;
            if (openMenu?.IsOpen == true) { refreshAfterMenu = true; return false; }
            return history == null;
        }

        private static (FileInfo[] Files, bool Available) ScanDirectory(string directory, CancellationToken token)
        {
            var folder = new DirectoryInfo(directory);
            if (!folder.Exists)
            {
                string defaultDirectory = Path.GetFullPath(Path.Combine(Storage.Root, "notes"));
                return (Array.Empty<FileInfo>(), string.Equals(directory, defaultDirectory, StringComparison.OrdinalIgnoreCase));
            }

            var files = new List<FileInfo>();
            foreach (var file in folder.EnumerateFiles("*.rtf"))
            {
                token.ThrowIfCancellationRequested();
                if (file.Extension.Equals(".rtf", StringComparison.OrdinalIgnoreCase)) files.Add(file);
            }
            return (files.OrderByDescending(file => file.LastWriteTimeUtc)
                .ThenBy(file => file.Name, StringComparer.OrdinalIgnoreCase).ToArray(), true);
        }

        private Task<List<PreviewRecord>> ReadPreviews(NoteIndex index, FileInfo[] files, int start, int end,
            CancellationToken token, Action<List<PreviewRecord>> progress = null)
        {
            if (start == end) return Task.FromResult(new List<PreviewRecord>());
            // FlowDocument and its images belong to the STA that reads them.
            // Only plain strings and timestamps cross back to the catalog window.
            var result = new TaskCompletionSource<List<PreviewRecord>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try
                {
                    var previews = new List<PreviewRecord>(end - start);
                    for (int i = start; i < end; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        var preview = ReadPreview(index, files[i]);
                        if (preview != null) previews.Add(preview);
                        int scanned = i - start + 1;
                        if (scanned == PageSize || scanned % (PageSize * 4) == 0) progress?.Invoke(previews);
                    }
                    result.TrySetResult(previews);
                }
                catch (OperationCanceledException) { result.TrySetCanceled(); }
                catch (Exception error) { result.TrySetException(error); }
                finally { Dispatcher.FromThread(Thread.CurrentThread)?.InvokeShutdown(); }
            }) { IsBackground = true, Name = "KimNotes catalog previews" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return result.Task;
        }

        private sealed class PreviewRecord
        {
            internal string Path { get; }
            internal DateTime Modified { get; }
            internal string Title { get; }
            internal string Summary { get; }
            internal string SearchText { get; }

            internal NoteMetadata Metadata { get; }
            internal string Stamp { get; }

            internal PreviewRecord(FileInfo file, DateTime modified, string title, string summary, string text)
            {
                Path = file.FullName;
                // Keep sidecar I/O on the preview worker, never in search or scrolling.
                Metadata = File.Exists(Path + ".meta.json") || File.Exists(Path + ".meta.json.bak")
                    ? Storage.Metadata(Path) : new NoteMetadata { ThemeId = NoteTheme.Current().Id };
                Stamp = CloudStore.SnapshotStamp(file, Metadata.ThemeId);
                Modified = modified;
                Title = title;
                Summary = summary;
                SearchText = text ?? "";
            }
        }
    }
}
