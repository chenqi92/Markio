using Markio.Text;

namespace Markio;

/// <summary>文件树里能做的事。文件和文件夹都行，不只是文档。</summary>
public sealed partial class AppModel
{
    private SideState? side;
    private bool showsTrees;

    public SideState Side => side ??= new SideState(this, Touched);

    /// <summary>每个来源的文件树。<see cref="ShowTrees"/> 以后才有，以后哪里变了跟着换。</summary>
    public IReadOnlyDictionary<PlaceId, FileTree> Trees { get; private set; } = new Dictionary<PlaceId, FileTree>();
    public IReadOnlyList<Star> Stars { get; private set; } = [];

    /// <summary>最近打开的在前。</summary>
    public IReadOnlyList<Recent> Recents { get; private set; } = [];

    /// <summary>从现在起要看文件树了。</summary>
    public async Task ShowTrees()
    {
        if (showsTrees) return;
        showsTrees = true;
        (Side.Tree.Order, Side.Tree.ShowsExtras) = (memory.TreeOrder, memory.ShowsExtras);
        await Attempt(FetchTrees);
        Changed?.Invoke();
    }

    /// <summary>文件树怎么排、显不显示附件，记住。</summary>
    public void Sort(TreeOrder order, bool showsExtras)
    {
        (memory.TreeOrder, memory.ShowsExtras) = (order, showsExtras);
        (Side.Tree.Order, Side.Tree.ShowsExtras) = (order, showsExtras);
    }

    private async Task FetchTrees()
    {
        var trees = new Dictionary<PlaceId, FileTree>();
        foreach (var place in Places)
        {
            try
            {
                trees[place.Id] = await Library.Tree(place.Id);
            }
            catch (Trouble)
            {
                // 这一处够不着，状态里说着原因。
            }
        }
        Trees = trees;
        await FetchMarks();
    }

    private async Task FetchMarks()
    {
        (Stars, Recents) = (await Library.Stars(), await Library.Recents());
        Side.Tree.Use(Places, Trees, Stars, Recents);
    }

    /// <summary>打开了一个以后，“最近”跟着变。</summary>
    internal async Task NoteRecents()
    {
        if (showsTrees) await Attempt(FetchMarks);
    }

    public bool IsStarred(Where own) => Stars.Any(star => star.Place == own.Place && star.Path == own.Path);

    public async Task Star(Where own, bool isOn)
    {
        await Attempt(() => Library.SetStar(isOn, own.Path, own.Place));
        await Attempt(FetchMarks);
    }

    /// <param name="id">空的是全部忘掉。</param>
    public async Task ForgetRecent(DocId? id = null)
    {
        await Attempt(() => Library.ForgetRecent(id));
        await Attempt(FetchMarks);
    }

    /// <summary>树跟着正开着的那一篇：展开到它，选中它。菜单里能关。</summary>
    public void FollowTab()
    {
        if (memory.FollowsTab && doc is { } id && Known(id) is { IsLoose: false } card) Side.Tree.Reveal(new Where(card.Place, card.Path));
    }

    // 起名字

    /// <summary>名字框里先放什么。文档不带 <c>.md</c>，免得误删。</summary>
    public string NameToEdit(Where own) => Side.Tree.Node(own)?.Name ?? own.Name;

    /// <summary>在树里就地改名。</summary>
    public void StartRenaming(Where own)
    {
        if (!CanWrite(own.Place) || own.Path.Length == 0) return;
        Side.Look(SideView.Files);
        Side.Tree.Reveal(own);
        Side.Tree.Naming = new Naming.Old(own);
    }

    /// <summary>在树里出现一行，就地给新的起名。<paramref name="folder"/> 空的就放在选中的那里。</summary>
    public void StartNaming(Where? folder, bool isFolder)
    {
        var room = folder ?? Side.Tree.Room ?? (Writable.FirstOrDefault() is { } first ? new Where(first.Id, "") : null);
        if (room is null || !CanWrite(room.Place))
        {
            Nowhere();
            return;
        }
        Side.Look(SideView.Files);
        Side.Tree.Expose(room);
        Side.Tree.Naming = new Naming.New(room, isFolder);
    }

    /// <summary>名字起好了。空着的、没改的就是不起了。没改成的，名字框留着再改。返回起好了没有。</summary>
    public async Task<bool> Named(string name)
    {
        var (naming, clean, isDone) = (Side.Tree.Naming, name.Trim(), true);
        if (clean.Length > 0)
        {
            isDone = naming switch
            {
                Naming.Old old => await Rename(old.Where, clean),
                Naming.New fresh => await Make(clean, fresh.In, fresh.IsFolder),
                _ => true,
            };
        }
        if (isDone && Side.Tree.Naming == naming) Side.Tree.Naming = null;
        return isDone;
    }

    public async Task<bool> Rename(Where own, string name)
    {
        var shown = NameToEdit(own);
        if (own.Above is not { } above || name.Length == 0 || name == shown) return true;
        // 藏着没显示的 `.md` 补回去。
        return await Move(own, above.Joined(name + own.Name[shown.Length..]));
    }

    /// <summary>真的建出来，打开它。</summary>
    public async Task<bool> Make(string name, Where folder, bool isFolder)
    {
        if (isFolder)
        {
            if (await Attempt(() => Library.MakeFolder(folder.Joined(name).Path, folder.Place)) is not { } path) return false;
            await Refresh();
            Side.Tree.Reveal(folder with { Path = path });
            return true;
        }
        if (FileNode.KindOf(name) == FileKind.Text && name.Contains('.', StringComparison.Ordinal))
        {
            var own = folder.Joined(name);
            if (await Attempt(() => Library.Attach([], name, folder.Path, folder.Place)) is not { } made) return false;
            await Refresh();
            await Open(own with { Path = made });
            return true;
        }
        if (await Attempt(() => Library.Create(folder.Place, folder.Path, Paths.IsDoc(name) ? Paths.Stem(name) : name, "")) is not { } card) return false;
        await Refresh();
        Show(card.Id, End);
        return true;
    }

