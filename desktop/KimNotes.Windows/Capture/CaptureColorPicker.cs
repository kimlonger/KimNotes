using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using KimNotes.Windows.Presentation;
using static KimNotes.Windows.Capture.CaptureToolbar;

namespace KimNotes.Windows.Capture
{
    internal sealed class CaptureColorPicker : WindowFrame
    {
        private const int PreviewWidth = 110, PreviewHeight = 60;
        private static readonly Brush Ink = Paint(32, 43, 54);
        private static readonly Brush ActionInk = Paint(44, 103, 178);
        private readonly CapturePixelLens lens = new CapturePixelLens();
        // Crop the lens around its center so the smaller preview keeps the same pixel magnification.
        private readonly TranslateTransform lensOffset = new TranslateTransform(
            1 + (PreviewWidth - CapturePixelLens.Side) / 2.0, 1 + (PreviewHeight - CapturePixelLens.Side) / 2.0);
        private readonly Geometry clip = new CombinedGeometry(GeometryCombineMode.Union,
            new RectangleGeometry(new Rect(1, 1, PreviewWidth, PreviewHeight), 7, 7),
            new RectangleGeometry(new Rect(1, PreviewHeight - 6, PreviewWidth, 7)));
        private readonly Border swatch;
        private readonly TextBlock hex;
        private readonly TextBlock hint;
        private readonly StackPanel actions;
        private readonly Button copyHex;
        private Color? sample;
        private int revision;

        internal bool Locked { get; private set; }

        internal CaptureColorPicker(Func<string, Task<bool>> copy, Action retry, Action exit)
        {
            Background = Brushes.White;
            BorderBrush = DesktopCardTheme.LightWindowEdge;
            CornerRadius = new CornerRadius(8);
            Padding = new Thickness(0, PreviewHeight, 0, 2);
            UseLayoutRounding = SnapsToDevicePixels = true;
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
            AutomationProperties.SetName(this, "取色放大镜");
            var panel = new StackPanel { Width = PreviewWidth };
            Child = panel;
            panel.Children.Add(new Border { Height = 1, Background = Divider });
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Height = 26
            };
            panel.Children.Add(row);
            swatch = new Border
            {
                Width = 13, Height = 13, CornerRadius = new CornerRadius(3),
                BorderBrush = CaptureAnnotationDocument.CreateInk(Color.FromArgb(48, 32, 43, 54)),
                BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(swatch);
            hex = new TextBlock
            {
                Foreground = Ink, FontSize = 12.5, FontFamily = new FontFamily("Segoe UI"),
                FontWeight = FontWeights.SemiBold
            };
            row.Children.Add(new Viewbox
            {
                Child = hex, StretchDirection = StretchDirection.DownOnly, MaxWidth = 51,
                Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center
            });
            copyHex = ActionButton("复制", 38);
            AutomationProperties.SetName(copyHex, "复制 HEX 色值");
            copyHex.Click += async (sender, args) =>
            {
                if (!Locked || !sample.HasValue) return;
                int request = ++revision;
                bool copied = await copy(hex.Text);
                if (request == revision) copyHex.Content = copied ? "已复制" : "重试";
            };
            row.Children.Add(copyHex);
            panel.Children.Add(new Border { Height = 1, Background = Divider, Margin = new Thickness(6, 0, 6, 1) });
            var footer = new Grid { Height = 22 };
            panel.Children.Add(footer);
            hint = new TextBlock
            {
                Text = "单击锁定 · 右键退出", FontSize = 11.5, Foreground = Icon,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            footer.Children.Add(hint);
            actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            var again = ActionButton("重新取色", 60);
            again.Click += (sender, args) => retry();
            actions.Children.Add(again);
            actions.Children.Add(new Border { Width = 1, Height = 12, Background = Outline });
            var close = ActionButton("退出", 42);
            close.ToolTip = "退出取色 (Esc)";
            close.Click += (sender, args) => exit();
            actions.Children.Add(close);
            footer.Children.Add(actions);
            SetLocked(false);
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (!sample.HasValue) return;
            dc.PushClip(clip);
            dc.PushTransform(lensOffset);
            lens.Draw(dc, swatch.Background);
            dc.Pop();
            dc.Pop();
        }

        private static Button ActionButton(string label, double width) => new Button
        {
            Content = label, Width = width, Height = 22, Foreground = ActionInk,
            Template = ButtonChrome, Focusable = false, Cursor = Cursors.Hand,
            FontSize = 11.5, FontFamily = new FontFamily("Microsoft YaHei UI")
        };

        private void SetLocked(bool locked)
        {
            revision++;
            Locked = copyHex.IsEnabled = locked;
            copyHex.Content = "复制";
            copyHex.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
            actions.Visibility = locked ? Visibility.Visible : Visibility.Hidden;
            hint.Visibility = locked ? Visibility.Hidden : Visibility.Visible;
        }

        internal void Reset()
        {
            sample = null;
            SetLocked(false);
        }

        internal void Update(BitmapSource image, Point point, bool pick)
        {
            if (Locked && !pick) return;
            var color = lens.Sample(image, (int)point.X, (int)point.Y);
            if (sample != color)
            {
                sample = color;
                swatch.Background = CaptureAnnotationDocument.CreateInk(color);
                hex.Text = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
                InvalidateVisual();
            }
            if (pick) SetLocked(true);
        }
    }
}
