using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using KimNotes.utils;

namespace KimNotes
{
    /// <summary>
    /// 对应 WPF NoteWindow.Search.cs：Ctrl+F 便签内搜索栏（透明输入、匹配计数 1/5、上一个/下一个/关闭、F3/Shift+F3/Esc）。
    /// </summary>
    public partial class note
    {
        private Panel searchHost;
        private TextBox noteSearchInput;
        private Label noteSearchCount;
        private ToolIconButton noteSearchPrev;
        private ToolIconButton noteSearchNext;
        private ToolIconButton noteSearchClose;
        private readonly List<(int Start, int Length)> noteSearchMatches = new List<(int, int)>();
        private int noteSearchIndex = -1;
        private bool searchPlaceholderVisible = true;

        internal bool IsSearchOpen => searchHost != null && searchHost.Visible;

        internal void OpenSearch()
        {
            if (IsDisposed || Disposing) return;
            if (isCollapsed || isRolling)
            {
                FinishRollAnimation();
                if (isCollapsed) SetCollapsed(false, animate: false);
            }

            EnsureSearchBar();
            searchHost.Visible = true;
            ApplySearchBarTheme();

            if (richTextBox1.SelectionLength > 0)
            {
                string selected = richTextBox1.SelectedText;
                if (!string.IsNullOrEmpty(selected) && selected.Length <= 80 &&
                    selected.IndexOf('\r') < 0 && selected.IndexOf('\n') < 0)
                {
                    SetSearchText(selected);
                }
            }

            RefreshSearchMatches(keepIndex: false);
            noteSearchInput.Focus();
            noteSearchInput.SelectAll();
        }

        internal void CloseSearch(bool focusEditor = false)
        {
            noteSearchMatches.Clear();
            noteSearchIndex = -1;
            if (searchHost != null) searchHost.Visible = false;
            UpdateSearchDisplay();
            if (focusEditor && Visible && !IsDisposed && richTextBox1 != null && !richTextBox1.IsDisposed)
                richTextBox1.Focus();
        }

        private void EnsureSearchBar()
        {
            if (searchHost != null) return;
            float s = DeviceDpi / 96f;
            int P(int v) => (int)Math.Round(v * s);

            searchHost = new Panel
            {
                Dock = DockStyle.Top,
                Height = P(30),
                Visible = false
            };
            searchHost.Paint += (sender, args) =>
            {
                var p = DesktopPalette.For(Palette);
                using (var pen = new Pen(p.NoteTitleRule))
                    args.Graphics.DrawLine(pen, 0, searchHost.Height - 1, searchHost.Width, searchHost.Height - 1);
            };

            noteSearchInput = new TextBox
            {
                BorderStyle = BorderStyle.None,
                Font = new Font("Microsoft YaHei UI", 9.5f),
                AccessibleName = "查找便签内容"
            };
            noteSearchInput.GotFocus += (sender, args) => ClearSearchPlaceholder();
            noteSearchInput.LostFocus += (sender, args) => ApplySearchPlaceholder();
            noteSearchInput.TextChanged += (sender, args) =>
            {
                if (!searchPlaceholderVisible) RefreshSearchMatches(keepIndex: false);
            };
            noteSearchInput.KeyDown += (sender, args) =>
            {
                if (args.KeyCode == Keys.Enter)
                {
                    args.Handled = true;
                    args.SuppressKeyPress = true;
                    StepSearch(args.Shift ? -1 : 1);
                }
                else if (args.KeyCode == Keys.F3)
                {
                    args.Handled = true;
                    args.SuppressKeyPress = true;
                    StepSearch(args.Shift ? -1 : 1);
                }
                else if (args.KeyCode == Keys.Escape)
                {
                    args.Handled = true;
                    args.SuppressKeyPress = true;
                    CloseSearch(focusEditor: true);
                }
            };

            noteSearchCount = new Label
            {
                AutoSize = true,
                Font = new Font("Microsoft YaHei UI", 8.6f),
                TextAlign = ContentAlignment.MiddleRight
            };

            int btnSize = P(22);
            noteSearchPrev = new ToolIconButton { IconId = "chevron-up", Size = new Size(btnSize, btnSize), IconSize = 14 };
            noteSearchPrev.Click += (sender, args) => StepSearch(-1);
            toolTip?.SetToolTip(noteSearchPrev, "上一个 (Shift+F3)");

            noteSearchNext = new ToolIconButton { IconId = "chevron-down", Size = new Size(btnSize, btnSize), IconSize = 14 };
            noteSearchNext.Click += (sender, args) => StepSearch(1);
            toolTip?.SetToolTip(noteSearchNext, "下一个 (F3)");

            noteSearchClose = new ToolIconButton { IconId = "close", Size = new Size(btnSize, btnSize), IconSize = 12 };
            noteSearchClose.Click += (sender, args) => CloseSearch(focusEditor: true);
            toolTip?.SetToolTip(noteSearchClose, "关闭搜索 (Esc)");

            searchHost.Controls.Add(noteSearchInput);
            searchHost.Controls.Add(noteSearchCount);
            searchHost.Controls.Add(noteSearchPrev);
            searchHost.Controls.Add(noteSearchNext);
            searchHost.Controls.Add(noteSearchClose);
            searchHost.Resize += (sender, args) => LayoutSearchBar();

            // Insert just below chromePanel, above bodyPanel (Dock=Top Z-order: deeper index sits higher)
            Controls.Add(searchHost);
            if (chromePanel != null)
            {
                int chromeIndex = Controls.GetChildIndex(chromePanel);
                Controls.SetChildIndex(searchHost, Math.Max(0, chromeIndex));
            }
            ApplySearchPlaceholder();
            LayoutSearchBar();
        }

