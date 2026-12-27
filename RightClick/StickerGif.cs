using System.Security.Cryptography;

namespace StickerSearch;

// 仅接受与右键表情原图摘要相同的 GIF。按子块长度读取，图像数据也可能出现 0x3b。
internal sealed class StickerGif(string id)
{
    internal byte[]? Bytes { get; private set; }
    internal int Complete { get; private set; }
    internal int Partial { get; private set; }

    internal void Match(ReadOnlySpan<byte> data) => Read(data, null);

    internal static void Collect(ReadOnlySpan<byte> data, OriginalImages images) =>
        new StickerGif("").Read(data, images);

    private void Read(ReadOnlySpan<byte> data, OriginalImages? images)
    {
        if (Bytes != null) return;
        int at;
        while ((at = data.IndexOf("GIF8"u8)) >= 0)
        {
            var image = data[at..];
            data = image[4..];
            if (!image.StartsWith("GIF89a"u8) && !image.StartsWith("GIF87a"u8)) continue;
            int size = Size(image);
            if (size == 0) { Partial++; continue; }
            Complete++;
            data = image[size..];
            var digest = Convert.ToHexString(MD5.HashData(image[..size]));
            if (images != null)
            {
                images.Add(digest, image[..size]);
                continue;
            }
            if (digest != id) continue;
            Bytes = image[..size].ToArray();
            return;
        }
    }

    private static int Palette(byte flags) => (flags & 128) == 0 ? 0 : 6 << (flags & 7);

    private static int Size(ReadOnlySpan<byte> data)
    {
        if (data.Length < 14) return 0;
        int p = 13 + Palette(data[10]);
        bool frame = false;
        while (p < data.Length)
        {
            switch (data[p++])
            {
                case 0x3b: return frame ? p : 0;
                case 0x21: p++; break;
                case 0x2c:
                    if (p + 9 >= data.Length) return 0;
                    p += 10 + Palette(data[p+8]);
                    frame = true;
                    break;
                default: return 0;
            }
            while (p < data.Length && data[p] != 0) p += 1 + data[p];
            p++;
        }
        return 0;
    }
}
