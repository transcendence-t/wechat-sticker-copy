using System.IO;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace StickerSearch;

// 图片回调与结构化表情元数据分开处理，回调路径不作下载地址。
internal sealed class OriginalImages
{
    internal record Source(string Summary, string? EncryptedId);
    internal readonly Dictionary<string, Source> Sources = new();
    internal readonly StickerCdn Direct = new();
    internal readonly Dictionary<string, string> Kinds = new();
    internal readonly Dictionary<string, byte[]> Verified = new();
    private int total;

    // 只保留来源分类。完整地址、路径中的标识和查询参数均不写入日志。
    internal static string Origin(string value)
    {
        if (string.IsNullOrEmpty(value)) return "空";
        if (!Uri.TryCreate(value.Replace("\\/","/"), UriKind.Absolute, out var uri)) return "未知";
        if (uri.Scheme == "weixin") return "微信内部资源";
        if (uri.Scheme is not ("http" or "https")) return "非网页资源";
        string host = uri.Host;
        if (!host.EndsWith(".qq.com",StringComparison.Ordinal) &&
            !host.EndsWith(".qpic.cn",StringComparison.Ordinal) &&
            !host.EndsWith(".weixin.com",StringComparison.Ordinal)) return "其他网络地址";
        if (host == "wxapp.tc.qq.com" && System.Text.RegularExpressions.Regex.IsMatch(uri.AbsolutePath,
                @"^/[0-9]{3}/20304/stodownload$")) return host + uri.AbsolutePath;
        return host + (uri.AbsolutePath.EndsWith("/stodownload",StringComparison.Ordinal) ? "/…/stodownload" :
            uri.AbsolutePath.StartsWith("/mmemoticon/",StringComparison.Ordinal) ? "/mmemoticon/…" : "");
    }

    internal void NoteSource(string id, string direct, string encrypted, string thumb)
    {
        string? digest = StickerIdentity.FromUrl(encrypted.Replace("\\/","/"));
        // /275 也能提供原图。仅在资源摘要对应目标时把 thumb 加入原图候选。
        Direct.AddMatchingUrl(id, thumb);
        Direct.Add(id, direct);
        Direct.Add(id, encrypted);
        Sources[id] = new($"直链 {Origin(direct)}，加密资源 {Origin(encrypted)}，展示图 {Origin(thumb)}", digest);
    }

    internal void Add(string digest, ReadOnlySpan<byte> gif)
    {
        if (Verified.ContainsKey(digest) || total + gif.Length > 32 * 1024 * 1024) return;
        Verified.Add(digest, gif.ToArray());
        total += gif.Length;
    }

    internal void Merge(OriginalImages source)
    {
        Direct.Merge(source.Direct);
        foreach (var row in source.Sources) Sources[row.Key] = row.Value;
        foreach (var row in source.Kinds) Kinds[row.Key] = row.Value;
        foreach (var row in source.Verified)
            if (total + row.Value.Length <= 32 * 1024 * 1024 && Verified.TryAdd(row.Key, row.Value))
                total += row.Value.Length;
    }
    private static readonly byte[] WideGif = Encoding.Unicode.GetBytes(";base64,R0lGOD");
    private static readonly byte[] Wide = Encoding.Unicode.GetBytes("\"src\"");
    private static readonly byte[] WideEscaped = Encoding.Unicode.GetBytes("\\\"src\\\"");

    internal void Read(ReadOnlySpan<byte> block)
    {
        ReadRows(block, "\"src\""u8, false);
        ReadRows(block, "\\\"src\\\""u8, false);
        ReadRows(block, Wide, true);
        ReadRows(block, WideEscaped, true);
        ReadEmbedded(block, ";base64,R0lGOD"u8, false);
        ReadEmbedded(block, WideGif, true);
        if (block.IndexOf("GIF8"u8) >= 0) StickerGif.Collect(block, this);
    }

    private void ReadRows(ReadOnlySpan<byte> block, ReadOnlySpan<byte> tag, bool wide)
    {
        int at;
        while ((at = block.IndexOf(tag)) >= 0)
        {
            int unit = wide ? 2 : 1;
            int before = Math.Min(at / unit, 80) * unit;
            var part = block[(at-before)..];
            block = block[(at+tag.Length)..];
            var encoding = wide ? Encoding.Unicode : Encoding.ASCII;
            var header = encoding.GetString(part[..Math.Min(part.Length, before + 96 * unit)]).Replace("\\\"", "\"");
            int start = header.LastIndexOf("\"id\":\"",StringComparison.Ordinal);
            if (start < 0 || header.Length < start + 47) continue;
            var id = header.Substring(start+6,32).ToUpperInvariant();
            if (!id.All(char.IsAsciiHexDigit) || !header.AsSpan(start+38).StartsWith("\",\"src\":\"")) continue;
            string src = header[(start+47)..];
            Kinds[id] = src.StartsWith("data:image/") ? "内嵌图片" : src.StartsWith("weixin:") ? "微信资源" :
                src.StartsWith("http") ? "网络图片" : src.StartsWith("file:") ? "文件" : "其他";
        }
    }

