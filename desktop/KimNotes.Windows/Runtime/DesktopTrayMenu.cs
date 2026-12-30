using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using KimNotes.Windows.Presentation;

namespace KimNotes.Windows.Runtime
{
    internal static class DesktopTrayMenu
    {
        internal static readonly ResourceDictionary Styles = new ResourceDictionary
        {
            Source = new Uri("/KimNotes.WpfPreview;component/Themes/DesktopTrayMenu.xaml", UriKind.Relative)
        };

        static DesktopTrayMenu()
        {
            // WPF creates its own context menus for text fields and scrollbars on demand.
            // Style the existing commands so focus, shortcuts and enabled states stay native.
            EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent,
                new RoutedEventHandler(StyleDefaultMenu));
        }

        private static void StyleDefaultMenu(object sender, RoutedEventArgs args)
        {
            var menu = (ContextMenu)sender;
            if (menu.Style != null || !(menu.PlacementTarget is TextBoxBase ||
                menu.PlacementTarget is PasswordBox || menu.PlacementTarget is ScrollBar)) return;
            menu.Style = (Style)Styles["TrayPopup"];
            DesktopCardTheme.UseOn(menu);
            foreach (var entry in menu.Items)
            {
                if (entry is MenuItem item && item.Style == null && !item.HasItems)
                    item.Style = (Style)Styles["TrayCommand"];
                else if (entry is Separator separator && separator.Style == null)
                    separator.Style = (Style)Styles["TraySeparator"];
            }
        }

        internal static ContextMenu Create(params (string Label, Action Run)[] actions) => CreateGrouped(actions);

        internal static ContextMenu CreateGrouped(params (string Label, Action Run)[][] groups)
        {
            var menu = new ContextMenu { StaysOpen = false, Placement = PlacementMode.MousePoint, Style = (Style)Styles["TrayPopup"] };
            DesktopCardTheme.UseOn(menu);
            foreach (var group in groups)
            {
                if (group.Length == 0) continue;
                if (menu.Items.Count > 0)
                    menu.Items.Add(new Separator { Style = (Style)Styles["TraySeparator"] });
                foreach (var action in group)
                {
                    var item = new MenuItem { Header = action.Label, Style = (Style)Styles["TrayCommand"] };
                    item.Click += (sender, args) => action.Run();
                    menu.Items.Add(item);
                }
            }
            return menu;
        }
    }
}
