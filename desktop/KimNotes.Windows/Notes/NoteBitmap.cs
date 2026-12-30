using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KimNotes.Windows.Presentation;

namespace KimNotes.Windows.Notes
{
    internal static class NoteBitmap
    {
        internal const int MaxDisplayEdge = 640;

        // Maps a downscaled in-editor display WriteableBitmap to its lossless original PNG bytes.
        // Keying on the display BitmapSource preserves full-res PNG bytes automatically across
        // RichTextBox Undo/Redo (which snapshots container.DataContext) and releases them on GC.
        private static readonly ConditionalWeakTable<BitmapSource, byte[]> OriginalPngs =
            new ConditionalWeakTable<BitmapSource, byte[]>();

        private static readonly byte[] HexDigits =
        {
            (byte)'0', (byte)'1', (byte)'2', (byte)'3', (byte)'4', (byte)'5', (byte)'6', (byte)'7',
            (byte)'8', (byte)'9', (byte)'a', (byte)'b', (byte)'c', (byte)'d', (byte)'e', (byte)'f'
        };

        // WPF stores container properties directly, but serializes its child to
        // XAML for undo. A memory-only Image.Source cannot be restored from that
        // XAML. Keep a lossless source on the container, decoding only on undo.
        private static Style ImageStyle()
        {
            var style = new Style(typeof(Image));
            style.Setters.Add(new Setter(Image.SourceProperty,
                new Binding("DataContext.Pixels") { RelativeSource = RelativeSource.Self }));
            style.Setters.Add(new Setter(RenderOptions.BitmapScalingModeProperty, BitmapScalingMode.HighQuality));
            style.Setters.Add(new EventSetter(FrameworkElement.LoadedEvent, new RoutedEventHandler(ImageLoaded)));
            return style;
        }

        private static void ImageLoaded(object sender, RoutedEventArgs args)
        {
            // The inherited document style is gone by the time Unloaded fires.
            if (sender is Image image && image.DataContext is ImageData data)
            {
                data.Visible = true;
                image.Unloaded += ImageUnloaded;
            }
        }

        private static void ImageUnloaded(object sender, RoutedEventArgs args)
        {
            var image = (Image)sender;
            image.Unloaded -= ImageUnloaded;
            if (image.Parent is TextElement container &&
                container.Parent == null && container.DataContext is ImageData data)
                data.ReleaseForUndo();
        }

        private sealed class ImageData
        {
            private BitmapSource pixels;
            private byte[] png;
            private bool encoding;
            internal bool Visible { get; set; }

            internal ImageData(BitmapSource source) => pixels = source;

            internal BitmapSource CurrentPixels => pixels;
            public BitmapSource Pixels => pixels ??= CreateScaledDisplayBitmap(png);

            internal async void ReleaseForUndo()
            {
                Visible = false;
                var source = pixels;
                if (source == null || encoding) return;
                long count = (long)source.PixelWidth * source.PixelHeight;
                if (png == null && !OriginalPngs.TryGetValue(source, out png))
                {
                    if (!source.IsFrozen || count < 256 * 256) return;
                    encoding = true;
                    try
                    {
                        var encoded = await Task.Run(() => EncodePng(source));
                        if (encoded.Length >= count * source.Format.BitsPerPixel / 8) return;
                        png = encoded;
                        // An undo can restore the same container while the encoder runs.
                        if (Visible) return;
                    }
                    catch (Exception error)
                    {
                        System.Diagnostics.Trace.TraceWarning("Keeping image pixels for undo: " + error.GetType().Name);
                        return;
                    }
                    finally { encoding = false; }
                }
                pixels = null;
                MemoryReclaimer.ImagesReleased(count);
            }
        }

        internal static bool IsPngBytes(byte[] data) =>
            data != null && data.Length >= 24 &&
            data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47 &&
            data[4] == 0x0D && data[5] == 0x0A && data[6] == 0x1A && data[7] == 0x0A;

