using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Windows.Forms;

namespace KimNotes.utils
{
    internal static partial class NoteImages
    {
        // Only handle RichEdit's built-in *static* metafiles here. Never
        // activate a linked/embedded server from an imported RTF document.
        private static readonly Guid StaticMetafile = new Guid("00000315-0000-0000-c000-000000000046");
        private const uint StaticObject = 0x40000000;
        private const int UseCharacterIndex = -2; // REO_IOB_USE_CP

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int ClientSite(IntPtr self, out IntPtr site);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int InsertObject(IntPtr self, ref NativeObject item);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetData(IntPtr self, ref FORMATETC format, out Medium medium);

        [StructLayout(LayoutKind.Sequential)]
        private struct Medium
        {
            internal TYMED Type;
            internal IntPtr Handle, Release;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MetafilePicture
        {
            internal int Mapping, Width, Height;
            internal IntPtr Metafile;
        }

        [DllImport("ole32.dll")] private static extern int CreateILockBytesOnHGlobal(IntPtr memory, bool deleteOnRelease, out IntPtr bytes);
        [DllImport("ole32.dll")] private static extern int StgCreateDocfileOnILockBytes(IntPtr bytes, int mode, int unused, out IntPtr storage);
        [DllImport("ole32.dll")] private static extern int GetHGlobalFromILockBytes(IntPtr bytes, out IntPtr memory);
        [DllImport("ole32.dll")] private static extern int OleCreateStaticFromData(IntPtr data, ref Guid iid, int render,
            IntPtr format, IntPtr site, IntPtr storage, out IntPtr obj);
        [DllImport("ole32.dll")] private static extern void ReleaseStgMedium(ref Medium medium);
        [DllImport("kernel32.dll")] private static extern UIntPtr GlobalSize(IntPtr handle);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr handle);
        [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr handle);
        [DllImport("gdi32.dll")] private static extern int GetMetaFileBitsEx(IntPtr metafile, int length, IntPtr data);
        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")]
        private static extern void CopyBytes(IntPtr destination, IntPtr source, UIntPtr length);

        private static T Method<T>(IntPtr instance, int slot) where T : class
        {
            var address = Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(address, typeof(T));
        }

        // IRichEditOle owns the object. The callback only borrows its data
        // interface; no selection changes, clipboard access or long-lived RCWs.
        private static bool WithMetafile(RichTextBox editor, int index, Func<IntPtr, IntPtr, bool> action)
        {
            if (index < 0 || editor.IsDisposed || !editor.IsHandleCreated || index >= editor.TextLength) return false;
            IntPtr ole;
            if (OleInterface(editor.Handle, 0x043c, IntPtr.Zero, out ole) == IntPtr.Zero || ole == IntPtr.Zero) return false;
            var item = new NativeObject { Size = Marshal.SizeOf(typeof(NativeObject)), Index = index };
            IntPtr data = IntPtr.Zero;
            try
            {
                var read = Method<ReadObject>(ole, 6);
                if (read(ole, UseCharacterIndex, ref item, 0) != 0 || item.Index != index ||
                    (item.Flags & StaticObject) == 0 || item.ClassId != StaticMetafile) return false;
                if (read(ole, UseCharacterIndex, ref item, 1) != 0 || item.Object == IntPtr.Zero) return false;
                var iid = typeof(System.Runtime.InteropServices.ComTypes.IDataObject).GUID;
                return Marshal.QueryInterface(item.Object, ref iid, out data) == 0 && action(ole, data);
            }
            finally
            {
                if (data != IntPtr.Zero) Marshal.Release(data);
                if (item.Object != IntPtr.Zero) Marshal.Release(item.Object);
                Marshal.Release(ole);
            }
        }

        // Give the new display size its own storage and native undo entry.
        // Reusing the old IStorage would also mutate the undo payload.
        private static bool ResizeMetafile(RichTextBox editor, int index, Size extent)
        {
            return WithMetafile(editor, index, (ole, data) =>
            {
                var copy = new NativeObject { Size = Marshal.SizeOf(typeof(NativeObject)), Index = -1,
                    ClassId = StaticMetafile, Aspect = 1, Flags = StaticObject | 1,
                    Width = extent.Width, Height = extent.Height };
                var iid = new Guid("00000112-0000-0000-c000-000000000046"); // IOleObject
                IntPtr bytes = IntPtr.Zero;
                try
                {
                    if (Method<ClientSite>(ole, 3)(ole, out copy.Site) != 0 ||
                        CreateILockBytesOnHGlobal(IntPtr.Zero, true, out bytes) != 0 ||
                        StgCreateDocfileOnILockBytes(bytes, 0x1012, 0, out copy.Storage) != 0 ||
                        OleCreateStaticFromData(data, ref iid, 1, IntPtr.Zero, copy.Site, copy.Storage, out copy.Object) != 0)
                        return false;
                    editor.Select(index, 1);
                    if (Method<InsertObject>(ole, 7)(ole, ref copy) != 0) return false;
                    editor.Select(index, 1);
                    IntPtr memory;
                    long stored = GetHGlobalFromILockBytes(bytes, out memory) == 0 ? (long)GlobalSize(memory).ToUInt64() : 0;
                    RecordImageEdit(editor, Math.Max(128 * 1024L, stored));
                    editor.Modified = true;
                    return true;
                }
                finally
                {
                    if (copy.Object != IntPtr.Zero) Marshal.Release(copy.Object);
                    if (copy.Storage != IntPtr.Zero) Marshal.Release(copy.Storage);
                    if (bytes != IntPtr.Zero) Marshal.Release(bytes);
                    if (copy.Site != IntPtr.Zero) Marshal.Release(copy.Site);
                }
            });
        }

