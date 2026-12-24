using Markio.Text;

namespace Markio.Writing;

/// <summary>在这一篇里找和换。三种看法共用这一条，找到的地方两面都标出来。只在界面线程上用。</summary>
public sealed class Finding
{
    /// <summary>一篇里最多标这么多处，再多数得清也看不过来。</summary>
    private const int Most = 100_000;

    private readonly Editor editor;
    private Query query = new("");
    private CancellationTokenSource? looking;

    /// <summary>从哪里开始找：打开这一条的时候光标在的地方。</summary>
    private int start;

    internal Finding(Editor editor) => this.editor = editor;

    public event Action? Changed;

    public bool IsShown { get; private set; }
    public bool IsReplacing { get; set; }

    /// <summary>换成什么。</summary>
    public string Filler { get; set; } = "";

    /// <summary>只在这几段里面找，空的是整篇。</summary>
    public IReadOnlyList<Span>? Scope { get; private set; }
    public IReadOnlyList<Hit> Hits { get; private set; } = [];

    /// <summary>停在第几处。</summary>
    public int? At { get; private set; }

    /// <summary>正则写错了，错在哪里。</summary>
    public string? Failure { get; private set; }

    public Query Query
    {
        get => query;
        set
        {
            if (query == value) return;
            query = value;
            _ = Look(isMoving: true);
        }
    }

    /// <summary>一句话说清找到了多少。</summary>
    public string Summary
    {
        get
        {
            if (Failure is not null) return Failure;
            if (query.Words.Length == 0) return "";
            if (Hits.Count == 0) return "没有";
            var count = Hits.Count >= Most ? $"{Most}+" : $"{Hits.Count}";
            return At is { } at ? $"{at + 1} / {count}" : count;
        }
    }

    // 开关

    public void Open(bool isReplacing)
    {
        var select = editor.Selected;
        start = select.Start;
        if (isReplacing && !editor.IsLocked) IsReplacing = true;
        IsShown = true;
        // 选中了一行以内的字，多半就是要找它。
        if (select.Length is > 0 and <= 200 && !query.IsRegex && editor.Draft.Words(select) is var picked && picked.IndexOfAny(['\n', '\r']) < 0) query = query with { Words = picked };
        _ = Look(isMoving: true);
    }

    public void Close()
    {
        looking?.Cancel();
        (IsShown, Hits, At, Scope, Failure) = (false, [], null, null, null);
        Told();
    }

    /// <summary>只在选中的里面找，再按一下是整篇。</summary>
    public Task ToggleScope()
    {
        if (Scope is not null) Scope = null;
        else if (editor.IsCoding && editor.Carets.Ranges.Any(it => !it.IsEmpty)) Scope = [.. editor.Carets.Ranges.Where(it => !it.IsEmpty)];
        else if (!editor.Selected.IsEmpty) Scope = [editor.Selected];
        else return Task.CompletedTask;
        return Look(isMoving: false);
    }

    private void Told()
    {
        editor.Mark(Hits.Select(it => it.Range).ToList(), At);
        Changed?.Invoke();
    }

    // 找

    /// <summary>停一下再找，长文在后台找。</summary>
    /// <param name="isMoving">找到了就翻过去。</param>
    /// <param name="wait">停多少毫秒。</param>
    internal async Task Look(bool isMoving, int wait = 40)
    {
        looking?.Cancel();
        if (!IsShown) return;
        Finder finder;
        try
        {
            finder = new Finder(query);
        }
        catch (QueryException error)
        {
            (Failure, Hits, At) = (error.Message, [], null);
            Told();
            return;
        }
        Failure = null;
        var mine = looking = new CancellationTokenSource();
        List<Hit> found;
        try
        {
            if (wait > 0) await Task.Delay(wait, mine.Token);
            var (text, scope) = (editor.Draft.Text, Scope);
            found = await Task.Run(() => finder.All(text, scope, Most, mine.Token), mine.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (mine.IsCancellationRequested) return;
        Hits = found;
        if (isMoving)
        {
            At = found.Count == 0 ? null : found.FindIndex(it => it.Range.Start >= start) is >= 0 and var next ? next : 0;
            if (At is { } at) editor.Reveal(Hits[at].Range);
        }
        // 改过字，停在的那一处可能没了，也可能挪了。
        else At = found.FindIndex(it => it.Range == editor.Selected) is >= 0 and var same ? same : null;
        Told();
    }

    public void Go(bool isBackward)
    {
        if (Finder.Next(At is { } at ? Hits[at].Range : editor.Selected, Hits, isBackward) is not { } next) return;
        (At, start) = (next, Hits[next].Range.Start);
        editor.Reveal(Hits[next].Range);
        Told();
    }

    /// <summary>文字改了。没找完之前，标着的先跟着字挪。</summary>
    internal void Edited(Values<TextEdit> edits)
    {
        if (!IsShown) return;
        var trail = new Trail(edits.Reverse().ToList());
        var ranges = edits.Select(it => it.Range).ToList();
        Scope = Scope?.Select(trail.Place).ToList();
        // 几千处一起换的不一处处对，马上就重新找了。
        Hits = edits.Count > 1000 ? [] : [.. Hits.Where(hit => !ranges.Exists(range => hit.Range.Start < range.End && range.Start < hit.Range.End || range.IsEmpty && hit.Range.Start < range.Start && range.Start < hit.Range.End))
            .Select(hit => new Hit(trail.Place(hit.Range)))];
        At = null;
        Told();
        _ = Look(isMoving: false, 120);
    }

    // 换

    /// <summary>换掉停着的这一处，去下一处。</summary>
    public async Task Replace()
    {
        if (At is not { } at || Failure is not null)
        {
            Go(isBackward: false);
            return;
        }
        // 存着的分组可能是改之前的，照现在的字再认一遍。
        var (text, range, finder) = (editor.Draft.Text, Hits[at].Range, new Finder(query));
        var lines = editor.Draft.Lines;
        var around = new Span(lines.Start(lines.LineAt(range.Start)), lines.Range(lines.LineAt(Math.Max(range.Start, range.End - 1))).End);
        if (finder.All(text, [around]).FindIndex(it => it.Range == range) is not (>= 0 and var own))
        {
            await Look(isMoving: true);
            return;
        }
        var words = finder.Replacement(finder.All(text, [around])[own], text, Filler);
        editor.Change(new TextChange([new TextEdit(range, words)], Span.At(range.Start + words.Length)));
        start = range.Start + words.Length;
        await Look(isMoving: true, 0);
    }

    /// <summary>全部换掉，算一步撤销。返回换了几处。</summary>
    public async Task<int> ReplaceAll()
    {
        if (editor.IsLocked || Failure is not null || query.Words.Length == 0) return 0;
        var (finder, filler, scope) = (new Finder(query), Filler, Scope);
        while (true)
        {
            var (text, state) = (editor.Draft.Text, editor.Draft.State);
            var change = await Task.Run(() => finder.Change(finder.All(text, scope), text, filler));
            // 算的时候又写了字，照新的再来。
            if (editor.Draft.State != state) continue;
            if (change.Edits.Count > 0) editor.Change(change);
            await Look(isMoving: false, 0);
            return change.Edits.Count;
        }
    }

    /// <summary>找到的都选上，变成几个光标。</summary>
    public void PickAll()
    {
        if (Hits.Count == 0 || editor.Mode == ViewMode.Page) return;
        var carets = new Carets(Hits.Select(it => it.Range));
        Close();
        editor.Hold(carets);
    }
}
