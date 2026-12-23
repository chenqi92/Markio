using System.Text.RegularExpressions;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>踩过的坑：看不清楚的不能当成没有了，说不准的不能当成会。</summary>
public class LessonTests : Bench
{
    private static readonly Fault[] Faults =
    [
        new Fault.Login(), new Fault.HalfList(), new Fault.EmptyList(), new Fault.Status(500), new Fault.Status(200), new Fault.Status(204), new Fault.ReplyLost(), new Fault.Lost(),
    ];

    // 看不清楚的，不能当成没有了

    [Theory]
    [CombinatorialData(8, 2)]
    public async Task 列表不完整时谁也不删(int which, int kind)
    {
        var (rig, fault) = (Rig(Either(kind)), Faults[which]);
        rig.Put(Six);
        await rig.Sync();
        Handy.Same(Six, rig.Server.All);
        rig.Put("新的.md", "刚写的");
        rig.Server.Plan = ask => rig.Server.IsList(ask) ? fault : null;
        var report = await rig.TrySync();
        // 说是空的，也只能停下来问人。
        if (fault is Fault.EmptyList) Assert.Equal(6, report?.Held.Count);
        else Assert.Null(report);
        Assert.Equal(7, rig.Disk.All().Count);
        Assert.True(rig.Server.All.Count >= 6);
        rig.Server.Plan = null;
        await rig.Sync();
        Assert.Equal(7, rig.Disk.All().Count);
        Handy.Same(rig.Disk.All(), rig.Server.All);
    }

    [Fact]
    public async Task 列表断在哪里都看得出来()
    {
        var server = new FakeDav();
        foreach (var (path, text) in Six) server.Put(text, path);
        var headers = HttpAsk.Table(("Depth", "1"), ("Authorization", "Basic " + Convert.ToBase64String("小陈:密码".Bytes())));
        var whole = (await server.Send(new HttpAsk("PROPFIND", new Uri(FakeDav.Address), headers), default)).Body;
        Assert.Equal(7, DavXml.Read(whole)?.Count);
        for (var cut = 0; cut < whole.Length; cut++) Assert.Null(DavXml.Read(whole[..cut]));
    }

    [Fact]
    public async Task S3的列表断在哪里都看得出来()
    {
        var server = new FakeS3();
        foreach (var (path, text) in Six) server.Put(text, path);
        Assert.Equal(6, (await server.Remote(Cut(int.MaxValue)).List(default)).Files.Count);
        for (var size = 0; ; size++)
        {
            try
            {
                var seen = await server.Remote(Cut(size)).List(default);
                Assert.True(seen.Files.Count == 6, $"断在 {size}");
                return;
            }
            catch (Trouble)
            {
            }
        }

        // 有的服务器不说一共几个，那样只能靠看有没有收尾。
        Meddler Cut(int size) => new(server, (_, reply) =>
        {
            var body = Regex.Replace(reply.Body.Text(), "<KeyCount>\\d+</KeyCount>", "").Bytes();
            return reply with { Body = body[..Math.Min(size, body.Length)] };
        });
    }

    [Fact]
    public async Task 有一个文件夹列不出来不当成里面没了()
    {
        var rig = Dav();
        rig.Put(new Dictionary<string, string> { ["甲/一.md"] = "1", ["乙/二.md"] = "2", ["丙.md"] = "3" });
        await rig.Sync();
        rig.Server.Plan = ask => rig.Server.IsList(ask) && ask.Url.AbsolutePath.Contains(Percent.Encode("甲")) ? new Fault.Status(500) : null;
        rig.Put("乙/二.md", "2 改");
        var report = await rig.Sync();
        Assert.Empty(report.Held);
        Assert.Equal(3, rig.Disk.All().Count);
        // 别的文件夹照常同步。
        Assert.Equal("2 改", rig.Server.All["乙/二.md"]);
    }

    [Fact]
    public async Task 换了服务器或桶就从头认识()
    {
        var rig = Rig(new FakeS3());
        rig.Put(Six);
        await rig.Sync();
        // 同样的地址，换一个空的桶名字下面。
        var other = new FakeS3(prefix: "另一处");
        other.Put("对面原有的", "6.md");
        other.Put("第 0 篇", "0.md");
        await rig.Sync(other.Remote());
        Assert.Equal(7, rig.Disk.All().Count);
        Handy.Same(rig.Disk.All(), other.All);
        Handy.Same(Six, rig.Server.All);
    }

    [Fact]
    public async Task 少一两个照删少一大批先问()
    {
        var server = new FakeDav();
        var rig = Rig(server);
        for (var at = 0; at < 40; at++) rig.Put($"{at}.md", $"第 {at} 篇");
        await rig.Sync();
        for (var at = 0; at < 4; at++) server.Delete($"{at}.md");
        var report = await rig.Sync();
        Assert.Empty(report.Held);
        Assert.Equal(36, rig.Disk.All().Count);
        for (var at = 4; at < 9; at++) server.Delete($"{at}.md");
        report = await rig.Sync(isApproving: true);
        Assert.Equal((5, 36), (report.Held.Count, rig.Disk.All().Count));
        report = await rig.Sync();
        Assert.Equal((0, 31), (report.Held.Count, rig.Disk.All().Count));
        // 反过来，本地少了一大批，对面也先不删。
        for (var at = 9; at < 15; at++) File.Delete(rig.Disk.File($"{at}.md"));
        report = await rig.Sync();
        Assert.Equal((6, 31), (report.Held.Count, server.All.Count));
        Assert.DoesNotContain(server.Requests.TakeLast(8), ask => ask.Method == "DELETE");
    }

    [Fact]
    public async Task 总共就一篇没了也要问()
    {
        var server = new FakeDav();
        var rig = Rig(server);
        rig.Put("一.md", "1");
        await rig.Sync();
        server.Delete("一.md");
        Assert.Equal(["一.md"], (await rig.Sync()).Held);
        Assert.Single(rig.Disk.All());
    }
}
