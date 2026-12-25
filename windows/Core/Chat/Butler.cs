using System.Text.Json.Nodes;
using Markio.Text;

namespace Markio.Chat;

/// <summary>
/// 替模型翻笔记的那只手。只读的当场去翻；要改的只记成一张单子（<see cref="Proposals"/>），人点了才写。
/// 给回去的都洗过，一共不超过 <paramref name="room"/> 那么多。
/// </summary>
/// <param name="reads">只给读的。给别的软件用的时候是真。</param>
/// <param name="scope">只许在这几篇、这个文件夹里翻。空的是全部。</param>
/// <param name="seek">怎么找。不说就照字面的，什么都不往外发。</param>
/// <param name="home">新建的先放进这个来源。不说就照 <paramref name="scope"/>。</param>
public sealed class Butler(ILibrary library, int room, bool reads = false, Scope? scope = null, Seeking? seek = null, PlaceId? home = null)
{
    /// <summary>一次读这么多，长的分几次。</summary>
    private const int MostRead = 8_000;
    private const int MostListed = 200;

    private readonly List<Proposal> proposals = [];

    /// <summary>提过改动的那几篇，改过以后会是什么样。接着提的照它来，后一处才对得上。</summary>
    private readonly Dictionary<DocId, string> drafts = [];
    private int spent;

    public IReadOnlyList<Proposal> Proposals => proposals;

    /// <summary>上回提过、人还没点的。这回照改过以后的样子接着提，不重提。</summary>
    private readonly List<Proposal> before = [];

    /// <summary>接着上回往下翻。</summary>
    public async Task Recall(IEnumerable<Proposal> waiting)
    {
        before.AddRange(waiting);
        var ids = (await Cards().ConfigureAwait(false)).GroupBy(card => (card.Place, card.Path)).ToDictionary(same => same.Key, same => same.First().Id);
        foreach (var one in before.Where(one => one.Kind != ProposalKind.Create))
        {
            if (!ids.TryGetValue((one.Place, one.Path), out var id)) continue;
            try
            {
                if (one.Applied(await Text(id).ConfigureAwait(false)) is { } next) drafts[id] = next;
            }
            catch (Trouble)
            {
                // 打不开的，真要改的时候会说。
            }
        }
    }

    /// <summary>做完的一次。</summary>
    /// <param name="Step">界面上写的一句：找了什么，读了哪一篇。</param>
    public sealed record Deed(Cleaned Text, bool IsError, string Step);

    private sealed class Wrong(string message) : Exception(message);

    public async Task<Deed> Run(string name, JsonObject input, CancellationToken cancel = default)
    {
        var step = name;
        try
        {
            if (Shared.Tools.FirstOrDefault(tool => tool.Name == name) is not { } own || reads && own.Writes) throw new Wrong($"没有 {name} 这个工具");
            foreach (var (key, _) in input) if (own.Input["properties"]?[key] is null) throw new Wrong($"{name} 没有 {key} 这个参数");
            var (words, said) = await Do(name, input, cancel).ConfigureAwait(false);
            step = said;
            // 剩下一丁点的，给半句话还不如说够了。
            var rest = room - spent;
            var (kept, left) = Budget.Fit(words, rest < 200 && Budget.Size(words) > rest ? 0 : rest);
            spent += Budget.Size(kept);
            if (left > 0) kept += Cleaned.Of(kept.Text.Length == 0 ? "读过的已经够多了，装不下更多。就用读到的回答。" : $"\n（后面还有 {left} 字装不下了，就用读到的回答。）");
            return new Deed(kept, false, step);
        }
        catch (Exception error) when (error is Wrong or Trouble)
        {
            return new Deed(Cleaned.Of(error.Message), true, step);
        }
    }

