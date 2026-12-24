namespace Markio;

/// <summary>认出改名：少了一个、多了一个，内容一样，而且都只有一个候选。</summary>
/// <remarks>认不出也不会丢，只是当成一删一增；认出来了，别的设备同时改的字才能并到新名字上。</remarks>
internal sealed partial class Engine
{
    /// <summary>空文件都长一样，认不出谁是谁。</summary>
    private static readonly string Empty = Digest.Version([]);

    /// <summary>返回动过的，它们这一趟不再处理。</summary>
    private async Task<HashSet<string>> FollowRenames(List<Item> items, Pass pass, Report report, CancellationToken cancel)
    {
        // 放进篮子的、先放着的，这一趟也不再处理，但是不用为它们再来一趟。
        var (again, settled) = (Paths.Set(), Paths.Set());
        var gone = items.FindAll(item => item is { Base: not null, Local: null, Remote: not null });
        var found = items.FindAll(item => item is { Base: null, Local: not null, Remote: null }).Except(pass.Strays).ToList();
        foreach (var (old, now) in Matches(gone, found, item => item.Hash)) await There(old, now);
        if (batch is not null) await FollowStrays(gone.FindAll(item => !pass.Renamed.Contains(item.Path)), found, pass, (old, now) => There(old, now));
        foreach (var (old, now) in Twins(gone, found, pass)) await There(old, now, isSame: false);
        if (pass.Basket.Count > 0) report.DidWork = true;
        var lost = items.FindAll(item => item is { Base: not null, Local: not null, Remote: null });
        var fresh = items.FindAll(item => item is { Base: null, Local: null, Remote: not null });
        var hashes = await Recognize(lost, fresh, cancel);
        foreach (var (old, now) in Matches(lost, fresh.FindAll(item => hashes.ContainsKey(item.Path)), item => hashes[item.Path])) Here(old, now, isSame: true);
        foreach (var (old, now) in Twins(lost, fresh, pass)) Here(old, now, isSame: false);
        items.RemoveAll(item => again.Contains(item.Path) || settled.Contains(item.Path));
        return again;

        async Task<bool> There(Item old, Item now, bool isSame = true)
        {
            pass.Renamed.Add(old.Path);
            if (!IsWriting) return false;
            if (pass.IsHolding || IsFresh(now, pass))
            {
                report.IsWaiting = true;
                settled.UnionWith([old.Path, now.Path]);
                return true;
            }
            var staged = pass.Basket.Count;
            try
            {
                if (!await RenameThere(old, now, isSame, pass, cancel)) return false;
            }
            catch (Exception error) when (error is Refused || error is Trouble trouble && trouble.Code != TroubleCode.BadCredentials)
            {
                // 对面不分大小写，只改大小写的没改成：不能照一删一增做，删了旧的、新的又没传上去，对面就一份都没有了。
                settled.UnionWith([old.Path, now.Path]);
                if (error is Refused { IsChanged: true }) again.Add(now.Path);
                else report.Troubles[now.Path] = Trouble.Of(error, $"“{Paths.Name(now.Path)}”").Message;
                if (error is Trouble { Code: TroubleCode.Busy } busy) report.Stopped = busy;
                return true;
            }
            (pass.Basket.Count > staged ? settled : again).UnionWith([old.Path, now.Path]);
            return true;
        }

        void Here(Item old, Item now, bool isSame)
        {
            pass.Renamed.Add(old.Path);
            if (RenameHere(old, now, isSame, pass)) again.UnionWith([old.Path, now.Path]);
        }
    }

