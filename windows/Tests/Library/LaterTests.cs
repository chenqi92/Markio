using Xunit;

namespace Markio.Tests.Library;

/// <summary>先不取的附件：账本里分得清“没取”和“删了”，哪一边挪、删、改都不会当成是本地删掉的。</summary>
public class LaterTests : HabitBench
{
    private const string Big = "图/大.mp4", Small = "图/小.png";
    private static readonly string Film = new('影', (int)(Habits.Big / 3) + 1);

    /// <summary>对面有两个附件：一个大的一个小的，和提到它们的一篇。</summary>
    private async Task<(IFakeServer Server, Rig One, Rig Two)> Films(int kind, Habits? habits = null, bool isMetered = false)
    {
        var server = Server(kind);
        var (one, two) = (Own(new Rig(server)), Own(new Rig(server) { Name = "手机" }));
        two.Put("茶.md", "![](图/大.mp4)\n![](图/小.png)\n");
        two.Put(Big, Film);
        two.Put(Small, "小");
        await Settle(two);
        (one.Habits, one.IsMetered) = (habits ?? new Habits(), isMetered);
        await Settle(one);
        return (server, one, two);
    }

    private static readonly Habits Asked = new() { Attachments = Attaching.Asked };

    /// <summary>三种取法，按不按流量算钱。Git 的目录里没有大小，按流量算钱时都先不取。</summary>
    [Theory, Kinds]
    public async Task 什么时候取哪些(int kind)
    {
        var (server, one, _) = await Films(kind, isMetered: true);
        Assert.Equal(kind == 2 ? [Big, Small] : [Big], one.Laters());
        Assert.Equal((null, kind == 2 ? null : "小"), (one.Disk.Text(Big), one.Disk.Text(Small)));
        Assert.NotNull(one.Disk.Text("茶.md"));
        Assert.Equal(kind == 2 ? 2 : 1, (await one.Sync()).Later);
        // 换到不算钱的网，下一趟就取。
        one.IsMetered = false;
        await Settle(one);
        Assert.Empty(one.Laters());
        Handy.Same(server.All, one.Disk.All());
        // 都取的，不管是什么网。
        var (_, all, _) = await Films(kind, new Habits { Attachments = Attaching.All }, isMetered: true);
        Assert.Empty(all.Laters());
        Assert.Equal(Film, all.Disk.Text(Big));
        var (_, asked, _) = await Films(kind, Asked);
        Assert.Equal([Big, Small], asked.Laters());
        Assert.Equal(["茶.md"], asked.Disk.All().Keys);
        // 点开才取：换到不算钱的网也不自己取，已经取了的照常跟着变。
        await asked.Bring(Small);
        Assert.Equal(("小", null), (asked.Disk.Text(Small), asked.Disk.Text(Big)));
        await Settle(asked);
        Assert.Equal([Big], asked.Laters());
    }

    /// <summary>没取的不算本地删了：同步多少趟、重开多少次、记录丢了从头来，对面的都还在。</summary>
    [Theory, Kinds]
    public async Task 没取的不会当成本地删了(int kind)
    {
        var (server, one, _) = await Films(kind, Asked);
        var there = server.All.ToDictionary(Paths.It);
        for (var turn = 0; turn < 4; turn++) Assert.False((await Settle(one)).DidWork);
        Handy.Same(there, server.All);
        Database.Delete(one.Books.File("同步.sqlite"));
        await Settle(one);
        Handy.Same(there, server.All);
        Assert.Equal([Big, Small], one.Laters());
        // 真的取下来又删掉的，才是删了。
        await one.Bring(Small);
        await Settle(one);
        Delete(one, Small);
        await Settle(one);
        Assert.Equal(["图/大.mp4", "茶.md"], server.All.Keys.Order(StringComparer.Ordinal));
        Assert.Equal([Big], one.Laters());
    }

    /// <summary>对面给没取的改了名、挪了地方、换了内容、删掉：这里跟着变，一个字节都不用取。</summary>
    [Theory, Kinds]
    public async Task 对面挪了改了删了没取的(int kind)
    {
        var (server, one, two) = await Films(kind, Asked);
        Move(two, Big, "片/大.mp4");
        two.Put(Small, "小的换过了");
        await Settle(two);
        await Settle(one);
        Assert.Equal(["片/大.mp4", Small], one.Laters().Order(StringComparer.Ordinal).Reverse());
        Assert.Equal(["茶.md"], one.Disk.All().Keys);
        await one.Bring(Small);
        Assert.Equal("小的换过了", one.Disk.Text(Small));
        Delete(two, "片/大.mp4");
        await Settle(two);
        Assert.Empty((await Settle(one)).Held);
        Assert.Empty(one.Laters());
        Handy.Same(server.All, one.Disk.All());
        Assert.Empty(one.Folder.Trashed());
    }

