namespace Markio.Text;

/// <summary>改名、移动以后，一篇里的链接要跟着怎么改。</summary>
/// <remarks>
/// 新写法照原来的风格：相对还是从根算起、带不带扩展名、有没有编码。照原来的风格会指错时，才加长路径，最后退到 <c>/</c> 开头的完整
/// 路径。
/// </remarks>
internal sealed class Retarget : ILinkLookup
{
    private readonly ILinkLookup files;
    private readonly string old;
    private readonly string now;

    public Retarget(Catalog files, string old, string now) => (this.files, this.old, this.now) = (files, old, now);

    public string? Rewrite(string text, string path)
    {
        var links = Analysis.Analyze(text).Links;
        var (before, after) = (new LinkFinder(files), new LinkFinder(this));
        var wanted = new Dictionary<Span, string>();
        foreach (var link in links)
        {
            if (link.IsExternal || link.TargetRange.IsEmpty || wanted.ContainsKey(link.TargetRange)) continue;
            if (before.Find(link.Target, path) is not { Only: { } goal } hits) continue;
            var job = new Job(link, hits, goal, Moved(goal), Moved(path), after);
            if (!job.Reaches(link.Target)) wanted.Add(link.TargetRange, job.Rewrite());
        }
        if (wanted.Count == 0) return null;
        if (LinkWriter.Edits(text, links, wanted) is { } edits) return edits.Count == 0 ? null : Edits.Put(edits, text);
        // 有一处写进去就不成链接了，那就从后往前一处处来，能改的都改。
        var changed = text;
        foreach (var (range, target) in wanted.OrderByDescending(it => it.Key.Start))
        {
            var one = new Dictionary<Span, string> { [range] = target };
            if (LinkWriter.Edits(changed, Analysis.Analyze(changed).Links, one) is { } some) changed = Edits.Put(some, changed);
        }
        return changed == text ? null : changed;
    }

    private string Moved(string path) => Links.Moved(path, old, now);

    // 下面三个是改名以后的文件名单，从改名之前的推出来。

    public IReadOnlyList<string> PathsAt(string key)
    {
        var found = files.PathsAt(key).Where(path => Moved(path) == path);
        // 新位置上的文件，要到老位置去查。
        var place = Links.Key(now);
        if (Fold.Same(key, place) || Words.Starts(Fold.Compose(key), Fold.Compose(place + "/")))
        {
            var from = Links.Key(old) + Fold.Compose(key)[Fold.Compose(place).Length..];
            found = found.Concat(files.PathsAt(from).Where(path => Moved(path) != path).Select(Moved));
        }
        return Links.Unique(found);
    }

    public IReadOnlyList<string> PathsNamed(string key)
    {
        // 文件自己改了名字：按老名字查到的已经不叫这个，按新名字查又查不到。
        var found = files.PathsNamed(key).Select(Moved).Where(path => Fold.Same(Links.Key(Links.Name(path)), key));
        if (Fold.Same(Links.Key(Links.Name(now)), key) && files.PathsAt(Links.Key(old)).Contains(old)) found = found.Append(now);
        return Links.Unique(found);
    }

    public IReadOnlyList<string> PathsAliased(string key) => [.. files.PathsAliased(key).Select(Moved)];

    /// <summary>一个链接怎么改。</summary>
    /// <param name="Old">改名之前是怎么找到的。</param>
    /// <param name="Path">改名之前指到这里。</param>
    /// <param name="Want">改名以后应当指向这里。</param>
    /// <param name="From">链接所在的文档改名以后的位置。</param>
    private sealed record Job(Link Link, LinkFinder.Hits Old, string Path, string Want, string From, LinkFinder Files)
    {
        private bool IsWiki => Link.Kind is LinkKind.Wiki or LinkKind.Embed;

        /// <summary>改名以后写成 <paramref name="target"/> 还能不能找到同一个文件，而且不比原来找得更勉强。</summary>
        /// <remarks>
        /// <c>[文字](图/1.png)</c> 是按相对路径找到的，文档搬走以后靠全库搜索也许还找得到，但别的软件里图已经断了，所以要改。双链本来就是
        /// 按名字找，不计较这个。
        /// </remarks>
        public bool Reaches(string target) => Files.Find(target, From) is { Only: { } only } hits && only == Want
            && hits.Spelling <= Old.Spelling && (IsWiki || hits.Route <= Old.Route);

        public string Rewrite()
        {
            foreach (var target in Places().SelectMany(WithOrWithoutExtension))
            {
                // `[x](说明:1.md)` 会被当成网址。
                if ((IsWiki || !Target.HasScheme(target)) && Reaches(target)) return target;
            }
            return "/" + Want;
        }

        /// <summary>照原来的风格可以写成什么，最像的在前面。</summary>
        private IEnumerable<string> Places()
        {
            var written = Words.Replace(Link.Target, "\\", "/");
            if (Words.Starts(written, "/")) return ["/" + Want];
            var relative = Links.Relative(Want, From);
            var isUp = Words.Starts(relative, "../");
            if (Links.IsExplicitlyRelative(written)) return [Words.Starts(written, "./") && !isUp ? "./" + relative : relative];
            var count = Words.SplitAll(written, '/').Count;
            if (Old.Route == LinkFinder.Route.Relative)
            {
                if (!IsWiki) return [relative];
                // 双链里的 `../` 别的软件不认，写成从根算起的。
                if (count > 1 && !isUp) return [relative, Want];
            }
            if (Old.Route is LinkFinder.Route.Relative or LinkFinder.Route.Root && (count > 1 || !IsWiki)) return [Want];
            var parts = Words.Split(Want, '/');
            var least = Math.Min(count, parts.Count);
            return Enumerable.Range(least, parts.Count - least + 1).Select(length => string.Join('/', parts.Skip(parts.Count - length)));
        }

        private string[] WithOrWithoutExtension(string place)
        {
            var written = Words.Split(Link.Target, '/').SelectMany(part => Words.Split(part, '\\')).LastOrDefault("");
            var hasExtension = Fold.Same(Links.Key(written), Links.Key(Links.Name(Path)));
            return Links.IsDoc(Want) && !hasExtension && Words.FindLast(place, '.') is >= 0 and var dot ? [place[..dot], place] : [place];
        }
    }
}