    private Task<(Cleaned Words, string Step)> Do(string name, JsonObject input, CancellationToken cancel) => name switch
    {
        "search_notes" => Search(Need(input, "query"), May(input, "folder"), May(input, "tag"), cancel),
        "read_note" => Read(Need(input, "path"), Number(input, "from") ?? 1),
        "list_notes" => List(May(input, "folder")),
        "list_tags" => Tags(cancel),
        "list_tasks" => Tasks(May(input, "folder"), cancel),
        "edit_note" => Edit(Need(input, "path"), Need(input, "old"), May(input, "new") ?? ""),
        "append_note" => Append(Need(input, "path"), Need(input, "text")),
        "create_note" => Create(Need(input, "path"), May(input, "text") ?? ""),
        _ => throw new Wrong($"没有 {name} 这个工具"),
    };

    private static string? May(JsonObject input, string key) => input[key] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static string Need(JsonObject input, string key) => May(input, key) is { Length: > 0 } text ? text : throw new Wrong($"少了 {key}");

    /// <summary>有的模型把数字写成一串字。</summary>
    private static int? Number(JsonObject input, string key) => input[key] is JsonValue value ? value.TryGetValue(out int number) ? number : value.TryGetValue(out double wide) ? (int)wide : int.TryParse(May(input, key), out number) ? number : null : null;

    // 哪一篇、哪个文件夹

    private async Task<IReadOnlyList<DocCard>> Cards()
    {
        var all = (await library.Docs().ConfigureAwait(false)).Where(card => card.Original is null);
        return [.. scope switch
        {
            Scope.InPlace it => all.Where(card => card.Place == it.Place),
            Scope.InFolder it => all.Where(card => new Where(card.Place, card.Path).IsInside(new Where(it.Place, it.Path))),
            Scope.InDocs it => it.Docs.ToHashSet() is var ids ? all.Where(card => ids.Contains(card.Id)) : [],
            _ => all,
        }];
    }

    /// <summary>几处来源里有同一个位置的，前面写上来源的名字才分得清。</summary>
    private async Task<Func<DocCard, string>> Names(IReadOnlyList<DocCard> cards)
    {
        var places = (await library.Places().ConfigureAwait(false)).ToDictionary(place => place.Id, place => place.Name);
        var twice = cards.GroupBy(card => card.Path, Paths.It).Where(same => same.Count() > 1).Select(same => same.Key).ToHashSet(Paths.It);
        return card => twice.Contains(card.Path) && places.TryGetValue(card.Place, out var name) ? $"{name}/{card.Path}" : card.Path;
    }

    /// <summary>模型说的位置多半照着给过它的写，也有写成双链的、不带扩展名的。</summary>
    private async Task<(DocCard Card, string Name)> Find(string path)
    {
        var goal = Bare(path);
        var cards = await Cards().ConfigureAwait(false);
        var name = await Names(cards).ConfigureAwait(false);
        var all = cards.Where(card => Paths.Same(name(card), goal) || Paths.Same(name(card), goal + ".md")).ToList();
        if (all.Count == 0) all = [.. cards.Where(card => Paths.Same(card.Path, goal) || Paths.Same(card.Path, goal + ".md"))];
        if (all.Count == 0) all = [.. cards.Where(card => Paths.Same(Paths.Stem(card.Path), Paths.Stem(goal)) || Paths.Same(card.Name, goal))];
        if (all.Count == 1) return (all[0], name(all[0]));
        if (all.Count > 1) throw new Wrong($"有好几篇都叫这个：{string.Join("、", all.Take(8).Select(name))}");
        var near = cards.Where(card => card.Path.Contains(Paths.Stem(goal), StringComparison.OrdinalIgnoreCase)).Take(5).Select(name).ToList();
        throw new Wrong($"没有 {goal} 这一篇" + (near.Count > 0 ? $"，像的有：{string.Join("、", near)}" : ""));
    }

    private static string Bare(string path) => path.Trim().TrimStart('[').TrimEnd(']').Split('#')[0].Split('|')[0].Replace('\\', '/').Trim('/', ' ');