    // 挪

    /// <summary>能不能放进这个文件夹。同一个来源里才行，也不能放进自己里面。</summary>
    public bool CanMove(IReadOnlyCollection<Where> files, Where goal) => CanWrite(goal.Place) && files.Count > 0
        && files.All(own => own.Place == goal.Place && own != goal && !goal.IsInside(own)) && files.Any(own => own.Above != goal);

    /// <summary>这几个能挪到哪些文件夹里，照树里的先后，一层一层往里。</summary>
    /// <param name="words">只要路径里有这几个字的。</param>
    public IReadOnlyList<Where> Rooms(IReadOnlyCollection<Where> files, string words = "")
    {
        if (files.Count == 0 || !Trees.TryGetValue(files.First().Place, out var tree)) return [];
        var all = new List<Where> { new(tree.Place, "") };
        Add("");
        return all.FindAll(own => CanMove(files, own) && (words.Length == 0 || own.Path.Contains(words, StringComparison.CurrentCultureIgnoreCase)));

        void Add(string folder)
        {
            foreach (var node in tree.Children(folder, showsExtras: true).Where(node => node.Kind == FileKind.Folder))
            {
                all.Add(new Where(tree.Place, node.Path));
                Add(node.Path);
            }
        }
    }

    public async Task Move(IReadOnlyCollection<Where> files, Where goal)
    {
        if (!CanMove(files, goal)) return;
        foreach (var own in files.Where(own => own.Above != goal)) await Move(own, goal.Joined(own.Name));
        Side.Tree.Reveal(goal.Joined(files.Last().Name));
    }

    private async Task<bool> Move(Where own, Where now)
    {
        // 手上写到一半的先存好，链接才改得到一起去。
        await SaveAll(Patience);
        var isFolder = Side.Tree.Node(own)?.Kind == FileKind.Folder;
        var path = await Attempt(async () => isFolder ? await Library.MoveFolder(own.Path, now.Path, own.Place) : (await Library.Move(own.Path, now.Path, own.Place)).Path);
        if (path is null) return false;
        Side.Tree.Follow(own, now with { Path = path });
        await Refresh();
        Side.Tree.Reveal(now with { Path = path });
        return true;
    }

    public async Task Duplicate(Where own)
    {
        await SaveAll(Patience);
        if (await Attempt(() => Library.Duplicate(own.Path, own.Place)) is not { } path) return;
        await Refresh();
        await Open(own with { Path = path });
    }

    /// <summary>拖进来的抄一份放进这个文件夹，原来的不动。文件夹连里面的一起抄。</summary>
    public async Task Bring(IEnumerable<string> files, Where folder)
    {
        // 有一个抄不了，别的照样抄。
        foreach (var file in files) await Attempt(() => Copy(file, folder));
        await Refresh();
    }

    private async Task Copy(string file, Where folder)
    {
        var name = Path.GetFileName(file);
        if (!Directory.Exists(file))
        {
            var data = await Task.Run(() => Disk.Read(file, $"“{name}”"));
            // 是什么文件还是什么文件，一个字节也不换。
            await Library.Attach(data, name, folder.Path, folder.Place);
            return;
        }
        var own = folder with { Path = await Library.MakeFolder(folder.Joined(name).Path, folder.Place) };
        foreach (var each in Directory.EnumerateFileSystemEntries(file).Where(each => !Skipped.Hides(Path.GetFileName(each))).Order(StringComparer.Ordinal)) await Copy(each, own);
    }

    // 扔

    /// <summary>
    /// 扔进回收站。装着东西的文件夹先不扔，返回里面一共有几个文件，界面问一句，再带着 <paramref name="isSure"/> 来。扔了的返回 0。
    /// </summary>
    public async Task<int> Trash(IReadOnlyCollection<Where> files, bool isSure = false)
    {
        var wanted = files.Where(own => CanWrite(own.Place) && own.Path.Length > 0).Distinct().ToList();
        if (wanted.Count == 0) return 0;
        if (!isSure && wanted.Sum(Side.Tree.Count) is > 0 and var inside) return inside;
        // 开着的“未命名”收的时候会改名，照编号才扔得到它。
        var ids = wanted.ToDictionary(own => own, own => Tabs.List.FirstOrDefault(tab => tab.Place == own.Place && tab.Path == own.Path)?.Id);
        // 最后几个字先存好，回收站里的才是全的。
        await CloseTabs([.. Tabs.List.Where(tab => wanted.Exists(own => new Where(tab.Place, tab.Path) is var at && (at == own || at.IsInside(own)))).Select(tab => tab.Id)], isForgetting: true);
        await Settled();
        foreach (var own in wanted)
        {
            await Attempt(() => Side.Tree.Node(own)?.Kind == FileKind.Folder ? Library.TrashFolder(own.Path, own.Place) : ids[own] is { } id ? Throw(id) : Library.Trash(own.Path, own.Place));
        }
        await Refresh();
        return 0;

        async Task Throw(DocId id)
        {
            try
            {
                await Library.Trash(id);
            }
            catch (Trouble trouble) when (trouble.Code == TroubleCode.NotFound)
            {
                // 新建了没写就扔的，收的时候已经没有了。
            }
        }
    }
}
