using System.Security.Cryptography;
using System.Text;
using Markio.Chat;
using Markio.Text;

namespace Markio;

/// <summary>找能回答一个问题的段落。打分和 <c>ai/cases/find.json</c> 里的一样，只是词在哪几段里记在盘上，不全放内存。</summary>
internal sealed partial class SearchIndex
{
    /// <param name="Cover">问题里要紧的词，这一段里有几成。</param>
    /// <param name="Sent">照整篇洗过的，和 <paramref name="Text"/> 一样的是空的。</param>
    public sealed record Answer(DocId Doc, string Section, string Text, string? Sent, Span Range, double Score, double Cover);

    /// <summary>改过几次。每一段多长记在内存里，变了才重新取。</summary>
    private int changes;
    private Sizes? sizes;

    private sealed record Sizes(int Stamp, Dictionary<long, (long Doc, int Size, long Hash)> All, double Average);

    private static void PutParts(long key, string title, IReadOnlyList<Reading.Part> parts, Database db)
    {
        if (parts.Count == 0) return;
        var names = Question.Bits(title);
        foreach (var part in parts)
        {
            var (section, body) = (Question.Bits(part.Section), Question.Bits(part.Text));
            var size = body.Count + section.Count(word => !body.Contains(word)) + names.Count(word => !body.Contains(word) && !section.Contains(word));
            db.Run("INSERT INTO parts (doc, start, end, size, hash, title, section, text, sent) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9)", key, part.Range.Start, part.Range.End, size, HashOf(title, part), title, part.Section, part.Text, part.Sent);
            db.Run("INSERT INTO asks (rowid, title, section, body) VALUES (?1, ?2, ?3, ?4)", db.LastId, Token(names), Token(section), Token(body));
        }
    }

    private static long HashOf(string title, Reading.Part part) => BitConverter.ToInt64(SHA256.HashData(Encoding.UTF8.GetBytes($"{title}\0{part.Section}\0{part.Text}{(part.Sent is { } sent ? $"\0{sent}" : "")}")));

    public List<PartMark> Parts() => Ask(db => db.Rows("SELECT key, hash FROM parts", row => new PartMark(row.Long(0), row.Long(1))));

    public List<PartText> Parts(IReadOnlyList<long> keys) => Ask(db => keys.SelectMany(key => db.Rows("SELECT key, hash, title, section, text, sent FROM parts WHERE key = ?1",
        row => new PartText(row.Long(0), row.Long(1), row.Text(2), row.Text(3), row.Text(4), row.Maybe(5)), key)).ToList());

    private static string Token(IEnumerable<string> terms) => string.Join(' ', terms.Select(Token));

    /// <summary>小数点、连字符在索引里会把一个词断开，换成全角的。拆出来的词里本来就没有全角的。</summary>
    private static string Token(string term) => string.Create(term.Length, term, (to, from) =>
    {
        for (var at = 0; at < to.Length; at++) to[at] = from[at] is > ' ' and < '\x7f' and var one && !char.IsAsciiLetterOrDigit(one) ? (char)(one + 0xFEE0) : from[at];
    });

    /// <summary>标题里的词更重。</summary>
    private static readonly (string Column, double Weight)[] Columns = [("body", 1), ("section", 1.2), ("title", 1.6)];

