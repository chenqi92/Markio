using Markio.Text;
using Markio.Writing;

namespace Markio;

/// <summary>界面看到的全部数据。动静从资料库来，这里只负责重新取一遍，不自己记账。只在界面线程上用。</summary>
public sealed partial class AppModel
{
    private readonly IMemory memory;
    private readonly SynchronizationContext? stage;
    private readonly Dictionary<DocId, List<Action>> listeners = [];
    private readonly List<Task> finishing = [];
    private Task? refreshing;
    private bool isStale;
    private Section section = Section.Shelf.It;
    private DocId? doc;

    public ILibrary Library { get; }
    public IReadOnlyList<Place> Places { get; private set; } = [];
    public IReadOnlyDictionary<PlaceId, PlaceStatus> Status { get; private set; } = new Dictionary<PlaceId, PlaceStatus>();

    /// <summary>所有来源的文档，最近改的在前。</summary>
    public IReadOnlyList<DocCard> Docs { get; private set; } = [];
    public IReadOnlyList<Book> Books { get; private set; } = [];
    public IReadOnlyList<TagCount> Tags { get; private set; } = [];

    /// <summary>没存进去的，最近写的在前。</summary>
    public IReadOnlyList<Rescue> Rescues { get; private set; } = [];
    public bool IsLoaded { get; private set; }

    /// <summary>列表里的东西变了。</summary>
    public event Action? Changed;

    /// <summary>某一处在同步、没同步成。</summary>
    public event Action? StatusChanged;

    /// <summary>换了一栏，或者打开、关上一篇。</summary>
    public event Action? Moved;

    /// <summary>刚才没做成的事，说一句就好。</summary>
    public event Action<string>? Troubled;

    /// <summary>说不清是什么的错，多半是程序自己的毛病，记下来好查。</summary>
    public event Action<Exception>? Baffled;

    /// <summary>打开以后翻到哪里：搜索、反向链接点进来用。看过就清掉。</summary>
    public Span? Place { get; set; }

    /// <summary>打开以后翻到哪一节：指到某一节的链接点进来用。和 <see cref="Place"/> 一样，由 <see cref="Editor.Arrive"/> 看过就清掉。</summary>
    public string? Anchor { get; set; }

    public AppModel(ILibrary library, IMemory memory)
    {
        (Library, this.memory) = (library, memory);
        stage = SynchronizationContext.Current;
        library.Happened += Hear;
    }

    public Section Section
    {
        get => section;
        set
        {
            if (section == value) return;
            section = value;
            if (value is Section.OfTag tag) _ = Attempt(() => FetchTagged(tag.Name));
            Moved?.Invoke();
        }
    }

    /// <summary>正打开的一篇。</summary>
    public DocId? Doc
    {
        get => doc;
        set
        {
            if (doc == value) return;
            if (doc is { } left) _ = Left(left);
            doc = value;
            if (value is { } id && IsDesk) Tabs.Touch(id);
            Moved?.Invoke();
            Touched();
        }
    }

    /// <summary>第一次打开也有地方可写，不用先连什么。</summary>
    public async Task Begin()
    {
        await Attempt(async () =>
        {
            if ((await Library.Places()).Count == 0)
            {
                var own = await Library.AddOwn("随手记");
                await Library.Create(own.Id, "", Welcome.Name, Welcome.Text);
            }
        });
        IsLoaded = true;
        await Refresh();
        Library.Start();
    }

    /// <summary>重新取一遍。正取着的时候又变了，取完这遍再来一遍，不叠着取。</summary>
    public Task Refresh()
    {
        isStale = true;
        return refreshing ??= Fetch();
    }