        internal static bool TryReadPngDimensions(byte[] png, out int pixelWidth, out int pixelHeight, out double dpiX, out double dpiY)
        {
            pixelWidth = pixelHeight = 0;
            dpiX = dpiY = 96.0;
            if (!IsPngBytes(png)) return false;
            if (png[12] != (byte)'I' || png[13] != (byte)'H' || png[14] != (byte)'D' || png[15] != (byte)'R') return false;

            pixelWidth = ReadBigEndianInt32(png, 16);
            pixelHeight = ReadBigEndianInt32(png, 20);
            if (pixelWidth <= 0 || pixelHeight <= 0) return false;

            int offset = 8;
            while (offset + 12 <= png.Length)
            {
                int chunkLen = ReadBigEndianInt32(png, offset);
                if (chunkLen < 0 || offset + 12L + chunkLen > png.Length) break;
                byte c0 = png[offset + 4], c1 = png[offset + 5], c2 = png[offset + 6], c3 = png[offset + 7];
                if (c0 == (byte)'p' && c1 == (byte)'H' && c2 == (byte)'Y' && c3 == (byte)'s' && chunkLen == 9)
                {
                    int ppuX = ReadBigEndianInt32(png, offset + 8);
                    int ppuY = ReadBigEndianInt32(png, offset + 12);
                    byte unit = png[offset + 16];
                    if (unit == 1 && ppuX > 0 && ppuY > 0)
                    {
                        dpiX = ppuX * 0.0254;
                        dpiY = ppuY * 0.0254;
                    }
                    break;
                }
                if ((c0 == (byte)'I' && c1 == (byte)'D' && c2 == (byte)'A' && c3 == (byte)'T') ||
                    (c0 == (byte)'I' && c1 == (byte)'E' && c2 == (byte)'N' && c3 == (byte)'D'))
                    break;
                offset += 12 + chunkLen;
            }
            return true;
        }

        private static int ReadBigEndianInt32(byte[] buffer, int offset) =>
            (buffer[offset] << 24) | (buffer[offset + 1] << 16) | (buffer[offset + 2] << 8) | buffer[offset + 3];

        internal static double NaturalDipWidth(BitmapSource source)
        {
            if (source == null) return 0;
            if (OriginalPngs.TryGetValue(source, out byte[] png) &&
                TryReadPngDimensions(png, out int pw, out _, out double dx, out _) && dx > 0)
                return pw * 96.0 / dx;
            return source.Width;
        }

        internal static byte[] EncodePng(BitmapSource source)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using (var ms = new MemoryStream())
            {
                encoder.Save(ms);
                return ms.ToArray();
            }
        }

