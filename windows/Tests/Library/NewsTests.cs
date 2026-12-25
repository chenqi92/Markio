using System.Collections.Concurrent;
using System.Diagnostics;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>自己的服务端：挂着等，一有变化只看那几处，断了从上次的位置接着听；老的服务端照平常的节奏。</summary>
public class NewsTests : LibraryBench
{
    /// <summary>照 <c>服务端接口.md</c> 第 7 节说话的一台，文件那一边还是假的 WebDAV。</summary>
    private sealed class Post(FakeDav dav) : ITransport
    {
        private readonly Lock gate = new();
        private readonly List<(string Path, string By)> all = [];
        private TaskCompletionSource fresh = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Life { get; set; } = "k3f9";
        public ConcurrentQueue<HttpAsk> Asked { get; } = [];
        public ConcurrentQueue<HttpAsk> Seen { get; } = [];

        /// <summary>这一会儿怎么答，空的就好好答。</summary>
        public Func<HttpReply?> Trick { get; set; } = () => null;

        /// <summary>正挂着几个。</summary>
        public int Hanging;

        public int Lists => Seen.Count(ask => ask.Method == "PROPFIND" && ask.Header("Depth") == "1");

        public void Forget()
        {
            Asked.Clear();
            Seen.Clear();
        }

        public void Tell(string path, string by = "别人")
        {
            lock (gate)
            {
                all.Add((path, by));
                fresh.TrySetResult();
                fresh = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        /// <summary>别的设备传上来一个。</summary>
        public void Put(string text, string path)
        {
            dav.Put(text, path);
            Tell($"笔记/{path}");
        }

        public async Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel)
        {
            if (!ask.Url.AbsolutePath.StartsWith("/api/", StringComparison.Ordinal))
            {
                Seen.Enqueue(ask);
                var reply = await dav.Send(ask, cancel);
                if (reply.IsDone && ask.Method is "PUT" or "DELETE" or "MOVE" && Percent.Decode(ask.Url.AbsolutePath) is { } path) Tell(path["/dav/".Length..], ask.Header("Markio-Client") ?? "");
                return reply;
            }
            Asked.Enqueue(ask);
            if (Trick() is { } odd) return odd;
            if (ask.Header("Authorization") is null) return new HttpReply(401, HttpAsk.Table(("WWW-Authenticate", "Basic realm=\"Markio\"")), []);
            var query = ask.Url.Query.TrimStart('?').Split('&').Select(one => one.Split('=', 2)).ToDictionary(one => one[0], one => Percent.Decode(one[1])!);
            for (var end = Stopwatch.StartNew(); ; )
            {
                Task waiting;
                lock (gate)
                {
                    var parts = query["since"].Split('-');
                    if (parts is not [var life, var number] || life != Life || int.Parse(number) > all.Count) return Page(true, []);
                    var paths = all.Skip(int.Parse(number)).Where(one => one.By.Length == 0 || one.By != ask.Header("Markio-Client")).Select(one => one.Path).Distinct().ToList();
                    if (paths.Count > 0 || end.Elapsed > TimeSpan.FromSeconds(int.Parse(query["wait"]))) return Page(false, paths);
                    waiting = fresh.Task;
                }
                Interlocked.Increment(ref Hanging);
                try
                {
                    await waiting.WaitAsync(cancel);
                }
                finally
                {
                    Interlocked.Decrement(ref Hanging);
                }
            }
        }

        private HttpReply Page(bool isAll, List<string> paths) =>
            new(200, HttpAsk.Table(("Content-Type", "application/json")), $"{{\"mark\":\"{Life}-{all.Count}\",\"all\":{(isAll ? "true" : "false")},\"paths\":[{string.Join(',', paths.Select(path => Json.Quote(path)))}],\"later\":1}}".Bytes());
    }

    private sealed record Kit(FakeDav Dav, Post Post, FileLibrary Library, PlaceId Place)
    {
        public async Task<Dictionary<string, string>> Disk() => AllIn(await Library.Location(Place));

        public Task Quiet() => Handy.Until(async () => Volatile.Read(ref Post.Hanging) == 1 && !(await Library.Status(Place)).IsSyncing, "挂好了，也同步完了");
    }

    /// <summary>平常一分钟看一次的，这里就不许自己去看：看到了，就是它说的。</summary>
    private static readonly Pace Slow = Still with { Settle = TimeSpan.FromMilliseconds(10), Doze = TimeSpan.Zero };

    private async Task<Kit> Start(Pace? pace = null, Action<Post>? before = null)
    {
        var dav = new FakeDav();
        for (var at = 0; at < 6; at++) dav.Put($"第 {at} 篇\n", $"{at % 3}/深/{at}.md");
        var post = new Post(dav);
        before?.Invoke(post);
        var library = Library(Scratch(), transport: post, pace: pace ?? Slow);
        var place = (await library.AddRemote("家里", new Origin.WebDav(FakeDav.Address, "小陈"), "密码")).Id;
        library.Start();
        return new Kit(dav, post, library, place);
    }

