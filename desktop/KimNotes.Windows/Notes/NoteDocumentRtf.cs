using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using KimNotes.utils;

namespace KimNotes.Windows.Notes
{
    internal static class NoteDocumentRtf
    {
        // RTF measures fonts in half-points. The original editor used 14 DIP (21 half-points).
        internal const int DefaultHalfPoints = 21;
        internal const int MaxFileBytes = 128 * 1024 * 1024;
        private const int MaxPreviewBytes = 32 * 1024 * 1024;
        private const string RtfHeader = "{\\rtf1";
        private const string BodySizeTag = "{\\*\\kimnotesbodysize";
        private const string BodyInkTag = "{\\*\\kimnotesbodyink";
        private const string SavedFontTag = "{\\*\\kimnotesfont";
        private const string StyleTag = "{\\*\\kimnotesstyle ";
        private const string WpfLayout = @"\uc1\htmautsp\deff";
        private static readonly byte[] PicturePreview = Encoding.ASCII.GetBytes(@"{\uc1 [\u22270?\u29255?]}");

        internal static FlowDocument ReadCloudPreview(string rtf)
        {
            using var buffer = new MemoryStream(Encoding.ASCII.GetBytes(EscapeLegacyBytes(rtf)));
            return Read(buffer);
        }

        // WPF reads RTF as ASCII and RichEdit converts .NET strings via the system
        // code page. Escapes make both use the document's declared code page.
        internal static string EscapeLegacyBytes(string rtf)
        {
            StringBuilder escaped = null;
            int start = 0;
            for (int i = 0; i < rtf.Length; i++)
            {
                if (rtf[i] < 128) continue;
                escaped ??= new StringBuilder(rtf.Length);
                escaped.Append(rtf, start, i - start);
                if (rtf[i] <= 255) escaped.Append(@"\'").Append(((int)rtf[i]).ToString("x2", CultureInfo.InvariantCulture));
                else escaped.Append(@"{\uc1\u").Append(unchecked((short)rtf[i]).ToString(CultureInfo.InvariantCulture)).Append("?}");
                if (escaped.Length > MaxFileBytes) throw new InvalidDataException("便签超过安全读取限制。");
                start = i + 1;
            }
            if (escaped == null) return rtf;
            if (escaped.Length + rtf.Length - start > MaxFileBytes) throw new InvalidDataException("便签超过安全读取限制。");
            return escaped.Append(rtf, start, rtf.Length - start).ToString();
        }

        internal static FlowDocument Read(Stream input)
        {
            CheckSize(input, MaxFileBytes);
            long header = FindHeader(input);
            var (bodySize, bodyInk, savedFont, wpfLayout) = ReadLayout(input, header);
            FlowDocument document;
            List<byte[]> extractedPngs = null;
            if (input.CanSeek && NoteBitmap.TryStripLargePngsFromRtfStream(input, header, out var strippedRtf, out extractedPngs))
            {
                using (strippedRtf)
                    document = ReadDocument(strippedRtf, 0);
            }
            else
            {
                document = ReadDocument(input, header);
            }
            var style = ReadStyle(input);
            NormalizeLoadedDocument(document, bodySize, bodyInk, savedFont, wpfLayout, style);
            NoteBitmap.Prepare(document, extractedPngs);
            return document;
        }

        internal static FlowDocument ReadTextOnlyDocument(Stream input)
        {
            CheckSize(input, MaxPreviewBytes);
            long header = FindHeader(input);
            var (bodySize, bodyInk, savedFont, wpfLayout) = ReadLayout(input, header);
            var style = ReadStyle(input);
            input.Position = header;
            var document = ReadPreviewDocument(input, includePicturePlaceholder: false);
            NormalizeLoadedDocument(document, bodySize, bodyInk, savedFont, wpfLayout, style);
            return document;
        }

