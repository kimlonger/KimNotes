using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using KimNotes.utils;

namespace KimNotes.Windows.Notes
{
    internal enum NoteListStyle { None, Bullet, Number, Comma, Parentheses, Checklist }

    internal static partial class NoteChecklist
    {
        internal static readonly (NoteListStyle Style, string Key, string Label, string Name)[] Options =
        {
            (NoteListStyle.Bullet, "bullet", "圆点", "圆点"),
            (NoteListStyle.Number, "number", "1.", "自动编号"),
            (NoteListStyle.Comma, "comma", "一、", "中文编号"),
            (NoteListStyle.Parentheses, "parentheses", "(1)", "括号编号"),
            (NoteListStyle.Checklist, "checklist", "清单", "勾选清单")
        };

        internal static (NoteListStyle Style, string Key, string Label, string Name) DefaultOption =>
            Option(InitConfig.GetConfigValue(InitConfig.EditorListStyleKey));

        internal static (NoteListStyle Style, string Key, string Label, string Name) Option(string key)
        {
            foreach (var option in Options)
                if (option.Key == key) return option;
            return Options[0];
        }

        private const char Pending = '\u2610';
        private const char Done = '\u2611';
        private const LogicalDirection Ahead = LogicalDirection.Forward;
        private const LogicalDirection Behind = LogicalDirection.Backward;
        private static readonly FontFamily SymbolFont = new FontFamily("Segoe UI Symbol");
        private static readonly FontFamily SpaceFont = new FontFamily("Arial");
        private static readonly double PrefixWidth = Advance(Pending.ToString(), SymbolFont) + Advance(" ", SpaceFont);
        private static readonly ConditionalWeakTable<RichTextBox, ListAdorner> Drawings =
            new ConditionalWeakTable<RichTextBox, ListAdorner>();

        // Standard Unicode prefixes remain visible in plain text, RTF and older clients.
        // Completion changes the marker, while note text keeps its own formatting.
        private sealed class Marker
        {
            internal TextPointer Start;
            internal TextPointer GlyphEnd;
            internal TextPointer End;
            internal bool Checked;
        }

        internal static void Attach(RichTextBox editor)
        {
            if (Drawings.TryGetValue(editor, out _)) return;
            var drawing = new ListAdorner(editor);
            Drawings.Add(editor, drawing);
            editor.Loaded += (sender, args) => drawing.Connect();
            editor.Unloaded += (sender, args) => drawing.Disconnect();
            editor.TextChanged += (sender, args) => drawing.Refresh(args);
            editor.SizeChanged += (sender, args) => drawing.Redraw();
            editor.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((sender, args) => drawing.Redraw()));
            editor.AddHandler(Mouse.QueryCursorEvent, new QueryCursorEventHandler((sender, args) =>
            {
                if (FindMarkerAt(editor, args.GetPosition(editor)) == null) return;
                args.Cursor = Cursors.Hand;
                args.Handled = true;
            }), true);
            if (editor.IsLoaded) drawing.Connect();
        }

        internal static void RefreshAppearance(RichTextBox editor)
        {
            if (Drawings.TryGetValue(editor, out var drawing)) drawing.Refresh();
        }

        internal static bool IsActive(RichTextBox editor) => AllSelected(editor, paragraph => FindMarker(paragraph) != null);

        internal static bool IsNativeActive(RichTextBox editor, bool numbered) =>
            AllSelected(editor, paragraph => NativeListCommand(paragraph) == NativeListCommand(numbered));

        internal static bool SelectionContainsNativeList(RichTextBox editor) => !editor.Selection.IsEmpty &&
            SelectedParagraphs(editor).Any(paragraph => NativeList(paragraph) != null);

        internal static TextPointer ContentStart(Paragraph paragraph) =>
            FindMarker(paragraph)?.End ?? FindNumber(paragraph)?.End ?? paragraph.ContentStart;

