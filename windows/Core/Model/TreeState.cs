using System.Globalization;

namespace Markio;

/// <summary>文件树里分的几段。</summary>
public enum TreePart { Stars, Recents, Files }

/// <summary>侧栏里的一行。</summary>
public abstract record TreeRow
{
    private TreeRow() { }

    /// <summary>一段的标题。</summary>
    public sealed record Head(TreePart Part) : TreeRow;

    public sealed record OfStar(Star Star) : TreeRow;

    public sealed record OfRecent(Recent Recent) : TreeRow;

    /// <summary>全部来源一起看的时候，每个来源占一行。</summary>
    public sealed record OfPlace(Place Place, bool IsOpen) : TreeRow;

    public sealed record OfFile(FileNode Node, PlaceId Place, int Depth, bool IsOpen) : TreeRow;

    /// <summary>正在起名字的新文件、新文件夹。</summary>
    public sealed record Fresh(int Depth) : TreeRow;

    /// <summary>是哪一行。名单换过、行数变了也认得。</summary>
    public string Key => this switch
    {
        Head it => $"head {it.Part}",
        OfStar it => $"star {it.Star.Place}/{it.Star.Path}",
        OfRecent it => $"recent {it.Recent.Id}",
        Fresh => "fresh",
        _ => KeyOf(Where!),
    };

    internal static string KeyOf(Where own) => $"file {own.Place}/{own.Path}";

    /// <summary>树里的文件、文件夹、来源在哪里。别的几段没有。</summary>
    public Where? Where => this switch { OfFile it => new Where(it.Place, it.Node.Path), OfPlace it => new Where(it.Place.Id, ""), _ => null };

    /// <summary>打字跳过去的时候比的名字。</summary>
    public string Name => this switch { OfStar it => it.Star.Name, OfRecent it => it.Recent.Name, OfPlace it => it.Place.Name, OfFile it => it.Node.Name, _ => "" };
}

/// <summary>就地起名：给已有的改名，或者给新的起名。</summary>
public abstract record Naming
{
    private Naming() { }

    public sealed record Old(Where Where) : Naming;

    public sealed record New(Where In, bool IsFolder) : Naming;
}

/// <summary>点一行：只选它、多选里加减它、从上次的地方一直选到它。</summary>
public enum Reach { Only, Toggle, Extend }

/// <summary>侧栏里的文件树：展开了哪些、选中了哪些、键盘停在哪一行。只在界面线程上用。</summary>
public sealed class TreeState
{
    public const int MostRecents = 5;

    private readonly HashSet<Where> open = [];
    private readonly HashSet<TreePart> shut = [];
    private HashSet<string> picked = [];
    private IReadOnlyList<Place> places = [];
    private IReadOnlyDictionary<PlaceId, FileTree> trees = new Dictionary<PlaceId, FileTree>();
    private IReadOnlyList<Star> stars = [];
    private IReadOnlyList<Recent> recents = [];
    private Dictionary<string, int> index = [];
    private string? anchor;

    /// <summary>要翻到的那一行还没摆出来，摆出来了再翻一次。</summary>
    private bool isWaiting;
    private PlaceId? place;
    private Naming? naming;
    private TreeOrder order;
    private bool showsExtras;

    /// <summary>从上到下的每一行。</summary>
    public IReadOnlyList<TreeRow> Rows { get; private set; } = [];

    /// <summary>“最近”和收藏里名字一样的，后面要说在哪个文件夹。</summary>
    public IReadOnlySet<string> Twins { get; private set; } = new HashSet<string>();

    /// <summary>行、选中的、停在哪里变了。</summary>
    public event Action? Changed;

    /// <summary>要翻到看得见的一行。</summary>
    public string? Goal { get; private set; }

    /// <summary>键盘停在哪一行。</summary>
    public string? Lead { get; private set; }

    public IReadOnlyCollection<Where> Open => open;

    public bool IsPicked(TreeRow row) => picked.Contains(row.Key);

    public bool IsShut(TreePart part) => shut.Contains(part);

