using System.Text;

namespace Markio;

/// <summary>树上的一项。名字留着原样的字节：看不懂的也要一字不差地带回去。</summary>
internal sealed record GitEntry(string Mode, byte[] Name, string Id)
{
    public const string Plain = "100644", Folder = "40000", Link = "120000", Module = "160000";

    private static readonly UTF8Encoding Strict = new(false, throwOnInvalidBytes: true);

    public bool IsFolder => Mode.TrimStart('0') == Folder;
    public bool IsFile => Mode.StartsWith("100", StringComparison.Ordinal);

    /// <summary>不是 UTF-8 写的，就是空的。</summary>
    public string? Text { get; } = Decoded(Name);

    private static string? Decoded(byte[] name)
    {
        try
        {
            return Strict.GetString(name);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>git 排文件夹的时候，当它名字末尾有一道斜杠。</summary>
    public static int Order(GitEntry one, GitEntry other)
    {
        var (a, b, size) = (one.Name, other.Name, Math.Min(one.Name.Length, other.Name.Length));
        var by = a.AsSpan(0, size).SequenceCompareTo(b.AsSpan(0, size));
        return by != 0 ? by : Next(one) - Next(other);

        int Next(GitEntry entry) => entry.Name.Length > size ? entry.Name[size] : entry.IsFolder ? '/' : 0;
    }
}

/// <summary>一个文件夹在仓库里的样子。</summary>
internal static class GitTree
{
    public static List<GitEntry> Read(ReadOnlySpan<byte> data, GitFormat format)
    {
        var all = new List<GitEntry>();
        while (data.Length > 0)
        {
            var (space, end) = (data.IndexOf((byte)' '), data.IndexOf((byte)0));
            if (space <= 0 || end <= space + 1 || end + 1 + format.Size > data.Length) throw new Trouble(TroubleCode.BadServer, "服务器给的目录读不通");
            all.Add(new GitEntry(Encoding.ASCII.GetString(data[..space]), data[(space + 1)..end].ToArray(), Convert.ToHexStringLower(data.Slice(end + 1, format.Size))));
            data = data[(end + 1 + format.Size)..];
        }
        return all;
    }

    /// <summary>排好先后再写，排错了有的服务器不收。</summary>
    public static byte[] Write(IEnumerable<GitEntry> entries)
    {
        var (all, output) = (entries.ToList(), new MemoryStream());
        all.Sort(GitEntry.Order);
        foreach (var entry in all)
        {
            output.Write(Encoding.ASCII.GetBytes(entry.Mode + " "));
            output.Write(entry.Name);
            output.WriteByte(0);
            output.Write(Convert.FromHexString(entry.Id));
        }
        return output.ToArray();
    }
}

/// <summary>一个提交：哪一棵树、接着哪一个、谁写的、说了什么。</summary>
/// <param name="Parent">头一个提交没有。</param>
internal sealed record GitCommit(string Tree, string? Parent, string Name, string Mail, DateTimeOffset When, string Message)
{
    public byte[] Bytes()
    {
        var (gap, who) = (When.Offset, $"{Clean(Name, "Markio")} <{Clean(Mail, "markio@localhost")}>");
        var zone = $"{(gap < TimeSpan.Zero ? '-' : '+')}{gap:hhmm}";
        var about = $"{who} {When.ToUnixTimeSeconds()} {zone}";
        return Encoding.UTF8.GetBytes($"tree {Tree}\n{(Parent is null ? "" : $"parent {Parent}\n")}author {about}\ncommitter {about}\n\n{Message.TrimEnd('\n')}\n");
    }

    /// <summary>名字里有尖括号、换行，写进去就读不回来了。</summary>
    private static string Clean(string text, string spare) =>
        string.Concat(text.Where(unit => unit is not ('<' or '>') && !char.IsControl(unit))).Trim(' ', '.', ',', ':', ';', '"', '\'', '\\') is { Length: > 0 } clean ? clean : spare;

    /// <summary>提交里写着的那棵树。</summary>
    public static string TreeOf(byte[] commit)
    {
        var first = Encoding.ASCII.GetString(commit.AsSpan(0, Math.Min(commit.Length, 80))).Split('\n')[0];
        return first.StartsWith("tree ", StringComparison.Ordinal) ? first[5..] : throw new Trouble(TroubleCode.BadServer, "服务器给的提交读不通");
    }
}

/// <summary>仓库在某一个提交上的样子。</summary>
/// <param name="commit">空的是一个提交都还没有。</param>
/// <param name="objects">手上有的几棵树，照编号放。</param>
internal sealed class GitSight(GitFormat format, string? commit, string? root, IReadOnlyDictionary<string, byte[]> objects)
{
    private readonly Dictionary<string, List<GitEntry>> read = [];
    private readonly Dictionary<string, Dictionary<string, GitEntry>> named = [];
    private readonly Lock gate = new();

    public GitFormat Format => format;
    public string? Commit => commit;
    public string? Root => root;
    public IReadOnlyDictionary<string, byte[]> Objects => objects;

    /// <summary>一级里有什么。手上没有这棵树就是空值。</summary>
    public List<GitEntry>? Entries(string id)
    {
        lock (gate)
        {
            if (read.TryGetValue(id, out var ready)) return ready;
            return objects.TryGetValue(id, out var data) ? read[id] = GitTree.Read(data, format) : null;
        }
    }

    /// <summary>从最上面走到所有用得着的树，返回手上有没有缺的。<paramref name="reached"/> 里放走到过的编号。</summary>
    public bool IsWhole(HashSet<string> reached)
    {
        var waiting = new Stack<string>(root is null ? [] : [root]);
        while (waiting.TryPop(out var id))
        {
            if (!reached.Add(id)) continue;
            if (Entries(id) is not { } entries) return false;
            foreach (var entry in entries) if (entry.IsFolder) waiting.Push(entry.Id);
        }
        return true;
    }

    private HashSet<string>? files;

    /// <summary>仓库里哪个位置上都行，有没有这样一份内容。</summary>
    public bool HasFile(string id)
    {
        lock (gate) return (files ??= [.. objects.Keys.SelectMany(tree => Entries(tree)!).Where(entry => entry.IsFile).Select(entry => entry.Id)]).Contains(id);
    }

    /// <summary>一级里叫这个名字的。一个文件夹里可能有几万个，一个一个比太慢。</summary>
    private GitEntry? Named(string id, string name)
    {
        if (Entries(id) is not { } entries) return null;
        lock (gate)
        {
            if (!named.TryGetValue(id, out var table))
            {
                named[id] = table = new Dictionary<string, GitEntry>(entries.Count);
                foreach (var entry in entries) if (entry.Text is { } text) table.TryAdd(text, entry);
            }
            return table.GetValueOrDefault(name);
        }
    }

    /// <summary>这个位置上的一项。</summary>
    public GitEntry? Find(string path)
    {
        var (at, parts) = (root, path.Split('/'));
        for (var level = 0; at is not null; level++)
        {
            if (Named(at, parts[level]) is not { } entry) return null;
            if (level == parts.Length - 1) return entry;
            at = entry.IsFolder ? entry.Id : null;
        }
        return null;
    }

    /// <summary>一处要改的：放上这一份，或者拿掉。</summary>
    /// <param name="Id">空的是拿掉。</param>
    public readonly record struct Change(string? Id, string Mode = GitEntry.Plain);

    private sealed class Level
    {
        public Dictionary<string, Level> Folders { get; } = [];
        public Dictionary<string, Change> Files { get; } = [];
    }

    /// <summary>
    /// 照这几处改完，最上面那棵树是哪一个。新做出来的树放进 <paramref name="made"/>；别的一个字节都不动：子模块、链接、可执行的那一位、看不懂的名字都照旧。
    /// </summary>
    public string With(IReadOnlyDictionary<string, Change> changes, Dictionary<string, byte[]> made)
    {
        var top = new Level();
        foreach (var (path, change) in changes)
        {
            var (at, parts) = (top, path.Split('/'));
            foreach (var part in parts[..^1])
            {
                if (!at.Folders.TryGetValue(part, out var next)) at.Folders.Add(part, next = new Level());
                at = next;
            }
            at.Files[parts[^1]] = change;
        }
        return Rebuilt(root, top, made) ?? Keep([], made);
    }

    private string Keep(IEnumerable<GitEntry> entries, Dictionary<string, byte[]> made)
    {
        var data = GitTree.Write(entries);
        var id = format.Id("tree", data);
        if (!objects.ContainsKey(id)) made[id] = data;
        return id;
    }

    /// <summary>空了的文件夹不留，返回空值。</summary>
    private string? Rebuilt(string? id, Level level, Dictionary<string, byte[]> made)
    {
        var entries = id is null ? [] : Entries(id)?.ToList() ?? throw new Trouble(TroubleCode.BadServer, "手上的目录不全，下次再来");
        // 先拿掉，文件换成同名的文件夹才放得下。
        foreach (var (name, change) in level.Files) if (change.Id is null) entries.RemoveAll(entry => entry.Text == name && !entry.IsFolder);
        foreach (var (name, inside) in level.Folders)
        {
            var at = entries.FindIndex(entry => entry.Text == name);
            if (at >= 0 && !entries[at].IsFolder) throw Taken(name);
            var now = Rebuilt(at < 0 ? null : entries[at].Id, inside, made);
            if (at >= 0) entries.RemoveAt(at);
            if (now is not null) entries.Add(new GitEntry(GitEntry.Folder, Encoding.UTF8.GetBytes(name), now));
        }
        foreach (var (name, change) in level.Files)
        {
            if (change.Id is not { } fresh) continue;
            var at = entries.FindIndex(entry => entry.Text == name);
            if (at >= 0 && !entries[at].IsFile) throw Taken(name);
            if (at >= 0) entries[at] = entries[at] with { Id = fresh, Mode = change.Mode };
            else entries.Add(new GitEntry(change.Mode, Encoding.UTF8.GetBytes(name), fresh));
        }
        return entries.Count == 0 ? null : Keep(entries, made);

        static Refused Taken(string name) => Refused.No(TroubleCode.Exists, $"对面的“{name}”已经是别的东西了，放不进去");
    }
}
