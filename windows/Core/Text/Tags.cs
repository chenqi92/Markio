using static Markio.Text.Ascii;

namespace Markio.Text;

/// <summary>正文里的 <c>#标签</c>。只在普通文字里找，代码、公式、网址、转义过的井号在语法树里是别的节点。</summary>
internal static class Tags
{
    /// <summary>
    /// 在 <paramref name="at"/> 到 <paramref name="to"/> 这段普通文字里找下一个，前一个字到这一段外面去看。找到了 <paramref name="at"/>
    /// 停在它后面。
    /// </summary>
    public static Span? Next(Units text, ref int at, int to)
    {
        while (text.Find('#', at, to) is >= 0 and var hash)
        {
            at = hash + 1;
            if (!MayStart(text, hash)) continue;
            var end = NameEnd(text, hash + 1, to);
            if (!IsName(text, hash + 1, end)) continue;
            at = end;
            return new Span(hash, end);
        }
        return null;
    }

    /// <summary>属性里写的标签：去掉可能带着的井号和多余的斜杠。</summary>
    public static string? Normalize(string text)
    {
        var name = Words.Trimmed(text);
        var from = 0;
        while (from < name.Length && name[from] == '#' && Graphemes.IsEdge(name, from + 1)) from++;
        var clean = Words.Trimmed(name[from..].Trim('/'));
        return clean.Length == 0 ? null : clean;
    }

    /// <summary>
    /// 前面得是空白、标点或行首。跟在字、数字、<c>/</c>、<c>=</c>、<c>&amp;</c> 后面的井号多半是网址锚点、颜色、编号，
    /// <c>{#…}</c> 是别的软件给标题指定锚点的写法。
    /// </summary>
    private static bool MayStart(Units text, int hash)
    {
        if (hash <= 0) return true;
        var last = text[hash - 1];
        // `==#标签==` 是高亮里的标签，单个等号是 `color=#…`。
        if (last == '=') return hash > 1 && text[hash - 2] == '=';
        if (IsPunctuation(last)) return "([<>\"',;:!|*_~`)]}".Contains(last);
        var code = text.CodeBefore(hash);
        return !Letter.IsAlphabetOrNumber(code) && !Letter.IsMark(code);
    }

    private static int NameEnd(Units text, int from, int to)
    {
        var (at, isAfterSlash) = (from, true);
        while (at < to)
        {
            var code = text.Code(at);
            var isSlash = code == '/';
            if (isSlash ? isAfterSlash : !(code is '_' or '-' || Letter.IsAlphabetOrNumber(code) || Letter.IsMark(code))) break;
            isAfterSlash = isSlash;
            at += Letter.Width(code);
        }
        while (at > from && text[at - 1] is ('/' or '-')) at--;
        return at;
    }

    /// <summary>以数字开头的是编号，<c>#fff</c>、<c>#ff8800</c> 是颜色，<c>#___</c> 是留着填的空。</summary>
    private static bool IsName(Units text, int from, int end)
    {
        if (from >= end || Letter.IsNumeric(text.Code(from))) return false;
        var (hasLetter, isHex) = (false, true);
        for (var at = from; at < end;)
        {
            var code = text.Code(at);
            hasLetter = hasLetter || Letter.IsAlphabet(code);
            isHex = isHex && code < 128 && char.IsAsciiHexDigit((char)code);
            at += Letter.Width(code);
        }
        return hasLetter && !(isHex && end - from is (3 or 4 or 6 or 8));
    }
}
