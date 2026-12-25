namespace Markio;

/// <summary>
/// 挪到仓库不收的地方去的，不是删了。认得出还是原来那一篇的，跟着改名；认不准的、根本推不上去的，对面原来那份留着，说出来。
/// </summary>
internal sealed partial class Engine
{
    /// <summary>写明了不要的，早就在里面的、从里面挪过去的除外。</summary>
    private bool IsIgnored(Item item, Pass pass) =>
        item.Local is { } own && batch?.Ignores(Paths.Composed(own)) == true && !pass.Moved.Contains(item.Path);

    /// <summary>本地新冒出来、照规矩不推的：写明不要的、在链接和别的仓库里的、要放进大文件的、太大的。</summary>
    private bool IsStray(Item item) => batch is not null && item is { Base: null, Remote: null, Local: { } own, Hash: not null } && Paths.Composed(own) is var there
        && (item.IsUnclear || batch.Ignores(there) || batch.Objection(there, item.Size) is not null);

    /// <summary>
    /// 本地少了的 <paramref name="gone"/> 里，哪些是挪到不推的地方去了。这一趟新冒出来的才算：早就在那里的一份一样的，不能因此推上去。
    /// </summary>
    /// <param name="found">别的新冒出来的。</param>
    /// <param name="follow">对面跟着改名，返回改成了没有。</param>
    /// <param name="carry">对面不会改名、挪的时候又改过的：新的写过去，旧的删掉。</param>
    private async Task FollowStrays(List<Item> gone, List<Item> found, Pass pass, Func<Item, Item, Task<bool>> follow, Func<Item, Item, Task<bool>> carry)
    {
        var known = ledger.Strays();
        if (pass.Strays.Count + known.Count == 0) return;
        var (moves, waiting) = (ledger.Moves(), pass.Strays.ToDictionary(item => item.Path, Paths.It));
        // 原来就有的那个位置换了内容，也可能是挪过去盖掉的：和谁一模一样才算，只是像的不算，多半是草稿自己改了几句。
        var fresh = pass.Strays.FindAll(item => known.GetValueOrDefault(item.Path) != item.Print && !IsOld(item));
        if (IsWriting && gone.Count > 0 && waiting.Count > 0)
        {
            // 不归这里管的平常不读，真有东西少了，才看看是不是它。
            foreach (var item in fresh) if (item is { IsOutside: true, IsAway: false } && gone.Exists(old => MayBe(old, item))) item.Hash = Quietly(item.Local!) is { } data ? Digest.Version(data) : null;
            fresh.RemoveAll(item => item.Hash is null);
            var left = new List<Item>();
            // 应用里挪的说得准，不用猜。
            foreach (var old in gone)
            {
                if (!moves.TryGetValue(old.Path, out var there) || !waiting.TryGetValue(there, out var now) || now.Hash is null || !CanHold(now) && now.Hash != old.Base!.Hash) left.Add(old);
                else if (now.Hash == old.Base!.Hash && !now.IsUnclear || now.IsOutside) await Take(old, now);
                else if (now.IsUnclear) left.Add(old);
                else
                {
                    // 挪的时候里面的链接改过了：新的照推，旧的照删，一起过去。
                    waiting.Remove(now.Path);
                    pass.Moved.Add(now.Path);
                    pass.Renamed.Add(old.Path);
                }
            }
            foreach (var (old, now) in Alike(left, fresh.FindAll(item => !item.IsUnclear && waiting.ContainsKey(item.Path)))) await Take(old, now);
            var (hashes, others) = (fresh.ToLookup(item => item.Hash), found.ToLookup(item => Paths.Name(item.Path), Paths.It));
            var names = fresh.Where(item => !known.ContainsKey(item.Path)).ToLookup(item => Paths.Name(item.Path), Paths.It);
            foreach (var old in left.Where(old => !pass.Renamed.Contains(old.Path)))
            {
                var now = moves.TryGetValue(old.Path, out var there) && waiting.TryGetValue(there, out var one) ? one
                    : hashes[old.Base!.Hash].FirstOrDefault(item => waiting.ContainsKey(item.Path) && item.Hash != Empty)
                    // 推得上去的地方有一篇更像是它的，就是挪到那里去了。光名字一样的不算。
                    ?? (others[Paths.Name(old.Path)].Any(item => IsLike(old, item, pass)) ? null : names[Paths.Name(old.Path)].FirstOrDefault(item => waiting.ContainsKey(item.Path) && IsLike(old, item, pass)));
                if (now is not null) Leave(old, now);
            }
        }
        // 认出来是挪过去的先不记，没推成的下一趟还要认得。
        ledger.SetStrays(known, waiting.ToDictionary(one => one.Key, one => one.Value.Print, Paths.It));

        bool CanHold(Item item) => remote.Objection(Paths.Composed(item.Local!), item.Size) is null;

        // 上一趟还归这里管、或者那时候就在的，不是刚挪过去的。
        bool IsOld(Item item) => item.IsOutside && (pass.Released.Contains(item.Path) || pass.Before.GetValueOrDefault(item.Path)?.Stamp == item.Stamp);

        bool MayBe(Item old, Item item) => old.Base!.Version.Size is var size && (size < 0 || size == item.Size) || Paths.Same(Paths.Name(old.Path), Paths.Name(item.Path))
            || moves.GetValueOrDefault(old.Path) is { } there && Paths.Same(there, item.Path);

        async Task Take(Item old, Item now)
        {
            waiting.Remove(now.Path);
            if (now.Hash == old.Base!.Hash && await follow(old, now)) return;
            if (!now.IsOutside || !await carry(old, now)) Leave(old, now);
        }

        void Leave(Item old, Item now)
        {
            waiting.Remove(now.Path);
            pass.Kept[old.Path] = now.Path;
            pass.Renamed.Add(old.Path);
        }
    }

