using Markio.Text;

namespace Markio;

/// <summary>把一个标签改成另一个名字。规则和用例在 <c>dialect/retag.json</c>，几端一样。</summary>
internal sealed class Retag
{
    private readonly string[] old;
    private readonly string now;

    /// <exception cref="Trouble">这个名字不能当标签。</exception>
    public Retag(string old, string now)
    {
        (this.old, this.now) = (Parts(Clean(old)), Clean(now));
        if (this.now.Length == 0) throw new Trouble(TroubleCode.InvalidName, "要有个名字");
        // 写在正文里还得认得出是这一个标签。
        if (this.old.Length == 0 || Analysis.Analyze($"#{this.now}").Tags is not [var tag] || tag.Name != this.now)
        {
            throw new Trouble(TroubleCode.InvalidName, $"“{this.now}”不能当标签：空格、标点和全是数字的都不行");
        }
    }

    private static string Clean(string name) => name.Trim('#', '/', ' ', '\n', '\t');

    private static string[] Parts(string name) => name.Split('/', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>一篇里要改的几处，从前往后排。位置由分析器给。</summary>
    public List<TextEdit> Edits(string text)
    {
        var tags = Analysis.Analyze(text).Tags;
        var hits = tags.Select(tag => Hit(tag, text)).ToList();
        var edits = hits.OfType<Span>().Where(range => text[range.Start..range.End] != now).Select(range => new TextEdit(range, now)).ToList();
        if (edits.Count == 0) return edits;
        var want = tags.Zip(hits, (tag, hit) => hit is null ? Parts(tag.Name) : [.. Parts(now), .. Parts(tag.Name).Skip(old.Length)]);
        var after = Analysis.Analyze(Text.Edits.Apply(edits, text)).Tags.Select(tag => Parts(tag.Name));
        if (!want.Select(parts => string.Join('/', parts)).SequenceEqual(after.Select(parts => string.Join('/', parts)))) throw new Trouble(TroubleCode.Other, "改了以后认不出来，没有动");
        return edits;
    }

    /// <summary>前几层是不是它。是的话，这几层在原文的哪里，井号不算。</summary>
    private Span? Hit(Tag tag, string text)
    {
        var parts = Parts(tag.Name);
        if (parts.Length < old.Length || !old.Zip(parts).All(it => SearchIndex.TagKey(it.First) == SearchIndex.TagKey(it.Second))) return null;
        var from = tag.Range.Start;
        while (from < tag.Range.End && text[from] is '#' or '/' or ' ' or '\t') from++;
        if (from == tag.Range.End) return null;
        var (at, left) = (from, old.Length);
        for (; at < tag.Range.End; at++)
        {
            if (text[at] == '/' && at > from && text[at - 1] != '/') left--;
            if (left == 0) break;
        }
        while (at > from && text[at - 1] is '/' or ' ' or '\t') at--;
        return new Span(from, at);
    }
}