        private void LayoutSearchBar()
        {
            if (searchHost == null) return;
            float s = DeviceDpi / 96f;
            int P(int v) => (int)Math.Round(v * s);
            int left = P(10);
            int right = P(6);
            int btnSize = P(22);
            int cy = (searchHost.Height - btnSize) / 2;

            noteSearchClose.Size = noteSearchNext.Size = noteSearchPrev.Size = new Size(btnSize, btnSize);
            noteSearchClose.Location = new Point(searchHost.Width - right - btnSize, cy);
            noteSearchNext.Location = new Point(noteSearchClose.Left - btnSize, cy);
            noteSearchPrev.Location = new Point(noteSearchNext.Left - btnSize, cy);

            noteSearchCount.Location = new Point(noteSearchPrev.Left - noteSearchCount.Width - P(4), (searchHost.Height - noteSearchCount.Height) / 2);
            noteSearchInput.Height = Math.Max(18, noteSearchInput.Font.Height);
            noteSearchInput.Location = new Point(left, (searchHost.Height - noteSearchInput.Height) / 2);
            noteSearchInput.Width = Math.Max(40, noteSearchCount.Left - P(6) - left);
        }

        private void ApplySearchBarTheme()
        {
            if (searchHost == null) return;
            var p = DesktopPalette.For(Palette);
            searchHost.BackColor = p.Chrome;
            noteSearchInput.BackColor = p.Chrome;
            noteSearchInput.ForeColor = searchPlaceholderVisible ? Color.FromArgb(145, p.ChromeText) : p.Ink;
            noteSearchCount.BackColor = p.Chrome;
            noteSearchCount.ForeColor = Color.FromArgb(184, p.ChromeText);
            foreach (var b in new[] { noteSearchPrev, noteSearchNext, noteSearchClose })
            {
                b.Theme = Palette;
                b.BackColor = p.Chrome;
                b.Invalidate();
            }
        }

        private void SetSearchText(string value)
        {
            searchPlaceholderVisible = false;
            noteSearchInput.Text = value;
            noteSearchInput.ForeColor = DesktopPalette.For(Palette).Ink;
        }

        private void ClearSearchPlaceholder()
        {
            if (!searchPlaceholderVisible) return;
            searchPlaceholderVisible = false;
            noteSearchInput.Text = "";
            noteSearchInput.ForeColor = DesktopPalette.For(Palette).Ink;
        }

        private void ApplySearchPlaceholder()
        {
            if (!string.IsNullOrEmpty(noteSearchInput.Text) && !searchPlaceholderVisible) return;
            if (noteSearchInput.Focused) return;
            searchPlaceholderVisible = true;
            noteSearchInput.Text = "查找内容...";
            noteSearchInput.ForeColor = Color.FromArgb(145, DesktopPalette.For(Palette).ChromeText);
        }

        internal void StepSearch(int delta)
        {
            if (!IsSearchOpen || noteSearchMatches.Count == 0) return;
            int count = noteSearchMatches.Count;
            noteSearchIndex = ((noteSearchIndex + delta) % count + count) % count;
            UpdateSearchDisplay();
            FocusCurrentMatch();
        }

        private void RefreshSearchMatches(bool keepIndex)
        {
            int previous = noteSearchIndex;
            noteSearchMatches.Clear();
            string query = searchPlaceholderVisible ? "" : (noteSearchInput?.Text ?? "");
            if (!string.IsNullOrEmpty(query) && richTextBox1 != null && !richTextBox1.IsDisposed)
            {
                string full = richTextBox1.Text ?? "";
                int pos = 0;
                while (pos <= full.Length - query.Length)
                {
                    int hit = full.IndexOf(query, pos, StringComparison.OrdinalIgnoreCase);
                    if (hit < 0) break;
                    noteSearchMatches.Add((hit, query.Length));
                    pos = hit + Math.Max(1, query.Length);
                }
            }

            if (noteSearchMatches.Count == 0) noteSearchIndex = -1;
            else if (keepIndex && previous >= 0 && previous < noteSearchMatches.Count) noteSearchIndex = previous;
            else noteSearchIndex = 0;

            UpdateSearchDisplay();
            if (noteSearchIndex >= 0 && !keepIndex) FocusCurrentMatch(keepSearchFocus: noteSearchInput.Focused);
        }

        private void UpdateSearchDisplay()
        {
            if (noteSearchCount == null) return;
            string query = searchPlaceholderVisible ? "" : (noteSearchInput?.Text ?? "");
            bool hasMatches = noteSearchMatches.Count > 0;
            noteSearchPrev.Enabled = hasMatches;
            noteSearchNext.Enabled = hasMatches;

            if (string.IsNullOrEmpty(query)) noteSearchCount.Text = "";
            else if (!hasMatches) noteSearchCount.Text = "0/0";
            else noteSearchCount.Text = string.Format(CultureInfo.InvariantCulture, "{0}/{1}", noteSearchIndex + 1, noteSearchMatches.Count);
            LayoutSearchBar();
        }

        private void FocusCurrentMatch(bool keepSearchFocus = true)
        {
            if (noteSearchIndex < 0 || noteSearchIndex >= noteSearchMatches.Count || richTextBox1.IsDisposed) return;
            var match = noteSearchMatches[noteSearchIndex];
            bool prevHide = richTextBox1.HideSelection;
            richTextBox1.HideSelection = false;
            richTextBox1.Select(match.Start, match.Length);
            richTextBox1.ScrollToCaret();
            if (!keepSearchFocus) richTextBox1.Focus();
            else if (prevHide)
            {
                // Keep selection visible while typing in search box.
                SendMessage(richTextBox1.Handle, 0x043F, IntPtr.Zero, IntPtr.Zero);
            }
        }
    }
}
