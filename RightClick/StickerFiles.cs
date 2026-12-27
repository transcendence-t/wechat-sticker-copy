using System.IO;
using System.Security.Cryptography;

namespace StickerSearch;

// 仅处理当前选中的表情文件。密钥须在本机提供，生命周期限于本次运行。
internal static class StickerFiles
{
    private static readonly object Gate = new();
    private static byte[]? sessionKey;
    private static readonly byte[] ZeroIv = new byte[16];
    private static volatile Dictionary<string,string> exports = new();

    internal static void SetKey(string hex)
    {
        if (hex.Length != 0 && (hex.Length != 32 || !hex.All(char.IsAsciiHexDigit)))
            throw new ArgumentException("请输入 32 位十六进制表情文件密钥");
        lock (Gate)
        {
            if (sessionKey != null) CryptographicOperations.ZeroMemory(sessionKey);
            sessionKey = hex.Length == 0 ? null : Convert.FromHexString(hex);
        }
    }

    // Persist 按文件独立加密。即使填充正确，也必须再核对明文内容摘要。
    internal static byte[]? DecryptPersist(byte[] data, string id, Action<string>? report = null)
    {
        if (data.Length < 16 || data.Length % 16 != 0)
        {
            report?.Invoke("缓存长度不符合 AES 分组要求");
            return null;
        }
        lock (Gate)
        {
            if (sessionKey == null)
            {
                report?.Invoke("未设置表情文件密钥，请在托盘中设置或选择原图目录");
                return null;
            }
            using var cipher = Aes.Create();
            cipher.Key = sessionKey;
            bool padded = false;
            foreach (var iv in new[] { sessionKey, ZeroIv })
            {
                byte[] plain;
                try { plain = cipher.DecryptCbc(data, iv, PaddingMode.PKCS7); }
                catch (CryptographicException)
                {
                    // 多块 CBC 的末块填充与 IV 无关。
                    if (data.Length > 16) break;
                    continue;
                }
                padded = true;
                if (Convert.ToHexString(MD5.HashData(plain)).Equals(id, StringComparison.OrdinalIgnoreCase))
                    return plain;
                CryptographicOperations.ZeroMemory(plain);
            }
            report?.Invoke(padded ? "解密后原图 MD5 不一致" : "解密填充校验失败，请核对表情文件密钥和缓存");
            return null;
        }
    }

    internal static string? SaveOriginal(byte[] data, string id, string? output, Action<string>? report)
    {
        if (data.Length < 12 || Convert.ToHexString(MD5.HashData(data)) != id) return null;
        if (StickerSource.Extension(data) is { } ext)
            return StickerSource.Save(output ?? StickerSource.Cache, data, ext);
        report?.Invoke("原图 MD5 一致，暂不支持此文件格式");
        return null;
    }

    internal static string? ParserFolder(string appDirectory)
    {
        var app = new DirectoryInfo(appDirectory);
        var root = app.Parent?.Name.Equals("dist", StringComparison.OrdinalIgnoreCase) == true
            ? app.Parent.Parent : null;
        foreach (var dir in new[] { app, root })
        {
            if (dir == null) continue;
            var folder = Path.Combine(dir.FullName, "emoticon_export");
            if (File.Exists(Path.Combine(folder, "manifest.json"))) return folder;
        }
        return null;
    }

    // 按真实内容建索引，兼容以标题、序号或摘要命名的导出文件。仅索引用户选择的目录。
    internal static int IndexFolder(string folder)
    {
        var next = new Dictionary<string,string>();
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var path in Directory.EnumerateFiles(folder, "*", options))
        {
            if (Path.GetExtension(path).ToLowerInvariant() is not (".gif" or ".jpg" or ".jpeg" or ".png" or ".webp" or ".wxgf")) continue;
            using var stream = File.OpenRead(path);
            if (stream.Length is < 12 or > 12000000) continue;
            next.TryAdd(Convert.ToHexString(MD5.HashData(stream)), path);
        }
        exports = next;
        return next.Count;
    }

    internal static string? FromFolder(string id, string? output, Action<string>? report)
    {
        if (!exports.TryGetValue(id, out var path) || !File.Exists(path)) return null;
        var saved = ReadExport(path, id, output, report);
        if (saved != null) report?.Invoke("导出目录原图校验通过");
        return saved;
    }

    internal static string? ReadExport(string path, string id, string? output, Action<string>? report)
    {
        try
        {
            if (new FileInfo(path).Length > 12000000) return null;
            return SaveOriginal(File.ReadAllBytes(path), id, output, report);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
