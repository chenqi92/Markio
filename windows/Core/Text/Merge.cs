using System.Text;

namespace Markio.Text;

/// <summary>两边都改过的一篇合成一份。</summary>
public static class Merge
{
    private static readonly Fold.Comparer Comparer = Fold.Comparer.It;

    /// <summary>
    /// 合好的文字。空的是同一处改得不一样，合不到一起，两份都要留。
    /// </summary>
    /// <param name="start">分开之前的那一份。两边各自新建的没有。</param>
    public static string? Text(string? start, string mine, string theirs)
    {
        if (Fold.Same(mine, theirs)) return mine;
        var (own, their) = (new Plain(mine), new Plain(theirs));
        if (start is null) return Twins(own, their);
        var old = new Plain(start);
        if (Weave(old.Lines, own.Lines, their.Lines, touching: false, SettleLines) is not { } lines) return null;
        var text = string.Join('\n', lines);
        if ((own.IsOpen == old.IsOpen ? their : own).IsOpen && text.EndsWith('\n')) text = text[..^1];
        if (BreaksFrontMatter(text, own.Text, their.Text)) return null;
        // 换行符谁改过就听谁的，都改过听自己的。
        return (own.IsCrLf == old.IsCrLf ? their : own).Write(text);
    }

    /// <summary>没有共同的起点，多半出自同一个模板的才合：相同的行要过半。</summary>
    private static string? Twins(Plain mine, Plain theirs)
    {
        var smaller = Math.Min(CountSolid(mine.Lines), CountSolid(theirs.Lines));
        if (smaller == 0) return CountSolid(mine.Lines) == 0 ? theirs.Write(theirs.Text) : mine.Write(mine.Text);
        var shared = Kept(mine.Lines, theirs.Lines);
        return CountSolid(shared) * 2 > smaller ? Text(string.Join('\n', shared), mine.Text, theirs.Write(theirs.Text)) : null;
    }

    private static int CountSolid(List<string> lines) => lines.Count(line => !IsBlank(line));

    private static bool IsBlank(List<string> lines) => lines.TrueForAll(IsBlank);

    // 下面几个资料库也要用，它另外记着每一行是谁写的。

    internal static bool IsBlank(string line) => string.IsNullOrWhiteSpace(line);

    /// <summary>按行切开，不带换行符。末尾有换行的，最后多一个空的，拼回去才和原文一样。</summary>
    internal static List<string> Lines(string text) => [.. text.Split('\n')];

    /// <summary>重音合写、拆写的算同一项。</summary>
    internal static List<Difference.Change> Changes(IReadOnlyList<string> old, IReadOnlyList<string> now) => Difference.Between(old, now, Comparer);

    /// <summary><paramref name="lines"/> 里按顺序还留在 <paramref name="other"/> 里的那些。</summary>
    internal static List<string> Kept(List<string> lines, List<string> other)
    {
        var (output, at) = (new List<string>(), 0);
        foreach (var change in Changes(lines, other))
        {
            output.AddRange(lines[at..change.Old.Start]);
            at = change.Old.End;
        }
        output.AddRange(lines[at..]);
        return output;
    }

    /// <summary>换行符统一以后的一份。</summary>
    private sealed class Plain
    {
        public string Text { get; }

        /// <summary>最后总有一个空的，末行有没有换行都一样比，拼回去才和原文一样。</summary>
        public List<string> Lines { get; }

        /// <summary>末行没有换行。</summary>
        public bool IsOpen { get; }
        public bool IsCrLf { get; }

        public Plain(string raw)
        {
            var returns = raw.AsSpan().Count('\r');
            Text = returns == 0 ? raw : Words.Replace(raw, "\r\n", "\n");
            Lines = Merge.Lines(Text);
            IsCrLf = returns > 0 && returns * 2 > Lines.Count - 1;
            IsOpen = Lines[^1].Length > 0;
            if (IsOpen) Lines.Add("");
        }

        public string Write(string text) => IsCrLf ? Words.Replace(text, "\n", "\r\n") : text;
    }

    private delegate List<string>? Settle(List<string> old, List<string> mine, List<string> theirs);

    /// <summary>
    /// 按 <paramref name="old"/> 的顺序把两边的改动编到一起，碰上的交给 <paramref name="settle"/>。它也没办法就是空的。
    /// </summary>
    private static List<string>? Weave(List<string> old, List<string> mine, List<string> theirs, bool touching, Settle settle)
    {
        var left = new Queue<Difference.Change>(Changes(old, mine));
        var right = new Queue<Difference.Change>(Changes(old, theirs));
        var (output, at) = (new List<string>(), 0);
        while (left.Count > 0 || right.Count > 0)
        {
            var (ours, others) = (new List<Difference.Change>(), new List<Difference.Change>());
            var isLeft = right.Count == 0 || left.Count > 0 && !ComesBefore(right.Peek().Old, left.Peek().Old);
            var span = (isLeft ? left : right).Peek().Old;
            (isLeft ? ours : others).Add((isLeft ? left : right).Dequeue());
            output.AddRange(old[at..span.Start]);
            // 把真正碰上的都并进来。
            while (true)
            {
                if (left.TryPeek(out var next) && Meets(span, next.Old, touching)) ours.Add(left.Dequeue());
                else if (right.TryPeek(out next) && Meets(span, next.Old, touching)) others.Add(right.Dequeue());
                else break;
                span = new Span(span.Start, Math.Max(span.End, next.Old.End));
            }
            var (own, their) = (Side(old, mine, ours, span), Side(old, theirs, others, span));
            if (others.Count == 0 || own.SequenceEqual(their, Comparer)) output.AddRange(own);
            else if (ours.Count == 0) output.AddRange(their);
            else if (settle(old[span.Start..span.End], own, their) is { } settled) output.AddRange(settled);
            else return null;
            at = span.End;
        }
        output.AddRange(old[at..]);
        return output;
    }

