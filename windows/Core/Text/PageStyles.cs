using System.Globalization;

namespace Markio.Text;

/// <summary>工具条上的按钮：行内的样式、链接，一段是什么，单独放一块。</summary>
internal sealed partial class Page
{
    /// <summary>行内的一种样式，和它的记号。</summary>
    private sealed record Style(string Sign, RunKind Kind)
    {
        public static readonly Style Strong = new("**", RunKind.Strong.It);
        public static readonly Style Emphasis = new("*", RunKind.Emphasis.It);
        public static readonly Style Strike = new("~~", RunKind.Strike.It);
        public static readonly Style Highlight = new("==", RunKind.Highlight.It);
        public static readonly Style Code = new("`", RunKind.Code.It);

        public static bool Has(RunKind kind) =>
            kind is RunKind.Strong or RunKind.Emphasis or RunKind.Strike or RunKind.Highlight or RunKind.Code;
    }

    private enum BlockStyle { Body, Heading, Dots, Numbers, Tasks, Quote }

    /// <summary>给选中的字加上样式，已经有了就去掉。没有选字时插入一对记号，光标停在中间。</summary>
    /// <remarks>样式不能跨段，选了几行就一行行地加。</remarks>
    private Typed? Toggle(Style style, Span select)
    {
        var edits = new List<TextEdit>();
        foreach (var piece in Pieces(select)) edits.AddRange(Covering(piece, style) is { } outer ? Unwrap(outer, style) : Wrap(piece, style));
        if (edits.Count > 0) return Selecting(edits, select, style);
        var (caret, line, width) = (select.Start, this[LineAt(select.Start)], style.Sign.Length);
        if (!select.IsEmpty || line.IsVerbatim || caret < line.Inner) return null;
        var pair = style.Sign + style.Sign;
        var around = new Span(caret - width, Math.Min(caret + width, line.Tail));
        // 刚插入的一对空记号，再按一次就收回去。
        if (around.Start >= 0 && text.Text(around) == pair) return Typed.Put("", around);
        return new Typed([new TextEdit(select, pair)], Span.At(caret + width));
    }

    /// <summary>选区在每一行里占的那一段，去掉两头的空格和各种记号。没有选字时就是光标那里。</summary>
    private List<Span> Pieces(Span select)
    {
        var (pieces, last) = (new List<Span>(), LineAt(select.End));
        for (var at = LineAt(select.Start); at <= last; at++)
        {
            var line = this[at];
            if (line.IsVerbatim || line.Kind is PaintKind.TableRule) continue;
            var (start, end) = (Math.Max(select.Start, line.Inner), Math.Min(select.End, line.Tail));
            // 表格里一格一格地加。
            var cells = line.Cells;
            if (cells.Length == 0) AddPiece(start, end);
            foreach (var cell in cells) AddPiece(Math.Max(cell.Start, start), Math.Min(cell.End, end));
        }
        return pieces;

        void AddPiece(int start, int end)
        {
            var piece = text.Trim(start, end);
            if (select.IsEmpty && start <= select.Start && select.Start <= end) pieces.Add(select);
            else if (piece.Length > 0) pieces.Add(piece);
        }
    }

    /// <summary>已经盖住这一段的同一种样式。</summary>
    private Span? Covering(Span piece, Style style)
    {
        var runs = this[LineAt(piece.Start)].Runs;
        for (var at = runs.Length - 1; at >= 0; at--)
        {
            var range = runs[at].Range;
            if (runs[at].Kind != style.Kind) continue;
            // 光标正好在两头外面不算在里面，不然没法接着写不带样式的字。
            if (piece.IsEmpty ? range.Start < piece.Start && piece.Start < range.End : range.Start <= piece.Start && piece.End <= range.End) return range;
        }
        return null;
    }

    private List<TextEdit> Unwrap(Span range, Style style)
    {
        var most = Math.Min(range.Length, style == Style.Emphasis ? 1 : style == Style.Code ? int.MaxValue : 2);
        // 样式跨了行，这一行里就只有一头有记号。不是记号的字一个也不能删。
        var (head, tail) = (0, 0);
        while (head < most && IsSign(text[range.Start + head])) head++;
        while (tail < most && IsSign(text[range.End - 1 - tail])) tail++;
        var edits = new List<TextEdit>();
        if (head + tail > range.Length) return edits;
        if (head > 0) edits.Add(new TextEdit(new Span(range.Start, range.Start + head), ""));
        if (tail > 0) edits.Add(new TextEdit(new Span(range.End - tail, range.End), ""));
        return edits;

        bool IsSign(char unit) => unit == style.Sign[0] || unit == '_' && (style == Style.Strong || style == Style.Emphasis);
    }