    private async Task Fetch()
    {
        try
        {
            while (isStale)
            {
                isStale = false;
                await Attempt(async () =>
                {
                    // 取齐了一起换上，不让界面看见一半新一半旧。
                    var places = await Library.Places();
                    var status = new Dictionary<PlaceId, PlaceStatus>();
                    foreach (var place in places) status[place.Id] = await Library.Status(place.Id);
                    var (docs, tags, rescues) = (await Library.Docs(), await Library.Tags(), await Library.Rescues());
                    var name = (section as Section.OfTag)?.Name;
                    var found = name is null ? tagged : (name, await Library.Docs(name));
                    (Places, Status, Docs, Tags, Rescues) = (places, status, docs, tags, rescues);
                    // 取的时候又换了一个标签，那一个自己会去取。
                    if (name is not null && name == (section as Section.OfTag)?.Name) tagged = found;
                    Books = Book.Sort(docs, places, memory);
                    if (docs.All(it => it.Id != going)) going = null;
                    cards = docs.ToDictionary(card => card.Id);
                    if (showsTrees) await FetchTrees();
                    await Follow();
                });
                Changed?.Invoke();
            }
        }
        finally
        {
            refreshing = null;
        }
    }

    private void Hear(LibraryEvent happened)
    {
        if (stage is null) _ = Attempt(() => Handle(happened));
        else stage.Post(_ => _ = Attempt(() => Handle(happened)), null);
    }

    private async Task Handle(LibraryEvent happened)
    {
        switch (happened)
        {
            case LibraryEvent.Docs:
                await Refresh();
                break;
            case LibraryEvent.Incoming incoming:
                Tell(incoming.Doc);
                break;
            case LibraryEvent.Arrived arrived:
                foreach (var editor in Editors.ToList()) if (editor.Card.Place == arrived.Place) editor.Pictures.Came(arrived.Path);
                break;
            case LibraryEvent.Status status when Places.Any(it => it.Id == status.Place):
                await Attempt(async () =>
                {
                    var now = await Library.Status(status.Place);
                    Status = new Dictionary<PlaceId, PlaceStatus>(Status) { [status.Place] = now };
                });
                StatusChanged?.Invoke();
                break;
        }
    }

    /// <summary>这一篇在别处被改过时叫一声。返回的那个叫一下就不再听。</summary>
    public Action Listen(DocId id, Action hear)
    {
        if (!listeners.TryGetValue(id, out var all)) listeners[id] = all = [];
        all.Add(hear);
        return () =>
        {
            all.Remove(hear);
            if (all.Count == 0) listeners.Remove(id);
        };
    }

    /// <summary>这一篇不是在编辑器里改的，开着它的要并进来。</summary>
    private void Tell(DocId id)
    {
        if (listeners.TryGetValue(id, out var all)) foreach (var hear in all.ToList()) hear();
    }

    /// <summary>做一件事，没做成就告诉用户，不吞掉。</summary>
    public async Task<bool> Attempt(Func<Task> work)
    {
        try
        {
            await work();
            return true;
        }
        catch (Exception error)
        {
            if (error is not Trouble) Baffled?.Invoke(error);
            Say(error is Trouble ? error.Message : $"没做成：{error.Message}");
            return false;
        }
    }

    public async Task<T?> Attempt<T>(Func<Task<T>> work) where T : class?
    {
        T? result = null;
        await Attempt(async () => { result = await work(); });
        return result;
    }

    public void Say(string trouble) => Troubled?.Invoke(trouble);

    /// <summary>点一下就去做，做完重新取一遍。</summary>
    public void Run(Func<Task> work) => _ = Attempt(async () =>
    {
        await Attempt(work);
        await Refresh();
    });

    /// <summary>界面已经退出去了还得做完的事。</summary>
    public void Finish(Func<Task> work)
    {
        finishing.RemoveAll(it => it.IsCompleted);
        finishing.Add(Attempt(work));
    }

    /// <summary>刚关掉的那一篇存好了再打开，不然看到的是少几个字的旧样子。</summary>
    public Task Finished() => Task.WhenAll(finishing.ToList());

    private Dictionary<DocId, DocCard> cards = [];

    /// <summary>书架里的一篇。文字文件、单独打开的问 <see cref="Known"/>。</summary>
    public DocCard? Card(DocId id) => cards.GetValueOrDefault(id);

    public Place? PlaceOf(PlaceId id) => Places.FirstOrDefault(it => it.Id == id);

    public Book? BookOf(string id) => Books.FirstOrDefault(it => it.Id == id);

    /// <summary>合不上的另一份，原来那篇叫什么。</summary>
    public string ClashName(DocCard copy) => copy.Original is { } id && Card(id) is { } original ? original.Name : copy.Name;

