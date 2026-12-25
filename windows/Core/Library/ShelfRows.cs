namespace Markio;

/// <summary>目录里一行一行怎么放、怎么存。都在锁里叫。</summary>
internal sealed partial class Shelf
{
    public const int CurrentLayout = 2;
    internal const string Schema = """
        CREATE TABLE docs (id TEXT PRIMARY KEY, place TEXT, path TEXT, stamp TEXT, hash TEXT, title TEXT, excerpt TEXT, words INTEGER,
                           aliases TEXT, modified INTEGER, opened INTEGER, gone INTEGER,
                           sort_order INTEGER, pinned INTEGER NOT NULL DEFAULT 0, color TEXT, props TEXT NOT NULL DEFAULT '{}')
        """;
    private const string Columns = "id, place, path, stamp, hash, title, excerpt, words, aliases, modified, opened, gone, sort_order, pinned, color, props";

    private readonly Database db;

    public Shelf(string file)
    {
        db = Database.Precious(file, layout: CurrentLayout, Schema, Migrate);
        Passing.Try(() => db.Run("CREATE TABLE IF NOT EXISTS papers (id TEXT PRIMARY KEY, place TEXT, path TEXT, stamp TEXT)"));
        Load();
    }

    internal static void Migrate(Database db, int step)
    {
        if (step == 2)
        {
            var existing = db.TableColumns("docs");
            (string Name, string Ddl)[] additions =
            [
                ("sort_order", "ALTER TABLE docs ADD COLUMN sort_order INTEGER"),
                ("pinned", "ALTER TABLE docs ADD COLUMN pinned INTEGER NOT NULL DEFAULT 0"),
                ("color", "ALTER TABLE docs ADD COLUMN color TEXT"),
                ("props", "ALTER TABLE docs ADD COLUMN props TEXT NOT NULL DEFAULT '{}'"),
            ];
            foreach (var (name, ddl) in additions)
            {
                if (!existing.Contains(name)) db.Run(ddl);
            }
        }
    }

    public void Dispose() => db.Dispose();

    /// <summary>读不出来的当成没有，看一遍磁盘就补上了。</summary>
    private void Load()
    {
        var known = new List<Paper?>();
        Passing.Try(() => known = db.Rows("SELECT id, place, path, stamp FROM papers", row => row.Id(0) is { } id && row.Id(1) is { } place ? new Paper(id, place, row.Text(2), row.Text(3)) : null));
        foreach (var paper in known.OfType<Paper>()) Insert(paper);
        var all = new List<Row?>();
        Passing.Try(() => all = db.Rows($"SELECT {Columns} FROM docs", Read));
        foreach (var row in all)
        {
            if (row is null) continue;
            if (DateTimeOffset.UtcNow - row.Gone > Patience) Passing.Try(() => db.Run("DELETE FROM docs WHERE id = ?1", row.Id));
            else Insert(row);
        }
    }

    private static Row? Read(Database.Row row)
    {
        if (row.Id(0) is not { } id || row.Id(1) is not { } place) return null;
        return new Row(id, place, row.Text(2), row.Date(9) ?? DateTimeOffset.MinValue)
        {
            Stamp = row.Text(3), Hash = row.Text(4), Title = row.Maybe(5), Excerpt = row.Text(6), Words = row.Int(7),
            Aliases = [.. row.Text(8).Split('\n', StringSplitOptions.RemoveEmptyEntries)], Opened = row.Date(10), Gone = row.Date(11),
            Order = row.IsNull(12) ? null : row.Int(12),
            IsPinned = row.Flag(13),
            Color = DocColorExtensions.ParseTag(row.Maybe(14)),
            Props = PropsCodec.Decode(row.Text(15)),
        };
    }

