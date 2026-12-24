namespace Markio;

/// <summary>网盘上的一样东西。</summary>
/// <param name="Id">对面给的编号，一直不变。Dropbox 按位置认，用的是全小写的位置。</param>
/// <param name="Up">在哪个文件夹里，要同步的那个文件夹自己没有。</param>
internal sealed record Thing(string Id, string? Up, string Name, Thing.Sort Kind)
{
    internal enum Sort { Folder, File, Odd }

    /// <summary>连名字、位置在内的一版，会自己长。</summary>
    public string? ETag { get; init; }

    /// <summary>只跟内容的一版。Dropbox 的 <c>rev</c> 也放在这里。</summary>
    public string? CTag { get; init; }
    public string? Hash { get; init; }
    public long Size { get; init; } = -1;
    public DateTimeOffset? Modified { get; init; }

    /// <summary>不碰它的原因。</summary>
    public string? Why { get; init; }

    public bool IsFolder => Kind == Sort.Folder;
    public bool IsFile => Kind == Sort.File;

    /// <summary>带条件写的时候用哪一个：只跟内容的那个稳一些。</summary>
    public string? Tag => CTag ?? ETag;
}

/// <summary>
/// 对面那个文件夹里现在有什么，照编号记着。和“问到了哪里”的标记一起存在账本里，下次只问变了什么；记到一半断了，还是上次的样子和上次的标记。
/// </summary>
/// <param name="root">要同步的那个文件夹的编号。</param>
internal sealed class Atlas(string root)
{
    private readonly Lock gate = new();
    private Ledger? ledger;

    /// <summary>账本里现在记着的。</summary>
    private Dictionary<string, Thing> saved = [];
    private Dictionary<string, Thing> things = [];
    private Dictionary<string, string> paths = [];
    private Dictionary<string, Thing> exact = [], blind = [];

    /// <summary>不看大小写、拼法时，不止一样东西叫这个的。</summary>
    private HashSet<string> shared = [];

    /// <summary>上次问到了哪里。没有就要从头问。</summary>
    public string? Marker { get; private set; }

    public string Root => root;

    private static string Key(string path) => Paths.Composed(path).ToUpperInvariant();

    public void Use(Ledger ledger)
    {
        lock (gate)
        {
            if (this.ledger == ledger) return;
            this.ledger = ledger;
            Marker = ledger.Fact(Ledger.MarkerFact);
            saved = Marker is null ? [] : ledger.Things();
            Set(new(saved));
        }
    }

    /// <summary>换成整整齐齐的一份新样子，和标记一起记下。</summary>
    public void Settle(IEnumerable<Thing> all, string marker)
    {
        lock (gate)
        {
            var now = all.ToDictionary(thing => thing.Id);
            var changed = now.Values.Where(thing => saved.GetValueOrDefault(thing.Id) != thing).ToList();
            var gone = saved.Keys.Where(id => !now.ContainsKey(id)).ToList();
            if (ledger is not null && (changed.Count + gone.Count > 0 || marker != Marker)) ledger.SetThings(changed, gone, marker);
            (saved, Marker) = (now, marker);
            Set(new(now));
        }
    }

    /// <summary>现在这份样子，照编号。</summary>
    public Dictionary<string, Thing> Things
    {
        get
        {
            lock (gate) return new(things);
        }
    }

    private void Set(Dictionary<string, Thing> all)
    {
        (things, paths, exact, blind, shared) = (all, new(all.Count), new(all.Count), new(all.Count), []);
        foreach (var thing in all.Values) Note(thing);
    }

    private void Note(Thing thing)
    {
        if (PathOf(thing.Id) is not { } path || thing.Id == root) return;
        exact.TryAdd(path, thing);
        if (!blind.TryAdd(Key(path), thing)) shared.Add(Key(path));
    }

    /// <summary>把一个文件从它原来的位置上拿下来。那个名字不止它一个用的办不到，要从头排。</summary>
    private bool Lift(string id)
    {
        if (!paths.Remove(id, out var path)) return true;
        var key = Key(path);
        if (shared.Contains(key)) return false;
        exact.Remove(path);
        blind.Remove(key);
        return true;
    }

