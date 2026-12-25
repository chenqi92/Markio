namespace Markio;

/// <summary>让一个文件夹和远端保持一致。</summary>
/// <remarks>
/// 每一篇都先<b>并进来</b>再<b>写回去</b>：对面有新的，先并进本地，记下“说好的这一版”；本地和它不一样，
/// 再带着它的版本写给对面。说好的那一版因此永远是对面真有过、而且本地已经包含的，断在哪一步都只是重来。
/// <para>它的活都要等磁盘，得在后台线程上跑。</para>
/// </remarks>
internal sealed partial class Engine(Folder folder, IRemote remote, Ledger ledger, string device)
{
    public sealed class Report
    {
        /// <summary>本地内容被换过的。</summary>
        public HashSet<string> Pulled { get; } = Paths.Set();
        public List<string> Clashes { get; } = [];

        /// <summary>没同步成的，和原因。</summary>
        public Dictionary<string, string> Troubles { get; } = Paths.Table<string>();

        /// <summary>对面有、这里不碰的，和原因。不算没同步成。</summary>
        public List<Untouched> Untouched { get; } = [];

        /// <summary>少了一大批，等人确认的。</summary>
        public List<string> Held { get; set; } = [];

        /// <summary>登录失效、断网这些，剩下的都没做。</summary>
        public Trouble? Stopped { get; set; }

        /// <summary>这一趟动过东西。</summary>
        public bool DidWork { get; set; }

        /// <summary>对面不让写了，它的原话。</summary>
        public string? Refused { get; set; }

        /// <summary>本地有要传的，这一趟说好了先不传。</summary>
        public bool IsWaiting { get; set; }

        /// <summary>只发的时候，对面多出来、改过、删掉的，没有跟，和原因。</summary>
        public List<Untouched> Left { get; } = [];

        /// <summary>先没取的附件有几个。</summary>
        public int Later { get; set; }
    }

    /// <summary>写完隔这么久再看还在，才算没被同时写的人盖掉。看过之前少了的都补回去，不去猜是谁删的。</summary>
    public static readonly TimeSpan Crossing = TimeSpan.FromSeconds(30);

    /// <summary>像是只传了一半的，最多等这么久。</summary>
    public static readonly TimeSpan HalfSent = TimeSpan.FromMinutes(10);

    /// <summary>不往对面写：只看不改的，说好了只收的。</summary>
    public bool IsWriting { get => field && habits.Direction != Direction.Receive; init; } = true;

    /// <summary>对面的要不要拿过来。</summary>
    private bool IsTaking => habits.Direction != Direction.Send;

    /// <summary>同时处理几篇。</summary>
    public int Width { get; init; } = 4;

    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.UtcNow;

    /// <summary>只往前走的钟，隔多久再试用它。</summary>
    public Func<long> Ticks { get; init; } = System.Diagnostics.Stopwatch.GetTimestamp;

    /// <summary>覆盖、删除之前留一份底，给的是位置和原来的内容。</summary>
    public Action<string, byte[]> Keep { get; init; } = (_, _) => { };

    /// <summary>这台设备上怎么同步。</summary>
    public Habits Habits { get => habits; init => habits = value; }
    private Habits habits = new();

    /// <summary>应用里给勾过的文件夹改了名：下一轮照新的来。</summary>
    public void Adopt(Habits now) => habits = now;

    /// <summary>勾过的文件夹改了名，跟着改的。存好了才接着做。</summary>
    public Func<Habits, Task> Rechoose { get; init; } = _ => Task.CompletedTask;

    /// <summary>这会儿的网是不是按流量算钱。取每一个以前都问，半路换了网也算数。</summary>
    public Func<bool> IsMetered { get; init; } = () => false;

    /// <summary>同步记录。不给就不记。</summary>
    public Journal? Journal { get; init; }

    /// <summary>这一趟要动手的里做完了第几件，一共几件。只看一眼就过去的不算。</summary>
    public Action<int, int> Progress { get; init; } = (_, _) => { };

