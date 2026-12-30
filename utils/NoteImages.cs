using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Media.Imaging;

namespace KimNotes.utils
{
    internal static class NoteImages
    {
        internal static Bitmap Extract(string rtf)
        {
            if (string.IsNullOrEmpty(rtf)) return null;
            int marker = rtf.IndexOf("\\pict", StringComparison.Ordinal);
            if (marker < 0) return null;
            int start = rtf.LastIndexOf('{', marker), depth = 0, end = -1;
            for (int i = start; i >= 0 && i < rtf.Length; i++)
            {
                if (rtf[i] == '\\') { i++; continue; }
                if (rtf[i] == '{') depth++;
                if (rtf[i] == '}') { depth--; if (depth == 0) { end = i; break; } }
            }
            if (start < 0 || end < 0) return null;
            byte[] bytes = ParseHexGroupRange(rtf, start, end, out bool isWmf);
            return ExtractFromBytes(bytes, isWmf);
        }

        internal static Bitmap ExtractFromBytes(byte[] bytes, bool isWmf)
        {
            if (bytes == null || bytes.Length < 8) return null;
            // A WMF's reported canvas can be the recording monitor's full size.
            // Recover the embedded DIB pixels rather than rasterizing that canvas.
            if (isWmf)
            {
                var dib = ExtractDib(bytes);
                if (dib != null) return dib;
            }
            using (var stream = new MemoryStream(bytes, writable: false))
            using (var image = Image.FromStream(stream))
            {
                if ((long)image.Width * image.Height > 64000000) throw new InvalidDataException("图片尺寸过大。");
                return new Bitmap(image);
            }
        }

        /// <summary>
        /// Single-pass hex parser over an RTF \pict group without allocating multi-megabyte Substring or Regex.Replace copies on the LOH.
        /// </summary>
        private static byte[] ParseHexGroupRange(string rtf, int start, int end, out bool isWmf)
        {
            isWmf = false;
            using (var ms = new MemoryStream(Math.Min(256 * 1024, Math.Max(256, (end - start) / 2))))
            {
                int depth = 0;
                int skipDepth = -1;
                int high = -1;
                for (int i = start; i <= end; i++)
                {
                    char c = rtf[i];
                    if (c == '\\')
                    {
                        if (i + 1 <= end && (rtf[i + 1] == '\\' || rtf[i + 1] == '{' || rtf[i + 1] == '}'))
                        {
                            i++;
                            continue;
                        }
                        if (i + 1 <= end && rtf[i + 1] == '*')
                        {
                            if (skipDepth < 0) skipDepth = depth;
                            i++;
                            continue;
                        }
                        // Skip control word + optional signed digits + optional single space delimiter
                        int wStart = i + 1;
                        int j = wStart;
                        while (j <= end && ((rtf[j] >= 'a' && rtf[j] <= 'z') || (rtf[j] >= 'A' && rtf[j] <= 'Z'))) j++;
                        if (j - wStart == 9 && string.Compare(rtf, wStart, "wmetafile", 0, 9, StringComparison.Ordinal) == 0)
                            isWmf = true;
                        if (j <= end && rtf[j] == '-') j++;
                        while (j <= end && rtf[j] >= '0' && rtf[j] <= '9') j++;
                        if (j <= end && rtf[j] == ' ') j++;
                        i = j - 1;
                        continue;
                    }
                    if (c == '{')
                    {
                        depth++;
                        continue;
                    }
                    if (c == '}')
                    {
                        if (skipDepth == depth) skipDepth = -1;
                        depth--;
                        continue;
                    }
                    if (skipDepth >= 0) continue;

                    int val = HexValue(c);
                    if (val < 0) continue;
                    if (high < 0) high = val;
                    else
                    {
                        ms.WriteByte((byte)((high << 4) | val));
                        high = -1;
                        if (ms.Length > 64 * 1024 * 1024) return null;
                    }
                }
                if (high >= 0 || ms.Length < 8) return null;
                return ms.ToArray();
            }
        }

        /// <summary>
        /// Streams an RTF byte stream with a tiny 16 KB buffer (0 bytes on LOH) to count \pict groups.
        /// </summary>
        internal static int CountPictures(Stream stream)
        {
            return ScanPicturesStream(stream, countOnly: true, targetIndex: -1, maxCount: int.MaxValue, results: null);
        }

