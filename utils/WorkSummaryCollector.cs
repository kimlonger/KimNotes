using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KimNotes.Windows.Notes;

namespace KimNotes.utils
{
    internal sealed class SummarySourceNote
    {
        public string FilePath { get; set; }
        public string Key => FilePath;
        public DateTime UpdatedAt { get; set; }
        internal long Length { get; set; } = -1;
        public string OriginalText { get; set; } = "";
        public int ImageCount { get; set; }
        public bool IsPureImage => ImageCount > 0 && string.IsNullOrWhiteSpace(OriginalText);

        internal string DateIso => UpdatedAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        internal string ShortDate => UpdatedAt.ToString("MM/dd", CultureInfo.InvariantCulture);
    }

    internal sealed class SummarySourceTodo
    {
        public int Id { get; set; }
        public DateTime Created { get; set; }
        public string Text { get; set; } = "";
        public bool Done { get; set; }
        public DateTime? DoneAt { get; set; }
        public DateTime? Due { get; set; }
        public bool IsExtraBacklog { get; set; }

        internal string StatusKey(DateTime now, bool? doneOverride = null)
        {
            if (doneOverride ?? Done) return "done";
            return TodoItem.HasReachedDueTime(Due, now) ? "overdue" : "active";
        }

        internal static string StatusLabel(string statusKey)
        {
            switch (statusKey)
            {
                case "done": return "已完成";
                case "overdue": return "已逾期";
                default: return "进行中";
            }
        }

        internal string DateForStatus(string status)
        {
            // A report-only draft can reopen a completed todo. Its old completion date is not a deadline.
            var date = status == "done" && Done ? DoneAt ?? Due : Due;
            return date?.ToString("MM/dd", CultureInfo.InvariantCulture) ?? "";
        }
    }

    internal sealed class SummaryCompressedImage
    {
        public string MimeType { get; set; }
        public string Base64 { get; set; }
        public int NoteIndex { get; set; }
    }

    internal sealed class SummaryInlineSegment
    {
        public string Text { get; set; } = "";
        public bool Bold { get; set; }
        public bool Italic { get; set; }
        public bool Underline { get; set; }
        public bool Strikethrough { get; set; }
        public System.Windows.Media.Brush Foreground { get; set; }
    }

    [Flags]
    internal enum SummaryChanges { None = 0, Notes = 1, Todos = 2, All = Notes | Todos }

    internal sealed class SummaryCollectedScope
    {
        public List<SummarySourceNote> Notes { get; set; } = new List<SummarySourceNote>();
        public List<SummarySourceTodo> InRangeTodos { get; set; } = new List<SummarySourceTodo>();
        public List<SummarySourceTodo> ExtraTodos { get; set; } = new List<SummarySourceTodo>();
        public List<SummarySourceTodo> AllTodos => InRangeTodos.Concat(ExtraTodos).ToList();
    }

    internal static class WorkSummaryCollector
    {
        private static readonly Encoding RtfLatin1 = Encoding.GetEncoding(28591);
        private static readonly Regex PicturePlaceholder = new Regex(@"\[图片\]", RegexOptions.Compiled);
        private static readonly object ImageCacheLock = new object();
        private static readonly Dictionary<string, BitmapSource> ImagePreviewCache = new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);
        private static readonly LinkedList<string> ImageCacheOrder = new LinkedList<string>();
        private static readonly Dictionary<string, List<SummaryInlineSegment>> SingleLinePreviewCache = new Dictionary<string, List<SummaryInlineSegment>>(StringComparer.OrdinalIgnoreCase);
        private const int MaxCachedThumbnails = 32;
        private const int MaxCacheableEdgePx = 320;
        private const int MaxCachedTextPreviews = 128;
        private const int MaxDimensionPx = 1280;
        private const int MaxSingleImageBytes = 360 * 1024;
        internal const int MaxTotalImages = 8;

        internal static bool ClearCaches()
        {
            lock (ImageCacheLock)
            {
                bool hadImages = ImagePreviewCache.Count != 0;
                ImagePreviewCache.Clear();
                ImageCacheOrder.Clear();
                SingleLinePreviewCache.Clear();
                return hadImages;
            }
        }

