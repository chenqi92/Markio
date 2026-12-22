using static Markio.Text.Ascii;

namespace Markio.Text;

/// <summary>裸网址到哪里为止。</summary>
internal static class BareLink
{
    private static readonly string[] Heads = ["https://", "http://", "ftp://", "www."];

    /// <summary>从网址开头算起的长度，一个字都不剩时是 0。</summary>
    /// <remarks>
    /// 遇到汉字、假名、韩文或中文标点就结束：网址本来只有 ASCII，中文后面又不打空格，不停下来会把整句话都算进去。只有域名本身就是
    /// 中文时例外，那时到中文标点才结束。
    /// </remarks>
    public static int Length(Units text, int start)
    {
        var head = 0;
        foreach (var it in Heads)
        {
            if (!text.Has(it, start)) continue;
            head = it.Length;
            break;
        }
        if (head == 0) return 0;
        var end = start + head;
        var isNativeHost = IsNative(text.Code(end));
        while (end < text.Count)
        {
            var code = text.Code(end);
            if (Letter.IsWhite(code) || code == '<' || code >= 128 && (Letter.IsCjkPunctuation(code) || !isNativeHost && IsNative(code))) break;
            end += Letter.Width(code);
        }
        end = TrimTail(text, start, end);
        return end > start + head ? end - start : 0;
    }

    private static bool IsNative(int code) => Letter.IsHanOrKana(code) || Letter.IsHangul(code) || Letter.IsFullwidthAlphanumeric(code);

    /// <summary>结尾的标点不算网址：句末标点去掉，多出来的右括号去掉，像 <c>&amp;amp;</c> 这样的整个去掉。</summary>
    private static int TrimTail(Units text, int start, int end)
    {
        var extra = text.Slice(start, end).Count(')') - text.Slice(start, end).Count('(');
        while (end > start)
        {
            switch (text[end - 1])
            {
                case '?' or '!' or '.' or ',' or ':' or '*' or '_' or '~' or '\'' or '"':
                    end--;
                    break;
                case ')' when extra > 0:
                    extra--;
                    end--;
                    break;
                case ';':
                    var name = end - 1;
                    while (name > start && IsAlphanumeric(text[name - 1])) name--;
                    end = name < end - 1 && name > start && text[name - 1] == '&' ? name - 1 : end - 1;
                    break;
                default:
                    return end;
            }
        }
        return end;
    }

    /// <summary>域名的样子对不对：开头不是标点，最后两段没有下划线，<c>www.</c> 后面还要有一个点。</summary>
    public static bool HasHost(Units text, int start, int end)
    {
        var isWww = Lower(text[start]) == 'w';
        var colon = text.Find(':', start, end);
        if (!isWww && colon < 0) return false;
        var at = isWww ? start + 4 : colon + 3;
        if (at >= end || Letter.IsSign(text.Code(at))) return false;
        var (dots, bars, lastBars) = (0, 0, 0);
        while (at < end)
        {
            var code = text.Code(at);
            if (code == '.') (lastBars, bars, dots) = (bars, 0, dots + 1);
            else if (code == '_') bars++;
            else if (code != '-' && Letter.IsSign(code)) break;
            at += Letter.Width(code);
        }
        return dots > 10 || bars == 0 && lastBars == 0 && (dots > 0 || !isWww);
    }

    /// <summary>从 <c>@</c> 往两边找出一个邮箱。</summary>
    public static Span? Mail(Units text, int sign, int from, int to)
    {
        var (start, end, dots) = (sign, sign + 1, 0);
        while (start > from && (IsAlphanumeric(text[start - 1]) || text[start - 1] is '.' or '+' or '-' or '_')) start--;
        if (start == sign || end >= to || !IsAlphanumeric(text[end])) return null;
        var head = start - 7;
        if (head >= from && text.Has("mailto:", head) && (head == 0 || !IsAlphanumeric(text[head - 1]))) start = head;
        for (; end < to; end++)
        {
            var unit = text[end];
            if (unit == '@') return null;
            if (unit == '.' && end + 1 < to && IsAlphanumeric(text[end + 1])) dots++;
            else if (!IsAlphanumeric(unit) && unit is not ('-' or '_')) break;
        }
        return dots > 0 && IsLetter(text[end - 1]) ? new Span(start, end) : null;
    }
}
