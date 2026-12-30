using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;

namespace KimNotes.Windows.Notes
{
    internal sealed class NoteListLayout : IMultiValueConverter
    {
        // WPF chooses one marker font for an entire List. Keep the native list for editing
        // and interchange, but reserve a separate marker column for each displayed item.
        public static readonly DependencyProperty RowMarkersProperty = DependencyProperty.RegisterAttached(
            "RowMarkers", typeof(bool), typeof(NoteListLayout), new FrameworkPropertyMetadata(false));
        public static bool GetRowMarkers(DependencyObject element) => (bool)element.GetValue(RowMarkersProperty);
        public static void SetRowMarkers(DependencyObject element, bool value) => element.SetValue(RowMarkersProperty, value);

        public static readonly DependencyProperty MarkerProperty = DependencyProperty.RegisterAttached(
            "Marker", typeof(RowMarker), typeof(NoteListLayout));
        public static RowMarker GetMarker(DependencyObject element) => (RowMarker)element.GetValue(MarkerProperty);
        public static void SetMarker(DependencyObject element, RowMarker value) => element.SetValue(MarkerProperty, value);

        internal sealed class RowMarker
        {
            private static readonly Typeface Face = new Typeface(NoteFormatting.BodyFontFamily, FontStyles.Normal,
                FontWeights.Normal, FontStretches.Normal);
            private static readonly double Digit = new FormattedText("0", CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, Face, 100, Brushes.Black, 1).Width / 100;
            internal readonly long Index;
            internal readonly double Size;
            public Thickness Padding { get; }

            internal RowMarker(long index, double size)
            {
                Index = index;
                Size = size;
                Padding = PaddingFor(index, size);
            }

            internal static Thickness PaddingFor(long index, double size)
            {
                double width = index == 0 ? NoteChecklist.BulletIndent(size).Left : NoteChecklist.ListIndent(size).Left;
                for (long n = index; n >= 10; n /= 10) width += size * Digit;
                return new Thickness(width, 0, 0, 0);
            }

            private FormattedText Label(Brush ink, double dpi) => new FormattedText(
                Index.ToString(CultureInfo.InvariantCulture) + ".", CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, Face, Size, ink, dpi);

            internal void Draw(DrawingContext context, Rect line, Brush ink, double dpi)
            {
                double x = line.Left - Padding.Left;
                double y = line.Top + line.Height * .5;
                if (Index == 0)
                    context.DrawEllipse(ink, null, new Point(x + Size * .22, y), Size * .17, Size * .17);
                else
                {
                    var label = Label(ink, dpi);
                    context.DrawText(label, new Point(x, y - label.Height * .5));
                }
            }
        }

        internal static void RefreshRows(RichTextBox editor, TextChangedEventArgs change = null)
        {
            // Editing inside one paragraph cannot change numbering, including an IME commit.
            if (change?.Changes.Count == 1)
            {
                var edit = change.Changes.First();
                var at = editor.Document.ContentStart.GetPositionAtOffset(edit.Offset);
                if (edit.RemovedLength < 2 && at?.Paragraph is Paragraph line &&
                    at.GetOffsetToPosition(line.ContentEnd) >= edit.AddedLength)
                {
                    if (line.Parent is ListItem item && GetMarker(item) is RowMarker marker)
                        MeasureItem(item, marker.Index);
                    return;
                }
            }

            foreach (var block in editor.Document.Blocks)
            {
                if (block is not List list) continue;
                bool draw = (list.MarkerStyle == TextMarkerStyle.Decimal || list.MarkerStyle == TextMarkerStyle.Disc)
                    && list.ReadLocalValue(Block.PaddingProperty) == DependencyProperty.UnsetValue
                    && list.ReadLocalValue(Block.MarginProperty) == DependencyProperty.UnsetValue;
                if (draw)
                {
                    long index = list.StartIndex;
                    foreach (var item in list.ListItems)
                    {
                        // Keep imported indentation and non-text list items under WPF's control.
                        if (item.Blocks.FirstBlock is not Paragraph || item.Margin.Left > 0 ||
                            item.ReadLocalValue(ListItem.PaddingProperty) != DependencyProperty.UnsetValue)
                        {
                            draw = false;
                            break;
                        }
                        MeasureItem(item, list.MarkerStyle == TextMarkerStyle.Decimal ? index++ : 0);
                    }
                }
                if (GetRowMarkers(list) != draw) SetRowMarkers(list, draw);
            }
        }

        private static void MeasureItem(ListItem item, long index)
        {
            if (item.Blocks.FirstBlock is not Paragraph line) return;
            double size = NoteChecklist.LineSize(line);
            var old = GetMarker(item);
            if (old?.Index == index && old.Size == size) return;
            SetMarker(item, new RowMarker(index, size));
        }

        public static readonly DependencyProperty ScaleBulletsProperty = DependencyProperty.RegisterAttached(
            "ScaleBullets", typeof(bool), typeof(NoteListLayout),
            new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.Inherits));

        public static bool GetScaleBullets(DependencyObject element) => (bool)element.GetValue(ScaleBulletsProperty);
        public static void SetScaleBullets(DependencyObject element, bool value) => element.SetValue(ScaleBulletsProperty, value);

        internal static void WithoutBulletScaling(FlowDocument document, Action action)
        {
            var previous = document.ReadLocalValue(ScaleBulletsProperty);
            // WPF writes the display marker font as the list's body size unless scaling is suspended.
            SetScaleBullets(document, false);
            try { action(); }
            finally
            {
                if (previous == DependencyProperty.UnsetValue) document.ClearValue(ScaleBulletsProperty);
                else document.SetValue(ScaleBulletsProperty, previous);
            }
        }

        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            // Before the per-row adorner attaches, WPF must also fit a multi-digit start.
            if (targetType == typeof(Thickness))
                return values[0] is int index && values[1] is double size
                    ? RowMarker.PaddingFor(index, size) : DependencyProperty.UnsetValue;
            if (values[0] is not List list || values[1] is not double listSize) return DependencyProperty.UnsetValue;
            // The larger List font sizes the marker. Its rows keep the enclosing font or an authored list size.
            return values[2] is double bodySize && values[3] is true && values[4] is TextMarkerStyle.Disc &&
                list.ReadLocalValue(TextElement.FontSizeProperty) == DependencyProperty.UnsetValue ? bodySize : listSize;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