        internal static bool FlushOpenNotes(NoteWorkspace workspace)
        {
            bool ready = true;
            if (workspace == null) return ready;
            foreach (var open in workspace.OpenNotes.ToArray())
            {
                try { if (open.IsImeComposing || !open.SaveCurrentNoteSafe()) ready = false; }
                catch (Exception error) { ready = false; Program.LogError(error); }
            }
            return ready;
        }

        internal static SummaryCollectedScope Collect(NoteWorkspace workspace, DateTime startDate, DateTime endDate,
            DateTime? todayOverride = null, SummaryCollectedScope previous = null, SummaryChanges changes = SummaryChanges.All)
        {
            var start = startDate.Date;
            var end = endDate.Date;
            var today = (todayOverride ?? DateTime.Today).Date;

            var scope = new SummaryCollectedScope();
            if (previous != null && (changes & SummaryChanges.Notes) == 0)
                scope.Notes = previous.Notes;
            else
                scope.Notes = CollectNotes(workspace, start, end, previous?.Notes);
            if (previous != null && (changes & SummaryChanges.Todos) == 0)
            {
                scope.InRangeTodos = previous.InRangeTodos;
                scope.ExtraTodos = previous.ExtraTodos;
            }
            else CollectTodos(scope, start, end, today);
            return scope;
        }

        private static List<SummarySourceNote> CollectNotes(NoteWorkspace workspace, DateTime start, DateTime end,
            List<SummarySourceNote> previous)
        {
            // Only reuse text already held by this open report. Always enumerate current visibility.
            var existing = previous?.ToDictionary(n => n.Key, StringComparer.OrdinalIgnoreCase);
            var notes = new List<SummarySourceNote>();
            var repo = workspace?.Repository ?? new NoteRepository();
            foreach (string file in repo.VisibleFiles())
            {
                try
                {
                    var info = new FileInfo(file);
                    if (!info.Exists) continue;
                    DateTime mtime = info.LastWriteTime;
                    if (mtime.Date < start || mtime.Date > end) continue;
                    if (existing != null && existing.TryGetValue(file, out var prior) &&
                        prior.UpdatedAt == mtime && prior.Length == info.Length)
                    {
                        notes.Add(prior);
                        continue;
                    }
                    string preview = repo.ReadPreview(file) ?? "";
                    int imageCount = CountPicturesFast(info);
                    string cleaned = CleanNoteText(preview, imageCount > 0);
                    if (string.IsNullOrWhiteSpace(cleaned) && imageCount <= 0) continue;
                    notes.Add(new SummarySourceNote
                    {
                        FilePath = file,
                        UpdatedAt = mtime,
                        Length = imageCount < 0 ? -1 : info.Length,
                        OriginalText = cleaned,
                        ImageCount = Math.Max(0, imageCount)
                    });
                }
                catch (Exception error)
                {
                    Program.LogError(error);
                }
            }

            return notes.OrderByDescending(n => n.UpdatedAt).ToList();
        }

        private static void CollectTodos(SummaryCollectedScope scope, DateTime start, DateTime end, DateTime today)
        {
            List<TodoItem> todos;
            try { todos = TodoStore.All; }
            catch (Exception error) { Program.LogError(error); todos = new List<TodoItem>(); }
            foreach (var item in todos)
            {
                if (item == null || item.DeletedAt.HasValue || string.IsNullOrWhiteSpace(item.Text)) continue;
                var mapped = new SummarySourceTodo
                {
                    Id = item.Id,
                    Created = item.Created,
                    Text = item.Text.Trim(),
                    Done = item.Done,
                    DoneAt = item.DoneAt,
                    Due = item.Due
                };

                if (item.Done)
                {
                    var doneDay = (item.DoneAt ?? item.Created).Date;
                    if (doneDay >= start && doneDay <= end)
                        scope.InRangeTodos.Add(mapped);
                }
                else if (item.Due.HasValue && item.Due.Value.Date >= start && item.Due.Value.Date <= end)
                {
                    scope.InRangeTodos.Add(mapped);
                }
                else if (end >= today && (!item.Due.HasValue || item.Due.Value.Date < start))
                {
                    mapped.IsExtraBacklog = true;
                    scope.ExtraTodos.Add(mapped);
                }
            }

            scope.InRangeTodos = scope.InRangeTodos
                .OrderByDescending(t => t.DoneAt ?? t.Due ?? DateTime.MinValue)
                .ToList();
            scope.ExtraTodos = scope.ExtraTodos
                .OrderBy(t => t.Due.HasValue ? 0 : 1)
                .ThenBy(t => t.Due ?? DateTime.MaxValue)
                .ToList();
        }

