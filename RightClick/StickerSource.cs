using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace StickerSearch;

internal static class StickerSource
{
    private static readonly HttpClient Cdn = new(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(5), MaxResponseContentBufferSize = 5 * 1024 * 1024 };
    internal static readonly string Cache = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StickerSearch", "RightClick");
    internal static readonly string Profiles = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Tencent\xwechat\radium\web\profiles");

    // Chromium blockfile，EntryStore 256 字节。只选择微信表情下载路径，不保存请求参数。
    internal record Entry(string Folder, uint Address, int Size, string Resource, int Slot, uint Ranking)
    {
        // Chromium 行内 URL 可跨连续的 256 字节块。只读所选原图的下载地址。
        internal string? OriginalUrl()
        {
            using var index = Open(Path.Combine(Folder, "data_1"));
            index.Position = 8192L + Slot * 256L;
            Span<byte> header = stackalloc byte[96];
            index.ReadExactly(header);
            int length = BitConverter.ToInt32(header[32..]);
            if (length is < 1 or > 927 || BitConverter.ToInt32(header[36..]) != 0 ||
                BitConverter.ToInt32(header[20..]) != 0) return null;
            byte[] key = new byte[length];
            index.ReadExactly(key);
            string text = System.Text.Encoding.ASCII.GetString(key);
            int start = text.IndexOf("http", StringComparison.Ordinal);
            if (start < 0 || StickerIdentity.FromUrl(text) != Resource) return null;
            return text[start..];
        }

        internal string FileName => (Address >> 28) == 8 ? $"f_{Address & 0x0fffffff:x6}" : $"data_{(Address >> 16) & 255}";
        internal long Offset => 8192L + ((Address >> 28) switch { 10 => 256, 11 => 1024, 12 => 4096, _ => 0 }) * (Address & 65535);
        public byte[] Read()
        {
            using var f = Open(Path.Combine(Folder, FileName));
            if ((Address >> 28) != 8) f.Position = Offset;
            var bytes = new byte[Size];
            f.ReadExactly(bytes);
            return bytes;
        }
    }

    private static FileStream Open(string file) => new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private static bool IsSticker(byte[] entry)
    {
        var key = entry.AsSpan(96, 90);
        return key.IndexOf("://wxapp.tc.qq.com/262/20304/stodownload?"u8) >= 0 ||
               key.IndexOf("://wxapp.tc.qq.com/270/20304/stodownload?"u8) >= 0 ||
               key.IndexOf("://wxapp.tc.qq.com/275/20304/stodownload?"u8) >= 0 ||
               key.IndexOf("://mmbiz.qpic.cn/mmemoticon/"u8) >= 0;
    }

    internal static IEnumerable<Entry> Candidates(string profiles, string? resource = null, bool urlOnly = false)
    {
        if (!Directory.Exists(profiles)) yield break;
        foreach (var profile in Directory.EnumerateDirectories(profiles, "multitab_*"))
        {
            var dir = Path.Combine(profile, "Cache", "Cache_Data");
            var path = Path.Combine(dir, "data_1");
            if (!File.Exists(path)) continue;
            using var index = Open(path);
            var block = new byte[256];
            index.Position = 8192;
            while (index.Position + 256 <= index.Length)
            {
                index.ReadExactly(block);
                if (BitConverter.ToInt32(block, 20) != 0 ||
                    !IsSticker(block)) continue;
                var id = StickerIdentity.FromUrl(System.Text.Encoding.ASCII.GetString(block, 96, 160));
                if (id == null || (resource != null && id != resource)) continue;
                int size = BitConverter.ToInt32(block, 44);
                uint address = BitConverter.ToUInt32(block, 60);
                if (!urlOnly && (size is < 200 or > 12000000 || (address >> 28) is not (8 or 10 or 11 or 12))) continue;
                yield return new(dir, address, size, id, (int)((index.Position - 8192) / 256 - 1), BitConverter.ToUInt32(block, 8));
            }
        }
    }

    internal static string? ByResource(string resource, string? profiles = null, string? output = null)
    {
        foreach (var file in Candidates(profiles ?? Profiles, resource))
        {
            try
            {
                var bytes = file.Read();
                // MD5 只是资源标识。读取后复核内容，避免缓存区块刚好已被替换。
                if (Extension(bytes) is { } ext && (resource.StartsWith("qpic:", StringComparison.Ordinal) ||
                    Convert.ToHexString(MD5.HashData(bytes)) == resource))
                    return Save(output ?? Cache, bytes, ext);
            }
            catch (IOException) { /* 正在更新缓存 */ }
        }
        return null;
    }

    internal static Uri? ThumbnailUrl(string? id) =>
        id != null && Regex.IsMatch(id, @"\Aqpic:[a-zA-Z0-9_+-]{1,200}\z") ?
            new Uri("https://mmbiz.qpic.cn/mmemoticon/" + id[5..] + "/0") : null;

    internal static string? FromCdn(string id, OriginalImages? page, string? output, Action<string>? report,
        Action<string>? failure = null)
    {
        if (!StickerCdn.Enabled || id.Length != 32 || !id.All(char.IsAsciiHexDigit)) return null;
        var selected = new StickerCdn();
        WxEmoticon.Local.AddUrls(id, selected);
        if (page != null) selected.Merge(page.Direct, id);
        foreach (var entry in Candidates(Profiles, id, urlOnly: true).Take(3))
        {
            try
            {
                if (entry.OriginalUrl() is string url) selected.Add(id, url);
            }
            catch (IOException) { /* 索引可能已刷新 */ }
        }
        return StickerCdn.Download(id, selected, output, report, failure: failure);
    }

