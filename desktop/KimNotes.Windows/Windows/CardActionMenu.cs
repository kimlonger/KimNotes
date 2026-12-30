using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Shapes;

namespace KimNotes.Windows.Presentation
{
    internal static class CardActionMenu
    {
        private static ResourceDictionary Styles => KimNotes.Windows.Runtime.DesktopTrayMenu.Styles;

        internal static ContextMenu Create(FrameworkElement anchor, string accessibleName, bool anchorBelow = true)
        {
            var menu = new ContextMenu
            {
                PlacementTarget = anchor, StaysOpen = false,
                MinWidth = 101, Style = (Style)Styles["TrayPopup"]
            };
            DesktopCardTheme.UseOn(menu);
            if (anchorBelow)
            {
                menu.Placement = PlacementMode.Custom;
                menu.CustomPopupPlacementCallback = PlaceBelowAnchor;
            }
            AutomationProperties.SetName(menu, accessibleName);
            return menu;
        }

        internal static MenuItem Item(string label, UIElement icon, Action action, bool danger = false)
        {
            var item = CreateItem(label, icon, danger);
            item.Click += (sender, args) => action();
            return item;
        }

        internal static MenuItem Item(string label, UIElement icon, ICommand command, bool danger = false)
        {
            var item = CreateItem(label, icon, danger);
            item.Command = command;
            return item;
        }

        private static MenuItem CreateItem(string label, UIElement icon, bool danger)
        {
            var item = new MenuItem
            {
                MinHeight = 24, FontSize = 12,
                Style = (Style)Styles[danger ? "TrayDangerCommand" : "TrayCommand"]
            };
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            if (icon != null)
            {
                BindIcon(item, icon);
                content.Children.Add(new Border { Child = icon, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            }
            content.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            item.Header = content;
            AutomationProperties.SetName(item, label);
            return item;
        }

        internal static void BindIcon(MenuItem item, UIElement icon)
        {
            void Apply(Shape shape)
            {
                shape.SetBinding(shape.ReadLocalValue(Shape.StrokeProperty) != DependencyProperty.UnsetValue
                    ? Shape.StrokeProperty : Shape.FillProperty,
                    new Binding(nameof(Control.Foreground)) { Source = item });
            }
            if (icon is Shape direct) Apply(direct);
            else if (icon is Viewbox box && box.Child is Shape path) Apply(path);
            else if (icon is Viewbox wrapper && wrapper.Child is Panel drawing)
                foreach (var shape in drawing.Children.OfType<Shape>()) Apply(shape);
        }

        private static CustomPopupPlacement[] PlaceBelowAnchor(Size popup, Size anchor, Point offset)
        {
            const int gap = 3;
            double x = anchor.Width - popup.Width + offset.X;
            return new[]
            {
                new CustomPopupPlacement(new Point(x, anchor.Height + gap + offset.Y), PopupPrimaryAxis.Horizontal),
                new CustomPopupPlacement(new Point(x, -popup.Height - gap + offset.Y), PopupPrimaryAxis.Horizontal)
            };
        }
    }
}
