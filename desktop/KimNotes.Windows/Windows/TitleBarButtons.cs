using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace KimNotes.Windows.Presentation
{
    internal static class TitleBarButtons
    {
        private static readonly ResourceDictionary Styles = new ResourceDictionary
        {
            Source = new Uri("/KimNotes.WpfPreview;component/Themes/NoteStyles.xaml", UriKind.Relative)
        };

        internal static Geometry PinnedGeometry => (Geometry)Styles["NoteIcon.Pinned"];

        internal static Button CreateClose(Action close) =>
            CreateAction("NoteIcon.Close", "关闭", "WindowCloseButton", close);

        internal static Button CreateAdd(string name, Action add) =>
            CreateAction("NoteIcon.Add", name, "WindowAddButton", add);

        private static Button CreateAction(string icon, string name, string automationId, Action run)
        {
            var button = new Button { Style = (Style)Styles["NoteToolButton"], Content = Styles[icon] };
            Configure(button, name, automationId);
            button.Click += (sender, args) => run();
            return button;
        }

        internal static ToggleButton CreatePin(string name)
        {
            var button = new ToggleButton { Style = (Style)Styles["NotePinButton"] };
            Configure(button, name, "WindowPinButton");
            return button;
        }

        private static void Configure(ButtonBase button, string name, string automationId)
        {
            button.VerticalAlignment = VerticalAlignment.Center;
            button.ToolTip = name;
            AutomationProperties.SetName(button, name);
            AutomationProperties.SetAutomationId(button, automationId);
        }
    }
}
