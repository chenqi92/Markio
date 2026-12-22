using static Markio.Text.Ascii;

namespace Markio.Text;

/// <summary>属性里每个字段怎么读。</summary>
/// <param name="more">键后面属于它的几行。</param>
internal sealed class FrontReader(Units text, List<Span> more)
{
    private sealed record Value(FrontValue Content, Front.Shape Shape, Span Range, List<Front.Item> Items)
    {
        public Value(FrontValue content, Front.ShapeKind kind, Span range) : this(content, new Front.Shape(kind), range, []) { }
    }

    /// <summary><c>key:</c> 后面跟空白或行尾才算；<c>https://…</c> 不算。返回键名，和冒号后面的位置。</summary>
    public static (string Name, int After)? Key(Units text, int start, int end)
    {
        if (start >= end || text[start] is ' ' or '\t' or '#' or '[' or '{' || IsItem(text, start, end)) return null;
        if (YamlScalar.Unquote(text, start, end) is { } quoted)
        {
            var sign = text.TrimWhite(quoted.End, end).Start;
            return sign < end && text[sign] == ':' && Ends(sign) ? (quoted.Text, sign + 1) : null;
        }
        var colon = text.Find(':', start, end);
        while (colon >= 0 && !Ends(colon)) colon = text.Find(':', colon + 1, end);
        if (colon < 0) return null;
        var name = text.TrimWhite(start, colon);
        return name.IsEmpty ? null : (text.Text(start, name.End), colon + 1);

        bool Ends(int colon) => colon + 1 >= end || IsBlank(text[colon + 1]);
    }

    private static bool IsItem(Units text, int start, int end) => text[start] == '-' && (start + 1 == end || text[start + 1] == ' ');

    /// <summary>返回字段，以及有没有字段以外的内容。<paramref name="end"/> 是结束那条 <c>---</c> 的行首。</summary>
    public static (List<Front.Entry> Entries, bool HasOthers) Entries(Units text, List<Span> lines, int end)
    {
        var (entries, hasOthers) = (new List<Front.Entry>(), false);
        for (var at = 0; at < lines.Count;)
        {
            var line = lines[at];
            if (Key(text, line.Start, line.End) is not { } key)
            {
                hasOthers = hasOthers || !text.IsWhite(line.Start, line.End);
                at++;
                continue;
            }
            // 缩进的行，以及和键对齐的 `- ` 列表，都属于这个字段。
            var isOpen = IsEmpty(text, key.After, line.End);
            var next = at + 1;
            for (var index = at + 1; index < lines.Count; index++)
            {
                var (from, to) = lines[index];
                if (text.IsWhite(from, to) || text[from] == '#') continue;
                if (!IsBlank(text[from]) && !(isOpen && IsItem(text, from, to))) break;
                next = index + 1;
            }
            var value = new FrontReader(text, lines[(at + 1)..next]).Read(key.After, line.End);
            // 空值的位置放在冒号后面，补值时好加空格。
            var place = value.Shape.Kind == Front.ShapeKind.Empty ? Span.At(key.After) : value.Range;
            entries.Add(new Front.Entry(key.Name, value.Content, value.Shape, new Span(line.Start, place.End), key.After, place, value.Items,
                new Span(line.Start, next < lines.Count ? lines[next].Start : end)));
            at = next;
        }
        return (entries, hasOthers);
    }

    private static bool IsEmpty(Units text, int from, int end)
    {
        from = text.TrimWhite(from, end).Start;
        return from == end || text[from] == '#';
    }

    private Value Read(int after, int end)
    {
        var start = text.TrimWhite(after, end).Start;
        if (Inline(start, end) is { } value) return value;
        // 看不懂的原样留着。
        var from = IsEmpty(text, after, end) ? MoreStart ?? start : start;
        var range = new Span(from, Math.Max(from, more.Count > 0 ? MoreEnd : end));
        return new Value(new FrontValue.Raw(text.Text(range)), Front.ShapeKind.Other, range);
    }

