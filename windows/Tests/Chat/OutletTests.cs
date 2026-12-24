using System.Text.Json.Nodes;
using Markio.Chat;
using Markio.Tests.Library;
using Xunit;
using Line = Markio.Chat.Line;

namespace Markio.Tests.Chat;

/// <summary>真的走网络往外说：停、断、重试、没问过的不发。对面是本机上的假模型。</summary>
public class OutletTests : Bench
{
    private readonly FakeModel model;
    private readonly Web web;
    private readonly List<double> waits = [];

    public OutletTests() => (model, web) = (Own(new FakeModel()), Own(new Web()));

    private Outlet Outlet(bool isAllowed = true) => new(web, _ => isAllowed) { Rest = (wait, _) =>
    {
        waits.Add(wait.TotalSeconds);
        return Task.CompletedTask;
    } };

    private Route Route(Wire wire = Wire.Completions, string key = "K") => new(new Provider("假的", "假的", wire, "", Local: true, Keyless: true), "m", model.Base, key);

    private static Speech Hello => new(Cleaned.Of("规矩"), [new Line.Asked(Cleaned.Of("你好"))]);

    private async Task<List<Heard>> Say(Route? route = null, CancellationToken cancel = default)
    {
        var all = new List<Heard>();
        await foreach (var one in Outlet().Say(route ?? Route(), Hello, cancel)) all.Add(one);
        return all;
    }

    private static string Text(IEnumerable<Heard> all) => string.Concat(all.OfType<Heard.Text>().Select(one => one.Words));

    private static Heard.End End(IEnumerable<Heard> all) => Assert.IsType<Heard.End>(all.Last());

    [Fact]
    public async Task 一段话说完()
    {
        model.Next.Enqueue(FakeModel.Thinks("想想", "水温", "八十五度。"));
        var all = await Say();
        Assert.Equal(("水温八十五度。", EndKind.Done), (Text(all), End(all).Kind));
        Assert.Equal(new Heard.Usage(100, 10), all.OfType<Heard.Usage>().Single());
        var ask = Assert.Single(model.Seen);
        Assert.Equal(("POST", "/v1/chat/completions", "Bearer K"), (ask.Method, ask.Path, ask.Headers["authorization"]));
        Assert.Equal("你好", ask.Body!["messages"]![1]!["content"]!.GetValue<string>());
        // 汉字照原样写，不写成一串反斜杠。
        Assert.Contains("你好", ask.Raw);
    }

