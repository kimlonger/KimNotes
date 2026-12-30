using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using KimNotes.Windows.Presentation;
using static System.Windows.Documents.LogicalDirection;

namespace KimNotes.Windows.Notes
{
    internal partial class NoteWindow
    {
        private Grid searchBar;
        private TextBox searchInput;
        private TextBlock searchPlaceholder;
        private TextBlock searchCount;
        private Button searchPrevButton;
        private Button searchNextButton;
        private NoteSearchAdorner searchAdorner;
        private readonly List<(TextPointer Start, TextPointer End)> searchMatches = new List<(TextPointer, TextPointer)>();
        private int searchIndex = -1;
        private bool searchHooksAttached;
        private ScrollChangedEventHandler searchScrollHandler;
        private SizeChangedEventHandler searchSizeHandler;

        internal bool IsSearchOpen => SearchHost != null && SearchHost.Visibility == Visibility.Visible;

        private void ConnectSearch()
        {
            PreviewKeyDown += HandleSearchHotkeys;
        }

        private void HandleSearchHotkeys(object sender, KeyEventArgs args)
        {
            if (args.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                args.Handled = true;
                OpenSearch();
                return;
            }
            if (IsSearchOpen && args.Key == Key.F3 &&
                (Keyboard.Modifiers == ModifierKeys.None || Keyboard.Modifiers == ModifierKeys.Shift))
            {
                args.Handled = true;
                StepSearch(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1);
                return;
            }
            if (IsSearchOpen && args.Key == Key.Escape && !IsMoreOpen && !IsToolsPopupOpen)
            {
                args.Handled = true;
                CloseSearch(focusEditor: true);
            }
        }

        internal void OpenSearch()
        {
            if (isClosed) return;
            if (IsCollapsed || rollAnimating)
            {
                FinishRollAnimation();
                if (IsCollapsed) SetCollapsed(false, animate: false);
            }

            EnsureSearchBar();
            AttachSearchHooks();
            SearchHost.Visibility = Visibility.Visible;

            if (!Editor.Selection.IsEmpty)
            {
                string selected = Editor.Selection.Text;
                if (!string.IsNullOrEmpty(selected) && selected.Length <= 80 &&
                    selected.IndexOf('\r') < 0 && selected.IndexOf('\n') < 0)
                    searchInput.Text = selected;
            }

            RefreshSearchMatches(keepIndex: false);
            searchInput.Focus();
            searchInput.SelectAll();
        }

        internal void CloseSearch(bool focusEditor = false)
        {
            searchMatches.Clear();
            searchIndex = -1;
            if (SearchHost != null) SearchHost.Visibility = Visibility.Collapsed;
            DetachSearchHooks();
            DetachSearchAdorner();
            UpdateSearchDisplay();
            if (focusEditor && IsVisible && !isClosed) Editor.Focus();
        }

        private void RefreshSearchAfterDocumentSwap()
        {
            searchMatches.Clear();
            searchIndex = -1;
            if (IsSearchOpen) RefreshSearchMatches(keepIndex: false);
            else UpdateSearchDisplay();
        }

        private void RefreshSearchTheme()
        {
            searchAdorner?.InvalidateVisual();
        }

        private void EnsureSearchBar()
        {
            if (searchBar != null) return;

            SearchHost.SetResourceReference(Border.BackgroundProperty, "NoteTitleBrush");
            SearchHost.SetResourceReference(Border.BorderBrushProperty, "NoteTitleRuleBrush");
            SearchHost.BorderThickness = new Thickness(0, 0, 0, 1);
            SearchHost.Padding = new Thickness(8, 3, 6, 3);

            searchBar = new Grid { Height = 24 };
            searchBar.ColumnDefinitions.Add(new ColumnDefinition());
            searchBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            searchBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
            searchBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
            searchBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });

