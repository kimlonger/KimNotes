using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using KimNotes.Windows.Capture;
using KimNotes.Windows.Presentation;
using DrawingPoint = System.Drawing.Point;
using DrawingRectangle = System.Drawing.Rectangle;
using DrawingSize = System.Drawing.Size;
using WinForms = System.Windows.Forms;

namespace KimNotes.Windows.Notes
{
    internal enum NoteDockSide { Top, Left, Right }

    internal sealed class NoteEdgeTab : Window
    {
        private const int ShortSide = 28;
        private const int LongSide = 68;
        private const string DefaultCaption = "小羊便签";
        private static readonly char[] LineBreaks = { '\r', '\n', '\u0085', '\u2028', '\u2029' };
        private static readonly ControlTemplate TabButtonTemplate = CreateTabButtonTemplate();
        private readonly NoteDockSide side;
        private readonly DrawingRectangle bounds;
        private readonly Func<IEnumerable<DrawingRectangle>> occupied;
        private readonly Border plate;
        private readonly Button button;
        private readonly TextBlock caption;
        private DrawingPoint? pressedAt;
        private DrawingRectangle dragStart;
        private DrawingRectangle dragWorkArea;
        private DrawingPoint dragPosition;
        private DrawingSize dragThreshold;
        private int dragGap;
        private bool dragging;

        internal int Index { get; }
        internal DrawingRectangle PixelBounds
        {
            get
            {
                using var dpiScope = new PhysicalDpiScope();
                var handle = new WindowInteropHelper(this).Handle;
                return handle != IntPtr.Zero && NotePlacement.GetWindowRect(handle, out var current)
                    ? DrawingRectangle.FromLTRB(current.Left, current.Top, current.Right, current.Bottom) : bounds;
            }
        }

        private NoteEdgeTab(int index, NoteDockSide side, DrawingRectangle bounds, string title, Action reveal, NoteTheme theme,
            Func<IEnumerable<DrawingRectangle>> occupied, string actionName)
        {
            MemoryReclaimer.TrackWindow(this);
            Index = index;
            this.side = side;
            this.bounds = bounds;
            this.occupied = occupied;
            bool horizontal = side == NoteDockSide.Top;
            Width = horizontal ? LongSide : ShortSide;
            Height = horizontal ? ShortSide : LongSide;
            WindowStyle = WindowStyle.None;
            WindowStartupLocation = WindowStartupLocation.Manual;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            Topmost = true;
            ShowActivated = false;
            UseLayoutRounding = true;

            string heading = FirstLineCaption(title);
            caption = new TextBlock
            {
                Text = FormatCaption(heading, horizontal), FontFamily = new FontFamily("Microsoft YaHei UI"),
                FontSize = 13, FontWeight = FontWeights.Normal, TextAlignment = TextAlignment.Center,
                LineHeight = 15.5, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            button = new Button
            {
                Template = TabButtonTemplate, Content = caption, Cursor = Cursors.Hand, FocusVisualStyle = null,
                ToolTip = heading
            };
            AutomationProperties.SetName(button, actionName ?? "展开便签 " + index.ToString(CultureInfo.InvariantCulture) + " · " + heading);
            button.Click += (sender, args) => reveal();
            button.PreviewMouseLeftButtonDown += BeginDrag;
            button.PreviewMouseMove += UpdateDrag;
            button.PreviewMouseLeftButtonUp += EndDrag;
            button.LostMouseCapture += (sender, args) => ResetDrag();
            plate = new WindowFrame { CornerRadius = new CornerRadius(7), Child = button };
            Content = plate;
            ApplyTheme(theme);
            SourceInitialized += (sender, args) =>
            {
                using var dpiScope = new PhysicalDpiScope();
                var handle = new WindowInteropHelper(this).Handle;
                NotePlacement.MoveToScreen(handle, WinForms.Screen.FromRectangle(bounds));
                NotePlacement.SetWindowPos(handle, IntPtr.Zero, bounds.Left, bounds.Top, bounds.Width, bounds.Height, 0x14);
            };
        }

        private void BeginDrag(object sender, MouseButtonEventArgs args)
        {
            using var dpiScope = new PhysicalDpiScope();
            pressedAt = WinForms.Cursor.Position;
            dragStart = PixelBounds;
            dragPosition = dragStart.Location;
            var screen = WinForms.Screen.FromRectangle(dragStart);
            dragWorkArea = ExposedEdge(side, pressedAt.Value, screen.Bounds, screen.WorkingArea,
                WinForms.Screen.AllScreens.Select(display => display.Bounds));
            var dpi = VisualTreeHelper.GetDpi(this);
            dragThreshold = new DrawingSize(Scale(SystemParameters.MinimumHorizontalDragDistance, dpi.DpiScaleX),
                Scale(SystemParameters.MinimumVerticalDragDistance, dpi.DpiScaleY));
            dragGap = Scale(4, side == NoteDockSide.Top ? dpi.DpiScaleX : dpi.DpiScaleY);
        }

        private void UpdateDrag(object sender, MouseEventArgs args)
        {
            if (args.LeftButton == MouseButtonState.Pressed && FollowDrag()) args.Handled = true;
        }

        private bool FollowDrag()
        {
            if (!pressedAt.HasValue || !button.IsMouseCaptured) return false;
            using var dpiScope = new PhysicalDpiScope();
            var cursor = WinForms.Cursor.Position;
            var origin = pressedAt.Value;
            var travel = new DrawingPoint(cursor.X - origin.X, cursor.Y - origin.Y);
            if (!dragging && Math.Abs(travel.X) < dragThreshold.Width && Math.Abs(travel.Y) < dragThreshold.Height) return false;
            dragging = true;
            var target = FindDraggedTabBounds(side, dragWorkArea, dragStart, travel, dragGap, occupied());
            if (target.HasValue && target.Value.Location != dragPosition &&
                CaptureScreen.Move(new WindowInteropHelper(this).Handle, target.Value.Location))
                dragPosition = target.Value.Location;
            return true;
        }

        private void EndDrag(object sender, MouseButtonEventArgs args)
        {
            // Leave ordinary clicks to Button, but never expand on release after dragging.
            if (FollowDrag())
            {
                args.Handled = true;
                button.ReleaseMouseCapture();
            }
            ResetDrag();
        }

        private void ResetDrag()
        {
            pressedAt = null;
            dragging = false;
        }

        internal void ApplyTheme(NoteTheme theme)
        {
            plate.Background = NoteThemeBrushes.EdgeChrome(theme);
            plate.BorderBrush = DesktopCardTheme.WindowEdgeFor(theme);
            caption.Foreground = NoteThemeBrushes.ChromeText(theme);
        }

        internal void FollowCardTheme()
        {
            DesktopCardTheme.UseOn(this);
            plate.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.Chrome);
            plate.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.WindowEdge);
            caption.SetResourceReference(TextBlock.ForegroundProperty, DesktopCardTheme.Ink);
        }

