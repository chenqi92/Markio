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
    private List<Item> Pair(Dictionary<string, Ledger.Base> bases, Folder.Listing local, RemoteListing there, Pass pass, Report report)
    {
        var items = Paths.Table<Item>();
        // 从前的版本把 NAS 的回收站这些也同步过。现在两边都不列了，不能当成是被人删掉的，只把说好的忘掉。
        var hidden = bases.Keys.Where(Skipped.HidesPath).ToList();
        ledger.Forget(hidden);
        foreach (var path in hidden) bases.Remove(path);
        foreach (var (path, agreed) in bases) At(path).Base = agreed;
        var aliases = Aliases(local, bases.Keys.Concat(there.Files.Select(file => file.Path)));
        foreach (var file in local.Items.OrderBy(file => file.Path, StringComparer.Ordinal))
        {
            var item = At(aliases?.GetValueOrDefault(file.Path) ?? file.Path);
            if (item.Local is not null)
            {
                report.Troubles[item.Path] = "这台设备上有两个名字看起来一样的文件，只同步了一个";
                continue;
            }
            (item.Local, item.Hash, item.Written, item.Size) = (file.Path, pass.Hashes.GetValueOrDefault(file.Path), file.Modified, file.Size);
            // 没下载的、读不出来的，内容不知道，先不动它。
            if (item.Hash is null) item.IsUnclear = true;
        }
        // 两个名字只差拼法时，以前同步过的那个优先。
        var known = bases.Values.Select(agreed => agreed.There).ToHashSet(StringComparer.Ordinal);
        foreach (var file in there.Files.OrderBy(file => known.Contains(file.Path) ? 0 : 1))
        {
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
        pass.Strays.AddRange(items.Values.Where(IsStray).OrderBy(item => item.Path, Paths.Sorting));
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
    private Dictionary<string, string>? Aliases(Folder.Listing local, IEnumerable<string> known)
    {
        if (!folder.IsCaseBlind) return null;
        var (here, all) = (Paths.Set(local.Items.Select(item => item.Path)), Paths.Set(known));
        var aliases = Paths.Table<string>();
        var lost = all.Where(path => !here.Contains(path) && path.Contains('/')).ToLookup(Key);
        foreach (var path in here)
        {
            if (!all.Contains(path) && path.Contains('/') && lost[Key(path)].FirstOrDefault() is { } there) aliases[path] = there;
        }
        return aliases;

        static string Key(string path) => Paths.Composed(Paths.Join(Paths.Folder(path).ToUpperInvariant(), Paths.Name(path)));
    }

    /// <summary>问了还没答的，一行一个。</summary>
    private const string HeldFact = "held";

    /// <summary>一下子少了一大批，或者全没了：先不删，等人确认。</summary>
    /// <remarks>攒着推的一直问到人答了为止：仓库清空以后，中间改过一篇、别人补回来一篇，少的看着不多了，也不算答过。</remarks>
    private List<string> HoldBack(List<Item> items, Pass pass)
    {
        var (allowed, asked) = (ledger.Allowed(), batch is null ? null : ledger.Fact(HeldFact));
        var open = Paths.Set(asked?.Split('\n') ?? []);
        var known = items.FindAll(item => item.Base is not null && (item.Local is not null || item.Remote is not null));
        var held = new List<string>();
        Look(known.Where(item => item.Remote is null));
        if (IsWriting) Look(known.Where(item => item.Local is null));
        held.Sort(Paths.Order);
        var asking = held.Count == 0 ? null : string.Join('\n', held);
        if (batch is not null && asking != asked) ledger.SetFact(HeldFact, asking);
        return held;

        void Look(IEnumerable<Item> missing)
        {
            var paths = missing.Select(item => item.Path).Where(path => !allowed.Contains(path) && !pass.Renamed.Contains(path)).ToList();
            if (paths.Count == 0) return;
            held.AddRange(paths.Count == known.Count || paths.Count >= 5 && paths.Count * 10 > known.Count ? paths : paths.Where(open.Contains));
        }
    }
}