        internal static Bitmap ReadPicture(RichTextBox editor, int index)
        {
            Bitmap result = null;
            WithMetafile(editor, index, (ole, data) =>
            {
                var format = new FORMATETC { cfFormat = 3, dwAspect = DVASPECT.DVASPECT_CONTENT,
                    lindex = -1, tymed = TYMED.TYMED_MFPICT };
                Medium medium;
                if (Method<GetData>(data, 3)(data, ref format, out medium) != 0) return false;
                try
                {
                    if (medium.Type != TYMED.TYMED_MFPICT || medium.Handle == IntPtr.Zero ||
                        GlobalSize(medium.Handle).ToUInt64() < (ulong)Marshal.SizeOf(typeof(MetafilePicture))) return false;
                    var pointer = GlobalLock(medium.Handle);
                    if (pointer == IntPtr.Zero) return false;
                    try
                    {
                        var picture = (MetafilePicture)Marshal.PtrToStructure(pointer, typeof(MetafilePicture));
                        result = ReadBitmap(picture.Metafile);
                        return result != null;
                    }
                    finally { GlobalUnlock(medium.Handle); }
                }
                finally { ReleaseStgMedium(ref medium); }
            });
            // Other editors may store PNG, JPEG or a different WMF layout.
            return result ?? Extract(SelectedPicture(editor, index));
        }

        private static Bitmap ReadBitmap(IntPtr metafile)
        {
            int count = GetMetaFileBitsEx(metafile, 0, IntPtr.Zero);
            if (count < 120 || count > 192 * 1024 * 1024 + 128) return null;
            var data = Marshal.AllocHGlobal(count);
            try
            {
                if (GetMetaFileBitsEx(metafile, count, data) != count) return null;
                // Recognize only our unscaled, bottom-up META_STRETCHDIB.
                // Older versions embedded BMPs with a reserved 4th byte.
                const int header = 74;
                int depth = Marshal.ReadInt16(data, header + 14);
                if ((depth != 24 && depth != 32) || Marshal.ReadInt16(data, 0) != 1 ||
                    Marshal.ReadInt16(data, 2) != 9 || Marshal.ReadInt32(data, 6) != count / 2 ||
                    Marshal.ReadInt16(data, 50) != 0x0f43 || Marshal.ReadInt32(data, 52) != 0xcc0020 ||
                    Marshal.ReadInt16(data, 56) != 0 || Marshal.ReadInt32(data, header) != 40 ||
                    Marshal.ReadInt16(data, header + 12) != 1 || Marshal.ReadInt32(data, header + 16) != 0)
                    return null;
                int width = Marshal.ReadInt32(data, header + 4), height = Marshal.ReadInt32(data, header + 8);
                if (width <= 0 || height <= 0 || width > short.MaxValue || height > short.MaxValue ||
                    (long)width * height > 64000000 || Marshal.ReadInt16(data, 58) != height ||
                    Marshal.ReadInt16(data, 60) != width || Marshal.ReadInt32(data, 62) != 0 ||
                    Marshal.ReadInt16(data, 66) != height || Marshal.ReadInt16(data, 68) != width ||
                    Marshal.ReadInt32(data, 70) != 0) return null;
                int rowLength = width * (depth / 8);
                int stride = (rowLength + 3) & ~3;
                if (header + 40L + (long)stride * height + 6 != count) return null;
                var format = depth == 32 ? PixelFormat.Format32bppRgb : PixelFormat.Format24bppRgb;
                var bitmap = new Bitmap(width, height, format);
                try
                {
                    var bits = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, format);
                    try
                    {
                        for (int y = 0; y < height; y++)
                            CopyBytes(IntPtr.Add(bits.Scan0, y * bits.Stride),
                                IntPtr.Add(data, header + 40 + (height - y - 1) * stride), (UIntPtr)(uint)rowLength);
                    }
                    finally { bitmap.UnlockBits(bits); }
                    return bitmap;
                }
                catch { bitmap.Dispose(); throw; }
            }
            finally { Marshal.FreeHGlobal(data); }
        }
    }
}