    private int? MoreStart
    {
        get
        {
            foreach (var (start, end) in more)
            {
                if (!text.IsWhite(start, end)) return start;
            }
            return null;
        }
    }

    /// <summary>最后一行的内容到哪里为止，至少要有一行。</summary>
    private int MoreEnd => text.TrimWhite(more[^1].Start, more[^1].End).End;

    private Value? Inline(int start, int end)
    {
        if (IsEmpty(text, start, end))
        {
            return more.Count == 0 ? new Value(new FrontValue.Text(""), Front.ShapeKind.Empty, Span.At(start)) : BlockList();
        }
        return text[start] switch
        {
            '"' or '\'' => more.Count == 0 ? Line(start, end) : null,
            '[' => FlowList(start, more.Count > 0 ? more[^1].End : end),
            '|' or '>' => BlockText(start, end),
            '{' or '&' or '*' or '!' or '%' or '@' or '`' => null,
            '-' when IsItem(text, start, end) => null,
            _ => more.Count == 0 ? Line(start, end) : Folded(start, end),
        };
    }

    /// <summary>一行里写完的文字、数字、布尔。</summary>
    private Value? Line(int start, int end)
    {
        if (Scalar(start, end) is not { } item) return null;
        var value = item.Quote == YamlQuote.None ? YamlScalar.Typed(item.Text) : new FrontValue.Text(item.Text);
        return new Value(value, new Front.Shape(Front.ShapeKind.Scalar, item.Quote), item.Range, []);
    }

    /// <summary>从 <paramref name="start"/> 到行尾的一个值，去掉行尾注释。</summary>
    private Front.Item? Scalar(int start, int end)
    {
        if (start < end && text[start] is '"' or '\'')
        {
            if (Quoted(start, end) is not { } item) return null;
            var rest = text.TrimWhite(item.Range.End, end).Start;
            return rest == end || text[rest] == '#' && rest > item.Range.End ? item : null;
        }
        var comment = start + 1;
        while (comment < end && !(text[comment] == '#' && IsBlank(text[comment - 1]))) comment++;
        return Plain(start, text.TrimWhite(start, Math.Min(comment, end)).End);
    }

    private Front.Item? Quoted(int start, int end)
    {
        if (YamlScalar.Unquote(text, start, end) is not var (words, close)) return null;
        return new Front.Item(words, new Span(start, close), new Span(start + 1, close - 1), text[start] == '\'' ? YamlQuote.Single : YamlQuote.Double);
    }

    private Front.Item Plain(int start, int end)
    {
        var range = new Span(start, Math.Max(start, end));
        return new Front.Item(text.Text(range), range, range);
    }

    private static Value List(List<Front.Item> items, Front.Shape shape, Span range) =>
        new(new FrontValue.List([.. items.Select(it => it.Text)]), shape, range, items);

    /// <summary><c>[a, "b", c]</c>，可以跨行。里面再套列表或映射的不读。</summary>
    private Value? FlowList(int start, int limit)
    {
        var items = new List<Front.Item>();
        for (var at = start + 1; ;)
        {
            at = text.TrimWhite(at, limit).Start;
            if (at >= limit) return null;
            switch (text[at])
            {
                case ']':
                    return EndsList(at + 1, limit) ? List(items, new Front.Shape(Front.ShapeKind.FlowList), new Span(start, at + 1)) : null;
                case ',':
                    at++;
                    continue;
                case '[' or '{' or '&' or '*' or '!':
                    return null;
                case '"' or '\'':
                    if (Quoted(at, limit) is not { } quoted) return null;
                    items.Add(quoted);
                    break;
                default:
                    var length = text.Slice(at, limit).IndexOfAny(',', ']');
                    if (length < 0) return null;
                    var item = Plain(at, text.TrimWhite(at, at + length).End);
                    if (IsNested(item.Text) || item.Text.AsSpan().ContainsAny('\n', '\r')) return null;
                    items.Add(item);
                    break;
            }
            at = items[^1].Range.End;
        }
    }

