using System.Windows.Controls;
using System.Windows.Input;
using KimNotes.Windows.Presentation;
using static KimNotes.Windows.Notes.NoteCatalogVisuals;

namespace KimNotes.Windows.Notes
{
    internal static class NoteCatalogMenu
    {
        internal static ContextMenu Create(Button anchor, NoteTheme theme, ICommand open, ICommand versions, ICommand delete)
        {
            var menu = CardActionMenu.Create(anchor, "便签操作");
            var colors = NoteThemeBrushes.CardColors(theme);
            bool dark = NoteThemeBrushes.IsDark(theme);

            menu.MinWidth = 116;
            menu.Resources["TraySurface"] = NoteThemeBrushes.Surface(theme);
            menu.Resources["TrayText"] = colors.Text;
            menu.Resources["TrayBorder"] = colors.Divider;
            menu.Resources[DesktopCardTheme.WindowEdge] = DesktopCardTheme.WindowEdgeFor(theme);
            menu.Resources["TrayHover"] = colors.Accent;
            menu.Resources[DesktopCardTheme.PrimaryInk] = DesktopCardTheme.PrimaryInkFor(dark);
            menu.Resources[DesktopCardTheme.Danger] = CardWindow.Brush(dark ? "#FFB7B0" : "#8D2727");

            menu.Items.Add(CardActionMenu.Item("打开便签", Icon(Open, size: 12), open));
            menu.Items.Add(CardActionMenu.Item("历史版本", Icon(History, size: 12), versions));
            menu.Items.Add(CardActionMenu.Item("删除便签", Icon(Delete, size: 12), delete, danger: true));
            foreach (MenuItem item in menu.Items) item.MinHeight = 26;
            return menu;
        }
    }
}