    /// <summary>别处一传上来就取来，只看变了的那一夹；自己做的不会再告诉自己；新建的、整夹删掉的、改名的都跟得上。</summary>
    [Fact]
    public async Task 一有变化马上取来只看那几处()
    {
        var kit = await Start();
        await kit.Quiet();
        Assert.Equal(6, (await kit.Disk()).Count);
        kit.Post.Forget();
        kit.Post.Put("别处改的\n", "1/深/1.md");
        await Handy.Until(async () => (await kit.Disk())["1/深/1.md"] == "别处改的\n", "取来");
        await kit.Quiet();
        Assert.Equal(1, kit.Post.Lists);
        Assert.All(kit.Post.Asked, ask => Assert.True(ask.Header("Markio-Client") is { Length: >= 16 } && ask.Url.Query.Contains("wait=50") && ask.Patience > TimeSpan.FromSeconds(64)));
        Assert.All(kit.Post.Seen, ask => Assert.Equal(kit.Post.Asked.First().Header("Markio-Client"), ask.Header("Markio-Client")));

        // 自己写的：传上去就完了，它不会转头再告诉自己一遍。
        await kit.Library.Create(kit.Place, "2/深", "新", "书房写的\n");
        await Handy.Until(() => Task.FromResult(kit.Dav.All.ContainsKey("2/深/新.md")), "传上去");
        await kit.Quiet();
        kit.Post.Forget();
        await Task.Delay(200);
        Assert.Empty(kit.Post.Seen);

        kit.Post.Put("很深的\n", "全新/一/二/三.md");
        await Handy.Until(async () => (await kit.Disk()).ContainsKey("全新/一/二/三.md"), "新建的几层");
        foreach (var path in kit.Dav.All.Keys.Where(path => path.StartsWith("0/", StringComparison.Ordinal)).ToList()) kit.Dav.Delete(path);
        kit.Post.Tell("笔记/0");
        await Handy.Until(async () => !(await kit.Disk()).Keys.Any(path => path.StartsWith("0/", StringComparison.Ordinal)), "整夹删掉的");
        // 库里别处的变化和这一处无关。
        await kit.Quiet();
        kit.Post.Forget();
        kit.Post.Tell("别的文集/一.md");
        await Handy.Until(() => Task.FromResult(!kit.Post.Asked.IsEmpty), "又接着听");
        await Task.Delay(100);
        Assert.Empty(kit.Post.Seen);
        Handy.Same(kit.Dav.All, await kit.Disk());
    }

    /// <summary>断了的从上次的位置接着听，中间变的一处不漏；服务端重开过，全看一遍。</summary>
    [Fact]
    public async Task 断了接着听中间变的不漏()
    {
        var kit = await Start();
        await kit.Quiet();
        kit.Post.Trick = () => throw Fault.Broken();
        kit.Post.Tell("别的/惊动一下");
        await Handy.Until(() => Task.FromResult(kit.Post.Asked.Count > 3));
        kit.Post.Put("断着的时候写的\n", "1/深/1.md");
        kit.Post.Trick = () => new HttpReply(503, HttpAsk.Table(("Content-Type", "application/json")), "{\"error\":{\"code\":\"crowded\",\"message\":\"挂着的太多\"}}".Bytes());
        await Task.Delay(100);
        kit.Post.Trick = () => null;
        await Handy.Until(async () => (await kit.Disk())["1/深/1.md"] == "断着的时候写的\n", "接上以后取来");
        await kit.Quiet();
        // 直接在那台机器上改的，它没说；重开以后要全看，也就看到了。
        kit.Dav.Put("在那台机器上改的\n", "2/深/2.md");
        await Task.Delay(100);
        Assert.NotEqual("在那台机器上改的\n", (await kit.Disk())["2/深/2.md"]);
        kit.Post.Life = "z8q1";
        kit.Post.Tell("别的/惊动一下");
        await Handy.Until(async () => (await kit.Disk())["2/深/2.md"] == "在那台机器上改的\n", "全看一遍");
    }

