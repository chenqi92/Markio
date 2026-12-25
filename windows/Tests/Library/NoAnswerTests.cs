using Xunit;

namespace Markio.Tests.Library;

/// <summary>没有回音、两台同时写：说不准写没写成的时候，一个字不丢，也不多出来。</summary>
public class NoAnswerTests : Bench
{
    [Theory]
    [CombinatorialData(2, 3)]
    public async Task 传了没回音不丢也不重(int which, int kind)
    {
        IFakeServer server = kind switch { 0 => new FakeDav(), 1 => new FakeDav(Careless with { CanMove = false }), _ => new FakeS3() };
        var (rig, isFirst) = (Rig(server), Once());
        rig.Put("一.md", Handy.Lines(0, 2));
        await rig.Sync();
        rig.Put("一.md", Handy.Lines(0, 3));
        server.Plan = ask => ask.Method is "PUT" or "MOVE" && isFirst() ? which == 0 ? new Fault.ReplyLost() : new Fault.Lost() : null;
        await rig.TrySync();
        server.Plan = null;
        rig.Put("一.md", Handy.Lines(0, 4));
        await rig.Sync();
        Assert.Equal(Handy.Lines(0, 4), Assert.Single(server.All).Value);
        Handy.Same(rig.Disk.All(), server.All);
    }

    [Fact]
    public void 差一个字的两段是两件事()
    {
        Assert.False(Traces.IsThere("", "第〔1〕段", "第〔9〕段"));
        Assert.False(Traces.IsThere("买 2 盒", "买 3 盒", "买 2 盒"));
        Assert.False(Traces.IsThere("", "好\n好", "好"));
        Assert.True(Traces.IsThere("", "第〔1〕段", "别的\n第〔1〕段"));
        Assert.False(Traces.Landed("甲\n乙", "甲\n乙\n第〔1〕段", "甲\n乙\n第〔9〕段"));
    }

    [Fact]
    public async Task 没回音以后对面有一段很像的不当成是我写的()
    {
        var server = new FakeDav(Careless with { CanMove = false });
        var rig = Rig(server);
        rig.Put("一.md", "标题\n");
        await rig.Sync();
        rig.Put("一.md", "标题\n\n第〔1〕段\n");
        server.Plan = ask => ask.Method == "PUT" ? new Fault.Lost() : null;
        await rig.TrySync();
        server.Plan = null;
        server.Put("标题\n\n第〔9〕段\n", "一.md");
        rig.Clock.Pass(100);
        for (var turn = 0; turn < 3; turn++) await rig.Sync();
        var whole = string.Concat(rig.Disk.All().Values);
        Assert.Contains("第〔1〕段", whole);
        Assert.Contains("第〔9〕段", whole);
        Handy.Same(rig.Disk.All(), server.All);
    }

    [Fact]
    public async Task 删了没回音那个名字又被别人用了()
    {
        var server = new FakeDav();
        var rig = Rig(server);
        rig.Put("旧名.md", Handy.Lines(0, 3));
        rig.Put("别的.md", "2");
        await rig.Sync();
        // 改了名又改了字，对面只能一删一增；删的那一下没有回音。
        rig.Folder.Trash("旧名.md");
        server.Plan = ask => ask.Method == "DELETE" ? new Fault.ReplyLost() : null;
        await rig.TrySync();
        server.Plan = null;
        Assert.Equal(["别的.md"], server.All.Keys);
        server.Put("后来的人写的", "旧名.md");
        rig.Put("新名.md", Handy.Lines(0, 3));
        await rig.Sync();
        Handy.Same(new Dictionary<string, string> { ["别的.md"] = "2", ["旧名.md"] = "后来的人写的", ["新名.md"] = Handy.Lines(0, 3) }, rig.Disk.All());
        Handy.Same(rig.Disk.All(), server.All);
    }

    [Fact]
    public async Task 删了没回音又还原回来的不再删一遍()
    {
        var server = new FakeDav();
        var rig = Rig(server);
        rig.Put("一.md", "1");
        rig.Put("二.md", "2");
        await rig.Sync();
        rig.Folder.Trash("一.md");
        server.Plan = ask => ask.Method == "DELETE" ? new Fault.ReplyLost() : null;
        await rig.TrySync();
        server.Plan = null;
        rig.Folder.Restore("一.md");
        await rig.Sync();
        Handy.Same(new Dictionary<string, string> { ["一.md"] = "1", ["二.md"] = "2" }, rig.Disk.All());
        Handy.Same(rig.Disk.All(), server.All);
    }

