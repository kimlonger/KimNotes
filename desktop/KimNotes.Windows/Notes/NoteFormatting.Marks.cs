using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using KimNotes.Windows.Presentation;

namespace KimNotes.Windows.Notes
{
    internal static partial class NoteFormatting
    {
        // Live TextRanges follow edits before a mark, even when WPF splits or merges runs.
        // Keep the state on the document so another note or an incoming replacement never inherits it.
        private sealed class MarkSnapshot
        {
            internal int Step;
            internal List<Mark> Before;
            internal List<Mark> After;
        }

        private sealed class DocumentStyle
        {
            internal string Body;
            internal readonly List<Mark> Marks = new List<Mark>();
            internal int UndoStep;
            internal MarkSnapshot PendingClear;
            internal readonly List<MarkSnapshot> ClearHistory = new List<MarkSnapshot>();
        }

        private static readonly ConditionalWeakTable<RichTextBox, object> UndoTrackers =
            new ConditionalWeakTable<RichTextBox, object>();

        private static void TrackMarkUndo(RichTextBox editor)
        {
            if (UndoTrackers.TryGetValue(editor, out _)) return;
            UndoTrackers.Add(editor, new object());
            editor.TextChanged += (sender, args) =>
            {
                if (!Styles.TryGetValue(editor.Document, out var style)) return;
                switch (args.UndoAction)
                {
                    case UndoAction.Create:
                        style.UndoStep++;
                        style.ClearHistory.RemoveAll(entry => entry.Step >= style.UndoStep);
                        if (style.PendingClear != null)
                        {
                            style.PendingClear.Step = style.UndoStep;
                            style.ClearHistory.Add(style.PendingClear);
                            style.PendingClear = null;
                        }
                        break;
                    case UndoAction.Undo:
                        var undo = style.ClearHistory.FindLast(entry => entry.Step == style.UndoStep);
                        if (undo != null)
                        {
                            style.Marks.Clear();
                            style.Marks.AddRange(undo.Before);
                        }
                        if (style.UndoStep > 0) style.UndoStep--;
                        break;
                    case UndoAction.Redo:
                        style.UndoStep++;
                        var redo = style.ClearHistory.FindLast(entry => entry.Step == style.UndoStep);
                        if (redo != null)
                        {
                            style.Marks.Clear();
                            style.Marks.AddRange(redo.After);
                        }
                        break;
                    case UndoAction.Clear:
                        style.UndoStep = 0;
                        style.PendingClear = null;
                        style.ClearHistory.Clear();
                        break;
                }
            };
        }

        private static void PrepareClearMarks(FlowDocument document, TextRange target)
        {
            if (!Styles.TryGetValue(document, out var style) || style.Marks.Count == 0) return;
            var before = new List<Mark>(style.Marks);
            var remaining = new List<Mark>();
            bool changed = false;
            foreach (var mark in style.Marks)
            {
                if (mark.Range.IsEmpty) continue;
                if (mark.Range.End.CompareTo(target.Start) <= 0 || mark.Range.Start.CompareTo(target.End) >= 0)
                {
                    remaining.Add(mark);
                    continue;
                }
                changed = true;
                if (mark.Range.Start.CompareTo(target.Start) < 0)
                    remaining.Add(mark.Slice(mark.Range.Start, target.Start));
                if (mark.Range.End.CompareTo(target.End) > 0)
                    remaining.Add(mark.Slice(target.End, mark.Range.End));
            }
            if (!changed) return;
            style.Marks.Clear();
            style.Marks.AddRange(remaining);
            style.PendingClear = new MarkSnapshot { Before = before, After = new List<Mark>(remaining) };
        }

        private static void DiscardPendingClearMarks(FlowDocument document)
        {
            if (Styles.TryGetValue(document, out var style)) style.PendingClear = null;
        }

        private sealed class Mark
        {
            internal TextRange Range;
            internal string Color;
            internal Brush Original;
            internal FontWeight? Weight;

            internal Mark Slice(TextPointer start, TextPointer end) => new Mark
            {
                Range = new TextRange(start, end), Original = Original, Color = Color, Weight = Weight
            };

