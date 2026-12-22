namespace Markio.Text;

/// <summary>文档开头的 YAML 属性。</summary>
/// <remarks>
/// 只解释常用的写法：文字、数字、布尔、列表、多行文字。嵌套的、带锚点的一律原样留成 <see cref="FrontValue.Raw"/>，不丢也不改。
/// 每个值都记着自己在原文里的位置，编辑时只换那一段。
/// </remarks>
/// <param name="Range">含上下两条 <c>---</c>，不含最后的换行。</param>
/// <param name="Close">结束那条 <c>---</c> 的行首，新字段加在这里。</param>
/// <param name="Body">正文从哪里开始。</param>
/// <param name="HasOtherLines">字段以外还有注释或看不懂的行。</param>
internal sealed record Front(Span Range, int Close, int Body, List<Front.Entry> Entries, bool HasOtherLines)
{
    /// <param name="Range">从键名到值的末尾。</param>
    /// <param name="AfterColon">冒号后面那个位置。</param>
    /// <param name="Place">只有值。空着的时候是冒号后面那个位置。</param>
    /// <param name="Items">列表的每一项。</param>
    /// <param name="Lines">占的整行，含最后的换行。</param>
    public sealed record Entry(string Key, FrontValue Value, Shape Shape, Span Range, int AfterColon, Span Place, List<Item> Items, Span Lines);

    /// <summary>值是怎么写的，改的时候照着写。</summary>
    /// <param name="Indent">每项一行的列表，<c>- </c> 前面空几格。</param>
    public readonly record struct Shape(ShapeKind Kind, YamlQuote Quote = YamlQuote.None, int Indent = 0);

    public enum ShapeKind : byte
    {
        Empty,
        Scalar,
        /// <summary><c>[a, b]</c></summary>
        FlowList,
        /// <summary>每项一行。</summary>
        BlockList,
        /// <summary>跨行的文字、嵌套和其他写法。</summary>
        Other,
    }

    /// <param name="Range">含引号。</param>
    /// <param name="Inner">不含引号。</param>
    public sealed record Item(string Text, Span Range, Span Inner, YamlQuote Quote = YamlQuote.None);

    public FrontMatter Matter => new(Range, [.. Entries.Select(it => new FrontField(it.Key, it.Value, it.Range))]);

    /// <summary>重复的键以第一个为准。</summary>
    public Entry? Find(string key) => Entries.Find(it => Fold.Same(it.Key, key));

    /// <summary>没有属性、没写完、或者两条 <c>---</c> 之间不像属性时是空的，整篇都是正文。</summary>
    public static Front? Read(Units text)
    {
        var start = text[0] == '\uFEFF' ? 1 : 0;
        if (text[start] != '-') return null;
        var line = new LineCursor(text) { Next = start };
        line.Read();
        if (!IsFence(line, text)) return null;
        var open = line.Start;
        var inner = new List<Span>();
        while (true)
        {
            if (line.Next >= text.Count) return null;
            line.Read();
            if (IsFence(line, text)) break;
            inner.Add(new Span(line.Start, line.End));
        }
        // 开头是分隔线的正文里，两条线之间是普通文字。
        foreach (var (from, to) in inner)
        {
            if (text.IsWhite(from, to) || text[from] == '#') continue;
            if (FrontReader.Key(text, from, to) is null) return null;
            break;
        }
        // 混着账号块的也是正文，当属性读会把密码带进搜索。
        if (inner.Exists(it => Credential.Opener(text, it.Start, it.End) is not null)) return null;
        var (entries, hasOthers) = FrontReader.Entries(text, inner, line.Start);
        return new Front(new Span(open, line.End), line.Start, line.Next, entries, hasOthers);
    }

    private static bool IsFence(in LineCursor line, Units text) => text.Run('-', line.Start) == 3 && line.IsBlankFrom(line.Start + 3);

    /// <summary>标签写在 <c>tags</c> 或 <c>tag</c> 里，可以是列表，也可以是逗号、空格隔开的一行。</summary>
    public IEnumerable<Item> Tags(Units text)
    {
        foreach (var entry in Entries)
        {
            if (Fold.Lower(entry.Key) is not ("tags" or "tag")) continue;
            if (entry.Value is FrontValue.List)
            {
                foreach (var item in entry.Items) yield return item;
            }
            else if (entry.Shape.Kind == ShapeKind.Scalar)
            {
                var side = entry.Shape.Quote == YamlQuote.None ? 0 : 1;
                var (start, end) = (entry.Place.Start + side, entry.Place.End - side);
                for (var at = start; at <= end; at++)
                {
                    if (at < end && !Letter.IsWhite(text[at]) && text[at] is not (',' or '，' or '、')) continue;
                    if (start < at) yield return new Item(text.Text(start, at), new Span(start, at), new Span(start, at));
                    start = at + 1;
                }
            }
        }
    }
}