    /// <summary>最合适的 <paramref name="most"/> 段，和问的是哪几个小块。</summary>
    /// <param name="within">只要这几篇里的。空的是全部。少见不少见总是照全部来算。</param>
    /// <param name="near">意思相近的几段，像几成。</param>
    public (List<Answer> Found, List<string> Asked) Answers(string question, int most, IReadOnlySet<DocId>? within = null, IReadOnlyDictionary<long, double>? near = null)
    {
        var asked = Question.Terms(question);
        if (asked.Count == 0 && near is not { Count: > 0 } || most <= 0) return ([], asked);
        return Ask(db =>
        {
            var (all, total) = (SizesOf(db), 0.0);
            var sums = new Dictionary<long, (double Score, double Cover)>();
            foreach (var word in asked)
            {
                var places = new Dictionary<long, double>();
                foreach (var (column, weight) in Columns)
                {
                    foreach (var key in db.Rows("SELECT rowid FROM asks WHERE asks MATCH ?1", row => row.Long(0), $"{column} : \"{Token(word)}\""))
                    {
                        places[key] = places.GetValueOrDefault(key) + weight;
                    }
                }
                // 越少见的词越说明问题。哪里都没有的词最少见，正说明没写过。
                var rare = Math.Log(1 + (all.All.Count - places.Count + 0.5) / (places.Count + 0.5));
                total += rare;
                foreach (var (key, weight) in places)
                {
                    if (!all.All.TryGetValue(key, out var part)) continue;
                    var sum = sums.GetValueOrDefault(key);
                    sums[key] = (sum.Score + rare * weight * 2.2 / (weight + 1.2 * (0.4 + 0.6 * part.Size / all.Average)), sum.Cover + rare);
                }
            }
            HashSet<long>? docs = within is null ? null
                : [.. db.Rows("SELECT key, doc FROM docs", row => (Key: row.Long(0), Doc: row.Id(1))).Where(one => one.Doc is { } id && within.Contains(id)).Select(one => one.Key)];
            var output = new List<Answer>();
            var ranked = sums.Where(it => docs?.Contains(all.All[it.Key].Doc) != false).OrderByDescending(it => it.Value.Score).ThenBy(it => it.Key).Select(it => (it.Key, it.Value.Score, it.Value.Cover)).ToList();
            if (near is { Count: > 0 }) ranked = Joined(ranked, [.. all.All.Where(it => near.ContainsKey(it.Value.Hash) && docs?.Contains(it.Value.Doc) != false).OrderByDescending(it => near[it.Value.Hash]).ThenBy(it => it.Key).Select(it => it.Key)]);
            foreach (var (key, score, cover) in ranked)
            {
                if (output.Count == most) break;
                foreach (var (doc, section, text, sent, range) in db.Rows("SELECT docs.doc, parts.section, parts.text, parts.sent, parts.start, parts.end FROM parts JOIN docs ON docs.key = parts.doc WHERE parts.key = ?1",
                    row => (row.Id(0), row.Text(1), row.Text(2), row.Maybe(3), new Span(row.Int(4), row.Int(5))), key))
                {
                    if (doc is { } id) output.Add(new Answer(id, section, text, sent, range, score, total > 0 ? cover / total : 0));
                }
            }
            return (output, asked);
        });
    }

    /// <summary>两份名次合成一份。两边的分数没法直接比，只看各排第几，第 n 名加 1/(60+n)：都靠前的最前，只在一边靠前的也上得来。</summary>
    private static List<(long Key, double Score, double Cover)> Joined(List<(long Key, double Score, double Cover)> literal, List<long> near)
    {
        const double calm = 60;
        var all = literal.Index().ToDictionary(it => it.Item.Key, it => (Score: 1 / (calm + it.Index + 1), it.Item.Cover));
        foreach (var (at, key) in near.Index()) all[key] = all.GetValueOrDefault(key) is var old ? (old.Score + 1 / (calm + at + 1), old.Cover) : default;
        return [.. all.OrderByDescending(it => it.Value.Score).ThenBy(it => it.Key).Select(it => (it.Key, it.Value.Score, it.Value.Cover))];
    }

    private Sizes SizesOf(Database db)
    {
        var stamp = Volatile.Read(ref changes);
        if (sizes is { } known && known.Stamp == stamp) return known;
        var all = db.Rows("SELECT key, doc, size, hash FROM parts", row => (Key: row.Long(0), Doc: row.Long(1), Size: row.Int(2), Hash: row.Long(3))).ToDictionary(one => one.Key, one => (one.Doc, one.Size, one.Hash));
        var total = all.Values.Sum(one => (long)one.Size);
        return sizes = new Sizes(stamp, all, total > 0 ? (double)total / all.Count : 1);
    }
}
