using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Media.Imaging;
using StickerSearch;

// 只比较微信表情缓存中已交付的文件。不开数据库、不访问网络、不写剪贴板。
static class PreviewFiles
{
    static readonly Regex Digest = new("(?<![a-fA-F0-9])[a-fA-F0-9]{32}(?![a-fA-F0-9])");

    static string Describe(byte[] data)
    {
        string ext = StickerSource.Extension(data);
        if (ext == null) return "未识别";
        if (ext is ".webp" or ".wxgf") return ext;
        try
        {
            using var stream = new MemoryStream(data);
            var image = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            return $"{ext} {image.Frames.Count}帧";
        }
        catch (Exception e) when (e is FileFormatException or NotSupportedException or ArgumentException)
        { return "解码失败"; }
    }

    static Dictionary<string,StickerSource.Entry> WebImages()
    {
        var found = new Dictionary<string,StickerSource.Entry>();
        int skipped = 0;
        foreach (var entry in StickerSource.Candidates(StickerSource.Profiles))
        {
            try
            {
                var data = entry.Read();
                if (StickerSource.Extension(data) == null) continue;
                var hash = Convert.ToHexString(MD5.HashData(data));
                found[hash] = entry;
            }
            catch (IOException) { skipped++; }
        }
        Console.WriteLine($"网页表情缓存：{found.Count} 个不同图片摘要，读取失败 {skipped}");
        return found;
    }

    // 只在临时目录验证正常网页缓存的原图。构建内存对象，不改系统剪贴板。
    static string CheckGif(string id, byte[] data)
    {
        var dir = Directory.CreateTempSubdirectory("PreviewCheck-");
        try
        {
            var path = StickerSource.ByResource(id, StickerSource.Profiles, dir.FullName);
            if (path == null) return "按原图标识未取到";
            var clipboard = ClipboardService.CreateData(path, false, false);
            return clipboard.GetData("image/gif", false) is MemoryStream gif &&
                gif.ToArray().AsSpan().SequenceEqual(data) ? "内存剪贴板逐字节一致" : "内存剪贴板不匹配";
        }
        finally { dir.Delete(true); }
    }

