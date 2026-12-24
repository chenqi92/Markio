namespace Markio;

/// <summary>标签那一栏里的一行。</summary>
public abstract record TagRow(int Depth)
{
    /// <param name="Name">整个的名字，<c>项目/甲</c>。</param>
    /// <param name="Short">只有最后一截。</param>
    /// <param name="Count">几篇带着它。只是别的标签的外面一层的，没有。</param>
    public sealed record OfTag(string Name, string Short, int Depth, int? Count, bool IsOpen) : TagRow(Depth);

    public sealed record OfDoc(DocCard Card, string Tag, int Depth) : TagRow(Depth);
}

/// <summary>全部标签，照 <c>/</c> 分层。点一个，在下面列出带它的文档。只在界面线程上用。</summary>
public sealed class TagList(AppModel model)
{
    private readonly HashSet<string> open = [];
    private readonly Dictionary<string, IReadOnlyList<DocCard>> docs = [];

    public event Action? Changed;

    public IReadOnlyList<TagRow> Rows
    {
        get
        {
            var counts = model.Tags.ToDictionary(tag => tag.Name, tag => tag.Count);
            // 只写了 `#项目/甲` 的，外面那层“项目”也要有。
            var names = counts.Keys.SelectMany(Above).ToHashSet();
            var below = names.ToLookup(name => name.LastIndexOf('/') is >= 0 and var at ? name[..at] : "");
            var rows = new List<TagRow>();
            Add("", 0);
            return rows;

            void Add(string above, int depth)
            {
                foreach (var name in Text.Natural.Sorted([.. below[above].Where(name => name.Length > 0)], name => name))
                {
                    var isOpen = open.Contains(name);
                    rows.Add(new TagRow.OfTag(name, name[(name.LastIndexOf('/') + 1)..], depth, counts.TryGetValue(name, out var count) ? count : null, isOpen));
                    if (!isOpen) continue;
                    Add(name, depth + 1);
                    if (docs.TryGetValue(name, out var cards)) rows.AddRange(cards.Select(card => new TagRow.OfDoc(card, name, depth + 1)));
                }
            }
        }
    }

    /// <summary>自己和外面的每一层。</summary>
    private static IEnumerable<string> Above(string name)
    {
        for (var at = name.Length; at > 0; at = name.LastIndexOf('/', at - 1)) yield return name[..at];
    }

    public Task Toggle(string name)
    {
        if (!open.Remove(name)) open.Add(name);
        Changed?.Invoke();
        return open.Contains(name) ? Load(name) : Task.CompletedTask;
    }

    /// <summary>展开到这一个，点了正文里的标签来的。</summary>
    public Task Expose(string name)
    {
        open.UnionWith(Above(name));
        Changed?.Invoke();
        return Load(name);
    }

    /// <summary>名单变了，展开着的重新取。</summary>
    public async Task Refresh()
    {
        foreach (var name in open.ToList()) await Load(name);
        Changed?.Invoke();
    }

    private async Task Load(string name)
    {
        // 里面一层的标签在它自己那里列，这里只列正好带这一个的。
        if (await model.Attempt(() => model.Library.Docs(name)) is not { } found) return;
        docs[name] = found;
        Changed?.Invoke();
    }
}
