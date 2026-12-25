using System.Diagnostics;
using Markio.Text;

namespace Markio;

/// <summary>在哪里找：全部来源、一处来源、一个文件夹、开着的标签。</summary>
public abstract record SweepReach
{
    private SweepReach() { }

    public sealed record All : SweepReach { public static readonly All It = new(); }

    public sealed record InPlace(PlaceId Place) : SweepReach;

    public sealed record InFolder(Where Folder) : SweepReach;

    public sealed record Tabs : SweepReach { public static readonly Tabs It = new(); }
}

/// <summary>找到的一处。</summary>
/// <param name="Range">在整篇里的位置，跳过去用。</param>
/// <param name="Hit">照字面找到的才能换。按意思分开写的词找到的是空的。</param>
public sealed record SweepLine(string Key, Span Range, string Text, Values<Span> Marks, LineHit? Hit = null);

/// <summary>一个文件里找到的，或者为什么没能找它。</summary>
/// <param name="Found">照字面找到的原样，换的时候交回去。</param>
public sealed record SweepFile(string Key, Where Where, DocId? Doc, IReadOnlyList<SweepLine> Lines, FileHits? Found = null)
{
    public string? Skipped => Found?.Skipped;
}

/// <summary>结果里的一行。</summary>
public abstract record SweepRow
{
    private SweepRow() { }

    public sealed record OfFile(SweepFile File, bool IsOpen) : SweepRow;

    public sealed record OfLine(SweepLine Line, SweepFile File) : SweepRow;

    /// <summary>有几个没能找。</summary>
    public sealed record SkippedHead(int Count, bool IsOpen) : SweepRow;

    public sealed record Skipped(SweepFile File) : SweepRow;
}

/// <summary>在一堆文件里照字面找和换。侧栏换去看别的，找到的还在。只在界面线程上用。</summary>
public sealed class Sweeping
{
    /// <summary>先列这么多处，再多要人点一下才接着找。</summary>
    public const int Step = 5000;

    private readonly AppModel model;
    private readonly HashSet<string> folded = [];
    private List<SweepFile> files = [];
    private List<SweepFile> skipped = [];
    private bool showsSkipped;
    private int most = Step;
    private IAsyncEnumerator<FileHits>? flow;
    private Query? asked;
    private Ask? last;
    private CancellationTokenSource? work;

    /// <summary>问的是什么。变了就重新找。</summary>
    private sealed record Ask(Query Query, string Only, SweepReach Reach, bool IsLiteral);

    internal Sweeping(AppModel model) => this.model = model;

    public event Action? Changed;

    public Query Query { get; set; } = new("");

    /// <summary>换成什么。</summary>
    public string Filler { get; set; } = "";
    public bool IsReplacing { get; set; }

    /// <summary>只看这些文件：<c>*.md, 日记/**, !归档/**</c>。</summary>
    public string Only { get; set; } = "";
    public SweepReach Reach { get; set; } = SweepReach.All.It;

    /// <summary>点到了哪一处。</summary>
    public string? Lead { get; set; }

    /// <summary>打的像一句问话，笔记里能回答它的两三段。摆在结果上面。</summary>
    public IReadOnlyList<Passage> Quotes { get; private set; } = [];

    public IReadOnlyList<SweepFile> Files => files;
    public IReadOnlyList<SweepFile> SkippedFiles => skipped;
    public bool IsRunning { get; private set; }

    /// <summary>太多了，停在一半，等人点“接着找”。</summary>
    public bool IsPaused { get; private set; }
    public string? Failure { get; private set; }

    /// <summary>找过一遍了，没有就是真的没有。</summary>
    public bool IsDone { get; private set; }

    /// <summary>刚才改了多少，能不能撤销。</summary>
    public ReplaceReport? Report { get; private set; }
    public bool IsWriting { get; private set; }

    public int Count => files.Sum(file => file.Lines.Count);
    public bool CanReplace => IsReplacing && !IsWriting && !IsRunning && files.Exists(file => file.Lines.Any(line => line.Hit is not null));

