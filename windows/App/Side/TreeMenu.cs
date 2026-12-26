using Markio.Design;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui.Side;

/// <summary>右键一个或几个文件能做的事。只看不改的来源里，会动文件的那些不出现。</summary>
internal sealed class TreeMenu(AppModel model, Hands hands)
{
    private TreeState Tree => model.Side.Tree;

    public MenuFlyout? Of(TreeRow row) => row switch
    {
        TreeRow.OfPlace place => Menus.Of([.. Room(new Where(place.Place.Id, "")), Menus.Split(), .. PlaceViews.Items(model, hands.Adder, place.Place, hands.Root)]),
        TreeRow.OfStar { Star: var star } => Of([new Where(star.Place, star.Path)]),
        TreeRow.OfRecent { Recent: var one } => Menus.Of([.. one.Place is { } place ? Items(new Where(place, one.Path)).Append(Menus.Split()) : [], Menus.Item("从最近里去掉", Glyph.Close, () => _ = model.ForgetRecent(one.Id))]),
        TreeRow.OfFile => Of(Tree.Picked),
        _ => null,
    };

    public MenuFlyout Of(IReadOnlyList<Where> files) => files.Count == 1 ? Menus.Of([.. Items(files[0])]) : Menus.Of([.. Items(files)]);

    private IEnumerable<MenuFlyoutItemBase?> Items(Where own)
    {
        var kind = Tree.Node(own)?.Kind ?? FileNode.KindOf(own.Path);
        var isMine = model.CanWrite(own.Place);
        if (kind == FileKind.Folder) foreach (var item in Room(own)) yield return item;
        else yield return Menus.Item("打开", Glyph.Doc, () => _ = hands.Open(own));
        if (kind is FileKind.Doc or FileKind.Text or FileKind.Picture) yield return Menus.Item("在新窗口打开", Glyph.Window, () => hands.Apart(own));
        yield return Menus.Split();
        var isStarred = model.IsStarred(own);
        yield return Menus.Item(isStarred ? "不再收藏" : "收藏", Glyph.Star, () => _ = model.Star(own, !isStarred));
        var docCard = kind == FileKind.Doc ? model.Docs.FirstOrDefault(c => c.Place == own.Place && c.Path == own.Path) : null;
        if (isMine && docCard is not null)
        {
            yield return Menus.Item(docCard.IsPinned ? "取消置顶" : "钉在最前", Glyph.Pin, () => _ = model.ToggleDocPin(docCard));
            yield return DocColorVisuals.ColorSubMenu(model, docCard);
        }
        if (isMine)
        {
            yield return Menus.Item("改名", Glyph.Edit, () => model.StartRenaming(own), keys: "F2");
            yield return Menus.Item("移动到…", Glyph.Move, () => hands.Move([own]));
            if (docCard is not null && model.Writable.Any(p => p.Id != own.Place))
            {
                yield return Menus.Item("挪到别的来源…", Glyph.Share, () => _ = model.Attempt(() => PlaceExtraDialogs.MoveDocAcrossPlaces(hands.Root, model, docCard)));
            }
            if (kind != FileKind.Folder) yield return Menus.Item("再来一份", Glyph.Clash, () => _ = model.Duplicate(own));
        }
        yield return Menus.Split();
        if (kind == FileKind.Doc)
        {
            yield return Menus.Item("复制链接", Glyph.Link, () => Copier.Put(hands.LinkTo(own)));
            if (docCard is not null)
            {
                if (model.ServerSiteOf(own.Place) is not null)
                {
                    yield return Menus.Item("公开到网站…", Glyph.Globe, () => _ = model.Attempt(() => ServerNotePublishDialog.Show(hands.Window, hands.Root, model, docCard.Id)));
                }
                yield return Menus.Item("这一篇附近的关系图…", Glyph.Diagram, () => _ = model.Attempt(() => NoteGraphDialog.Show(hands.Root, model, docCard.Id)));
            }
        }
        else if (kind == FileKind.Folder && model.Books.FirstOrDefault(b => b.Place == own.Place && b.Folder == own.Path) is { } folderBook)
        {
            if (model.ServerSiteOf(own.Place) is not null)
            {
                yield return Menus.Item("公开到网站…", Glyph.Globe, () => _ = model.Attempt(() => ServerBookPublishDialog.Show(hands.Window, hands.Root, model, folderBook.Place, folderBook.Folder)));
            }
            yield return Menus.Item("导出整本电子书（.epub）…", Glyph.Shelf, () => _ = model.Attempt(() => Node5Exporters.ExportBookEpub(hands.Window, model, folderBook)));
            yield return Menus.Item("导出为静态网站…", Glyph.Globe, () => _ = model.Attempt(() => StaticSiteExportDialog.Show(hands.Window, hands.Root, model, initialBook: folderBook)));
        }
        yield return Menus.Item("复制路径", null, () => _ = hands.CopyPath([own]));
        yield return Menus.Item("在资源管理器里显示", Glyph.Folder, () => _ = hands.Reveal(own));
        if (kind is FileKind.Doc or FileKind.Text) yield return Menus.Item("以前的版本", Glyph.History, () => _ = hands.History(own));
        if (kind == FileKind.Doc) yield return Menus.Item("带走一份…", Glyph.Share, () => _ = hands.HandOff([own]));
        if (!isMine) yield break;
        yield return Menus.Split();
        yield return Menus.Item("删除", Glyph.Bin, () => _ = hands.Trash([own]), Use.Bad, "Delete");
    }

