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
        foreach (var left in editors.FindAll(it => it.IsLoose)) Finish(left.Close);
        await Settled();
        return await Attempt(() => Library.Open(id)) is { } opened ? new Editor(this, opened, page, ruler) : null;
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
            await Library.Open(id);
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
        var why = Status.TryGetValue(place.Id, out var status) ? status.Trouble ?? "" : "";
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
        if (doc is { } id && Card(id)?.Place == place) Doc = null;
        await Settled();
        await Attempt(() => Library.Remove(place));
        await Refresh();
        leaving = null;
    }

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
