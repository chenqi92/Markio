using System.Buffers;
using static Markio.Text.Ascii;

namespace Markio.Text;

/// <summary>认一段内容里的强调、链接、代码和公式。</summary>
/// <remarks>
/// 先从头到尾扫一遍，把整段的（代码、公式、双链）记成 <see cref="pieces"/>，成对的（强调、链接）记成 <see cref="marks"/>，
/// 剩下的空隙就是文字。最后按位置排成树。
/// </remarks>
internal sealed partial class InlineParser(Units source, Names names)
{
    private static readonly SearchValues<char> Special = SearchValues.Create("\n\\&<*_~=$%[]!:w@`");

    private Chunk chunk = new();

    /// <summary>这一块在整篇里的起点。</summary>
    private int start;

    /// <summary>正在认的内容。多半就是原文里的一段；分了几行、去掉过前缀的才另抄一份。</summary>
    private Units text;
    private readonly Content content = new();

    /// <summary><see cref="text"/> 是原文里的一段时，从哪里开始。</summary>
    private int? shift;
    private int at;

    private Pile<Piece> pieces;
    private Pile<Mark> marks;
    private Pile<(int Start, int End, string Text)> entities;
    private bool hasMail;

    /// <summary>找过一遍没有结尾的几种写法，后面不用再找。</summary>
    private Dictionary<int, int>? ticks;
    private readonly HashSet<char> unclosed = [];

    /// <summary>不能再分的一段。</summary>
    /// <param name="Start">到 <paramref name="End"/> 是它占的地方，<paramref name="From"/>、<paramref name="To"/> 是内容。</param>
    private readonly record struct Piece(NodeKind Kind, int Start, int End, int From, int To, int Link = 0);

    /// <summary>有头有尾、里面还有东西的一段。</summary>
    private readonly record struct Mark(NodeKind Kind, int Start, int From, int To, int End, int Link = 0);

    /// <summary>接下来认的都放进 <paramref name="chunk"/>，它在整篇里从 <paramref name="start"/> 开始。</summary>
    public void Enter(Chunk chunk, int start) => (this.chunk, this.start) = (chunk, start);

    /// <summary>认这几行，结果接在这一块的节点后面。</summary>
    public void Parse(ReadOnlySpan<Segment> segments)
    {
        if (segments.IsEmpty) return;
        if (Content.IsContiguous(segments, source))
        {
            shift = segments[0].From;
            Run(source.Part(segments[0].From, segments[^1].To - segments[0].From));
        }
        else
        {
            shift = null;
            content.Fill(segments, source);
            Run(content.Units);
        }
    }

    private void Run(Units units)
    {
        text = units.Part(0, units.Trim(0, units.Count).End);
        (at, lastSign, deadBrackets, hasMail, ticks) = (0, -1, 0, false, null);
        pieces.Clear();
        marks.Clear();
        signs.Clear();
        brackets.Clear();
        entities.Clear();
        unclosed.Clear();
        while (true)
        {
            var next = text.Slice(at, text.Count).IndexOfAny(Special);
            if (next < 0) break;
            at += next;
            Step(text[at]);
        }
        PairSigns(0);
        TrailingBlockId();
        Emit();
    }

    private void Step(char unit)
    {
        var from = at;
        switch (unit)
        {
            case '\n': LineBreak(); break;
            case '\\': Backslash(); break;
            case '`': if (!Code()) at = from + text.Run(unit, from); break;
            case '%': if (!Comment()) at = from + 1; break;
            case '$': if (!Math()) at = Max(at, from + 1); break;
            case '&':
                if (Entity.Scan(text, at, text.Count) is { } entity)
                {
                    at += entity.Length;
                    entities.Add((from, at, entity.Text));
                }
                else at++;
                break;
            case '<': if (!Angle()) at = from + 1; break;
            case '*' or '_' or '~' or '=': AddSign(unit); break;
            case '[': if (text[at + 1] != '[' || !Wiki(isEmbed: false)) OpenBracket(isImage: false); break;
            case '!':
                if (text[at + 1] != '[' || text[at + 2] == '^') at++;
                else if (text[at + 2] != '[' || !Wiki(isEmbed: true)) OpenBracket(isImage: true);
                break;
            case ']': CloseBracket(); break;
            case ':' or 'w': if (!BareAddress()) at = from + 1; break;
            default:
                hasMail = true;
                at++;
                break;
        }
    }

    private static int Max(int one, int other) => System.Math.Max(one, other);

    /// <summary>前一样东西到哪里为止，再往前就不能动了。</summary>
    private int Floor => Max(pieces.IsEmpty ? 0 : pieces.Last.End, entities.IsEmpty ? 0 : entities.Last.End);

    private void LineBreak()
    {
        var (floor, from, newline) = (Floor, at, at);
        while (from > floor && IsSpace(text[from - 1])) from--;
        var isHard = at > 1 && text[at - 1] == ' ' && text[at - 2] == ' ';
        at = text.SkipBlanks(at + 1, text.Count);
        pieces.Add(new Piece(isHard ? NodeKind.HardBreak : NodeKind.SoftBreak, from, at, newline, newline + 1));
    }

    private void Backslash()
    {
        var (from, next) = (at, text[at + 1]);
        if (next == '\n')
        {
            at = text.SkipBlanks(at + 2, text.Count);
            pieces.Add(new Piece(NodeKind.HardBreak, from, at, from + 1, from + 2));
        }
        else if (IsPunctuation(next))
        {
            at += 2;
            pieces.Add(new Piece(NodeKind.Escape, from, at, from + 1, at));
        }
        else at++;
    }

