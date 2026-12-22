using System.Text;
using static Markio.Text.Ascii;

namespace Markio.Text;

/// <summary>原样写在 Markdown 里的 HTML：只认标签的边界和属性，不建树。</summary>
internal static class HtmlScan
{
    private static readonly HashSet<string> Blocks = Set("""
        address article aside base basefont blockquote body caption center col colgroup dd details dialog dir div dl dt
        fieldset figcaption figure footer form frame frameset h1 h2 h3 h4 h5 h6 head header hr html iframe legend li link
        main menu menuitem nav noframes ol optgroup option p param search section summary table tbody td tfoot th thead
        title tr track ul
        """);

    /// <summary>这些标签里面是别的语言，或者内容不该显示，连同内容一起略过。</summary>
    private static readonly HashSet<string> Opaque = Set("script style textarea title xmp iframe noembed noframes noscript template plaintext");

    /// <summary>断行的标签，取纯文字时换成空白，免得前后两个词连起来。</summary>
    private static readonly HashSet<string> Breaking = Set("""
        br p div li tr td th h1 h2 h3 h4 h5 h6 blockquote summary section article table ul ol dl dt dd hr pre figcaption
        """);

    private static HashSet<string> Set(string words) => [.. UnicodeData.Words(words)];

    /// <summary>CommonMark 的七类 HTML 块。返回是第几类，0 是都不是。</summary>
    public static int BlockStart(Units text, int at, int end, bool inParagraph)
    {
        var next = text[at + 1];
        if (next == '?') return 3;
        if (next == '!') return text.Has("--", at + 2) ? 2 : text.Has("[cdata[", at + 2) ? 5 : IsLetter(text[at + 2]) ? 4 : 0;
        var isClosing = next == '/';
        var (name, stop) = TagName(text, at + (isClosing ? 2 : 1), end);
        if (stop <= at + 1) return 0;
        var after = stop < end ? text[stop] : '\n';
        var isDone = IsSpace(after) || after == '>';
        if (!isClosing && isDone && name is "script" or "pre" or "textarea" or "style") return 1;
        if ((isDone || after == '/' && text[stop + 1] == '>') && Blocks.Contains(name)) return 6;
        // 别的标签要自己占一整行，而且不能打断一段。
        return !inParagraph && TagStop(text, at, end) is >= 0 and var close && text.SkipSpaces(close, end) == end ? 7 : 0;
    }

    /// <summary>第 <paramref name="type"/> 类的块在这一行有没有结束。</summary>
    public static bool Closes(int type, Units text, int from, int end)
    {
        return type switch
        {
            1 => Has("</script>") || Has("</pre>") || Has("</textarea>") || Has("</style>"),
            2 => Has("-->"),
            3 => Has("?>"),
            4 => Has(">"),
            5 => Has("]]>"),
            _ => false,
        };

        bool Has(string word)
        {
            for (var at = from; at + word.Length <= end; at++)
            {
                if (text.Has(word, at)) return true;
            }
            return false;
        }
    }

    private static (string Name, int End) TagName(Units text, int from, int end)
    {
        if (from >= end || !IsLetter(text[from])) return ("", from);
        var at = from;
        while (at < end && (IsAlphanumeric(text[at]) || text[at] == '-')) at++;
        return (at - from > 12 ? "" : text.Text(from, at).ToLowerInvariant(), at);
    }

    /// <summary>从 <c>&lt;</c> 开始的一个完整的标签，返回 <c>&gt;</c> 后面的位置，没写对是 -1。</summary>
    public static int TagStop(Units text, int start, int end)
    {
        var isClosing = text[start + 1] == '/';
        var from = start + (isClosing ? 2 : 1);
        var at = TagName(text, from, end).End;
        if (at <= from) return -1;
        while (true)
        {
            var name = text.SkipSpaces(at, end);
            if (name >= end) return -1;
            if (text[name] == '>') return name + 1;
            if (isClosing) return -1;
            if (text[name] == '/') return name + 1 < end && text[name + 1] == '>' ? name + 2 : -1;
            if (name == at || !IsLetter(text[name]) && text[name] is not ('_' or ':')) return -1;
            at = name;
            while (at < end && (IsAlphanumeric(text[at]) || text[at] is '_' or ':' or '.' or '-')) at++;
            var value = text.SkipSpaces(at, end);
            if (value >= end || text[value] != '=') continue;
            value = text.SkipSpaces(value + 1, end);
            if (value >= end) return -1;
            if (text[value] is '"' or '\'')
            {
                var close = text.Find(text[value], value + 1, end);
                if (close < 0) return -1;
                at = close + 1;
            }
            else
            {
                at = value;
                while (at < end && !IsSpace(text[at]) && !"\"'=<>`".Contains(text[at])) at++;
                if (at == value) return -1;
            }
        }
    }

    /// <summary>一个标签，属性的位置按整段算。</summary>
    private readonly record struct Tag(string Name, bool IsClosing, int From, int To);

