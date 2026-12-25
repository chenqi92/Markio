namespace Markio;

/// <summary>连上、断开一处来源。</summary>
internal sealed class Joining(Sites sites, Keeper keeper)
{
    private static string Label(string name) => name.Trim() is { Length: > 0 } label ? label : throw new Trouble(TroubleCode.InvalidName, "要有个名字");

    private Place Join(Roster.Entry entry)
    {
        var place = sites.Join(entry);
        keeper.Mind(place.Id);
        return place;
    }

    /// <summary>应用自己管的文件夹，建在 <c>files</c> 下面，就叫这个名字，撞了加编号。</summary>
    public Place Own(string name)
    {
        var label = Label(name);
        if (sites.Left.FirstOrDefault(entry => entry.Place.Name == label && entry.Place.Origin is Origin.Own) is { } old) return Join(old);
        return Join(new Roster.Entry(new Place(Guid.NewGuid(), label, new Origin.Own()), Paths.CleanWhole(label) is { Length: > 0 } folder ? folder : "资料"));
    }

    /// <summary>用户选的文件夹。</summary>
    public async Task<Place> Picked(string path, string? name)
    {
        var picked = Plain(path);
        CheckApart(picked);
        var real = Real(picked);
        var old = sites.Left.FirstOrDefault(entry => entry.Place.Origin is Origin.Folder folder && Real(folder.Path).Equals(real, Comparison));
        var label = Label(name ?? (Path.GetFileName(picked) is { Length: > 0 } own ? own : picked.TrimEnd('\\', '/')));
        // 看得到才加进来。
        await new Folder(picked).Run(folder => folder.Peek());
        return Join(new Roster.Entry(new Place(old?.Place.Id ?? Guid.NewGuid(), label, new Origin.Folder(picked))));
    }

