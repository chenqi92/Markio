using System.Diagnostics;

namespace Markio;

/// <summary>跟上磁盘和远端的变化。</summary>
internal sealed class Keeper(Sites sites)
{
    private bool isStarted;

    /// <summary>有窗口看得见。都看不见以后不再挂着等。</summary>
    private bool isFront = true;

    /// <summary>上次叫醒是什么时候。</summary>
    private long? woken;

    public void Start()
    {
        if (isStarted) return;
        isStarted = true;
        foreach (var place in sites.Places) Mind(place.Id);
    }

    public async Task Stop()
    {
        isStarted = false;
        await sites.Rest();
    }

    /// <summary>不管等到了哪里，马上看一遍，同步一趟。刚叫过的不算。看不看得见窗口是另一回事：网换了也会叫。</summary>
    public void Wake()
    {
        if (!isStarted || woken is { } last && Stopwatch.GetElapsedTime(last) < sites.Pace.Doze) return;
        woken = Stopwatch.GetTimestamp();
        foreach (var place in sites.Places)
        {
            // 断网时挂不住、正歇着的，睡以前挂着、其实早断了的，都重新挂一次。
            Deafen(place.Id);
            Mind(place.Id);
        }
    }

    /// <summary>有窗口看得见，就挂着等对面说变了；都看不见了就不挂，隔一会儿看一次的照旧。</summary>
    public void Front(bool isFront)
    {
        this.isFront = isFront;
        foreach (var place in sites.Places)
        {
            if (isFront) Hark(place.Id);
            else Deafen(place.Id);
        }
    }

    private void Deafen(PlaceId place)
    {
        if (sites.Find(place) is not { } site) return;
        site.Listening?.Cancel();
        (site.Listening, site.IsHearing) = (null, false);
    }

    /// <summary>说好了只在点了以后才同步。</summary>
    private bool IsAsked(PlaceId place) => sites.Place(place).Habits.Rhythm == Rhythm.Asked;

    /// <summary>刚换到不按流量算钱的网：等着取的附件可以取了。</summary>
    public void Freed()
    {
        if (!isStarted) return;
        foreach (var place in sites.Places) if (place.Habits.Attachments == Attaching.Thrifty && sites.Find(place.Id)?.Status.Later > 0) Again(place.Id);
    }

    /// <summary>人刚认了证书、网刚换过：不等下一次，现在就来一趟。</summary>
    public void Again(PlaceId place)
    {
        if (!isStarted || sites.Find(place) is not { } site || IsAsked(place)) return;
        site.Waiting?.Cancel();
        site.Waiting = new Chore(sites.Lane, async _ =>
        {
            site.Waiting = null;
            await IsDone(() => Hurry(place, site));
        });
    }

    /// <summary>写过还没传出去的，不等了，现在就传一趟。没传成的原因在状态里，下次接着来。</summary>
    public Task Flush() => Task.WhenAll(sites.Places.Select(async place =>
    {
        if (sites.Find(place.Id) is not { IsDirty: true, IsStuck: false } site || IsAsked(place.Id)) return;
        await IsDone(() => Hurry(place.Id, site));
    }));

    /// <summary>不再等停笔，马上传一趟。</summary>
    private Task Hurry(PlaceId place, Site site)
    {
        site.Waiting?.Cancel();
        (site.Waiting, site.IsUrgent) = (null, true);
        return Sync(place);
    }

    /// <summary>离开了这一处的一篇。写过就推的早就在传了，攒着的这时候推。</summary>
    public void Depart(PlaceId place)
    {
        if (!isStarted || sites.Find(place) is not { IsDirty: true, IsStuck: false } site || !sites.IsBatched(place) || IsAsked(place)) return;
        site.Waiting?.Cancel();
        site.IsUrgent = true;
        site.Waiting = new Chore(sites.Lane, async _ =>
        {
            site.Waiting = null;
            await IsDone(() => Sync(place));
        });
    }

    /// <summary>这台电脑上写过、还没传出去的有几个。</summary>
    public async Task<int> Unsent(PlaceId place)
    {
        var about = sites.Place(place);
        if (sites.LedgerOf(place) is not { } ledger || about.IsReadOnly) return 0;
        return await sites.FolderOf(place).Run(folder => Engine.Unsent(folder, ledger, about.Habits));
    }

