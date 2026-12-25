using Markio.Text;
using Markio.Writing;

namespace Markio;

/// <summary>标签、前进后退、重开时照原样放回来。</summary>
public sealed partial class AppModel
{
    private readonly Journey journey = new();

    /// <summary>打开过的、不在书架里的：文字文件，和单独打开的。</summary>
    private readonly Dictionary<DocId, DocCard> papers = [];

    /// <summary>正要去的那一个。读得慢的回来时已经又点了别的，就不算了。</summary>
    private object? heading;
    private bool isRestored, isNoting;

    /// <summary>画图表的。没有给就是画不了，图表照原文放着。</summary>
    public Diagrams? Diagrams { get; set; }

    /// <summary>模型那一头，几个窗口共用一份。没有给就没有面板。</summary>
    public Chat.Assistant? Assistant { get; set; }

    private Chat.ChatState? chat;

    /// <summary>这个窗口的面板。</summary>
    public Chat.ChatState? Chat => Assistant is null ? null : chat ??= new Chat.ChatState(this, Assistant, main is null);

    /// <summary>主窗口是库模式：开着的排成标签，不看的也留着。</summary>
    public bool IsDesk { get; set; }

    public Tabs Tabs { get; } = new();

    /// <summary>自己就会写进文件。关了的话 <see cref="Editor.SaveNow"/> 才写，平时只留底稿。</summary>
    public bool SavesItself { get => memory.SavesItself; set => memory.SavesItself = value; }

    /// <summary>新开的一篇默认用哪种看法。</summary>
    public ViewMode OpensIn { get => memory.OpensIn; set => memory.OpensIn = value; }

    /// <summary>正开着的那一篇的编辑器。还没读出来、停在书架上的是空的。</summary>
    public Editor? EditorOf(DocId? id) => editors.Find(it => it.Doc == id);

    /// <summary>书架里的，和打开过的不在书架里的。</summary>
    public DocCard? Known(DocId id) => Card(id) ?? papers.GetValueOrDefault(id);

    private async Task<DocCard?> Find(DocId id)
    {
        if (Card(id) is { } card) return card;
        try
        {
            return papers[id] = await Library.Card(id);
        }
        catch (Trouble)
        {
            papers.Remove(id);
            return null;
        }
    }

    // 打开

    private void Head(DocId id, Span? at, string? anchor, bool isPassing)
    {
        if (!IsDesk || Known(id) is not null)
        {
            heading = null;
            Arrive(id, at, anchor, isPassing);
            return;
        }
        // 不在书架里的，先问清楚叫什么、在哪里，标签上要写名字。
        _ = Head(id, at, isPassing, () => Task.FromResult(id));
    }

    /// <summary>要读一下才知道是哪一篇的。读的时候又点了别的，后点的算数。</summary>
    private async Task Head(object goal, Span? at, bool isPassing, Func<Task<DocId>> find)
    {
        heading = goal;
        await Attempt(async () =>
        {
            var id = await find();
            if (Known(id) is null) papers[id] = await Library.Card(id);
            if (heading == goal) Arrive(id, at, null, isPassing);
        });
    }

    private void Arrive(DocId id, Span? at, string? anchor, bool isPassing)
    {
        if (doc != id || at is not null || anchor is not null) journey.Leave(Here);
        AddTab(id, isPassing);
        Land(id, at, anchor);
    }

    private void AddTab(DocId id, bool isPassing)
    {
        if (!IsDesk || Known(id) is not { } card) return;
        // 只看一眼的要让开了，记下它停在哪里。
        if (isPassing && Tabs[id] is null && Tabs.List.FirstOrDefault(tab => tab.IsPassing) is { } old) KeepView(old.Id);
        if (Tabs.Open(card, doc, isPassing) is { } gone) Release(gone);
        Touched();
    }

    /// <summary>打开来源里的一个文件，不只文档。图片和别的文件返回假，由界面去看图、交给系统。</summary>
    public async Task<bool> Open(Where own, Span? at = null, bool isPassing = false)
    {
        if (FileNode.KindOf(own.Path) is FileKind.Picture or FileKind.Other && !await IsWords(own)) return false;
        await Head(own, at, isPassing, () => Library.IdOf(own.Path, own.Place));
        return true;
    }

    /// <summary>在标签里看一张图。<see cref="Open(Where, Span?, bool)"/> 说打不开、又是图的，走这里。</summary>
    public Task View(Where own, bool isPassing = false) => Head(own, null, isPassing, () => Library.IdOf(own.Path, own.Place));

