using System.Text.RegularExpressions;

namespace Markio.Text;

/// <summary>人写的正则，照几端说好的规矩在一篇里找。</summary>
/// <remarks>
/// .NET 的正则一个位置一个位置地看，也只认 <c>\n</c> 是换行，所以先由 <see cref="PatternWriter"/> 改写一遍。来回试得太多的，能换成不回头的
/// 那种引擎就换，换不了就从找到的最后一处往后，一行一行地找，还不行的那一行跳过。
/// </remarks>
internal sealed class Pattern
{
    /// <summary>试这么久还没有下文，就换个办法。</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(500);

    /// <summary>一行一行找的时候，一行最多这么久。</summary>
    private static readonly TimeSpan Line = TimeSpan.FromMilliseconds(100);

    /// <summary>有这么多字的，取消的时候不等手上那一下试完。</summary>
    private const int Long = 1 << 20;

    private const string Unknown = "这个正则写得不对";

    private readonly Query query;

    /// <summary>有没有占两个位置的字，写法不一样。多数文字里没有，用短的那种快得多。</summary>
    private readonly PatternWriter plain, wide;
    private readonly Lazy<Regex> plainly, widely;

    public Pattern(Query query)
    {
        this.query = query;
        (plain, wide) = (new PatternWriter(query.Words, seesPairs: false), new PatternWriter(query.Words, seesPairs: true));
        // 先照原样试，写错的在这里就报出来，免得和外面加的括号正好凑成一对。
        Compiled(plain.Text, Patience);
        plainly = new Lazy<Regex>(() => Compiled(Whole(plain.Text), Patience));
        widely = new Lazy<Regex>(() => Compiled(Whole(wide.Text), Patience));
    }

    private string Whole(string words) => query.IsWholeWord ? $"{PatternWriter.Edge}(?:{words}){PatternWriter.Edge}" : words;

    private Regex Compiled(string words, TimeSpan patience, RegexOptions more = RegexOptions.None)
    {
        try
        {
            return new Regex(words, RegexOptions.CultureInvariant | (query.IsCaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase) | more, patience);
        }
        catch (ArgumentException)
        {
            throw new QueryException(Unknown);
        }
    }

    public void Find(string text, Span range, int most, List<Hit> hits, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (range.Length < Long || !cancel.CanBeCanceled)
        {
            Seek(text, range, most, hits, cancel);
            return;
        }
        // 引擎试到一半停不下来，走开不等它，到了时候它自己会停。
        var found = new List<Hit>(hits);
        Task.Run(() => Seek(text, range, most, found, cancel), cancel).WaitAsync(cancel).GetAwaiter().GetResult();
        hits.Clear();
        hits.AddRange(found);
    }

    private void Seek(string text, Span range, int most, List<Hit> hits, CancellationToken cancel)
    {
        var hasPairs = text.AsSpan(range.Start, range.Length).ContainsAnyInRange('\uD800', '\uDFFF');
        var regex = hasPairs ? widely.Value : plainly.Value;
        // 字多的本来就要久一点。
        var patience = Patience + TimeSpan.FromSeconds(range.Length / 4_000_000.0);
        if (range.Length > Long / 4) regex = Compiled(regex.ToString(), patience);
        if (Scan(regex, text, range, most, hits, cancel)) return;
        var rest = range with { Start = Math.Max(range.Start, hits.Count > 0 ? hits[^1].Range.End : 0) };
        if (Linear(hasPairs ? wide : plain, text, patience * 10) is { } linear && Scan(linear, text, rest, most, hits, cancel)) return;
        regex = Compiled(regex.ToString(), Line);
        var units = new Units(text);
        for (var at = Math.Max(rest.Start, hits.Count > 0 ? hits[^1].Range.End : 0); at < range.End && hits.Count < most;)
        {
            var next = units.LineAfter(units.LineEnd(at)) ?? text.Length;
            Scan(regex, text, new Span(at, Math.Min(next, range.End)), most, hits, cancel);
            at = next;
        }
    }

    /// <summary>不回头的那种引擎，再难的写法也只看一遍。看前看后、引用前面一组的它不会，那就是空的。</summary>
    private Regex? Linear(PatternWriter writer, string text, TimeSpan patience)
    {
        if (query.IsWholeWord || writer.Linear is not { } words || text.Contains('\r')) return null;
        // 它自带的行首，在末尾那个空行上也算。
        if (writer.HasStart && text.EndsWith('\n')) return null;
        try
        {
            return new Regex(words, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking | (query.IsCaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase), patience);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>来回试得太多，到时候还没试完的是假。</summary>
    private bool Scan(Regex regex, string text, Span range, int most, List<Hit> hits, CancellationToken cancel)
    {
        try
        {
            for (var match = regex.Match(text, range.Start); match.Success; match = match.NextMatch())
            {
                cancel.ThrowIfCancellationRequested();
                if (match.Index > range.End) return true;
                if (match.Index + match.Length > range.End) return ScanInside(regex.ToString(), text, new Span(match.Index, range.End), most, hits, cancel);
                Add(match, 0, text, hits);
                if (hits.Count >= most) return true;
            }
            return true;
        }
        catch (RegexMatchTimeoutException)
        {
            cancel.ThrowIfCancellationRequested();
            return false;
        }
    }

    /// <summary>
    /// 对上的一处露出去了，不许它过界再试。后面的字还看得见，只拿前后几行来，不用为了一小段来回数整篇。
    /// </summary>
    private bool ScanInside(string words, string text, Span range, int most, List<Hit> hits, CancellationToken cancel)
    {
        var units = new Units(text);
        var start = units.LineStart(units.Before(units.LineStart(range.Start)));
        var end = units.LineEnd(range.End);
        // 再多几个字，不然下一行是空的，这里就被当成篇末了。
        var stop = Math.Min(text.Length, units.LineEnd(units.LineAfter(end) ?? end) + 3);
        var regex = Compiled($"(?:{words})(?=[\\s\\S]{{{stop - range.End}}})", Patience);
        var part = text[start..stop];
        for (var match = regex.Match(part, range.Start - start); match.Success; match = match.NextMatch())
        {
            cancel.ThrowIfCancellationRequested();
            Add(match, start, text, hits);
            if (hits.Count >= most) break;
        }
        return true;
    }

    private static void Add(Match match, int shift, string text, List<Hit> hits)
    {
        var range = Placed(match, shift);
        // 没有字的一处，前后两段都会找到；占两个位置的字中间也不算一处。
        if (range.IsEmpty && range.Start > 0 && range.Start < text.Length && char.IsSurrogatePair(text[range.Start - 1], text[range.Start])) return;
        if (hits.Count > 0 && hits[^1].Range == range) return;
        var groups = match.Groups.Count > 1 ? new Span?[match.Groups.Count - 1] : null;
        for (var at = 0; at < groups?.Length; at++) groups[at] = match.Groups[at + 1] is { Success: true } group ? Placed(group, shift) : null;
        hits.Add(new Hit(range, new Values<Span?>(groups)));
    }

    private static Span Placed(Capture found, int shift) => new(found.Index + shift, found.Index + found.Length + shift);
}