    /// <summary>看一遍磁盘，远端的再同步一次。</summary>
    public async Task Refresh(PlaceId place)
    {
        await Survey(place);
        if (!sites.IsRemote(place)) return;
        // 太大、放不下没收的，人点了就再试一次。
        if (sites.Site(place).Engine is { } engine) engine.Retry();
        else sites.LedgerOf(place)?.Lighten();
        await Hurry(place, sites.Site(place));
    }

    /// <summary>确认那一批是真删了，还是要从还有的那一边补回来。</summary>
    public async Task AnswerHeld(PlaceId place, bool isGone)
    {
        var held = sites.Site(place).Status.Held;
        if (held.Count == 0) return;
        var engine = sites.EngineOf(place);
        if (isGone) engine.Approve(held);
        else
        {
            engine.PutBack(held);
            // 只发的平常不拿对面的，这几个是人开口要的。
            if (sites.Place(place).Habits.Direction == Direction.Send) await Task.Run(() => engine.Reclaim(held, CancellationToken.None));
        }
        sites.Update(place, status => status with { Held = [] });
        await Hurry(place, sites.Site(place));
    }

    // 点开了才取的

    /// <summary>
    /// 现在就取这几个附件，不管是不是按流量算钱。几个窗口一起要同一个的，只取一次；要的人都走开了才停。
    /// </summary>
    public async Task Fetch(IReadOnlyList<string> paths, PlaceId place, IProgress<Fetched>? progress, CancellationToken cancel)
    {
        var (site, ledger) = (sites.Site(place), sites.LedgerOf(place));
        if (site.IsSwapping) throw new Trouble(TroubleCode.Other, $"“{sites.Place(place).Name}”正在换，稍等一下");
        // 取过的、本来就在这台设备上的，不用取。
        var wanted = ledger is null ? [] : paths.Select(ledger.LaterAt).OfType<Ledger.Later>().ToList();
        long? all = wanted.Exists(one => one.Version.Size < 0) ? null : wanted.Sum(one => one.Version.Size);
        long done = 0;
        foreach (var one in wanted)
        {
            cancel.ThrowIfCancellationRequested();
            if (!site.Bringing.TryGetValue(one.Path, out var bringing))
            {
                var engine = sites.EngineOf(place);
                bringing = site.Bringing[one.Path] = new Bringing((stop, tell) => Task.Run(() => Arriving.Heard(tell, () => engine.Bring(one.Path, stop)), CancellationToken.None));
            }
            var before = done;
            try
            {
                await bringing.Join(progress is null ? null : (size, whole) =>
                {
                    Interlocked.Exchange(ref done, before + size);
                    progress.Report(new Fetched(before + size, all ?? (wanted.Count == 1 ? whole : null)));
                }, cancel);
                done = before + Math.Max(0, one.Version.Size);
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                throw new Trouble(TroubleCode.Other, "刚好停下来了，再试一次");
            }
            catch (Refused refused)
            {
                throw refused.Trouble;
            }
            finally
            {
                if (bringing.IsOver && site.Bringing.GetValueOrDefault(one.Path) == bringing) site.Bringing.Remove(one.Path);
            }
            sites.Hub.Tell(new LibraryEvent.Arrived(place, one.Path));
        }
        if (wanted.Count == 0) return;
        if (progress is not null && all is { } whole) progress.Report(new Fetched(whole, whole));
        sites.Update(place, status => status with { Later = ledger!.Laters().Count });
        await Survey(place);
    }

    /// <summary>被叫停的是那一趟，不是等它的人：等的人要知道没看成，不能悄悄跟着停。</summary>
    private static async Task Finish(Task turn)
    {
        try
        {
            await turn;
        }
        catch (OperationCanceledException)
        {
            throw new Trouble(TroubleCode.Other, "刚好停下来了，再试一次");
        }
    }

    // 看一遍

    public Task Survey(PlaceId place) => Finish(sites.Site(place).Surveys.Join(cancel => Look(place, cancel)));

    /// <summary>名单要全才说得准的时候用：刚打开应用，第一遍还没看完就等一等。</summary>
    public Task Surveyed(PlaceId place) => sites.Site(place).IsSurveyed ? Task.CompletedTask : Survey(place);

