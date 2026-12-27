namespace StickerSearch;

// 仅观察线程合并批次。右键线程只读取已发布的标签和定位结果。
internal sealed class SearchGrid
{
    private readonly int browser;
    private readonly int[] pageId;
    internal readonly DateTime Started;
    private readonly string[] labels;
    private readonly StickerList batches;
    private readonly int attempts;
    private readonly long retryAt;
    private readonly long collectUntil;
    private readonly long sampleAt;
    internal readonly Dictionary<int, StickerRef> Items;
    internal readonly OriginalImages Originals = new();

    internal bool Current(int pid, int[] doc, string[] names) =>
        browser == pid && pageId.SequenceEqual(doc) && labels.SequenceEqual(names);

    internal bool RetryPending => Items.Count < labels.Length && attempts < 4;
    internal bool LoadingImages(long now) => now < collectUntil && attempts < 12;
    internal bool AwaitingImages(long now) => now >= sampleAt && LoadingImages(now);
    internal bool NeedsRetry(long now) => RetryPending && now >= retryAt;

    internal SearchGrid(SearchGrid? previous, int pid, int[] doc, DateTime renderer,
        string[] names, StickerList incoming, long now)
    {
        browser = pid;
        pageId = doc;
        Started = renderer;
        labels = names;
        bool compatible = previous != null && previous.browser == pid && previous.pageId.SequenceEqual(doc)
            && previous.Started == renderer && names.Length >= previous.labels.Length
            && !previous.labels.Where((name,i) => !string.IsNullOrEmpty(name) && name != names[i]).Any();
        batches = compatible ? previous!.batches : new StickerList();
        foreach (var rows in incoming.Pages) batches.Add(rows);
        Items = batches.Align(names);
        if (compatible) Originals.Merge(previous!.Originals);
        Originals.Merge(incoming.Originals);
        collectUntil = compatible ? previous!.collectUntil : now + 8000;
        sampleAt = now + 420;
        attempts = compatible && previous!.Current(pid, doc, names) ? previous.attempts + 1 : 1;
        retryAt = now + (attempts switch { 1 => 80, 2 => 300, _ => 750 });
    }

    internal string? DynamicFor(string original) =>
        batches.Pages.SelectMany(page => page).Select(row => row.Image)
            .Where(x => x.Original == original && x.DynamicThumb != null)
            .Select(x => x.DynamicThumb).Distinct().Take(2).ToArray() is [var url] ? url : null;
}
