using System.Collections.Concurrent;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>从资料库这一层看一处来源自己的设置，和没取的附件：树上、正文里、搬走、扔掉、重新打开。</summary>
public class HabitPlaceTests : HabitBench
{
    private sealed record Kit(Desk Desk, ILooseServer Server, Secrets Secrets, Net Net)
    {
        public FileLibrary Library => Desk.Library;
        public PlaceId Place => Desk.Place;
        public Task Refresh() => Library.Refresh(Place);
        public Task<PlaceStatus> Status() => Library.Status(Place);
        public async Task<Dictionary<string, string>> Disk() => AllIn(await Library.Location(Place));
        public async Task<string> File(string path) => Path.Combine(await Library.Location(Place), path);
        public async Task<Habits> Habits() => (await Library.Places()).Single(one => one.Id == Place).Habits;
        public async Task<FileNode?> Node(string path) => (await Library.Tree(Place)).Node(path);
    }

    /// <summary>说是什么网就是什么网。</summary>
    private sealed class Net : INetwork
    {
        private bool isMetered;

        public bool IsMetered
        {
            get => isMetered;
            set
            {
                isMetered = value;
                Changed?.Invoke();
            }
        }

        public event Action? Changed;
    }

    /// <summary>按要求把一个请求拦在路上。</summary>
    private sealed class Gate(ITransport server) : ITransport
    {
        public Func<HttpAsk, bool> Stops { get; set; } = _ => false;
        public TaskCompletionSource Knocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Open { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentQueue<HttpAsk> Seen { get; } = [];

        public async Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel)
        {
            Seen.Enqueue(ask);
            if (Stops(ask))
            {
                Knocked.TrySetResult();
                await Open.Task.WaitAsync(cancel);
            }
            return await server.Send(ask, cancel);
        }
    }

    private static Origin At(int kind) => kind == 0 ? new Origin.WebDav(FakeDav.Address, "小陈") : new Origin.S3(FakeS3.Endpoint, "cn-north-1", FakeS3.Bucket, "笔记/a+b &", "AKIDEXAMPLE");

    private static string Password(int kind) => kind == 0 ? "密码" : "钥匙";

    private async Task<Kit> Connect(ILooseServer server, int kind = 0, Habits? habits = null, ITransport? over = null, Pace? pace = null, bool isMetered = false)
    {
        var (home, secrets, net) = (Scratch(), new Secrets(), new Net { IsMetered = isMetered });
        var library = Open(home, secrets, over ?? server, net, pace);
        var place = (await library.AddRemote("家里", At(kind), Password(kind), habits)).Id;
        await library.Refresh(place);
        return new Kit(new Desk(library, place, home, home), server, secrets, net);
    }

    private FileLibrary Open(Scratch home, Secrets secrets, ITransport over, INetwork net, Pace? pace = null)
    {
        var library = new FileLibrary(home.File("库"), home.File("文稿"), "书房", secrets, over, pace ?? Still, net);
        Own(new Shut(library));
        return library;
    }

    private sealed class Shut(FileLibrary library) : IDisposable
    {
        public void Dispose() => Task.Run(() => library.DisposeAsync().AsTask()).Wait();
    }

    private static ILooseServer Films(int kind = 0)
    {
        var server = Either(kind);
        server.Put("看 ![壶](图/壶.png) 和 ![](图/茶.png)\n", "茶/一.md");
        server.Put("壶", "茶/图/壶.png");
        server.Put("茶", "茶/图/茶.png");
        server.Put("![](../茶/图/壶.png)\n", "工作/会议.md");
        return server;
    }

    private static readonly Habits Asked = new() { Attachments = Attaching.Asked };

    // 设置

