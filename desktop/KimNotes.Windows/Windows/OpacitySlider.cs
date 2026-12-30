using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using KimNotes.utils;

namespace KimNotes.Windows.Presentation
{
    /// <summary>
    /// 轻量级圆角百分比滑块，支持点击跳转、拖拽实时预览、滚轮与键盘微调。
    /// </summary>
    internal sealed class OpacitySlider : Grid
    {
        private const double ControlHeight = 20;
        private const double TrackHeight = 4;
        private const double ThumbSize = 13;
        private const double ThumbRadius = ThumbSize / 2;
        private const double HaloSize = 21;
        private const double HaloRadius = HaloSize / 2;
        private const int StepSize = 5;

        private readonly Border inactiveTrack;
        private readonly Border activeTrack;
        private readonly Canvas thumbLayer;
        private readonly Border halo;
        private readonly Border thumb;

        private int minimum = InitConfig.MinNoteBackgroundOpacity;
        private int maximum = InitConfig.MaxNoteBackgroundOpacity;
        private int currentValue = InitConfig.DefaultNoteBackgroundOpacity;
        private bool isDragging;

        internal event Action<int> ValueChanged;
        internal event Action<int> ValueCommitted;

        public int Minimum
        {
            get => minimum;
            set
            {
                minimum = value;
                if (maximum < minimum) maximum = minimum;
                SetValueSilent(currentValue);
            }
        }

        public int Maximum
        {
            get => maximum;
            set
            {
                maximum = Math.Max(minimum, value);
                SetValueSilent(currentValue);
            }
        }

        public int Value
        {
            get => currentValue;
            set => UpdateValue(value, notifyChange: true, commit: false);
        }

