using Microsoft.Data.Sqlite;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;

namespace StickerSearch;

// 只在用户选择表情后按 MD5 取图。列表、完整 URL 和单图参数均不写入日志。
internal sealed class StickerCdn
{
    private sealed class Image
    {
        internal readonly List<Uri> Urls = new();
        internal readonly List<byte[]> Keys = new();
        internal void AddKey(byte[] key)
        {
            if (Keys.Count < 4 && !Keys.Any(k => k.AsSpan().SequenceEqual(key))) Keys.Add(key);
        }
        internal void AddUrl(Uri uri)
        {
            if (Urls.Count < 8 && !Urls.Contains(uri)) Urls.Add(uri);
        }
    }

    private readonly Dictionary<string, Image> images = new(StringComparer.OrdinalIgnoreCase);
    internal int Count => images.Count;
    internal int KeyCount => images.Values.Count(row => row.Keys.Count != 0);
    internal static volatile StickerCdn Imported = new();
    internal static volatile bool Enabled = true;
    private static readonly HttpClient Client = new(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false })
        { MaxResponseContentBufferSize = 12_000_000 };

    internal static Uri? ParseUrl(string text)
    {
        if (text.Length is 0 or > 4096) return null;
        if (!Uri.TryCreate(text.Trim().Replace("\\/", "/").Replace("&amp;", "&"), UriKind.Absolute, out var u)
            || u.Scheme is not ("http" or "https") || !u.IsDefaultPort || u.UserInfo != "" || u.Fragment != "") return null;
        bool allowed = u.Host switch
        {
            "wxapp.tc.qq.com" or "vweixinf.tc.qq.com" =>
                Regex.IsMatch(u.AbsolutePath, @"^/\d+/\d+/stodownload(?:\.(gif|jpg|png|webp))?$"),
            "mmbiz.qpic.cn" => Regex.IsMatch(u.AbsolutePath, @"^/mmemoticon/[A-Za-z0-9_+%-]+/0$"),
            _ => false
        };
        if (!allowed) return null;
        return u.Scheme == "https" ? u : new UriBuilder(u) { Scheme = "https", Port = -1 }.Uri;
    }

    private static string UrlId(Uri url) =>
        Regex.Match(url.Query, @"[?&]m=([a-fA-F0-9]{32})(?:&|$)").Groups[1].Value;

    internal void AddMatchingUrl(string id, string url)
    {
        if (ParseUrl(url) is Uri uri && UrlId(uri).Equals(id, StringComparison.OrdinalIgnoreCase))
            Add(id, url);
    }

    internal void Add(string? id, string url, string? assetKey = null)
    {
        var uri = ParseUrl(url);
        if (id == null && uri != null) id = UrlId(uri);
        if (id is not {Length:32} || !id.All(char.IsAsciiHexDigit)) return;
        byte[]? key = assetKey is { Length: 32 } && assetKey.All(char.IsAsciiHexDigit)
            ? Convert.FromHexString(assetKey) : null;
        if (uri == null && key == null) return;
        if (!images.TryGetValue(id, out var row)) images[id] = row = new();
        if (uri != null) row.AddUrl(uri);
        if (key != null) row.AddKey(key);
    }

    internal void Merge(StickerCdn other, string? only = null)
    {
        foreach (var (id, source) in other.images)
        {
            if (only != null && !id.Equals(only, StringComparison.OrdinalIgnoreCase)) continue;
            if (!images.TryGetValue(id, out var row)) images[id] = row = new();
            foreach (var url in source.Urls) row.AddUrl(url);
            foreach (var key in source.Keys) row.AddKey(key);
        }
    }

    // 仅处理用户选择的消息 XML 中的表情元素，忽略发件人和消息正文。
    private void ReadXml(string file)
    {
        using var input = File.OpenRead(file);
        using var xml = XmlReader.Create(input, new XmlReaderSettings {
            ConformanceLevel = ConformanceLevel.Fragment, DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null, MaxCharactersInDocument = 32 * 1024 * 1024
        });
        while (xml.Read())
        {
            if (xml.NodeType != XmlNodeType.Element || xml.LocalName != "emoji") continue;
            var id = xml.GetAttribute("md5") ?? "";
            Add(id, xml.GetAttribute("cdnurl") ?? "");
            Add(id, xml.GetAttribute("encrypturl") ?? "", xml.GetAttribute("aeskey"));
        }
    }

    private void ReadSearch(JsonElement item)
    {
        if (item.ValueKind == JsonValueKind.Array)
        {
            foreach (var row in item.EnumerateArray()) ReadSearch(row);
            return;
        }
        if (item.ValueKind != JsonValueKind.Object) return;
        string Text(string name) => item.TryGetProperty(name, out var value) &&
            value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
        var id = Text("md5");
        if (id.Length == 32)
        {
            Add(id, Text("url"));
            Add(id, Text("cdnUrl"));
            Add(id, Text("tpUrl"));
            Add(id, Text("encryptUrl"), Text("aesKey"));
        }
        foreach (var field in item.EnumerateObject())
            if (field.Name is "searchEmoji" or "data" or "items" or "image" or "albumEmoticon"
                or "itemEmoticon" or "customEmoticon") ReadSearch(field.Value);
    }

    internal static StickerCdn Load(string file, string dbKey = "")
    {
        var result = new StickerCdn();
        switch (Path.GetExtension(file).ToLowerInvariant())
        {
            case ".xml":
                result.ReadXml(file);
                return result;
            case ".json":
                using (var input = File.OpenRead(file))
                using (var document = JsonDocument.Parse(input)) result.ReadSearch(document.RootElement);
                return result;
            case ".txt":
                foreach (var line in File.ReadLines(file)) result.Add(null, line);
                return result;
        }
        return ReadDatabase(file, dbKey);
    }

    internal static StickerCdn ReadDatabase(string file, string dbKey, string? targetId = null)
    {
        var result = new StickerCdn();
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 2
        }.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        if (dbKey.Length != 0)
        {
            if (dbKey.Length != 64 || !dbKey.All(char.IsAsciiHexDigit))
                throw new ArgumentException("表情数据库密钥应为 64 位十六进制");
            cmd.CommandText = $"PRAGMA key = \"x'{dbKey}'\"";
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText = "PRAGMA trusted_schema=OFF; PRAGMA query_only=ON";
        cmd.ExecuteNonQuery();
        bool HasTable(string name)
        {
            cmd.CommandText = $"SELECT 1 FROM sqlite_schema WHERE type='table' AND name='{name}'";
            return cmd.ExecuteScalar() != null;
        }
        string IdColumn(string table)
        {
            cmd.CommandText = $"SELECT * FROM {table} LIMIT 0";
            using var schema = cmd.ExecuteReader();
            return Enumerable.Range(0, schema.FieldCount).Any(i => schema.GetName(i).Equals("md5_", StringComparison.OrdinalIgnoreCase))
                ? "md5_" : "md5";
        }
        var imageTables = new[] { "kNonStoreEmoticonTable", "kStoreEmoticonFilesTable" }.Where(HasTable).ToArray();
        if (targetId != null)
        {
            if (imageTables.Length == 0) throw new InvalidDataException("未找到表情数据表");
            cmd.Parameters.AddWithValue("$id", targetId);
            bool hasOrder = false, member = false;
            foreach (var table in new[] { "kFavEmoticonOrderTable", "kCustomEmoticonOrderTable" })
            {
                if (!HasTable(table)) continue;
                hasOrder = true;
                cmd.CommandText = $"SELECT 1 FROM {table} WHERE {IdColumn(table)} = $id COLLATE NOCASE LIMIT 1";
                if (cmd.ExecuteScalar() != null) { member = true; break; }
            }
            if (!hasOrder) throw new InvalidDataException("未找到收藏顺序表");
            if (!member) return result;
        }
        foreach (string table in imageTables)
        {
            cmd.CommandText = $"SELECT * FROM {table}" +
                (targetId == null ? "" : $" WHERE {IdColumn(table)} = $id COLLATE NOCASE");
            using var rows = cmd.ExecuteReader();
            var columns = Enumerable.Range(0, rows.FieldCount).ToDictionary(rows.GetName, StringComparer.OrdinalIgnoreCase);
            string Field(string name) =>
                (columns.TryGetValue(name, out int pos) || columns.TryGetValue(name + "_", out pos)) &&
                !rows.IsDBNull(pos) && rows.GetValue(pos) is string text ? text.Trim() : "";
            void AddField(string id, string name)
            {
                var text = Field(name).Replace("\\/", "/");
                foreach (Match match in Regex.Matches(text, """https?://[^\s"'<>\\]+"""))
                    result.Add(id, match.Value);
            }
            while (rows.Read())
            {
                var id = Field("md5");
                AddField(id, "cdn_url");
                AddField(id, "url");
                AddField(id, "tp_url");
                AddField(id, "extern_url");
                result.Add(id, "", Field("aes_key"));
                AddField(id, "encrypt_url");
                AddField(id, "thumb_url");
            }
        }
        return result;
    }

    private static byte[]? Decode(byte[] data, IEnumerable<byte[]> keys, string id)
    {
        bool Matches(ReadOnlySpan<byte> b) => Convert.ToHexString(MD5.HashData(b)).Equals(id, StringComparison.OrdinalIgnoreCase);
        if (data.Length == 0 || data.Length % 16 != 0) return null;
        using var aes = Aes.Create();
        foreach (var key in keys)
        {
            aes.Key = key;
            var plain = aes.DecryptCbc(data, key, PaddingMode.None);
            if (Matches(plain)) return plain;
            int pad = plain[^1];
            if (pad is >= 1 and <= 16 && plain.AsSpan(^pad).IndexOfAnyExcept((byte)pad) < 0 && Matches(plain.AsSpan(..^pad)))
                return plain[..^pad];
            CryptographicOperations.ZeroMemory(plain);
        }
        return null;
    }

    internal static string? Download(string id, StickerCdn? page, string? output, Action<string>? report,
        Func<Uri, CancellationToken, byte[]>? fetch = null, Action<string>? failure = null,
        CancellationToken cancellation = default, bool includeImported = true)
    {
        if (!Enabled) return null;
        var merged = new StickerCdn();
        if (includeImported) merged.Merge(Imported, id);
        if (page != null) merged.Merge(page, id);
        if (!merged.images.TryGetValue(id, out var row) || row.Urls.Count == 0)
        {
            report?.Invoke("没有匹配的 CDN 原图地址");
            return null;
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(6));
        var visited = new HashSet<Uri>();
        string? reason = null;
        foreach (var link in row.Urls.OrderByDescending(x => UrlId(x).Equals(id, StringComparison.OrdinalIgnoreCase))
            .ThenBy(x => x.Host == "mmbiz.qpic.cn"))
        {
            var urls = new List<Uri> { link };
            if (link.Host == "vweixinf.tc.qq.com")
                urls.Add(new UriBuilder(link) { Host = "wxapp.tc.qq.com" }.Uri);
            foreach (var uri in urls)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!visited.Add(uri)) continue;
                report?.Invoke("正在从腾讯 CDN 核对原图");
                byte[] data;
                try
                {
                    data = fetch != null ? fetch(uri, timeout.Token) :
                        Client.GetByteArrayAsync(uri, timeout.Token).GetAwaiter().GetResult();
                }
                catch (OperationCanceledException) { report?.Invoke("CDN 下载超时"); break; }
                catch (HttpRequestException) { report?.Invoke("CDN 地址不可用"); continue; }
                var digest = Convert.ToHexString(MD5.HashData(data));
                var resource = UrlId(uri);
                var match = resource.Length == 0 ? "无资源摘要" :
                    resource.Equals(digest, StringComparison.OrdinalIgnoreCase) ? "资源摘要一致" : "资源摘要不同";
                report?.Invoke($"CDN 响应 {data.Length} 字节，{match}，{(row.Keys.Count > 0 ? "有" : "无")}匹配的单图参数");
                var image = digest.Equals(id, StringComparison.OrdinalIgnoreCase) ? data : Decode(data, row.Keys, id);
                if (image != null &&
                    StickerFiles.SaveOriginal(image, id.ToUpperInvariant(), output, report) is string saved)
                {
                    report?.Invoke(ReferenceEquals(data, image) ? "腾讯 CDN 原图 MD5 校验通过" : "CDN 单图解密成功，原图 MD5 一致");
                    return saved;
                }
                if (data.Length >= 16 && data.Length % 16 == 0 && StickerSource.Extension(data) == null)
                    reason = row.Keys.Count == 0 ? "CDN 未返回明文图片，缺少该表情的单图参数" : "CDN 单图解密后未通过原图校验";
                report?.Invoke(reason ?? "CDN 响应未通过原图校验");
            }
            if (timeout.IsCancellationRequested) break;
        }
        if (reason != null) failure?.Invoke(reason);
        return null;
    }
}
