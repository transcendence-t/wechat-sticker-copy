using Microsoft.Win32;
using System.IO;

namespace StickerSearch;

// export-wechat-emoji 的 Windows 收藏清单和分组导出。每次只找当前目标。
internal sealed class WxEmoticon(string downloads, string appData)
{
    internal static volatile bool Enabled = true;
    internal static readonly WxEmoticon Local = new(
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders",
            "{374DE290-123F-4565-9164-39C4925E467B}", null) as string ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"me.lius.wxemoticon\export-wechat-emoji"));

    private static readonly EnumerationOptions Options = new() { AttributesToSkip = FileAttributes.ReparsePoint };

    private IEnumerable<string> Exports()
    {
        if (downloads.StartsWith(@"\\") || !Directory.Exists(downloads)) yield break;
        foreach (var dir in Directory.EnumerateDirectories(downloads, "微信表情包_导出_*", Options).OrderDescending())
            if (File.Exists(Path.Combine(dir, "导出信息", "emoticon_urls.txt"))) yield return dir;
    }

    internal string? Find(string id, string? output, Action<string>? report)
    {
        if (!Enabled || id.Length != 32 || !id.All(char.IsAsciiHexDigit)) return null;
        foreach (var dir in Exports())
        foreach (var group in Directory.EnumerateDirectories(dir, "*", Options).Prepend(dir))
        foreach (var file in Directory.EnumerateFiles(group, id + "*", Options))
        {
            if (Path.GetExtension(file).ToLowerInvariant() is not (".gif" or ".jpg" or ".jpeg" or ".png" or ".webp")) continue;
            if (StickerFiles.ReadExport(file, id, output, report) is string result)
            {
                report?.Invoke("已从「导出微信表情包」找到收藏原图，MD5 一致");
                return result;
            }
        }
        return null;
    }

    internal void AddUrls(string id, StickerCdn selected)
    {
        if (!Enabled) return;
        var files = Exports().Select(dir => Path.Combine(dir, "导出信息", "emoticon_urls.txt"));
        if (Directory.Exists(appData))
            files = Directory.EnumerateFiles(appData, "emoticon_urls*.txt", Options)
                .OrderByDescending(File.GetLastWriteTimeUtc).Concat(files);
        foreach (var file in files)
        {
            try
            {
                foreach (var line in File.ReadLines(file))
                    if (line.Contains(id, StringComparison.OrdinalIgnoreCase)) selected.AddMatchingUrl(id, line);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* 导出程序正在更新清单 */ }
        }
    }
}