    /// <summary>两头加上记号。里面原来同样的样式先去掉，免得套成两层。</summary>
    private List<TextEdit> Wrap(Span piece, Style style)
    {
        var edits = new List<TextEdit>();
        if (piece.IsEmpty) return edits;
        var runs = this[LineAt(piece.Start)].Runs;
        var (start, end) = piece;
        foreach (var (range, kind) in runs)
        {
            // 选区切开了另一段样式，就把那一段整个包进来。
            if (!Style.Has(kind) || range.Start >= end || start >= range.End || range.Start <= start && end <= range.End) continue;
            (start, end) = (Math.Min(start, range.Start), Math.Max(end, range.End));
        }
        foreach (var (range, kind) in runs)
        {
            if (kind == style.Kind && start <= range.Start && range.End <= end) edits.AddRange(Unwrap(range, style));
        }
        edits.Add(new TextEdit(Span.At(start), style.Sign));
        edits.Add(new TextEdit(Span.At(end), style.Sign));
        return edits;
    }

    /// <summary>加完、去完以后，选中的还是原来那几个字，不含记号。</summary>
    private Typed Selecting(List<TextEdit> edits, Span select, Style style)
    {
        // 同一处又删又加的合成一处。
        var merged = new List<TextEdit>();
        foreach (var edit in Typed.Sorted(edits))
        {
            if (merged.Count > 0 && merged[^1] is var last && last.Range.End == edit.Range.Start && (last.Range.IsEmpty || edit.Range.IsEmpty))
            {
                merged[^1] = new TextEdit(new Span(last.Range.Start, edit.Range.End), last.Text + edit.Text);
            }
            else merged.Add(edit);
        }
        var typed = Typed.Keeping(merged, select);
        // 末尾刚加的记号不选进来。
        var isMarked = merged.Exists(it => it.Range.End == select.End && it.Text.Length > 0);
        if (select.IsEmpty || !isMarked || select.End > this[LineAt(select.End)].Tail) return typed;
        var (start, end) = typed.Select;
        return typed with { Select = new Span(start, Math.Max(start, end - style.Sign.Length)) };
    }

    /// <summary>选中的字变成 <c>[文字]()</c>，光标在括号里等着写地址；没选字就先写方括号里的。</summary>
    private Typed? PutLink(Span select)
    {
        var line = this[LineAt(select.Start)];
        if (line.IsVerbatim || line.Kind is PaintKind.TableRule || select.End > line.Tail) return null;
        var start = Math.Max(select.Start, line.Inner);
        var words = text.Trim(start, Math.Max(select.End, line.Inner));
        if (words.IsEmpty) return new Typed([new TextEdit(Span.At(start), "[]()")], Span.At(start + 1));
        return new Typed([new TextEdit(Span.At(words.Start), "["), new TextEdit(Span.At(words.End), "]()")], Span.At(words.End + 3));
    }

    /// <summary>把选中的几段换成 <paramref name="style"/> 说的。都已经是了就换回正文。</summary>
    private Typed? SetBlock(BlockStyle style, Span select, int level = 0)
    {
        var (first, last) = (LineAt(select.Start), LineAt(select.End));
        var lines = new List<int>();
        for (var at = first; at <= last; at++)
        {
            var line = this[at];
            if (!line.IsVerbatim && !line.IsTable && line.Kind is not PaintKind.Rule && !(line.IsBlank && first != last)) lines.Add(at);
        }
        if (lines.Count == 0) return null;
        var isOn = lines.TrueForAll(at => IsAlready(this[at], style, level));
        if (style == BlockStyle.Quote) return SetQuote(lines[0], lines[^1], isOn, select);
        var (edits, number) = (new List<TextEdit>(), 0);
        foreach (var at in lines)
        {
            var range = SignOf(this[at]);
            number++;
            var sign = isOn ? "" : style switch
            {
                BlockStyle.Heading => new string('#', Math.Clamp(level, 1, 6)) + " ",
                BlockStyle.Dots => "- ",
                BlockStyle.Numbers => number.ToString(CultureInfo.InvariantCulture) + ". ",
                BlockStyle.Tasks => "- [ ] ",
                _ => "",
            };
            if (text.Text(range) != sign) edits.Add(new TextEdit(range, sign));
        }
        return Typed.Keeping(edits, select);
    }