    /// <summary>对面新冒出来的 <paramref name="fresh"/> 里，和 <paramref name="lost"/> 一样大的都是什么内容。能不取就不取。</summary>
    private async Task<Dictionary<string, string>> Recognize(List<Item> lost, List<Item> fresh, CancellationToken cancel)
    {
        var hashes = Paths.Table<string>();
        if (lost.Count == 0 || fresh.Count == 0) return hashes;
        // 标记一样内容就一样，不用读。
        var tags = lost.Where(item => remote.HasOwnTags && item.Base!.Version.Tag is not null).ToLookup(item => item.Base!.Version.Tag, item => item.Base!.Hash);
        foreach (var item in fresh)
        {
            if (tags[item.Remote!.Version.Tag].FirstOrDefault() is { } same) hashes[item.Path] = same;
        }
        if (batch is not null) return hashes;
        var sizes = lost.ToLookup(item => item.Base!.Version.Size);
        var known = new Dictionary<string, string?>();
        foreach (var item in fresh)
        {
            if (hashes.ContainsKey(item.Path) || item.Remote is not { Version: { Size: > 0 and var size } version } file || !sizes.Contains(size)) continue;
            if (version.Hash is { } wanted)
            {
                // 对面说了散列的，拿手上的来算。
                if (sizes[size].FirstOrDefault(old => HashOf(old) == wanted) is { } same) hashes[item.Path] = same.Base!.Hash;
                continue;
            }
            try
            {
                // 反正是新文件，迟早要读。读不出来的留给后面去报。
                hashes[item.Path] = Digest.Version((await remote.Read(file.Path, version, cancel)).Data);
            }
            catch (Exception error) when (error is Trouble or Refused)
            {
            }
        }
        return hashes;

        // 说好的那一版，照对面的办法算。本地改过、原文又没留下的说不上来。
        string? HashOf(Item old)
        {
            if (known.TryGetValue(old.Path, out var ready)) return ready;
            var data = old.Hash == old.Base!.Hash ? Quietly(old.Local!) : ledger.Text(old.Base.Hash);
            return known[old.Path] = data is null ? null : remote.HashOf(data);
        }
    }

    /// <summary>对面不分大小写的时候，只差大小写的两个不能都在，那就是改了名，内容改过也是。</summary>
    private List<(Item, Item)> Twins(List<Item> lost, List<Item> found, Pass pass)
    {
        if (!remote.IsCaseBlind) return [];
        var now = found.ToLookup(item => Blind(item.Path));
        return [.. lost.Where(old => !pass.Renamed.Contains(old.Path)).Select(old => (Old: old, Now: now[Blind(old.Path)].FirstOrDefault())).Where(pair => pair.Now is not null).Select(pair => (pair.Old, pair.Now!))];
    }

    private bool IsTwin(Item old, Item now) => remote.IsCaseBlind && Blind(old.Path) == Blind(now.Path);

    private static List<(Item, Item)> Matches(List<Item> lost, List<Item> found, Func<Item, string?> hash)
    {
        var (old, now) = (lost.ToLookup(item => item.Base!.Hash), found.ToLookup(hash));
        return [.. old.Where(same => same.Key != Empty && same.Count() == 1 && now[same.Key].Count() == 1)
            .Select(same => (Old: same.Single(), Now: now[same.Key].Single())).OrderBy(pair => pair.Old.Path, Paths.Sorting)];
    }