    public IReadOnlyList<SweepRow> Rows
    {
        get
        {
            var rows = new List<SweepRow>();
            foreach (var file in files)
            {
                var isOpen = !folded.Contains(file.Key);
                rows.Add(new SweepRow.OfFile(file, isOpen));
                if (isOpen) rows.AddRange(file.Lines.Select(line => new SweepRow.OfLine(line, file)));
            }
            if (skipped.Count == 0) return rows;
            rows.Add(new SweepRow.SkippedHead(skipped.Count, showsSkipped));
            if (showsSkipped) rows.AddRange(skipped.Select(file => new SweepRow.Skipped(file)));
            return rows;
        }
    }

    // 找

    /// <summary>停一下再找，上一次的立刻作废。问的没变就不重来，除非 <paramref name="isAgain"/>。找完了、停下了才回来。</summary>
    public async Task Look(bool isAgain = false)
    {
        var ask = new Ask(Query, Only.Trim(), Reach, IsReplacing);
        if (!isAgain && ask == last) return;
        // 改完名回来重找一遍的，刚才改了多少还留着，还能撤销。
        var isNew = last is not null;
        last = ask;
        var mine = await Renew();
        (IsPaused, Failure, most, asked) = (false, null, Step, null);
        if (Query.Words.Length == 0)
        {
            (files, skipped, IsDone, IsRunning, Lead, Quotes) = ([], [], false, false, null, []);
            Changed?.Invoke();
            return;
        }
        IsRunning = true;
        Changed?.Invoke();
        try
        {
            if (!isAgain) await Task.Delay(150, mine.Token);
            // 找的是磁盘上的，正在打的先存好。
            await model.SaveAll(TimeSpan.FromSeconds(5));
            mine.Token.ThrowIfCancellationRequested();
            (files, skipped, Lead, asked) = ([], [], null, ask.Query);
            if (isNew) Report = null;
            // 先摆出来，后面照字面找的慢慢来。
            var quotes = !IsReplacing && !ask.Query.IsRegex && Chat.Question.Is(ask.Query.Words) ? await model.Library.Ask(ask.Query.Words, 3, ScopeOf(ask.Reach)) : null;
            mine.Token.ThrowIfCancellationRequested();
            Quotes = quotes is { Match: not Chat.Match.Nothing } ? quotes.Found : [];
            if (Quotes.Count > 0) Changed?.Invoke();
            flow = model.Library.Grep(ask.Query, ScopeOf(ask.Reach), new Glob(ask.Only), mine.Token).GetAsyncEnumerator(mine.Token);
            await Pull(mine.Token);
            if (files.Count == 0 && !IsReplacing && Failure is null) await Loosely(ask, mine.Token);
        }
        catch (OperationCanceledException) when (mine.IsCancellationRequested)
        {
            return;
        }
        catch (Trouble trouble)
        {
            (files, skipped, Failure, Quotes) = ([], [], trouble.Message, []);
        }
        if (mine.IsCancellationRequested) return;
        (IsRunning, IsDone) = (false, true);
        Changed?.Invoke();
    }