        internal static string FirstLineCaption(string text)
        {
            if (string.IsNullOrEmpty(text)) return DefaultCaption;
            int breakAt = text.IndexOfAny(LineBreaks);
            string first = (breakAt < 0 ? text : text.Substring(0, breakAt)).Trim();
            return first.Length == 0 ? DefaultCaption : first;
        }

        internal static string FormatCaption(string title, bool horizontal)
        {
            var elements = StringInfo.GetTextElementEnumerator(FirstLineCaption(title));
            var visible = new List<string>(4);
            while (visible.Count < 4 && elements.MoveNext()) visible.Add(elements.GetTextElement());
            return string.Join(horizontal ? "" : "\n", visible);
        }

        internal static NoteEdgeTab TryCreate(Window note, DrawingPoint cursor, DrawingPoint travel,
            string title, Action reveal, NoteTheme theme, string actionName = null)
        {
            using var dpiScope = new PhysicalDpiScope();
            var screens = WinForms.Screen.AllScreens;
            var screen = screens.FirstOrDefault(candidate => candidate.Bounds.Contains(cursor));
            if (screen == null) return null;
            var handle = new WindowInteropHelper(note).Handle;
            if (handle == IntPtr.Zero || !NotePlacement.GetWindowRect(handle, out var rect)) return null;
            var noteBounds = DrawingRectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
            var dpi = NotePlacement.DpiAt(cursor, note);
            var target = FindDockTarget(cursor, noteBounds, travel, screen.Bounds, screen.WorkingArea, screens.Select(candidate => candidate.Bounds),
                Scale(18, Math.Max(dpi.DpiScaleX, dpi.DpiScaleY)));
            if (!target.HasValue) return null;
            var (side, work) = target.Value;
            bool horizontal = side == NoteDockSide.Top;
            var tabSize = new DrawingSize(Scale(horizontal ? LongSide : ShortSide, dpi.DpiScaleX),
                Scale(horizontal ? ShortSide : LongSide, dpi.DpiScaleY));
            NoteEdgeTab tab = null;
            IEnumerable<NoteEdgeTab> OtherTabs() => (Application.Current?.Windows.OfType<NoteEdgeTab>() ?? Enumerable.Empty<NoteEdgeTab>())
                .Where(candidate => candidate != tab && candidate.IsVisible);
            IEnumerable<DrawingRectangle> OccupiedBounds() => OtherTabs().Select(candidate => candidate.PixelBounds);
            var bounds = FindTabBounds(side, work, cursor, tabSize,
                Scale(4, horizontal ? dpi.DpiScaleX : dpi.DpiScaleY), OccupiedBounds());
            if (!bounds.HasValue) return null;
            var indexes = new HashSet<int>(OtherTabs().Select(candidate => candidate.Index));
            int index = 1;
            while (indexes.Contains(index)) index++;
            tab = new NoteEdgeTab(index, side, bounds.Value, title, reveal, theme, OccupiedBounds, actionName);
            return tab;
        }

