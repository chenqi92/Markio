using System.Text.Json;

namespace Markio;

/// <summary>一处来源的同步记录。边同步边存，断在哪一步都能接着来。</summary>
internal sealed partial class Ledger(string file) : IDisposable
{
    /// <summary>
    /// 两边上次说好的一篇。对面的 <paramref name="Version"/> 那一版就是 <paramref name="Hash"/> 这份内容，而且本地已经包含它。
    /// </summary>
    /// <param name="There">对面的名字。只有重音字母的拼法可能和 <paramref name="Path"/> 不同。</param>
    public sealed record Base(string Path, string There, string Hash, RemoteVersion Version)
    {
        /// <summary>对面还是说好的那一版。说不准的不算，要读出来比过才知道。</summary>
        public bool IsAt(RemoteFile file) => Version.IsSame(file.Version) && Version.IsSettled && There == file.Path;
    }

    /// <summary>写过去、还没把握的一次。</summary>
    /// <param name="Before">写之前对面的内容，新建的没有。</param>
    /// <param name="At">写好的时候。</param>
    /// <param name="IsHeard">对面说写好了。没说的可能写成了，也可能没有。</param>
    public sealed record Sent(string Path, string? Before, string Mine, DateTimeOffset At, bool IsHeard = false);

    /// <summary>本地一个文件的内容，<paramref name="Stamp"/> 没变就不用重算。</summary>
    public sealed record Known(string Path, string Stamp, string Hash);

    /// <summary>再大的不留原文，合不了就两份都留。</summary>
    public const int MostText = 4 << 20;

    private readonly Database db = Open(file);

    private static Database Open(string file)
    {
        // 后来才有的。不改结构的版本号：旧版本的应用照样打得开。
        const string later = $"""
        CREATE TABLE IF NOT EXISTS trees (id TEXT PRIMARY KEY, data BLOB);
        CREATE TABLE IF NOT EXISTS strays (path TEXT PRIMARY KEY, hash TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS moves (path TEXT PRIMARY KEY, now TEXT);
        CREATE TABLE IF NOT EXISTS heavy (path TEXT PRIMARY KEY, hash TEXT);
        CREATE TABLE IF NOT EXISTS things (id TEXT PRIMARY KEY, up TEXT, name TEXT, kind INTEGER, etag TEXT, ctag TEXT, hash TEXT, size INTEGER, modified INTEGER, why TEXT);
        {Waiting}
        {Diary}
        """;
        var db = Database.Precious(file, layout: 1, $"""
        CREATE TABLE bases (path TEXT PRIMARY KEY, there TEXT, hash TEXT, tag TEXT, weak INTEGER, size INTEGER, modified INTEGER, settled INTEGER);
        CREATE TABLE sent (id INTEGER PRIMARY KEY, path TEXT, before TEXT, mine TEXT, at INTEGER, heard INTEGER);
        CREATE TABLE texts (hash TEXT PRIMARY KEY, text BLOB);
        CREATE TABLE allowed (path TEXT PRIMARY KEY);
        CREATE TABLE leaving (path TEXT PRIMARY KEY);
        CREATE TABLE hashes (path TEXT PRIMARY KEY, stamp TEXT, hash TEXT);
        CREATE TABLE facts (name TEXT PRIMARY KEY, value TEXT);
        CREATE INDEX sent_path ON sent (path);
        {later}
        """);
        db.Run(later);
        return db;
    }

    public void Dispose() => db.Dispose();

    /// <summary>落过几次盘。真的磁盘上一次要好几毫秒，几千篇不能一篇一次。</summary>
    public int Commits => db.Commits;

    /// <summary>几样一起记，要么都记下，要么都没记。</summary>
    public void Together(Action work) => db.Transaction(work);

    private static string Key(string path) => Paths.Composed(path);

    // 说好的

    public string? Identity => Fact("identity");

    /// <summary>
    /// 换了地址，也许还是同一处。那里正是说好的那一版、本地也有的，说好的接着算；别的都忘掉，两边重新对一遍，谁也不删。
    /// </summary>
    public void Rebase(string identity, RemoteListing there, HashSet<string> here)
    {
        if (Identity == identity) return;
        var (files, kept) = (Paths.Table<RemoteFile>(), new List<(Base Base, byte[]? Text)>());
        foreach (var file in there.Files) files.TryAdd(file.Path, file);
        foreach (var old in Bases().Values) if (here.Contains(old.Path) && files.TryGetValue(old.Path, out var file) && old.IsAt(file)) kept.Add((old, Text(old.Hash)));
        db.Transaction(() =>
        {
            Belong(identity);
            foreach (var (old, text) in kept) Agree(old, text);
        });
    }