    /// <summary>这一行开头表示它是什么的记号：<c>## </c>、<c>- </c>、<c>1. </c>、<c>- [ ] </c>。</summary>
    private Span SignOf(in LineView line)
    {
        if (line.Bullet is { } bullet) return bullet.Range;
        var level = line.IsHeading ? text.Run('#', line.Inner) : 0;
        return new Span(line.Inner, level == 0 ? line.Inner : text.SkipBlanks(line.Inner + level, line.Tail));
    }

    private static bool IsAlready(in LineView line, BlockStyle style, int level) => style switch
    {
        BlockStyle.Heading => line.Kind is PaintKind.Heading heading && heading.Level == level,
        BlockStyle.Dots => line.Row.Bullet?.Kind is BulletKind.Dot,
        BlockStyle.Numbers => line.Row.Bullet?.Kind is BulletKind.Number,
        BlockStyle.Tasks => line.Row.Bullet?.Kind is BulletKind.Task,
        BlockStyle.Quote => line.Quote > 0,
        _ => false,
    };

    /// <summary>引用要连着中间的空行一起加，不然会断成几块。</summary>
    private Typed SetQuote(int first, int last, bool isOn, Span select)
    {
        var edits = new List<TextEdit>();
        for (var at = first; at <= last; at++)
        {
            var line = this[at];
            if (!isOn) edits.Add(new TextEdit(Span.At(line.Start), line.IsBlank && first != last ? ">" : "> "));
            else if (text.Find('>', line.Start, line.Inner) is >= 0 and var sign)
            {
                var isSpaced = sign + 1 < line.Inner && Ascii.IsBlank(text[sign + 1]);
                edits.Add(new TextEdit(new Span(sign, sign + (isSpaced ? 2 : 1)), ""));
            }
        }
        return Typed.Keeping(edits, select);
    }

    /// <summary>点了任务前面的方框。</summary>
    private Typed? Check(int place)
    {
        if (this[LineAt(place)].Bullet?.Kind is not BulletKind.Task task) return null;
        return new Typed([new TextEdit(new Span(task.Mark, task.Mark + 1), task.IsDone ? " " : "x")], Span.At(place));
    }

    /// <summary>把 <paramref name="block"/> 单独放成一段：图片、手写、表格都这么放。光标停在它后面的新一段。</summary>
    /// <param name="inside">光标停在里面第几个字，不说就是后面。</param>
    private Typed Insert(string block, Span select, int? inside)
    {
        var at = LineAt(select.End);
        var line = this[at];
        var (range, above) = (new Span(line.Start, line.Tail), "");
        if (line.IsBlank && line.Quote == 0)
        {
            // 空着的一行直接用掉，否则放到这一段后面。
            if (at > 0 && !this[at - 1].IsBlank) above = Newline;
        }
        else (range, above) = (Span.At(LastOfBlock(at)), Newline + Newline);
        // 光标自己占一段，前后都隔开：挨着图片写，图片就不再单独成段了。
        var below = LineAt(range.End) + 1;
        var words = above + block + Newline + Newline;
        var isApart = below >= Count || this[below].IsBlank;
        return new Typed([new TextEdit(range, isApart ? words : words + Newline)], Span.At(range.Start + (inside is { } own ? above.Length + own : words.Length)));
    }

    /// <summary>光标所在的一段、一张表、一个代码块、整个列表，到哪里结束。</summary>
    private int LastOfBlock(int at)
    {
        var last = this[at];
        var isVerbatim = last.IsVerbatim;
        for (var next = at + 1; next < Count; next++)
        {
            var line = this[next];
            var isInside = line.Level > 0 || line.Quote > 0;
            if (!isInside && (line.IsBlank ? !(last.IsVerbatim && isVerbatim) : last.IsBlank)) break;
            last = line;
        }
        return last.Tail;
    }
}