    private async Task Look(PlaceId place, CancellationToken cancel)
    {
        if (sites.Site(place).IsSwapping) throw new OperationCanceledException();
        // 多数时候一眨眼就看完了，不用让界面跟着闪。
        var slow = new Chore(sites.Lane, async token =>
        {
            await Task.Delay(400, token);
            sites.Update(place, status => status with { IsIndexing = true });
        });
        try
        {
            List<DocId> incoming;
            try
            {
                incoming = await Walk(place, cancel);
            }
            catch (Trouble trouble) when (trouble.Code == TroubleCode.NotFound && sites.Find(place)?.Folder is not null)
            {
                // 自己建的文件夹在资源管理器里被改了名：重新找一遍。
                sites.Site(place).Folder = null;
                incoming = await Walk(place, cancel);
            }
            if (sites.Find(place) is not { } site) return;
            site.IsSurveyed = true;
            if (!sites.IsRemote(place)) sites.Update(place, status => status with { Trouble = null, Kind = null });
            foreach (var doc in incoming) sites.Hub.Tell(new LibraryEvent.Incoming(doc));
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            throw Noted(error, "这个文件夹", place);
        }
        finally
        {
            slow.Cancel();
            await slow.Ended();
            sites.Update(place, status => status with { IsIndexing = false });
        }
    }

    private Task<List<DocId>> Walk(PlaceId place, CancellationToken cancel)
    {
        var survey = new Survey(place, sites.FolderOf(place), sites.Records, () => sites.Hub.DocsChanged(place), sites.LedgerOf(place));
        return Task.Run(() => survey.Run(cancel), CancellationToken.None);
    }

    private Trouble Noted(Exception error, string what, PlaceId place)
    {
        var trouble = Trouble.Of(error, what);
        DateTimeOffset? until = trouble.Wait is { } wait ? DateTimeOffset.UtcNow + wait : null;
        sites.Update(place, status => status with { Trouble = trouble.Message, Kind = trouble.Code, Until = until, Left = status.Left, Certificate = trouble.Certificate });
        if (until is not null) Tick(place);
        return trouble;
    }

    // 同步

    public Task Sync(PlaceId place) => Finish(sites.Site(place).Syncs.Join(cancel => Exchange(place, cancel)));

    private async Task Exchange(PlaceId place, CancellationToken cancel)
    {
        var site = sites.Site(place);
        if (site.IsSwapping) throw new OperationCanceledException();
        // 传着的时候又写的，算下一趟的。
        var written = site.Written;
        // 正写着的先不推，只把对面的取进来。攒着的来源才这样。
        var isPatient = sites.IsBatched(place) && !site.IsUrgent;
        var isHolding = isPatient && site.LastWrite is { } last && Stopwatch.GetElapsedTime(last) < sites.Pace.Pause;
        (site.IsUrgent, site.IsOverfull) = (false, false);
        sites.Update(place, status => status with { IsSyncing = true });
        try
        {
            var engine = sites.EngineOf(place);
            var report = await Task.Run(() => engine.Run(cancel, isHolding, isPatient ? sites.Pace.Pause : TimeSpan.Zero), CancellationToken.None);
            if (report.DidWork || report.Pulled.Count > 0 || report.Clashes.Count > 0) await Survey(place);
            var now = DateTimeOffset.UtcNow;
            sites.Update(place, status => status with
            {
                Held = [.. report.Held], Trouble = Words(report), Kind = report.Stopped?.Code ?? (report.Refused is null ? null : TroubleCode.NoPermission), Refused = report.Refused,
                Until = null, Left = null, Untouched = [.. report.Untouched], LastSynced = report.Stopped is null ? now : status.LastSynced,
                Certificate = report.Stopped?.Certificate, Unfollowed = [.. report.Left], Later = report.Later,
            });
            if (report.Stopped is { } stopped) throw stopped;
            if (report.Troubles.Count == 0 && (report.Refused is not null || !report.IsWaiting)) site.Sent = written;
            sites.MarkSynced(place, now);
            Recheck(place);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            var trouble = Noted(error, "同步", place);
            site.IsOverfull = trouble.Code == TroubleCode.TooLarge;
            if (trouble.Wait is { } wait) Resume(place, site, wait);
            throw trouble;
        }
        finally
        {
            sites.Update(place, status => status with { IsSyncing = false, Progress = null });
        }
    }

    private static string? Words(Engine.Report report)
    {
        if (report.Stopped is { } stopped) return stopped.Message;
        if (report.Refused is { } no) return no.Length == 0 ? "服务器不让写，改成只收了" : $"服务器不让写，改成只收了：{no}";
        if (report.Troubles.Count == 0) return null;
        var (path, why) = report.Troubles.MinBy(one => one.Key, Paths.Sorting);
        return $"“{Paths.Name(path)}”{(report.Troubles.Count > 1 ? $"等 {report.Troubles.Count} 个文件" : "")}没同步成：{why}";
    }