    /// <summary>在不在来源里面。</summary>
    public bool Holds(string id)
    {
        lock (gate) return things.ContainsKey(id) && PathOf(id) is not null;
    }

    /// <summary>在来源里的位置。不在里面的是空值。</summary>
    private string? PathOf(string id)
    {
        if (id == root) return "";
        if (paths.TryGetValue(id, out var ready)) return ready;
        // 一级一级往上找，绕了圈的不算。
        var (chain, seen, start) = (new List<Thing>(), new HashSet<string>(), (string?)null);
        for (var at = id; ;)
        {
            if (at == root) start = "";
            else if (paths.TryGetValue(at, out var known)) start = known;
            if (start is not null) break;
            if (!seen.Add(at) || !things.TryGetValue(at, out var thing) || thing.Up is null) return null;
            chain.Add(thing);
            at = thing.Up;
        }
        var path = start;
        for (var at = chain.Count - 1; at >= 0; at--) paths[chain[at].Id] = path = Paths.Join(path, chain[at].Name);
        return path;
    }

    /// <summary>里面的每一样，和它的位置。</summary>
    public List<(string Path, Thing Thing)> All
    {
        get
        {
            lock (gate) return [.. things.Values.Where(thing => thing.Id != root).Select(thing => (Path: PathOf(thing.Id), Thing: thing)).Where(one => one.Path is not null).Select(one => (one.Path!, one.Thing))];
        }
    }

    /// <summary>就叫这个名字的。</summary>
    public Thing? Find(string path)
    {
        lock (gate) return exact.GetValueOrDefault(path);
    }

    /// <summary>名字只差大小写、只差重音拼法的也算，和它真正的位置。</summary>
    public (string Path, Thing Thing)? Near(string path)
    {
        lock (gate) return (exact.GetValueOrDefault(path) ?? blind.GetValueOrDefault(Key(path))) is { } thing ? (PathOf(thing.Id)!, thing) : null;
    }

    /// <summary>这个位置上的文件夹，空的是最外面。</summary>
    public string? FolderAt(string path)
    {
        if (path.Length == 0) return root;
        lock (gate) return blind.GetValueOrDefault(Key(path)) is { IsFolder: true } thing ? thing.Id : null;
    }

    /// <summary>文件夹那一段照对面的大小写写，对面没有的那几级原样留着。</summary>
    public string Spell(string path)
    {
        lock (gate)
        {
            for (var folder = Paths.Folder(path); folder.Length > 0; folder = Paths.Folder(folder))
            {
                if (blind.GetValueOrDefault(Key(folder)) is { IsFolder: true } thing) return PathOf(thing.Id) + path[folder.Length..];
            }
            return path;
        }
    }

    /// <summary>自己刚写好的，不等下次问就先记上。记进账本要等下次问完：在那以前断了，从旧标记问起，它也会出来。</summary>
    public void Put(Thing thing)
    {
        lock (gate)
        {
            var isMoved = things.TryGetValue(thing.Id, out var old) && (old.Up != thing.Up || old.Name != thing.Name);
            things[thing.Id] = thing;
            // 名字、位置变了的，只有文件夹要连里面的重新排一遍。几万篇里挪一篇就从头排，挪一夹要好几分钟。
            if (isMoved && !(old!.IsFile && thing.IsFile && Lift(thing.Id)))
            {
                Set(things);
                return;
            }
            if (PathOf(thing.Id) is not { } path) return;
            var key = Key(path);
            if (blind.GetValueOrDefault(key) is { } there && there.Id != thing.Id) shared.Add(key);
            (exact[path], blind[key]) = (thing, thing);
        }
    }

    /// <summary>拿掉一样，文件夹连里面的一起。</summary>
    public void Drop(string id)
    {
        lock (gate)
        {
            if (!things.Remove(id, out var thing)) return;
            if (thing.IsFile && Lift(id)) return;
            Set(things.Where(one => HasWay(one.Key)).ToDictionary());
        }

        bool HasWay(string at)
        {
            var seen = new HashSet<string>();
            while (at != root)
            {
                if (!seen.Add(at) || !things.TryGetValue(at, out var thing) || thing.Up is null) return false;
                at = thing.Up;
            }
            return true;
        }
    }
}