    /// <summary>本地改了名，对面跟着改。</summary>
    /// <param name="isSame">挪过以后一个字没改。改过的先只换名字，内容下一趟再对。</param>
    private async Task<bool> RenameThere(Item old, Item now, bool isSame, Pass pass, CancellationToken cancel)
    {
        if (old is not { Base: { } agreed, Remote: { } file } || now.Local is not { } local) return false;
        try
        {
            if (isSame && (!agreed.Version.IsSame(file.Version) || !agreed.Version.IsSettled))
            {
                // 对面又改过：先把新内容放进改了名的这一篇，下一趟名字就对得上了。
                var (theirs, version) = await Fetch(old, file, pass, cancel);
                var hash = Digest.Version(theirs);
                // 原来那一篇上次已经删掉了，这是后来的人在同一个名字上新写的。
                if (hash != agreed.Hash && pass.Leaving.Contains(old.Path)) return false;
                if (hash == agreed.Hash || pass.SentTo(old.Path).Count > 0)
                {
                    var isAgreed = hash == agreed.Hash;
                    ledger.Agree(new Ledger.Base(old.Path, file.Path, agreed.Hash, isAgreed ? version : agreed.Version), null, pass.SentTo(old.Path));
                    return isAgreed && version.IsSettled;
                }
                Keep(now.Path, folder.Read(local));
                folder.Write(theirs, local, agreed.Hash);
                ledger.Agree(new Ledger.Base(old.Path, file.Path, hash, version), TextOf(theirs, old.Path));
                return true;
            }
            // 不能直接改名的，照一增一删做就好。
            var there = PlaceOf(now, local);
            if (!pass.Traits.CanMove || batch is null && remote.Objection(there, now.Size) is not null) return false;
            if (batch is not null)
            {
                await remote.Move(file.Path, there, file.Version, pass.Traits, cancel);
                var mine = new Ledger.Sent(now.Path, null, agreed.Hash, Now());
                pass.Basket.Add(new Staged(now.Path, () => ledger.Intend(mine, null), () =>
                {
                    ledger.Agree(new Ledger.Base(now.Path, there, agreed.Hash, file.Version), null);
                    ledger.Forget(old.Path);
                }, Withdrawing(mine, pass)));
                return true;
            }
            var moved = await Shift();
            var isSure = pass.Traits.GuardsNewMove && pass.Traits.Protects(file.Version);
            var sent = new Ledger.Sent(now.Path, null, agreed.Hash, Now(), IsHeard: true);
            // 对面也改过的，说好的还是原来那一版，下一趟照它合。
            var next = new Ledger.Base(now.Path, there, agreed.Hash, isSame || agreed.IsAt(file) ? moved : agreed.Version);
            ledger.Together(() =>
            {
                ledger.Agree(next, null, isSame ? isSure ? [] : [sent] : pass.SentTo(old.Path).Select(one => one with { Path = now.Path }));
                ledger.Forget(old.Path);
            });
            return true;

            // 先记下新名字上会是哪一份：对面改成了、这边没等到回音就断了，以后又接着写的，才知道从哪里合起。
            async Task<RemoteVersion> Shift()
            {
                var sent = new Ledger.Sent(now.Path, null, agreed.Hash, Now());
                var undo = Withdrawing(sent, pass);
                ledger.Intend(sent, null);
                try
                {
                    return await remote.Move(file.Path, there, file.Version, pass.Traits, cancel);
                }
                catch (Refused)
                {
                    undo();
                    throw;
                }
                catch (Trouble)
                {
                    // 也许改成了。这一趟接着照一增一删做的话，那边不收，也不能把这一笔撤掉。
                    pass.Sent[now.Path] = [.. pass.SentTo(now.Path), sent];
                    throw;
                }
            }
        }
        catch (Exception error) when (!IsTwin(old, now) && (error is Refused || error is Trouble trouble && trouble.Code != TroubleCode.BadCredentials))
        {
            return false;
        }
        catch (Folder.Changed)
        {
            return true;
        }
    }

    /// <summary>对面改了名，本地跟着改。本地没存上去的改动跟着一起走。</summary>
    /// <param name="isSame">对面也一个字没改。改过的先只换名字，内容下一趟再合。</param>
    private bool RenameHere(Item old, Item now, bool isSame, Pass pass)
    {
        if (old is not { Base: { } agreed, Local: { } local } || now.Remote is not { } file) return false;
        try
        {
            folder.Move(local, file.Path);
            folder.Tidy(Paths.Folder(local));
        }
        catch (Exception error) when (error is Trouble or Folder.Changed)
        {
            return false;
        }
        var version = !isSame ? agreed.Version : remote.IsExact ? file.Version : RemoteVersion.Unknown;
        // 本地改过的不等：断在这里，说好的还在旧名字下面，新名字上的就没有原来的可比了。
        if (old.Hash != agreed.Hash) ledger.Together(Record);
        else Note(pass, Record);
        return true;

        void Record()
        {
            ledger.Agree(new Ledger.Base(now.Path, file.Path, agreed.Hash, version), null, isSame ? [] : pass.SentTo(old.Path).Select(one => one with { Path = now.Path }));
            ledger.Forget(old.Path);
        }
    }
}
