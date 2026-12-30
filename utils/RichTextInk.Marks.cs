using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace KimNotes.utils
{
    // Store formatting offsets, never duplicate the note's text or its images.
    // A backup or externally replaced RTF may have different character positions.
    internal sealed class TextMarks
    {
        public long ModifiedUtc { get; set; }
        public long Bytes { get; set; }
        public List<Part> Parts { get; set; }

        internal sealed class Part
        {
            public int From, To;
            public int? Original, Applied;
            public bool? OriginalBold;

            internal Part Slice(int from, int to) => new Part
            {
                From = from, To = to, Original = Original, Applied = Applied, OriginalBold = OriginalBold
            };

            internal bool Matches(int ink, bool bold, int theme) =>
                (Applied ?? theme) == ink && (!OriginalBold.HasValue || bold);
        }
    }

    internal sealed partial class RichTextInk
    {
        // A TOM range tracks edits before the mark without listening to every
        // keystroke or caching the plain text. Release its native reference when
        // the editor closes or a new set of anchors replaces it.
        internal sealed class Marks : IDisposable
        {
            private sealed class Anchor
            {
                internal TextMarks.Part Style;
                internal IRange Range;
            }
            private readonly List<Anchor> tracked = new List<Anchor>();
            internal bool Any => tracked.Count != 0;

            public void Dispose()
            {
                foreach (var item in tracked) Marshal.ReleaseComObject(item.Range);
                tracked.Clear();
            }

            private void Bind(RichTextInk ink, List<TextMarks.Part> parts)
            {
                Dispose();
                int last = 0, length = ink.editor.TextLength;
                foreach (var p in parts)
                {
                    if (p == null || p.From < last || p.To <= p.From || p.To > length
                        || p.Original < 0 || p.Original > 0xffffff || p.Applied < 0 || p.Applied > 0xffffff) continue;
                    tracked.Add(new Anchor { Style = p, Range = ink.document.Range(p.From, p.To) });
                    last = p.To;
                }
            }

            internal void Load(RichTextBox editor, TextMarks marks, string path)
            {
                if (marks?.Parts == null || path == null) return;
                var file = new FileInfo(path);
                if (!file.Exists || file.Length != marks.Bytes || file.LastWriteTimeUtc.Ticks != marks.ModifiedUtc) return;
                using (var ink = Open(editor, false))
                    if (ink != null) Bind(ink, marks.Parts);
            }

            private IEnumerable<TextMarks.Part> Positions(int length)
            {
                int last = 0;
                foreach (var item in tracked)
                {
                    int from = Math.Max(last, item.Range.Start), to = Math.Min(length, item.Range.End);
                    if (from >= to) continue;
                    yield return item.Style.Slice(from, to);
                    last = to;
                }
            }

            internal TextMarks Save(RichTextBox editor, string path, Color theme)
            {
                if (!Any || path == null) return null;
                int automatic = ColorTranslator.ToWin32(theme);
                var parts = new List<TextMarks.Part>();
                using (var ink = Open(editor, false))
                {
                    if (ink == null) return null;
                    // Retain dormant anchors for Undo in this session. Only
                    // visibly marked pieces belong in the saved metadata.
                    foreach (var p in Positions(editor.TextLength))
                        ink.Visit(p.From, p.To, (i, j, font) =>
                        {
                            if (p.Matches(font.ForeColor, font.Bold == -1, automatic)) Add(parts, p.Slice(i, j));
                        });
                }
                if (parts.Count == 0) return null;
                var file = new FileInfo(path);
                return new TextMarks { ModifiedUtc = file.LastWriteTimeUtc.Ticks, Bytes = file.Length, Parts = parts };
            }

            private static void Add(List<TextMarks.Part> parts, TextMarks.Part next)
            {
                var prev = parts.Count > 0 ? parts[parts.Count - 1] : null;
                if (prev != null && prev.To == next.From && prev.Applied == next.Applied
                    && prev.Original == next.Original && prev.OriginalBold == next.OriginalBold)
                    prev.To = next.To;
                else parts.Add(next);
            }

            internal bool Toggle(RichTextBox box, Color theme, Color color, bool bold)
            {
                using (var ink = Open(box, true))
                {
                    if (ink == null) return false;
                    int automatic = ColorTranslator.ToWin32(theme);
                    int? applied = color.IsEmpty ? (int?)null : ColorTranslator.ToWin32(color);
                    var before = new List<TextMarks.Part>();
                    var overlaps = new List<TextMarks.Part>();
                    var after = new List<TextMarks.Part>();
                    foreach (var previous in Positions(box.TextLength))
                    {
                        if (previous.From < ink.start)
                            Add(before, previous.Slice(previous.From, Math.Min(previous.To, ink.start)));
                        if (previous.To > ink.end)
                            Add(after, previous.Slice(Math.Max(previous.From, ink.end), previous.To));
                        if (previous.To > ink.start && previous.From < ink.end) overlaps.Add(previous);
                    }

                    // Split at both formatting and mark boundaries. Extending
                    // a mark preserves the original ink on the shared part.
                    var selected = new List<TextMarks.Part>();
                    int index = 0;
                    bool remove = true;
                    ink.Visit((start, limit, font) =>
                    {
                        int current = font.ForeColor;
                        bool heavy = font.Bold == -1;
                        for (int i = start, next; i < limit; i = next)
                        {
                            while (index < overlaps.Count && overlaps[index].To <= i) index++;
                            var p = index < overlaps.Count ? overlaps[index] : null;
                            next = p == null ? limit : Math.Min(limit, p.From > i ? p.From : p.To);
                            if (p != null && p.From <= i && p.Matches(current, heavy, automatic))
                            {
                                Add(selected, p.Slice(i, next));
                                continue;
                            }
                            remove = false;
                            Add(selected, new TextMarks.Part {
                                From = i, To = next, Applied = applied,
                                Original = current == automatic || current < 0 ? (int?)null : current,
                                OriginalBold = bold ? heavy : (bool?)null
                            });
                        }
                    });
                    if (selected.Count == 0 || selected[selected.Count - 1].To != ink.end) return false;
                    ink.document.Freeze();
                    try
                    {
                        ink.document.BeginEditCollection();
                        try
                        {
                            foreach (var p in selected)
                            {
                                ink.range.SetRange(p.From, p.To);
                                var font = ink.range.Font;
                                try
                                {
                                    font.ForeColor = (remove ? p.Original : p.Applied) ?? automatic;
                                    if (p.OriginalBold.HasValue)
                                        font.Bold = !remove || p.OriginalBold.Value ? -1 : 0;
                                }
                                finally { Marshal.ReleaseComObject(font); }
                            }
                        }
                        finally { ink.document.EndEditCollection(); }
                    }
                    finally { ink.document.Unfreeze(); }

                    // Leave anchors in place on removal, allowing one native
                    // Ctrl+Z to restore both the marked appearance and its origin.
                    if (!remove)
                    {
                        foreach (var p in selected) Add(before, p);
                        foreach (var p in after) Add(before, p);
                        Bind(ink, before);
                    }
                    return true;
                }
            }
        }
    }
}
