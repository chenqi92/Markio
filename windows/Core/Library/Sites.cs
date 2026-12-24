using System.Globalization;

namespace Markio;

/// <summary>隔多久看一眼。</summary>
internal sealed record Pace
{
    /// <summary>系统会说文件夹变了，偶尔漏掉一次也能补上。</summary>
    public TimeSpan Look { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>有的网络盘不会说，全靠自己看。</summary>
    public TimeSpan LookBlindly { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan Sync { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>写完以后歇一会儿再同步，接着写就接着等。</summary>
    public TimeSpan Settle { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>挡不住同时写的服务器，写完隔这么久回头核实一次。</summary>
    public TimeSpan Recheck { get; init; } = Engine.Crossing + TimeSpan.FromSeconds(1);

    /// <summary>刚叫醒过，这么久之内不再从头来。</summary>
    public TimeSpan Doze { get; init; } = TimeSpan.FromSeconds(10);
}

/// <summary>一处来源正在用的东西。</summary>
internal sealed class Site
{
    public Folder? Folder { get; set; }
    public Ledger? Ledger { get; set; }
    public Engine? Engine { get; set; }
    public PlaceStatus Status { get; set; } = new();

    /// <summary>打开应用以后看过一遍了，名单是全的。</summary>
    public bool IsSurveyed { get; set; }

    /// <summary>应用里写过几次，<see cref="Sent"/> 是传成的那一趟算到了第几次。</summary>
    public int Written { get; set; }
    public int Sent { get; set; }
    public bool IsDirty => Written > Sent;

    /// <summary>正换到别的地方去，这会儿不看也不同步。</summary>
    public bool IsSwapping { get; set; }

    /// <summary>密码不对，在等人来填。</summary>
    public bool IsLockedOut => Status.Kind == TroubleCode.BadCredentials;
    public Turns Surveys { get; } = new();
    public Turns Syncs { get; } = new();
    public List<Chore> Minding { get; } = [];
    public Chore? Waiting { get; set; }
    public Chore? Recheck { get; set; }
    public FolderWatch? Watch { get; set; }

    /// <summary>不再隔一会儿看一眼。正看着、传着的不打断。</summary>
    public void Doze()
    {
        foreach (var chore in Minding) chore.Cancel();
        Minding.Clear();
    }

    /// <summary>全停下来，等手上的收好尾。</summary>
    public async Task Rest()
    {
        List<Chore> all = [.. Minding, .. new[] { Waiting, Recheck }.OfType<Chore>()];
        Doze();
        (Waiting, Recheck) = (null, null);
        foreach (var chore in all) chore.Cancel();
        await Task.WhenAll(Syncs.Stop(), Surveys.Stop());
        foreach (var chore in all) await chore.Ended();
        Watch?.Dispose();
        Watch = null;
    }
}

/// <summary>
/// 全部来源的家底。原件永远是文件夹里的 Markdown，这里的目录和索引都能从文件重新算出来。
/// </summary>
/// <remarks>除了 <see cref="Records"/> 和 <see cref="Hub"/>，别的只在 <see cref="Lane"/> 上动。</remarks>
internal sealed class Sites(string home, string files, string device, ISecretStore secrets, ITransport transport, Pace pace)
{
    private const string Synced = "synced";

    // 第一次用到才打开，建资料库的那一下多半在画界面的线程上。
    private Roster? roster;
    private Records? records;
    private Rescues? rescues;
    private Marks? marks;
    private Sessions? sessions;
    private Dictionary<PlaceId, Site>? all;

    public Lane Lane { get; } = new();
    public Hub Hub { get; } = new();
    public Pace Pace => pace;
    public string Device => device;

    public Records Records => records ??= new Records(home);

    public Rescues Rescues => rescues ??= new Rescues(Path.Combine(home, "drafts"));

    public Marks Marks => marks ??= new Marks(home);

    public Sessions Sessions => sessions ??= new Sessions(home, Lane);

    /// <summary>人指定过照什么编码读的，这次打开应用期间记着。</summary>
    public Dictionary<DocId, Markio.Text.TextEncoding> Codings { get; } = [];

    /// <summary>直接打开的几个文件，不属于哪个来源。</summary>
    public Dictionary<DocId, Loose> Loose { get; } = [];

    /// <summary>上次打开过、这次还没碰的，照记下的位置找回来。</summary>
    public Loose? LooseOf(DocId id)
    {
        if (Loose.TryGetValue(id, out var ready)) return ready;
        if (Marks.Entries.Find(one => one.Id == id && one.Place is null) is not { } entry) return null;
        return Loose[id] = new Loose(id, entry.Path);
    }

    public Loose? LooseAt(string file) => Loose.Values.FirstOrDefault(one => one.File.Equals(file, Joining.Comparison));

    /// <summary>这个文件在哪个来源的哪里，不只文档。都不在、系统和同步自己留着用的，是空的。</summary>
    public (PlaceId Place, string Path)? SpotOf(string file)
    {
        var real = Path.Combine(Joining.Real(Path.GetDirectoryName(file) ?? file), Path.GetFileName(file));
        foreach (var place in Places)
        {
            string root;
            try
            {
                root = Joining.Real(FolderOf(place.Id).Root);
            }
            catch (Exception error) when (error is Trouble or IOException or UnauthorizedAccessException)
            {
                continue;
            }
            if (!Joining.IsInside(real, root)) continue;
            var path = Path.GetRelativePath(root, real).Replace(Path.DirectorySeparatorChar, '/');
            if (Paths.IsSound(path)) return (place.Id, path);
        }
        return null;
    }

    private Roster Roster => roster ??= new Roster(home, files);

    private Dictionary<PlaceId, Site> All => all ??= Roster.Entries.ToDictionary(entry => entry.Place.Id, _ => new Site());

    /// <summary>都停了、都做完了才能叫。</summary>
    public void Close()
    {
        foreach (var site in all?.Values.AsEnumerable() ?? []) site.Ledger?.Dispose();
        records?.Dispose();
        (transport as IDisposable)?.Dispose();
    }

    public static Trouble Unknown() => new(TroubleCode.NotFound, "这个来源已经断开了");

    public static Trouble Gone() => new(TroubleCode.NotFound, "这一篇不在了，可能在别处被删掉或挪走了");

    // 来源

    public List<Place> Places => [.. Roster.Entries.Select(entry => entry.Place)];

    /// <summary>断开了的，文件还在原处。</summary>
    public IReadOnlyList<Roster.Entry> Left => Roster.Left;

    public Site? Find(PlaceId place) => All.GetValueOrDefault(place);

    public Site Site(PlaceId place) => Find(place) ?? throw Unknown();

    public Place Place(PlaceId place) => Entry(place).Place;

    private Roster.Entry Entry(PlaceId place) => Roster.Entries.FirstOrDefault(entry => entry.Place.Id == place) ?? throw Unknown();

    public Place Join(Roster.Entry entry)
    {
        var sites = All;
        Roster.Add(entry);
        sites[entry.Place.Id] = new Site();
        FolderOf(entry.Place.Id);
        return entry.Place;
    }

    public void Change(Place place) => Roster.Change(Entry(place.Id) with { Place = place });

    public Site? Drop(PlaceId place)
    {
        if (Find(place) is not { } site) return null;
        Roster.Drop(place);
        All.Remove(place);
        return site;
    }

    public async Task Rest()
    {
        foreach (var site in All.Values.ToList()) await site.Rest();
    }

    public Folder FolderOf(PlaceId place) => Site(place).Folder ??= Roster.FolderOf(Entry(place));

    /// <summary>要往里写的时候用。</summary>
    public Folder Writable(PlaceId place)
    {
        var about = Place(place);
        return about.IsReadOnly ? throw new Trouble(TroubleCode.ReadOnly, $"“{about.Name}”设成了只看不改") : FolderOf(place);
    }

    public void Update(PlaceId place, Func<PlaceStatus, PlaceStatus> work)
    {
        if (Find(place) is not { } site) return;
        var status = work(site.Status);
        if (status == site.Status) return;
        site.Status = status;
        Hub.Tell(new LibraryEvent.Status(place));
    }

    // 同步要用的

    public bool IsRemote(PlaceId place) => Place(place).Origin is Origin.WebDav or Origin.S3;

    /// <summary>不同步的来源没有。</summary>
    public Ledger? LedgerOf(PlaceId place)
    {
        var site = Site(place);
        if (!IsRemote(place)) return null;
        if (site.Ledger is { } ready) return ready;
        var ledger = site.Ledger = OpenLedger(place);
        if (LastSynced(ledger) is { } last) Update(place, status => status with { LastSynced = last });
        return ledger;
    }

    /// <summary>上次同步成是什么时候。换了服务器的不算。</summary>
    public static DateTimeOffset? LastSynced(Ledger ledger) =>
        long.TryParse(ledger.Fact(Synced), CultureInfo.InvariantCulture, out var last) ? DateTimeOffset.FromUnixTimeMilliseconds(last) : null;

    public Ledger OpenLedger(PlaceId place) => new(Path.Combine(home, "sync", $"{place}.sqlite"));

    public void MarkSynced(PlaceId place, DateTimeOffset date) =>
        Passing.Try(() => Find(place)?.Ledger?.SetFact(Synced, date.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)));

    /// <summary>应用里删的、改的名，不见了不用再问。</summary>
    public void Allow(IEnumerable<string> paths, PlaceId place) => LedgerOf(place)?.Allow(paths);

    public IRemote? Remote(Origin origin, string secret) => origin.Remote(secret, transport);

    public Engine EngineOf(PlaceId place)
    {
        var site = Site(place);
        if (site.Engine is { } ready) return ready;
        var about = Place(place);
        var ledger = LedgerOf(place) ?? throw Unknown();
        var secret = Secret(place) ?? throw new Trouble(TroubleCode.BadCredentials, $"这台电脑上没有“{about.Name}”的密码，重新填一次就好");
        var remote = Remote(about.Origin, secret) ?? throw Unknown();
        var records = Records;
        return site.Engine = new Engine(FolderOf(place), remote, ledger, device)
        {
            IsWriting = !about.IsReadOnly,
            Keep = (path, old) => records.Keep(old, path, place),
            Progress = (done, all) => Tell(place, done, all),
        };
    }

    /// <summary>做到第几件了。几件的不说；几千件的时候，一件说一次也太吵。</summary>
    private void Tell(PlaceId place, int done, int all)
    {
        if (all < 10 || done != all && done % Math.Max(1, all / 100) != 0) return;
        _ = Lane.Run(() =>
        {
            Update(place, status => status with { Progress = new Progress(done, all) });
            return Task.CompletedTask;
        });
    }

    public string? Secret(PlaceId place) => secrets.Secret(SecretName(place));

    public void SetSecret(string? secret, PlaceId place) => secrets.Set(SecretName(place), secret);

    private static string SecretName(PlaceId place) => $"place-{place}";
}
