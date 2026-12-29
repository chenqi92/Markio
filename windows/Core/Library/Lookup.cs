using Markio.Chat;
using Markio.Text;

namespace Markio;

/// <summary>从目录和索引里查。</summary>
internal sealed class Lookup(Sites sites, Keeper keeper)
{
    private Records Records => sites.Records;

    // 链接

    /// <summary>正文里写的目标对应哪个文件。</summary>
    public async Task<string?> Locate(string target, DocId from)
    {
        if (sites.LooseOf(from) is { } file) return await Task.Run(() => Links.Places(target, file.Name).FirstOrDefault(place => Paths.IsSound(place) && File.Exists(file.Near(place))));
        var row = Records.Shelf.Find(from) ?? throw Sites.Gone();
        if (target.Length == 0) return row.Path;
        // 多数是照着相对位置写的，直接去看一眼最快，也不用等名单。
        var spots = Links.Places(target, row.Path).Where(Paths.IsSound).ToList();
        // 没取下来的附件磁盘上没有，也算在那里：不然会认成别处同名的另一个。
        var ledger = sites.LedgerOf(row.Place);
        return await sites.FolderOf(row.Place).Run(folder => spots.Find(spot => IsThere(folder, spot) || ledger?.LaterAt(spot) is not null)) ?? (await Resolve(target, row)).FirstOrDefault();

        // 正文里写什么都有，放不下的名字当然也就没有。
        static bool IsThere(Folder folder, string spot)
        {
            try
            {
                return folder.Find(spot) is not null;
            }
            catch (Trouble)
            {
                return false;
            }
        }
    }

    /// <summary>正文里写的链接指向哪几篇，近的在前。</summary>
    public async Task<IReadOnlyList<DocCard>> Follow(string target, DocId from)
    {
        if (sites.LooseOf(from) is not null) return [];
        var row = Records.Shelf.Find(from) ?? throw Sites.Gone();
        var paths = await Resolve(target, row);
        return [.. paths.Select(path => Records.Shelf.Find(path, row.Place)).OfType<Shelf.Row>().Select(found => Records.Shelf.Card(found.Id)).OfType<DocCard>()];
    }

    private async Task<IReadOnlyList<string>> Resolve(string target, Shelf.Row row)
    {
        var found = Links.Resolve(target, row.Path, Records.Shelf.Links(row.Place));
        if (found.Count > 0 || sites.Site(row.Place).IsSurveyed) return found;
        // 刚打开应用，附件的名单还没有。
        await keeper.Surveyed(row.Place);
        return Links.Resolve(target, row.Path, Records.Shelf.Links(row.Place));
    }

    // 问索引

    /// <summary>
    /// 索引坏了会自己重新建，<paramref name="isWaiting"/> 是要等它建好再问一遍。查得久也不挡着别人开、存。
    /// </summary>
    public async Task<T> Ask<T>(Func<SearchIndex, T> work, bool isWaiting = false)
    {
        var index = Records.Index;
        try
        {
            var found = await Task.Run(() => work(index));
            if (!index.TakeEmptied()) return found;
        }
        catch (DatabaseFailure failure)
        {
            index.TakeEmptied();
            if (!isWaiting) throw Down(failure);
        }
        var surveys = sites.Places.ConvertAll(place => Quietly(keeper.Survey(place.Id)));
        if (isWaiting) await Task.WhenAll(surveys);
        try
        {
            return await Task.Run(() => work(index));
        }
        catch (DatabaseFailure failure)
        {
            throw Down(failure);
        }

        static Trouble Down(DatabaseFailure failure) => new(TroubleCode.Other, $"搜索暂时用不了：{failure.Message}", failure);
    }

    private static async Task Quietly(Task survey)
    {
        try
        {
            await survey;
        }
        catch (Trouble)
        {
            // 没看成的原因已经写在状态里。
        }
    }

    // 查

