using Xunit;

namespace Markio.Tests.Library;

/// <summary>传到一半断了：怎么断都不丢字。</summary>
public class LostWordsTests : Bench
{
    private static FakeDav.Manner Hopeless { get; } = Careless with { CanMove = false, Tears = true };

    [Fact]
    public async Task 先传到旁边再换上去()
    {
        var server = new FakeDav();
        var rig = Rig(server);
        rig.Put("一.md", Handy.Lines(0, 8));
        await rig.Sync();
        rig.Put("一.md", Handy.Lines(0, 9));
        server.Plan = ask => ask.Method == "PUT" ? new Fault.Cut() : null;
        await rig.TrySync();
        // 断了也看不见半截的。
        Assert.Equal(Handy.Lines(0, 8), server.All["一.md"]);
        server.Plan = null;
        await rig.Sync();
        Assert.Equal(Handy.Lines(0, 9), server.All["一.md"]);
        Assert.Equal(Handy.Lines(0, 9), rig.Disk.Text("一.md"));
    }

    [Fact]
    public async Task 没收全的不写进本地()
    {
        var server = new FakeDav();
        var (rig, isShort) = (Rig(server), false);
        var line = new Meddler(server, (ask, reply) => isShort && ask.Method == "GET" ? reply with { Body = reply.Body[..(reply.Body.Length / 2)] } : reply);
        server.Put(Handy.Lines(0, 8), "一.md");
        await rig.Sync(over: line);
        server.Put(Handy.Lines(0, 11), "一.md");
        server.Put(Handy.Lines(20, 29), "二.md");
        isShort = true;
        Assert.Equal(["一.md", "二.md"], (await rig.Sync(over: line)).Troubles.Keys.Order(Paths.Sorting));
        Assert.Equal(Handy.Lines(0, 8), Assert.Single(rig.Disk.All()).Value);
        isShort = false;
        await rig.Sync(over: line);
        Handy.Same(server.All, rig.Disk.All());
    }

    [Fact]
    public async Task 下载的时候本地又写了字()
    {
        var server = new FakeDav();
        var (rig, isFirst) = (Rig(server), Once());
        rig.Put("一.md", "甲\n\n乙\n\n丙\n");
        await rig.Sync();
        server.Put("甲，对面写的\n\n乙\n\n丙\n", "一.md");
        server.Plan = ask =>
        {
            if (ask.Method == "GET" && isFirst()) rig.Put("一.md", "甲\n\n乙\n\n丙，刚写的\n");
            return null;
        };
        await rig.Sync();
        Assert.Equal("甲，对面写的\n\n乙\n\n丙，刚写的\n", rig.Disk.Text("一.md"));
        Handy.Same(rig.Disk.All(), server.All);
    }

    [Fact]
    public async Task 别人留下的半截不当成后半篇被删了()
    {
        var server = new FakeDav(Hopeless);
        var (rig, whole) = (Rig(server), Handy.Lines(0, 8));
        server.Put(whole, "一.md");
        await rig.Sync();
        // 有没有记录，都看得出来是半截。
        foreach (var losesBooks in (bool[])[false, true])
        {
            if (losesBooks) Database.Delete(rig.Books.File("同步.sqlite"));
            server.Put(whole[..(whole.Length / 2)], "一.md");
            Assert.Contains("一.md", (await rig.Sync()).Troubles.Keys);
            Assert.Equal(whole, rig.Disk.Text("一.md"));
            server.Put(whole + "\n后来传完的\n", "一.md");
            await rig.Sync();
            Assert.Equal(whole + "\n后来传完的\n", rig.Disk.Text("一.md"));
            server.Put(whole, "一.md");
            rig.Clock.Pass(30);
            await rig.Sync();
            rig.Put("一.md", whole);
        }
    }

    [Fact]
    public async Task 我传到一半被别人接着改过也不丢后半篇()
    {
        var server = new FakeDav(Hopeless);
        var rig = Rig(server);
        rig.Put("一.md", Handy.Lines(0, 8));
        await rig.Sync();
        rig.Clock.Pass(30);
        await rig.Sync();
        rig.Put("一.md", "新的开头\n" + Handy.Lines(0, 8));
        server.Plan = ask => ask.Method == "PUT" ? new Fault.Cut() : null;
        await rig.TrySync();
        server.Plan = null;
        var half = server.All["一.md"];
        Assert.StartsWith("新的开头", half);
        Assert.DoesNotContain("〔8〕", half);
        server.Put(half + "\n别人加的\n", "一.md");
        rig.Clock.Pass(3_600);
        await rig.Sync();
        for (var at = 0; at <= 8; at++) Assert.Contains($"第〔{at}〕段", server.All["一.md"]);
        Assert.Contains("别人加的", server.All["一.md"]);
        Handy.Same(rig.Disk.All(), server.All);
    }
}