    /// <summary>只看这一处，空的是全部来源。</summary>
    public PlaceId? Place
    {
        get => place;
        set
        {
            if (place == value) return;
            place = value;
            (picked, Lead, anchor) = ([], null, null);
            Build();
        }
    }

    public TreeOrder Order { get => order; set { order = value; Build(); } }

    /// <summary>连附件一起显示。</summary>
    public bool ShowsExtras { get => showsExtras; set { showsExtras = value; Build(); } }

    /// <summary>正在给哪一个起名字。空的是起好了、不起了。</summary>
    public Naming? Naming
    {
        get => naming;
        set
        {
            if (naming == value) return;
            naming = value;
            if (value is Naming.New fresh) Unfold(fresh.In);
            Build();
            if (value is Naming.Old old) Aim(TreeRow.KeyOf(old.Where));
            else if (value is Naming.New) Aim("fresh");
        }
    }

    /// <summary>名单换过了，照新的摆。</summary>
    public void Use(IReadOnlyList<Place> places, IReadOnlyDictionary<PlaceId, FileTree> trees, IReadOnlyList<Star> stars, IReadOnlyList<Recent> recents)
    {
        var at = Lead is { } lead ? index.GetValueOrDefault(lead, -1) : -1;
        (this.places, this.trees, this.stars, this.recents) = (places, trees, stars, recents);
        Build();
        Settle();
        // 停着的那一行没了，停在顶上来的那一行，接着按上下键不从头来。
        if (at >= 0 && at < Rows.Count && Lead is { } gone && !index.ContainsKey(gone) && Rows[at].Where is not null && !isWaiting) Lead = Rows[at].Key;
        Changed?.Invoke();
    }

    public FileNode? Node(Where own) => trees.GetValueOrDefault(own.Place)?.Node(own.Path);

    /// <summary>文件夹里面一共有几个文件，不管多深。</summary>
    public int Count(Where own) => Node(own)?.Kind == FileKind.Folder ? trees[own.Place].Files(own.Path).Count : 0;

    /// <summary>照展开的样子排成一行一行。</summary>
    private void Build()
    {
        var rows = new List<TreeRow>();
        var (mine, last) = (stars.Where(star => place is null || star.Place == place).ToList(), recents.Where(one => place is null || one.Place is null || one.Place == place).Take(MostRecents).ToList());
        Twins = mine.Select(star => star.Name).Concat(last.Select(one => one.Name)).GroupBy(name => name).Where(same => same.Count() > 1).Select(same => same.Key).ToHashSet();
        Part(TreePart.Stars, mine.ConvertAll(TreeRow (star) => new TreeRow.OfStar(star)));
        Part(TreePart.Recents, last.ConvertAll(TreeRow (one) => new TreeRow.OfRecent(one)));
        if (rows.Count > 0) rows.Add(new TreeRow.Head(TreePart.Files));
        if (rows.Count == 0 || !shut.Contains(TreePart.Files))
        {
            if (place is { } only) Add(new Where(only, ""), 0);
            else
            {
                foreach (var one in places)
                {
                    var own = new Where(one.Id, "");
                    rows.Add(new TreeRow.OfPlace(one, open.Contains(own)));
                    if (open.Contains(own)) Add(own, 1);
                }
            }
        }
        (Rows, index) = (rows, []);
        for (var at = 0; at < rows.Count; at++) index.TryAdd(rows[at].Key, at);
        if (isWaiting && Goal is { } goal) Aim(goal);
        Changed?.Invoke();

        void Part(TreePart part, List<TreeRow> some)
        {
            if (some.Count == 0) return;
            rows.Add(new TreeRow.Head(part));
            if (!shut.Contains(part)) rows.AddRange(some);
        }

        void Add(Where folder, int depth)
        {
            if (naming is Naming.New fresh && fresh.In == folder) rows.Add(new TreeRow.Fresh(depth));
            if (!trees.TryGetValue(folder.Place, out var tree)) return;
            foreach (var node in tree.Children(folder.Path, order, showsExtras))
            {
                var own = new Where(folder.Place, node.Path);
                var isOpen = node.Kind == FileKind.Folder && open.Contains(own);
                rows.Add(new TreeRow.OfFile(node, folder.Place, depth, isOpen));
                if (isOpen) Add(own, depth + 1);
            }
        }
    }