    /// <summary>挪到了不归这台设备管的地方：新的那份写到对面同一个位置，旧的才删。以后就不管它了。</summary>
    private async Task<bool> Carry(Item old, Item now, Pass pass, CancellationToken cancel)
    {
        if (old is not { Base: { } agreed, Remote: { } file } || now.Local is not { } local) return false;
        var there = Paths.Composed(local);
        // 对面又改过的先不动，两份都在。
        if (!agreed.IsAt(file) || remote.Objection(there, now.Size) is not null) return false;
        var data = folder.Read(local);
        if (batch is not null)
        {
            await remote.Write(data, there, null, pass.Traits, cancel);
            await remote.Remove(file.Path, file.Version, pass.Traits, cancel);
            pass.Basket.Add(new Staged(old.Path, () => { }, () =>
            {
                ledger.Forget(old.Path);
                Journal?.Add(StepKind.Moved, old.Path, now.Path);
            }, () => { }) { There = there, Hash = now.Hash! });
            return true;
        }
        try
        {
            await remote.Write(data, there, null, pass.Traits, cancel);
        }
        catch (Refused refused) when (refused.IsChanged && MayFetch(there, now.Size))
        {
            // 上次写到一半断了的，那里也许已经是这一份。
            if (Digest.Version((await remote.Read(there, null, cancel)).Data) != now.Hash) return false;
        }
        await remote.Remove(file.Path, file.Version, pass.Traits, cancel);
        ledger.Forget(old.Path);
        Journal?.Add(StepKind.Moved, old.Path, now.Path);
        return true;
    }

    /// <summary>内容一样的配成对。几个都一样的，挑位置最像的：一整夹挪过去，后半截的路是一样的。</summary>
    private static List<(Item, Item)> Alike(List<Item> gone, List<Item> fresh)
    {
        var (pairs, now) = (new List<(Item, Item)>(), fresh.ToLookup(item => item.Hash));
        foreach (var same in gone.GroupBy(item => item.Base!.Hash))
        {
            // 空文件都长一样，名字也一样才算。
            var ranked = same.SelectMany(old => now[same.Key].Select(one => (Old: old, Now: one, Score: Tail(old.Path, one.Path)))).Where(pair => pair.Score > 0 || same.Key != Empty)
                .OrderByDescending(pair => pair.Score).ThenBy(pair => pair.Old.Path, Paths.Sorting).ThenBy(pair => pair.Now.Path, Paths.Sorting);
            var used = new HashSet<Item>();
            foreach (var (old, one, _) in ranked)
            {
                if (used.Contains(old) || used.Contains(one)) continue;
                used.UnionWith([old, one]);
                pairs.Add((old, one));
            }
        }
        return pairs;
    }

    /// <summary>从后往前数，有几层是一样的。</summary>
    private static int Tail(string one, string other) => one.Split('/').Reverse().Zip(other.Split('/').Reverse()).TakeWhile(pair => Paths.Same(pair.First, pair.Second)).Count();