    // 一直看着

    /// <summary>从头开始隔一会儿看一眼，原来那一份就停了。</summary>
    public void Mind(PlaceId place)
    {
        if (!isStarted) return;
        var site = sites.Site(place);
        site.Doze();
        site.Minding.Add(new Chore(sites.Lane, async cancel =>
        {
            while (!cancel.IsCancellationRequested)
            {
                Listen(place, site);
                var began = Stopwatch.GetTimestamp();
                // 没看成的原因已经写在状态里。
                await IsDone(() => Survey(place));
                // 看一遍很慢的（网络盘），隔久一点，别一直占着。
                var pace = site.Watch is { IsBroken: false } ? sites.Pace.Look : sites.Pace.LookBlindly;
                await Task.Delay(new[] { pace, Stopwatch.GetElapsedTime(began) * 10 }.Max(), cancel);
            }
        }));
        if (!sites.IsRemote(place)) return;
        Hark(place);
        site.Minding.Add(new Chore(sites.Lane, async cancel =>
        {
            var pause = sites.Pace.Sync;
            while (!cancel.IsCancellationRequested && !IsAsked(place))
            {
                // 连不上就越等越久，别一直敲门。密码不对的，敲多了会被对面拉黑，等人来填。
                var longest = sites.Pace.Sync * 15;
                // 对面让歇一会儿的不算连不上，到点了自有人去试。
                pause = site.IsOverfull || await IsDone(() => Sync(place)) || site.Status.Kind == TroubleCode.Busy ? sites.Pace.Sync : site.IsLockedOut ? longest : new[] { pause * 2, longest }.Min();
                await Task.Delay(pause, cancel);
                // 对面会说哪里变了的，隔很久才全看一遍；它一断，马上照平常的来。
                for (var since = Stopwatch.GetTimestamp(); site.IsHearing && Stopwatch.GetElapsedTime(since) + pause < sites.Pace.Whole; ) await Task.Delay(sites.Pace.Sync, cancel);
            }
        }));
    }

    /// <summary>还要歇几秒，一秒说一次，看得见的窗口才数。</summary>
    private void Tick(PlaceId place)
    {
        if (sites.Find(place) is not { } site) return;
        site.Ticking?.Cancel();
        site.Ticking = new Chore(sites.Lane, async cancel =>
        {
            while (!cancel.IsCancellationRequested && site.Status.Seconds() is { } left)
            {
                if (isFront) sites.Update(place, status => status with { Left = left });
                if (left == 0) return;
                await Task.Delay(TimeSpan.FromSeconds(1), cancel);
            }
        });
    }

    /// <summary>没在听、断了线、文件夹换了地方的，重新听起来。</summary>
    private void Listen(PlaceId place, Site site)
    {
        if (sites.Find(place) != site || site.Folder is { } folder && site.Watch is { IsBroken: false } watch && watch.Root == folder.Root) return;
        site.Watch?.Dispose();
        site.Watch = null;
        string root;
        try
        {
            root = sites.FolderOf(place).Root;
        }
        catch (Exception error) when (error is Trouble or IOException or UnauthorizedAccessException)
        {
            // 够不着的，看一遍的时候会说原因。
            return;
        }
        site.Watch = FolderWatch.Over(root, () => Stirred(place));
    }

    private async void Stirred(PlaceId place)
    {
        try
        {
            await sites.Lane.Run(() =>
            {
                sites.PeerServers.GetValueOrDefault(place)?.NoteLocalChange();
                return IsDone(() => isStarted ? Survey(place) : Task.CompletedTask);
            });
        }
        catch (Trouble)
        {
            // 已经关上了。
        }
    }

    private static async Task<bool> IsDone(Func<Task> work)
    {
        try
        {
            await work();
            return true;
        }
        catch (Trouble)
        {
            return false;
        }
    }

    /// <summary>
    /// 刚写过去的还没把握，过一会儿再看一眼。早点看清楚，别处的改动才不会被当成是没看见我写的。
    /// </summary>
    private void Recheck(PlaceId place)
    {
        if (!isStarted || sites.Find(place) is not { Recheck: null, Ledger.IsWaiting: true } site) return;
        site.Recheck = new Chore(sites.Lane, async cancel =>
        {
            await Task.Delay(sites.Pace.Recheck, cancel);
            site.Recheck = null;
            await IsDone(() => Sync(place));
        });
    }

