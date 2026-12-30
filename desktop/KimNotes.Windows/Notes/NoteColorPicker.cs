using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using KimNotes.Windows.Presentation;
using KimNotes.Windows.Settings;

namespace KimNotes.Windows.Notes
{
    // Both settings and the inline editor commit a single RGB value on confirmation.
    internal sealed class NoteColorPicker : StackPanel
    {
        private static readonly Color[] Wheel =
            { Colors.Red, Colors.Yellow, Colors.Lime, Colors.Cyan, Colors.Blue, Colors.Magenta, Colors.Red };
        private readonly Border field = new Border { CornerRadius = new CornerRadius(5) };
        private readonly Border chip = new Border { Width = 25, Height = 25, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1) };
        private readonly TextBox code = new TextBox { Height = 26, MaxLength = 7, CharacterCasing = CharacterCasing.Upper,
            FontFamily = new FontFamily("Consolas"), FontSize = 13, VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(6, 0, 0, 0), BorderThickness = new Thickness(0), ContextMenu = null };
        private readonly Border point = Thumb(10, 10);
        private readonly Border stop = Thumb(6, 16);
        private readonly Button confirm;
        private double hue, saturation, brightness;
        private bool updating;
        internal event Action<SolidColorBrush> PreviewChanged;

        internal static LinearGradientBrush Spectrum()
        {
            var brush = new LinearGradientBrush { EndPoint = new Point(1, 0) };
            for (int i = 0; i < Wheel.Length; i++) brush.GradientStops.Add(new GradientStop(Wheel[i], i / 6d));
            brush.Freeze();
            return brush;
        }

        internal static Border PaletteIcon() => new Border
        {
            Width = 16, Height = 16, CornerRadius = new CornerRadius(4), Background = Spectrum(),
            Child = new Border { CornerRadius = new CornerRadius(4),
                Background = new LinearGradientBrush(Color.FromArgb(165, 255, 255, 255), Color.FromArgb(30, 0, 0, 0), 90) }
        };

        private static Border Thumb(double width, double height) => new Border
        {
            Width = width, Height = height, BorderBrush = Brushes.Black, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(width / 2), IsHitTestVisible = false,
            Child = new Border { BorderBrush = Brushes.White, BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(width / 2) }
        };