        private static void NormalizeLoadedDocument(FlowDocument document, int bodySize, Color? bodyInk, int savedFont, bool wpfLayout, string style)
        {
            NoteDocumentColors.RestoreBodyInk(document, bodyInk);
            foreach (var element in FormattingElements(document))
            {
                if (element.ReadLocalValue(TextElement.FontSizeProperty) is double size && HalfPoints(size) == bodySize)
                    element.ClearValue(TextElement.FontSizeProperty);
                if (element != document && element.ReadLocalValue(TextElement.FontFamilyProperty) is FontFamily font &&
                    string.Equals(font.Source, "Georgia", StringComparison.OrdinalIgnoreCase))
                    element.ClearValue(TextElement.FontFamilyProperty);
                if (wpfLayout && element is List list) RestoreDefaultListIndent(list);
            }
            foreach (var element in new List<DependencyObject>(FormattingElements(document)))
            {
                if (element is not Paragraph paragraph) continue;
                // RTF promotes a uniformly sized heading to a paragraph property. Keep the
                // authored size on its text so clearing the style or pressing Enter can
                // inherit the user's body size instead of the old heading size.
                if (paragraph.ReadLocalValue(TextElement.FontSizeProperty) is double size)
                {
                    foreach (var inline in paragraph.Inlines)
                        if (inline.ReadLocalValue(TextElement.FontSizeProperty) == DependencyProperty.UnsetValue)
                            inline.FontSize = size;
                    paragraph.ClearValue(TextElement.FontSizeProperty);
                }
                NoteFormatting.SinkParagraphForeground(paragraph);
                NoteChecklist.NormalizeSpacing(paragraph);
            }
            // Restore the actual size only after removing the RTF placeholder from the document and its runs.
            if (savedFont >= NoteFormatting.MinimumBodySize && savedFont <= NoteFormatting.MaximumBodySize)
                document.FontSize = savedFont;
            else if (wpfLayout && InitConfig.GetConfigValue(InitConfig.LegacyBodySizeKey) is string previous)
                document.FontSize = NoteFormatting.BodyFontSize(previous);
            if (style != null) NoteFormatting.LoadStyle(document, style);
            else NoteFormatting.SetDocumentInk(document, (wpfLayout ? InitConfig.GetConfigValue(InitConfig.LegacyBodyColorKey) : null)
                ?? InitConfig.GetConfigValue(InitConfig.EditorFontColorKey));
        }

        // An ignorable destination just before the final brace keeps the legacy reader's fixed
        // header intact. Its length lets us seek to it without scanning embedded picture bytes.
        private static string ReadStyle(Stream input)
        {
            const int tailSize = 11; // ':' + eight digits + two closing braces
            if (!input.CanSeek || input.Length <= tailSize + StyleTag.Length) return null;
            using var reader = new BinaryReader(input, Encoding.ASCII, leaveOpen: true);
            input.Position = input.Length - tailSize;
            string tail = Encoding.ASCII.GetString(reader.ReadBytes(tailSize));
            if (tail.Length != tailSize || tail[0] != ':' || !tail.EndsWith("}}", StringComparison.Ordinal) ||
                !int.TryParse(tail.Substring(1, 8), NumberStyles.None, CultureInfo.InvariantCulture, out int length) ||
                length < 1 || length > 4 * 1024 * 1024 || length + tailSize + StyleTag.Length > input.Length) return null;
            input.Position -= tailSize + StyleTag.Length + length;
            if (Encoding.ASCII.GetString(reader.ReadBytes(StyleTag.Length)) != StyleTag) return null;
            return Encoding.ASCII.GetString(reader.ReadBytes(length));
        }

        internal static string ReadPreviewText(Stream input)
        {
            CheckSize(input, MaxFileBytes);
            input.Position = FindHeader(input);
            var document = ReadPreviewDocument(input, includePicturePlaceholder: true);
            return new TextRange(document.ContentStart, document.ContentEnd).Text;
        }

        private static void CheckSize(Stream stream, int limit)
        {
            if (stream.CanSeek && stream.Length > limit)
                throw new InvalidDataException("便签文件超过读取大小限制，原文件已保留。");
        }