    /// <summary>一连上就照说好的来；存在这台设备上，重新打开还是它；断开再连上，说过不同步的不会一下子都传出去。</summary>
    [Fact]
    public async Task 设置记得住断开再连上也还是()
    {
        var server = Films();
        var habits = Without("工作") with { Ignored = "*.png\n" };
        var kit = await Connect(server, habits: habits);
        Assert.Equal(["茶/一.md"], (await kit.Disk()).Keys);
        await kit.Library.Create(kit.Place, "工作", "私事", "只在书房\n");
        await kit.Refresh();
        Assert.Equal(4, server.All.Count);
        await kit.Library.Stop();
        var again = Open(kit.Desk.Home, kit.Secrets, server, kit.Net);
        Assert.Equal(habits, (await again.Places()).Single().Habits);
        await again.Refresh(kit.Place);
        Assert.Equal(4, server.All.Count);
        await again.Remove(kit.Place);
        var place = await again.AddRemote("家里", At(0), "密码");
        Assert.Equal((kit.Place, habits), (place.Id, place.Habits));
        await again.Refresh(place.Id);
        Assert.Equal(4, server.All.Count);
        // 勾回来就传。
        await again.SetHabits(place.Id, new Habits());
        await again.Refresh(place.Id);
        Assert.Equal("只在书房\n", server.All["工作/私事.md"]);
        Assert.Equal(TroubleCode.Other, (await Refuses(async () => await again.SetHabits((await again.AddOwn("本机")).Id, habits))).Code);
    }

    /// <summary>正传着、正取着的时候改设置：先停稳了再换。停在半路的那一个，两边都不丢。</summary>
    [Theory, CombinatorialData(2, 2, 2)]
    public async Task 正同步着的时候改设置(int kind, int isPut, int change)
    {
        var server = Either(kind);
        for (var at = 0; at < 5; at++) server.Put(Handy.Lines(at * 10, at * 10 + 5), $"茶/{at}.md");
        var gate = new Gate(server);
        var kit = await Connect(server, kind, over: gate);
        if (isPut == 1) await kit.Library.Create(kit.Place, "茶", "新的", "书房新写的\n");
        else server.Put("别处新写的\n", "茶/新的.md");
        await kit.Desk.Edit("茶/3.md", "书房改的三\n");
        gate.Stops = ask => isPut == 1 ? ask.Method == "PUT" : ask.Method == "GET" && ask.Url.AbsolutePath.EndsWith(".md", StringComparison.Ordinal);
        var going = kit.Refresh();
        await gate.Knocked.Task;
        var changing = kit.Library.SetHabits(kit.Place, change == 0 ? Without("茶") : new Habits { Direction = isPut == 1 ? Direction.Receive : Direction.Send });
        await changing.WaitAsync(TimeSpan.FromSeconds(10));
        await Assert.ThrowsAsync<Trouble>(() => going);
        gate.Stops = _ => false;
        var (here, there) = (await kit.Disk(), server.All.ToDictionary(Paths.It));
        for (var turn = 0; turn < 2; turn++) await kit.Refresh();
        if (change == 0)
        {
            Handy.Same(here, await kit.Disk());
            Handy.Same(there, server.All);
        }
        await kit.Library.SetHabits(kit.Place, new Habits());
        for (var turn = 0; turn < 3; turn++) await kit.Refresh();
        Handy.Same(server.All, await kit.Disk());
        Holds(["书房改的三", isPut == 1 ? "书房新写的" : "别处新写的", .. Enumerable.Range(0, 5).Where(at => at != 3).Select(at => Handy.Lines(at * 10, at * 10 + 5))], server.All);
        Assert.Empty(await kit.Library.Binned());
    }

    /// <summary>一口气勾掉几夹、又勾回来：都算数，以最后一次为准，不会说“正在换”。</summary>
    [Fact]
    public async Task 接连改几次设置()
    {
        var kit = await Connect(Films());
        await Task.WhenAll(new[] { Without("茶"), Without("茶", "工作"), Without("工作"), new Habits(), Without("茶") }.Select(habits => kit.Library.SetHabits(kit.Place, habits)));
        Assert.Equal(Without("茶"), await kit.Habits());
        await kit.Refresh();
        Assert.Equal(4, kit.Server.All.Count);
        Assert.Equal(4, (await kit.Disk()).Count);
    }

