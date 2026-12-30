using System.Drawing;

namespace KimNotes.utils
{
    /// <summary>
    /// 完整复刻 WPF DesktopCardTheme + NoteThemeBrushes 的语义色板推导，供所有窗口和控件统一引用。
    /// </summary>
    internal sealed class DesktopPalette
    {
        internal static readonly Color LightWindowEdge = Color.FromArgb(20, 23, 25, 29);
        internal static readonly Color DarkWindowEdge = Color.FromArgb(23, 245, 246, 248);

        internal readonly NoteTheme Theme;
        internal readonly bool Dark;
        internal readonly bool BookPaper;

        internal readonly Color Chrome;
        internal readonly Color EdgeChrome;
        internal readonly Color Surface;
        internal readonly Color Field;
        internal readonly Color SearchSurface;
        internal readonly Color SearchBorder;
        internal readonly Color Tint;
        internal readonly Color Ink;
        internal readonly Color ChromeText;
        internal readonly Color Icon;
        internal readonly Color Line;
        internal readonly Color WindowEdge;
        internal readonly Color NoteEdge;
        internal readonly Color Accent;
        internal readonly Color PrimaryInk;
        internal readonly Color Danger;
        internal readonly Color DangerTint;
        internal readonly Color Caution;
        internal readonly Color CautionTint;

        internal readonly Color ToolActive;
        internal readonly Color ToolHover;
        internal readonly Color ToolPressed;
        internal readonly Color ToolFocus;
        internal readonly Color ToolDisabled;
        internal readonly Color NoteCloseIcon;
        internal readonly Color NoteCloseHover;
        internal readonly Color NoteClosePressed;
        internal readonly Color NoteTitleRule;
        internal readonly Color NoteToolsRule;

        internal readonly Color TodoCardSurface;
        internal readonly Color TodoCardLine;
        internal readonly Color TodoRowSeparator;
        internal readonly Color TodoSubField;
        internal readonly Color TodoUrgentRow;
        internal readonly Color TodoUrgentRowHover;
        internal readonly Color TodoUrgentRail;
        internal readonly Color TodoImportantRow;
        internal readonly Color TodoImportantRowHover;
        internal readonly Color TodoImportantRail;
        internal readonly Color TodoHoverBorder;
        internal readonly Color TodoCheckBorder;
        internal readonly Color TodoCheckDoneFill;
        internal readonly Color TodoCheckDoneBorder;
        internal readonly Color TodoToastSurface;
        internal readonly Color TodoToastInk;
        internal readonly Color TodoToastAction;

        internal readonly Color SettingsSurface;
        internal readonly Color SettingsSidebar;
        internal readonly Color SettingsGroup;
        internal readonly Color SettingsInput;
        internal readonly Color KeycapRecording;
        internal readonly Color KeycapRecordingEdge;
        internal readonly Color SettingsPopup;
        internal readonly Color SettingsLine;
        internal readonly Color SettingsHover;
        internal readonly Color SettingsSelected;
        internal readonly Color SettingsNavHover;
        internal readonly Color SettingsRowHover;
        internal readonly Color SettingsCheckFill;
        internal readonly Color SettingsAccent;
        internal readonly Color SettingsMuted;
        internal readonly Color SettingsOk;
        internal readonly Color SettingsOkTint;

        internal readonly Color LogoWool;
        internal readonly Color LogoOutline;

