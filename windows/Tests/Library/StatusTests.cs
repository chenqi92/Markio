using Xunit;

namespace Markio.Tests.Library;

/// <summary>来源这会儿怎么样：做到哪里、为什么没成、要不要人来管。</summary>
public class StatusTests : LibraryBench
{
    private static readonly Origin Home = new Origin.WebDav(FakeDav.Address, "小陈");

    /// <summary>取第一篇时停一停，等人放行。</summary>
    private sealed class Gate(ITransport server) : ITransport
    {
        private readonly Func<bool> isFirst = Once();

        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Open { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel)
        {
            if (ask.Method == "GET" && ask.Url.AbsolutePath.EndsWith(".md") && isFirst())
            {
                Reached.TrySetResult();
                await Open.Task.WaitAsync(cancel);
            }
            return await server.Send(ask, cancel);
        }
    }

    [Theory]
    [InlineData(30, true)]
    [InlineData(9, false)]
    public async Task 要做的多就说做到第几件(int count, bool isTold)
    {
        var server = new FakeDav();
        for (var at = 1; at <= count; at++) server.Put($"第 {at} 篇", $"{at}.md");
        // 四个一起取，停住第一个时后面几个还在走。
        var gate = new Gate(server);
        var library = Library(Scratch(), transport: gate);
        var place = (await library.AddRemote("家里", Home, "密码")).Id;
        var syncing = library.Refresh(place);
        await gate.Reached.Task;
        await Handy.Until(() => Task.FromResult(server.Requests.Count(ask => ask.Method == "GET" && ask.Url.AbsolutePath.EndsWith(".md")) == count - 1), "别的都取完");
        if (isTold) await Handy.Until(async () => (await library.Status(place)).Progress == new Progress(count - 1, count), "说做到第几件");
        else Assert.Null((await library.Status(place)).Progress);
        gate.Open.SetResult();
        await syncing;
        // 做完了就不说了。
        Assert.Null((await library.Status(place)).Progress);
        Assert.Equal(count, (await library.Docs()).Count);
    }

    [Fact]
    public async Task 说得出是哪一种没成()
    {
        var server = new FakeDav();
        var library = Library(Scratch(), transport: server);
        server.Put("春茶", "茶.md");
        var place = (await library.AddRemote("家里", Home, "密码")).Id;
        await library.Refresh(place);
        Assert.Null((await library.Status(place)).Kind);
        foreach (var (fault, kind) in ((Fault, TroubleCode)[])
            [
                (new Fault.Lost(), TroubleCode.Offline), (new Fault.Silent(), TroubleCode.Slow), (new Fault.Status(503), TroubleCode.BadServer),
                (new Fault.Status(403), TroubleCode.NoPermission), (new Fault.Status(404), TroubleCode.NotFound), (new Fault.Status(401), TroubleCode.BadCredentials),
            ])
        {
            server.Plan = _ => fault;
            Assert.Equal(kind, (await Refuses(() => library.Refresh(place))).Code);
            Assert.Equal(kind, (await library.Status(place)).Kind);
        }
        // 只是一个文件不行，说得出原因，但不是来源的事。
        server.Put("黄酒", "酒.md");
        server.Plan = ask => ask.Method == "GET" ? new Fault.Status(403) : null;
        await library.Refresh(place);
        var status = await library.Status(place);
        Assert.Contains("酒.md", status.Trouble);
        Assert.Null(status.Kind);
        Assert.False(status.NeedsYou());
        server.Plan = null;
        await library.Refresh(place);
        Assert.Null((await library.Status(place)).Trouble);
    }

    [Fact]
    public void 什么时候才要人来管()
    {
        var now = new DateTimeOffset(2026, 12, 23, 8, 0, 0, TimeSpan.Zero);
        foreach (var kind in (TroubleCode[])[TroubleCode.BadCredentials, TroubleCode.NotFound, TroubleCode.NoPermission]) Assert.True(Needs(kind, now.AddMinutes(-1)));
        foreach (var kind in (TroubleCode[])[TroubleCode.Offline, TroubleCode.Slow, TroubleCode.BadServer])
        {
            Assert.False(Needs(kind, now.AddMinutes(-1)));
            Assert.False(Needs(kind, now.AddHours(-24)));
            Assert.True(Needs(kind, now.AddHours(-24).AddMilliseconds(-1)));
            // 从来没成过。
            Assert.True(Needs(kind, null));
        }
        foreach (var kind in (TroubleCode?[])[null, TroubleCode.Other, TroubleCode.TooLarge, TroubleCode.Unreadable]) Assert.False(Needs(kind, null));

        bool Needs(TroubleCode? kind, DateTimeOffset? last) => new PlaceStatus { LastSynced = last, Trouble = "没成", Kind = kind }.NeedsYou(now);
    }

    [Fact]
    public async Task 选的文件夹不见了要人来管()
    {
        var desk = await Desk(("茶.md", "春茶"));
        File.Move(desk.Folder.File("茶.md"), desk.Home.File("茶.md"));
        Directory.Delete(desk.Folder.Root);
        await Refuses(() => desk.Library.Refresh(desk.Place));
        Assert.True((await desk.Library.Status(desk.Place)).NeedsYou());
        // 书架上先留着。
        Assert.Equal(["茶.md"], await desk.All());
        desk.Folder.Put("春茶", "茶.md");
        await desk.Library.Refresh(desk.Place);
        Assert.Equal(new PlaceStatus(), await desk.Library.Status(desk.Place));
    }

    [Fact]
    public async Task 没有密码的不叫人断开重连()
    {
        var (server, secrets) = (new FakeDav(), new Secrets());
        var home = Scratch();
        var first = Library(home, secrets, server);
        var place = (await first.AddRemote("家里", Home, "密码")).Id;
        await first.DisposeAsync();
        secrets.All.Clear();
        var library = Library(home, secrets, server);
        var trouble = await Refuses(() => library.Refresh(place));
        Assert.Equal((TroubleCode.BadCredentials, false), (trouble.Code, trouble.Message.Contains("断开")));
        Assert.True((await library.Status(place)).NeedsYou());
        await library.Reconnect(place, Home, "密码");
        await library.Refresh(place);
        Assert.False((await library.Status(place)).NeedsYou());
    }

    [Fact]
    public async Task 还有几个没传()
    {
        var server = new FakeDav();
        for (var at = 1; at <= 3; at++) server.Put($"第 {at} 篇", $"{at}.md");
        var library = Library(Scratch(), transport: server);
        var place = (await library.AddRemote("家里", Home, "密码")).Id;
        await library.Refresh(place);
        Assert.Equal(0, await library.Unsent(place));
        server.Plan = _ => new Fault.Lost();
        var docs = await library.Docs();
        await Markio.Tests.Library.Desk.Edit(library, docs.Single(card => card.Path == "1.md").Id, "改过");
        await library.Create(place, "", "新的", "刚写的");
        await library.Attach([1], "图.png", "附件", place);
        // 删掉的不算没传的字。
        await library.Trash(docs.Single(card => card.Path == "2.md").Id);
        await Refuses(() => library.Refresh(place));
        Assert.Equal(3, await library.Unsent(place));
        await library.SetReadOnly(place, true);
        // 只看不改的本来就不传。
        Assert.Equal(0, await library.Unsent(place));
        await library.SetReadOnly(place, false);
        server.Plan = null;
        await library.Refresh(place);
        Assert.Equal(0, await library.Unsent(place));
        Assert.Equal(0, await library.Unsent((await library.AddOwn("随手记")).Id));
    }
}