    /// <summary>应用里给勾过的一夹改名、挪地方：勾跟着走，对面跟着改名；写明不要的也还是不要。没挪成的，勾还在原处。</summary>
    [Fact]
    public async Task 应用里给勾过的一夹改名()
    {
        var server = Films();
        var kit = await Connect(server, habits: Only("茶"));
        await kit.Library.MoveFolder("茶", "喝的/茶", kit.Place);
        Assert.Equal(Only("喝的/茶"), await kit.Habits());
        await kit.Refresh();
        await kit.Refresh();
        Assert.Equal(["喝的/茶/一.md", "喝的/茶/图/壶.png", "喝的/茶/图/茶.png", "工作/会议.md"], server.All.Keys.Order(Paths.Sorting));
        Assert.Equal(3, (await kit.Disk()).Count);

        await kit.Library.SetHabits(kit.Place, new Habits { Ignored = "草稿/\n" });
        await kit.Library.Create(kit.Place, "草稿", "私事", "只在书房\n");
        await kit.Library.MoveFolder("草稿", "喝的/草纸", kit.Place);
        await kit.Refresh();
        await kit.Refresh();
        Assert.DoesNotContain(server.All.Values, text => text.Contains("只在书房"));
        Assert.Equal("草稿/\n/喝的/草纸/\n", (await kit.Habits()).Ignored);
        // 里面的一个挪到要同步的地方，就是要同步它。
        await kit.Library.Move("喝的/草纸/私事.md", "工作/私事.md", kit.Place);
        await kit.Refresh();
        Assert.Equal("只在书房\n", server.All["工作/私事.md"]);
        var before = await kit.Habits();
        Assert.Equal(TroubleCode.Exists, (await Refuses(() => kit.Library.MoveFolder("喝的/茶", "工作", kit.Place))).Code);
        Assert.Equal(before, await kit.Habits());
    }

    /// <summary>勾文件夹的那一页：两边的都列出来，对面看不了的说看不了，还没列过的不能说成没有。</summary>
    [Fact]
    public async Task 有哪些文件夹可以勾()
    {
        var server = (FakeDav)Films();
        var gate = new Gate(server);
        var kit = await Connect(server, habits: Without("茶/图"), over: gate);
        await kit.Library.MakeFolder("只在这里", kit.Place);
        var all = await kit.Library.FolderChoices(kit.Place);
        Assert.True(all.IsKnown);
        Assert.Equal(
        [
            new FolderChoice("工作", FolderTicks.Tick.On, FolderChoice.Spot.Both, 1), new FolderChoice("茶", FolderTicks.Tick.Some, FolderChoice.Spot.Both, 1),
            new FolderChoice("茶/图", FolderTicks.Tick.Off, FolderChoice.Spot.There, 2), new FolderChoice("只在这里", FolderTicks.Tick.On, FolderChoice.Spot.Here, 0),
        ], all.Folders.OrderBy(one => (string[])["工作", "茶", "茶/图", "只在这里"] is var order ? Array.IndexOf(order, one.Path) : 0));
        // 有一夹不让看。
        server.Plan = ask => ask.Method == "PROPFIND" && ask.Url.AbsoluteUri.TrimEnd('/').EndsWith(Percent.Encode("茶"), StringComparison.Ordinal) ? new Fault.Status(403) : null;
        await kit.Refresh();
        all = await kit.Library.FolderChoices(kit.Place);
        Assert.Equal((FolderChoice.Spot.Unknown, FolderChoice.Spot.Unknown, FolderChoice.Spot.Both), (Where("茶"), Where("茶/图"), Where("工作")));
        // 一次都没列成过的。
        server.Plan = null;
        var fresh = Open(Scratch(), new Secrets(), server, kit.Net);
        var place = (await fresh.AddRemote("家里", At(0), "密码")).Id;
        all = await fresh.FolderChoices(place);
        Assert.Equal((false, 0), (all.IsKnown, all.Folders.Count));

        FolderChoice.Spot Where(string path) => all.Folders.Single(one => one.Path == path).Where;
    }