    /// <summary>从 <paramref name="from"/> 起找一样长的一串反引号，返回它的开头，没有是 -1。</summary>
    private int ClosingTicks(int length, int from)
    {
        if (ticks is not null && ticks.GetValueOrDefault(length, -1) < from) return -1;
        var seen = new Dictionary<int, int>();
        for (var tick = text.Find('`', from, text.Count); tick >= 0;)
        {
            var run = text.Run('`', tick);
            if (run == length) return tick;
            seen[run] = tick;
            tick = text.Find('`', tick + run, text.Count);
        }
        ticks ??= seen;
        return -1;
    }

    private bool Comment()
    {
        if (text[at + 1] != '%') return false;
        var close = BlockParser.FindPercentClose(text, at + 2, text.Count);
        if (close < 0) return false;
        var from = at;
        at = close + 2;
        pieces.Add(new Piece(NodeKind.CommentSpan, from, at, from + 2, close));
        return true;
    }

    private void TrailingBlockId()
    {
        var end = text.Count;
        var minPos = Floor;
        foreach (var mark in marks.All) if (mark.End > minPos) minPos = mark.End;
        var i = end;
        while (i > minPos && BlockParser.IsBlockIdChar(text[i - 1])) i--;
        if (i == end || i <= minPos || text[i - 1] != '^') return;
        var caret = i - 1;
        if (caret > minPos && IsSpace(text[caret - 1]))
        {
            var ws = caret - 1;
            while (ws > minPos && IsSpace(text[ws - 1])) ws--;
            if (ws == 0) return;
            pieces.Add(new Piece(NodeKind.BlockIdSpan, ws, end, caret + 1, end));
        }
        else if (!pieces.IsEmpty && pieces.Last is var last && (last.Kind is NodeKind.SoftBreak or NodeKind.HardBreak) && last.End == caret && last.Start > 0)
        {
            pieces.Last = new Piece(NodeKind.BlockIdSpan, last.Start, end, caret + 1, end);
        }
    }

    private bool Code()
    {
        var (from, length) = (at, text.Run('`', at));
        var close = ClosingTicks(length, at + length);
        if (close < 0) return false;
        at = close + length;
        var inner = Inner(from + length, close);
        pieces.Add(new Piece(NodeKind.CodeSpan, from, at, inner.Start, inner.End));
        return true;
    }

    /// <summary>两头各有一个空格的，那是为了隔开反引号，不算内容。</summary>
    private Span Inner(int from, int to)
    {
        var isPadded = to - from > 1 && text[from] is ' ' or '\n' && text[to - 1] is ' ' or '\n';
        return isPadded && text.Slice(from, to).ContainsAnyExcept(' ', '\n') ? new Span(from + 1, to - 1) : new Span(from, to);
    }

    private bool Math()
    {
        var (from, length) = (at, text.Run('$', at));
        if (length == 1 && text[at + 1] == '`')
        {
            var count = text.Run('`', at + 1);
            var open = at + 1 + count;
            var tick = ClosingTicks(count, open);
            if (tick < 0 || text[tick + count] != '$') return false;
            at = tick + count + 1;
            var inner = Inner(open, tick);
            pieces.Add(new Piece(NodeKind.MathSpan, from, at, inner.Start, inner.End));
            return true;
        }
        var start = at + length;
        var close = length <= 2 ? ClosingDollars(length, start) : -1;
        if (close < 0 || (length == 2 ? text.Trim(start, close).IsEmpty : IsProse(start, close)))
        {
            // 只当前面这几个是文字，后面的可能是真公式的开头。
            at = start;
            return false;
        }
        at = close + length;
        pieces.Add(new Piece(length == 2 ? NodeKind.DisplaySpan : NodeKind.MathSpan, from, at, start, close));
        return true;
    }

    private int ClosingDollars(int length, int from)
    {
        if (length == 1 && IsSpace(text[from])) return -1;
        for (var sign = text.Find('$', from, text.Count); sign >= 0;)
        {
            if (length == 1 && IsSpace(text[sign - 1])) return -1;
            var slashes = sign;
            while (slashes > from && text[slashes - 1] == '\\') slashes--;
            var next = sign + 1;
            if ((sign - slashes) % 2 == 0)
            {
                var run = System.Math.Min(length, text.Run('$', sign));
                // `$5 和 $10`：后面跟着数字的不是结尾。
                if (length == 1 && IsDigit(text[sign + 1])) return -1;
                if (run == length) return sign;
                next = sign + run;
            }
            sign = text.Find('$', next, text.Count);
        }
        return -1;
    }

    /// <summary>
    /// 两个 <c>$</c> 之间的是不是一句普通的话：“$5，比 US$ 便宜”。有任何 TeX 记号就当公式；没有记号而夹着中文标点，或者以数字
    /// 开头又含汉字的，当普通文字。<c>$速度$</c>、<c>$10 km$</c> 这类拿不准的仍算公式。
    /// </summary>
    private bool IsProse(int from, int to)
    {
        char? first = null;
        var (hasSign, hasWord) = (false, false);
        for (var place = from; place < to; place++)
        {
            var unit = text[place];
            // `\$5` 写的就是钱，不是 TeX 命令。
            if (unit == '\\' && place + 1 < to && text[place + 1] == '$')
            {
                place++;
                continue;
            }
            first ??= unit;
            if (unit is '\\' or '^' or '_' or '=' or '{' or '}' or '<' or '>') return false;
            if (unit < 128) continue;
            var code = text.Code(place);
            hasSign = hasSign || Letter.IsCjkPunctuation(code);
            hasWord = hasWord || Letter.IsHanOrKana(code) || Letter.IsHangul(code);
        }
        return hasSign || hasWord && first is >= '0' and <= '9';
    }
}
