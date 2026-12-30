using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace KimNotes.utils
{
    // Incognito history owns a lossless pixel buffer, never a live GDI bitmap, a
    // file or a reference to the viewer. Independent of the user's exports.
    internal sealed class TemporaryFrame
    {
        private readonly Size size;
        private readonly Blocks pixels = new Blocks();
        private readonly bool raw;
        private volatile bool retired;
        internal bool Pending { get; private set; }
        // The history owns the first reference. Readers and the encoder take
        // their own reference under the archive lock, then work without it.
        private int references = 1;
        internal void Retain() { Interlocked.Increment(ref references); }
        internal void Release() { if (Interlocked.Decrement(ref references) == 0) pixels.Dispose(); }
        internal void Retire() { retired = true; Release(); }
        internal void Finish() { Pending = false; }
        internal long StoredBytes => pixels.Capacity;
        internal static long BufferBytes(long length) => (length + Blocks.Block - 1) / Blocks.Block * Blocks.Block;

        private TemporaryFrame(Size size) { this.size = size; }

        internal TemporaryFrame(Image image, bool stage = false) : this(image.Size)
        {
            raw = Pending = stage;
            try
            {
                if (raw) Transfer((Bitmap)image, pixels, true);
                else if (image is Bitmap bitmap) Encode(bitmap);
                else using (var converted = new Bitmap(image)) Encode(converted);
            }
            catch { pixels.Dispose(); throw; }
        }

        // Reads immutable blocks without touching the cursor used by Open().
        // The original is immediately readable even while compression is busy.
        internal TemporaryFrame Compressed()
        {
            var frame = new TemporaryFrame(size);
            try
            {
                using (var compressed = new DeflateStream(frame.pixels, CompressionLevel.Fastest, true))
                {
                    var block = new byte[Blocks.Block];
                    for (int i = 0; i < pixels.Length; i += block.Length)
                    {
                        if (retired) return null;
                        compressed.Write(block, 0, pixels.ReadBlock(i, block));
                        // Avoid doubling a large photographic buffer for a
                        // marginal saving. Retaining raw pixels is lossless.
                        if (i + block.Length == 512 * 1024 && frame.pixels.Length > 448 * 1024) return null;
                    }
                }
                if (frame.StoredBytes >= StoredBytes) return null;
                var result = frame;
                frame = null;
                return result;
            }
            finally { frame?.Release(); }
        }

        private void Encode(Bitmap image)
        {
            using (var compressed = new DeflateStream(pixels, CompressionLevel.Fastest, true))
                Transfer(image, compressed, true);
        }

        internal Bitmap Open()
        {
            var bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
            try
            {
                lock (pixels)
                {
                    pixels.Rewind();
                    if (raw) Transfer(bitmap, pixels, false);
                    else using (var compressed = new DeflateStream(pixels, CompressionMode.Decompress, true))
                        Transfer(bitmap, compressed, false);
                }
                return bitmap;
            }
            catch { bitmap.Dispose(); throw; }
        }

        private static void Transfer(Bitmap bitmap, Stream stream, bool encode)
        {
            var bounds = new Rectangle(Point.Empty, bitmap.Size);
            var row = new byte[checked(bitmap.Width * 4)];
            var data = bitmap.LockBits(bounds, encode ? ImageLockMode.ReadOnly : ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < bounds.Height; y++)
                {
                    var address = IntPtr.Add(data.Scan0, y * data.Stride);
                    if (encode)
                    {
                        Marshal.Copy(address, row, 0, row.Length);
                        stream.Write(row, 0, row.Length);
                    }
                    else
                    {
                        int filled = 0;
                        while (filled < row.Length)
                        {
                            int read = stream.Read(row, filled, row.Length - filled);
                            if (read == 0) throw new InvalidDataException("贴图缓存不完整。");
                            filled += read;
                        }
                        Marshal.Copy(row, 0, address, row.Length);
                    }
                }
            }
            finally { bitmap.UnlockBits(data); }
        }

        // These pages are owned by the cache, not the managed heap. Eviction
        // releases their memory as soon as the last reader has finished.
        private sealed class Page : SafeHandleZeroOrMinusOneIsInvalid
        {
            internal Page() : base(true) { SetHandle(Marshal.AllocHGlobal(Blocks.Block)); }
            protected override bool ReleaseHandle() { Marshal.FreeHGlobal(handle); return true; }

            internal void CopyFrom(byte[] source, int offset, int position, int length)
            {
                Marshal.Copy(source, offset, IntPtr.Add(handle, position), length);
                GC.KeepAlive(this);
            }

            internal void CopyTo(int position, byte[] target, int offset, int length)
            {
                Marshal.Copy(IntPtr.Add(handle, position), target, offset, length);
                GC.KeepAlive(this);
            }
        }

        private sealed class Blocks : Stream
        {
            internal const int Block = 65536;
            private readonly List<Page> blocks = new List<Page>();
            private int length, cursor;
            internal long Capacity => (long)blocks.Count * Block;
            internal void Rewind() { cursor = 0; }

            internal int ReadBlock(int position, byte[] buffer)
            {
                int count = Math.Min(Block, length - position);
                blocks[position / Block].CopyTo(0, buffer, 0, count);
                return count;
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    foreach (var block in blocks) block.Dispose();
                    blocks.Clear();
                }
                base.Dispose(disposing);
            }

            public override bool CanRead => true;
            public override bool CanWrite => true;
            public override bool CanSeek => false;
            public override long Length => length;
            public override long Position { get => cursor; set => throw new NotSupportedException(); }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Flush() { }

            public override void Write(byte[] buffer, int offset, int count)
            {
                while (count > 0)
                {
                    if (length % Block == 0) blocks.Add(new Page());
                    int take = Math.Min(count, Block - length % Block);
                    blocks[length / Block].CopyFrom(buffer, offset, length % Block, take);
                    length += take; offset += take; count -= take;
                }
                cursor = length;
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                int take = Math.Min(Math.Min(count, length - cursor), Block - cursor % Block);
                if (take <= 0) return 0;
                blocks[cursor / Block].CopyTo(cursor % Block, buffer, offset, take);
                cursor += take;
                return take;
            }
        }
    }
}
