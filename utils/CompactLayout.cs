using System;
using System.Drawing;

namespace KimNotes.utils
{
    internal static class CompactLayout
    {
        internal const int Width = 336;
        internal const int Height = 448;
        internal const int NoteDefaultWidth = 278;
        internal const int NoteDefaultHeight = 330;
        internal const int NoteMinWidth = 194;
        internal const int NoteMinHeight = 100;
        internal const int NoteCollapsedHeight = 33;
        internal const int NoteToolSize = 26;
        internal const int NoteFramePadding = 5;

        internal const int CatalogWidth = 316;
        internal const int CatalogHeight = 420;
        internal const int CatalogMinWidth = 294;
        internal const int CatalogMinHeight = 270;

        internal const int TodoWidth = 316;
        internal const int TodoHeight = 456;
        internal const int TodoMinWidth = 300;
        internal const int TodoMinHeight = 340;

        internal const int SettingsWidth = 750;
        internal const int SettingsHeight = 530;
        internal const int SettingsMinWidth = 680;
        internal const int SettingsMinHeight = 500;

        internal const int EditorWidth = 316;
        internal const int EditorHeight = 456;
        internal const int EditorEditHeight = 476;
        internal const int ReminderHeight = 262;

        internal static int NoteToolbarMargin(float scale) => Math.Max(4, (int)Math.Round(7 * scale));

        internal static int NoteToolbarGap(float scale) => Math.Max(2, (int)Math.Round(3 * scale));

        internal static Size DefaultNoteSize(float scale, Size workArea)
        {
            int width = (int)Math.Round(NoteDefaultWidth * scale);
            int height = (int)Math.Round(NoteDefaultHeight * scale);
            return new Size(Math.Min(width, workArea.Width), Math.Min(height, workArea.Height));
        }

        internal static Size FitNoteSize(int width, Size workArea)
        {
            int height = (int)Math.Round(width * (double)NoteDefaultHeight / NoteDefaultWidth);
            return new Size(Math.Min(width, workArea.Width), Math.Min(height, workArea.Height));
        }
    }
}
