using Markio.Text;

namespace Markio;

/// <summary>从索引里查。</summary>
internal sealed partial class SearchIndex
{
    /// <param name="Block">命中最多的那一段。只有名字对得上的没有。</param>
    public sealed record Hit(DocId Doc, Passage? Block);

    /// <param name="Sent">照整篇洗过的，和 <paramref name="Text"/> 一样的是空的。</param>
    public sealed record Passage(string Text, string? Sent, Span Range, IReadOnlyList<Span> Marks, int? Lead = null);

    public sealed record Mention(DocId Doc, string Target, Span Range, Passage? Block);

    /// <summary>空格隔开的几个词都要有。名字对得上的排在前面。</summary>
    public List<Hit> Search(string query, int limit)
    {
        var words = Words.SplitWhite(query).ConvertAll(word => new Terms(word)).FindAll(word => !word.IsEmpty);
        if (words.Count == 0 || limit <= 0) return [];
        var all = string.Join(" AND ", words.Select(word => word.Phrase));
        return Ask(db =>
        {
            var found = new Dictionary<long, DocId?>();
            foreach (var match in (string[])[$"names : ({all})", all])
            {
                if (found.Count >= limit) break;
                var hits = db.Rows("""
                    SELECT docs.key, docs.doc FROM words JOIN docs ON docs.key = words.rowid
                    WHERE words MATCH ?1 ORDER BY bm25(words, 10.0, 1.0) LIMIT ?2
                    """, row => (row.Long(0), row.Id(1)), match, limit);
                foreach (var (key, doc) in hits) found.TryAdd(key, doc);
            }
            var output = new List<Hit>();
            foreach (var (key, doc) in found.Take(limit))
            {
                if (doc is { } id) output.Add(new Hit(id, Best(words, key, db)));
            }
            return output;
        });
    }

    private static Passage? Best(List<Terms> words, long key, Database db)
    {
        var (best, most) = ((Passage?)null, 0);
        foreach (var block in db.Rows("SELECT text, sent, start, end, lead FROM blocks WHERE doc = ?1 ORDER BY seq", ReadPassage, key))
        {
            var folded = new Terms(block.Text);
            var marks = words.ConvertAll(folded.Find);
            var count = marks.Count(one => one.Count > 0);
            if (count <= most) continue;
            (best, most) = (block with { Marks = [.. marks.SelectMany(one => one)] }, count);
            if (count == words.Count) break;
        }
        return best;
    }

    private static Passage ReadPassage(Database.Row row) => new(row.Text(0), row.Maybe(1), new Span(row.Int(2), row.Int(3)), [], row.IsNull(4) ? null : row.Int(4));

    /// <summary>最后一段名字对得上的链接。是不是真的指过来，还要看解析的结果。</summary>
    public List<Mention> Mentions(IEnumerable<string> tails, PlaceId place) => Ask(db =>
    {
        var output = new List<Mention>();
        foreach (var tail in tails.Distinct(Paths.It).Order(Paths.Sorting))
        {
            var links = db.Rows("""
                SELECT docs.doc, links.target, links.label, links.start, links.end, docs.key FROM links JOIN docs ON docs.key = links.doc
                WHERE links.tail = ?1 AND docs.place = ?2 ORDER BY docs.key, links.start
                """, row => (row.Id(0), row.Text(1), row.Maybe(2), new Span(row.Int(3), row.Int(4)), row.Long(5)), tail, place);
            foreach (var (doc, target, label, range, key) in links)
            {
                if (doc is not { } id) continue;
                var block = db.Rows("SELECT text, sent, start, end, lead FROM blocks WHERE doc = ?1 AND start <= ?2 AND end >= ?3 ORDER BY start DESC, seq DESC LIMIT 1",
                    ReadPassage, key, range.Start, range.End).FirstOrDefault();
                if (block is not null) block = block with { Marks = [.. new Terms(block.Text).Find(new Terms(label ?? target)).Take(1)] };
                output.Add(new Mention(id, target, range, block));
            }
        }
        return output;
    });

    /// <summary>每个标签有几篇。大小写不同的算一个，用写得最多的那种写法。</summary>
    public List<TagCount> Tags()
    {
        var all = Ask(db => db.Rows("SELECT key, name, COUNT(*) FROM tags GROUP BY key, name ORDER BY COUNT(*) DESC, name", row => (row.Text(0), row.Text(1), row.Int(2))));
        var tags = all.GroupBy(one => one.Item1).Select(same => new TagCount(same.First().Item2, same.Sum(one => one.Item3))).ToList();
        tags.Sort((a, b) => a.Count == b.Count ? Paths.Order(a.Name, b.Name) : b.Count - a.Count);
        return tags;
    }

    public HashSet<DocId> Tagged(string tag)
    {
        var docs = Ask(db => db.Rows("SELECT docs.doc FROM tags JOIN docs ON docs.key = tags.doc WHERE tags.key = ?1", row => row.Id(0), TagKey(tag.Trim('#', '/', ' '))));
        return [.. docs.OfType<DocId>()];
    }

    /// <summary>没做完的事，同一篇里按先后排。</summary>
    public ILookup<DocId, Reading.Chore> Todos() =>
        Ask(db => db.Rows("SELECT docs.doc, todos.text, todos.mark FROM todos JOIN docs ON docs.key = todos.doc ORDER BY todos.doc, todos.mark",
            row => (Doc: row.Id(0) ?? Guid.Empty, Chore: new Reading.Chore(row.Text(1), row.Int(2))))).ToLookup(one => one.Doc, one => one.Chore);
}
