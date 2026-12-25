using Markio.Writing;

namespace Markio;

/// <summary>正写着的几篇：谁来接、没存进去的怎么办、要走的时候怎么存完。</summary>
public sealed partial class AppModel
{
    private readonly List<Editor> editors = [];

    /// <summary>开着的，和正在关、还没存完的。</summary>
    public IReadOnlyList<Editor> Editors => editors;

    internal void Hold(Editor editor) => editors.Add(editor);

    internal void Drop(Editor editor) => editors.Remove(editor);

    /// <summary>
    /// 打开一篇来写。换样子时旧的一页 <see cref="Editor.Detach"/> 过的，拿到的还是原来那一个，照新的 <paramref name="page"/> 重排，不重新读。
    /// 打不开返回空，原因已经说过了。
    /// </summary>
    public async Task<Editor?> Edit(DocId id, PageStyle page, IRuler ruler)
    {
        if (editors.Find(it => it.IsLoose && it.Doc == id) is { } same)
        {
            same.Use(page);
            return same;
        }
        // 换样子以后没有人来接的，不能一直开着。
        foreach (var left in editors.FindAll(it => it.IsLoose && !it.IsShared && Tabs[it.Doc] is null)) Finish(left.Close);
        var made = await (main ?? this).Root(id, page, ruler, this);
        if (made is not null) _ = NoteRecents();
        if (main is null || made is null) return made;
        // 读的这会儿又来要了一次，已经有人开好了。
        return editors.Find(it => it.IsLoose && it.Doc == id) ?? new Editor(made, this, page, ruler);
    }

    /// <summary>这一篇真正的那一个编辑器，全应用只有一个。还没开的读出来，等人来接。</summary>
    /// <param name="asker">哪个窗口要的，读不出来在那里说。</param>
    private async Task<Editor?> Root(DocId id, PageStyle page, IRuler ruler, AppModel asker)
    {
        if (editors.Find(it => !it.IsClosed && it.Doc == id) is { } own) return own;
        await Settled();
        if (await asker.Attempt(() => Library.Open(id)) is not { } opened) return null;
        // 读的时候，另一个窗口已经开好了。
        if (editors.Find(it => !it.IsClosed && it.Doc == id) is { } same) return same;
        var made = new Editor(this, opened, page, ruler);
        if (asker != this) made.Loosen();
        return made;
    }

    /// <summary>主窗口的那一个。空的是自己就是。字、存盘都归它管。</summary>
    private readonly AppModel? main;

    /// <summary>另开一个窗口用的：资料库、设置、画图表的是同一份，标签、停在哪里各是各的。</summary>
    public AppModel Branch() => new(this);

    private AppModel(AppModel main) : this(main.Library, main.memory) => (this.main, IsDesk, Diagrams, Assistant) = (main.main ?? main, true, main.Diagrams, main.Assistant);

    /// <summary>别的窗口关了它，这边的标签上又没有，就收好。</summary>
    internal void LetGo(Editor editor)
    {
        if (editor is { IsLoose: true, IsShared: false } && Tabs[editor.Doc] is null) Finish(editor.Close);
    }

    /// <summary>另开的窗口摆好了：资料库早就开着，把要看的取来就行。侧栏先收着，要的时候再打开。</summary>
    public async Task Join()
    {
        IsLoaded = true;
        if (Side.IsShown) Side.Toggle();
        await Refresh();
        await ShowTrees();
    }

    /// <summary>这个窗口关了：标签都关上，不再听资料库的动静。资料库还开着。</summary>
    public async Task Part()
    {
        if (chat is not null) await Within(Patience, chat.Settled());
        await CloseTabs([.. Tabs.List.Select(tab => tab.Id)], isSure: true);
        await Finished();
        chat?.Leave();
        Library.Happened -= Hear;
    }

    /// <summary>刚关掉的存好了再往下，不然再打开看到的是少几个字的旧样子。对面卡住了不一直等，先留底稿，打开时接着写。</summary>
    private async Task Settled()
    {
        await Within(Patience, Finished());
        await KeepAside();
    }

    // 没存进去的

    /// <summary>没存进去的那一篇现在叫什么。</summary>
    public string NameOf(Rescue one) => Card(one.Id)?.Name ?? one.Name;

    /// <summary>接着写没存进去的那一篇。原来的打不开了，就在第一个能写的来源里照样另写一篇，字都在。</summary>
    public async Task Resume(Rescue one)
    {
        // 连点两下，不能写出两篇。
        if (!resuming.Add(one.Id)) return;
        try
        {
            await TakeUp(one);
        }
        finally
        {
            resuming.Remove(one.Id);
        }
    }

    private readonly HashSet<DocId> resuming = [];

    private async Task TakeUp(Rescue one)
    {
        await Settled();
        // 正开着的，盘拔了也还是它，不另写一篇。
        if (editors.Exists(it => it.Doc == one.Id) || await CanOpen(one.Id))
        {
            Show(one.Id);
            return;
        }
        if (Writable.FirstOrDefault() is not { } place)
        {
            Nowhere();
            return;
        }
        var card = await Attempt(() => Library.Rebuild(one, place.Id));
        await Refresh();
        if (card is not null) Show(card.Id, End);
    }

    private async Task<bool> CanOpen(DocId id)
    {
        try
        {
            await Library.Open(id, isQuiet: true);
            return true;
        }
        catch (Trouble)
        {
            return false;
        }
    }

    // 来源

    /// <summary>等多久都不会自己好的来源，要人去修。</summary>
    public IEnumerable<Place> Broken => Places.Where(it => Status.TryGetValue(it.Id, out var status) && status.NeedsYou());

