using System.Globalization;
using System.Text;
using static Markio.Text.Ascii;

namespace Markio.Text;

/// <summary><see cref="LineTool"/> 的一次。</summary>
internal sealed class LineWork
{
    /// <param name="End">不含换行符。</param>
    private readonly record struct Line(int Start, int End, int Next);

    /// <param name="Edits">改哪里，从前往后排。</param>
    /// <param name="Carets">改完以后的光标。</param>
    public sealed record Work(List<TextEdit> Edits, List<Span> Carets);

    private readonly Units text;
    private readonly List<Span> carets;
    private readonly CancellationToken cancel;
    private int seen;

    /// <summary>碰到的行，挨着的在一起。</summary>
    private readonly List<List<Line>> blocks = [];

    /// <summary>没选中，对整篇做的。</summary>
    private readonly bool isAll;

    public LineWork(Units text, List<Span> carets, bool isWhole, CancellationToken cancel)
    {
        (this.text, this.carets, this.cancel) = (text, carets, cancel);
        isAll = isWhole && carets.TrueForAll(it => it.IsEmpty);
        foreach (var start in Carets.Touched(isAll ? [new Span(0, text.Count)] : [.. carets], text))
        {
            if (start >= text.Count) continue;
            var line = LineFrom(start);
            if (blocks is [.., [.., { Next: var next }] last] && next == start) last.Add(line);
            else blocks.Add([line]);
        }
    }

    private Line LineFrom(int start)
    {
        var end = text.LineEnd(start);
        return new Line(start, end, text.AfterNewline(end));
    }

    /// <summary>停在这几行里的光标。</summary>
    private IEnumerable<Span> Own(List<Line> block)
    {
        var (from, to) = (Finder.FirstPast(carets, it => it.Start >= block[0].Start), Finder.FirstPast(carets, it => it.Start > block[^1].End));
        return carets.GetRange(from, to - from);
    }

    /// <summary>停在篇末空行上的，哪一行里都没有它。</summary>
    private Span? Idle => carets is [.., var last] && last.Start > (blocks.Count > 0 ? blocks[^1][^1].End : -1) ? last : null;

    private IEnumerable<Line> Lines => blocks.SelectMany(it => it);

    /// <summary>几十万行的中途不要了就停。</summary>
    private void Breathe()
    {
        if (++seen % 4096 == 0) cancel.ThrowIfCancellationRequested();
    }

    /// <summary>一样一样地做。</summary>
    private List<TextEdit> Each(IEnumerable<Line> lines, Func<Line, IEnumerable<TextEdit>> work)
    {
        var edits = new List<TextEdit>();
        foreach (var line in lines)
        {
            Breathe();
            edits.AddRange(work(line));
        }
        return edits;
    }

    /// <summary>去掉两头的空白，全是空白的停在行首。</summary>
    private Span Words(Line line) => text.TrimWhite(line.Start, line.End) is { IsEmpty: false } words ? words : Span.At(line.Start);

    public Work? Run(LineTool tool, string? language)
    {
        switch (tool)
        {
            case LineTool.MoveUp: return Moved(isDown: false);
            case LineTool.MoveDown: return Moved(isDown: true);
            case LineTool.Duplicate: return Duplicated();
            case LineTool.Delete: return Deleted();
            case LineTool.Join: return Joined();
            case LineTool.Keep: return Trailing(Others());
            case LineTool.Sort or LineTool.SortDown:
                var whole = text.Text(0, text.Count).AsMemory();
                var order = new LetterOrder(Lines.Select(it => (ReadOnlyMemory<char>)whole[it.Start..it.End]));
                return Sorted((one, other) => Compare(one, other, order), tool == LineTool.SortDown);
            case LineTool.SortNumber or LineTool.SortNumberDown: return SortedBy(Number, tool == LineTool.SortNumberDown);
            case LineTool.SortLength or LineTool.SortLengthDown: return SortedBy(it => Length(it), tool == LineTool.SortLengthDown);
            case LineTool.Reverse: return Arranged(blocks.ConvertAll(it => Enumerable.Range(0, it.Count).Reverse().ToArray()));
            case LineTool.Unique:
                return Kept(_ =>
                {
                    var known = new HashSet<string>(StringComparer.Ordinal);
                    return line => known.Add(text.Text(line.Start, line.End));
                });
            case LineTool.DropBlank: return Kept(_ => line => !text.IsWhite(line.Start, line.End));
            case LineTool.Trim:
                return Trailing(Each(Lines, line => Words(line).End is var end && end < line.End ? [new TextEdit(new Span(end, line.End), "")] : []));
            case LineTool.Upper: return Lettered(it => Cased(it, isUpper: true));
            case LineTool.Lower: return Lettered(it => Cased(it, isUpper: false));
            case LineTool.Title: return Lettered(Titled);
            case LineTool.TabsToSpaces: return Trailing(Each(Lines, Spaces));
            case LineTool.SpacesToTabs: return Trailing(Each(Lines, Tabs));
            case LineTool.Comment: return Commented(language);
            default: throw new ArgumentOutOfRangeException(nameof(tool));
        }
    }

