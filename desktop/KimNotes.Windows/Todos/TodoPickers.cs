using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using KimNotes.Windows.Presentation;
using static KimNotes.Windows.Settings.FeatureWindow;
using static KimNotes.Windows.Todos.TodoAppearance;

namespace KimNotes.Windows.Todos
{
    internal sealed class TodoCalendarPopup
    {
        private static readonly string[] DayHeaders = { "一", "二", "三", "四", "五", "六", "日" };
        private readonly Popup popup;
        private readonly TextBlock monthLabel;
        private readonly UniformGrid grid;
        private readonly Action<DateTime> onSelected;
        private DateTime selectedDate;
        private int displayYear;
        private int displayMonth;

        internal bool IsOpen => popup.IsOpen;

        internal TodoCalendarPopup(UIElement placementTarget, Action<DateTime> onSelected)
        {
            this.onSelected = onSelected;
            var root = new StackPanel();

            var header = new DockPanel { Margin = new Thickness(2, 0, 0, 6) };
            var nav = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(nav, Dock.Right);
            nav.Children.Add(NavIconButton("M15,6 L9,12 L15,18", "上个月", () => ShiftMonth(-1)));
            var todayBtn = NavTextButton("今天", SelectToday);
            todayBtn.Margin = new Thickness(2, 0, 2, 0);
            nav.Children.Add(todayBtn);
            nav.Children.Add(NavIconButton("M9,6 L15,12 L9,18", "下个月", () => ShiftMonth(1)));
            header.Children.Add(nav);

            monthLabel = Text("", Ink);
            monthLabel.FontSize = 13;
            monthLabel.FontWeight = FontWeights.SemiBold;
            header.Children.Add(monthLabel);
            root.Children.Add(header);

            var divider = new Border { Height = 1, Margin = new Thickness(0, 0, 0, 6) };
            divider.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.TodoRowSeparator);
            root.Children.Add(divider);

            var weekRow = new UniformGrid { Columns = 7, Margin = new Thickness(0, 0, 0, 4) };
            foreach (string day in DayHeaders)
            {
                var label = Text(day, Muted);
                label.FontSize = 11;
                label.HorizontalAlignment = HorizontalAlignment.Center;
                weekRow.Children.Add(label);
            }
            root.Children.Add(weekRow);

            grid = new UniformGrid { Columns = 7, Rows = 6 };
            root.Children.Add(grid);

