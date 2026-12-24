using System.Text;

namespace Markio.Text;

/// <summary>链接指到哪里，改名以后怎么写。</summary>
/// <remarks>
/// 路径都是来源里的相对路径，<c>/</c> 分隔，开头没有斜杠。网址不归这里管，先用 <see cref="Link.IsExternal"/> 分开。
/// </remarks>
public static class Links
{
    /// <summary>目标对应哪几个文件：一个是唯一，几个是有歧义（近的在前），空的是找不到。</summary>
    /// <param name="target">解码后的目标，不含 <c>#</c> 后面的部分；空的就是本文。</param>
    /// <param name="from">链接所在的文档。</param>
    public static IReadOnlyList<string> Resolve(string target, string from, Catalog files)
    {
        if (new LinkFinder(files).Find(target, from) is not { } hits) return [];
        return hits.Paths.Count < 2 ? hits.Paths : [.. hits.Paths.OrderBy(path => Distance(from, path)).ThenBy(path => path, Comparer<string>.Create(Fold.Order))];
    }

    /// <summary>从一篇走到另一篇要进出几层文件夹。</summary>
    private static int Distance(string path, string other)
    {
        var (from, to) = (Words.Split(path, '/'), Words.Split(other, '/'));
        return from.Count + to.Count - 2 * Shared(from, to);
    }

    /// <summary>开头有几层是一样的。</summary>
    private static int Shared(List<string> one, List<string> other) => one.Zip(other).TakeWhile(it => Fold.Same(it.First, it.Second)).Count();

    /// <summary>光看写法就知道要去的几个位置，在前的优先。不用名单，直接去磁盘上看一眼时用。</summary>
    public static IReadOnlyList<string> Places(string target, string from)
    {
        var (folder, places) = (Folder(from), new List<string>());
        target = target.Trim();
        foreach (var written in (string[])[target, Target.Decode(target)])
        {
            var place = Words.Replace(written, "\\", "/");
            var isRooted = Words.Starts(place, "/");
            if (!isRooted && Join(folder, place) is { } near) places.Add(near);
            if ((isRooted || !IsExplicitlyRelative(place)) && Join("", place) is { } whole) places.Add(whole);
        }
        return Unique(places);
    }

    /// <summary>
    /// 一个文件或文件夹从 <paramref name="old"/> 挪到 <paramref name="now"/> 以后，原来在 <paramref name="path"/> 的这一篇要改成什么样。
    /// 不用改就是空的。
    /// </summary>
    /// <remarks>
    /// <paramref name="text"/>、<paramref name="path"/>、<paramref name="files"/> 都是挪之前的。被挪的那篇自己写的相对路径会变，别人指过来的
    /// 也会变，两种都用它。没受影响的也可以问，结果是空的。原来就找不到或有歧义的不动，猜错了比断着更糟。
    /// </remarks>
    public static string? Retarget(string text, string path, string old, string now, Catalog files) => new Retarget(files, old, now).Rewrite(text, path);

    /// <summary><paramref name="path"/> 在 <paramref name="old"/> 挪到 <paramref name="now"/> 以后去了哪里。没受影响的原样返回。</summary>
    public static string Moved(string path, string old, string now)
    {
        if (path == old) return now;
        return path.StartsWith(old + "/", StringComparison.Ordinal) ? now + path[old.Length..] : path;
    }

    /// <summary>从 <paramref name="from"/> 这一篇走到 <paramref name="goal"/> 怎么写，没有转义。</summary>
    public static string Relative(string goal, string from)
    {
        var (folder, parts) = (Words.Split(from, '/'), Words.Split(goal, '/'));
        if (folder.Count > 0) folder.RemoveAt(folder.Count - 1);
        var shared = Shared(folder, parts[..Math.Max(0, parts.Count - 1)]);
        return string.Join('/', Enumerable.Repeat("..", folder.Count - shared).Concat(parts.Skip(shared)));
    }

