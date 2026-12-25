namespace Markio;

/// <summary>哪些归这台设备管，改了设置以后怎么接上。不管的只是忘掉，两边的文件都不动。</summary>
internal sealed partial class Engine
{
    // 整夹改了名的，勾过的、去掉的都跟着

    /// <summary>
    /// 勾过、去掉过、写明不要的文件夹，在哪一边整夹改了名：设置跟着改。不然勾过的一改名就没人管了，不要的一改名就传出去了。
    /// 返回跟着改了名的那几夹原来叫什么，里面说好过的还要管到底。
    /// </summary>
    private async Task<HashSet<string>> Follow(Dictionary<string, Ledger.Base> bases, Dictionary<string, Ledger.Known> known, Folder.Listing local, RemoteListing there)
    {
        var followed = ledger.Lines(Ledger.FollowedFact);
        followed.RemoveWhere(folder => !bases.Keys.Any(path => Paths.IsInside(path, folder)));
        var isBlind = remote.IsCaseBlind || folder.IsCaseBlind;
        var (byStamp, byName) = (new Lazy<ILookup<string, Folder.Item>>(() => local.Items.ToLookup(item => item.Stamp)), new Lazy<ILookup<string, RemoteFile>>(() => there.Files.ToLookup(file => Paths.Name(file.Path), Paths.It)));
        if (!new Realm(habits, isBlind).IsWhole)
        {
            // 套着的一层一层跟，改一处重新看一遍。
            for (var done = Paths.Set(); Shift(done) is var (old, now); )
            {
                done.Add(old);
                if (Renamed(habits, old, now, isBlind) is not { } next) continue;
                await Rechoose(next);
                habits = next;
                followed.Add(old);
                ledger.SetLines(Ledger.FollowedFact, followed);
                Journal?.Add(StepKind.Said, old, $"改名成了“{now}”，{(new Realm(next, isBlind).Holds($"{now}/_") ? "接着同步" : "还是不同步")}");
            }
        }
        ledger.SetLines(Ledger.FollowedFact, followed);
        return followed;

        (string Old, string Now)? Shift(HashSet<string> done)
        {
            var (reach, strays, shadows) = (new Realm(habits, isBlind), ledger.Strays(), ledger.Shadows());
            // 几万个文件多半在几百个文件夹里，一夹只看一遍。
            var roots = habits.Folders.Marks.Select(mark => mark.Folder).Where(folder => folder.Length > 0)
                .Concat(strays.Keys.Concat(shadows.Keys).Select(Paths.Folder).Distinct().Select(folder => reach.Root($"{folder}/_")).OfType<string>()).Distinct(Paths.It).Where(root => !done.Contains(root)).ToList();
            if (roots.Count == 0) return null;
            var (here, beyond) = (local.Folders.Select(Spelled).ToHashSet(StringComparer.Ordinal), Above(there.Files.Select(file => file.Path)));
            var (stamps, tags) = (new Lazy<Dictionary<string, List<(string, string)>>>(() => Sorted(known.Values.Select(one => (one.Path, one.Stamp)).Concat(strays.Where(one => one.Value.StartsWith('=')).Select(one => (one.Key, one.Value[1..]))))),
                new Lazy<Dictionary<string, List<(string, (string?, long))>>>(() => Sorted(bases.Values.Select(old => (old.There, (old.Version.Tag, old.Version.Size))).Concat(shadows.Select(one => (one.Key, one.Value))))));
            foreach (var root in roots.OrderBy(folder => folder.Length).ThenBy(folder => folder, Paths.Sorting))
            {
                // 本地：原来那里空了，别处新冒出来的一夹，里面的位置、大小、时间都对得上。
                if (!here.Contains(Spelled(root)) && !local.Hides(root) && stamps.Value.GetValueOrDefault(Spelled(root)) is { } were
                    && Voted(root, were, (_, stamp) => byStamp.Value[stamp].Select(item => item.Path), folder => known.Keys.Concat(strays.Keys).Any(path => Paths.IsInside(path, folder))) is { } now) return (root, now);
                // 对面：标记一样就是它；挪过地方标记会变的，看位置和大小。
                if (!beyond.Contains(Spelled(root)) && there.Why(root) is null && ledger.Folders() is { } folders && tags.Value.GetValueOrDefault(Spelled(root)) is { } had
                    && Voted(root, had, (path, about) => byName.Value[Paths.Name(path)].Where(file => about.Item1 is not null && file.Version.Tag == about.Item1 || (about.Item2 < 0 ? !remote.HasOwnTags : file.Version.Size == about.Item2)).Select(file => file.Path),
                        folder => folders.Keys.Any(one => Paths.IsInside(one, folder))) is { } moved) return (root, moved);
            }
            return null;

            // 照在哪几个要看的文件夹里面分好。
            Dictionary<string, List<(string, T)>> Sorted<T>(IEnumerable<(string Path, T About)> all)
            {
                var (wanted, sorted) = (roots.Select(Spelled).ToHashSet(StringComparer.Ordinal), new Dictionary<string, List<(string, T)>>(StringComparer.Ordinal));
                foreach (var one in all)
                {
                    for (var folder = Spelled(Paths.Folder(one.Path)); folder.Length > 0; folder = Paths.Folder(folder))
                    {
                        if (!wanted.Contains(folder)) continue;
                        if (sorted.TryGetValue(folder, out var same)) same.Add(one);
                        else sorted.Add(folder, [one]);
                    }
                }
                return sorted;
            }
        }

        // 每一个文件夹，和它上面的几层。
        HashSet<string> Above(IEnumerable<string> paths)
        {
            var all = new HashSet<string>(StringComparer.Ordinal);
            foreach (var own in paths.Select(Paths.Folder).Distinct(StringComparer.Ordinal)) for (var folder = Spelled(own); folder.Length > 0 && all.Add(folder); folder = Paths.Folder(folder)) { }
            return all;
        }

        string Spelled(string path) => isBlind ? Blind(path) : Paths.Composed(path);

        string? Voted<T>(string root, List<(string Path, T About)> were, Func<string, T, IEnumerable<string>> find, Func<string, bool> isOld)
        {
            var (some, votes) = (were.DistinctBy(one => one.Path, Paths.It).OrderBy(one => one.Path, StringComparer.Ordinal).Take(50).ToList(), Paths.Table<int>());
            foreach (var (path, about) in some)
            {
                var rest = path[root.Length..];
                foreach (var found in find(path, about))
                {
                    if (found.Length > rest.Length && found.EndsWith(rest, StringComparison.Ordinal)) votes[found[..^rest.Length]] = votes.GetValueOrDefault(found[..^rest.Length]) + 1;
                }
            }
            // 挪进原来就有的一夹里去的不算改名，那一夹有它自己的规矩。
            foreach (var (folder, count) in votes.OrderByDescending(one => one.Value).ThenBy(one => one.Key.Length)) if (count * 2 >= some.Count && Spelled(folder) != Spelled(root) && !isOld(folder)) return folder;
            return null;
        }
    }

