using static Markio.Text.Ascii;

namespace Markio.Text;

/// <summary>一篇里有个标题换了说法，指着它的链接怎么跟着写。</summary>
/// <remarks>
/// 原来写标题原文的还写原文，写锚点的还写锚点。同名的几个标题会重新编号，指着没改的那几个的也跟着对。原来就断着、有歧义的不动，猜错了
/// 比断着更糟。
/// </remarks>
public sealed class Reheading
{
    /// <summary>一篇里改哪几处。</summary>
    /// <param name="Edits">从后往前排。</param>
    /// <param name="Left">该改却写不进去的，位置是整个链接。</param>
    public sealed record Change(IReadOnlyList<TextEdit> Edits, IReadOnlyList<Span> Left);

    private readonly string path;
    private readonly IReadOnlyList<Heading> before;
    private readonly IReadOnlyList<Heading> after;
    private readonly HeadingIndex old;
    private readonly HeadingIndex now;
    private readonly LinkFinder files;

    private Reheading(string path, IReadOnlyList<Heading> before, IReadOnlyList<Heading> after, Catalog files) =>
        (this.path, this.before, this.after, old, now, this.files) = (path, before, after, new HeadingIndex(before), new HeadingIndex(after), new LinkFinder(files));

    /// <summary>前后要一个对一个、只换了一个，多了少了就认不出谁是谁，返回空的。</summary>
    /// <param name="path">标题在哪一篇。</param>
    public static Reheading? Of(string path, IReadOnlyList<Heading> before, IReadOnlyList<Heading> after, Catalog files) =>
        before.Count == after.Count && before.Zip(after).Count(it => it.First.Text != it.Second.Text) == 1 ? new Reheading(path, before, after, files) : null;

    /// <param name="text"><paramref name="place"/> 这一篇的全文。标题在这一篇里的话，要是已经改过的样子。</param>
    public Change In(string text, string place)
    {
        var links = Analysis.Analyze(text).Links;
        var (wanted, left) = (new Dictionary<Span, (string Name, Span Holder)>(), new List<Span>());
        foreach (var link in links)
        {
            if (link.IsExternal || link.Anchor is not { } anchor || old.Find(anchor) is not { } at || now.Find(anchor) == at || !Points(link, place)) continue;
            if (AnchorOf(link, text) is not { } range)
            {
                left.Add(link.Range);
                continue;
            }
            // 几个引用式链接共用一处定义，只改一次。
            if (wanted.ContainsKey(range)) continue;
            if (Renamed(anchor, at, link, text, range) is { } name) wanted.Add(range, (name, link.Range));
            else left.Add(link.Range);
        }
        var edits = wanted.Select(it => new TextEdit(it.Key, it.Value.Name)).OrderByDescending(edit => edit.Range.Start).ToList();
        if (edits.Count > 0 && !ReadsBack(Edits.Put(edits, text), links))
        {
            // 有一处写进去就不成链接了，那就一处处来，能改的都改。
            edits.RemoveAll(edit =>
            {
                if (ReadsBack(Edits.Put([edit], text), links)) return false;
                left.Add(wanted[edit.Range].Holder);
                return true;
            });
        }
        return new Change(edits, [.. left.OrderBy(range => range.Start)]);
    }

    private bool Points(Link link, string place) => link.Target.Length == 0 ? place == path : files.Find(link.Target, place)?.Only == path;

    /// <summary>井号后面到哪里为止，两头的空格不算。写成 <c>&amp;#35;</c> 这样的不认。</summary>
    private static Span? AnchorOf(Link link, string text)
    {
        var hash = link.TargetRange.End;
        // 双链里井号前面可以空着。
        while (hash < text.Length && IsSpace(text[hash])) hash++;
        if (hash >= text.Length || text[hash] != '#') return null;
        var (from, to) = (hash + 1, LinkWriter.AnchorEnd(text, hash, LinkWriter.PlaceOf(link, text)));
        while (from < to && IsSpace(text[from])) from++;
        while (to > from && IsSpace(text[to - 1])) to--;
        return from < to ? new Span(from, to) : null;
    }

    /// <summary>新的锚点怎么写。写不了就是空的。</summary>
    private string? Renamed(string anchor, int at, Link link, string text, Span range)
    {
        var place = LinkWriter.PlaceOf(link, text);
        foreach (var name in Names(anchor, at, place == LinkPlace.Wiki))
        {
            if (now.Find(name) != at) continue;
            if (place != LinkPlace.Wiki) return LinkWriter.Write(name, place, text[range.Start..range.End], isCareful: false);
            // 双链里这几个字没法直接写。
            if (!name.Any(letter => letter is '|' or '[' or ']' || YamlScalar.IsControl(letter))) return name;
        }
        return null;
    }

    /// <summary>可以写成什么，最像原来的在前面。</summary>
    private IEnumerable<string> Names(string anchor, int at, bool isWiki)
    {
        var (was, will, wanted) = (before[at], after[at], anchor.Trim());
        var chain = old.Chain(wanted);
        // `二章#小结` 这样一层层写的，只换变了的那一层。
        if (chain.Count > 1) yield return string.Join('#', chain.Select(it => Fold.Same(before[it.At].Text, after[it.At].Text) ? it.Part : after[it.At].Text.Trim()));
        var (isText, isAnchor) = (Fold.Same(Links.Key(wanted), Links.Key(was.Text.Trim())), wanted == was.Anchor);
        string[] both = [will.Text.Trim(), will.Anchor];
        // 原文和锚点一样时，双链里算原文，普通链接里算锚点。
        foreach (var name in (isText && isAnchor ? isWiki : isText) ? both : both.Reverse()) yield return name;
    }

    /// <summary>改完重新解析一遍：链接一个不多一个不少，该指哪个标题的指到了，别的没变。</summary>
    private bool ReadsBack(string text, Values<Link> links)
    {
        var found = Analysis.Analyze(text).Links;
        if (found.Count != links.Count) return false;
        for (var at = 0; at < links.Count; at++)
        {
            var (was, one) = (links[at], found[at]);
            if (one.Kind != was.Kind || !Fold.Same(one.Target, was.Target) || was.Label is not null && !Fold.Same(one.Label, was.Label)) return false;
            if (Fold.Same(one.Anchor, was.Anchor)) continue;
            if (was.Anchor is null || one.Anchor is null || old.Find(was.Anchor) is not { } goal || now.Find(one.Anchor) != goal) return false;
        }
        return true;
    }
}
