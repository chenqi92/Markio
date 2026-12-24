using System.Diagnostics;
using System.Text.Json.Nodes;
using Markio.Tests.Text;
using Xunit;

namespace Markio.Tests.Library;

public class TreeTests : LibraryBench
{
    private static IEnumerable<string> Shown(IEnumerable<FileNode> nodes) => nodes.Select(node => node.Kind == FileKind.Folder ? node.Name + "/" : node.Name);

    private static string Sorted(IEnumerable<string> names) => string.Join(' ', names.Order(StringComparer.Ordinal));

    /// <summary>不经过磁盘，直接把名单交给目录。</summary>
    private Shelf Listed(IReadOnlyCollection<string> files, IEnumerable<string> folders, Func<string, double> modified, PlaceId place)
    {
        var (listing, known) = (new Folder.Listing(), folders.ToHashSet());
        foreach (var path in files)
        {
            listing.Items.Add(new Folder.Item(path, 1, "1", DateTimeOffset.UnixEpoch.AddSeconds(modified(path))));
            for (var above = Paths.Folder(path); above.Length > 0; above = Paths.Folder(above)) known.Add(above);
        }
        listing.Folders.AddRange(known);
        var shelf = Own(new Shelf(Scratch().File("目录.sqlite")));
        shelf.Settle(listing, place);
        return shelf;
    }

    [Fact]
    public void 几端一样的用例()
    {
        foreach (var item in Case.Load("tree.json", "files", "folders", "modified", "order", "extras", "tree", "kinds"))
        {
            if (item.Has("kinds"))
            {
                foreach (var (name, kind) in item.Table("kinds")) Assert.Equal((item.Name, name, kind!.GetValue<string>()), (item.Name, name, FileNode.KindOf(name).ToString().ToLowerInvariant()));
            }
            if (!item.Has("tree")) continue;
            var (place, times) = (Guid.NewGuid(), item["modified"] as JsonObject);
            var shelf = Listed(Case.Strings(item["files"]), item.Has("folders") ? Case.Strings(item["folders"]) : [], path => times?[path]?.GetValue<double>() ?? 0, place);
            var order = item.TryText("order") switch { "name_down" => TreeOrder.NameDown, "modified" => TreeOrder.Modified, _ => TreeOrder.Name };
            var tree = shelf.Tree(place);
            foreach (var (folder, names) in item.Table("tree"))
            {
                Assert.Equal((IEnumerable<string>)[item.Name, folder, .. Case.Strings(names)], [item.Name, folder, .. Shown(tree.Children(folder, order, item["extras"]?.GetValue<bool>() ?? false))]);
            }
        }
    }

    /// <summary>变了几个的，原来排好的接着用，和从头排的一样。</summary>
    [Fact]
    public void 变了几个以后排的还是对的()
    {
        var (dice, place) = (new Dice(9), Guid.NewGuid());
        var files = Enumerable.Range(0, 60).Select(at => $"{dice.Roll(0, 99)}篇{"abAB"[at % 4]}.md").ToHashSet();
        var shelf = Listed(files, [], _ => 0, place);
        for (var round = 0; round < 40; round++)
        {
            foreach (var order in Enum.GetValues<TreeOrder>()) shelf.Tree(place).Children("", order);
            for (var turn = dice.Roll(1, 4); turn > 0; turn--)
            {
                if (dice.Chance(0.5) && files.Count > 0)
                {
                    var gone = files.Order(StringComparer.Ordinal).ElementAt(dice.Roll(0, files.Count - 1));
                    files.Remove(gone);
                    shelf.Drop(gone, place);
                }
                else
                {
                    var fresh = $"{dice.Roll(0, 99)}篇{"abAB"[dice.Roll(0, 3)]}.txt";
                    files.Add(fresh);
                    shelf.Put(new Folder.Item(fresh, 1, "1", DateTimeOffset.UnixEpoch.AddSeconds(dice.Roll(0, 5))), place);
                }
            }
            var (now, other) = (shelf.Tree(place), Guid.NewGuid());
            var again = Listed(files, [], path => now.Node(path)!.Modified.ToUnixTimeSeconds(), other).Tree(other);
            foreach (var order in Enum.GetValues<TreeOrder>()) Assert.Equal(again.Children("", order).Select(node => node.Path), now.Children("", order).Select(node => node.Path));
        }
    }