    /// <summary>说好只在点了以后：打开应用、写完、切走、醒过来都不去敲门。</summary>
    [Fact]
    public async Task 只在点了以后才同步()
    {
        var server = (FakeDav)Films();
        var pace = new Pace { Sync = TimeSpan.FromMilliseconds(20), Settle = TimeSpan.FromMilliseconds(10), Doze = TimeSpan.Zero };
        var kit = await Connect(server, habits: new Habits { Rhythm = Rhythm.Asked }, pace: pace);
        kit.Library.Start();
        server.ForgetRequests();
        await kit.Library.Create(kit.Place, "", "新的", "书房写的\n");
        kit.Library.Wake();
        await kit.Library.Flush();
        await kit.Library.Depart((await kit.Library.Docs())[0].Id);
        await Task.Delay(300);
        Assert.Empty(server.Requests);
        Assert.Equal(1, await kit.Library.Unsent(kit.Place));
        await kit.Refresh();
        Assert.Equal("书房写的\n", server.All["新的.md"]);
        // 换回平常的，自己就开始看。
        await kit.Library.SetHabits(kit.Place, new Habits());
        server.Put("别处写的\n", "别处.md");
        await Handy.Until(async () => (await kit.Disk()).ContainsKey("别处.md"), "自己取来");
    }

    /// <summary>只发的那些没有跟的，状态里列得出来；没传的数目只算归这里管的。</summary>
    [Fact]
    public async Task 状态里说得出没有跟的()
    {
        var server = Films();
        var kit = await Connect(server, habits: new Habits { Direction = Direction.Send });
        // 头一次连上就只发：对面有的都没拿。
        Assert.Empty(await kit.Disk());
        Assert.Equal(4, (await kit.Status()).Unfollowed.Count);
        await kit.Library.Create(kit.Place, "茶", "二", "书房写的\n");
        await kit.Refresh();
        Assert.Equal("书房写的\n", server.All["茶/二.md"]);
        Assert.Equal(4, (await kit.Status()).Unfollowed.Count);
        await kit.Library.SetHabits(kit.Place, Without("茶"));
        await kit.Library.Create(kit.Place, "茶", "三", "不传的\n");
        Assert.Equal(0, await kit.Library.Unsent(kit.Place));
        await kit.Refresh();
        Assert.Empty((await kit.Status()).Unfollowed);
        Assert.False(server.All.ContainsKey("茶/三.md"));
    }

    /// <summary>只发的时候这里一下少了一大批：照样先问。说不是真删的，就把那几篇取回来；对面别的还是不拿。</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task 只发的时候少了一大批(bool isGone)
    {
        var server = (FakeDav)Films();
        for (var at = 0; at < 6; at++) server.Put($"第 {at} 篇\n", $"六/{at}.md");
        var kit = await Connect(server);
        await kit.Library.SetHabits(kit.Place, new Habits { Direction = Direction.Send });
        server.Put("别处写的\n", "别处.md");
        await kit.Refresh();
        Directory.Delete(await kit.File("六"), recursive: true);
        await kit.Refresh();
        Assert.Equal(6, (await kit.Status()).Held.Count);
        Assert.Equal(11, server.All.Count);
        await kit.Library.AnswerHeld(kit.Place, isGone);
        await kit.Refresh();
        Assert.Empty((await kit.Status()).Held);
        Assert.Equal(isGone ? 5 : 11, server.All.Count);
        Assert.Equal(isGone ? 4 : 10, (await kit.Disk()).Count);
        Assert.False((await kit.Disk()).ContainsKey("别处.md"));
    }

