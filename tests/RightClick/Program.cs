using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using StickerSearch;

class RightClickSmoke
{
    static BitmapSource Tile(int color) => BitmapSource.Create(96, 96, 96, 96,
        PixelFormats.Bgr32, null, Enumerable.Repeat(color, 96 * 96).ToArray(), 96 * 4);

    static void Check(bool ok, string condition)
    {
        if (!ok) throw new Exception(condition);
        Console.WriteLine("PASS " + condition);
    }

    [STAThread]
    static void Main(string[] args)
    {
        if (args is ["--probe-preview", var seconds, ..])
        {
            PreviewFiles.Run(int.Parse(seconds), args[2..]);
            return;
        }
        if (args is ["--verify-recovery", var exportedImage, var manifest])
        {
            var bytes = File.ReadAllBytes(exportedImage);
            var targetId = Convert.ToHexString(System.Security.Cryptography.MD5.HashData(bytes));
            var sandbox = Directory.CreateTempSubdirectory("FavoriteRecovery-");
            try
            {
                var local = new FavoriteRecovery(WxEmoticon.Local);
                var localPath = local.Wait(targetId, Console.WriteLine, default, sandbox.FullName,
                    (_, _) => throw new Exception("离线测试不得联网")).GetAwaiter().GetResult();
                Check(localPath != null && File.ReadAllBytes(localPath).SequenceEqual(bytes), "直接从本机收藏导出找回原图");
                var inbox = sandbox.CreateSubdirectory("inbox");
                var isolated = new FavoriteRecovery(new WxEmoticon(sandbox.FullName, inbox.FullName));
                var pending = isolated.Wait(targetId, Console.WriteLine, default, inbox.FullName);
                Check(!pending.IsCompleted, "未更新清单时仍在等候");
                File.WriteAllLines(Path.Combine(inbox.FullName, "emoticon_urls.txt"),
                    File.ReadLines(manifest).Where(line => line.Contains(targetId, StringComparison.OrdinalIgnoreCase)));
                var acquired = pending.GetAwaiter().GetResult();
                Check(acquired != null && File.ReadAllBytes(acquired).SequenceEqual(bytes), "清单更新后从腾讯 CDN 找回相同字节");
                Check(OutputProbe.VerifyClipboard(ClipboardService.CreateData(acquired, false, false), targetId), "内存剪贴板与原图一致");
            }
            finally { sandbox.Delete(true); }
            return;
        }
        if (args is ["--verify-favorites", var sampleFolder])
        {
            var dir = Directory.CreateTempSubdirectory("FavoritesTest-");
            StickerCdn.Enabled = false;
            try
            {
                int count = 0, rejected = 0;
                foreach (var favorite in Directory.EnumerateFiles(sampleFolder, "*", SearchOption.AllDirectories))
                {
                    var name = Path.GetFileNameWithoutExtension(favorite);
                    if (name.Length != 32 || !name.All(char.IsAsciiHexDigit)) continue;
                    var id = name.ToUpperInvariant();
                    var result = StickerSource.Resolve(new StickerRef(id, null), output:dir.FullName, originalOnly:true);
                    var bytes = File.ReadAllBytes(favorite);
                    try
                    {
                        using var stream = new MemoryStream(bytes);
                        _ = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.Count;
                    }
                    catch (NotSupportedException)
                    {
                        Check(result == null, $"拒绝无法解码的收藏文件 {id[..8]}");
                        rejected++;
                        continue;
                    }
                    Check(result is { Thumbnail:false } &&
                        File.ReadAllBytes(result.Value.Path).SequenceEqual(bytes), $"离线原图 {id[..8]} 逐字节一致");
                    var data = ClipboardService.CreateData(result.Value.Path, false, false);
                    if (result.Value.Path.EndsWith(".gif"))
                        Check(OutputProbe.VerifyClipboard(data, id), "剪贴板对象含完整 GIF");
                    count++;
                }
                Check(count > 0, $"已核验 {count} 张收藏原图，拒绝 {rejected} 个无法解码的文件");
            }
            finally { dir.Delete(true); }
            return;
        }
        if (args is ["--verify-cdn", var md5])
        {
            var dir = Directory.CreateTempSubdirectory("CdnTest-");
            try
            {
                var path = StickerSource.FromCdn(md5.ToUpperInvariant(), null, dir.FullName, Console.WriteLine);
                if (path == null) Console.WriteLine("未取得匹配原图");
                Environment.ExitCode = path != null && OutputProbe.Verify(File.ReadAllBytes(path), md5, "腾讯 CDN") ? 0 : 1;
            }
            finally { dir.Delete(true); }
            return;
        }
        if (args is ["--verify-persist", var cache, ..] && args.Length <= 3)
        {
            Environment.ExitCode = OutputProbe.VerifyPersist(cache, args.ElementAtOrDefault(2)) ? 0 : 1;
            return;
        }
        if (args is ["--verify-export", var directory, var original])
        {
            var bytes = File.ReadAllBytes(original);
            var digest = Convert.ToHexString(System.Security.Cryptography.MD5.HashData(bytes));
            var outputDir = Directory.CreateTempSubdirectory("ExportCheck-");
            try
            {
                StickerFiles.IndexFolder(directory);
                var result = StickerFiles.FromFolder(digest, outputDir.FullName, Console.WriteLine);
                Check(result != null && File.ReadAllBytes(result).SequenceEqual(bytes), "导出原图逐字节一致");
            }
            finally { outputDir.Delete(true); }
            return;
        }
        if (args is ["--verify-output", var expected, var file])
        {
            Environment.ExitCode = OutputProbe.Verify(File.ReadAllBytes(file), expected, "文件") ? 0 : 1;
            return;
        }
        if (args is ["--verify-clipboard", var target])
        {
            Environment.ExitCode = OutputProbe.VerifyClipboard(System.Windows.Clipboard.GetDataObject(), target) ? 0 : 1;
            return;
        }
        if (args is ["--sample", var sample])
        {
            var id = Path.GetFileName(sample).ToUpperInvariant();
            var bytes = File.ReadAllBytes(sample);
            Check(id.Length == 32 && id.All(char.IsAsciiHexDigit), "样本文件名是原图摘要");
            Check(StickerFiles.DecryptPersist(bytes,id)==null && StickerFiles.SaveOriginal(bytes,id,null,null)==null,
                "无密钥时不把加密缓存当作原图");
            return;
        }
        PreviewTest.Run(Check);
        Check(WeixinPanel.IsSticker("sticker-item hover") && WeixinPanel.IsSticker("active sticker-item") &&
            !WeixinPanel.IsSticker("sticker-item-image"), "识别带悬停状态的表情，不选中内部图片");
        Check(WeixinPanel.IsSearchPage("weixin://resourceid/SearchEmotion/app.html?version=1") &&
              WeixinPanel.IsSearchPage("weixin://resourceid/searchemotion/app.html#home") &&
              !WeixinPanel.IsSearchPage("weixin://resourceid/Other/app.html") &&
              !WeixinPanel.IsSearchPage("https://example.org/SearchEmotion/app.html"),
              "只识别微信原生表情搜索页，允许查询参数与页面锚点");
        var temp = Directory.CreateTempSubdirectory("StickerTest-");
        try
        {
            var folder = temp.CreateSubdirectory(@"multitab_test\Cache\Cache_Data").FullName;
            var output = Path.Combine(temp.FullName, "out");
            var red = Tile(0xff0000);
            var blue = Tile(0x0000ff);
            var index = new byte[8192 + 256 * 3];
            byte[] AddFile(int id, BitmapEncoder encoder, BitmapSource sample)
            {
                encoder.Frames.Add(BitmapFrame.Create(sample));
                if (encoder is GifBitmapEncoder) encoder.Frames.Add(BitmapFrame.Create(Tile(0xff00ff)));
                using var buffer = new MemoryStream();
                encoder.Save(buffer);
                var bytes = buffer.ToArray();
                File.WriteAllBytes(Path.Combine(folder, $"f_{id:x6}"), bytes);
                int start = 8192 + 256 * id;
                BitConverter.GetBytes(bytes.Length).CopyTo(index, start + 44);
                BitConverter.GetBytes(0x80000000u + id).CopyTo(index, start + 60);
                Encoding.ASCII.GetBytes("https://mmbiz.qpic.cn/mmemoticon/test/0").CopyTo(index, start + 96);
                return bytes;
            }
            var gif = AddFile(0, new GifBitmapEncoder(), red);
            var png = AddFile(1, new PngBitmapEncoder(), blue);
            StickerFileTest.Run(temp,gif,png,Check);
            CdnTest.Run(temp, gif, png, Check);
            var gifId = Convert.ToHexString(System.Security.Cryptography.MD5.HashData(gif));
            var decoy = Path.Combine(temp.FullName, gifId + ".thumb");
            File.WriteAllBytes(decoy, png);
            var unnamed = Path.Combine(folder, "f_000000");
            var matches = PreviewFiles.MatchFiles([decoy, unnamed], [gifId, new string('0', 32)]);
            Check(matches.Count == 1 && matches[gifId] == unnamed, "整文件比对找到异名 GIF，排除同名缩略图和缺失目标");
            var requested = new StickerGif(gifId);
            requested.Match([0, 99, ..gif[..^1]]);
            Check(requested.Bytes == null && requested.Partial == 1,"未找到完整结束标记时不输出 GIF");
            requested.Match([..png,..gif,7,8,9]);
            Check(requested.Bytes.SequenceEqual(gif),"核对原图摘要后只返回精确的原始多帧 GIF 字节");
            var wrong = new StickerGif(new string('A',32));
            wrong.Match(gif);
            Check(wrong.Complete == 1 && wrong.Bytes == null, "拒绝其他格子的有效 GIF");
            var early = new StickerList();
            early.Read([23,24,..gif,12,34]);
            string[] labelSet = ["一","二","三"];
            var stamp = DateTime.UtcNow;
            var initial = new SearchGrid(null, 5,[1],stamp,labelSet,early,0);
            var after = new SearchGrid(initial, 5,[1],stamp,labelSet,new(),700);
            Check(initial.AwaitingImages(600) && !initial.AwaitingImages(8300) &&
                after.Originals.Verified[gifId].SequenceEqual(gif), "先到的 GIF 可以在页面加载后按原图摘要复用，等待有上限");
            Check(new SearchGrid(after,5,[2],stamp,labelSet,new(),900).Originals.Verified.Count==0,
                "切换搜索文档清空未选中的页内 GIF");
            var emptyStart = new SearchGrid(null, 5,[1],stamp,labelSet,new(),0);
            var lateImage = new SearchGrid(emptyStart, 5,[1],stamp,labelSet,early,500);
            Check(emptyStart.LoadingImages(200) && !emptyStart.AwaitingImages(200) &&
                !emptyStart.LoadingImages(8100) && lateImage.Originals.Verified[gifId].SequenceEqual(gif),
                "右键早于原文件时可等到随后到达的同页 GIF");
            var images = new OriginalImages();
            string row = "{\"id\":\"" + gifId + "\",\"src\":\"data:image/gif;base64,"+Convert.ToBase64String(gif)+"\"}";
            images.Read(Encoding.UTF8.GetBytes(row));
            Check(images.Verified[gifId].SequenceEqual(gif), "内嵌 GIF 字节与搜索结果摘要完全一致");
            var wide = new OriginalImages();
            wide.Read(Encoding.Unicode.GetBytes(row.Replace("\"","\\\"")));
            Check(wide.Verified[gifId].SequenceEqual(gif),"兼容转义的 UTF-16 表情图片回调");
            var incorrect = new OriginalImages();
            incorrect.Read(Encoding.UTF8.GetBytes(row.Replace(gifId,new string('A',32))));
            incorrect.Read(Encoding.UTF8.GetBytes(row[..^12]));
            Check(!incorrect.Verified.ContainsKey(new string('A',32)) &&
                StickerSource.Resolve(new StickerRef(new string('A',32),null),temp.FullName,output,sources:incorrect) == null,
                "校验不匹配的图片回调不能命中该原图");
            var isolated = new OriginalImages();
            isolated.Read(Encoding.UTF8.GetBytes(row[..^12]));
            Check(isolated.Verified.Count == 0, "截断的内嵌 GIF 不收录");
            isolated.Read(Encoding.ASCII.GetBytes("data:image/png;base64,"+Convert.ToBase64String(gif)+"\""));
            Check(isolated.Verified[gifId].SequenceEqual(gif),"即使 MIME 被标为 PNG 也按原始 GIF 摘要核对");
            string url = $"http://wxapp.tc.qq.com/270/20304/stodownload?m={gifId.ToLowerInvariant()}&filekey=test";
            Encoding.ASCII.GetBytes(url).CopyTo(index, 8192 + 96);
            File.WriteAllBytes(Path.Combine(folder, "data_1"), index);
            Check(StickerIdentity.FromUrl($"background-image: url(\"{url}\")") == gifId &&
                StickerIdentity.FromUrl(url.Replace("wxapp.tc.qq.com", "invalid.example")) == null,
                "只从表情下载地址读取图片标识");
            Check(StickerIdentity.FromUrl($"1/0/{url}") == gifId &&
                StickerIdentity.FromUrl($"https://example.org/?redirect={url}") == null &&
                StickerIdentity.FromUrl(gifId) == null, "拒绝嵌套地址和无上下文的摘要");
            var exactGif = StickerSource.ByResource(gifId, temp.FullName, output);
            Check(exactGif != null && File.ReadAllBytes(exactGif).SequenceEqual(gif), "按标识直接读取并校验 GIF");
            CdpTest.Run(url.Split('&')[0], temp.FullName, output, gif, Check).GetAwaiter().GetResult();
            Check(StickerIdentity.FromUrl("https://mmbiz.qpic.cn/mmemoticon/Abc_DEF/0") == "qpic:Abc_DEF",
                "保留表情 CDN 路径的大小写");

            var path = exactGif;
            Check(StickerSource.Describe(path) == "GIF 动图（2 帧）", "按实际帧数标记动图");
            var single = new GifBitmapEncoder();
            var pixels = Enumerable.Range(0,96*96).Select(i => (i * 1234567) & 0xffffff).ToArray();
            single.Frames.Add(BitmapFrame.Create(BitmapSource.Create(96, 96, 96, 96,
                PixelFormats.Bgr32, null, pixels, 96 * 4)));
            var still = Path.Combine(temp.FullName, "still.gif");
            using (var stream = File.Create(still)) single.Save(stream);
            Check(StickerSource.Describe(still) == "静态 GIF（1 帧）" &&
                ClipboardService.CreateData(still, false, false).ContainsImage(), "单帧 GIF 保留静态图片格式");
            var animated = ClipboardService.CreateData(path, false, includeGifPreview: false);
            Check(!animated.ContainsImage() && !animated.GetDataPresent("PNG") &&
                animated.GetFileDropList()[0] == path &&
                ((MemoryStream)animated.GetData("image/gif")).ToArray().SequenceEqual(gif),
                "动图保留 GIF 字节和文件，不提供静态首帧");
            var data = ClipboardService.CreateData(path, false);
            var only = ClipboardService.CreateData(path, true);
            Check(data.ContainsImage() && data.GetDataPresent("image/gif") && data.GetDataPresent("PNG"),
                "内存剪贴板包含 GIF、PNG 和位图");
            Check(only.GetFileDropList()[0] == path && !only.ContainsImage(), "仅复制文件");
            Check(OutputProbe.VerifyClipboard(data, gifId.ToLowerInvariant()), "核对剪贴板原始 GIF，忽略静态预览");
            var preview = new System.Windows.DataObject();
            preview.SetData("PNG", data.GetData("PNG"), false);
            preview.SetText("weixin://example/1");
            Check(!OutputProbe.VerifyClipboard(preview, gifId), "仅 PNG 首帧和宿主地址不能替代 GIF 原图");
            Check(!OutputProbe.VerifyClipboard(only, gifId), "不自动打开剪贴板中的文件路径");
            var other = StickerSource.ByResource("qpic:test", temp.FullName, output);
            Check(StickerSource.Resolve(new StickerRef("missing","qpic:test",gifId),temp.FullName,output,originalOnly:true)==null &&
                StickerSource.Resolve(new StickerRef(gifId,"qpic:test"),temp.FullName,output,originalOnly:true)==(exactGif,false),
                "原图模式拒绝静态和动态缩略图，保留原始 GIF");
            string cacheKey = new string('C',32);
            var cacheDir = temp.CreateSubdirectory(@"account\temp\SearchEmoticon\CC");
            var candidate = Path.Combine(cacheDir.FullName,cacheKey);
            File.WriteAllBytes(candidate, png);
            Check(OriginalImages.Lookup(temp.FullName,gifId,cacheKey,null)==null,"缓存名称一致但内容不同不采用");
            string nativeReport = "";
            var downloadId = Convert.ToHexString(System.Security.Cryptography.MD5.HashData(png));
            Check(OriginalImages.Lookup(temp.FullName, gifId, cacheKey, s => nativeReport=s, output,downloadId)==null &&
                nativeReport.Contains("文件摘要与加密资源标识一致"), "能核对下载资源，但其摘要不能代替原图摘要");
            File.WriteAllBytes(candidate,gif);
            Check(OriginalImages.Lookup(temp.FullName,gifId,cacheKey,null,output)==exactGif,"原图地址摘要定位到的文件仍校验文件字节");
            Check(StickerSource.Resolve(new StickerRef(gifId, "qpic:test"), temp.FullName, output) == (exactGif, false)
               && StickerSource.Resolve(new StickerRef("missing", "qpic:test"), temp.FullName, output) == (other, true),
               "原图优先，专辑缺少原图时明确标记展示图");
            Check(StickerSource.Resolve(new StickerRef("qpic:test", null, gifId), temp.FullName, output) == (exactGif, true) &&
                StickerSource.Resolve(new StickerRef("missing", "qpic:test", gifId), temp.FullName, output) == (exactGif, true),
                "多帧动态预览优先于静态原图和静态展示图");
            Check(StickerSource.Resolve(new StickerRef(gifId, null, "qpic:test"), temp.FullName, output) == (exactGif, false) &&
                StickerSource.Resolve(new StickerRef("qpic:test", null, "missing"), temp.FullName, output) == (other, false),
                "多帧原图优先，动态候选不可用仍复制原图");
            Check(other != null && File.ReadAllBytes(other).SequenceEqual(png), "按 CDN 路径精确取图");
            Check(StickerSource.ByResource("qpic:Test", temp.FullName, output) == null, "资源路径不混用大小写");
            var one = File.ReadAllBytes(still);
            File.WriteAllBytes(Path.Combine(folder, "f_000002"), one);
            int third = 8192 + 256 * 2;
            BitConverter.GetBytes(one.Length).CopyTo(index, third + 44);
            BitConverter.GetBytes(0x80000002u).CopyTo(index, third + 60);
            Encoding.ASCII.GetBytes("https://mmbiz.qpic.cn/mmemoticon/single/0").CopyTo(index, third + 96);
            File.WriteAllBytes(Path.Combine(folder, "data_1"), index);
            Check(StickerSource.ByResource("qpic:single",temp.FullName,output) != null &&
                StickerSource.Resolve(new StickerRef("qpic:test", null, "qpic:single"),temp.FullName,output) == (other,false),
                "动态地址返回单帧 GIF 时保留静态原图");
            var offline = Path.Combine(temp.FullName,"no-profiles");
            Check(StickerSource.Resolve(new StickerRef(gifId,null), offline,output,originalOnly:true) == (exactGif,false),
                "重启后无需原搜索缓存也能按摘要找到 GIF");
            File.WriteAllBytes(exactGif, png);
            Check(StickerSource.Resolve(new StickerRef(gifId,null),offline,output,originalOnly:true) == null,
                "已保存的 GIF 内容变更后拒绝复用");
            Check(File.ReadAllBytes(StickerSource.ByResource(gifId, temp.FullName, output)).SequenceEqual(gif),
                "输出副本被替换后仍然复制正确原文件");
            Check(StickerSource.ByResource("qpic:missing", temp.FullName, output) == null, "不存在的标识不会复制其他图片");
            File.WriteAllBytes(Path.Combine(folder, "f_000000"), new byte[gif.Length]);
            Check(StickerSource.ByResource(gifId, temp.FullName, output) == null, "拒绝被覆盖的缓存");
        }
        finally { temp.Delete(true); }
        TrayMenuTest.Run(Check);
    }
}