    /// <summary>歇够了接着来。</summary>
    private void Resume(PlaceId place, Site site, TimeSpan wait)
    {
        if (!isStarted) return;
        site.Resume?.Cancel();
        site.Resume = new Chore(sites.Lane, async cancel =>
        {
            await Task.Delay(wait + TimeSpan.FromMilliseconds(50), cancel);
            site.Resume = null;
            await IsDone(() => Sync(place));
        });
    }

    /// <summary>挂着等对面说变了，一变就同步，不用等到下一次去看。只有会这样说的来源才有。</summary>
    private void Hark(PlaceId place)
    {
        if (!isStarted || !isFront || sites.Find(place) is not { Listening: null } site || IsAsked(place)) return;
        var origin = sites.Place(place).Origin;
        if (origin is not Origin.Dropbox and not Origin.Peer && !(origin is Origin.WebDav dav && WebDav.MayListen(dav.Address))) return;
        // 自己的服务端断了，最多隔一分钟就再来。
        var longest = origin is Origin.Dropbox ? sites.Pace.Sync * 5 : sites.Pace.Sync;
        site.Listening = new Chore(sites.Lane, async cancel =>
        {
            var pause = TimeSpan.Zero;
            // 它说过歇一会儿再挂的，重新挂也要等到那时候。
            if (Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), site.ListenAgain) is { Ticks: > 0 } left) await Task.Delay(left, cancel);
            while (!cancel.IsCancellationRequested)
            {
                var began = Stopwatch.GetTimestamp();
                try
                {
                    // 问过了，对面不会说：照平常的节奏来。
                    if (site.Engine?.Ear is WebDav { IsDeaf: true }) return;
                    // 还没列过、正等人来填密码的，过一会儿再看。
                    if (site.IsStuck || site.Engine?.Ear is not { IsReady: true } ear) pause = new[] { sites.Pace.Settle, Shortest }.Max();
                    else
                    {
                        var (hasChanged, rest) = await ear.Listen(cancel);
                        site.ListenAgain = Stopwatch.GetTimestamp() + (long)(rest.TotalSeconds * Stopwatch.Frequency);
                        site.IsHearing = origin is Origin.WebDav or Origin.Peer && ear is not WebDav { IsDeaf: true };
                        // 只算挂着的时候：取目录等了很久才失败的，不是挂得稳。
                        var isSteady = Stopwatch.GetElapsedTime(began) > sites.Pace.Steady;
                        var isDone = !hasChanged || await IsDone(() => Sync(place));
                        // 刚挂上就说变了，一次接一次的（自己传的也算），隔开一点，别转个不停。没取成的，标记还是旧的，一挂又会说变了。
                        pause = isDone && (!hasChanged || isSteady) ? TimeSpan.Zero : new[] { pause * 2, Shortest }.Max();
                        pause = new[] { new[] { pause, isDone ? sites.Pace.Sync : sites.Pace.Sync * 5 }.Min(), rest }.Max();
                    }
                }
                catch (Trouble trouble)
                {
                    site.IsHearing = false;
                    pause = trouble.Wait ?? new[] { new[] { pause * 2, sites.Pace.Settle, Shortest }.Max(), longest }.Min();
                }
                await Task.Delay(pause, cancel);
            }
        });
    }

    private static readonly TimeSpan Shortest = TimeSpan.FromMilliseconds(500);

    /// <summary>应用里刚写过，过一会儿同步出去。</summary>
    public void SyncSoon(PlaceId place)
    {
        sites.PeerServers.GetValueOrDefault(place)?.NoteLocalChange();
        if (sites.Find(place) is not { } site || !sites.IsRemote(place)) return;
        site.Written++;
        site.LastWrite = Stopwatch.GetTimestamp();
        var isBatched = sites.IsBatched(place);
        if (!isStarted || site.IsStuck || IsAsked(place)) return;
        site.Waiting?.Cancel();
        site.Waiting = new Chore(sites.Lane, async cancel =>
        {
            await Task.Delay(isBatched ? sites.Pace.Pause : sites.Pace.Settle, cancel);
            // 时候到了就是到了，不用再比一遍钟。
            if (isBatched) site.IsUrgent = true;
            // 从这里起就不再是“等着的”了，接着写不能把正传着的那一趟叫停。
            site.Waiting = null;
            await IsDone(() => Sync(place));
        });
    }
}
