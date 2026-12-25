using Markio.Text;

namespace Markio.Chat;

/// <summary>找能回答一句话的几段。</summary>
public delegate Task<Sought> Seeking(string question, int most, Scope? scope);

/// <summary>把带着的几样读出来，洗之前的。</summary>
internal delegate Task<IReadOnlyList<Shown>> Fetching(IReadOnlyList<Carry> with);

/// <summary>带着的不在了、没有记下来，这一问一个字也没有发。话直接给人看。</summary>
internal sealed class Unsent(string message) : Exception(message)
{
    public static Unsent Untold() => new("这一问当时带的是什么没有记下来，重新带上再问");

    public static Unsent Empty(Carry one) => new($"带着的“{one.Name}”里没有笔记了，没有发");
}

/// <summary>给它看的一篇，或者人选中的一段，洗之前的。</summary>
/// <param name="IsChosen">人选中的。前面整篇给过的也再给一遍，不然不知道问的是哪一段。</param>
/// <param name="IsWashed">存着的是洗过的那一份，原样已经没有了。</param>
/// <param name="Left">那一份当时就没给全，少了多少字。</param>
internal sealed record Shown(string Name, string Text, Span Range, bool IsChosen = false, bool IsWashed = false, int Left = 0);

/// <summary>问之前把要给它看的备齐：整篇的读出来，要找的先找几段编上号，都洗过、都不超过装得下的。</summary>
/// <param name="Given">空的是什么都没带。</param>
/// <param name="Left">没给它看的字数。</param>
/// <param name="Hidden">没发出去几处。</param>
/// <param name="Chosen">人选中的字，洗过的，和没给它看的字数。没选就是空的。</param>
internal sealed record Gathered(Cleaned Given, int Left, int Hidden, IReadOnlyList<Cite> Cites, (string Text, int Left)? Chosen = null)
{
    /// <summary>一次最多给几段。</summary>
    private const int MostParts = 12;

    /// <summary>编了号的段落前面交代的。</summary>
    private const string Rule = "下面是从笔记里找出来的段落，前面编了号。回答只根据它们，每句话后面写上根据的是哪一段，写成 [3] 这样，一句话根据几段就写几个。它们没说到的就直说笔记里没写，不要编。";

    /// <summary>一篇前面写上是哪一篇。</summary>
    public static string Head(string name) => $"【{name}】\n";

    /// <summary>再长也装不下，从头看这么多个字符就够了。</summary>
    public static long Most(int room) => Math.Max(0L, room) * 8 + 64;

    /// <summary>说好了只在这里面找。</summary>
    public static Scope? ScopeOf(IReadOnlyList<Carry> with, IReadOnlyList<DocCard> tagged)
    {
        var sought = with.Where(one => one.IsSought).ToList();
        if (sought.Count == 0 || sought.Exists(one => one.Kind == CarryKind.All)) return null;
        // 只有一个文件夹的照文件夹，几样混着的列出是哪几篇。
        return sought is [{ Kind: CarryKind.Folder, Place: { } place, Path: { } path }] ? new Scope.InFolder(place, path) : new Scope.InDocs([.. tagged.Select(card => card.Id)]);
    }

    /// <summary>自己翻的时候能翻哪里：带着文件夹、标签的，是那里面的和一起带着的那几篇；别的是整个库。</summary>
    /// <exception cref="Unsent">说好的那里已经没有笔记了。</exception>
    public static async Task<Scope?> ReachOf(ILibrary library, IReadOnlyList<Carry> with)
    {
        var tagged = await Within(library, with).ConfigureAwait(false);
        if (ScopeOf(with, tagged) is not { } scope) return null;
        var own = with.Where(one => !one.IsSought).Select(one => one.Doc).OfType<DocId>().ToList();
        return own.Count == 0 ? scope : new Scope.InDocs([.. tagged.Select(card => card.Id).Union(own)]);
    }

    /// <summary>几个文件夹、标签一共是哪几篇。</summary>
    /// <exception cref="Unsent">有一处一篇都没有了。不能悄悄当成没带。</exception>
    public static async Task<IReadOnlyList<DocCard>> Within(ILibrary library, IReadOnlyList<Carry> with)
    {
        var all = new List<DocCard>();
        foreach (var one in with)
        {
            List<DocCard> own;
            if (one.Kind == CarryKind.Tag) own = [.. await library.Docs(one.Path ?? one.Name).ConfigureAwait(false)];
            else if (one is { Kind: CarryKind.Folder, Place: { } place }) own = [.. (await library.Docs().ConfigureAwait(false)).Where(card => new Where(card.Place, card.Path).IsInside(new Where(place, one.Path ?? "")))];
            else continue;
            all.AddRange(own.Count > 0 ? own : throw Unsent.Empty(one));
        }
        return [.. all.DistinctBy(card => card.Id)];
    }

