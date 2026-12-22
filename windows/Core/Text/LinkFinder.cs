namespace Markio.Text;

/// <summary>目标按下面的顺序找，前一步找到了就不看后面的。</summary>
/// <remarks>
/// <list type="number">
/// <item>空的就是本文，例如 <c>[[#标题]]</c>。</item>
/// <item>以 <c>/</c> 开头的，只从根算起。</item>
/// <item>以 <c>./</c> 或 <c>../</c> 开头的，只按相对路径算，越过根就是找不到。</item>
/// <item>其余的，包括只写一个名字的：先当相对路径，再当从根算起的路径，再到全库里找结尾和它一样的路径，最后找别名。</item>
/// </list>
/// 每一步都先按写明的名字找，再试着补 Markdown 的扩展名。名字先要求一字不差，再放宽到重音的合写与拆写，最后才不分大小写。
/// </remarks>
internal sealed class LinkFinder(ILinkLookup files)
{
    /// <summary>是在哪一步找到的。排在前面的更可靠，别的软件也更可能认得。</summary>
    public enum Route { Relative, Root, Tail, Alias }

    /// <summary>名字差多少。</summary>
    public enum Spelling { Exact, Accents, LetterCase }

    /// <summary>一步里找到的，至少有一个。</summary>
    public sealed record Hits(IReadOnlyList<string> Paths, Route Route, Spelling Spelling)
    {
        public string? Only => Paths.Count == 1 ? Paths[0] : null;
    }

    public static readonly string[] Extensions = ["md", "markdown", "mdown", "mkd"];

    public Hits? Find(string target, string path)
    {
        target = target.Trim();
        if (target.Length == 0) return new Hits([path], Route.Relative, Spelling.Exact);
        if (FindAsWritten(target, path) is { } hits) return hits;
        // 双链不解码，但名字里有 `#`、`|` 时只能这样写。真有文件叫 `100%25` 的，上面已经找到。
        var decoded = Target.Decode(target);
        return Fold.Same(decoded, target) ? null : FindAsWritten(decoded, path);
    }

    private Hits? FindAsWritten(string target, string path)
    {
        // 来源里的路径不会有反斜杠，写成这样的都是 Windows 上的习惯。
        var place = Words.Replace(target, "\\", "/");
        if (Words.Starts(place, "/")) return FindAt(place[1..], "", Route.Root);
        var folder = Links.Folder(path);
        if (Links.IsExplicitlyRelative(place)) return FindAt(place, folder, Route.Relative);
        if ((FindAt(place, folder, Route.Relative) ?? FindAt(place, "", Route.Root) ?? FindTail(place)) is { } hits) return hits;
        var paths = files.PathsAliased(Links.Key(target)).Distinct(StringComparer.Ordinal).Order(Comparer<string>.Create(Fold.Order)).ToList();
        return paths.Count == 0 ? null : new Hits(paths, Route.Alias, Spelling.Exact);
    }

    private Hits? FindAt(string place, string folder, Route route)
    {
        if (Links.Join(folder, place) is not { } path) return null;
        foreach (var written in WithExtensions(path))
        {
            if (Closest(files.PathsAt(Links.Key(written)), written, route) is { } hits) return hits;
        }
        return null;
    }

    private Hits? FindTail(string place)
    {
        if (Words.Split(place, '/').Contains("..") || Links.Join("", place) is not { } tail) return null;
        foreach (var written in WithExtensions(tail))
        {
            if (Closest(files.PathsNamed(Links.Key(Links.Name(written))), written, Route.Tail) is { } hits) return hits;
        }
        return null;
    }

    /// <summary>从名字相同的文件里挑写法最接近的一档。<paramref name="written"/> 可以只是路径的结尾。</summary>
    private static Hits? Closest(IReadOnlyList<string> found, string written, Route route)
    {
        if (found.Count == 0) return null;
        var (count, key) = (Words.Split(written, '/').Count, Links.Key(written));
        var tails = new List<(string Path, string Tail)>();
        foreach (var path in found)
        {
            var parts = Words.Split(path, '/');
            if (parts.Count >= count) tails.Add((path, string.Join('/', parts.Skip(parts.Count - count))));
        }
        return Pick(Spelling.Exact, tail => tail == written)
            ?? Pick(Spelling.Accents, tail => Fold.Same(tail, written))
            ?? Pick(Spelling.LetterCase, tail => Fold.Same(Links.Key(tail), key));

        Hits? Pick(Spelling spelling, Predicate<string> isClose)
        {
            var paths = tails.Where(it => isClose(it.Tail)).Select(it => it.Path).ToList();
            return paths.Count == 0 ? null : new Hits(paths, route, spelling);
        }
    }

    private static IEnumerable<string> WithExtensions(string path) =>
        Links.IsDoc(path) ? [path] : Extensions.Select(extension => $"{path}.{extension}").Prepend(path);
}
