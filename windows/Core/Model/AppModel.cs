using Markio.Text;

namespace Markio;

/// <summary>界面看到的全部数据。动静从资料库来，这里只负责重新取一遍，不自己记账。只在界面线程上用。</summary>
public sealed class AppModel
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
    public bool IsLoaded { get; private set; }

    /// <summary>列表里的东西变了。</summary>
    public event Action? Changed;

    /// <summary>某一处在同步、没同步成。</summary>
    public event Action? StatusChanged;

    /// <summary>换了一栏，或者打开、关上一篇。</summary>
    public event Action? Moved;

    /// <summary>刚才没做成的事，说一句就好。</summary>
    public event Action<string>? Troubled;

    /// <summary>打开以后翻到哪里：搜索、反向链接点进来用。看过就清掉。</summary>
    public Span? Place { get; set; }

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
            doc = value;
            Moved?.Invoke();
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
                    var (docs, tags) = (await Library.Docs(), await Library.Tags());
                    (Places, Status, Docs, Tags) = (places, status, docs, tags);
                    Books = Book.Sort(docs, places, memory);
                    if (docs.All(it => it.Id != going)) going = null;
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
        if (stage is null) Handle(happened);
        else stage.Post(_ => Handle(happened), null);
    }

    private async void Handle(LibraryEvent happened)
    {
        switch (happened)
        {
            case LibraryEvent.Docs:
                await Refresh();
                break;
            case LibraryEvent.Incoming incoming:
                if (listeners.TryGetValue(incoming.Doc, out var all)) foreach (var hear in all.ToList()) hear();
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
            Say(error is Trouble ? error.Message : $"没做成：{error.Message}");
            return false;
        }
    }

    public async Task<T?> Attempt<T>(Func<Task<T>> work) where T : class
    {
        T? result = null;
        await Attempt(async () => { result = await work(); });
        return result;
    }

    public void Say(string trouble) => Troubled?.Invoke(trouble);

    /// <summary>点一下就去做，做完重新取一遍。</summary>
    public async void Run(Func<Task> work)
    {
        await Attempt(work);
        await Refresh();
    }

    /// <summary>界面已经退出去了还得做完的事。</summary>
    public void Finish(Func<Task> work)
    {
        finishing.RemoveAll(it => it.IsCompleted);
        finishing.Add(Attempt(work));
    }

    /// <summary>刚关掉的那一篇存好了再打开，不然看到的是少几个字的旧样子。</summary>
    public Task Finished() => Task.WhenAll(finishing.ToList());

    public DocCard? Card(DocId id) => Docs.FirstOrDefault(it => it.Id == id);

    public Place? PlaceOf(PlaceId id) => Places.FirstOrDefault(it => it.Id == id);

    public Book? BookOf(string id) => Books.FirstOrDefault(it => it.Id == id);

    /// <summary>合不上的另一份，原来那篇叫什么。</summary>
    public string ClashName(DocCard copy) => copy.Original is { } id && Card(id) is { } original ? original.Name : copy.Name;

    /// <summary>两份合不上，等人来选的。</summary>
    public IEnumerable<DocCard> Clashes => Docs.Where(it => it.Original is not null);

    /// <summary>少了一大批，等人确认的。</summary>
    public IEnumerable<Place> Held => Places.Where(it => Status.TryGetValue(it.Id, out var status) && status.Held.Count > 0);

    public IReadOnlyList<DocCard> DocsOf(Section section) => section switch
    {
        Section.OfBook book => [.. Docs.Where(it => Book.Of(it) == book.Id)],
        Section.OfPlace place => [.. Docs.Where(it => it.Place == place.Id)],
        _ => Docs,
    };

    /// <summary>能挪到哪几个文集里：同一个来源的，自己在的那个除外。</summary>
    public IReadOnlyList<Book> Neighbors(DocCard card) => [.. Books.Where(it => it.Place == card.Place && it.Id != Book.Of(card))];

    /// <summary>列表和正文并排时，选了一栏就先摆出第一篇，不留一大片空白。</summary>
    public void ShowFirst()
    {
        if (doc is null && section is Section.All or Section.OfBook or Section.OfPlace && DocsOf(section).FirstOrDefault(it => it.Id != going) is { } first) Show(first.Id);
    }

    /// <summary>列表和正文正并排着，往回退就是两样一起离开。</summary>
    public bool IsSplit { get; set; }

    /// <summary>正在扔掉的，列表里还没来得及去掉。</summary>
    private DocId? going;

    /// <summary>一篇的最后，光标放在这里直接就能接着写。</summary>
    private static readonly Span End = Span.At(int.MaxValue);

    /// <summary>在正看着的那个文集里新建一篇。</summary>
    public Task NewDoc()
    {
        var book = section is Section.OfBook own ? BookOf(own.Id) : null;
        var place = book?.Place ?? (section as Section.OfPlace)?.Id ?? Places.FirstOrDefault(it => !it.IsReadOnly)?.Id;
        if (place is { } id) return Create(id, book?.Folder ?? "", "未命名", "");
        Say("没有能写的来源，先添加一个文件夹");
        return Task.CompletedTask;
    }

    /// <summary>今天的日记，有就打开，没有就新建。</summary>
    public Task Today()
    {
        if (Places.FirstOrDefault(it => !it.IsReadOnly) is not { } place) return NewDoc();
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
        }
        catch (Exception)
        {
            // 下次离开时再试。
        }
    }

    public void Show(DocId id, Span? at = null)
    {
        Place = at;
        if (doc == id) Moved?.Invoke();
        else Doc = id;
    }

    public void Trash(DocCard card)
    {
        going = card.Id;
        if (doc == card.Id) Doc = null;
        Run(async () =>
        {
            await Finished();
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

    /// <summary>只改方括号里那一个字。文档在这期间变过，就不动它，重新取一遍。</summary>
    public void Complete(Todo todo) => Run(async () =>
    {
        var opened = await Library.Open(todo.Card.Id);
        if (todo.Mark < 1 || string.CompareOrdinal(opened.Text, todo.Mark - 1, "[ ]", 0, 3) != 0) return;
        await Library.Save(todo.Card.Id, $"{opened.Text[..todo.Mark]}x{opened.Text[(todo.Mark + 1)..]}", opened.Version);
    });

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
