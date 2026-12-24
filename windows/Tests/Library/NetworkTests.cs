using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>真的经过系统的网络那一层，走本机端口。</summary>
public class NetworkTests : LibraryBench
{
    private readonly Web web;

    public NetworkTests() => web = Own(new Web(TimeSpan.FromSeconds(1)));

    internal static readonly Dictionary<string, string> Files = new(Paths.It)
    {
        ["a & b.md"] = "1", ["c#d.md"] = "2", ["100%25.md"] = "3", ["空 格/中 文.md"] = "4", ["e+f?.md"] = "5", ["Caf\u00e9;=@,'()[]~.md"] = "6", ["空的.md"] = "",
        ["长的.md"] = string.Concat(Enumerable.Repeat("长长的一段。\n", 20_000)),
    };

    private static string Home(Doorway door) => $"http://127.0.0.1:{door.Port}/dav/笔记";

    private WebDav Remote(Doorway door) => new(new Uri(Home(door)), "小陈", "密码", web);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task 从头到尾走一遍(bool isS3)
    {
        IFakeServer server = isS3 ? new FakeS3(new() { Page = 3 }, "笔记/甲+乙 &") : new FakeDav();
        var door = Own(new Doorway(server));
        Origin origin = isS3
            ? new Origin.S3($"http://127.0.0.1:{door.Port}", "cn-north-1", FakeS3.Bucket, "笔记/甲+乙 &", "AKIDEXAMPLE")
            : new Origin.WebDav(Home(door), "小陈");
        var secret = isS3 ? "钥匙" : "密码";
        var (first, second) = (Library(Scratch(), transport: new Web()), Library(Scratch(), transport: new Web()));
        var one = (await first.AddRemote("家里", origin, secret)).Id;
        foreach (var (path, text) in Files) await first.Write(text.Bytes(), path, one);
        await first.Refresh(one);
        Assert.Null((await first.Status(one)).Trouble);
        Handy.Same(Files, server.All);

        var two = (await second.AddRemote("家里", origin, secret)).Id;
        await second.Refresh(two);
        foreach (var (path, text) in Files) Assert.Equal(text, (await second.Read(path, two)).Text());

        // 改一篇、改一个名、删一篇，另一台都跟上。
        var desk = new Desk(second, two, Scratch(), Scratch());
        await desk.Edit("a & b.md", "改过");
        await second.Move(await desk.Id("c#d.md"), "空 格/换了 名#字.md");
        await second.Trash(await desk.Id("空 格/中 文.md"));
        await second.Refresh(two);
        await first.Refresh(one);
        Assert.Equal(Files.Count - 1, server.All.Count);
        Assert.Equal(("改过", "2"), (server.All["a & b.md"], server.All["空 格/换了 名#字.md"]));
        Assert.Equal(server.All.Keys.Order(Paths.Sorting), (await first.Docs()).Select(card => card.Path).Order(Paths.Sorting));
    }

    [Fact]
    public async Task 说好的长度没收全就是没收到()
    {
        var dav = new FakeDav();
        dav.Put(string.Concat(Enumerable.Repeat("一句话。\n", 9_000)), "一.md");
        var door = Own(new Doorway(dav));
        Assert.Equal(117_000, (await Remote(door).Read("一.md", null, default)).Data.Length);
        door.Trick = ask => ask.Method == "GET" ? new Trick.HangUp() : null;
        Assert.Equal(TroubleCode.Offline, (await Refuses(() => Remote(door).Read("一.md", null, default))).Code);
    }

    [Fact]
    public async Task 太大的只放弃那一个还要说一声()
    {
        var dav = new FakeDav();
        dav.Put(new string('长', 40_000), "大.md");
        dav.Put("小", "小.md");
        var door = Own(new Doorway(dav));
        var library = Library(Scratch(), transport: new Web(TimeSpan.FromSeconds(5), most: 50_000));
        var place = (await library.AddRemote("家里", new Origin.WebDav(Home(door), "小陈"), "密码")).Id;
        await library.Refresh(place);
        Assert.Equal("小", (await library.Read("小.md", place)).Text());
        Assert.Contains("太大", (await library.Status(place)).Trouble);
        Assert.Equal(40_000, dav.All["大.md"].Length);
    }

