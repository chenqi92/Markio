using System.Diagnostics;
using Xunit;

namespace Markio.Tests.Library;

public class FolderTests : Bench
{
    private readonly Scratch disk;
    private readonly Folder folder;

    public FolderTests()
    {
        disk = Scratch();
        folder = new Folder(disk.Root);
    }

    private static string Version(string text) => Digest.Version(text.Bytes());

    [Fact]
    public void 跳过点开头的和软链接()
    {
        var outside = Scratch();
        outside.Put("别处的", "外面.md");
        foreach (var path in (string[])["茶.md", "读书/水经注.md", ".藏着.md", ".git/config", "读书/.DS_Store", "读书/desktop.ini", "Thumbs.db", "名字 & # % 空格.md"]) disk.Put("x", path);
        Directory.CreateSymbolicLink(disk.File("链接"), outside.Root);
        File.CreateSymbolicLink(disk.File("链接.md"), outside.File("外面.md"));
        Assert.Equal(["名字 & # % 空格.md", "茶.md", "读书/水经注.md"], folder.List().Items.Select(item => item.Path).Order(StringComparer.Ordinal));
        Assert.Throws<Trouble>(() => folder.Read("链接/外面.md"));
        Assert.Throws<Trouble>(() => folder.Write("改".Bytes(), "链接/外面.md", Version("别处的")));
        Assert.Throws<Trouble>(() => folder.Trash("链接/外面.md"));
        Assert.Equal("别处的", outside.Text("外面.md"));
    }

    [Fact]
    public void 写之前核对内容不看时间()
    {
        const string path = "深/一点/茶.md";
        folder.Write("一".Bytes(), path, null);
        Assert.Throws<Folder.Changed>(() => folder.Write("二".Bytes(), path, null));
        var modified = File.GetLastWriteTimeUtc(disk.File(path));
        // 别的程序改了内容，又把时间改了回去。
        disk.Put("丨", path);
        File.SetLastWriteTimeUtc(disk.File(path), modified);
        var changed = Assert.Throws<Folder.Changed>(() => folder.Write("二".Bytes(), path, Version("一")));
        Assert.Equal("丨", changed.Now?.Text());
        Assert.Equal("丨", disk.Text(path));
        Assert.Equal("丨", folder.Write("二".Bytes(), path, Version("丨"))?.Text());
        Assert.Equal("二", disk.Text(path));
        // 没有留下临时文件。
        Assert.Single(Directory.GetFileSystemEntries(disk.File("深/一点")));
    }

    [Fact]
    public void 内容变了标记就变()
    {
        disk.Put("一", "茶.md");
        var before = folder.Find("茶.md");
        Thread.Sleep(20);
        disk.Put("丨", "茶.md");
        Assert.NotEqual(before?.Stamp, folder.Find("茶.md")?.Stamp);
    }

    [Fact]
    public void 名字撞了往后编号()
    {
        Assert.Equal("图/a.png", folder.Add("1".Bytes(), "图/a.png"));
        Assert.Equal("图/a 2.png", folder.Add("2".Bytes(), "图/a.png"));
        Assert.Equal("图/a 3.png", folder.Add("3".Bytes(), "图/a.png"));
        Assert.Equal("1", disk.Text("图/a.png"));
    }

    [Fact]
    public void 挪动不会盖掉别的()
    {
        disk.Put("茶", "茶.md");
        disk.Put("水", "水.md");
        Assert.Throws<Folder.Changed>(() => folder.Move("茶.md", "水.md"));
        folder.Move("茶.md", "喝/茶.md");
        Handy.Same(new Dictionary<string, string> { ["喝/茶.md"] = "茶", ["水.md"] = "水" }, disk.All());
        Assert.Equal(TroubleCode.NotFound, Assert.Throws<Trouble>(() => folder.Move("没有.md", "有.md")).Code);
    }

    [Fact]
    public void 扔掉的能还原()
    {
        var date = DateTimeOffset.FromUnixTimeSeconds(1_000);
        disk.Put("旧的", "读书/茶.md");
        folder.Trash("读书/茶.md", date: date);
        disk.Put("新的", "读书/茶.md");
        folder.Trash("读书/茶.md", date: date);
        Assert.Empty(disk.All());
        Assert.Equal([new Folder.Thrown("读书/茶.md", date.AddSeconds(1)), new Folder.Thrown("读书/茶.md", date)], folder.Trashed());
        // 几个平台放在同一个地方。
        Assert.Equal("旧的", disk.Text(".markio/回收站/19700101-001640/读书/茶.md"));
        // 先还最近扔的。
        Assert.Equal("读书/茶.md", folder.Restore("读书/茶.md"));
        Assert.Equal("新的", disk.Text("读书/茶.md"));
        Assert.Equal("读书/茶 2.md", folder.Restore("读书/茶.md"));
        Assert.Equal("旧的", disk.Text("读书/茶 2.md"));
        Assert.Throws<Trouble>(() => folder.Restore("读书/茶.md"));
    }

