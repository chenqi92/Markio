using Xunit;

namespace Markio.Tests.Library;

/// <summary>Windows 的磁盘：不分大小写，有些名字放不下。</summary>
public class CaseTests : Bench
{
    private static async Task<Engine.Report> Sync(Rig rig)
    {
        using var ledger = new Ledger(rig.Books.File("同步.sqlite"));
        return await new Engine(Blind.Over(rig.Disk.Root), rig.Server.Over(rig.Server), ledger, "书房") { Width = 1, Now = rig.Clock.Now }.Run();
    }

    [Fact]
    public async Task 对面有放不下的名字说出来别的照常()
    {
        var server = new FakeDav();
        var rig = Rig(server);
        server.Put("1", "买 2 盒?.md");
        server.Put("2", "茶.md");
        server.Put("3", "aux/酒.md");
        for (var turn = 0; turn < 2; turn++)
        {
            var report = await Sync(rig);
            Assert.Equal(["aux/酒.md", "买 2 盒?.md"], report.Troubles.Keys.Order(Paths.Sorting));
            Assert.Contains("Windows", report.Troubles["买 2 盒?.md"]);
            Assert.Null(report.Stopped);
            Assert.Empty(report.Held);
        }
        Assert.Equal(["茶.md"], rig.Disk.All().Keys);
        Assert.Equal(3, server.All.Count);
    }

    [Fact]
    public async Task 只改大小写的名字对面跟着改()
    {
        var server = new FakeDav();
        var rig = Rig(server);
        rig.Put("Tea.md", "春茶");
        rig.Put("酒.md", "黄酒");
        await Sync(rig);
        File.Move(rig.Disk.File("Tea.md"), rig.Disk.File("tea.md"));
        await Sync(rig);
        Handy.Same(rig.Disk.All(), server.All);
        Assert.Contains("tea.md", server.All.Keys);
        // 改名又改字的也一样。
        File.Move(rig.Disk.File("tea.md"), rig.Disk.File("TEA.md"));
        rig.Put("TEA.md", "秋茶");
        await Sync(rig);
        Handy.Same(rig.Disk.All(), server.All);
        Assert.Equal(2, server.All.Count);
    }

    /// <summary>磁盘不分大小写时，对面的两个文件夹落进同一个里。不能把对面的改名，不然两台电脑会改个没完。</summary>
    [Fact]
    public async Task 文件夹只差大小写的按对面的认()
    {
        var server = new FakeDav();
        var rig = Rig(server);
        server.Put("春茶", "Notes/茶.md");
        await Sync(rig);
        // 另一台电脑上叫 notes，里面又多了一篇。
        server.Put("黄酒", "notes/酒.md");
        rig.Put("Notes/酒.md", "黄酒");
        await Sync(rig);
        server.ForgetRequests();
        rig.Put("Notes/酒.md", "黄酒一两");
        rig.Clock.Pass(60);
        await Sync(rig);
        var report = await Sync(rig);
        Assert.False(report.DidWork);
        Handy.Same(new Dictionary<string, string> { ["Notes/茶.md"] = "春茶", ["notes/酒.md"] = "黄酒一两" }, server.All);
        Assert.DoesNotContain(server.Requests, ask => ask.Method == "DELETE" || ask.Method == "MOVE" && !ask.Url.AbsolutePath.Contains(".markio-tmp"));
    }