    // 没取的附件

    /// <summary>树上看得见、标着没取；正文里的链接认得出是它；读它说的是还没取，不是没有了，也不是空的。取来以后和平常的一样，会说一声。</summary>
    [Theory, InlineData(0), InlineData(1)]
    public async Task 没取的在树上和正文里(int kind)
    {
        var kit = await Connect(Films(kind), kind, Asked);
        Assert.Equal(["工作/会议.md", "茶/一.md"], (await kit.Disk()).Keys.Order(Paths.Sorting));
        Assert.True(await kit.Node("茶/图/壶.png") is { IsLater: true, IsAway: true, Size: 3, Kind: FileKind.Picture });
        Assert.Equal(["壶.png", "茶.png"], (await kit.Library.Tree(kit.Place)).Children("茶/图", showsExtras: true).Select(node => node.Name).Order(StringComparer.Ordinal));
        Assert.Equal(2, (await kit.Status()).Later);
        var note = await kit.Desk.Id("茶/一.md");
        Assert.Equal("茶/图/壶.png", await kit.Library.Locate("图/壶.png", note));
        // 别处有一个同名的，也不能认错。
        await kit.Library.Attach("别的壶".Bytes(), "壶.png", "图", kit.Place);
        Assert.Equal("茶/图/壶.png", await kit.Library.Locate("图/壶.png", note));
        var away = await Refuses(() => kit.Library.Read("茶/图/壶.png", kit.Place));
        Assert.Equal((TroubleCode.Away, "“壶.png”还没取到这台设备上"), (away.Code, away.Message));
        Assert.Equal(TroubleCode.Away, (await Refuses(() => kit.Library.Write([1], "茶/图/壶.png", kit.Place))).Code);

        var pictures = new Markio.Writing.Pictures(kit.Library, await kit.Desk.Card("茶/一.md"), () => 600);
        Assert.Null(await pictures.Get("图/壶.png"));
        Assert.Equal(("茶/图/壶.png", null), (pictures.Later("图/壶.png"), pictures.Later("图/没有的.png")));
        Assert.True(pictures.Of("图/壶.png").IsLater);

        var hears = Listen(kit.Library);
        await kit.Library.Fetch("茶/图/壶.png", kit.Place);
        Assert.Equal("壶", (await kit.Library.Read("茶/图/壶.png", kit.Place)).Text());
        await Handy.Until(() => Task.FromResult(hears(new LibraryEvent.Arrived(kit.Place, "茶/图/壶.png"))), "说一声取来了");
        Assert.True(await kit.Node("茶/图/壶.png") is { IsLater: false, IsAway: false });
        Assert.Equal(1, (await kit.Status()).Later);
        await kit.Library.Fetch("茶/图/壶.png", kit.Place);
        await kit.Refresh();
        Assert.Equal(5, kit.Server.All.Count);
    }

    /// <summary>重新打开应用、还没连上的时候也看得见；离线点了取，说连不上，还是没取。</summary>
    [Fact]
    public async Task 重新打开没取的还在()
    {
        var server = Films();
        var kit = await Connect(server, habits: Asked);
        await kit.Library.Stop();
        var again = Open(kit.Desk.Home, kit.Secrets, new Nowhere(), kit.Net);
        await Handy.Until(async () => (await again.Tree(kit.Place)).Node("茶/图/壶.png") is { IsLater: true }, "树上还有");
        Assert.Equal(2, (await again.Status(kit.Place)).Later);
        Assert.Equal(TroubleCode.Offline, (await Refuses(() => again.Fetch("茶/图/壶.png", kit.Place))).Code);
        await Refuses(() => again.Refresh(kit.Place));
        Assert.True((await again.Tree(kit.Place)).Node("茶/图/壶.png") is { IsLater: true });
        await again.Stop();
        var back = Open(kit.Desk.Home, kit.Secrets, server, kit.Net);
        await back.Fetch(["茶/图/壶.png", "茶/图/茶.png"], kit.Place);
        Assert.Equal(("壶", "茶"), ((await back.Read("茶/图/壶.png", kit.Place)).Text(), (await back.Read("茶/图/茶.png", kit.Place)).Text()));
    }

