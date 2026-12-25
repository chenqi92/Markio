namespace Markio;

/// <summary>攒着的来源：一趟里要写的先放进篮子，都过完了合成一次推过去。</summary>
internal sealed partial class Engine
{
    /// <summary>篮子里一样东西在账本上要做的。</summary>
    /// <param name="Intend">推之前记下打算写什么。</param>
    /// <param name="Agree">收了，说好的换成这一版。</param>
    /// <param name="Undo">没收，打算写的撤回。</param>
    private sealed record Staged(string Path, Action Intend, Action Agree, Action Undo)
    {
        /// <summary>写到对面哪里、写的是什么。删的、改名的没有。</summary>
        public string? There { get; init; }
        public string Hash { get; init; } = "";
    }

    /// <summary>撤回这一次打算写的。上一次没有回音的也写过这一份，就留着：这一次没收，不等于那一次没写成。</summary>
    private Action Withdrawing(Ledger.Sent sent, Pass pass)
    {
        var isOld = pass.SentTo(sent.Path).Exists(one => !one.IsHeard && one.Mine == sent.Mine && one.Before == sent.Before);
        return () =>
        {
            if (!isOld) ledger.Withdraw(sent);
        };
    }

    /// <summary>
    /// 取来的攒够一批再记：真的磁盘上落一次盘要好几毫秒，几千篇不能一篇一次。断在中间，没再改过的下次一比内容就认得；
    /// 改过的认不得，所以攒到这么久也记一次，去取大文件、往对面写以前也先记好。
    /// </summary>
    /// <param name="isLoose">断在中间没记上也不要紧的，都可以攒。</param>
    private void Note(Pass pass, Action record, bool isLoose = false)
    {
        if (!remote.IsExact && !isLoose)
        {
            record();
            return;
        }
        lock (pass.Landed)
        {
            if (pass.Landed.Count == 0) pass.Since = Ticks();
            pass.Landed.Add(record);
            if (pass.Landed.Count >= 200 || System.Diagnostics.Stopwatch.GetElapsedTime(pass.Since, Ticks()) > TimeSpan.FromSeconds(1)) Record(pass);
        }
    }

    private void Record(Pass pass)
    {
        lock (pass.Landed)
        {
            if (pass.Landed.Count == 0) return;
            List<Action> all = [.. pass.Landed];
            pass.Landed.Clear();
            ledger.Together(() => all.ForEach(one => one()));
        }
    }

    /// <summary>对面不让写的那句话记在账本里，重新连上、人点了再试才去掉。</summary>
    private const string RefusedFact = "refused";

    /// <summary>对面不让写了，它的原话。这时只收不发，本地的改动都留着。</summary>
    public string? Refusal => ledger.Fact(RefusedFact);

    /// <summary>再试一次能不能写。</summary>
    public static void Forgive(Ledger ledger)
    {
        ledger.SetFact(RefusedFact, null);
        ledger.Lighten();
    }

    private const string TooHeavy = "文件太大，服务器不收";

    /// <summary>两次推送至少隔这么久。</summary>
    public TimeSpan Gap { get; init; }

    /// <summary>上次推成是什么时候。</summary>
    public DateTimeOffset? Pushed { get; private set; }

    /// <summary>离下一次能推还要多久。钟往回拨过的，也最多等说好的这么久。</summary>
    public TimeSpan Wait => Pushed is { } last && last + Gap - Now() is { Ticks: > 0 } rest ? new[] { rest, Gap }.Min() : TimeSpan.Zero;

    /// <summary>歇一会儿。测试里不真的等。</summary>
    public Func<TimeSpan, CancellationToken, Task> Rest { get; init; } = Task.Delay;

    /// <summary>一次最多攒这么多字节。</summary>
    private const long Most = 32 << 20;

    /// <summary>有的服务器收不了这么大的，被退回来就减下去，推成了再慢慢加回来。</summary>
    private long most = Most;

    /// <summary>退回来过的里面最小的有多大。</summary>
    private long tooMuch = long.MaxValue;