    /// <summary>从头到尾看一遍，分别给出文字和标签。注释、声明、脚本的内容都不给。</summary>
    private static void Walk(Units text, int from, int end, Action<int, int>? words, Action<Tag> tag)
    {
        for (var at = from; at < end;)
        {
            if (text[at] != '<')
            {
                var next = text.Find('<', at, end);
                if (next < 0) next = end;
                words?.Invoke(at, next);
                at = next;
                continue;
            }
            if (text.Has("<!--", at))
            {
                at = CommentEnd(text, at, end);
                continue;
            }
            if (text[at + 1] is '!' or '?')
            {
                var sign = text.Find('>', at, end);
                at = sign < 0 ? end : sign + 1;
                continue;
            }
            var isClosing = text[at + 1] == '/';
            var start = at + (isClosing ? 2 : 1);
            var (name, stop) = TagName(text, start, end);
            if (stop == start)
            {
                words?.Invoke(at, at + 1);
                at++;
                continue;
            }
            var close = TagEnd(text, stop, end);
            if (close < 0) return;
            tag(new Tag(name, isClosing, at, close));
            at = !isClosing && Opaque.Contains(name) ? Closing(name, text, close, end) : close;
        }
    }

    private static int CommentEnd(Units text, int at, int end)
    {
        if (text[at + 4] == '>') return at + 5;
        if (text.Has("->", at + 4)) return at + 6;
        for (var sign = at + 4; sign < end - 2; sign++)
        {
            if (text.Has("-->", sign)) return sign + 3;
        }
        return end;
    }

    /// <summary>标签到哪个 <c>&gt;</c> 为止，引号里的不算。没有就是 -1。</summary>
    private static int TagEnd(Units text, int from, int end)
    {
        var (quote, isValue) = ('\0', false);
        for (var at = from; at < end; at++)
        {
            var unit = text[at];
            if (quote != 0)
            {
                if (unit == quote) quote = '\0';
            }
            else if (unit == '>') return at + 1;
            else if (isValue && unit is '"' or '\'') quote = unit;
            isValue = unit == '=' || isValue && IsSpace(unit);
        }
        return -1;
    }

    private static int Closing(string name, Units text, int from, int end)
    {
        for (var sign = text.Find('<', from, end); sign >= 0; sign = text.Find('<', sign + 1, end))
        {
            if (text[sign + 1] == '/' && TagName(text, sign + 2, end).Name == name) return sign;
        }
        return end;
    }

    /// <summary>属性的值在哪里，不含引号。重复的以第一个为准。</summary>
    private static Span? Attribute(string name, Tag tag, Units text)
    {
        var at = tag.From + 1;
        while (at < tag.To && (IsAlphanumeric(text[at]) || text[at] == '-')) at++;
        while (at < tag.To)
        {
            if (IsSpace(text[at]) || text[at] is '/' or '>')
            {
                at++;
                continue;
            }
            var from = at++;
            while (at < tag.To && !IsSpace(text[at]) && text[at] is not ('=' or '/' or '>')) at++;
            var isFound = at - from == name.Length && text.Has(name, from);
            var value = text.SkipSpaces(at, tag.To);
            if (value >= tag.To || text[value] != '=')
            {
                if (isFound) return Span.At(at);
                continue;
            }
            value = text.SkipSpaces(value + 1, tag.To);
            if (text[value] is '"' or '\'')
            {
                var close = text.Find(text[value], value + 1, tag.To);
                if (close < 0) close = tag.To;
                if (isFound) return new Span(value + 1, close);
                at = close + 1;
            }
            else
            {
                at = value;
                while (at < tag.To && !IsSpace(text[at]) && text[at] != '>') at++;
                if (isFound) return new Span(value, at);
            }
        }
        return null;
    }

    /// <summary>去掉标签以后看得见的文字，给搜索用。</summary>
    public static string Words(Units text, int from, int to)
    {
        var output = new StringBuilder();
        Walk(text, from, to, (start, end) => output.Append(Entity.Decode(text, start, end)), tag =>
        {
            if (Breaking.Contains(tag.Name)) output.Append(' ');
        });
        return string.Join(' ', Text.Words.SplitWhite(output.ToString()));
    }

    /// <summary>直接写的 <c>&lt;a href&gt;</c> 和 <c>&lt;img src&gt;</c> 也是链接：改名时不跟着改，图就断了。位置按 <paramref name="text"/> 算。</summary>
    public static void Links(Units text, int from, int to, Action<Link> found) => Walk(text, from, to, null, tag =>
    {
        if (tag.IsClosing || tag.Name is not ("a" or "img")) return;
        var isImage = tag.Name == "img";
        if (Attribute(isImage ? "src" : "href", tag, text) is not { } value) return;
        var place = text.Trim(value.Start, value.End);
        if (place.IsEmpty) return;
        var url = Entity.Decode(text, place.Start, place.End);
        var target = Target.Of(url);
        var label = Attribute("alt", tag, text) is { } alt ? Entity.Decode(text, alt.Start, alt.End) : "";
        found(new Link(isImage ? LinkKind.Image : LinkKind.Markdown, target.Path, target.Anchor, string.IsNullOrWhiteSpace(label) ? null : label,
            new Span(tag.From, tag.To), Target.Place(text, place.Start, place.End, url), target.IsExternal));
    });
}
