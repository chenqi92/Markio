namespace Markio;

/// <summary>窗口里开着的一篇。</summary>
/// <param name="IsPassing">只是看一眼，再点另一篇就换掉它。</param>
/// <param name="IsPinned">固定在最前面。</param>
public sealed record Tab(DocId Id, PlaceId Place, string Path, bool IsPassing = false, bool IsPinned = false)
{
    internal static Tab Of(DocCard card, bool isPassing = false) => new(card.Id, card.Place, card.Path, isPassing);

    /// <summary>和树里显示的一样，<c>.md</c> 不带扩展名。</summary>
    public string Name => FileNode.ShownName(Path);

    /// <summary>直接打开的文件，不在哪个来源里。</summary>
    public bool IsLoose => Place == Id;
}

/// <summary>一个窗口里开着的几篇，排成一排标签。只在界面线程上用。</summary>
public sealed class Tabs
{
    /// <summary>能一直往回恢复这么多个。</summary>
    private const int MostClosed = 20;

    private readonly List<Tab> list = [];
    private readonly List<DocId> used = [];
    private readonly List<(Tab Tab, int At)> closed = [];

    /// <summary>每一篇上次停在哪里、用哪种看法。没点到的、关掉了的都在这里。</summary>
    internal Dictionary<DocId, Session.Tab> Views { get; } = [];

    /// <summary>从左到右，固定的在前。</summary>
    public IReadOnlyList<Tab> List => list;

    /// <summary>最近用过的在前。</summary>
    public IReadOnlyList<DocId> Used => used;

    /// <summary>关掉的，最近的在后。</summary>
    public IReadOnlyList<Tab> Closed => closed.ConvertAll(one => one.Tab);

    /// <summary>关掉的，和它们原来排在第几个。</summary>
    internal IReadOnlyList<(Tab Tab, int At)> ClosedAt => closed;

    /// <summary>开了、关了、换了先后。</summary>
    public event Action? Changed;

    /// <summary>正按住 Ctrl 挨个换，先不改先后。</summary>
    public bool IsCycling => cycling is not null;
    private int? cycling;

    public Tab? this[DocId id] => list.Find(tab => tab.Id == id);

    private int IndexOf(DocId id) => list.FindIndex(tab => tab.Id == id);

    /// <summary>固定的几个有多少。</summary>
    private int Pinned => list.Count(tab => tab.IsPinned);

    /// <summary>名字一样的，后面跟上所在的文件夹才分得清。不用就是空的。</summary>
    public string? Hint(Tab tab) => list.Exists(other => other.Id != tab.Id && other.Name == tab.Name) && Paths.Folder(tab.Path) is { Length: > 0 } folder ? Paths.Name(folder) : null;

    // 开

    /// <summary>换到这一篇，没有就在 <paramref name="after"/> 后面添一个。返回让开的那一个：只是看一眼的，换掉就不留。</summary>
    internal DocId? Open(DocCard card, DocId? after, bool isPassing = false)
    {
        Touch(card.Id);
        if (IndexOf(card.Id) is >= 0 and var at)
        {
            if (!isPassing) Keep(card.Id);
            Changed?.Invoke();
            return null;
        }
        closed.RemoveAll(one => one.Tab.Id == card.Id);
        if (isPassing && list.FindIndex(tab => tab.IsPassing) is >= 0 and var passing)
        {
            var old = list[passing].Id;
            list[passing] = Tab.Of(card, isPassing: true);
            used.Remove(old);
            Changed?.Invoke();
            return old;
        }
        var next = after is { } last && IndexOf(last) is >= 0 and var before ? before + 1 : list.Count;
        list.Insert(Math.Max(next, Pinned), Tab.Of(card, isPassing));
        Changed?.Invoke();
        return null;
    }

    /// <summary>用到了它，排到最近用过的最前面。</summary>
    internal void Touch(DocId id)
    {
        if (IsCycling) return;
        used.Remove(id);
        used.Insert(0, id);
    }

    /// <summary>开始改了、双击了、拖动了，就不再是看一眼。</summary>
    public void Keep(DocId id)
    {
        if (IndexOf(id) is not (>= 0 and var at) || !list[at].IsPassing) return;
        list[at] = list[at] with { IsPassing = false };
        Changed?.Invoke();
    }

    public void Pin(DocId id, bool isPinned)
    {
        if (IndexOf(id) is not (>= 0 and var at) || list[at].IsPinned == isPinned) return;
        var tab = list[at] with { IsPinned = isPinned, IsPassing = false };
        list.RemoveAt(at);
        list.Insert(Pinned, tab);
        Changed?.Invoke();
    }

    // 关

    internal void Close(IEnumerable<DocId> ids)
    {
        foreach (var id in ids)
        {
            if (IndexOf(id) is not (>= 0 and var at)) continue;
            closed.Add((list[at], at));
            list.RemoveAt(at);
            used.Remove(id);
        }
        if (closed.Count > MostClosed) closed.RemoveRange(0, closed.Count - MostClosed);
        Changed?.Invoke();
    }

