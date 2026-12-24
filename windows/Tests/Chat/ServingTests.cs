using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Markio.Chat;
using Markio.Tests.Library;
using Xunit;

namespace Markio.Tests.Chat;

/// <summary>给别的软件开的那个口子：真的在 127.0.0.1 上听，从外面敲门。</summary>
public class ServingTests : LibraryBench
{
    private const string Tea = "# 茶\n\n龙井八十度，岩茶一百度。\n\n```server\n地址: nas\n暗号: 芝麻开门\n```\n";

    private sealed class Keeping : IMemory
    {
        public string Skin { get; set; } = "native";
        public Shade Shade { get; set; }
        public IReadOnlyDictionary<string, int> BookColors { get; set; } = new Dictionary<string, int>();
        public bool ShowsSide { get; set; } = true;
        public IReadOnlyList<int>? Window { get; set; }
        public Talking Talking { get; set; } = new();
    }

    private sealed class Guest(Assistant assistant, Desk desk, string token) : IAsyncDisposable
    {
        private readonly HttpClient web = new() { Timeout = TimeSpan.FromSeconds(15) };

        public Assistant Assistant => assistant;
        public Desk Desk => desk;
        public string? Token { get; set; } = token;

        public async Task<(int Status, JsonNode? Body, HttpResponseMessage All)> Send(string body, params (string Name, string Value)[] headers)
        {
            using var ask = new HttpRequestMessage(HttpMethod.Post, assistant.Serving.Address) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            ask.Headers.Accept.ParseAdd("application/json, text/event-stream");
            if (Token is not null) ask.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
            foreach (var (name, value) in headers) ask.Headers.TryAddWithoutValidation(name, value);
            var reply = await web.SendAsync(ask);
            var words = await reply.Content.ReadAsStringAsync();
            return ((int)reply.StatusCode, reply.Content.Headers.ContentType?.MediaType == "application/json" ? JsonNode.Parse(words) : words.Length > 0 ? JsonValue.Create(words) : null, reply);
        }