            var frame = new Border
            {
                Width = 236,
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(9, 8, 9, 8),
                Child = root,
                UseLayoutRounding = true,
                SnapsToDevicePixels = true
            };
            frame.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.TodoCardSurface);
            frame.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.TodoCardLine);
            DesktopCardTheme.UseOn(frame);

            popup = new Popup
            {
                PlacementTarget = placementTarget,
                Placement = PlacementMode.Bottom,
                VerticalOffset = 4,
                AllowsTransparency = true,
                StaysOpen = false,
                PopupAnimation = PopupAnimation.Fade,
                Child = frame
            };
        }

        internal void Open(DateTime current)
        {
            selectedDate = current.Date;
            displayYear = selectedDate.Year;
            displayMonth = selectedDate.Month;
            Render();
            popup.IsOpen = true;
        }

        internal void Close() => popup.IsOpen = false;

        private void ShiftMonth(int delta)
        {
            var next = new DateTime(displayYear, displayMonth, 1).AddMonths(delta);
            displayYear = next.Year;
            displayMonth = next.Month;
            Render();
        }

        private void SelectToday()
        {
            var today = DateTime.Today;
            selectedDate = today;
            displayYear = today.Year;
            displayMonth = today.Month;
            popup.IsOpen = false;
            onSelected?.Invoke(today);
        }

        private void Render()
        {
            monthLabel.Text = string.Format(CultureInfo.InvariantCulture, "{0}年{1}月", displayYear, displayMonth);
            grid.Children.Clear();
            var today = DateTime.Today;
            var first = new DateTime(displayYear, displayMonth, 1);
            int offset = ((int)first.DayOfWeek + 6) % 7;
            var start = first.AddDays(-offset);

            for (int i = 0; i < 42; i++)
            {
                var date = start.AddDays(i);
                bool inMonth = date.Month == displayMonth;
                bool isSelected = date == selectedDate;
                bool isToday = date == today;

                var cell = new Button
                {
                    Content = date.Day.ToString(CultureInfo.InvariantCulture),
                    Width = 30,
                    Height = 28,
                    Margin = new Thickness(0.5),
                    FontSize = 12,
                    FontWeight = isSelected || isToday ? FontWeights.SemiBold : FontWeights.Normal,
                    Cursor = Cursors.Hand,
                    FocusVisualStyle = null,
                    Opacity = inMonth || isSelected ? 1.0 : 0.42,
                    Template = CreateCellTemplate(isSelected, isToday)
                };
                if (isSelected) cell.SetResourceReference(Control.ForegroundProperty, DesktopCardTheme.PrimaryInk);
                else if (isToday) cell.SetResourceReference(Control.ForegroundProperty, DesktopCardTheme.Accent);
                else cell.SetResourceReference(Control.ForegroundProperty, inMonth ? DesktopCardTheme.Ink : DesktopCardTheme.Icon);
                var captured = date;
                cell.Click += (sender, args) =>
                {
                    selectedDate = captured;
                    popup.IsOpen = false;
                    onSelected?.Invoke(captured);
                };
                grid.Children.Add(cell);
            }
        }

        private static Button NavIconButton(string glyph, string name, Action click)
        {
            var btn = new Button
            {
                Width = 24, Height = 24, Cursor = Cursors.Hand, FocusVisualStyle = null,
                Content = VectorIcon(glyph, Muted, 11),
                Template = CreateHoverCellTemplate(6)
            };
            AutomationProperties.SetName(btn, name);
            btn.Click += (sender, args) => click();
            return btn;
        }

        private static Button NavTextButton(string label, Action click)
        {
            var btn = new Button
            {
                Height = 25, Padding = new Thickness(6, 0, 6, 0), FontSize = 11.5, FontWeight = FontWeights.Medium,
                Cursor = Cursors.Hand, FocusVisualStyle = null, Content = label,
                Template = CreateHoverCellTemplate(6)
            };
            btn.SetResourceReference(Control.ForegroundProperty, DesktopCardTheme.Accent);
            btn.Click += (sender, args) => click();
            return btn;
        }

        private static ControlTemplate CreateCellTemplate(bool selected, bool today)
        {
            var border = new FrameworkElementFactory(typeof(Border), "Cell");
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
            border.SetValue(Border.BorderThicknessProperty, new Thickness(today && !selected ? 1 : 0));
            if (selected) border.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.Accent);
            else border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            if (today && !selected) border.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.Accent);
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(presenter);
            var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
            if (!selected)
            {
                var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
                hover.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension(DesktopCardTheme.Tint), "Cell"));
                template.Triggers.Add(hover);
            }
            return template;
        }

        internal static ControlTemplate CreateHoverCellTemplate(double radius)
        {
            var border = new FrameworkElementFactory(typeof(Border), "Cell");
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
            border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(presenter);
            var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension(DesktopCardTheme.Tint), "Cell"));
            template.Triggers.Add(hover);
            return template;
        }
    }

    internal sealed class TodoTimePickerPopup
    {
        private readonly Popup popup;
        private readonly StackPanel hourList;
        private readonly StackPanel minuteList;
        private readonly ScrollViewer hourScroll;
        private readonly ScrollViewer minuteScroll;
        private readonly Action<TimeSpan> onSelected;
        private int currentHour = 9;
        private int currentMinute = 30;

        internal bool IsOpen => popup.IsOpen;

        internal TodoTimePickerPopup(UIElement placementTarget, Action<TimeSpan> onSelected)
        {
            this.onSelected = onSelected;
            var columns = new Grid();
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            hourList = new StackPanel();
            hourScroll = CreateSlimScrollViewer(hourList, 168);
            Grid.SetColumn(hourScroll, 0);
            columns.Children.Add(hourScroll);

            var sep = new Border { Width = 1, Margin = new Thickness(3, 2, 3, 2) };
            sep.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.TodoRowSeparator);
            Grid.SetColumn(sep, 1);
            columns.Children.Add(sep);

            minuteList = new StackPanel();
            minuteScroll = CreateSlimScrollViewer(minuteList, 168);
            Grid.SetColumn(minuteScroll, 2);
            columns.Children.Add(minuteScroll);

            var frame = new Border
            {
                Width = 112,
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(5),
                Child = columns,
                UseLayoutRounding = true,
                SnapsToDevicePixels = true
            };
            frame.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.TodoCardSurface);
            frame.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.TodoCardLine);
            DesktopCardTheme.UseOn(frame);

            popup = new Popup
            {
                PlacementTarget = placementTarget,
                Placement = PlacementMode.Bottom,
                HorizontalOffset = -12,
                VerticalOffset = 4,
                AllowsTransparency = true,
                StaysOpen = false,
                PopupAnimation = PopupAnimation.Fade,
                Child = frame
            };
        }

        internal void Open(TimeSpan current)
        {
            currentHour = Math.Max(0, Math.Min(23, current.Hours));
            currentMinute = Math.Max(0, Math.Min(59, current.Minutes));
            Render();
            popup.IsOpen = true;
            hourScroll.ScrollToVerticalOffset(Math.Max(0, currentHour * 28 - 65));
            minuteScroll.ScrollToVerticalOffset(Math.Max(0, (currentMinute / 5) * 28 - 65));
        }

        internal void Close() => popup.IsOpen = false;

        private void Render()
        {
            hourList.Children.Clear();
            for (int h = 0; h < 24; h++)
            {
                int captured = h;
                hourList.Children.Add(TimeCell(h.ToString("D2", CultureInfo.InvariantCulture), h == currentHour, () =>
                {
                    currentHour = captured;
                    Render();
                    onSelected?.Invoke(new TimeSpan(currentHour, currentMinute, 0));
                }));
            }

            minuteList.Children.Clear();
            for (int m = 0; m < 60; m += 5)
            {
                int captured = m;
                minuteList.Children.Add(TimeCell(m.ToString("D2", CultureInfo.InvariantCulture), m == currentMinute, () =>
                {
                    currentMinute = captured;
                    Render();
                    onSelected?.Invoke(new TimeSpan(currentHour, currentMinute, 0));
                }));
            }
        }

        private static Button TimeCell(string label, bool selected, Action click)
        {
            var btn = new Button
            {
                Content = label,
                Height = 27,
                Margin = new Thickness(0, 0.5, 0, 0.5),
                FontSize = 12.5,
                FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
                Cursor = Cursors.Hand,
                FocusVisualStyle = null,
                Template = CreateTimeCellTemplate(selected)
            };
            btn.SetResourceReference(Control.ForegroundProperty, selected ? DesktopCardTheme.Accent : DesktopCardTheme.Ink);
            btn.Click += (sender, args) => click();
            return btn;
        }

        private static ControlTemplate CreateTimeCellTemplate(bool selected)
        {
            var border = new FrameworkElementFactory(typeof(Border), "Cell");
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            if (selected) border.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.TodoCheckDoneFill);
            else border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(presenter);
            var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
            if (!selected)
            {
                var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
                hover.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension(DesktopCardTheme.Tint), "Cell"));
                template.Triggers.Add(hover);
            }
            return template;
        }
    }
}