    /// <summary>两份合不上，等人来选的。只看不改的来源里选了也写不进去，不问。</summary>
    public IEnumerable<DocCard> Clashes => Docs.Where(it => it.Original is not null && CanWrite(it.Place));

    /// <summary>少了一大批，等人确认的。</summary>
    public IEnumerable<Place> Held => Places.Where(it => Status.TryGetValue(it.Id, out var status) && status.Held.Count > 0);

    public IReadOnlyList<DocCard> DocsOf(Section section) => section switch
    {
        Section.OfBook book => [.. Docs.Where(it => Book.Of(it) == book.Id)],
        Section.OfPlace place => [.. Docs.Where(it => it.Place == place.Id)],
        Section.OfTag tag => tag.Name == tagged.Name ? tagged.Docs : [],
        _ => Docs,
    };

    /// <summary>上一次取来的是哪个标签的哪几篇。</summary>
    private (string? Name, IReadOnlyList<DocCard> Docs) tagged = (null, []);

    /// <summary>这一栏的结果取来了没有。没取来的时候列表空着，不说“还没有文档”。</summary>
    public bool IsReady(Section section) => IsLoaded && (section is not Section.OfTag tag || tag.Name == tagged.Name);

    private async Task FetchTagged(string name)
    {
        if (await Attempt(() => Library.Docs(name)) is not { } docs || (section as Section.OfTag)?.Name != name) return;
        tagged = (name, docs);
        Changed?.Invoke();
    }

    /// <summary>能挪到哪几个文集里：同一个来源的，自己在的那个除外。</summary>
    public IReadOnlyList<Book> Neighbors(DocCard card) => [.. Books.Where(it => it.Place == card.Place && it.Id != Book.Of(card))];

    /// <summary>列表和正文并排时，选了一栏就先摆出第一篇，不留一大片空白。</summary>
    public void ShowFirst()
    {
        if (doc is null && section is Section.All or Section.OfBook or Section.OfPlace && DocsOf(section).FirstOrDefault(it => it.Id != going && it.Place != leaving) is { } first) Show(first.Id);
    }

    /// <summary>列表和正文正并排着，往回退就是两样一起离开。</summary>
    public bool IsSplit { get; set; }

    /// <summary>正在扔掉的、正在断开的，列表里还没来得及去掉。</summary>
    private DocId? going;
    private PlaceId? leaving;

    /// <summary>一篇的最后，光标放在这里直接就能接着写。</summary>
    private static readonly Span End = Span.At(int.MaxValue);

    /// <summary>能写的来源，照书架上的次序。“另存一份”列的就是它们。</summary>
    public IEnumerable<Place> Writable => Places.Where(it => !it.IsReadOnly);

    public bool CanWrite(PlaceId place) => PlaceOf(place) is { IsReadOnly: false };

    /// <summary>这一篇能不能写。不能的，改名、删除、放回旧版本、勾待办都不给。</summary>
    public bool CanWrite(DocCard card) => card.IsLoose || CanWrite(card.Place);

    /// <summary>这一栏里能不能新建。不能就不显示那个按钮。</summary>
    public bool CanCreate(Section section) => Room(section) is not null;

    /// <summary>在这一栏里新建，放到哪里。只看不改的没有地方放。</summary>
    private (PlaceId Place, string Folder)? Room(Section section) => section switch
    {
        Section.OfBook own => BookOf(own.Id) is { } book && CanWrite(book.Place) ? (book.Place, book.Folder) : null,
        Section.OfPlace place => CanWrite(place.Id) ? (place.Id, "") : null,
        _ => Writable.FirstOrDefault() is { } first ? (first.Id, "") : null,
    };

    private void Nowhere() => Say("没有能写的来源，先添加一个文件夹");

    /// <summary>在正看着的那个文集里新建一篇。那里只看不改，就放进第一个能写的来源。</summary>
    public async Task NewDoc()
    {
        if ((Room(section) ?? Room(Section.Shelf.It)) is { } room) await Create(room.Place, room.Folder, "未命名", "");
        else Nowhere();
    }