    /// <summary>这个文件夹里的，哪一层都算。</summary>
    private async Task<IReadOnlyList<DocCard>> Inside(string? folder, IReadOnlyList<DocCard> cards)
    {
        if (Bare(folder ?? "") is not { Length: > 0 } goal) return cards;
        var places = await library.Places().ConfigureAwait(false);
        var found = cards.Where(card => new Where(card.Place, card.Path).IsInside(new Where(card.Place, goal))).ToList();
        // 说的也可能是来源的名字。
        if (found.Count == 0 && places.FirstOrDefault(place => Paths.Same(place.Name, goal.Split('/')[0])) is { } own)
        {
            var rest = goal.Contains('/') ? goal[(goal.IndexOf('/') + 1)..] : "";
            found = [.. cards.Where(card => card.Place == own.Id && new Where(card.Place, card.Path).IsInside(new Where(card.Place, rest)))];
        }
        return found.Count > 0 ? found : throw new Wrong($"没有 {goal} 这个文件夹，或者里面没有笔记");
    }

    private async Task<string> Text(DocId id) => drafts.TryGetValue(id, out var draft) ? draft : (await library.Open(id, isQuiet: true).ConfigureAwait(false)).Text;

    private static int LineOf(string text, int at) => text.AsSpan(0, Math.Clamp(at, 0, text.Length)).Count('\n') + 1;

    // 读

    private async Task<(Cleaned, string)> Search(string query, string? folder, string? tag, CancellationToken cancel)
    {
        var step = $"找“{query}”";
        var cards = await Inside(folder, await Cards().ConfigureAwait(false)).ConfigureAwait(false);
        if (tag?.Trim('#', ' ') is { Length: > 0 } name)
        {
            var tagged = (await library.Docs(name).ConfigureAwait(false)).Select(card => card.Id).ToHashSet();
            cards = [.. cards.Where(card => tagged.Contains(card.Id))];
        }
        var within = new Scope.InDocs([.. cards.Select(card => card.Id)]);
        var found = (await (seek ?? ((words, most, where) => library.Ask(words, most, where)))(query, 12, within).ConfigureAwait(false)).Found;
        // 按字面打分一段都没有的，照平常的搜索再找一回：打的可能就是一个词、一截编号。
        if (found.Count == 0)
        {
            var ids = cards.Select(card => card.Id).ToHashSet();
            found = [.. (await library.Search(query, 30).ConfigureAwait(false)).Where(one => ids.Contains(one.Card.Id)).Select(one => one.Passage).OfType<Passage>().Take(12)];
        }
        if (found.Count == 0) return (Cleaned.Of("没有找到。换一种说法，或者换几个词再找。"), step);
        var names = await Names(await Cards().ConfigureAwait(false)).ConfigureAwait(false);
        var output = new List<Cleaned>();
        foreach (var one in found)
        {
            cancel.ThrowIfCancellationRequested();
            var line = LineOf(await Text(one.Card.Id).ConfigureAwait(false), one.Range.Start);
            output.Add(Cleaned.Of($"{names(one.Card)}{(one.Section.Length > 0 ? $" › {one.Section}" : "")}（第 {line} 行）\n") + one.Given);
        }
        return (Cleaned.Join("\n\n", output), step);
    }

    private async Task<(Cleaned, string)> Read(string path, int from)
    {
        var (card, name) = await Find(path).ConfigureAwait(false);
        var text = await Text(card.Id).ConfigureAwait(false);
        var starts = new LineIndex(text);
        if (from > starts.Count) return (Cleaned.Of($"这一篇一共 {starts.Count} 行。"), $"读 {name}");
        var (first, last) = (Math.Max(0, from - 1), Math.Max(0, from - 1));
        var size = 0;
        while (last < starts.Count && (last == first || size + Budget.Size(text.AsSpan(starts.Start(last), LineEnd(last) - starts.Start(last))) <= MostRead)) size += Budget.Size(text.AsSpan(starts.Start(last), LineEnd(last++) - starts.Start(last - 1)));
        // 从账号块、私钥中间接着读的，整篇一起看才认得出来。
        var words = Cleaned.Of(text, new Span(starts.Start(first), LineEnd(last - 1)));
        return (last < starts.Count ? words + Cleaned.Of($"\n（到第 {last} 行，一共 {starts.Count} 行。接着读用 from={last + 1}。）") : words.Text.Length > 0 ? words : Cleaned.Of("（空的）"), $"读 {name}");

        int LineEnd(int line) => line + 1 < starts.Count ? starts.Start(line + 1) : text.Length;
    }

