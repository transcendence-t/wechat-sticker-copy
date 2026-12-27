using System.Text;
using System.Text.Json;

namespace StickerSearch;

// 只将微信表情搜索结果与界面中的整段无障碍名称对齐，拒绝仅按序号推断。
internal sealed class StickerList
{
    internal record Item(string Label, StickerRef Image);
    internal readonly List<Item[]> Pages = new();
    internal StickerGif? Requested { get; init; }
    internal readonly OriginalImages Originals = new();
    internal int Markers { get; private set; }
    internal bool HasDynamicField { get; private set; }
    private static readonly byte[] Tag = Encoding.Unicode.GetBytes("\"searchEmoji\":{");
    private static readonly byte[] Album = Encoding.Unicode.GetBytes("{\"albumEmoticon\":{");
    private static readonly byte[] Custom = Encoding.Unicode.GetBytes("{\"customEmoticon\":{");
    private static readonly byte[] Single = Encoding.Unicode.GetBytes("{\"itemEmoticon\":{");
    private static readonly byte[] ItemTag = Encoding.Unicode.GetBytes("{\"docID\":");

    internal void Read(ReadOnlySpan<byte> block)
    {
        if (Requested != null) { Requested.Match(block); return; }
        Originals.Read(block);
        ReadUtf8(block);
        ReadRuns(block, Album);
        ReadRuns(block, Custom);
        ReadRuns(block, Single);
        ReadRuns(block, ItemTag);
        int i;
        while ((i = block.IndexOf(Tag)) >= 0)
        {
            Markers++;
            block = block[(i + Tag.Length - 2)..];
            var text = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, char>(block[..Math.Min(block.Length, 512 * 1024)]);
            // 截到对象边界，忽略被回收或截断的副本。
            int end = EndOfObject(text);
            if (end == 0) continue;
            var raw = new byte[Encoding.UTF8.GetByteCount(text[..end])];
            Encoding.UTF8.GetBytes(text[..end], raw);
            try
            {
                using var result = JsonDocument.Parse(raw);
                AddResults(result.RootElement);
            }
            catch (JsonException) { /* 读取期间对象已更新 */ }
            finally { Array.Clear(raw); }
        }
    }

    private void ReadUtf8(ReadOnlySpan<byte> block)
    {
        ReadOnlySpan<byte> tag = "\"searchEmoji\":{"u8;
        int index;
        while ((index = block.IndexOf(tag)) >= 0)
        {
            block = block[(index + tag.Length - 1)..];
            var reader = new Utf8JsonReader(block[..Math.Min(block.Length, 512 * 1024)]);
            try
            {
                using var json = JsonDocument.ParseValue(ref reader);
                AddResults(json.RootElement);
            }
            catch (JsonException) { /* 截断的搜索结果 */ }
            catch (InvalidOperationException) { /* 无效 UTF-8 文本 */ }
        }
    }

    private void AddResults(JsonElement result)
    {
        var items = Field(result, "data");
        if (items.ValueKind == JsonValueKind.Array && items.GetArrayLength() is >= 3 and <= 300)
            Add(items.EnumerateArray().Select(Parse).ToArray());
    }

    internal void Add(Item[] rows)
    {
        if (rows.Length < 3 || Pages.Any(p => Contains(p,rows))) return;
        Pages.RemoveAll(p => Contains(rows,p));
        Pages.Add(rows);
    }

    private static bool Contains(Item[] page, Item[] part)
    {
        for (int i=0; i<=page.Length-part.Length; i++)
            if (page.AsSpan(i,part.Length).SequenceEqual(part)) return true;
        return false;
    }

    // 搜索页有时只剩数组中间的一段。只接受 JSON 中直接相邻且完整的条目。
    private void ReadRuns(ReadOnlySpan<byte> bytes, byte[] tag)
    {
        int start;
        while ((start = bytes.IndexOf(tag)) >= 0)
        {
            bytes = bytes[start..];
            var chars = System.Runtime.InteropServices.MemoryMarshal.Cast<byte,char>(bytes);
            int pos = 0;
            var rows = new List<Item>();
            while (pos < chars.Length && chars[pos] == '{' && rows.Count < 100)
            {
                var obj = chars.Slice(pos,Math.Min(chars.Length-pos,16384));
                int n = EndOfObject(obj);
                if (n == 0 || obj[..n].IndexOf("\"docID\":") < 0 || obj[..n].IndexOf("Emoticon\":{") < 0) break;
                var raw = new byte[Encoding.UTF8.GetByteCount(obj[..n])];
                Encoding.UTF8.GetBytes(obj[..n],raw);
                try
                {
                    using var json = JsonDocument.Parse(raw);
                    var row = Parse(json.RootElement);
                    if (row.Label.Length == 0) break;
                    rows.Add(row);
                }
                catch (JsonException) { break; }
                finally { Array.Clear(raw); }
                pos += n;
                if (pos >= chars.Length || chars[pos] != ',') break;
                pos++;
            }
            if (rows.Count >= 3) Add(rows.ToArray());
            bytes = bytes[Math.Max(tag.Length, pos*2)..];
        }
    }