    /// <summary>接着往下找。</summary>
    public async Task More()
    {
        if (!IsPaused || work is not { } mine) return;
        (IsPaused, IsRunning, most) = (false, true, Count + Step);
        Changed?.Invoke();
        try
        {
            await Pull(mine.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        IsRunning = false;
        Changed?.Invoke();
    }

    private CancellationTokenSource? writing;

    /// <summary>不找了，找到的还在。正改着的也停：改好的不退回去，能撤销；没改到的在结果里说着。</summary>
    public void Stop()
    {
        if (IsWriting)
        {
            writing?.Cancel();
            return;
        }
        work?.Cancel();
        IsRunning = false;
        Changed?.Invoke();
    }

    private async Task<CancellationTokenSource> Renew()
    {
        work?.Cancel();
        var (mine, old) = (work = new CancellationTokenSource(), flow);
        flow = null;
        if (old is null) return mine;
        try
        {
            await old.DisposeAsync();
        }
        catch (NotSupportedException)
        {
            // 正取着下一个，它自己会收。
        }
        return mine;
    }

    /// <summary>找到一批摆一批，不是来一个就重画一次。</summary>
    private async Task Pull(CancellationToken cancel)
    {
        if (flow is not { } own) return;
        var (shown, total, isOver) = (Stopwatch.GetTimestamp(), Count, false);
        while (total < most)
        {
            if (!await own.MoveNextAsync())
            {
                isOver = true;
                break;
            }
            cancel.ThrowIfCancellationRequested();
            Put(own.Current);
            total += own.Current.Hits.Count;
            if (Stopwatch.GetElapsedTime(shown).TotalMilliseconds < 80) continue;
            shown = Stopwatch.GetTimestamp();
            Changed?.Invoke();
        }
        IsPaused = !isOver;
        if (isOver) flow = null;
    }

    private void Put(FileHits one)
    {
        var key = $"{one.Place}/{one.Path}";
        var lines = one.Hits.Select(hit => new SweepLine($"{key}:{hit.Range.Start}", hit.Range, hit.Text, [hit.Mark], hit)).ToList();
        (one.Skipped is null ? files : skipped).Add(new SweepFile(key, new Where(one.Place, one.Path), one.Doc, lines, one));
    }

    private Scope ScopeOf(SweepReach reach) => reach switch
    {
        SweepReach.InPlace it => new Scope.InPlace(it.Place),
        SweepReach.InFolder it => new Scope.InFolder(it.Folder.Place, it.Folder.Path),
        SweepReach.Tabs => new Scope.InDocs([.. model.Tabs.List.Select(tab => tab.Id)]),
        _ => Scope.All.It,
    };

    /// <summary>照字面一处都没有，就按意思分开写的词再找一回。</summary>
    private async Task Loosely(Ask ask, CancellationToken cancel)
    {
        if (ask.Query is not { IsRegex: false, IsCaseSensitive: false, IsWholeWord: false } || ask.Only.Length > 0 || ask.Reach is SweepReach.Tabs) return;
        var found = (await model.Library.Search(ask.Query.Words, 200)).Where(one => ask.Reach switch
        {
            SweepReach.InPlace it => one.Card.Place == it.Place,
            SweepReach.InFolder it => new Where(one.Card.Place, one.Card.Path).IsInside(it.Folder),
            _ => true,
        });
        cancel.ThrowIfCancellationRequested();
        files = [.. found.GroupBy(one => one.Card.Id).Select(same =>
        {
            var card = same.First().Card;
            var key = $"{card.Place}/{card.Path}";
            return new SweepFile(key, new Where(card.Place, card.Path), card.Id, [.. same.Select(one => new SweepLine($"{key}:{one.JumpRange?.Start ?? -1}", one.JumpRange ?? default, one.Snippet, one.Marks))]);
        })];
    }

    // 摆

    public void Fold(string key)
    {
        if (!folded.Remove(key)) folded.Add(key);
        Changed?.Invoke();
    }

    public void FoldAll(bool isFolded)
    {
        folded.Clear();
        if (isFolded) folded.UnionWith(files.Select(file => file.Key));
        Changed?.Invoke();
    }

    public void ToggleSkipped()
    {
        showsSkipped = !showsSkipped;
        Changed?.Invoke();
    }

    /// <summary>这一处不要换。</summary>
    public void Drop(SweepLine line, SweepFile file)
    {
        var at = files.FindIndex(one => one.Key == file.Key);
        if (at < 0) return;
        files[at] = files[at] with { Lines = [.. files[at].Lines.Where(one => one.Key != line.Key)] };
        if (files[at].Lines.Count == 0) files.RemoveAt(at);
        Changed?.Invoke();
    }

    /// <summary>这个文件不要换。</summary>
    public void Drop(SweepFile file)
    {
        files.RemoveAll(one => one.Key == file.Key);
        Changed?.Invoke();
    }

    /// <summary>往下、往上一处。</summary>
    public (SweepFile File, SweepLine Line)? Walk(int step)
    {
        var all = files.Where(file => !folded.Contains(file.Key)).SelectMany(file => file.Lines.Select(line => (file, line))).ToList();
        if (all.Count == 0) return null;
        var at = all.FindIndex(one => one.line.Key == Lead);
        var next = all[at >= 0 ? Math.Clamp(at + step, 0, all.Count - 1) : step > 0 ? 0 : all.Count - 1];
        Lead = next.line.Key;
        Changed?.Invoke();
        return next;
    }

    /// <summary>打开它，跳到那一处。</summary>
    public Task Open(SweepFile file, SweepLine line, bool isPassing = true)
    {
        Lead = line.Key;
        if (file.Doc is not { } id) return model.Open(file.Where, line.Range, isPassing);
        if (isPassing) model.Glance(id, line.Range);
        else model.Show(id, line.Range);
        return Task.CompletedTask;
    }

    // 换

    public Task ReplaceAll()
    {
        if (!CanReplace || asked is not { } query) return Task.CompletedTask;
        var wanted = files.Where(file => file.Found is not null).Select(file => file.Found! with { Hits = [.. file.Lines.Select(line => line.Hit).OfType<LineHit>()] }).Where(file => file.Hits.Count > 0).ToList();
        return Write(async cancel => await model.Library.Replace(wanted, query, Filler, cancel));
    }

    public Task Undo() => Report is { CanUndo: true } report ? Undo(report) : Task.CompletedTask;

    /// <summary>标签改名，全库一起改。<c>#项目</c> 改了，<c>#项目/甲</c> 也跟着。</summary>
    public Task RenameTag(string old, string name)
    {
        var clean = name.Trim().Trim('#').Trim();
        if (clean.Length == 0 || clean == old || IsWriting) return Task.CompletedTask;
        return Write(async cancel =>
        {
            var done = await model.Attempt(() => model.Library.RenameTag(old, clean, cancel));
            if (done is not null) (model.Side.Tag, last) = (clean, null);
            return done;
        });
    }

    /// <summary>改一节的标题，指到它的链接一起改。<paramref name="leaving"/> 里的几处不改。返回改了多少，空的是没做成。</summary>
    public Task<ReplaceReport?> Retitle(Retitling plan, IReadOnlySet<string> leaving) =>
        IsWriting ? Task.FromResult<ReplaceReport?>(null) : Write(async cancel => await model.Library.Retitle(plan, leaving, cancel));

    /// <summary>人点过头的几处改动写进去，算一次，能撤销。空的是没做成。</summary>
    public Task<ReplaceReport?> Apply(IReadOnlyList<Proposal> all) => IsWriting ? Task.FromResult<ReplaceReport?>(null) : Write(async cancel => await model.Library.Apply(all, cancel));

    /// <summary>撤销指定的那一次，不一定是最近一次。</summary>
    public async Task<ReplaceReport?> Undo(ReplaceReport report)
    {
        if (IsWriting || await Write(async cancel => await model.Library.Undo(report, cancel)) is not { } done) return null;
        // 新建的那几篇撤掉就没有了，标签跟着关。同名再建的是另一篇，不能接着旧的写。
        var gone = report.Undo.Where(step => step.IsNew && !done.Stuck.Contains(step)).Select(step => step.Doc).ToList();
        if (gone.Count > 0) await model.CloseTabs(gone, isForgetting: true);
        return done;
    }

    /// <summary>改名也走这里，做完说改了多少，能撤销。</summary>
    private async Task<ReplaceReport?> Write(Func<CancellationToken, Task<ReplaceReport?>> change)
    {
        var mine = writing = new CancellationTokenSource();
        ReplaceReport done;
        IsWriting = true;
        Changed?.Invoke();
        try
        {
            await model.SaveAll(TimeSpan.FromSeconds(5));
            if (await model.Attempt(() => change(mine.Token)!) is not { } report) return null;
            Report = done = report;
            await Renew();
            (files, skipped, IsDone, IsPaused, Lead) = ([], [], false, false, null);
        }
        finally
        {
            IsWriting = false;
            Changed?.Invoke();
        }
        await model.Refresh();
        return done;
    }

    /// <summary>“改了多少”那一行看过了，收起来。</summary>
    public void Forget()
    {
        Report = null;
        Changed?.Invoke();
    }
}
