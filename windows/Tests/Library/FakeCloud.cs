using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Markio.Tests.Library;

/// <summary>
/// 假的 OneDrive、Dropbox（<c>sync/fake</c>）。这里只把说好的那几个网址接到它上面，回来的地址换回去：Core 里用的一直是真的网址，一个请求都不会真的出去。照文档挑剔的事都由它自己做。
/// </summary>
internal sealed class FakeCloud : ILooseServer, IDisposable
{
    /// <summary>单位的盘在的那一台。</summary>
    public const string Host = "chen-my.sharepoint.com";

    private const string Graph = "https://graph.microsoft.com", Lift = "https://up.example", Fetch = "https://down.example", Site = "https://" + Host, Office = "https://login.microsoftonline.com";

    private readonly Web web = new(TimeSpan.FromSeconds(60));
    private readonly List<HttpAsk> seen = [];
    private readonly ConcurrentDictionary<string, string> texts = [];
    private readonly string home;
    private readonly bool isOffice;

    /// <param name="isWork">单位的 OneDrive：列目录时不给只跟内容的那个标记。</param>
    /// <param name="isMute">单独列一夹的时候也不给。真的会不会，要有账号才知道。</param>
    /// <param name="isBusy">Dropbox 同一个空间里几个一起写的，后来的拦下来。两台真的一起写的那几条用不上。</param>
    /// <param name="more">别的开关，写法见 <c>sync/fake/README.md</c>。带 <c>host</c> 的，上传的地址要另外带那台主机的令牌。</param>
    public FakeCloud(bool isOne, bool isWork = false, bool isMute = false, bool isBusy = false, string more = "")
    {
        (IsOne, isOffice) = (isOne, more.Contains("host="));
        var kind = $"kind={(isOne ? "onedrive" : "dropbox")}{(isWork ? "&work=1" : "")}{(isMute ? "&mute=1" : "")}{(isBusy ? "&busy=1" : "")}{(more.Length > 0 ? "&" : "")}{more}";
        home = JsonNode.Parse(Whole(FakeHost.Client.Send(new HttpRequestMessage(HttpMethod.Post, $"{FakeHost.At}/new?{kind}"))))!["at"]!.GetValue<string>();
        // 要同步的文件夹旁边还有别的，不能混进来。
        if (isOne)
        {
            Folder = MakeFolder("", "笔记", isInside: false);
            Other = MakeFolder("", "别的", isInside: false);
            Raw("PUT", $"/v1.0/me/drive/items/{Other}:/{Percent.EncodeAll("无关.md")}:/content", "无关".Bytes());
        }
        else
        {
            Raw("POST", "/2/files/create_folder_v2", new JsonObject { ["path"] = "/笔记" });
            Raw("POST", "/2/files/create_folder_v2", new JsonObject { ["path"] = "/笔记本" });
            Load("/笔记本/无关.md", "无关".Bytes());
        }
    }

    public bool IsOne { get; }

    /// <summary>OneDrive 里要同步的那个文件夹的编号，和旁边那个的。</summary>
    public string Folder { get; } = "";
    public string Other { get; } = "";

    /// <summary>对面现在认哪一张。换掉它就是过期了。</summary>
    public string Token { get; set; } = "T1";

    public Origin Origin => IsOne ? new Origin.OneDrive(Folder, "笔记") : new Origin.Dropbox("/笔记", "小陈");

    public string ServiceId => IsOne ? "onedrive" : "dropbox";

    /// <summary>登录换来的样子。</summary>
    public string Secret => new Grant(new Grant.Shape(ServiceId, "APP", "T1", "R1", Account: IsOne ? null : "小陈")).Secret;

    private readonly List<string> wrong = [];

    /// <summary>令牌送错了地方的，由假的那边自己记着。</summary>
    public IReadOnlyList<string> Wrong
    {
        get
        {
            lock (wrong)
            {
                wrong.AddRange(JsonNode.Parse(Whole(Call("GET", $"{home}/leaks", null)))!.AsArray().Select(one => one!.GetValue<string>()));
                return [.. wrong];
            }
        }
    }

    /// <summary>换令牌的地方怎么回。没给的，来了就算错。</summary>
    public Func<string, HttpReply>? Clerk { get; set; }

    public Func<HttpAsk, Fault?>? Plan { get; set; }

    public void Dispose() => web.Dispose();

