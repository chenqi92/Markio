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
    private async Task FollowStrays(List<Item> gone, List<Item> found, Pass pass, Func<Item, Item, Task<bool>> follow)
    {
        var (known, moves) = (ledger.Strays(), ledger.Moves());
        var waiting = pass.Strays.ToDictionary(item => item.Path, Paths.It);
        // 原来就有的那个位置换了内容，也可能是挪过去盖掉的：和谁一模一样才算，只是像的不算，多半是草稿自己改了几句。
        var fresh = pass.Strays.FindAll(item => known.GetValueOrDefault(item.Path) != item.Hash);
        if (IsWriting && gone.Count > 0 && waiting.Count > 0)
        {
            var left = new List<Item>();
            // 应用里挪的说得准，不用猜。
            foreach (var old in gone)
            {
                if (!moves.TryGetValue(old.Path, out var there) || !waiting.TryGetValue(there, out var now) || !CanHold(now) && now.Hash != old.Base!.Hash) left.Add(old);
                else if (now.Hash == old.Base!.Hash && !now.IsUnclear) await Take(old, now);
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
                    ?? (others[Paths.Name(old.Path)].Any(item => IsLike(old, item)) ? null : names[Paths.Name(old.Path)].FirstOrDefault(item => waiting.ContainsKey(item.Path) && IsLike(old, item)));
                if (now is not null) Leave(old, now);
            }
        }
        // 认出来是挪过去的先不记，没推成的下一趟还要认得。
        ledger.SetStrays(known, waiting.ToDictionary(one => one.Key, one => one.Value.Hash!, Paths.It));

        bool CanHold(Item item) => batch!.Objection(Paths.Composed(item.Local!), item.Size) is null;

        async Task Take(Item old, Item now)
        {
            waiting.Remove(now.Path);
            if (!await follow(old, now)) Leave(old, now);
        }

        void Leave(Item old, Item now)
        {
            waiting.Remove(now.Path);
            pass.Kept[old.Path] = now.Path;
            pass.Renamed.Add(old.Path);
        }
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
    private bool IsLike(Item old, Item now)
    {
        if (Old(old.Base!.Hash) is not { } before) return true;
        try
        {
            var (were, are) = (Lines(before), Lines(Words(folder.Read(now.Local!)) ?? ""));
            return were.Count > 0 && were.Count(are.Contains) * 3 >= were.Count;
        }
        catch (Trouble)
        {
            return true;
        }

        static HashSet<string> Lines(string text) => [.. text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0)];
    }

    /// <summary>新的那一份没推上去的，原来那份先不删。</summary>
    private void KeepUnsent(IEnumerable<Item> leaving, List<Item> items, Pass pass, Report report, HashSet<string> again)
    {
        if (batch is null || report.Troubles.Count + again.Count == 0) return;
        var stuck = items.FindAll(item => item is { Base: null, Local: not null, Remote: null } && (report.Troubles.ContainsKey(item.Path) || again.Contains(item.Path)));
        if (stuck.Count == 0) return;
        var moves = ledger.Moves();
        foreach (var old in leaving.Where(item => item is { Base: not null, Local: null, Remote: not null }))
        {
            var now = moves.TryGetValue(old.Path, out var there) && stuck.Find(item => Paths.Same(item.Path, there)) is { } moved ? moved
                : stuck.Find(item => item.Hash == old.Base!.Hash) ?? stuck.Find(item => Paths.Same(Paths.Name(item.Path), Paths.Name(old.Path)) && IsLike(old, item));
            if (now is not null) pass.Kept.TryAdd(old.Path, now.Path);
        }
    }

    /// <summary>对面和本地都是说好的那一版的，内容就在手边：对面抄了一份、挪了一夹，不用再取。</summary>
    private void FindTwins(List<Item> items, Pass pass)
    {
        if (batch is null) return;
        foreach (var item in items) if (item is { Base: { Version.Tag: { } tag } agreed, Local: { } local } && item.Hash == agreed.Hash) pass.Twins.TryAdd(tag, local);
    }
}
