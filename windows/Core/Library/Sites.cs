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

    /// <summary>攒着推的，停笔这么久才推。</summary>
    public TimeSpan Pause { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>两次推送至少隔这么久。</summary>
    public TimeSpan Gap { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>挂着等的，挂了这么久才说变了，是真的有人在改。</summary>
    public TimeSpan Steady { get; init; } = TimeSpan.FromSeconds(10);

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

    /// <summary>应用里上次写是什么时候。</summary>
    public long? LastWrite { get; set; }

    /// <summary>不等停笔了，下一趟就推：离开了那一篇、切到了后台、点了“现在同步”。</summary>
    public bool IsUrgent { get; set; }

    /// <summary>递给对面的凭据。令牌会换，全应用只能有这一个在换。</summary>
    public Key? Key { get; set; }

    /// <summary>正换到别的地方去，这会儿不看也不同步。</summary>
    public bool IsSwapping { get; set; }

    /// <summary>密码不对，在等人来填。</summary>
    public bool IsLockedOut => Status.Kind == TroubleCode.BadCredentials;

    /// <summary>仓库大得这台电脑放不下。再试也一样，还每次都要拉几百 MB，等人来点。</summary>
    public bool IsOverfull { get; set; }

    /// <summary>自己不用再试了，等人来。</summary>
    public bool IsStuck => IsLockedOut || IsOverfull;
    public Turns Surveys { get; } = new();
    public Turns Syncs { get; } = new();
    public List<Chore> Minding { get; } = [];
    public Chore? Waiting { get; set; }
    public Chore? Recheck { get; set; }

    /// <summary>对面让歇一会儿，到点了再试的那一次。</summary>
    public Chore? Resume { get; set; }

    /// <summary>挂着等对面说变了的那一条。</summary>
    public Chore? Listening { get; set; }

    /// <summary>它自己说过歇一会儿再挂的，到什么时候。</summary>
    public long ListenAgain { get; set; }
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
        List<Chore> all = [.. Minding, .. new[] { Waiting, Recheck, Resume, Listening }.OfType<Chore>()];
        Doze();
        (Waiting, Recheck, Resume, Listening) = (null, null, null, null);
        foreach (var chore in all) chore.Cancel();
        await Task.WhenAll(Syncs.Stop(), Surveys.Stop());
        foreach (var chore in all) await chore.Ended();
        // 正换着令牌的，等新的存好：旧的已经作废，丢了就要重新登录。没有回音的不一直等。
        if (Key is { } key) await Task.WhenAny(key.Settled(), Task.Delay(TimeSpan.FromSeconds(5)));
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
    private readonly Vault vault = new(secrets);

    /// <summary>登录换来的，照拿来时的样子找正用着的那一个。</summary>
    private readonly Dictionary<string, Key> grants = [];

    public SignIn SignIn { get; } = new(transport);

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
        site.Key = null;
        return site;
    }

    public async Task Rest()
    {
        await Task.WhenAll(All.Values.ToList().Select(site => site.Rest()));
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

    public bool IsRemote(PlaceId place) => Place(place).Origin.IsRemote;

    /// <summary>写的先攒着，停笔一会儿再一起推的。</summary>
    public bool IsBatched(PlaceId place) => Place(place).Origin is Origin.Git;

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

    /// <summary>应用里挪的：不用再问，还要记下挪到了哪里，挪的时候改过链接也认得出是同一篇。</summary>
    public void Move(IReadOnlyList<(string Old, string Now)> all, PlaceId place)
    {
        Allow(all.Select(one => one.Old), place);
        LedgerOf(place)?.Move(all);
    }

    public IRemote? Remote(Origin origin, string secret) => origin.Remote(secret, transport);

    public IRemote? Remote(Origin origin, Key key) => origin.Remote(key.Secret, transport, key);

    /// <summary>一层一层点着挑文件夹用的。</summary>
    public IBrowsing Browse(Origin origin, Key key) => Remote(origin, key) as IBrowsing ?? throw new Trouble(TroubleCode.Other, "这种来源不能点着挑文件夹");

    /// <summary>这一处正用着的凭据，没有就说清楚。</summary>
    public Key KeyFor(PlaceId place) => KeyOf(place) ?? throw new Trouble(TroubleCode.BadCredentials, $"这台电脑上没有“{Place(place).Name}”的密码，重新填一次就好");

    public Engine EngineOf(PlaceId place)
    {
        var site = Site(place);
        if (site.Engine is { } ready) return ready;
        var about = Place(place);
        var ledger = LedgerOf(place) ?? throw Unknown();
        var remote = Remote(about.Origin, KeyFor(place)) ?? throw Unknown();
        var records = Records;
        return site.Engine = new Engine(FolderOf(place), remote, ledger, device)
        {
            IsWriting = !about.IsReadOnly,
            Gap = pace.Gap,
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

    private string? Secret(PlaceId place) => vault.Secret(SecretName(place));

    public void SetSecret(string? secret, PlaceId place) => vault.Set(SecretName(place), secret);

    /// <summary>没有存着密码就是空的。</summary>
    public Key? KeyOf(PlaceId place)
    {
        var site = Site(place);
        if (site.Key is null && Secret(place) is { } secret) Adopt(KeyFor(secret), place, secret);
        return site.Key;
    }

    /// <summary>
    /// 同一次登录只有一个在用：看仓库、连上、两处来源用同一份的，都是它。令牌换一次旧的就作废，各换各的，先换的那一份就丢了。
    /// </summary>
    public Key KeyFor(string secret)
    {
        if (Grant.Of(secret) is null) return new Key(secret, SignIn);
        if (!grants.TryGetValue(secret, out var key)) grants[secret] = key = new Key(secret, SignIn);
        return key;
    }

    /// <summary>从现在起这一处就用它。换了新的令牌，也由它存回密钥库。</summary>
    /// <param name="saved">密钥库里现在存着的。</param>
    public void Adopt(Key key, PlaceId place, string saved)
    {
        var site = Site(place);
        if (site.Key != key)
        {
            site.Key = key;
            // 断开了的、换过密码的，晚到的回音不能把新的盖掉。
            key.Store += secret =>
            {
                if (site.Key == key) SetSecret(secret, place);
            };
        }
        // 定下来之前就换过的，补存一次。
        if (key.Secret is var now && now != saved) SetSecret(now, place);
    }

    private static string SecretName(PlaceId place) => $"place-{place}";
}