    /// <summary>同步到没有事可做。连目录都列不出来才报错，单个文件的失败记在结果里。</summary>
    /// <param name="isHolding">这一趟只把对面的取进来，本地的先不动对面。攒着的来源才用得上。</param>
    /// <param name="pause">这么久之内刚写过的先不传，多半是别的程序正写着。</param>
    public async Task<Report> Run(CancellationToken cancel = default, bool isHolding = false, TimeSpan pause = default)
    {
        try
        {
            var report = await Go(isHolding, pause, cancel);
            isBusy = false;
            Journal?.End(report.Stopped is { } stopped ? Plainly(stopped) : null, report.Troubles);
            return report;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Journal?.End(Plainly(Trouble.Of(error, "同步")));
            throw;
        }
        catch (OperationCanceledException)
        {
            Journal?.Close();
            throw;
        }
        finally
        {
            isBusy = false;
        }
    }

    /// <summary>还要歇几秒每次都不一样，不能每次都当成另一个原因。</summary>
    private static string Plainly(Trouble trouble) => trouble.Code == TroubleCode.Busy && trouble.Message.IndexOf('，') is > 0 and var end ? trouble.Message[..end] : trouble.Message;

    /// <summary>对着对面开工以前要认的几样，单独取一个的时候也要。</summary>
    private void Meet()
    {
        lock (gate)
        {
            ledger.Belong(remote.Identity);
            remote.Use(ledger, IsWriting);
        }
    }

    private readonly Lock gate = new();

    /// <summary>正有一趟在跑。</summary>
    private volatile bool isBusy;

    private async Task<Report> Go(bool isHolding, TimeSpan pause, CancellationToken cancel)
    {
        Meet();
        isBusy = true;
        turn++;
        var (traits, report) = (await Connect(cancel), new Report { Refused = Refusal });
        const int most = 6;
        for (var round = 1; round <= most; round++)
        {
            report.Troubles.Clear();
            var again = await Go(traits, report, isHolding, pause, round == most, cancel);
            if (again.Count == 0 || report.Stopped is not null) break;
            if (round < most) continue;
            // 正好在最后一趟知道对面不让写的，不用再等谁。
            if (report.Refused is not null) break;
            foreach (var path in again) report.Troubles[path] = "一直有人在改，先放一放";
            // 也可能是服务器换了脾气，下次重新试一遍它会什么。
            ledger.Traits = null;
        }
        ledger.Sweep();
        return report;
    }

    /// <summary>能挂着等它说变了的来源才有。</summary>
    public IListening? Ear => remote as IListening;

    /// <summary>那一批确实不要了，下一趟照删。</summary>
    public void Approve(IEnumerable<string> paths) => ledger.Allow(paths);

    /// <summary>不是真删的：忘掉以前说好的，下一趟从还有的那一边补齐。</summary>
    public void PutBack(IEnumerable<string> paths) => ledger.Forget(paths);

    /// <summary>只看不改的，这次打开以后看过一眼了。</summary>
    private RemoteTraits? looked;

    private async Task<RemoteTraits> Connect(CancellationToken cancel)
    {
        if (looked is not null) return looked;
        if (ledger.Traits is { } known)
        {
            remote.Recall(known);
            return known;
        }
        var traits = await remote.Probe(IsWriting, cancel);
        // 只读时没试过写，以后能写了要重新试。Git 会什么是定好的，不用。
        if (IsWriting || batch is not null) ledger.Traits = traits;
        // 列目录时一样看得出那个文件夹在不在，不用一趟多问一次。
        else if (remote.IsExact) looked = traits;
        return traits;
    }

    // 一趟