    /// <summary>换了服务器、桶或账号，以前的记录一条都不能用：拿它去对，会以为文件全被删了。</summary>
    public void Belong(string identity)
    {
        if (Identity == identity) return;
        db.Transaction(() =>
        {
            foreach (var table in (string[])["bases", "sent", "texts", "allowed", "leaving", "facts", "trees", "strays", "moves", "heavy", "things", "laters", "shadows", "passed"]) db.Run($"DELETE FROM {table}");
            SetFact("identity", identity);
        });
    }

    public string? Fact(string name) => db.Rows("SELECT value FROM facts WHERE name = ?1", row => row.Maybe(0), name).FirstOrDefault();

    public void SetFact(string name, string? value) => db.Run("INSERT OR REPLACE INTO facts VALUES (?1, ?2)", name, value);

    public RemoteTraits? Traits
    {
        get
        {
            try
            {
                return Fact("traits") is { } text ? JsonSerializer.Deserialize(text, Shapes.Default.RemoteTraits) : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }
        set => SetFact("traits", value is null ? null : JsonSerializer.Serialize(value, Shapes.Default.RemoteTraits));
    }

    public Dictionary<string, Base> Bases()
    {
        var all = Paths.Table<Base>();
        foreach (var one in db.Rows("SELECT path, there, hash, tag, weak, size, modified, settled FROM bases", row =>
            new Base(row.Text(0), row.Text(1), row.Text(2), new RemoteVersion(row.Maybe(3), row.Flag(4), row.Long(5), row.Date(6), row.Flag(7)))))
        {
            all[one.Path] = one;
        }
        return all;
    }

    /// <summary>说好了新的一版。以前写过去没回音的，到这里都有了结果。</summary>
    /// <param name="text">要留着以后合并用的原文。</param>
    /// <param name="sent">还得继续盯着的那几次。</param>
    public void Agree(Base agreed, byte[]? text, params IEnumerable<Sent> sent)
    {
        var (path, version) = (Key(agreed.Path), agreed.Version);
        db.Transaction(() =>
        {
            db.Run("INSERT OR REPLACE INTO bases VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8)",
                path, agreed.There, agreed.Hash, version.Tag, version.IsWeak, version.Size, version.Modified, version.IsSettled);
            Keep(text, agreed.Hash);
            foreach (var table in (string[])["allowed", "leaving", "sent", "laters"]) db.Run($"DELETE FROM {table} WHERE path = ?1", path);
            foreach (var one in sent) Insert(one);
        });
    }

    /// <summary>几千篇一起忘的，一次落盘。一篇一次要好几十秒。</summary>
    public void Forget(params IEnumerable<string> paths) => db.Transaction(() =>
    {
        foreach (var path in paths)
        {
            foreach (var table in (string[])["bases", "sent", "allowed", "leaving", "moves"]) db.Run($"DELETE FROM {table} WHERE path = ?1", Key(path));
        }
    });

    /// <summary>名字只改了大小写写法的，记录还是原来那一份。</summary>
    public void Respell(IEnumerable<(string Old, string Now, string There)> all) => db.Transaction(() =>
    {
        foreach (var (old, now, there) in all)
        {
            db.Run("UPDATE OR REPLACE bases SET path = ?2, there = ?3 WHERE path = ?1", Key(old), Key(now), there);
            foreach (var table in (string[])["sent", "allowed", "leaving", "moves"]) db.Run($"UPDATE OR REPLACE {table} SET path = ?2 WHERE path = ?1", Key(old), Key(now));
        }
    });

    // 写过去的

    /// <summary>每一篇写过去还没把握的那几次，先写的在前。</summary>
    public Dictionary<string, List<Sent>> AllSent()
    {
        var all = Paths.Table<List<Sent>>();
        foreach (var one in db.Rows("SELECT path, before, mine, at, heard FROM sent ORDER BY id", ReadSent))
        {
            if (all.TryGetValue(one.Path, out var same)) same.Add(one);
            else all.Add(one.Path, [one]);
        }
        return all;
    }

    public List<Sent> SentTo(string path) => db.Rows("SELECT path, before, mine, at, heard FROM sent WHERE path = ?1 ORDER BY id", ReadSent, Key(path));

    private static Sent ReadSent(Database.Row row) => new(row.Text(0), row.Maybe(1), row.Text(2), row.Date(3) ?? DateTimeOffset.MinValue, row.Flag(4));

    /// <summary>还有没核实过的，过一会儿要再看一眼。</summary>
    public bool IsWaiting => db.Rows("SELECT id FROM sent LIMIT 1", row => row.Long(0)).Count > 0;

    /// <summary>写之前先记下打算写什么。</summary>
    public void Intend(Sent sent, byte[]? text) => db.Transaction(() =>
    {
        Keep(text, sent.Mine);
        Withdraw(sent);
        Insert(sent);
    });

    /// <summary>对面明说没收。</summary>
    public void Withdraw(Sent sent) =>
        db.Run("DELETE FROM sent WHERE path = ?1 AND mine = ?2 AND before IS ?3 AND heard = 0", Key(sent.Path), sent.Mine, sent.Before);

    private void Insert(Sent one) =>
        db.Run("INSERT INTO sent (path, before, mine, at, heard) VALUES (?1, ?2, ?3, ?4, ?5)", Key(one.Path), one.Before, one.Mine, one.At, one.IsHeard);

    // 原文

    private void Keep(byte[]? text, string hash)
    {
        if (text is { Length: <= MostText }) db.Run("INSERT OR IGNORE INTO texts VALUES (?1, ?2)", hash, text);
    }

    public byte[]? Text(string hash) => db.Rows("SELECT text FROM texts WHERE hash = ?1", row => row.Data(0), hash).FirstOrDefault();

    /// <summary>没人再用的原文清掉。</summary>
    public void Sweep() => db.Run("""
        DELETE FROM texts WHERE hash NOT IN (SELECT hash FROM bases) AND hash NOT IN (SELECT mine FROM sent)
        AND hash NOT IN (SELECT before FROM sent WHERE before IS NOT NULL)
        """);

    // 准许删的

    public HashSet<string> Allowed() => Paths.Set(db.Rows("SELECT path FROM allowed", row => row.Text(0)));

    public void Allow(params IEnumerable<string> paths) => db.Transaction(() =>
    {
        foreach (var path in paths) db.Run("INSERT OR IGNORE INTO allowed VALUES (?1)", Key(path));
    });

    /// <summary>又放回来了，以后再不见就不是这一次准许的。</summary>
    public void Disallow(string path) => db.Run("DELETE FROM allowed WHERE path = ?1", Key(path));

    // 正要从对面删的

    public HashSet<string> Leaving() => Paths.Set(db.Rows("SELECT path FROM leaving", row => row.Text(0)));

    /// <summary>删之前先记下。没等到回音时多半已经删成了，之后同一个名字上再有别的内容，就不是原来那一篇了。</summary>
    public void Leave(string path) => db.Run("INSERT OR IGNORE INTO leaving VALUES (?1)", Key(path));

    /// <summary>对面明说没删。</summary>
    public void Stay(string path) => db.Run("DELETE FROM leaving WHERE path = ?1", Key(path));

    // 挪了地方、推不上去的

    /// <summary>早就看见过、照规矩不推的那些，和当时的内容。以后新冒出来的、换了内容的，才可能是刚挪过去的。</summary>
    public Dictionary<string, string> Strays()
    {
        var all = Paths.Table<string>();
        foreach (var (path, hash) in db.Rows("SELECT path, hash FROM strays", row => (row.Text(0), row.Text(1)))) all[path] = hash;
        return all;
    }

    public void SetStrays(IReadOnlyDictionary<string, string> known, IReadOnlyDictionary<string, string> now)
    {
        var (gone, changed) = (known.Keys.Where(path => !now.ContainsKey(path)).ToList(), now.Where(one => known.GetValueOrDefault(one.Key) != one.Value).ToList());
        if (gone.Count + changed.Count == 0) return;
        db.Transaction(() =>
        {
            foreach (var path in gone) db.Run("DELETE FROM strays WHERE path = ?1", Key(path));
            foreach (var (path, hash) in changed) db.Run("INSERT OR REPLACE INTO strays VALUES (?1, ?2)", Key(path), hash);
        });
    }

    /// <summary>应用里挪过、还没告诉对面的：原来在哪里，现在在哪里。</summary>
    public Dictionary<string, string> Moves()
    {
        var all = Paths.Table<string>();
        foreach (var (old, now) in db.Rows("SELECT path, now FROM moves", row => (row.Text(0), row.Text(1)))) all[old] = now;
        return all;
    }

    /// <summary>接着挪的，还从最早的那里算起；挪回来的就不算挪过。对面从来没有的不用记。</summary>
    public void Move(IEnumerable<(string Old, string Now)> all) => db.Transaction(() =>
    {
        foreach (var (old, now) in all)
        {
            if (db.Rows("SELECT path FROM moves WHERE now = ?1", row => row.Text(0), Key(old)).FirstOrDefault() is not { } first)
            {
                db.Run("INSERT OR IGNORE INTO moves SELECT ?1, ?2 WHERE EXISTS (SELECT 1 FROM bases WHERE path = ?1)", Key(old), Key(now));
            }
            else if (first == Key(now)) db.Run("DELETE FROM moves WHERE path = ?1", first);
            else db.Run("UPDATE moves SET now = ?2 WHERE path = ?1", first, Key(now));
        }
    });

    /// <summary>单独推也太大、服务器不收的，和当时的内容。</summary>
    public Dictionary<string, string> Heavy()
    {
        var all = Paths.Table<string>();
        foreach (var (path, hash) in db.Rows("SELECT path, hash FROM heavy", row => (row.Text(0), row.Text(1)))) all[path] = hash;
        return all;
    }

    public void SetHeavy(string path, string hash) => db.Run("INSERT OR REPLACE INTO heavy VALUES (?1, ?2)", Key(path), hash);

    /// <summary>人说再试一次，也许服务器肯收了。</summary>
    public void Lighten() => db.Run("DELETE FROM heavy");

    // 对面的目录

    /// <summary>Git 仓库里每一级目录的原样字节，照编号放。没变过的下次不用再取。</summary>
    public Dictionary<string, byte[]> Trees() => db.Rows("SELECT id, data FROM trees", row => (row.Text(0), row.Data(1))).ToDictionary(one => one.Item1, one => one.Item2);

    /// <summary>换成这些，不在里面的不留。</summary>
    public void SetTrees(IReadOnlyDictionary<string, byte[]> all) => db.Transaction(() =>
    {
        var known = db.Rows("SELECT id FROM trees", row => row.Text(0)).ToHashSet();
        foreach (var id in known) if (!all.ContainsKey(id)) db.Run("DELETE FROM trees WHERE id = ?1", id);
        foreach (var (id, data) in all) if (!known.Contains(id)) db.Run("INSERT INTO trees VALUES (?1, ?2)", id, data);
    });

    /// <summary>问到了哪里的标记，和下面那张表总是一起换。</summary>
    public const string MarkerFact = "marker";

    /// <summary>网盘上那个文件夹里有什么，照编号放。</summary>
    public Dictionary<string, Thing> Things() => db.Rows("SELECT id, up, name, kind, etag, ctag, hash, size, modified, why FROM things", row =>
        new Thing(row.Text(0), row.Maybe(1), row.Text(2), (Thing.Sort)row.Int(3))
        {
            ETag = row.Maybe(4), CTag = row.Maybe(5), Hash = row.Maybe(6), Size = row.Long(7), Modified = row.Date(8), Why = row.Maybe(9),
        }).ToDictionary(thing => thing.Id);

    public void SetThings(IEnumerable<Thing> changed, IEnumerable<string> gone, string marker) => db.Transaction(() =>
    {
        foreach (var id in gone) db.Run("DELETE FROM things WHERE id = ?1", id);
        foreach (var one in changed)
        {
            db.Run("INSERT OR REPLACE INTO things VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10)",
                one.Id, one.Up, one.Name, (long)one.Kind, one.ETag, one.CTag, one.Hash, one.Size, one.Modified, one.Why);
        }
        SetFact(MarkerFact, marker);
    });

    // 本地内容

    public Dictionary<string, Known> Hashes()
    {
        var all = Paths.Table<Known>();
        foreach (var one in db.Rows("SELECT path, stamp, hash FROM hashes", row => new Known(row.Text(0), row.Text(1), row.Text(2)))) all[one.Path] = one;
        return all;
    }

    public void SetHashes(IReadOnlyList<Known> found, IReadOnlyList<string> gone)
    {
        if (found.Count == 0 && gone.Count == 0) return;
        db.Transaction(() =>
        {
            foreach (var path in gone) db.Run("DELETE FROM hashes WHERE path = ?1", Key(path));
            foreach (var one in found) db.Run("INSERT OR REPLACE INTO hashes VALUES (?1, ?2, ?3)", Key(one.Path), one.Stamp, one.Hash);
        });
    }
}
