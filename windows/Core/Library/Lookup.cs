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
        var row = Records.Shelf.Find(from) ?? throw Sites.Gone();
        if (target.Length == 0) return row.Path;
        // 多数是照着相对位置写的，直接去看一眼最快，也不用等名单。
        var spots = Links.Places(target, row.Path).Where(Paths.IsSound).ToList();
        return await sites.FolderOf(row.Place).Run(folder => spots.Find(spot => IsThere(folder, spot))) ?? (await Resolve(target, row)).FirstOrDefault();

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
        var output = new List<Found>();
        foreach (var hit in hits)
        {
            if (Records.Shelf.Card(hit.Doc) is not { } card) continue;
            output.Add(hit.Block is { } block ? FoundIn(card, block, block.Range) : new Found(card, card.Excerpt, [], null));
        }
        return output;
    }

    public async Task<IReadOnlyList<Found>> Backlinks(DocId id)
    {
        var row = Records.Shelf.Find(id) ?? throw Sites.Gone();
        var mentions = await Ask(index => index.Mentions(((string[])[row.Path, .. row.Aliases]).Select(SearchIndex.Tail), row.Place));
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

    public async Task<IReadOnlyList<Todo>> Todos(int limit)
    {
        var all = await Ask(index => index.Todos());
        return [.. Records.Shelf.Cards().SelectMany(card => all[card.Id].Select(chore => new Todo(card, chore.Text, chore.Mark))).Take(limit)];
    }

    /// <summary>太长的段落只留第一处命中的前后。</summary>
    private static Found FoundIn(DocCard card, SearchIndex.Passage block, Span range)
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
        return new Found(card, snippet, [.. shown], range);
    }
}