        /// <summary>
        /// Streams an RTF byte stream and extracts compressed picture bytes for [0..maxCount-1] or a single targetIndex,
        /// stopping immediately once the needed picture(s) are read.
        /// </summary>
        internal static List<(byte[] Bytes, bool IsWmf)> ExtractPicturesFromStream(Stream stream, int targetIndex, int maxCount)
        {
            var list = new List<(byte[] Bytes, bool IsWmf)>(targetIndex >= 0 ? 1 : Math.Min(8, maxCount));
            ScanPicturesStream(stream, countOnly: false, targetIndex: targetIndex, maxCount: maxCount, results: list);
            return list;
        }

        private static int ScanPicturesStream(Stream stream, bool countOnly, int targetIndex, int maxCount, List<(byte[] Bytes, bool IsWmf)> results)
        {
            var buf = new byte[16384];
            int len = 0, pos = 0;
            int NextByte()
            {
                if (pos >= len)
                {
                    len = stream.Read(buf, 0, buf.Length);
                    pos = 0;
                    if (len <= 0) return -1;
                }
                return buf[pos++];
            }

            int depth = 0;
            int pictDepth = -1;
            int skipDepth = -1;
            int pictCount = 0;
            bool capturing = false;
            bool currentWmf = false;
            int high = -1;
            MemoryStream hexOut = null;
            var wordBuf = new char[32];

            try
            {
                int b;
                while ((b = NextByte()) >= 0)
                {
                HandleCurrentByte:
                    if (b == '\\')
                    {
                        int next = NextByte();
                        if (next < 0) break;
                        if (next == '\\' || next == '{' || next == '}') continue;
                        if (next == '*')
                        {
                            if (pictDepth >= 0 && skipDepth < 0) skipDepth = depth;
                            continue;
                        }
                        if ((next >= 'a' && next <= 'z') || (next >= 'A' && next <= 'Z'))
                        {
                            int wLen = 0;
                            wordBuf[wLen++] = (char)next;
                            int c2;
                            while ((c2 = NextByte()) >= 0 && ((c2 >= 'a' && c2 <= 'z') || (c2 >= 'A' && c2 <= 'Z')))
                            {
                                if (wLen < wordBuf.Length) wordBuf[wLen++] = (char)c2;
                            }
                            bool isPict = wLen == 4 && wordBuf[0] == 'p' && wordBuf[1] == 'i' && wordBuf[2] == 'c' && wordBuf[3] == 't';
                            bool isWmfWord = wLen == 9 && wordBuf[0] == 'w' && wordBuf[1] == 'm' && wordBuf[2] == 'e' &&
                                             wordBuf[3] == 't' && wordBuf[4] == 'a' && wordBuf[5] == 'f' && wordBuf[6] == 'i' &&
                                             wordBuf[7] == 'l' && wordBuf[8] == 'e';

                            if (c2 == '-') c2 = NextByte();
                            while (c2 >= '0' && c2 <= '9') c2 = NextByte();
                            bool reprocessC2 = c2 >= 0 && c2 != ' ';

                            if (isPict && pictDepth < 0 && depth > 0)
                            {
                                int thisIdx = pictCount++;
                                if (pictCount > 32 && countOnly) break;
                                pictDepth = depth;
                                skipDepth = -1;
                                currentWmf = false;
                                high = -1;
                                if (!countOnly && (targetIndex < 0 ? thisIdx < maxCount : thisIdx == targetIndex))
                                {
                                    capturing = true;
                                    hexOut = new MemoryStream(65536);
                                }
                                else
                                {
                                    capturing = false;
                                }
                            }
                            else if (isWmfWord && pictDepth >= 0)
                            {
                                currentWmf = true;
                            }

                            if (reprocessC2)
                            {
                                b = c2;
                                goto HandleCurrentByte;
                            }
                            continue;
                        }
                        continue;
                    }
                    if (b == '{')
                    {
                        depth++;
                        continue;
                    }
                    if (b == '}')
                    {
                        if (skipDepth == depth) skipDepth = -1;
                        if (pictDepth == depth)
                        {
                            if (capturing && hexOut != null)
                            {
                                if (high < 0 && hexOut.Length >= 8)
                                    results.Add((hexOut.ToArray(), currentWmf));
                                hexOut.Dispose();
                                hexOut = null;
                                capturing = false;
                                if (targetIndex >= 0 || results.Count >= maxCount)
                                    return pictCount;
                            }
                            pictDepth = -1;
                            skipDepth = -1;
                        }
                        depth--;
                        continue;
                    }

                    if (capturing && skipDepth < 0)
                    {
                        int hv = HexValue((char)b);
                        if (hv >= 0)
                        {
                            if (high < 0) high = hv;
                            else
                            {
                                hexOut.WriteByte((byte)((high << 4) | hv));
                                high = -1;
                                if (hexOut.Length > 64 * 1024 * 1024)
                                {
                                    hexOut.Dispose();
                                    hexOut = null;
                                    capturing = false;
                                }
                            }
                        }
                    }
                }
            }
            finally
            {
                hexOut?.Dispose();
            }
            return pictCount;
        }

