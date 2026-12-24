using Markio.Text;

namespace Markio.Chat;

/// <summary>找能回答一句话的几段。</summary>
public delegate Task<Sought> Seeking(string question, int most, Scope? scope);

/// <summary>问之前把要给它看的备齐：整篇的读出来，要找的先找几段编上号，都洗过、都不超过装得下的。</summary>
/// <param name="Given">空的是什么都没带。</param>
/// <param name="Left">没给它看的字数。</param>
/// <param name="Hidden">没发出去几处。</param>
internal sealed record Gathered(Cleaned Given, int Left, int Hidden, IReadOnlyList<Cite> Cites)
{
    /// <summary>一次最多给几段。</summary>
    private const int MostParts = 12;

    /// <summary>编了号的段落前面交代的。</summary>
    private const string Rule = "下面是从笔记里找出来的段落，前面编了号。回答只根据它们，每句话后面写上根据的是哪一段，写成 [3] 这样，一句话根据几段就写几个。它们没说到的就直说笔记里没写，不要编。";

    /// <summary>说好了只在这里面找。</summary>
    public static Scope? ScopeOf(IReadOnlyList<Carry> with, IReadOnlyList<DocCard> tagged)
    {
        var sought = with.Where(one => one.IsSought).ToList();
        if (sought.Count == 0 || sought.Exists(one => one.Kind == CarryKind.All)) return null;
        // 只有一个文件夹的照文件夹，几样混着的列出是哪几篇。
        return sought is [{ Kind: CarryKind.Folder, Place: { } place, Path: { } path }] ? new Scope.InFolder(place, path) : new Scope.InDocs([.. tagged.Select(card => card.Id)]);
    }

    /// <summary>几个文件夹、标签一共是哪几篇。</summary>
    public static async Task<IReadOnlyList<DocCard>> Within(ILibrary library, IReadOnlyList<Carry> with)
    {
        var all = new List<DocCard>();
        foreach (var one in with)
        {
            if (one.Kind == CarryKind.Tag) all.AddRange(await library.Docs(one.Path ?? one.Name).ConfigureAwait(false));
            else if (one is { Kind: CarryKind.Folder, Place: { } place }) all.AddRange((await library.Docs().ConfigureAwait(false)).Where(card => new Where(card.Place, card.Path).IsInside(new Where(place, one.Path ?? ""))));
        }
        return [.. all.DistinctBy(card => card.Id)];
    }

    /// <param name="seek">怎么找。</param>
    /// <param name="question">照它去找。</param>
    /// <param name="before">上一句问的。这一句自己找不到几段的，连着上一句再找：“那岩茶呢”单看不知道在问什么。</param>
    /// <param name="texts">整篇给它看的，洗之前的。选中的只给那一段。</param>
    /// <param name="first">编号从几起。一次对话里不重复，后面的回答还能指回前面的段落。</param>
    /// <param name="isSeeking">让它自己翻笔记的，不先替它找。</param>
    public static async Task<Gathered> Of(ILibrary library, Seeking seek, string question, string? before, IReadOnlyList<(string Name, string Text, Span Range)> texts, IReadOnlyList<Carry> with, int room, int first, bool isSeeking, CancellationToken cancel)
    {
        var (all, cites, left, hidden) = (new List<Cleaned>(), new List<Cite>(), 0, 0);
        foreach (var (name, text, range) in texts)
        {
            cancel.ThrowIfCancellationRequested();
            // 几十兆的日志不用整个洗一遍，反正装不下。
            var cut = Math.Min(range.End, range.Start + (int)Math.Min(int.MaxValue / 2, Math.Max(0L, room) * 8 + 64));
            var (kept, more) = Budget.Fit(Cleaned.Of(cut < range.End ? text[..cut] : text, range with { End = cut }), room);
            more += Budget.Count(text.AsSpan(cut, range.End - cut));
            (left, hidden, room) = (left + more, hidden + kept.Count, room - Budget.Size(kept));
            if (kept.Text.Trim().Length > 0) all.Add(Cleaned.Of($"【{name}】\n") + kept);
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
                var words = Cleaned.Of($"[{number}] {one.Card.Name}{(one.Section.Length > 0 ? $" › {one.Section}" : "")}\n{one.Text}");
                if (Budget.Size(words) > room) break;
                (room, hidden) = (room - Budget.Size(words), hidden + words.Count);
                parts.Add(words);
                cites.Add(new Cite(number, one.Card.Id, one.Card.Place, one.Card.Path, one.Card.Name, one.Section, one.Range.Start, one.Range.End));
            }
            if (parts.Count > 0) all.Add(Cleaned.Of(Rule + "\n\n") + Cleaned.Join("\n\n", parts));
        }
        return new Gathered(Cleaned.Join("\n\n", all), left, hidden, cites);
    }
}