            internal bool Matches(TextRange range) => Color == "theme"
                ? FontWeights.Bold.Equals(range.GetPropertyValue(TextElement.FontWeightProperty))
                : IsEmphasisActive(range, Color, Weight.HasValue);

            internal IEnumerable<TextRange> ActiveParts()
            {
                if (Range.IsEmpty) yield break;
                if (Matches(Range)) yield return Range;
                else
                {
                    // A partial unmark must not discard the restore point for the remaining words.
                    foreach (var run in SelectedTextRuns(Range))
                        if (Matches(run)) yield return run;
                }
            }
        }

        private static readonly ConditionalWeakTable<FlowDocument, DocumentStyle> Styles =
            new ConditionalWeakTable<FlowDocument, DocumentStyle>();

        internal static string DocumentInk(FlowDocument document) =>
            Styles.TryGetValue(document, out var style) ? style.Body : null;

        internal static void SetDocumentInk(FlowDocument document, string color) =>
            Styles.GetOrCreateValue(document).Body = color == "theme" || BodyInkKeys.Contains(color) ||
                TryCustomInk(color, out _) ? color : "theme";

        internal static void ToggleEmphasis(RichTextBox editor, NoteTheme theme, string color, bool bold)
        {
            TrackMarkUndo(editor);
            if (color != "theme" && (color == null || !EmphasisPalette.ContainsKey(color)) && !TryCustomInk(color, out _))
                color = "red";
            var selection = editor.Selection;
            var marks = Styles.GetOrCreateValue(editor.Document).Marks;
            bool active = color == "theme" ? FontWeights.Bold.Equals(selection.GetPropertyValue(TextElement.FontWeightProperty))
                : IsEmphasisActive(selection, color, bold);
            editor.BeginChange();
            try
            {
                // A word has one restore point. Extending a mark must not record its
                // already highlighted overlap as the original formatting.
                var covered = new List<Mark>();
                var outside = new List<Mark>();
                foreach (var mark in marks)
                {
                    if (mark.Range.IsEmpty) continue;
                    if (mark.Range.End.CompareTo(selection.Start) <= 0 || mark.Range.Start.CompareTo(selection.End) >= 0)
                    {
                        outside.Add(mark);
                        continue;
                    }
                    foreach (var part in mark.ActiveParts())
                    {
                        var start = part.Start.CompareTo(selection.Start) < 0 ? selection.Start : part.Start;
                        var end = part.End.CompareTo(selection.End) > 0 ? selection.End : part.End;
                        if (start.CompareTo(end) >= 0) outside.Add(mark.Slice(part.Start, part.End));
                        else
                        {
                            if (part.Start.CompareTo(start) < 0) outside.Add(mark.Slice(part.Start, start));
                            if (part.End.CompareTo(end) > 0) outside.Add(mark.Slice(end, part.End));
                            if (mark.Color == color && mark.Weight.HasValue == bold) covered.Add(mark.Slice(start, end));
                        }
                    }
                }
                if (!active)
                {
                    // Leave inactive ranges attached on removal so Undo can reactivate them.
                    marks.Clear();
                    marks.AddRange(outside);
                    var cursor = selection.Start;
                    covered.Sort((a, b) => a.Range.Start.CompareTo(b.Range.Start));
                    foreach (var mark in covered)
                    {
                        Remember(cursor, mark.Range.Start);
                        marks.Add(mark);
                        cursor = mark.Range.End;
                    }
                    Remember(cursor, selection.End);
                    if (bold) selection.ApplyPropertyValue(TextElement.FontWeightProperty, FontWeights.Bold);
                    if (color != "theme") selection.ApplyPropertyValue(TextElement.ForegroundProperty, EmphasisInk(color, theme));
                    return;
                }

                void Remember(TextPointer start, TextPointer end)
                {
                    if (start.CompareTo(end) >= 0) return;
                    foreach (var range in SelectedTextRuns(new TextRange(start, end)))
                    {
                        var ink = range.GetPropertyValue(TextElement.ForegroundProperty) as Brush;
                        marks.Add(new Mark { Range = range, Color = color,
                            Original = SameInk(ink, editor.Foreground) ? null : ink,
                            Weight = bold && range.GetPropertyValue(TextElement.FontWeightProperty) is FontWeight weight ? weight : null });
                    }
                }

                // Older documents have no record of the original ink. Keep any independent bold.
                if (color == "theme") selection.ApplyPropertyValue(TextElement.FontWeightProperty, FontWeights.Normal);
                else ClearForeground(selection, editor.Foreground);
                foreach (var entry in covered)
                {
                    if (color != "theme" && entry.Original != null)
                        entry.Range.ApplyPropertyValue(TextElement.ForegroundProperty,
                            ForTheme(entry.Original, NoteThemeBrushes.IsDark(theme)));
                    if (entry.Weight is FontWeight weight)
                        entry.Range.ApplyPropertyValue(TextElement.FontWeightProperty, weight);
                }
            }
            finally { editor.EndChange(); }
        }

