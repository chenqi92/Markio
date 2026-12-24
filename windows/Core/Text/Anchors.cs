using System.Globalization;
using System.Text;

namespace Markio.Text;

/// <summary>给同一篇文档的标题依次发锚点，重复的加 <c>-1</c>、<c>-2</c>。</summary>
/// <remarks>
/// 规则和 GitHub 一致：转小写，只留字母（含汉字）、附标、数字、连接符、连字符，空格变成连字符。旧文档里写好的 <c>#锚点</c> 因此都还能跳。
/// </remarks>
internal sealed class Anchors
{
    private readonly HashSet<string> used = new(Fold.Comparer.It);

    /// <summary>同一个锚点下次从几开始试，免得一千个同名标题每次都从头数。</summary>
    private readonly Dictionary<string, int> next = new(Fold.Comparer.It);

    public string Assign(string heading)
    {
        var name = Slug(heading);
        // 只有表情或标点的标题算出来是空的，空锚点跳不过去，也从 -1 开始编。
        if (!next.TryGetValue(name, out var serial)) serial = name.Length == 0 ? 1 : 0;
        while (true)
        {
            var anchor = serial == 0 ? name : name + "-" + serial.ToString(CultureInfo.InvariantCulture);
            serial++;
            if (!used.Add(anchor)) continue;
            next[name] = serial;
            return anchor;
        }
    }

    public static string Slug(string text)
    {
        var (lowered, output) = (Fold.Lower(text), new StringBuilder(text.Length));
        for (var at = 0; at < lowered.Length;)
        {
            var code = Graphemes.Code(lowered, at);
            var width = Letter.Width(code);
            if (code is ' ' or '-') output.Append('-');
            else if (Letter.IsAlphabet(code) || Letter.IsMark(code)
                || Letter.Category(code) is UnicodeCategory.DecimalDigitNumber or UnicodeCategory.ConnectorPunctuation) output.Append(lowered, at, width);
            at += width;
        }
        return output.ToString();
    }
}

/// <summary>一篇文档的标题表。写锚点和写标题的原文都认。</summary>
internal sealed class HeadingIndex
{
    private readonly Dictionary<string, int> anchors = new(Fold.Comparer.It);

    /// <summary>同名的标题按出现顺序排。</summary>
    private readonly Dictionary<string, List<int>> texts = new(Fold.Comparer.It);

    public HeadingIndex(IReadOnlyList<Heading> headings)
    {
        for (var at = 0; at < headings.Count; at++)
        {
            anchors.TryAdd(headings[at].Anchor, at);
            var key = Links.Key(headings[at].Text.Trim());
            if (!texts.TryGetValue(key, out var same)) texts.Add(key, same = []);
            same.Add(at);
        }
    }

    /// <summary><c>第二章#小结</c> 先找到“第二章”，再从那里往后找“小结”。</summary>
    public int? Find(string wanted)
    {
        // 标题里可能本来就有井号，例如“C# 入门”，所以先当一整个找。
        if (After(0, wanted) is { } whole) return whole;
        int? at = null;
        foreach (var part in Words.Split(wanted, '#'))
        {
            if (Words.IsWhite(part)) continue;
            if (After(at + 1 ?? 0, part) is not { } next) return null;
            at = next;
        }
        return at;
    }

    /// <summary>一层层写的，每一层写的什么、是哪个标题。本来就是一整个的只有一层，找不到就是空的。</summary>
    public List<(string Part, int At)> Chain(string wanted)
    {
        if (After(0, wanted) is { } whole) return [(wanted, whole)];
        var chain = new List<(string Part, int At)>();
        foreach (var part in Words.Split(wanted, '#'))
        {
            if (Words.IsWhite(part)) continue;
            if (After(chain.Count > 0 ? chain[^1].At + 1 : 0, part) is not { } next) return [];
            chain.Add((part, next));
        }
        return chain;
    }

    /// <summary>从第 <paramref name="from"/> 个标题往后找。</summary>
    private int? After(int from, string wanted)
    {
        wanted = wanted.Trim();
        if (wanted.Length == 0) return null;
        if (Anchor(wanted) is { } known) return known;
        if (texts.TryGetValue(Links.Key(wanted), out var same))
        {
            foreach (var at in same)
            {
                if (at >= from) return at;
            }
        }
        return Anchor(Anchors.Slug(wanted));

        int? Anchor(string name) => anchors.TryGetValue(name, out var at) && at >= from ? at : null;
    }
}