        internal static string FirstLineText(FlowDocument document)
        {
            var first = document.Blocks.FirstBlock;
            if (first is List list) first = list.ListItems.FirstListItem?.Blocks.FirstBlock;
            if (!(first is Paragraph paragraph)) return string.Empty;
            var text = new System.Text.StringBuilder();
            for (var p = ContentStart(paragraph); p != null && p.CompareTo(paragraph.ContentEnd) < 0;
                p = p.GetNextContextPosition(Ahead))
            {
                var context = p.GetPointerContext(Ahead);
                if (context == TextPointerContext.Text)
                {
                    text.Append(p.GetTextInRun(Ahead));
                    continue;
                }
                if (context == TextPointerContext.ElementStart && p.GetAdjacentElement(Ahead) is LineBreak)
                    break;
            }
            return text.ToString();
        }

        internal static Thickness BulletIndent(double fontSize) => new Thickness(fontSize * 0.86, 0, 0, 0);

        internal static Thickness ListIndent(double fontSize) => new Thickness(PrefixWidth * fontSize, 0, 0, 0);

        internal static double LineSize(Paragraph line, TextPointer bodyStart = null)
        {
            if (line.Inlines.FirstInline is Run only && only.NextInline == null) return only.FontSize;
            var body = new TextRange(bodyStart ?? line.ContentStart, line.ContentEnd);
            if (body.IsEmpty) return line.FontSize;
            if (body.GetPropertyValue(TextElement.FontSizeProperty) is double uniform) return uniform;

            // For mixed sizes, a few emphasized characters shouldn't resize the whole marker.
            var lengths = new Dictionary<double, int>();
            double size = line.FontSize;
            int longest = 0;
            for (var p = body.Start; p != null && p.CompareTo(body.End) < 0; p = p.GetNextContextPosition(Ahead))
            {
                if (p.GetPointerContext(Ahead) != TextPointerContext.Text || p.Parent is not Run run) continue;
                lengths.TryGetValue(run.FontSize, out int count);
                count += p.GetTextRunLength(Ahead);
                lengths[run.FontSize] = count;
                if (count < longest || count == longest && run.FontSize >= size) continue;
                longest = count;
                size = run.FontSize;
            }
            return size;
        }

        internal static void MatchPrefixSizes(RichTextBox editor)
        {
            foreach (var line in SelectedParagraphs(editor).ToArray())
            {
                var end = FindMarker(line)?.End ?? FindNumber(line)?.End;
                if (end == null) continue;
                // The prefix is stored as text on these rows. Don't count it as part of the body.
                double size = LineSize(line, end);
                var prefix = new TextRange(line.ContentStart, end);
                if (!size.Equals(prefix.GetPropertyValue(TextElement.FontSizeProperty)))
                    prefix.ApplyPropertyValue(TextElement.FontSizeProperty, size);
            }
        }

