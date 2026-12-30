using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using KimNotes.utils;
using KimNotes.Windows.Presentation;

namespace KimNotes.Windows.Notes
{
    internal static partial class NoteFormatting
    {
        internal const int SmallBodyFontSize = 12;
        internal const int LargeBodyFontSize = 18;
        internal static readonly int[] BodyFontSizes = { SmallBodyFontSize, InitConfig.DefaultEditorFontSize, LargeBodyFontSize };
        internal const string BodyLatinFontName = "Calibri";
        internal static readonly FontFamily BodyFontFamily = new FontFamily(BodyLatinFontName + ", Microsoft YaHei UI");
        internal const int MinimumBodySize = 10;
        internal const int MaximumBodySize = 36;
        internal const string CustomSizePrefix = "custom:";

        internal static bool BoldMark => BoldMarkFor(NoteTheme.Current());

        internal static bool BoldMarkFor(NoteTheme theme) =>
            !bool.TryParse(InitConfig.GetConfigValue(InitConfig.EditorEmphasisBoldKey), out bool bold) || bold ||
            NeedsBoldFor(InitConfig.GetConfigValue(InitConfig.EditorFontColorKey), InitConfig.GetConfigValue(InitConfig.EditorEmphasisColorKey), theme);

        internal static bool NeedsBold(string body, string mark) => NeedsBoldFor(body, mark, NoteTheme.Current());

        internal static bool NeedsBoldFor(string body, string mark, NoteTheme theme)
        {
            if (mark == "theme" || body == mark) return true;
            bool dark = NoteThemeBrushes.IsDark(theme);
            bool bodyHex = body?.StartsWith("#", StringComparison.Ordinal) == true;
            bool markHex = mark?.StartsWith("#", StringComparison.Ordinal) == true;
            if (!bodyHex && !markHex && !(dark && (body == "black" || mark == "black"))) return false;
            return SameInk(RenderedInk(BodyInk(body, theme), theme), RenderedInk(EmphasisInk(mark, theme), theme));
        }

        private static Brush RenderedInk(Brush ink, NoteTheme theme) =>
            NoteThemeBrushes.IsDark(theme) && ink is SolidColorBrush solid && solid.Color == Colors.Black
                ? NoteThemeBrushes.Text(theme) : ink;

        internal static bool TryBodySize(string text, out int size) =>
            int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out size) &&
            size >= MinimumBodySize && size <= MaximumBodySize;

        internal static IEnumerable<string> BodyInkKeys => EmphasisPalette.Keys.Concat(new[] { "gray" });

        internal static Brush BodyInk(string color, NoteTheme theme)
        {
            if (TryCustomInk(color, out var custom)) return custom;
            // Existing profiles may still have a color no longer offered as a swatch.
            if (color == "gray") return Ink(NoteThemeBrushes.IsDark(theme) ? 0xC3C8D0 : 0x585B60);
            if (color == "orange") return Ink(NoteThemeBrushes.IsDark(theme) ? 0xEBD0A9 : 0x784715);
            if (color != null && EmphasisPalette.ContainsKey(color)) return EmphasisInk(color, theme);
            return NoteThemeBrushes.Text(theme);
        }

        internal static double BodyLineHeight(double fontSize) => Math.Max(14, Math.Round(fontSize * 1.5));

        // Only override the rendered glyphs. Black remains black in the document, clipboard and RTF.
        internal static void ApplyRunTheme(RichTextBox editor, NoteTheme theme)
        {
            var style = new Style(typeof(Run));
            style.Setters.Add(new Setter(TextElement.TextEffectsProperty, new DynamicResourceExtension("NoteInkPreview")));
            if (NoteThemeBrushes.IsDark(theme))
            {
                editor.Resources["NoteBlackInk"] = new TextEffectCollection
                {
                    new TextEffect(null, NoteThemeBrushes.Text(theme), null, 0, int.MaxValue)
                };
                style.Triggers.Add(new DataTrigger
                {
                    Binding = new Binding("Foreground.Color") { RelativeSource = RelativeSource.Self },
                    Value = Colors.Black,
                    Setters = { new Setter(TextElement.TextEffectsProperty, new DynamicResourceExtension("NoteBlackInk")) }
                });
            }
            else editor.Resources.Remove("NoteBlackInk");
            editor.Resources[typeof(Run)] = style;
        }

