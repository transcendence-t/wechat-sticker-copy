using System.Buffers.Text;
using System.Text;
using System.Windows;

namespace StickerSearch;

internal readonly record struct StickerRef(string? Original, string? Thumb, string? DynamicThumb = null, string? CacheId = null);

internal readonly record struct PreviewRecord(string Id, double X, double Y, string? Thumb = null, string? CacheId = null)
{
    private static string? CacheIdOf(ReadOnlySpan<byte> data)
    {
        ReadOnlySpan<byte> tag = "\"encryptUrl\":\""u8;
        int i = data.IndexOf(tag);
        if (i < 0) return null;
        var url = data[(i+tag.Length)..];
        int end = url.IndexOf((byte)'"');
        return end > 0 ? Convert.ToHexString(System.Security.Cryptography.MD5.HashData(url[..end])) : null;
    }

    private static string Address(ReadOnlySpan<byte> row, ReadOnlySpan<byte> tag)
    {
        int pos = row.IndexOf(tag);
        if (pos < 0) return "";
        var value = row[(pos + tag.Length)..];
        int end = value.IndexOf((byte)'"');
        return end <= 0 ? "" : Encoding.UTF8.GetString(value[..end]);
    }

    // 页面版本 155：悬停位置是格子顶部中心向上 12 CSS px。
    internal bool Matches(Rect tile, Rect viewport, double scale) =>
        Math.Abs((tile.Left + tile.Width / 2 - viewport.Left) / scale - X) < 3 &&
        Math.Abs((tile.Top - viewport.Top) / scale - 12 - Y) < 3;

    // 预览按摘要和坐标匹配，专辑及候选地址只用于本页补图。
    internal static void Count(ReadOnlySpan<byte> bytes, Dictionary<PreviewRecord,int> rows, int from = 0, int until = int.MaxValue, OriginalImages? images = null)
    {
        ReadOnlySpan<byte> xTag = "\"offsetX\":"u8, yTag = ",\"offsetY\":"u8;
        ReadOnlySpan<byte> hashTag = "\"md5\":\""u8;
        while (from < bytes.Length)
        {
            int at = bytes[from..].IndexOf(xTag);
            if (at < 0) break;
            at += from;
            if (at >= until) break;
            from = at + xTag.Length;
            var tail = bytes[from..];
            if (!Utf8Parser.TryParse(tail, out double x, out int n) || !tail[n..].StartsWith(yTag)) continue;
            tail = tail[(n + yTag.Length)..];
            if (!Utf8Parser.TryParse(tail, out double y, out n) || tail.Length <= n || tail[n] != '}' ||
                !double.IsFinite(x) || !double.IsFinite(y)) continue;
            var prefix = bytes[Math.Max(0, at - 4096)..at];
            int start = prefix.LastIndexOf(hashTag);
            if (start < 0) continue;
            var data = prefix[(start + hashTag.Length)..];
            if (data.Length < 32 || !data[32..].StartsWith("\",\"productId\":"u8) ||
                data.IndexOf("\"thumb\":"u8) < 0 || data.Contains((byte)'}') || data.Contains((byte)0)) continue;
            if (data[..32].IndexOfAnyExcept("0123456789ABCDEFabcdef"u8) >= 0) continue;
            string? thumb = null;
            ReadOnlySpan<byte> thumbTag = "\"thumb\":\""u8;
            int thumbStart = data.IndexOf(thumbTag);
            if (thumbStart >= 0)
            {
                var url = data[(thumbStart + thumbTag.Length)..];
                int end = url.IndexOf((byte)'"');
                if (end > 0) thumb = StickerIdentity.FromUrl(Encoding.ASCII.GetString(url[..end]));
            }
            var preview = new PreviewRecord(Encoding.ASCII.GetString(data[..32]).ToUpperInvariant(), x, y, thumb, CacheIdOf(data));
            images?.NoteSource(preview.Id, Address(data, "\"url\":\""u8),
                Address(data,"\"encryptUrl\":\""u8), Address(data,thumbTag));
            rows[preview] = rows.GetValueOrDefault(preview) + 1;
        }
    }

    internal static string? Fresh(Dictionary<PreviewRecord,int> before, Dictionary<PreviewRecord,int> after,
        Rect tile, Rect viewport, double scale)
    {
        string? candidate = null;
        foreach (var (row, copies) in after)
        {
            if (!row.Matches(tile, viewport, scale) || copies <= before.GetValueOrDefault(row)) continue;
            if (candidate != null && candidate != row.Id) return null;
            candidate = row.Id;
        }
        return candidate;
    }
}