        internal OpacitySlider()
        {
            Height = ControlHeight;
            MinWidth = 80;
            Focusable = true;
            FocusVisualStyle = null;
            Cursor = Cursors.Hand;
            Background = Brushes.Transparent;
            AutomationProperties.SetItemStatus(this, currentValue.ToString(CultureInfo.InvariantCulture) + "%");

            var trackBox = new Grid
            {
                Height = TrackHeight,
                Margin = new Thickness(ThumbRadius, 0, ThumbRadius, 0),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            inactiveTrack = new Border
            {
                Height = TrackHeight,
                CornerRadius = new CornerRadius(TrackHeight / 2),
                Opacity = 0.45
            };
            activeTrack = new Border
            {
                Height = TrackHeight,
                CornerRadius = new CornerRadius(TrackHeight / 2),
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = 0
            };
            trackBox.Children.Add(inactiveTrack);
            trackBox.Children.Add(activeTrack);
            Children.Add(trackBox);

            thumbLayer = new Canvas
            {
                IsHitTestVisible = false,
                UseLayoutRounding = false,
                SnapsToDevicePixels = false
            };
            halo = new Border
            {
                Width = HaloSize,
                Height = HaloSize,
                CornerRadius = new CornerRadius(HaloRadius),
                Opacity = 0.16,
                Visibility = Visibility.Hidden
            };
            thumb = new Border
            {
                Width = ThumbSize,
                Height = ThumbSize,
                CornerRadius = new CornerRadius(ThumbRadius),
                BorderThickness = new Thickness(2)
            };
            thumbLayer.Children.Add(halo);
            thumbLayer.Children.Add(thumb);
            Children.Add(thumbLayer);

            SizeChanged += (sender, args) => LayoutThumb();
            MouseEnter += (sender, args) => UpdateHalo();
            MouseLeave += (sender, args) => UpdateHalo();
            GotKeyboardFocus += (sender, args) => UpdateHalo();
            LostKeyboardFocus += (sender, args) => UpdateHalo();
        }

        internal void ApplyBrushes(Brush accent, Brush track, Brush thumbFill)
        {
            ClearResourceReferences();
            activeTrack.Background = accent;
            inactiveTrack.Background = track;
            halo.Background = accent;
            thumb.BorderBrush = accent;
            thumb.Background = thumbFill;
        }

        internal void UseSettingsTheme()
        {
            ClearResourceReferences();
            activeTrack.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsAccent);
            inactiveTrack.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsLine);
            halo.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsAccent);
            thumb.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsAccent);
            thumb.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsGroup);
        }

        internal void SetValueSilent(int next) => UpdateValue(next, notifyChange: false, commit: false);

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            Focus();
            CaptureMouse();
            isDragging = true;
            UpdateHalo();
            UpdateValue(ValueFromPosition(e.GetPosition(this).X), notifyChange: true, commit: false);
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!isDragging || e.LeftButton != MouseButtonState.Pressed) return;
            UpdateValue(ValueFromPosition(e.GetPosition(this).X), notifyChange: true, commit: false);
            e.Handled = true;
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (!isDragging) return;
            int finalValue = ValueFromPosition(e.GetPosition(this).X);
            isDragging = false;
            if (IsMouseCaptured) ReleaseMouseCapture();
            UpdateHalo();
            UpdateValue(finalValue, notifyChange: true, commit: true);
            e.Handled = true;
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            if (!isDragging) return;
            isDragging = false;
            UpdateHalo();
            ValueCommitted?.Invoke(currentValue);
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            base.OnMouseWheel(e);
            if (e.Delta == 0) return;
            int next = currentValue + (e.Delta > 0 ? StepSize : -StepSize);
            UpdateValue(next, notifyChange: true, commit: true);
            e.Handled = true;
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);
            int? target = e.Key switch
            {
                Key.Left or Key.Down => currentValue - StepSize,
                Key.Right or Key.Up => currentValue + StepSize,
                Key.Home => minimum,
                Key.End => maximum,
                _ => null
            };
            if (!target.HasValue) return;
            e.Handled = true;
            UpdateValue(target.Value, notifyChange: true, commit: true);
        }

        private void ClearResourceReferences()
        {
            activeTrack.ClearValue(Border.BackgroundProperty);
            inactiveTrack.ClearValue(Border.BackgroundProperty);
            halo.ClearValue(Border.BackgroundProperty);
            thumb.ClearValue(Border.BorderBrushProperty);
            thumb.ClearValue(Border.BackgroundProperty);
        }

        private int Clamp(int value) => Math.Max(minimum, Math.Min(maximum, value));

        private int ValueFromPosition(double x)
        {
            double travel = Math.Max(1, ActualWidth - ThumbSize);
            double ratio = Math.Max(0, Math.Min(1, (x - ThumbRadius) / travel));
            return minimum + (int)Math.Round(ratio * (maximum - minimum));
        }

        private void UpdateValue(int next, bool notifyChange, bool commit)
        {
            int clamped = Clamp(next);
            bool changed = clamped != currentValue;
            currentValue = clamped;
            if (changed)
            {
                AutomationProperties.SetItemStatus(this, currentValue.ToString(CultureInfo.InvariantCulture) + "%");
                LayoutThumb();
                if (notifyChange) ValueChanged?.Invoke(currentValue);
            }
            if (commit) ValueCommitted?.Invoke(currentValue);
        }

        private void LayoutThumb()
        {
            double width = ActualWidth;
            if (width <= 0) width = Width > 0 ? Width : MinWidth;
            double travel = Math.Max(0, width - ThumbSize);
            int span = maximum - minimum;
            double ratio = span <= 0 ? 1 : (double)(currentValue - minimum) / span;
            double left = travel * ratio;
            double top = (ControlHeight - ThumbSize) / 2;
            activeTrack.Width = left;
            Canvas.SetLeft(thumb, left);
            Canvas.SetTop(thumb, top);
            Canvas.SetLeft(halo, left - (HaloSize - ThumbSize) / 2);
            Canvas.SetTop(halo, (ControlHeight - HaloSize) / 2);
        }

        private void UpdateHalo()
        {
            halo.Visibility = isDragging || IsMouseOver || IsKeyboardFocused ? Visibility.Visible : Visibility.Hidden;
        }
    }
}