    private static int EndOfObject(ReadOnlySpan<char> s)
    {
        int depth = 0;
        bool quoted = false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == 0) break;
            if (quoted && c == '\\') { i++; continue; }
            if (c == '"') quoted = !quoted;
            if (quoted) continue;
            if (c == '{') depth++;
            if (c == '}' && --depth == 0) return i + 1;
        }
        return 0;
    }

    private static JsonElement Field(JsonElement json, string key) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(key, out var value) ? value : default;

    private static string Text(JsonElement obj, string key) =>
        Field(obj, key) is { ValueKind: JsonValueKind.String } field ? field.GetString()! : "";

    private Item Parse(JsonElement doc)
    {
        var type = Field(doc, "type").ToString();
        var item = Field(doc, type switch {
            "2" => "albumEmoticon", "3" => "itemEmoticon", "4" => "customEmoticon", _ => "" });
        if (item.ValueKind != JsonValueKind.Object) return new("", default);
        var album = Field(item, "albumBaseInfo");
        var product = Text(album, "productId");
        var artist = Field(item, "designerBaseInfo");
        string source = "";
        if (product.Length > 0)
            source = "来自" + (Text(album, "productName") is { Length: > 0 } name ? name : "专辑");
        else if (Text(artist, "designerId").Length > 0)
            source = "来自" + (Text(artist, "designerName") is { Length: > 0 } artistName ? artistName : "艺术家");
        else source = Field(item,"sourceType").ToString() switch {
            "1" or "2" => "来自" + Text(item, "sourceTitle"), "3" => "来自文章", _ => "" };
        string label = Text(item, "meaning") + "表情，" + source;
        var md5 = Text(item, "md5");
        string? id = md5.Length == 32 && md5.All(char.IsAsciiHexDigit) ? md5.ToUpperInvariant() : null;
        var dynamicUrl = Text(item, "dynamicThumbUrl");
        HasDynamicField |= dynamicUrl.Length > 0;
        string url = Text(item,"encryptUrl");
        if (id != null)
        {
            Originals.NoteSource(id, Text(item,"url"), url, Text(item,"thumb"));
            Originals.Direct.Add(id, Text(item, "cdnUrl"));
            Originals.Direct.Add(id, Text(item, "tpUrl"));
        }
        string? cacheId = url.Length == 0 ? null : Convert.ToHexString(System.Security.Cryptography.MD5.HashData(Encoding.UTF8.GetBytes(url)));
        return new(label, new(id, StickerIdentity.FromUrl(Text(item, "thumb")), StickerIdentity.FromUrl(dynamicUrl), cacheId));
    }

    internal Dictionary<int,StickerRef> Align(string[] labels)
    {
        var possibilities = new Dictionary<int,StickerRef>();
        foreach (var page in Pages)
        {
            int aligned = -1;
            for (int start = 0; start + page.Length <= labels.Length; start++)
            {
                int count = 0;
                var distinct = new HashSet<string>();
                for (int j = 0; j < page.Length; j++)
                {
                    string label = page[j].Label;
                    if (string.IsNullOrEmpty(labels[start+j]) || label.Length == 0) continue;
                    if (labels[start+j] != label) { count = 0; break; }
                    count++;
                    distinct.Add(label);
                }
                if (count < 3 || distinct.Count < 2) continue;
                if (aligned >= 0) { aligned = -1; break; }
                aligned = start;
            }
            if (aligned < 0) continue;
            for (int j=0; j<page.Length; j++)
            {
                int i = aligned + j;
                if (string.IsNullOrEmpty(labels[i]) || page[j].Label != labels[i]) continue;
                var image = page[j].Image;
                if (!possibilities.TryGetValue(i, out var other) || image == other)
                    possibilities[i] = image;
                else if (image.Original != null && image.Original == other.Original && image.Thumb == other.Thumb &&
                    (image.DynamicThumb == other.DynamicThumb || image.DynamicThumb == null || other.DynamicThumb == null))
                    possibilities[i] = image with { DynamicThumb = image.DynamicThumb ?? other.DynamicThumb,
                        CacheId = image.CacheId ?? other.CacheId };
                else possibilities[i] = default;
            }
        }
        return possibilities.Where(p => p.Value != default).ToDictionary();
    }

    internal StickerRef? Match(string[] labels, int index) =>
        Align(labels).TryGetValue(index, out var item) ? item : null;
}