    private static string Plain(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    /// <summary>和别的来源不能是同一个文件夹，也不能套着。</summary>
    /// <param name="own">正要换地方的那一处，不和自己比。</param>
    private void CheckApart(string picked, PlaceId? own = null)
    {
        var real = Real(picked);
        foreach (var place in sites.Places)
        {
            if (place.Id == own) continue;
            var there = Real(sites.FolderOf(place.Id).Root);
            if (there.Equals(real, Comparison)) throw new Trouble(TroubleCode.Exists, $"已经加过了，就是“{place.Name}”");
            if (IsInside(there, real) || IsInside(real, there)) throw new Trouble(TroubleCode.Exists, $"和“{place.Name}”是套在一起的两个文件夹，同一篇会出现两次");
        }
    }

    /// <summary>换到这个文件夹的话，原来的文档里有几篇在那里找得到。</summary>
    public async Task<Overlap> Overlap(PlaceId place, string path)
    {
        var goal = Goal(place, path);
        var known = sites.Records.Shelf.Rows(place).Keys.ToList();
        return new Overlap(await new Folder(goal).Run(folder =>
        {
            folder.Peek();
            return folder.Count(known);
        }), known.Count);
    }

    /// <summary>文件夹挪了地方，重新指给它。还是原来那一处，以前的版本都还在。</summary>
    public async Task Relocate(PlaceId place, string path)
    {
        var goal = Goal(place, path);
        // 看得到才换过去。
        await new Folder(goal).Run(folder => folder.Peek());
        await Swap(place, () => sites.Change(sites.Place(place) with { Origin = new Origin.Folder(goal) }));
    }

    private string Goal(PlaceId place, string path)
    {
        var about = sites.Place(place);
        if (about.Origin is not Origin.Folder) throw new Trouble(TroubleCode.Other, $"“{about.Name}”不是选来的文件夹");
        var goal = Plain(path);
        CheckApart(goal, place);
        return goal;
    }

    /// <summary>手上的停稳了再换。换的时候别的都不许开始，不然新旧两边会同时动同一批文件。</summary>
    /// <param name="keeps">只是改了设置：文件夹、线、说好的都还是原来的，状态也留着。</param>
    private async Task Swap(PlaceId place, Action work, bool keeps = false)
    {
        var site = sites.Site(place);
        // 接连勾几个文件夹的，照先后一个一个来，最后一次的说了算。
        using var turn = keeps ? await site.Queue() : null;
        while (keeps && site.IsSwapping) await Task.Delay(10);
        if (sites.Find(place) != site) throw Sites.Unknown();
        if (site.IsSwapping) throw new Trouble(TroubleCode.Other, $"“{sites.Place(place).Name}”正在换，稍等一下");
        site.IsSwapping = true;
        try
        {
            await site.Rest();
            // 停的这会儿也可能被断开了。
            if (sites.Find(place) != site) throw Sites.Unknown();
            work();
            if (!keeps) sites.Update(place, _ => new PlaceStatus { LastSynced = site.Ledger is { } ledger ? Sites.LastSynced(ledger) : null });
        }
        finally
        {
            (site.Engine, site.IsSwapping) = (null, false);
            if (!keeps) (site.Folder, site.IsSurveyed, site.IsOverfull) = (null, false, false);
            if (sites.Find(place) == site) keeper.Mind(place);
        }
        sites.Hub.DocsChanged(place);
    }

    /// <summary>这个系统上两个路径怎么算一样。</summary>
    public static StringComparison Comparison => OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    public static bool IsInside(string inner, string outer) => inner.StartsWith(Path.TrimEndingDirectorySeparator(outer) + Path.DirectorySeparatorChar, Comparison);

    /// <summary>自己是链接的，看它指到哪里。</summary>
    public static string Real(string path)
    {
        try
        {
            return Path.TrimEndingDirectorySeparator(new DirectoryInfo(path).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return path;
        }
    }

    /// <summary>先连上试一遍（能列、能写、认得版本），不行就说清楚哪里不行。</summary>
    /// <param name="habits">不给的，以前连过的照以前的，不然都同步。</param>
    public async Task<Place> Remote(string name, Origin origin, string secret, Habits? habits)
    {
        var label = Label(name);
        var forceReadOnly = origin.IsAlwaysReadOnly;
        var key = sites.KeyFor(secret);
        var wire = sites.Wires.Make(origin);
        try
        {
            var (remote, traits) = await Probed(origin, key, wire, isWriting: !forceReadOnly && habits?.Direction != Direction.Receive);
            CheckFree(remote);
            var old = sites.Left.FirstOrDefault(entry => IsAt(entry.Place, remote))?.Place;
            var id = old?.Id ?? Guid.NewGuid();
            var saved = key.Secret;
            sites.SetSecret(saved, id);
            // 以前说过不同步的，断开再连上也不能一下子都传出去。只读网盘来源一律只收不发。
            var baseHabits = habits ?? old?.Habits ?? new Habits();
            var kept = forceReadOnly ? baseHabits with { Direction = Direction.Receive } : baseHabits;
            using (var ledger = sites.OpenLedger(id))
            {
                ledger.Belong(remote.Identity);
                ledger.Traits = kept.Direction == Direction.Receive && !traits.IsBatched ? null : traits;
                Engine.Forgive(ledger);
            }
            var place = sites.Join(new Roster.Entry(new Place(id, label, remote.Settled ?? origin, IsReadOnly: forceReadOnly || (old?.IsReadOnly ?? false)) { Habits = kept }));
            sites.Wires.Adopt(id, wire);
            sites.Adopt(key, id, saved);
            keeper.Mind(id);
            return place;
        }
        catch
        {
            if (!sites.Wires.Holds(wire)) sites.Wires.Close(wire);
            throw;
        }
    }

    /// <summary>改地址、换密码。不成就还是老样子。</summary>
    /// <param name="secret">空着就用原来的。</param>
    public async Task Reconnect(PlaceId place, Origin origin, string? secret)
    {
        var about = sites.Place(place);
        if (!sites.IsRemote(place)) throw new Trouble(TroubleCode.Other, $"“{about.Name}”不是连着服务器的");
        // 换成另一种来源的，原来的密码、令牌都不是给它的。
        if (secret is not { Length: > 0 } && origin is not Origin.Peer && origin.GetType() != about.Origin.GetType()) throw Tokens.Elsewhere();
        // 没换密码的接着用正用着的那一个：令牌同时只能有一个人在换。
        var forceReadOnly = origin.IsAlwaysReadOnly;
        var (key, isWriting) = (KeyFor(place, secret), !forceReadOnly && !about.IsReadOnly && about.Habits.Direction != Direction.Receive);
        var wire = sites.Wires.Make(origin);
        try
        {
            var (remote, traits) = await Probed(origin, key, wire, isWriting);
            CheckFree(remote, place);
            // 换了地址的，先看看那里有什么：还是那一版的接着算，不用从头对。网盘照编号认，换了就是换了一夹，不为这个把整个盘翻一遍。
            var there = remote.Identity == sites.LedgerOf(place)!.Identity
                ? null
                : origin is Origin.OneDrive or Origin.Dropbox or Origin.Baidu or Origin.Alipan
                    ? new RemoteListing()
                    : await remote.List(CancellationToken.None);
            var door = Vouched.DoorOf(about.Origin);
            await Swap(place, () =>
            {
                var saved = key.Secret;
                sites.SetSecret(saved, place);
                sites.Adopt(key, place, saved);
                var current = sites.Place(place);
                sites.Change(current with
                {
                    Origin = remote.Settled ?? origin,
                    IsReadOnly = forceReadOnly || current.IsReadOnly,
                    Habits = forceReadOnly ? current.Habits with { Direction = Direction.Receive } : current.Habits,
                });
                var ledger = sites.LedgerOf(place)!;
                if (there is not null) ledger.Rebase(remote.Identity, there, Paths.Set(sites.FolderOf(place).List().Items.Select(item => item.Path)));
                if (isWriting) ledger.Traits = traits;
                Engine.Forgive(ledger);
                sites.Site(place).Written++;
                sites.Wires.Adopt(place, wire);
                Unvouch(door);
            });
        }
        catch
        {
            if (!sites.Wires.Holds(wire)) sites.Wires.Close(wire);
            throw;
        }
    }

    /// <summary>没换密码的接着用正用着的那一个：令牌同时只能有一个人在换。</summary>
    private Key KeyFor(PlaceId place, string? secret) =>
        (secret is { Length: > 0 } ? sites.KeyFor(secret) : sites.KeyOf(place) ?? (sites.Place(place).Origin is Origin.Peer ? sites.KeyFor("") : null))
        ?? throw new Trouble(TroubleCode.BadCredentials, "要填密码");

    /// <summary>换到这个地址的话，是不是还是原来那一处。只是看看，什么都不动。</summary>
    public async Task<Likeness> Compare(PlaceId place, Origin origin, string? secret)
    {
        var about = sites.Place(place);
        if (!sites.IsRemote(place)) throw new Trouble(TroubleCode.Other, $"“{about.Name}”不是连着服务器的");
        if (secret is not { Length: > 0 } && origin is not Origin.Peer && origin.GetType() != about.Origin.GetType()) throw Tokens.Elsewhere();
        var ledger = sites.LedgerOf(place)!;
        return await sites.Briefly(origin, KeyFor(place, secret), async remote =>
        {
            await remote.Probe(isWriting: false, CancellationToken.None);
            if (remote.Identity == ledger.Identity) return new Likeness(true, 0, 0, 0);
            var there = await remote.List(CancellationToken.None);
            var (files, bases) = (Paths.Table<RemoteFile>(), ledger.Bases());
            foreach (var file in there.Files) files.TryAdd(file.Path, file);
            var (found, equal) = (bases.Values.Count(old => files.ContainsKey(old.Path)), bases.Values.Count(old => files.TryGetValue(old.Path, out var file) && old.IsAt(file)));
            return new Likeness(bases.Count > 0 && equal * 10 >= bases.Count * 9, found, bases.Count, equal);
        });
    }

    // 怎么同步

    /// <summary>改这台设备上怎么同步。手上的先停稳：正传着的照老样子传完，设置却已经变了，不管的那几个就说不清了。两边的文件都不动。</summary>
    public async Task SetHabits(PlaceId place, Habits habits)
    {
        var about = sites.Place(place);
        if (!sites.IsRemote(place)) throw new Trouble(TroubleCode.Other, $"“{about.Name}”不是连着服务器的");
        if (about.Origin.IsAlwaysReadOnly && habits.Direction != Direction.Receive)
        {
            throw new Trouble(TroubleCode.ReadOnly, $"“{about.Name}”只看不改，不能往对面发");
        }
        if (habits == about.Habits && !sites.Site(place).IsSwapping) return;
        await Swap(place, () =>
        {
            sites.Change(sites.Place(place) with { Habits = habits });
            // 以前跟着改名的，到这里重新算。
            sites.LedgerOf(place)!.SetLines(Ledger.FollowedFact, []);
            var reach = new Realm(habits, sites.IsCaseBlind(place));
            sites.Update(place, status => status with { Held = [.. status.Held.Where(reach.Holds)], IsSyncing = false, Progress = null });
            sites.Site(place).Written++;
        }, keeps: true);
        sites.Hub.Tell(new LibraryEvent.Status(place));
        sites.Hub.DocsChanged(place);
    }

    // 证书

    /// <summary>就认这一张。换过的要在那一处来源里认，不能在连别处的时候顺手点过去。</summary>
    public async Task Trust(CertificateQuestion question, PlaceId? place)
    {
        if (place is { } id)
        {
            var site = sites.Site(id);
            if (site.Status.Certificate is not { } asked || asked != question) throw new Trouble(TroubleCode.Other, "服务器的证书又变了，再看一眼");
            sites.Vouched.Accept(question);
            sites.Update(id, status => status with { Certificate = null, Trouble = null, Kind = null });
            keeper.Again(id);
            return;
        }
        if (question.IsChanged && sites.Places.Exists(one => IsBehind(one.Origin, (question.Host, question.Port)))) throw new Trouble(TroubleCode.Other, $"{question.Address} 换了证书，要到连着它的那一处来源里认");
        sites.Vouched.Accept(question);
        await Task.CompletedTask;
    }

    /// <summary>桶名放在主机名里的，也算这一台。</summary>
    private static bool IsBehind(Origin origin, (string Host, int Port) door) => Vouched.DoorOf(origin) is var (host, port) && port == door.Port
        && (host.Equals(door.Host, StringComparison.OrdinalIgnoreCase) || origin is Origin.S3 && door.Host.EndsWith($".{host}", StringComparison.OrdinalIgnoreCase));

    /// <summary>没有哪一处还连着这台，认过的证书就忘掉。</summary>
    private void Unvouch((string Host, int Port)? door)
    {
        if (door is { } gone && !sites.Places.Exists(one => IsBehind(one.Origin, gone))) sites.Vouched.Forget(gone.Host, gone.Port);
    }

    /// <summary>对面说过不让写、改成只收了的，再试一次。</summary>
    public Task Retry(PlaceId place)
    {
        if (sites.LedgerOf(place) is not { } ledger) return Task.CompletedTask;
        Engine.Forgive(ledger);
        return keeper.Refresh(place);
    }

    private static async Task<(IRemote, RemoteTraits)> Probed(Origin origin, Key key, ITransport wire, bool isWriting)
    {
        var remote = origin.Remote(key.Secret, wire, key) ?? throw new Trouble(TroubleCode.BadServer, "没有填服务器地址");
        try
        {
            return (remote, await remote.Probe(isWriting, CancellationToken.None));
        }
        catch (Refused refused)
        {
            throw refused.Trouble;
        }
    }

    private bool IsAt(Place place, IRemote remote) => sites.IdentityOf(place.Origin) == remote.Identity;

    /// <summary>试的这会儿也可能又点了一次，连上以后才看。</summary>
    private void CheckFree(IRemote remote, PlaceId? own = null)
    {
        if (sites.Places.Find(place => place.Id != own && IsAt(place, remote)) is { } there) throw new Trouble(TroubleCode.Exists, $"已经连着了，就是“{there.Name}”");
    }

    public void Rename(PlaceId place, string name)
    {
        var label = Label(name);
        sites.Change(sites.Place(place) with { Name = label });
        sites.PeerServers.GetValueOrDefault(place)?.UpdatePlaceName(label);
        sites.Hub.DocsChanged(place);
    }

    public async Task SetReadOnly(PlaceId place, bool isReadOnly)
    {
        var about = sites.Place(place);
        if (about.Origin.IsAlwaysReadOnly && !isReadOnly)
        {
            throw new Trouble(TroubleCode.ReadOnly, $"“{about.Name}”是只读网盘来源，不能改为可写");
        }
        if (about.IsReadOnly == isReadOnly) return;
        // 能不能写是连接时定下的，换了要重新连。正写着的那一趟先停下来：说了不写，就一个字都不能再写过去。
        if (sites.IsRemote(place)) await Swap(place, Set, keeps: true);
        else Set();
        sites.Hub.DocsChanged(place);
        if (!isReadOnly) keeper.SyncSoon(place);

        void Set() => sites.Change(sites.Place(place) with { IsReadOnly = isReadOnly });
    }

    /// <summary>只断开，原件和本地文件都不删。</summary>
    public async Task Remove(PlaceId place)
    {
        if (sites.PeerServers.Remove(place, out var peerServer)) peerServer.Stop();
        var door = sites.Find(place) is null ? null : Vouched.DoorOf(sites.Place(place).Origin);
        if (sites.Drop(place) is not { } site) return;
        await site.Rest();
        Unvouch(door);
        // 停的这会儿又连回来了，就别把它的东西清掉。
        if (sites.Find(place) is not null) return;
        sites.Wires.Drop(place);
        try
        {
            sites.SetSecret(null, place);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // 清不掉的留在凭据管理器里，来源已经断开了。
        }
        site.Ledger?.Dispose();
        sites.Records.Shelf.Close(place);
        Passing.Try(() => sites.Records.Index.RemoveAll(place));
        sites.Hub.Tell(new LibraryEvent.Docs(place));
    }
}