    // 文件名只用于确定目标，逐文件比较完整摘要，覆盖无扩展名和异名副本。
    internal static Dictionary<string, string> MatchFiles(IEnumerable<string> files, HashSet<string> targets)
    {
        var matches = new Dictionary<string, string>();
        var hashes = new HashSet<string>();
        int read = 0, failed = 0;
        foreach (var file in files)
        {
            try
            {
                using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                string hash = Convert.ToHexString(MD5.HashData(stream));
                read++;
                hashes.Add(hash);
                if (targets.Contains(hash)) matches.TryAdd(hash, file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed++; }
        }
        Console.WriteLine($"原生整文件：读取 {read}，不同摘要 {hashes.Count}，目标命中 {matches.Count}/{targets.Count}，读取失败 {failed}");
        return matches;
    }

    internal static void Run(int seconds, string[] prefixes)
    {
        if (seconds is < 0 or > 300 || prefixes.Any(p => p.Length is < 8 or > 32 || !p.All(char.IsAsciiHexDigit)))
            throw new ArgumentException("时长 0 至 300 秒，可选原图 MD5 前缀至少 8 位");
        string root = OriginalImages.AccountRoot() ?? throw new DirectoryNotFoundException("未找到微信文件目录");
        var web = WebImages();
        var ids = new ConcurrentDictionary<string, byte>();
        foreach (var full in prefixes.Where(p => p.Length == 32)) ids.TryAdd(full.ToUpperInvariant(), 0);
        var sources = new List<(string Folder, string Name)>();
        foreach (var account in Directory.EnumerateDirectories(root))
        {
            sources.Add((Path.Combine(account, @"temp\SearchEmoticon"), "Search"));
            sources.Add((Path.Combine(account, @"business\emoticon\Temp"), "Temp"));
            sources.Add((Path.Combine(account, @"business\emoticon\Persist"), "Persist"));
            sources.Add((Path.Combine(account, @"business\emoticon\Thumb"), "Thumb"));
            sources.Add((Path.Combine(account, @"business\emoticon\ThumbStore"), "ThumbStore"));
            sources.Add((Path.Combine(account, @"business\emoticon\PersistStore"), "PersistStore"));
            string cache = Path.Combine(account, "cache");
            if (Directory.Exists(cache))
                foreach (var month in Directory.EnumerateDirectories(cache, "????-??"))
                    sources.Add((Path.Combine(month, "Emoticon"), "Month"));
        }
        var pending = new ConcurrentQueue<(string Id, FileStream File, DateTime Time)>();
        int missed = 0;
        void Capture(object sender, FileSystemEventArgs e)
        {
            var id = Digest.Match(Path.GetFileName(e.FullPath)).Value.ToUpperInvariant();
            if (id.Length == 0) return;
            ids.TryAdd(id, 0);
            try
            {
                var file = File.Open(e.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                pending.Enqueue((id, file, DateTime.Now));
            }
            catch (IOException) { Interlocked.Increment(ref missed); }
        }
        void Inspect(string id, FileStream file, string label)
        {
            var size = file.Length;
            if (size is < 12 or > 12000000) { Console.WriteLine($"{id[..8]} {label} 跳过 {size}B"); return; }
            var data = new byte[size];
            file.ReadExactly(data);
            string actual = Convert.ToHexString(MD5.HashData(data));
            Console.WriteLine($"{id[..8]} {label} {data.Length}B {Describe(data)} {actual[..8]} {(actual == id ? "一致" : "不同")}");
        }
        if (seconds > 0)
        {
            var watchers = new List<FileSystemWatcher>();
            foreach (var source in sources.Where(s => s.Name == "Temp" && Directory.Exists(s.Folder)))
            {
                var watcher = new FileSystemWatcher(source.Folder) { IncludeSubdirectories = true };
                watcher.Created += Capture;
                watcher.Error += (_, _) => Console.WriteLine("文件通知丢失，本次观察不完整");
                watcher.EnableRaisingEvents = true;
                watchers.Add(watcher);
            }
            Console.WriteLine($"开始 {DateTime.Now:HH:mm:ss}，观察 {seconds} 秒，Temp 目录 {watchers.Count} 个");
            void Drain()
            {
                while (pending.TryPeek(out var item) && (DateTime.Now - item.Time).TotalMilliseconds >= 250)
                {
                    pending.TryDequeue(out _);
                    using (item.File) Inspect(item.Id, item.File, $"Temp {item.Time:HH:mm:ss.fff}");
                }
            }
            for (int i = 0; i < seconds * 10; i++) { Thread.Sleep(100); Drain(); }
            foreach (var watcher in watchers) watcher.Dispose();
            Thread.Sleep(300);
            Drain();
            Console.WriteLine($"Temp 未能打开 {missed} 个");
        }
        // 关闭搜索面板后微信会删除整个 SearchEmoticon 目录，结束时重新枚举。
        static string[] Snapshot(string folder)
        {
            try { return Directory.GetFiles(folder, "*", new EnumerationOptions {
                RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false
            }); }
            catch (DirectoryNotFoundException) { return []; }
        }
        var snapshot = sources.SelectMany(s => Snapshot(s.Folder).Select(file => (File: file, s.Name))).ToArray();
        foreach (var (file, name) in snapshot)
        {
            string id = Digest.Match(Path.GetFileName(file)).Value.ToUpperInvariant();
            if (id.Length == 0 || !(ids.ContainsKey(id) || prefixes.Any(p => id.StartsWith(p, StringComparison.OrdinalIgnoreCase))
                || (seconds == 0 && prefixes.Length == 0 && name == "Search"))) continue;
            ids.TryAdd(id, 0);
            try
            {
                using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                Inspect(id, stream, name + (file.EndsWith(".thumb") ? ".thumb" : ""));
            }
            catch (IOException) { Console.WriteLine($"{id[..8]} {name} 读取失败"); }
        }
        if (seconds == 0 && prefixes.Length > 0)
        {
            foreach (var prefix in prefixes)
            {
                int count = ids.Keys.Count(id => id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
                if (count != 1) Console.WriteLine($"{prefix[..8]} 对应 {count} 个完整标识，无法唯一确定目标");
            }
            var matches = MatchFiles(snapshot.Select(s => s.File), ids.Keys.ToHashSet());
            foreach (var (id, file) in matches)
                Console.WriteLine($"{id[..8]} 原生整文件命中 {snapshot.First(s => s.File == file).Name}");
        }
        var after = seconds == 0 ? web : WebImages();
        foreach (var id in ids.Keys.Order())
        {
            string result = web.ContainsKey(id) ? "观察前存在，现已失效" : "未命中";
            if (after.TryGetValue(id, out var entry))
            {
                try
                {
                    var data = entry.Read();
                    if (Convert.ToHexString(MD5.HashData(data)) != id) result = "缓存已变化";
                    else
                    {
                        string format = Describe(data);
                        result = $"{(web.ContainsKey(id) ? "已有" : "新增")} {data.Length}B {format} {(entry.Resource == id ? "同标识" : "异标识")}";
                        if (format.StartsWith(".gif")) result += " " + CheckGif(id, data);
                    }
                }
                catch (IOException) { result = "复读失败"; }
            }
            Console.WriteLine($"{id[..8]} 网页原图：{result}");
        }
    }
}