    /// <summary>约定是第一次显示 0.3 秒，界限放宽到三倍。没优化的那种只摆五千个。</summary>
    [Fact]
    public void 几万个文件很快摆好()
    {
#if DEBUG
        var (count, limit) = (5_000, 3000);
#else
        var (count, limit) = (50_000, 900);
#endif
        var (place, listing, shelf) = (Guid.NewGuid(), new Folder.Listing(), Own(new Shelf(Scratch().File("目录.sqlite"))));
        for (var at = 0; at < count; at++) listing.Items.Add(new Folder.Item($"第{at * 100 / count}组/第{at * 500 / count}册/第{at}篇.{(at % 7 == 0 ? "png" : "md")}", 1, "1", default));
        listing.Folders.AddRange(listing.Items.Select(item => Paths.Folder(item.Path)).SelectMany(path => (string[])[Paths.Folder(path), path]).Distinct());
        var first = Timed("摆好", () =>
        {
            shelf.Settle(listing, place);
            var tree = shelf.Tree(place);
            Assert.Equal((100, 5), (tree.Children().Count, tree.Children("第7组").Count));
        });
        shelf.Look(place);
        var again = Timed("没变再来一遍", () =>
        {
            Assert.False(shelf.Settle(listing, place).IsNew);
            Assert.Equal("第0组", shelf.Tree(place).Children()[0].Name);
        });
        var changed = new Folder.Listing();
        changed.Items.AddRange(listing.Items);
        changed.Folders.AddRange(listing.Folders);
        changed.Items[1] = changed.Items[1] with { Size = 2 };
        shelf.Look(place);
        var one = Timed("变了一个", () =>
        {
            Assert.True(shelf.Settle(changed, place).IsNew);
            Assert.Equal(100, shelf.Tree(place).Children().Count);
        });
        // 全在一个文件夹里的，头一次要排几万个名字。
        var flat = Listed([.. Enumerable.Range(0, count).Select(at => $"第{at * 7919L % count}节 茶.md")], [], _ => 0, place);
        var sorted = Timed("一个文件夹里全部排好", () => Assert.Equal(count, flat.Tree(place).Children().Count));
        Assert.True(new[] { first, again, one, sorted }.Max() < limit, $"{first} {again} {one} {sorted}");

        double Timed(string what, Action work)
        {
            var watch = Stopwatch.StartNew();
            work();
            Console.WriteLine($"{count} 个文件，{what}：{watch.Elapsed.TotalMilliseconds:F1} ms");
            return watch.Elapsed.TotalMilliseconds;
        }
    }

    [Fact]
    public async Task 打开就有磁盘上的全部()
    {
        var desk = await Desk(("茶/绿茶.md", "嫩\n"), ("茶/配置.yaml", "a: 1\n"), ("水.md", "清\n"), (".藏着/一.md", "x"));
        desk.Folder.Put([9], "茶/附件/叶.png");
        desk.Folder.Put([9], "图/叶.png");
        Directory.CreateDirectory(desk.Folder.File("空的"));
        await desk.Library.Refresh(desk.Place);
        var tree = await desk.Library.Tree(desk.Place);
        Assert.False(tree.IsPartial);
        Assert.Equal(Sorted(["茶/", "空的/", "水"]), Sorted(Shown(tree.Children())));
        Assert.Equal(Sorted(["茶/", "空的/", "图/", "水"]), Sorted(Shown(tree.Children(showsExtras: true))));
        Assert.Equal(await desk.Id("茶/绿茶.md"), tree.Node("茶/绿茶.md")?.Doc);
        Assert.True(tree.Node("茶/配置.yaml") is { Kind: FileKind.Text, Size: 5 });
        Assert.Null(tree.Node(".藏着"));
        Assert.Equal(Sorted(["茶/绿茶.md", "茶/配置.yaml", "茶/附件/叶.png"]), Sorted(tree.Files("茶").Select(node => node.Path)));
        await Refuses(() => desk.Library.Tree(Guid.NewGuid()));
    }

