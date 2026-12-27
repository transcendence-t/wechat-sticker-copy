using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Forms;
using Hit = StickerSearch.WeixinPanel.Hit;

namespace StickerSearch;

internal sealed class EncryptedMiss(string id, string message) : InvalidOperationException(message)
{
    internal string Id => id;
}

internal sealed class PreviewWatch : IDisposable
{
    private record Selection(Hit Hit, StickerRef Image, long Time, bool Direct);
    private volatile Selection? ready;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, Selection> confirmed = new();
    private volatile bool stopped;
    private readonly Action<string> status;
    private DateTime renderer;
    private Dictionary<PreviewRecord, int>? previous;
    private long sampled;
    private long nextCheck;
    private PreviewMemory? reserved;
    private int reservedBrowser;
    private int[] reservedDoc = [];
    private long expires;
    private long prepareAgain;
    private volatile SearchGrid? grid;
    private readonly string lastMiss = Path.Combine(StickerSource.Cache, "last-miss.txt");
    private volatile string? pending;
    internal string? Pending => pending;
    private string? reportedSource;

    private StickerRef? Direct(Hit hit)
    {
        var snapshot = grid;
        if (snapshot == null || !snapshot.Current(hit.Browser, hit.PageId, hit.Labels)) return null;
        if (snapshot.Items.TryGetValue(hit.Index-1, out var item)) return item;
        return confirmed.TryGetValue(hit.Index, out var prior) && Same(hit, prior.Hit) ? prior.Image : null;
    }

    internal PreviewWatch(Action<string> report)
    {
        status = report;
        if (File.Exists(lastMiss) && File.GetLastWriteTimeUtc(lastMiss) > DateTime.UtcNow.AddDays(-1))
        {
            string id = File.ReadAllText(lastMiss).Trim();
            if (id.Length == 32 && id.All(char.IsAsciiHexDigit)) pending = id;
        }
        _ = Task.Run(Watch);
    }

    private static bool Same(Hit a, Hit b) => a.Browser == b.Browser && a.Index == b.Index &&
        a.Count == b.Count && a.Tile == b.Tile && a.Labels.SequenceEqual(b.Labels) && a.PageId.SequenceEqual(b.PageId) && Automation.Compare(a.Cell, b.Cell);

    private void Watch()
    {
        Point last = new(-1,-1);
        var tile = System.Windows.Rect.Empty;
        while (!stopped)
        {
            Thread.Sleep(reserved == null ? 50 : 25);
            if (reserved != null && Environment.TickCount64 >= expires) ClearReservation();
            var pt = Cursor.Position;
            if (tile.Contains(pt.X, pt.Y) || (pt == last && tile.IsEmpty))
            {
                if (Environment.TickCount64 < nextCheck) continue;
                nextCheck = Environment.TickCount64 + 350;
                try
                {
                    WeixinPanel.PrimeVisible(Prime);
                }
                catch (Exception ex) when (ex is ExternalException or ElementNotAvailableException or InvalidOperationException
                    or IOException or UnauthorizedAccessException or ArgumentException or ManagementException) { }
                continue;
            }
            last = pt;
            tile = System.Windows.Rect.Empty;
            ready = null;
            try
            {
                var hit = WeixinPanel.Locate(pt, _ => {}, Prime);
                if (hit == null)
                {
                    if (reserved != null && Environment.TickCount64 >= nextCheck)
                        WeixinPanel.PrimeVisible(Prime);
                    continue;
                }
                tile = hit.Tile;
                Observe(hit, pt);
            }
            catch (InvalidOperationException ex) { if (!tile.IsEmpty) status(ex.Message); }
            catch (Exception ex) when (ex is ExternalException or ElementNotAvailableException or
                IOException or UnauthorizedAccessException or ArgumentException or ManagementException)
            { if (!tile.IsEmpty) status($"预览中断 {ex.GetType().Name}"); }
        }
        ClearReservation();
    }

    private void ClearReservation()
    {
        reservedDoc = [];
        reserved?.Dispose();
        reserved = null;
    }