    /// <summary>一趟里大家共用的。</summary>
    /// <param name="Leaving">上次去删、没等到回音的。</param>
    /// <param name="Heavy">单独推也太大的，和当时的内容。</param>
    /// <param name="Before">上一趟本地有哪些，内容是什么。</param>
    private sealed record Pass(
        RemoteTraits Traits, Dictionary<string, List<Ledger.Sent>> Sent, HashSet<string> Leaving, Dictionary<string, string> Heavy, Dictionary<string, Ledger.Known> Before)
    {
        /// <summary>归不归这台设备管。跟着改名的，原来那里的还算。</summary>
        public Func<string, bool> Holds { get; init; } = _ => true;

        /// <summary>本地每个文件的内容。</summary>
        public Dictionary<string, string> Hashes { get; set; } = [];

        /// <summary>不归这里管的，本地的、对面的。只拿来认挪没挪过去。</summary>
        public List<Item> Outside { get; } = [];
        public List<Item> Beyond { get; } = [];

        /// <summary>这一趟刚不归这里管的。</summary>
        public HashSet<string> Released { get; } = Paths.Set();

        /// <summary>对面有、说好了先不取的，照对面的位置放。</summary>
        public Dictionary<string, Ledger.Later> Laters { get; } = Paths.Table<Ledger.Later>();

        /// <summary>它们这会儿在对面是哪一版。</summary>
        public Dictionary<string, RemoteVersion> Pending { get; } = Paths.Table<RemoteVersion>();

        /// <summary>只发的时候没有跟的。</summary>
        public Dictionary<string, (string Why, string Print)> Left { get; } = Paths.Table<(string, string)>();

        public HashSet<string> Held { get; set; } = [];

        /// <summary>只取不传：还没到推的时候，或者对面不让写了。本地删的、改名的也都先放着。</summary>
        public bool IsHolding { get; init; }

        /// <summary>这么久之内刚写过的先放着。</summary>
        public TimeSpan Pause { get; init; }

        /// <summary>有刚写过的在等，删的也跟着等：可能是同一篇挪了地方，不能旧的先没了，新的还没到。</summary>
        public bool IsPausing { get; set; }

        /// <summary>攒着还没推的。</summary>
        public List<Staged> Basket { get; } = [];

        /// <summary>取来的、还没记进账本的。</summary>
        public List<Action> Landed { get; } = [];

        /// <summary>其中最早的那一条是什么时候的。</summary>
        public long Since { get; set; }

        /// <summary>本地改过名的：原来在哪里，现在在哪里。</summary>
        public List<(string Old, string Now)> Shifts { get; } = [];

        /// <summary>这一夹本地还在。</summary>
        public Func<string, bool> IsHere { get; init; } = _ => true;

        /// <summary>换了名字的，旧名字不算丢了。</summary>
        public HashSet<string> Renamed { get; } = Paths.Set();

        /// <summary>本地新冒出来、照规矩不推的。</summary>
        public List<Item> Strays { get; } = [];

        /// <summary>本地新冒出来、这会儿读不出来的，或者对面那里看不了的，也就还没传。</summary>
        public List<Item> Unread { get; } = [];

        /// <summary>说好过、这一趟没看清楚的。</summary>
        public HashSet<string> Unsure { get; } = Paths.Set();

        /// <summary>这个位置在本地的哪一夹里，那一夹这会儿读不出来。</summary>
        public Func<string, bool> Hides { get; init; } = _ => false;

        /// <summary>比过的那几篇都有哪些话，一趟里每一篇只读一次。</summary>
        public Dictionary<string, HashSet<string>?> Lines { get; } = [];

        /// <summary>应用里挪过去的，那里照规矩不推，也还是原来那一篇。</summary>
        public HashSet<string> Moved { get; } = Paths.Set();

        /// <summary>挪到了推不上去的地方，对面原来那份先不删：原来在哪里，现在在哪里。</summary>
        public Dictionary<string, string> Kept { get; } = Paths.Table<string>();

        /// <summary>本地哪一个文件正好是对面的这一份内容。</summary>
        public Dictionary<string, string> Twins { get; } = [];

        public List<Ledger.Sent> SentTo(string path) => Sent.GetValueOrDefault(path) ?? [];
    }

    private sealed class Outcome
    {
        public string? Pulled { get; set; }
        public string? Clash { get; set; }

        /// <summary>还要再来一趟的。</summary>
        public string? Again { get; set; }
        public bool DidWork { get; set; }

        /// <summary>有要传的，先放着。</summary>
        public bool IsWaiting { get; set; }
    }

