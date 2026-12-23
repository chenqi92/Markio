using Xunit;

namespace Markio.Tests.Library;

/// <summary>一趟里先做哪个后做哪个，什么时候停，做完收拾什么。</summary>
public class OrderTests : Bench
{
    private static Dictionary<string, string> Nine { get; } = Enumerable.Range(1, 9).ToDictionary(at => $"{at}.md", at => $"第 {at} 篇", Paths.It);

    /// <summary>动了哪几个，按先后。</summary>
    private static List<string> Work(IFakeServer server) =>
        [.. server.Requests.Where(ask => ask.Method is "GET" or "PUT" or "DELETE").Select(ask => Paths.Name(Percent.Decode(ask.Url.AbsolutePath)!)).Where(name => !name.StartsWith('.')).Distinct()];

    [Fact]
    public async Task 先传附件再传文档再取附件最后才删()
    {
        var (server, now) = (new FakeDav(), DateTimeOffset.UtcNow);
        var rig = Rig(server);
        rig.Put(Nine);
        await rig.Sync();
        server.Delete("8.md");
        File.Delete(rig.Disk.File("9.md"));
        server.Put("半旧".Bytes(), "对面半旧的.md", now.AddSeconds(-200));
        server.Put("最旧".Bytes(), "对面最旧的.md", now.AddSeconds(-9_000));
        server.Put("图".Bytes(), "附件/对面的.png", now);
        rig.Put([new("附件/我的.png", "图"), new("我最新的.md", "新"), new("我旧的.md", "旧")]);
        File.SetLastWriteTimeUtc(rig.Disk.File("我最新的.md"), now.AddSeconds(-100).UtcDateTime);
        File.SetLastWriteTimeUtc(rig.Disk.File("我旧的.md"), now.AddSeconds(-300).UtcDateTime);
        server.ForgetRequests();
        await rig.Sync();
        Assert.Equal(["我的.png", "我最新的.md", "对面半旧的.md", "我旧的.md", "对面最旧的.md", "对面的.png", "9.md"], Work(server));
        Assert.Null(rig.Disk.Text("8.md"));
        Handy.Same(rig.Disk.All(), server.All);
    }

    [Fact]
    public async Task 取附件等太久不算断网()
    {
        var server = new FakeDav();
        var rig = Rig(server);
        for (var at = 1; at <= 9; at++) server.Put("图", at <= 5 ? $"大图{at}.png" : $"小图{at}.png");
        server.Plan = ask => ask.Method == "GET" && Percent.Decode(ask.Url.AbsolutePath)!.Contains("大图") ? new Fault.Silent() : null;
        var report = await rig.Sync();
        Assert.Null(report.Stopped);
        Assert.Equal(Enumerable.Range(1, 5).Select(at => $"大图{at}.png"), report.Troubles.Keys.Order(Paths.Sorting));
        Assert.Equal(Enumerable.Range(6, 4).Select(at => $"小图{at}.png"), rig.Disk.All().Keys.Order(Paths.Sorting));
        server.Plan = null;
        await rig.Sync();
        Handy.Same(server.All, rig.Disk.All());
    }

    [Theory]
    [InlineData(false, "png")]
    [InlineData(false, "md")]
    [InlineData(true, "md")]
    public async Task 真连不上三次就停(bool isSilent, string kind)
    {
        var server = new FakeDav();
        var rig = Rig(server);
        await rig.Sync();
        for (var at = 1; at <= 6; at++) server.Put($"字 {at}", $"{at}.{kind}");
        server.Plan = ask => ask.Method != "GET" ? null : isSilent ? new Fault.Silent() : new Fault.Lost();
        var report = await rig.Sync();
        Assert.Equal(isSilent ? TroubleCode.Slow : TroubleCode.Offline, report.Stopped?.Code);
        Assert.Equal(3, report.Troubles.Count);
    }