    [Fact]
    public async Task 没问过人的地址_一个字也不发()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(async () => { await foreach (var _ in Outlet(isAllowed: false).Say(Route(), Hello, default)) { } });
        Assert.Empty(model.Seen);
        // 试一下发的是写死的一句。
        Assert.Null(await Outlet(isAllowed: false).Try(Route(), default));
        Assert.DoesNotContain("规矩", Assert.Single(model.Seen).Raw);
    }

    [Fact]
    public async Task 忙的自己再试两次_还不行就说出来()
    {
        model.Next.Enqueue(FakeModel.Json(529, ""));
        model.Next.Enqueue(FakeModel.Json(429, "", "retry-after: 7\r\n"));
        model.Next.Enqueue(FakeModel.Says("好了"));
        Assert.Equal("好了", Text(await Say()));
        Assert.Equal([1, 7], waits);
        waits.Clear();
        model.Answer = _ => FakeModel.Json(500, "<html>");
        var all = await Say();
        Assert.Equal((EndKind.Failed, "对面出错了，等一会儿再试", 6), (End(all).Kind, End(all).Message, model.Seen.Count));
        Assert.Equal([1, 3], waits);
    }

    [Theory]
    [InlineData(401, """{"error":{"message":"bad key"}}""", "密钥不对，或者没有权限"), InlineData(400, """{"error":{"message":"unknown field foo"}}""", "它不认这个请求：unknown field foo")]
    [InlineData(429, """{"error":{"code":"insufficient_quota"}}""", "账户里的余额不够了"), InlineData(302, "", "没有这个模型，或者地址不对")]
    public async Task 试了也没用的_一次就说(int status, string body, string want)
    {
        model.Answer = _ => FakeModel.Json(status, body, "location: http://127.0.0.1:1/\r\n");
        Assert.Equal(want, End(await Say()).Message);
        Assert.Single(model.Seen);
    }

    [Fact]
    public async Task 出来过字的断了_不重试_字还在()
    {
        model.Next.Enqueue(FakeModel.Says("半句") with { Parts = [FakeModel.Says("半句").Parts[0]], Breaks = true });
        var all = await Say();
        Assert.Equal(("半句", EndKind.Cut, "连接断了", 1), (Text(all), End(all).Kind, End(all).Message, model.Seen.Count));
        // 流里来的错也一样；一个字没出来过的才再试。
        model.Next.Enqueue(new FakeModel.Reply(["data: {\"error\":{\"message\":\"Overloaded\",\"code\":529}}\n\n"]));
        model.Next.Enqueue(FakeModel.Says("好"));
        Assert.Equal("好", Text(await Say()));
        model.Next.Enqueue(new FakeModel.Reply([FakeModel.Says("刚").Parts[0], "data: {\"error\":{\"message\":\"Overloaded\",\"code\":529}}\n\n"]));
        all = await Say();
        Assert.Equal(("刚", EndKind.Failed, "对面太忙了，等一会儿再试"), (Text(all), End(all).Kind, End(all).Message));
    }

    [Fact]
    public async Task 连不上的_试两次再说()
    {
        model.Dispose();
        Assert.Equal((EndKind.Failed, "连不上，看看网络和地址"), (End(await Say()).Kind, End(await Say()).Message));
        Assert.Equal([1, 3, 1, 3], waits);
    }

    /// <summary>接下来了却一直没有动静的那种对面。</summary>
    private sealed class Mute(int? status, string said = "") : IStreams
    {
        public int Asked { get; private set; }

        public Task<HttpFlow> Open(HttpAsk ask, TimeSpan patience, CancellationToken cancel)
        {
            Asked++;
            if (status is not { } own) throw new Trouble(TroubleCode.Slow, "等了很久，服务器没有回应");
            var left = System.Text.Encoding.UTF8.GetBytes(said);
            return Task.FromResult(new HttpFlow(own, HttpAsk.Table(), (into, _) =>
            {
                if (left.Length == 0) throw new Trouble(TroubleCode.Slow, "等了很久，服务器没有回应");
                left.CopyTo(into);
                (var size, left) = (left.Length, []);
                return ValueTask.FromResult(size);
            }, () => { }));
        }
    }

    [Theory]
    [InlineData(null, "", EndKind.Failed), InlineData(200, "", EndKind.Cut), InlineData(200, "data: {\"choices\":[{\"index\":0,\"delta\":{\"content\":\"半句\"}}]}\n\n", EndKind.Cut)]
    public async Task 等太久的_不自己重发_说的是等了很久(int? status, string said, EndKind end)
    {
        var mute = new Mute(status, said);
        var outlet = new Outlet(mute, _ => true, _ => true) { Rest = (wait, _) => Task.Run(() => waits.Add(wait.TotalSeconds)) };
        var all = new List<Heard>();
        await foreach (var one in outlet.Say(Route(), Hello, default)) all.Add(one);
        Assert.Equal((end, "等了很久，它没有回应", said.Length > 0 ? "半句" : ""), (End(all).Kind, End(all).Message, Text(all)));
        Assert.Equal("等了很久，它没有回应", Ending.Of(End(all).Kind, End(all).Message).Words);
        Assert.Equal("等了很久，它没有回应", (await Assert.ThrowsAsync<Trouble>(() => outlet.Vectors(Route(), [Cleaned.Of("茶")], default))).Message);
        Assert.Equal((2, 0), (mute.Asked, waits.Count));
    }

    [Fact]
    public async Task 接下来以后断了的_一次都不自己重发()
    {
        model.Answer = _ => FakeModel.Says() with { Parts = [": 还在\n\n"], Breaks = true };
        Assert.Equal((EndKind.Cut, "连接断了", 1), (End(await Say()).Kind, End(await Say()).Message, model.Seen.Count - 1));
        Assert.Equal("连接断了", (await Assert.ThrowsAsync<Trouble>(() => new Outlet(web, _ => true, _ => true) { Rest = (_, _) => Task.Run(() => waits.Add(0)) }.Vectors(Route(), [Cleaned.Of("茶")], default))).Message);
        Assert.Equal(3, model.Seen.Count);
        Assert.Empty(waits);
    }

    [Theory]
    [InlineData("<!doctype html><html>登录</html>"), InlineData("\uFEFF\n  <html><body>data: 首页</body></html>")]
    public async Task 地址回的是网页_说是网页(string page)
    {
        const string want = "这个地址回的是网页，不是接口";
        model.Answer = _ => FakeModel.Json(200, page);
        foreach (var wire in (Wire[])[Wire.Completions, Wire.Messages])
        {
            var all = await Say(Route(wire));
            Assert.Equal((EndKind.Failed, want, ""), (End(all).Kind, End(all).Message, Text(all)));
        }
        Assert.Equal(want, await Outlet().Try(Route(), default));
        Assert.Equal(want, (await Assert.ThrowsAsync<Trouble>(() => ModelNames.All(Route(), web, default))).Message);
        Assert.Equal(want, (await Assert.ThrowsAsync<Trouble>(() => new Outlet(web, _ => true, _ => true).Vectors(Route(), [Cleaned.Of("茶")], default))).Message);
        Assert.Equal(5, model.Seen.Count);
        Assert.Empty(waits);
    }

    [Fact]
    public async Task 流里的错只是一句话_说得出是什么_不自己重发()
    {
        foreach (var said in (string[])["data: {\"error\":\"model is broken\"}\n\n", "data: {\"error\":\"model is broken\"}\n\ndata: [DONE]\n\n", "{\"error\":\"model is broken\"}"])
        {
            foreach (var wire in (Wire[])[Wire.Completions, Wire.Messages])
            {
                if (wire == Wire.Messages && said[0] == 'd') continue;
                model.Next.Enqueue(new FakeModel.Reply([said]));
                Assert.Equal((EndKind.Failed, "对面出错了，等一会儿再试：model is broken"), (End(await Say(Route(wire))).Kind, End(await Again()).Message));
                Task<List<Heard>> Again()
                {
                    model.Next.Enqueue(new FakeModel.Reply([said]));
                    return Say(Route(wire));
                }
            }
        }
        model.Next.Enqueue(new FakeModel.Reply(["event: error\ndata: {\"type\":\"error\",\"error\":\"model is broken\"}\n\n"]));
        Assert.Equal("对面出错了，等一会儿再试：model is broken", End(await Say(Route(Wire.Messages))).Message);
        Assert.Empty(waits);
        // 说得出是哪一种的，照那一种说。
        model.Next.Enqueue(new FakeModel.Reply(["data: {\"error\":{\"code\":\"context_length_exceeded\",\"message\":\"too long\"}}\n\n"]));
        Assert.Equal("太长了，它装不下", End(await Say()).Message);
    }

    [Fact]
    public async Task 断在工具半路的_再试时前一次的全扔掉()
    {
        var uses = FakeModel.Uses(("append_note", """{"path":"茶.md","text":"水"}"""));
        model.Next.Enqueue(new FakeModel.Reply([uses.Parts[0], "data: {\"choices\":[],\"usage\":{\"prompt_tokens\":7,\"completion_tokens\":7}}\n\ndata: {\"error\":{\"message\":\"Overloaded\",\"code\":529}}\n\n"]));
        model.Next.Enqueue(FakeModel.Ends("stop", "好"));
        var all = await Say();
        Assert.Equal(("好", 2), (Text(all), model.Seen.Count));
        Assert.Empty(all.OfType<Heard.Tool>());
        Assert.Empty(all.OfType<Heard.Usage>());
    }

    [Fact]
    public async Task 随时能停_那一头知道人走了()
    {
        model.Next.Enqueue(FakeModel.Says("说到") with { Parts = [FakeModel.Says("说到").Parts[0]], Hangs = true });
        using var stop = new CancellationTokenSource();
        var all = new List<Heard>();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var one in Outlet().Say(Route(), Hello, stop.Token))
            {
                all.Add(one);
                stop.Cancel();
            }
        });
        Assert.Equal("说到", Text(all));
        await Handy.Until(() => Task.FromResult(model.Gone == 1), "断开");
    }

    [Fact]
    public async Task 名单一页一页翻完()
    {
        var pages = new Queue<string>([
            """{"data":[{"id":"m-3","display_name":"M 3","max_input_tokens":200000},{"id":"embed-1"}],"has_more":true,"last_id":"m-3"}""", """{"data":[{"id":"m-2"},{"id":"m-3"}],"has_more":false}"""]);
        model.Answer = _ => FakeModel.Json(200, pages.Dequeue());
        var names = await ModelNames.All(Route(Wire.Messages), web, default);
        Assert.Equal(["m-3 200000", "m-2 "], names.Select(one => $"{one.Id} {one.Context}"));
        Assert.Equal(["/v1/v1/models?limit=1000", "/v1/v1/models?limit=1000&after_id=m-3"], model.Seen.Select(one => one.Path));
        Assert.All(model.Seen, one => Assert.Equal(("K", "2026-10-21", false), (one.Headers["x-api-key"], one.Headers["anthropic-version"], one.Headers.ContainsKey("authorization"))));
        model.Answer = _ => FakeModel.Json(401, "{}");
        Assert.Equal("密钥不对，或者没有权限", (await Assert.ThrowsAsync<Trouble>(() => ModelNames.All(Route(), web, default))).Message);
        model.Answer = _ => FakeModel.Json(200, "OK");
        Assert.Equal("这个地址给的不是模型名单", (await Assert.ThrowsAsync<Trouble>(() => ModelNames.All(Route(), web, default))).Message);
    }

    [Theory]
    [InlineData("anthropic", "http://127.0.0.1/", "这个地址要用 https"), InlineData("custom", "", "先填一个地址"), InlineData("custom", "ftp://a", "先填一个地址"), InlineData("custom", "http://a/v1?k=1", "地址里只写到路径就行"), InlineData("custom", "http://192.168.1.9:8000/v1/", null)]
    public void 地址对不对(string provider, string address, string? want) => Assert.Equal(want, new Route(Shared.Provider(provider)!, "m", address, "").Fault);

    [Fact]
    public void 密钥进不了日志()
    {
        var route = Route(key: "真的密钥");
        Assert.DoesNotContain("真的密钥", $"{route} {route.Speaker} {route.Door}");
        Assert.DoesNotContain("K", JsonNode.Parse(Phrasing.Of(route, Hello).Body!)!.ToJsonString());
    }

    [Fact]
    public void 带着工具单子_不许用的写明白()
    {
        Line[] lines = [new Line.Asked(Cleaned.Of("翻")), new Line.Said(null, "", [new Call("c0", "list_tags", [])]), new Line.Found([new CallResult("c0", Cleaned.Of("没有标签"))])];
        foreach (var (id, want) in new[] { ("anthropic", """{"type":"none"}"""), ("custom", "\"none\"") })
        {
            var provider = Shared.Provider(id)!;
            var route = new Route(provider, "m", provider.Base.Length > 0 ? provider.Base : "http://127.0.0.1:1/v1", "K");
            JsonNode Body(bool isMute) => JsonNode.Parse(Phrasing.Of(route, new Speech(null, lines, Shared.Tools, isMute)).Body!)!;
            Assert.Equal(want, Body(true)["tool_choice"]!.ToJsonString());
            Assert.Null(Body(false)["tool_choice"]);
        }
    }
}