    /// <summary>名字一样，是不是就是那一篇改过的。看得到原文的，要有三分之一的话还在；看不到的，宁可当成是。</summary>
    private bool IsLike(Item old, Item now, Pass pass) => now.Hash is null || LinesOf(old, pass) is not { } were || LinesOf(now, pass) is not { } are || were.Count > 0 && were.Count(are.Contains) * 3 >= were.Count;

    /// <summary>
    /// 有哪些话：本地还在的看现在的，不在了的看说好的那一版。看不到的是空的。几百篇对几百篇的时候，不能比一次读一次。
    /// </summary>
    private HashSet<string>? LinesOf(Item item, Pass pass)
    {
        // 同一个名字在本地换过内容的，也不会记混。
        var key = $"{item.Local ?? item.Base!.Hash}\n{item.Hash}";
        if (pass.Lines.TryGetValue(key, out var ready)) return ready;
        var text = item.Local is { } local ? Quietly(local) is { } data ? Words(data) ?? "" : null : Old(item.Base!.Hash);
        return pass.Lines[key] = text is null ? null : [.. text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0)];
    }

    /// <summary>新的那一份没推上去的，原来那份先不删。</summary>
    private void KeepUnsent(IEnumerable<Item> leaving, List<Item> items, Pass pass, Report report, HashSet<string> again)
    {
        // 挪过去盖掉了原来就有的一篇，也算新的那一份。
        List<Item> stuck = [.. items.Where(item => item.Local is not null && item.Hash != item.Base?.Hash && (report.Troubles.ContainsKey(item.Path) || again.Contains(item.Path))), .. pass.Unread];
        List<Item> fresh = [.. stuck.Where(item => item.Base is null)];
        var (moves, known) = (ledger.Moves(), new List<(string, string)>());
        if (stuck.Count == 0 && moves.Count == 0) return;
        foreach (var old in leaving.Where(item => item is { Base: not null, Local: null, Remote: not null }))
        {
            var there = moves.GetValueOrDefault(old.Path);
            // 应用里挪过去的那一夹这会儿读不出来：新的那份在不在、传没传都不知道。
            if (there is not null && pass.Hides(there))
            {
                pass.Kept.TryAdd(old.Path, there);
                continue;
            }
            var now = there is not null && stuck.Find(item => Paths.Same(item.Path, there)) is { } moved ? moved
                : stuck.Find(item => item.Hash == old.Base!.Hash) ?? fresh.Find(item => !item.IsAway && Paths.Same(Paths.Name(item.Path), Paths.Name(old.Path)) && IsLike(old, item, pass))
                // 连名字也换了的，看得到两边的字才比。
                ?? (Paths.IsDoc(old.Path) && LinesOf(old, pass) is not null ? fresh.Find(item => item.Hash is not null && Paths.IsDoc(item.Path) && IsLike(old, item, pass)) : null)
                // 名字换了，这会儿又读不出来的，一样大就当成是。
                ?? fresh.Find(item => item.Hash is null && item.Size > 0 && item.Size == old.Base!.Version.Size);
            if (now is null) continue;
            if (batch is null && !moves.ContainsKey(old.Path)) known.Add((old.Path, now.Path));
            // 对面不分大小写，名字只差大小写的挡着新的那一份：先删才放得进去，删完马上再来一趟。说不清分不分的，看是不是因为那里已经有了才没收。
            if (batch is null && now.Base is null && Blind(old.Path) == Blind(now.Path) && (remote.IsCaseBlind || again.Contains(now.Path)))
            {
                again.Add(now.Path);
                continue;
            }
            pass.Kept.TryAdd(old.Path, now.Path);
        }
        // 认出来了就记下，后来改得面目全非也还是它。
        if (known.Count > 0) ledger.Move(known);
    }

    /// <summary>对面和本地都是说好的那一版的，内容就在手边：对面抄了一份、挪了一夹，不用再取。</summary>
    private void FindTwins(List<Item> items, Pass pass)
    {
        var sizes = items.Where(item => item is { Base: null, Local: null, Remote.Version.Hash: not null }).Select(item => item.Remote!.Version.Size).ToHashSet();
        if (batch is null && sizes.Count == 0) return;
        foreach (var item in items)
        {
            if (item is not { Base: { } agreed, Local: { } local } || item.Hash != agreed.Hash) continue;
            var hash = batch is not null ? agreed.Version.Tag : !sizes.Contains(item.Size) ? null : item.Remote is { } file && agreed.IsAt(file) ? file.Version.Hash : Quietly(local) is { } data ? remote.HashOf(data) : null;
            if (hash is not null) pass.Twins.TryAdd(hash, local);
        }
    }
}