    /// <summary>光标跟着原来的字走。</summary>
    private Work Trailing(List<TextEdit> edits)
    {
        var trail = new Trail(edits);
        return new Work(edits, carets.ConvertAll(trail.Place));
    }

    // 换地方

    /// <summary>这几行按 <paramref name="order"/> 重新排，每个位置上的换行符不动。给出新的文字和每一行新的开头。</summary>
    private (string Text, int[] Starts) Laid(List<Line> lines, int[] order)
    {
        var (output, starts) = (new StringBuilder(lines[^1].Next - lines[0].Start), new int[order.Length]);
        for (var place = 0; place < order.Length; place++)
        {
            starts[place] = output.Length;
            output.Append(text.Slice(lines[order[place]].Start, lines[order[place]].End));
            if (place + 1 < order.Length) output.Append(text.Slice(lines[place].End, lines[place].Next));
        }
        return (output.ToString(), starts);
    }

    /// <summary>几行整个和上一行、下一行换位置，光标跟着走。</summary>
    private Work Moved(bool isDown)
    {
        var (edits, output) = (new List<TextEdit>(), new List<Span>());
        foreach (var block in blocks)
        {
            var other = isDown
                ? block[^1].Next < text.Count ? LineFrom(block[^1].Next) : (Line?)null
                : block[0].Start > 0 ? LineFrom(text.LineStart(text.Before(block[0].Start))) : null;
            if (other is not { } neighbor)
            {
                output.AddRange(Own(block));
                continue;
            }
            List<Line> lines = isDown ? [.. block, neighbor] : [neighbor, .. block];
            int[] order = isDown ? [block.Count, .. Enumerable.Range(0, block.Count)] : [.. Enumerable.Range(1, block.Count), 0];
            var ((with, starts), start) = (Laid(lines, order), lines[0].Start);
            edits.Add(new TextEdit(new Span(start, lines[^1].End), with));
            output.AddRange(Own(block).Select(it => new Span(Place(it.Start), Place(it.End))));

            // 光标在原来的第几行，去找这一行现在在哪里。
            int Place(int at)
            {
                if (at >= block[^1].Next && at > block[^1].End) return start + (isDown ? with.Length + lines[^1].Next - lines[^1].End : starts[block.Count]);
                var line = Math.Max(0, Finder.FirstPast(block, it => it.Start > at) - 1);
                return start + starts[isDown ? line + 1 : line] + at - block[line].Start;
            }
        }
        if (Idle is { } idle) output.Add(idle);
        return new Work(edits, output);
    }

    /// <summary>重新排过的几段。选中的整行选着，没选中的光标还在第几行第几个字。</summary>
    private Work Arranged(List<int[]> orders)
    {
        var (edits, output) = (new List<TextEdit>(), isAll ? carets : blocks.ConvertAll(it => new Span(it[0].Start, it[^1].End)));
        for (var index = 0; index < blocks.Count; index++)
        {
            var (block, order) = (blocks[index], orders[index]);
            if (order.Index().All(it => it.Index == it.Item)) continue;
            var (range, (with, starts)) = (new Span(block[0].Start, block[^1].End), Laid(block, order));
            if (isAll)
            {
                output = carets.ConvertAll(caret =>
                {
                    var line = Math.Max(0, Finder.FirstPast(block, it => it.Start > caret.Start) - 1);
                    var now = block[order[line]];
                    return Span.At(range.Start + starts[line] + text.Floor(now.Start + Math.Min(caret.Start - block[line].Start, now.End - now.Start)) - now.Start);
                });
            }
            if (!text.Slice(range.Start, range.End).SequenceEqual(with)) edits.Add(new TextEdit(range, with));
        }
        return new Work(edits, output);
    }

