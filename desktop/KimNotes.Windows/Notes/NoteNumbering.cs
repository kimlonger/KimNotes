using System.Globalization;
using System.Windows.Documents;

namespace KimNotes.Windows.Notes
{
    internal static partial class NoteChecklist
    {
        // WPF's decimal marker cannot render "一、" or "(1)". Use readable RTF text with
        // an invisible marker separator so manually typed numbers and spaces are left alone.
        // Ideographic commas already carry trailing width, so use a zero-width separator for them.
        private const char NumberGap = '\u2009';
        private const char CommaGap = '\u200B';

        private sealed class NumberPrefix : TextRange
        {
            internal readonly NoteListStyle Style;
            internal readonly int Index;

            internal NumberPrefix(TextPointer start, TextPointer end, NoteListStyle style, int index)
                : base(start, end)
            {
                Style = style;
                Index = index;
            }

            internal void Remove() => Text = string.Empty;
        }

        private static bool IsCustomNumber(NoteListStyle style) =>
            style is NoteListStyle.Comma or NoteListStyle.Parentheses;

        private const string Digits = "零一二三四五六七八九";
        private const string Units = "十百千万亿";
        private static readonly int[] UnitValues = { 10, 100, 1000, 10000, 100000000 };

        private static string ChineseNumber(int value, bool leading = true)
        {
            if (value < 10) return Digits[value].ToString();
            int place = UnitValues.Length - 1;
            while (UnitValues[place] > value) place--;
            int unit = UnitValues[place], remainder = value % unit;
            // 十一 starts with 十, but the same tens place in 一百一十一 keeps the 一.
            string high = leading && value < 20 ? "" : ChineseNumber(value / unit, leading);
            string label = high + Units[place];
            if (remainder == 0) return label;
            return label + (remainder < unit / 10 ? "零" : "") + ChineseNumber(remainder, false);
        }

        private static int ReadChineseNumber(string text)
        {
            long total = 0;
            int group = 0, digit = 0;
            foreach (char c in text)
            {
                int place = Units.IndexOf(c);
                if (place < 0)
                {
                    digit = Digits.IndexOf(c);
                    if (digit < 0) return 0;
                    continue;
                }
                int unit = UnitValues[place];
                if (unit < 10000) group += (digit == 0 ? 1 : digit) * unit;
                else
                {
                    total += (long)(group + digit) * unit;
                    group = 0;
                }
                digit = 0;
            }
            total += group + digit;
            return total > 0 && total < int.MaxValue && ChineseNumber((int)total) == text ? (int)total : 0;
        }

        private static string NumberLabel(NoteListStyle style, int index) =>
            style == NoteListStyle.Comma
                ? ChineseNumber(index) + "、" + CommaGap
                : "(" + index.ToString(CultureInfo.InvariantCulture) + ")" + NumberGap;

        private static NumberPrefix FindNumber(Paragraph paragraph)
        {
            if (paragraph == null || NativeList(paragraph) != null) return null;
            var start = paragraph.ContentStart.GetInsertionPosition(Ahead);
            if (start == null || start.Paragraph != paragraph) return null;
            var cursor = start;
            bool parentheses = false;
            int index = 0, length = 0;
            while (cursor != null && cursor.CompareTo(paragraph.ContentEnd) < 0)
            {
                var next = cursor.GetNextInsertionPosition(Ahead);
                if (next == null || next.CompareTo(paragraph.ContentEnd) > 0) return null;
                string part = new TextRange(cursor, next).Text;
                if (part.Length != 1) return null;
                if (cursor == start && part == "(") parentheses = true;
                else if (parentheses && part[0] >= '0' && part[0] <= '9' && index < 10000000)
                {
                    if (index == 0 && part[0] == '0') return null;
                    index = index * 10 + part[0] - '0';
                }
                else if (!parentheses && (Digits.IndexOf(part[0]) >= 0 || Units.IndexOf(part[0]) >= 0))
                {
                    if (++length > 20) return null;
                }
                else
                {
                    if (part != (parentheses ? ")" : "、")) return null;
                    var end = next.GetNextInsertionPosition(Ahead);
                    if (end == null || end.CompareTo(paragraph.ContentEnd) > 0) return null;
                    string gap = new TextRange(next, end).Text;
                    if (gap != NumberGap.ToString() && (parentheses || gap != CommaGap.ToString())) return null;
                    if (!parentheses) index = ReadChineseNumber(new TextRange(start, cursor).Text);
                    if (index == 0) return null;
                    return new NumberPrefix(start, end, parentheses ? NoteListStyle.Parentheses : NoteListStyle.Comma, index);
                }
                cursor = next;
            }
            return null;
        }

        private static TextPointer AddNumber(Paragraph paragraph, NoteListStyle style, int index)
        {
            var label = new Run(NumberLabel(style, index));
            double size = LineSize(paragraph);
            if (size != paragraph.FontSize) label.FontSize = size;
            var first = paragraph.Inlines.FirstInline;
            if (first == null) paragraph.Inlines.Add(label);
            else paragraph.Inlines.InsertBefore(first, label);
            return label.ContentEnd;
        }

        private static int NextNumber(Paragraph paragraph, NoteListStyle style)
        {
            var previous = IsCustomNumber(style) ? FindNumber(paragraph.PreviousBlock as Paragraph) : null;
            return previous?.Style == style ? previous.Index + 1 : 1;
        }

        private static void RenumberFrom(Paragraph paragraph, int? startIndex = null)
        {
            var prefix = FindNumber(paragraph);
            if (prefix == null) return;
            var style = prefix.Style;
            int index = startIndex ?? NextNumber(paragraph, style);
            while (prefix?.Style == style && prefix.Index != index)
            {
                prefix.Text = NumberLabel(style, index++);
                paragraph = paragraph.NextBlock as Paragraph;
                prefix = FindNumber(paragraph);
            }
        }
    }
}