    internal static (string Path, bool Thumbnail)? Resolve(StickerRef image, string? profiles = null, string? output = null,
        Action<string>? report = null, OriginalImages? sources = null, bool originalOnly = false, Action<string>? failure = null)
    {
        if (image.Original is { Length: 32 } originalId && originalId.All(char.IsAsciiHexDigit))
        {
            if (image.Thumb?.Length == 32)
                report?.Invoke($"原图 {originalId[..8]}，搜索页 thumb 的资源摘要与原图{(image.Thumb == originalId ? "一致" : "不同")}");
            var saved = Path.Combine(output ?? Cache, originalId + ".gif");
            if (File.Exists(saved))
            {
                var bytes = File.ReadAllBytes(saved);
                if (bytes.AsSpan().StartsWith("GIF8"u8) && Convert.ToHexString(MD5.HashData(bytes)) == originalId)
                {
                    report?.Invoke("已复核本机保存的 GIF 原图");
                    return (saved, false);
                }
            }
        }
        if (image.Original is string requested &&
            StickerFiles.FromFolder(requested, output, report) is string exported) return (exported, false);
        if (profiles == null && image.Original is string target &&
            WxEmoticon.Local.Find(target, output, report) is string favorite) return (favorite, false);
        if (image.Original is string id && sources != null)
        {
            report?.Invoke($"原图 {id[..Math.Min(8,id.Length)]}，回调 " + sources.Kinds.GetValueOrDefault(id, "未命中"));
            if (sources.Sources.TryGetValue(id, out var origin)) report?.Invoke(origin.Summary);
            if (sources.Verified.TryGetValue(id, out var gif)) return (Save(output ?? Cache, gif, ".gif"),false);
        }
        string? original = image.Original == null ? null : ByResource(image.Original, profiles, output);
        if (original == null && image.Original != null && profiles == null)
            original = OriginalImages.FromNativeCache(image.Original, image.CacheId, report,
                sources?.Sources.GetValueOrDefault(image.Original)?.EncryptedId, failure);
        if (original == null && image.Original != null && profiles == null)
            original = FromCdn(image.Original, sources, output, report, failure);
        if (originalOnly) return original == null ? null : (original, false);
        if (original != null && (image.DynamicThumb == null || FrameCount(original) > 1)) return (original, false);

        string? preview = null;
        if (image.DynamicThumb != null && image.DynamicThumb != image.Original)
        {
            try
            {
                preview = Display(image.DynamicThumb, profiles, output, report);
                if (preview != null && FrameCount(preview) > 1) return (preview, true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or FileFormatException or NotSupportedException)
            {
                preview = null;
                report?.Invoke("动态候选不可用，继续查找静态图");
            }
        }
        if (original != null) return (original, false);
        if (image.Thumb != null && image.Thumb != image.Original && image.Thumb != image.DynamicThumb &&
            Display(image.Thumb, profiles, output, report) is string thumb) return (thumb, true);
        return preview == null ? null : (preview, true);
    }

    private static string? Display(string resource, string? profiles, string? output, Action<string>? report)
    {
        if (ByResource(resource, profiles, output) is string local) return local;
        if (ThumbnailUrl(resource) is not { } uri) return null;
        report?.Invoke("本机缺图，正在从微信图床获取展示图");
        try
        {
            var bytes = Cdn.GetByteArrayAsync(uri).GetAwaiter().GetResult();
            if (bytes.Length < 16 || Extension(bytes) is not { } ext) return null;
            return Save(output ?? Cache, bytes, ext);
        }
        catch (HttpRequestException) { throw new InvalidOperationException("微信图床未返回可用图片"); }
        catch (OperationCanceledException) { throw new InvalidOperationException("微信展示图下载超时"); }
    }

    internal static string? Extension(byte[] bytes) =>
        bytes.AsSpan().StartsWith("GIF8"u8) ? ".gif" :
        bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71 }) ? ".png" :
        bytes is [255, 216, ..] ? ".jpg" :
        bytes.Length >= 16 && bytes.AsSpan().StartsWith("RIFF"u8) && bytes.AsSpan(8).StartsWith("WEBP"u8) ? ".webp" :
        bytes.Length >= 16 && bytes.AsSpan().StartsWith("wxgf"u8) ? ".wxgf" : null;

    internal static string Save(string folder, byte[] bytes, string ext)
    {
        Directory.CreateDirectory(folder);
        var name = ext == ".gif" ? Convert.ToHexString(MD5.HashData(bytes)) : Convert.ToHexString(SHA256.HashData(bytes))[..24];
        var path = Path.Combine(folder, name + ext);
        if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
            File.WriteAllBytes(path, bytes);
        return path;
    }

    internal static int FrameCount(string path)
    {
        if (!path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase)) return 1;
        using var stream = File.OpenRead(path);
        return new GifBitmapDecoder(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames.Count;
    }

    internal static string Describe(string path)
    {
        var ext = Path.GetExtension(path)[1..].ToUpperInvariant();
        if (ext is "WXGF" or "WEBP") return ext + " 原文件";
        if (ext != "GIF") return ext;
        int count = FrameCount(path);
        return count > 1 ? $"GIF 动图（{count} 帧）" : "静态 GIF（1 帧）";
    }
}
