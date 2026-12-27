using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using StickerSearch;

static class StickerFileTest
{
    internal static void Run(DirectoryInfo temp, byte[] gif, byte[] png, Action<bool,string> check)
    {
        int reads = 0;
        StickerSearch.Program.VerifyCopy("sample.gif", () => ++reads switch
        {
            1 => throw new System.Runtime.InteropServices.COMException("busy", unchecked((int)0x800401D0)),
            2 => new(),
            _ => new() { "SAMPLE.GIF" }
        }).GetAwaiter().GetResult();
        check(reads == 3, "剪贴板忙和列表暂空时只重读，核对 Windows 文件路径");
        bool different = false;
        try { StickerSearch.Program.VerifyCopy("sample.gif", () => new() { "other.gif" }).GetAwaiter().GetResult(); }
        catch (InvalidOperationException) { different = true; }
        check(different, "剪贴板已变成其他文件时不报告成功");
        var root = temp.CreateSubdirectory("SourceTest");
        var output = Path.Combine(root.FullName, "out");
        var id = Convert.ToHexString(MD5.HashData(gif));
        var pngId = Convert.ToHexString(MD5.HashData(png));
        var target = root.CreateSubdirectory(@"user\business\emoticon\Persist\" + id[..2]);
        var path = Path.Combine(target.FullName,id);
        byte[] testKey = RandomNumberGenerator.GetBytes(16);
        using var aes = Aes.Create();
        aes.Key = testKey;
        aes.IV = testKey;
        using var transform = aes.CreateEncryptor();
        var encrypted = transform.TransformFinalBlock(gif, 0, gif.Length);
        File.WriteAllBytes(path, encrypted);
        try
        {
            string Find() => OriginalImages.Lookup(root.FullName,id,null,null,output);
            check(Find() == null && !Directory.Exists(output),"未提供密钥时跳过加密文件，不写出密文");
            string error = "";
            OriginalImages.Lookup(root.FullName, id, null, null, output, failure: message => error = message);
            check(error.Contains("未设置"), "提示缺少文件密钥");
            bool invalid = false;
            try { StickerFiles.SetKey(new string('Z',32)); }
            catch (ArgumentException) { invalid = true; }
            check(invalid, "拒绝无效的十六进制输入");
            StickerFiles.SetKey(Convert.ToHexString(RandomNumberGenerator.GetBytes(16)));
            check(Find()==null, "错误测试密钥不产生文件");
            StickerFiles.SetKey(Convert.ToHexString(testKey));
            check(StickerFiles.DecryptPersist(encrypted, pngId)==null &&
                StickerFiles.DecryptPersist(encrypted[..^1],id)==null, "拒绝摘要不符及截断的缓存");
            string plain = Find();
            check(plain!=null && File.ReadAllBytes(plain).SequenceEqual(gif) && StickerSource.FrameCount(plain)==2,
                "Persist 测试密文按文件独立解密，完整还原两帧 GIF");
            check(Find()==plain && File.ReadAllBytes(path).SequenceEqual(encrypted),"重复读取不修改缓存，不沿用上次解密状态");
            var zero = aes.EncryptCbc(gif, new byte[16], PaddingMode.PKCS7);
            check(StickerFiles.DecryptPersist(zero, id).SequenceEqual(gif), "零 IV 表情可完整还原");
            check(StickerFiles.DecryptPersist(encrypted, pngId, m => error = m) == null && error.Contains("MD5"),
                "正确填充不能替代原图 MD5");
            var bad = encrypted.ToArray();
            bad[^17] ^= 0x80;
            check(StickerFiles.DecryptPersist(bad, id, m => error = m) == null && error.Contains("填充"),
                "损坏的填充单独提示");
            var month = root.CreateSubdirectory(@"user\cache\2026-12\Emoticon\" + id[..2]);
            var monthly = Path.Combine(month.FullName, id);
            File.WriteAllBytes(monthly, encrypted);
            File.Delete(path);
            check(Find() == plain, "仅月度缓存存在时按原图摘要解密");
            File.Move(monthly, monthly + ".thumb");
            check(Find() == null, "不把月度缩略图当作原图");
            File.WriteAllBytes(monthly, zero);
            File.WriteAllBytes(path, bad);
            check(Find() == plain, "Persist 损坏时可读取另一份月度缓存");
            File.WriteAllBytes(path, encrypted);
            File.WriteAllBytes(monthly, encrypted);
            StickerFiles.SetKey("");
            check(Find()==null,"清除密钥后不再解密");
            int notices = 0;
            OriginalImages.Lookup(root.FullName, id, null, m => { if (m.Contains("未设置")) notices++; }, output);
            check(notices == 1, "相同密文不重复尝试");
            string pngPath = Path.Combine(root.CreateSubdirectory(@"user\business\emoticon\Persist\"+pngId[..2]).FullName,pngId);
            File.WriteAllBytes(pngPath,png);
            var plainPng = OriginalImages.Lookup(root.FullName,pngId,null,null,output);
            check(plainPng!=null && File.ReadAllBytes(plainPng).SequenceEqual(png),"可校验的静态 PNG 原图直接通过");
            var folder = root.CreateSubdirectory("emoticon_export");
            File.WriteAllText(Path.Combine(folder.FullName, "manifest.json"), "{}");
            check(StickerFiles.ParserFolder(root.CreateSubdirectory(@"dist\v24").FullName) == folder.FullName,
                "发布目录可定位项目根目录的 Parser 导出");
            var file = Path.Combine(folder.CreateSubdirectory(@"store\测试").FullName,"走路.gif");
            File.WriteAllBytes(file,gif);
            File.WriteAllBytes(Path.Combine(folder.FullName,"001.png"),png);
            check(StickerFiles.IndexFolder(folder.FullName)==2,"兼容标题、序号和子目录");
            var independent = Path.Combine(root.FullName,"library-out");
            var result = StickerSource.Resolve(new StickerRef(id,null),root.FullName,independent,originalOnly:true);
            check(result is { Thumbnail:false } && File.ReadAllBytes(result.Value.Path).SequenceEqual(gif),
                "严格原图模式凭内容匹配已导出的 GIF");
            File.WriteAllBytes(file,png);
            check(StickerFiles.FromFolder(id,independent,null)==null,"导出文件内容被替换后拒绝复用");
            foreach (string type in new[] { ".webp", ".wxgf" })
            {
                byte[] raw = type == ".webp" ? "RIFF1234WEBPVP8 "u8.ToArray() : "wxgf0123456789ab"u8.ToArray();
                string digest = Convert.ToHexString(MD5.HashData(raw));
                var saved = StickerFiles.SaveOriginal(raw, digest, independent, null);
                var data = ClipboardService.CreateData(saved, false);
                check(saved.EndsWith(type) && File.ReadAllBytes(saved).SequenceEqual(raw) &&
                    data.GetDataPresent("FileDrop", false) && data.GetDataPresent("image/webp",false) == (type == ".webp"),
                    type + " 已校验原文件保持字节不变，无需系统解码器");
            }
        }
        finally
        {
            StickerFiles.SetKey("");
            StickerFiles.IndexFolder(root.CreateSubdirectory("empty").FullName);
        }
    }
}
