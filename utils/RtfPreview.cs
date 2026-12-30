using System;
using System.IO;
using System.Text;

namespace KimNotes.utils
{
    // Strip pictures and OLE groups without transcoding legacy ANSI bytes.
    // Only the remaining text/formatting is buffered for the preview RichEdit.
    internal sealed class RtfPreview
    {
        private static readonly byte[] placeholder = Encoding.ASCII.GetBytes(@"{\uc1 [\u22270?\u29255?]}");
        private readonly Stream input;
        private readonly byte[] block = new byte[32768];
        private readonly StringBuilder word = new StringBuilder(18);
        private int current, length, skipDepth;
        private long candidate = -1;

        internal RtfPreview(Stream stream) { input = stream; }

        private int Peek()
        {
            if (current < length) return block[current];
            length = input.Read(block, 0, block.Length);
            current = 0;
            return length == 0 ? -1 : block[0];
        }

        private void Pass(MemoryStream output)
        {
            if (skipDepth == 0) output.WriteByte(block[current]);
            current++;
        }

        private static bool Letter(int c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');

        internal void CopyTo(MemoryStream output)
        {
            int c;
            while ((c = Peek()) >= 0)
            {
                if (c == '{')
                {
                    if (skipDepth != 0) skipDepth++;
                    else candidate = output.Position;
                    Pass(output);
                }
                else if (c == '}')
                {
                    candidate = -1;
                    Pass(output);
                    if (skipDepth > 0) skipDepth--;
                }
                else if (c == '\\') Control(output);
                else if (candidate >= 0 && (c == ' ' || c == '\r' || c == '\n' || c == '\t')) Pass(output);
                else
                {
                    candidate = -1;
                    int start = current;
                    // A multi-megabyte hex payload typically has no control bytes.
                    while (current < length && block[current] != '{' && block[current] != '}' && block[current] != '\\') current++;
                    if (skipDepth == 0) output.Write(block, start, current - start);
                }
            }
        }

        private void Control(MemoryStream output)
        {
            Pass(output);
            int c = Peek();
            if (c < 0) return;
            if (!Letter(c))
            {
                if (c != '*') candidate = -1;
                Pass(output); // includes escaped slashes and braces
                return;
            }
            word.Clear();
            while (Letter(c))
            {
                if (word.Length < 18) word.Append((char)c);
                Pass(output);
                c = Peek();
            }
            if (candidate >= 0)
            {
                string name = word.ToString();
                if (name == "pict" || name == "object" || name == "shppict" || name == "nonshppict")
                {
                    output.SetLength(candidate);
                    output.Write(placeholder, 0, placeholder.Length);
                    skipDepth = 1;
                }
                candidate = -1;
            }
            bool binary = word.Length == 3 && word[0] == 'b' && word[1] == 'i' && word[2] == 'n';
            if (!binary) return;
            int count = 0;
            while (c >= '0' && c <= '9')
            {
                if (count > (int.MaxValue - (c - '0')) / 10) throw new InvalidDataException("无效的 RTF 数据长度。");
                count = count * 10 + c - '0';
                Pass(output);
                c = Peek();
            }
            if (c == ' ') Pass(output);
            while (count > 0)
            {
                if (Peek() < 0) throw new EndOfStreamException();
                int size = Math.Min(length - current, count);
                if (skipDepth == 0) output.Write(block, current, size);
                current += size;
                count -= size;
            }
        }
    }
}