        internal void MoveNoteBeside(Window note, bool leaveTabVisible = false)
        {
            using var dpiScope = new PhysicalDpiScope();
            var handle = new WindowInteropHelper(note).Handle;
            if (handle == IntPtr.Zero) return;
            var tab = PixelBounds;
            var screen = WinForms.Screen.FromRectangle(tab);
            if (!note.IsVisible) NotePlacement.MoveToScreen(handle, screen);
            if (!NotePlacement.GetWindowRect(handle, out var rect)) return;
            var size = new DrawingSize(rect.Right - rect.Left, rect.Bottom - rect.Top);
            int inset = (int)Math.Round(7 * VisualTreeHelper.GetDpi(note).DpiScaleX);
            var target = FindWindowBounds(side, tab, screen.WorkingArea, size, inset, leaveTabVisible);
            NotePlacement.SetWindowPos(handle, IntPtr.Zero, target.X, target.Y, target.Width, target.Height,
                target.Size == size ? 0x15u : 0x14u);
        }

        internal static DrawingRectangle FindWindowBounds(NoteDockSide side, DrawingRectangle tab,
            DrawingRectangle work, DrawingSize size, int inset, bool leaveTabVisible)
        {
            int x = tab.Left;
            if (side == NoteDockSide.Left) x = (leaveTabVisible ? tab.Right : work.Left) + inset;
            if (side == NoteDockSide.Right) x = (leaveTabVisible ? tab.Left : work.Right) - size.Width - inset;
            int y = side == NoteDockSide.Top ? (leaveTabVisible ? tab.Bottom : work.Top) + inset : tab.Top;
            // The HWND is already at the target DPI. Only shrink dimensions that no longer fit.
            return NotePlacement.RestoreBounds(new DrawingRectangle(new DrawingPoint(x, y), size), work, 0, 0);
        }

        internal void ShowWindowBeside(Window window, bool leaveTabVisible = false)
        {
            if (window.IsVisible) return;
            MoveNoteBeside(window, leaveTabVisible);
            bool activateOnShow = window.ShowActivated;
            window.ShowActivated = false;
            try { window.Show(); }
            finally { window.ShowActivated = activateOnShow; }
        }

        internal static (NoteDockSide Side, DrawingRectangle Work)? FindDockTarget(DrawingPoint cursor, DrawingRectangle noteBounds, DrawingPoint travel,
            DrawingRectangle screen, DrawingRectangle work, IEnumerable<DrawingRectangle> displays, int threshold)
        {
            if (!work.Contains(cursor)) return null;
            int fromTop = cursor.Y - work.Top;
            int fromLeft = cursor.X - work.Left;
            int fromRight = work.Right - 1 - cursor.X;
            bool nearTop = fromTop <= threshold && fromTop <= Math.Min(fromLeft, fromRight);
            NoteDockSide? side = nearTop ? NoteDockSide.Top : (NoteDockSide?)null;

            int sideways = Math.Abs(travel.X);
            if (sideways >= Math.Max(1, threshold / 3) && (!nearTop || sideways >= Math.Abs(travel.Y)) &&
                noteBounds.Width < work.Width && noteBounds.IntersectsWith(work))
            {
                if (travel.X < 0 && noteBounds.Left - work.Left <= threshold) side = NoteDockSide.Left;
                if (travel.X > 0 && work.Right - noteBounds.Right <= threshold) side = NoteDockSide.Right;
            }

            if (!side.HasValue) return null;
            var exposed = ExposedEdge(side.Value, cursor, screen, work, displays);
            return exposed.IsEmpty ? null : (side.Value, exposed);
        }

