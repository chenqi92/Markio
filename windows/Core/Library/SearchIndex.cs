using Markio.Text;

namespace Markio;

/// <summary>
/// 搜索、反向链接、标签、待办。全部能从原件重新算出来，坏了就扔掉重来，不影响读写。
/// </summary>
internal sealed partial class SearchIndex(string file) : IDisposable
{
    /// <summary>要放进来的一篇。</summary>
    public sealed record Entry(Shelf.Row Row, Reading Reading);

    /// <summary>改了切词的办法、什么算密钥，或者下面的结构，就要加一。</summary>
    private const int Layout = 5;

    /// <summary>
    /// 全文索引不另存一份原文，删的时候要交回当初写进去的字，所以 docs.names 和 blocks.text 要留着。sent 是照整篇洗过的，和 text 一样的空着。
    /// </summary>
    private const string Schema = """
        CREATE TABLE docs (key INTEGER PRIMARY KEY, doc TEXT UNIQUE, place TEXT, state TEXT, names TEXT);
        CREATE INDEX docs_place ON docs (place);
        CREATE TABLE blocks (doc INTEGER, seq INTEGER, start INTEGER, end INTEGER, text TEXT, sent TEXT, lead INTEGER);
        CREATE INDEX blocks_doc ON blocks (doc, seq);
        CREATE TABLE links (doc INTEGER, tail TEXT, target TEXT, label TEXT, start INTEGER, end INTEGER);
        CREATE INDEX links_doc ON links (doc);
        CREATE INDEX links_tail ON links (tail);
        CREATE TABLE tags (doc INTEGER, key TEXT, name TEXT, PRIMARY KEY (doc, key)) WITHOUT ROWID;
        CREATE INDEX tags_key ON tags (key);
        CREATE TABLE todos (doc INTEGER, mark INTEGER, text TEXT);
        CREATE INDEX todos_doc ON todos (doc);
        CREATE VIRTUAL TABLE words USING fts5(names, body, content = '', tokenize = 'ascii', prefix = '1');
        CREATE TABLE parts (key INTEGER PRIMARY KEY, doc INTEGER, start INTEGER, end INTEGER, size INTEGER, hash INTEGER, title TEXT, section TEXT, text TEXT, sent TEXT);
        CREATE INDEX parts_doc ON parts (doc);
        CREATE VIRTUAL TABLE asks USING fts5(title, section, body, content = '', contentless_delete = 1, tokenize = 'ascii', detail = column)
        """;

    /// <summary>隔开几段的记号，免得上一段的末尾和下一段的开头连成一个词。</summary>
    private const string Wall = " ¶ ";

    /// <summary>写的时候也能查：各用各的连接。</summary>
    private sealed class Ends : IDisposable
    {
        public Database Writing { get; }
        public Database Reading { get; }

        public Ends(string file)
        {
            Writing = Database.Disposable(file, Layout, Schema);
            try
            {
                Reading = new Database(file, Layout, Schema);
            }
            catch
            {
                Writing.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            Writing.Dispose();
            Reading.Dispose();
        }
    }

    private readonly Lock gate = new();
    private Ends? ends;
    private int resets;
    private bool isEmptied;

    public void Dispose()
    {
        lock (gate)
        {
            ends?.Dispose();
            ends = null;
        }
    }

    /// <summary>刚才扔掉重来过，要把文档都再读一遍。问过一次就算知道了。</summary>
    public bool TakeEmptied()
    {
        lock (gate) return isEmptied && !(isEmptied = false);
    }

    private Ends Open()
    {
        lock (gate) return ends ??= new Ends(file);
    }

    private T Use<T>(Func<Ends, Database> side, Func<Database, T> work)
    {
        var used = Open();
        try
        {
            return work(side(used));
        }
        catch (DatabaseFailure failure) when (!failure.IsPassing)
        {
            lock (gate)
            {
                // 别的线程可能已经换过了。一直坏下去的不能没完没了地重建。
                if (ReferenceEquals(ends, used) && resets < 5)
                {
                    used.Dispose();
                    Database.Delete(file);
                    (ends, isEmptied, sizes) = (null, true, null);
                    resets++;
                }
            }
            return work(side(Open()));
        }
    }

    private T Ask<T>(Func<Database, T> work) => Use(ends => ends.Reading, work);

    private void Change(Action<Database> work) => Use(ends => ends.Writing, db =>
    {
        db.Transaction(() => work(db));
        Interlocked.Increment(ref changes);
        return 0;
    });