    /// <summary>看名字认不出来的，打开看看是不是文字。</summary>
    private async Task<bool> IsWords(Where own)
    {
        if (FileNode.KindOf(own.Path) == FileKind.Picture) return false;
        try
        {
            await Library.Open(own.Path, own.Place);
            return true;
        }
        catch (Trouble)
        {
            return false;
        }
    }

    /// <summary>
    /// 从系统里来的一个文件或者文件夹：已经在哪个来源里的，打开那一篇；文件夹添成来源；别的就单独打开。
    /// </summary>
    public async Task Open(string path)
    {
        if (Directory.Exists(path))
        {
            if (await Attempt(() => Library.AddFolder(path)) is not { } place) return;
            await Refresh();
            (Section, Doc) = (new Section.OfPlace(place.Id), null);
            // 库模式里，文件树也翻到它。
            if (IsDesk) Side.Tree.Expose(new Where(place.Id, ""));
            return;
        }
        await Head(path, null, isPassing: false, async () =>
        {
            var card = await Library.OpenFile(path);
            papers[card.Id] = card;
            return card.Id;
        });
    }

    // 关

    /// <summary>关掉几个。有没存的字、又关了自动保存的，先不关，返回它们，等人说存、不存还是取消。</summary>
    /// <param name="isSure">人已经说过了。没存的字留成底稿。</param>
    /// <param name="isForgetting">文件要没了，不留着让人恢复。</param>
    public async Task<IReadOnlyList<DocId>> CloseTabs(IReadOnlyCollection<DocId> ids, bool isSure = false, bool isForgetting = false)
    {
        if (!isSure && !isForgetting && !SavesItself && ids.Where(id => EditorOf(id) is { IsSaved: false, IsShared: false }).ToList() is { Count: > 0 } unsaved) return unsaved;
        foreach (var id in ids)
        {
            // 恢复的时候光标还在原处。
            KeepView(id);
            if (EditorOf(id) is { } editor) await editor.Save();
        }
        var isHere = doc is { } own && ids.Contains(own);
        if (isForgetting) Tabs.Forget(ids);
        else Tabs.Close(ids);
        foreach (var id in ids) Release(id);
        heading = null;
        // 回到上一个看着的，都关完了就是书架。
        if (isHere) Doc = Tabs.Used.Count > 0 ? Tabs.Used[0] : null;
        Touched();
        return [];
    }

    /// <summary>标签没有了，手上的编辑器收好。</summary>
    private void Release(DocId id)
    {
        chat?.Drop(id);
        if (EditorOf(id) is not { } editor) return;
        // 别的窗口里还开着，这一边只是撤走。
        if (main is null && editor.IsShared) editor.Detach();
        else Finish(editor.Close);
    }

    /// <summary>最近关掉的那一个开回来。文件已经没了的跳过去，恢复再前面的一个。</summary>
    public async Task ReopenTab()
    {
        while (Tabs.Closed is [.., var last])
        {
            var card = await Find(last.Id);
            // 问的时候又关了、又恢复了别的，从头看起。
            if (Tabs.Closed is not [.., var now] || now.Id != last.Id) continue;
            Tabs.Reopen(card);
            if (card is null) continue;
            Turn(last.Id);
            return;
        }
    }

    // 换

    /// <summary>换到这一个标签，空的是书架。</summary>
    public void Turn(DocId? id)
    {
        heading = null;
        if (id == doc) return;
        journey.Leave(Here);
        (Place, Anchor) = (null, null);
        Doc = id;
    }

    /// <summary>左右隔壁的那一个。</summary>
    public void TurnBeside(int step)
    {
        if (Tabs.Beside(doc, step) is { } next) Turn(next);
    }

    /// <summary>第几个标签，从 1 数起。9 是最后一个。</summary>
    public void TurnTo(int number)
    {
        if (Tabs.List.Count > 0 && (number == 9 || number <= Tabs.List.Count)) Turn(Tabs.List[number == 9 ? ^1 : number - 1].Id);
    }

    /// <summary>按最近用过的先后换。按住 Ctrl 接着往下数，松开时叫 <see cref="Settle"/>。</summary>
    public void Cycle(int step)
    {
        var isFirst = !Tabs.IsCycling;
        if (Tabs.Cycle(step, doc) is not { } next) return;
        // 按着接着数的那几下，中间路过的不算看过。
        if (isFirst) Turn(next);
        else Doc = next;
    }

    /// <summary>松开了 Ctrl，换到的这一个算定下来。</summary>
    public void Settle() => Tabs.Settle(doc);

    // 前进后退