    [Fact]
    public async Task 刚打开应用先给记得的再补全()
    {
        var desk = await Desk(("茶/绿茶.md", "嫩\n"), ("茶/配置.yaml", "a: 1\n"));
        await desk.Library.DisposeAsync();
        var again = Library(desk.Home);
        var heard = Listen(again);
        var first = await again.Tree(desk.Place);
        Assert.True(first.IsPartial);
        Assert.Equal(["绿茶"], Shown(first.Children("茶")));
        // 没人叫它看，它自己去看一遍，看完说一声。
        await Handy.Until(async () => heard(new LibraryEvent.Docs(desk.Place)) && !(await again.Tree(desk.Place)).IsPartial, "看完磁盘");
        Assert.Equal(Sorted(["绿茶", "配置.yaml"]), Sorted(Shown((await again.Tree(desk.Place)).Children("茶"))));
    }

    [Fact]
    public async Task 应用里动过的马上在树里()
    {
        var desk = await Desk(("茶/绿茶.md", "嫩\n"));
        var (library, place) = (desk.Library, desk.Place);
        var fresh = await library.Create(place, "茶/新", "白茶", "白\n");
        await library.Attach([1], "叶.png", "茶/附件", place);
        await Are("新/", "绿茶", "附件/");
        Assert.Equal(fresh.Id, (await library.Tree(place)).Node("茶/新/白茶.md")?.Doc);
        await library.Move(fresh.Id, "茶/白茶.md");
        await Are("新/", "白茶", "绿茶", "附件/");
        await library.Trash(fresh.Id);
        await library.Trash("茶/附件/叶.png", place);
        await Are("新/", "绿茶", "附件/");
        // 再看一遍磁盘，还是这个样子。
        await library.Refresh(place);
        await Are("新/", "绿茶", "附件/");

        async Task Are(params string[] names) => Assert.Equal(Sorted(names), Sorted(Shown((await library.Tree(place)).Children("茶", showsExtras: true))));
    }

    [Fact]
    public async Task 依赖和产物在树里不在书架()
    {
        const string inside = "站点/node_modules/b/README.md";
        var desk = await Desk(("站点/package.json", "{}"), ("站点/说明.md", "一"), (inside, "依赖"));
        Assert.True((await desk.Library.Tree(desk.Place)).Node(inside) is { Kind: FileKind.Doc, Doc: null });
        Assert.Equal(["站点/说明.md"], await desk.All());
        // 照样打得开，打开了也不进书架。
        var opened = await desk.Library.Open(inside, desk.Place);
        Assert.Equal(("依赖", true), (opened.Text, opened.Card.IsDoc));
        await desk.Library.Refresh(desk.Place);
        Assert.Equal(["站点/说明.md"], await desk.All());
        Assert.Empty(await desk.Search("依赖"));
    }

    // 哪一层的文件夹都一样管

    private static bool IsFolder(Desk desk, string path) => new Folder(desk.Folder.Root).IsFolder(path);

    [Fact]
    public async Task 哪一层都能新建()
    {
        var desk = await Desk(("茶/绿茶.md", "嫩\n"));
        Assert.Equal("茶/云南/古树", await desk.Library.MakeFolder("茶/云南/古树", desk.Place));
        Assert.True(IsFolder(desk, "茶/云南/古树"));
        Assert.Equal(["古树"], (await desk.Library.Tree(desk.Place)).Children("茶/云南").Select(node => node.Name));
        // 已经有的、只差大小写的，都算撞名。
        await desk.Library.MakeFolder("茶/Tea", desk.Place);
        Assert.Equal("已经有一个叫“tea”的了", (await Refuses(() => desk.Library.MakeFolder("茶/tea", desk.Place))).Message);
        foreach (var path in (string[])["茶/云南", "茶/绿茶.md", "../外面", "茶/ "]) await Refuses(() => desk.Library.MakeFolder(path, desk.Place));
    }

