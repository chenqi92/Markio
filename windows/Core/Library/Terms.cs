using System.Globalization;
using System.Text;
using Markio.Text;

namespace Markio;

/// <summary>
/// 把文字切成索引里的词。写入、查询、标出命中用的是同一套切法，结果才对得上。改了切法要把索引的 <c>Layout</c> 加一。
/// </summary>
/// <remarks>
/// 汉字之间没有空格，切成重叠的两字组，每一段最后一个字再单独算一个：“中文检索”是 中文、文检、检索、索。
/// 查两个字以上时，挨着的两字组正好拼出原来的字；查一个字时找以它开头的词，段末的字也找得到。
/// 英文和数字按词切。不分大小写、全角半角、有没有重音。
/// </remarks>
internal sealed class Terms
{
    /// <param name="Code">折叠以后的字。零是断开的地方。</param>
    /// <param name="Start">原文里的 UTF-16 位置。</param>
    private readonly record struct Folded(int Code, int Start, int End);

    /// <summary>词和词之间不打空格的（汉字、假名、韩文、泰文这些），打空格的，附标，别的。</summary>
    private enum Script { None, Dense, Spaced, Mark }

    private readonly List<Folded> letters;

    public Terms(string text)
    {
        letters = new List<Folded>(text.Length);
        var last = Script.None;
        for (var at = 0; at < text.Length;)
        {
            var code = char.IsSurrogatePair(text, at) ? char.ConvertToUtf32(text, at) : text[at];
            var end = at + Letter.Width(code);
            foreach (var folded in Fold(code))
            {
                var script = ScriptOf(folded);
                // 重音符号跟着前面的字，不打断它。
                if (script == Script.Mark) continue;
                if (script != last && last != Script.None) letters.Add(new Folded(0, at, at));
                if (script != Script.None) letters.Add(new Folded(folded, at, end));
                last = script;
            }
            at = end;
        }
        if (letters.Count > 0 && letters[^1].Code == 0) letters.RemoveAt(letters.Count - 1);
    }

    public bool IsEmpty => letters.Count == 0;

    /// <summary>索引里存的样子：词和词用空格隔开。</summary>
    public string Words => string.Join(' ', Cut(isQuery: false));

    /// <summary>查的时候要连着出现的那几个词，最后一个只要开头对得上。</summary>
    public string Phrase => $"\"{string.Join(' ', Cut(isQuery: true))}\" *";

    private List<string> Cut(bool isQuery)
    {
        var words = new List<string>();
        for (var start = 0; start < letters.Count;)
        {
            var end = letters.FindIndex(start, letter => letter.Code == 0);
            var isLast = end < 0;
            if (isLast) end = letters.Count;
            var count = end - start;
            // 粘进来的密钥、编码过的图片会连成几万个字母，整个存下来没有用处。
            if (count > 0 && ScriptOf(letters[start].Code) != Script.Dense) words.Add(Write(start, Math.Min(count, 64)));
            else
            {
                for (var at = start; at < end; at++)
                {
                    if (at + 1 < end || !(isQuery && isLast) || count == 1) words.Add(Write(at, Math.Min(2, end - at)));
                }
            }
            start = end + 1;
        }
        return words;
    }

    private string Write(int start, int count)
    {
        var word = new StringBuilder(count);
        for (var at = start; at < start + count; at++) word.Append(new Rune(letters[at].Code));
        return word.ToString();
    }

    /// <summary><paramref name="query"/> 在这段文字里的每一处，给的是原文的 UTF-16 位置。</summary>
    public List<Span> Find(Terms query)
    {
        var (found, wanted) = (new List<Span>(), query.letters);
        if (wanted.Count == 0) return found;
        var isDense = ScriptOf(wanted[0].Code) == Script.Dense;
        for (var at = 0; at + wanted.Count <= letters.Count; at++)
        {
            // 英文要从词头对起，和索引的认法一致。
            if (!isDense && at > 0 && letters[at - 1].Code != 0) continue;
            var same = 0;
            while (same < wanted.Count && letters[at + same].Code == wanted[same].Code) same++;
            if (same < wanted.Count) continue;
            found.Add(new Span(letters[at].Start, letters[at + same - 1].End));
            at += same - 1;
        }
        return found;
    }

    /// <summary>两段文字折叠以后是不是一样。</summary>
    public static bool Same(string one, string other) =>
        new Terms(one).letters.Select(letter => letter.Code).SequenceEqual(new Terms(other).letters.Select(letter => letter.Code));

    /// <summary>把文字逐字折叠为小写与半角形式（跳过附标），用于原文精确命中定位。</summary>
    public static string Fold(string text)
    {
        if (text.Length == 0) return string.Empty;
        var output = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            foreach (var folded in Fold(rune.Value))
            {
                if (ScriptOf(folded) == Script.Mark) continue;
                output.Append(new Rune(folded));
            }
        }
        return output.ToString();
    }

    private static int[] Fold(int code)
    {
        // 全角的字母、数字、标点。
        if (code is >= 0xFF01 and <= 0xFF5E) code -= 0xFEE0;
        if (code is >= 'A' and <= 'Z') return [code + 32];
        if (code is < 0x80 or >= 0x3040 and <= 0x30FF or >= 0x3400 and <= 0x9FFF or >= 0xAC00 and <= 0xD7A3 or >= 0xD800 and < 0xE000) return [code];
        var plain = char.ConvertFromUtf32(code).Normalize(NormalizationForm.FormKD);
        return [.. plain.ToLowerInvariant().EnumerateRunes().Select(rune => rune.Value)];
    }

    private static Script ScriptOf(int code)
    {
        if (code is >= '0' and <= '9' or >= 'a' and <= 'z') return Script.Spaced;
        if (code < 0x80) return Script.None;
        if (code is >= 0x3005 and <= 0x3007 or >= 0x3041 and <= 0x3096 or >= 0x309D and <= 0x309F or >= 0x30A1 and <= 0x30FA or >= 0x30FC and <= 0x30FF
            or >= 0x3400 and <= 0x4DBF or >= 0x4E00 and <= 0x9FFF or >= 0xAC00 and <= 0xD7A3 or >= 0xF900 and <= 0xFAFF or >= 0x20000 and <= 0x3FFFF
            or >= 0x0E01 and <= 0x0E7F or >= 0x0E81 and <= 0x0EFF or >= 0x1000 and <= 0x109F or >= 0x1780 and <= 0x17D3) return Script.Dense;
        if (Letter.IsMark(code)) return Script.Mark;
        return Letter.IsAlphabetOrNumber(code) ? Script.Spaced : Script.None;
    }
}