    public IReadOnlyList<HttpAsk> Requests
    {
        get
        {
            lock (seen) return [.. seen];
        }
    }

    public void ForgetRequests()
    {
        lock (seen) seen.Clear();
    }

    public IRemote Over(ITransport transport) => Origin.Remote(Secret, transport)!;

    public bool IsList(HttpAsk ask) => IsOne ? ask.Url.AbsolutePath.EndsWith("/root/delta", StringComparison.Ordinal) : ask.Url.AbsolutePath.Contains("/list_folder") && ask.Url.Host.StartsWith("api", StringComparison.Ordinal);

    public string Verb(HttpAsk ask) => IsList(ask) ? "LIST" : IsRead(ask) ? "GET" : IsWrite(ask) ? "PUT" : ask.Method;

    /// <summary>取内容的。</summary>
    /// <remarks>接口自己直接给内容的那一种，看地址和要转走的分不出来，不算在里面。</remarks>
    public static bool IsRead(HttpAsk ask) => ask.Url.AbsolutePath.StartsWith("/down/", StringComparison.Ordinal) || ask.Url.AbsolutePath.Contains("/test/content/") || ask.Url.AbsolutePath.EndsWith("/files/download", StringComparison.Ordinal);

    /// <summary>传内容的：新建，或者往会话里传。</summary>
    public static bool IsWrite(HttpAsk ask) => ask.Method == "PUT" || ask.Url.AbsolutePath.EndsWith("/files/upload", StringComparison.Ordinal) || ask.Url.AbsolutePath.Contains("/upload_session/");

    public static bool IsRemoval(HttpAsk ask) => ask.Method == "DELETE" || ask.Url.AbsolutePath.EndsWith("/files/delete_v2", StringComparison.Ordinal);

    public static bool IsMove(HttpAsk ask) => ask.Method == "PATCH" || ask.Url.AbsolutePath.EndsWith("/files/move_v2", StringComparison.Ordinal);

    // 接请求