    private PreviewMemory Take(int browser, int[] pageId)
    {
        if (reserved == null) return new PreviewMemory(browser);
        if (reservedBrowser != browser || !reservedDoc.SequenceEqual(pageId))
        {
            ClearReservation();
            return new PreviewMemory(browser);
        }
        var prepared = reserved;
        reservedDoc = [];
        reserved = null;
        return prepared;
    }

    private void Prime(int browser, string[] labels, int[] pageId)
    {
        var now = Environment.TickCount64;
        var old = grid;
        bool current = old?.Current(browser, pageId, labels) == true;
        nextCheck = now + (labels.Length == 0 || !current || old!.RetryPending ? 80 : 300);
        if (labels.Length == 0)
        {
            grid = null;
            Invalidate();
            // 已确认表情搜索文档，提前完成渲染器定位。有结果后才读取。
            if (reservedBrowser != browser || !reservedDoc.SequenceEqual(pageId) || now >= expires)
            {
                ClearReservation();
                reservedBrowser = browser;
                reservedDoc = pageId;
                expires = now + 15000;
                prepareAgain = now + 650;
                reserved = new PreviewMemory(browser);
                status("表情搜索页已就绪，等待首批结果");
            }
            // 空白页刚出现时可能仍绑定旧渲染器。待新页面稳定后只复核一次。
            if (reserved != null && now >= prepareAgain)
            {
                prepareAgain = long.MaxValue;
                var currentRenderer = new PreviewMemory(browser);
                reserved.Dispose();
                reserved = currentRenderer;
            }
            if (reserved != null && expires - now > 10000) nextCheck = now + 25;
            return;
        }
        if (current && !old!.NeedsRetry(now) && !old.AwaitingImages(now)) return;
        if (!current) ready = null;
        bool prepared = reserved != null && reservedBrowser == browser && reservedDoc.SequenceEqual(pageId);
        // 预备的渲染器若已失效，下一轮就重新定位。常规失败仍限频。
        nextCheck = prepared ? now : now + 600;
        var pt = Cursor.Position;
        using var memory = Take(browser, pageId);
        var list = new StickerList();
        Dictionary<PreviewRecord, int> snapshot;
        try { snapshot = memory.Read(list); }
        catch (InvalidOperationException) when (prepared)
        {
            status("首批预读未完成，重新定位搜索页");
            return;
        }
        UpdatePage(memory, list, labels, browser, pageId);
        if (!current)
        {
            status($"列表首读 {Environment.TickCount64 - now} ms，{(prepared ? "预备" : "常规")}，有效名称 {labels.Count(x => !string.IsNullOrEmpty(x))} 个");
            if (Cursor.Position == pt) Remember(memory, snapshot);
        }
    }

    private void UpdatePage(PreviewMemory memory, StickerList list, string[] labels, int browser, int[] pageId)
    {
        var updated = new SearchGrid(grid, browser, pageId, memory.Started, labels, list, Environment.TickCount64);
        if (grid?.Current(browser, pageId, labels) != true || grid.Started != memory.Started)
            confirmed.Clear();
        if (pending is string requested && updated.Originals.Sources.TryGetValue(requested, out var info)
            && reportedSource != info.Summary)
        {
            reportedSource = info.Summary;
            status($"待核对 {requested[..8]}，{info.Summary}");
            OriginalImages.FromNativeCache(requested, null, status, info.EncryptedId);
        }
        if (pending is string id && updated.Originals.Verified.TryGetValue(id, out var gif))
        {
            StickerSource.Save(StickerSource.Cache, gif, ".gif");
            status($"已补齐上次未命中的原图 {id[..8]}，可重新右键");
            Complete(id);
        }
        grid = updated;
        var types = string.Join("、", updated.Originals.Kinds.Values.Distinct());
        int matched = updated.Items.Values.Count(row => row.Original != null && updated.Originals.Verified.ContainsKey(row.Original));
        status($"表情回调 {updated.Originals.Kinds.Count} 项{types}，页内 GIF {updated.Originals.Verified.Count} 项，匹配 {matched} 格");
        nextCheck = Environment.TickCount64 + (updated.RetryPending || labels.Length < 30 ? 80 : 300);
        int dynamicCount = updated.Items.Values.Count(item => item.DynamicThumb != null);
        string dynamicStatus = dynamicCount > 0 ? $"动态候选 {dynamicCount} 格" :
            list.Pages.Count == 0 ? "未取得列表" : list.HasDynamicField ? "动态地址未匹配" : "未发现动态地址";
        status($"搜索列表可直接定位 {updated.Items.Count}/{labels.Length} 格，本次最长片段 {list.Pages.Select(p => p.Length).DefaultIfEmpty().Max()} 格，{dynamicStatus}");
    }