    private Journey.Stop Here => new(doc, EditorOf(doc)?.Selected.Start ?? 0);

    public bool CanGoBack => journey.CanGoBack;
    public bool CanGoAhead => journey.CanGoAhead;

    /// <summary>在同一篇里跳走之前，记下从哪里来的。</summary>
    internal void Leaving() => journey.Leave(Here);

    public void Travel(bool isBack)
    {
        // 已经没了的跳过去。
        if (journey.Go(isBack, Here, stop => stop.Doc is not { } id || Known(id) is not null) is not { } next) return;
        heading = null;
        if (next.Doc is not { } goal)
        {
            Doc = null;
            return;
        }
        // 关掉了的重新开，还只是看一眼，不会越退标签越多。
        AddTab(goal, Tabs[goal]?.IsPassing ?? true);
        Land(goal, Span.At(next.Place), null);
    }

    // 重开

    /// <summary>记下这一篇现在停在哪里、用哪种看法，再打开时还在原处。</summary>
    private void KeepView(DocId id)
    {
        if (EditorOf(id) is { } editor) Tabs.Views[id] = editor.Stance;
    }

    /// <summary>改了名、挪了位置的，标签上跟着变。没了的就当不认识，后退时不再去。</summary>
    private async Task Follow()
    {
        foreach (var id in papers.Keys.Where(id => !papers[id].IsLoose).ToList()) if (Card(id) is not null) papers.Remove(id); else await Find(id);
        Tabs.Follow(Known);
        chat?.Sift();
        foreach (var editor in editors) if (Known(editor.Doc) is { } card && (card.Place, card.Path) != (editor.Card.Place, editor.Card.Path)) editor.Note(card);
    }

    /// <summary>上次开着的放回来。只读标签上的名字，正文点到了才读。</summary>
    public async Task Restore()
    {
        if (isRestored) return;
        IsDesk = true;
        if (await Attempt(() => Library.LastSession()) is { } last)
        {
            foreach (var one in last.Tabs.Concat(last.Closed)) Tabs.Views.TryAdd(one.Doc, one);
            Side.Restore(last.Side with { Place = last.Side.Place is { } own && PlaceOf(own) is null ? null : last.Side.Place });
            var list = new List<Tab>();
            foreach (var one in last.Tabs)
            {
                if (await Find(one.Doc) is { } card) list.Add(new Tab(one.Doc, card.Place, card.Path, one.IsPassing, one.IsPinned));
            }
            // 等的时候已经打开了别的，就排在后面，不把它顶掉。
            var mine = Tabs.List.Where(tab => !list.Exists(one => one.Id == tab.Id)).ToList();
            var current = last.Current is { } id && list.Exists(tab => tab.Id == id) ? id : (DocId?)null;
            var closed = last.Closed.Select(one => (new Tab(one.Doc, one.Place ?? one.Doc, one.Path, one.IsPassing, one.IsPinned), one.At));
            Tabs.Restore([.. list, .. mine], list.Select(tab => tab.Id).OrderByDescending(one => one == current).Concat(mine.Select(tab => tab.Id)), closed);
            if (doc is null && current is not null) Doc = current;
        }
        // 头一回用，来源不多就先展开。
        else if (Places.Count <= 3) foreach (var place in Places) Side.Tree.Set(new Where(place.Id, ""), true);
        isRestored = true;
    }

    /// <summary>开着的、光标、侧栏变了，停一下就记下来。</summary>
    internal async void Touched()
    {
        if (!isRestored || isNoting) return;
        isNoting = true;
        await Task.Delay(300);
        isNoting = false;
        await Note();
    }

    /// <summary>现在就记。要退出时叫。</summary>
    public async Task Note()
    {
        if (!isRestored) return;
        foreach (var tab in Tabs.List) KeepView(tab.Id);
        var now = new Session { Tabs = [.. Tabs.List.Select(Saved)], Closed = [.. Tabs.ClosedAt.Select(one => Saved(one.Tab) with { At = one.At })], Current = doc, Side = Side.Saved };
        try
        {
            await Library.Remember(now);
        }
        catch (Trouble)
        {
            // 记不下来，下次从书架开始。
        }

        Session.Tab Saved(Tab tab)
        {
            var place = tab.IsLoose ? (PlaceId?)null : tab.Place;
            return (Tabs.Views.GetValueOrDefault(tab.Id) ?? new Session.Tab(tab.Id, place, tab.Path)) with { Place = place, Path = tab.Path, IsPinned = tab.IsPinned, IsPassing = tab.IsPassing };
        }
    }
}