    // 展开

    public void Toggle(Where own) => Set(own, !open.Contains(own));

    public void Set(Where own, bool isOpen)
    {
        if (!(isOpen ? open.Add(own) : open.Remove(own))) return;
        if (!isOpen) Settle();
        Build();
    }

    public void Toggle(TreePart part)
    {
        if (!shut.Remove(part)) shut.Add(part);
        Settle();
        Build();
    }

    public void ShutAll()
    {
        open.Clear();
        Settle();
        Build();
    }

    private void Unfold(Where folder)
    {
        shut.Remove(TreePart.Files);
        for (var own = folder; own is not null; own = own.Above)
        {
            // 只看一处的时候，来源自己不占一行，也不用展开。
            if (own.Path.Length > 0 || place is null) open.Add(own);
        }
    }

    /// <summary>让这个文件夹里面的都看得见：正看着别的来源就换过去，上面几层都展开。</summary>
    public void Expose(Where folder)
    {
        if (place is { } only && only != folder.Place) place = folder.Place;
        Unfold(folder);
        Build();
    }

    internal void Restore(IEnumerable<Where> open, PlaceId? place)
    {
        this.open.Clear();
        this.open.UnionWith(open);
        this.place = place;
        Build();
    }

    /// <summary>展开到这一个，选中它，翻到看得见。正只看着别的来源时不动。</summary>
    public void Reveal(Where own)
    {
        if (place is { } only && only != own.Place) return;
        if (own.Above is { } above) Unfold(above);
        Build();
        Pick(TreeRow.KeyOf(own));
    }

    /// <summary>改了名、挪了位置，展开着的和选中的跟着走。</summary>
    public void Follow(Where old, Where now)
    {
        var moved = open.Select(Moved).ToList();
        open.Clear();
        open.UnionWith(moved);
        picked = [.. picked.Select(MovedKey)];
        (Lead, anchor) = (Lead is { } lead ? MovedKey(lead) : null, anchor is { } from ? MovedKey(from) : null);
        Build();

        Where Moved(Where own) => own == old ? now : own.IsInside(old) ? new Where(now.Place, now.Path + own.Path[old.Path.Length..]) : own;

        string MovedKey(string key)
        {
            var (from, to) = (TreeRow.KeyOf(old), TreeRow.KeyOf(now));
            return key == from ? to : key.StartsWith(from + "/", StringComparison.Ordinal) ? to + key[from.Length..] : key;
        }
    }

    // 选

    public void Pick(TreeRow row, Reach reach = Reach.Only) => Pick(row.Key, reach);

    private void Pick(string key, Reach reach = Reach.Only)
    {
        switch (reach)
        {
            case Reach.Toggle:
                if (!picked.Remove(key)) picked.Add(key);
                anchor = key;
                break;
            case Reach.Extend when anchor is { } start && index.TryGetValue(start, out var from) && index.TryGetValue(key, out var to):
                picked = [.. Rows.Skip(Math.Min(from, to)).Take(Math.Abs(from - to) + 1).Where(row => row is not TreeRow.Head).Select(row => row.Key)];
                break;
            default:
                (picked, anchor) = ([key], key);
                break;
        }
        Lead = key;
        Aim(key);
        Changed?.Invoke();
    }

    /// <summary>翻到这一行。改完名、刚建好的，要等名单换过才有它。</summary>
    private void Aim(string key) => (Goal, isWaiting) = (key, !index.ContainsKey(key));

    /// <summary>界面翻到了。</summary>
    public void Arrived()
    {
        if (!isWaiting) Goal = null;
    }