    /// <summary>后面只能是注释。还有别的内容就是没写对，整个原样留着。</summary>
    private bool EndsList(int from, int limit)
    {
        while (from < limit)
        {
            var end = Math.Min(text.LineEnd(from), limit);
            if (!IsEmpty(text, from, end)) return false;
            from = end + 1;
        }
        return true;
    }

    private static bool IsNested(string text) => Words.Has(text, ": ") || Words.Ends(text, ":");

    /// <summary>每项一行。缩进要一致，每项只能是一个值，否则不读。</summary>
    private Value? BlockList()
    {
        var (items, indent) = (new List<Front.Item>(), -1);
        foreach (var (start, end) in more)
        {
            if (text.IsWhite(start, end)) continue;
            var width = text.Run(' ', start);
            var sign = start + width;
            if (text[sign] == '#') continue;
            if (indent >= 0 && indent != width || text[sign] != '-') return null;
            indent = width;
            if (sign + 1 != end && !IsBlank(text[sign + 1])) return null;
            var from = text.TrimWhite(sign + 1, end).Start;
            if (Scalar(from, end) is not { } item) return null;
            if (item.Quote == YamlQuote.None)
            {
                // `- # 说明` 整个是注释；`- #茶` 不合 YAML，但很多人这样写标签，当文字。
                if (item.Text == "#" || Words.Starts(item.Text, "# ")) item = Plain(from, from);
                if (Words.StartsWithAny(item.Text, "[{&*!|>") || Words.Starts(item.Text, "- ") || IsNested(item.Text)) return null;
            }
            items.Add(item);
        }
        if (items.Count == 0 || MoreStart is not { } first) return null;
        return List(items, new Front.Shape(Front.ShapeKind.BlockList, Indent: indent), new Span(first, items[^1].Range.End));
    }

    /// <summary><c>|</c> 保留换行，<c>&gt;</c> 把连着的行接起来。结尾的空行不要。</summary>
    private Value? BlockText(int start, int end)
    {
        var (at, indent) = (start + 1, -1);
        for (; at < end && !IsBlank(text[at]); at++)
        {
            if (text[at] is not ('+' or '-' or >= '1' and <= '9') || at - start > 2) return null;
            if (IsDigit(text[at]) && indent < 0) indent = text[at] - '0';
        }
        if (!IsEmpty(text, at, end) || more.Count == 0) return null;
        if (indent < 0)
        {
            if (MoreStart is not { } first) return null;
            indent = text.Run(' ', first);
        }
        var lines = more.Select(it => text.Text(it.Start + Math.Min(indent, text.Run(' ', it.Start)), it.End));
        var content = text[start] == '|' ? string.Join('\n', lines) : Fold(lines);
        return new Value(new FrontValue.Text(Words.TrimEnd(content)), Front.ShapeKind.Other, new Span(start, MoreEnd));
    }

    /// <summary>没有引号、直接折到下一行的文字。</summary>
    private Value? Folded(int start, int end)
    {
        var first = text.Text(start, text.TrimWhite(start, end).End);
        if (Words.Has(first, " #")) return null;
        var rest = more.Select(it => text.Text(text.TrimWhite(it.Start, it.End)));
        return new Value(new FrontValue.Text(Fold(rest.Prepend(first))), Front.ShapeKind.Other, new Span(start, MoreEnd));
    }

    private static string Fold(IEnumerable<string> lines)
    {
        var output = new System.Text.StringBuilder();
        foreach (var line in lines.Select(Words.TrimEnd))
        {
            if (line.Length == 0)
            {
                output.Append('\n');
                continue;
            }
            if (output.Length > 0 && output[^1] != '\n') output.Append(' ');
            output.Append(line);
        }
        return output.ToString();
    }
}