    [Fact]
    public async Task 里面一层改名编号历史链接都还在()
    {
        var desk = await Desk(
            ("茶/云南/普洱.md", "见 [滇红](滇红.md)、[水](../../水.md)\n"), ("茶/云南/滇红.md", "红\n"), ("茶/云南/表.csv", "a,b\n"),
            ("水.md", "[普](茶/云南/普洱.md)、[表](茶/云南/表.csv)、[[普洱]]\n"));
        var (id, table) = (await desk.Id("茶/云南/普洱.md"), await desk.Library.Open("茶/云南/表.csv", desk.Place));
        await desk.Edit("茶/云南/普洱.md", "见 [滇红](滇红.md)、[水](../../水.md)。\n");
        await desk.Library.Save(table.Card.Id, "a,c\n", table.Version);
        Assert.Equal("茶/滇", await desk.Library.MoveFolder("茶/云南", "茶/滇", desk.Place));
        Assert.Equal("[普](茶/滇/普洱.md)、[表](茶/滇/表.csv)、[[普洱]]\n", desk.Folder.Text("水.md"));
        Assert.Equal("见 [滇红](滇红.md)、[水](../../水.md)。\n", desk.Folder.Text("茶/滇/普洱.md"));
        for (var turn = 0; turn < 2; turn++)
        {
            Assert.Equal(id, await desk.Id("茶/滇/普洱.md"));
            Assert.Single(await desk.Library.History(id));
            var again = await desk.Library.Open("茶/滇/表.csv", desk.Place);
            Assert.Equal((table.Card.Id, "a,c\n"), (again.Card.Id, again.Text));
            Assert.Equal(["a,b\n"], (await desk.Library.History(table.Card.Id)).Select(old => old.Text));
            Assert.Null((await desk.Library.Tree(desk.Place)).Node("茶/云南"));
            await desk.Library.Refresh(desk.Place);
        }
    }

    [Fact]
    public async Task 挪到别的文件夹里面相对的链接也对()
    {
        var desk = await Desk(
            ("茶/云南/普洱.md", "见 [滇红](滇红.md)、[水](../../水.md)、[绿](../绿茶.md)\n"), ("茶/云南/滇红.md", "红\n"), ("茶/绿茶.md", "[普](云南/普洱.md)\n"), ("水.md", "清\n"),
            ("酒/黄酒.md", "甜\n"));
        await desk.Library.MoveFolder("茶/云南", "酒/各地/云南", desk.Place);
        Assert.Equal("见 [滇红](滇红.md)、[水](../../../水.md)、[绿](../../../茶/绿茶.md)\n", desk.Folder.Text("酒/各地/云南/普洱.md"));
        Assert.Equal("[普](../酒/各地/云南/普洱.md)\n", desk.Folder.Text("茶/绿茶.md"));
        // 挪到最外层。
        await desk.Library.MoveFolder("酒/各地/云南", "云南", desk.Place);
        Assert.Equal("见 [滇红](滇红.md)、[水](../水.md)、[绿](../茶/绿茶.md)\n", desk.Folder.Text("云南/普洱.md"));
        Assert.Equal("[普](../云南/普洱.md)\n", desk.Folder.Text("茶/绿茶.md"));
    }

    [Fact]
    public async Task 不能挪进自己里面也不能盖掉别人()
    {
        var desk = await Desk(("茶/云南/普洱.md", "熟\n"), ("茶/安徽/祁红.md", "香\n"));
        foreach (var goal in (string[])["茶/云南/里面", "茶/云南/云南/深"])
        {
            Assert.Equal("不能把“云南”放进它自己里面", (await Refuses(() => desk.Library.MoveFolder("茶/云南", goal, desk.Place))).Message);
        }
        Assert.Equal("已经有一个叫“安徽”的了", (await Refuses(() => desk.Library.MoveFolder("茶/云南", "茶/安徽", desk.Place))).Message);
        await Refuses(() => desk.Library.MoveFolder("茶/没有", "茶/有", desk.Place));
        // 那里只有个空文件夹的，正好用它。
        await desk.Library.MakeFolder("茶/空", desk.Place);
        await desk.Library.MoveFolder("茶/安徽", "茶/空", desk.Place);
        await desk.Library.MoveFolder("茶/空", "茶/安徽", desk.Place);
        // 名字开头一样的不是里面。
        await desk.Library.MoveFolder("茶/云南", "茶/云南茶", desk.Place);
        Handy.Same(new Dictionary<string, string> { ["茶/云南茶/普洱.md"] = "熟\n", ["茶/安徽/祁红.md"] = "香\n" }, desk.Folder.All());
    }

