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

        /// <summary>少了一大批，等人确认的。</summary>
        public List<string> Held { get; set; } = [];

        /// <summary>登录失效、断网这些，剩下的都没做。</summary>
        public Trouble? Stopped { get; set; }

        /// <summary>这一趟动过东西。</summary>
        public bool DidWork { get; set; }
    }

    /// <summary>写完隔这么久再看还在，才算没被同时写的人盖掉。看过之前少了的都补回去，不去猜是谁删的。</summary>
    public static readonly TimeSpan Crossing = TimeSpan.FromSeconds(30);

    /// <summary>像是只传了一半的，最多等这么久。</summary>
    public static readonly TimeSpan HalfSent = TimeSpan.FromMinutes(10);

    /// <summary>只读的来源只取不传。</summary>
    public bool IsWriting { get; init; } = true;

    /// <summary>同时处理几篇。</summary>
    public int Width { get; init; } = 4;

    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.UtcNow;

    /// <summary>覆盖、删除之前留一份底，给的是位置和原来的内容。</summary>
    public Action<string, byte[]> Keep { get; init; } = (_, _) => { };

    /// <summary>这一趟要动手的里做完了第几件，一共几件。只看一眼就过去的不算。</summary>
    public Action<int, int> Progress { get; init; } = (_, _) => { };

    /// <summary>同步到没有事可做。连目录都列不出来才报错，单个文件的失败记在结果里。</summary>
    public async Task<Report> Run(CancellationToken cancel = default)
    {
        ledger.Belong(remote.Identity);
        var (traits, report) = (await Connect(cancel), new Report());
        const int most = 6;
        for (var round = 1; round <= most; round++)
        {
            report.Troubles.Clear();
            var again = await Go(traits, report, cancel);
            if (again.Count == 0 || report.Stopped is not null) break;
            if (round < most) continue;
            foreach (var path in again) report.Troubles[path] = "一直有人在改，先放一放";
            // 也可能是服务器换了脾气，下次重新试一遍它会什么。
            ledger.Traits = null;
        }
        ledger.Sweep();
        return report;
    }

    /// <summary>那一批确实不要了，下一趟照删。</summary>
    public void Approve(IEnumerable<string> paths) => ledger.Allow(paths);

    /// <summary>不是真删的：忘掉以前说好的，下一趟从还有的那一边补齐。</summary>
    public void PutBack(IEnumerable<string> paths) => ledger.Forget(paths);

    private async Task<RemoteTraits> Connect(CancellationToken cancel)
    {
        if (ledger.Traits is { } known)
        {
            remote.Recall(known);
            return known;
        }
        var traits = await remote.Probe(IsWriting, cancel);
        // 只读时没试过写，以后能写了要重新试。
        if (IsWriting) ledger.Traits = traits;
        return traits;
    }

    // 一趟

    /// <summary>一趟里大家共用的。</summary>
    /// <param name="Leaving">上次去删、没等到回音的。</param>
    /// <param name="Hashes">本地每个文件的内容。</param>
    private sealed record Pass(RemoteTraits Traits, Dictionary<string, List<Ledger.Sent>> Sent, HashSet<string> Leaving, Dictionary<string, string> Hashes)
    {
        public HashSet<string> Held { get; set; } = [];

        /// <summary>换了名字的，旧名字不算丢了。</summary>
        public HashSet<string> Renamed { get; } = Paths.Set();

        public List<Ledger.Sent> SentTo(string path) => Sent.GetValueOrDefault(path) ?? [];
    }

    private sealed class Outcome
    {
        public string? Pulled { get; set; }
        public string? Clash { get; set; }

        /// <summary>还要再来一趟的。</summary>
        public string? Again { get; set; }
        public bool DidWork { get; set; }
    }

    private async Task<HashSet<string>> Go(RemoteTraits traits, Report report, CancellationToken cancel)
    {
        var local = folder.List();
        var there = await remote.List(cancel);
        var pass = new Pass(traits, ledger.AllSent(), ledger.Leaving(), Hashes(folder, ledger, local.Items, Now(), cancel));
        var items = Pair(ledger.Bases(), local, there, pass, report);
        var again = await FollowRenames(items, pass, cancel);
        report.Held = HoldBack(items, pass);
        pass.Held = Paths.Set(report.Held);
        if (again.Count > 0) report.DidWork = true;

        // 最近动过的先做，人多半正等着它。
        var (busy, count) = (items.Where(item => IsBusy(item, pass)).ToHashSet(), 0);
        foreach (var stage in items.OrderByDescending(item => item.Touched).GroupBy(item => item.Stage).OrderBy(stage => stage.Key))
        {
            if (report.Stopped is null) await Work(stage, pass, report, again, Tell, cancel);
        }
        return again;

        void Tell(Item item)
        {
            if (busy.Contains(item)) Progress(++count, busy.Count);
        }
    }

    /// <summary>真要取、要写、要删的，不是看一眼就过去的。</summary>
    private bool IsBusy(Item item, Pass pass) => item switch
    {
        { Base: null } => item.Remote is not null || IsWriting,
        { Local: null, Remote: null } => false,
        { Base: { } agreed, Local: not null, Remote: { } file } => !agreed.IsAt(file) || IsWriting && item.Hash != agreed.Hash,
        _ => !pass.Held.Contains(item.Path),
    };

    private async Task Work(IEnumerable<Item> items, Pass pass, Report report, HashSet<string> again, Action<Item> tell, CancellationToken cancel)
    {
        var (rest, offline) = (new Queue<Item>(items), 0);
        await Crowd.Run<(Item Item, Outcome? Outcome, Exception? Error)>(Width, () =>
        {
            if (report.Stopped is not null || !rest.TryDequeue(out var item)) return null;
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
            tell(done.Item);
            if (done.Outcome is { } outcome)
            {
                offline = 0;
                if (outcome.Pulled is { } pulled) report.Pulled.Add(pulled);
                if (outcome.Clash is { } clash) report.Clashes.Add(clash);
                if (outcome.Again is { } more) again.Add(more);
                report.DidWork |= outcome.DidWork;
            }
            // 列完目录以后又有人动过，再看一趟就好。
            else if (done.Error is Folder.Changed or Refused { IsChanged: true }) again.Add(path);
            else
            {
                var trouble = Trouble.Of(done.Error!, $"“{Paths.Name(path)}”");
                report.Troubles[path] = trouble.Message;
                // 一个大文件取太久，不等于网断了。
                if (trouble.Code == TroubleCode.Offline || trouble.IsAway && done.Item.Stage != Stage.Taking) offline++;
                // 连着几次连不上，继续下去只会更糟。
                if (trouble.Code == TroubleCode.BadCredentials || offline >= 3) report.Stopped = trouble;
            }
        }, cancel);
    }

    /// <summary>和说好的不一样的有几个。只看这台电脑上的，不用问对面。</summary>
    public static int Unsent(Folder folder, Ledger ledger)
    {
        var bases = ledger.Bases();
        return Hashes(folder, ledger, folder.List().Items, DateTimeOffset.UtcNow, default).Count(one => bases.GetValueOrDefault(one.Key)?.Hash != one.Value);
    }

    /// <summary>本地每个文件的内容。大小和时间都没变的用上次算好的。</summary>
    private static Dictionary<string, string> Hashes(Folder folder, Ledger ledger, List<Folder.Item> items, DateTimeOffset now, CancellationToken cancel)
    {
        var (known, all, found) = (ledger.Hashes(), Paths.Table<string>(), new List<Ledger.Known>());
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
        ledger.SetHashes(found, [.. known.Keys.Where(path => !all.ContainsKey(path))]);
        return all;
    }
}
