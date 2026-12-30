using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;
using KimNotes.Windows.Notes;

namespace KimNotes.utils
{
    internal static class CloudDocuments
    {
        internal static Task<bool> HasNativePictures(string path, CancellationToken cancel) => Task.Run(() =>
        {
            if (new FileInfo(path).Length > MaxRestoredRtf) throw new InvalidDataException("便签超过安全读取限制。");
            return File.ReadLines(path, Encoding.GetEncoding(28591)).Any(line => HasControl(line, @"\pngblip"));
        }, cancel);

        // Exact keys win, even when both themes share the same legacy slot.
        // Only keyless documents can be echoes from a server that lost the distinction.
        internal static int ReadThemeId(JObject document, int existingId = -1)
        {
            string key = document.Value<string>("themeKey");
            if (NoteTheme.FromSyncKey(key) is NoteTheme exact) return exact.Id;
            int id = 0;
            var theme = document["themeId"];
            if (theme?.Type == JTokenType.Integer || theme?.Type == JTokenType.String)
                int.TryParse(theme.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out id);
            string variant = id == 0 ? document.Value<string>("themeVariant") : null;
            var existing = existingId >= 0 && string.IsNullOrEmpty(key) ? NoteTheme.All.Find(t => t.Id == existingId) : null;
            if (existing?.WireId == id && (variant == null || existing.WireVariant == variant)) return existingId;
            return variant == "night" ? 9 : variant == "green" ? 10 : id;
        }

        private const int MaxRtf = 32 * 1024 * 1024;
        private const int MaxRestoredRtf = 128 * 1024 * 1024;
        private const int MaxImage = 10 * 1024 * 1024;
        private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        private static readonly Regex Marker = new Regex(@"\{\\\*\\kimimage ([0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12})\}", RegexOptions.Compiled);
        private static readonly Regex Properties = new Regex(@"^(?:\\(?:picwgoal|pichgoal|picscalex|picscaley|piccropl|piccropr|piccropt|piccropb)-?\d{1,7})*$", RegexOptions.Compiled);
        private static readonly Regex Property = new Regex(@"\\(picwgoal|pichgoal|picscalex|picscaley|piccropl|piccropr|piccropt|piccropb)(-?\d+)", RegexOptions.Compiled);
        internal static string Pack(string rtf)
        {
            Validate(rtf);
            using (var stream = new MemoryStream()) {
                using (var gzip = new GZipStream(stream, CompressionMode.Compress, true)) {
                    var bytes = Encoding.UTF8.GetBytes(rtf); gzip.Write(bytes, 0, bytes.Length);
                }
                var packed = Convert.ToBase64String(stream.ToArray());
                if (packed.Length > 2 * 1024 * 1024) throw new InvalidDataException("便签富文本超过云端限制；本机内容仍保留。");
                return packed;
            }
        }
        internal static string Unpack(string packed) => ReadDocumentData(() => UnpackCore(packed));

        private static string UnpackCore(string packed)
        {
            if (packed == null || packed.Length > 2 * 1024 * 1024) throw new InvalidDataException("云端富文本过大。");
            using (var stream = new MemoryStream(Convert.FromBase64String(packed)))
            using (var gzip = new GZipStream(stream, CompressionMode.Decompress))
            using (var output = new MemoryStream()) {
                var bytes = new byte[16384]; int read;
                while ((read = gzip.Read(bytes, 0, bytes.Length)) > 0) {
                    if (output.Length + read > MaxRtf) throw new InvalidDataException("云端富文本过大。");
                    output.Write(bytes, 0, read);
                }
                var rtf = new UTF8Encoding(false, true).GetString(output.ToArray()); Validate(rtf); return rtf;
            }
        }

        private static bool IsDocumentFormatError(Exception error) => error is FormatException || error is ArgumentException ||
            error is InvalidCastException || error is OverflowException;

        private static InvalidDataException InvalidDocument(Exception error) =>
            new InvalidDataException("云端便签的内容或图片格式无效；本机内容仍保留。", error);