    // 排序

    /// <summary>一样的照原来的先后。<paramref name="isDown"/> 的只是反过来比，一样的还是照原来的先后。</summary>
    private Work Sorted(Func<Line, Line, int> compare, bool isDown) => Arranged(blocks.ConvertAll(block =>
    {
        var order = Enumerable.Range(0, block.Count).ToArray();
        try
        {
            Array.Sort(order, (one, other) =>
            {
                Breathe();
                var less = compare(block[one], block[other]);
                return less == 0 ? one - other : isDown ? -less : less;
            });
        }
        catch (InvalidOperationException error) when (error.InnerException is OperationCanceledException stopped)
        {
            throw stopped;
        }
        return order;
    }));

    /// <summary>按每行算出来的一个数排，没有数的放最后。</summary>
    private Work SortedBy(Func<Line, double?> value, bool isDown)
    {
        var values = new Dictionary<int, double>();
        foreach (var line in Lines)
        {
            Breathe();
            if (value(line) is { } one) values.Add(line.Start, one);
        }
        return Sorted((one, other) => (values.TryGetValue(one.Start, out var a), values.TryGetValue(other.Start, out var b)) switch
        {
            (true, true) => isDown ? b.CompareTo(a) : a.CompareTo(b),
            (false, false) => 0,
            (var has, _) => has ? -1 : 1,
        }, isDown: false);
    }

    private int Compare(Line one, Line other, LetterOrder order)
    {
        var a = text.Slice(one.Start, one.End);
        var b = text.Slice(other.Start, other.End);
        for (var at = a.CommonPrefixLength(b); at < Math.Min(a.Length, b.Length); at++)
        {
            if (a[at] != b[at] && order[a[at]] - order[b[at]] is not 0 and var less) return less;
        }
        // 只差大小写的，大写在前。
        return a.Length != b.Length ? a.Length - b.Length : a.SequenceCompareTo(b);
    }

