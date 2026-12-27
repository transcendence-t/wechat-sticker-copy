using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using StickerSearch;

static class PreviewTest
{
    public static void Run(Action<bool, string> check)
    {
        const string a = "0123456789abcdef0123456789abcdef", b = "fedcba9876543210fedcba9876543210";
        string Row(string id, string x = "132.599609375") =>
            "{\"md5\":\"" + id + "\",\"productId\":\"\",\"thumb\":\"test\",\"offsetX\":" + x + ",\"offsetY\":32.570281982421875}";
        Dictionary<PreviewRecord, int> Parse(string text)
        {
            var rows = new Dictionary<PreviewRecord, int>();
            PreviewRecord.Count(Encoding.ASCII.GetBytes(text), rows);
            return rows;
        }
        var viewport = new Rect(-600, 100, 540, 480);
        var tile = new Rect(-480, 156, 92, 92);
        string Fresh(string left, string right) => PreviewRecord.Fresh(Parse(left), Parse(right), tile, viewport, 1.25);
        check(Fresh("", Row(a)) == a.ToUpperInvariant(), "按 125% 缩放及负屏幕坐标匹配表情");
        check(Fresh(Row(a), Row(a)) == null && Fresh(Row(a), Row(a) + Row(b)) == b.ToUpperInvariant(),
            "忽略旧预览，同位置的新表情独立匹配");
        check(Fresh("", Row(a) + Row(b)) == null && Fresh("", Row(a, "213.0043")) == null,
            "拒绝同格多图及相邻格预览");
        check(Fresh(Row(a), Row(a) + Row(a)) == a.ToUpperInvariant(), "允许再次预览同一表情");
        check(Parse(Row(a)[..^1] + Row(a).Replace("productId","other") + Row("invalid") + Row(a, "NaN")).Count == 0,
            "拒绝截断、字段错误和无效位置");
        var second = new Rect(-457, 163, 91, 91);
        var third = new Rect(-343, 163, 91, 91);
        var initial = Parse(Row(a));
        var later = Parse(Row(a) + Row(b, "213.0043487548828"));
        check(PreviewRecord.Fresh(new(), initial, second, viewport, 1.25 / 0.88) == a.ToUpperInvariant() &&
              PreviewRecord.Fresh(initial, later, third, viewport, 1.25 / 0.88) == b.ToUpperInvariant() &&
              PreviewRecord.Fresh(initial, later, second, viewport, 1.25 / 0.88) == null,
              "本机第 2、3 格实际坐标和连续预览，上一格不可复用");
        var bytes = Encoding.ASCII.GetBytes(new string(' ', 5000) + Row(a));
        var combined = new Dictionary<PreviewRecord,int>();
        var split = Array.IndexOf(bytes, (byte)'X');
        PreviewRecord.Count(bytes.AsSpan(0, split), combined, 0, split - 128);
        PreviewRecord.Count(bytes.AsSpan(split - 4224), combined, 4096);
        check(combined.Count == 1 && combined[new PreviewRecord(a.ToUpperInvariant(),132.599609375,32.570281982421875)] == 1,
            "分块边界的预览只计一次");
        const string qpic = "http://mmbiz.qpic.cn/mmemoticon/Test_A/0?wx_fmt=png";
        const string thumb = "https://wxapp.tc.qq.com/275/20304/stodownload?m=" + b + "&test=1";
        check(Parse(Row(a).Replace("test",qpic)).ContainsKey(new PreviewRecord(a.ToUpperInvariant(),
            132.599609375,32.570281982421875,"qpic:Test_A")), "专辑预览保留独立 CDN 路径");
        var origins = new OriginalImages();
        var sample = Row(a).Replace("\"thumb\":\"test\"", "\"url\":\"\",\"encryptUrl\":\""+thumb+"\",\"thumb\":\""+qpic+"\"");
        PreviewRecord.Count(Encoding.UTF8.GetBytes(sample), new(), images:origins);
        check(origins.Sources[a.ToUpperInvariant()].EncryptedId == b.ToUpperInvariant() &&
            origins.Sources[a.ToUpperInvariant()].Summary == "直链 空，加密资源 wxapp.tc.qq.com/275/20304/stodownload，展示图 mmbiz.qpic.cn/mmemoticon/…" &&
            OriginalImages.Origin("https://example.org/?secret=1")=="其他网络地址",
            "按表情标识区分来源，日志不含完整链接与查询参数");
        var json = System.Text.Json.JsonSerializer.Serialize(new { searchEmoji = new { data = new[] {
            new {type=2,albumEmoticon=new { meaning="甲", md5=a, thumb,albumBaseInfo=new { productId="1",productName="蓝"}}},
            new {type=2,albumEmoticon=new { meaning="乙", md5=b, thumb=qpic,albumBaseInfo=new { productId="1",productName="蓝"}}},
            new {type=2,albumEmoticon=new { meaning="丙", md5=b, thumb,albumBaseInfo=new { productId="1",productName="蓝"}}}
        }}});
        var page = new StickerList();
        page.Read(Encoding.Unicode.GetBytes(json));
        string[] labels = ["甲表情，来自蓝", "乙表情，来自蓝", "丙表情，来自蓝"];
        check(page.Match(labels,0) == new StickerRef(a.ToUpperInvariant(),b.ToUpperInvariant()) &&
            page.Match(labels,1) == new StickerRef(b.ToUpperInvariant(),"qpic:Test_A"), "按表情列表和界面名称定位两种专辑图");
        check(page.Match([labels[0],labels[2],labels[1]],0) == null, "界面顺序变化拒绝旧列表");
        page.Read(Encoding.Unicode.GetBytes(json.Replace(a,b)));
        check(page.Match(labels,0) == null, "不同搜索结果名称相同但资源冲突时拒绝");
        var snippet = new StickerList();
        var run = string.Join(",", Array.ConvertAll(new[] {"甲","乙","丙"}, name =>
            System.Text.Json.JsonSerializer.Serialize(new { albumEmoticon = new {meaning=name,md5=a,thumb,
                albumBaseInfo=new {productName="蓝",productId="2"}},docID="test",type=2 })));
        snippet.Read(Encoding.Unicode.GetBytes("broken,"+run+",{"));
        check(snippet.Match(["前",..labels,"后"],2)?.Original==a.ToUpperInvariant(), "完整列表丢失后按连续片段定位");
        check(snippet.Align([..labels,..labels]).Count==0, "同组标签出现两次时不猜位置");
        check(snippet.Align(["甲表情，来自蓝","乙表情，来自蓝","错位"]).Count==0, "拒绝局部重叠");
        var enriched = new StickerList();
        var dynamicJson = json.Replace("\"meaning\":", "\"dynamicThumbUrl\":\""+qpic+"\",\"meaning\":");
        enriched.Read(Encoding.UTF8.GetBytes(dynamicJson+"trailing"));
        enriched.Read(Encoding.Unicode.GetBytes(json));
        check(enriched.Match(labels,0)?.DynamicThumb == "qpic:Test_A", "同一资源保留 UTF-8 列表中的动态缩略图");
        var unsafeUrl = new StickerList();
        unsafeUrl.Read(Encoding.Unicode.GetBytes(dynamicJson.Replace("mmbiz.qpic.cn","other.example")));
        check(unsafeUrl.HasDynamicField && !page.HasDynamicField && unsafeUrl.Match(labels,0) == new StickerRef(a.ToUpperInvariant(), b.ToUpperInvariant()), "忽略其他域名的动态候选");

        var verified = new SearchGrid(null, 3, [4], DateTime.Now, [], enriched, 0);
        check(verified.Items.Count == 0 && verified.DynamicFor(a.ToUpperInvariant()) == "qpic:Test_A",
            "悬停以唯一原图标识核对未对齐的动态预览");
        enriched.Read(Encoding.Unicode.GetBytes(dynamicJson.Replace("Test_A","Test_B")));
        var ambiguous = new SearchGrid(null, 3, [4], DateTime.Now, labels, enriched, 0);
        check(!ambiguous.Items.ContainsKey(0) && ambiguous.DynamicFor(a.ToUpperInvariant()) == null,
            "同一原图指向不同动态资源时不猜测");
        string[] all = new string[53];
        for (int i=0; i<all.Length; i++) all[i] = "表情" + i;
        StickerList Batch(string[] names)
        {
            var list = new StickerList();
            list.Add(Array.ConvertAll(names, name => new StickerList.Item(name, new StickerRef(name, null))));
            return list;
        }
        var startTime = DateTime.UtcNow;
        SearchGrid Merge(SearchGrid previous, string[] names, StickerList data) =>
            new(previous, 7, [1,2], startTime, names, data, 100);
        var first = Merge(null, all[..28], Batch(all[..28]));
        var both = Merge(first, all, Batch(all[28..]));
        check(first.Items.Count == 28 && both.Items.Count == 53 && !both.NeedsRetry(10000)
            && both.Items[28].Original == all[28], "28 格首批追加 25 格，补齐后停止重试");
        var late = Merge(null, all, Batch(all[28..]));
        check(late.Items.Count == 25 && !late.NeedsRetry(150) && late.NeedsRetry(180)
            && Merge(late, all, Batch(all[..28])).Items.Count == 53, "首批缺失时同页补采，允许乱序到达");
        for (int i=0; i<3; i++) late = Merge(late, all, new());
        check(!late.NeedsRetry(10000), "页面持续缺格时只补采三次");
        var changed = (string[])all.Clone();
        changed[0] = "其他";
        check(Merge(both,changed,new()).Items.Count == 0 &&
            new SearchGrid(both, 7, [1,3], startTime, all, new(), 1).Items.Count == 0 &&
            new SearchGrid(both, 7, [1,2], startTime.AddSeconds(1), all, new(), 1).Items.Count == 0,
            "换词、换文档和渲染器重启清空旧批次");
        var pending = (string[])all.Clone();
        pending[0] = null;
        var awaiting = Merge(null,pending,Batch(all[..28]));
        check(awaiting.Items.Count == 27 && Merge(awaiting,all,Batch(all[28..])).Items.Count == 53,
            "无障碍名称稍后补全时保留首批，空名称不提前定位");
        var random = new Random(0);
        var bytes2 = new byte[1024];
        random.NextBytes(bytes2);
        var partial = new StickerList();
        partial.Read([..bytes2, ..Encoding.Unicode.GetBytes(json[..(json.Length/2)])]);
        check(partial.Pages.Count==0, "截断的列表与无关数据不触发复制");
        check(StickerSource.ThumbnailUrl("qpic:Pic_a-12")?.AbsoluteUri=="https://mmbiz.qpic.cn/mmemoticon/Pic_a-12/0"
            && StickerSource.ThumbnailUrl("qpic:../outside")==null && StickerSource.ThumbnailUrl("qpic:a?key=test")==null
            && StickerSource.ThumbnailUrl("qpic:%2f")==null && StickerSource.ThumbnailUrl(a)==null,
            "只补取指定图床的展示图路径，不转发参数");
    }
}
