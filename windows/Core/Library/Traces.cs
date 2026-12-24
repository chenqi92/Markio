using System.Text;
using Markio.Text;

namespace Markio;

/// <summary>从文字上看出来：我写过去的还在不在，断在哪里，从哪一版合起。</summary>
/// <remarks>拿不准的都往“没写成”那边算：最多是同一句话出现两遍，认错了却会丢掉一句。</remarks>
internal static class Traces
{
    /// <summary>合并从哪里算起。</summary>
    public abstract record Start
    {
        /// <summary>两边都有过的一版。</summary>
        public sealed record Agreed(string Hash) : Start;

        /// <summary>我写过去的被盖掉了，对方是从这一版改起的，空的是从没有改起。</summary>
        public sealed record Overrun(string? Hash) : Start;

        /// <summary>我上次没传完，那边可能只剩前半截，还可能被人接着改过。</summary>
        public sealed record Unfinished(string? Hash) : Start;

        public sealed record Nowhere : Start;
    }

    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// 我从 <paramref name="before"/> 改到 <paramref name="mine"/> 新写的每一行，在 <paramref name="theirs"/> 里是不是一字不差地都在，而且一样多。
    /// </summary>
    /// <remarks>差一个字也不算：“第〔1〕段”和“第〔9〕段”、“买 2 盒”和“买 3 盒”都是两件事。</remarks>
    public static bool IsThere(string before, string mine, string theirs)
    {
        var all = Lines(mine);
        var written = Merge.Changes(Lines(before), all).SelectMany(change => all[change.New.Start..change.New.End]).Where(line => !Merge.IsBlank(line)).ToHashSet(Paths.It);
        if (written.Count == 0) return true;
        var (own, there) = (Count(all), Count(Lines(theirs)));
        return written.All(line => there.GetValueOrDefault(line) >= own.GetValueOrDefault(line));
    }

    /// <summary>
    /// 我新写的，在 <paramref name="theirs"/> 里少了哪几行，各少几处。别处接着我那一行往下写的不算少：我写的一个字还在。
    /// </summary>
    public static Dictionary<string, int> Missing(string before, string mine, string theirs)
    {
        var (old, all) = (Count(Lines(before)), Lines(theirs));
        var (there, grown) = (Count(all), new Grown(all.Where(line => !old.ContainsKey(line)), least: 5));
        var missing = Paths.Table<int>();
        foreach (var (line, own) in Count(Lines(mine)))
        {
            if (own <= old.GetValueOrDefault(line) || Merge.IsBlank(line) || there.GetValueOrDefault(line) >= own || grown.CountFrom(line) >= own) continue;
            missing[line] = own - there.GetValueOrDefault(line);
        }
        return missing;
    }

    /// <summary>有没有一模一样的一行。</summary>
    public static bool Holds(string text, string line) => Lines(text).Contains(line, Paths.It);

    /// <summary>
    /// 哪些行是在另一行的后面或者前面接着写出来的。按头尾几个字分好组，几千行对几千行也不慢。
    /// </summary>
    private sealed class Grown
    {
        private readonly int least;
        private readonly Dictionary<string, List<string>> heads = Paths.Table<List<string>>(), tails = Paths.Table<List<string>>();

        /// <param name="least">不到这么多字的不算：太短的在别处碰巧就能对上。</param>
        public Grown(IEnumerable<string> lines, int least)
        {
            this.least = least;
            foreach (var line in lines)
            {
                if (Ends(line) is not var (head, tail)) continue;
                Add(heads, head, line);
                Add(tails, tail, line);
            }

            static void Add(Dictionary<string, List<string>> table, string key, string line)
            {
                if (table.TryGetValue(key, out var same)) same.Add(line);
                else table.Add(key, [line]);
            }
        }

        private (string Head, string Tail)? Ends(string line)
        {
            if (line.Length < least) return null;
            var letters = Graphemes.Split(line).ToList();
            return letters.Count < least ? null : (string.Concat(letters[..least]), string.Concat(letters[^least..]));
        }

        public int CountFrom(string line)
        {
            if (Ends(line) is not var (head, tail)) return 0;
            var after = heads.GetValueOrDefault(head)?.Count(longer => longer.StartsWith(line, StringComparison.Ordinal)) ?? 0;
            return after + (tails.GetValueOrDefault(tail)?.Count(longer => !Paths.Same(longer, line) && longer.EndsWith(line, StringComparison.Ordinal)) ?? 0);
        }
    }

    /// <summary>没等到回音的那一次写成了没有：新写的都在，而且对方那份离我写的更近。</summary>
    public static bool Landed(string before, string mine, string theirs) => IsThere(before, mine, theirs) && Distance(mine, theirs) < Distance(before, theirs);

    private static List<string> Lines(string text) => Merge.Lines(text.Contains('\r') ? text.Replace("\r\n", "\n", StringComparison.Ordinal) : text);