    /// <summary>取的那一刻对面刚换了一版、刚删掉：换了的取新的，删了的说没有了。</summary>
    [Theory, Kinds]
    public async Task 取的时候对面刚变过(int kind)
    {
        var (server, one, two) = await Films(kind, Asked);
        two.Put(Small, "刚换过");
        Delete(two, Big);
        await Settle(two);
        // Git 照上次看到的那个提交取，取到的是那时候的一份，下一趟再跟上。
        if (kind == 2) await Settle(one);
        await one.Bring(Small);
        Assert.Equal("刚换过", one.Disk.Text(Small));
        Assert.Equal(TroubleCode.NotFound, (await Assert.ThrowsAsync<Trouble>(() => one.Bring(Big))).Code);
        Assert.Empty(one.Laters());
        await Settle(one);
        Handy.Same(server.All, one.Disk.All());
        // 早就在了的，再要一次也没事。
        await one.Bring(Small);
    }

    /// <summary>断在一半、不要了：没有留下半个，还是没取，再来一次就好。</summary>
    [Theory, Kinds]
    public async Task 取到一半断了还是没取(int kind)
    {
        var (server, one, _) = await Films(kind, Asked);
        server.Plan = ask => server.IsList(ask) ? null : new Fault.Lost();
        await Assert.ThrowsAsync<Trouble>(() => one.Bring(Big));
        server.Plan = null;
        using var stop = new CancellationTokenSource();
        var line = new Meddler(server, (_, reply) =>
        {
            stop.Cancel();
            return reply;
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await one.Bring(Big, line, stop.Token);
            stop.Token.ThrowIfCancellationRequested();
        });
        if (one.Disk.Text(Big) is null) Assert.Equal([Big, Small], one.Laters());
        await one.Bring(Big);
        Assert.Equal(Film, one.Disk.Text(Big));
        await Settle(one);
        Handy.Same(new Dictionary<string, string> { [Small] = "小" }, server.All.Where(one => one.Key == Small).ToDictionary());
    }

