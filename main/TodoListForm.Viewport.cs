using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using KimNotes.utils;

namespace KimNotes
{
    public partial class TodoListForm
    {
        private sealed class Row
        {
            internal TodoItem Item;
            internal CardSlot Slot;
            internal Control Widget;
            internal int Top, Height;
            internal int Bottom => Top + Height;
        }

        private readonly List<Row> rows = new List<Row>();
        private readonly HashSet<Row> realized = new HashSet<Row>();
        private int layoutWidth = -1, extent, contentOrigin;
        private bool updatingViewport;

        private void Relayout()
        {
            if (content == null || content.IsDisposed || body == null || updatingViewport) return;
            int width = Math.Max(1, body.ClientSize.Width - Dpi(2));
            if (width != layoutWidth)
            {
                layoutWidth = width;
                content.Width = width;
                int activeEstimate = Dpi(22) + fCard.Height + ownerMetaEstimate();
                int doneEstimate = Dpi(34);
                foreach (var row in rows)
                {
                    if (row.Widget is GroupHeader) row.Height = fHdr.Height + Dpi(7);
                    else if (row.Widget is EmptyBox) row.Height = Dpi(64);
                    else if (row.Widget is TodoCard card)
                    {
                        card.UpdateSlot(row.Slot);
                        card.FitWidth(width, card.Top);
                        row.Height = card.Height;
                    }
                    else row.Height = row.Item != null && row.Item.Done ? doneEstimate : activeEstimate;
                }
                IndexRows(0);
            }
            SetScrollOffset(scrollOffset);
        }

        private int ownerMetaEstimate() => Dpi(4) + fChip.Height + Dpi(4);

        private void IndexRows(int start)
        {
            int y = start > 0 ? rows[start].Top : 0;
            for (int i = start; i < rows.Count; i++)
            {
                Row row = rows[i];
                row.Top = y;
                int gap;
                if (row.Widget is GroupHeader) gap = Dpi(4);
                else if (row.Item != null && (row.Slot == CardSlot.First || row.Slot == CardSlot.Middle)) gap = 0;
                else gap = Dpi(10);
                y += row.Height + gap;
            }
            extent = Math.Max(Dpi(40), y);
        }

        private int RowAt(int y)
        {
            int lo = 0, hi = rows.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (rows[mid].Bottom < y) lo = mid + 1;
                else hi = mid;
            }
            return Math.Min(lo, Math.Max(0, rows.Count - 1));
        }

        private void SetScrollOffset(int requested)
        {
            if (body == null || content == null || content.IsDisposed || updatingViewport) return;
            updatingViewport = true;
            content.SuspendLayout();
            body.SuspendLayout();
            try
            {
                int page = body.ClientSize.Height;
                int max = Math.Max(0, extent - page);
                bool end = requested >= max && max > 0;
                int pos = Math.Max(0, Math.Min(requested, max));
                int buffer = Math.Max(Dpi(128), page / 2);
                bool compact = rows.Count <= 26;
                int anchor = RowAt(pos);
                int anchorTop = rows.Count > 0 ? rows[anchor].Top : 0;
                int first = compact ? 0 : RowAt(pos - buffer);
                int last = compact ? rows.Count - 1 : RowAt(pos + page + buffer);
                int changed = -1;
                for (int i = first; i <= last && i < rows.Count; ++i)
                {
                    Row row = rows[i];
                    if (row.Widget != null) continue;
                    var card = new TodoCard(this, row.Item, row.Slot);
                    row.Widget = card;
                    cards.Add(card);
                    realized.Add(row);
                    card.FitWidth(layoutWidth, 0);
                    if (row.Height != card.Height)
                    {
                        if (changed < 0) changed = i;
                        row.Height = card.Height;
                    }
                    content.Controls.Add(card);
                }
                if (changed >= 0)
                {
                    IndexRows(changed);
                    max = Math.Max(0, extent - page);
                    pos = end ? max : Math.Max(0, Math.Min(max, pos + rows[anchor].Top - anchorTop));
                }
                scrollOffset = pos;
                if (!compact)
                {
                    foreach (var row in realized.ToArray())
                    {
                        if (row.Bottom >= pos - buffer && row.Top <= pos + page + buffer) continue;
                        if (row.Widget.ContainsFocus) searchBox.FocusInput();
                        row.Widget.Dispose();
                        cards.Remove((TodoCard)row.Widget);
                        row.Widget = null;
                        realized.Remove(row);
                    }
                }

                int layerHeight = compact ? extent : Math.Min(extent, Math.Max(Dpi(640), page * 3));
                contentOrigin = Math.Max(0, Math.Min(extent - layerHeight, pos - layerHeight / 3));
                content.SetBounds(0, contentOrigin - pos, layoutWidth, layerHeight);
                foreach (var row in fixedRows)
                {
                    bool show = row.Bottom >= contentOrigin && row.Top < contentOrigin + layerHeight;
                    if (show) row.Widget.SetBounds(0, row.Top - contentOrigin, layoutWidth, row.Height);
                    row.Widget.Visible = show;
                }
                foreach (var row in realized)
                    row.Widget.Top = row.Top - contentOrigin;
                indicator.Sync(extent, page, pos, th, dp.Surface);
            }
            finally
            {
                body.ResumeLayout(false);
                content.ResumeLayout(false);
                updatingViewport = false;
            }
        }

        private readonly List<Row> fixedRows = new List<Row>();

        private void ScrollTo(int id)
        {
            var row = rows.FirstOrDefault(r => r.Item?.Id == id);
            if (row == null) return;
            SetScrollOffset(row.Top - Dpi(10));
            row.Widget?.Invalidate();
        }
    }
}