    private void Remember(PreviewMemory memory, Dictionary<PreviewRecord, int> snapshot)
    {
        previous = snapshot;
        renderer = memory.Started;
        sampled = Environment.TickCount64;
    }

    private void Observe(Hit hit, Point pt)
    {
        if (Direct(hit) != null) return;
        var watch = Stopwatch.StartNew();
        var viewport = hit.Document.Current.BoundingRectangle;
        // 本机微信 4.2.1.11 的网页换算，两个相邻格的 CSS 间距为 80.405，UIA 为 91.2 DIP。
        double scale = hit.Scale / 0.88;
        status($"定位第 {hit.Index}/{hit.Count} 格");
        using var memory = Take(hit.Browser, hit.PageId);
        var before = memory.Started == renderer && Environment.TickCount64 - sampled < 30000 ? previous : null;
        var list = new StickerList();
        var after = memory.Read(list);
        UpdatePage(memory, list, hit.Labels, hit.Browser, hit.PageId);
        long first = watch.ElapsedMilliseconds;
        if (Direct(hit) != null)
        {
            Remember(memory, after);
            return;
        }
        // 本页首次预览延迟 600ms，随后 mouseenter 会立即触发。
        if (before == null || PreviewRecord.Fresh(before, after, hit.Tile, viewport, scale) == null)
        {
            if (before == null)
            {
                before = after;
                Remember(memory, before);
            }
            while (!stopped && watch.ElapsedMilliseconds < Math.Max(790, first + 200))
            {
                Thread.Sleep(40);
                var cursor = Cursor.Position;
                if (!hit.Tile.Contains(cursor.X, cursor.Y)) return;
            }
            if (stopped) return;
            list = new StickerList();
            after = memory.Read(list);
            UpdatePage(memory, list, hit.Labels, hit.Browser, hit.PageId);
            if (Direct(hit) != null) { Remember(memory, after); return; }
        }
        var point = Cursor.Position;
        if (!hit.Tile.Contains(point.X, point.Y)) return;
        Remember(memory, after);
        status($"预览记录 {before.Count} → {after.Count}，首读 {first} ms");
        var id = PreviewRecord.Fresh(before, after, hit.Tile, viewport, scale);
        if (id == null) { status("未取得唯一新预览，请移出后再悬停"); return; }
        var check = WeixinPanel.Locate(pt, _ => {});
        if (check == null || !Same(hit, check) || check.Document.Current.BoundingRectangle != viewport) return;
        var thumb = after.Keys.Where(row => row.Id == id && row.Matches(hit.Tile, viewport, scale))
            .Select(row => row.Thumb).Where(t => t != null).Distinct().ToArray();
        var dynamicThumb = grid?.DynamicFor(id);
        var keys = after.Keys.Where(row => row.Id == id && row.Matches(hit.Tile,viewport,scale))
            .Select(row => row.CacheId).OfType<string>().Distinct().ToArray();
        ready = new Selection(hit, new(id, thumb.Length == 1 ? thumb[0] : null, dynamicThumb, keys.Length == 1 ? keys[0] : null), Environment.TickCount64, false);
        status($"第 {hit.Index} 格已取得新预览，等待右键");
    }