        internal NoteColorPicker(NoteTheme theme, Color initial, Action<string> apply, Action cancel)
        {
            AutomationProperties.SetName(this, "自选颜色");
            var ink = NoteThemeBrushes.Text(theme);
            var surface = NoteThemeBrushes.Surface(theme);
            var accent = NoteThemeBrushes.Accent(theme);
            var line = NoteThemeBrushes.Divider(theme);
            var fieldLayer = new Border { CornerRadius = field.CornerRadius,
                Background = new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), 0),
                Child = new Border { CornerRadius = field.CornerRadius,
                    Background = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, 90) } };
            field.Child = fieldLayer;
            var area = Track("饱和度与亮度", field, point, 102);
            var hueBar = Track("色相", new Border { Height = 10, CornerRadius = new CornerRadius(5), Background = Spectrum() }, stop, 18);
            hueBar.Margin = new Thickness(0, 6, 0, 6);
            Children.Add(area);
            Children.Add(hueBar);
            chip.BorderBrush = line;
            code.Foreground = code.CaretBrush = ink;
            code.Background = Brushes.Transparent;
            code.GotKeyboardFocus += (s, e) => code.SelectAll();
            AutomationProperties.SetName(code, "颜色值 #RRGGBB");
            Children.Add(new DockPanel { Children = { chip, new Border { Child = code, CornerRadius = new CornerRadius(5),
                BorderBrush = line, BorderThickness = new Thickness(1), Margin = new Thickness(7, 0, 0, 0) } } });
            var back = FeatureWindow.Button("取消", cancel);
            back.Foreground = ink;
            back.Background = surface;
            back.BorderBrush = line;
            back.Margin = new Thickness(0, 0, 4, 0);
            confirm = FeatureWindow.Button("确定", () =>
            {
                if (NoteFormatting.TryCustomInk(Value, out var chosen)) apply(NoteFormatting.Hex(chosen.Color));
            });
            confirm.Foreground = surface;
            confirm.BorderBrush = confirm.Background = accent;
            confirm.Margin = new Thickness(4, 0, 0, 0);
            Children.Add(new UniformGrid { Rows = 1, Margin = new Thickness(0, 8, 0, 0), Children = { back, confirm } });
            code.TextChanged += (s, e) =>
            {
                if (updating) return;
                confirm.IsEnabled = NoteFormatting.TryCustomInk(Value, out var chosen);
                if (confirm.IsEnabled) SetFromRgb(chosen.Color, false);
                else PreviewChanged?.Invoke(null);
            };
            code.KeyDown += (s, e) =>
            {
                if (e.Key != Key.Enter || !confirm.IsEnabled) return;
                e.Handled = true;
                confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, confirm));
            };
            KeyDown += (s, e) => { if (e.Key == Key.Escape) { e.Handled = true; cancel(); } };
            SetFromRgb(initial, true);
        }

        private string Value => code.Text.Length == 6 && !code.Text.StartsWith("#", StringComparison.Ordinal)
            ? "#" + code.Text : code.Text;

        private Grid Track(string label, Border fill, Border thumb, double height)
        {
            var overlay = new Canvas { Background = Brushes.Transparent, Focusable = true, Cursor = Cursors.Cross, Children = { thumb } };
            AutomationProperties.SetName(overlay, label);
            void Move(Point p)
            {
                double x = Clamp(p.X / Math.Max(1, overlay.ActualWidth));
                if (thumb == stop) hue = x;
                else { saturation = x; brightness = Clamp(1 - p.Y / height); }
                Refresh();
            }
            overlay.MouseLeftButtonDown += (s, e) =>
            {
                overlay.Focus();
                overlay.CaptureMouse();
                Move(e.GetPosition(overlay));
                e.Handled = true;
            };
            overlay.MouseMove += (s, e) => { if (overlay.IsMouseCaptured) Move(e.GetPosition(overlay)); };
            overlay.MouseLeftButtonUp += (s, e) => { overlay.ReleaseMouseCapture(); e.Handled = true; };
            overlay.KeyDown += (s, e) =>
            {
                double step = e.Key == Key.Left || e.Key == Key.Down ? -.01 :
                    e.Key == Key.Right || e.Key == Key.Up ? .01 : 0;
                if (step == 0) return;
                if (thumb == stop) hue = Clamp(hue + step);
                else if (e.Key == Key.Left || e.Key == Key.Right) saturation = Clamp(saturation + step);
                else brightness = Clamp(brightness + step);
                Refresh();
                e.Handled = true;
            };
            overlay.SizeChanged += (s, e) => PositionMarkers();
            return new Grid { Height = height, Children = { fill, overlay } };
        }

        private static double Clamp(double value) => Math.Min(1, Math.Max(0, value));

        private void SetFromRgb(Color color, bool setCode)
        {
            var rgb = System.Drawing.Color.FromArgb(color.R, color.G, color.B);
            int max = Math.Max(color.R, Math.Max(color.G, color.B));
            int min = Math.Min(color.R, Math.Min(color.G, color.B));
            if (max != min) hue = rgb.GetHue() / 360d;
            saturation = max == 0 ? 0 : 1 - (double)min / max;
            brightness = max / 255d;
            Refresh(setCode);
        }

        private void PositionMarkers()
        {
            Canvas.SetLeft(point, field.ActualWidth * saturation - point.Width / 2);
            Canvas.SetTop(point, field.ActualHeight * (1 - brightness) - point.Height / 2);
            Canvas.SetLeft(stop, field.ActualWidth * hue - stop.Width / 2);
            Canvas.SetTop(stop, 1);
        }

        private void Refresh(bool setCode = true)
        {
            int i = Math.Min(5, (int)(hue * 6));
            Color a = Wheel[i], b = Wheel[i + 1];
            double part = hue * 6 - i;
            byte Channel(byte x, byte y, double s, double v) =>
                (byte)Math.Round(v * (255 * (1 - s) + s * (x + (y - x) * part)));
            Color Mix(double s, double v) => Color.FromRgb(Channel(a.R, b.R, s, v), Channel(a.G, b.G, s, v), Channel(a.B, b.B, s, v));
            var bg = new SolidColorBrush(Mix(1, 1));
            bg.Freeze();
            field.Background = bg;
            Color chosen = Mix(saturation, brightness);
            var brush = new SolidColorBrush(chosen);
            brush.Freeze();
            chip.Background = brush;
            PositionMarkers();
            PreviewChanged?.Invoke(brush);
            if (!setCode) return;
            updating = true;
            code.Text = NoteFormatting.Hex(chosen);
            updating = false;
            confirm.IsEnabled = true;
        }
    }
}
