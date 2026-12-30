using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using KimNotes.Windows.Notes;
using DrawingColor = System.Drawing.Color;

namespace KimNotes.Windows.Presentation
{
    internal static class DesktopCardTheme
    {
        internal const string Chrome = "CardTheme.Chrome";
        internal const string Surface = "CardTheme.Surface";
        internal const string Field = "CardTheme.Field";
        internal const string SearchSurface = "CardTheme.SearchSurface";
        internal const string SearchBorder = "CardTheme.SearchBorder";
        internal const string Tint = "CardTheme.Tint";
        internal const string Ink = "CardTheme.Ink";
        internal const string Icon = "CardTheme.Icon";
        internal const string Line = "CardTheme.Line";
        internal const string WindowEdge = "CardTheme.WindowEdge";
        internal const string NoteEdge = "CardTheme.NoteEdge";
        internal const string Accent = "CardTheme.Accent";
        internal const string PrimaryInk = "CardTheme.PrimaryInk";
        internal const string Danger = "CardTheme.Danger";
        internal const string DangerTint = "CardTheme.DangerTint";
        internal const string Caution = "CardTheme.Caution";
        internal const string CautionTint = "CardTheme.CautionTint";
        internal const string TodoCardSurface = "CardTheme.TodoCardSurface";
        internal const string TodoCardLine = "CardTheme.TodoCardLine";
        internal const string TodoRowSeparator = "CardTheme.TodoRowSeparator";
        internal const string TodoSubField = "CardTheme.TodoSubField";
        internal const string TodoUrgentRow = "CardTheme.TodoUrgentRow";
        internal const string TodoUrgentRowHover = "CardTheme.TodoUrgentRowHover";
        internal const string TodoUrgentRail = "CardTheme.TodoUrgentRail";
        internal const string TodoImportantRow = "CardTheme.TodoImportantRow";
        internal const string TodoImportantRowHover = "CardTheme.TodoImportantRowHover";
        internal const string TodoImportantRail = "CardTheme.TodoImportantRail";
        internal const string TodoHoverBorder = "CardTheme.TodoHoverBorder";
        internal const string TodoCheckBorder = "CardTheme.TodoCheckBorder";
        internal const string TodoCheckDoneFill = "CardTheme.TodoCheckDoneFill";
        internal const string TodoCheckDoneBorder = "CardTheme.TodoCheckDoneBorder";
        internal const string TodoToastSurface = "CardTheme.TodoToastSurface";
        internal const string TodoToastInk = "CardTheme.TodoToastInk";
        internal const string TodoToastAction = "CardTheme.TodoToastAction";
        internal const string LogoWool = "CardTheme.LogoWool";
        internal const string LogoOutline = "CardTheme.LogoOutline";
        internal static string EditorInk(string color) => "CardTheme.EditorInk." + color;
        internal static string BodyInk(string color) => "CardTheme.BodyInk." + color;
        internal const string SettingsSurface = "SettingsTheme.Surface";
        internal const string SettingsSidebar = "SettingsTheme.Sidebar";
        internal const string SettingsGroup = "SettingsTheme.Group";
        internal const string SettingsInput = "SettingsTheme.Input";
        internal const string KeycapRecording = "SettingsTheme.KeycapRecording";
        internal const string KeycapRecordingEdge = "SettingsTheme.KeycapRecordingEdge";
        internal const string SettingsPopup = "SettingsTheme.Popup";
        internal const string SettingsLine = "SettingsTheme.Line";
        internal const string SettingsHover = "SettingsTheme.Hover";
        internal const string SettingsNoticeUnread = "SettingsTheme.NoticeUnread";
        internal const string SettingsSelected = "SettingsTheme.Selected";
        internal const string SettingsNavHover = "SettingsTheme.NavHover";
        internal const string SettingsRowHover = "SettingsTheme.RowHover";
        internal const string SettingsCheckFill = "SettingsTheme.CheckFill";
        internal const string SettingsGuestAvatar = "SettingsTheme.GuestAvatar";
        internal const string SettingsAccent = "SettingsTheme.Accent";
        internal const string SettingsMuted = "SettingsTheme.Muted";
        internal const string SettingsScrim = "SettingsTheme.Scrim";
        internal const string SettingsOk = "SettingsTheme.Ok";
        internal const string SettingsOkTint = "SettingsTheme.OkTint";

        private static readonly ResourceDictionary Palette = new ResourceDictionary();
        [ThreadStatic] private static ResourceDictionary sharedSettingsStyles;
        internal static readonly Brush LightWindowEdge = Solid(DrawingColor.FromArgb(20, 23, 25, 29));
        private static readonly Brush DarkWindowEdge = Solid(DrawingColor.FromArgb(23, 245, 246, 248));
        private static NoteTheme current;
        internal static event Action Changed;
        internal static NoteTheme Current => current ?? NoteTheme.Current();

