using static Markio.Text.Ascii;

namespace Markio.Text;

/// <summary>
/// 一段文字。越过末尾读到 0，不用处处先看长度。只是看着原来的数组，没有抄一份，文字改过以后就不能再用。
/// </summary>
internal readonly partial struct Units(char[] chars, int start, int count)
{
    public Units(string text) : this(text.ToCharArray(), 0, text.Length) { }

    public int Count => count;

    public char this[int at] => (uint)at < (uint)count ? chars[start + at] : '\0';

    /// <summary>从 <paramref name="from"/> 起的几个字，位置重新从 0 数起。</summary>
    public Units Part(int from, int length) => new(chars, start + from, length);

    public ReadOnlySpan<char> Slice(int from, int to) => from < to ? chars.AsSpan(start + from, to - from) : default;

    public string Text(int from, int to) => from < to ? new string(chars, start + from, to - from) : "";

    public string Text(Span span) => Text(span.Start, span.End);

    /// <summary>从 <paramref name="at"/> 开始的一个字。落单的半个字宽 1，所以宽度总能用 <see cref="Letter.Width"/> 算出来。</summary>
    public int Code(int at)
    {
        var first = this[at];
        if (!char.IsSurrogate(first)) return first;
        var second = this[at + 1];
        return char.IsSurrogatePair(first, second) ? char.ConvertToUtf32(first, second) : Letter.Broken;
    }

    /// <summary>到 <paramref name="at"/> 为止的一个字，<paramref name="at"/> 要大于 0。</summary>
    public int CodeBefore(int at)
    {
        var last = this[at - 1];
        if (!char.IsSurrogate(last)) return last;
        var first = this[at - 2];
        return char.IsSurrogatePair(first, last) ? char.ConvertToUtf32(first, last) : Letter.Broken;
    }

    /// <summary>从 <paramref name="at"/> 开始是不是 <paramref name="word"/>，不分大小写。<paramref name="word"/> 只能是小写的 ASCII。</summary>
    public bool Has(string word, int at)
    {
        if (at + word.Length > count) return false;
        for (var index = 0; index < word.Length; index++)
        {
            if (Lower(this[at + index]) != word[index]) return false;
        }
        return true;
    }

    /// <summary>从 <paramref name="at"/> 起连着几个 <paramref name="unit"/>。</summary>
    public int Run(char unit, int at)
    {
        var end = at;
        while (end < count && this[end] == unit) end++;
        return end - at;
    }

    /// <summary>第一个 <paramref name="unit"/> 的位置，没有就是 -1。</summary>
    public int Find(char unit, int from, int to)
    {
        var at = Slice(from, to).IndexOf(unit);
        return at < 0 ? -1 : from + at;
    }

    /// <summary>从 <paramref name="at"/> 起的这一行到哪里为止，不含换行符。</summary>
    public int LineEnd(int at)
    {
        var length = Slice(at, count).IndexOfAny('\n', '\r');
        return length < 0 ? Math.Max(at, count) : at + length;
    }

    /// <summary>行尾的换行符过去以后。<c>\r\n</c> 是一个，单独的 <c>\r</c> 也算换行。</summary>
    public int AfterNewline(int end) => end >= count ? end : end + (this[end] == '\r' && this[end + 1] == '\n' ? 2 : 1);

    /// <summary>跳过空格和制表符。</summary>
    public int SkipBlanks(int at, int end)
    {
        while (at < end && IsBlank(this[at])) at++;
        return at;
    }

    /// <summary>跳过 ASCII 的空白，含换行。</summary>
    public int SkipSpaces(int at, int end)
    {
        while (at < end && IsSpace(this[at])) at++;
        return at;
    }

    /// <summary>去掉两头 ASCII 的空白。</summary>
    public Span Trim(int from, int to)
    {
        from = SkipSpaces(from, to);
        while (to > from && IsSpace(this[to - 1])) to--;
        return new Span(from, to);
    }

    /// <summary>去掉两头的空白，全角空格这些也算。空白都在基本平面里，一个个字看就行。</summary>
    public Span TrimWhite(int from, int to)
    {
        while (from < to && Letter.IsWhite(this[from])) from++;
        while (to > from && Letter.IsWhite(this[to - 1])) to--;
        return new Span(from, to);
    }

    public bool IsWhite(int from, int to) => TrimWhite(from, to).IsEmpty;

    /// <summary>换行符照这一篇原来的写法。</summary>
    public string Newline => Find('\n', 0, count) switch
    {
        < 0 => Find('\r', 0, count) < 0 ? "\n" : "\r",
        > 0 and var first when this[first - 1] == '\r' => "\r\n",
        _ => "\n",
    };
}