    private void Store(IEnumerable<Row> changed)
    {
        var all = changed.ToList();
        if (all.Count == 0) return;
        Passing.Try(() => db.Transaction(() =>
        {
            foreach (var row in all)
            {
                db.Run($"INSERT OR REPLACE INTO docs ({Columns}) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12, ?13, ?14, ?15, ?16)", row.Id, row.Place, row.Path, row.Stamp,
                    row.Hash, row.Title, row.Excerpt, row.Words, string.Join('\n', (IEnumerable<string>)row.Aliases), row.Modified, row.Opened, row.Gone,
                    row.Order, row.IsPinned, row.Color?.ToTag(), PropsCodec.Encode(row.Props));
            }
        }));
    }

    private Row Put(Seen seen, PlaceId place, Row? old)
    {
        var (item, reading) = (seen.Item, seen.Reading);
        var row = old ?? Returned(item, reading?.Hash ?? "", place) ?? Adopted(item, place) ?? new Row(Fresh(item.Path, place), place, item.Path, item.Modified);
        row = row with { Path = item.Path, Gone = null, Modified = item.IsAway && old is not null ? row.Modified : item.Modified };
        if (reading is not null)
        {
            row = row with
            {
                Stamp = item.Stamp, Hash = reading.Hash, Title = reading.Title, Excerpt = reading.Excerpt, Words = reading.Words, Aliases = [.. reading.Aliases],
                Order = reading.Order, IsPinned = reading.IsPinned, Color = reading.Color, Props = reading.Props,
            };
        }
        Insert(row);
        return row;
    }

    /// <summary>以前在这里待过的。先看位置，再看内容。</summary>
    private Row? Returned(Folder.Item item, string hash, PlaceId place)
    {
        var spot = At(place);
        if (spot.LostPaths.TryGetValue(item.Path, out var id)) return rows[id];
        return item.Size > 0 && spot.LostHashes.TryGetValue(hash, out id) ? rows[id] : null;
    }

    /// <summary>从位置算出来：目录万一没了，重新建的还是同一个，历史也还对得上。</summary>
    private DocId Fresh(string path, PlaceId place)
    {
        var id = new Guid(Convert.FromHexString(Digest.Hex($"{place} {Paths.Composed(path)}")).AsSpan(0, 16));
        return rows.ContainsKey(id) || papers.ContainsKey(id) ? Guid.NewGuid() : id;
    }

    /// <summary>放进内存里的几份名单。</summary>
    private void Insert(Row row)
    {
        var (old, spot) = (rows.GetValueOrDefault(row.Id), At(row.Place));
        if (old is not null)
        {
            var before = At(old.Place);
            if (Forget(before.Paths, old.Path) && before.Files is not null && (row.Gone is not null || row.Path != old.Path)) Drop(old.Path, old.Place);
            Forget(before.LostPaths, old.Path);
            Forget(before.LostHashes, old.Hash);
        }
        rows[row.Id] = row;
        sorted = null;
        if (row.Gone is not null)
        {
            spot.LostPaths[row.Path] = row.Id;
            if (row.Hash.Length > 0) spot.LostHashes[row.Hash] = row.Id;
        }
        else
        {
            // 这个位置上原来记着别的一篇，它已经被盖掉了。
            if (spot.Paths.TryGetValue(row.Path, out var other) && other != row.Id) Lose([other]);
            spot.Paths[row.Path] = row.Id;
            // 没下载的，大小只有看磁盘时才知道。
            if (spot.Files is { } files) Put(row.Stamp.Length == 0 && files.Node(row.Path) is { } seen ? seen with { Doc = row.Id } : NodeOf(row), row.Place);
        }
        if (Clash.Original(row.Path) is { } original) copies[row.Id] = original;
        else copies.Remove(row.Id);
        if (old?.Path != row.Path || old.Aliases != row.Aliases || old.Gone != row.Gone) spot.Links = null;

        bool Forget(Dictionary<string, DocId> table, string key) => table.TryGetValue(key, out var id) && id == row.Id && table.Remove(key);
    }
}
