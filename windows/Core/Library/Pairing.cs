namespace Markio;

/// <summary>把同一篇在各处的样子放到一起。</summary>
internal sealed partial class Engine
{
    private sealed class Item(string path)
    {
        public string Path => path;
        public Ledger.Base? Base { get; set; }

        /// <summary>本地的名字。只有重音字母的拼法，或者文件夹的大小写，可能和 <see cref="Path"/> 不同。</summary>
        public string? Local { get; set; }
        public string? Hash { get; set; }
        public RemoteFile? Remote { get; set; }

        /// <summary>本地有多少字节。</summary>
        public long Size { get; set; }

        /// <summary>本地什么时候写的。</summary>
        public DateTimeOffset? Written { get; set; }

        /// <summary>有一边没看清楚，这一趟不管它。</summary>
        public bool IsUnclear { get; set; }

        /// <summary>云盘里还没下载到这台电脑上的，一读就会去取，别碰。</summary>
        public bool IsAway { get; set; }

        /// <summary>不归这台设备管的，只拿来认挪没挪过去。</summary>
        public bool IsOutside { get; init; }

        /// <summary>本地的大小和时间。</summary>
        public string Stamp { get; init; } = "";

        /// <summary>是不是还是上次看到的那一份。不管的不去读，看大小和时间。</summary>
        public string Print => IsOutside ? $"={Stamp}" : Hash ?? "";

        public bool IsRemoval => Base is not null && (Local is null || Remote is null);

        /// <summary>只是把对面的取进来，本地没有要传的。</summary>
        private bool IsTaking => Remote is not null && (Local is null || Base is not null && Hash == Base.Hash);

        public Stage Stage => IsRemoval ? Stage.Removing : Paths.IsDoc(path) ? Stage.Docs : IsTaking ? Stage.Taking : Stage.Sending;

        /// <summary>两边哪一份更新，按那一份的时间。</summary>
        public DateTimeOffset Touched => Written is { } here && (Remote?.Version.Modified is not { } there || here > there) ? here : Remote?.Version.Modified ?? DateTimeOffset.MinValue;
    }

    /// <summary>
    /// 附件先传出去，再传引用它们的文档，别处看到时图已经在了。取进来的反过来：先看得到字，大文件慢慢来。最后才删。
    /// </summary>
    private enum Stage { Sending, Docs, Taking, Removing }