        internal static ResourceDictionary SettingsStyles =>
            sharedSettingsStyles ?? (sharedSettingsStyles = new ResourceDictionary
            {
                Source = new Uri("/KimNotes.WpfPreview;component/Themes/SettingsStyles.xaml", UriKind.Relative)
            });

        internal static Brush WindowEdgeFor(NoteTheme theme) => NoteThemeBrushes.IsDark(theme) ? DarkWindowEdge : LightWindowEdge;

        internal static Brush PrimaryInkFor(bool dark) =>
            dark ? Solid(DrawingColor.FromArgb(24, 35, 52)) : Brushes.White;

        internal static void Ensure() => Apply(Current.Id);

        internal static void UseOn(FrameworkElement element)
        {
            Ensure();
            var resources = element.Resources.MergedDictionaries;
            if (!resources.Contains(Palette)) resources.Add(Palette);
        }

        internal static void Apply(int id)
        {
            var app = Application.Current;
            if (app == null || current?.Id == id) return;
            var theme = NoteTheme.All.FirstOrDefault(option => option.Id == id) ?? NoteTheme.Current();
            var colors = NoteThemeBrushes.CardColors(theme);
            bool dark = NoteThemeBrushes.IsDark(theme);
            bool bookPaper = NoteThemeBrushes.DisplayThemeId(theme.Id) == 11;
            var tint = Solid(Mix(colors.BaseColor, DrawingColor.White, dark ? 0.12 : 0.15));
            var surface = NoteThemeBrushes.Surface(theme);
            var logo = NoteThemeBrushes.LogoColors(theme);
            var tools = NoteThemeBrushes.ToolStates(theme);
            var searchTone = dark ? ToDrawingColor(((SolidColorBrush)colors.Accent).Color) : DrawingColor.White;
            bool veryLight = !dark && colors.BaseColor.GetBrightness() >= 0.96f;
            var searchFill = dark
                ? Mix(colors.BaseColor, searchTone, 0.17)
                : veryLight ? Mix(colors.BaseColor, ToDrawingColor(((SolidColorBrush)colors.Icon).Color), 0.06)
                : Mix(colors.BaseColor, searchTone, bookPaper ? 0.48 : 0.78);
            var searchEdge = Mix(searchFill, ToDrawingColor(((SolidColorBrush)colors.Icon).Color), dark ? 0.53 : veryLight ? 0.38 : 0.45);
            var accentColor = ToDrawingColor(((SolidColorBrush)colors.Accent).Color);
            var inkColor = ToDrawingColor(((SolidColorBrush)colors.Text).Color);
            var iconColor = ToDrawingColor(((SolidColorBrush)colors.Icon).Color);
            int displayId = NoteThemeBrushes.DisplayThemeId(theme.Id);
            bool pinkTheme = displayId == 3 || displayId == 13;
            bool warmYellowTheme = displayId == 1 || displayId == 7 || displayId == 8 || displayId == 11;
            var dangerColor = dark
                ? DrawingColor.FromArgb(255, 168, 160)
                : pinkTheme ? DrawingColor.FromArgb(182, 42, 62) : DrawingColor.FromArgb(188, 62, 50);
            var cautionColor = dark
                ? DrawingColor.FromArgb(248, 198, 126)
                : warmYellowTheme ? DrawingColor.FromArgb(174, 82, 12) : DrawingColor.FromArgb(180, 102, 16);
            var todoCardBg = Mix(colors.BaseColor, DrawingColor.White, dark ? 0.055 : bookPaper ? 0.34 : 0.72);
            var todoCardEdge = Mix(colors.BaseColor, iconColor, dark ? 0.25 : 0.26);
            var todoRowSep = Mix(todoCardBg, iconColor, dark ? 0.16 : 0.15);
            var todoSubField = dark ? Mix(colors.BaseColor, DrawingColor.Black, 0.08) : Mix(colors.BaseColor, DrawingColor.White, bookPaper ? 0.18 : 0.36);
            var urgentBlendBase = dark ? DrawingColor.FromArgb(235, 92, 84) : pinkTheme ? DrawingColor.FromArgb(215, 48, 72) : DrawingColor.FromArgb(220, 74, 60);
            var importantBlendBase = dark ? DrawingColor.FromArgb(238, 168, 68) : warmYellowTheme ? DrawingColor.FromArgb(214, 104, 18) : DrawingColor.FromArgb(224, 138, 28);
            var todoUrgentBg = Mix(todoCardBg, urgentBlendBase, dark ? 0.14 : pinkTheme ? 0.11 : 0.075);
            var todoUrgentHover = Mix(todoCardBg, urgentBlendBase, dark ? 0.21 : pinkTheme ? 0.17 : 0.125);
            var todoImportantBg = Mix(todoCardBg, importantBlendBase, dark ? 0.12 : warmYellowTheme ? 0.11 : 0.07);
            var todoImportantHover = Mix(todoCardBg, importantBlendBase, dark ? 0.19 : warmYellowTheme ? 0.17 : 0.12);
            var todoCheckBorder = Mix(todoCardBg, iconColor, dark ? 0.58 : 0.62);
            var todoCheckDoneFill = Mix(todoCardBg, accentColor, dark ? 0.22 : 0.15);
            var todoCheckDoneBorder = Mix(todoCardBg, accentColor, dark ? 0.52 : 0.46);
            var todoHoverBorder = Mix(todoCardEdge, accentColor, dark ? 0.55 : 0.50);
            var todoToastSurface = dark ? DrawingColor.FromArgb(235, 241, 250) : Mix(inkColor, colors.BaseColor, 0.08);
            var todoToastInk = dark ? DrawingColor.FromArgb(25, 34, 50) : todoCardBg;
            var todoToastAction = dark ? DrawingColor.FromArgb(33, 94, 184) : Mix(accentColor, DrawingColor.White, 0.52);
            var next = new ResourceDictionary
            {
                [Chrome] = NoteThemeBrushes.Chrome(theme),
                [Surface] = surface,
                [Field] = Solid(Mix(colors.BaseColor, DrawingColor.White, dark ? 0.06 : bookPaper ? 0.25 : 0.5)),
                [SearchSurface] = Solid(searchFill),
                [SearchBorder] = Solid(searchEdge),
                [Tint] = tint,
                [Ink] = colors.Text,
                [Icon] = colors.Icon,
                [Line] = colors.Divider,
                [WindowEdge] = dark ? DarkWindowEdge : LightWindowEdge,
                [NoteEdge] = NoteThemeBrushes.NoteEdge(theme),
                [Accent] = colors.Accent,
                [PrimaryInk] = PrimaryInkFor(dark),
                [Danger] = Solid(dangerColor),
                [DangerTint] = Solid(dark ? Mix(todoCardBg, urgentBlendBase, 0.24) : Mix(DrawingColor.White, urgentBlendBase, pinkTheme ? 0.16 : 0.12)),
                [Caution] = Solid(cautionColor),
                [CautionTint] = Solid(dark ? Mix(todoCardBg, importantBlendBase, 0.22) : Mix(DrawingColor.White, importantBlendBase, warmYellowTheme ? 0.16 : 0.12)),
                [TodoCardSurface] = Solid(todoCardBg),
                [TodoCardLine] = Solid(todoCardEdge),
                [TodoRowSeparator] = Solid(todoRowSep),
                [TodoSubField] = Solid(todoSubField),
                [TodoUrgentRow] = Solid(todoUrgentBg),
                [TodoUrgentRowHover] = Solid(todoUrgentHover),
                [TodoUrgentRail] = Solid(dangerColor),
                [TodoImportantRow] = Solid(todoImportantBg),
                [TodoImportantRowHover] = Solid(todoImportantHover),
                [TodoImportantRail] = Solid(cautionColor),
                [TodoHoverBorder] = Solid(todoHoverBorder),
                [TodoCheckBorder] = Solid(todoCheckBorder),
                [TodoCheckDoneFill] = Solid(todoCheckDoneFill),
                [TodoCheckDoneBorder] = Solid(todoCheckDoneBorder),
                [TodoToastSurface] = Solid(todoToastSurface),
                [TodoToastInk] = Solid(todoToastInk),
                [TodoToastAction] = Solid(todoToastAction),
                [LogoWool] = dark ? logo.Wool : tint,
                [LogoOutline] = dark ? logo.Outline : colors.Text,
                ["NoteIconBrush"] = colors.Icon,
                ["NoteIconHoverBrush"] = colors.Accent,
                ["NoteToolActiveBrush"] = tools.Active,
                ["NoteIconDisabledBrush"] = tools.Disabled,
                ["NoteToolHoverBrush"] = tools.Hover,
                ["NoteToolPressedBrush"] = tools.Pressed,
                ["NoteToolFocusBrush"] = tools.Focus,
                ["TraySurface"] = surface,
                ["TrayText"] = colors.Text,
                ["TrayBorder"] = colors.Divider,
                ["TrayHover"] = colors.Accent
            };
            AddSettingsPalette(next, colors.BaseColor, ToDrawingColor(((SolidColorBrush)colors.Accent).Color),
                ToDrawingColor(((SolidColorBrush)colors.Text).Color), ToDrawingColor(((SolidColorBrush)colors.Icon).Color), dark, bookPaper);
            foreach (string color in NoteFormatting.EmphasisInkKeys)
                next[EditorInk(color)] = NoteFormatting.EmphasisInk(color, theme);
            next[EditorInk("theme")] = NoteFormatting.EmphasisInk("theme", theme);
            foreach (string color in NoteFormatting.BodyInkKeys)
                next[BodyInk(color)] = NoteFormatting.BodyInk(color, theme);
            next[BodyInk("theme")] = NoteFormatting.BodyInk("theme", theme);
            if (Palette.MergedDictionaries.Count == 0)
            {
                Palette.MergedDictionaries.Add(next);
                Palette.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("/KimNotes.WpfPreview;component/Themes/ScrollBars.xaml", UriKind.Relative)
                });
                app.Resources.MergedDictionaries.Add(Palette);
            }
            else Palette.MergedDictionaries[0] = next;
            current = theme;
            Changed?.Invoke();
        }

        private static void AddSettingsPalette(ResourceDictionary palette, DrawingColor paper, DrawingColor accent,
            DrawingColor ink, DrawingColor icon, bool dark, bool bookPaper)
        {
            var workspace = dark ? paper : Mix(paper, DrawingColor.White, bookPaper ? .22 : .60);
            var sidebar = bookPaper ? Mix(paper, ink, .035) : Mix(paper, dark ? DrawingColor.Black : DrawingColor.White, dark ? .19 : .23);
            var group = Mix(workspace, DrawingColor.White, dark ? .039 : bookPaper ? .23 : .66);
            palette[SettingsSurface] = Solid(workspace);
            palette[SettingsSidebar] = Solid(sidebar);
            palette[SettingsGroup] = Solid(group);
            palette[SettingsInput] = Solid(Mix(group, dark ? accent : paper, dark ? .095 : .62));
            palette[KeycapRecording] = Solid(Mix(group, accent, dark ? .13 : .08));
            palette[KeycapRecordingEdge] = Solid(Mix(group, icon, dark ? .55 : .45));
            palette[SettingsPopup] = Solid(Mix(group, dark ? accent : paper, dark ? .04 : .18));
            palette[SettingsLine] = Solid(Mix(dark ? paper : workspace, icon, dark ? .20 : .30));
            palette[SettingsHover] = Solid(Mix(sidebar, accent, dark ? .15 : .075));
            palette[SettingsNoticeUnread] = Solid(Mix(group, accent, dark ? .075 : .05));
            palette[SettingsSelected] = Solid(Mix(sidebar, accent, dark ? .29 : .18));
            palette[SettingsNavHover] = Solid(DrawingColor.FromArgb(15, accent));
            palette[SettingsRowHover] = Solid(DrawingColor.FromArgb(13, accent));
            // Dark palettes use pale blue for text. Keep enough contrast behind the white mark.
            palette[SettingsCheckFill] = dark ? Solid(Mix(accent, DrawingColor.Black, .36)) : palette[Accent];
            int guestGray = dark ? 64 : 225;
            palette[SettingsGuestAvatar] = Solid(DrawingColor.FromArgb(guestGray, guestGray, guestGray));
            palette[SettingsAccent] = Solid(Mix(accent, ink, dark ? .06 : .48));
            palette[SettingsMuted] = Solid(Mix(icon, ink, dark ? .38 : .56));
            palette[SettingsScrim] = Solid(DrawingColor.FromArgb(dark ? 118 : 72, Mix(paper, DrawingColor.Black, .65)));
            var ok = dark ? DrawingColor.FromArgb(120, 205, 150) : DrawingColor.FromArgb(31, 122, 74);
            palette[SettingsOk] = Solid(ok);
            palette[SettingsOkTint] = Solid(Mix(group, ok, dark ? .16 : .11));
        }

        private static DrawingColor Mix(DrawingColor first, DrawingColor second, double weight)
        {
            int Channel(int original, int target) => (int)(original + (target - original) * weight);
            return DrawingColor.FromArgb(Channel(first.R, second.R), Channel(first.G, second.G), Channel(first.B, second.B));
        }

        private static DrawingColor ToDrawingColor(Color color) => DrawingColor.FromArgb(color.R, color.G, color.B);

        private static Brush Solid(DrawingColor color)
        {
            var brush = new SolidColorBrush(Color.FromArgb(color.A, color.R, color.G, color.B));
            brush.Freeze();
            return brush;
        }
    }
}