        private static string CleanNoteText(string raw, bool hasImages)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string text = raw.Replace("\r\n", "\n").Replace('\r', '\n');
            if (hasImages)
                text = PicturePlaceholder.Replace(text, "");
            var lines = text.Split('\n').Select(l => l.TrimEnd());
            return string.Join("\n", lines).Trim();
        }

        private static int CountPicturesFast(FileInfo info)
        {
            try
            {
                if (info.Length > 32 * 1024 * 1024) return 0;
                using (var fs = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                    return NoteImages.CountPictures(fs);
            }
            catch { return -1; } // Keep the preview, but retry a failed scan on the next note change.
        }

        private static string PreviewStamp(string filePath)
        {
            if (string.IsNullOrEmpty(filePath)) return null;
            try
            {
                var info = new FileInfo(filePath);
                return info.Exists ? $"{filePath}|{info.LastWriteTimeUtc.Ticks}|{info.Length}" : null;
            }
            catch { return null; }
        }

        internal static List<BitmapSource> ExtractNotePreviewImages(string filePath, int maxEdgePx = 320, int maxCount = MaxTotalImages)
        {
            var result = new List<BitmapSource>();
            string stamp = PreviewStamp(filePath);
            if (stamp == null || maxCount <= 0) return result;

            // Fast-path cache check BEFORE reading the RTF file from disk!
            if (maxCount == 1 && maxEdgePx <= MaxCacheableEdgePx)
            {
                var hit = GetCachedImage($"{stamp}|{maxEdgePx}|0");
                if (hit != null)
                {
                    result.Add(hit);
                    return result;
                }
            }

            try
            {
                List<(byte[] Bytes, bool IsWmf)> pictures;
                using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                    pictures = NoteImages.ExtractPicturesFromStream(fs, targetIndex: -1, maxCount: maxCount);

                for (int idx = 0; idx < pictures.Count; idx++)
                {
                    string cacheKey = $"{stamp}|{maxEdgePx}|{idx}";
                    var cached = maxEdgePx <= MaxCacheableEdgePx ? GetCachedImage(cacheKey) : null;
                    if (cached != null)
                    {
                        result.Add(cached);
                        continue;
                    }
                    var source = NoteImages.DecodeScaledBitmapSource(pictures[idx].Bytes, pictures[idx].IsWmf, maxEdgePx);
                    if (source != null)
                    {
                        if (maxEdgePx <= MaxCacheableEdgePx) PutCachedImage(cacheKey, source);
                        result.Add(source);
                    }
                }
            }
            catch (Exception error)
            {
                Program.LogError(error);
            }
            return result;
        }

        internal static BitmapSource ExtractSinglePreviewImage(string filePath, int imageIndex, int maxEdgePx = 960)
        {
            string stamp = PreviewStamp(filePath);
            if (stamp == null || imageIndex < 0) return null;
            string cacheKey = $"{stamp}|{maxEdgePx}|{imageIndex}";
            if (maxEdgePx <= MaxCacheableEdgePx)
            {
                var cached = GetCachedImage(cacheKey);
                if (cached != null) return cached;
            }

            try
            {
                List<(byte[] Bytes, bool IsWmf)> pictures;
                using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                    pictures = NoteImages.ExtractPicturesFromStream(fs, targetIndex: imageIndex, maxCount: 1);

                if (pictures.Count == 0) return null;
                var source = NoteImages.DecodeScaledBitmapSource(pictures[0].Bytes, pictures[0].IsWmf, maxEdgePx);
                if (source != null && maxEdgePx <= MaxCacheableEdgePx)
                    PutCachedImage(cacheKey, source);
                return source;
            }
            catch (Exception error)
            {
                Program.LogError(error);
            }
            return null;
        }

        private static BitmapSource GetCachedImage(string key)
        {
            lock (ImageCacheLock)
                return ImagePreviewCache.TryGetValue(key, out var src) ? src : null;
        }

        private static void PutCachedImage(string key, BitmapSource src)
        {
            if (src == null) return;
            lock (ImageCacheLock)
            {
                if (ImagePreviewCache.ContainsKey(key)) return;
                while (ImageCacheOrder.Count >= MaxCachedThumbnails)
                {
                    string oldest = ImageCacheOrder.First.Value;
                    ImageCacheOrder.RemoveFirst();
                    ImagePreviewCache.Remove(oldest);
                }
                ImagePreviewCache[key] = src;
                ImageCacheOrder.AddLast(key);
            }
        }

        private static BitmapSource ToFrozenBitmapSource(Bitmap source, int maxEdgePx)
        {
            int w = source.Width, h = source.Height;
            if (w <= 0 || h <= 0) return null;
            double scale = 1.0;
            int longest = Math.Max(w, h);
            if (maxEdgePx > 0 && longest > maxEdgePx)
                scale = (double)maxEdgePx / longest;
            int tw = Math.Max(1, (int)Math.Round(w * scale));
            int th = Math.Max(1, (int)Math.Round(h * scale));

            using (var canvas = new Bitmap(tw, th, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(canvas))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.DrawImage(source, new Rectangle(0, 0, tw, th));
                }
                using (var ms = new MemoryStream())
                {
                    canvas.Save(ms, ImageFormat.Png);
                    ms.Position = 0;
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.StreamSource = ms;
                    bi.EndInit();
                    bi.Freeze();
                    return bi;
                }
            }
        }

        internal static List<SummaryCompressedImage> ExtractCompressedImages(
            IReadOnlyList<SummarySourceNote> selectedNotes,
            IReadOnlyDictionary<string, byte[]> overrideRtfByKey = null)
        {
            var output = new List<SummaryCompressedImage>();
            if (selectedNotes == null) return output;

            for (int noteIdx = 0; noteIdx < selectedNotes.Count && output.Count < MaxTotalImages; noteIdx++)
            {
                var note = selectedNotes[noteIdx];
                byte[] overrideRtf = null;
                bool hasOverride = overrideRtfByKey != null && overrideRtfByKey.TryGetValue(note.Key, out overrideRtf) && overrideRtf != null;
                if (!hasOverride && (note.ImageCount <= 0 || string.IsNullOrEmpty(note.FilePath) || !File.Exists(note.FilePath)))
                    continue;
                try
                {
                    List<(byte[] Bytes, bool IsWmf)> pictures;
                    if (hasOverride)
                    {
                        using (var ms = new MemoryStream(overrideRtf, writable: false))
                            pictures = NoteImages.ExtractPicturesFromStream(ms, targetIndex: -1, maxCount: MaxTotalImages - output.Count);
                    }
                    else
                    {
                        using (var fs = new FileStream(note.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                            pictures = NoteImages.ExtractPicturesFromStream(fs, targetIndex: -1, maxCount: MaxTotalImages - output.Count);
                    }

                    foreach (var pic in pictures)
                    {
                        if (output.Count >= MaxTotalImages) break;
                        Bitmap bitmap = null;
                        try
                        {
                            bitmap = NoteImages.ExtractFromBytes(pic.Bytes, pic.IsWmf);
                            if (bitmap == null) continue;
                            byte[] jpeg = CompressToJpeg(bitmap);
                            if (jpeg != null && jpeg.Length > 16 && jpeg.Length <= MaxSingleImageBytes)
                            {
                                output.Add(new SummaryCompressedImage
                                {
                                    MimeType = "image/jpeg",
                                    Base64 = Convert.ToBase64String(jpeg),
                                    NoteIndex = noteIdx
                                });
                            }
                        }
                        finally
                        {
                            bitmap?.Dispose();
                        }
                    }
                }
                catch (Exception error)
                {
                    Program.LogError(error);
                }
            }
            return output;
        }

        private static byte[] CompressToJpeg(Bitmap source)
        {
            int w = source.Width, h = source.Height;
            if (w <= 0 || h <= 0) return null;
            double scale = 1.0;
            int longest = Math.Max(w, h);
            if (longest > MaxDimensionPx)
                scale = (double)MaxDimensionPx / longest;
            int tw = Math.Max(1, (int)Math.Round(w * scale));
            int th = Math.Max(1, (int)Math.Round(h * scale));

            var jpegEncoder = ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
            for (int pass = 0; pass < 3; pass++)
            {
                long quality = pass == 0 ? 82L : pass == 1 ? 66L : 50L;
                int cw = pass == 2 ? Math.Max(1, tw * 3 / 4) : tw;
                int ch = pass == 2 ? Math.Max(1, th * 3 / 4) : th;
                using (var canvas = new Bitmap(cw, ch, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                {
                    using (var g = Graphics.FromImage(canvas))
                    {
                        g.Clear(System.Drawing.Color.White);
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.SmoothingMode = SmoothingMode.HighQuality;
                        g.DrawImage(source, new Rectangle(0, 0, cw, ch));
                    }
                    using (var ms = new MemoryStream())
                    {
                        if (jpegEncoder != null)
                        {
                            using (var ep = new EncoderParameters(1))
                            {
                                ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                                canvas.Save(ms, jpegEncoder, ep);
                            }
                        }
                        else
                        {
                            canvas.Save(ms, ImageFormat.Jpeg);
                        }
                        if (ms.Length <= MaxSingleImageBytes)
                            return ms.ToArray();
                    }
                }
            }
            return null;
        }

        internal static FlowDocument LoadNoteDocument(NoteWorkspace workspace, string filePath, byte[] overrideRtf = null)
        {
            FlowDocument doc;
            if (overrideRtf != null && overrideRtf.Length > 0)
            {
                using (var ms = new MemoryStream(overrideRtf, writable: false))
                    doc = NoteDocumentRtf.Read(ms);
            }
            else
            {
                var repo = workspace?.Repository ?? new NoteRepository();
                doc = repo.Load(filePath, repair: false);
            }
            NoteBitmap.Prepare(doc);
            doc.PagePadding = new Thickness(0);
            return doc;
        }

        internal static byte[] SerializeDocumentToRtf(FlowDocument document)
        {
            using (var ms = new MemoryStream())
            {
                NoteDocumentRtf.Write(document, ms);
                return ms.ToArray();
            }
        }

        internal static int CountPicturesInRtf(byte[] rtfBytes)
        {
            if (rtfBytes == null || rtfBytes.Length == 0) return 0;
            try
            {
                using (var ms = new MemoryStream(rtfBytes, writable: false))
                    return NoteImages.CountPictures(ms);
            }
            catch { return 0; }
        }

        internal static List<BitmapSource> ExtractPreviewImagesFromRtf(byte[] rtfBytes, int maxEdgePx = 320, int maxCount = MaxTotalImages)
        {
            var result = new List<BitmapSource>();
            if (rtfBytes == null || rtfBytes.Length == 0 || maxCount <= 0) return result;
            try
            {
                List<(byte[] Bytes, bool IsWmf)> pictures;
                using (var ms = new MemoryStream(rtfBytes, writable: false))
                    pictures = NoteImages.ExtractPicturesFromStream(ms, targetIndex: -1, maxCount: maxCount);
                foreach (var pic in pictures)
                {
                    var src = NoteImages.DecodeScaledBitmapSource(pic.Bytes, pic.IsWmf, maxEdgePx);
                    if (src != null) result.Add(src);
                }
            }
            catch (Exception error) { Program.LogError(error); }
            return result;
        }

        internal static BitmapSource ExtractSinglePreviewImageFromRtf(byte[] rtfBytes, int imageIndex, int maxEdgePx = 960)
        {
            if (rtfBytes == null || rtfBytes.Length == 0 || imageIndex < 0) return null;
            try
            {
                List<(byte[] Bytes, bool IsWmf)> pictures;
                using (var ms = new MemoryStream(rtfBytes, writable: false))
                    pictures = NoteImages.ExtractPicturesFromStream(ms, targetIndex: imageIndex, maxCount: 1);
                return pictures.Count == 0 ? null : NoteImages.DecodeScaledBitmapSource(pictures[0].Bytes, pictures[0].IsWmf, maxEdgePx);
            }
            catch (Exception error) { Program.LogError(error); }
            return null;
        }

        internal static List<SummaryInlineSegment> ExtractSingleLinePreview(NoteWorkspace workspace, string filePath, byte[] overrideRtf = null)
        {
            var segments = new List<SummaryInlineSegment>();
            string cacheKey = overrideRtf == null ? PreviewStamp(filePath) : null;
            if (cacheKey != null)
            {
                lock (ImageCacheLock)
                {
                    if (SingleLinePreviewCache.TryGetValue(cacheKey, out var cached))
                        return cached;
                }
            }

            try
            {
                FlowDocument doc;
                if (overrideRtf != null && overrideRtf.Length > 0)
                {
                    using (var ms = new MemoryStream(overrideRtf, writable: false))
                        doc = NoteDocumentRtf.ReadTextOnlyDocument(ms);
                }
                else
                {
                    var repo = workspace?.Repository ?? new NoteRepository();
                    doc = repo.LoadTextOnly(filePath);
                }
                bool firstBlockDone = false;
                CollectBlockSegments(doc.Blocks, segments, ref firstBlockDone, maxChars: 160);
                if (cacheKey != null)
                {
                    lock (ImageCacheLock)
                    {
                        if (SingleLinePreviewCache.Count >= MaxCachedTextPreviews)
                            SingleLinePreviewCache.Clear();
                        SingleLinePreviewCache[cacheKey] = segments;
                    }
                }
            }
            catch
            {
                return segments;
            }
            return segments;
        }

        private static void CollectBlockSegments(BlockCollection blocks, List<SummaryInlineSegment> output, ref bool hasAnyText, int maxChars)
        {
            if (blocks == null) return;
            foreach (var block in blocks)
            {
                if (TotalSegmentChars(output) >= maxChars) return;
                if (block is Paragraph p)
                {
                    bool added = false;
                    string prefix = BlockListPrefix(p.Parent);
                    if (hasAnyText)
                        AppendSegment(output, "  ", false, false, false, false, null, maxChars);
                    if (!string.IsNullOrEmpty(prefix))
                    {
                        AppendSegment(output, prefix, false, false, false, false, null, maxChars);
                        added = true;
                    }
                    CollectInlineSegments(p.Inlines, output, ref added, maxChars);
                    if (added) hasAnyText = true;
                }
                else if (block is List list)
                {
                    int index = list.StartIndex > 0 ? list.StartIndex : 1;
                    foreach (var item in list.ListItems)
                    {
                        if (TotalSegmentChars(output) >= maxChars) return;
                        bool itemAdded = false;
                        if (hasAnyText)
                            AppendSegment(output, "  ", false, false, false, false, null, maxChars);
                        string bullet = list.MarkerStyle == TextMarkerStyle.Decimal ? $"{index++}. " : "• ";
                        AppendSegment(output, bullet, false, false, false, false, null, maxChars);
                        foreach (var inner in item.Blocks)
                        {
                            if (TotalSegmentChars(output) >= maxChars) break;
                            if (inner is Paragraph ip)
                                CollectInlineSegments(ip.Inlines, output, ref itemAdded, maxChars);
                        }
                        if (itemAdded || !string.IsNullOrEmpty(bullet)) hasAnyText = true;
                    }
                }
                else if (block is Section sec)
                {
                    CollectBlockSegments(sec.Blocks, output, ref hasAnyText, maxChars);
                }
            }
        }

        private static string BlockListPrefix(DependencyObject parent) => null;

        private static void CollectInlineSegments(InlineCollection inlines, List<SummaryInlineSegment> output, ref bool added, int maxChars)
        {
            if (inlines == null) return;
            foreach (var inline in inlines)
            {
                if (TotalSegmentChars(output) >= maxChars) return;
                if (inline is Run run)
                {
                    string txt = (run.Text ?? "").Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
                    if (txt.Length == 0) continue;
                    bool bold = run.FontWeight >= FontWeights.SemiBold;
                    bool italic = run.FontStyle == FontStyles.Italic;
                    bool underline = false, strike = false;
                    if (run.TextDecorations != null)
                    {
                        foreach (var d in run.TextDecorations)
                        {
                            if (d.Location == TextDecorationLocation.Underline) underline = true;
                            else if (d.Location == TextDecorationLocation.Strikethrough) strike = true;
                        }
                    }
                    System.Windows.Media.Brush fg = ExtractExplicitColorBrush(run);
                    AppendSegment(output, txt, bold, italic, underline, strike, fg, maxChars);
                    if (!string.IsNullOrWhiteSpace(txt)) added = true;
                }
                else if (inline is Span span)
                {
                    CollectInlineSegments(span.Inlines, output, ref added, maxChars);
                }
                else if (inline is LineBreak)
                {
                    AppendSegment(output, "  ", false, false, false, false, null, maxChars);
                }
            }
        }

        private static System.Windows.Media.Brush ExtractExplicitColorBrush(TextElement element)
        {
            object local = element.ReadLocalValue(TextElement.ForegroundProperty);
            if (local is SolidColorBrush scb)
            {
                var c = scb.Color;
                // Keep default near-black/theme ink adaptive to the window theme.
                if (c.A > 0 && !(c.R < 55 && c.G < 55 && c.B < 55))
                {
                    if (scb.CanFreeze && !scb.IsFrozen)
                    {
                        var clone = scb.Clone();
                        clone.Freeze();
                        return clone;
                    }
                    return scb;
                }
            }
            if (element.Parent is TextElement parent)
                return ExtractExplicitColorBrush(parent);
            return null;
        }

        private static int TotalSegmentChars(List<SummaryInlineSegment> output)
        {
            int n = 0;
            for (int i = 0; i < output.Count; i++) n += output[i].Text.Length;
            return n;
        }

        private static void AppendSegment(List<SummaryInlineSegment> output, string text, bool bold, bool italic, bool underline, bool strike, System.Windows.Media.Brush fg, int maxChars)
        {
            int remain = maxChars - TotalSegmentChars(output);
            if (remain <= 0 || string.IsNullOrEmpty(text)) return;
            if (text.Length > remain) text = text.Substring(0, remain);
            if (output.Count == 0 && string.IsNullOrWhiteSpace(text)) return;
            output.Add(new SummaryInlineSegment
            {
                Text = text,
                Bold = bold,
                Italic = italic,
                Underline = underline,
                Strikethrough = strike,
                Foreground = fg
            });
        }

        // Render the exact primary file whose revision will be checked again on save.
        // Never promote a fallback .bak or a plain text preview to the source.
        internal static FlowDocument OpenSourceNote(NoteWorkspace workspace, string filePath, out string hash)
        {
            string path = workspace.Repository.Resolve(filePath);
            if (new FileInfo(path).Length > NoteDocumentRtf.MaxFileBytes)
                throw new InvalidDataException("便签过大，无法编辑。");
            byte[] source = File.ReadAllBytes(path);
            hash = CloudStore.Hash(source);
            return LoadNoteDocument(workspace, path, source);
        }

        internal static void UpdateSourceNoteDocument(NoteWorkspace workspace, string filePath, FlowDocument document, string sourceHash)
        {
            var repo = workspace.Repository;
            string resolved = repo.Resolve(filePath);
            var open = workspace.OpenNotes.OfType<NoteWindow>().Where(n => string.Equals(n.FilePath, resolved, StringComparison.OrdinalIgnoreCase)).ToArray();
            void VerifySource()
            {
                if (string.IsNullOrEmpty(sourceHash) || open.Any(n => n.HasPendingEdits) ||
                    !File.Exists(resolved) || CloudStore.ContentHash(resolved) != sourceHash)
                    throw new InvalidOperationException("原便签已变化，请取消勾选，仅用于本次总结。");
            }

            VerifySource();
            repo.SaveChecked(resolved, document, NoteDocumentRtf.PreviewText(document), Storage.MetadataForUpdate(resolved), VerifySource);
            foreach (var window in open)
                if (!window.HasPendingEdits) window.ReloadCloud();
        }
    }
}