    /// <summary>把说好的、本地、对面三份名单里同一篇放到一起。有一边没看清楚的不管。</summary>
    private List<Item> Pair(Dictionary<string, Ledger.Base> bases, Folder.Listing local, RemoteListing there, Dictionary<string, string>? aliases, Pass pass, Report report)
    {
        var items = Paths.Table<Item>();
        // 从前的版本把 NAS 的回收站这些也同步过，现在两边都不列了；不归这台设备管了的也一样。不能当成是被人删掉的，只把说好的忘掉。
        var released = bases.Keys.Concat(pass.Sent.Keys).Where(path => Skipped.HidesPath(path) || !pass.Holds(path)).ToHashSet(Paths.It);
        if (released.Count > 0) ledger.Forget(released);
        foreach (var path in released)
        {
            bases.Remove(path);
            pass.Sent.Remove(path);
            pass.Released.Add(path);
        }
        foreach (var (path, agreed) in bases) At(path).Base = agreed;
        foreach (var file in local.Items.OrderBy(file => file.Path, StringComparer.Ordinal))
        {
            var place = aliases?.GetValueOrDefault(file.Path) ?? file.Path;
            if (!pass.Holds(place))
            {
                pass.Outside.Add(new Item(place) { Local = file.Path, Written = file.Modified, Size = file.Size, IsAway = file.IsAway, IsOutside = true, Stamp = file.Stamp });
                continue;
            }
            var item = At(place);
            if (item.Local is not null)
            {
                report.Troubles[item.Path] = "这台设备上有两个名字看起来一样的文件，只同步了一个";
                continue;
            }
            (item.Local, item.Hash, item.Written, item.Size, item.IsAway) = (file.Path, pass.Hashes.GetValueOrDefault(file.Path), file.Modified, file.Size, file.IsAway);
            // 没下载的、读不出来的，内容不知道，先不动它。
            if (item.Hash is null) item.IsUnclear = true;
        }
        // 两个名字只差拼法时，以前同步过的那个优先。
        var known = bases.Values.Select(agreed => agreed.There).ToHashSet(StringComparer.Ordinal);
        foreach (var file in there.Files.OrderBy(file => known.Contains(file.Path) ? 0 : 1))
        {
            if (!pass.Holds(file.Path))
            {
                pass.Beyond.Add(new Item(file.Path) { Remote = file, IsOutside = true });
                continue;
            }
            var item = At(file.Path);
            if (item.Remote is null) item.Remote = file;
            else report.Troubles[file.Path] = "对面有两个名字看起来一样的文件，只同步了一个";
        }
        foreach (var item in items.Values)
        {
            if (item.Local is null && local.Hides(item.Path)) item.IsUnclear = true;
            if (item.Remote is null && there.Why(item.Path) is { } why)
            {
                item.IsUnclear = true;
                if (item.Local is not null && item.Hash != item.Base?.Hash) report.Troubles[item.Path] = why;
            }
            // 是我删掉的，不是别人：本地又有了就是新的，不能跟着再删一遍、改一遍。
            if (pass.Leaving.Contains(item.Path) && (item.Local is not null || item.Remote is null)) item.Base = null;
        }
        foreach (var path in pass.Sent.Keys)
        {
            // 两边都没有，也没说好过：那一次没写成，或者写完又删了。
            if (!items.ContainsKey(path) && there.Why(path) is null && !local.Hides(path)) ledger.Forget(path);
        }
        SettleLaters(items, there, pass, report);
        // 攒着的那一种，去了收不了的地方另有办法认。
        pass.Unread.AddRange(items.Values.Where(item => item is { Base: null, Remote: null, Local: not null } && (item.Hash is null || batch is null && item.IsUnclear)));
        pass.Unsure.UnionWith(items.Values.Where(item => item is { Base: not null, IsUnclear: true }).Select(item => item.Path));
        pass.Strays.AddRange(items.Values.Where(IsStray).Concat(pass.Outside).OrderBy(item => item.Path, Paths.Sorting));
        return [.. items.Values.Where(item => !item.IsUnclear).OrderBy(item => item.Path, Paths.Sorting)];

        Item At(string path)
        {
            if (!items.TryGetValue(path, out var item)) items.Add(path, item = new Item(path));
            return item;
        }
    }

    /// <summary>
    /// 磁盘不分大小写时，对面的 <c>笔记/Tea/a.md</c> 和 <c>笔记/tea/b.md</c> 会落进同一个文件夹，列出来的和对面写的就差着大小写。
    /// 按对面的认，不然两台电脑会轮流把对方的文件夹改名，没完没了。文件自己的名字改了大小写，还算改名。
    /// </summary>
    /// <remarks>对面也不分大小写的，这边的名字全照它的写：<c>Notes/新.md</c> 传上去会落进它的 <c>notes</c> 里；各写了一篇只差大小写的，就是同一篇。</remarks>
    private Dictionary<string, string>? Aliases(Folder.Listing local, Dictionary<string, Ledger.Base> bases, RemoteListing there)
    {
        if (!folder.IsCaseBlind && !remote.IsCaseBlind) return null;
        var (here, all) = (Paths.Set(local.Items.Select(item => item.Path)), Paths.Set(bases.Keys.Concat(there.Files.Select(file => file.Path))));
        var aliases = Paths.Table<string>();
        var lost = all.Where(path => !here.Contains(path) && path.Contains('/')).ToLookup(Key);
        var strangers = there.Files.Select(file => file.Path).Where(path => remote.IsCaseBlind && !here.Contains(path) && !bases.ContainsKey(path)).ToLookup(Blind);
        foreach (var path in here.Where(path => !all.Contains(path)))
        {
            var known = (path.Contains('/') ? lost[Key(path)].FirstOrDefault() : null) ?? strangers[Blind(path)].FirstOrDefault() ?? remote.Spell(path);
            if (!Paths.Same(known, path)) aliases[path] = known;
        }
        return aliases;

        static string Key(string path) => Paths.Composed(Paths.Join(Paths.Folder(path).ToUpperInvariant(), Paths.Name(path)));
    }