    /// <summary>名字、标记、时间各有各的缺法。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task 挡不住同时写的服务器上两台设备不会来回改个没完(int kind)
    {
        IFakeServer server = kind == 2 ? new FakeDav(Careless) : new FakeS3(new() { GuardsPut = false, GuardsDelete = false, TellsTag = kind == 0 });
        Rig[] both = [Rig(server), Rig(server)];
        both[0].Put("一.md", "头\n\n尾\n");
        foreach (var rig in both) await rig.Sync();
        both[0].Put("一.md", "头\n\n第〔1〕段\n\n尾\n");
        both[1].Put("一.md", "头\n\n第〔2〕段\n\n尾\n");
        // 两台几乎同时写，读回来核对的那一下又断了。
        server.Plan = ask => ask.Method is "GET" or "HEAD" && !server.IsList(ask) ? new Fault.Lost() : null;
        foreach (var rig in both) await rig.TrySync();
        server.Plan = null;
        for (var (round, didWork) = (0, true); didWork; round++)
        {
            Assert.True(round < 12, "停不下来");
            didWork = false;
            foreach (var rig in both)
            {
                foreach (var one in both) one.Clock.Pass(61);
                didWork |= (await rig.Sync()).DidWork;
            }
        }
        foreach (var rig in both) Handy.Same(server.All, rig.Disk.All());
        Assert.Contains("第〔1〕段", server.All["一.md"]);
        Assert.Contains("第〔2〕段", server.All["一.md"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task 被盖掉以后别人又接着写也补得回来(bool canMove)
    {
        var server = new FakeDav(Careless with { CanMove = canMove });
        var rig = Rig(server);
        rig.Put("一.md", "标题\n");
        await rig.Sync();
        rig.Put("一.md", "标题\n\n第〔1〕段\n");
        await rig.Sync();
        // 同时写的人没看见我这一段。隔了很久又添了一段，我才再看。
        rig.Clock.Pass(3_600);
        server.Put("标题\n\n第〔9〕段\n\n后来的\n", "一.md");
        await rig.Sync();
        Assert.Contains("第〔1〕段\n", rig.Disk.Text("一.md"));
        Assert.Contains("第〔9〕段\n\n后来的", rig.Disk.Text("一.md"));
        Handy.Same(rig.Disk.All(), server.All);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task 刚写好就被没看见的人删了要传回去(bool guardsWrites)
    {
        var server = new FakeDav(guardsWrites ? new() { GuardsDelete = false } : Careless);
        var rig = Rig(server);
        rig.Put(new Dictionary<string, string> { ["一.md"] = "标题\n", ["二.md"] = "2", ["三.md"] = "3" });
        await rig.Sync();
        rig.Clock.Pass(30);
        await rig.Sync();
        rig.Put("一.md", "标题\n\n刚写的\n");
        await rig.Sync();
        server.Delete("一.md");
        await rig.Sync();
        Assert.Equal("标题\n\n刚写的\n", server.All["一.md"]);
        Handy.Same(rig.Disk.All(), server.All);
        // 过一会儿看过了还在，再删就是真的删了。
        rig.Clock.Pass(30);
        await rig.Sync();
        server.Delete("一.md");
        await rig.Sync();
        Assert.Equal(2, rig.Disk.All().Count);
    }

    [Fact]
    public async Task 看得太早不算核实过()
    {
        var server = new FakeDav(Careless);
        var rig = Rig(server);
        rig.Put("一.md", "标题\n");
        await rig.Sync();
        rig.Clock.Pass(30);
        await rig.Sync();
        rig.Put("一.md", "标题\n\n第〔1〕段\n");
        // 刚写完就看，还在；可是同时写的那个人慢，这时候才盖上来。
        for (var turn = 0; turn < 2; turn++) await rig.Sync();
        server.Put("标题\n\n第〔9〕段\n", "一.md");
        await rig.Sync();
        Assert.Contains("第〔1〕段", server.All["一.md"]);
        Assert.Contains("第〔9〕段", server.All["一.md"]);
        Handy.Same(rig.Disk.All(), server.All);
    }

    [Fact]
    public async Task 核实过的别处删了就是删了()
    {
        var server = new FakeDav(Careless);
        var rig = Rig(server);
        rig.Put("一.md", "标题\n");
        await rig.Sync();
        rig.Put("一.md", "标题\n\n第〔1〕段\n");
        await rig.Sync();
        rig.Clock.Pass(30);
        await rig.Sync();
        server.Put("标题\n\n改成别的\n", "一.md");
        await rig.Sync();
        Assert.Equal("标题\n\n改成别的\n", rig.Disk.Text("一.md"));
        Handy.Same(rig.Disk.All(), server.All);
    }

    [Fact]
    public async Task 没核实就被接着往下写的不会多出一行()
    {
        var server = new FakeDav(Careless);
        var rig = Rig(server);
        rig.Put("一.md", "我今天去了\n");
        await rig.Sync();
        server.Put("我今天去了公园\n", "一.md");
        await rig.Sync();
        Assert.Equal("我今天去了公园\n", rig.Disk.Text("一.md"));
        Handy.Same(rig.Disk.All(), server.All);
        Assert.Equal([KeyValuePair.Create("第〔1〕段", 1)], Traces.Missing("", "第〔1〕段", "第〔9〕段"));
        // 原来就有的不算。
        Assert.NotEmpty(Traces.Missing("我今天去了公园", "我今天去了公园\n我今天去了", "我今天去了公园"));
    }

    [Fact(Timeout = 60_000)]
    public async Task 几千行都不一样也算得动()
    {
        await Task.Yield();
        var (mine, theirs) = (Many("我写的"), Many("对面的"));
        Assert.Equal(3_000, Traces.Missing("", mine, theirs).Count);
        Assert.Equal(6_000, Traces.Weave(new Traces.Start.Overrun(null), null, mine, theirs)?.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);

        static string Many(string who) => string.Join('\n', Enumerable.Range(0, 3_000).Select(at => $"{who}第 {at} 行"));
    }

    [Fact]
    public void 补回去的时候只添不减()
    {
        // 我把甲改成了乙，对面还是甲：说不准是没看见还是又改了回去，两个都留。
        Assert.Equal("头\n第〔1〕段\n第〔2〕段\n尾", Fill("头\n第〔1〕段\n尾", "头\n第〔2〕段\n尾", "头\n第〔1〕段\n尾"));
        // 接着写的，原来那半句不用再留一遍。
        Assert.Equal("头\n今天下雨\n尾\n又", Fill("头\n今天\n尾", "头\n今天下雨\n尾", "头\n今天\n尾\n又"));
        // 对面已经有的不再添一遍，我删掉的也不再删。
        Assert.Equal("头\n删掉的\n尾\n别的\n我的一\n我的二", Fill("头\n删掉的\n尾", "头\n尾\n我的一\n我的二", "头\n删掉的\n尾\n别的\n我的一"));

        static string? Fill(string before, string mine, string theirs) => Traces.Weave(new Traces.Start.Overrun("旧"), before, mine, theirs);
    }

    /// <summary>写过去的一句没核实成，接着自己又删了它、也没等到回音，别处又添了一句：对面少了我那一句是我删的，不是被谁盖掉的，不能又回来。</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task 写完没核实成又删掉的一句不会回来(bool isHeard)
    {
        var server = new FakeDav();
        var one = Rig(server);
        one.Put("茶.md", Handy.Lines(1, 5));
        await one.Sync();
        one.Clock.Pass(60);
        await one.Sync();

        // 换上去了，读回来核对的那一下断了。
        one.Put("茶.md", Handy.Lines(1, 5) + "书房添的一句\n");
        server.Plan = ask => ask.Method == "GET" ? new Fault.Lost() : null;
        await one.Sync();
        Assert.Contains("书房添的一句", server.All["茶.md"]);
        one.Clock.Pass(1);
        one.Put("茶.md", Handy.Lines(1, 5));
        var once = Once();
        server.Plan = ask => ask.Method == "MOVE" && !isHeard && once() ? new Fault.ReplyLost() : null;
        await one.TrySync();
        server.Plan = null;
        Assert.Equal(Handy.Lines(1, 5), server.All["茶.md"]);
        server.Put("手机添的一句\n\n" + Handy.Lines(1, 5), "茶.md");
        for (var turn = 0; turn < 3; turn++)
        {
            one.Clock.Pass(1);
            await one.Sync();
        }
        Assert.Equal(("手机添的一句\n\n" + Handy.Lines(1, 5), "手机添的一句\n\n" + Handy.Lines(1, 5)), (one.Disk.Text("茶.md"), server.All["茶.md"]));
    }

    /// <summary>我写好的一版没核实成，别处接着添了一句，收进来以后又被别处删掉，对面正好回到我写的那个样子：是删了，不能当成还没人动过、又给添回去。</summary>
    [Fact]
    public async Task 别处添了又删正好回到我写的样子()
    {
        var server = new FakeDav();
        var one = Rig(server);
        one.Put("茶.md", Handy.Lines(1, 5));
        await one.Sync();
        one.Clock.Pass(60);
        await one.Sync();
        var mine = Handy.Lines(1, 5) + "书房写的\n";
        one.Put("茶.md", mine);
        server.Plan = ask => ask.Method == "GET" ? new Fault.Lost() : null;
        await one.Sync();
        server.Plan = null;
        server.Put("手机添的\n\n" + mine, "茶.md");
        one.Clock.Pass(1);
        await one.Sync();
        Assert.StartsWith("手机添的", one.Disk.Text("茶.md"));
        server.Put(mine, "茶.md");
        one.Put("茶.md", one.Disk.Text("茶.md") + "书房又写的\n");
        for (var turn = 0; turn < 3; turn++)
        {
            one.Clock.Pass(1);
            await one.Sync();
        }
        Assert.Equal((mine + "书房又写的\n", mine + "书房又写的\n"), (one.Disk.Text("茶.md"), server.All["茶.md"]));
    }

    /// <summary>没等到回音的一版其实写成了，别处又删掉了最后一句：剩下的正好是我那一版的前半截。整个写好才换上去的服务器上不会有半个，这是删了。</summary>
    [Fact]
    public async Task 别处删掉最后一句不当成只写了一半()
    {
        var server = new FakeDav();
        var one = Rig(server);
        one.Put("茶.md", "一\n二\n三\n");
        await one.Sync();
        one.Clock.Pass(60);
        await one.Sync();
        one.Put("茶.md", "书房写的\n一\n二\n三\n");
        server.Plan = ask => ask.Method == "MOVE" ? new Fault.ReplyLost() : null;
        await one.TrySync();
        server.Plan = null;
        server.Put("书房写的\n一\n二\n", "茶.md");
        one.Put("茶.md", "书房又写的\n书房写的\n一\n二\n三\n");
        for (var turn = 0; turn < 3; turn++)
        {
            one.Clock.Pass(1);
            await one.Sync();
        }
        Assert.Equal(("书房又写的\n书房写的\n一\n二\n", "书房又写的\n书房写的\n一\n二\n"), (one.Disk.Text("茶.md"), server.All["茶.md"]));
    }

    /// <summary>
    /// 我添的一句没核实成，别处接着添了一句，我收进来，又删掉自己那一句，没等到回音；别处也删掉了它那一句。
    /// 少了我那一句是我自己删的，不能当成被盖掉、从最早那一版重新合：那样别处删掉的会算成是我添的，又回来。
    /// </summary>
    [Fact]
    public async Task 我删了我的别处删了别处的都不回来()
    {
        var (server, start) = (new FakeDav(), Handy.Lines(1, 5));
        var one = Rig(server);
        one.Put("茶.md", start);
        await one.Sync();
        one.Clock.Pass(60);
        await one.Sync();
        one.Put("茶.md", start + "\n书房添的\n");
        server.Plan = ask => ask.Method == "GET" ? new Fault.Lost() : null;
        await one.Sync();
        server.Plan = null;
        server.Put("手机添的\n\n" + start + "\n书房添的\n", "茶.md");
        one.Clock.Pass(1);
        await one.Sync();
        one.Put("茶.md", "手机添的\n\n" + start);
        var once = Once();
        server.Plan = ask => ask.Method == "MOVE" && once() ? new Fault.ReplyLost() : null;
        await one.TrySync();
        server.Plan = null;
        Assert.Equal("手机添的\n\n" + start, server.All["茶.md"]);
        server.Put(start + "\n手机又添的\n", "茶.md");
        for (var turn = 0; turn < 3; turn++)
        {
            one.Clock.Pass(1);
            await one.Sync();
        }
        Assert.Equal((start + "\n手机又添的\n", start + "\n手机又添的\n"), (one.Disk.Text("茶.md"), server.All["茶.md"]));
    }
}