    /// <summary>来源断开了、文件没了，不留着让人恢复。</summary>
    internal void Forget(IReadOnlyCollection<DocId> ids)
    {
        Close(ids);
        closed.RemoveAll(one => ids.Contains(one.Tab.Id));
    }

    /// <summary>刚关掉的那一个放回原处。<paramref name="card"/> 是它现在的名字和位置，空的是已经没了，不放回来。</summary>
    internal void Reopen(DocCard? card)
    {
        if (closed.Count == 0) return;
        var (old, at) = closed[^1];
        closed.RemoveAt(closed.Count - 1);
        if (card is null) return;
        if (IndexOf(old.Id) < 0) list.Insert(old.IsPinned ? Math.Min(at, Pinned) : Math.Clamp(at, Pinned, list.Count), old with { Place = card.Place, Path = card.Path });
        Touch(old.Id);
        Changed?.Invoke();
    }

    public enum Others { All, Rest, Left, Right }

    /// <summary>相对于这一个，要关哪几个。固定着的不跟着关。</summary>
    public IReadOnlyList<DocId> Ids(Others which, DocId? of = null)
    {
        var at = of is { } id ? IndexOf(id) : -1;
        if (at < 0 && which != Others.All) return [];
        var some = which switch
        {
            Others.Rest => list.Where((_, index) => index != at),
            Others.Left => list.Take(at),
            Others.Right => list.Skip(at + 1),
            _ => list,
        };
        return [.. some.Where(tab => !tab.IsPinned).Select(tab => tab.Id)];
    }

    // 换地方

    /// <summary>拖到第几个的位置上。</summary>
    public void Move(DocId id, int goal)
    {
        if (IndexOf(id) is not (>= 0 and var at)) return;
        var tab = list[at] with { IsPassing = false };
        list.RemoveAt(at);
        list.Insert(tab.IsPinned ? Math.Clamp(goal, 0, Pinned) : Math.Clamp(goal, Pinned, list.Count), tab);
        Changed?.Invoke();
    }

    /// <summary>左右隔壁，到头了绕回去。</summary>
    public DocId? Beside(DocId? id, int step)
    {
        if (list.Count == 0) return null;
        if (id is not { } own || IndexOf(own) is not (>= 0 and var at)) return list[step > 0 ? 0 : ^1].Id;
        return list[((at + step) % list.Count + list.Count) % list.Count].Id;
    }

    /// <summary>按最近用过的先后换。按住 Ctrl 接着往下数，松开时叫 <see cref="Settle"/> 才算定下来。</summary>
    internal DocId? Cycle(int step, DocId? from)
    {
        if (used.Count == 0) return null;
        // 停在书架上的时候，头一下回到最近看的那一篇。
        var at = cycling ?? (from is { } id ? used.IndexOf(id) : -1);
        cycling = ((at < 0 && step < 0 ? 0 : at) + step + used.Count) % used.Count;
        return used[cycling.Value];
    }

    internal void Settle(DocId? on)
    {
        if (cycling is null) return;
        cycling = null;
        if (on is { } id) Touch(id);
    }

    /// <summary>改了名、挪了位置的跟着变，找不到的留着原来的名字。</summary>
    internal void Follow(Func<DocId, DocCard?> cardOf)
    {
        var isNew = false;
        for (var at = 0; at < list.Count; at++)
        {
            if (cardOf(list[at].Id) is not { } card || (card.Place, card.Path) == (list[at].Place, list[at].Path)) continue;
            list[at] = list[at] with { Place = card.Place, Path = card.Path };
            isNew = true;
        }
        if (isNew) Changed?.Invoke();
    }

    /// <summary>重开应用时放回来。</summary>
    internal void Restore(IEnumerable<Tab> tabs, IEnumerable<DocId> used, IEnumerable<(Tab, int)> closed)
    {
        list.Clear();
        list.AddRange(tabs);
        this.used.Clear();
        this.used.AddRange(used);
        this.closed.Clear();
        this.closed.AddRange(closed);
        Changed?.Invoke();
    }
}

/// <summary>看过的地方，前进后退用。</summary>
internal sealed class Journey
{
    /// <param name="Doc">空的是停在书架这一边。</param>
    public readonly record struct Stop(DocId? Doc, int Place = 0);

    private const int Most = 100;
    private readonly List<Stop> back = [], ahead = [];

    public bool CanGoBack => back.Count > 0;
    public bool CanGoAhead => ahead.Count > 0;

    /// <summary>要离开 <paramref name="here"/> 去别处了。</summary>
    public void Leave(Stop here)
    {
        ahead.Clear();
        if (back.Count == 0 || back[^1] != here) back.Add(here);
        if (back.Count > Most) back.RemoveAt(0);
    }

    /// <summary>退一步或者进一步。<paramref name="isThere"/> 说那里还去不去得了，去不了的跳过去。</summary>
    public Stop? Go(bool isBack, Stop here, Func<Stop, bool> isThere)
    {
        var (from, to) = isBack ? (back, ahead) : (ahead, back);
        while (from.Count > 0)
        {
            var next = from[^1];
            from.RemoveAt(from.Count - 1);
            // 就是现在这里的，退了等于没退。
            if (next == here || !isThere(next)) continue;
            to.Add(here);
            return next;
        }
        return null;
    }
}