    /// <summary>不看大小写的时候是哪一个。</summary>
    private static string Blind(string path) => Paths.Composed(path).ToUpperInvariant();

    /// <summary>对面改了大小写：说好的那些还是原来的，跟着它写，不能当成少了一篇、多了一篇。</summary>
    private Dictionary<string, Ledger.Base> Respelled(Dictionary<string, Ledger.Base> bases, Folder.Listing local, RemoteListing there)
    {
        if (!remote.IsCaseBlind) return bases;
        var changed = bases.Values.Select(old => (Old: old, Now: remote.Spell(old.Path))).Where(one => !Paths.Same(one.Now, one.Old.Path) && !bases.ContainsKey(one.Now)).ToList();
        if (changed.Count > 0)
        {
            ledger.Respell(changed.Select(one => (one.Old.Path, one.Now, remote.Spell(one.Old.There))));
            bases = ledger.Bases();
        }
        // 文件自己的名字两边都已经是新的，只有账本还没跟上：上次改名没等到回音，或者别的设备接着改完了。
        var far = Paths.Set(there.Files.Select(file => file.Path));
        var late = bases.Values.Where(old => !far.Contains(old.Path)).ToList();
        if (late.Count == 0) return bases;
        var here = Paths.Set(local.Items.Select(item => remote.Spell(item.Path)));
        var both = far.Where(path => here.Contains(path) && !bases.ContainsKey(path)).ToLookup(Blind);
        var found = late.Where(old => !here.Contains(old.Path)).Select(old => (Old: old.Path, Now: both[Blind(old.Path)].FirstOrDefault())).Where(one => one.Now is not null).ToList();
        if (found.Count == 0) return bases;
        ledger.Respell(found.Select(one => (one.Old, one.Now!, one.Now!)));
        return ledger.Bases();
    }

    /// <summary>问了还没答的，一行一个。</summary>
    private const string HeldFact = "held";

    /// <summary>一下子少了一大批，或者全没了：先不删，等人确认。</summary>
    /// <remarks>一直问到人答了为止：全没了以后，中间改过一篇、别人补回来一篇，少的看着不多了，也不算答过。</remarks>
    private List<string> HoldBack(List<Item> items, Pass pass)
    {
        var (allowed, asked) = (ledger.Allowed(), ledger.Fact(HeldFact));
        // 问着的时候对面给文件夹改了大小写，问的还是那几篇。
        string Mark(string path) => remote.IsCaseBlind ? Blind(path) : path;
        var open = Paths.Set((asked?.Split('\n') ?? []).Select(Mark));
        var known = items.FindAll(item => item.Base is not null && (item.Local is not null || item.Remote is not null));
        var held = new List<string>();
        if (IsTaking) Look(known.Where(item => item.Remote is null));
        if (IsWriting) Look(known.Where(item => item.Local is null));
        // 这一趟没看清楚的，不算答过。
        held.AddRange(pass.Unsure.Where(path => open.Contains(Mark(path)) && !allowed.Contains(path)));
        held.Sort(Paths.Order);
        var asking = held.Count == 0 ? null : string.Join('\n', held);
        if (asking != asked) ledger.SetFact(HeldFact, asking);
        return held;

        void Look(IEnumerable<Item> missing)
        {
            var paths = missing.Select(item => item.Path).Where(path => !allowed.Contains(path) && !pass.Renamed.Contains(path)).ToList();
            if (paths.Count == 0) return;
            // 剩下的都没了，可是别的认出来是改了名：文件夹还是好好的，不是全没了。
            held.AddRange(paths.Count == known.Count && pass.Renamed.Count == 0 || paths.Count >= 5 && paths.Count * 10 > known.Count ? paths : paths.Where(path => open.Contains(Mark(path))));
        }
    }
}