    private async Task<HashSet<string>> Go(RemoteTraits traits, Report report, bool isHolding, TimeSpan pause, bool isLast, CancellationToken cancel)
    {
        var local = folder.List();
        var there = await remote.List(cancel);
        var bases = Respelled(ledger.Bases(), local, there);
        var known = ledger.Hashes();
        var (aliases, followed) = (Aliases(local, bases, there), await Follow(bases, known, local, there));
        var reach = new Realm(habits, remote.IsCaseBlind || folder.IsCaseBlind);
        var pass = new Pass(traits, ledger.AllSent(), ledger.Leaving(), ledger.Heavy(), known)
        {
            IsHolding = isHolding || report.Refused is not null, Pause = pause, Hides = local.Hides, IsHere = path => local.Folders.Exists(folder => Paths.Same(folder, path)),
            // 整夹改了名的，原来那里说好过的还要管到底：跟着改名，不是放下不管。
            Holds = path => reach.Holds(path) || followed.Count > 0 && bases.ContainsKey(path) && followed.Any(folder => Paths.IsInside(path, folder)),
        };
        pass.Hashes = Hashes(folder, ledger, known, reach.IsWhole ? local.Items : local.Items.FindAll(item => pass.Holds(aliases?.GetValueOrDefault(item.Path) ?? item.Path)), Now(), cancel);
        report.Untouched.Clear();
        if (there.IsWhole) report.Untouched.AddRange(there.Unseen.Where(one => reach.Holds(one.Key)).OrderBy(one => one.Key, Paths.Sorting).Select(one => new Untouched(one.Key, one.Value)));
        var items = Pair(bases, local, there, aliases, pass, report);
        Remember(there, reach);
        try
        {
            var again = await Go(items, pass, report, isLast, cancel);
            Tell(pass, report);
            return again;
        }
        finally
        {
            Record(pass);
            Journal?.Flush();
        }
    }

    private async Task<HashSet<string>> Go(List<Item> items, Pass pass, Report report, bool isLast, CancellationToken cancel)
    {
        var again = await FollowRenames(items, pass, report, cancel);
        // 刚开始往那边走的，这以前少了的不算是删。
        Turn(items, pass);
        // 本地已经挪了，账本马上跟上：后面传大文件要好几分钟，断在那里的话，改过的就没有原来的可比了。
        Record(pass);
        // 仓库里写明了不要的，新的不传。早就在里面的、从里面挪过去的照常。
        items.RemoveAll(item => item is { Base: null, Remote: null } && IsIgnored(item, pass));
        FindTwins(items, pass);
        report.Held = HoldBack(items, pass);
        pass.Held = Paths.Set(report.Held);
        if (again.Count > 0) report.DidWork = true;

        // 最近动过的先做，人多半正等着它。
        var (busy, count) = (items.Where(item => IsBusy(item, pass)).ToHashSet(), 0);
        List<Item> all = [.. items.OrderByDescending(item => item.Touched).OrderBy(item => item.Stage)];
        batch?.Expect(Wanted(all, pass));
        foreach (var stage in all.GroupBy(item => item.Stage))
        {
            if (report.Stopped is not null) break;
            if (stage.Key == Stage.Removing)
            {
                KeepUnsent(stage, items, pass, report, again);
                pass.IsPausing = pass.Pause > TimeSpan.Zero && report.IsWaiting;
            }
            // 取下来的字先记好，再去等大文件。
            Record(pass);
            Journal?.Flush();
            // 推不上去的，剩下的重看一趟再说。
            if (!await Work(stage, pass, report, again, Tell, cancel)) return again;
        }
        // 反正还要再来一趟的，到时候一起推，少一个提交。
        if (report.Stopped is null && (again.Count == 0 || isLast)) await Submit(pass, report, again, cancel);
        return again;

        void Tell(Item item)
        {
            if (busy.Contains(item)) Progress(++count, busy.Count);
        }
    }

    /// <summary>真要取、要写、要删的，不是看一眼就过去的。</summary>
    private bool IsBusy(Item item, Pass pass) => item switch
    {
        { Base: null, Local: null } => IsTaking && !IsLater(item, pass),
        { Base: null } => item.Remote is not null || IsWriting,
        { Local: null, Remote: null } => false,
        { Base: { } agreed, Local: not null, Remote: { } file } => IsTaking && !agreed.IsAt(file) || IsWriting && item.Hash != agreed.Hash,
        { Remote: null } when !IsTaking => false,
        _ => !pass.Held.Contains(item.Path),
    };

