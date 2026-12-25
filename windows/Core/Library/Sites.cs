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

    /// <summary>对面会说哪里变了的，隔这么久还是要全看一遍。</summary>
    public TimeSpan Whole { get; init; } = TimeSpan.FromMinutes(5);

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

    /// <summary>自建服务端 `/api/v1/*` 客户端与 ETag 条件缓存。</summary>
    public ServerApiClient? ServerApi { get; set; }

    private Task changing = Task.CompletedTask;

    /// <summary>接连改设置的排着队来。用完放手，下一个才轮得到。</summary>
    public async Task<IDisposable> Queue()
    {
        var (before, mine) = (changing, new TaskCompletionSource());
        changing = mine.Task;
        await before;
        return new Turn(mine);
    }

    private sealed class Turn(TaskCompletionSource mine) : IDisposable
    {
        public void Dispose() => mine.TrySetResult();
    }

    /// <summary>正换到别的地方去，这会儿不看也不同步。</summary>
    public bool IsSwapping { get; set; }

    /// <summary>密码不对、证书不认，在等人来。</summary>
    public bool IsLockedOut => Status.Kind is TroubleCode.BadCredentials or TroubleCode.Untrusted;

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

    /// <summary>挂得好好的，对面一变就会说，不用隔一会儿就自己去看。</summary>
    public bool IsHearing { get; set; }

    /// <summary>一秒一秒地数还要歇多久的。</summary>
    public Chore? Ticking { get; set; }

    public Journal? Journal { get; set; }

    /// <summary>正单独取着的附件，几个地方一起要的是同一次。</summary>
    public Dictionary<string, Bringing> Bringing { get; } = Paths.Table<Bringing>();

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
        List<Chore> all = [.. Minding, .. new[] { Waiting, Recheck, Resume, Listening, Ticking }.OfType<Chore>()];
        List<Task> brought = [.. Bringing.Values.Select(one => one.Stopped())];
        Doze();
        (Waiting, Recheck, Resume, Listening, Ticking, IsHearing) = (null, null, null, null, null, false);
        foreach (var chore in all) chore.Cancel();
        await Task.WhenAll([Syncs.Stop(), Surveys.Stop(), .. brought]);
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
/// <param name="transport">给了就都走它，不然每处来源各走各的。</param>
internal sealed class Sites(string home, string files, string device, ISecretStore secrets, ITransport? transport, Pace pace, INetwork network)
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

    public Vouched Vouched => vouched ??= new Vouched(home);
    private Vouched? vouched;

    public Wires Wires => wires ??= new Wires(transport, Vouched, home);
    private Wires? wires;

    public INetwork Network => network;

    public SignIn SignIn => signIn ??= new SignIn(Wires.Plain);
    private SignIn? signIn;

    public Lane Lane { get; } = new();
    public Hub Hub { get; } = new();
    public Pace Pace => pace;
    public string Home => home;
    public string Device => device;

    /// <summary>正在开着供别的设备直连的正本服务。</summary>
    public Dictionary<PlaceId, PeerServer> PeerServers { get; } = [];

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
        foreach (var server in PeerServers.Values) server.Stop();
        PeerServers.Clear();
        foreach (var site in all?.Values.AsEnumerable() ?? []) site.Ledger?.Dispose();
        records?.Dispose();
        wires?.Dispose();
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
        foreach (var server in PeerServers.Values) server.Stop();
        PeerServers.Clear();
        await Task.WhenAll(All.Values.ToList().Select(site => site.Rest()));
    }

    public Folder FolderOf(PlaceId place)
    {
        var site = Site(place);
        if (site.Folder is { } ready) return ready;
        site.Folder = Roster.FolderOf(Entry(place));
        // 没取的附件磁盘上看不见，名字却是占着的：新放进来的不能叫一样的名字。
        Passing.Try(() =>
        {
            if (LedgerOf(place) is { } ledger) site.Folder.Reserved = path => ledger.LaterAt(path) is not null;
        });
        return site.Folder;
    }

    /// <summary>要往里写的时候用。</summary>
    public Folder Writable(PlaceId place)
    {
        var about = Place(place);
        return about.IsReadOnly || about.Origin.IsAlwaysReadOnly
            ? throw new Trouble(TroubleCode.ReadOnly, $"“{about.Name}”设成了只看不改")
            : FolderOf(place);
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
        var later = ledger.Laters().Count;
        Update(place, status => status with { LastSynced = LastSynced(ledger) ?? status.LastSynced, Later = later });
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

    /// <summary>只认是哪一处，不连。</summary>
    public string? IdentityOf(Origin origin) => origin.Remote("", Wires.Plain)?.Identity;

    /// <summary>还没定下来的，另拉一根线去问一句，问完就断。</summary>
    public async Task<T> Briefly<T>(Origin origin, Key key, Func<IRemote, Task<T>> work)
    {
        var wire = Wires.Make(origin);
        try
        {
            return await work(origin.Remote(key.Secret, wire, key) ?? throw new Trouble(TroubleCode.BadServer, "没有填服务器地址"));
        }
        catch (Refused refused)
        {
            throw refused.Trouble;
        }
        finally
        {
            Wires.Close(wire);
        }
    }

    /// <summary>一层一层点着挑文件夹用的。</summary>
    public Task<T> Browse<T>(Origin origin, Key key, Func<IBrowsing, Task<T>> work) =>
        Briefly(origin, key, remote => work(remote as IBrowsing ?? throw new Trouble(TroubleCode.Other, "这种来源不能点着挑文件夹")));

    /// <summary>这一处正用着的凭据，没有就说清楚。</summary>
    public Key KeyFor(PlaceId place) => KeyOf(place) ?? throw new Trouble(TroubleCode.BadCredentials, $"这台电脑上没有“{Place(place).Name}”的密码，重新填一次就好");

    public Engine EngineOf(PlaceId place)
    {
        var site = Site(place);
        if (site.Engine is { } ready) return ready;
        var about = Place(place);
        var ledger = LedgerOf(place) ?? throw Unknown();
        var key = KeyFor(place);
        var remote = about.Origin.Remote(key.Secret, Wires.For(place, about.Origin), key) ?? throw Unknown();
        var records = Records;
        return site.Engine = new Engine(FolderOf(place), remote, ledger, device)
        {
            IsWriting = !about.IsReadOnly,
            Habits = about.Habits,
            IsMetered = () => network.IsMetered,
            Journal = JournalOf(place),
            // 勾过的文件夹在别处改了名，设置跟着改。引擎在后台，名单只在这条道上动。
            Rechoose = habits => Lane.Run(() =>
            {
                if (Find(place) == site) Change(Place(place) with { Habits = habits });
                return Task.CompletedTask;
            }),
            Gap = pace.Gap,
            Keep = (path, old) => records.Keep(old, path, place),
            Progress = (done, all) => Tell(place, done, all),
        };
    }

    /// <summary>同步记录。账号、令牌不许写进去。</summary>
    public Journal JournalOf(PlaceId place)
    {
        var site = Site(place);
        return site.Journal ??= new Journal(LedgerOf(place) ?? throw Unknown(), () => DateTimeOffset.UtcNow, () => Hidden(site, Place(place).Origin));
    }

    private static IEnumerable<string> Hidden(Site site, Origin origin)
    {
        if (site.Key is { } key)
        {
            if (Grant.Of(key.Secret) is not { Inside: var inside })
            {
                if (key.Secret.Length > 0) yield return key.Secret;
            }
            else foreach (var word in (string?[])[inside.Access, inside.Refresh, inside.Account]) if (!string.IsNullOrEmpty(word)) yield return word;
        }
        if (origin switch { Origin.WebDav dav => dav.User, Origin.S3 s3 => s3.KeyId, Origin.Git git => git.User, Origin.Dropbox box => box.Account, Origin.Baidu baidu => baidu.Account, _ => "" } is { Length: > 0 } user) yield return user;
    }

    /// <summary>名字不分大小写的：这台设备的磁盘，或者对面。</summary>
    public bool IsCaseBlind(PlaceId place) => FolderOf(place).IsCaseBlind || Place(place).Origin is Origin.OneDrive or Origin.Dropbox;

    /// <summary>应用里给一整夹改了名：勾过、去掉过的还是它，里面没取的附件也跟着走。</summary>
    public void MoveFolder(string old, string now, PlaceId place)
    {
        if (LedgerOf(place) is not { } ledger) return;
        ledger.MoveLaters(ledger.LatersIn(old).Select(one => (one.Path, now + Paths.Composed(one.Path)[Paths.Composed(old).Length..])));
        var about = Place(place);
        if (Engine.Renamed(about.Habits, old, now, IsCaseBlind(place)) is not { } next) return;
        Change(about with { Habits = next });
        ledger.SetLines(Ledger.FollowedFact, ledger.Lines(Ledger.FollowedFact).Append(old));
        Site(place).Engine?.Adopt(next);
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
        if (site.Key is null)
        {
            if (Secret(place) is { } secret) Adopt(KeyFor(secret), place, secret);
            else if (Place(place).Origin is Origin.Peer) Adopt(KeyFor(""), place, "");
        }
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

/// <summary>单独取着的一个附件。要的人都不要了才停。</summary>
internal sealed class Bringing(Func<CancellationToken, Action<long, long?>, Task> work)
{
    private readonly CancellationTokenSource stop = new();
    private readonly List<Action<long, long?>> ears = [];
    private Task? task;
    private int count;

    /// <summary>取完了，或者停了。</summary>
    public bool IsOver => task is null or { IsCompleted: true } || stop.IsCancellationRequested;

    /// <summary>只在 <see cref="Lane"/> 上叫。</summary>
    public async Task Join(Action<long, long?>? hear, CancellationToken cancel)
    {
        count++;
        if (hear is not null) lock (ears) ears.Add(hear);
        task ??= work(stop.Token, Tell);
        try
        {
            await task.WaitAsync(cancel);
        }
        finally
        {
            if (hear is not null) lock (ears) ears.Remove(hear);
            if (--count == 0) stop.Cancel();
        }
    }

    private void Tell(long done, long? all)
    {
        Action<long, long?>[] now;
        lock (ears) now = [.. ears];
        foreach (var hear in now) hear(done, all);
    }

    public Task Stopped()
    {
        stop.Cancel();
        return task is null ? Task.CompletedTask : Crowd.Ended(task);
    }
}
