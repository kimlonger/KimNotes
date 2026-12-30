using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace KimNotes
{
    public partial class note
    {
        // A single tab aligns the five marker styles, including after RTF reload.
        // Only our own prefix or a native legacy bullet is removed; typed numbers,
        // file names and punctuation without the tab remain user content.
        private static readonly Regex Marker = new Regex(@"^(?:(•)|([0-9]{1,6})\.|([一二三四五六七八九十百千万零]+)、|\(([0-9]{1,6})\)|([☐☑]))\t",
            RegexOptions.CultureInvariant);
        private readonly char[] lineProbe = new char[24];

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")]
        private static extern IntPtr ReadLine(IntPtr window, int message, IntPtr line, [In, Out] char[] chars);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")]
        private static extern IntPtr ReplaceSelection(IntPtr window, int message, IntPtr mayUndo, string text);

        private static int ParagraphStart(string text, int index)
            => text.Length == 0 || index <= 0 ? 0 : text.LastIndexOf('\n', Math.Min(index, text.Length) - 1) + 1;

        private static int MarkerStyle(Match match)
        {
            for (int i = 1; i <= 5; i++) if (match.Groups[i].Success) return i - 1;
            return -1;
        }

        private int CurrentList()
        {
            if (richTextBox1.SelectionBullet) return 0;
            // Avoid materializing a long document on every caret move.
            int line = richTextBox1.GetLineFromCharIndex(richTextBox1.SelectionStart);
            if (line < 0) return -1;
            lineProbe[0] = (char)lineProbe.Length;
            int count = (int)ReadLine(richTextBox1.Handle, 0x00C4, (IntPtr)line, lineProbe); // EM_GETLINE
            if (count < 2 || Array.IndexOf(lineProbe, '\t', 0, count) < 0) return -1;
            return MarkerStyle(Marker.Match(new string(lineProbe, 0, count)));
        }

        private static string ChineseNumber(int value)
        {
            const string digits = "零一二三四五六七八九";
            if (value > 9999) return ChineseNumber(value / 10000) + "万" +
                (value % 10000 == 0 ? "" : (value % 10000 < 1000 ? "零" : "") + ChineseNumber(value % 10000));
            var result = new StringBuilder();
            bool zero = false;
            for (int unit = 1000, exponent = 3; unit > 0; unit /= 10, exponent--)
            {
                int digit = value / unit % 10;
                if (digit == 0) { zero = result.Length > 0; continue; }
                if (zero) result.Append('零');
                zero = false;
                if (!(exponent == 1 && digit == 1 && result.Length == 0)) result.Append(digits[digit]);
                if (exponent > 0) result.Append(" 十百千"[exponent]);
            }
            return result.ToString();
        }

        private static string ListMarker(int kind, int position)
        {
            switch (kind)
            {
                case 0: return "•\t";
                case 1: return position + ".\t";
                case 2: return ChineseNumber(position) + "、\t";
                case 3: return "(" + position + ")\t";
                case 4: return "☐\t";
                default: return "";
            }
        }

        private static Match Prefix(string text, int start) =>
            Marker.Match(text.Substring(start, Math.Min(24, text.Length - start)));

        private static int PositionInList(string text, int start, int kind)
        {
            int number = 1;
            if (kind < 1 || kind > 3) return number;
            while (start > 0)
            {
                start = ParagraphStart(text, start - 1);
                var previous = Prefix(text, start);
                if (MarkerStyle(previous) != kind) break;
                if (kind != 2 && int.TryParse(previous.Groups[kind + 1].Value, out int value)) return value + 1;
                number++;
            }
            return number;
        }

        private void ReplaceRange(int start, int length, string text)
        {
            richTextBox1.Select(start, length);
            ReplaceSelection(richTextBox1.Handle, 0x00C2, (IntPtr)1, text); // EM_REPLACESEL with undo
        }

        private void ToggleList(int kind)
        {
            var box = richTextBox1;
            if (formatting || ((DocumentRichTextBox)box).ImeComposing) return;
            string text = box.Text;
            int start = box.SelectionStart, end = start + box.SelectionLength;
            int first = ParagraphStart(text, start);
            bool native = box.SelectionBullet;
            if (kind == (native ? 0 : MarkerStyle(Prefix(text, first)))) kind = -1;
            int number = PositionInList(text, first, kind);
            var lines = new List<int> { first };
            for (int next = text.IndexOf('\n', first); next >= 0 && next + 1 < end; next = text.IndexOf('\n', next + 1))
                lines.Add(next + 1);
            formatting = true;
            SendMessage(box.Handle, 0x000B, IntPtr.Zero, IntPtr.Zero);
            try
            {
                // Native bullets from older notes can be replaced without touching the text.
                if (native || box.SelectionLength > 0) box.SelectionBullet = false;
                for (int i = lines.Count - 1; i >= 0; i--)
                {
                    int at = lines[i];
                    int oldLength = Prefix(text, at).Length;
                    string marker = ListMarker(kind, number + i);
                    if (oldLength == 0 && marker.Length == 0) continue;
                    ReplaceRange(at, oldLength, marker);
                    if (marker.Length > 0)
                    {
                        int tab = (int)Math.Round((kind == 2 ? 3.8 : 2.65) * CurrentFontPixels() * DeviceDpi / 96.0);
                        box.SelectionTabs = new[] { tab };
                    }
                    int delta = marker.Length - oldLength;
                    if (at <= start) start = Math.Max(at + marker.Length, start + delta);
                    end = Math.Max(at + marker.Length, end + delta);
                }
                box.Select(start, Math.Max(0, end - start));
            }
            finally
            {
                SendMessage(box.Handle, 0x000B, (IntPtr)1, IntPtr.Zero);
                formatting = false;
                box.Invalidate();
            }
            box.Focus();
            MarkEdited();
            UpdateFormatButtons();
        }

        private int CurrentFontPixels()
        {
            var cf = ReadFormat();
            return (cf.Mask & SizeFlag) == 0 ? bodySize : Math.Max(10, (int)Math.Round(cf.Height / 15d));
        }

        private bool RemoveEmptyMarker()
        {
            var box = richTextBox1;
            if (box.SelectionLength != 0 || box.SelectionStart < 2) return false;
            if (CurrentList() < 0) return false;
            string text = box.Text;
            int start = ParagraphStart(text, box.SelectionStart);
            int length = Prefix(text, start).Length;
            if (length == 0 || box.SelectionStart != start + length) return false;
            int kind = MarkerStyle(Prefix(text, start));
            ReplaceRange(start, length, "");
            if (kind >= 1 && kind <= 3) RenumberFollowing(kind);
            return true;
        }

        private bool TryToggleChecklistAtCaret()
        {
            var box = richTextBox1;
            if (formatting || ((DocumentRichTextBox)box).ImeComposing || box.SelectionLength != 0) return false;
            int start = ParagraphStart(box.Text, box.SelectionStart);
            var marker = Prefix(box.Text, start);
            if (MarkerStyle(marker) != 4) return false;
            if (box.SelectionStart > start + marker.Length) return false;
            int caret = box.SelectionStart;
            ReplaceRange(start, 1, marker.Value[0] == '☐' ? "☑" : "☐");
            box.Select(caret, 0);
            MarkEdited();
            return true;
        }

        private void UpdateChecklistCursor(Point location)
        {
            var box = richTextBox1;
            if (box.IsDisposed || box.TextLength == 0) return;
            int index = box.GetCharIndexFromPosition(location);
            int line = box.GetLineFromCharIndex(index);
            int start = box.GetFirstCharIndexFromLine(line);
            bool onBox = false;
            if (start >= 0 && index <= start + 1 && start + 1 < box.TextLength)
            {
                var origin = box.GetPositionFromCharIndex(start);
                if (location.X >= origin.X && location.X <= origin.X + CurrentFontPixels() * DeviceDpi / 96f * 1.4f)
                {
                    var marker = Prefix(box.Text, start);
                    onBox = MarkerStyle(marker) == 4;
                }
            }
            Cursor target = onBox ? Cursors.Hand : Cursors.IBeam;
            if (box.Cursor != target) box.Cursor = target;
        }

        private bool ContinueParagraph()
        {
            var box = richTextBox1;
            if (continueStyle && CurrentList() < 0 && box.SelectionStart == 0) return false;
            int caret = box.SelectionStart;
            var text = box.Text;
            int start = ParagraphStart(text, caret);
            var existing = Prefix(text, start);
            int kind = MarkerStyle(existing);
            bool native = box.SelectionBullet;
            if (kind < 0 && !native && continueStyle) return false;
            int next = text.IndexOf('\n', start);
            int length = (next < 0 ? text.Length : next) - start;
            if ((kind >= 0 || native) && length == existing.Length && box.SelectionLength == 0)
            {
                if (native) box.SelectionBullet = false;
                if (existing.Length > 0) ReplaceRange(start, existing.Length, "");
                if (!continueStyle) ClearFormatting();
                return true;
            }
            if (native && continueStyle) return false;
            string marker = continueStyle && kind >= 0 && caret >= start + existing.Length
                ? ListMarker(kind, PositionInList(text, start, kind) + 1) : "";
            ReplaceRange(caret, box.SelectionLength, "\r" + marker);
            if (!continueStyle)
            {
                if (native) box.SelectionBullet = false;
                ClearFormatting();
            }
            else if (marker.Length != 0) RenumberFollowing(kind);
            box.ScrollToCaret();
            UpdateFormatButtons();
            return true;
        }

        private void RenumberFollowing(int kind)
        {
            if (kind < 1 || kind > 3) return;
            int caret = richTextBox1.SelectionStart;
            string text = richTextBox1.Text;
            int number = PositionInList(text, ParagraphStart(text, caret), kind);
            var changes = new List<Tuple<int,int,string>>();
            for (int e = text.IndexOf('\n', caret); e >= 0; e = text.IndexOf('\n', e + 1))
            {
                var prefix = Prefix(text, e + 1);
                if (MarkerStyle(prefix) != kind) break;
                string marker = ListMarker(kind, ++number);
                if (prefix.Value != marker) changes.Add(Tuple.Create(e + 1, prefix.Length, marker));
            }
            for (int i = changes.Count - 1; i >= 0; i--)
                ReplaceRange(changes[i].Item1, changes[i].Item2, changes[i].Item3);
            if (changes.Count > 0) richTextBox1.Select(caret, 0);
        }

        private void ChecklistClick(object sender, MouseEventArgs e)
        {
            var box = richTextBox1;
            if (e.Button != MouseButtons.Left || box.SelectionLength != 0) return;
            int index = box.GetCharIndexFromPosition(e.Location);
            int line = box.GetLineFromCharIndex(index);
            int start = box.GetFirstCharIndexFromLine(line);
            if (start < 0 || index > start + 1 || start + 1 >= box.TextLength) return;
            var origin = box.GetPositionFromCharIndex(start);
            if (e.X < origin.X || e.X > origin.X + CurrentFontPixels() * DeviceDpi / 96f * 1.4) return;
            var marker = Prefix(box.Text, start);
            if (MarkerStyle(marker) != 4) return;
            ReplaceRange(start, 1, marker.Value[0] == '☐' ? "☑" : "☐");
            MarkEdited();
        }
    }
}