        // Preserve the original RTF bytes, but don't materialize the hex payload of
        // an embedded image as a full-size UTF-16 string just to discard it.
        private static FlowDocument ReadPreviewDocument(Stream input, bool includePicturePlaceholder)
        {
            using var text = new MemoryStream();
            var groups = new Stack<long>();
            int hiddenDepth = 0;
            long copied = 0;
            var buffer = new byte[Math.Min(8192, input.Length - input.Position)];
            int next = 0, end = 0;
            int Read()
            {
                if (next == end)
                {
                    next = 0;
                    end = input.Read(buffer, 0, buffer.Length);
                    if (end == 0) return -1;
                }
                return buffer[next++];
            }

            var word = new char["nonshppict".Length];
            int length = 0;
            bool Is(string control)
            {
                if (length != control.Length) return false;
                for (int i = 0; i < length; i++)
                    if (word[i] != control[i]) return false;
                return true;
            }

            int c = Read();
            while (c >= 0)
            {
                if (c != '{' && c != '}' && c != '\\')
                {
                    // Skip an entire run of picture hex at once, including across reads.
                    int start = next - 1;
                    while (next < end && buffer[next] != '{' && buffer[next] != '}' && buffer[next] != '\\') next++;
                    if (hiddenDepth == 0)
                    {
                        text.Write(buffer, start, next - start);
                        if (text.Length > MaxPreviewBytes)
                            throw new InvalidDataException("便签文件超过读取大小限制，原文件已保留。");
                    }
                    c = Read();
                    continue;
                }
                if (c == '{')
                {
                    if (groups.Count == 512) throw new InvalidDataException("便签格式嵌套过深，无法预览。");
                    groups.Push(text.Length);
                }
                if (hiddenDepth == 0) text.WriteByte((byte)c);
                if (c == '}')
                {
                    if (groups.Count == 0) throw new InvalidDataException("便签分组不完整，无法预览。");
                    if (groups.Count == hiddenDepth) { copied = text.Length; hiddenDepth = 0; }
                    groups.Pop();
                }
                if (c != '\\') { c = Read(); continue; }

                c = Read();
                length = 0;
                while (c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z')
                {
                    if (length < word.Length) word[length] = (char)(c | 32);
                    length++;
                    if (hiddenDepth == 0) text.WriteByte((byte)c);
                    c = Read();
                }
                if (length == 0)
                {
                    // Escaped braces and backslashes are literal, as are hex escapes.
                    int count = c == '\'' ? 3 : 1;
                    while (count-- > 0 && c >= 0)
                    {
                        if (hiddenDepth == 0) text.WriteByte((byte)c);
                        c = Read();
                    }
                    continue;
                }
                if (Is("bin")) throw new InvalidDataException("此便签含二进制数据，无法预览。");
                if (hiddenDepth != 0) continue;
                bool image = Is("pict") || Is("shppict");
                if (!image && !Is("nonshppict") && !Is("object")) continue;
                if (groups.Count < 2 || groups.Peek() < copied) throw new InvalidDataException("便签图片分组无效，无法预览。");
                text.SetLength(groups.Peek());
                if (image && includePicturePlaceholder) text.Write(PicturePreview, 0, PicturePreview.Length);
                hiddenDepth = groups.Count;
            }
            if (groups.Count != 0) throw new InvalidDataException("便签分组不完整，无法预览。");
            return ReadDocument(text, 0);
        }

        private static FlowDocument ReadDocument(Stream input, long header)
        {
            input.Position = header;
            var document = new FlowDocument();
            var content = new TextRange(document.ContentStart, document.ContentEnd);
            if (input.Position == 0) content.Load(input, DataFormats.Rtf);
            else
            {
                // WPF rewinds seekable streams, so omit any leading bytes from its copy.
                int remaining = input.CanSeek && input.Length > header && input.Length - header <= int.MaxValue
                    ? (int)(input.Length - header) : 0;
                using var normalized = remaining > 0 ? new MemoryStream(remaining) : new MemoryStream();
                input.CopyTo(normalized);
                normalized.Position = 0;
                content.Load(normalized, DataFormats.Rtf);
            }
            return document;
        }

        private static (int Size, Color? Ink, int Font, bool Wpf) ReadLayout(Stream input, long header)
        {
            input.Position = header;
            using var reader = new BinaryReader(input, Encoding.ASCII, leaveOpen: true);
            string prefix = Encoding.ASCII.GetString(reader.ReadBytes(128));
            int offset = RtfHeader.Length;
            int Tag(string name)
            {
                if (offset + name.Length >= prefix.Length || string.CompareOrdinal(prefix, offset, name, 0, name.Length) != 0) return -1;
                int start = offset + name.Length;
                int end = prefix.IndexOf('}', start);
                if (end <= start || !int.TryParse(prefix.Substring(start, end - start), NumberStyles.None,
                    CultureInfo.InvariantCulture, out int number)) return -1;
                offset = end + 1;
                return number;
            }
            int size = Tag(BodySizeTag);
            int rgb = Tag(BodyInkTag);
            int savedFont = Tag(SavedFontTag);
            Color? marker = rgb >= 0 && rgb <= 0xFFFFFF ? Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb) : null;
            return (size > 0 && size <= 32767 ? size : DefaultHalfPoints, marker, savedFont, prefix.Contains(WpfLayout));
        }

