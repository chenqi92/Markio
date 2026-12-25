namespace Markio;

/// <summary>看一遍文件夹，把目录和索引补到和磁盘一样。没变的文件只看时间，不重读。</summary>
/// <param name="changed">有新的可以看了。第一次文件很多时，边看边出来。</param>
/// <param name="ledger">同步的来源才有：里面记着还有哪些附件没取。</param>
internal sealed class Survey(PlaceId place, Folder folder, Records records, Action changed, Ledger? ledger = null)
{
    private const int Batch = 32;
    private static readonly int Width = Math.Clamp(Environment.ProcessorCount - 1, 2, 6);

    /// <summary>返回内容在别处变过的那几篇。</summary>
    public async Task<List<DocId>> Run(CancellationToken cancel)
    {
        // 先记下目录的样子再去看磁盘。这中间应用自己写过的会和它对不上，就不拿看到的去盖。
        var known = records.Shelf.Rows(place);
        records.Shelf.Look(place);
        var listing = folder.List();
        if (ledger is not null) Add(listing, ledger.Laters());
        // 索引开不了的时候只管目录，不能每一遍都把全部文件重读一次。
        Dictionary<DocId, string>? states = null;
        Passing.Try(() => states = records.Index.States(place));

        // 一看完名字就说一声，树先出来，内容慢慢读。
        var (aside, isNew) = records.Shelf.Settle(listing, place);
        if (isNew) changed();
        var docs = Paths.Table<Folder.Item>();
        foreach (var item in listing.Items)
        {
            // 两个名字只差重音字母拼法的，只认前一个。
            if (Paths.IsDoc(item.Path) && !aside.Contains(item.Path)) docs.TryAdd(item.Path, item);
        }

        var gone = known.Values.Where(IsGone).ToList();
        var missing = gone.GroupBy(row => row.Hash).ToDictionary(same => same.Key, same => same.ToList());
        var work = new Queue<Folder.Item[]>(docs.Values.Where(IsNews).OrderByDescending(item => item.Modified).Chunk(Batch));
        var incoming = new List<DocId>();
        await Crowd.Run<List<Shelf.Seen>>(Width, () => work.TryDequeue(out var batch) ? _ => Task.Run(() => Read(batch), CancellationToken.None) : null, Take, cancel);

        records.Shelf.Lose(gone.Select(row => row.Id), gone.ToDictionary(row => row.Id));
        var live = records.Shelf.Rows(place).Values.Select(row => row.Id).ToHashSet();
        var stale = states?.Keys.Where(id => !live.Contains(id)).ToList() ?? [];
        Passing.Try(() => records.Index.Remove(stale));
        if (gone.Count > 0 || stale.Count > 0) changed();
        return [.. incoming, .. Papers(listing)];

        // 文件还在、只是不归书架管了的，也算不在了。
        bool IsGone(Shelf.Row row) => !docs.ContainsKey(row.Path) && !listing.Hides(row.Path) && (aside.Contains(row.Path) || Skipped.HidesPath(row.Path) || !folder.Has(row.Path));

        bool IsNews(Folder.Item item) => known.GetValueOrDefault(item.Path) is not { } row
            || !item.IsAway && (row.Stamp != item.Stamp || states is not null && states.GetValueOrDefault(row.Id) != row.State);

        void Take(List<Shelf.Seen> seen)
        {
            var taken = records.Shelf.Record(seen, place, known, missing);
            // 索引坏了不耽误目录，下一遍会发现对不上，再补。
            Passing.Try(() => records.Index.Put([.. taken.Where(one => one.Reading is not null).Select(one => new SearchIndex.Entry(one.Row, one.Reading!))]));
            if (taken.Count > 0) changed();
            incoming.AddRange(taken.Where(one => one.IsIncoming).Select(one => one.Row.Id));
        }
    }

    /// <summary>没取的附件也摆进名单：树上看得见，正文里的链接也认得出指的是它。</summary>
    private static void Add(Folder.Listing listing, List<Ledger.Later> laters)
    {
        if (laters.Count == 0) return;
        var (here, folders) = (Paths.Set(listing.Items.Select(item => item.Path)), Paths.Set(listing.Folders));
        foreach (var later in laters)
        {
            if (!here.Add(later.Path)) continue;
            listing.Items.Add(new Folder.Item(later.Path, later.Version.Size, "", later.Version.Modified ?? DateTimeOffset.MinValue, IsAway: true, IsLater: true));
            for (var above = Paths.Folder(later.Path); above.Length > 0 && folders.Add(above); above = Paths.Folder(above)) listing.Folders.Add(above);
        }
    }

    /// <summary>打开过的文字文件里，内容在别处变过的。</summary>
    private List<DocId> Papers(Folder.Listing listing)
    {
        var (incoming, known) = (new List<DocId>(), Paths.Table<Shelf.Paper>());
        foreach (var paper in records.Shelf.Papers(place)) if (paper.Hash.Length > 0) known.TryAdd(paper.Path, paper);
        if (known.Count == 0) return incoming;
        foreach (var item in listing.Items)
        {
            if (item.IsAway || !known.TryGetValue(item.Path, out var paper) || paper.Stamp == item.Stamp) continue;
            string hash;
            try
            {
                hash = Digest.Version(folder.Read(item.Path));
            }
            catch (Trouble)
            {
                // 刚被拿走的，下一遍再说。
                continue;
            }
            // 看的这会儿应用自己又存过，那不算别处改的。
            if (records.Shelf.PaperOf(paper.Id) != paper) continue;
            records.Shelf.Note(item, hash, paper.Id);
            if (hash != paper.Hash) incoming.Add(paper.Id);
        }
        return incoming;
    }

    private List<Shelf.Seen> Read(Folder.Item[] items)
    {
        var seen = new List<Shelf.Seen>();
        foreach (var item in items)
        {
            try
            {
                seen.Add(new Shelf.Seen(item, item.IsAway ? null : new Reading(folder.Read(item.Path))));
            }
            catch (Trouble)
            {
                // 刚被拿走的、正被占着的，下一遍再说。
            }
        }
        return seen;
    }
}