    private async Task<(Cleaned, string)> List(string? folder)
    {
        var goal = Bare(folder ?? "");
        var step = goal.Length > 0 ? $"看 {goal} 里有什么" : "看有哪些笔记";
        var cards = await Inside(goal, await Cards().ConfigureAwait(false)).ConfigureAwait(false);
        var names = await Names(await Cards().ConfigureAwait(false)).ConfigureAwait(false);
        // 说的是来源的名字时，位置里没有它。
        var depth = goal.Length > 0 && cards.All(card => new Where(card.Place, card.Path).IsInside(new Where(card.Place, goal))) ? goal.Split('/').Length : goal.Length > 0 ? goal.Split('/').Length - 1 : 0;
        var folders = cards.Select(card => card.Path.Split('/')).Where(parts => parts.Length > depth + 1).GroupBy(parts => string.Join('/', parts[..(depth + 1)]), Paths.It).Select(same => $"{same.Key}/（{same.Count()} 篇）").Order(Paths.Sorting).ToList();
        var files = cards.Where(card => card.Path.Count(it => it == '/') == depth).Select(names).Order(Paths.Sorting).ToList();
        return (Listed([.. folders, .. files], "个"), step);
    }

    private static Cleaned Listed(List<string> all, string unit) => Cleaned.Of(all.Count == 0 ? "什么都没有。" : string.Join('\n', all.Take(MostListed)) + (all.Count > MostListed ? $"\n还有 {all.Count - MostListed} {unit}没列。" : ""));

    /// <summary>说好了只在一处翻的，外面有哪些标签、各有几篇也不说。</summary>
    private async Task<(Cleaned, string)> Tags(CancellationToken cancel)
    {
        var tags = await library.Tags().ConfigureAwait(false);
        if (scope is not null)
        {
            var (ids, own) = ((await Cards().ConfigureAwait(false)).Select(card => card.Id).ToHashSet(), new List<TagCount>());
            foreach (var tag in tags)
            {
                cancel.ThrowIfCancellationRequested();
                if ((await library.Docs(tag.Name).ConfigureAwait(false)).Count(card => ids.Contains(card.Id)) is > 0 and var count) own.Add(tag with { Count = count });
            }
            tags = [.. own.OrderByDescending(tag => tag.Count)];
        }
        return (Listed([.. tags.Select(tag => $"{tag.Name} {tag.Count}")], "个"), "看有哪些标签");
    }

    private async Task<(Cleaned, string)> Tasks(string? folder, CancellationToken cancel)
    {
        var cards = await Inside(folder, await Cards().ConfigureAwait(false)).ConfigureAwait(false);
        var ids = cards.Select(card => card.Id).ToHashSet();
        var names = await Names(await Cards().ConfigureAwait(false)).ConfigureAwait(false);
        var todos = (await library.Todos().ConfigureAwait(false)).Where(todo => ids.Contains(todo.Card.Id)).ToList();
        var output = new List<string>();
        foreach (var same in todos.Take(MostListed).GroupBy(todo => todo.Card.Id))
        {
            cancel.ThrowIfCancellationRequested();
            var text = await Text(same.Key).ConfigureAwait(false);
            output.AddRange(same.Select(todo => $"{names(todo.Card)} 第 {LineOf(text, todo.Mark)} 行：{todo.Text}"));
        }
        if (todos.Count > MostListed) output.Add($"还有 {todos.Count - MostListed} 件没列。");
        return (Cleaned.Of(output.Count == 0 ? "没有没做完的待办。" : string.Join('\n', output)), "看待办");
    }