    private IEnumerable<MenuFlyoutItemBase?> Items(IReadOnlyList<Where> files)
    {
        var isMine = files.All(own => model.CanWrite(own.Place));
        yield return Menus.Item($"打开这 {files.Count} 个", Glyph.Doc, () => _ = hands.Open(files));
        if (isMine && files.Any(own => Paths.IsDoc(own.Path)))
        {
            yield return Menus.Item("加标签…", Glyph.Tag, () => _ = model.Attempt(async () =>
            {
                if (await Menus.AskName(hands.Root, "加标签", "") is { } rawTag)
                {
                    var count = await model.BatchAddTag(files, rawTag);
                    if (count > 0) hands.Good($"已给 {count} 篇加上标签");
                }
            }));
        }
        // 几个来源的混在一起选的，挪不到一处去。
        if (isMine && files.Select(own => own.Place).Distinct().Count() == 1) yield return Menus.Item("移动到…", Glyph.Move, () => hands.Move(files));
        yield return Menus.Item("复制路径", null, () => _ = hands.CopyPath(files));
        if (files.Any(own => Tree.Node(own)?.Kind is FileKind.Doc)) yield return Menus.Item("带走一份…", Glyph.Share, () => _ = hands.HandOff(files));
        if (!isMine) yield break;
        yield return Menus.Split();
        yield return Menus.Item("删除", Glyph.Bin, () => _ = hands.Trash(files), Use.Bad, "Delete");
    }

    /// <summary>文件夹和来源都有的几样。</summary>
    private IEnumerable<MenuFlyoutItemBase?> Room(Where own)
    {
        if (model.CanWrite(own.Place))
        {
            yield return Menus.Item("新建文档", Glyph.Add, () => model.StartNaming(own, isFolder: false));
            yield return Menus.Item("新建文件夹", Glyph.NewFolder, () => model.StartNaming(own, isFolder: true));
        }
        yield return Menus.Item("在这里查找", Glyph.Search, () =>
        {
            model.Side.Sweep.Reach = own.Path.Length == 0 ? new SweepReach.InPlace(own.Place) : new SweepReach.InFolder(own);
            model.Side.Look(SideView.Search);
        });
    }

    /// <summary>空白处的右键，管整棵树怎么排。</summary>
    public MenuFlyout Blank()
    {
        void Order(TreeOrder order) => model.Sort(order, Tree.ShowsExtras);
        return Menus.Of([
            .. Tree.Place is { } place ? Room(new Where(place, "")).Append(Menus.Split()) : [],
            Menus.Toggle("按名字", Tree.Order == TreeOrder.Name, () => Order(TreeOrder.Name)),
            Menus.Toggle("按名字倒过来", Tree.Order == TreeOrder.NameDown, () => Order(TreeOrder.NameDown)),
            Menus.Toggle("新改的在前", Tree.Order == TreeOrder.Modified, () => Order(TreeOrder.Modified)),
            Menus.Split(),
            Menus.Toggle("显示附件", Tree.ShowsExtras, () => model.Sort(Tree.Order, !Tree.ShowsExtras)),
            Menus.Toggle("跟着正开着的那一篇", hands.Memory.FollowsTab, () =>
            {
                hands.Memory.FollowsTab = !hands.Memory.FollowsTab;
                model.FollowTab();
            }),
            Menus.Item("全部收起", null, Tree.ShutAll)]);
    }
}