        private static double Advance(string text, FontFamily font) => new FormattedText(text, CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, new Typeface(font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            1, Brushes.Black, 1).WidthIncludingTrailingWhitespace;

        internal static void NormalizeSelected(RichTextBox editor)
        {
            foreach (var line in SelectedParagraphs(editor).ToArray())
                NormalizeSpacing(line);
        }

        internal static void NormalizeSpacing(Paragraph paragraph)
        {
            var marker = FindMarker(paragraph);
            if (marker == null) return;
            new TextRange(marker.Start, marker.GlyphEnd).ApplyPropertyValue(TextElement.FontFamilyProperty, SymbolFont);
            new TextRange(marker.GlyphEnd, marker.End).ApplyPropertyValue(TextElement.FontFamilyProperty, SpaceFont);
        }

        internal static void Toggle(RichTextBox editor) => ApplyStyle(editor, NoteListStyle.Checklist, true);

        internal static void ToggleNative(RichTextBox editor, bool numbered) =>
            ApplyStyle(editor, numbered ? NoteListStyle.Number : NoteListStyle.Bullet, true);

        private static NoteListStyle StyleOf(Paragraph paragraph)
        {
            if (NativeList(paragraph) != null)
                return NativeListCommand(paragraph) == EditingCommands.ToggleNumbering ? NoteListStyle.Number : NoteListStyle.Bullet;
            if (FindMarker(paragraph) != null) return NoteListStyle.Checklist;
            return FindNumber(paragraph)?.Style ?? NoteListStyle.None;
        }

        internal static NoteListStyle? SelectedStyle(RichTextBox editor)
        {
            NoteListStyle? result = null;
            foreach (var paragraph in SelectedParagraphs(editor))
            {
                var style = StyleOf(paragraph);
                if (result.HasValue && result != style) return null;
                result = style;
            }
            return result ?? NoteListStyle.None;
        }

        internal static void ApplyStyle(RichTextBox editor, NoteListStyle style, bool toggle)
        {
            if (editor.IsReadOnly) return;
            var paragraphs = SelectedParagraphs(editor).ToArray();
            if (paragraphs.Length == 0) return;
            if (paragraphs.All(p => StyleOf(p) == style && NativeList(p)?.MarkerStyle != TextMarkerStyle.None))
            {
                if (!toggle) return;
                style = NoteListStyle.None;
            }
            var command = style is NoteListStyle.Bullet or NoteListStyle.Number
                ? NativeListCommand(style == NoteListStyle.Number) : null;
            if (command != null && !command.CanExecute(null, editor)) return;
            var start = editor.Selection.Start;
            var end = editor.Selection.End;
            bool caretOnly = editor.Selection.IsEmpty;
            var following = paragraphs[paragraphs.Length - 1].NextBlock as Paragraph;

            editor.BeginChange();
            try
            {
                // The native command changes an entire existing list when choosing a different marker.
                // Detach just the selected paragraphs before applying a style to that range.
                RemoveNativeLists(editor, paragraphs);
                int index = NextNumber(paragraphs[0], style);
                foreach (var paragraph in paragraphs)
                {
                    var marker = FindMarker(paragraph);
                    if (marker != null && style == NoteListStyle.Checklist) continue;
                    if (marker != null) new TextRange(marker.Start, marker.End).Text = string.Empty;
                    FindNumber(paragraph)?.Remove();
                    if (style == NoteListStyle.Checklist) AddMarker(paragraph, false);
                    if (IsCustomNumber(style)) AddNumber(paragraph, style, index++);
                }
                if (command != null)
                {
                    editor.Selection.Select(paragraphs[0].ContentStart, paragraphs[paragraphs.Length - 1].ContentEnd);
                    command.Execute(null, editor);
                    if (style == NoteListStyle.Number)
                        JoinAdjacentDecimalLists(NativeList(paragraphs[0]));
                }
                // A differently styled row can be a sub-item. Keep the subsequent
                // parent numbers intact unless we are joining two matching sequences.
                if (IsCustomNumber(style) && FindNumber(following)?.Style == style)
                    RenumberFrom(following);
                var first = ContentStart(paragraphs[0]);
                if (caretOnly && start.CompareTo(first) <= 0)
                {
                    var caret = FindMarker(paragraphs[0]) is Marker m ? CaretAfter(paragraphs[0], m) : first;
                    editor.Selection.Select(caret, caret);
                }
                else editor.Selection.Select(start, end);
            }
            finally { editor.EndChange(); }
        }

        internal static bool TryToggleAt(RichTextBox editor, Point position)
        {
            var marker = FindMarkerAt(editor, position);
            if (marker == null) return false;
            ToggleMarker(editor, marker);
            return true;
        }

        private static Marker FindMarkerAt(RichTextBox editor, Point position)
        {
            if (editor.IsReadOnly || editor.GetPositionFromPoint(position, true)?.Paragraph is not Paragraph paragraph) return null;
            var marker = FindMarker(paragraph);
            if (marker == null) return null;
            var bounds = BoundsOf(marker.Start, marker.GlyphEnd);
            if (bounds.IsEmpty) return null;
            bounds.Inflate(1, 0);
            return bounds.Contains(position) ? marker : null;
        }

        internal static bool TryToggleAtCaret(RichTextBox editor)
        {
            if (editor.IsReadOnly || !editor.Selection.IsEmpty) return false;
            var marker = FindMarker(editor.CaretPosition.Paragraph);
            if (marker == null || editor.CaretPosition.CompareTo(marker.End) >= 0) return false;
            ToggleMarker(editor, marker);
            return true;
        }

        internal static bool TryBackspace(RichTextBox editor)
        {
            if (editor.IsReadOnly || !editor.Selection.IsEmpty) return false;
            var caret = editor.CaretPosition;
            var number = FindNumber(caret.Paragraph);
            if (number != null && caret.CompareTo(number.Start) > 0 &&
                (caret.CompareTo(number.End) <= 0 || string.IsNullOrEmpty(new TextRange(number.End, caret).Text)))
            {
                editor.BeginChange();
                try
                {
                    number.Remove();
                    RenumberFrom(caret.Paragraph?.NextBlock as Paragraph, number.Index);
                }
                finally { editor.EndChange(); }
                return true;
            }
            var marker = FindMarker(caret.Paragraph);
            if (marker == null || caret.CompareTo(marker.Start) <= 0 ||
                caret.CompareTo(marker.End) > 0 && !string.IsNullOrEmpty(new TextRange(marker.End, caret).Text))
                return false;
            new TextRange(marker.Start, marker.End).Text = string.Empty;
            return true;
        }

        internal static bool TryEnter(RichTextBox editor, bool keepFormat)
        {
            if (editor.IsReadOnly) return false;
            var selection = editor.Selection;
            var paragraph = selection.Start.GetInsertionPosition(Ahead)?.Paragraph;
            if (paragraph == null) return false;
            var native = NativeList(paragraph);
            bool spansLines = !selection.IsEmpty && selection.End.GetInsertionPosition(Behind)?.Paragraph != paragraph;
            if (keepFormat && (native != null || spansLines)) return false;
            var marker = FindMarker(paragraph);
            var number = marker == null ? FindNumber(paragraph) : null;
            var end = native != null ? paragraph.ContentStart.GetInsertionPosition(Ahead) : marker?.End ?? number?.End;
            // WPF normally handles body text. Replacing a selection through the end of
            // a formatted line also needs a fresh typing style on the empty line.
            if (end == null && (keepFormat || selection.IsEmpty ||
                selection.End.GetNextInsertionPosition(Ahead)?.Paragraph == selection.End.Paragraph)) return false;

            editor.BeginChange();
            try
            {
                if (spansLines || end == null)
                {
                    // Replace the full selection, including any selected markers. The original
                    // paragraph can be detached by WPF when two list items are joined.
                    selection.Text = string.Empty;
                    SelectPlainLine(editor, selection.Start.InsertParagraphBreak().Paragraph);
                    return true;
                }

                var split = selection.Start.CompareTo(end) >= 0 ? selection.Start : end;
                bool atStart = new TextRange(end, split).IsEmpty;
                if (selection.End.CompareTo(split) > 0)
                    new TextRange(split, selection.End).Text = string.Empty;

                var rest = new TextRange(end, paragraph.ContentEnd);
                if (rest.IsEmpty || string.IsNullOrWhiteSpace(rest.Text) && !ContainsEmbeddedElement(end, paragraph.ContentEnd))
                {
                    if (native == null) new TextRange(marker?.Start ?? number.Start, end).Text = string.Empty;
                    if (number != null) RenumberFrom(paragraph.NextBlock as Paragraph, number.Index);
                    SelectPlainLine(editor, paragraph);
                    return true;
                }

                var next = split.InsertParagraphBreak().Paragraph;
                if (native != null)
                {
                    var target = atStart ? paragraph : next;
                    ResetEmptyLine(editor, target);
                    return true;
                }
                if (!keepFormat && new TextRange(next.ContentStart, next.ContentEnd).IsEmpty)
                    next.Inlines.Clear();
                if (number != null)
                {
                    var insert = AddNumber(next, number.Style, number.Index + 1);
                    RenumberFrom(next.NextBlock as Paragraph);
                    selection.Select(insert, insert);
                    return true;
                }
                bool followsBody = marker?.Checked == true && atStart;
                if (followsBody) SetMarker(marker, false);
                var newMarker = AddMarker(next, followsBody);
                var after = CaretAfter(next, newMarker);
                selection.Select(after, after);
                return true;
            }
            finally
            {
                editor.EndChange();
            }
        }

        private static void ResetEmptyLine(RichTextBox editor, Paragraph line)
        {
            if (new TextRange(line.ContentStart, line.ContentEnd).IsEmpty) line.Inlines.Clear();
            var start = line.ContentStart.GetInsertionPosition(Ahead);
            editor.Selection.Select(start, start);
        }

        private static void SelectPlainLine(RichTextBox editor, Paragraph plain)
        {
            if (plain.Parent is ListItem item && item.Parent is List list)
            {
                var previous = item.PreviousListItem;
                var following = item.NextListItem;
                RemoveNativeLists(editor, new[] { plain });
                // WPF restarts the remaining numbers at 1 when splitting a list.
                if (list.MarkerStyle == TextMarkerStyle.Decimal && following?.Parent is List tail)
                    tail.StartIndex = previous?.Parent is List head
                        ? (int)Math.Min(int.MaxValue, (long)head.StartIndex + head.ListItems.Count)
                        : list.StartIndex;
            }
            // WPF copies the last run's style even when the new paragraph has no text.
            if (new TextRange(plain.ContentStart, plain.ContentEnd).IsEmpty) plain.Inlines.Clear();
            var start = plain.ContentStart.GetInsertionPosition(Ahead);
            editor.Selection.Select(start, start);
        }

        private static bool ContainsEmbeddedElement(TextPointer start, TextPointer end)
        {
            for (var p = start; p != null && p.CompareTo(end) < 0; p = p.GetNextContextPosition(Ahead))
                if (p.GetPointerContext(Ahead) == TextPointerContext.EmbeddedElement) return true;
            return false;
        }

        private static void ToggleMarker(RichTextBox editor, Marker marker)
        {
            editor.BeginChange();
            try { SetMarker(marker, !marker.Checked); }
            finally { editor.EndChange(); }
        }

        private static void SetMarker(Marker marker, bool isChecked)
        {
            var range = new TextRange(marker.Start, marker.GlyphEnd);
            range.Text = (isChecked ? Done : Pending).ToString();
            range.ApplyPropertyValue(TextElement.FontFamilyProperty, SymbolFont);
        }

        private static Marker AddMarker(Paragraph paragraph, bool isChecked)
        {
            var glyph = new Run((isChecked ? Done : Pending).ToString()) { FontFamily = SymbolFont };
            // Keep a standard space in text and RTF while matching the native list text column.
            var space = new Run(" ") { FontFamily = SpaceFont };
            double size = LineSize(paragraph);
            if (size != paragraph.FontSize) glyph.FontSize = space.FontSize = size;
            var first = paragraph.Inlines.FirstInline;
            if (first == null)
            {
                paragraph.Inlines.Add(glyph);
                paragraph.Inlines.Add(space);
                // Keep newly typed text in the editor's body font instead of the space run.
                paragraph.Inlines.Add(new Run(string.Empty));
            }
            else
            {
                paragraph.Inlines.InsertBefore(first, glyph);
                paragraph.Inlines.InsertBefore(first, space);
            }
            return FindMarker(paragraph);
        }

        private static TextPointer CaretAfter(Paragraph paragraph, Marker marker)
        {
            if (paragraph.Inlines.FirstInline is Run glyph &&
                glyph.NextInline is Run space &&
                space.NextInline is Run empty &&
                empty.Text.Length == 0 &&
                !empty.GetLocalValueEnumerator().MoveNext())
                return empty.ContentStart.GetPositionAtOffset(0, Ahead);
            return marker.End;
        }

        private static Marker FindMarker(Paragraph paragraph)
        {
            if (paragraph == null || NativeList(paragraph) != null) return null;
            var start = paragraph.ContentStart.GetInsertionPosition(Ahead);
            if (start == null || start.Paragraph != paragraph || start.CompareTo(paragraph.ContentEnd) >= 0) return null;
            var glyphEnd = start.GetNextInsertionPosition(Ahead);
            if (glyphEnd == null || glyphEnd.CompareTo(paragraph.ContentEnd) > 0) return null;
            string glyph = new TextRange(start, glyphEnd).Text;
            if (glyph.Length != 1 || glyph[0] != Pending && glyph[0] != Done) return null;
            var end = glyphEnd.GetNextInsertionPosition(Ahead);
            if (end == null || end.CompareTo(paragraph.ContentEnd) > 0 || new TextRange(glyphEnd, end).Text != " ") return null;
            return new Marker { Start = start, GlyphEnd = glyphEnd, End = end, Checked = glyph[0] == Done };
        }

        private static IEnumerable<Paragraph> SelectedParagraphs(RichTextBox editor)
        {
            var start = editor.Selection.Start.GetInsertionPosition(Ahead)?.Paragraph;
            if (start == null) yield break;
            yield return start;
            if (editor.Selection.IsEmpty) yield break;

            var end = editor.Selection.End;
            for (var p = start.ElementEnd; p != null && p.CompareTo(end) < 0; p = p.GetNextContextPosition(Ahead))
            {
                if (p.GetPointerContext(Ahead) == TextPointerContext.ElementStart &&
                    p.GetAdjacentElement(Ahead) is Paragraph next &&
                    next.ContentStart.GetInsertionPosition(Ahead).CompareTo(end) < 0)
                    yield return next;
            }
        }

        private static bool AllSelected(RichTextBox editor, Func<Paragraph, bool> matches)
        {
            bool found = false;
            foreach (var paragraph in SelectedParagraphs(editor))
            {
                if (!matches(paragraph)) return false;
                found = true;
            }
            return found;
        }

        private static void JoinAdjacentDecimalLists(List list)
        {
            if (list == null || list.MarkerStyle != TextMarkerStyle.Decimal) return;
            bool CanMerge(List a, List b) =>
                a.ReadLocalValue(Block.PaddingProperty) == DependencyProperty.UnsetValue &&
                b.ReadLocalValue(Block.PaddingProperty) == DependencyProperty.UnsetValue &&
                a.ReadLocalValue(Block.MarginProperty) == DependencyProperty.UnsetValue &&
                b.ReadLocalValue(Block.MarginProperty) == DependencyProperty.UnsetValue;

            if (list.PreviousBlock is List previous && previous.MarkerStyle == TextMarkerStyle.Decimal)
            {
                if (CanMerge(previous, list))
                {
                    foreach (var item in list.ListItems.ToArray())
                    {
                        list.ListItems.Remove(item);
                        previous.ListItems.Add(item);
                    }
                    list.SiblingBlocks.Remove(list);
                    list = previous;
                }
                else
                {
                    list.StartIndex = (int)Math.Min(int.MaxValue, (long)previous.StartIndex + previous.ListItems.Count);
                }
            }
            if (list.NextBlock is List next && next.MarkerStyle == TextMarkerStyle.Decimal)
            {
                if (CanMerge(list, next))
                {
                    foreach (var item in next.ListItems.ToArray())
                    {
                        next.ListItems.Remove(item);
                        list.ListItems.Add(item);
                    }
                    next.SiblingBlocks.Remove(next);
                }
                else
                {
                    next.StartIndex = (int)Math.Min(int.MaxValue, (long)list.StartIndex + list.ListItems.Count);
                }
            }
        }

        private static List NativeList(Paragraph paragraph) => (paragraph?.Parent as ListItem)?.Parent as List;

        private static RoutedCommand NativeListCommand(bool numbered) =>
            numbered ? EditingCommands.ToggleNumbering : EditingCommands.ToggleBullets;

        private static RoutedCommand NativeListCommand(Paragraph paragraph)
        {
            var style = NativeList(paragraph)?.MarkerStyle ?? TextMarkerStyle.None;
            if (style >= TextMarkerStyle.LowerRoman && style <= TextMarkerStyle.Decimal) return NativeListCommand(true);
            return style >= TextMarkerStyle.Disc && style <= TextMarkerStyle.Box ? NativeListCommand(false) : null;
        }

        private static void RemoveNativeLists(RichTextBox editor, Paragraph[] paragraphs)
        {
            foreach (var paragraph in paragraphs)
            {
                var list = NativeList(paragraph);
                if (list == null) continue;
                editor.Selection.Select(paragraph.ContentStart, paragraph.ContentEnd);
                var command = NativeListCommand(paragraph) ?? EditingCommands.ToggleBullets;
                if (!command.CanExecute(null, editor)) continue;
                if (list.MarkerStyle != TextMarkerStyle.None)
                {
                    command.Execute(null, editor);
                    continue;
                }

                var tail = ((ListItem)paragraph.Parent).NextListItem;
                list.MarkerStyle = TextMarkerStyle.Disc;
                try { command.Execute(null, editor); }
                finally
                {
                    list.MarkerStyle = TextMarkerStyle.None;
                    if (tail?.Parent is List remainder) remainder.MarkerStyle = TextMarkerStyle.None;
                }
            }
        }

        private static Rect BoundsOf(TextPointer start, TextPointer end)
        {
            if (!start.HasValidLayout || !end.HasValidLayout) return Rect.Empty;
            var left = start.GetCharacterRect(Ahead);
            var right = end.GetCharacterRect(Behind);
            if (left.IsEmpty || right.IsEmpty) return Rect.Empty;
            // Chinese fallback glyphs and the marker can have different ascent on one visual line.
            double top = Math.Max(left.Top, right.Top);
            double height = Math.Min(left.Bottom, right.Bottom) - top;
            if (height < Math.Min(left.Height, right.Height) / 2) return Rect.Empty;
            return new Rect(Math.Min(left.X, right.X), top, Math.Abs(right.X - left.X), height);
        }

        private sealed class ListAdorner : Adorner
        {
            private readonly RichTextBox editor;
            private AdornerLayer layer;
            private bool pending;

            internal ListAdorner(RichTextBox editor) : base(editor)
            {
                this.editor = editor;
                IsHitTestVisible = false;
            }

            internal void Connect()
            {
                if (layer != null) return;
                layer = AdornerLayer.GetAdornerLayer(editor);
                layer?.Add(this);
                Refresh();
            }

            internal void Refresh(TextChangedEventArgs change = null)
            {
                if (layer == null) return;
                NoteListLayout.RefreshRows(editor, change);
                Redraw();
            }

            internal void Redraw()
            {
                // Hit-testing the first and last rows is reliable only after the document is laid out.
                if (pending || layer == null) return;
                pending = true;
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
                {
                    pending = false;
                    InvalidateVisual();
                }));
            }