        // Only the uninterrupted outer edge containing the pointer is usable. A tab
        // must never straddle a passage to another screen or jump across it to fit.
        private static DrawingRectangle ExposedEdge(NoteDockSide side, DrawingPoint cursor,
            DrawingRectangle screen, DrawingRectangle work, IEnumerable<DrawingRectangle> displays)
        {
            bool top = side == NoteDockSide.Top;
            int position = top ? cursor.X : cursor.Y;
            int start = top ? work.Left : work.Top;
            int end = top ? work.Right : work.Bottom;
            foreach (var other in displays)
            {
                bool touches = side switch
                {
                    NoteDockSide.Top => other.Bottom == screen.Top,
                    NoteDockSide.Left => other.Right == screen.Left,
                    _ => other.Left == screen.Right
                };
                if (!touches) continue;
                int from = top ? other.Left : other.Top;
                int to = top ? other.Right : other.Bottom;
                if (to <= position) start = Math.Max(start, to);
                else if (from > position) end = Math.Min(end, from);
                else return DrawingRectangle.Empty;
            }
            return top ? DrawingRectangle.FromLTRB(start, work.Top, end, work.Bottom)
                : DrawingRectangle.FromLTRB(work.Left, start, work.Right, end);
        }

        internal static DrawingRectangle? FindTabBounds(NoteDockSide side, DrawingRectangle work, DrawingPoint cursor,
            DrawingSize tabSize, int gap, IEnumerable<DrawingRectangle> occupied)
        {
            if (tabSize.Width <= 0 || tabSize.Height <= 0 || tabSize.Width > work.Width || tabSize.Height > work.Height) return null;
            bool horizontal = side == NoteDockSide.Top;
            int length = horizontal ? tabSize.Width : tabSize.Height;
            int min = horizontal ? work.Left : work.Top;
            int max = (horizontal ? work.Right : work.Bottom) - length;
            int preferred = Clamp((horizontal ? cursor.X : cursor.Y) - length / 2, min, max);
            int across = side == NoteDockSide.Right ? work.Right - tabSize.Width : work.Left;
            var obstacles = occupied.Select(rect => DrawingRectangle.Inflate(rect, gap, gap)).ToArray();
            var candidates = new HashSet<int> { preferred, min, max };
            foreach (var obstacle in obstacles)
            {
                candidates.Add(Clamp((horizontal ? obstacle.Left : obstacle.Top) - length, min, max));
                candidates.Add(Clamp(horizontal ? obstacle.Right : obstacle.Bottom, min, max));
            }
            foreach (int slot in candidates.OrderBy(value => Math.Abs(value - preferred)).ThenBy(value => value))
            {
                var bounds = new DrawingRectangle(horizontal ? slot : across, horizontal ? work.Top : slot, tabSize.Width, tabSize.Height);
                if (!obstacles.Any(bounds.IntersectsWith)) return bounds;
            }
            return null;
        }

        internal static DrawingRectangle? FindDraggedTabBounds(NoteDockSide side, DrawingRectangle work, DrawingRectangle start,
            DrawingPoint travel, int gap, IEnumerable<DrawingRectangle> occupied)
        {
            var center = new DrawingPoint(start.Left + start.Width / 2 + travel.X, start.Top + start.Height / 2 + travel.Y);
            return FindTabBounds(side, work, center, start.Size, gap, occupied);
        }

        private static int Scale(double value, double factor) => Math.Max(1, (int)Math.Round(value * factor));

        private static int Clamp(int value, int min, int max) => Math.Max(min, Math.Min(value, max));

        private static ControlTemplate CreateTabButtonTemplate()
        {
            var hitArea = new FrameworkElementFactory(typeof(Border));
            hitArea.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter), "Caption");
            presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            hitArea.AppendChild(presenter);
            var template = new ControlTemplate(typeof(Button)) { VisualTree = hitArea };
            var pressed = new Trigger { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
            pressed.Setters.Add(new Setter(OpacityProperty, 0.75d, "Caption"));
            template.Triggers.Add(pressed);
            return template;
        }
    }
}
