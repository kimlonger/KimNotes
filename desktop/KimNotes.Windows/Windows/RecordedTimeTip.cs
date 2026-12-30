using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace KimNotes.Windows.Presentation
{
    internal static class RecordedTimeTip
    {
        internal static RoundedToolTip Create(IEnumerable<(string Label, DateTime? Value)> rows)
        {
            var times = new Grid { MaxWidth = 320 };
            times.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            times.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            foreach (var (label, value) in rows)
            {
                int row = times.RowDefinitions.Count;
                times.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                double top = row == 0 ? 0 : 3;
                var name = Cell(label, DesktopCardTheme.Icon, new Thickness(0, top, 10, 0));
                var time = Cell(Format(value), DesktopCardTheme.Ink, new Thickness(0, top, 0, 0));
                Grid.SetRow(name, row);
                Grid.SetRow(time, row);
                Grid.SetColumn(time, 1);
                times.Children.Add(name);
                times.Children.Add(time);
            }

            var tip = new RoundedToolTip { Content = times, Padding = new Thickness(10, 7, 10, 7) };
            DesktopCardTheme.UseOn(tip);
            tip.SetResourceReference(Control.BackgroundProperty, DesktopCardTheme.Surface);
            tip.SetResourceReference(Control.BorderBrushProperty, DesktopCardTheme.Line);
            tip.SetResourceReference(Control.ForegroundProperty, DesktopCardTheme.Ink);
            return tip;
        }

        internal static string Format(DateTime? value)
        {
            if (value.GetValueOrDefault() == default) return "未记录";
            DateTime local = value.Value.Kind == DateTimeKind.Utc ? value.Value.ToLocalTime() : value.Value;
            string format = local.Year == DateTime.Today.Year ? "M'月'd'日' HH:mm" : "yyyy'年'M'月'd'日' HH:mm";
            return local.ToString(format, CultureInfo.InvariantCulture);
        }

        private static TextBlock Cell(string value, string inkResource, Thickness margin)
        {
            var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, Margin = margin };
            text.SetResourceReference(TextBlock.ForegroundProperty, inkResource);
            return text;
        }
    }
}