        private static T ReadDocumentData<T>(Func<T> read)
        {
            try { return read(); }
            catch (Exception error) when (IsDocumentFormatError(error)) { throw InvalidDocument(error); }
        }
        private static readonly Regex Unsupported = new Regex(
            @"\\(?:object|objdata|objclass|filetbl|bin)(?![a-zA-Z])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        // A literal slash is written as \\. A third slash starts a real control word.
        private static bool Escaped(string rtf, int index)
        {
            int start = index;
            while (start > 0 && rtf[start - 1] == '\\') start--;
            return ((index - start) & 1) != 0;
        }

        private static bool ContainsUnsupportedControl(string rtf)
        {
            for (var match = Unsupported.Match(rtf); match.Success; match = match.NextMatch())
                if (!Escaped(rtf, match.Index)) return true;
            return false;
        }

        private static int FindControl(string rtf, string word, int offset)
        {
            int at;
            while ((at = rtf.IndexOf(word, offset, StringComparison.Ordinal)) >= 0)
            {
                offset = at + word.Length;
                if (!Escaped(rtf, at) && (offset == rtf.Length ||
                    !(rtf[offset] is >= 'a' and <= 'z' or >= 'A' and <= 'Z'))) return at;
            }
            return -1;
        }

        private static bool HasControl(string rtf, string word) => FindControl(rtf, word, 0) >= 0;

        private static void Validate(string rtf, int limit = MaxRtf)
        {
            if (rtf == null || !rtf.StartsWith(@"{\rtf", StringComparison.Ordinal) || Encoding.UTF8.GetByteCount(rtf) > limit ||
                ContainsUnsupportedControl(rtf))
                throw new InvalidDataException("此便签包含不支持同步的嵌入对象，或超过安全还原限制；本机内容仍保留。");
        }
        private static void ValidateTemplate(string rtf)
        {
            int depth = 0;
            for (int i = 0; i < rtf.Length; i++) {
                if (rtf[i] == '\\') { i++; continue; }
                if (rtf[i] == '{' && ++depth > 256 || rtf[i] == '}' && --depth < 0) throw new InvalidDataException("云端图片模板的分组无效。");
            }
            if (depth != 0) throw new InvalidDataException("云端图片模板的分组无效。");
        }
        private sealed class Picture
        {
            internal int Start, Length;
            internal string Rtf;
        }
        private static List<Picture> PictureGroups(string rtf)
        {
            var result = new List<Picture>();
            int at = 0;
            while ((at = FindControl(rtf, @"\pict", at)) >= 0) {
                int start = rtf.LastIndexOf('{', at), depth = 0, end = -1;
                while (start > 0 && Escaped(rtf, start)) start = rtf.LastIndexOf('{', start - 1);
                if (start < 0) throw new InvalidDataException("便签图片格式无效。");
                for (int i = start; i < rtf.Length; i++) {
                    if (rtf[i] == '\\') { i++; continue; }
                    if (rtf[i] == '{') depth++;
                    if (rtf[i] == '}') depth--;
                    if (rtf[i] == '}' && depth == 0) { end = i; break; }
                }
                if (end < 0) throw new InvalidDataException("便签图片格式无效。");
                result.Add(new Picture { Start = start, Length = end - start + 1, Rtf = rtf.Substring(start, end - start + 1) });
                at = end + 1;
                if (result.Count > 32) throw new InvalidDataException("一张便签最多同步 32 张图片；本机原图仍保留。");
            }
            return result;
        }
        internal static IEnumerable<string> Pictures(string rtf) => PictureGroups(rtf).Select(p => p.Rtf);
        // RichEdit needs STA. Start on demand and exit after idle so the STA thread and WinForms state do not linger forever.
        private static class RichEditWorker
        {
            private static readonly object Gate = new object();
            private static readonly BlockingCollection<Action> Jobs = new BlockingCollection<Action>();
            private static bool running;

            internal static void Enqueue(Action job)
            {
                Jobs.Add(job);
                lock (Gate)
                {
                    if (running) return;
                    running = true;
                    var thread = new Thread(Run) { IsBackground = true, Name = "KimNotes cloud RichEdit" };
                    thread.SetApartmentState(ApartmentState.STA);
                    thread.Start();
                }
            }

            private static void Run()
            {
                while (true)
                {
                    if (Jobs.TryTake(out var job, TimeSpan.FromSeconds(15)))
                    {
                        job();
                        continue;
                    }
                    lock (Gate)
                    {
                        if (Jobs.Count > 0) continue;
                        running = false;
                        return;
                    }
                }
            }
        }

        private static Task<T> OnSta<T>(Func<T> action, CancellationToken cancel)
        {
            if (cancel.IsCancellationRequested) return Task.FromCanceled<T>(cancel);
            var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            RichEditWorker.Enqueue(() =>
            {
                try
                {
                    cancel.ThrowIfCancellationRequested();
                    var value = action();
                    cancel.ThrowIfCancellationRequested();
                    result.TrySetResult(value);
                }
                catch (OperationCanceledException) { result.TrySetCanceled(); }
                catch (Exception error) { result.TrySetException(error); }
            });
            return result.Task;
        }
        private sealed class Source
        {
            internal string Rtf, Text;
            internal NoteMetadata Metadata;
            internal List<Picture> Pictures;
        }
        internal static Task<byte[]> NativeBytes(string rtf, CancellationToken cancel) =>
            Task.Run(async () =>
            {
                Validate(rtf, MaxRestoredRtf);
                rtf = NoteDocumentRtf.EscapeLegacyBytes(rtf);
                if (NoteDocumentRtf.HasAuthoredLayout(rtf) || HasControl(rtf, @"\pngblip"))
                {
                    ValidateTemplate(rtf);
                    return Encoding.GetEncoding(28591).GetBytes(rtf);
                }
                return await OnSta(() =>
                {
                    using var editor = new RichTextBox();
                    using var stream = new MemoryStream();
                    var handle = editor.Handle;
                    try { editor.Rtf = rtf; }
                    catch (ArgumentException error) { throw InvalidDocument(error); }
                    editor.SaveFile(stream, RichTextBoxStreamType.RichText);
                    return stream.ToArray();
                }, cancel);
            }, cancel);

        private static string PictureProperties(string picture)
        {
            var values = new Dictionary<string, string>();
            foreach (Match match in Property.Matches(picture)) {
                if (values.ContainsKey(match.Groups[1].Value)) throw new InvalidDataException("便签图片的尺寸设置重复。");
                values.Add(match.Groups[1].Value, match.Groups[2].Value);
            }
            string properties = string.Concat(values.Select(v => "\\" + v.Key + v.Value));
            ValidateProperties(properties); return properties;
        }
        private static void ValidateProperties(string properties)
        {
            if (properties == null || properties.Length > 256 || !Properties.IsMatch(properties)) throw new InvalidDataException("云端图片的显示参数无效。");
            var seen = new HashSet<string>();
            foreach (Match match in Property.Matches(properties)) {
                int n;
                if (!seen.Add(match.Groups[1].Value) || !int.TryParse(match.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) ||
                    n < -1000000 || n > 1000000 || (match.Groups[1].Value.EndsWith("goal", StringComparison.Ordinal) || match.Groups[1].Value.StartsWith("picscale", StringComparison.Ordinal)) && n <= 0)
                    throw new InvalidDataException("云端图片的显示参数无效。");
            }
        }
        private static byte[] PngBytes(string picture)
        {
            // Preserve an existing PNG stream byte-for-byte (including alpha and metadata).
            // WMF pictures use their embedded DIB pixels, never a screenshot-sized canvas.
            if (HasControl(picture, @"\pngblip")) {
                var data = ReadPicturePayload(picture);
                try { using (var stream = new MemoryStream(data)) using (var image = Image.FromStream(stream)) CheckImage(image); }
                catch (ArgumentException error) { throw new InvalidDataException("便签中的 PNG 图片无法读取。", error); }
                return data;
            }
            using (var image = NoteImages.Extract(picture)) using (var stream = new MemoryStream()) {
                if (image == null) throw new InvalidDataException("便签图片无法读取；本机原图仍保留。");
                CheckImage(image); image.Save(stream, ImageFormat.Png);
                if (stream.Length > MaxImage) throw new InvalidDataException("单张原图超过 10 MB，暂未同步；本机原图仍保留。");
                return stream.ToArray();
            }
        }
        private static byte[] ReadPicturePayload(string picture)
        {
            // RichEdit puts optional descriptions, positions and identifiers inside nested groups.
            // Only hexadecimal text in the outer pict group belongs to the image.
            using var payload = new MemoryStream(Math.Min(MaxImage, Math.Max(4096, picture.Length / 2)));
            int depth = 0, high = -1;
            for (int i = 0; i < picture.Length; i++)
            {
                char c = picture[i];
                if (c == '\\')
                {
                    if (++i >= picture.Length) break;
                    if (!char.IsLetter(picture[i])) continue;
                    while (i + 1 < picture.Length && char.IsLetter(picture[i + 1])) i++;
                    if (i + 1 < picture.Length && picture[i + 1] == '-') i++;
                    while (i + 1 < picture.Length && char.IsDigit(picture[i + 1])) i++;
                    continue;
                }
                if (c == '{') { depth++; continue; }
                if (c == '}') { depth--; continue; }
                if (depth != 1 || char.IsWhiteSpace(c)) continue;
                if (!Uri.IsHexDigit(c)) throw new InvalidDataException("便签中的 PNG 图片数据无效。");
                if (high < 0) high = Hex(c);
                else
                {
                    if (payload.Length >= MaxImage) throw new InvalidDataException("单张原图超过 10 MB，暂未同步；本机原图仍保留。");
                    payload.WriteByte((byte)((high << 4) | Hex(c)));
                    high = -1;
                }
            }
            if (depth != 0 || high >= 0 || payload.Length < 8) throw new InvalidDataException("便签中的 PNG 图片数据不完整。");
            return payload.ToArray();
        }
        private static int Hex(char c) => c <= '9' ? c - '0' : (c | 32) - 'a' + 10;
        private static void CheckImage(Image image)
        {
            if (image.Width < 1 || image.Height < 1 || (long)image.Width * image.Height > 40000000) throw new InvalidDataException("便签原图超过 4000 万像素；本机原图仍保留。");
        }
        private static bool IsPng(byte[] bytes)
        {
            if (bytes == null || bytes.Length < PngSignature.Length) return false;
            for (int i = 0; i < PngSignature.Length; i++)
                if (bytes[i] != PngSignature[i]) return false;
            return true;
        }

        private static (byte[] Bytes, int Width, int Height) NormalizeImportedImage(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0 || bytes.Length > MaxImage)
                throw new InvalidDataException("云端原图超过安全还原限制。");
            try
            {
                using (var stream = new MemoryStream(bytes))
                using (var image = Image.FromStream(stream))
                {
                    CheckImage(image);
                    if (IsPng(bytes)) return (bytes, image.Width, image.Height);
                    // Re-encode non-PNG cloud images (e.g. JPEG/GIF from web) so \pngblip always carries real PNG bytes.
                    using (var converted = new MemoryStream())
                    {
                        image.Save(converted, ImageFormat.Png);
                        if (converted.Length > MaxImage)
                            throw new InvalidDataException("云端图片转换为 PNG 后超过 10 MB；本机内容仍保留。");
                        return (converted.ToArray(), image.Width, image.Height);
                    }
                }
            }
            catch (ArgumentException error)
            {
                throw new InvalidDataException("云端图片格式暂不支持桌面显示（请更新云端服务或改用 PNG/JPEG）；本机内容仍保留。", error);
            }
        }