    /// <summary>放进 <c>[…](…)</c> 里的写法：空格、括号这些转义过，中文照写。</summary>
    public static string Destination(string goal, string from)
    {
        var place = Relative(goal, from);
        // `说明:1.md` 会被当成网址。
        return LinkWriter.Write(Target.HasScheme(place) ? "./" + place : place, LinkPlace.Bare, "", isCareful: false);
    }

    /// <summary>一张图片的引用：<c>![说明](相对路径)</c>。</summary>
    public static string Picture(string goal, string from, string label = "") => $"![{Caption(label)}]({Destination(goal, from)})";

    /// <summary>放进 <c>[…]</c> 里的写法：记号转义过，换行当空格。</summary>
    internal static string Caption(string label)
    {
        var (words, output) = (label.Trim(), new StringBuilder(label.Length));
        // 一个一个地看，不按连着的字：记号紧挨着别的字合起来的，单看还是记号。
        for (var at = 0; at < words.Length; at++)
        {
            if (words[at] == '\r' && at + 1 < words.Length && words[at + 1] == '\n') continue;
            if ("\\[]`*_$<".Contains(words[at])) output.Append('\\');
            output.Append(words[at] is '\n' or '\r' or '\v' or '\f' or '\x85' or '\u2028' or '\u2029' ? ' ' : words[at]);
        }
        return output.ToString();
    }

    /// <summary>比较名字用的键：不分大小写，也不分重音的合写与拆写。</summary>
    public static string Key(string name) => Fold.Lower(Fold.Compose(name));

    /// <summary>
    /// <c>#</c> 后面的部分指哪个标题，返回下标。锚点和标题的原文都认，<c>二章#小结</c> 是“二章”后面的“小结”。
    /// </summary>
    public static int? Heading(string anchor, IReadOnlyList<Heading> headings) => new HeadingIndex(headings).Find(anchor);

    /// <summary><c>aliases</c> 或 <c>alias</c> 里写的别名，可以是列表，也可以是逗号隔开的一行。</summary>
    public static IReadOnlyList<string> Aliases(this FrontMatter front)
    {
        var names = new List<string>();
        foreach (var field in front.Fields)
        {
            if (Fold.Lower(field.Key) is not ("aliases" or "alias")) continue;
            if (field.Value is FrontValue.List list) names.AddRange(list.Items);
            else if (field.Value is FrontValue.Text line) names.AddRange(Words.Split(line.Value, ',').SelectMany(part => Words.Split(part, '，')));
        }
        return [.. names.Select(name => name.Trim()).Where(name => name.Length > 0)];
    }

    internal static bool IsExplicitlyRelative(string place) => Words.Starts(place, "./") || Words.Starts(place, "../");

    internal static string Name(string path) => Words.Split(path, '/') is [.., var last] ? last : path;

    internal static string Folder(string path) => Words.Split(path, '/') is [.. var folder, _] ? string.Join('/', folder) : "";

    internal static bool IsDoc(string path) => Words.FindLast(path, '.') is >= 0 and var dot && LinkFinder.Extensions.Contains(Fold.Lower(path[(dot + 1)..]));

    /// <summary>一字不差的才算重复。</summary>
    internal static List<string> Unique(IEnumerable<string> paths) => [.. paths.Distinct(StringComparer.Ordinal)];

    /// <summary>去掉 <c>.</c> 和 <c>..</c>。越过了根、指的是文件夹、什么都不剩，都是空的。</summary>
    internal static string? Join(string folder, string place)
    {
        var steps = Words.SplitAll(place, '/');
        if (steps[^1] is "" or "." or "..") return null;
        var parts = Words.Split(folder, '/');
        foreach (var step in steps)
        {
            if (step is "" or ".") continue;
            if (step != "..") parts.Add(step);
            else if (parts.Count == 0) return null;
            else parts.RemoveAt(parts.Count - 1);
        }
        return string.Join('/', parts);
    }
}