    [Fact]
    public async Task 做到第几件()
    {
        var server = new FakeDav();
        var rig = Rig(server);
        for (var at = 1; at <= 4; at++) server.Put($"{at}", $"{at}.md");
        rig.Put([new("五.md", "5"), new("图.png", "6")]);
        await rig.Sync();
        Assert.Equal(Enumerable.Range(1, 6).Select(at => (at, 6)), rig.Steps);
        rig.Steps.Clear();
        await rig.Sync();
        // 两边都一样的不算件数。
        Assert.Empty(rig.Steps);
        server.Put("改了", "3.md");
        await rig.Sync();
        Assert.Equal([(1, 1)], rig.Steps);
    }

    [Fact]
    public async Task 同步空出来的文件夹收掉()
    {
        var server = new FakeDav();
        var rig = Rig(server);
        rig.Put(Nine);
        rig.Put([
            new("旅行/京都/行程.md", "一日"), new("旅行/京都/附件/地图.png", "图"), new("读书/茶.md", "春茶"), new("读书/酒.md", "黄酒"), new("工作/周报.md", "这周")]);
        // 用户自己建的，里面还没有东西。
        foreach (var own in (string[])["空文集", "旅行/备用"]) Directory.CreateDirectory(rig.Disk.File(own));
        await rig.Sync();
        rig.Put("旅行/京都/.DS_Store", "缩略图");
        rig.Put("旅行/京都/附件/Thumbs.db", "缩略图");
        foreach (var path in (string[])["旅行/京都/行程.md", "旅行/京都/附件/地图.png", "读书/茶.md"]) server.Delete(path);
        // 对面把“工作”改了名。
        server.Delete("工作/周报.md");
        server.Put("这周", "上班/这一年/周报.md");
        await rig.Sync(isApproving: true);
        Assert.Equal(["上班", "上班/这一年", "旅行", "旅行/备用", "空文集", "读书"], Folders(rig));
        Assert.Equal("这周", rig.Disk.Text("上班/这一年/周报.md"));

        // 往上一级一级都空了，就都收掉。
        server.Delete("上班/这一年/周报.md");
        await rig.Sync();
        Assert.Equal(["旅行", "旅行/备用", "空文集", "读书"], Folders(rig));
    }

    /// <summary>来源自己的那一层不收，收了就当成整个文件夹没了。</summary>
    [Fact]
    public void 最外面那一层不收()
    {
        var disk = Scratch();
        var folder = new Folder(disk.Root);
        disk.Put("缩略图", "Thumbs.db");
        folder.Tidy("");
        Assert.True(File.Exists(disk.File("Thumbs.db")));
        // 本来就不在的不报错。
        folder.Tidy("没有这里/也没有");
        Assert.True(Directory.Exists(disk.Root));
    }

    [Fact]
    public async Task 藏着东西的文件夹不收()
    {
        var server = new FakeDav();
        var rig = Rig(server);
        rig.Put(Nine);
        rig.Put([new("仓库/说明.md", "3"), new("图库/说明.md", "4")]);
        rig.Put("仓库/.git/config", "[core]");
        await rig.Sync();
        Directory.CreateSymbolicLink(rig.Disk.File("图库/别处"), rig.Disk.Root);
        server.Delete("仓库/说明.md");
        server.Delete("图库/说明.md");
        await rig.Sync();
        Assert.Equal("[core]", rig.Disk.Text("仓库/.git/config"));
        Assert.True(Directory.Exists(rig.Disk.File("图库")));
        Handy.Same(Nine, rig.Disk.All());
    }

    private static List<string> Folders(Rig rig) =>
        [.. Directory.EnumerateDirectories(rig.Disk.Root, "*", SearchOption.AllDirectories).Select(folder => Path.GetRelativePath(rig.Disk.Root, folder).Replace('\\', '/'))
            .Where(path => !path.Split('/').Any(part => part.StartsWith('.'))).Order(Paths.Sorting)];
}