    /// <summary>没了的、收起来看不见的，不再算选中。不然按一下删除，删掉的是看不见的那几个。</summary>
    private void Settle() => picked.RemoveWhere(key => key.StartsWith("file ", StringComparison.Ordinal) && !IsSeen(WhereOf(key)));

    private static Where WhereOf(string key) => new(Guid.Parse(key.AsSpan(5, 36)), key[42..]);

    private bool IsSeen(Where own)
    {
        if (shut.Contains(TreePart.Files)) return false;
        // 名单还没来的先不管。
        if (own.Path.Length > 0 && trees.TryGetValue(own.Place, out var tree) && !tree.IsPartial && tree.Node(own.Path) is null) return false;
        for (var above = own.Above; above is not null && !(above.Path.Length == 0 && place is not null); above = above.Above)
        {
            if (!open.Contains(above)) return false;
        }
        return true;
    }

    public TreeRow? LeadRow => Lead is { } lead && index.TryGetValue(lead, out var at) ? Rows[at] : null;

    /// <summary>上下移动，分段的标题跳过去。</summary>
    public void Move(int step, bool isExtending = false)
    {
        var at = Lead is { } lead && index.TryGetValue(lead, out var now) ? now : step > 0 ? -1 : Rows.Count;
        do at += step;
        while (at >= 0 && at < Rows.Count && Rows[at] is TreeRow.Head);
        if (at >= 0 && at < Rows.Count) Pick(Rows[at].Key, isExtending ? Reach.Extend : Reach.Only);
    }

    public void MoveToEnd(bool isBottom)
    {
        Lead = null;
        Move(isBottom ? -1 : 1);
    }

    /// <summary>右键：没展开的展开，展开了的进到里面第一个。</summary>
    public void GoIn()
    {
        if (LeadRow is not { Where: { } own } row || row is TreeRow.OfFile { Node.Kind: not FileKind.Folder }) return;
        if (open.Contains(own)) Move(1);
        else Set(own, true);
    }

    /// <summary>左键：展开着的收起来，不然回到外面一层。</summary>
    public void GoOut()
    {
        if (LeadRow?.Where is not { } own) return;
        if (open.Contains(own)) Set(own, false);
        else if (own.Above is { } above && index.ContainsKey(TreeRow.KeyOf(above))) Pick(TreeRow.KeyOf(above));
    }

    /// <summary>连着打几个字，跳到名字以它开头的下一个。</summary>
    public void Jump(string letters)
    {
        var from = Lead is { } lead ? index.GetValueOrDefault(lead, -1) : -1;
        // 只打了一个字的时候往下一个找，接着打的停在原处也算。
        var start = letters.Length > 1 ? Math.Max(from, 0) : from + 1;
        var compare = CultureInfo.GetCultureInfo("zh-Hans").CompareInfo;
        for (var step = 0; step < Rows.Count; step++)
        {
            var row = Rows[(start + step) % Rows.Count];
            if (!compare.IsPrefix(row.Name, letters, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreWidth) || row.Name.Length == 0) continue;
            Pick(row.Key);
            return;
        }
    }

    /// <summary>选中的文件和文件夹。选中的文件夹里面的不再单独算。</summary>
    public IReadOnlyList<Where> Picked
    {
        get
        {
            var all = picked.Where(key => key.StartsWith("file ", StringComparison.Ordinal)).Select(WhereOf).Where(own => own.Path.Length > 0).ToHashSet();
            return [.. all.Where(own => !Above(own).Any(all.Contains)).OrderBy(own => own.Place).ThenBy(own => own.Path, StringComparer.Ordinal)];

            static IEnumerable<Where> Above(Where own)
            {
                for (var at = own.Above; at is not null; at = at.Above) yield return at;
            }
        }
    }

    /// <summary>新的放在哪个文件夹里：选中的文件夹里面，或者选中的文件旁边。没选着、又在看全部来源的是空的。</summary>
    public Where? Room => LeadRow?.Where is { } own ? own.Path.Length == 0 || Node(own)?.Kind == FileKind.Folder ? own : own.Above : place is { } only ? new Where(only, "") : null;
}