    private string? FindOriginal(Hit hit, string id, Action<string> report)
    {
        var target = new StickerGif(id);
        using var memory = new PreviewMemory(hit.Browser);
        if (memory.Started != grid?.Started) return null;
        memory.Read(new StickerList { Requested = target });
        report($"核对原图，完整 GIF {target.Complete} 项，片段 {target.Partial} 项");
        if (target.Bytes != null) return StickerSource.Save(StickerSource.Cache, target.Bytes, ".gif");

        // 右键可能早于第一批图片，等待后台已安排的补采，不重复打开渲染器。
        var until = Environment.TickCount64 + 2400;
        bool waiting = false;
        while (grid is { } current && current.Started == memory.Started &&
            current.Current(hit.Browser, hit.PageId, hit.Labels))
        {
            if (current.Originals.Verified.TryGetValue(id, out var data))
                return StickerSource.Save(StickerSource.Cache, data, ".gif");
            long now = Environment.TickCount64;
            if (!current.LoadingImages(now) || now >= until) break;
            if (!waiting) report("正在复核本页的表情文件");
            waiting = true;
            Thread.Sleep(60);
        }
        return null;
    }

    internal (string Path, bool Thumbnail)? Resolve(Point pt, Action<string> report, bool originalOnly)
    {
        var hit = WeixinPanel.Locate(pt, _ => {});
        if (hit == null) return null;
        var timeout = Environment.TickCount64 + 1700;
        while (Environment.TickCount64 < timeout)
        {
            var direct = Direct(hit);
            var selected = direct.HasValue ? new Selection(hit, direct.Value, Environment.TickCount64, true) : ready;
            if (selected != null && Same(hit, selected.Hit) && Environment.TickCount64 - selected.Time < 10000)
            {
                string? reason = null;
                var resolved = StickerSource.Resolve(selected.Image, report: report, sources: grid?.Originals,
                    originalOnly: originalOnly, failure: text => reason = text);
                if (selected.Image.Original is { Length: 32 } id &&
                    (resolved == null || (resolved.Value.Thumbnail && StickerSource.FrameCount(resolved.Value.Path) == 1)) &&
                    FindOriginal(hit, id, report) is string original)
                    resolved = (original, false);
                var check = WeixinPanel.Locate(pt, _ => {});
                if (check == null || !Same(hit, check) || (selected.Direct && Direct(check) != selected.Image)) break;
                if (resolved == null && originalOnly && selected.Image.Original is { Length: 32 } missing)
                {
                    File.WriteAllText(lastMiss, missing);
                    pending = missing;
                    if (selected.Image.CacheId != null)
                        throw new EncryptedMiss(missing, reason ?? "未取得加密表情原图");
                    throw new InvalidOperationException(reason ?? "未找到校验通过的原图，剪贴板未改动");
                }
                var result = resolved ?? throw new InvalidOperationException(originalOnly ? "未找到校验通过的原图，剪贴板未改动" : "未找到对应的原图或展示图");
                if (!result.Thumbnail && selected.Image.Original is string found) Complete(found);
                if (!selected.Direct && ready == selected) confirmed[hit.Index] = selected;
                report($"第 {hit.Index} 格{(selected.Direct ? "直接" : "悬停")}命中{(result.Thumbnail ? "展示图" : "原图")}");
                return result;
            }
            Thread.Sleep(40);
        }
        throw new InvalidOperationException("请移出该格，再悬停至放大后右键");
    }

    internal string? RetryLastFile(bool tryCdn = false)
    {
        var id = pending;
        if (id == null) return null;
        string? reason = null;
        var result = StickerFiles.FromFolder(id, null, status) ??
            WxEmoticon.Local.Find(id, null, status) ??
            OriginalImages.FromNativeCache(id, null, status, failure: text => reason = text) ??
            (tryCdn ? StickerSource.FromCdn(id, grid?.Originals, null, status, text => reason = text) : null);
        if (result == null) return reason ?? "上次的表情仍未通过校验";
        Complete(id);
        return $"已找回上次的原图（{StickerSource.Describe(result)}），请重新右键";
    }

    internal void Complete(string id)
    {
        if (pending != id) return;
        pending = null;
        File.Delete(lastMiss);
    }

    internal void Invalidate()
    {
        ready = null;
        confirmed.Clear();
    }
    public void Dispose() => stopped = true;
}