        internal static BitmapSource CreateScaledDisplayBitmap(byte[] pngBytes)
        {
            if (!TryReadPngDimensions(pngBytes, out int w, out int h, out _, out _))
                throw new FileFormatException("图片格式无效。");

            using (var ms = new MemoryStream(pngBytes, writable: false))
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bool scaled = Math.Max(w, h) > MaxDisplayEdge;
                if (scaled)
                {
                    if (w >= h) bi.DecodePixelWidth = MaxDisplayEdge;
                    else bi.DecodePixelHeight = MaxDisplayEdge;
                }
                bi.StreamSource = ms;
                bi.EndInit();
                bi.Freeze();

                BitmapSource prepared = bi.Format == PixelFormats.Bgra32
                    ? (BitmapSource)bi
                    : new FormatConvertedBitmap(bi, PixelFormats.Bgra32, null, 0);
                var wb = new WriteableBitmap(prepared);
                wb.Freeze();
                if (scaled)
                {
                    OriginalPngs.Remove(wb);
                    OriginalPngs.Add(wb, pngBytes);
                }
                return wb;
            }
        }

        internal static BitmapSource CreateScaledDisplayBitmap(BitmapSource source, byte[] originalPng = null)
        {
            if (source == null) return null;
            if (OriginalPngs.TryGetValue(source, out _)) return source;

            int pw = source.PixelWidth;
            int ph = source.PixelHeight;
            if (pw <= MaxDisplayEdge && ph <= MaxDisplayEdge)
            {
                if (IsPngBytes(originalPng) &&
                    TryReadPngDimensions(originalPng, out int ow, out int oh, out _, out _) &&
                    (ow > MaxDisplayEdge || oh > MaxDisplayEdge))
                {
                    OriginalPngs.Remove(source);
                    OriginalPngs.Add(source, originalPng);
                }
                return source;
            }

            byte[] png = IsPngBytes(originalPng) ? originalPng : EncodePng(source);
            var display = CreateScaledDisplayBitmap(png);
            Presentation.MemoryReclaimer.ImagesReleased((long)pw * ph);
            return display;
        }

        internal static long ReleaseDocumentImages(FlowDocument document)
        {
            if (document == null) return 0;
            long pixels = 0;
            for (var p = document.ContentStart; p != null; p = p.GetNextContextPosition(LogicalDirection.Forward))
            {
                if (p.GetPointerContext(LogicalDirection.Forward) != TextPointerContext.EmbeddedElement ||
                    !(p.GetAdjacentElement(LogicalDirection.Forward) is Image image))
                    continue;
                image.Unloaded -= ImageUnloaded;
                if (image.Source is BitmapSource source)
                    pixels += (long)source.PixelWidth * source.PixelHeight;
                else if ((image.Parent as TextElement)?.DataContext is ImageData data && data.CurrentPixels is BitmapSource cached)
                    pixels += (long)cached.PixelWidth * cached.PixelHeight;
                image.Source = null;
                if (image.Parent is TextElement container) container.DataContext = null;
            }
            document.Blocks.Clear();
            document.Resources.Clear();
            return pixels;
        }

        internal static void Attach(FlowDocument document, Image image, BitmapSource source, byte[] originalPng = null)
        {
            if (!(image.Parent is TextElement container) || source == null) return;
            if (!document.Resources.Contains(typeof(Image))) document.Resources[typeof(Image)] = ImageStyle();

            if (!OriginalPngs.TryGetValue(source, out _) &&
                (source.PixelWidth > MaxDisplayEdge || source.PixelHeight > MaxDisplayEdge) &&
                double.IsNaN(image.Width) && double.IsNaN(image.Height))
            {
                image.Width = source.Width;
            }

            var display = CreateScaledDisplayBitmap(source, originalPng);
            if (!(container.DataContext is ImageData data) || data.Pixels != display)
                container.DataContext = new ImageData(display);
            image.ClearValue(FrameworkElement.ContextMenuProperty);
            image.ClearValue(Image.SourceProperty);
            // A pasted image may have its own explicit style.
            if (image.Source != display) image.Source = display;
        }

        internal static BitmapSource GetFullResolutionSource(Image image) =>
            GetDecodedOriginalSource(image, maxEdgePx: 0);

        internal static BitmapSource GetPreviewSource(Image image, int maxEdgePx = 1440) =>
            GetDecodedOriginalSource(image, maxEdgePx);

        private static BitmapSource GetDecodedOriginalSource(Image image, int maxEdgePx)
        {
            var current = image?.Source as BitmapSource ?? ((image?.Parent as TextElement)?.DataContext as ImageData)?.Pixels;
            if (current != null && OriginalPngs.TryGetValue(current, out byte[] png) && IsPngBytes(png))
            {
                try
                {
                    int pw = 0, ph = 0;
                    TryReadPngDimensions(png, out pw, out ph, out _, out _);
                    using (var ms = new MemoryStream(png, writable: false))
                    {
                        var full = new BitmapImage();
                        full.BeginInit();
                        full.CacheOption = BitmapCacheOption.OnLoad;
                        if (maxEdgePx > 0 && pw > 0 && ph > 0 && Math.Max(pw, ph) > maxEdgePx)
                        {
                            if (pw >= ph) full.DecodePixelWidth = maxEdgePx;
                            else full.DecodePixelHeight = maxEdgePx;
                        }
                        full.StreamSource = ms;
                        full.EndInit();
                        if (maxEdgePx > 0)
                        {
                            var detached = new WriteableBitmap(full);
                            detached.Freeze();
                            return detached;
                        }
                        full.Freeze();
                        return full;
                    }
                }
                catch { }
            }
            return current;
        }

        internal static void Prepare(FlowDocument document, IReadOnlyList<byte[]> extractedPngs = null)
        {
            for (var p = document.ContentStart; p != null; p = p.GetNextContextPosition(LogicalDirection.Forward))
            {
                if (p.GetPointerContext(LogicalDirection.Forward) != TextPointerContext.EmbeddedElement ||
                    !(p.GetAdjacentElement(LogicalDirection.Forward) is Image image) ||
                    !(image.Source is BitmapSource source))
                    continue;

                if (extractedPngs != null && TryReadSentinelId(source, out int id) && id >= 0 && id < extractedPngs.Count)
                {
                    byte[] png = extractedPngs[id];
                    if (double.IsNaN(image.Width) && double.IsNaN(image.Height) &&
                        TryReadPngDimensions(png, out int pw, out _, out double dx, out _) && dx > 0)
                    {
                        image.Width = pw * 96.0 / dx;
                    }
                    var display = CreateScaledDisplayBitmap(png);
                    Attach(document, image, display, png);
                }
                else
                {
                    Attach(document, image, source);
                }
            }
        }

        private static BitmapSource CreateSentinelBitmap(int id)
        {
            var wb = new WriteableBitmap(2, 1, 96, 96, PixelFormats.Bgra32, null);
            byte[] pixels =
            {
                0x4B, 0x4E, 0x53, 0xFE,
                0xA5, (byte)(id & 0xFF), (byte)((id >> 8) & 0xFF), 0xFD
            };
            wb.WritePixels(new Int32Rect(0, 0, 2, 1), pixels, 8, 0);
            wb.Freeze();
            return wb;
        }

        private static byte[] CreateSentinelPngBytes(int id) => EncodePng(CreateSentinelBitmap(id));

        private static bool TryReadSentinelId(BitmapSource source, out int id)
        {
            id = -1;
            if (source == null || source.PixelWidth != 2 || source.PixelHeight != 1) return false;
            BitmapSource bgra = source.Format == PixelFormats.Bgra32
                ? source
                : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            byte[] pixels = new byte[8];
            bgra.CopyPixels(pixels, 8, 0);
            if (pixels[0] != 0x4B || pixels[1] != 0x4E || pixels[2] != 0x53 || pixels[3] != 0xFE ||
                pixels[4] != 0xA5 || pixels[7] != 0xFD)
                return false;
            id = pixels[5] | (pixels[6] << 8);
            return true;
        }

        private static bool TryReadSentinelIdFromPng(byte[] pngBytes, out int id)
        {
            id = -1;
            if (pngBytes == null || pngBytes.Length > 1024) return false;
            if (!TryReadPngDimensions(pngBytes, out int w, out int h, out _, out _) || w != 2 || h != 1) return false;
            try
            {
                using (var ms = new MemoryStream(pngBytes, writable: false))
                {
                    var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    return decoder.Frames.Count > 0 && TryReadSentinelId(decoder.Frames[0], out id);
                }
            }
            catch { return false; }
        }

        private sealed class SaveSentinelScope : IDisposable
        {
            internal struct Entry
            {
                internal Image Image;
                internal TextElement Container;
                internal object OldDataContext;
                internal bool HadLocalWidth;
                internal double OldWidth;
                internal bool HadLocalHeight;
                internal double OldHeight;
                internal bool HadLocalSource;
                internal ImageSource OldSource;
            }

            private readonly List<Entry> entries;
            internal SaveSentinelScope(List<Entry> entries) => this.entries = entries;

            public void Dispose()
            {
                if (entries == null) return;
                for (int i = 0; i < entries.Count; i++)
                {
                    var e = entries[i];
                    if (e.HadLocalWidth) e.Image.Width = e.OldWidth;
                    else e.Image.ClearValue(FrameworkElement.WidthProperty);

                    if (e.HadLocalHeight) e.Image.Height = e.OldHeight;
                    else e.Image.ClearValue(FrameworkElement.HeightProperty);

                    e.Container.DataContext = e.OldDataContext;
                    if (e.HadLocalSource) e.Image.Source = e.OldSource;
                    else
                    {
                        e.Image.ClearValue(Image.SourceProperty);
                        if (e.OldDataContext is ImageData data && e.Image.Source != data.Pixels)
                            e.Image.Source = data.Pixels;
                    }
                }
            }
        }

        internal static IDisposable SubstituteSentinelsForSave(FlowDocument document, out List<byte[]> originals)
        {
            originals = null;
            List<SaveSentinelScope.Entry> entries = null;

            for (var p = document.ContentStart; p != null; p = p.GetNextContextPosition(LogicalDirection.Forward))
            {
                if (p.GetPointerContext(LogicalDirection.Forward) != TextPointerContext.EmbeddedElement ||
                    !(p.GetAdjacentElement(LogicalDirection.Forward) is Image image) ||
                    !(image.Parent is TextElement container))
                    continue;

                var current = image.Source as BitmapSource ?? (container.DataContext as ImageData)?.Pixels;
                if (current == null || !OriginalPngs.TryGetValue(current, out byte[] png) || !IsPngBytes(png))
                    continue;
                if (originals != null && originals.Count >= 65535) break;

                originals ??= new List<byte[]>(4);
                entries ??= new List<SaveSentinelScope.Entry>(4);

                int id = originals.Count;
                originals.Add(png);

                bool hadWidth = image.ReadLocalValue(FrameworkElement.WidthProperty) != DependencyProperty.UnsetValue;
                bool hadHeight = image.ReadLocalValue(FrameworkElement.HeightProperty) != DependencyProperty.UnsetValue;
                bool hadSource = image.ReadLocalValue(Image.SourceProperty) != DependencyProperty.UnsetValue;

                entries.Add(new SaveSentinelScope.Entry
                {
                    Image = image,
                    Container = container,
                    OldDataContext = container.DataContext,
                    HadLocalWidth = hadWidth,
                    OldWidth = image.Width,
                    HadLocalHeight = hadHeight,
                    OldHeight = image.Height,
                    HadLocalSource = hadSource,
                    OldSource = hadSource ? image.Source : null
                });

                double origDipW = current.Width, origDipH = current.Height;
                if (TryReadPngDimensions(png, out int pw, out int ph, out double dx, out double dy) && dx > 0 && dy > 0)
                {
                    origDipW = pw * 96.0 / dx;
                    origDipH = ph * 96.0 / dy;
                }

                double dipW, dipH;
                if (!double.IsNaN(image.Width) && !double.IsNaN(image.Height))
                {
                    dipW = image.Width;
                    dipH = image.Height;
                }
                else if (!double.IsNaN(image.Width))
                {
                    dipW = image.Width;
                    dipH = origDipW > 0 ? dipW * origDipH / origDipW : dipW;
                }
                else if (!double.IsNaN(image.Height))
                {
                    dipH = image.Height;
                    dipW = origDipH > 0 ? dipH * origDipW / origDipH : dipH;
                }
                else if (image.ActualWidth > 0 && image.ActualHeight > 0)
                {
                    dipW = image.ActualWidth;
                    dipH = image.ActualHeight;
                }
                else
                {
                    dipW = origDipW;
                    dipH = origDipH;
                }

                var sentinel = CreateSentinelBitmap(id);
                image.Width = Math.Max(1.0, dipW);
                image.Height = Math.Max(1.0, dipH);
                container.DataContext = new ImageData(sentinel);
                image.ClearValue(Image.SourceProperty);
                if (image.Source != sentinel) image.Source = sentinel;
            }

            return entries == null ? null : new SaveSentinelScope(entries);
        }

        private struct PngPictSlice
        {
            internal long HexStartOffset;
            internal long HexEndOffset;
            internal byte[] PngBytes;
            internal bool HasGoalDimensions;
        }

        internal static bool TryStripLargePngsFromRtfStream(Stream input, long headerOffset, out MemoryStream strippedRtf, out List<byte[]> extractedPngs)
        {
            strippedRtf = null;
            extractedPngs = null;
            if (!input.CanSeek) return false;

            var slices = ScanPngPictRanges(input, headerOffset, maxPngBytes: 64 * 1024 * 1024, onlyLargeWithGoal: true);
            if (slices == null || slices.Count == 0) return false;

            List<(PngPictSlice Slice, int Id)> large = null;
            for (int i = 0; i < slices.Count; i++)
            {
                var s = slices[i];
                if (!s.HasGoalDimensions) continue;
                if (!TryReadPngDimensions(s.PngBytes, out int w, out int h, out _, out _)) continue;
                if (w <= MaxDisplayEdge && h <= MaxDisplayEdge) continue;
                if (extractedPngs != null && extractedPngs.Count >= 65535) break;

                extractedPngs ??= new List<byte[]>(4);
                large ??= new List<(PngPictSlice, int)>(4);
                int id = extractedPngs.Count;
                extractedPngs.Add(s.PngBytes);
                large.Add((s, id));
            }

            if (large == null || large.Count == 0) return false;

            strippedRtf = new MemoryStream(16384);
            var copyBuf = new byte[16384];
            long cursor = headerOffset;
            for (int i = 0; i < large.Count; i++)
            {
                var (slice, id) = large[i];
                CopyRange(input, cursor, slice.HexStartOffset - cursor, strippedRtf, copyBuf);
                WriteBytesAsHex(CreateSentinelPngBytes(id), strippedRtf, copyBuf);
                cursor = slice.HexEndOffset;
            }
            CopyRange(input, cursor, input.Length - cursor, strippedRtf, copyBuf);
            strippedRtf.Position = 0;
            return true;
        }

        internal static void SpliceSentinelsToStream(Stream rtfWithSentinels, IReadOnlyList<byte[]> originals, Stream destination)
        {
            var slices = ScanPngPictRanges(rtfWithSentinels, 0, maxPngBytes: 1024, onlyLargeWithGoal: false);
            var copyBuf = new byte[16384];
            long cursor = 0;
            if (slices != null)
            {
                for (int i = 0; i < slices.Count; i++)
                {
                    var s = slices[i];
                    if (!TryReadSentinelIdFromPng(s.PngBytes, out int id) || id < 0 || id >= originals.Count)
                        continue;
                    CopyRange(rtfWithSentinels, cursor, s.HexStartOffset - cursor, destination, copyBuf);
                    WriteBytesAsHex(originals[id], destination, copyBuf);
                    cursor = s.HexEndOffset;
                }
            }
            CopyRange(rtfWithSentinels, cursor, rtfWithSentinels.Length - cursor, destination, copyBuf);
        }

        private static void CopyRange(Stream source, long offset, long count, Stream destination, byte[] buffer)
        {
            if (count <= 0) return;
            source.Position = offset;
            long remaining = count;
            while (remaining > 0)
            {
                int toRead = (int)Math.Min(buffer.Length, remaining);
                int read = source.Read(buffer, 0, toRead);
                if (read <= 0) break;
                destination.Write(buffer, 0, read);
                remaining -= read;
            }
        }

        private static void WriteBytesAsHex(byte[] data, Stream destination, byte[] hexBuffer)
        {
            int outPos = 0;
            for (int i = 0; i < data.Length; i++)
            {
                byte b = data[i];
                hexBuffer[outPos++] = HexDigits[b >> 4];
                hexBuffer[outPos++] = HexDigits[b & 0x0F];
                if (outPos >= hexBuffer.Length - 2)
                {
                    destination.Write(hexBuffer, 0, outPos);
                    outPos = 0;
                }
            }
            if (outPos > 0) destination.Write(hexBuffer, 0, outPos);
        }

        private static List<PngPictSlice> ScanPngPictRanges(Stream stream, long startOffset, int maxPngBytes, bool onlyLargeWithGoal)
        {
            stream.Position = startOffset;
            var buf = new byte[16384];
            long bufBaseOffset = startOffset;
            int len = 0, pos = 0;

            int NextByte(out long byteOffset)
            {
                if (pos >= len)
                {
                    bufBaseOffset += len;
                    len = stream.Read(buf, 0, buf.Length);
                    pos = 0;
                    if (len <= 0)
                    {
                        byteOffset = bufBaseOffset;
                        return -1;
                    }
                }
                byteOffset = bufBaseOffset + pos;
                return buf[pos++];
            }

            List<PngPictSlice> results = null;
            int depth = 0;
            int pictDepth = -1;
            int skipDepth = -1;
            int nonshppictDepth = -1;
            bool hasPngBlip = false, hasPicWGoal = false, hasPicHGoal = false, cleanHex = false;
            long hexStart = -1;
            int high = -1;
            MemoryStream hexOut = null;
            var wordBuf = new char[24];

            try
            {
                int b;
                long bOffset;
                while ((b = NextByte(out bOffset)) >= 0)
                {
                HandleCurrentByte:
                    if (b == '\\')
                    {
                        int next = NextByte(out long nextOffset);
                        if (next < 0) break;
                        if (next == '\\' || next == '{' || next == '}')
                        {
                            if (pictDepth >= 0 && skipDepth < 0 && hexStart >= 0) cleanHex = false;
                            continue;
                        }
                        if (next == '*')
                        {
                            if (pictDepth >= 0 && skipDepth < 0)
                            {
                                if (hexStart >= 0) cleanHex = false;
                                else skipDepth = depth;
                            }
                            continue;
                        }
                        if ((next >= 'a' && next <= 'z') || (next >= 'A' && next <= 'Z'))
                        {
                            int wLen = 0;
                            wordBuf[wLen++] = (char)next;
                            int c2;
                            long c2Offset;
                            while ((c2 = NextByte(out c2Offset)) >= 0 && ((c2 >= 'a' && c2 <= 'z') || (c2 >= 'A' && c2 <= 'Z')))
                            {
                                if (wLen < wordBuf.Length) wordBuf[wLen++] = (char)c2;
                            }

                            if (c2 == '-') c2 = NextByte(out c2Offset);
                            while (c2 >= '0' && c2 <= '9') c2 = NextByte(out c2Offset);
                            bool reprocessC2 = c2 >= 0 && c2 != ' ';

                            if (MatchWord(wordBuf, wLen, "nonshppict") && nonshppictDepth < 0 && depth > 0)
                            {
                                nonshppictDepth = depth;
                            }
                            else if (MatchWord(wordBuf, wLen, "pict") && pictDepth < 0 && nonshppictDepth < 0 && depth > 0)
                            {
                                pictDepth = depth;
                                skipDepth = -1;
                                hasPngBlip = false;
                                hasPicWGoal = false;
                                hasPicHGoal = false;
                                cleanHex = true;
                                hexStart = -1;
                                high = -1;
                                hexOut?.Dispose();
                                hexOut = new MemoryStream(4096);
                            }
                            else if (pictDepth >= 0 && skipDepth < 0)
                            {
                                if (hexStart >= 0) cleanHex = false;
                                else if (MatchWord(wordBuf, wLen, "pngblip")) hasPngBlip = true;
                                else if (MatchWord(wordBuf, wLen, "picwgoal")) hasPicWGoal = true;
                                else if (MatchWord(wordBuf, wLen, "pichgoal")) hasPicHGoal = true;
                            }

                            if (reprocessC2)
                            {
                                b = c2;
                                bOffset = c2Offset;
                                goto HandleCurrentByte;
                            }
                            continue;
                        }
                        if (pictDepth >= 0 && skipDepth < 0 && hexStart >= 0) cleanHex = false;
                        continue;
                    }
                    if (b == '{')
                    {
                        depth++;
                        if (pictDepth >= 0 && skipDepth < 0 && hexStart >= 0) cleanHex = false;
                        continue;
                    }
                    if (b == '}')
                    {
                        if (skipDepth == depth) skipDepth = -1;
                        if (nonshppictDepth == depth) nonshppictDepth = -1;
                        if (pictDepth == depth)
                        {
                            if (cleanHex && hasPngBlip && hexStart >= 0 && high < 0 && hexOut != null && hexOut.Length >= 24)
                            {
                                byte[] png = hexOut.ToArray();
                                if (IsPngBytes(png))
                                {
                                    results ??= new List<PngPictSlice>(4);
                                    results.Add(new PngPictSlice
                                    {
                                        HexStartOffset = hexStart,
                                        HexEndOffset = bOffset,
                                        PngBytes = png,
                                        HasGoalDimensions = hasPicWGoal && hasPicHGoal
                                    });
                                }
                            }
                            hexOut?.Dispose();
                            hexOut = null;
                            pictDepth = -1;
                            skipDepth = -1;
                        }
                        depth--;
                        continue;
                    }

                    if (pictDepth >= 0 && skipDepth < 0 && cleanHex)
                    {
                        int hv = HexValue(b);
                        if (hv >= 0)
                        {
                            if (!hasPngBlip || (onlyLargeWithGoal && (!hasPicWGoal || !hasPicHGoal)))
                            {
                                // Non-PNG or small/goal-less picture data; stop buffering hex bytes immediately.
                                cleanHex = false;
                                hexOut?.Dispose();
                                hexOut = null;
                                continue;
                            }
                            if (hexStart < 0) hexStart = bOffset;
                            if (high < 0) high = hv;
                            else
                            {
                                hexOut.WriteByte((byte)((high << 4) | hv));
                                high = -1;
                                if (hexOut.Length > maxPngBytes)
                                {
                                    cleanHex = false;
                                    hexOut.Dispose();
                                    hexOut = null;
                                }
                                else if (onlyLargeWithGoal && hexOut.Length == 24)
                                {
                                    byte[] hdr = hexOut.GetBuffer();
                                    if (!TryReadPngDimensions(hdr, out int pw, out int ph, out _, out _) ||
                                        (pw <= MaxDisplayEdge && ph <= MaxDisplayEdge))
                                    {
                                        cleanHex = false;
                                        hexOut.Dispose();
                                        hexOut = null;
                                    }
                                }
                            }
                        }
                        else if (b != ' ' && b != '\r' && b != '\n' && b != '\t')
                        {
                            cleanHex = false;
                        }
                    }
                }
            }
            finally
            {
                hexOut?.Dispose();
            }
            return results;
        }

        private static bool MatchWord(char[] buf, int len, string target)
        {
            if (len != target.Length) return false;
            for (int i = 0; i < len; i++)
                if (buf[i] != target[i]) return false;
            return true;
        }

        private static int HexValue(int c) =>
            c >= '0' && c <= '9' ? c - '0' :
            c >= 'a' && c <= 'f' ? c - 'a' + 10 :
            c >= 'A' && c <= 'F' ? c - 'A' + 10 : -1;
    }
}