    // 部分回调只留下单独的 data URL，使用 GIF 原字节的摘要关联，不依赖 MIME 或顺序。
    private void ReadEmbedded(ReadOnlySpan<byte> data, ReadOnlySpan<byte> tag, bool wide)
    {
        int at;
        int unit = wide ? 2 : 1;
        while ((at = data.IndexOf(tag)) >= 0)
        {
            var header = data.Slice(at - Math.Min(at / unit,32)*unit,Math.Min(at / unit,32)*unit);
            data = data[(at + 8*unit)..];
            if (!(wide ? Encoding.Unicode : Encoding.ASCII).GetString(header).Contains("data:image")) continue;
            int len = 0;
            bool escaped = false;
            while (len < data.Length)
            {
                byte ch = data[len];
                if (ch == '\\') escaped = true;
                else if (!(char.IsAsciiLetterOrDigit((char)ch) || ch == '+' || ch == '/' || ch == '=')) break;
                len += unit;
            }
            if (len < 20*unit || len > data.Length) continue;
            ReadOnlySpan<byte> b64 = data[..len];
            if (wide || escaped)
            {
                var text = (wide ? Encoding.Unicode : Encoding.ASCII).GetString(b64);
                b64 = Encoding.ASCII.GetBytes(text.TrimEnd('\\').Replace("\\/","/"));
            }
            if (b64.Length % 4 != 0) continue;
            var bytes = new byte[b64.Length/4*3];
            if (Base64.DecodeFromUtf8(b64, bytes, out _, out int n) != System.Buffers.OperationStatus.Done ||
                n < 14 || bytes[n-1] != 0x3b || !bytes.AsSpan().StartsWith("GIF8"u8)) continue;
            string id = Convert.ToHexString(MD5.HashData(bytes.AsSpan(0,n)));
            Add(id, bytes.AsSpan(0,n));
        }
    }

    internal static string? AccountRoot()
    {
        var config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Tencent\xwechat\config\51a1fffea11325a1e4104c6b3de47af7.ini");
        if (!File.Exists(config)) return null;
        string root = Path.Combine(File.ReadAllText(config).Trim(),"xwechat_files");
        if (!Path.IsPathFullyQualified(root) || root.StartsWith(@"\\") || !Directory.Exists(root)) return null;
        return root;
    }

    internal static string? FromNativeCache(string id, string? cacheId, Action<string>? report, string? encryptedId = null,
        Action<string>? failure = null)
    {
        if (id.Length != 32 || !id.All(char.IsAsciiHexDigit) || AccountRoot() is not string root) return null;
        return Lookup(root, id, cacheId, report, encryptedId: encryptedId, failure: failure);
    }

    private static IEnumerable<(string Path, string Source)> Files(string account, string key)
    {
        string name = Path.Combine(key[..2], key);
        yield return (Path.Combine(account, @"temp\SearchEmoticon", name), "SearchEmoticon");
        yield return (Path.Combine(account, @"business\emoticon\Persist", name), "Persist");
        var cache = Path.Combine(account, "cache");
        if (!Directory.Exists(cache)) yield break;
        foreach (var month in Directory.EnumerateDirectories(cache, "????-??").OrderDescending())
            yield return (Path.Combine(month, "Emoticon", name), "月度 Emoticon");
    }

    internal static string? Lookup(string root, string id, string? cacheId, Action<string>? report, string? output = null,
        string? encryptedId = null, Action<string>? failure = null)
    {
        var ids = new HashSet<string> { id };
        if (cacheId is { Length: 32 } && cacheId.All(char.IsAsciiHexDigit)) ids.Add(cacheId);
        var tried = new HashSet<string>();
        string? reason = null;
        void Failed(string message) { reason = message; report?.Invoke(message); }
        foreach (string account in Directory.EnumerateDirectories(root))
        foreach (string key in ids)
        {
            foreach (var (file, source) in Files(account, key))
            {
                if (!File.Exists(file) || new FileInfo(file).Length is < 16 or > 12000000) continue;
                var bytes = File.ReadAllBytes(file);
                var actual = Convert.ToHexString(MD5.HashData(bytes));
                if (actual == id)
                {
                    if (StickerFiles.SaveOriginal(bytes, id, output, Failed) is string original) return original;
                    continue;
                }
                if (source != "SearchEmoticon" && key == id)
                {
                    if (!tried.Add(actual)) continue;
                    report?.Invoke($"检查 {source} 缓存，{bytes.Length} 字节");
                    if (StickerFiles.DecryptPersist(bytes, id, Failed) is byte[] plain)
                    {
                        if (StickerFiles.SaveOriginal(plain, id, output, Failed) is string saved)
                        {
                            report?.Invoke($"{source} 解密成功，原图摘要一致");
                            return saved;
                        }
                        continue;
                    }
                }
                string note = actual == encryptedId ? "文件摘要与加密资源标识一致" :
                    encryptedId is {Length:32} ? "文件摘要与加密资源标识不同" : "未识别加密资源标识";
                report?.Invoke($"表情缓存 {bytes.Length} 字节，{note}，未取得校验通过的原图");
            }
        }
        if (reason != null) failure?.Invoke(reason);
        return null;
    }
}