        // RTF can merge adjacent runs and rewrite list structures. Count text only, excluding
        // WPF element boundaries, images and generated list labels. Never store a second copy of the text.
        private sealed class TextOffsets
        {
            private TextPointer cursor;
            private int offset;
            internal TextOffsets(FlowDocument document) => cursor = document.ContentStart;

            internal int Position(TextPointer target)
            {
                while (cursor.CompareTo(target) < 0)
                {
                    var next = cursor.GetNextContextPosition(LogicalDirection.Forward);
                    if (next == null || next.CompareTo(target) > 0) next = target;
                    if (cursor.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text)
                        offset += cursor.GetOffsetToPosition(next);
                    cursor = next;
                }
                return offset;
            }

            internal TextPointer Pointer(int target, bool start)
            {
                while (cursor != null)
                {
                    int count = cursor.GetTextRunLength(LogicalDirection.Forward);
                    if (count > 0 && (target < offset + count || !start && target == offset + count))
                        return cursor.GetPositionAtOffset(target - offset, start ? LogicalDirection.Forward : LogicalDirection.Backward);
                    offset += count;
                    cursor = cursor.GetNextContextPosition(LogicalDirection.Forward);
                }
                return null;
            }
        }

        internal static string SaveStyle(FlowDocument document)
        {
            if (!Styles.TryGetValue(document, out var style) || style.Body == null) return null;
            var data = new StringBuilder(style.Body);
            if (style.Marks.Count == 0) return data.ToString();
            var index = new TextOffsets(document);
            var byPosition = Comparer<TextPointer>.Create((a, b) => a.CompareTo(b));
            var active = style.Marks.SelectMany(mark => mark.ActiveParts(), (mark, range) => (mark, range));
            foreach (var (mark, range) in active.OrderBy(part => part.range.Start, byPosition))
            {
                int start = index.Position(range.Start), end = index.Position(range.End);
                if (end <= start) continue;
                string oldInk = mark.Original is SolidColorBrush brush ? Hex(brush.Color) : "";
                data.AppendFormat(CultureInfo.InvariantCulture, ";{0},{1},{2},{3},{4}",
                    start, end, mark.Color, oldInk, mark.Weight?.ToOpenTypeWeight() ?? 0);
            }
            return data.ToString();
        }

        internal static void LoadStyle(FlowDocument document, string data)
        {
            var parts = data.Split(';');
            SetDocumentInk(document, parts[0]);
            if (parts.Length == 1) return;
            var index = new TextOffsets(document);
            var marks = Styles.GetOrCreateValue(document).Marks;
            int last = 0;
            for (int i = 1; i < parts.Length; i++)
            {
                var fields = parts[i].Split(',');
                if (fields.Length != 5 || !int.TryParse(fields[0], out int start) || !int.TryParse(fields[1], out int end) ||
                    start < last || end <= start || !int.TryParse(fields[4], out int weight) || weight < 0 || weight > 999 ||
                    fields[2] != "theme" && !EmphasisPalette.ContainsKey(fields[2]) && !TryCustomInk(fields[2], out _)) break;
                var left = index.Pointer(start, true);
                var right = index.Pointer(end, false);
                if (left == null || right == null) break;
                last = end;
                TryCustomInk(fields[3], out var old);
                var mark = new Mark { Range = new TextRange(left, right), Color = fields[2], Original = old,
                    Weight = weight == 0 ? null : FontWeight.FromOpenTypeWeight(weight) };
                if (mark.Matches(mark.Range)) marks.Add(mark);
            }
        }
    }
}