    /// <summary>返回要不要接着做后面的。</summary>
    private async Task<bool> Work(IEnumerable<Item> items, Pass pass, Report report, HashSet<string> again, Action<Item> tell, CancellationToken cancel)
    {
        var (rest, offline, going) = (new Queue<Item>(items), 0, 0L);
        while (true)
        {
            await Some();
            if (report.Stopped is not null || rest.Count == 0 && !IsFull(0)) return true;
            // 攒满了，手上的都收好尾才停下来，先推一次。
            if (!await Submit(pass, report, again, cancel)) return false;
        }

        // 再放一个就超了的，先不放：太大的单独推，不连累别的。
        bool IsFull(long more) => batch is not null && batch.Load + going is var load && (load >= most || load > 0 && load + more > most);

        static long Weight(Item item) => item.Local is null || item.Hash == item.Base?.Hash ? 0 : item.Size;

        Task Some() => Crowd.Run<(Item Item, Outcome? Outcome, Exception? Error)>(Width, () =>
        {
            if (report.Stopped is not null || !rest.TryPeek(out var item) || IsFull(Weight(item))) return null;
            rest.Dequeue();
            going += Weight(item);
            return async token =>
            {
                try
                {
                    return (item, await Settle(item, pass, token), null);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    return (item, null, error);
                }
            };
        }, done =>
        {
            var path = done.Item.Path;
            going -= Weight(done.Item);
            tell(done.Item);
            if (done.Outcome is { } outcome)
            {
                offline = 0;
                if (outcome.Pulled is { } pulled) report.Pulled.Add(pulled);
                if (outcome.Clash is { } clash) report.Clashes.Add(clash);
                if (outcome.Again is { } more) again.Add(more);
                report.DidWork |= outcome.DidWork;
                report.IsWaiting |= outcome.IsWaiting;
            }
            // 要等不按流量算钱的网，或者等人点开，不算没成。
            else if (done.Error is Postponed)
            {
            }
            // 列完目录以后又有人动过，再看一趟就好。
            else if (done.Error is Folder.Changed or Refused { IsChanged: true }) again.Add(path);
            else
            {
                var trouble = Trouble.Of(done.Error!, $"“{Paths.Name(path)}”");
                report.Troubles[path] = trouble.Message;
                // 对面让整处都歇一会儿，接着问只会歇得更久。
                if (trouble.Code == TroubleCode.Busy) report.Stopped = trouble;
                // 一个大文件取太久，不等于网断了。
                if (trouble.Code == TroubleCode.Offline || trouble.IsAway && done.Item.Stage != Stage.Taking) offline++;
                // 连着几次连不上，继续下去只会更糟。
                if (trouble.Code is TroubleCode.BadCredentials or TroubleCode.Untrusted || offline >= 3) report.Stopped ??= trouble;
            }
        }, cancel);
    }

    /// <summary>和说好的不一样的有几个。只看这台电脑上的，不用问对面。</summary>
    public static int Unsent(Folder folder, Ledger ledger, Habits? habits = null)
    {
        var (bases, isIgnored, reach) = (ledger.Bases(), GitRemote.IgnoringOf(ledger), new Realm(habits ?? new Habits(), folder.IsCaseBlind));
        return Hashes(folder, ledger, ledger.Hashes(), folder.List().Items.FindAll(item => reach.Holds(item.Path)), DateTimeOffset.UtcNow, default, isPeek: true)
            .Count(one => bases.GetValueOrDefault(one.Key) is { } agreed ? agreed.Hash != one.Value : !isIgnored(one.Key));
    }

    /// <summary>本地每个文件的内容。大小和时间都没变的用上次算好的。</summary>
    /// <param name="isPeek">只是数一数，不在名单里的先不忘。</param>
    private static Dictionary<string, string> Hashes(
        Folder folder, Ledger ledger, Dictionary<string, Ledger.Known> known, List<Folder.Item> items, DateTimeOffset now, CancellationToken cancel, bool isPeek = false)
    {
        var (all, found) = (Paths.Table<string>(), new List<Ledger.Known>());
        foreach (var item in items)
        {
            if (item.IsAway) continue;
            if (known.GetValueOrDefault(item.Path) is { } ready && ready.Stamp == item.Stamp)
            {
                all[item.Path] = ready.Hash;
                continue;
            }
            cancel.ThrowIfCancellationRequested();
            byte[] data;
            try
            {
                data = folder.Read(item.Path);
            }
            catch (Trouble)
            {
                // 列完以后又没了的、读不出来的，这一趟先不管。
                continue;
            }
            var hash = Digest.Version(data);
            all[item.Path] = hash;
            // 刚写的这一刻还可能再变一次而看不出来，下趟再记。
            if (now - item.Modified > TimeSpan.FromSeconds(2)) found.Add(new Ledger.Known(item.Path, item.Stamp, hash));
        }
        ledger.SetHashes(found, isPeek ? [] : [.. known.Keys.Where(path => !all.ContainsKey(path))]);
        return all;
    }
}
