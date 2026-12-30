using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using static System.Windows.Documents.LogicalDirection;

namespace KimNotes.Windows.Notes
{
    // RichTextBox normally paints its selection over the glyphs. Draw it underneath
    // so that moving focus to the format panel never tints the selected ink.
    internal sealed class NoteEditor : RichTextBox
    {
        internal static readonly Thickness DocumentPagePadding = new Thickness(1, 0, 1, 0);
        private readonly DrawingGroup highlight = new DrawingGroup { Opacity = .23 };
        private bool pending;
        private bool viewingColor;

        public NoteEditor()
        {
            if (SystemParameters.HighContrast) return;
            SelectionOpacity = 0;
            SetResourceReference(SelectionBrushProperty, "NoteIconHoverBrush");
            Loaded += (s, e) => RedrawSelection();
            SizeChanged += (s, e) => RedrawSelection();
            SelectionChanged += (s, e) => { viewingColor = false; RedrawSelection(); };
            GotKeyboardFocus += (s, e) => SetColorView(false);
            TextChanged += (s, e) => RedrawSelection();
            AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((s, e) => RedrawSelection()));
        }

        // Keep the range for further edits, but judge the ink against the note itself.
        internal void SetColorView(bool active)
        {
            active = active && !Selection.IsEmpty;
            if (viewingColor == active) return;
            viewingColor = active;
            RedrawSelection();
        }

        private void RedrawSelection()
        {
            if (pending || !IsLoaded || SelectionOpacity != 0 || Selection.IsEmpty && highlight.Children.Count == 0) return;
            // The text view may still be reflowing after a size, weight or list change.
            pending = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(DrawSelection));
        }

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            if (Document != null) Document.PagePadding = DocumentPagePadding;
        }

        protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if (e.Property == IsSelectionActiveProperty || e.Property == IsInactiveSelectionHighlightEnabledProperty ||
                e.Property == SelectionBrushProperty) RedrawSelection();
        }

        protected override void OnRender(DrawingContext context)
        {
            base.OnRender(context);
            context.DrawDrawing(highlight);
        }

        private void DrawSelection()
        {
            pending = false;
            using var context = highlight.Open();
            if (!IsLoaded || viewingColor || Selection.IsEmpty || (!IsSelectionActive && !IsInactiveSelectionHighlightEnabled) ||
                ActualWidth <= 0 || ActualHeight <= 0) return;

            // Walk visual lines in the viewport only, even when the entire note is selected.
            var line = GetPositionFromPoint(new Point(), true)?.GetLineStartPosition(0);
            if (line == null) return;
            if (line.CompareTo(Selection.Start) < 0) line = Selection.Start.GetInsertionPosition(Forward);
            var end = Selection.End;
            context.PushClip(new RectangleGeometry(new Rect(RenderSize)));
            while (line != null && line.CompareTo(end) < 0)
            {
                var start = line;
                var left = start.GetCharacterRect(Forward);
                if (left.IsEmpty || left.Top >= ActualHeight) break;
                var next = line.GetLineStartPosition(1);
                if (next != null && next.CompareTo(line) <= 0) break;
                line = next;
                var stop = next == null || end.CompareTo(next) < 0 ? end :
                    GetPositionFromPoint(new Point(ActualWidth, Math.Max(0, left.Top + left.Height / 2)), true);
                if (stop == null || stop.CompareTo(start) < 0) continue;
                var bounds = left;
                bounds.Union(stop.GetCharacterRect(Backward));
                // A larger run between the endpoints may extend above both of them.
                for (var p = start.GetNextContextPosition(Forward); p != null && p.CompareTo(stop) < 0;
                    p = p.GetNextContextPosition(Forward))
                    if (p.GetPointerContext(Forward) == TextPointerContext.Text)
                        bounds.Union(p.GetCharacterRect(Forward));
                bounds.Width = Math.Max(bounds.Width, 3);
                context.DrawRectangle(SelectionBrush, null, bounds);
            }
            context.Pop();
        }
    }
}
