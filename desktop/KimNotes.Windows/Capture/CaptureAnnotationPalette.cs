using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using KimNotes.Windows.Presentation;
using DrawingPoint = System.Drawing.Point;
using DrawingRect = System.Drawing.Rectangle;
using DrawingSize = System.Drawing.Size;

namespace KimNotes.Windows.Capture
{
    internal sealed class CaptureAnnotationPalette : Window, ISoftwareSurfaceWindow
    {
        private readonly CaptureAnnotationOptions options = new CaptureAnnotationOptions();
        private CaptureToolbar toolbar;
        private Button anchor;
        private HwndSource source;
        private DrawingRect positioned;
        private IReadOnlyList<CaptureDisplay> displays;
        private DrawingRect toolbarBounds;

        internal CaptureAnnotationPalette(Window owner, Action<CaptureAnnotationStyle> apply)
        {
            MemoryReclaimer.TrackWindow(this);
            Owner = owner;
            Title = "标注选项";
            WindowStyle = WindowStyle.None;
            WindowStartupLocation = WindowStartupLocation.Manual;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            Width = Height = 1;
            Content = options;
            options.Changed += apply;
        }

        internal void Present(CaptureToolbar tools, CaptureTool tool, CaptureAnnotationStyle style)
        {
            options.Bind(tool, style);
            toolbar = tools;
            anchor = tools.GetToolButton(tool);
            Content = options;
            Title = "标注选项";
            if (Position() && !IsVisible) Show();
        }

        internal void BeginPicking(CaptureToolbar tools, CaptureColorPicker picker)
        {
            anchor = null;
            Content = picker;
            Title = "取色";
            displays = CaptureScreen.GetDisplays();
            if (!tools.IsArrangeValid) tools.UpdateLayout();
            toolbarBounds = ScreenBounds(tools);
        }

        internal void FollowPointer(DrawingPoint cursor)
        {
            var area = CaptureScreen.DisplayNear(cursor, displays).WorkArea;
            var size = IsVisible ? positioned.Size : MeasurePanel(area);
            var dpi = source.CompositionTarget.TransformToDevice;
            var bounds = PlacePicker(cursor, size, area, toolbarBounds, dpi.M11);
            ApplyBounds(bounds);
            if (!IsVisible) Show();
        }

        private static DrawingRect PlacePicker(DrawingPoint cursor, DrawingSize size, DrawingRect area,
            DrawingRect tools, double scale)
        {
            int X(bool left) => area.Left + (int)Math.Round(CapturePixelLens.Place(
                cursor.X - area.Left, size.Width, area.Width, left, scale));
            int Y(bool above) => area.Top + (int)Math.Round(CapturePixelLens.Place(
                cursor.Y - area.Top, size.Height, area.Height, above, scale));
            var bounds = new DrawingRect(X(false), Y(false), size.Width, size.Height);
            if (bounds.IntersectsWith(tools)) bounds.Y = Y(true);
            if (bounds.IntersectsWith(tools)) bounds.X = X(true);
            return bounds;
        }

        internal void Follow()
        {
            if (IsVisible) Position();
        }

        internal void Detach()
        {
            toolbar = null;
            anchor = null;
            displays = null;
            Content = options;
        }

        internal void SetTextStyle(CaptureAnnotationStyle style) => options.Bind(CaptureTool.Text, style);

        private bool Position()
        {
            if (anchor == null || PresentationSource.FromVisual(anchor) == null) return false;
            if (!anchor.IsArrangeValid) toolbar.UpdateLayout();
            var button = ScreenBounds(anchor);
            var bar = ScreenBounds(toolbar);
            if (button.Width == 0 || button.Height == 0 || bar.Width == 0 || bar.Height == 0) return false;

            var center = new DrawingPoint(button.Left + button.Width / 2, button.Top + button.Height / 2);
            var workArea = CaptureScreen.DisplayNear(center, CaptureScreen.GetDisplays()).WorkArea;
            var size = MeasurePanel(workArea);
            var dpi = source.CompositionTarget.TransformToDevice;
            ApplyBounds(Place(button, bar, size, workArea, (int)Math.Round(4 * dpi.M22)));
            return true;
        }

        private DrawingSize MeasurePanel(DrawingRect workArea)
        {
            if (source == null)
            {
                CaptureScreen.Position(this, new DrawingRect(workArea.Left, workArea.Top, 1, 1));
                source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
                source.DpiChanged += (sender, args) => args.Handled = true;
                source.AddHook(HandleMessage);
            }

            var dpi = source.CompositionTarget.TransformToDevice;
            double available = workArea.Width / dpi.M11;
            var panel = (FrameworkElement)Content;
            panel.MaxWidth = available;
            panel.Measure(new Size(available, double.PositiveInfinity));
            return new DrawingSize(
                Math.Min(workArea.Width, (int)Math.Ceiling(panel.DesiredSize.Width * dpi.M11)),
                Math.Min(workArea.Height, (int)Math.Ceiling(panel.DesiredSize.Height * dpi.M22)));
        }

        private IntPtr HandleMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // Fast pointer movement can cross the previous frame. Only a locked sample takes clicks.
            if (message == 0x0084 && Content is CaptureColorPicker picker && !picker.Locked)
            {
                handled = true;
                return new IntPtr(-1); // WM_NCHITTEST / HTTRANSPARENT
            }
            return FloatingCaptureToolbar.HandleMessage(window, message, wParam, lParam, ref handled);
        }

        private void ApplyBounds(DrawingRect bounds)
        {
            if (bounds == positioned && IsVisible) return;
            if (bounds.Size != positioned.Size)
            {
                var dpi = source.CompositionTarget.TransformToDevice;
                Width = bounds.Width / dpi.M11;
                Height = bounds.Height / dpi.M22;
            }
            if (!IsVisible || bounds.Size != positioned.Size || !CaptureScreen.Move(source.Handle, bounds.Location))
                CaptureScreen.Position(this, bounds);
            positioned = bounds;
        }

        private static DrawingRect ScreenBounds(FrameworkElement element)
        {
            var start = element.PointToScreen(new Point());
            var end = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
            return DrawingRect.FromLTRB((int)Math.Round(start.X), (int)Math.Round(start.Y),
                (int)Math.Round(end.X), (int)Math.Round(end.Y));
        }

        private static DrawingRect Place(DrawingRect anchor, DrawingRect toolbar, DrawingSize palette, DrawingRect workArea, int gap)
        {
            int left = anchor.Left + (anchor.Width - palette.Width) / 2;
            left = Math.Max(workArea.Left, Math.Min(left, workArea.Right - palette.Width));
            int below = toolbar.Bottom + gap;
            int above = toolbar.Top - gap - palette.Height;
            int top = below;
            if (below + palette.Height > workArea.Bottom && (above >= workArea.Top || toolbar.Top - workArea.Top > workArea.Bottom - toolbar.Bottom))
                top = above;
            top = Math.Max(workArea.Top, Math.Min(top, workArea.Bottom - palette.Height));
            return new DrawingRect(left, top, palette.Width, palette.Height);
        }
    }
}
