using Markio.Tests.Text;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>不归我们管的：系统和 NAS 留下的，代码工程里的依赖和产物。</summary>
public class SkippedTests : LibraryBench
{
    private static readonly (string Path, string Text)[] Site =
    [
        ("站点/package.json", "{}"), ("站点/说明.md", "怎么装"), ("站点/dist/首页.md", "首页"), ("站点/node_modules/甲/README.md", "- [ ] 装依赖 #包\n"),
        ("生活/build/健身计划.md", "- [ ] 跑步\n"),
    ];

    [Fact]
    public void 哪些不管几端说得一样()
    {
        var cases = Case.Load("skipped.json", "paths", "hidden", "aside");
        Assert.True(cases.Count >= 8);
        foreach (var item in cases)
        {
            var paths = Case.Strings(item["paths"]);
            Assert.Equal(Case.Strings(item["hidden"]), paths.Where(Skipped.HidesPath));
            Assert.Equal(Case.Strings(item["aside"]).Order(Paths.Sorting), Skipped.Aside(paths).Order(Paths.Sorting));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task 系统留下的不进书架也不传(int kind)
    {
        var server = Either(kind);
        var rig = Rig(server);
        string[] odd = ["读书/@eaDir/茶.md", "#recycle/旧.md", "图/Thumbs.db", "desktop.ini"];
        foreach (var path in odd)
        {
            rig.Put(path, "这台的");
            server.Put("对面的", path);
        }
        rig.Put("读书/茶.md", "春茶");
        server.Put("黄酒", "酒.md");
        Assert.Empty((await rig.Sync()).Troubles);
        Handy.Same(new Dictionary<string, string> { ["读书/茶.md"] = "春茶", ["酒.md"] = "黄酒" }, rig.Disk.All());
        foreach (var path in odd) Assert.Equal(("这台的", "对面的"), (rig.Disk.Text(path), server.All[path]));
    }

    /// <summary>从前的版本把 NAS 的回收站也同步了下来，两边都有，还记着是说好的。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task 以前同步过的两边都留着(int kind)
    {
        const string old = "#recycle/a.md";
        var server = Either(kind);
        var rig = Rig(server);
        rig.Put([new("茶.md", "春茶"), new("a.md", "旧的")]);
        server.Put("旧的", "a.md");
        await rig.Sync();
        using (var ledger = rig.Ledger())
        {
            ledger.Agree(ledger.Bases()["a.md"] with { Path = old, There = old }, null);
            // 没等到回音的删除也不许接着做。
            ledger.Leave(old);
        }
        rig.Put(old, "旧的");
        server.Put("旧的", old);
        server.ForgetRequests();
        for (var turn = 0; turn < 2; turn++) Assert.Empty((await rig.Sync()).Held);
        // 本地那份后来不见了，也不跟着去删对面的。
        File.Delete(rig.Disk.File(old));
        await rig.Sync();
        Assert.Equal("旧的", server.All[old]);
        // 反过来也一样。
        rig.Put(old, "旧的");
        server.Delete(old);
        await rig.Sync();
        Assert.Equal("旧的", rig.Disk.Text(old));
        Assert.DoesNotContain(server.Requests, ask => ask.Method is "DELETE" or "PUT" or "MOVE");
        using (var ledger = rig.Ledger()) Assert.Equal(["a.md", "茶.md"], ledger.Bases().Keys.Order(Paths.Sorting));
    }

    [Fact]
    public async Task 工程里的产物照样同步只是不进书架()
    {
        var dav = new FakeDav();
        var library = Library(Scratch(), transport: dav);
        foreach (var (path, text) in Site) dav.Put(text, path);
        var place = (await library.AddRemote("家里", new Origin.WebDav(FakeDav.Address, "小陈"), "密码")).Id;
        await library.Refresh(place);
        Assert.Equal(["生活/build/健身计划.md", "站点/说明.md"], (await library.Docs()).Select(card => card.Path).Order(Paths.Sorting));
        Assert.Equal("- [ ] 装依赖 #包\n", (await library.Read("站点/node_modules/甲/README.md", place)).Text());
        Assert.Empty(await library.Search("装依赖"));
        Assert.Equal(["跑步"], (await library.Todos()).Select(todo => todo.Text));
        Assert.Empty(await library.Tags());
        var about = (await library.Docs()).Single(card => card.Path == "站点/说明.md");
        Assert.Empty(await library.Follow("README", about.Id));
        // 改了的照样传出去。
        await library.Write("改过".Bytes(), "站点/node_modules/甲/README.md", place);
        await library.Refresh(place);
        Assert.Equal("改过", dav.All["站点/node_modules/甲/README.md"]);
    }

    [Fact]
    public async Task 已经进了书架的要拿下来()
    {
        var desk = await Desk([.. Site.Where(one => one.Path is not ("站点/package.json" or "站点/node_modules/甲/README.md"))]);
        Assert.Equal(["生活/build/健身计划.md", "站点/dist/首页.md", "站点/说明.md"], await desk.All());
        var id = await desk.Id("站点/dist/首页.md");
        // 放进工程文件，旁边的产物就不算文档了。文件一直都在。
        desk.Folder.Put("{}", "站点/package.json");
        await desk.Library.Refresh(desk.Place);
        Assert.Equal(["生活/build/健身计划.md", "站点/说明.md"], await desk.All());
        Assert.Empty(await desk.Search("首页"));
        Assert.Equal("首页", desk.Folder.Text("站点/dist/首页.md"));
        File.Delete(desk.Folder.File("站点/package.json"));
        await desk.Library.Refresh(desk.Place);
        // 回来了还是原来那一篇。
        Assert.Equal(id, await desk.Id("站点/dist/首页.md"));
    }

    /// <summary>放进去就再也看不见了。</summary>
    [Fact]
    public async Task 留给系统的名字不许新建()
    {
        var desk = await Desk(("茶.md", "春茶"));
        Assert.Equal(TroubleCode.InvalidName, (await Refuses(() => desk.Library.Create(desk.Place, "#recycle", "茶", ""))).Code);
        Assert.Equal(TroubleCode.InvalidName, (await Refuses(async () => await desk.Library.Move(await desk.Id("茶.md"), "lost+found/茶.md"))).Code);
        Assert.Equal(["茶.md"], await desk.All());
    }
}