    /// <summary>一个文件夹改了名以后，勾过、去掉过的还是它。没有要改的是空的。</summary>
    public static Habits? Renamed(Habits habits, string old, string now, bool isBlind)
    {
        var (reach, next) = (new Realm(habits, isBlind), habits with { Folders = habits.Folders.Moved(old, now, isBlind) });
        // 照名字写的规矩，改了名就对不上了，添一条只指它的：不要的不能因为改了名就传出去。
        if (reach.Root($"{old}/_") is { } root && Paths.Same(root, old) && new Realm(next, isBlind).Holds($"{now}/_"))
        {
            next = next with { Ignored = $"{next.Ignored.TrimEnd('\n')}\n{Ignoring.Only(now)}\n".TrimStart('\n') };
        }
        return next == habits ? null : next;
    }

    /// <summary>对面有哪些文件夹，给人勾的时候看；不管的那几夹里有什么，各记几十个。</summary>
    private void Remember(RemoteListing there, Realm reach)
    {
        var (own, folders) = (new Dictionary<string, int>(StringComparer.Ordinal), Paths.Table<int?>());
        foreach (var file in there.Files) own[Paths.Folder(file.Path)] = own.GetValueOrDefault(Paths.Folder(file.Path)) + 1;
        foreach (var (folder, count) in own)
        {
            if (folder.Length == 0) continue;
            folders[folder] = (folders.GetValueOrDefault(folder) ?? 0) + count;
            for (var above = Paths.Folder(folder); above.Length > 0; above = Paths.Folder(above)) folders.TryAdd(above, 0);
        }
        // 没列成的一夹说不上有几个，以前看到过的里面几层也说不上。
        if (there.Closed.Count > 0)
        {
            foreach (var path in ledger.Folders()?.Keys ?? Enumerable.Empty<string>()) if (there.Closed.Any(folder => Paths.IsInside(path, folder))) folders[path] = null;
            foreach (var path in there.Closed) if (path.Length > 0) folders[path] = null;
        }
        ledger.SetFolders(folders);
        var shadows = Paths.Table<(string? Tag, long Size)>();
        if (!reach.IsWhole)
        {
            var counts = Paths.Table<int>();
            foreach (var file in there.Files.OrderBy(file => file.Path, StringComparer.Ordinal))
            {
                if (reach.Holds(file.Path) || reach.Root(file.Path) is not { } root || counts.GetValueOrDefault(root) is var count && count >= 50) continue;
                counts[root] = count + 1;
                shadows[file.Path] = (file.Version.Tag, file.Version.Size);
            }
        }
        ledger.SetShadows(ledger.Shadows(), shadows);
    }

