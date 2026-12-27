using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace StickerSearch;

internal static class WeChatFolders
{
    internal sealed record Account(string Root, string Folder, string Database, string Label);

    internal static string[] Roots()
    {
        var config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Tencent\xwechat\config\51a1fffea11325a1e4104c6b3de47af7.ini");
        return Locate(config, CommonLocations());
    }

    private static IEnumerable<string> CommonLocations()
    {
        yield return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        yield return Path.Combine(home, "Documents");
        yield return home;
        if (Environment.GetEnvironmentVariable("OneDrive") is { Length: > 0 } oneDrive)
            yield return Path.Combine(oneDrive, "Documents");
        foreach (var drive in DriveInfo.GetDrives())
            if (drive.DriveType == DriveType.Fixed) yield return drive.Name;
    }

    internal static string[] Locate(string config, IEnumerable<string> defaults)
    {
        // 微信配置通常记录父目录，也允许直接指向 xwechat_files。
        string configured = "";
        try
        {
            if (File.Exists(config)) configured = File.ReadAllText(config).Trim().Trim('"');
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 配置被占用时仍检查系统文档等固定位置。
        }

        var roots = new List<string>();
        foreach (var location in defaults.Prepend(configured))
        {
            // 不访问 UNC、设备路径或相对目录。
            if (!Path.IsPathFullyQualified(location) || location[1] != ':') continue;
            var path = Path.TrimEndingDirectorySeparator(location);
            var root = Path.GetFileName(path).Equals("xwechat_files", StringComparison.OrdinalIgnoreCase)
                ? path : Path.Combine(path, "xwechat_files");
            if (!Directory.Exists(root)) continue;
            root = Path.GetFullPath(root);
            if (!roots.Contains(root, StringComparer.OrdinalIgnoreCase)) roots.Add(root);
        }
        return roots.ToArray();
    }

    internal static Account[] Accounts() => Accounts(Roots());

    internal static Account[] Accounts(IEnumerable<string> roots)
    {
        var accounts = new List<Account>();
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var root in roots)
        foreach (var folder in Directory.EnumerateDirectories(root, "*", options).Order(StringComparer.OrdinalIgnoreCase))
        {
            var database = Path.Combine(folder, @"db_storage\emoticon\emoticon.db");
            if (!File.Exists(database)) continue;
            var name = Path.GetFileName(folder);
            int suffix = name.LastIndexOf('_');
            if (suffix > 5 && name.Length - suffix == 5 && name[(suffix + 1)..].All(char.IsAsciiHexDigit))
                name = name[..suffix];
            var tail = name.Length > 8 ? $"（…{name[^4..]}）" : "";
            accounts.Add(new(root, folder, database, $"账号 {accounts.Count + 1}{tail}"));
        }
        return accounts.ToArray();
    }
}