    public async Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel)
    {
        lock (seen) seen.Add(ask);
        switch (Plan?.Invoke(ask))
        {
            case null: return await Pass(ask, cancel);
            // 说好了多长、没传完就断的，真的那边不会收。
            case Fault.Lost or Fault.Cut: throw Fault.Broken();
            case Fault.Silent: throw Fault.Late();
            case Fault.ReplyLost:
                await Pass(ask, cancel);
                throw Fault.Broken();
            case Fault.Login: return Fault.Page();
            case Fault.HalfList:
                var whole = await Pass(ask, cancel);
                return whole with { Body = whole.Body[..(whole.Body.Length / 2)] };
            case Fault.EmptyList: return Empty(ask);
            case Fault.Status(var code): return new HttpReply(code);
            case Fault.Slow(var seconds, var status): return new HttpReply(status, HttpAsk.Table(("Retry-After", $"{seconds}")), []);
            case var fault: throw new InvalidOperationException($"{fault}");
        }
    }

    /// <summary>说什么都没有，还说得有头有尾。</summary>
    private HttpReply Empty(HttpAsk ask)
    {
        var page = IsOne ? new JsonObject { ["value"] = new JsonArray(), ["@odata.deltaLink"] = ask.Url.Query.Length > 0 ? ask.Url.AbsoluteUri : ask.Url.AbsoluteUri + "?token=0" }
            : new JsonObject { ["entries"] = new JsonArray(), ["cursor"] = JsonNode.Parse(ask.Body!)!["cursor"]?.GetValue<string>() ?? "0|1|/笔记", ["has_more"] = false };
        return new HttpReply(200, HttpAsk.Table(), page.ToJsonString().Bytes());
    }

    /// <summary>真的网址接在假的那边的哪里。</summary>
    private static readonly Dictionary<string, string> Doors = new()
    {
        [Graph] = "", [Lift] = "", [Fetch] = "", [Office] = "", [Site] = "/site",
        ["https://api.dropboxapi.com"] = "/api", ["https://content.dropboxapi.com"] = "/content", ["https://notify.dropboxapi.com"] = "/notify",
    };

    private async Task<HttpReply> Pass(HttpAsk ask, CancellationToken cancel)
    {
        var (host, key) = ($"{ask.Url.Scheme}://{ask.Url.Host}", ask.Header("Authorization"));
        var isToken = ask.Url.OriginalString == Services.Find(ServiceId)!.Token;
        if (!isToken && ask.Url.AbsolutePath.Contains("/oauth2/") && ask.Url.AbsolutePath.EndsWith("/token", StringComparison.Ordinal))
        {
            // 登录的、接口的接在同一个门上，假的那边分不出来。续期令牌只能去登录的那一台。
            lock (wrong) wrong.Add($"续期令牌送错了地方：{ask.Url.OriginalString}");
            return new HttpReply(404);
        }
        if (isToken && !isOffice) return (Clerk ?? throw new InvalidOperationException("没想到会来换令牌"))(ask.Body!.Text());
        if (!Doors.TryGetValue(host, out var door)) throw new InvalidOperationException($"去了没说好的地方：{ask.Url}");
        var headers = new Dictionary<string, string>(ask.Headers, StringComparer.OrdinalIgnoreCase);
        // 测试里说它换过了的，假的那边还是认原来那一张。
        if (!isOffice && key is not null) headers["Authorization"] = key == $"Bearer {Token}" ? "Bearer T1" : "Bearer 不认";
        return Back(await web.Send(ask with { Url = Percent.Exact(home + door + ask.Url.OriginalString[host.Length..])!, Headers = headers }, cancel));
    }

    /// <summary>回来的地址换成真的。只有 JSON 里才有，别的是内容，一个字节都不能动。</summary>
    private HttpReply Back(HttpReply reply)
    {
        if (!IsOne) return reply;
        var headers = reply.Headers.ToDictionary(one => one.Key, one => Real(one.Value), StringComparer.OrdinalIgnoreCase);
        if (reply.Header("Content-Type")?.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) != true) return reply with { Headers = headers };
        headers.Remove("Content-Length");
        return reply with { Headers = headers, Body = Real(reply.Body.Text()).Bytes() };

        string Real(string text) => text.Replace($"{home}/up/", $"{Lift}/up/").Replace($"{home}/down/", $"{Fetch}/down/").Replace($"{home}/site/", $"{Site}/").Replace(home, Graph);
    }

    private static HttpReply Said(int status, string body) => new(status, HttpAsk.Table(("Content-Type", "application/json")), body.Bytes());

    // 绕过 Core，当成别的程序、别的人

    private static HttpResponseMessage Call(string method, string url, HttpContent? body, params ReadOnlySpan<(string, string)> headers)
    {
        var ask = new HttpRequestMessage(new HttpMethod(method), Percent.Exact(url)) { Content = body };
        ask.Headers.TryAddWithoutValidation("Authorization", "Bearer T1");
        foreach (var (name, value) in headers) ask.Headers.TryAddWithoutValidation(name, value);
        return FakeHost.Client.Send(ask);
    }

    private static byte[] Whole(HttpResponseMessage reply, bool isMissingFine = false)
    {
        using (reply)
        {
            var body = new MemoryStream();
            reply.Content.ReadAsStream().CopyTo(body);
            if (reply.IsSuccessStatusCode) return body.ToArray();
            return isMissingFine ? [] : throw new InvalidOperationException($"{reply.StatusCode} {body.ToArray().Text()}");
        }
    }

    private JsonNode? Raw(string method, string path, JsonNode? body = null) =>
        Whole(Call(method, home + path, body is null ? null : JsonContent.Create(body))) is { Length: > 0 } reply ? JsonNode.Parse(reply) : null;

    private JsonNode Raw(string method, string path, byte[] body) => JsonNode.Parse(Whole(Call(method, home + path, new ByteArrayContent(body))))!;

    private void Load(string path, byte[] body, string mode = "overwrite")
    {
        var content = new ByteArrayContent(body) { Headers = { ContentType = new("application/octet-stream") } };
        Whole(Call("POST", $"{home}/2/files/upload", content, ("Dropbox-API-Arg", $"{{\"path\":{Json.Quote(path, isPlain: true)},\"mode\":\"{mode}\"}}")));
    }

    /// <summary>OneDrive 里这个位置上的东西，没有就是空的。</summary>
    private JsonNode? Item(string path, string? root = null)
    {
        JsonNode? at = new JsonObject { ["id"] = root ?? Folder };
        foreach (var name in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (at is null) return null;
            at = Whole(Call("GET", $"{home}/v1.0/me/drive/items/{at["id"]}:/{Percent.EncodeAll(name)}", null), isMissingFine: true) is { Length: > 0 } reply ? JsonNode.Parse(reply) : null;
        }
        return at;
    }

    /// <summary>别的人这一刻去看，对面会怎么说这一个。</summary>
    public HttpReply About(string path) => Back(Said(200, Item(path)!.ToJsonString()));

    /// <summary>OneDrive 里放一个笔记本。返回它的编号。</summary>
    public string MakeBook(string name) =>
        Raw("POST", "/v1.0/me/drive/test/package", new JsonObject { ["name"] = name, ["parentReference"] = new JsonObject { ["id"] = Folder } })!["id"]!.GetValue<string>();

    public string IdOf(string path) => Item(path)!["id"]!.GetValue<string>();

    /// <summary>建一个文件夹，上面几层没有的一起建。返回它的编号。</summary>
    public string MakeFolder(string folder, string name, bool isInside = true)
    {
        var up = isInside ? Enter(folder) : "root!1";
        return Raw("POST", $"/v1.0/me/drive/items/{up}/children", new JsonObject { ["name"] = name, ["folder"] = new JsonObject() })!["id"]!.GetValue<string>();
    }

    private string Enter(string path) => path.Length == 0 ? Folder : Item(path)?["id"]!.GetValue<string>() ?? MakeFolder(Paths.Folder(path), Paths.Name(path));

    public void Put(string text, string path) => Put(text.Bytes(), path);

    public void Put(byte[] data, string path)
    {
        if (IsOne) Raw("PUT", $"/v1.0/me/drive/items/{Enter(Paths.Folder(path))}:/{Percent.EncodeAll(Paths.Name(path))}:/content", data);
        else Load($"/笔记/{path}", data);
    }

    /// <summary>文件夹也行，连里面的一起。</summary>
    public void Delete(string path)
    {
        if (!IsOne) Raw("POST", "/2/files/delete_v2", new JsonObject { ["path"] = path.Length == 0 ? "/笔记" : $"/笔记/{path}" });
        else Whole(Call("DELETE", $"{home}/v1.0/me/drive/items/{(path.Length == 0 ? Folder : IdOf(path))}", null));
    }

    /// <summary>挪地方、改名，文件夹也行。</summary>
    /// <param name="outside">OneDrive 里挪到别处的哪个文件夹去、从哪里挪来。</param>
    public void Move(string from, string to, string? fromOutside = null, string? outside = null)
    {
        if (!IsOne)
        {
            Raw("POST", "/2/files/move_v2", new JsonObject { ["from_path"] = $"/笔记/{from}", ["to_path"] = $"/笔记/{to}" });
            return;
        }
        var id = Item(from, fromOutside)!["id"]!.GetValue<string>();
        Raw("PATCH", $"/v1.0/me/drive/items/{id}", new JsonObject { ["name"] = Paths.Name(to), ["parentReference"] = new JsonObject { ["id"] = outside ?? Enter(Paths.Folder(to)) } });
    }

    /// <summary>一夹里直接有的，一页给不完的接着要。</summary>
    private List<JsonNode> Inside(string id)
    {
        var all = new List<JsonNode>();
        for (var next = $"{home}/v1.0/me/drive/items/{id}/children"; next is not null;)
        {
            var page = JsonNode.Parse(Whole(Call("GET", next, null)))!;
            all.AddRange(page["value"]!.AsArray().OfType<JsonNode>());
            next = page["@odata.nextLink"]?.GetValue<string>();
        }
        return all;
    }

    /// <summary>要同步的那一夹里有哪些文件夹。</summary>
    public List<string> Folders
    {
        get
        {
            if (!IsOne) return [.. Listed("folder").Select(one => one["path_display"]!.GetValue<string>()).Where(path => path.Length > "/笔记/".Length).Select(path => path["/笔记/".Length..])];
            var (all, left) = (new List<string>(), new Queue<(string Id, string Path)>([(Folder, "")]));
            while (left.TryDequeue(out var at))
            {
                foreach (var one in Inside(at.Id).Where(one => one["folder"] is not null))
                {
                    all.Add(Paths.Join(at.Path, one["name"]!.GetValue<string>()));
                    left.Enqueue((one["id"]!.GetValue<string>(), all[^1]));
                }
            }
            return all;
        }
    }

    /// <summary>OneDrive 的别的文件夹里放一个。</summary>
    public string PutOutside(string folder, string name, string text)
    {
        var id = Item(folder, Other)?["id"]!.GetValue<string>()
            ?? Raw("POST", $"/v1.0/me/drive/items/{Other}/children", new JsonObject { ["name"] = folder, ["folder"] = new JsonObject() })!["id"]!.GetValue<string>();
        Raw("PUT", $"/v1.0/me/drive/items/{id}:/{Percent.EncodeAll(name)}:/content", text.Bytes());
        return id;
    }

    /// <summary>OneDrive 的别的文件夹里那一个的内容，没有就是空的。</summary>
    public string? Outside(string path) => Item(path, Other)?["id"]!.GetValue<string>() is { } id ? Whole(Call("GET", $"{home}/v1.0/me/drive/test/data/{id}", null)).Text() : null;

    /// <summary>接下来几次问变了什么，都当成还没听说。</summary>
    public void Lag(int times) => Whole(Call("POST", $"{home}/lag?times={times}", null));

    /// <summary>没有人动，标记自己长了。</summary>
    public void Bump() => Whole(Call("POST", $"{home}/v1.0/me/drive/test/bump", null));

    /// <summary>让真的服务出一次岔子，写法见 <c>sync/fake/README.md</c>。</summary>
    public async Task Break(object fault) => (await FakeHost.Client.PostAsJsonAsync($"{home}/fault", fault)).EnsureSuccessStatusCode();

    /// <summary>来源里全部的文件，点开头的也在内：位置、认内容的标记、怎么取。</summary>
    private List<(string Path, string Tag, Func<byte[]> Read)> Everything()
    {
        var all = new List<(string, string, Func<byte[]>)>();
        if (IsOne)
        {
            var folders = new Queue<(string Id, string Path)>([(Folder, "")]);
            while (folders.TryDequeue(out var folder))
            {
                foreach (var one in Inside(folder.Id))
                {
                    var (id, path) = (one["id"]!.GetValue<string>(), Paths.Join(folder.Path, one["name"]!.GetValue<string>()));
                    // 笔记本里面的也算，看有没有被动过。
                    if ((one["folder"] ?? one["package"]) is not null) folders.Enqueue((id, path));
                    else if (one["file"] is not null) all.Add((path, $"{id} {one["cTag"]?.GetValue<string>() ?? one["eTag"]!.GetValue<string>()}", () => Whole(Call("GET", $"{home}/v1.0/me/drive/test/data/{id}", null))));
                }
            }
            return all;
        }
        foreach (var one in Listed("file"))
        {
            var path = one["path_display"]!.GetValue<string>();
            all.Add((path["/笔记/".Length..], one["rev"]!.GetValue<string>(), () => Whole(Call("POST", $"{home}/2/files/download", null, ("Dropbox-API-Arg", $"{{\"path\":{Json.Quote(path, isPlain: true)}}}")))));
        }
        return all;
    }

    /// <summary>Dropbox 里现在有的这一种，照先后说的最后一次算。</summary>
    private List<JsonNode> Listed(string kind)
    {
        var found = new Dictionary<string, JsonNode>();
        for (var page = Raw("POST", "/2/files/list_folder", new JsonObject { ["path"] = "/笔记", ["recursive"] = true })!; ;)
        {
            foreach (var one in page["entries"]!.AsArray()) if (one![".tag"]!.GetValue<string>() == kind) found[one["path_lower"]!.GetValue<string>()] = one;
            if (!page["has_more"]!.GetValue<bool>()) return [.. found.Values];
            page = Raw("POST", "/2/files/list_folder/continue", new JsonObject { ["cursor"] = page["cursor"]!.GetValue<string>() })!;
        }
    }

    public IReadOnlyDictionary<string, string> All
    {
        get
        {
            var all = Paths.Table<string>();
            foreach (var (path, tag, read) in Everything().Where(one => !Skipped.HidesPath(one.Path))) all[path] = all.ContainsKey(path) ? "两个名字看起来一样" : texts.GetOrAdd(tag, _ => read().Exactly());
            return all;
        }
    }

    /// <summary>原样的内容。</summary>
    public Dictionary<string, byte[]> Files => Everything().Where(one => !Skipped.HidesPath(one.Path)).ToDictionary(one => one.Path, one => one.Read());

    /// <summary>点开头的，是试本领、改大小写留下的。</summary>
    public List<string> Leftovers => [.. Everything().Select(one => one.Path).Where(Skipped.HidesPath)];
}