    // 换了方向

    private const string WayFact = "way", DoubtfulFact = "doubtful";

    /// <summary>
    /// 刚开始往那边写、刚开始从那边拿的：这以前只剩一边有的，不能当成是删了，忘掉说好的，从还有的那一边补齐。认出来是改名的不算。
    /// </summary>
    private void Turn(List<Item> items, Pass pass)
    {
        var (now, last) = ($"{(IsTaking ? "收" : "")}{(IsWriting ? "发" : "")}", ledger.Fact(WayFact));
        var doubtful = ledger.Lines(DoubtfulFact);
        if (now == last && doubtful.Count == 0) return;
        var (takes, writes) = (IsTaking && last?.Contains('收') == false, IsWriting && last?.Contains('发') == false);
        var lost = new List<Item>();
        foreach (var item in items)
        {
            if (item.Base is null || item.Local is null == item.Remote is null || pass.Renamed.Contains(item.Path)) continue;
            if (item.Remote is null ? takes || IsTaking && doubtful.Contains(item.Path) : writes || IsWriting && doubtful.Contains(item.Path)) lost.Add(item);
        }
        ledger.Together(() =>
        {
            ledger.Forget(lost.Select(item => item.Path));
            // 这一趟没看清楚的，看清楚的那一趟再说。
            doubtful = takes || writes ? Paths.Set(pass.Unsure) : [.. doubtful.Where(pass.Unsure.Contains)];
            ledger.SetLines(DoubtfulFact, doubtful);
            ledger.SetFact(WayFact, now);
        });
        foreach (var item in lost)
        {
            item.Base = null;
            pass.Sent.Remove(item.Path);
        }
    }

    // 只发

    /// <summary>只发的时候，两边不一样的不动对面，记一声。</summary>
    private static void Leave(Item item, Pass pass, string why)
    {
        // 同一版只说一次，说法变了也一样。
        lock (pass.Left) pass.Left[item.Path] = (why, item.Remote is { Version: var version } ? version.Tag ?? $"{version.Size}" : "没了");
    }

    /// <summary>这一趟都看过了：没有跟的列出来，头一次见到的记进同步记录。</summary>
    private void Tell(Pass pass, Report report)
    {
        report.Later = pass.Laters.Count == 0 ? 0 : ledger.Laters().Count;
        report.Left.Clear();
        report.Left.AddRange(pass.Left.OrderBy(one => one.Key, Paths.Sorting).Select(one => new Untouched(one.Key, one.Value.Why)));
        if (report.Stopped is not null) return;
        var known = ledger.Passed();
        foreach (var (path, (why, print)) in pass.Left.OrderBy(one => one.Key, Paths.Sorting)) if (known.GetValueOrDefault(path) != print) Journal?.Add(StepKind.Left, path, why);
        ledger.SetPassed(known, pass.Left.ToDictionary(one => one.Key, one => one.Value.Print, Paths.It));
    }

