using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;

namespace KimNotes.utils
{
    internal static class RtfPicture
    {
        internal static string Encode(Image image, string properties)
        {
            // GDI+ EMF -> WMF conversion quantizes raster colors on each round-trip.
            // A standard META_STRETCHDIB record embeds the original BMP/DIB pixels
            // directly, so loading a note never recompresses or resamples it.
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
                byte[] bytes = wmf.ToArray(); const string digits = "0123456789abcdef";
                var hex = new char[bytes.Length * 2];
                for (int i = 0; i < bytes.Length; i++) { hex[i * 2] = digits[bytes[i] >> 4]; hex[i * 2 + 1] = digits[bytes[i] & 15]; }
                return @"{\pict\wmetafile8\picw" + (int)Math.Round(image.Width * 2540d / 96d) + @"\pich" + (int)Math.Round(image.Height * 2540d / 96d) + properties + " " + new string(hex) + "}";
            }
        }
    }
}
