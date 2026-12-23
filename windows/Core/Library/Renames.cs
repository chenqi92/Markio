namespace Markio;

/// <summary>认出改名：少了一个、多了一个，内容一样，而且都只有一个候选。</summary>
/// <remarks>认不出也不会丢，只是当成一删一增；认出来了，别的设备同时改的字才能并到新名字上。</remarks>
internal sealed partial class Engine
{
    /// <summary>空文件都长一样，认不出谁是谁。</summary>
    private static readonly string Empty = Digest.Version([]);

    /// <summary>返回动过的，它们这一趟不再处理。</summary>
    private async Task<HashSet<string>> FollowRenames(List<Item> items, Pass pass, CancellationToken cancel)
    {
        var again = Paths.Set();
        var gone = items.FindAll(item => item is { Base: not null, Local: null, Remote: not null });
        foreach (var (old, now) in Matches(gone, items.FindAll(item => item is { Base: null, Local: not null, Remote: null }), item => item.Hash))
        {
            pass.Renamed.Add(old.Path);
            if (IsWriting && await RenameThere(old, now, pass, cancel)) again.UnionWith([old.Path, now.Path]);
        }
        var lost = items.FindAll(item => item is { Base: not null, Local: not null, Remote: null });
        var sizes = lost.Select(item => item.Base!.Version.Size).ToHashSet();
        var hashes = Paths.Table<string>();
        foreach (var item in items)
        {
            if (item is not { Base: null, Local: null, Remote: { Version.Size: > 0 } file } || !sizes.Contains(file.Version.Size)) continue;
            try
            {
                // 反正是新文件，迟早要读。读不出来的留给后面去报。
                hashes[item.Path] = Digest.Version((await remote.Read(file.Path, file.Version, cancel)).Data);
            }
            catch (Exception error) when (error is Trouble or Refused)
            {
            }
        }
        foreach (var (old, now) in Matches(lost, items.FindAll(item => hashes.ContainsKey(item.Path)), item => hashes[item.Path]))
        {
            pass.Renamed.Add(old.Path);
            if (RenameHere(old, now)) again.UnionWith([old.Path, now.Path]);
        }
        items.RemoveAll(item => again.Contains(item.Path));
        return again;
    }

    private static List<(Item, Item)> Matches(List<Item> lost, List<Item> found, Func<Item, string?> hash)
    {
        var (old, now) = (lost.ToLookup(item => item.Base!.Hash), found.ToLookup(hash));
        return [.. old.Where(same => same.Key != Empty && same.Count() == 1 && now[same.Key].Count() == 1)
            .Select(same => (Old: same.Single(), Now: now[same.Key].Single())).OrderBy(pair => pair.Old.Path, Paths.Sorting)];
    }

    /// <summary>本地改了名，对面跟着改。</summary>
    private async Task<bool> RenameThere(Item old, Item now, Pass pass, CancellationToken cancel)
    {
        if (old is not { Base: { } agreed, Remote: { } file } || now.Local is not { } local) return false;
        try
        {
            if (!agreed.Version.IsSame(file.Version) || !agreed.Version.IsSettled)
            {
                // 对面又改过：先把新内容放进改了名的这一篇，下一趟名字就对得上了。
                var (theirs, version) = await remote.Read(file.Path, file.Version, cancel);
                var hash = Digest.Version(theirs);
                // 原来那一篇上次已经删掉了，这是后来的人在同一个名字上新写的。
                if (hash != agreed.Hash && pass.Leaving.Contains(old.Path)) return false;
                if (hash == agreed.Hash || pass.SentTo(old.Path).Count > 0)
                {
                    var isSame = hash == agreed.Hash;
                    ledger.Agree(new Ledger.Base(old.Path, file.Path, agreed.Hash, isSame ? version : agreed.Version), null, pass.SentTo(old.Path));
                    return isSame && version.IsSettled;
                }
                Keep(now.Path, folder.Read(local));
                folder.Write(theirs, local, agreed.Hash);
                ledger.Agree(new Ledger.Base(old.Path, file.Path, hash, version), TextOf(theirs, old.Path));
                return true;
            }
            // 不能直接改名的，照一增一删做就好。
            if (!pass.Traits.CanMove) return false;
            var there = Paths.Composed(local);
            await remote.Move(file.Path, there, file.Version, pass.Traits, cancel);
            var isSure = pass.Traits.GuardsNewMove && pass.Traits.Protects(file.Version);
            var sent = new Ledger.Sent(now.Path, null, agreed.Hash, Now(), IsHeard: true);
            // 换名字以后的版本不好问准，下一趟读出来比过再记。
            ledger.Agree(new Ledger.Base(now.Path, there, agreed.Hash, RemoteVersion.Unknown), null, isSure ? [] : [sent]);
            ledger.Forget(old.Path);
            return true;
        }
        catch (Exception error) when (error is Refused || error is Trouble trouble && trouble.Code != TroubleCode.BadCredentials)
        {
            return false;
        }
        catch (Folder.Changed)
        {
            return true;
        }
    }

    /// <summary>对面改了名，本地跟着改。本地没存上去的改动跟着一起走。</summary>
    private bool RenameHere(Item old, Item now)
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
        ledger.Agree(new Ledger.Base(now.Path, file.Path, agreed.Hash, RemoteVersion.Unknown), null);
        ledger.Forget(old.Path);
        return true;
    }
}