        private DesktopPalette(NoteTheme theme)
        {
            Theme = NoteTheme.Resolve(theme?.Id ?? NoteTheme.Current().Id);
            int displayId = Theme.DisplayId;
            Dark = Theme.Dark;
            BookPaper = displayId == 11;

            Color paper = Theme.EffectiveCardBase;
            Color inkColor = Theme.EffectiveCardText;
            Color iconColor = Theme.EffectiveCardIcon;
            Color accentColor = Theme.EffectiveCardAccent;
            Color dividerColor = Theme.EffectiveCardDivider;

            Chrome = Theme.Chrome;
            EdgeChrome = Theme.HasCardOverride ? Theme.CardBase : Theme.Chrome;
            Surface = Theme.Surface;
            Field = Mix(paper, Color.White, Dark ? 0.06f : (BookPaper ? 0.25f : 0.50f));
            Tint = Mix(paper, Color.White, Dark ? 0.12f : 0.15f);
            Ink = inkColor;
            ChromeText = Theme.ChromeText;
            Icon = iconColor;
            Line = dividerColor;
            WindowEdge = Dark ? DarkWindowEdge : LightWindowEdge;
            NoteEdge = Color.FromArgb(Dark ? 14 : 12, Theme.Text);
            Accent = accentColor;
            PrimaryInk = Dark ? Color.FromArgb(24, 35, 52) : Color.White;

            Color searchTone = Dark ? accentColor : Color.White;
            bool veryLight = !Dark && paper.GetBrightness() >= 0.96f;
            SearchSurface = Dark
                ? Mix(paper, searchTone, 0.17f)
                : veryLight ? Mix(paper, iconColor, 0.06f)
                : Mix(paper, searchTone, BookPaper ? 0.48f : 0.78f);
            SearchBorder = Mix(SearchSurface, iconColor, Dark ? 0.53f : (veryLight ? 0.38f : 0.45f));

            bool pinkTheme = displayId == 3 || displayId == 13;
            bool warmYellowTheme = displayId == 1 || displayId == 7 || displayId == 8 || displayId == 11;
            Danger = Dark
                ? Color.FromArgb(255, 168, 160)
                : pinkTheme ? Color.FromArgb(182, 42, 62) : Color.FromArgb(188, 62, 50);
            Caution = Dark
                ? Color.FromArgb(248, 198, 126)
                : warmYellowTheme ? Color.FromArgb(174, 82, 12) : Color.FromArgb(180, 102, 16);

            ToolActive = Theme.ActiveIcon;
            ToolHover = Color.FromArgb(17, Theme.IconHover);
            ToolPressed = Color.FromArgb(36, Theme.IconHover);
            ToolFocus = Color.FromArgb(153, Theme.IconHover);
            ToolDisabled = Color.FromArgb(155, Theme.Icon);

            NoteCloseIcon = Dark ? Color.FromArgb(252, 165, 165) : Color.FromArgb(220, 38, 38);
            NoteCloseHover = Dark ? Color.FromArgb(46, 244, 63, 94) : Color.FromArgb(30, 225, 29, 72);
            NoteClosePressed = Dark ? Color.FromArgb(68, 244, 63, 94) : Color.FromArgb(51, 225, 29, 72);

            NoteTitleRule = Theme.IsArtwork ? Color.FromArgb(15, Theme.BarRule) : Color.FromArgb(68, Theme.Divider);
            NoteToolsRule = Theme.IsArtwork ? Color.FromArgb(17, Theme.BarRule) : Color.FromArgb(85, Theme.Divider);

            TodoCardSurface = Mix(paper, Color.White, Dark ? 0.055f : (BookPaper ? 0.34f : 0.72f));
            TodoCardLine = Mix(paper, iconColor, Dark ? 0.25f : 0.26f);
            TodoRowSeparator = Mix(TodoCardSurface, iconColor, Dark ? 0.16f : 0.15f);
            TodoSubField = Dark ? Mix(paper, Color.Black, 0.08f) : Mix(paper, Color.White, BookPaper ? 0.18f : 0.36f);

            Color urgentBlendBase = Dark ? Color.FromArgb(235, 92, 84)
                : pinkTheme ? Color.FromArgb(215, 48, 72) : Color.FromArgb(220, 74, 60);
            Color importantBlendBase = Dark ? Color.FromArgb(238, 168, 68)
                : warmYellowTheme ? Color.FromArgb(214, 104, 18) : Color.FromArgb(224, 138, 28);

            DangerTint = Dark
                ? Mix(TodoCardSurface, urgentBlendBase, 0.24f)
                : Mix(Color.White, urgentBlendBase, pinkTheme ? 0.16f : 0.12f);
            CautionTint = Dark
                ? Mix(TodoCardSurface, importantBlendBase, 0.22f)
                : Mix(Color.White, importantBlendBase, warmYellowTheme ? 0.16f : 0.12f);

            TodoUrgentRow = Mix(TodoCardSurface, urgentBlendBase, Dark ? 0.14f : (pinkTheme ? 0.11f : 0.075f));
            TodoUrgentRowHover = Mix(TodoCardSurface, urgentBlendBase, Dark ? 0.21f : (pinkTheme ? 0.17f : 0.125f));
            TodoUrgentRail = Danger;
            TodoImportantRow = Mix(TodoCardSurface, importantBlendBase, Dark ? 0.12f : (warmYellowTheme ? 0.11f : 0.07f));
            TodoImportantRowHover = Mix(TodoCardSurface, importantBlendBase, Dark ? 0.19f : (warmYellowTheme ? 0.17f : 0.12f));
            TodoImportantRail = Caution;
            TodoHoverBorder = Mix(TodoCardLine, accentColor, Dark ? 0.55f : 0.50f);
            TodoCheckBorder = Mix(TodoCardSurface, iconColor, Dark ? 0.58f : 0.62f);
            TodoCheckDoneFill = Mix(TodoCardSurface, accentColor, Dark ? 0.22f : 0.15f);
            TodoCheckDoneBorder = Mix(TodoCardSurface, accentColor, Dark ? 0.52f : 0.46f);
            TodoToastSurface = Dark ? Color.FromArgb(235, 241, 250) : Mix(inkColor, paper, 0.08f);
            TodoToastInk = Dark ? Color.FromArgb(25, 34, 50) : TodoCardSurface;
            TodoToastAction = Dark ? Color.FromArgb(33, 94, 184) : Mix(accentColor, Color.White, 0.52f);

            Color workspace = Dark ? paper : Mix(paper, Color.White, BookPaper ? 0.22f : 0.60f);
            Color sidebar = BookPaper ? Mix(paper, inkColor, 0.035f)
                : Mix(paper, Dark ? Color.Black : Color.White, Dark ? 0.19f : 0.23f);
            Color group = Mix(workspace, Color.White, Dark ? 0.039f : (BookPaper ? 0.23f : 0.66f));

            SettingsSurface = workspace;
            SettingsSidebar = sidebar;
            SettingsGroup = group;
            SettingsInput = Mix(group, Dark ? accentColor : paper, Dark ? 0.095f : 0.62f);
            KeycapRecording = Mix(group, accentColor, Dark ? 0.13f : 0.08f);
            KeycapRecordingEdge = Mix(group, iconColor, Dark ? 0.55f : 0.45f);
            SettingsPopup = Mix(group, Dark ? accentColor : paper, Dark ? 0.04f : 0.18f);
            SettingsLine = Mix(Dark ? paper : workspace, iconColor, Dark ? 0.20f : 0.30f);
            SettingsHover = Mix(sidebar, accentColor, Dark ? 0.15f : 0.075f);
            SettingsSelected = Mix(sidebar, accentColor, Dark ? 0.29f : 0.18f);
            SettingsNavHover = Color.FromArgb(15, accentColor);
            SettingsRowHover = Color.FromArgb(13, accentColor);
            SettingsCheckFill = Dark ? Mix(accentColor, Color.Black, 0.36f) : accentColor;
            SettingsAccent = Mix(accentColor, inkColor, Dark ? 0.06f : 0.48f);
            SettingsMuted = Mix(iconColor, inkColor, Dark ? 0.38f : 0.56f);
            SettingsOk = Dark ? Color.FromArgb(120, 205, 150) : Color.FromArgb(31, 122, 74);
            SettingsOkTint = Mix(group, SettingsOk, Dark ? 0.16f : 0.11f);

            LogoWool = Dark ? Color.FromArgb(255, 247, 233) : Tint;
            LogoOutline = Dark ? Color.FromArgb(81, 69, 61) : inkColor;
        }

        internal static DesktopPalette For(NoteTheme theme) => new DesktopPalette(theme ?? NoteTheme.Current());

        internal static Color Mix(Color first, Color second, float weight) => NoteTheme.Mix(first, second, weight);

        internal static Color Over(Color background, Color overlay)
        {
            if (overlay.A == 255) return overlay;
            if (overlay.A == 0) return background;
            return Mix(background, Color.FromArgb(255, overlay), overlay.A / 255f);
        }

        internal static Color TranslucentTitleBar(NoteTheme theme)
        {
            var resolved = NoteTheme.Resolve(theme?.Id ?? NoteTheme.Current().Id);
            if (resolved.IsArtwork) return Color.FromArgb(19, resolved.BarTint);
            return resolved.Dark ? Color.FromArgb(16, 255, 255, 255) : Color.FromArgb(48, resolved.Divider);
        }
    }
}