    /// <summary>这一行头一个数。挨在字后面的横线不是负号，汉字后面的也不是。</summary>
    private double? Number(Line line)
    {
        var at = line.Start;
        while (at < line.End && !IsDigit(text[at])) at++;
        if (at == line.End) return null;
        var (start, sign) = (at, at - 1);
        var before = sign > line.Start ? text.CodeBefore(sign) : ' ';
        var isMinus = sign >= line.Start && text[sign] == '-' && !Letter.IsWordy(before) && !Letter.IsHanOrKana(before);
        while (at < line.End && IsDigit(text[at])) at++;
        if (at + 1 < line.End && text[at] == '.' && IsDigit(text[at + 1]))
        {
            at++;
            while (at < line.End && IsDigit(text[at])) at++;
        }
        var number = double.Parse(text.Slice(start, at), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
        return isMinus ? -number : number;
    }

    /// <summary>看上去有几个字。</summary>
    private double Length(Line line)
    {
        var count = 0;
        for (var at = line.Start; at < line.End; at = text.After(at)) count++;
        return count;
    }

    // 增减

    private Work Duplicated()
    {
        var (edits, output, shift, newline) = (new List<TextEdit>(), new List<Span>(), 0, text.Newline);
        foreach (var block in blocks)
        {
            var last = block[^1];
            var (hasNewline, copy) = (last.Next > last.End, text.Text(block[0].Start, last.Next));
            if (!hasNewline) copy = newline + copy;
            edits.Add(new TextEdit(Span.At(last.Next), copy));
            // 光标到新的那几行上。
            shift += copy.Length;
            output.AddRange(Own(block).Select(it => it.Shifted(shift)));
        }
        if (Idle is { } idle) output.Add(idle.Shifted(shift));
        return new Work(edits, output);
    }

    private Work Deleted()
    {
        // 最后一行自己没有换行符，就把上一行的去掉。
        var edits = blocks.ConvertAll(it => new TextEdit(new Span(it[^1].Next == it[^1].End && it[0].Start > 0 ? text.Before(it[0].Start) : it[0].Start, it[^1].Next), ""));
        var (trail, idle) = (new Trail(edits), Idle);
        return new Work(edits, carets.ConvertAll(caret =>
        {
            if (caret == idle) return Span.At(trail.Place(caret.End));
            // 留在同一列：下面那一行，没有就上面那一行。
            var block = blocks[Finder.FirstPast(blocks, it => it[0].Start > caret.Start) - 1];
            var (last, at) = (block[^1], Math.Min(caret.End, block[^1].End));
            var start = last.Next > last.End ? last.Next : block[0].Start > 0 ? text.LineStart(text.Before(block[0].Start)) : text.Count;
            return Span.At(trail.Place(text.PlaceOf(text.Column(at, text.LineStart(at)), start, text.LineEnd(start))));
        }));
    }

    /// <summary>没碰到的那几行都去掉。</summary>
    private List<TextEdit> Others()
    {
        if (blocks.Count == 0) return [];
        var (edits, from, last) = (new List<TextEdit>(), 0, blocks[^1][^1]);
        foreach (var block in blocks)
        {
            if (block[0].Start > from) edits.Add(new TextEdit(new Span(from, block[0].Start), ""));
            from = block[^1].Next;
        }
        // 末尾去掉的几行，最后一行没有换行符的话，留下的那一行也不要有。
        var rest = new Span(IsNewline(text[text.Count - 1]) ? last.Next : last.End, text.Count);
        if (!rest.IsEmpty) edits.Add(new TextEdit(rest, ""));
        return edits;
    }

    /// <summary>只留下说要的几行。</summary>
    /// <param name="pick">一段给一个，一行一行地问。</param>
    private Work Kept(Func<List<Line>, Func<Line, bool>> pick)
    {
        var (edits, ends) = (new List<TextEdit>(), new List<int?>());
        foreach (var block in blocks)
        {
            var (keeps, gone, end) = (pick(block), (int?)null, (int?)null);
            foreach (var line in block)
            {
                Breathe();
                if (!keeps(line))
                {
                    gone ??= line.Start;
                    continue;
                }
                if (gone is { } start) edits.Add(new TextEdit(new Span(start, line.Start), ""));
                (gone, end) = (null, line.End);
            }
            // 末尾去掉的几行，最后一行没有换行符的话，留下的那一行也不要有。
            if (gone is { } from) edits.Add(new TextEdit(new Span(block[^1].Next == block[^1].End ? end ?? from : from, block[^1].Next), ""));
            ends.Add(end);
        }
        var trail = new Trail(edits);
        if (isAll) return new Work(edits, carets.ConvertAll(it => Span.At(trail.Place(it.Start))));
        return new Work(edits, [.. blocks.Zip(ends, (block, end) =>
        {
            var start = trail.Place(block[0].Start);
            return new Span(start, end is { } last ? Math.Max(start, trail.Place(last)) : start);
        })]);
    }

    private Work Joined()
    {
        var (edits, junctions) = (new List<TextEdit>(), new Dictionary<int, int>());
        foreach (var block in blocks)
        {
            var lines = block;
            if (block.Count == 1)
            {
                if (block[0].Next >= text.Count) continue;
                lines = [block[0], LineFrom(block[0].Next)];
            }
            var end = Words(lines[0]).End;
            if (block.Count == 1) junctions[block[0].Start] = end;
            foreach (var line in lines.Skip(1))
            {
                var words = Words(line);
                if (words.IsEmpty) continue;
                var isTight = end == lines[0].Start || Letter.JoinsWithoutSpace(text.CodeBefore(end)) && Letter.JoinsWithoutSpace(text.Code(words.Start));
                edits.Add(new TextEdit(new Span(end, words.Start), isTight ? "" : " "));
                end = words.End;
            }
            if (end < lines[^1].End) edits.Add(new TextEdit(new Span(end, lines[^1].End), ""));
        }
        var trail = new Trail(edits);
        // 没选中的，光标停在接缝那里。
        return new Work(edits, carets.ConvertAll(it => it.IsEmpty && junctions.TryGetValue(text.LineStart(it.Start), out var end) ? Span.At(trail.Place(end)) : trail.Place(it)));
    }

    // 改字

    /// <summary>大小写。选中的只改选中的字；没选中就一行行地改，光标还在那一行的第几个字。</summary>
    private Work Lettered(Func<Span, string> change)
    {
        var edits = new List<TextEdit>();
        foreach (var range in isAll ? Lines.Select(it => new Span(it.Start, it.End)) : carets.Where(it => !it.IsEmpty))
        {
            Breathe();
            var with = change(range);
            if (!text.Slice(range.Start, range.End).SequenceEqual(with)) edits.Add(new TextEdit(range, with));
        }
        var (trail, last, line) = (new Trail(edits), -1, text);
        return new Work(edits, carets.ConvertAll(caret =>
        {
            // 有选中的，没选中的那几个不在改动里，跟着原来的字走。
            if (!isAll) return trail.Place(caret);
            var start = text.LineStart(caret.Start);
            // 几个光标在同一行的，这一行只摆一次。
            if (start != last) (last, line) = (start, new Units(Changed(start, text.LineEnd(caret.Start))));
            return Span.At(trail.Place(start) + line.Floor(Math.Min(caret.Start - start, line.Count)));
        }));

        // 这一行改完是什么。
        string Changed(int from, int to)
        {
            var output = new StringBuilder(to - from);
            for (var next = Finder.FirstPast(edits, it => it.Range.Start >= from); next < edits.Count && edits[next].Range.End <= to; next++)
            {
                output.Append(text.Slice(from, edits[next].Range.Start)).Append(edits[next].Text);
                from = edits[next].Range.End;
            }
            return output.Append(text.Slice(from, to)).ToString();
        }
    }

    /// <summary>一个字一个字地变，不看前后，变成两个字的也照变。</summary>
    private string Cased(Span range, bool isUpper)
    {
        var words = text.Text(range);
        return isUpper ? Capitals.Upper(words) : Fold.Lower(words);
    }

    /// <summary>每个词的头一个字母大写，别的不动。<c>don't</c> 是一个词。</summary>
    private string Titled(Span range)
    {
        var (output, isInside, isAfterWord) = (new StringBuilder(range.Length), false, false);
        for (var at = range.Start; at < range.End;)
        {
            var code = text.Code(at);
            var (isWordy, letter) = (Letter.IsWordy(code), text.Text(at, at + Letter.Width(code)));
            output.Append(isWordy && !isInside ? Capitals.Title(letter) : letter);
            isInside = isWordy || isAfterWord && code is '\'' or '’';
            isAfterWord = isWordy;
            at += letter.Length;
        }
        return output.ToString();
    }

    private IEnumerable<TextEdit> Spaces(Line line)
    {
        var (column, from) = (0, line.Start);
        while (text.Find('\t', from, line.End) is >= 0 and var at)
        {
            // 列数要从行首算起，前面几段的宽窄加在一起。
            column += text.Column(at, from);
            var width = Units.Tab - column % Units.Tab;
            yield return new TextEdit(new Span(at, at + 1), new string(' ', width));
            (column, from) = (column + width, at + 1);
        }
    }

    /// <summary>只换行首的，字中间的空格是对齐用的。</summary>
    private IEnumerable<TextEdit> Tabs(Line line)
    {
        var inner = text.SkipBlanks(line.Start, line.End);
        var width = text.Column(inner, line.Start);
        var with = new string('\t', width / Units.Tab) + new string(' ', width % Units.Tab);
        return text.Slice(line.Start, inner).SequenceEqual(with) ? [] : [new TextEdit(new Span(line.Start, inner), with)];
    }

    // 注释

    private Work? Commented(string? language)
    {
        if (new Source(language).Comment is not var (open, close)) return null;
        // 空行不加，也不看它。
        var lines = Lines.Where(it => !Words(it).IsEmpty).Select(it => new Span(text.SkipBlanks(it.Start, it.End), Words(it).End)).ToList();
        var isDone = lines.TrueForAll(it => Has(open, it.Start, it.End) && it.Length >= open.Length + close.Length && Has(close, it.End - close.Length, it.End));
        var margin = lines.Count > 0 ? lines.Min(it => it.Start - text.LineStart(it.Start)) : 0;
        var edits = new List<TextEdit>();
        foreach (var (from, to) in lines)
        {
            if (!isDone)
            {
                edits.Add(new TextEdit(Span.At(text.LineStart(from) + margin), open + " "));
                if (close.Length > 0) edits.Add(new TextEdit(Span.At(to), " " + close));
                continue;
            }
            var inner = from + open.Length;
            if (inner < to - close.Length && text[inner] == ' ') inner++;
            edits.Add(new TextEdit(new Span(from, inner), ""));
            if (close.Length == 0) continue;
            var outer = to - close.Length;
            if (outer > inner && text[outer - 1] == ' ') outer--;
            edits.Add(new TextEdit(new Span(outer, to), ""));
        }
        return Trailing(edits);

        bool Has(string sign, int at, int end) => at + sign.Length <= end && text.Slice(at, at + sign.Length).SequenceEqual(sign);
    }
}