    /// <summary>今天的日记，有就打开，没有就新建。</summary>
    public Task Today()
    {
        if (Writable.FirstOrDefault() is not { } place)
        {
            Nowhere();
            return Task.CompletedTask;
        }
        var day = DateOnly.FromDateTime(DateTime.Now);
        var name = day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        if (Docs.FirstOrDefault(it => it.Place == place.Id && it.Path == $"日记/{name}.md") is not { } old) return Create(place.Id, "日记", name, $"# {day.Heading()}\n\n");
        Show(old.Id, End);
        return Task.CompletedTask;
    }

    private async Task Create(PlaceId place, string folder, string name, string text)
    {
        var card = await Attempt(() => Library.Create(place, folder, name, text));
        await Refresh();
        if (card is not null) Show(card.Id, End);
    }

    /// <summary>写完离开了。没收拾成也不要紧，还是原来的样子。</summary>
    public async Task Tidy(DocId id)
    {
        try
        {
            await Library.Tidy(id);
            await Library.Depart(id);
        }
        catch (Exception)
        {
            // 下次离开时再试。
        }
    }

    /// <summary>换到别的一篇了，原来那一篇先存好，再说一声不写了。</summary>
    private async Task Left(DocId id)
    {
        try
        {
            if (EditorOf(id) is { } editor) await editor.Save();
            await Library.Depart(id);
        }
        catch (Exception)
        {
            // 过一会儿自己也会存、会传。
        }
    }

    public void Show(DocId id, Span? at = null) => Head(id, at, null, isPassing: false);

    /// <summary>打开这一篇，翻到这一节。没有这一节就停在开头。正开着的也会翻过去。</summary>
    public void Show(DocId id, string? anchor) => Head(id, null, anchor, isPassing: false);

    /// <summary>只看一眼：点另一篇就换掉它，见 <see cref="Tab.IsPassing"/>。</summary>
    public void Glance(DocId id, Span? at = null) => Head(id, at, null, isPassing: true);

    private void Land(DocId id, Span? at, string? anchor)
    {
        (Place, Anchor) = (at, anchor);
        if (doc == id) Moved?.Invoke();
        else Doc = id;
    }

    public void Trash(DocCard card)
    {
        going = card.Id;
        if (doc == card.Id && !IsDesk) Doc = null;
        Run(async () =>
        {
            await CloseTabs([card.Id], isForgetting: true);
            await Settled();
            try
            {
                await Library.Trash(card.Id);
            }
            catch (Trouble trouble) when (trouble.Code == TroubleCode.NotFound)
            {
                // 新建了没写就扔的，离开时已经收拾掉了。
            }
        });
    }

    public void Move(DocCard card, string path) => Run(() => Library.Move(card.Id, path));

    /// <summary>只改名，还留在原来的文件夹里。</summary>
    public void Rename(DocCard card, string name)
    {
        var clean = name.Trim();
        if (clean.Length > 0) Move(card, (card.Folder.Length == 0 ? "" : card.Folder + "/") + clean + ".md");
    }

    /// <summary>
    /// 只改方括号里那一个字。文档在这期间变过，就不动它，重新取一遍。只看不改的不动。正开着这一篇的跟着变。做完、重新取过了才回来。
    /// </summary>
    public async Task Complete(Todo todo)
    {
        await Attempt(async () =>
        {
            if (!CanWrite(todo.Card)) return;
            var id = todo.Card.Id;
            // 手上写到一半的先存好，两边才不会改到同一行上去。
            if (editors.Find(it => it.Doc == id) is { } open) await open.Save();
            var opened = await Library.Open(id);
            if (todo.Mark < 1 || string.CompareOrdinal(opened.Text, todo.Mark - 1, "[ ]", 0, 3) != 0) return;
            if (await Library.Save(id, $"{opened.Text[..todo.Mark]}x{opened.Text[(todo.Mark + 1)..]}", opened.Version) is SaveResult.Written) Tell(id);
        });
        await Refresh();
    }

    /// <summary>往回退一步。已经在最外面就返回假。</summary>
    public bool Back()
    {
        if (IsSplit && section != Section.Shelf.It) (Section, Doc) = (Section.Shelf.It, null);
        else if (doc is not null) Doc = null;
        else if (section != Section.Shelf.It) Section = Section.Shelf.It;
        else return false;
        return true;
    }
}