    [Fact]
    public async Task 只改大小写也行()
    {
        var desk = await Desk(("茶/tea/a.md", "一\n"), ("b.md", "[a](茶/tea/a.md)\n"));
        var id = await desk.Id("茶/tea/a.md");
        await desk.Library.MoveFolder("茶/tea", "茶/Tea", desk.Place);
        Handy.Same(new Dictionary<string, string> { ["茶/Tea/a.md"] = "一\n", ["b.md"] = "[a](茶/Tea/a.md)\n" }, desk.Folder.All());
        await desk.Library.Refresh(desk.Place);
        Assert.Equal(id, await desk.Id("茶/Tea/a.md"));
    }

    /// <summary>Windows 的磁盘不分大小写，新旧名字指的是同一个文件夹。</summary>
    [Fact]
    public void 不分大小写的磁盘上文件夹也能只改大小写()
    {
        var disk = Scratch();
        var folder = Blind.Over(disk.Root);
        disk.Put("春茶", "喝的/Tea/a.md");
        folder.MoveFolder("喝的/Tea", "喝的/tea");
        Assert.Equal(["喝的/tea/a.md"], disk.All().Keys);
        disk.Put("黄酒", "喝的/Wine/b.md");
        Assert.Throws<Folder.Changed>(() => folder.MoveFolder("喝的/tea", "喝的/wine"));
        Assert.Throws<Folder.Changed>(() => folder.MakeFolder("喝的/WINE"));
    }

    [Fact]
    public async Task 只看不改的动不了()
    {
        var desk = await Desk(("茶/云南/普洱.md", "熟\n"));
        await desk.Library.SetReadOnly(desk.Place, true);
        foreach (var work in (Func<Task>[])
        [
            () => desk.Library.MakeFolder("茶/新", desk.Place), () => desk.Library.MoveFolder("茶/云南", "云南", desk.Place), () => desk.Library.TrashFolder("茶/云南", desk.Place),
            () => desk.Library.Duplicate("茶/云南/普洱.md", desk.Place), () => desk.Library.Move("茶/云南/普洱.md", "普洱.md", desk.Place), () => desk.Library.Trash("茶/云南/普洱.md", desk.Place),
        ]) Assert.Equal(TroubleCode.ReadOnly, (await Refuses(work)).Code);
        Handy.Same(new Dictionary<string, string> { ["茶/云南/普洱.md"] = "熟\n" }, desk.Folder.All());
    }

    [Fact]
    public async Task 里面一层扔掉都能还原()
    {
        var desk = await Desk(("茶/云南/普洱.md", "熟\n"), ("茶/云南/表.csv", "a\n"), ("茶/绿茶.md", "嫩\n"));
        desk.Folder.Put([9], "茶/云南/附件/叶.png");
        await desk.Library.MakeFolder("茶/云南/空", desk.Place);
        await desk.Library.Refresh(desk.Place);
        var id = await desk.Id("茶/云南/普洱.md");
        await desk.Library.TrashFolder("茶/云南", desk.Place);
        Assert.Equal(["茶/绿茶.md"], await desk.All());
        Assert.True(!IsFolder(desk, "茶/云南") && IsFolder(desk, "茶"));
        Assert.Equal(["绿茶"], (await desk.Library.Tree(desk.Place)).Children("茶", showsExtras: true).Select(node => node.Name));
        foreach (var one in await desk.Library.Binned()) await desk.Library.Restore(one);
        Assert.Equal(Sorted(["茶/云南/普洱.md", "茶/云南/表.csv", "茶/云南/附件/叶.png", "茶/绿茶.md"]), Sorted(desk.Folder.All().Keys));
        Assert.Equal(id, await desk.Id("茶/云南/普洱.md"));
    }

    [Fact]
    public async Task 藏着东西的文件夹不替人删()
    {
        var desk = await Desk(("茶/云南/普洱.md", "熟\n"), ("茶/云南/.git/config", "别动\n"));
        Assert.Contains(".git", (await Refuses(() => desk.Library.TrashFolder("茶/云南", desk.Place))).Message);
        Assert.Equal("别动\n", desk.Folder.Text("茶/云南/.git/config"));
        Assert.Empty(await desk.All());
        Assert.Equal(FileKind.Folder, (await desk.Library.Tree(desk.Place)).Node("茶/云南")?.Kind);
    }
}
