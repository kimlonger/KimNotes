using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace KimNotes.utils
{
    // RichTextBox.ForeColor resets the color of every character. The text object
    // model (TOM) exposes independent ranges, so neither the visible selection
    // nor a large RTF containing embedded bitmaps needs to be saved/reloaded.
    internal sealed partial class RichTextInk : IDisposable
    {
        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        private static extern IntPtr GetOle(IntPtr window, int msg, IntPtr flags, out IntPtr result);

        [ComImport, Guid("8CC497C0-A1DF-11CE-8098-00AA0047BE5D"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
        private interface IDocument
        {
            [DispId(9)] int Freeze();
            [DispId(10)] int Unfreeze();
            [DispId(11)] void BeginEditCollection();
            [DispId(12)] void EndEditCollection();
            [DispId(13)] int Undo(int count);
            [DispId(15)] IRange Range(int start, int end);
        }
        [ComImport, Guid("8CC497C2-A1DF-11CE-8098-00AA0047BE5D"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
        private interface IRange
        {
            [DispId(516)] int Start { get; }
            [DispId(517)] int End { get; }
            [DispId(518)] IFont Font { get; }
            [DispId(532)] void SetRange(int start, int end);
            [DispId(547)] int MoveEnd(int unit, int count);
        }
        [ComImport, Guid("8CC497C3-A1DF-11CE-8098-00AA0047BE5D"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
        private interface IFont
        {
            [DispId(776)] int Bold { get; set; }
            [DispId(784)] int ForeColor { get; set; }
        }

        private const int CharFormat = 13, AutoColor = -9999997, SuspendUndo = -9999995, ResumeUndo = -9999994;
        private readonly IDocument document;
        private readonly IRange range;
        private readonly RichTextBox editor;
        private readonly int start, end;
        private struct Span
        {
            internal int Start, End, Color;
        }
        private readonly List<Span> original = new List<Span>();

        private RichTextInk(RichTextBox box, IDocument doc, int first, int last)
        {
            document = doc;
            editor = box;
            start = first;
            end = last;
            range = doc.Range(first, first);
        }

        internal static RichTextInk Open(RichTextBox box, bool selection)
        {
            int start = selection ? box.SelectionStart : 0;
            int end = selection ? start + box.SelectionLength : box.TextLength;
            if (start >= end || !box.IsHandleCreated || box.IsDisposed) return null;
            if (GetOle(box.Handle, 0x043C, IntPtr.Zero, out var ole) == IntPtr.Zero || ole == IntPtr.Zero) return null;
            object rcw = null;
            try
            {
                rcw = Marshal.GetUniqueObjectForIUnknown(ole);
                if (!(rcw is IDocument doc)) return null;
                var ink = new RichTextInk(box, doc, start, end);
                rcw = null;
                return ink;
            }
            finally
            {
                if (rcw != null) Marshal.ReleaseComObject(rcw);
                Marshal.Release(ole);
            }
        }

        private void Batch(Action action)
        {
            bool modified = editor.Modified;
            document.Freeze();
            try
            {
                document.Undo(SuspendUndo);
                try { action(); }
                finally { document.Undo(ResumeUndo); }
            }
            finally
            {
                document.Unfreeze();
                if (editor.Modified != modified) editor.Modified = modified;
            }
        }

        private void Visit(Action<int, int, IFont> visit) => Visit(start, end, visit);

        private void Visit(int from, int to, Action<int, int, IFont> visit)
        {
            for (int i = from; i < to;)
            {
                range.SetRange(i, i);
                range.MoveEnd(CharFormat, 1);
                int next = Math.Min(to, range.End);
                if (next <= i) break;
                range.SetRange(i, next);
                var font = range.Font;
                try { visit(i, next, font); }
                finally { Marshal.ReleaseComObject(font); }
                i = next;
            }
        }

        internal bool ReplaceDefault(Color previous, Color next)
        {
            int before = ColorTranslator.ToWin32(previous), after = ColorTranslator.ToWin32(next);
            bool changed = false;
            Batch(() => Visit((i, j, font) =>
            {
                int ink = font.ForeColor;
                if (ink != before && ink != AutoColor) return;
                font.ForeColor = after;
                changed = true;
            }));
            return changed;
        }

        private void PaintRange(int from, int to, int ink)
        {
            range.SetRange(from, to);
            var font = range.Font;
            try { font.ForeColor = ink; }
            finally { Marshal.ReleaseComObject(font); }
        }

        internal void Preview(Color? color)
        {
            if (editor.IsDisposed || !editor.IsHandleCreated || editor.TextLength < end) return;
            if (color.HasValue)
            {
                if (original.Count == 0)
                    Visit((i, j, font) => original.Add(new Span { Start = i, End = j, Color = font.ForeColor }));
                Batch(() => PaintRange(start, end, ColorTranslator.ToWin32(color.Value)));
            }
            else if (original.Count != 0)
            {
                Batch(() =>
                {
                    foreach (var span in original) PaintRange(span.Start, span.End, span.Color);
                });
                original.Clear();
            }
        }

        public void Dispose()
        {
            try { Preview(null); }
            finally
            {
                Marshal.ReleaseComObject(range);
                Marshal.ReleaseComObject(document);
            }
        }
    }
}