    public async Task<IReadOnlyList<Found>> Search(string query, int limit)
    {
        var hits = await Ask(index => index.Search(query, limit));
        var texts = new Dictionary<DocId, string?>();
        var output = new List<Found>();
        foreach (var hit in hits)
        {
            if (Records.Shelf.Card(hit.Doc) is not { } card) continue;
            if (hit.Block is not { } block)
            {
                output.Add(new Found(card, card.Excerpt, [], null));
                continue;
            }
            Span? exact;
            if (block.Lead is { } lead && block.Marks.Count > 0)
            {
                var first = block.Marks.OrderBy(it => it.Start).First();
                exact = new Span(block.Range.Start + lead + first.Start, block.Range.Start + lead + first.End);
            }
            else
            {
                if (!texts.TryGetValue(card.Id, out var raw)) texts[card.Id] = raw = await ReadDocText(card);
                exact = raw is null ? null : ExactMatchRange(raw, block, query);
            }
            output.Add(FoundIn(card, block, block.Range, exact));
        }
        return output;
    }

    private async Task<string?> ReadDocText(DocCard card)
    {
        try
        {
            var raw = await sites.FolderOf(card.Place).Run(folder => folder.Read(card.Path));
            return Reading.TryDecode(raw)?.Text ?? System.Text.Encoding.UTF8.GetString(raw);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>在原文 <paramref name="block"/> 这一段里找出命中词本身的精确 UTF-16 范围（跨过行内星号、下划线等标记）。</summary>
    private static Span? ExactMatchRange(string raw, SearchIndex.Passage block, string query)
    {
        var from = Math.Clamp(block.Range.Start, 0, raw.Length);
        var to = Math.Clamp(block.Range.End, from, raw.Length);
        if (from >= to) return null;
        var slice = raw.AsSpan(from, to - from);
        var candidates = new List<string>();
        foreach (var mark in block.Marks.OrderBy(it => it.Start))
        {
            if (mark.Start >= 0 && mark.End <= block.Text.Length && !mark.IsEmpty) candidates.Add(block.Text[mark.Start..mark.End]);
        }
        foreach (var token in query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!candidates.Contains(token, StringComparer.Ordinal)) candidates.Add(token);
        }
        foreach (var target in candidates)
        {
            if (FindInSlice(slice, target) is { } local) return new Span(from + local.Start, from + local.End);
        }
        return null;
    }

    private static Span? FindInSlice(ReadOnlySpan<char> slice, string target)
    {
        var foldedTarget = Terms.Fold(target);
        if (foldedTarget.Length == 0) return null;
        var targetRunes = foldedTarget.EnumerateRunes().ToArray();
        for (var start = 0; start < slice.Length;)
        {
            var step = RuneStep(slice, start);
            if (!IsInlineMark(slice[start]) && MatchAt(slice, start, targetRunes) is { } end) return new Span(start, end);
            start += step;
        }
        return null;
    }

    private static int? MatchAt(ReadOnlySpan<char> slice, int start, System.Text.Rune[] targetRunes)
    {
        var at = start;
        var matched = 0;
        while (matched < targetRunes.Length && at < slice.Length)
        {
            while (at < slice.Length && IsInlineMark(slice[at])) at++;
            if (at >= slice.Length) return null;
            var step = RuneStep(slice, at);
            var folded = Terms.Fold(slice.Slice(at, step).ToString());
            if (folded.Length == 0)
            {
                at += step;
                continue;
            }
            foreach (var rune in folded.EnumerateRunes())
            {
                if (matched >= targetRunes.Length || rune != targetRunes[matched]) return null;
                matched++;
            }
            at += step;
        }
        return matched == targetRunes.Length ? at : null;
    }

    private static bool IsInlineMark(char ch) => ch is '*' or '_' or '~' or '`' or '=';

    private static int RuneStep(ReadOnlySpan<char> text, int at) =>
        at + 1 < text.Length && char.IsHighSurrogate(text[at]) && char.IsLowSurrogate(text[at + 1]) ? 2 : 1;

    public async Task<Sought> Answers(string question, int most, Scope? scope, IReadOnlyDictionary<long, double>? near = null)
    {
        var within = scope switch
        {
            Scope.InPlace it => Ids(card => card.Place == it.Place),
            Scope.InFolder it => Ids(card => new Where(card.Place, card.Path).IsInside(new Where(it.Place, it.Path))),
            Scope.InDocs it => it.Docs.ToHashSet(),
            _ => null,
        };
        var (found, asked) = await Ask(index => index.Answers(question, most, within, near));
        var output = new List<Passage>();
        // 打分按两个字一块。只问一个字的对不上，照平常的搜索找，不然写过的也会说成没写过。
        if (found.Count == 0 && asked.Count > 0 && asked.TrueForAll(word => word.EnumerateRunes().Count() == 1))
        {
            output.AddRange((await Search(question, most * 4)).Where(one => within?.Contains(one.Card.Id) != false).Select(one => one.Passage).OfType<Passage>().Take(most));
            return new Sought(output.Count > 0 ? Match.Maybe : Match.Nothing, output);
        }
        foreach (var one in found)
        {
            if (Records.Shelf.Card(one.Doc) is not { } card) continue;
            var (quote, marks) = Question.Quote(one.Text, asked, 150);
            output.Add(new Passage(card, one.Section, one.Text, one.Range, one.Score, one.Cover, quote.Replace('\n', ' ').Replace('\t', ' '), [.. marks]) { Sent = one.Sent });
        }
        // 字面对不上、意思相近的，算“也许”。
        var match = Question.Judge(output.Select(one => one.Cover));
        return new Sought(match == Match.Nothing && near is { Count: > 0 } && output.Count > 0 ? Match.Maybe : match, output);

        HashSet<DocId> Ids(Func<DocCard, bool> isIn) => [.. Records.Shelf.Cards().Where(isIn).Select(card => card.Id)];
    }

    public async Task<IReadOnlyList<PartMark>> Parts() => await Ask(index => index.Parts());

    public async Task<IReadOnlyList<PartText>> Parts(IReadOnlyList<long> keys) => await Ask(index => index.Parts(keys));

    public async Task<IReadOnlyList<Found>> Backlinks(DocId id)
    {
        if (sites.LooseOf(id) is not null) return [];
        var row = Records.Shelf.KnownOf(id) is { IsGone: false } own ? own : throw Sites.Gone();
        var aliases = Records.Shelf.Find(id)?.Aliases ?? [];
        var mentions = await Ask(index => index.Mentions(((string[])[row.Path, .. aliases]).Select(SearchIndex.Tail), row.Place));
        var (names, known, output) = (Records.Shelf.Links(row.Place), new Dictionary<(string, string), bool>(), new List<Found>());
        foreach (var mention in mentions)
        {
            if (mention.Doc == id || Records.Shelf.Card(mention.Doc) is not { } card) continue;
            // 光名字一样不算，要真的指过来。
            if (!known.TryGetValue((card.Path, mention.Target), out var isHere))
            {
                known[(card.Path, mention.Target)] = isHere = Links.Resolve(mention.Target, card.Path, names).Contains(row.Path, Paths.It);
            }
            if (!isHere) continue;
            output.Add(mention.Block is { } block ? FoundIn(card, block, mention.Range) : new Found(card, mention.Target, [], mention.Range));
        }
        return [.. output.OrderByDescending(found => found.Card.Modified).ThenBy(found => found.Card.Path, Paths.Sorting).ThenBy(found => found.Range?.Start ?? 0)];
    }

    public async Task<IReadOnlyList<TagCount>> Tags() => await Ask(index => index.Tags());

    public async Task<IReadOnlyList<DocCard>> Docs(string tag)
    {
        var ids = await Ask(index => index.Tagged(tag));
        return [.. Records.Shelf.Cards().Where(card => ids.Contains(card.Id))];
    }

    public async Task<IReadOnlyList<Todo>> Todos()
    {
        var all = await Ask(index => index.Todos());
        return [.. Records.Shelf.Cards().SelectMany(card => all[card.Id].Select(chore => new Todo(card, chore.Text, chore.Mark)))];
    }

    // 收藏、最近打开、上次开着什么

    /// <summary>收藏的，先收藏的在前。不在了的不列，回来了还在。</summary>
    public List<Star> Stars()
    {
        var output = new List<Star>();
        foreach (var star in sites.Marks.Stars)
        {
            if (sites.Find(star.Place) is null) continue;
            var known = star.Doc is { } id ? Records.Shelf.KnownOf(id) : null;
            if (known?.IsGone == true) continue;
            var now = known is null ? star : star with { Path = known.Path };
            if (!Records.Shelf.IsMissing(now.Path, now.Place)) output.Add(now);
        }
        return output;
    }

    public List<Recent> Recents()
    {
        var output = new List<Recent>();
        foreach (var one in sites.Marks.Entries)
        {
            if (one.Place is not { } place) output.Add(new Recent(one.Id, null, one.Path, FileNode.ShownName(Path.GetFileName(one.Path)), one.Date));
            else if (sites.Find(place) is not null && Records.Shelf.KnownOf(one.Id) is { IsGone: false } known && !Records.Shelf.IsMissing(known.Path, place))
            {
                output.Add(new Recent(one.Id, place, known.Path, FileNode.ShownName(known.Path), one.Date));
            }
        }
        return [.. output.Take(Marks.Most)];
    }

    /// <summary>改过名的换成现在的位置，不在了的去掉。</summary>
    public Session? LastSession()
    {
        if (sites.Sessions.Last() is not { } last) return null;
        var (tabs, closed) = (Fresh(last.Tabs), Fresh(last.Closed));
        var current = last.Current is { } id && !tabs.Exists(tab => tab.Doc == id) ? tabs.LastOrDefault()?.Doc : last.Current;
        return last with { Tabs = tabs, Closed = closed, Current = current };

        List<Session.Tab> Fresh(IReadOnlyList<Session.Tab> all) => [.. all.Select(tab =>
        {
            if (tab.Place is not { } place) return sites.Marks.Entries.Exists(one => one.Id == tab.Doc && one.Place is null) ? tab : null;
            return sites.Find(place) is not null && Records.Shelf.KnownOf(tab.Doc) is { IsGone: false } known ? tab with { Path = known.Path } : null;
        }).OfType<Session.Tab>()];
    }

    /// <summary>太长的段落只留第一处命中的前后。</summary>
    private static Found FoundIn(DocCard card, SearchIndex.Passage block, Span range, Span? wordRange = null)
    {
        const int before = 24, most = 160;
        var text = block.Text;
        var marks = block.Marks.OrderBy(mark => mark.Start).ToList();
        var start = Math.Max(0, (marks.Count > 0 ? marks[0].Start : 0) - before);
        if (start < 8 || text.Length <= most) start = 0;
        var end = Math.Min(text.Length, start + most);
        // 别把一个字从中间切开。
        if (start > 0 && char.IsLowSurrogate(text[start])) start++;
        if (end < text.Length && char.IsLowSurrogate(text[end])) end--;
        var lead = start > 0 ? "…" : "";
        var snippet = lead + text[start..end].Replace('\n', ' ') + (end < text.Length ? "…" : "");
        var shift = lead.Length - start;
        var shown = marks.Where(mark => mark.Start >= start && mark.End <= end).Select(mark => new Span(mark.Start + shift, mark.End + shift));
        return new Found(card, snippet, [.. shown], range, wordRange) { Whole = (text, block.Sent) };
    }
}