        // The RichEdit round-trip drops the body-size destination and rewrites list
        // margins. Keep the original RTF for WPF content that depends on either.
        internal static bool HasAuthoredLayout(string rtf) =>
            rtf.StartsWith(RtfHeader + SavedFontTag, StringComparison.Ordinal) ||
            rtf.StartsWith(RtfHeader + BodySizeTag, StringComparison.Ordinal) ||
            rtf.StartsWith(RtfHeader + BodyInkTag, StringComparison.Ordinal) ||
            (rtf.IndexOf(WpfLayout, 0, Math.Min(96, rtf.Length), StringComparison.Ordinal) >= 0
                && rtf.Contains(@"\listtable"));

        private static void RestoreDefaultListIndent(List list)
        {
            // WPF writes an unindented editor list with a 720-twip indent in RTF.
            // On import the indent becomes an item margin and overrides our list style.
            if (list.MarkerStyle != TextMarkerStyle.Decimal && list.MarkerStyle != TextMarkerStyle.Disc) return;
            if (list.Padding != new Thickness(0) || list.Margin != new Thickness(0)) return;
            var defaultItemMargin = new Thickness(48, 0, 0, 0);
            foreach (var item in list.ListItems)
                if (item.Margin != defaultItemMargin) return;
            list.ClearValue(Block.PaddingProperty);
            list.ClearValue(Block.MarginProperty);
            foreach (var item in list.ListItems) item.ClearValue(ListItem.MarginProperty);
        }

        private static IEnumerable<DependencyObject> FormattingElements(FlowDocument document)
        {
            yield return document;
            for (var cursor = document.ContentStart; cursor != null; cursor = cursor.GetNextContextPosition(LogicalDirection.Forward))
                if (cursor.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.ElementStart &&
                    cursor.GetAdjacentElement(LogicalDirection.Forward) is TextElement element)
                    yield return element;
        }

        private static int HalfPoints(double dip) => (int)Math.Round(dip * 1.5, MidpointRounding.AwayFromZero);

        private static long FindHeader(Stream input)
        {
            int value = input.ReadByte();
            if (value == 0xef && input.ReadByte() == 0xbb && input.ReadByte() == 0xbf)
                value = input.ReadByte();
            while (value == ' ' || (value >= '\t' && value <= '\r')) value = input.ReadByte();

            long offset = input.Position - 1;
            // The WPF loader can otherwise treat invalid note bytes as literal text.
            foreach (char expected in "{\\rtf")
            {
                if (value != expected) throw new FileFormatException("文件缺少有效的 RTF 标记。");
                value = input.ReadByte();
            }
            return offset;
        }

        internal static string PreviewText(FlowDocument document)
        {
            var start = document.ContentStart;
            StringBuilder text = null;
            for (var cursor = start; cursor != null; cursor = cursor.GetNextContextPosition(LogicalDirection.Forward))
            {
                if (cursor.GetPointerContext(LogicalDirection.Forward) != TextPointerContext.EmbeddedElement ||
                    !(cursor.GetAdjacentElement(LogicalDirection.Forward) is Image)) continue;
                if (text == null) text = new StringBuilder();
                text.Append(new TextRange(start, cursor).Text).Append("[图片]");
                start = cursor.GetNextContextPosition(LogicalDirection.Forward);
            }
            var tail = new TextRange(start, document.ContentEnd).Text;
            return text == null ? tail : text.Append(tail).ToString();
        }

