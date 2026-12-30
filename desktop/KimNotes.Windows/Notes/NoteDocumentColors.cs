using System.Collections.Generic;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using KimNotes.Windows.Presentation;

namespace KimNotes.Windows.Notes
{
    internal static class NoteDocumentColors
    {
        private static readonly HashSet<Color> AutomaticInks = BuildAutomaticInks();

        // In an untagged RTF, black and the old theme inks stand for inherited text.
        // If a user explicitly picked one, reserve a different ink for the body.
        internal static Color? BodyMarker(HashSet<Color> written)
        {
            if (!written.Overlaps(AutomaticInks)) return null;
            foreach (Color color in AutomaticInks)
                if (!written.Contains(color)) return color;
            for (int i = 1; i <= 0xFFFFFF; i++)
            {
                var candidate = Color.FromRgb((byte)(i >> 16), (byte)(i >> 8), (byte)i);
                if (!written.Contains(candidate)) return candidate;
            }
            return null;
        }

        internal static void RestoreThemeInheritance(FlowDocument document) => RestoreBodyInk(document, null);

        internal static void RestoreBodyInk(FlowDocument document, Color? marker)
        {
            ClearAutomaticInk(document, marker);
            for (var cursor = document.ContentStart; cursor != null; cursor = cursor.GetNextContextPosition(LogicalDirection.Forward))
            {
                if (cursor.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.ElementStart &&
                    cursor.GetAdjacentElement(LogicalDirection.Forward) is TextElement element)
                    ClearAutomaticInk(element, marker);
            }
        }

        private static void ClearAutomaticInk(DependencyObject element, Color? marker)
        {
            // RTF stores the formerly inherited theme text as an explicit color on import.
            if (element.ReadLocalValue(TextElement.ForegroundProperty) is SolidColorBrush brush &&
                brush.Opacity == 1 && (marker.HasValue ? brush.Color == marker : AutomaticInks.Contains(brush.Color)))
                element.ClearValue(TextElement.ForegroundProperty);
        }

        private static HashSet<Color> BuildAutomaticInks()
        {
            var colors = new HashSet<Color>
            {
                Colors.Black,
                Color.FromRgb(0x1D, 0x1D, 0x1F), // Former Apple light and dot paper themes.
                Color.FromRgb(0x25, 0x2F, 0x3A), // Former grid paper theme.
                Color.FromRgb(0x4A, 0x3D, 0x1E), // Former ruled paper theme.
                Color.FromRgb(0x2A, 0x3B, 0x43), // Earlier classic sky green.
                Color.FromRgb(0x28, 0x45, 0x3F), // Former Tianqing theme.
                Color.FromRgb(0x43, 0x3E, 0x35), // Earlier book paper.
                Color.FromRgb(0x30, 0x3E, 0x4A), // Earlier classic blue.
                Color.FromRgb(0x23, 0x26, 0x2B), // Earlier plain paper.
                Color.FromRgb(0x31, 0x43, 0x53), // Earlier blue palette.
                Color.FromRgb(0x29, 0x45, 0x28), // Earlier green palette.
                Color.FromRgb(0x47, 0x3F, 0x29), // Earlier book palette.
                Color.FromRgb(0x48, 0x31, 0x3F), // Earlier cherry palette.
                Color.FromRgb(0x35, 0x3A, 0x34), // Earlier distant-mountains palette.
                Color.FromRgb(0x26, 0x3A, 0x3D), // Earlier sea-mist palette.
                Color.FromRgb(0x30, 0x38, 0x50), // Earlier cloud-whale palette.
                Color.FromRgb(0xF5, 0xF8, 0xFD), // Earlier night palette.
                // Inherited text in RTF saved under the discontinued WPF palettes.
                Color.FromRgb(0x2C, 0x3A, 0x55),
                Color.FromRgb(0x4A, 0x2E, 0x33),
                Color.FromRgb(0x24, 0x42, 0x3A),
                Color.FromRgb(0x3A, 0x2F, 0x55),
                Color.FromRgb(0x39, 0x33, 0x45),
                Color.FromRgb(0x2D, 0x27, 0x22)
            };
            foreach (var theme in NoteTheme.All)
            {
                colors.Add(Color.FromRgb(theme.Text.R, theme.Text.G, theme.Text.B));
                if (NoteThemeBrushes.Text(theme) is SolidColorBrush ink) colors.Add(ink.Color);
            }
            return colors;
        }
    }
}