    // 提议

    private static readonly Cleaned Noted = Cleaned.Of("记下了，等人点头才会写进去。");

    /// <summary>占位的那几个字不是真的内容，写进笔记就把原来的密钥弄没了。</summary>
    private static void Refuse(params ReadOnlySpan<string> texts)
    {
        foreach (var text in texts) if (Cleaned.HasMarks(text)) throw new Wrong("“没有发送”那几处是占位的，不能写进笔记。改不带它的那一小段");
    }

    private async Task Writable(DocCard card, string name)
    {
        if ((await library.Places().ConfigureAwait(false)).FirstOrDefault(place => place.Id == card.Place)?.IsReadOnly != false) throw new Wrong($"{name} 所在的地方只看不改");
    }

    private async Task<(Cleaned, string)> Edit(string path, string old, string now)
    {
        Refuse(old, now);
        var (card, name) = await Find(path).ConfigureAwait(false);
        await Writable(card, name).ConfigureAwait(false);
        var text = await Text(card.Id).ConfigureAwait(false);
        if (text.Contains("\r\n") && !old.Contains('\r')) (old, now) = (old.Replace("\n", "\r\n"), now.Replace("\r\n", "\n").Replace("\n", "\r\n"));
        var one = new Proposal(Guid.NewGuid(), ProposalKind.Edit, card.Place, card.Path, old, now);
        if (!text.Contains(old, StringComparison.Ordinal)) throw new Wrong($"{name} 里没有这段文字。先读一遍，照原文一字不差地写 old");
        if (one.Applied(text) is not { } next) throw new Wrong($"{name} 里有好几处一样的。old 多带几个前后的字");
        if (next == text) throw new Wrong("old 和 new 一样");
        (drafts[card.Id], var step) = (next, $"提议改 {name}");
        proposals.Add(one);
        return (Noted, step);
    }

    private async Task<(Cleaned, string)> Append(string path, string text)
    {
        Refuse(text);
        var (card, name) = await Find(path).ConfigureAwait(false);
        await Writable(card, name).ConfigureAwait(false);
        var one = new Proposal(Guid.NewGuid(), ProposalKind.Append, card.Place, card.Path, "", text);
        drafts[card.Id] = one.Applied(await Text(card.Id).ConfigureAwait(false))!;
        proposals.Add(one);
        return (Noted, $"提议在 {name} 末尾加一段");
    }

    private async Task<(Cleaned, string)> Create(string path, string text)
    {
        Refuse(text);
        var goal = Bare(path);
        var places = (await library.Places().ConfigureAwait(false)).Where(place => !place.IsReadOnly).ToList();
        if (places.Count == 0) throw new Wrong("没有能写的地方");
        // 前面写着来源名字的，就放在那里。
        var own = goal.Contains('/') ? places.FirstOrDefault(place => Paths.Same(place.Name, goal[..goal.IndexOf('/')])) : null;
        if (own is not null) goal = goal[(goal.IndexOf('/') + 1)..];
        var near = home ?? scope switch { Scope.InPlace it => it.Place, Scope.InFolder it => it.Place, _ => null };
        var place = own ?? places.FirstOrDefault(it => it.Id == near) ?? places[0];
        if (!Paths.IsDoc(goal)) goal += ".md";
        if (!Paths.IsSound(goal)) throw new Wrong($"{goal} 不能当名字");
        var cards = await library.Docs().ConfigureAwait(false);
        if (cards.Any(card => card.Place == place.Id && Paths.Same(card.Path, goal)) || before.Concat(proposals).Any(one => one.Kind == ProposalKind.Create && one.Place == place.Id && Paths.Same(one.Path, goal))) throw new Wrong($"已经有 {goal} 了，换个名字，或者改那一篇");
        proposals.Add(new Proposal(Guid.NewGuid(), ProposalKind.Create, place.Id, goal, "", text));
        return (Noted, $"提议新建 {goal}");
    }
}
