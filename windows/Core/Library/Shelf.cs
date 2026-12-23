using Markio.Text;

namespace Markio;

/// <summary>
/// 有哪些文档，各自叫什么、在哪里。
/// </summary>
/// <remarks>都放在内存里，另存一份在盘上，下次打开不用重读每个文件。存不进去不算错：下次多读几个文件就补回来了。</remarks>
internal sealed partial class Shelf : IDisposable
{
    /// <param name="Stamp">文件的大小和时间，没变就不用重读。空的是内容还没下载到这台设备上。</param>
    /// <param name="Gone">什么时候不见的。留着这一行，回来的时候还认得是同一篇。</param>
    public sealed record Row(DocId Id, PlaceId Place, string Path, DateTimeOffset Modified)
    {
        public string Stamp { get; init; } = "";
        public string Hash { get; init; } = "";
        public string? Title { get; init; }
        public string Excerpt { get; init; } = "";
        public int Words { get; init; }
        public Values<string> Aliases { get; init; }
        public DateTimeOffset? Opened { get; init; }
        public DateTimeOffset? Gone { get; init; }

        /// <summary>索引里的那一份是不是这个样子。</summary>
        public string State => $"{Hash} {Path}";
    }

    /// <summary>在盘上看到的一篇。没下载的没有内容。</summary>
    public sealed record Seen(Folder.Item Item, Reading? Reading);

    /// <summary>真的记下的一篇。<paramref name="IsIncoming"/> 是内容在别处变过。</summary>
    public sealed record Taken(Row Row, Reading? Reading, bool IsIncoming);

    /// <summary>一处来源的几份名单。</summary>
    private sealed class Spot
    {
        public Dictionary<string, DocId> Paths { get; } = Markio.Paths.Table<DocId>();

        /// <summary>不见了的，按原来的位置和内容找。</summary>
        public Dictionary<string, DocId> LostPaths { get; } = Markio.Paths.Table<DocId>();
        public Dictionary<string, DocId> LostHashes { get; } = [];

        /// <summary>文档以外的文件。</summary>
        public HashSet<string> Others { get; set; } = Markio.Paths.Set();

        /// <summary>找链接用的名单，用到才排。</summary>
        public Catalog? Links { get; set; }
    }

    /// <summary>不见了这么久就不再等它回来。</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromDays(90);

    private readonly Lock gate = new();
    private readonly Dictionary<DocId, Row> rows = [];
    private readonly Dictionary<PlaceId, Spot> spots = [];

    /// <summary>冲突副本，和它原来那一篇的位置。</summary>
    private readonly Dictionary<DocId, string> copies = [];
    private List<DocCard>? sorted;

    private Spot At(PlaceId place)
    {
        if (!spots.TryGetValue(place, out var spot)) spots.Add(place, spot = new Spot());
        return spot;
    }

    private Row? Here(PlaceId place, string path) => At(place).Paths.TryGetValue(path, out var id) ? rows[id] : null;

    // 取

    public Row? Find(DocId id) => Last(id) is { Gone: null } row ? row : null;

    /// <summary>不见了的也算，还在等它回来。</summary>
    public Row? Last(DocId id)
    {
        lock (gate) return rows.GetValueOrDefault(id);
    }

    public Row? Find(string path, PlaceId place)
    {
        lock (gate) return Here(place, path);
    }

    public Dictionary<string, Row> Rows(PlaceId place)
    {
        lock (gate)
        {
            var all = Paths.Table<Row>();
            foreach (var (path, id) in At(place).Paths) all.Add(path, rows[id]);
            return all;
        }
    }

    public DocCard? Card(DocId id)
    {
        lock (gate) return rows.GetValueOrDefault(id) is { Gone: null } row ? Card(row) : null;
    }

    /// <summary>最近改的在前。</summary>
    public IReadOnlyList<DocCard> Cards()
    {
        lock (gate)
        {
            if (sorted is not null) return sorted;
            sorted = [.. spots.Values.SelectMany(spot => spot.Paths.Values).Select(id => Card(rows[id]))];
            sorted.Sort((a, b) => b.Modified.CompareTo(a.Modified) is not 0 and var order ? order : Paths.Order(a.Path, b.Path));
            return sorted;
        }
    }

    private DocCard Card(Row row)
    {
        var original = copies.TryGetValue(row.Id, out var path) ? Here(row.Place, path)?.Id : null;
        return new DocCard(row.Id, row.Place, row.Path, row.Title ?? Paths.Stem(row.Path), row.Excerpt, row.Modified, row.Opened, row.Words, original);
    }