            internal void Disconnect()
            {
                layer?.Remove(this);
                layer = null;
            }

            protected override void OnRender(DrawingContext context)
            {
                if (editor.ActualWidth <= 0 || editor.ActualHeight <= 0) return;
                var first = editor.GetPositionFromPoint(new Point(1, 1), true)?.Paragraph;
                var last = editor.GetPositionFromPoint(new Point(editor.ActualWidth - 1, editor.ActualHeight - 1), true)?.Paragraph;
                if (first == null || last == null) return;

                var accent = editor.TryFindResource("NoteIconHoverBrush") as Brush ?? editor.Foreground;
                double dpi = VisualTreeHelper.GetDpi(editor).PixelsPerDip;
                context.PushClip(new RectangleGeometry(new Rect(editor.RenderSize)));
                for (var paragraph = first; paragraph != null && paragraph.ElementStart.CompareTo(last.ElementEnd) < 0;
                    paragraph = NextParagraph(paragraph))
                {
                    if (paragraph.Parent is ListItem item && item.Blocks.FirstBlock == paragraph &&
                        item.Parent is List list && NoteListLayout.GetRowMarkers(list) &&
                        NoteListLayout.GetMarker(item) is NoteListLayout.RowMarker row)
                    {
                        var line = paragraph.ContentStart.GetInsertionPosition(Ahead)?.GetCharacterRect(Ahead) ?? Rect.Empty;
                        if (!line.IsEmpty && line.Bottom >= 0 && line.Top <= editor.ActualHeight)
                        {
                            var markerInk = item.Foreground;
                            if (markerInk is SolidColorBrush solid && solid.Color == Colors.Black &&
                                editor.Resources["NoteBlackInk"] is TextEffectCollection effects &&
                                effects.Count > 0 && effects[0].Foreground != null)
                                markerInk = effects[0].Foreground;
                            row.Draw(context, line, markerInk, dpi);
                        }
                        continue;
                    }
                    var marker = FindMarker(paragraph);
                    if (marker?.Checked != true) continue;
                    var square = BoundsOf(marker.Start, marker.GlyphEnd);
                    if (square.IsEmpty) continue;
                    square.Inflate(-square.Width * .17, -square.Height * .19);
                    context.PushOpacity(.17);
                    context.DrawRoundedRectangle(accent, null, square, 2, 2);
                    context.Pop();
                }
                context.Pop();
            }

            private static Paragraph NextParagraph(Paragraph paragraph)
            {
                for (var p = paragraph.ElementEnd; p != null; p = p.GetNextContextPosition(Ahead))
                    if (p.GetPointerContext(Ahead) == TextPointerContext.ElementStart &&
                        p.GetAdjacentElement(Ahead) is Paragraph next)
                        return next;
                return null;
            }

        }
    }
}
