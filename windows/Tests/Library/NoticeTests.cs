using System.Text.RegularExpressions;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>踩过的坑：哪一版说不准的，不能当成没变过；一个坏的不耽误别的。</summary>
public class NoticeTests : Bench
{
    // 哪一版

    [Fact]
    public async Task 没有标记时十秒内的改动也看得出来()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var server = new FakeDav(Careless with { Tag = null, TellsTag = false }, () => now);
        var rig = Rig(server);
        server.Put("买 2 盒", "一.md");
        await rig.Sync();
        // 大小一样，时间只记到秒，看上去和刚才那一版一模一样。
        server.Put("买 3 盒", "一.md");
        await rig.Sync();
        Assert.Equal("买 3 盒", rig.Disk.Text("一.md"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task 写的时候都带着条件(int kind)
    {
        var rig = Rig(kind == 0 ? new FakeDav(new() { CanMove = false }) : new FakeS3());
        rig.Put("一.md", "1");
        await rig.Sync();
        rig.Put("一.md", "2");
        await rig.Sync();
        var puts = rig.Server.Requests.Where(ask => ask.Method == "PUT" && !ask.Url.AbsolutePath.Contains(".markio")).ToList();
        Assert.Equal(2, puts.Count);
        Assert.Equal("*", puts[0].Header("If-None-Match"));
        Assert.NotNull(puts[1].Header("If-Match"));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task 列完以后被别人抢先改了不盖掉(bool isGuarded, bool canMove)
    {
        var server = new FakeDav((isGuarded ? new FakeDav.Manner() : Careless) with { CanMove = canMove });
        var (rig, isFirst) = (Rig(server), Once());
        rig.Put("一.md", "甲\n\n乙\n\n丙\n");
        await rig.Sync();
        rig.Clock.Pass(30);
        await rig.Sync();
        rig.Put("一.md", "甲\n\n乙\n\n丙，我写的\n");
        // 我这边要写了，别人刚好写完。
        server.Plan = ask =>
        {
            if (ask.Method == "PUT" && isFirst()) server.Put("甲，别人写的\n\n乙\n\n丙\n", "一.md");
            return null;
        };
        await rig.Sync();
        Assert.Equal("甲，别人写的\n\n乙\n\n丙，我写的\n", server.All["一.md"]);
        Handy.Same(rig.Disk.All(), server.All);
    }

    [Fact]
    public async Task 见了条件就拒绝的不当成会()
    {
        var traits = await new FakeDav(new() { HatesConditions = true }).Remote().Probe(true, default);
        Assert.False(traits.GuardsWrites || traits.GuardsRemoval || traits.GuardsMove);
        var rig = Dav(new() { HatesConditions = true });
        rig.Put("一.md", "1");
        await rig.Sync();
        rig.Put("一.md", "2");
        await rig.Sync();
        Assert.Equal("2", Assert.Single(rig.Server.All).Value);
    }

    private static readonly Fault[] Passing = [new Fault.Status(500), new Fault.Status(503), new Fault.Login(), new Fault.Lost(), new Fault.ReplyLost(), new Fault.Cut()];

    /// <summary>试的时候偶尔回一个 500 或者一张登录页，不能就此认定它不会，更不能认定它会。</summary>
    [Theory]
    [CombinatorialData(4, 6)]
    public async Task 试本领时碰上临时的毛病不会记错(int kind, int which)
    {
        IFakeServer server = kind switch
        {
            0 => new FakeDav(),
            1 => new FakeDav(Careless),
            2 => new FakeS3(),
            _ => new FakeS3(new() { GuardsPut = false, GuardsDelete = false }),
        };
        var truth = await server.Over(server).Probe(true, default);
        var whole = server.Requests.Count;
        for (var at = 0; at < whole; at++)
        {
            var count = 0;
            server.Plan = _ => count++ == at ? Passing[which] : null;
            RemoteTraits traits;
            try
            {
                traits = await server.Over(server).Probe(true, default);
            }
            catch (Trouble)
            {
                continue;
            }
            // 桶名放在哪里两种都行得通，不算错。
            Assert.Equal(truth, traits with { IsHostStyle = truth.IsHostStyle });
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task 取文件时来了登录页不当成正文(int kind)
    {
        var rig = Rig(Either(kind));
        rig.Put("一.md", "原来的\n");
        await rig.Sync();
        (rig.Server as FakeDav)?.Put("别处写的\n", "一.md");
        (rig.Server as FakeS3)?.Put("别处写的\n", "一.md");
        rig.Server.Plan = ask => ask.Method == "GET" && !rig.Server.IsList(ask) ? new Fault.Login() : null;
        Assert.Contains("一.md", (await rig.Sync()).Troubles.Keys);
        Assert.Equal("原来的\n", rig.Disk.Text("一.md"));
        rig.Server.Plan = null;
        await rig.Sync();
        Assert.Equal("别处写的\n", rig.Disk.Text("一.md"));
        Handy.Same(rig.Disk.All(), rig.Server.All);
    }

    // 一个坏的不耽误别的

    [Fact]
    public async Task 一个传不上去别的照传()
    {
        var server = new FakeDav();
        var rig = Rig(server);
        server.Plan = ask => ask.Method is "PUT" or "MOVE" && $"{ask.Header("Destination")}{ask.Url.AbsoluteUri}".Contains("3.md") ? new Fault.Status(413) : null;
        rig.Put(Six);
        var report = await rig.Sync();
        Assert.Equal(["3.md"], report.Troubles.Keys);
        Assert.Null(report.Stopped);
        Assert.Equal(5, server.All.Count);
    }

    [Fact]
    public async Task 断在半路下次接着来()
    {
        var server = new FakeDav();
        var (rig, left) = (Rig(server), 60);
        for (var at = 0; at < 20; at++) rig.Put($"{at}.md", $"第 {at} 篇");
        await rig.TrySync(new Meddler(server, before: _ =>
        {
            if (--left < 0) throw new OperationCanceledException();
        }));
        var half = server.All.Count;
        Assert.InRange(half, 1, 19);
        var before = server.Requests.Count;
        await rig.Sync();
        Assert.Equal(20, server.All.Count);
        // 已经传好的不再传。
        Assert.Equal(20 - half, server.Requests.Skip(before).Count(ask => ask.Method == "PUT"));
    }

    [Fact]
    public async Task 两边本来就一样的直接登记()
    {
        var server = new FakeDav();
        var rig = Rig(server);
        foreach (var (path, text) in Six) server.Put(text, path);
        rig.Put(Six);
        var report = await rig.Sync();
        Assert.Equal(0, report.Pulled.Count + report.Clashes.Count + report.Troubles.Count);
        Assert.DoesNotContain(server.Requests, ask => ask.Method == "PUT" && !ask.Url.AbsolutePath.Contains(".markio-tmp"));
        Handy.Same(Six, server.All);
        Handy.Same(Six, rig.Disk.All());
    }

    // 名字

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task 各种名字和空文件都来回得了(int kind)
    {
        string[] names = ["a & b.md", "c#d.md", "100%.md", "100%25.md", "空 格/中 文.md", "e+f?.md", "Caf\u00e9.md", "ｱ;=@:,'()[]~.md", "空的.md"];
        var files = names.ToDictionary(name => name, name => name == "空的.md" ? "" : $"这是{name}", Paths.It);
        var server = Either(kind);
        var (first, second) = (Rig(server), Rig(server));
        first.Put(files);
        await first.Sync();
        Handy.Same(files, server.All);
        Assert.Empty((await second.Sync()).Troubles);
        Handy.Same(files, second.Disk.All());
        // 改和删也认得同一个名字。
        foreach (var name in names) second.Put(name, "改过");
        await second.Sync();
        await first.Sync();
        Handy.Same(names.ToDictionary(name => name, _ => "改过", Paths.It), first.Disk.All());
    }

    [Fact]
    public async Task 拆开写的重音字母和合着写的是同一篇()
    {
        var server = new FakeDav();
        var rig = Rig(server);
        server.Put("对面的\n", "Cafe\u0301.md");
        rig.Put("Caf\u00e9.md", "对面的\n");
        await rig.Sync();
        Assert.Equal((1, 1), (rig.Disk.All().Count, server.All.Count));
        rig.Put("Caf\u00e9.md", "对面的\n\n改过\n");
        await rig.Sync();
        Assert.Equal("对面的\n\n改过\n", Assert.Single(server.All).Value);
    }

    // 合不上

    [Fact]
    public async Task 合不上两份都留而且原来位置放对面的()
    {
        var server = new FakeDav();
        var (first, second) = (Rig(server), Rig(server));
        first.Put("图.bin", "一\0");
        await first.Sync();
        await second.Sync();
        first.Put("图.bin", "二\0");
        second.Put("图.bin", "三\0");
        await first.Sync();
        var clash = Assert.Single((await second.Sync()).Clashes);
        Assert.Equal("图.bin", Clash.Original(clash));
        Assert.Equal(("二\0", "三\0"), (second.Disk.Text("图.bin"), second.Disk.Text(clash)));
        await first.Sync();
        Handy.Same(second.Disk.All(), first.Disk.All());
        Assert.Equal(2, first.Disk.All().Count);
        // 换下来之前留过底。
        Assert.Contains("三\0", second.Kept);
    }
}