    /// <summary>在哪个提交上被拒了几次。同一处连着被拒，就不是碰巧撞上了。</summary>
    private (string At, int Times) refused;

    /// <summary>在哪个提交上推了没有回音。看过还是老样子的，再推一次。又没有，就下次再说，别把几十 MB 传来传去。</summary>
    private string? unheard;

    private readonly IBatching? batch = remote as IBatching;

    /// <summary>对面那一版的内容。本地、账本里正好有一样的，就不用去取。</summary>
    /// <remarks>
    /// 以前说好过的，先问一句现在是不是真的还是这一版：目录可能慢半拍，说的是我刚传上去以前的那一版。人又正好撤了回来，内容就对得上；
    /// 信了的话，说好的退回到更早，下次看到自己传的，撤掉的又回来。攒着的那一种，目录和内容是同一次提交里的，不用问。
    /// </remarks>
    private async Task<(byte[] Data, RemoteVersion Version)> Fetch(Item item, RemoteFile file, Pass pass, CancellationToken cancel)
    {
        if (Ready(item, file, pass) is { } same && (batch is not null || item.Base is null || (await remote.Look(file.Path, cancel))?.IsSame(file.Version) == true))
        {
            return (same, file.Version with { Size = same.Length });
        }
        if (!MayFetch(file.Path, file.Version.Size)) throw new Postponed();
        return await remote.Read(file.Path, file.Version, cancel);
    }

    private byte[]? Ready(Item item, RemoteFile file, Pass pass)
    {
        if (file.Version is not { Hash: { } wanted, Size: var size }) return null;
        return Candidates().OfType<byte[]>().FirstOrDefault(data => (size < 0 || data.Length == size) && remote.HashOf(data) == wanted);

        IEnumerable<byte[]?> Candidates()
        {
            // 本地没动过的就是说好的那一版，对面既然不是它，不用再算。
            if (item is { Local: { } local, Hash: not null } && item.Hash != item.Base?.Hash) yield return Quietly(local);
            foreach (var one in pass.SentTo(item.Path)) yield return ledger.Text(one.Mine);
            if (pass.Twins.TryGetValue(wanted, out var twin)) yield return Quietly(twin);
        }
    }

    private byte[]? Quietly(string local)
    {
        try
        {
            return folder.Read(local);
        }
        catch (Trouble)
        {
            return null;
        }
    }

    /// <summary>接下来要从对面取的，照要取的先后。</summary>
    private IEnumerable<RemoteFile> Wanted(IEnumerable<Item> items, Pass pass) =>
        from item in items
        where IsTaking && item.Remote is not null && item.Base?.IsAt(item.Remote) != true && !pass.Held.Contains(item.Path)
        where !IsLater(item, pass) && MayFetch(item.Remote!.Path, item.Remote.Version.Size)
        where (item.Local is not null || HasRoom(item.Remote!.Path)) && !pass.Twins.ContainsKey(item.Remote!.Version.Hash ?? "") && Ready(item, item.Remote!, pass) is null
        select item.Remote;

    private bool HasRoom(string path)
    {
        try
        {
            CheckRoom(path);
            return true;
        }
        catch (Trouble)
        {
            return false;
        }
    }

    /// <summary>这台设备上放不放得下这个名字。放不下的别每一趟都白取一遍。</summary>
    private void CheckRoom(string path)
    {
        folder.Full(path);
        if (folder.Find(path) is not null && !folder.Has(path)) throw Twin();
    }

    /// <summary>不分大小写的磁盘上，Tea.md 和 tea.md 只放得下一个。</summary>
    private static Trouble Twin() => new(TroubleCode.Exists, "和另一个文件只差大小写，这台设备上放不下");