        /// <summary>
        /// Decodes image bytes directly to target display resolution using WIC without intermediate GDI+ bitmaps or PNG re-encoding.
        /// </summary>
        internal static BitmapSource DecodeScaledBitmapSource(byte[] rawBytes, bool isWmf, int maxEdgePx)
        {
            if (rawBytes == null || rawBytes.Length < 8) return null;
            if (isWmf)
            {
                using (var dib = ExtractDib(rawBytes))
                {
                    if (dib == null) return null;
                    using (var ms = new MemoryStream())
                    {
                        dib.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                        rawBytes = ms.ToArray();
                    }
                }
            }

            using (var ms = new MemoryStream(rawBytes, writable: false))
            {
                var probe = BitmapDecoder.Create(ms, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                if (probe.Frames.Count == 0) return null;
                int w = probe.Frames[0].PixelWidth;
                int h = probe.Frames[0].PixelHeight;
                if (w <= 0 || h <= 0 || (long)w * h > 64000000) return null;

                ms.Position = 0;
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bool scaled = maxEdgePx > 0 && Math.Max(w, h) > maxEdgePx;
                if (scaled)
                {
                    if (w >= h) bi.DecodePixelWidth = maxEdgePx;
                    else bi.DecodePixelHeight = maxEdgePx;
                }
                bi.StreamSource = ms;
                bi.EndInit();
                // OnLoad closes the decoder but BitmapImage.StreamSource still
                // owns the original byte[]. Always detach into a frozen WriteableBitmap.
                BitmapSource preview = new WriteableBitmap(bi);
                preview.Freeze();
                return preview;
            }
        }

        private static int HexValue(char c) => c>='0' && c<='9' ? c-'0' : c>='a' && c<='f' ? c-'a'+10 : c>='A' && c<='F' ? c-'A'+10 : -1;

        private static Bitmap ExtractDib(byte[] data)
        {
            for (int offset = 0; offset + 40 <= data.Length; offset++)
            {
                if (data[offset] != 40 || BitConverter.ToInt32(data, offset) != 40 || BitConverter.ToInt16(data, offset + 12) != 1) continue;
                int width = BitConverter.ToInt32(data, offset + 4), height = BitConverter.ToInt32(data, offset + 8);
                int bits = BitConverter.ToUInt16(data, offset + 14), compression = BitConverter.ToInt32(data, offset + 16);
                if (width <= 0 || height == 0 || height == int.MinValue || (long)width * Math.Abs(height) > 64000000 ||
                    (bits != 1 && bits != 4 && bits != 8 && bits != 16 && bits != 24 && bits != 32) || (compression != 0 && compression != 3)) continue;
                uint used = BitConverter.ToUInt32(data, offset + 32);
                if (used > 256) continue;
                int colors = bits <= 8 ? (used == 0 ? 1 << bits : (int)used) : (int)used;
                int header = 40 + colors * 4 + (compression == 3 ? 12 : 0);
                long length = header + ((long)width * bits + 31) / 32 * 4 * Math.Abs(height);
                if (length > data.Length - offset || length > 256L * 1024 * 1024) continue;
                using (var stream = new MemoryStream())
                {
                    using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
                    {
                        writer.Write((ushort)0x4d42); writer.Write((int)length + 14);
                        writer.Write(0); writer.Write(header + 14);
                        writer.Write(data, offset, (int)length);
                    }
                    stream.Position = 0;
                    using (var image = Image.FromStream(stream)) return new Bitmap(image);
                }
            }
            return null;
        }
    }
}
