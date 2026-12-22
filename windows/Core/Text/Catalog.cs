namespace Markio.Text;

/// <summary>按名字找文件。参数都是 <see cref="Links.Key"/> 算出来的。</summary>
internal interface ILinkLookup
{
    IReadOnlyList<string> PathsAt(string key);

    IReadOnlyList<string> PathsNamed(string key);

    IReadOnlyList<string> PathsAliased(string key);
}

/// <summary>全部文件的名单。文档和附件都要放进来才找得到。</summary>
public sealed class Catalog : ILinkLookup
{
    private readonly Dictionary<string, List<string>> paths = new(Fold.Comparer.It);
    private readonly Dictionary<string, List<string>> names = new(Fold.Comparer.It);
    private readonly Dictionary<string, List<string>> aliases = new(Fold.Comparer.It);

    public Catalog(IEnumerable<string>? paths = null)
    {
        foreach (var path in paths ?? []) Add(path);
    }

    public void Add(string path)
    {
        var key = Links.Key(path);
        if (paths.TryGetValue(key, out var same) && same.Contains(path)) return;
        Add(paths, key, path);
        Add(names, Links.Key(Links.Name(path)), path);
    }

    /// <summary>给已经在名单里的一篇加一个别名，来自 <see cref="Links.Aliases"/>。</summary>
    public void AddAlias(string alias, string path) => Add(aliases, Links.Key(alias.Trim()), path);

    /// <summary>连同它的别名一起拿掉。</summary>
    public void Remove(string path)
    {
        Remove(paths, Links.Key(path), path);
        Remove(names, Links.Key(Links.Name(path)), path);
        foreach (var key in aliases.Keys.ToList()) Remove(aliases, key, path);
    }

    private static void Add(Dictionary<string, List<string>> table, string key, string path)
    {
        if (table.TryGetValue(key, out var same)) same.Add(path);
        else table.Add(key, [path]);
    }

    private static void Remove(Dictionary<string, List<string>> table, string key, string path)
    {
        if (!table.TryGetValue(key, out var same)) return;
        same.RemoveAll(it => it == path);
        if (same.Count == 0) table.Remove(key);
    }

    IReadOnlyList<string> ILinkLookup.PathsAt(string key) => paths.GetValueOrDefault(key) ?? [];

    IReadOnlyList<string> ILinkLookup.PathsNamed(string key) => names.GetValueOrDefault(key) ?? [];

    IReadOnlyList<string> ILinkLookup.PathsAliased(string key) => aliases.GetValueOrDefault(key) ?? [];
}
