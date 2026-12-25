using System.Globalization;

namespace Markio;

/// <summary>对面有、这里还没有取的，和别的不归这台设备管的。</summary>
internal sealed partial class Ledger
{
    private const string Waiting = """
        CREATE TABLE IF NOT EXISTS laters (path TEXT PRIMARY KEY, there TEXT NOT NULL, tag TEXT, weak INTEGER, size INTEGER, modified INTEGER, settled INTEGER);
        CREATE TABLE IF NOT EXISTS shadows (path TEXT PRIMARY KEY, tag TEXT, size INTEGER);
        CREATE TABLE IF NOT EXISTS passed (path TEXT PRIMARY KEY, print TEXT);
        """;

    /// <summary>对面有、说好了先不取的一个附件。它没有“说好的”那一行，本地没有不算是删了。</summary>
    /// <param name="Path">摆在树上的哪里。</param>
    /// <param name="There">对面在哪里。和 <paramref name="Path"/> 不是同一个的，是应用里挪过、还没告诉对面。</param>
    public sealed record Later(string Path, string There, RemoteVersion Version)
    {
        public bool IsMoved => !Paths.Same(Path, There);
    }

    public List<Later> Laters() => db.Rows("SELECT path, there, tag, weak, size, modified, settled FROM laters ORDER BY path", ReadLater);

    public Later? LaterAt(string path) => db.Rows("SELECT path, there, tag, weak, size, modified, settled FROM laters WHERE path = ?1", ReadLater, Key(path)).FirstOrDefault();

    /// <summary>一个文件夹里面有几个。</summary>
    public List<Later> LatersIn(string folder) => Laters().FindAll(one => folder.Length == 0 || Paths.IsInside(one.Path, folder));

    private static Later ReadLater(Database.Row row) => new(row.Text(0), row.Text(1), new RemoteVersion(row.Maybe(2), row.Flag(3), row.Long(4), row.Date(5), row.Flag(6)));

    public void Postpone(Later one) => db.Run("INSERT OR REPLACE INTO laters VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7)",
        Key(one.Path), one.There, one.Version.Tag, one.Version.IsWeak, one.Version.Size, one.Version.Modified, one.Version.IsSettled);

    /// <summary>不用再等了：取来了、对面没了、不归这里管了。</summary>
    public void Dismiss(params IEnumerable<string> paths) => db.Transaction(() =>
    {
        foreach (var path in paths) db.Run("DELETE FROM laters WHERE path = ?1", Key(path));
    });

    /// <summary>应用里挪了还没取的，先在树上换地方，对面下一趟跟上。</summary>
    public void MoveLaters(IEnumerable<(string Old, string Now)> all) => db.Transaction(() =>
    {
        foreach (var (old, now) in all) db.Run("UPDATE OR REPLACE laters SET path = ?2 WHERE path = ?1", Key(old), Key(now));
    });

    // 不归这里管的

    /// <summary>不管的那几夹在对面里面有什么，各记几十个：以后整夹改了名，还认得出是它。</summary>
    public Dictionary<string, (string? Tag, long Size)> Shadows()
    {
        var all = Paths.Table<(string?, long)>();
        foreach (var (path, tag, size) in db.Rows("SELECT path, tag, size FROM shadows", row => (row.Text(0), row.Maybe(1), row.Long(2)))) all[path] = (tag, size);
        return all;
    }

    public void SetShadows(IReadOnlyDictionary<string, (string? Tag, long Size)> known, IReadOnlyDictionary<string, (string? Tag, long Size)> now)
    {
        if (known.Count == now.Count && now.All(one => known.TryGetValue(one.Key, out var old) && old == one.Value)) return;
        db.Transaction(() =>
        {
            db.Run("DELETE FROM shadows");
            foreach (var (path, (tag, size)) in now) db.Run("INSERT INTO shadows VALUES (?1, ?2, ?3)", Key(path), tag, size);
        });
    }

    /// <summary>只发的时候，对面多出来、改过、没有拿的，和那时候的样子。记过的不再说一遍。</summary>
    public Dictionary<string, string> Passed()
    {
        var all = Paths.Table<string>();
        foreach (var (path, print) in db.Rows("SELECT path, print FROM passed", row => (row.Text(0), row.Text(1)))) all[path] = print;
        return all;
    }

    public void SetPassed(IReadOnlyDictionary<string, string> known, IReadOnlyDictionary<string, string> now)
    {
        if (known.Count == now.Count && now.All(one => known.GetValueOrDefault(one.Key) == one.Value)) return;
        db.Transaction(() =>
        {
            foreach (var path in known.Keys) if (!now.ContainsKey(path)) db.Run("DELETE FROM passed WHERE path = ?1", Key(path));
            foreach (var (path, print) in now) if (known.GetValueOrDefault(path) != print) db.Run("INSERT OR REPLACE INTO passed VALUES (?1, ?2)", Key(path), print);
        });
    }

    // 一行一个的几样

    public HashSet<string> Lines(string fact) => Paths.Set(Fact(fact)?.Split('\n', StringSplitOptions.RemoveEmptyEntries) ?? []);

    public void SetLines(string fact, IEnumerable<string> lines)
    {
        var text = string.Join('\n', lines.Order(Paths.Sorting));
        if ((Fact(fact) ?? "") != text) SetFact(fact, text.Length == 0 ? null : text);
    }

    /// <summary>跟着改了名的那几夹原来叫什么。里面以前说好的还认，等它们都跟过去了才忘。</summary>
    public const string FollowedFact = "followed";

    /// <summary>对面有哪些文件夹，各有几个文件，这次没看清的写成问号。从来没列过的是空的。</summary>
    public const string FoldersFact = "folders";

    /// <summary>上次列目录看到的文件夹。空值是还没有列过。</summary>
    public Dictionary<string, int?>? Folders()
    {
        if (Fact(FoldersFact) is not { } text) return null;
        var all = Paths.Table<int?>();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.IndexOf(' ') is > 0 and var end) all[line[(end + 1)..]] = int.TryParse(line.AsSpan(0, end), CultureInfo.InvariantCulture, out var count) ? count : null;
        }
        return all;
    }

    public void SetFolders(IReadOnlyDictionary<string, int?> now)
    {
        var text = string.Join('\n', now.OrderBy(one => one.Key, Paths.Sorting).Select(one => $"{one.Value?.ToString(CultureInfo.InvariantCulture) ?? "?"} {one.Key}"));
        if (Fact(FoldersFact) != text) SetFact(FoldersFact, text);
    }
}
