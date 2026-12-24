using Markio.Text;

namespace Markio;

/// <summary>一层里怎么排。文件夹总在前面。<c>Modified</c> 是新改的在前，文件夹还照名字。</summary>
public enum TreeOrder : byte { Name, NameDown, Modified }

/// <summary>一处来源的全部文件，按文件夹分好，不排序。用到哪个文件夹才排哪个，排过的记着。哪个线程上都能看。</summary>
public sealed class FileTree
{
    private readonly Dictionary<string, Group> folders;

    internal FileTree(PlaceId place, bool isPartial, Dictionary<string, Group> folders) => (Place, IsPartial, this.folders) = (place, isPartial, folders);

    public PlaceId Place { get; }

    /// <summary>还没看过磁盘，只有上次记得的文档。看完了会说一声 <see cref="LibraryEvent.Docs"/>，再来要一份就全了。</summary>
    public bool IsPartial { get; }

    /// <summary>一个文件夹里依次显示什么。</summary>
    /// <param name="folder">最外层是空的。</param>
    /// <param name="showsExtras">连附件一起。</param>
    public IReadOnlyList<FileNode> Children(string folder = "", TreeOrder order = TreeOrder.Name, bool showsExtras = false)
    {
        if (!folders.TryGetValue(folder, out var group)) return [];
        var all = group.Sorted(order);
        return showsExtras || all.TrueForAll(IsPlain) ? all : all.FindAll(IsPlain);
    }

    /// <summary>在不在，是什么。</summary>
    public FileNode? Node(string path) => folders.GetValueOrDefault(Paths.Folder(path))?.Nodes.GetValueOrDefault(Paths.Name(path));

    /// <summary>一个文件夹下面的全部文件，不管多深，先后不定。</summary>
    public List<FileNode> Files(string folder = "")
    {
        var (output, rest) = (new List<FileNode>(), new Stack<string>([folder]));
        while (rest.TryPop(out var next))
        {
            if (!folders.TryGetValue(next, out var group)) continue;
            foreach (var node in group.Nodes.Values)
            {
                if (node.Kind == FileKind.Folder) rest.Push(node.Path);
                else output.Add(node);
            }
        }
        return output;
    }

    /// <summary>一个文件夹里全是代码工程的依赖和产物。</summary>
    internal bool IsAside(string folder) => folder.Length > 0 && Files(folder) is { Count: > 0 } all && all.TrueForAll(node => node.IsAside);

    /// <summary>照树里从上到下的样子一个个给。走到哪个文件夹才排哪个。</summary>
    internal IEnumerable<FileNode> Walk(string folder)
    {
        var rest = new Stack<FileNode>(Children(folder, showsExtras: true).Reverse());
        while (rest.TryPop(out var node))
        {
            if (node.Kind != FileKind.Folder) yield return node;
            else foreach (var child in Children(node.Path, showsExtras: true).Reverse()) rest.Push(child);
        }
    }

    /// <summary>不看附件的时候要不要显示。文件夹要往下看：一层层下去有能看的，或者什么都没有，才显示。</summary>
    private bool IsPlain(FileNode node) => node.Kind switch
    {
        FileKind.Doc or FileKind.Text => true,
        FileKind.Folder => !folders.TryGetValue(node.Path, out var group) || group.HasWords || group.Nodes.Count == 0 || group.Folders.Exists(IsPlain),
        _ => false,
    };

    /// <summary>一个文件夹里的，按文件名放着。</summary>
    internal sealed class Group
    {
        private readonly Lock gate = new();
        private readonly Dictionary<TreeOrder, List<FileNode>> ready = [];

        public Dictionary<string, FileNode> Nodes { get; }
        public List<FileNode> Folders { get; }
        public bool HasWords { get; }

        /// <param name="old">变之前的。只变了几个的话，原来排好的接着用，不从头排。</param>
        public Group(Dictionary<string, FileNode> nodes, Group? old)
        {
            Nodes = nodes;
            Folders = [.. nodes.Values.Where(node => node.Kind == FileKind.Folder)];
            HasWords = nodes.Values.Any(node => node.Kind is FileKind.Doc or FileKind.Text);
            if (old is null) return;
            List<(TreeOrder Order, List<FileNode> List)> sorted;
            lock (old.gate) sorted = [.. old.ready.Select(one => (one.Key, one.Value))];
            if (sorted.Count == 0) return;
            var fresh = nodes.Where(one => old.Nodes.GetValueOrDefault(one.Key) != one.Value).Select(one => one.Value).ToList();
            var gone = old.Nodes.Where(one => nodes.GetValueOrDefault(one.Key) != one.Value).Select(one => one.Value).ToHashSet();
            if (fresh.Count + gone.Count > 64) return;
            foreach (var (order, list) in sorted)
            {
                var next = list.FindAll(node => !gone.Contains(node));
                foreach (var node in fresh) next.Insert(Finder.FirstPast(next, other => Compare(other, node, order) > 0), node);
                ready[order] = next;
            }
        }

        public List<FileNode> Sorted(TreeOrder order)
        {
            lock (gate) return ready.TryGetValue(order, out var done) ? done : ready[order] = Sort(order);
        }

        private List<FileNode> Sort(TreeOrder order)
        {
            var files = Nodes.Values.Where(node => node.Kind != FileKind.Folder);
            if (order == TreeOrder.Modified) return [.. ByName(Folders), .. ByName(files).OrderByDescending(node => node.Modified)];
            var (first, rest) = (ByName(Folders), ByName(files));
            if (order == TreeOrder.NameDown)
            {
                first.Reverse();
                rest.Reverse();
            }
            return [.. first, .. rest];
        }

