using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media.Imaging;
using StickerSearch;

static class OutputProbe
{
    internal static bool VerifyPersist(string path, string reference)
    {
        var id = Path.GetFileName(path).ToUpperInvariant();
        if (id.Length != 32 || !id.All(char.IsAsciiHexDigit)) return false;
        var data = File.ReadAllBytes(path);
        Console.WriteLine($"{id[..8]} | {data.Length} 字节");
        try
        {
            try { StickerFiles.SetKey(Environment.GetEnvironmentVariable("WXEXPORT_EMOTICON_KEY") ?? ""); }
            catch (ArgumentException e) { Console.WriteLine(e.Message); return false; }
            var plain = StickerFiles.DecryptPersist(data, id, Console.WriteLine);
            if (plain == null) return false;
            if (reference != null && !plain.AsSpan().SequenceEqual(File.ReadAllBytes(reference)))
            {
                Console.WriteLine("与指定原文件不一致");
                return false;
            }
            return Verify(plain, id, "缓存解密");
        }
        finally { StickerFiles.SetKey(""); }
    }

    internal static bool Verify(byte[] bytes, string expected, string source)
    {
        var hash = Convert.ToHexString(MD5.HashData(bytes));
        var ext = bytes.Length >= 12 ? StickerSource.Extension(bytes) : null;
        var match = hash.Equals(expected, StringComparison.OrdinalIgnoreCase);
        Console.WriteLine($"{source} | {bytes.Length} 字节 | {ext ?? "未识别"} | MD5 {hash} | {(match ? "一致" : "不一致")}");
        if (!match || ext == null) return false;
        if (ext is ".wxgf" or ".webp") return true;
        using var stream = new MemoryStream(bytes);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        Console.WriteLine($"{decoder.Frames.Count} 帧");
        return true;
    }

    internal static bool VerifyClipboard(IDataObject data, string expected)
    {
        if (data == null) return false;
        foreach (var format in new[] { "image/gif", "GIF", "image/png", "PNG", "image/jpeg", "JFIF" })
        {
            if (!data.GetDataPresent(format, false)) continue;
            var bytes = data.GetData(format, false) switch
            {
                MemoryStream stream => stream.ToArray(),
                byte[] raw => raw,
                _ => null
            };
            if (bytes != null && Verify(bytes, expected, format)) return true;
        }
        Console.WriteLine(data.GetDataPresent(DataFormats.FileDrop, false)
            ? "检测到文件列表，请用 --verify-output 单独核对所选文件。"
            : "没有匹配的原始图片数据。");
        return false;
    }
}