    /// <summary>挪了用到它的那一篇、整夹改名、给它自己改名：链接都还指着它，对面跟着挪，还是没取。</summary>
    [Theory, InlineData(0), InlineData(1)]
    public async Task 挪来挪去链接还指着没取的(int kind)
    {
        var kit = await Connect(Films(kind), kind, Asked);
        await kit.Library.Move("茶/一.md", "工作/深/一.md", kit.Place);
        Assert.Equal("看 ![壶](../../茶/图/壶.png) 和 ![](../../茶/图/茶.png)\n", (await kit.Library.Open(await kit.Desk.Id("工作/深/一.md"))).Text);
        Assert.Equal("茶/图/壶.png", (await kit.Library.Move("茶/图/壶.png", "茶/图/壶.png", kit.Place)).Path);
        Assert.Equal(2, (await kit.Library.Move("茶/图/壶.png", "器/紫砂.png", kit.Place)).Links);
        Assert.True(await kit.Node("器/紫砂.png") is { IsLater: true });
        Assert.Null(await kit.Node("茶/图/壶.png"));
        Assert.Contains("(../../器/紫砂.png)", (await kit.Library.Open(await kit.Desk.Id("工作/深/一.md"))).Text);
        // 本地连那一夹都没有，树上看得见，就能改名。
        await kit.Library.MoveFolder("茶", "喝的", kit.Place);
        Assert.True(await kit.Node("喝的/图/茶.png") is { IsLater: true });
        await kit.Refresh();
        await kit.Refresh();
        Assert.Equal(["器/紫砂.png", "工作/会议.md", "工作/深/一.md", "喝的/图/茶.png"], kit.Server.All.Keys.OrderBy(path => Array.IndexOf(["器/紫砂.png", "工作/会议.md", "工作/深/一.md", "喝的/图/茶.png"], path)));
        Assert.Equal("看 ![壶](../../器/紫砂.png) 和 ![](../../喝的/图/茶.png)\n", kit.Server.All["工作/深/一.md"]);
        Assert.Equal(("壶", "茶"), (kit.Server.All["器/紫砂.png"], kit.Server.All["喝的/图/茶.png"]));
        Assert.Null((await kit.Status()).Trouble);
    }

