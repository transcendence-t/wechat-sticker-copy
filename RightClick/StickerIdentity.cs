using System.Text.RegularExpressions;

namespace StickerSearch;

internal static class StickerIdentity
{
    internal static string? FromUrl(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        // 原始地址、Chromium 缓存键或单个 CSS 背景图。其他 URL 中的参数不作为资源。
        const string prefix = @"\A\s*(?:\d+/\d+/|(?:background(?:-image)?\s*:\s*)?url\(\s*[""']?)?https?://";
        var match = Regex.Match(text, prefix + @"wxapp\.tc\.qq\.com/(?:262|270|275)/20304/stodownload\?m=([a-fA-F0-9]{32})(?=[&""'\s)\x00]|$)");
        if (match.Success) return match.Groups[1].Value.ToUpperInvariant();
        match = Regex.Match(text, prefix + @"mmbiz\.qpic\.cn/mmemoticon/([a-zA-Z0-9_%+-]+)/0(?=[?""'\s)\x00]|$)");
        return match.Success ? "qpic:" + match.Groups[1].Value : null;
    }
}
