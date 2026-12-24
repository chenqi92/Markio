using System.Text;

namespace Markio;

/// <summary>以前的样子。每次盖掉之前留一份，越久的、越大的留得越稀。</summary>
internal sealed class History(string file) : IDisposable
{
    /// <summary>再大的不当文字打开，也就没有以前的版本。</summary>
    public const int Most = 100 << 20;

    /// <summary>大的隔这么久才留一份：自动保存一次接一次，每次都留的话几分钟就是几个 GB。</summary>
    private const int Heavy = 2 << 20;
    private static readonly TimeSpan Pause = TimeSpan.FromMinutes(10);

    /// <summary>一篇最多占这么多。最新的那份不管多大都留。</summary>
    private const long Budget = 64 << 20;

    private readonly Database db = Database.Precious(file, layout: 1, """
        CREATE TABLE versions (id INTEGER PRIMARY KEY, doc TEXT, date INTEGER, size INTEGER, hash TEXT, text TEXT);
        CREATE INDEX versions_doc ON versions (doc, date)
        """);

    public void Dispose() => db.Dispose();

    /// <param name="always">一次改了很多、非留不可的，不管上次是什么时候。</param>
    public void Keep(string text, DocId doc, DateTimeOffset? date = null, bool always = false)
    {
        var (size, now) = (Encoding.UTF8.GetByteCount(text), date ?? DateTimeOffset.UtcNow);
        // 空的没什么可留，太大的留不起。
        if (size is 0 or > Most || !always && IsTooSoon(size, doc, now)) return;
        var hash = Digest.Hex(text);
        if (Last(doc)?.Hash == hash) return;
        db.Transaction(() =>
        {
            db.Run("INSERT INTO versions (doc, date, size, hash, text) VALUES (?1, ?2, ?3, ?4, ?5)", doc, now, size, hash, text);
            var all = db.Rows("SELECT id, date, size FROM versions WHERE doc = ?1", row => new Kept(row.Date(1) ?? now, row.Long(2), row.Long(0)), doc);
            foreach (var one in all.Except(Thin(all, now)).ToList()) db.Run("DELETE FROM versions WHERE id = ?1", one.Id);
        });
    }

    /// <summary>大的刚留过一份，这一份不用留。先问一声，省得白读一遍。</summary>
    public bool IsTooSoon(int size, DocId doc, DateTimeOffset? date = null) =>
        size > Heavy && Last(doc) is { } last && (date ?? DateTimeOffset.UtcNow) - last.Date is { Ticks: >= 0 } age && age < Pause;

    private (DateTimeOffset Date, string Hash)? Last(DocId doc) =>
        db.Rows("SELECT date, hash FROM versions WHERE doc = ?1 ORDER BY date DESC, id DESC LIMIT 1", row => (row.Date(0) ?? DateTimeOffset.MinValue, row.Text(1)), doc) is [var last] ? last : null;

    public List<OldVersion> Versions(DocId doc) => db.Rows("SELECT id, date, text FROM versions WHERE doc = ?1 ORDER BY date DESC, id DESC", row =>
        new OldVersion(row.Long(0), row.Date(1) ?? DateTimeOffset.MinValue, row.Text(2)), doc);

    /// <summary>留着的一份：什么时候的、多大。</summary>
    public sealed record Kept(DateTimeOffset Date, long Size, long Id);

    /// <summary>
    /// 两分钟内的全留，一小时内每分钟、一天内每十分钟、三个月内每天留一份，再早的不留。大的最密也是十分钟一份。
    /// 加起来还是太多，就把每一段放宽几倍再挑。规则和用例在 <c>dialect/history.json</c>，几端一样。
    /// </summary>
    public static List<Kept> Thin(IReadOnlyList<Kept> all, DateTimeOffset now)
    {
        foreach (var looser in (int[])[1, 4, 16, 64])
        {
            if (Pick(all, now, looser) is var kept && kept.Sum(one => one.Size) <= Budget) return kept;
        }
        // 每一份都很大：从最新的往回，放得下几份是几份。
        var room = Budget;
        return [.. Pick(all, now, 1).OrderByDescending(one => one.Date).ThenByDescending(one => one.Id).Index().TakeWhile(one => (room -= one.Item.Size) >= 0 || one.Index == 0).Select(one => one.Item)];
    }

    /// <summary>同一段时间里留最长的：自动保存一次接一次，误删之前的那份才是想找回来的。最新的一份总在。</summary>
    private static List<Kept> Pick(IReadOnlyList<Kept> all, DateTimeOffset now, int looser)
    {
        var newest = all.OrderByDescending(one => one.Date).ThenByDescending(one => one.Id).FirstOrDefault();
        var taken = new HashSet<(long, long)>();
        return [.. all.OrderByDescending(one => one.Size).ThenByDescending(one => one.Id).Where(one =>
        {
            var age = now - one.Date;
            if (one == newest || age < TimeSpan.FromMinutes(2) && looser == 1) return true;
            if (age >= TimeSpan.FromDays(90)) return false;
            var step = age < TimeSpan.FromHours(1) ? TimeSpan.FromMinutes(1) : age < TimeSpan.FromDays(1) ? Pause : TimeSpan.FromDays(1);
            var wide = (one.Size > Heavy && step < Pause ? Pause : step) * looser;
            return taken.Add(((one.Date - DateTimeOffset.UnixEpoch).Ticks / wide.Ticks, wide.Ticks));
        })];
    }
}
