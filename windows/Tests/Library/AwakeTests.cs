using System.Diagnostics;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>离开之前传完，醒过来马上收。</summary>
public class AwakeTests : LibraryBench
{
    private static readonly Pace Quiet = Still with { Settle = TimeSpan.FromHours(1) };

    /// <summary>写的时候可以拦住。</summary>
    private sealed class Door(FakeDav server) : ITransport
    {
        private volatile TaskCompletionSource open = Opened();

        /// <summary>有人在门口等着。</summary>
        public TaskCompletionSource Knocked { get; private set; } = new();

        private static TaskCompletionSource Opened()
        {
            var it = new TaskCompletionSource();
            it.SetResult();
            return it;
        }

        public void Shut() => (open, Knocked) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

        public void Open() => open.TrySetResult();

        public async Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel)
        {
            if (ask.Method == "PUT")
            {
                if (!open.Task.IsCompleted) Knocked.TrySetResult();
                await open.Task.WaitAsync(cancel);
            }
            return await server.Send(ask, cancel);
        }
    }

    private sealed record Kit(FakeDav Server, Door Door, FileLibrary Library, PlaceId Place)
    {
        /// <summary>来列过几次目录。</summary>
        public int Knocks => Server.Requests.Count(ask => ask.Method == "PROPFIND" && ask.Header("Depth") == "1");
    }

    private async Task<Kit> Start(Pace? pace = null)
    {
        var server = new FakeDav();
        var door = new Door(server);
        var library = Library(Scratch(), transport: door, pace: pace ?? Quiet);
        var place = (await library.AddRemote("家里", new Origin.WebDav(FakeDav.Address, "小陈"), "密码")).Id;
        library.Start();
        // 刚打开时自己会同步一趟，等它做完再数。
        await Handy.Until(async () => await library.Status(place) is { LastSynced: not null, IsSyncing: false });
        await library.Refresh(place);
        server.ForgetRequests();
        return new Kit(server, door, library, place);
    }

    [Fact]
    public async Task 离开之前把没传的传完()
    {
        var kit = await Start();
        await kit.Library.Flush();
        // 没有要传的就不去敲门。
        Assert.Equal(0, kit.Knocks);
        await kit.Library.Create(kit.Place, "", "一", "春茶");
        await kit.Library.Flush();
        Assert.Equal("春茶", kit.Server.All["一.md"]);
        var before = kit.Knocks;
        await kit.Library.Flush();
        Assert.Equal(before, kit.Knocks);
        // 附件、改名、删掉的也是没传的。
        await kit.Library.Attach([1], "图.png", "", kit.Place);
        await kit.Library.Flush();
        await kit.Library.Trash((await kit.Library.Docs()).Single().Id);
        await kit.Library.Flush();
        Assert.Equal(["图.png"], kit.Server.All.Keys);
    }

    [Fact]
    public async Task 没传成的下次接着传()
    {
        var kit = await Start();
        await kit.Library.Create(kit.Place, "", "一", "春茶");
        kit.Server.Plan = _ => new Fault.Lost();
        // 没传成不抛，原因在状态里。
        await kit.Library.Flush();
        Assert.Equal(TroubleCode.Offline, (await kit.Library.Status(kit.Place)).Kind);
        kit.Server.Plan = ask => ask.Method == "PUT" ? new Fault.Status(507) : null;
        await kit.Library.Flush();
        Assert.Empty(kit.Server.All);
        kit.Server.Plan = null;
        await kit.Library.Flush();
        Assert.Equal("春茶", kit.Server.All["一.md"]);
    }

    [Fact]
    public async Task 等不及了走开也不会丢()
    {
        var kit = await Start();
        kit.Door.Shut();
        await kit.Library.Create(kit.Place, "", "一", "春茶");
        var watch = Stopwatch.StartNew();
        await kit.Library.Flush(TimeSpan.FromMilliseconds(150));
        Assert.InRange(watch.ElapsedMilliseconds, 100, 3_000);
        Assert.Empty(kit.Server.All);
        kit.Door.Open();
        await Handy.Until(() => Task.FromResult(kit.Server.All.GetValueOrDefault("一.md") == "春茶"), "走开了也接着传");
        await kit.Library.Refresh(kit.Place);
        Handy.Same(new Dictionary<string, string> { ["一.md"] = "春茶" }, kit.Server.All);
        Assert.Single(await kit.Library.Docs());
    }

    [Fact]
    public async Task 正传到一半的也要等它传完()
    {
        var kit = await Start(Quiet with { Settle = TimeSpan.FromMilliseconds(10) });
        kit.Door.Shut();
        await kit.Library.Create(kit.Place, "", "一", "春茶");
        await kit.Door.Knocked.Task;
        var flushing = kit.Library.Flush();
        await Task.Delay(100);
        // 还没传完，不能说传完了。
        Assert.False(flushing.IsCompleted);
        kit.Door.Open();
        await flushing;
        Assert.Equal("春茶", kit.Server.All["一.md"]);
    }

    [Fact]
    public async Task 叫醒了马上看一遍收一趟()
    {
        var kit = await Start();
        kit.Server.Put("黄酒", "酒.md");
        kit.Library.Wake();
        await Handy.Until(async () => (await kit.Library.Docs()).Any(card => card.Path == "酒.md"), "收进来");
        // 十秒内只算一次。
        await Task.Delay(100);
        var before = kit.Knocks;
        for (var turn = 0; turn < 3; turn++) kit.Library.Wake();
        await Task.Delay(200);
        Assert.Equal(before, kit.Knocks);
    }

    [Fact]
    public async Task 叫醒以后不再越等越久()
    {
        var kit = await Start(Quiet with { Sync = TimeSpan.FromMilliseconds(100), Doze = TimeSpan.Zero });
        kit.Server.Plan = _ => new Fault.Lost();
        await Task.Delay(1_500);
        Assert.InRange(kit.Knocks, 2, 6);
        kit.Server.Plan = null;
        kit.Library.Wake();
        await Handy.Until(async () => (await kit.Library.Status(kit.Place)).Kind is null, "马上再试");
        kit.Server.ForgetRequests();
        var watch = Stopwatch.StartNew();
        await Handy.Until(() => Task.FromResult(kit.Knocks >= 3), "接着照平常的来");
        Assert.True(watch.ElapsedMilliseconds < 2_000);
    }

    [Fact]
    public async Task 密码不对就等人来填不一直敲门()
    {
        var kit = await Start(Quiet with { Sync = TimeSpan.FromMilliseconds(50), Settle = TimeSpan.FromMilliseconds(10), Doze = TimeSpan.Zero });
        kit.Server.Password = "换了";
        await Handy.Until(async () => (await kit.Library.Status(kit.Place)).Kind == TroubleCode.BadCredentials);
        kit.Server.ForgetRequests();
        var id = (await kit.Library.Create(kit.Place, "", "一", "春茶")).Id;
        foreach (var text in (string[])["二", "三"]) await Markio.Tests.Library.Desk.Edit(kit.Library, id, text);
        await kit.Library.Flush();
        await Task.Delay(400);
        Assert.Empty(kit.Server.Requests);
        // 对面改了回来，回到应用时试得出来。
        kit.Server.Password = "密码";
        kit.Library.Wake();
        await Handy.Until(() => Task.FromResult(kit.Server.All.GetValueOrDefault("一.md") == "三"), "接着传");
    }

    /// <summary>正换密码的时候又被叫醒，不能留下两份循环，从此敲门敲得比说好的勤一倍。</summary>
    [Fact]
    public async Task 正换着的时候叫醒也只有一份在看()
    {
        var pause = TimeSpan.FromMilliseconds(200);
        var kit = await Start(Quiet with { Sync = pause, Doze = TimeSpan.Zero });
        for (var turn = 0; turn < 3; turn++)
        {
            var changing = kit.Library.Reconnect(kit.Place, new Origin.WebDav(FakeDav.Address, "小陈"), "密码");
            while (!changing.IsCompleted)
            {
                kit.Library.Wake();
                await Task.Delay(1);
            }
            await changing;
        }
        await Task.Delay(pause);
        kit.Server.ForgetRequests();
        var watch = Stopwatch.StartNew();
        await Task.Delay(pause * 8);
        Assert.InRange(kit.Knocks, 1, (int)(watch.Elapsed / pause) + 1);
    }

    [Fact]
    public async Task 没开始看的叫了也不动()
    {
        var server = new FakeDav();
        var library = Library(Scratch(), transport: server);
        library.Wake();
        await library.Flush();
        await Task.Delay(50);
        Assert.Empty(server.Requests);
    }
}