    // 放进去

    /// <summary>这一处各篇的样子，和目录里对不上的就要重新读。</summary>
    public Dictionary<DocId, string> States(PlaceId place)
    {
        var states = new Dictionary<DocId, string>();
        foreach (var (id, state) in Ask(db => db.Rows("SELECT doc, state FROM docs WHERE place = ?1", row => (row.Id(0), row.Text(1)), place)))
        {
            if (id is { } known) states[known] = state;
        }
        return states;
    }

    public void Put(IReadOnlyList<Entry> entries)
    {
        if (entries.Count == 0) return;
        Change(db =>
        {
            foreach (var entry in entries) Put(entry, db);
        });
    }

    private static void Put(Entry entry, Database db)
    {
        var (row, reading) = (entry.Row, entry.Reading);
        var old = Remove(row.Id, db);
        var names = Join([row.Title ?? "", Paths.Stem(row.Path), .. row.Aliases]);
        db.Run("INSERT INTO docs (key, doc, place, state, names) VALUES (?1, ?2, ?3, ?4, ?5)", old, row.Id, row.Place, row.State, names);
        var key = old ?? db.LastId;
        db.Run("INSERT INTO words (rowid, names, body) VALUES (?1, ?2, ?3)", key, names, Body(reading.Blocks.Select(block => block.Text)));
        foreach (var (seq, block) in reading.Blocks.Index())
        {
            db.Run("INSERT INTO blocks VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7)", key, seq, block.Range.Start, block.Range.End, block.Text, reading.Sent.GetValueOrDefault(seq), reading.Leads.TryGetValue(seq, out var lead) ? lead : null);
        }
        foreach (var link in reading.Links)
        {
            db.Run("INSERT INTO links VALUES (?1, ?2, ?3, ?4, ?5, ?6)", key, Tail(link.Target), link.Target, link.Label, link.Range.Start, link.Range.End);
        }
        foreach (var tag in reading.Tags)
        {
            // “工作/周报”也算“工作”。
            var parts = tag.Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (var count = 1; count <= parts.Length; count++)
            {
                var name = string.Join('/', parts[..count]);
                db.Run("INSERT OR IGNORE INTO tags VALUES (?1, ?2, ?3)", key, TagKey(name), name);
            }
        }
        foreach (var todo in reading.Todos) db.Run("INSERT INTO todos VALUES (?1, ?2, ?3)", key, todo.Mark, todo.Text);
        PutParts(key, row.Title ?? Paths.Stem(row.Path), reading.Parts, db);
    }

    public void Remove(IReadOnlyCollection<DocId> ids)
    {
        if (ids.Count == 0) return;
        Change(db =>
        {
            foreach (var id in ids) Remove(id, db);
        });
    }

    public void RemoveAll(PlaceId place) => Remove(States(place).Keys);

    /// <summary>返回它原来的键，接着用。</summary>
    private static long? Remove(DocId id, Database db)
    {
        if (db.Rows("SELECT key, names FROM docs WHERE doc = ?1", row => (row.Long(0), row.Text(1)), id) is not [var (key, names)]) return null;
        var texts = db.Rows("SELECT text FROM blocks WHERE doc = ?1 ORDER BY seq", row => row.Text(0), key);
        db.Run("INSERT INTO words (words, rowid, names, body) VALUES ('delete', ?1, ?2, ?3)", key, names, Body(texts));
        db.Run("DELETE FROM asks WHERE rowid IN (SELECT key FROM parts WHERE doc = ?1)", key);
        db.Run("DELETE FROM docs WHERE key = ?1", key);
        foreach (var table in (string[])["blocks", "links", "tags", "todos", "parts"]) db.Run($"DELETE FROM {table} WHERE doc = ?1", key);
        return key;
    }

    private static string Join(IEnumerable<string> names) => string.Join(Wall, names.Select(name => new Terms(name).Words).Where(words => words.Length > 0));

    private static string Body(IEnumerable<string> texts) => string.Join(Wall, texts.Select(text => new Terms(text).Words));

    /// <summary>链接和文档都按最后一段名字对，再细看到底指的是谁。</summary>
    public static string Tail(string target) => Links.Key(Paths.IsDoc(target) ? Paths.Stem(target) : Paths.Name(target));

    public static string TagKey(string name) => name.Normalize(System.Text.NormalizationForm.FormKC).ToLowerInvariant();
}
