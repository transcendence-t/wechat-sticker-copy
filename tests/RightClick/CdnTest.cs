using Microsoft.Data.Sqlite;
using StickerSearch;
using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

static class CdnTest
{
    internal static void Run(DirectoryInfo temp, byte[] gif, byte[] png, Action<bool,string> check)
    {
        var id = Convert.ToHexString(MD5.HashData(gif));
        var pngId = Convert.ToHexString(MD5.HashData(png));
        var url = "http://vweixinf.tc.qq.com/110/20401/stodownload.gif?x=1&amp;m=" + id.ToLowerInvariant() + "&filekey=test";
        string directory = Path.Combine(temp.FullName, "cdn");
        string file = Path.Combine(temp.FullName, "emoticon_urls.txt");
        File.WriteAllLines(file, [url, url, "file:///test", url.Replace("qq.com", "qq.com.example.com")]);
        var list = StickerCdn.Load(file);
        check(list.Count == 1 && StickerCdn.ParseUrl("https://wxapp.tc.qq.com/a") == null &&
            StickerCdn.ParseUrl(url.Replace(".com/", ".com:8080/")) == null &&
            StickerCdn.ParseUrl(url.Replace("http://", "http://bad@")) == null, "CDN 清单仅接受腾讯表情地址和标准端口");
        var messages = "";
        var calls = 0;
        string path = StickerCdn.Download(id, list, directory, s => messages += s, (u, _) =>
        {
            calls++;
            if (u.Host == "vweixinf.tc.qq.com") throw new HttpRequestException();
            return u.Host == "wxapp.tc.qq.com" && u.Scheme == "https" && u.Query.Contains("&m=") ? gif : png;
        });
        check(calls == 2 && File.ReadAllBytes(path).SequenceEqual(gif) && !messages.Contains("filekey"),
            "上游 URL 列表支持 HTTPS 备用域名，日志隐藏参数");
        check(StickerCdn.Download(id, list, directory, null, (_, _) => png) == null, "拒绝其他 CDN 图片，即使已有成功缓存");
        check(StickerCdn.Download(pngId, list, directory, null, (_, _) => throw new Exception()) == null,
            "无对应条目不发送请求");
        var profiles = temp.CreateSubdirectory(@"no-body\multitab_a\Cache\Cache_Data");
        var index = new byte[8192 + 512];
        var link = "https://wxapp.tc.qq.com/270/20304/stodownload?m=" + id + "&filekey=" + new string('x', 130);
        var entry = Encoding.ASCII.GetBytes("1/0/" + link);
        BitConverter.GetBytes(entry.Length).CopyTo(index, 8192 + 32);
        entry.CopyTo(index, 8192 + 96);
        File.WriteAllBytes(Path.Combine(profiles.FullName, "data_1"), index);
        var root = Path.Combine(temp.FullName, "no-body");
        check(!StickerSource.Candidates(root, id).Any() &&
            StickerSource.Candidates(root, id, urlOnly:true).Single().OriginalUrl() == link,
            "图片缓存为空时仍可读完整跨块下载地址");
        var page = new StickerList();
        var rows = Enumerable.Range(0, 3).Select(i => new { type = 2, albumEmoticon = new { md5 = id, cdnUrl = url, meaning = i.ToString() } });
        page.Read(JsonSerializer.SerializeToUtf8Bytes(new { searchEmoji = new { data = rows } }));
        var grid = new SearchGrid(null, 1, [2], DateTime.Today, ["a","b","c"], page, 0);
        check(StickerCdn.Download(id, grid.Originals.Direct, directory, null, (_, _) => gif) != null,
            "搜索结果的原图地址可随列表合并");
        var key = RandomNumberGenerator.GetBytes(16);
        using var aes = Aes.Create();
        aes.Key = key;
        var encrypted = aes.EncryptCbc(gif, key, PaddingMode.PKCS7);
        var downloads = temp.CreateSubdirectory("Downloads");
        var exported = downloads.CreateSubdirectory("微信表情包_导出_20261217_141837");
        var info = exported.CreateSubdirectory("导出信息");
        var group = exported.CreateSubdirectory("1_50_组");
        var app = temp.CreateSubdirectory("appdata");
        var favorites = new WxEmoticon(downloads.FullName, app.FullName);
        var imageFile = Path.Combine(group.FullName, id.ToLowerInvariant() + ".gif");
        var favoriteUrl = "https://wxapp.tc.qq.com/275/20304/stodownload?m=" + id + "&filekey=test";
        var encryptedUrl = favoriteUrl.Replace("/275/", "/262/").Replace(id, pngId);
        var manifest = Path.Combine(info.FullName, "emoticon_urls.txt");
        File.WriteAllText(manifest, "");
        File.WriteAllBytes(Path.Combine(group.FullName, pngId + ".png"), png);
        var pendingGif = new FavoriteRecovery(favorites).Wait(id, _ => {}, default,
            Path.Combine(temp.FullName, "after-sync"), (_, _) => throw new Exception("本地导出测试不得联网"));
        check(!pendingGif.IsCompleted, "只出现其他已添加表情时继续等候目标");
        File.WriteAllBytes(imageFile, gif);
        var synced = pendingGif.GetAwaiter().GetResult();
        check(StickerSource.FrameCount(synced) == 2 &&
            OutputProbe.VerifyClipboard(ClipboardService.CreateData(synced, false, false), id),
            "导出更新后按原图标识找回完整两帧 GIF 并核对内存剪贴板");
        File.WriteAllText(manifest, favoriteUrl);
        check(File.ReadAllBytes(favorites.Find(id, directory, null)).SequenceEqual(gif), "按收藏分组找到同名文件并核对字节");
        File.WriteAllBytes(imageFile, png);
        check(favorites.Find(id, directory, null) == null, "收藏文件名相同但内容不符时拒绝");
        var links = new StickerCdn();
        links.Add(id, encryptedUrl);
        favorites.AddUrls(id, links);
        check(StickerCdn.Download(id, links, directory, null, (u, _) => u.AbsoluteUri == favoriteUrl ?
            gif : throw new Exception("优先次序错误")) != null, "导出清单中 m 命中的原图优先于加密候选");
        File.Delete(manifest);
        links = new StickerCdn();
        favorites.AddUrls(id, links);
        check(links.Count == 0, "缺少导出清单时不误读普通下载目录");
        File.WriteAllLines(Path.Combine(app.FullName, "emoticon_urls_account.txt"),
            [encryptedUrl + "&other=" + id, favoriteUrl]);
        favorites.AddUrls(id, links);
        check(StickerCdn.Download(id, links, directory, null, (u, _) => u.AbsoluteUri == favoriteUrl ?
            gif : throw new Exception("错误地址")) != null, "只使用当前表情对应的应用收藏地址");
        var preview = new OriginalImages();
        preview.NoteSource(id, "", encryptedUrl, favoriteUrl);
        check(StickerCdn.Download(id, preview.Direct, directory, null, (u, _) => u.AbsoluteUri == favoriteUrl ?
            gif : throw new Exception("遗漏 thumb")) != null, "预览 thumb 的资源摘要命中时可作原图候选");
        check(StickerCdn.Download(id, preview.Direct, directory, null, (_, _) => png) == null,
            "下载响应即使来自 /275 也必须复核原图摘要");
        var xml = Path.Combine(temp.FullName, "message.xml");
        var json = Path.Combine(temp.FullName, "search.json");
        var hex = Convert.ToHexString(key);
        var plainUrl = "https://wxapp.tc.qq.com/262/20304/stodownload?m=" + pngId + "&filekey=test";
        File.WriteAllText(xml, $"<msg><emoji md5=\"{id.ToLowerInvariant()}\" aeskey=\"{hex}\" encrypturl=\"{plainUrl.Replace("&", "&amp;")}\" /></msg>");
        var message = StickerCdn.Load(xml);
        var recovered = StickerCdn.Download(id, message, directory, null, (uri, _) =>
            uri.AbsoluteUri == plainUrl ? encrypted : throw new Exception("XML 地址不符"));
        check(message.KeyCount == 1 && File.ReadAllBytes(recovered).SequenceEqual(gif),
            "消息 XML 的原图摘要与下载参数不同仍可还原");
        File.WriteAllBytes(json, JsonSerializer.SerializeToUtf8Bytes(new { searchEmoji = new {
            data = new[] { new { type = 2, albumEmoticon = new { md5 = id, encryptUrl = plainUrl, aesKey = hex } } }
        } }));
        var metadata = StickerCdn.Load(json);
        var merged = new StickerCdn();
        merged.Add(id, plainUrl);
        merged.Merge(metadata);
        check(StickerCdn.Download(id, merged, directory, null, (_, _) => encrypted) != null,
            "搜索 JSON 单图参数可补充已有的同一地址");
        File.WriteAllText(xml, $"<msg><emoji md5=\"{pngId}\" aeskey=\"{hex}\" /></msg>");
        var separate = StickerCdn.Load(xml);
        separate.Add(id, plainUrl);
        string reason = "";
        check(StickerCdn.Download(id, separate, directory, null, (_, _) => encrypted, msg => reason = msg) == null &&
            reason.Contains("缺少该表情"), "其他 MD5 的参数不用于当前表情");
        File.WriteAllText(xml, $"<msg><emoji md5=\"{id}\" aeskey=\"{hex}\" /></msg>");
        StickerCdn.Imported = StickerCdn.Load(xml);
        try
        {
            var live = new OriginalImages();
            live.NoteSource(id, "", plainUrl, "");
            string reports = "";
            var restoredFromXml = StickerCdn.Download(id, live.Direct, directory, s => reports += s, (_, _) => encrypted);
            check(File.ReadAllBytes(restoredFromXml).SequenceEqual(gif) && !reports.Contains(hex) &&
                !reports.Contains("filekey") && reports.Contains("单图解密成功"), "消息 XML 仅带参数，搜索页提供地址，日志不泄露参数");
        }
        finally { StickerCdn.Imported = new(); }
        File.WriteAllText(xml, "<!DOCTYPE msg [<!ENTITY e 'blocked'>]><msg>&e;</msg>");
        bool rejected = false;
        try { StickerCdn.Load(xml); } catch (System.Xml.XmlException) { rejected = true; }
        check(rejected, "XML 导入拒绝 DTD");
        foreach (var dbKey in new[] { "", Convert.ToHexString(RandomNumberGenerator.GetBytes(32)) })
        {
            var dbPath = Path.Combine(temp.FullName, "emoticon" + dbKey.Length + ".db");
            using (var db = new SqliteConnection("Pooling=False;Data Source=" + dbPath))
            {
                db.Open();
                using var cmd = db.CreateCommand();
                if (dbKey != "")
                {
                    cmd.CommandText = $"PRAGMA key = \"x'{dbKey}'\"";
                    cmd.ExecuteNonQuery();
                }
                cmd.CommandText = """
                  CREATE TABLE kNonStoreEmoticonTable(md5 TEXT,cdn_url TEXT,encrypt_url TEXT,aes_key TEXT);
                  CREATE TABLE kStoreEmoticonFilesTable(md5_ TEXT,url_ TEXT);
                  CREATE TABLE kFavEmoticonOrderTable(md5 TEXT);
                  CREATE TABLE kCustomEmoticonOrderTable(md5_ TEXT);
                  INSERT INTO kCustomEmoticonOrderTable VALUES($id);
                  INSERT INTO kNonStoreEmoticonTable VALUES($id,$url,$url,$key);
                  INSERT INTO kStoreEmoticonFilesTable VALUES($png,'https://mmbiz.qpic.cn/mmemoticon/test/0');
                  """;
                cmd.Parameters.AddWithValue("$id", id.ToLowerInvariant());
                cmd.Parameters.AddWithValue("$png", pngId);
                cmd.Parameters.AddWithValue("$url", url.Replace(id.ToLowerInvariant(), pngId));
                cmd.Parameters.AddWithValue("$key", Convert.ToHexString(key));
                cmd.ExecuteNonQuery();
            }
            var before = File.ReadAllBytes(dbPath);
            var catalog = StickerCdn.Load(dbPath, dbKey);
            var selected = StickerCdn.ReadDatabase(dbPath, dbKey, id);
            check(selected.Count == 1 && selected.KeyCount == 1, "仅加载本次收藏的记录，兼容大小写和字段后缀");
            check(StickerCdn.ReadDatabase(dbPath, dbKey, pngId).Count == 0, "商店表命中但未收藏时不视为已添加");
            var recovery = new FavoriteRecovery(new WxEmoticon(directory, directory), dbPath, dbKey);
            var favoritePath = recovery.Wait(id, _ => {}, default, directory, (_, _) => encrypted).GetAwaiter().GetResult();
            check(File.ReadAllBytes(favoritePath).SequenceEqual(gif), "从指定收藏库按目标还原并解码原图");
            var restored = StickerCdn.Download(id, catalog, directory, null, (_, _) => encrypted);
            check(catalog.Count == 2 && File.ReadAllBytes(restored).SequenceEqual(gif) &&
                File.ReadAllBytes(dbPath).SequenceEqual(before), (dbKey == "" ? "明文" : "加密") + "库只读导入并按单图参数恢复原始 GIF");
            check(StickerCdn.Download(pngId, catalog, directory, null, (_, _) => png) != null, "支持商店表情字段后缀");
            if (dbKey == "")
            {
                var callsForNew = 0;
                var pendingPng = recovery.Wait(pngId, _ => {}, default, directory, (_, _) => { callsForNew++; return png; });
                check(!pendingPng.IsCompleted && callsForNew == 0, "收藏同步前不下载商店同名条目");
                using (var writer = new SqliteConnection("Pooling=False;Data Source=" + dbPath))
                {
                    writer.Open();
                    using var add = writer.CreateCommand();
                    add.CommandText = "INSERT INTO kFavEmoticonOrderTable VALUES($png)";
                    add.Parameters.AddWithValue("$png", pngId.ToLowerInvariant());
                    add.ExecuteNonQuery();
                }
                var newPath = pendingPng.GetAwaiter().GetResult();
                check(callsForNew == 1 && File.ReadAllBytes(newPath).SequenceEqual(png), "只读重查识别后来加入的目标，仅下载一次");
                using var fixture = new SqliteConnection("Pooling=False;Data Source=" + dbPath);
                fixture.Open();
                using var removeOrder = fixture.CreateCommand();
                removeOrder.CommandText = "DROP TABLE kFavEmoticonOrderTable; DROP TABLE kCustomEmoticonOrderTable";
                removeOrder.ExecuteNonQuery();
                bool rejectedOrder = false;
                try { StickerCdn.ReadDatabase(dbPath, dbKey, id); }
                catch (InvalidDataException) { rejectedOrder = true; }
                check(rejectedOrder, "缺少收藏顺序表时拒绝作为实时收藏库");
            }
            if (dbKey.Length != 0)
            {
                bool failed = false;
                try { StickerCdn.Load(dbPath, new string('0', 64)); }
                catch (SqliteException) { failed = true; }
                check(failed, "加密数据库拒绝错误密钥");
            }
        }
        using var stop = new CancellationTokenSource();
        var delayed = new FavoriteRecovery(new WxEmoticon(directory, directory))
            .Wait(id, _ => {}, stop.Token, directory, (_, _) => throw new Exception("空收藏不联网"));
        stop.Cancel();
        try { delayed.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
        check(delayed.IsCanceled && !FavoriteRecovery.CanCopy(42, 42, stop.Token), "新任务取消旧等待且不允许写入");
        check(!FavoriteRecovery.CanCopy(42, 43, default) && !FavoriteRecovery.CanCopy(0, 0, default) &&
            FavoriteRecovery.CanCopy(42, 42, default), "仅在剪贴板未变化时允许延迟复制");
        var broken = "GIF89a-not-an-image"u8.ToArray();
        var badPath = Path.Combine(directory, "broken.gif");
        File.WriteAllBytes(badPath, broken);
        check(!FavoriteRecovery.Verified(badPath, Convert.ToHexString(MD5.HashData(broken))), "拒绝摘要匹配但无法解码的图");
        StickerCdn.Enabled = false;
        try { check(StickerCdn.Download(id, list, directory, null, (_, _) => throw new Exception()) == null, "关闭 CDN 后不联网"); }
        finally { StickerCdn.Enabled = true; }
    }
}