    private static Dictionary<string, int> Count(List<string> lines)
    {
        var count = Paths.Table<int>();
        foreach (var line in lines) count[line] = count.GetValueOrDefault(line) + 1;
        return count;
    }

    private static int Distance(string one, string other) =>
        Merge.Changes(Lines(one), Lines(other)).Sum(change => change.Old.End - change.Old.Start + change.New.End - change.New.Start);

    /// <summary>照 <paramref name="start"/> 合，合不上是空的。<paramref name="before"/> 是起点的原文。</summary>
    public static string? Weave(Start start, string? before, string mine, string theirs)
    {
        switch (start)
        {
            // 起点的原文没留下，就当各写各的。
            case Start.Agreed:
                return Merge.Text(before, mine, theirs);
            case Start.Overrun:
                return Merge.Text(before ?? "", Additions(before ?? "", mine, theirs), theirs);
            case Start.Unfinished:
                // 少掉的不能当成是别人删的，只拿两边都还有的当起点。
                var whole = Mended(Lines(mine), Lines(theirs));
                return Merge.Text(string.Join('\n', Merge.Kept(Lines(before ?? ""), whole)), mine, string.Join('\n', whole));
            default:
                return Merge.Text(null, mine, theirs);
        }
    }

    /// <summary>
    /// 只添不减，而且只添少了的。要是连带把对方的行换回我的，两台设备都以为自己被盖掉时，会来回换个没完。
    /// </summary>
    private static string Additions(string before, string mine, string theirs)
    {
        var (need, old, all) = (Missing(before, mine, theirs), Lines(before), Lines(mine));
        var (kept, at) = (new List<string>(), 0);
        foreach (var change in Merge.Changes(old, all))
        {
            var added = all[change.New.Start..change.New.End].FindAll(IsNeeded);
            var grown = new Grown(added, least: 1);
            kept.AddRange(old[at..change.Old.Start]);
            // 原来的那一行整个还在我改过的里面，才用我的换掉它。
            kept.AddRange(old[change.Old.Start..change.Old.End].Where(line => Merge.IsBlank(line) || grown.CountFrom(line) == 0));
            if (!added.TrueForAll(Merge.IsBlank)) kept.AddRange(added);
            at = change.Old.End;
        }
        return string.Join('\n', kept.Concat(old[at..]));

        bool IsNeeded(string line)
        {
            if (Merge.IsBlank(line)) return true;
            if (need.GetValueOrDefault(line) is not (> 0 and var left)) return false;
            need[line] = left - 1;
            return true;
        }
    }

    /// <summary>断在半路的那一行照我写的补完整，免得合出来一行整的、一行半截的。</summary>
    /// <remarks>别处接着往下写的话，它会夹在中间。开头一样的有好几行，先认上一行也对得上的。</remarks>
    public static List<string> Mended(List<string> mine, List<string> theirs)
    {
        var (known, there) = (Paths.Set(mine), Paths.Set(theirs));
        foreach (var (at, half) in theirs.Index())
        {
            if (half.Length == 0 || known.Contains(half)) continue;
            var whole = Enumerable.Range(0, mine.Count).Where(one => mine[one].StartsWith(half, StringComparison.Ordinal) && !there.Contains(mine[one])).ToList();
            if (whole.Count == 0) continue;
            var follows = whole.Find(one => at > 0 && one > 0 && Paths.Same(mine[one - 1], theirs[at - 1]));
            return [.. theirs[..at], mine[follows > 0 ? follows : whole[0]], .. theirs[(at + 1)..]];
        }
        return theirs;
    }

    /// <summary>像不像只传了前半截：结尾的几行没了，剩下的最后一行又断在半路。</summary>
    public static bool LooksCut(byte[]? before, byte[] theirs)
    {
        var now = Plain(theirs);
        // 断在一个字的中间，一看就知道。
        if (now is null && IsInsideWord(theirs)) return true;
        if (before is null or []) return false;
        if (theirs.Length == 0) return true;
        if (now is null || Plain(before) is not { } old) return false;
        var (oldLines, newLines) = (Lines(old), Lines(now));
        var (last, ending) = (newLines[^1], oldLines.FindLast(line => !Merge.IsBlank(line)));
        if (last.Length == 0 || ending is null) return false;
        var isBroken = oldLines[^1].Length == 0 || oldLines.Exists(line => !Paths.Same(line, last) && line.StartsWith(last, StringComparison.Ordinal));
        return isBroken && !newLines.Exists(line => Paths.Same(line, ending));
    }

    private static string? Plain(ReadOnlySpan<byte> data)
    {
        try
        {
            return Strict.GetString(data);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    private static bool IsInsideWord(byte[] data)
    {
        for (var cut = 1; cut <= 3 && cut < data.Length; cut++)
        {
            if (data[^cut] >= 0xc0 && Plain(data.AsSpan(0, data.Length - cut)) is not null) return true;
        }
        return false;
    }
}