    [Fact]
    public async Task 密码不许写在地址里()
    {
        var home = Scratch();
        var library = Library(home);
        await library.AddOwn("随手记");
        Assert.Equal(TroubleCode.BadServer, (await Refuses(() => library.AddRemote("家里", new Origin.WebDav("http://me:secret@127.0.0.1:9/dav", "me"), "x"))).Code);
        Assert.Equal(TroubleCode.BadServer, (await Refuses(() => library.AddRemote("家里", new Origin.S3("http://me:secret@127.0.0.1:9", "a", "b", "", "me"), "x"))).Code);
        await library.DisposeAsync();
        foreach (var file in Directory.GetFiles(home.Root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })) Assert.Equal(-1, File.ReadAllBytes(file).AsSpan().IndexOf("secret"u8));
    }

    [Fact]
    public async Task 跳到别处不带账号写的不跟过去()
    {
        var dav = new FakeDav();
        dav.Put("原来的", "一.md");
        var (door, other) = (Own(new Doorway(dav)), Own(new Doorway(new FakeDav())));
        door.Trick = ask => ask.Method is "GET" or "PUT" ? new Trick.Redirect($"http://127.0.0.1:{other.Port}/dav/%E7%AC%94%E8%AE%B0/%E4%B8%80.md") : null;
        var remote = Remote(door);
        // 端口不同就是别的服务器。取可以跟过去，但是不带账号，那边当然不给。
        await Assert.ThrowsAsync<Refused>(() => remote.Read("一.md", null, default));
        Assert.NotEmpty(other.Seen);
        Assert.All(other.Seen, ask => Assert.Null(ask.Header("Authorization")));
        await Refuses(() => remote.Write("新的".Bytes(), "二.md", null, new RemoteTraits(), default));
        // 写的内容没有送到别处。
        Assert.DoesNotContain(other.Seen, ask => ask.Method == "PUT");
    }

    [Fact]
    public async Task 连不上和不回话都说得清楚()
    {
        var door = Own(new Doorway(new FakeDav()));
        var remote = Remote(door);
        door.Trick = _ => new Trick.Silent();
        var trouble = await Refuses(() => remote.List(default));
        Assert.Equal((TroubleCode.Slow, "等了很久，服务器没有回应"), (trouble.Code, trouble.Message));
        door.Trick = _ => null;
        Assert.Empty((await remote.List(default)).Files);
        // 正等着的时候取消，马上就停。
        door.Trick = _ => new Trick.Silent();
        using var stop = new CancellationTokenSource(100);
        var watch = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => remote.List(stop.Token));
        Assert.True(watch.ElapsedMilliseconds < 800);
        door.Dispose();
        Assert.Equal((TroubleCode.Offline, "连不上这台服务器"), await Refuses(() => remote.List(default)) is var gone ? (gone.Code, gone.Message) : default);
    }

    [Fact]
    public async Task 敲不开门的是连不上不是回得慢()
    {
        if (OperatingSystem.IsWindows()) return;
        // 门口排满了，后来的连门都进不去。
        using var full = new Socket(SocketType.Stream, ProtocolType.Tcp);
        full.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        full.Listen(0);
        // 机器忙的时候排队也慢，连着两个都进不去才算真的满了。
        for (var (stuck, turn) = (0, 0); stuck < 2; turn++)
        {
            Assert.True(turn < 20, "门口一直排不满");
            var one = Own(new Socket(SocketType.Stream, ProtocolType.Tcp) { Blocking = false });
            Assert.Throws<SocketException>(() => one.Connect(full.LocalEndPoint!));
            await Task.Delay(100);
            stuck = one.Poll(0, SelectMode.SelectWrite) ? 0 : stuck + 1;
        }
        var remote = new WebDav(new Uri($"http://127.0.0.1:{((IPEndPoint)full.LocalEndPoint!).Port}/dav/"), "小陈", "密码", web);
        var trouble = await Refuses(() => remote.List(default));
        Assert.Equal((TroubleCode.Offline, "连不上这台服务器"), (trouble.Code, trouble.Message));
    }

    [Fact(Timeout = 30_000)]
    public async Task 什么时候取消都不会一直等()
    {
        var remote = Remote(Own(new Doorway(new FakeDav())));
        await Task.WhenAll(Enumerable.Range(0, 200).Select(async at =>
        {
            using var stop = new CancellationTokenSource();
            var asking = remote.Look("一.md", stop.Token);
            if (at % 2 == 0) await Task.Yield();
            await stop.CancelAsync();
            await Crowd.Ended(asking);
        }));
        Assert.Null(await remote.Look("一.md", default));
    }

    [Theory]
    [InlineData("test.txt", "GET", null, "f0e8bdb87c964420e857bd35b5d6ed310bd44f0170aba48dd91039c6036bdb41")]
    [InlineData("test$file.text", "PUT", "Welcome to Amazon S3.", "98ad721746da40c64f1a55b78f14c238d841ea1380cd77a1b5971af0ece108bd")]
    [InlineData("", "GET", null, "34b48302e7b5fa45bde8084f4b7868a86f0a534bc59db6670ed5711ef69dc6f7")]
    public void 签名和官方的例子一样(string key, string method, string? body, string want)
    {
        var signer = new S3Signer(new Uri("https://s3.amazonaws.com"), "us-east-1", "examplebucket", "AKIAIOSFODNN7EXAMPLE", "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY");
        var query = key.Length == 0 ? HttpAsk.Table(("max-keys", "2"), ("prefix", "J")) : HttpAsk.Table();
        var headers = key switch
        {
            "" => HttpAsk.Table(),
            "test.txt" => HttpAsk.Table(("Range", "bytes=0-9")),
            _ => HttpAsk.Table(("date", "Fri, 24 May 2013 00:00:00 GMT"), ("x-amz-storage-class", "REDUCED_REDUNDANCY")),
        };
        var ask = signer.Sign(method, key, query, headers, body?.Bytes(), isHostStyle: true, DateTimeOffset.FromUnixTimeSeconds(1_369_353_600));
        Assert.Equal("examplebucket.s3.amazonaws.com", ask.Url.Host);
        Assert.EndsWith(want, ask.Header("Authorization"));
    }

    [Fact]
    public async Task 只认主机名写法的S3重开以后还记得()
    {
        var (home, server, secrets) = (Scratch(), new FakeS3(new() { IsHostOnly = true }), new Secrets());
        Origin.S3 origin = new(FakeS3.Endpoint, "cn-north-1", FakeS3.Bucket, server.Prefix, "AKIDEXAMPLE");
        var first = Library(home, secrets, server);
        var place = (await first.AddRemote("桶", origin, "钥匙")).Id;
        await first.Create(place, "", "一", "1");
        await first.Refresh(place);
        Assert.Equal(["一.md"], server.All.Keys);
        await first.DisposeAsync();
        var second = Library(home, secrets, server);
        await second.Create(place, "", "二", "2");
        await second.Refresh(place);
        Assert.Equal(["一.md", "二.md"], server.All.Keys.Order(Paths.Sorting));
        var trouble = await Refuses(() => second.AddRemote("又一个", origin with { Prefix = "别处" }, "错的"));
        Assert.Equal((TroubleCode.BadCredentials, "访问密钥不对"), (trouble.Code, trouble.Message));
    }

    [Fact]
    public async Task 桶不对说得清楚()
    {
        var trouble = await Refuses(() => new FakeS3().Remote(bucket: "别的桶").List(default));
        Assert.Equal((TroubleCode.NotFound, "没有叫“别的桶”的桶"), (trouble.Code, trouble.Message));
    }

    /// <summary>要摘要认证的服务器，两种散列都认。</summary>
    private sealed class Picky(string algorithm) : ITransport
    {
        public List<string> Heard { get; } = [];

        public async Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel)
        {
            await Task.Yield();
            var header = ask.Header("Authorization") ?? "";
            lock (Heard) Heard.Add(header);
            var said = Regex.Matches(header, "(\\w+)=(?:\"([^\"]*)\"|([^,]+))").ToDictionary(one => one.Groups[1].Value, one => one.Groups[2].Value + one.Groups[3].Value);
            if (said.Count > 0)
            {
                var secret = Hash("小陈:家, 里:密码");
                var want = Hash($"{secret}:abc:{said["nc"]}:{said["cnonce"]}:auth:{Hash($"{ask.Method}:{ask.Url.PathAndQuery}")}");
                if (said["response"] == want && said["uri"] == ask.Url.PathAndQuery && said["opaque"] == "xyz") return new HttpReply(404);
            }
            return new HttpReply(401, HttpAsk.Table(("WWW-Authenticate", $"Basic realm=\"x\", Digest realm=\"家, 里\", qop=\"auth,auth-int\", algorithm={algorithm}, nonce=\"abc\", opaque=\"xyz\"")), []);
        }

        private string Hash(string text) => Convert.ToHexStringLower(algorithm == "MD5" ? MD5.HashData(text.Bytes()) : SHA256.HashData(text.Bytes()));
    }

    [Theory]
    [InlineData("MD5")]
    [InlineData("SHA-256")]
    public async Task 明文的地址先问再给会摘要的不发密码(string algorithm)
    {
        var server = new Picky(algorithm);
        // 走真的网络：账号和对面报的名字里有中文，头里照样要原样过得去。
        var remote = new WebDav(new Uri($"http://127.0.0.1:{Own(new Doorway(server)).Port}/dav/"), "小陈", "密码", web);
        foreach (var path in (string[])["一.md", "二 & 三.md"]) Assert.Null(await remote.Look(path, default));
        // 头一回空着手去问，之后都直接答得上来。
        Assert.Equal(3, server.Heard.Count);
        Assert.Equal("", server.Heard[0]);
        Assert.All(server.Heard.Skip(1), header => Assert.StartsWith("Digest ", header));
    }
}