    /// <summary>它没说的（直接在那台机器上改的），隔几分钟全看一遍时看到；人点了“现在同步”也全看。手上的样子旧了，写过去碰了壁，也会重新看。</summary>
    [Fact]
    public async Task 没说的隔一阵全看一遍()
    {
        var kit = await Start(Slow with { Sync = TimeSpan.FromMilliseconds(200), Whole = TimeSpan.FromSeconds(2) });
        await kit.Quiet();
        kit.Dav.Put("在那台机器上改的\n", "2/深/2.md");
        // 不是每隔一次平常的节奏就去看。
        kit.Post.Forget();
        await Task.Delay(700);
        Assert.True(kit.Post.Lists < 9, $"看了 {kit.Post.Lists} 夹");

        var calm = await Start();
        await calm.Quiet();
        calm.Dav.Put("在那台机器上改的\n", "2/深/2.md");
        await calm.Library.Refresh(calm.Place);
        Assert.Equal("在那台机器上改的\n", (await calm.Disk())["2/深/2.md"]);
        calm.Post.Put(Handy.Lines(1, 5), "1/深/1.md");
        await Handy.Until(async () => (await calm.Disk())["1/深/1.md"] == Handy.Lines(1, 5));
        await calm.Quiet();
        calm.Dav.Put(Handy.Lines(1, 5) + "机器上改的\n", "1/深/1.md");
        await Markio.Tests.Library.Desk.Edit(calm.Library, (await calm.Library.Docs()).Single(card => card.Path == "1/深/1.md").Id, "书房写的\n\n" + Handy.Lines(1, 5));
        await Handy.Until(() => Task.FromResult(calm.Dav.All["1/深/1.md"] is var text && text.Contains("书房写的") && text.Contains("机器上改的")), "合好了传上去");
        Assert.Null((await calm.Library.Status(calm.Place)).Trouble);
        // 说变了，去看之前又在那台机器上被拿走了：看一夹的时候还在，取的时候没了，也不会一直报错。
        await calm.Quiet();
        calm.Post.Put("马上就没\n", "2/深/一闪.md");
        calm.Dav.Delete("2/深/一闪.md");
        calm.Post.Tell("笔记/2/深/一闪.md");
        await Handy.Until(async () => (await calm.Library.Status(calm.Place)) is { IsSyncing: false, Trouble: null } && !(await calm.Disk()).ContainsKey("2/深/一闪.md"), "没了就没了");
    }

    /// <summary>老的服务端、别的 WebDAV：问一次就知道，以后不再问，照平常的节奏看。回一张网页的也一样。</summary>
    [Theory, InlineData(0), InlineData(1), InlineData(2)]
    public async Task 不会说的照平常的节奏(int how)
    {
        var kit = await Start(Slow with { Sync = TimeSpan.FromMilliseconds(30), Whole = TimeSpan.FromHours(1) }, post => post.Trick = () => how switch
        {
            0 => new HttpReply(404), 1 => Fault.Page(), _ => new HttpReply(405),
        });
        await Handy.Until(async () => (await kit.Disk()).Count == 6 && !kit.Post.Asked.IsEmpty, "问过一次");
        kit.Dav.Put("别处改的\n", "1/深/1.md");
        await Handy.Until(async () => (await kit.Disk())["1/深/1.md"] == "别处改的\n", "隔一会儿看到");
        await Task.Delay(150);
        Assert.Single(kit.Post.Asked);
    }

    /// <summary>看不见窗口了就不挂；回来接着挂。网换了，手上那一条也断开重来。停下来以后一条都不剩。</summary>
    [Fact]
    public async Task 只在看得见的时候挂着()
    {
        var kit = await Start();
        await kit.Quiet();
        kit.Library.Front(false);
        await Handy.Until(() => Task.FromResult(Volatile.Read(ref kit.Post.Hanging) == 0), "放下");
        kit.Post.Put("看不见的时候写的\n", "1/深/1.md");
        kit.Post.Forget();
        await Task.Delay(150);
        Assert.Empty(kit.Post.Asked);
        kit.Library.Front(true);
        await Handy.Until(async () => (await kit.Disk())["1/深/1.md"] == "看不见的时候写的\n", "回来就取");
        await kit.Quiet();
        kit.Post.Forget();
        kit.Library.Wake();
        await Handy.Until(() => Task.FromResult(!kit.Post.Asked.IsEmpty), "重新挂");
        await kit.Quiet();
        await kit.Library.Stop();
        Assert.Equal(0, Volatile.Read(ref kit.Post.Hanging));
    }

    /// <summary>地址长得像不像自己的服务端，来源是库里的哪一夹。</summary>
    [Theory]
    [InlineData("https://docs.example.com/dav", true)]
    [InlineData("https://docs.example.com/dav/茶/", true)]
    [InlineData("http://192.168.1.2:7420/dav/", true)]
    [InlineData("https://cloud.example.com/remote.php/dav/files/chen/", false)]
    [InlineData("https://nas.example.com:5006/笔记/", false)]
    [InlineData("看不懂", false)]
    public void 哪些地址会去问(string address, bool isIt) => Assert.Equal(isIt, WebDav.MayListen(address));

    /// <summary>不在前台、只在点了以后才同步的，一条都不挂。</summary>
    [Fact]
    public async Task 只在点了以后的不挂()
    {
        var kit = await Start();
        await kit.Quiet();
        await kit.Library.SetHabits(kit.Place, new Habits { Rhythm = Rhythm.Asked });
        kit.Post.Forget();
        kit.Post.Put("别处改的\n", "1/深/1.md");
        await Task.Delay(200);
        Assert.Empty(kit.Post.Asked);
        Assert.NotEqual("别处改的\n", (await kit.Disk())["1/深/1.md"]);
        await kit.Library.Refresh(kit.Place);
        Assert.Equal("别处改的\n", (await kit.Disk())["1/深/1.md"]);
    }
}
