using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media.Imaging;

namespace KimNotes.Windows.Notes
{
    internal partial class NoteWindow
    {
        private const int MaxImportFiles = 16;
        private const int MaxImportFrames = 256;
        private const long MaxImportFileBytes = 24L * 1024 * 1024;
        private const long MaxImportBatchBytes = 64L * 1024 * 1024;
        private const long MaxImportImagePixels = 16_000_000;
        private const long MaxImportBatchPixels = 32_000_000;
        private static readonly HashSet<string> ImageFileExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".webp"
        };

        private static bool HasImageFiles(IDataObject data)
        {
            try { return ImageFilePaths(data).Length != 0; }
            catch (ExternalException) { return false; }
        }

        private bool TryInsertImageFiles(IDataObject data, TextPointer dropPosition = null)
        {
            string[] paths;
            try { paths = ImageFilePaths(data); }
            catch (ExternalException error)
            {
                ReportClipboardUnavailable(error);
                return true;
            }
            if (paths.Length == 0) return false;
            if (paths.Length > MaxImportFiles)
            {
                SaveStatus.Text = $"一次最多导入 {MaxImportFiles} 张图片";
                return true;
            }

            var bitmaps = new List<BitmapSource>(paths.Length);
            long bytesLeft = MaxImportBatchBytes, pixelsLeft = MaxImportBatchPixels;
            bool limited = false;
            foreach (var path in paths)
            {
                try { bitmaps.Add(OpenImageFile(path, ref bytesLeft, ref pixelsLeft)); }
                catch (InvalidDataException) { limited = true; }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
                    error is FormatException || error is NotSupportedException || error is InvalidOperationException ||
                    error is ArgumentException || error is SecurityException || error is ExternalException)
                {
                    Program.LogError(error);
                }
            }

            // Decode the entire selection before editing so a failing file cannot clear the note's selection.
            if (bitmaps.Count != 0) PasteBitmaps(bitmaps, dropPosition);
            if (bitmaps.Count != paths.Length)
            {
                int failed = paths.Length - bitmaps.Count;
                SaveStatus.Text = limited ? $"{failed} 张图片超出导入限制或无法打开" : $"{failed} 张图片无法打开";
            }
            return true;
        }

        private static string[] ImageFilePaths(IDataObject data)
        {
            var paths = data?.GetData(DataFormats.FileDrop, false) as string[];
            return paths == null ? Array.Empty<string>() : paths.Where(IsImageFilePath).ToArray();
        }

        private static bool IsImageFilePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                if (!ImageFileExtensions.Contains(Path.GetExtension(path))) return false;
                var root = Path.GetPathRoot(path);
                return root != null && root.Length > 1 && root[root.Length - 1] != ':';
            }
            catch (ArgumentException) { return false; }
        }

        private static BitmapSource OpenImageFile(string path, ref long bytesLeft, ref long pixelsLeft)
        {
            using (var stream = File.OpenRead(path))
            {
                long size = stream.Length;
                if (size > MaxImportFileBytes || size > bytesLeft) throw new InvalidDataException("图片文件超过导入大小限制。");
                bytesLeft -= size;
                var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.PreservePixelFormat,
                    BitmapCacheOption.None);
                var frames = decoder.Frames;
                if (frames.Count == 0) throw new FileFormatException("图片没有可导入的画面。");
                if (frames.Count > MaxImportFrames) throw new InvalidDataException("图片的帧数超过导入限制。");
                var frame = frames[0];
                int pixelWidth = frame.PixelWidth;
                int pixelHeight = frame.PixelHeight;
                long pixels = (long)pixelWidth * pixelHeight;
                if (pixels <= 0 || pixels > MaxImportImagePixels || pixels > pixelsLeft)
                    throw new InvalidDataException("图片像素数超过导入限制。");
                pixelsLeft -= pixels;

                if (pixelWidth > NoteBitmap.MaxDisplayEdge || pixelHeight > NoteBitmap.MaxDisplayEdge)
                {
                    byte[] pngBytes = null;
                    if (frames.Count == 1 && string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
                    {
                        stream.Position = 0;
                        byte[] raw = new byte[size];
                        int readTotal = 0;
                        while (readTotal < raw.Length)
                        {
                            int n = stream.Read(raw, readTotal, raw.Length - readTotal);
                            if (n <= 0) break;
                            readTotal += n;
                        }
                        if (readTotal == raw.Length && NoteBitmap.IsPngBytes(raw))
                            pngBytes = raw;
                    }
                    pngBytes ??= NoteBitmap.EncodePng(frame);
                    var display = NoteBitmap.CreateScaledDisplayBitmap(pngBytes);
                    Presentation.MemoryReclaimer.ImagesReleased(pixels);
                    return display;
                }

                // WPF's editor snapshots an inline image on undo and cannot serialize its private decoder-frame type.
                // Use a fixed four bytes per pixel for the in-memory copy, including high-bit-depth inputs.
                BitmapSource prepared = frame.Format == System.Windows.Media.PixelFormats.Bgra32 ? (BitmapSource)frame :
                    new FormatConvertedBitmap(frame, System.Windows.Media.PixelFormats.Bgra32, null, 0);
                var bitmap = new WriteableBitmap(prepared);
                bitmap.Freeze();
                return bitmap;
            }
        }
    }
}
