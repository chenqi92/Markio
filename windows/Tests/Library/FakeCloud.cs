using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Markio.Tests.Library;

/// <summary>
/// 假的 OneDrive、Dropbox（<c>sync/fake</c>）。这里把说好的那几个网址接到它上面，回来的地址换回去：Core 里用的一直是真的网址，一个请求都不会真的出去。
/// </summary>
/// <remarks>假的那边散列不是微软那一种，照传过来的内容换成真的，才试得出核对。取内容的先转到不要令牌的地址，和真的一样。</remarks>
internal sealed partial class FakeCloud : ILooseServer, IDisposable
{
    private const string Graph = "https://graph.microsoft.com", Lift = "https://up.example", Fetch = "https://down.example";

    private readonly Web web = new(TimeSpan.FromSeconds(60));
    private readonly List<HttpAsk> seen = [];
    private readonly ConcurrentDictionary<string, string> hashes = [];
    private readonly ConcurrentDictionary<string, string> texts = [];
    private readonly string home;

    public FakeCloud(bool isOne)
    {
        IsOne = isOne;
        var made = JsonNode.Parse(FakeHost.Client.PostAsync($"{FakeHost.At}/new?kind={(isOne ? "onedrive" : "dropbox")}", null).GetAwaiter().GetResult().Content.ReadAsStringAsync().GetAwaiter().GetResult())!;
        home = made["at"]!.GetValue<string>();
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

    /// <summary>公司的 OneDrive：列目录时不给只跟内容的那个标记。</summary>
    public bool IsWork { get; init; }

    /// <summary>单独列一夹的时候也不给。真的会不会，要有账号才知道。</summary>
    public bool IsMute { get; init; }

    /// <summary>Dropbox 同一个空间里几个一起写的，后来的拦下来。两台真的一起写的那几条用不上，那边不管这个。</summary>
    public bool IsLocking { get; init; }

    /// <summary>OneDrive 里要同步的那个文件夹的编号，和旁边那个的。</summary>
    public string Folder { get; } = "";
    public string Other { get; } = "";

    public string Token { get; set; } = "T1";

    public Origin Origin => IsOne ? new Origin.OneDrive(Folder, "笔记") : new Origin.Dropbox("/笔记", "小陈");

    public string ServiceId => IsOne ? "onedrive" : "dropbox";

    /// <summary>登录换来的样子。</summary>
    public string Secret => new Grant(new Grant.Shape(ServiceId, "APP", "T1", "R1", Account: IsOne ? null : "小陈")).Secret;

    /// <summary>不该带令牌的地方带了、该带的没带。</summary>
    public ConcurrentQueue<string> Wrong { get; } = [];

    /// <summary>换令牌的地方怎么回。没给的，来了就算错。</summary>
    public Func<string, HttpReply>? Clerk { get; set; }

    public Func<HttpAsk, Fault?>? Plan { get; set; }

    /// <summary>挂着等的那种，这个完了才说变了。</summary>
    public TaskCompletionSource<bool> Stirred { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>真的那边一页有几百个，假的只有五个。</summary>
    public int Pages { get; private set; }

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
    public static bool IsRead(HttpAsk ask) => ask.Url.Host == new Uri(Fetch).Host || ask.Url.AbsolutePath.EndsWith("/files/download", StringComparison.Ordinal);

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

    private async Task<HttpReply> Pass(HttpAsk ask, CancellationToken cancel)
    {
        var (host, key) = ($"{ask.Url.Scheme}://{ask.Url.Host}", ask.Header("Authorization"));
        if (ask.Url.OriginalString == Services.Find(ServiceId)!.Token) return (Clerk ?? throw new InvalidOperationException("没想到会来换令牌"))(ask.Body!.Text());
        if (host is Lift or Fetch or "https://notify.dropboxapi.com")
        {
            if (key is not null) Wrong.Enqueue($"多带了令牌：{ask.Url}");
            if (host == "https://notify.dropboxapi.com")
            {
                if (ArgumentFor(ask) is { } odd) return Said(400, odd);
                var waiting = Stirred;
                return new HttpReply(200, HttpAsk.Table(), $"{{\"changes\":{(await waiting.Task.WaitAsync(cancel) ? "true" : "false")}}}".Bytes());
            }
        }
        else if (host is not (Graph or "https://api.dropboxapi.com" or "https://content.dropboxapi.com")) throw new InvalidOperationException($"去了没说好的地方：{ask.Url}");
        else if (key != $"Bearer {Token}") return new HttpReply(401);
        else if (IsOne && ask.Method == "GET" && ask.Url.AbsolutePath.EndsWith("/content", StringComparison.Ordinal))
        {
            return new HttpReply(302, HttpAsk.Table(("Location", Fetch + ask.Url.PathAndQuery)), []);
        }
        if ((IsOne ? NamesFor(ask) : ArgumentFor(ask)) is { } why) return Said(400, why);
        (var answer, ask) = Piece(ask);
        if (answer is not null) return answer;
        var isChanging = IsLocking && (IsWrite(ask) || IsMove(ask) || IsRemoval(ask) || ask.Url.AbsolutePath.EndsWith("/create_folder_v2", StringComparison.Ordinal));
        if (isChanging && Interlocked.Increment(ref changing) > 1)
        {
            Interlocked.Decrement(ref changing);
            return Said(429, "{\"error\":{\"reason\":{\".tag\":\"too_many_write_operations\"},\"retry_after\":1}}");
        }
        try
        {
            return await Reach(ask, host, cancel);
        }
        finally
        {
            if (isChanging) Interlocked.Decrement(ref changing);
        }
    }

    private int changing;

    private async Task<HttpReply> Reach(HttpAsk ask, string host, CancellationToken cancel)
    {
        if (IsList(ask)) Pages++;
        if (IsWrite(ask) && ask.Body is { } body) hashes[Hash(body)] = QuickXor.Of(body);
        var headers = new Dictionary<string, string>(ask.Headers, StringComparer.OrdinalIgnoreCase);
        if (host != Lift) headers["Authorization"] = "Bearer T1";
        var reply = await web.Send(ask with { Url = Percent.Exact(home + ask.Url.OriginalString[host.Length..])!, Headers = headers }, cancel);
        // 慢一点，几个一起写的才碰得上。
        if (IsLocking) await Task.Delay(2, cancel);
        reply = Back(reply, IsRead(ask), IsWork && IsList(ask) || IsMute && ask.Method == "GET" && ask.Url.AbsolutePath.EndsWith("/children", StringComparison.Ordinal));
        if (IsOne && reply.IsDone && ask.Url.AbsolutePath.EndsWith("/createUploadSession", StringComparison.Ordinal))
        {
            // 照编号开的，没写明是替换，就是撞了不收。
            lock (pieces) lifts[new Uri(JsonNode.Parse(reply.Body)!["uploadUrl"]!.GetValue<string>()).AbsolutePath] = ask.Url.AbsolutePath.Contains(":/") || ask.Body!.Text().Contains("\"@microsoft.graph.conflictBehavior\":\"replace\"");
        }
        return reply;
    }

    // 和文档一样挑剔

    /// <summary>OneDrive 不收的名字，建文件夹、改名都不收。</summary>
    private static string? NamesFor(HttpAsk ask)
    {
        if (ask.Method is not ("POST" or "PATCH") || ask.Url.Host != new Uri(Graph).Host || ask.Url.AbsolutePath.EndsWith("/createUploadSession", StringComparison.Ordinal)) return null;
        return JsonNode.Parse(ask.Body!)!["name"]?.GetValue<string>() is { } name && (name.Contains('/') || OneDriveNames.Problem(name) is not null) ? "{\"error\":{\"code\":\"invalidRequest\"}}" : null;
    }

    private static readonly Dictionary<string, string> Fields = new()
    {
        ["upload"] = "path mode autorename client_modified mute property_groups strict_conflict content_hash", ["download"] = "path rev", ["get_metadata"] = "path include_deleted",
        ["list_folder"] = "path recursive include_deleted include_mounted_folders include_non_downloadable_files limit", ["continue"] = "cursor", ["longpoll"] = "cursor timeout",
        ["delete_v2"] = "path parent_rev", ["move_v2"] = "from_path to_path allow_shared_folder autorename allow_ownership_transfer", ["create_folder_v2"] = "path autorename",
        ["start"] = "close session_type content_hash", ["append_v2"] = "cursor close content_hash", ["finish"] = "cursor commit content_hash",
    };

    /// <summary>Dropbox 的参数：字段要认识，类型要对，写在头里的只能是 ASCII，最外面写成空的。</summary>
    private static string? ArgumentFor(HttpAsk ask)
    {
        if (!ask.Url.Host.EndsWith("dropboxapi.com", StringComparison.Ordinal)) return null;
        var (isContent, what) = (ask.Url.Host.StartsWith("content", StringComparison.Ordinal), ask.Url.AbsolutePath[(ask.Url.AbsolutePath.LastIndexOf('/') + 1)..]);
        if (ask.Header("Content-Type") != (!isContent ? "application/json" : what == "download" ? null : "application/octet-stream")) return $"Content-Type 不对：{ask.Header("Content-Type")}";
        var text = isContent ? ask.Header("Dropbox-API-Arg")! : ask.Body!.Text();
        if (isContent && text.Any(one => one >= 0x7f)) return "Dropbox-API-Arg 里只能是 ASCII";
        var argument = JsonNode.Parse(text)!.AsObject();
        if (Odd(argument, what) is { } odd) return odd;
        if (argument["commit"] is { } commit && Odd(commit.AsObject(), "upload") is { } inner) return inner;
        if (argument["path"]?.GetValue<string>() == "/") return "path: 最外面要写成空的";
        return what == "longpoll" && (argument["cursor"] is null || argument["timeout"]?.GetValue<int>() is < 30 or > 480) ? "longpoll 的参数不对" : null;

        static string? Odd(JsonObject argument, string what) => argument.Select(one => one.Key).FirstOrDefault(name => !Fields[what].Split(' ').Contains(name)) is { } name ? $"{what} 没有 {name}" : null;
    }

    // 大的一片一片传：假的只收整个的，在这里攒齐了再交

    private readonly Dictionary<string, MemoryStream> pieces = [];

    /// <summary>OneDrive 开着的会话，和撞了同名的收不收。</summary>
    private readonly Dictionary<string, bool> lifts = [];

    /// <summary>不是一整个的，回对面该怎么说；齐了的合成一个，接着往下走。</summary>
    private (HttpReply? Answer, HttpAsk Ask) Piece(HttpAsk ask)
    {
        lock (pieces) return IsOne ? Slice(ask) : Session(ask);
    }

    private (HttpReply?, HttpAsk) Slice(HttpAsk ask)
    {
        if (ask.Url.Host != new Uri(Lift).Host) return (null, ask);
        var id = ask.Url.AbsolutePath;
        // 交完了的、没开过的，都是没有。
        if (!lifts.TryGetValue(id, out var isTaking)) return (Said(404, "{\"error\":{\"code\":\"itemNotFound\"}}"), ask);
        if (ask.Method == "GET") return (Said(200, $"{{\"nextExpectedRanges\":[\"{pieces.GetValueOrDefault(id)?.Length ?? 0}-\"]}}"), ask);
        var (from, to, all) = ask.Header("Content-Range")!.Split(' ', '-', '/') is [_, var a, var b, var c] ? (int.Parse(a), int.Parse(b), int.Parse(c)) : default;
        if (from == 0 && to + 1 == all) return Whole(ask);
        if ((to - from + 1) % (320 * 1024) != 0 && to + 1 != all || ask.Body!.Length != to - from + 1) return (new HttpReply(400), ask);
        if (!pieces.TryGetValue(id, out var piece)) pieces[id] = piece = new MemoryStream();
        if (from != piece.Length) return (new HttpReply(416), ask);
        piece.Write(ask.Body);
        if (piece.Length < all) return (Said(202, $"{{\"nextExpectedRanges\":[\"{piece.Length}-\"]}}"), ask);
        pieces.Remove(id);
        return Whole(ask with { Body = piece.ToArray(), Headers = HttpAsk.Table(("Content-Range", $"bytes 0-{all - 1}/{all}")) });

        (HttpReply?, HttpAsk) Whole(HttpAsk whole)
        {
            lifts.Remove(id);
            return (isTaking ? null : Said(409, "{\"error\":{\"code\":\"nameAlreadyExists\"}}"), whole);
        }
    }

    private (HttpReply?, HttpAsk) Session(HttpAsk ask)
    {
        const string home = "/2/files/upload_session/";
        if (!ask.Url.AbsolutePath.StartsWith(home, StringComparison.Ordinal)) return (null, ask);
        var about = JsonNode.Parse(ask.Header("Dropbox-API-Arg")!)!;
        if (ask.Url.AbsolutePath == home + "start")
        {
            var id = $"s{pieces.Count + 1}";
            (pieces[id] = new MemoryStream()).Write(ask.Body!);
            return (Said(200, $"{{\"session_id\":\"{id}\"}}"), ask);
        }
        var data = pieces[about["cursor"]!["session_id"]!.GetValue<string>()];
        if (about["cursor"]!["offset"]!.GetValue<long>() != data.Length)
        {
            return (Said(409, $"{{\"error\":{{\".tag\":\"incorrect_offset\",\"correct_offset\":{data.Length}}}}}"), ask);
        }
        data.Write(ask.Body!);
        if (ask.Url.AbsolutePath == home + "append_v2") return (Said(200, "null"), ask);
        var headers = new Dictionary<string, string>(ask.Headers) { ["Dropbox-API-Arg"] = about["commit"]!.ToJsonString() };
        return (null, ask with { Url = new Uri(ask.Url, "/2/files/upload"), Headers = headers, Body = data.ToArray() });
    }

    private static HttpReply Said(int status, string body) => new(status, HttpAsk.Table(), body.Bytes());

    private static string Hash(byte[] data) => Convert.ToBase64String(SHA256.HashData(data).AsSpan(0, 20));

    private HttpReply Back(HttpReply reply, bool isContent, bool isPlain)
    {
        if (isContent || !IsOne) return reply;
        var text = reply.Body.Text().Replace($"{home}/up/", $"{Lift}/up/").Replace(home, Graph);
        text = Quick().Replace(text, match => $"\"quickXorHash\":\"{hashes.GetValueOrDefault(match.Groups[1].Value, match.Groups[1].Value)}\"");
        if (isPlain) text = ContentTag().Replace(text, "");
        var headers = reply.Headers.ToDictionary(one => one.Key, one => one.Value.Replace(home, Graph), StringComparer.OrdinalIgnoreCase);
        headers.Remove("Content-Length");
        return reply with { Headers = headers, Body = text.Bytes() };
    }

    [GeneratedRegex("\"quickXorHash\":\"([^\"]*)\"")]
    private static partial Regex Quick();

    [GeneratedRegex("\"cTag\":\"(\\\\.|[^\"\\\\])*\",?")]
    private static partial Regex ContentTag();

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

    private JsonNode Raw(string method, string path, byte[] body)
    {
        hashes[Hash(body)] = QuickXor.Of(body);
        return JsonNode.Parse(Whole(Call(method, home + path, new ByteArrayContent(body))))!;
    }

    private void Load(string path, byte[] body, string mode = "overwrite") =>
        Whole(Call("POST", $"{home}/2/files/upload", new ByteArrayContent(body), ("Dropbox-API-Arg", $"{{\"path\":{Json.Quote(path, isPlain: true)},\"mode\":\"{mode}\"}}")));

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
    public HttpReply About(string path) => Back(Said(200, Item(path)!.ToJsonString()), isContent: false, isPlain: false);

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

    /// <summary>挪地方、改名，文件夹也行（Dropbox 的假服务只会挪文件）。</summary>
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

    /// <summary>OneDrive 里要同步的那一夹里有哪些文件夹。</summary>
    public List<string> Folders
    {
        get
        {
            var (all, left) = (new List<string>(), new Queue<(string Id, string Path)>([(Folder, "")]));
            while (left.TryDequeue(out var at))
            {
                foreach (var one in Raw("GET", $"/v1.0/me/drive/items/{at.Id}/children")!["value"]!.AsArray().Where(one => one!["folder"] is not null))
                {
                    all.Add(Paths.Join(at.Path, one!["name"]!.GetValue<string>()));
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
    public string? Outside(string path) => Item(path, Other)?["id"]!.GetValue<string>() is { } id ? Whole(Call("GET", $"{home}/v1.0/me/drive/items/{id}/content", null)).Text() : null;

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
                foreach (var one in Raw("GET", $"/v1.0/me/drive/items/{folder.Id}/children")!["value"]!.AsArray())
                {
                    var (id, path) = (one!["id"]!.GetValue<string>(), Paths.Join(folder.Path, one["name"]!.GetValue<string>()));
                    if (one["folder"] is not null) folders.Enqueue((id, path));
                    else all.Add((path, one["cTag"]!.GetValue<string>(), () => Whole(Call("GET", $"{home}/v1.0/me/drive/items/{id}/content", null))));
                }
            }
            return all;
        }
        var page = Raw("POST", "/2/files/list_folder", new JsonObject { ["path"] = "/笔记", ["recursive"] = true })!;
        var found = new Dictionary<string, JsonNode>();
        while (true)
        {
            foreach (var one in page["entries"]!.AsArray()) if (one![".tag"]!.GetValue<string>() == "file") found[one["path_lower"]!.GetValue<string>()] = one;
            if (!page["has_more"]!.GetValue<bool>()) break;
            page = Raw("POST", "/2/files/list_folder/continue", new JsonObject { ["cursor"] = page["cursor"]!.GetValue<string>() })!;
        }
        foreach (var one in found.Values)
        {
            var path = one["path_display"]!.GetValue<string>();
            all.Add((path["/笔记/".Length..], one["rev"]!.GetValue<string>(), () => Whole(Call("POST", $"{home}/2/files/download", null, ("Dropbox-API-Arg", $"{{\"path\":{Json.Quote(path, isPlain: true)}}}")))));
        }
        return all;
    }

    public IReadOnlyDictionary<string, string> All
    {
        get
        {
            var all = Paths.Table<string>();
            foreach (var (path, tag, read) in Everything().Where(one => !Skipped.HidesPath(one.Path))) all[path] = all.ContainsKey(path) ? "两个名字看起来一样" : texts.GetOrAdd(tag, _ => read().Text());
            return all;
        }
    }

    /// <summary>原样的内容。</summary>
    public Dictionary<string, byte[]> Files => Everything().Where(one => !Skipped.HidesPath(one.Path)).ToDictionary(one => one.Path, one => one.Read());

    /// <summary>点开头的，是试本领、改大小写留下的。</summary>
    public List<string> Leftovers => [.. Everything().Select(one => one.Path).Where(Skipped.HidesPath)];
}
