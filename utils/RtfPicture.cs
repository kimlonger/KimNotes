using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace KimNotes.utils
{
    internal static class RtfPicture
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate uint StreamCallback(IntPtr cookie, IntPtr buffer, int requested, out int actual);

        // EDITSTREAM is packed on 4-byte boundaries in richedit.h, also on x64.
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct EditStream
        {
            public IntPtr Cookie;
            public uint Error;
            public StreamCallback Callback;
        }

        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        private static extern IntPtr StreamIn(IntPtr hwnd, int message, IntPtr format, ref EditStream stream);

        internal static void Insert(RichTextBox editor, Image image, int widthTwips, int heightTwips)
        {
            int w = image.Width, h = image.Height;
            if (w > short.MaxValue || h > short.MaxValue || (long)w * h > 64000000)
                throw new InvalidDataException("图片尺寸过大，原图仍保留。");

            // RichEdit 2 expects a WMF. Send the standard META_STRETCHDIB directly
            // to its input callback, never building a BMP + WMF + UTF16 hex string.
            Bitmap bitmap = image as Bitmap;
            bool copy = bitmap == null;
            if (copy) bitmap = new Bitmap(image);
            try
            {
                var data = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                try
                {
                    var pixels = new DibSource(data, widthTwips, heightTwips);
                    var stream = new EditStream { Callback = pixels.Read };
                    StreamIn(editor.Handle, 0x0449, (IntPtr)(0x8000 | 2), ref stream); // SFF_SELECTION | SF_RTF
                    GC.KeepAlive(pixels);
                    if (stream.Error != 0 || pixels.Error != null)
                        throw new InvalidDataException("无法插入图片。", pixels.Error);
                }
                finally { bitmap.UnlockBits(data); }
            }
            finally { if (copy) bitmap.Dispose(); }
        }

        private sealed class DibSource
        {
            private const string Digits = "0123456789abcdef";
            private static readonly byte[] EndRecord = { 3, 0, 0, 0, 0, 0 };
            private readonly BitmapData bitmap;
            private readonly byte[] row;
            private readonly byte[] chunk;
            private int y, offset, length;
            internal Exception Error { get; private set; }

            internal DibSource(BitmapData data, int displayWidth, int displayHeight)
            {
                bitmap = data;
                int w = bitmap.Width, h = bitmap.Height;
                row = new byte[(w * 3 + 3) & ~3];
                chunk = new byte[Math.Max(512, row.Length * 2)];
                y = h - 1;
                var prefix = @"{\rtf1\ansi{\pict\wmetafile8\picw" + (int)Math.Round(w * 2540d / 96d)
                    + @"\pich" + (int)Math.Round(h * 2540d / 96d) + @"\picwgoal" + displayWidth + @"\pichgoal" + displayHeight + " ";
                length = Encoding.ASCII.GetBytes(prefix, 0, prefix.Length, chunk, 0);
                using (var header = new MemoryStream(128))
                using (var writer = new BinaryWriter(header, Encoding.UTF8, true))
                {
                    int bytes = row.Length * h, stretchWords = 14 + (40 + bytes) / 2;
                    writer.Write((ushort)1); writer.Write((ushort)9); writer.Write((ushort)0x300);
                    writer.Write(9 + 4 + 5 + 5 + stretchWords + 3); writer.Write((ushort)0);
                    writer.Write(stretchWords); writer.Write((ushort)0);
                    writer.Write(4); writer.Write((ushort)0x0103); writer.Write((ushort)8);
                    writer.Write(5); writer.Write((ushort)0x020b); writer.Write(0);
                    writer.Write(5); writer.Write((ushort)0x020c); writer.Write((short)h); writer.Write((short)w);
                    writer.Write(stretchWords); writer.Write((ushort)0x0f43); writer.Write(0x00cc0020); writer.Write((ushort)0);
                    writer.Write((short)h); writer.Write((short)w); writer.Write(0);
                    writer.Write((short)h); writer.Write((short)w); writer.Write(0);
                    // BITMAPINFOHEADER and bottom-up, DWORD-aligned BGR scanlines.
                    writer.Write(40); writer.Write(w); writer.Write(h); writer.Write((ushort)1); writer.Write((ushort)24);
                    writer.Write(0); writer.Write(bytes); writer.Write(3780); writer.Write(3780); writer.Write(0); writer.Write(0);
                    Hex(header.GetBuffer(), (int)header.Length);
                }
            }

            private void Hex(byte[] data, int count)
            {
                int current = length;
                for (int i = 0; i < count; i++)
                {
                    chunk[current++] = (byte)Digits[data[i] >> 4];
                    chunk[current++] = (byte)Digits[data[i] & 15];
                }
                length = current;
            }

            private bool Next()
            {
                offset = length = 0;
                if (y >= 0)
                {
                    // Do not expose uninitialized bitmap stride padding.
                    Marshal.Copy(IntPtr.Add(bitmap.Scan0, y * bitmap.Stride), row, 0, bitmap.Width * 3);
                    Hex(row, row.Length);
                    y--;
                }
                else if (y == -1)
                {
                    Hex(EndRecord, EndRecord.Length);
                    chunk[length++] = (byte)'}';
                    chunk[length++] = (byte)'}';
                    y--;
                }
                return length > 0;
            }

            internal uint Read(IntPtr cookie, IntPtr buffer, int requested, out int actual)
            {
                actual = 0;
                try
                {
                    while (actual < requested && (offset < length || Next()))
                    {
                        int take = Math.Min(length - offset, requested - actual);
                        Marshal.Copy(chunk, offset, IntPtr.Add(buffer, actual), take);
                        offset += take;
                        actual += take;
                    }
                    return 0;
                }
                catch (Exception error) { Error = error; return 1; }
            }
        }
    }
}