    /// <summary>找链接用的名单：文档、附件和别名都在里面。给出去的那一份不会再变。</summary>
    public Catalog Links(PlaceId place)
    {
        lock (gate)
        {
            var spot = At(place);
            if (spot.Links is { } ready) return ready;
            var docs = spot.Paths.Values.Select(id => rows[id]).ToList();
            var links = new Catalog(docs.Select(row => row.Path).Concat(spot.Others));
            foreach (var row in docs)
            {
                foreach (var alias in row.Aliases) links.AddAlias(alias, row.Path);
            }
            return spot.Links = links;
        }
    }

    // 记

    /// <summary>
    /// 看过一遍磁盘以后记下来。
    /// </summary>
    /// <param name="known">看之前的样子：这期间又变过的不动，那是更新的。</param>
    /// <param name="missing">没看到的那些，按内容找。内容一样的就是它改了名。</param>
    public List<Taken> Record(IEnumerable<Seen> seen, PlaceId place, Dictionary<string, Row> known, Dictionary<string, List<Row>> missing)
    {
        lock (gate)
        {
            var taken = new List<Taken>();
            foreach (var one in seen)
            {
                var (path, hash) = (one.Item.Path, one.Reading?.Hash ?? "");
                var (now, before) = (Here(place, path), known.GetValueOrDefault(path));
                if (now?.Stamp != before?.Stamp || now?.Id != before?.Id) continue;
                var old = now;
                if (old is null && one.Item.Size > 0 && missing.GetValueOrDefault(hash) is [.., var match] same)
                {
                    same.RemoveAt(same.Count - 1);
                    // 这期间在应用里动过的，已经不是没看到的那一篇了。
                    if (rows.GetValueOrDefault(match.Id) is { Gone: null } row && row.Path == match.Path && row.Stamp == match.Stamp) old = row;
                }
                var isIncoming = now is { Hash.Length: > 0 } && hash.Length > 0 && now.Hash != hash;
                taken.Add(new Taken(Put(one, place, old), one.Reading, isIncoming));
            }
            Store(taken.Select(one => one.Row));
            return taken;
        }
    }

    /// <summary>应用自己刚写好的一篇。</summary>
    public Row Note(Folder.Item item, Reading reading, PlaceId place, DocId? id)
    {
        lock (gate)
        {
            var old = (id is { } known ? rows.GetValueOrDefault(known) : null) ?? Here(place, item.Path);
            var row = Put(new Seen(item, reading), place, old);
            Store([row]);
            return row;
        }
    }

    public void Rename(DocId id, Folder.Item item)
    {
        lock (gate)
        {
            if (rows.GetValueOrDefault(id) is not { } old) return;
            var row = old with { Path = item.Path, Stamp = item.Stamp, Gone = null };
            Insert(row);
            Store([row]);
        }
    }

    /// <summary>不在了。</summary>
    /// <param name="known">之前的样子，给了的话，这期间又变过的不算。</param>
    public void Lose(IEnumerable<DocId> ids, Dictionary<DocId, Row>? known = null)
    {
        lock (gate)
        {
            var lost = new List<Row>();
            foreach (var id in ids)
            {
                if (rows.GetValueOrDefault(id) is not { Gone: null } row) continue;
                if (known?.GetValueOrDefault(id) is { } before && (before.Path != row.Path || before.Stamp != row.Stamp)) continue;
                lost.Add(row with { Gone = DateTimeOffset.UtcNow });
            }
            lost.ForEach(Insert);
            Store(lost);
        }
    }

    public void Open(DocId id)
    {
        lock (gate)
        {
            if (rows.GetValueOrDefault(id) is not { Gone: null } row) return;
            rows[id] = row = row with { Opened = DateTimeOffset.UtcNow };
            sorted = null;
            Store([row]);
        }
    }

    /// <summary>文档以外的文件。只在内存里，看一遍磁盘就有了。</summary>
    public void SetOthers(HashSet<string> paths, PlaceId place)
    {
        lock (gate)
        {
            var spot = At(place);
            if (!spot.Others.SetEquals(paths)) (spot.Others, spot.Links) = (paths, null);
        }
    }

    public void AddOther(string path, PlaceId place)
    {
        lock (gate)
        {
            if (At(place).Others.Add(path)) At(place).Links = null;
        }
    }

    /// <summary>断开了一处。行还留着，再连上时认得。</summary>
    public void Close(PlaceId place)
    {
        lock (gate)
        {
            var spot = At(place);
            Lose([.. spot.Paths.Values]);
            spot.Paths.Clear();
            (spot.Others, spot.Links) = (Paths.Set(), null);
        }
    }
}