    /// <summary>洗过、放得下的那些，和没给它看的字数。</summary>
    private static (Cleaned Kept, int Left) Fitted(Shown one, int room)
    {
        var (_, text, range, _, isWashed, missing) = one;
        if (isWashed) return Budget.Fit(Cleaned.Stored(text, text), room) is var (all, less) ? (all, less + missing) : default;
        // 几十兆的日志不用整个洗一遍，反正装不下。断在一行的末尾，写到一半的密码单看认不出来。
        var cut = (int)Math.Min(range.End, range.Start + Most(room));
        cut = cut < range.End && text.IndexOf('\n', cut, range.End - cut) is >= 0 and var stop ? stop : range.End;
        var (kept, left) = Budget.Fit(Cleaned.Of(cut < range.End ? text[..cut] : text, range with { End = cut }), room);
        return (kept, left + Budget.Count(text.AsSpan(cut, range.End - cut)));
    }

    /// <summary>选中的字洗一份能存的。原样不存。</summary>
    public static Carry Washed(Carry one, int room)
    {
        if (one is not { Kind: CarryKind.Chosen, Whole: { } whole, Sent: null }) return one;
        var (kept, left) = Fitted(new Shown("", whole, one.Range), room);
        return one with { Sent = kept.Text, Left = left };
    }

    /// <param name="seek">怎么找。</param>
    /// <param name="question">照它去找。</param>
    /// <param name="before">上一句问的。这一句自己找不到几段的，连着上一句再找：“那岩茶呢”单看不知道在问什么。</param>
    /// <param name="texts">整篇给它看的，洗之前的。选中的只给那一段。</param>
    /// <param name="first">编号从几起。一次对话里不重复，后面的回答还能指回前面的段落。</param>
    /// <param name="isSeeking">让它自己翻笔记的，不先替它找。</param>
    public static async Task<Gathered> Of(ILibrary library, Seeking seek, string question, string? before, IReadOnlyList<Shown> texts, IReadOnlyList<Carry> with, int room, int first, bool isSeeking, CancellationToken cancel)
    {
        var (all, cites, left, hidden, chosen) = (new List<Cleaned>(), new List<Cite>(), 0, 0, ((string, int)?)null);
        foreach (var one in texts)
        {
            cancel.ThrowIfCancellationRequested();
            var (kept, more) = Fitted(one, room);
            if (one.IsChosen) chosen = (kept.Text, more);
            (left, hidden, room) = (left + more, hidden + kept.Count, room - Budget.Size(kept));
            if (kept.Text.Trim().Length > 0) all.Add(Cleaned.Of(Head(one.Name)) + kept);
        }
        if (!isSeeking && with.Any(one => one.IsSought))
        {
            var scope = ScopeOf(with, await Within(library, with).ConfigureAwait(false));
            var found = (await seek(question, MostParts, scope).ConfigureAwait(false)).Found.ToList();
            if (found.Count < 3 && before is not null) found = [.. found.Concat((await seek($"{before} {question}", MostParts, scope).ConfigureAwait(false)).Found).DistinctBy(one => (one.Card.Id, one.Range)).Take(MostParts)];
            var parts = new List<Cleaned>();
            foreach (var one in found)
            {
                var number = first + cites.Count;
                var words = Cleaned.Of($"[{number}] {one.Card.Name}{(one.Section.Length > 0 ? $" › {one.Section}" : "")}\n") + one.Given;
                if (Budget.Size(words) > room) break;
                (room, hidden) = (room - Budget.Size(words), hidden + words.Count);
                parts.Add(words);
                cites.Add(new Cite(number, one.Card.Id, one.Card.Place, one.Card.Path, one.Card.Name, one.Section, one.Range.Start, one.Range.End) { Opening = Cleaned.Stored(one.Text, one.Sent).Head(Cite.MostOpening).Text });
            }
            if (parts.Count > 0) all.Add(Cleaned.Of(Rule + "\n\n") + Cleaned.Join("\n\n", parts));
        }
        return new Gathered(Cleaned.Join("\n\n", all), left, hidden, cites, chosen);
    }
}
