using static Markio.Text.Ascii;

namespace Markio.Text;

/// <summary>链接写法里的几个部分，规则和 CommonMark 一样。</summary>
internal static class LinkScan
{
    /// <summary>方括号里的名字，返回 <c>]</c> 后面的位置，没写完是 -1。里面不能再有方括号。</summary>
    public static int Label(Units text, int at)
    {
        if (text[at] != '[') return -1;
        var end = at + 1;
        while (end < text.Count && end - at <= 1000)
        {
            switch (text[end])
            {
                case ']': return end + 1;
                case '[': return -1;
                case '\\': end += IsPunctuation(text[end + 1]) ? 2 : 1; break;
                default: end++; break;
            }
        }
        return -1;
    }

    /// <summary>地址从哪里到哪里，不含尖括号；<c>End</c> 是整个写法的结尾。</summary>
    public static (int From, int To, int End)? Destination(Units text, int at)
    {
        if (at >= text.Count) return null;
        var end = at;
        if (text[at] == '<')
        {
            for (end++; end < text.Count; end++)
            {
                switch (text[end])
                {
                    case '>': return (at + 1, end, end + 1);
                    case '<' or '\n': return null;
                    case '\\': end++; break;
                }
            }
            return null;
        }
        var depth = 0;
        for (; end < text.Count; end++)
        {
            var unit = text[end];
            if (unit == '\\' && IsPunctuation(text[end + 1]))
            {
                end++;
            }
            else if (unit == '(')
            {
                if (++depth > 32) return null;
            }
            else if (unit == ')')
            {
                if (depth == 0) break;
                depth--;
            }
            else if (unit is <= ' ' and not '\0' or '\x7f')
            {
                if (end == at) return null;
                break;
            }
        }
        return depth == 0 ? (at, end, end) : null;
    }

    /// <summary>引号里的标题，返回后面的位置，不是就是 -1。</summary>
    public static int Title(Units text, int at)
    {
        var open = text[at];
        if (open is not ('"' or '\'' or '(')) return -1;
        var close = open == '(' ? ')' : open;
        for (var end = at + 1; end < text.Count; end++)
        {
            var unit = text[end];
            if (unit == '\\' && IsPunctuation(text[end + 1])) end++;
            else if (unit == close) return end + 1;
            else if (unit == '(' && open == '(') return -1;
        }
        return -1;
    }

    /// <summary>比较名字用的写法：不分大小写，连着的空白算一个空格。</summary>
    public static string Key(Units text, int from, int to) => Words.Key(text.Text(from, to));

    /// <summary><c>[名字]: 目标 '标题'</c>。返回目标的位置，和整个定义的结尾（换行符后面）。</summary>
    public static (string Key, int From, int To, int End)? Definition(Units text, int at)
    {
        var label = Label(text, at);
        if (label < 0 || text[label] != ':') return null;
        var key = Key(text, at + 1, label - 1);
        if (key.Length == 0 || Destination(text, SkipLine(text, label + 1)) is not { } place) return null;
        var end = text.SkipBlanks(place.End, text.Count);
        var next = SkipLine(text, place.End);
        if (next > place.End && Title(text, next) is >= 0 and var title)
        {
            var after = text.SkipBlanks(title, text.Count);
            if (after >= text.Count || text[after] == '\n') end = after;
        }
        if (end < text.Count && text[end] != '\n') return null;
        return (key, place.From, place.To, Math.Min(end + 1, text.Count));
    }

    /// <summary>空白，中间最多换一行。</summary>
    private static int SkipLine(Units text, int at)
    {
        var end = text.SkipBlanks(at, text.Count);
        return text[end] == '\n' ? text.SkipBlanks(end + 1, text.Count) : end;
    }
}
