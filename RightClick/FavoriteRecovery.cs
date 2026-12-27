using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace StickerSearch;

// 仅重读用户选择的表情库或已更新的导出。不会发消息、添加或删除表情。
internal sealed class FavoriteRecovery(WxEmoticon exports, string? database = null, string password = "")
{
    internal static bool CanCopy(uint before, uint now, CancellationToken token) =>
        before != 0 && before == now && !token.IsCancellationRequested;

    internal static bool Verified(string path, string id)
    {
        var bytes = File.ReadAllBytes(path);
        if (Convert.ToHexString(MD5.HashData(bytes)) != id) return false;
        try
        {
            using var input = new MemoryStream(bytes);
            var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            return decoder.Frames.Count > 0;
        }
        catch (Exception e) when (e is NotSupportedException or FileFormatException or ArgumentException)
        { return false; }
    }

    internal async Task<string?> Wait(string id, Action<string> report, CancellationToken token,
        string? output = null, Func<Uri, CancellationToken, byte[]>? fetch = null)
    {
        var clock = Stopwatch.StartNew();
        if (database != null && !StickerCdn.Enabled)
            throw new InvalidOperationException("从实时收藏库补图需要开启腾讯 CDN 下载");
        foreach (int ms in new[] { 0, 1000, 3000, 6000, 10000 })
        {
            int remaining = ms - (int)clock.ElapsedMilliseconds;
            if (remaining > 0) await Task.Delay(remaining, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (!WxEmoticon.Enabled) return null;
            // 指定实时库时只看这个库，避免用其他账号的历史导出判断同步成功。
            var path = database == null ? exports.Find(id, output, report) : null;
            if (path == null && StickerCdn.Enabled)
            {
                var urls = database == null ? new StickerCdn() :
                    StickerCdn.ReadDatabase(database, password, id);
                if (database == null) exports.AddUrls(id, urls);
                else if (urls.Count > 0) report($"已从收藏顺序表核对 {id[..8]}");
                if (urls.Count == 0) continue;
                path = StickerCdn.Download(id, urls, output, report, fetch, cancellation: token, includeImported: false);
                if (path == null) throw new InvalidOperationException("表情地址未返回校验通过的原图，可刷新后重查");
            }
            if (path == null) continue;
            token.ThrowIfCancellationRequested();
            if (!Verified(path, id)) throw new InvalidOperationException("收藏图片未通过摘要或解码检查");
            return path;
        }
        return null;
    }
}