    /// <summary>带走几篇、全库找、再来一份、扔掉、起一样的名字：都知道它是没取，不当成空的，也不当成没有。</summary>
    [Fact]
    public async Task 别的功能碰到没取的()
    {
        var server = (FakeDav)Films();
        server.Put(new string('字', 2_000_000) + "\n壶\n", "日志/大.txt");
        var kit = await Connect(server, habits: Asked);
        var id = await kit.Desk.Id("茶/一.md");
        var plan = await kit.Library.Outgoing([id]);
        Assert.Equal(["茶/图/壶.png", "茶/图/茶.png"], plan.Away.Order(StringComparer.Ordinal).Reverse().OrderBy(path => path == "茶/图/茶.png"));
        Assert.Equal(["茶/一.md"], plan.Files.Select(file => file.Path));
        var goal = await kit.Library.HandOff(plan, Scratch().Root, "带走");
        Assert.Equal(["一.md"], Directory.GetFiles(goal, "*", SearchOption.AllDirectories).Select(Path.GetFileName));

        var hits = await kit.Library.Grep(new Markio.Text.Query("壶")).ToListAsync();
        Assert.Equal("还没下载到这台电脑上", hits.Single(one => one.Path == "日志/大.txt").Skipped);
        Assert.Equal(TroubleCode.Away, (await Refuses(() => kit.Library.Open("日志/大.txt", kit.Place))).Code);
        Assert.Equal(["茶/一.md"], await kit.Desk.Search("看"));

        // 名字已经有它占着，新放进来的往后编号。
        Assert.Equal("茶/图/壶 2.png", await kit.Library.Attach("新的壶".Bytes(), "壶.png", "茶/图", kit.Place));
        Assert.Equal(TroubleCode.Exists, (await Refuses(() => kit.Library.Move("茶/图/壶 2.png", "茶/图/茶.png", kit.Place))).Code);
        Assert.Equal("茶/图/茶 2.png", await kit.Library.Duplicate("茶/图/茶.png", kit.Place));
        Assert.Equal(("茶", "茶"), ((await kit.Library.Read("茶/图/茶.png", kit.Place)).Text(), (await kit.Library.Read("茶/图/茶 2.png", kit.Place)).Text()));

        // 扔掉之前先取下来，回收站里才真的有它；取不来的就不扔。
        server.Plan = ask => ask.Method == "GET" ? new Fault.Lost() : null;
        Assert.Equal(TroubleCode.Offline, (await Refuses(() => kit.Library.Trash("茶/图/壶.png", kit.Place))).Code);
        Assert.Equal(TroubleCode.Offline, (await Refuses(() => kit.Library.TrashFolder("日志", kit.Place))).Code);
        Assert.True(await kit.Node("茶/图/壶.png") is { IsLater: true });
        server.Plan = null;
        await kit.Library.Trash("茶/图/壶.png", kit.Place);
        await kit.Library.TrashFolder("日志", kit.Place);
        await kit.Refresh();
        Assert.False(server.All.ContainsKey("茶/图/壶.png") || server.All.ContainsKey("日志/大.txt"));
        var binned = await kit.Library.Binned();
        Assert.Equal(2, binned.Count);
        await kit.Library.Restore(binned.Single(one => one.Path == "茶/图/壶.png"));
        await kit.Refresh();
        Assert.Equal("壶", server.All["茶/图/壶.png"]);
    }

    /// <summary>几处一起要同一个，只取一次；有人不要了，别人照样等得到；都不要了就停下来，还是没取。</summary>
    [Fact]
    public async Task 几处一起要只取一次()
    {
        var server = Films();
        var gate = new Gate(server);
        var kit = await Connect(server, habits: Asked, over: gate);
        gate.Stops = ask => ask.Method == "GET";
        using var stop = new CancellationTokenSource();
        var (one, two) = (kit.Library.Fetch("茶/图/壶.png", kit.Place, cancel: stop.Token), kit.Library.Fetch("茶/图/壶.png", kit.Place));
        await gate.Knocked.Task;
        // 取着的时候资料库照样能用。
        Assert.Equal(2, (await kit.Library.Docs()).Count);
        await kit.Library.Create(kit.Place, "", "新的", "写着\n");
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => one);
        gate.Open.SetResult();
        await two;
        Assert.Single(gate.Seen, ask => ask.Method == "GET" && ask.Url.AbsoluteUri.EndsWith(Percent.Encode("壶.png"), StringComparison.Ordinal));

