using System;
using System.Windows;
using System.Windows.Controls;
using KimNotes.Windows.Presentation;

namespace KimNotes.Windows.Summary
{
    internal sealed partial class WorkSummaryWindow
    {
        private sealed class MaterialEntry : Border
        {
            internal const double RowHeight = 40, Pitch = RowHeight + 1;
            internal readonly CheckBox Check;

            internal MaterialEntry(Grid row, CheckBox check, bool first)
            {
                Check = check;
                Child = row;
                if (first) return;
                BorderThickness = new Thickness(0, 1, 0, 0);
                SetResourceReference(BorderBrushProperty, DesktopCardTheme.SettingsLine);
            }
        }

        // Keep one continuous pixel scroll range in the shared history/material
        // viewer. Retain overlapping rows so scrolling doesn't reload their RTF.
        private sealed class MaterialRows : StackPanel
        {
            private readonly int count;
            private readonly Func<int, MaterialEntry> build;
            private int first;

            internal MaterialRows(int count, Func<int, MaterialEntry> build)
            {
                this.count = count;
                this.build = build;
                // Round the rendered edges, not every divider in the scroll extent.
                UseLayoutRounding = false;
                SnapsToDevicePixels = true;
            }

            internal void Realize(double offset, double viewport)
            {
                const double pitch = MaterialEntry.Pitch;
                int visible = (int)Math.Ceiling(viewport / pitch) + 1;
                int length = Math.Min(count, Math.Max(24, visible + 12));
                int start = Math.Max(0, Math.Min(count - length, (int)(offset / pitch) - (length - visible) / 2));
                int end = start + length;
                if (start == first && length == Children.Count) return;

                while (Children.Count > 0 && first + Children.Count > end) Children.RemoveAt(Children.Count - 1);
                while (Children.Count > 0 && first < start) { Children.RemoveAt(0); first++; }
                if (Children.Count == 0) first = start;
                while (first > start) Children.Insert(0, build(--first));
                while (first + Children.Count < end) Children.Add(build(first + Children.Count));
                // The first row has no preceding divider.
                Margin = new Thickness(0, start == 0 ? 0 : start * pitch - 1, 0, (count - end) * pitch);
            }

            internal void SetChecks(bool selected)
            {
                foreach (MaterialEntry entry in Children) entry.Check.IsChecked = selected;
            }
        }
    }
}