    /// <summary>篮子里的推过去。返回要不要接着做这一趟剩下的。</summary>
    private async Task<bool> Submit(Pass pass, Report report, HashSet<string> again, CancellationToken cancel)
    {
        Record(pass);
        List<Staged> all = [.. pass.Basket];
        pass.Basket.Clear();
        if (all.Count == 0) return true;
        if (Wait is { Ticks: > 0 } wait) await Rest(wait, cancel);
        var load = batch!.Load;
        ledger.Together(() => all.ForEach(one => one.Intend()));
        GitVerdict verdict;
        try
        {
            verdict = await batch.Submit(cancel);
        }
        catch (Refused no)
        {
            ledger.Together(() => all.ForEach(one => one.Undo()));
            List<(Staged One, long Size)> goods = [.. all.Where(one => one.There is not null).Select(one => (one, batch.Weight(one.There!))).Where(one => one.Item2 > 0)];
            batch.Drop();
            if (no.Trouble.Code == TroubleCode.TooLarge && goods.Count > 0) return Lighter(all, goods, load, report, again);
            if (no.Trouble.Code == TroubleCode.Exists)
            {
                foreach (var one in all) report.Troubles[one.Path] = no.Trouble.Message;
                return true;
            }
            // 整个请求都不收的（没有权限、让歇一会儿），后面的再传也是白传。
            report.Stopped = no.Trouble.Code == TroubleCode.TooLarge ? new Trouble(TroubleCode.BadServer, no.Trouble.Message) : no.Trouble;
            return false;
        }
        catch (Trouble trouble)
        {
            // 说不清推成没有，打算写的留着，下次看到对面的样子就知道了。
            batch.Drop();
            report.Stopped = trouble;
            return false;
        }
        if (verdict.IsTaken == true)
        {
            // 要么一起记下，要么都没记。
            ledger.Together(() =>
            {
                batch.Accept();
                all.ForEach(one => one.Agree());
            });
            (Pushed, refused, unheard) = (Now(), ("", 0), null);
            if (load > 0) most = Math.Clamp(Math.Min(tooMuch / 2, Math.Max(most, load) * 2), Math.Max(1, Math.Min(load, Most)), Most);
            return true;
        }
        batch.Drop();
        again.UnionWith(all.Select(one => one.Path));
        if (verdict.IsTaken is null)
        {
            if (unheard == (batch.Head ?? "")) report.Stopped = verdict.Why ?? new Trouble(TroubleCode.BadServer, "推过去以后服务器的回应不完整");
            unheard = report.Stopped is null ? batch.Head ?? "" : null;
            return false;
        }
        ledger.Together(() => all.ForEach(one => one.Undo()));
        if (verdict.IsMoved) return false;
        var at = batch.Head ?? "";
        refused = refused.At == at ? (at, refused.Times + 1) : (at, 1);
        if (refused.Times >= (verdict.IsRace ? 5 : 2))
        {
            refused = ("", 0);
            if (verdict.IsPolicy) ledger.SetFact(RefusedFact, report.Refused = verdict.Words);
            // 服务器自己出了岔子，好了还要接着推，不能等人来点。
            else report.Stopped = new Trouble(TroubleCode.BadServer, $"服务器没收下：{verdict.Words}");
            return false;
        }
        // 可能是正好和别人撞上，那一边还没写完，等一下再看。
        await Rest(TimeSpan.FromSeconds(refused.Times), cancel);
        return false;
    }

    /// <summary>前面挡着的代理收不了这么大的，分小一点再推。一个文件自己就太大的记下来，内容变了、人点了再试才再传，别的照推。</summary>
    private bool Lighter(List<Staged> all, List<(Staged One, long Size)> goods, long load, Report report, HashSet<string> again)
    {
        tooMuch = Math.Min(tooMuch, load);
        if (goods is [var (only, _)])
        {
            ledger.SetHeavy(only.Path, only.Hash);
            report.Troubles[only.Path] = TooHeavy;
            again.UnionWith(all.Where(one => one != only).Select(one => one.Path));
            return all.Count == 1;
        }
        most = Math.Max(1, goods.Count == 2 ? goods.Min(one => one.Size) : Math.Min(most, load) / 4);
        again.UnionWith(all.Select(one => one.Path));
        return false;
    }
}
