using System.Text;

namespace Markio;

/// <summary>以前的样子。每次盖掉之前留一份，越久的留得越稀。</summary>
internal sealed class History(string file) : IDisposable
{
    private readonly Database db = Database.Precious(file, layout: 1, """
        CREATE TABLE versions (id INTEGER PRIMARY KEY, doc TEXT, date INTEGER, size INTEGER, hash TEXT, text TEXT);
        CREATE INDEX versions_doc ON versions (doc, date)
        """);

    public void Dispose() => db.Dispose();

    public void Keep(string text, DocId doc, DateTimeOffset? date = null)
    {
        var size = Encoding.UTF8.GetByteCount(text);
        // 空的没什么可留，太大的留不起。
        if (size is 0 or > Ledger.MostText) return;
        var (hash, now) = (Digest.Hex(text), date ?? DateTimeOffset.UtcNow);
        db.Transaction(() =>
        {
            var last = db.Rows("SELECT hash FROM versions WHERE doc = ?1 ORDER BY date DESC, id DESC LIMIT 1", row => row.Text(0), doc).FirstOrDefault();
            if (last == hash) return;
            db.Run("INSERT INTO versions (doc, date, size, hash, text) VALUES (?1, ?2, ?3, ?4, ?5)", doc, now, size, hash, text);
            Thin(doc, now);
        });
    }

    public List<OldVersion> Versions(DocId doc) => db.Rows("SELECT id, date, text FROM versions WHERE doc = ?1 ORDER BY date DESC, id DESC", row =>
        new OldVersion(row.Long(0), row.Date(1) ?? DateTimeOffset.MinValue, row.Text(2)), doc);

    /// <summary>
    /// 两分钟内的全留，一小时内每分钟、一天内每十分钟、三个月内每天留一份，再早的不留。
    /// </summary>
    /// <remarks>同一段时间里留最长的：自动保存一次接一次，误删之前的那份才是想找回来的。</remarks>
    private void Thin(DocId doc, DateTimeOffset now)
    {
        var all = db.Rows("SELECT id, date FROM versions WHERE doc = ?1 ORDER BY size DESC, id DESC", row => (Id: row.Long(0), Date: row.Date(1) ?? now), doc);
        var taken = new HashSet<(TimeSpan, long)>();
        foreach (var (id, date) in all)
        {
            var step = (now - date) switch
            {
                { TotalMinutes: < 2 } => TimeSpan.Zero,
                { TotalHours: < 1 } => TimeSpan.FromMinutes(1),
                { TotalDays: < 1 } => TimeSpan.FromMinutes(10),
                { TotalDays: < 90 } => TimeSpan.FromDays(1),
                _ => TimeSpan.MaxValue,
            };
            if (step == TimeSpan.Zero) continue;
            if (step == TimeSpan.MaxValue || !taken.Add((step, date.UtcTicks / step.Ticks))) db.Run("DELETE FROM versions WHERE id = ?1", id);
        }
    }
}