        internal static void SetInkPreview(RichTextBox editor, TextEffect effect)
        {
            if (effect == null) editor.Resources.Remove("NoteInkPreview");
            else editor.Resources["NoteInkPreview"] = new TextEffectCollection { effect };
            // WPF freezes applied effects. Retain the dark-mode base layer under the preview.
            if (editor.Resources["NoteBlackInk"] is TextEffectCollection dark)
                editor.Resources["NoteBlackInk"] = effect == null
                    ? new TextEffectCollection { dark[0] }
                    : new TextEffectCollection { dark[0], effect };
        }

        internal static int BodyFontSize(string value)
        {
            if (value?.StartsWith(CustomSizePrefix, System.StringComparison.Ordinal) == true)
                return TryBodySize(value.Substring(CustomSizePrefix.Length), out int custom) ? custom : InitConfig.DefaultEditorFontSize;
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int size)) return InitConfig.DefaultEditorFontSize;
            if (BodyFontSizes.Contains(size)) return size;
            // Legacy 16 maps to medium; the former 20 and 24 presets map to large.
            return size == 20 || size == 24 ? LargeBodyFontSize : InitConfig.DefaultEditorFontSize;
        }

        private static readonly Dictionary<string, MarkInk> EmphasisPalette = new Dictionary<string, MarkInk>
            {
                ["red"] = new MarkInk(0xBC1233, 0xFFAAB1, 0xB3263F, 0xFF9FB0),
                ["orange"] = new MarkInk(0xA64000, 0xFFBC73, 0xB35A10, 0xFDC58A),
                ["yellow"] = new MarkInk(0x8A5C00, 0xFFDA66, 0x996700, 0x795800),
                ["green"] = new MarkInk(0x006E3A, 0x84EAB0, 0x23714F, 0x93DFBF),
                ["blue"] = new MarkInk(0x054FC2, 0x99CFFF, 0x2459A6, 0x9FCFFF),
                ["purple"] = new MarkInk(0x7832AD, 0xDAB9FF, 0x7240A0, 0xDCB8FA),
                ["black"] = new MarkInk(0x000000, 0x000000)
            };

        internal static IEnumerable<string> EmphasisInkKeys => EmphasisPalette.Keys;
        internal static readonly (string Key, string Name)[] InkChoices =
        {
            ("theme", "跟随主题"), ("red", "红色"), ("yellow", "金黄"), ("green", "绿色"),
            ("blue", "蓝色"), ("purple", "紫色"), ("black", "黑色")
        };

        // Older RTF files identify a marked run by its stored RGB.
        private sealed class MarkInk
        {
            internal readonly SolidColorBrush Light;
            internal readonly SolidColorBrush Dark;
            private readonly SolidColorBrush[] legacy;

            internal MarkInk(int light, int dark, params int[] legacyColors)
            {
                Light = Ink(light);
                Dark = Ink(dark);
                legacy = legacyColors.Select(Ink).ToArray();
            }

            internal bool Matches(Brush ink) => SameInk(ink, Light) || SameInk(ink, Dark) ||
                legacy.Any(old => SameInk(ink, old));
        }

        internal static Brush EmphasisInk(string color, NoteTheme theme)
        {
            if (TryCustomInk(color, out var custom)) return custom;
            if (color == "theme") return NoteThemeBrushes.Text(theme);
            var pair = PaletteEntry(color);
            return NoteThemeBrushes.IsDark(theme) ? pair.Dark : pair.Light;
        }

        internal static void ApplyEmphasisTheme(FlowDocument document, NoteTheme theme)
        {
            bool dark = NoteThemeBrushes.IsDark(theme);
            for (var cursor = document.ContentStart; cursor != null; cursor = cursor.GetNextContextPosition(LogicalDirection.Forward))
            {
                if (cursor.GetPointerContext(LogicalDirection.Forward) != TextPointerContext.ElementStart ||
                    !(cursor.GetAdjacentElement(LogicalDirection.Forward) is TextElement element) ||
                    !(element.ReadLocalValue(TextElement.ForegroundProperty) is SolidColorBrush ink)) continue;
                var themed = ForTheme(ink, dark);
                if (!SameInk(ink, themed)) element.Foreground = themed;
            }
        }

        internal static TextRange EmphasisTarget(RichTextBox editor)
        {
            if (!editor.Selection.IsEmpty) return editor.Selection;

            var caret = editor.CaretPosition;
            if (caret.Paragraph is not Paragraph paragraph) return null;

            var start = LineBoundary(caret, NoteChecklist.ContentStart(paragraph), LogicalDirection.Backward);
            var end = LineBoundary(caret, paragraph.ContentEnd, LogicalDirection.Forward);
            if (start.CompareTo(end) >= 0) return null;

            var line = new TextRange(start, end);
            return string.IsNullOrWhiteSpace(line.Text) ? null : line;
        }

        private static TextPointer LineBoundary(TextPointer caret, TextPointer limit, LogicalDirection direction)
        {
            int step = direction == LogicalDirection.Forward ? 1 : -1;
            for (var position = caret; position != null && position.CompareTo(limit) * step < 0;
                position = position.GetNextContextPosition(direction))
            {
                if (position.GetAdjacentElement(direction) is LineBreak or InlineUIContainer) return position;
            }
            return limit;
        }

        internal static bool IsEmphasisActive(TextRange range, string color, bool bold)
        {
            var present = range.GetPropertyValue(TextElement.ForegroundProperty) as Brush;
            return (TryCustomInk(color, out var custom) ? SameInk(present, custom) : PaletteEntry(color).Matches(present)) &&
                (!bold || FontWeights.Bold.Equals(range.GetPropertyValue(TextElement.FontWeightProperty)));
        }

        internal static int? SelectedSize(TextRange target) =>
            target.GetPropertyValue(TextElement.FontSizeProperty) is double size
                ? (int)Math.Round(size) : (int?)null;

        internal static string SelectedColor(TextRange target, RichTextBox editor)
        {
            if (target.GetPropertyValue(TextElement.ForegroundProperty) is not Brush ink) return null;
            if (SameInk(ink, editor.Foreground)) return "theme";
            return InkChoices.FirstOrDefault(entry => entry.Key != "theme" && EmphasisPalette[entry.Key].Matches(ink)).Key ??
                (ink is SolidColorBrush solid ? Hex(solid.Color) : null);
        }

        internal static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

        internal static bool TryCustomInk(string value, out SolidColorBrush ink)
        {
            ink = null;
            if (value?.Length != 7 || value[0] != '#' || !int.TryParse(value.Substring(1),
                NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int rgb)) return false;
            ink = Ink(rgb);
            return true;
        }

        // Change only the requested attribute. A range may contain other formatting and images.
        internal static TextPointer FormatText(RichTextBox editor, NoteTheme theme, string action, string value)
        {
            if (editor.IsReadOnly) return null;
            TrackMarkUndo(editor);
            var target = editor.Selection;
            editor.BeginChange();
            try
            {
                if (target.IsEmpty) return FormatInsertion(editor, theme, action, value);
                switch (action)
                {
                    case "step":
                        // Snapshot before applying anything. Adjacent runs can merge at the next size.
                        var runs = SelectedTextRuns(target).Select(range => (Range: range, Size: SelectedSize(range))).ToArray();
                        foreach (var run in runs)
                            if (run.Size is int original)
                            {
                                double next = StepSize(original, value);
                                if (next != original) run.Range.ApplyPropertyValue(TextElement.FontSizeProperty, next);
                            }
                        break;
                    case "size":
                        if (TryBodySize(value, out int size))
                            target.ApplyPropertyValue(TextElement.FontSizeProperty, (double)size);
                        break;
                    case "color":
                        if (TryCustomInk(value, out var custom))
                            target.ApplyPropertyValue(TextElement.ForegroundProperty, custom);
                        else if (value == "theme")
                            ClearForeground(target, editor.Foreground);
                        else if (value != null && EmphasisPalette.ContainsKey(value))
                            target.ApplyPropertyValue(TextElement.ForegroundProperty, EmphasisInk(value, theme));
                        break;
                    case "bold":
                        var weight = target.GetPropertyValue(TextElement.FontWeightProperty);
                        target.ApplyPropertyValue(TextElement.FontWeightProperty,
                            FontWeights.Bold.Equals(weight) ? FontWeights.Normal : FontWeights.Bold);
                        break;
                    case "clear":
                        foreach (var paragraph in IntersectedParagraphs(target))
                            SinkParagraphForeground(paragraph);
                        PrepareClearMarks(editor.Document, target);
                        target.ClearAllProperties();
                        break;
                    default:
                        return null;
                }
                if (action == "clear") NoteChecklist.NormalizeSelected(editor);
                if (action is "size" or "step" or "clear")
                    NoteChecklist.MatchPrefixSizes(editor);
                return null;
            }
            finally
            {
                editor.EndChange();
                if (action == "clear") DiscardPendingClearMarks(editor.Document);
            }
        }

        private static int StepSize(int size, string delta) =>
            Math.Max(MinimumBodySize, Math.Min(MaximumBodySize, size + (delta == "-1" ? -1 : 1)));

        private static TextPointer FormatInsertion(RichTextBox editor, NoteTheme theme, string action, string value)
        {
            // Applying a property to an empty WPF selection can format the entire word under the caret.
            // Give the IME a concrete insertion run instead, with no placeholder in the saved text.
            var selection = editor.Selection;
            double size = selection.GetPropertyValue(TextElement.FontSizeProperty) is double points ? points : editor.FontSize;
            Brush ink = selection.GetPropertyValue(TextElement.ForegroundProperty) as Brush ?? editor.Foreground;
            var weight = selection.GetPropertyValue(TextElement.FontWeightProperty) is FontWeight currentWeight
                ? currentWeight : editor.FontWeight;
            var decorations = Decorations(selection);
            switch (action)
            {
                case "step": size = StepSize((int)Math.Round(size), value); break;
                case "size" when TryBodySize(value, out int requested): size = requested; break;
                case "color": ink = value == "theme" ? editor.Foreground : EmphasisInk(value, theme); break;
                case "bold": weight = weight == FontWeights.Bold ? FontWeights.Normal : FontWeights.Bold; break;
                case "clear":
                    size = editor.FontSize;
                    ink = editor.Foreground;
                    weight = editor.FontWeight;
                    decorations = null;
                    break;
                default: return null;
            }
            var caret = editor.CaretPosition.GetPositionAtOffset(0, LogicalDirection.Forward);
            var run = caret.Parent is Run current && current.Text.Length == 0 ? current : new Run("", caret);
            bool resetColor = action == "clear" || action == "color" && value == "theme";
            if (resetColor) BreakOutOfConflictingSpans(run, action == "clear");
            if (resetColor) run.ClearValue(TextElement.ForegroundProperty);
            if (action == "clear")
            {
                run.ClearValue(TextElement.FontSizeProperty);
                run.ClearValue(TextElement.FontWeightProperty);
                run.ClearValue(Inline.TextDecorationsProperty);
            }
            if (run.FontSize != size) run.FontSize = size;
            if (!SameInk(run.Foreground, ink)) run.Foreground = ink;
            if (run.FontWeight != weight) run.FontWeight = weight;
            if (run.TextDecorations != decorations) run.TextDecorations = decorations;
            var insert = run.ContentStart.GetPositionAtOffset(0, LogicalDirection.Forward);
            selection.Select(insert, insert);
            return insert;
        }

        private static void BreakOutOfConflictingSpans(Run run, bool clearingAll)
        {
            var spans = new List<Span>();
            bool conflicts = false;
            for (var parent = run.Parent as Inline; parent != null; parent = parent.Parent as Inline)
            {
                if (parent is Hyperlink) return;
                if (!(parent is Span span)) return;
                spans.Add(span);
                if (span.ReadLocalValue(TextElement.ForegroundProperty) != DependencyProperty.UnsetValue ||
                    clearingAll && (span.ReadLocalValue(TextElement.FontSizeProperty) != DependencyProperty.UnsetValue ||
                                    span.ReadLocalValue(TextElement.FontWeightProperty) != DependencyProperty.UnsetValue ||
                                    span.ReadLocalValue(Inline.TextDecorationsProperty) != DependencyProperty.UnsetValue))
                    conflicts = true;
            }
            if (!conflicts) return;

            foreach (var span in spans)
            {
                var container = span.SiblingInlines;
                if (container == null) return;
                var after = new List<Inline>();
                for (var sibling = run.NextInline; sibling != null; sibling = sibling.NextInline)
                    after.Add(sibling);
                Span right = null;
                if (after.Count > 0)
                {
                    right = new Span();
                    var values = span.GetLocalValueEnumerator();
                    while (values.MoveNext())
                    {
                        var entry = values.Current;
                        if (!entry.Property.ReadOnly) right.SetValue(entry.Property, entry.Value);
                    }
                    foreach (var sibling in after)
                    {
                        span.Inlines.Remove(sibling);
                        right.Inlines.Add(sibling);
                    }
                }
                span.Inlines.Remove(run);
                container.InsertAfter(span, run);
                if (right != null) container.InsertAfter(run, right);
                if (span.Inlines.Count == 0) container.Remove(span);
            }
        }

        // In the middle of a word, WPF may discard the empty insertion run and use the
        // following word's style. Let WPF handle input and only correct the committed text.
        internal sealed class TypingStyle
        {
            private readonly double size;
            private readonly Brush ink;
            private readonly FontWeight weight;
            private TextPointer start;
            private string pending;

            internal TypingStyle(Run run)
            {
                size = run.FontSize;
                ink = run.Foreground;
                weight = run.FontWeight;
            }

            internal void PrepareInput(TextPointer caret, string text)
            {
                start = caret.GetPositionAtOffset(0, LogicalDirection.Backward);
                pending = text;
            }

            internal bool ApplyInput(RichTextBox editor)
            {
                if (string.IsNullOrEmpty(pending)) return false;
                var end = editor.Selection.End;
                var text = pending;
                pending = null;
                if (!start.IsInSameDocument(end) || start.CompareTo(end) >= 0 || start.Paragraph != end.Paragraph) return false;
                var inserted = new TextRange(start, end);
                if (inserted.Text != text) return false;
                using (editor.DeclareChangeBlock())
                {
                    if (!size.Equals(inserted.GetPropertyValue(TextElement.FontSizeProperty)))
                        inserted.ApplyPropertyValue(TextElement.FontSizeProperty, size);
                    if (!SameInk(ink, inserted.GetPropertyValue(TextElement.ForegroundProperty) as Brush))
                        inserted.ApplyPropertyValue(TextElement.ForegroundProperty, ink);
                    if (!weight.Equals(inserted.GetPropertyValue(TextElement.FontWeightProperty)))
                        inserted.ApplyPropertyValue(TextElement.FontWeightProperty, weight);
                }
                return true;
            }
        }

        internal static void PrepareBodyContinuation(RichTextBox editor, bool lineBreak = false)
        {
            var selection = editor.Selection;
            if (!selection.IsEmpty) return;

            bool Formatted(TextRange text) => HasInlineStyle(text, editor) || lineBreak && Decorations(text)?.Count > 0;
            var caret = editor.CaretPosition;
            var before = AdjacentText(caret, LogicalDirection.Backward);
            if (before == null || !Formatted(before)) return;
            var after = AdjacentText(caret, LogicalDirection.Forward);
            if (after != null && Formatted(after)) return;

            // Give existing text on the right precedence over the marked run on the left.
            if (after != null && caret.LogicalDirection == LogicalDirection.Backward)
            {
                var next = caret.GetPositionAtOffset(0, LogicalDirection.Forward);
                selection.Select(next, next);
            }
            if (!Formatted(selection)) return;

            // An empty run creates a real style boundary without adding a character or changing a word.
            var continuation = new Run(string.Empty, caret.GetPositionAtOffset(0, LogicalDirection.Forward));
            if (continuation.FontWeight != editor.FontWeight) continuation.FontWeight = editor.FontWeight;
            if (!SameInk(continuation.Foreground, editor.Foreground)) continuation.Foreground = editor.Foreground;
            if (continuation.FontSize != editor.FontSize) continuation.FontSize = editor.FontSize;
            // Preserve the right affinity even when the next character is a space.
            var insert = continuation.ContentStart.GetPositionAtOffset(0, LogicalDirection.Forward);
            selection.Select(insert, insert);
        }

        private static TextRange AdjacentText(TextPointer caret, LogicalDirection direction)
        {
            var next = caret.GetNextInsertionPosition(direction);
            if (next == null || next.Paragraph != caret.Paragraph) return null;
            var range = direction == LogicalDirection.Backward ? new TextRange(next, caret) : new TextRange(caret, next);
            string text = range.Text;
            return text.Length == 0 || text[0] == '\r' || text[0] == '\n' || text[0] == '\uFFFC' ? null : range;
        }

        private static bool HasInlineStyle(TextRange range, RichTextBox editor) =>
            FontWeights.Bold.Equals(range.GetPropertyValue(TextElement.FontWeightProperty)) ||
            range.GetPropertyValue(TextElement.ForegroundProperty) is Brush ink && !SameInk(ink, editor.Foreground) ||
            range.GetPropertyValue(TextElement.FontSizeProperty) is double size && size != editor.FontSize;


        private static MarkInk PaletteEntry(string color) =>
            color != null && EmphasisPalette.TryGetValue(color, out var pair) ? pair : EmphasisPalette["red"];

        private static Brush ForTheme(Brush ink, bool dark)
        {
            foreach (var pair in EmphasisPalette.Values)
                if (pair.Matches(ink)) return dark ? pair.Dark : pair.Light;
            return ink;
        }

        private static bool SameInk(Brush left, Brush right) => left == right ||
            (left is SolidColorBrush a && right is SolidColorBrush b && a.Color == b.Color && a.Opacity == b.Opacity);

        private static SolidColorBrush Ink(int rgb)
        {
            var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
            brush.Freeze();
            return brush;
        }


        internal static void ToggleStrikethrough(RichTextBox editor)
        {
            var selection = editor.Selection;
            if (selection.IsEmpty)
            {
                SetStrikethrough(selection, !HasStrikethrough(Decorations(selection)));
                return;
            }

            var textRuns = new List<TextRange>();
            bool allStruck = true;
            foreach (var run in SelectedTextRuns(selection))
            {
                textRuns.Add(run);
                allStruck &= HasStrikethrough(Decorations(run));
            }

            // Make a single undo unit for a selection containing independently formatted runs.
            editor.BeginChange();
            try
            {
                foreach (var run in textRuns)
                    SetStrikethrough(run, !allStruck);
            }
            finally
            {
                editor.EndChange();
            }
        }

        internal static bool IsStrikethrough(TextSelection selection)
        {
            object value = selection.GetPropertyValue(Inline.TextDecorationsProperty);
            if (value != DependencyProperty.UnsetValue) return HasStrikethrough(value as TextDecorationCollection);

            // Runs can all be struck even when another decoration, such as underlining, differs.
            bool foundText = false;
            foreach (var run in SelectedTextRuns(selection))
            {
                if (!HasStrikethrough(Decorations(run))) return false;
                foundText = true;
            }
            return foundText;
        }

        internal static void SinkParagraphForeground(Paragraph paragraph)
        {
            if (paragraph.ReadLocalValue(TextElement.ForegroundProperty) == DependencyProperty.UnsetValue) return;
            var ink = paragraph.Foreground;
            foreach (var inline in paragraph.Inlines)
                if (inline.ReadLocalValue(TextElement.ForegroundProperty) == DependencyProperty.UnsetValue)
                    inline.Foreground = ink;
            paragraph.ClearValue(TextElement.ForegroundProperty);
        }

        private static IEnumerable<Paragraph> IntersectedParagraphs(TextRange target)
        {
            var start = target.Start.Paragraph;
            if (start == null) yield break;
            yield return start;
            var end = target.End;
            for (var p = start.ElementEnd; p != null && p.CompareTo(end) < 0; p = p.GetNextContextPosition(LogicalDirection.Forward))
                if (p.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.ElementStart &&
                    p.GetAdjacentElement(LogicalDirection.Forward) is Paragraph next &&
                    next.ContentStart.CompareTo(end) <= 0)
                    yield return next;
        }

        private static void ClearForeground(TextRange target, Brush fallback)
        {
            foreach (var paragraph in IntersectedParagraphs(target))
                SinkParagraphForeground(paragraph);
            bool needsClear = false;
            foreach (var range in SelectedTextRuns(target))
            {
                if (HasLocalInlineForeground(range.Start.Parent as Inline))
                {
                    needsClear = true;
                    break;
                }
            }
            if (!needsClear) return;
            // ApplyPropertyValue splits partial runs/spans inside WPF's undo unit while preserving other formatting.
            target.ApplyPropertyValue(TextElement.ForegroundProperty, fallback);
            foreach (var range in SelectedTextRuns(target).ToArray())
            {
                for (var inline = range.Start.Parent as Inline; inline != null && !(inline is Hyperlink); inline = inline.Parent as Inline)
                {
                    if (inline.ReadLocalValue(TextElement.ForegroundProperty) == DependencyProperty.UnsetValue) continue;
                    if (target.Start.CompareTo(inline.ContentStart) <= 0 && target.End.CompareTo(inline.ContentEnd) >= 0)
                        inline.ClearValue(TextElement.ForegroundProperty);
                    else break;
                }
            }
        }

        private static bool HasLocalInlineForeground(Inline start)
        {
            for (var inline = start; inline != null && !(inline is Hyperlink); inline = inline.Parent as Inline)
                if (inline.ReadLocalValue(TextElement.ForegroundProperty) != DependencyProperty.UnsetValue) return true;
            return false;
        }

        private static IEnumerable<TextRange> SelectedTextRuns(TextRange selection)
        {
            TextPointer end = selection.End;
            for (TextPointer start = selection.Start; start != null && start.CompareTo(end) < 0;)
            {
                var next = start.GetNextContextPosition(LogicalDirection.Forward);
                if (next == null || next.CompareTo(end) > 0) next = end;
                if (start.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text)
                    yield return new TextRange(start, next);
                start = next;
            }
        }

        private static TextDecorationCollection Decorations(TextRange range)
        {
            return range.GetPropertyValue(Inline.TextDecorationsProperty) as TextDecorationCollection;
        }

        private static bool HasStrikethrough(TextDecorationCollection decorations)
        {
            if (decorations == null) return false;
            foreach (var decoration in decorations)
                if (decoration.Location == TextDecorationLocation.Strikethrough) return true;
            return false;
        }

        private static void SetStrikethrough(TextRange range, bool enabled)
        {
            var updated = new TextDecorationCollection();
            var present = Decorations(range);
            if (present != null)
                foreach (var decoration in present)
                    if (decoration.Location != TextDecorationLocation.Strikethrough)
                        updated.Add(decoration);
            if (enabled) updated.Add(TextDecorations.Strikethrough[0]);
            updated.Freeze();
            range.ApplyPropertyValue(Inline.TextDecorationsProperty, updated);
        }
    }
}