    /// <summary>资源管理器随手放的。传上去别人看着碍眼，对面有的也不去动它。</summary>
    [Fact]
    public async Task 系统自己放的文件两边都不管()
    {
        var server = new FakeDav();
        var rig = Rig(server);
        server.Put("别人电脑上的", "读书/desktop.ini");
        rig.Put("读书/Thumbs.db", "这台电脑上的");
        rig.Put("读书/茶.md", "春茶");
        for (var turn = 0; turn < 2; turn++) await Sync(rig);
        Assert.Equal(["读书/desktop.ini", "读书/茶.md"], server.All.Keys.Order(Paths.Sorting));
        Assert.False(File.Exists(rig.Disk.File("读书/desktop.ini")));
        Assert.Equal("这台电脑上的", rig.Disk.Text("读书/Thumbs.db"));
        Assert.DoesNotContain(server.Requests, ask => ask.Url.AbsolutePath.Contains("desktop") || ask.Url.AbsolutePath.Contains("Thumbs"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task 对面两个只差大小写的放不下的那个说出来(bool isKnown)
    {
        var server = new FakeDav();
        var rig = Rig(server);
        server.Put("春茶", "tea.md");
        if (isKnown)
        {
            // 以前同步过 tea.md，后来本地让 Tea.md 占了那个位置，对面又改过 tea.md。
            await Sync(rig);
            File.Move(rig.Disk.File("tea.md"), rig.Disk.File("Tea.md"));
            rig.Put("Tea.md", "黄酒");
            server.Put("秋茶", "tea.md");
        }
        else server.Put("黄酒", "Tea.md");
        var first = await Sync(rig);
        if (isKnown)
        {
            // 说好的只有这一篇，它在本地没了就是全没了：多写了一篇不算答过，人答了才往下走。
            Assert.Equal(["tea.md"], first.Held);
            Assert.Equal(["tea.md"], (await Sync(rig)).Held);
            using var ledger = rig.Ledger();
            new Engine(Blind.Over(rig.Disk.Root), server.Over(server), ledger, "书房").Approve(first.Held);
        }
        await Sync(rig);
        var before = server.Requests.Count;
        var report = await Sync(rig);
        // 说得清楚，也不会一趟一趟地重来。
        Assert.Contains("只差大小写", Assert.Single(report.Troubles).Value);
        Assert.True(server.Requests.Count - before < 6);
        Assert.Equal(2, server.All.Count);
        Assert.Single(rig.Disk.All());
    }

    [Fact]
    public void 改名只改大小写不算撞名()
    {
        var disk = Scratch();
        var folder = Blind.Over(disk.Root);
        disk.Put("春茶", "喝的/Tea.md");
        folder.Move("喝的/Tea.md", "喝的/tea.md");
        Assert.Equal(["喝的/tea.md"], disk.All().Keys);
        Assert.True(folder.Has("喝的/tea.md"));
        Assert.False(folder.Has("喝的/Tea.md"));
        // 真撞上别的还是不行。
        disk.Put("黄酒", "酒.md");
        disk.Put("米酒", "Wine.md");
        Assert.Throws<Folder.Changed>(() => folder.Move("酒.md", "wine.md"));
        Assert.Throws<Folder.Changed>(() => folder.Write("红酒".Bytes(), "WINE.md", null));
        Assert.Equal("Wine 2.md", folder.Add("红酒".Bytes(), "Wine.md"));
        Assert.Equal("米酒", disk.Text("Wine.md"));
    }

    [Fact]
    public async Task 列表里也只剩新名字还是原来那一篇()
    {
        var (disk, place) = (Scratch(), Guid.NewGuid());
        using var records = new Records(Scratch().Root);
        var survey = new Survey(place, Blind.Over(disk.Root), records, () => { });
        disk.Put("春茶", "Tea.md");
        disk.Put("黄酒", "Notes/酒.md");
        await survey.Run(default);
        var before = records.Shelf.Rows(place).Values.ToDictionary(row => row.Hash!, row => row.Id);
        File.Move(disk.File("Tea.md"), disk.File("tea.md"));
        Directory.Move(disk.File("Notes"), disk.File("notes"));
        await survey.Run(default);
        var rows = records.Shelf.Rows(place);
        Assert.Equal(["notes/酒.md", "tea.md"], rows.Keys.Order(Paths.Sorting));
        Assert.Equal(before, rows.Values.ToDictionary(row => row.Hash!, row => row.Id));
    }
}