        private static string PictureRtf(string header, byte[] bytes)
        {
            var group = new StringBuilder(header.Length + bytes.Length * 2 + 2);
            group.Append(header).Append(' ');
            const string hex = "0123456789abcdef";
            foreach (byte b in bytes) group.Append(hex[b >> 4]).Append(hex[b & 15]);
            return group.Append('}').ToString();
        }

        internal static string LosslessPicture(Image image, string properties)
        {
            // GDI+ EMF -> WMF conversion quantizes raster colors on each round-trip.
            // A standard META_STRETCHDIB record embeds the original BMP/DIB pixels
            // directly, so loading/syncing a note never recompresses or resamples it.
            if (image.Width > short.MaxValue || image.Height > short.MaxValue) throw new InvalidDataException("图片单边超过 32767 像素，暂无法还原为桌面富文本；原图仍保留。");
            using (var bmp = new MemoryStream()) using (var wmf = new MemoryStream()) {
                image.Save(bmp, ImageFormat.Bmp);
                byte[] data = bmp.ToArray();
                if (data.Length < 54 || data[0] != 'B' || data[1] != 'M') throw new InvalidDataException("图片无损转换失败。");
                int dibLength = data.Length - 14, stretchWords = 14 + (dibLength + 1) / 2;
                using (var writer = new BinaryWriter(wmf, Encoding.UTF8, true)) {
                    writer.Write((ushort)1); writer.Write((ushort)9); writer.Write((ushort)0x300);
                    writer.Write(9 + 4 + 5 + 5 + stretchWords + 3); writer.Write((ushort)0);
                    writer.Write(stretchWords); writer.Write((ushort)0);
                    writer.Write(4); writer.Write((ushort)0x0103); writer.Write((ushort)8);
                    writer.Write(5); writer.Write((ushort)0x020b); writer.Write((short)0); writer.Write((short)0);
                    writer.Write(5); writer.Write((ushort)0x020c); writer.Write((short)image.Height); writer.Write((short)image.Width);
                    writer.Write(stretchWords); writer.Write((ushort)0x0f43); writer.Write(0x00cc0020); writer.Write((ushort)0);
                    writer.Write((short)image.Height); writer.Write((short)image.Width); writer.Write((short)0); writer.Write((short)0);
                    writer.Write((short)image.Height); writer.Write((short)image.Width); writer.Write((short)0); writer.Write((short)0);
                    writer.Write(data, 14, dibLength); if (dibLength % 2 != 0) writer.Write((byte)0);
                    writer.Write(3); writer.Write((ushort)0);
                }
                return PictureRtf(@"{\pict\wmetafile8\picw" + (int)Math.Round(image.Width * 2540d / 96d) +
                    @"\pich" + (int)Math.Round(image.Height * 2540d / 96d) + properties, wmf.ToArray());
            }
        }
        internal static async Task<JObject> Export(string path, CloudApi api, CloudSession session, CloudState state, Action persist, CancellationToken cancel, bool includeEmpty = false)
        {
            var source = await OnSta(() => {
                using (var editor = new RichTextBox()) {
                    var handle = editor.Handle;
                    if (new FileInfo(path).Length > MaxRestoredRtf) throw new InvalidDataException("便签超过安全读取限制。");
                    var bytes = File.ReadAllBytes(path);
                    try { using (var stream = new MemoryStream(bytes, false)) editor.LoadFile(stream, RichTextBoxStreamType.RichText); }
                    catch (Exception error) when (IsDocumentFormatError(error)) {
                        throw new InvalidDataException("本机便签格式无效，已保留原文件。", error);
                    }
                    string original = Encoding.GetEncoding(28591).GetString(bytes);
                    string rtf = NoteDocumentRtf.HasAuthoredLayout(original) || HasControl(original, @"\pngblip")
                        ? original : editor.Rtf;
                    Validate(rtf, MaxRestoredRtf);
                    if (HasControl(rtf, @"\kimimage")) throw new InvalidDataException("本机便签存在未还原的云端图片标记。");
                    return new Source { Rtf = rtf, Text = editor.Text.Replace("\r\n", "\n"), Pictures = PictureGroups(rtf), Metadata = Storage.Metadata(path) };
                }
            }, cancel);
            if (!includeEmpty && string.IsNullOrWhiteSpace(source.Text) && source.Pictures.Count == 0) return null;
            if (Encoding.UTF8.GetByteCount(source.Text) > 256 * 1024) throw new InvalidDataException("便签文字超过云端 256 KB 限制。");
            bool external = source.Pictures.Count > 0 && await api.SupportsInlineImages(cancel);
            string legacy = null;
            if (!external) {
                try { legacy = await Task.Run(() => Pack(source.Rtf), cancel); }
                catch (InvalidDataException) when (source.Pictures.Count > 0) { throw new InvalidDataException("云端服务尚未支持独立图片同步，此便签暂缓同步；本机原图仍保留，请更新云端服务后重试。"); }
            }
            var attachments = new List<string>(); var references = new JArray();
            var template = new StringBuilder(); int previous = 0;
            foreach (var picture in source.Pictures) {
                cancel.ThrowIfCancellationRequested();
                var data = await Task.Run(() => PngBytes(picture.Rtf), cancel);
                string hash = await Task.Run(() => CloudStore.Hash(data), cancel);
                string id;
                if (!state.Images.TryGetValue(hash, out id)) {
                    id = await api.Upload(data, session.Token, cancel);
                    state.Images[hash] = id; persist();
                }
                if (!attachments.Contains(id)) attachments.Add(id);
                if (external) {
                    string marker = Guid.NewGuid().ToString();
                    template.Append(source.Rtf, previous, picture.Start - previous).Append(@"{\*\kimimage ").Append(marker).Append('}');
                    previous = picture.Start + picture.Length;
                    references.Add(new JObject { ["marker"] = marker, ["attachmentId"] = id, ["properties"] = PictureProperties(picture.Rtf) });
                }
            }
            string packed = legacy;
            if (external) {
                template.Append(source.Rtf, previous, source.Rtf.Length - previous);
                packed = await Task.Run(() => Pack(template.ToString()), cancel);
            }
            string title = source.Text.Split('\n').FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))?.Trim() ?? "未命名便签";
            if (title.Length > 240) title = title.Substring(0, 240);
            var theme = NoteTheme.All.Find(t => t.Id == source.Metadata.ThemeId) ?? NoteTheme.All[0];
            var doc = new JObject { ["title"] = title, ["text"] = source.Text, ["themeId"] = theme.WireId,
                ["rtfGzip"] = packed, ["attachments"] = new JArray(attachments) };
            if (external) doc["rtfImages"] = references;
            if (theme.WireVariant != null && api.SupportsThemeVariant)
                doc["themeVariant"] = theme.WireVariant;
            string key = source.Metadata.UnknownThemeKey ?? theme.SyncKey;
            if (api.SupportsThemeKeys && !string.IsNullOrEmpty(key)) doc["themeKey"] = key;
            return doc;
        }
        internal static async Task<string> Import(JObject doc, CloudApi api, string token, CancellationToken cancel)
        {
            if (doc == null) throw new InvalidDataException("云端便签缺少内容；本机内容仍保留。");
            try { return await ImportCore(doc, api, token, cancel); }
            catch (Exception error) when (IsDocumentFormatError(error)) { throw InvalidDocument(error); }
        }

        private static async Task<string> ImportCore(JObject doc, CloudApi api, string token, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            string rich = null;
            if (!string.IsNullOrEmpty(doc.Value<string>("rtfGzip"))) rich = await Task.Run(() => Unpack(doc.Value<string>("rtfGzip")), cancel);
            else if (!string.IsNullOrEmpty(doc.Value<string>("rtf"))) { rich = doc.Value<string>("rtf"); Validate(rich); }
            var refs = doc["rtfImages"] as JArray;
            if (doc["rtfImages"] != null && refs == null) throw new InvalidDataException("云端图片引用格式无效。");
            if (refs != null && refs.Count > 0) {
                if (rich == null || refs.Count > 32) throw new InvalidDataException("云端图片模板无效。");
                ValidateTemplate(rich);
                var matches = new List<Match>();
                for (Match match = Marker.Match(rich); match.Success; match = match.NextMatch()) {
                    if (matches.Count == 32) throw new InvalidDataException("云端图片标记过多。");
                    matches.Add(match);
                }
                var seen = new HashSet<string>(); var images = new Dictionary<string, byte[]>();
                var attachments = new HashSet<string>(doc["attachments"]?.Values<string>() ?? Enumerable.Empty<string>());
                var properties = new Dictionary<string, string>();
                foreach (var item in refs) {
                    var obj = item as JObject; Guid value;
                    string marker = obj?.Value<string>("marker"), id = obj?.Value<string>("attachmentId"), props = obj?.Value<string>("properties");
                    if (!Guid.TryParseExact(marker, "D", out value) || marker != value.ToString() || !Guid.TryParseExact(id, "D", out value) || !seen.Add(marker) || !attachments.Contains(id) || matches.Count(m => m.Groups[1].Value == marker) != 1)
                        throw new InvalidDataException("云端图片引用无效或不完整。");
                    ValidateProperties(props); properties[marker] = props;
                }
                if (matches.Count != refs.Count || HasControl(Marker.Replace(rich, ""), @"\kimimage") || Pictures(rich).Any()) throw new InvalidDataException("云端图片模板含重复、缺失或混合的图片。");
                long downloadBudget = 0, pixelBudget = Encoding.UTF8.GetByteCount(rich);
                var pixels = new Dictionary<string, long>();
                foreach (var item in refs) {
                    cancel.ThrowIfCancellationRequested(); string id = item.Value<string>("attachmentId");
                    if (!images.ContainsKey(id)) {
                        var bytes = await api.Download(id, token, cancel);
                        var normalized = await Task.Run(() => NormalizeImportedImage(bytes), cancel);
                        downloadBudget += normalized.Bytes.Length;
                        if (normalized.Bytes.Length > MaxImage || downloadBudget > MaxRestoredRtf) throw new InvalidDataException("云端原图超过安全还原限制。");
                        pixels[id] = (long)normalized.Width * normalized.Height;
                        images[id] = normalized.Bytes;
                    }
                    pixelBudget += pixels[id] * 8 + 65536;
                    if (pixelBudget > MaxRestoredRtf) throw new InvalidDataException("还原后的便签富文本超过 128 MB；云端和本机原图仍保留。");
                }
                string template = rich;
                return await Task.Run(() => {
                    var groups = new Dictionary<string, string>(); long budget = Encoding.UTF8.GetByteCount(template);
                    foreach (var item in refs) {
                        cancel.ThrowIfCancellationRequested(); string marker = item.Value<string>("marker"), id = item.Value<string>("attachmentId");
                        // The unique image was decoded and checked above. Budget each occurrence.
                        if (pixels[id] * 8 + budget > MaxRestoredRtf) throw new InvalidDataException("还原后的便签富文本超过 128 MB；云端和本机原图仍保留。");
                        string group = PictureRtf(@"{\pict" + properties[marker] + @"\pngblip", images[id]);
                        budget += group.Length;
                        if (budget > MaxRestoredRtf) throw new InvalidDataException("还原后的便签富文本超过 128 MB。");
                        groups[marker] = group;
                    }
                    images.Clear();
                    string restored = Marker.Replace(template, m => groups[m.Groups[1].Value]);
                    groups.Clear();
                    Validate(restored, MaxRestoredRtf); return restored;
                }, cancel);
            }
            if (rich != null) {
                if (HasControl(rich, @"\kimimage")) throw new InvalidDataException("云端图片引用缺失；暂缓接收此便签。");
                return rich;
            }
            // Text-only web notes and old attachment-only notes remain readable.
            var legacyImages = new List<(byte[] Bytes, int Width, int Height)>(); long legacyBytes = 0;
            foreach (var id in doc["attachments"]?.Values<string>() ?? Enumerable.Empty<string>()) {
                if (legacyImages.Count >= 32) throw new InvalidDataException("云端图片过多。");
                var bytes = await api.Download(id, token, cancel);
                var normalized = await Task.Run(() => NormalizeImportedImage(bytes), cancel);
                legacyBytes += normalized.Bytes.Length;
                if (normalized.Bytes.Length > MaxImage || legacyBytes > MaxRestoredRtf) throw new InvalidDataException("云端原图超过安全还原限制。");
                legacyImages.Add(normalized);
            }
            return await OnSta(() => {
                using var bodyFont = new Font(NoteFormatting.BodyLatinFontName, NoteDocumentRtf.DefaultHalfPoints / 2f);
                using (var editor = new RichTextBox()) {
                    // Plain web text should inherit the desktop preference after the RTF conversion.
                    editor.Font = bodyFont;
                    var handle = editor.Handle;
                    editor.Text = (doc.Value<string>("title") ?? "未命名便签") + "\n\n" + (doc.Value<string>("text") ?? "");
                    long budget = Encoding.UTF8.GetByteCount(editor.Rtf);
                    var pictures = new StringBuilder();
                    foreach (var image in legacyImages) {
                        cancel.ThrowIfCancellationRequested();
                        budget += (long)image.Width * image.Height * 8 + 65536;
                        if (budget > MaxRestoredRtf) throw new InvalidDataException("还原后的便签富文本超过 128 MB。");
                        double scale = Math.Min(1d, Math.Max(96, editor.ClientSize.Width - 24) / (double)image.Width);
                        string props = @"\picwgoal" + Math.Max(1, (int)Math.Round(image.Width * scale * 1440d / 96d)) + @"\pichgoal" + Math.Max(1, (int)Math.Round(image.Height * scale * 1440d / 96d));
                        pictures.Append(PictureRtf(@"{\pict" + props + @"\pngblip", image.Bytes)).Append(@"\par ");
                    }
                    string rtf = editor.Rtf;
                    if (pictures.Length > 0) rtf = rtf.Insert(rtf.LastIndexOf('}'), pictures.ToString());
                    Validate(rtf, MaxRestoredRtf); return rtf;
                }
            }, cancel);
        }
    }
}