    /// <summary>同一个地方，插入的排在改动前面。</summary>
    private static bool ComesBefore(Span a, Span b) => (a.Start, a.End).CompareTo((b.Start, b.End)) < 0;

    /// <summary>头尾相接不算碰上：任务列表里相邻两行各勾各的很常见。两边插在同一点算。</summary>
    private static bool Meets(Span a, Span b, bool touching)
    {
        if (touching) return a.Start <= b.End && b.Start <= a.End;
        if (a.IsEmpty && b.IsEmpty) return a.Start == b.Start;
        return a.Start < b.End && b.Start < a.End;
    }

    /// <summary>一边在 <paramref name="old"/> 的 <paramref name="span"/> 这一段上最后的样子。</summary>
    private static List<string> Side(List<string> old, List<string> now, List<Difference.Change> changes, Span span)
    {
        var (output, at) = (new List<string>(), span.Start);
        foreach (var change in changes)
        {
            output.AddRange(old[at..change.Old.Start]);
            output.AddRange(now[change.New.Start..change.New.End]);
            at = change.Old.End;
        }
        output.AddRange(old[at..span.End]);
        return output;
    }

    private static List<string>? SettleLines(List<string> old, List<string> mine, List<string> theirs)
    {
        // 一边删一边改，留下改过的。
        if (IsBlank(mine)) return theirs;
        if (IsBlank(theirs)) return mine;
        if (IsBlank(old)) return Both(mine, theirs);
        var (before, own, their) = (Pieces(string.Join('\n', old)), Pieces(string.Join('\n', mine)), Pieces(string.Join('\n', theirs)));
        // 改掉一大半的已经是另一句话，逐词拼出来不通。
        if (Kept(before, own).Count * 2 < before.Count || Kept(before, their).Count * 2 < before.Count) return null;
        return Weave(before, own, their, touching: true, SettleWords) is { } merged ? Lines(string.Concat(merged)) : null;
    }

    /// <summary>接在同一个词后面写的，一边正好包着另一边就用长的。</summary>
    private static List<string>? SettleWords(List<string> old, List<string> mine, List<string> theirs)
    {
        if (old.Count > 0) return null;
        var (shorter, longer) = theirs.Count <= mine.Count ? (theirs, mine) : (mine, theirs);
        return longer.Take(shorter.Count).SequenceEqual(shorter, Comparer) ? longer : null;
    }

    /// <summary>在同一处各加各的：一样的行留一遍，其余都留，对方的在前。</summary>
    private static List<string> Both(List<string> mine, List<string> theirs)
    {
        var (output, at) = (new List<string>(), 0);
        foreach (var change in Changes(theirs, mine))
        {
            output.AddRange(theirs[at..change.Old.End]);
            output.AddRange(mine[change.New.Start..change.New.End]);
            at = change.Old.End;
        }
        output.AddRange(theirs[at..]);
        return output;
    }

    /// <summary>字母数字连着的算一个词，其余一个字算一个。</summary>
    internal static List<string> Pieces(string text)
    {
        var (output, word) = (new List<string>(), new StringBuilder());
        foreach (var letter in Graphemes.Split(text))
        {
            if (letter.Length == 1 && Ascii.IsAlphanumeric(letter[0]))
            {
                word.Append(letter);
                continue;
            }
            EndWord();
            output.Add(letter);
        }
        EndWord();
        return output;

        void EndWord()
        {
            if (word.Length > 0) output.Add(word.ToString());
            word.Clear();
        }
    }

    /// <summary>两边各加了同一个键，逐行合会留下两个，属性就读不出来了。</summary>
    private static bool BreaksFrontMatter(string merged, string mine, string theirs)
    {
        const string fence = "---\n";
        var all = Keys(merged);
        if (Keys(mine) is not { } own || Keys(theirs) is not { } their)
        {
            // 只有一边有属性，另一边又不是空的，多半是一边加上、一边删掉，合完有没有都行，但不能只剩半截。
            return all is null && Words.Starts(merged, fence) && !(Words.Starts(mine, fence) && Words.Starts(theirs, fence));
        }
        if (all is null) return true;
        return IsSound(own) && IsSound(their) && !IsSound(all) || own.Intersect(their, Comparer).Except(all, Comparer).Any();
    }

    private static bool IsSound(List<string> keys) => keys.Distinct(Comparer).Count() == keys.Count;

    /// <summary>开头属性里最外一层的键。没有属性的是空的。</summary>
    private static List<string>? Keys(string text)
    {
        if (!Words.Starts(text, "---\n")) return null;
        var keys = new List<string>();
        foreach (var line in text.Split('\n').Skip(1))
        {
            if (line == "---") return keys;
            if (line.Length == 0 || Words.StartsWithAny(line, " \t#-") || Words.Find(line, ':') is not (>= 0 and var colon)) continue;
            keys.Add(line[..colon]);
        }
        return null;
    }
}