        internal static void Write(FlowDocument document, Stream output)
        {
            // Older clients see an ordinary RTF size. Keep the inherited size distinct from
            // any explicitly sized text so opening this note can restore that distinction.
            var explicitSizes = new HashSet<int>();
            var explicitInks = new HashSet<Color>();
            foreach (var element in FormattingElements(document))
            {
                if (element.ReadLocalValue(TextElement.ForegroundProperty) is SolidColorBrush ink)
                    explicitInks.Add(ink.Color);
                if (element != document && element.ReadLocalValue(TextElement.FontSizeProperty) is double size)
                {
                    // WPF can round odd DIP sizes to either adjacent RTF half-point.
                    explicitSizes.Add((int)Math.Floor(size * 1.5));
                    explicitSizes.Add((int)Math.Ceiling(size * 1.5));
                }
            }
            int bodySize = DefaultHalfPoints;
            while (explicitSizes.Contains(bodySize)) bodySize++;
            bool inheritedSize = document.ReadLocalValue(FlowDocument.FontSizeProperty) == DependencyProperty.UnsetValue;
            double originalSize = document.FontSize;
            bool inheritedFamily = document.ReadLocalValue(FlowDocument.FontFamilyProperty) == DependencyProperty.UnsetValue;
            var foreground = FlowDocument.ForegroundProperty;
            bool inherited = document.ReadLocalValue(foreground) == DependencyProperty.UnsetValue;
            Color? marker = NoteDocumentColors.BodyMarker(explicitInks);
            string tags = bodySize == DefaultHalfPoints ? "" : BodySizeTag + bodySize.ToString(CultureInfo.InvariantCulture) + "}";
            if (marker is Color body)
            {
                int rgb = body.R << 16 | body.G << 8 | body.B;
                tags += BodyInkTag + rgb.ToString(CultureInfo.InvariantCulture) + "}";
            }
            // A detached document may only have WPF's fallback 16 DIP. Keep such input untagged.
            // Append after both legacy tags so earlier readers still recognize their markers.
            if (!inheritedSize || document.Parent is RichTextBox)
                tags += SavedFontTag + Math.Round(originalSize).ToString(CultureInfo.InvariantCulture) + "}";
            var style = NoteFormatting.SaveStyle(document);
            NoteListLayout.WithoutBulletScaling(document, () =>
            {
                try
                {
                    if (inherited) document.SetValue(foreground, marker.HasValue ? new SolidColorBrush(marker.Value) : Brushes.Black);
                    if (inheritedFamily) document.SetValue(FlowDocument.FontFamilyProperty, NoteFormatting.BodyFontFamily);
                    document.FontSize = bodySize / 1.5;
                    using var sentinels = NoteBitmap.SubstituteSentinelsForSave(document, out var originalPngs);
                    bool splicePictures = originalPngs != null && originalPngs.Count > 0;
                    var content = new TextRange(document.ContentStart, document.ContentEnd);
                    if (tags.Length == 0)
                    {
                        if (splicePictures)
                        {
                            using var sentinelOut = new MemoryStream(16384);
                            content.Save(sentinelOut, DataFormats.Rtf);
                            NoteBitmap.SpliceSentinelsToStream(sentinelOut, originalPngs, output);
                        }
                        else content.Save(output, DataFormats.Rtf);
                        CheckSize(output, MaxFileBytes);
                        return;
                    }
                    // Reserve space before WPF's header. A normal file save needs no second copy of embedded pictures.
                    using var buffer = (splicePictures || !output.CanSeek) ? new MemoryStream(16384) : null;
                    Stream encoded = buffer ?? output;
                    byte[] header = Encoding.ASCII.GetBytes(RtfHeader + tags);
                    long start = encoded.Position;
                    encoded.Position += header.Length - RtfHeader.Length;
                    content.Save(encoded, DataFormats.Rtf);
                    long end = encoded.Position;
                    encoded.Position = start;
                    encoded.Write(header, 0, header.Length);
                    encoded.Position = end;
                    if (style != null)
                    {
                        encoded.Position--;
                        byte[] tail = Encoding.ASCII.GetBytes(StyleTag + style + ":" +
                            style.Length.ToString("D8", CultureInfo.InvariantCulture) + "}}");
                        encoded.Write(tail, 0, tail.Length);
                    }
                    if (splicePictures)
                    {
                        NoteBitmap.SpliceSentinelsToStream(buffer, originalPngs, output);
                        CheckSize(output, MaxFileBytes);
                    }
                    else
                    {
                        CheckSize(encoded, MaxFileBytes);
                        if (buffer != null) buffer.WriteTo(output);
                    }
                }
                finally
                {
                    if (inheritedSize) document.ClearValue(FlowDocument.FontSizeProperty);
                    else document.FontSize = originalSize;
                    if (inheritedFamily) document.ClearValue(FlowDocument.FontFamilyProperty);
                    if (inherited) document.ClearValue(foreground);
                }
            });
        }
    }
}