    /// <summary>哪个来源、出了什么事，一句话。话里已经有名字的不再说一遍。</summary>
    public string Complaint(Place place)
    {
        var why = Status.TryGetValue(place.Id, out var status) ? status.Why() ?? "" : "";
        return why.Contains($"“{place.Name}”", StringComparison.Ordinal) ? why : $"{place.Name}：{why}";
    }

    /// <summary>只看不改，还是能写。改成只看不改之前，手上写到一半的先存好；改成能写，没存进去的马上再存一次。</summary>
    public async Task SetReadOnly(PlaceId place, bool isReadOnly)
    {
        if (isReadOnly) await SaveAll(Patience);
        await Attempt(() => Library.SetReadOnly(place, isReadOnly));
        await Refresh();
    }

    /// <summary>断开以前先问这个：手上写着的存好，再数还有几个文件没传上去。没有就不用多问一句。</summary>
    public async Task<int> Unsent(PlaceId place)
    {
        await SaveAll(Patience);
        var count = 0;
        await Attempt(async () => { count = await Library.Unsent(place); });
        return count;
    }

    /// <summary>断开。正看着的是它里面的一篇、一栏，先让开。</summary>
    public async Task Remove(PlaceId place)
    {
        leaving = place;
        if (section is Section.OfPlace own && own.Id == place || section is Section.OfBook book && BookOf(book.Id)?.Place == place) Section = Section.Shelf.It;
        await CloseTabs([.. Tabs.List.Where(tab => tab.Place == place).Select(tab => tab.Id)], isForgetting: true);
        if (doc is { } id && Known(id)?.Place == place) Doc = null;
        await Settled();
        await Attempt(() => Library.Remove(place));
        await Refresh();
        leaving = null;
    }

    /// <summary>
    /// 两份合不上的，留下一份。手上的字先存好；没留下的那一份，标签、卡片一起收掉。
    /// </summary>
    public void Choose(DocCard copy, bool keepsCopy) => Run(async () =>
    {
        await SaveAll(Patience);
        await Library.Settle(copy.Id, keepsCopy);
        await CloseTabs([copy.Id], isForgetting: true);
    });

    // 要走了

    /// <summary>对面卡住了，最多等这么久。</summary>
    internal TimeSpan Patience { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// 把开着的都存好。返回没存进去的，空的就是可以放心走；到了 <paramref name="most"/> 还没存完的也算没存进去。
    /// 没存进去的都留了底稿，下次打开接着写；连底稿也留不下的，<see cref="Editor.IsKept"/> 是假，关了就真没了。
    /// </summary>
    public async Task<IReadOnlyList<Editor>> SaveAll(TimeSpan? most = null)
    {
        await Within(most, Task.WhenAll(editors.Select(it => it.Save())));
        return await KeepAside();
    }

    private async Task<IReadOnlyList<Editor>> KeepAside()
    {
        var all = editors.FindAll(it => !it.IsSaved);
        foreach (var one in all)
        {
            try
            {
                await one.KeepAside();
            }
            catch (Exception)
            {
                // 留不下的，它自己说着“没留下”。
            }
        }
        return all;
    }

    /// <summary>
    /// 出事了，等不了轮到谁：没存进去的当场各留一份底稿，留好了才回来。哪个线程都能叫，界面线程正卡着也行。
    /// </summary>
    public void KeepNow(TimeSpan most)
    {
        var all = editors.ToList().FindAll(it => !it.IsSaved).ConvertAll(it => it.Spare());
        try
        {
            Task.Run(() => Task.WhenAll(all.Select(Library.Keep))).Wait(most);
        }
        catch (AggregateException)
        {
            // 留不下的也没有别的办法，出的是什么事由叫的人记。
        }
    }

    /// <summary>
    /// 要切走、要退出：先把开着的、正在关的都存好，再把没传的传完。最多等这么久，不说就是 5 秒；到点就走，没存完的先留底稿。
    /// </summary>
    public async Task Leave(TimeSpan? most = null)
    {
        var (start, limit) = (Environment.TickCount64, most ?? Patience);
        await Within(limit, Task.WhenAll([.. editors.Select(it => it.Save()), Finished()]));
        await KeepAside();
        var rest = limit - TimeSpan.FromMilliseconds(Environment.TickCount64 - start);
        if (rest > TimeSpan.Zero) await Library.Flush(rest);
    }

    /// <summary>退出：<see cref="Leave"/>，再关上资料库。最多等这么久，不说就是 5 秒；对面卡住了也照样走得掉。</summary>
    public async Task Quit(TimeSpan? most = null)
    {
        var (start, limit) = (Environment.TickCount64, most ?? Patience);
        await Within(limit, Note());
        // 正往笔记里写的先记下写成了哪几处，对话才存。
        if (chat is not null) await Within(limit, chat.Settled());
        if (Assistant is not null) await Within(limit, Assistant.Leave());
        await Leave(limit);
        var rest = limit - TimeSpan.FromMilliseconds(Environment.TickCount64 - start);
        await Within(rest > Closing ? rest : Closing, Library.DisposeAsync().AsTask());
    }

    /// <summary>时候到了也留一点给资料库，让它好好关上。</summary>
    private static readonly TimeSpan Closing = TimeSpan.FromMilliseconds(500);

    /// <summary>做完，或者到点就不等了。</summary>
    private static async Task Within(TimeSpan? most, Task work)
    {
        if (most is { } limit) await Task.WhenAny(work, Task.Delay(limit));
        else await work;
    }
}