    /// <summary>只发：对面多出来的、改过的、删了的，一样都不跟，也不盖。</summary>
    private async Task<Outcome> Hand(Item item, Pass pass, CancellationToken cancel)
    {
        switch (item)
        {
            case { Local: null, Remote: null }:
                ledger.Forget(item.Path);
                return new Outcome();
            case { Base: null, Local: null }:
                Leave(item, pass, "对面多出来的，没有拿");
                return new Outcome();
            case { Base: null, Local: { } local, Remote: null }: return await Offer(item, local, pass, cancel);
            case { Base: { } agreed, Local: { } local, Remote: null }:
                if (item.Hash == agreed.Hash && pass.SentTo(item.Path).Count == 0)
                {
                    Leave(item, pass, "对面删了，这里的留着");
                    return new Outcome();
                }
                // 这里又改过的，是新的一份，对面那个位置正空着。
                return await GoneThere(item, agreed, local, pass, cancel);
            case { Remote: { } file } when IsWriting:
                if (pass.Held.Contains(item.Path)) return new Outcome();
                var (seen, isWaiting) = await Recognized(item, file, pass, cancel);
                if (isWaiting) return new Outcome();
                if (seen is null)
                {
                    Leave(item, pass, item.Base is null ? "两边各有一份，不一样，没有动" : item.Local is null ? "对面改过，没有跟着删" : "对面改过，没有拿也没有盖");
                    // 以后就是对面自己的东西了。
                    if (item.Local is null) ledger.Forget(item.Path);
                    return new Outcome();
                }
                item.Base = seen;
                return item.Local is { } own ? await Follow(item, seen, own, file with { Version = seen.Version }, pass, cancel) : await GoneHere(item, seen, file with { Version = seen.Version }, pass, cancel);
            default: return new Outcome();
        }
    }

    /// <summary>对面那一份是不是就是说好的，或者我自己写过去的。是就返回现在说好的，不是的、说不准的是空的。只看，不落到本地。</summary>
    private async Task<(Ledger.Base? Agreed, bool IsWaiting)> Recognized(Item item, RemoteFile file, Pass pass, CancellationToken cancel)
    {
        var (sent, old) = (pass.SentTo(item.Path), item.Base);
        if (old?.IsAt(file) == true) return (old, false);
        // 标记清清楚楚变了，又没有哪一次是没等到回音的，就是别人改的。
        if (old is { Version: { IsSettled: true, Tag: not null } } && file.Version is { IsSettled: true, Tag: not null } && sent.Count == 0 && !old.Version.IsSame(file.Version) && Ready(item, file, pass) is null) return (null, false);
        // 头一次两边都有的：大小不一样，内容一定不一样。
        if (old is null && sent.Count == 0 && file.Version.Size >= 0 && file.Version.Size != item.Size) return (null, false);
        if (seen.TryGetValue(item.Path, out var last) && last == (file.Version.Tag, item.Hash) && file.Version.Tag is not null) return (null, false);
        byte[] theirs;
        RemoteVersion version;
        try
        {
            (theirs, version) = await Fetch(item, file, pass, cancel);
        }
        catch (Postponed)
        {
            return (null, true);
        }
        var hash = Digest.Version(theirs);
        if (hash != item.Hash && hash != old?.Hash && !sent.Exists(one => one.Mine == hash || IsHalf(one, theirs, pass)))
        {
            seen[item.Path] = (file.Version.Tag, item.Hash);
            return (null, false);
        }
        var agreed = new Ledger.Base(item.Path, file.Path, hash, version);
        ledger.Agree(agreed, TextOf(theirs, item.Path), Remaining(sent, version, pass));
        return (agreed, false);
    }

    /// <summary>只发的时候比过、确实不一样的，没变就不用每一趟都取来再比。</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string? Tag, string? Hash)> seen = new(Paths.It);
}
