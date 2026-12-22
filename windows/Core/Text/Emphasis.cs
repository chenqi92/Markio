using static Markio.Text.Ascii;

namespace Markio.Text;

/// <summary>强调、删除线、高亮的配对，算法和 CommonMark 的一样，挨着中日韩文字时放宽。</summary>
internal sealed partial class InlineParser
{
    private Pile<Sign> signs;
    private int lastSign = -1;

    /// <summary>每种记号往前找到哪里为止。</summary>
    private readonly int[] floors = new int[24];

    /// <summary>一串同样的记号。配成对的从中间往外用掉，剩下 <c>Low</c> 到 <c>High</c> 是文字。</summary>
    /// <param name="Length">原来有多长。</param>
    private record struct Sign(char Unit, int Low, int High, int Length, bool CanOpen, bool CanClose, int Before)
    {
        public int After { get; set; } = -1;
    }

    private void AddSign(char unit)
    {
        var (from, length) = (at, text.Run(unit, at));
        at += length;
        // `~` 最多两个，`==` 正好两个。
        if (unit == '~' && length > 2 || unit == '=' && length != 2) return;
        var (before, twoBefore) = CodesBefore(from);
        var after = CodeAfter(at);
        var (canOpen, canClose) = Flanks(before, twoBefore, after);
        switch (unit)
        {
            case '_':
                var isSign = Letter.IsSign(IsSelector(before) ? twoBefore : before);
                (canOpen, canClose) = (canOpen && (!canClose || isSign), canClose && (!canOpen || Letter.IsSign(after)));
                break;
            case '~' when length == 1:
                // “3~5 天，8~10 天”是范围，不是删除线。
                if (from > 0 && Letter.IsAlphabetOrNumber(text.CodeBefore(from))) canOpen = false;
                break;
            case '=':
                // “x==1 且 y==2”是比较，不是高亮。
                if (from > 0 && IsAlphanumeric(text[from - 1]) && IsAlphanumeric(text[at])) canOpen = false;
                break;
        }
        if (!canOpen && !canClose) return;
        signs.Add(new Sign(unit, from, at, length, canOpen, canClose, lastSign));
        if (lastSign >= 0) signs[lastSign].After = signs.Count - 1;
        lastSign = signs.Count - 1;
    }

    /// <summary>记号前面的两个字。中间隔着的 <c>~</c>、<c>=</c> 不算。</summary>
    private (int, int) CodesBefore(int place)
    {
        var first = CodeBefore(ref place);
        return (first, IsSelector(first) ? CodeBefore(ref place) : '\n');
    }

    private int CodeBefore(ref int place)
    {
        var floor = Max(0, place - 64);
        while (place > floor && text[place - 1] is '~' or '=') place--;
        if (place <= floor) return '\n';
        var code = text.CodeBefore(place);
        place -= Letter.Width(code);
        return code;
    }

    private int CodeAfter(int place)
    {
        var end = System.Math.Min(text.Count, place + 64);
        while (place < end && text[place] is '~' or '=') place++;
        return place < end ? text.Code(place) : '\n';
    }

    /// <summary>选字形用的附加符，本身不显示。</summary>
    private static bool IsSelector(int code) => code is >= 0xFE00 and <= 0xFE0E;

    /// <summary>
    /// “这是**重点。**下一句”按标准规则不会加粗，中文里到处是这种写法，所以记号里外有一边是中日韩文字时，标点不再碍事。
    /// </summary>
    private static (bool Left, bool Right) Flanks(int before, int twoBefore, int after)
    {
        var isSelected = IsSelector(before);
        var near = isSelected ? twoBefore : before;
        var isQuote = before == 0xFE01 && twoBefore is 0x2018 or 0x2019 or 0x201C or 0x201D;
        var isWide = Letter.IsWide(near) || isQuote || before is >= 0xE0100 and <= 0xE01EF;
        var (isAfterWide, isAfterSign, isNearSign) = (Letter.IsWide(after), Letter.IsSign(after), Letter.IsSign(near));
        var (isAfterWhite, isBeforeWhite) = (Letter.IsWhite(after), Letter.IsWhite(before));
        var left = !isAfterWhite && (!isAfterSign || isBeforeWhite || isAfterWide || isWide || isNearSign);
        var right = !isBeforeWhite && (isAfterWide || Letter.IsWide(near) || isQuote || !isNearSign || isAfterWhite || isAfterSign);
        return (left, right);
    }

    /// <summary>从第 <paramref name="bottom"/> 个记号往后配对，配完的都不再用。</summary>
    private void PairSigns(int bottom)
    {
        if (lastSign < bottom) return;
        // 找过一次没有的，下次不再往前翻那么远。
        Array.Fill(floors, bottom);
        var closer = lastSign;
        while (signs[closer].Before >= bottom) closer = signs[closer].Before;
        while (closer >= 0)
        {
            var close = signs[closer];
            if (!close.CanClose)
            {
                closer = close.After;
                continue;
            }
            var kind = close.Unit switch { '~' => 0, '_' => 1, '*' => 2, _ => 3 };
            ref var floor = ref floors[kind * 6 + (close.CanOpen ? 3 : 0) + close.Length % 3];
            var opener = close.Before;
            while (opener >= floor && !Matches(signs[opener], close)) opener = signs[opener].Before;
            if (opener >= floor && opener >= 0)
            {
                closer = Pair(opener, closer);
                continue;
            }
            floor = closer;
            if (!close.CanOpen) Remove(closer);
            closer = close.After;
        }
        while (lastSign >= bottom) lastSign = signs[lastSign].Before;
        if (lastSign >= 0) signs[lastSign].After = -1;
    }

    private static bool Matches(in Sign open, in Sign close)
    {
        if (!open.CanOpen || open.Unit != close.Unit) return false;
        // 一个 `~` 和两个 `~~` 不能凑成一对。
        if (open.Unit == '~') return open.Length == close.Length;
        // 既能开头又能结尾的，两边长度加起来是 3 的倍数就不配：`***a*b**`。
        var isOdd = (close.CanOpen || open.CanClose) && (open.Length + close.Length) % 3 == 0;
        return !isOdd || open.Length % 3 == 0 && close.Length % 3 == 0;
    }

    /// <summary>配成一对，返回接着看哪一个。</summary>
    private int Pair(int opener, int closer)
    {
        ref var open = ref signs[opener];
        ref var close = ref signs[closer];
        var width = open.High - open.Low >= 2 && close.High - close.Low >= 2 ? 2 : 1;
        // 中间的都没配上，只是文字。
        (open.After, close.Before) = (closer, opener);
        var kind = open.Unit switch
        {
            '~' => NodeKind.Strike,
            '=' => NodeKind.Highlight,
            _ => width == 1 ? NodeKind.Emphasis : NodeKind.Strong,
        };
        marks.Add(new Mark(kind, open.High - width, open.High, close.Low, close.Low + width));
        open.High -= width;
        close.Low += width;
        if (open.High == open.Low) Remove(opener);
        if (close.High != close.Low) return closer;
        Remove(closer);
        return close.After;
    }

    private void Remove(int sign)
    {
        var (before, after) = (signs[sign].Before, signs[sign].After);
        if (before >= 0) signs[before].After = after;
        if (after >= 0) signs[after].Before = before;
        else lastSign = before;
    }
}