            var inputBox = new Grid { ClipToBounds = true };
            searchPlaceholder = new TextBlock
            {
                Text = "查找内容...",
                FontSize = 12,
                Opacity = 0.55,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 0, 0),
                IsHitTestVisible = false
            };
            searchPlaceholder.SetResourceReference(TextBlock.ForegroundProperty, "NoteTitleTextBrush");

            searchInput = new TextBox
            {
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Padding = new Thickness(0),
                FontSize = 12.5,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            searchInput.SetResourceReference(Control.ForegroundProperty, "NoteTextBrush");
            searchInput.SetResourceReference(TextBox.CaretBrushProperty, "NoteTextBrush");
            AutomationProperties.SetName(searchInput, "查找便签内容");
            searchInput.TextChanged += (sender, args) =>
            {
                searchPlaceholder.Visibility = string.IsNullOrEmpty(searchInput.Text)
                    ? Visibility.Visible : Visibility.Collapsed;
                RefreshSearchMatches(keepIndex: false);
            };
            searchInput.PreviewKeyDown += (sender, args) =>
            {
                if (args.Key == Key.Enter)
                {
                    args.Handled = true;
                    StepSearch(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1);
                }
            };
            inputBox.Children.Add(searchPlaceholder);
            inputBox.Children.Add(searchInput);
            searchBar.Children.Add(inputBox);

            searchCount = new TextBlock
            {
                FontSize = 11.5,
                Opacity = 0.72,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 4, 0)
            };
            searchCount.SetResourceReference(TextBlock.ForegroundProperty, "NoteTitleTextBrush");
            Grid.SetColumn(searchCount, 1);
            searchBar.Children.Add(searchCount);

            var buttonStyle = (Style)Resources["NoteToolButton"];
            searchPrevButton = CreateSearchButton("上一个", "M7,14.5 L12,9.5 L17,14.5", () => StepSearch(-1), buttonStyle);
            Grid.SetColumn(searchPrevButton, 2);
            searchBar.Children.Add(searchPrevButton);

            searchNextButton = CreateSearchButton("下一个", "M7,9.5 L12,14.5 L17,9.5", () => StepSearch(1), buttonStyle);
            Grid.SetColumn(searchNextButton, 3);
            searchBar.Children.Add(searchNextButton);

            var closeButton = CreateSearchButton("关闭搜索", "M7,7 L17,17 M17,7 L7,17", () => CloseSearch(focusEditor: true), buttonStyle);
            Grid.SetColumn(closeButton, 4);
            searchBar.Children.Add(closeButton);

            SearchHost.Child = searchBar;
        }

        private static Button CreateSearchButton(string name, string geometry, Action click, Style style)
        {
            var button = new Button
            {
                Style = style,
                Width = 22,
                Height = 22,
                Padding = new Thickness(3),
                Content = Geometry.Parse(geometry),
                ToolTip = name
            };
            AutomationProperties.SetName(button, name);
            button.Click += (sender, args) => click();
            return button;
        }

        private void AttachSearchHooks()
        {
            if (searchAdorner == null)
            {
                var layer = AdornerLayer.GetAdornerLayer(Editor);
                if (layer != null)
                {
                    searchAdorner = new NoteSearchAdorner(this, Editor, searchMatches, () => searchIndex);
                    layer.Add(searchAdorner);
                }
            }
            if (searchHooksAttached) return;
            searchScrollHandler ??= (sender, args) => searchAdorner?.InvalidateVisual();
            searchSizeHandler ??= (sender, args) => searchAdorner?.InvalidateVisual();
            Editor.AddHandler(ScrollViewer.ScrollChangedEvent, searchScrollHandler);
            Editor.SizeChanged += searchSizeHandler;
            searchHooksAttached = true;
        }

        private void DetachSearchHooks()
        {
            if (!searchHooksAttached) return;
            if (searchScrollHandler != null) Editor.RemoveHandler(ScrollViewer.ScrollChangedEvent, searchScrollHandler);
            if (searchSizeHandler != null) Editor.SizeChanged -= searchSizeHandler;
            searchHooksAttached = false;
        }

        private void DetachSearchAdorner()
        {
            if (searchAdorner == null) return;
            var layer = AdornerLayer.GetAdornerLayer(Editor);
            layer?.Remove(searchAdorner);
            searchAdorner = null;
        }

        internal void StepSearch(int delta)
        {
            if (!IsSearchOpen || searchMatches.Count == 0) return;
            int count = searchMatches.Count;
            searchIndex = ((searchIndex + delta) % count + count) % count;
            UpdateSearchDisplay();
            ScrollActiveMatchIntoView();
            searchAdorner?.InvalidateVisual();
        }

        private void RefreshSearchMatches(bool keepIndex)
        {
            int previousIndex = searchIndex;
            searchMatches.Clear();
            string query = searchInput?.Text;
            if (!string.IsNullOrEmpty(query) && Editor.Document != null)
                CollectDocumentMatches(Editor.Document.Blocks, query, searchMatches);

            if (searchMatches.Count == 0) searchIndex = -1;
            else if (keepIndex && previousIndex >= 0 && previousIndex < searchMatches.Count) searchIndex = previousIndex;
            else searchIndex = 0;

            UpdateSearchDisplay();
            if (searchIndex >= 0 && !keepIndex) ScrollActiveMatchIntoView();
            searchAdorner?.InvalidateVisual();
        }

        private void UpdateSearchDisplay()
        {
            if (searchCount == null) return;
            string query = searchInput?.Text ?? "";
            bool hasMatches = searchMatches.Count > 0;
            if (searchPrevButton != null) searchPrevButton.IsEnabled = hasMatches;
            if (searchNextButton != null) searchNextButton.IsEnabled = hasMatches;

            if (string.IsNullOrEmpty(query)) searchCount.Text = "";
            else if (!hasMatches) searchCount.Text = "0/0";
            else searchCount.Text = string.Format(CultureInfo.InvariantCulture, "{0}/{1}", searchIndex + 1, searchMatches.Count);
        }

        private void ScrollActiveMatchIntoView()
        {
            if (searchIndex < 0 || searchIndex >= searchMatches.Count) return;
            var active = searchMatches[searchIndex];
            var rect = active.Start.GetCharacterRect(Forward);
            if (!rect.IsEmpty && Editor.Template?.FindName("PART_ContentHost", Editor) is ScrollViewer host && host.ScrollableHeight > 0)
            {
                if (rect.Top < 8 || rect.Bottom > host.ViewportHeight - 8)
                {
                    double target = host.VerticalOffset + rect.Top - Math.Max(0, (host.ViewportHeight - rect.Height) / 2);
                    host.ScrollToVerticalOffset(Math.Max(0, Math.Min(host.ScrollableHeight, target)));
                }
                return;
            }
            if (active.Start.Parent is FrameworkContentElement element) element.BringIntoView();
        }

        private static void CollectDocumentMatches(BlockCollection blocks, string query,
            List<(TextPointer Start, TextPointer End)> results)
        {
            foreach (Block block in blocks)
            {
                if (block is Paragraph paragraph) CollectParagraphMatches(paragraph, query, results);
                else if (block is List list)
                {
                    foreach (ListItem item in list.ListItems)
                        CollectDocumentMatches(item.Blocks, query, results);
                }
            }
        }

        private static void CollectParagraphMatches(Paragraph paragraph, string query,
            List<(TextPointer Start, TextPointer End)> results)
        {
            var builder = new StringBuilder();
            var runs = new List<(int Start, int Length, TextPointer Pointer)>();

            void WalkInlines(InlineCollection inlines)
            {
                foreach (Inline inline in inlines)
                {
                    if (inline is Run run)
                    {
                        string text = run.Text;
                        if (string.IsNullOrEmpty(text)) continue;
                        runs.Add((builder.Length, text.Length, run.ContentStart));
                        builder.Append(text);
                    }
                    else if (inline is Span span)
                    {
                        WalkInlines(span.Inlines);
                    }
                    else
                    {
                        // Prevent matching across LineBreak or embedded images.
                        builder.Append('\uFFFC');
                    }
                }
            }

            WalkInlines(paragraph.Inlines);
            if (builder.Length == 0 || runs.Count == 0) return;

            string full = builder.ToString();
            int offset = 0;
            while (offset <= full.Length - query.Length)
            {
                int found = full.IndexOf(query, offset, StringComparison.OrdinalIgnoreCase);
                if (found < 0) break;
                var start = LocatePointer(runs, found);
                var end = LocatePointer(runs, found + query.Length);
                if (start != null && end != null) results.Add((start, end));
                offset = found + Math.Max(1, query.Length);
            }
        }

        private static TextPointer LocatePointer(List<(int Start, int Length, TextPointer Pointer)> runs, int textOffset)
        {
            for (int i = 0; i < runs.Count; i++)
            {
                var seg = runs[i];
                if (textOffset >= seg.Start && textOffset <= seg.Start + seg.Length)
                    return seg.Pointer.GetPositionAtOffset(textOffset - seg.Start, Forward);
            }
            return null;
        }

        private sealed class NoteSearchAdorner : Adorner
        {
            private readonly NoteWindow owner;
            private readonly RichTextBox editor;
            private readonly List<(TextPointer Start, TextPointer End)> matches;
            private readonly Func<int> activeIndex;

            internal NoteSearchAdorner(NoteWindow owner, RichTextBox editor,
                List<(TextPointer Start, TextPointer End)> matches, Func<int> activeIndex)
                : base(editor)
            {
                this.owner = owner;
                this.editor = editor;
                this.matches = matches;
                this.activeIndex = activeIndex;
                IsHitTestVisible = false;
            }

            protected override void OnRender(DrawingContext drawing)
            {
                if (matches.Count == 0 || editor.ActualWidth <= 0 || editor.ActualHeight <= 0) return;
                Color baseColor = owner.TryFindResource("NoteIconHoverBrush") is SolidColorBrush brush
                    ? brush.Color : Color.FromRgb(74, 127, 193);
                var inactiveFill = new SolidColorBrush(Color.FromArgb(62, baseColor.R, baseColor.G, baseColor.B));
                var activeFill = new SolidColorBrush(Color.FromArgb(108, baseColor.R, baseColor.G, baseColor.B));
                var activePen = new Pen(new SolidColorBrush(Color.FromArgb(215, baseColor.R, baseColor.G, baseColor.B)), 1);

                drawing.PushClip(new RectangleGeometry(new Rect(editor.RenderSize)));
                int selected = activeIndex();
                for (int i = 0; i < matches.Count; i++)
                {
                    bool isActive = i == selected;
                    DrawRange(drawing, matches[i].Start, matches[i].End,
                        isActive ? activeFill : inactiveFill, isActive ? activePen : null);
                }
                drawing.Pop();
            }

            private void DrawRange(DrawingContext drawing, TextPointer start, TextPointer end, Brush fill, Pen pen)
            {
                if (start == null || end == null || !start.IsInSameDocument(editor.Document.ContentStart)) return;
                var line = start.GetInsertionPosition(Forward);
                while (line != null && line.CompareTo(end) < 0)
                {
                    var lineNext = line.GetLineStartPosition(1);
                    if (lineNext != null && lineNext.CompareTo(line) <= 0) break;
                    var segmentEnd = lineNext == null || end.CompareTo(lineNext) < 0 ? end :
                        lineNext.GetInsertionPosition(Backward);
                    if (segmentEnd == null || segmentEnd.CompareTo(line) < 0) segmentEnd = end;

                    var left = line.GetCharacterRect(Forward);
                    var right = segmentEnd.GetCharacterRect(Backward);
                    if (!left.IsEmpty && !right.IsEmpty && left.Bottom >= 0 && left.Top <= editor.ActualHeight)
                    {
                        var bounds = left;
                        bounds.Union(right);
                        bounds.Width = Math.Max(bounds.Width, 3);
                        drawing.DrawRoundedRectangle(fill, pen, bounds, 2, 2);
                    }
                    if (lineNext == null || lineNext.CompareTo(end) >= 0) break;
                    line = lineNext;
                }
            }
        }
    }
}