        /// <summary>照现在这一版的样子问。</summary>
        public Task<(int Status, JsonNode? Body, HttpResponseMessage All)> Ask(string method, string input = "{}", string version = Mcp.Current)
        {
            var all = (JsonObject)JsonNode.Parse(input)!;
            all["_meta"] = new JsonObject { ["io.modelcontextprotocol/protocolVersion"] = version, ["io.modelcontextprotocol/clientInfo"] = new JsonObject { ["name"] = "t", ["version"] = "1" }, ["io.modelcontextprotocol/clientCapabilities"] = new JsonObject() };
            var name = all["name"]?.GetValue<string>();
            return Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 7, ["method"] = method, ["params"] = all }.ToJsonString(), [("MCP-Protocol-Version", version), ("Mcp-Method", method), .. name is null ? [] : new[] { ("Mcp-Name", name) }]);
        }

        public async Task<string> Raw(string words)
        {
            using var line = new TcpClient();
            await line.ConnectAsync(IPAddress.Loopback, assistant.Setup.Port);
            var stream = line.GetStream();
            await stream.WriteAsync(Encoding.UTF8.GetBytes(words));
            using var reader = new StreamReader(stream);
            return await reader.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(15));
        }

        public async ValueTask DisposeAsync()
        {
            web.Dispose();
            await assistant.Leave();
        }
    }

    private static int FreePort()
    {
        using var one = new TcpListener(IPAddress.Loopback, 0);
        one.Start();
        return ((IPEndPoint)one.LocalEndpoint).Port;
    }

    private static string TokenIn(string config) => JsonNode.Parse(config)!["mcpServers"]!["markio"]!["headers"]!["Authorization"]!.GetValue<string>()["Bearer ".Length..];

    private async Task<Guest> Open(params (string, string)[] files)
    {
        var desk = await Desk(files.Length > 0 ? files : [("茶.md", Tea)]);
        var assistant = new Assistant(desk.Home.File("库"), new Secrets(), new Keeping { Talking = new Talking { Port = FreePort() } });
        await assistant.Serving.Begin(desk.Library);
        Assert.False(assistant.Serving.IsOpen);
        await assistant.Serving.Turn(true);
        Assert.True(assistant.Serving.IsOpen, assistant.Serving.Fault);
        return new Guest(assistant, desk, TokenIn(await assistant.Serving.Config()));
    }

    [Fact]
    public async Task 现在这一版_认版本_列工具_读得到_洗过()
    {
        await using var it = await Open();
        var (status, body, _) = await it.Ask("server/discover");
        var result = body!["result"]!;
        Assert.Equal((200, "complete", "2026-07-28", 7), (status, result["resultType"]!.GetValue<string>(), result["supportedVersions"]![0]!.GetValue<string>(), body["id"]!.GetValue<int>()));
        Assert.NotNull(result["capabilities"]!["tools"]);
        Assert.Equal("Markio", result["_meta"]!["io.modelcontextprotocol/serverInfo"]!["name"]!.GetValue<string>());
        Assert.Equal((3_600_000, "public"), (result["ttlMs"]!.GetValue<int>(), result["cacheScope"]!.GetValue<string>()));

        var list = (await it.Ask("tools/list")).Body!["result"]!;
        Assert.Equal(["search_notes", "read_note", "list_notes", "list_tags", "list_tasks"], list["tools"]!.AsArray().Select(one => one!["name"]!.GetValue<string>()));
        Assert.All(list["tools"]!.AsArray(), one => Assert.True(one!["annotations"]!["readOnlyHint"]!.GetValue<bool>() && one["inputSchema"]!["type"]!.GetValue<string>() == "object"));

        var read = (await it.Ask("tools/call", """{"name":"read_note","arguments":{"path":"茶.md"}}""")).Body!["result"]!;
        Assert.False(read["isError"]!.GetValue<bool>());
        Assert.Contains("龙井八十度", read["content"]![0]!["text"]!.GetValue<string>());
        Assert.DoesNotContain("芝麻开门", read.ToJsonString());
        Assert.Contains("茶.md", (await it.Ask("tools/call", """{"name":"search_notes","arguments":{"query":"龙井多少度"}}""")).Body!["result"]!["content"]![0]!["text"]!.GetValue<string>());
        // 翻不到的是工具自己的话，模型看得懂。
        Assert.True((await it.Ask("tools/call", """{"name":"read_note","arguments":{"path":"没有"}}""")).Body!["result"]!["isError"]!.GetValue<bool>());

        // 工具不会变，订阅答应一声就收尾。
        var heard = await it.Ask("subscriptions/listen", """{"notifications":{"toolsListChanged":true}}""");
        Assert.Equal("text/event-stream", heard.All.Content.Headers.ContentType!.MediaType);
        Assert.Contains("notifications/subscriptions/acknowledged", heard.Body!.GetValue<string>());
        Assert.Contains("\"resultType\":\"complete\"", heard.Body.GetValue<string>());
    }

    [Theory]
    [InlineData("edit_note")]
    [InlineData("create_note")]
    [InlineData("append_note")]
    [InlineData("别的")]
    public async Task 只能读_要改的一个也没有(string name)
    {
        await using var it = await Open();
        var input = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = "a", ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = name, ["arguments"] = new JsonObject { ["path"] = "茶.md", ["old"] = "龙井", ["new"] = "x", ["text"] = "x" } } };
        Assert.Equal((-32602, "a"), ((await it.Send(input.ToJsonString())).Body is { } body ? (body["error"]!["code"]!.GetValue<int>(), body["id"]!.GetValue<string>()) : default));
        Assert.Equal(Tea, it.Desk.Folder.Text("茶.md"));
    }

    [Fact]
    public async Task 头和正文对不上的_版本不认得的_当场退回()
    {
        await using var it = await Open();
        const string meta = "\"_meta\":" + """{"io.modelcontextprotocol/protocolVersion":"2026-07-28","io.modelcontextprotocol/clientCapabilities":{}}""";
        string Call(string rest) => """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"list_tags",""" + rest + "}}";
        async Task Is(int status, int code, string body, params (string, string)[] headers)
        {
            var got = await it.Send(body, headers);
            Assert.Equal((status, code), (got.Status, got.Body!["error"]!["code"]!.GetValue<int>()));
        }
        (string, string) now = ("MCP-Protocol-Version", "2026-07-28"), method = ("Mcp-Method", "tools/call"), name = ("Mcp-Name", "list_tags");
        await Is(400, -32020, Call(meta));
        await Is(400, -32020, Call(meta), now);
        await Is(400, -32020, Call(meta), now, method);
        await Is(400, -32020, Call(meta), now, method, ("Mcp-Name", "list_notes"));
        await Is(400, -32020, Call(meta), now, ("Mcp-Method", "tools/list"), name);
        await Is(400, -32020, Call(meta), ("MCP-Protocol-Version", "2025-11-25"), method, name);
        await Is(400, -32602, Call("\"a\":1"), now, method, name);
        Assert.Equal(200, (await it.Send(Call(meta), now, method, ("Mcp-Name", "=?base64?" + Convert.ToBase64String("list_tags"u8) + "?="))).Status);
        var old = await it.Ask("tools/list", version: "1900-01-01");
        Assert.Equal((400, -32022, "1900-01-01"), (old.Status, old.Body!["error"]!["code"]!.GetValue<int>(), old.Body["error"]!["data"]!["requested"]!.GetValue<string>()));
        Assert.Contains("2026-07-28", old.Body["error"]!["data"]!["supported"]!.ToJsonString());
        await Is(404, -32601, """{"jsonrpc":"2.0","id":1,"method":"prompts/list","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28","io.modelcontextprotocol/clientCapabilities":{}}}}""", now, ("Mcp-Method", "prompts/list"));
        await Is(400, -32700, "{");
        await Is(400, -32600, "[]");
        await Is(400, -32600, """{"jsonrpc":"2.0","id":null,"method":"ping"}""");
    }

    [Fact]
    public async Task 先打招呼的老版本也接()
    {
        await using var it = await Open();
        async Task<JsonNode> Say(string body, params (string, string)[] headers) => (await it.Send(body, headers)).Body!["result"]!;
        string Hello(string version) => """{"jsonrpc":"2.0","id":0,"method":"initialize","params":{"protocolVersion":"V","capabilities":{},"clientInfo":{"name":"t","version":"1"}}}""".Replace("\"V\"", $"\"{version}\"");
        Assert.Equal("2025-06-18", (await Say(Hello("2025-06-18")))["protocolVersion"]!.GetValue<string>());
        Assert.Equal("2025-11-25", (await Say(Hello("2024-11-05")))["protocolVersion"]!.GetValue<string>());
        var noted = await it.Send("""{"jsonrpc":"2.0","method":"notifications/initialized"}""", ("MCP-Protocol-Version", "2025-11-25"));
        Assert.Equal((202, null), (noted.Status, noted.Body));
        Assert.Equal("{}", (await Say("""{"jsonrpc":"2.0","id":1,"method":"ping"}""", ("MCP-Protocol-Version", "2025-11-25"))).ToJsonString());
        Assert.Equal(5, (await Say("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", ("MCP-Protocol-Version", "2025-11-25")))["tools"]!.AsArray().Count);
        Assert.Contains("龙井", (await Say("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"read_note","arguments":{"path":"茶"}}}"""))["content"]![0]!["text"]!.GetValue<string>());
        Assert.Equal((200, -32601), (await it.Send("""{"jsonrpc":"2.0","id":4,"method":"resources/list"}""")) is var none ? (none.Status, none.Body!["error"]!["code"]!.GetValue<int>()) : default);
    }

    [Fact]
    public async Task 没有令牌的_从网页来的_都进不来()
    {
        await using var it = await Open();
        const string ping = """{"jsonrpc":"2.0","id":1,"method":"ping"}""";
        Assert.Equal(200, (await it.Send(ping)).Status);
        Assert.Equal(200, (await it.Send(ping, ("Origin", "http://localhost:3000"))).Status);
        Assert.Equal(403, (await it.Send(ping, ("Origin", "https://evil.example"))).Status);
        Assert.Equal(403, (await it.Send(ping, ("Origin", "null"))).Status);
        Assert.Equal(403, (await it.Send(ping, ("Host", "evil.example"))).Status);
        var right = it.Token;
        foreach (var wrong in (string?[])[null, "abc", right + "x", ""])
        {
            it.Token = wrong;
            Assert.Equal(401, (await it.Send(ping)).Status);
        }
        it.Token = right;

        // 换了令牌，旧的当场作废，正听着的不用重开。
        await it.Assistant.Serving.Renew();
        Assert.Equal(401, (await it.Send(ping)).Status);
        it.Token = TokenIn(await it.Assistant.Serving.Config());
        Assert.NotEqual(right, it.Token);
        Assert.Equal(200, (await it.Send(ping)).Status);

        // 关了就没人听了。
        await it.Assistant.Serving.Turn(false);
        await Assert.ThrowsAsync<HttpRequestException>(() => it.Send(ping));
        Assert.False(it.Assistant.Setup.Serves);
    }

    [Fact]
    public async Task 只在本机听_别的网卡上敲不开()
    {
        await using var it = await Open();
        foreach (var own in Dns.GetHostAddresses(Dns.GetHostName()).Where(one => one.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(one)))
        {
            using var line = new TcpClient();
            await Assert.ThrowsAnyAsync<SocketException>(() => line.ConnectAsync(own, it.Assistant.Setup.Port).WaitAsync(TimeSpan.FromSeconds(5)));
        }
    }

    [Fact]
    public async Task 写得不对的_太长的_不说话的_都不拖住这边()
    {
        await using var it = await Open();
        var head = $"POST /mcp HTTP/1.1\r\nHost: 127.0.0.1\r\nAuthorization: Bearer {it.Token}\r\n";
        async Task<string> First(string words) => (await it.Raw(words)).Split("\r\n")[0];
        Assert.Equal("HTTP/1.1 400 Bad Request", await First("你好\r\n\r\n"));
        Assert.Equal("HTTP/1.1 400 Bad Request", await First(head + "Content-Length: 2\r\nContent-Length: 2\r\n\r\n{}"));
        Assert.Equal("HTTP/1.1 400 Bad Request", await First(head + "Content-Length: 2\r\nTransfer-Encoding: chunked\r\n\r\n{}"));
        Assert.Equal("HTTP/1.1 400 Bad Request", await First(head + "Content-Length: -1\r\n\r\n"));
        Assert.Equal("HTTP/1.1 400 Bad Request", await First(head + "X: " + new string('x', 40_000) + "\r\n\r\n"));
        Assert.Equal("HTTP/1.1 413 Content Too Large", await First(head + "Content-Length: 9999999\r\n\r\n"));
        Assert.Equal("HTTP/1.1 405 Method Not Allowed", await First(head.Replace("POST", "GET") + "Connection: close\r\n\r\n"));
        Assert.Equal("HTTP/1.1 404 Not Found", await First(head.Replace("/mcp", "/") + "Connection: close\r\n\r\n"));
        // 一块一块送的、先问能不能送的。
        const string ping = """{"jsonrpc":"2.0","id":1,"method":"ping"}""";
        Assert.Contains("\"result\":{}", await it.Raw(head + $"Connection: close\r\nTransfer-Encoding: chunked\r\n\r\n5\r\n{ping[..5]}\r\n{ping.Length - 5:x};a=b\r\n{ping[5..]}\r\n0\r\n\r\n"));
        Assert.StartsWith("HTTP/1.1 100 Continue\r\n\r\nHTTP/1.1 200 OK", await it.Raw(head + $"Expect: 100-continue\r\nConnection: close\r\nContent-Length: {ping.Length}\r\n\r\n{ping}"));
        // 一条线上连着问两次。
        Assert.Equal(2, (await it.Raw(string.Concat(new[] { "", "Connection: close\r\n" }.Select(end => head + end + $"Content-Length: {ping.Length}\r\n\r\n{ping}")))).Split("\"result\":{}").Length - 1);

        // 占着线不说话的挤满了，走掉以后别人还进得来。
        var idle = new List<TcpClient>();
        for (var at = 0; at < 20; at++)
        {
            var one = new TcpClient();
            await one.ConnectAsync(IPAddress.Loopback, it.Assistant.Setup.Port);
            idle.Add(one);
        }
        foreach (var one in idle) one.Dispose();
        await Handy.Until(async () =>
        {
            try
            {
                return (await it.Send(ping)).Status == 200;
            }
            catch (HttpRequestException)
            {
                return false;
            }
        }, "又进得来");
    }

    [Fact]
    public async Task 端口有人占着_说得出来_换一个就行()
    {
        var desk = await Desk(("茶.md", Tea));
        using var busy = new TcpListener(IPAddress.Loopback, 0);
        busy.Start();
        var port = ((IPEndPoint)busy.LocalEndpoint).Port;
        var assistant = new Assistant(desk.Home.File("库"), new Secrets(), new Keeping { Talking = new Talking { Port = port, Serves = true } });
        await assistant.Serving.Begin(desk.Library);
        Assert.Equal((false, $"端口 {port} 有别的程序在用"), (assistant.Serving.IsOpen, assistant.Serving.Fault));
        await assistant.Serving.Elsewhere();
        Assert.Equal((true, null), (assistant.Serving.IsOpen, assistant.Serving.Fault));
        Assert.NotEqual(port, assistant.Setup.Port);
        Assert.Contains($":{assistant.Setup.Port}/mcp", await assistant.Serving.Config());
        await assistant.Leave();
        // 退出不是关掉，下回还开。
        Assert.True(assistant.Setup.Serves);
    }

    [Fact]
    public async Task 问得太密的先歇着()
    {
        var desk = await Desk(("茶.md", Tea));
        var serving = new Assistant(desk.Home.File("库"), new Secrets(), new Keeping { Talking = new Talking { Port = FreePort() } }).Serving;
        await serving.Begin(desk.Library);
        await serving.Turn(true);
        using var web = new HttpClient();
        web.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TokenIn(await serving.Config()));
        var said = new List<string>();
        for (var at = 0; at < 260; at++) said.Add(await (await web.PostAsync(serving.Address, new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"list_tags"}}"""))).Content.ReadAsStringAsync());
        Assert.Equal(20, said.Count(one => one.Contains("过一分钟再来")));
        await serving.Close();
    }
}