    /// <summary>应用里给没取的改了名：对面跟着改，还是没取。会改名的一个字节都不用取；S3 只好先取下来。</summary>
    [Theory, Kinds]
    public async Task 应用里挪了没取的(int kind)
    {
        var (server, one, two) = await Films(kind, Asked);
        using (var ledger = one.Ledger()) ledger.MoveLaters([(Big, "片/长.mp4")]);
        Assert.Equal(["图/小.png", "片/长.mp4"], one.Laters().Order(StringComparer.Ordinal));
        await Settle(one);
        Assert.Equal(["图/小.png", "片/长.mp4", "茶.md"], server.All.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(Film, server.All["片/长.mp4"]);
        Assert.Equal(kind == 1 ? [Small] : ["图/小.png", "片/长.mp4"], one.Laters().Order(StringComparer.Ordinal));
        await Settle(two);
        Handy.Same(server.All, two.Disk.All());
        // 还没告诉对面就点开了：取下来放在新的地方，对面照样跟着改名。
        using (var ledger = one.Ledger()) ledger.MoveLaters([(Small, "片/短.png")]);
        await one.Bring("片/短.png");
        Assert.Equal("小", one.Disk.Text("片/短.png"));
        await Settle(one);
        Assert.Equal(["片/短.png", "片/长.mp4", "茶.md"], server.All.Keys.Order(StringComparer.Ordinal));
    }

    /// <summary>挪过去的地方对面已经有一个了：放回原处，两个都在。</summary>
    [Theory, Kinds]
    public async Task 挪到有人占着的地方就放回去(int kind)
    {
        var (server, one, two) = await Films(kind, Asked);
        two.Put("片/短.png", "手机放的");
        await Settle(two);
        using (var ledger = one.Ledger()) ledger.MoveLaters([(Small, "片/短.png")]);
        await Settle(one, isFine: false);
        Assert.Equal(("小", "手机放的"), (server.All[Small], server.All["片/短.png"]));
        Assert.Equal([Big, Small, "片/短.png"], one.Laters().Order(Paths.Sorting));
    }

    /// <summary>在资源管理器里给整夹改了名：取过的挪过去了，没取的看不见，也要跟着走，不然正文里的图就断了。</summary>
    [Theory, Kinds]
    public async Task 整夹在别处改了名没取的也跟着走(int kind)
    {
        var (server, one, two) = await Films(kind, Asked);
        await one.Bring(Small);
        await Settle(one);
        Move(one, "图", "插图");
        await Settle(one);
        await Settle(one);
        Assert.Equal(["插图/大.mp4", "插图/小.png", "茶.md"], server.All.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(kind == 1 ? [] : ["插图/大.mp4"], one.Laters());
        await Settle(two);
        Handy.Same(server.All, two.Disk.All());
        Assert.Equal(Film, server.All["插图/大.mp4"]);
    }

    /// <summary>那个位置自己放了一个：不是没取，两份都留着。</summary>
    [Theory, Kinds]
    public async Task 没取的位置上自己又放了一个(int kind)
    {
        var (server, one, _) = await Films(kind, Asked);
        one.Put(Small, "书房画的");
        await Settle(one);
        Assert.Equal([Big], one.Laters());
        Assert.Equal(("小", 1), (server.All[Small], server.All.Count(one => one.Value == "书房画的")));
        Handy.Same(server.All.Where(one => one.Key != Big).ToDictionary(Paths.It), one.Disk.All());
    }

    /// <summary>不管了又管回来，还是没取；中间对面删掉的就没有了。</summary>
    [Theory, Kinds]
    public async Task 不管了又管回来还是没取(int kind)
    {
        var (server, one, two) = await Films(kind, Asked);
        one.Habits = Asked with { Folders = Without("图").Folders };
        await Settle(one);
        Assert.Empty(one.Laters());
        Delete(two, Small);
        await Settle(two);
        one.Habits = Asked;
        await Settle(one);
        Assert.Equal([Big], one.Laters());
        Assert.Equal(2, server.All.Count);
        // 从点开再取换成都取：剩下的取下来。反过来，取下来的不动。
        one.Habits = new Habits { Attachments = Attaching.All };
        await Settle(one);
        Handy.Same(server.All, one.Disk.All());
        one.Habits = Asked;
        await Settle(one);
        Handy.Same(server.All, one.Disk.All());
        Assert.Empty(one.Laters());
    }

    /// <summary>取过的一个大附件，对面又换了一版，这会儿按流量算钱：先不取，手上的旧一版不动；也不能拿旧的去盖。换了网再跟上。</summary>
    [Theory, Kinds]
    public async Task 取过的换了一版按流量算钱时先等着(int kind)
    {
        var (server, one, two) = await Films(kind);
        two.Put(Big, Film + "新");
        await Settle(two);
        one.IsMetered = true;
        await Settle(one);
        Assert.Equal((Film, Film + "新"), (one.Disk.Text(Big), server.All[Big]));
        // 这时候本地删掉的、改过的，也要等看过对面的再说。
        Delete(one, Big);
        await Settle(one);
        Assert.Equal(Film + "新", server.All[Big]);
        one.IsMetered = false;
        await Settle(one);
        Assert.Equal(Film + "新", one.Disk.Text(Big));
    }

    /// <summary>取过的大附件在对面改了名，认出来要取一遍才行的（WebDAV、S3），按流量算钱时先不认：手上的不进回收站。</summary>
    [Theory, Kinds]
    public async Task 取过的在对面改了名按流量算钱时(int kind)
    {
        var (server, one, two) = await Films(kind);
        Move(two, Big, "片/大.mp4");
        await Settle(two);
        one.IsMetered = true;
        await Settle(one);
        Assert.Empty(one.Folder.Trashed());
        Assert.True(one.Disk.Text(Big) == Film || one.Disk.Text("片/大.mp4") == Film);
        one.IsMetered = false;
        await Settle(one);
        Assert.Equal(Film, one.Disk.Text("片/大.mp4"));
        Assert.Empty(one.Folder.Trashed());
        Handy.Same(server.All, one.Disk.All());
    }

    /// <summary>手边就有一样的，不用取：别处抄了一份的附件，点开再取的时候也直接有。</summary>
    [GitTheory, InlineData(2), InlineData(4)]
    public async Task 手边有一样的不用等(int kind)
    {
        var (_, one, two) = await Films(kind, Asked);
        await one.Bring(Small);
        await Settle(one);
        two.Put("图/又一张.png", "小");
        await Settle(two);
        await Settle(one);
        Assert.Equal("小", one.Disk.Text("图/又一张.png"));
    }
}
