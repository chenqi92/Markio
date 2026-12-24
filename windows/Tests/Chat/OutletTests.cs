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
        model.Answer = _ => FakeModel.Json(200, "<html>登录</html>");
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
}