    [Fact]
    public void 扔之前内容变了就不扔()
    {
        disk.Put("刚写的", "茶.md");
        Assert.Throws<Folder.Changed>(() => folder.Trash("茶.md", Version("以前的")));
        Assert.Throws<Folder.Changed>(() => folder.Remove("茶.md", Version("以前的")));
        Assert.Equal("刚写的", disk.Text("茶.md"));
    }

    [Fact]
    public void 整个文件夹没了要报错不能当成空的() =>
        Assert.Equal(TroubleCode.NotFound, Assert.Throws<Trouble>(() => new Folder(disk.File("没有这里")).List()).Code);

    [Fact]
    public void 看不了的子文件夹要说出来()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        disk.Put("x", "锁着/茶.md");
        File.SetUnixFileMode(disk.File("锁着"), UnixFileMode.None);
        try
        {
            var listing = folder.List();
            Assert.Empty(listing.Items);
            Assert.True(listing.Hides("锁着/茶.md"));
            Assert.False(listing.Hides("锁着的.md"));
        }
        finally
        {
            File.SetUnixFileMode(disk.File("锁着"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public void 写到一半留下的隔一天才清()
    {
        disk.Put("刚写的", "读书/.markio-tmp-新");
        disk.Put("很久以前的", "读书/.markio-tmp-旧");
        File.SetLastWriteTimeUtc(disk.File("读书/.markio-tmp-旧"), DateTime.UtcNow.AddDays(-2));
        Assert.Empty(folder.List().Items);
        Assert.Equal(["刚写的"], Directory.GetFiles(disk.File("读书")).Select(File.ReadAllText));
    }

    [Fact]
    public async Task 正被占着的等一等就写进去了()
    {
        disk.Put("一", "茶.md");
        var held = new FileStream(disk.File("茶.md"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        // 自己一条线程：别的测试占满线程池时，也马上开始。
        var writing = Task.Factory.StartNew(() => folder.Write("二".Bytes(), "茶.md", Version("一")), default, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        await Task.Delay(200);
        Assert.False(writing.IsCompleted);
        var watch = Stopwatch.StartNew();
        await held.DisposeAsync();
        await writing;
        Assert.Equal("二", disk.Text("茶.md"));
        Assert.True(watch.ElapsedMilliseconds < 1_500);
    }

    [Fact]
    public void 一直占着不放就说清楚()
    {
        disk.Put("一", "茶.md");
        using var held = new FileStream(disk.File("茶.md"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var trouble = Assert.Throws<Trouble>(() => folder.Write("二".Bytes(), "茶.md", Version("一")));
        Assert.Contains("正被别的程序用着", trouble.Message);
        Assert.Single(Directory.GetFileSystemEntries(disk.Root));
    }

    /// <summary>OneDrive 的占位文件。读它就会下载，几百兆的笔记文件夹会一下子全拉下来。</summary>
    [Fact]
    public async Task 没下载的只列出来不去读()
    {
        var isAway = true;
        var picky = new Folder(disk.Root) { Away = info => isAway && info.Name == "云上的.md" };
        disk.Put("春茶", "云上的.md");
        disk.Put("黄酒", "本地的.md");
        using var records = new Records(Scratch().Root);
        var place = Guid.NewGuid();
        // 看两遍也不去读。
        for (var turn = 0; turn < 2; turn++) await new Survey(place, picky, records, () => { }).Run(default);
        Assert.Equal(["云上的.md", "本地的.md"], records.Shelf.Rows(place).Keys.Order(Paths.Sorting));
        Assert.Single(records.Index.States(place));
        // 下载好了，内容就补上。
        isAway = false;
        await new Survey(place, picky, records, () => { }).Run(default);
        Assert.Equal(2, records.Index.States(place).Count);
        // 又腾出了空间，还是原来那一篇，搜得到的照样搜得到。
        isAway = true;
        Assert.Empty(await new Survey(place, picky, records, () => { }).Run(default));
        Assert.Equal(2, records.Index.States(place).Count);
    }

    [Fact]
    public async Task 没下载的不传也不当成删了()
    {
        var rig = Dav();
        rig.Put(Six);
        await rig.Sync();
        rig.Put("0.md", "改过，可是还没下载回来");
        rig.Put("新的.md", "也没下载");
        using var ledger = new Ledger(rig.Books.File("同步.sqlite"));
        var folder = new Folder(rig.Disk.Root) { Away = info => info.Name is "0.md" or "1.md" or "新的.md" };
        var report = await new Engine(folder, rig.Server.Over(rig.Server), ledger, "书房") { Width = 1, Now = rig.Clock.Now }.Run();
        Assert.Empty(report.Held);
        Handy.Same(Six, rig.Server.All);
        Assert.Equal(7, rig.Disk.All().Count);
    }
}