        /// <summary>名字分不出先后的看路径，每次都一样。</summary>
        private static List<FileNode> ByName(IEnumerable<FileNode> nodes) => Natural.Sorted([.. nodes.OrderBy(node => node.Path, StringComparer.Ordinal)], node => node.Name);

        private static int Compare(FileNode one, FileNode other, TreeOrder order)
        {
            var isFolder = one.Kind == FileKind.Folder;
            if (isFolder != (other.Kind == FileKind.Folder)) return isFolder ? -1 : 1;
            if (order == TreeOrder.Modified && !isFolder && other.Modified.CompareTo(one.Modified) is not 0 and var newer) return newer;
            var name = Natural.Compare(one.Name, other.Name) is not 0 and var less ? less : string.CompareOrdinal(one.Path, other.Path);
            return order == TreeOrder.NameDown ? -name : name;
        }
    }
}

/// <summary>一处来源里有哪些文件。应用自己动了哪个就改哪个，看过磁盘再整个换上。都在 <see cref="Shelf"/> 的锁里动。</summary>
internal sealed class Files
{
    private Dictionary<string, Dictionary<string, FileNode>> folders = Start();

    /// <summary>上次给出去的，和那以后变过的文件夹。</summary>
    private readonly Dictionary<string, FileTree.Group> given = Paths.Table<FileTree.Group>();
    private readonly HashSet<string> stale = Paths.Set([""]);

    /// <summary>看过磁盘了，是全的。</summary>
    public bool IsWhole { get; set; }

    private static Dictionary<string, Dictionary<string, FileNode>> Start()
    {
        var start = Paths.Table<Dictionary<string, FileNode>>();
        start.Add("", Paths.Table<FileNode>());
        return start;
    }

    /// <summary>这一层的，没有就连上面几层一起补上。</summary>
    private Dictionary<string, FileNode> At(string folder)
    {
        if (!folders.TryGetValue(folder, out var group))
        {
            Put(new FileNode(folder, FileKind.Folder));
            group = folders[folder];
        }
        return group;
    }

    /// <summary>上面几层没有的也补上。原来就有的文件夹不动。</summary>
    public void Put(FileNode node)
    {
        var above = Paths.Folder(node.Path);
        var group = At(above);
        if (node.Kind == FileKind.Folder)
        {
            if (!folders.TryAdd(node.Path, Paths.Table<FileNode>())) return;
            stale.Add(node.Path);
        }
        group[Paths.Name(node.Path)] = node;
        stale.Add(above);
    }

    /// <summary>一下子放很多文件，已经有的不换。</summary>
    public void Fill(IEnumerable<FileNode> nodes)
    {
        var (here, group) = ("", folders[""]);
        stale.Add("");
        foreach (var node in nodes)
        {
            var above = Paths.Folder(node.Path);
            if (above != here)
            {
                (here, group) = (above, At(above));
                stale.Add(above);
            }
            group.TryAdd(Paths.Name(node.Path), node);
        }
    }

    /// <summary>一个文件，或者整个文件夹。</summary>
    public void Drop(string path)
    {
        var above = Paths.Folder(path);
        if (!folders.TryGetValue(above, out var group) || !group.Remove(Paths.Name(path), out var node)) return;
        stale.Add(above);
        if (node.Kind != FileKind.Folder) return;
        var rest = new Stack<string>([path]);
        while (rest.TryPop(out var next))
        {
            if (!folders.Remove(next, out var inside)) continue;
            stale.Add(next);
            foreach (var child in inside.Values) if (child.Kind == FileKind.Folder) rest.Push(child.Path);
        }
    }

    public FileNode? Node(string path) => folders.GetValueOrDefault(Paths.Folder(path))?.GetValueOrDefault(Paths.Name(path));

    /// <summary>下面的全部，文件夹也在里面，外面的在前。</summary>
    public List<FileNode> All(string folder = "")
    {
        var (output, rest) = (new List<FileNode>(), new Queue<string>([folder]));
        while (rest.TryDequeue(out var next))
        {
            if (!folders.TryGetValue(next, out var group)) continue;
            foreach (var node in group.Values)
            {
                output.Add(node);
                if (node.Kind == FileKind.Folder) rest.Enqueue(node.Path);
            }
        }
        return output;
    }

    /// <summary>换成新看到的，返回和原来一不一样。和原来一样的文件夹不算变过。</summary>
    public bool Replace(Files fresh)
    {
        var changed = fresh.folders.Where(one => !folders.TryGetValue(one.Key, out var old) || !IsSame(old, one.Value)).Select(one => one.Key)
            .Concat(folders.Keys.Where(path => !fresh.folders.ContainsKey(path))).ToList();
        stale.UnionWith(changed);
        var isNew = changed.Count > 0 || IsWhole != fresh.IsWhole;
        (folders, IsWhole) = (fresh.folders, fresh.IsWhole);
        return isNew;
    }

    private static bool IsSame(Dictionary<string, FileNode> one, Dictionary<string, FileNode> other) =>
        one.Count == other.Count && one.All(node => other.GetValueOrDefault(node.Key) == node.Value);

    /// <summary>给出去的那一份不会再变。</summary>
    public FileTree Tree(PlaceId place)
    {
        foreach (var path in stale)
        {
            if (folders.TryGetValue(path, out var group)) given[path] = new FileTree.Group(new Dictionary<string, FileNode>(group, Paths.It), given.GetValueOrDefault(path));
            else given.Remove(path);
        }
        stale.Clear();
        return new FileTree(place, !IsWhole, new Dictionary<string, FileTree.Group>(given, Paths.It));
    }
}