        var shut = new Gate(server) { Stops = ask => ask.Method == "GET" };
        var other = await Connect(server, habits: Asked with { Folders = Without("工作").Folders });
        await other.Library.Stop();
        var library = Open(other.Desk.Home, other.Secrets, shut, other.Net);
        using var gone = new CancellationTokenSource();
        var only = library.Fetch("茶/图/壶.png", other.Place, cancel: gone.Token);
        await shut.Knocked.Task;
        gone.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => only);
        shut.Open.SetResult();
        await Task.Delay(100);
        Assert.False(File.Exists(Path.Combine(await library.Location(other.Place), "茶/图/壶.png")));
        await Handy.Until(async () => (await library.Tree(other.Place)).Node("茶/图/壶.png") is { IsLater: true }, "还是没取");
    }

    /// <summary>取的时候说得出到了多少。真的走一遍网。</summary>
    [Fact]
    public async Task 取的时候说得出到了多少()
    {
        var dav = new FakeDav();
        dav.Put(new byte[600_000], "大.bin");
        dav.Put(new byte[300_000], "小.bin");
        var door = Own(new Doorway(dav));
        var (home, secrets) = (Scratch(), new Secrets());
        var library = Open(home, secrets, new Web(TimeSpan.FromSeconds(10)), new Net());
        var place = (await library.AddRemote("家里", new Origin.WebDav($"http://127.0.0.1:{door.Port}/dav/笔记", "小陈"), "密码", Asked)).Id;
        await library.Refresh(place);
        var told = new ConcurrentQueue<Fetched>();
        await library.Fetch(["大.bin", "小.bin"], place, new Straight(told.Enqueue));
        var all = told.ToList();
        Assert.True(all.Count > 5, $"只说了 {all.Count} 次");
        Assert.All(all, one => Assert.Equal(900_000, one.All));
        Assert.Equal(all.Select(one => one.Done).Order(), all.Select(one => one.Done));
        Assert.Equal(900_000, all[^1].Done);
        Assert.InRange(all[0].Done, 1, 599_999);
    }

    /// <summary>不绕到别的线程上去说。</summary>
    private sealed class Straight(Action<Fetched> hear) : IProgress<Fetched>
    {
        public void Report(Fetched value) => hear(value);
    }

    /// <summary>按流量算钱的时候等着的大附件，网一换就取。</summary>
    [Fact]
    public async Task 换到不按流量算钱的网就接着取()
    {
        var server = (FakeDav)Films();
        server.Put(new byte[Habits.Big + 1], "片/大.mp4");
        var kit = await Connect(server, isMetered: true, pace: Still);
        Assert.Equal(1, (await kit.Status()).Later);
        Assert.Equal("壶", (await kit.Library.Read("茶/图/壶.png", kit.Place)).Text());
        kit.Library.Start();
        await Handy.Until(async () => !(await kit.Status()).IsSyncing);
        await Task.Delay(100);
        Assert.Equal(1, (await kit.Status()).Later);
        kit.Net.IsMetered = false;
        await Handy.Until(async () => await kit.Status() is { Later: 0, IsSyncing: false }, "取来了");
        Assert.Equal(Habits.Big + 1, new FileInfo(await kit.File("片/大.mp4")).Length);
    }

    /// <summary>歇着的时候一秒一秒地数给人看。</summary>
    [Fact]
    public async Task 过几秒再试会自己跳()
    {
        var server = Films();
        var gate = new Meddler(server, (ask, reply) => reply);
        var kit = await Connect(server, over: new Resting(gate));
        var seen = new ConcurrentQueue<int?>();
        kit.Library.Happened += what =>
        {
            if (what is LibraryEvent.Status) seen.Enqueue(kit.Library.Status(kit.Place).GetAwaiter().GetResult().Left);
        };
        Resting.IsOn = true;
        await Refuses(kit.Refresh);
        Assert.Equal(3, (await kit.Status()).Left);
        await Handy.Until(() => Task.FromResult(seen.Contains(3) && seen.Contains(2) && seen.Contains(1)), "一秒跳一次");
        Assert.Equal("过 1 秒再试", new PlaceStatus { Until = DateTimeOffset.UtcNow.AddSeconds(0.9), Left = 1 }.Why());
        Resting.IsOn = false;
        await kit.Refresh();
        Assert.True(await kit.Status() is { Left: null, Until: null, Trouble: null });
    }

    /// <summary>让歇三秒。</summary>
    private sealed class Resting(ITransport server) : ITransport
    {
        public static bool IsOn { get; set; }

        public Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel) =>
            IsOn ? throw new Trouble(TroubleCode.Busy, "让歇一会儿，过 3 秒再试") { Wait = TimeSpan.FromSeconds(3) } : server.Send(ask, cancel);
    }
}
