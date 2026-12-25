using System.Text;
using System.Text.Json.Nodes;

namespace Markio;

// MARK: - `/api/v1/*` 自建服务端公开与访客问答接口数据模型及客户端（对齐 `服务端接口.md` 与 `api.json`）

public sealed class ServerApiError(int status, string code, string message) : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
    public bool IsChanged => Status == 412 || Code == "changed";
    public bool IsNotFound => Status == 404;
}

public sealed record ServerSiteInfo(
    int Api,
    string Version,
    string Name,
    string Address,
    bool TakesQuestions,
    bool Answers,
    int Waiting,
    bool WeChat = false,
    string? Etag = null);

public sealed record ServerBookSummary(
    string Folder,
    string Name,
    int Color,
    int Docs,
    bool IsPublic,
    string? Url,
    bool Auto,
    bool Few,
    int Articles,
    int Changes);

public sealed record ServerBookNoteItem(
    string Path,
    string Title,
    string? Group,
    string State,
    bool IsPublic,
    string? Url)
{
    public bool CanSelectForPublish => State is not ("draft" or "broken" or "gone");

    public string StateLabel => State switch
    {
        "same" => "已公开",
        "changed" => "改过待更新",
        "fresh" => "新写未公开",
        "held" => "不公开",
        "draft" => "草稿",
        "broken" => "编码异常",
        "gone" => "库里已删",
        "torn" => "待修复",
        _ => State,
    };
}

public sealed record ServerLostLink(string Title, int Count);

public sealed record ServerPublicFile(string Path, long Size);

public sealed record ServerBookDetail(
    ServerBookSummary Summary,
    IReadOnlyList<ServerBookNoteItem> Notes,
    IReadOnlyList<ServerLostLink> Lost,
    int Pictures,
    IReadOnlyList<ServerPublicFile> Files,
    string? Etag = null);

public sealed record ServerNoteDetail(
    string Path,
    string Title,
    string? Group,
    string State,
    bool IsPublic,
    string? Url,
    string Folder,
    bool Few,
    string? Etag = null);

public sealed record ServerQuestionMessage(bool Mine, string Text, string Time);

public sealed record ServerQuestionItem(
    string Id,
    string Question,
    string State,
    string Updated,
    int Count,
    string? Doc,
    ServerQuestionMessage Last)
{
    public string StateLabel => State switch
    {
        "waiting" => "等着回",
        "answered" => "已回复",
        "solved" => "已解决",
        "spam" => "垃圾",
        _ => State,
    };
}

public sealed record ServerQuestionsPage(
    int Waiting,
    bool More,
    IReadOnlyList<ServerQuestionItem> Questions,
    string? Etag = null);

public sealed record ServerQuestionThread(
    string Id,
    string Question,
    string State,
    string Updated,
    int Count,
    string? Doc,
    IReadOnlyList<ServerQuestionMessage> Messages,
    string? Etag = null);

public sealed record ServerQuestionRef(
    string Title,
    string? Section,
    string Url,
    string Path,
    string Text,
    string Link);

public sealed record ServerGapItem(
    string Question,
    int Count,
    string Last,
    string? Doc);

internal sealed class ServerApiClient(string rawSiteBase, string rawBelow, ServerApiClient.AuthStyle auth, ITransport transport)
{
    public abstract record AuthStyle
    {
        private AuthStyle() { }
        public sealed record Bearer(string Token) : AuthStyle;
        public sealed record Basic(string User, string Password) : AuthStyle;
        public sealed record None : AuthStyle { public static readonly None It = new(); }
    }

    private sealed record CachedEntry(string Etag, byte[] Body);

    public string SiteBase { get; } = rawSiteBase.Trim().TrimEnd('/');
    public string Below { get; } = rawBelow.Trim('/');
    private readonly Lock gate = new();
    private readonly Dictionary<string, CachedEntry> cache = new(StringComparer.Ordinal);

    public string ServerPath(string localPath)
    {
        var clean = localPath.Trim('/');
        if (Below.Length == 0) return clean;
        return clean.Length == 0 ? Below : $"{Below}/{clean}";
    }

    public string ServerFolder(string localFolder)
    {
        var clean = localFolder.Trim('/');
        if (Below.Length == 0) return clean;
        if (clean.Length == 0)
        {
            var s0 = Below.IndexOf('/');
            return s0 >= 0 ? Below[..s0] : Below;
        }
        var joined = $"{Below}/{clean}";
        var s1 = joined.IndexOf('/');
        return s1 >= 0 ? joined[..s1] : joined;
    }

    private void PutCache(string subpath, string? etag, byte[] body)
    {
        if (string.IsNullOrEmpty(etag)) return;
        lock (gate) cache[subpath] = new CachedEntry(etag, body);
    }

    private CachedEntry? GetCache(string subpath)
    {
        lock (gate) return cache.GetValueOrDefault(subpath);
    }

    private void ClearCache(string subpath)
    {
        lock (gate) cache.Remove(subpath);
    }

    private HttpAsk MakeAsk(
        string method,
        string apiSubpath,
        JsonObject? jsonBody = null,
        string? ifNoneMatch = null,
        string? ifMatch = null)
    {
        if (!Uri.TryCreate($"{SiteBase}/api/v1{apiSubpath}", UriKind.Absolute, out var url))
            throw new ServerApiError(400, "bad_url", "服务端接口地址无效");

        var headers = HttpAsk.Table(("Accept", "application/json"));
        switch (auth)
        {
            case AuthStyle.Bearer(var tok) when tok.Length > 0:
                headers["Authorization"] = $"Bearer {tok}";
                break;
            case AuthStyle.Basic(var user, var pass):
                headers["Authorization"] = $"Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{pass}"))}";
                break;
        }
        if (!string.IsNullOrEmpty(ifNoneMatch)) headers["If-None-Match"] = ifNoneMatch;
        if (!string.IsNullOrEmpty(ifMatch)) headers["If-Match"] = ifMatch;

        byte[]? body = null;
        if (jsonBody is not null)
        {
            headers["Content-Type"] = "application/json";
            body = Encoding.UTF8.GetBytes(jsonBody.ToJsonString());
        }
        return new HttpAsk(method, url, headers, body) { Patience = TimeSpan.FromSeconds(20) };
    }

    private async Task<(byte[] Data, string? Etag)> SendGet(
        string subpath,
        string? explicitIfNoneMatch,
        string redactedContext,
        CancellationToken cancel)
    {
        var cached = GetCache(subpath);
        var ask = MakeAsk("GET", subpath, ifNoneMatch: explicitIfNoneMatch ?? cached?.Etag);
        var reply = await transport.Send(ask, cancel).ConfigureAwait(false);
        if (reply.Status == 304 && cached is not null)
            return (cached.Body, cached.Etag);
        if (reply.Status != 200)
            throw DecodeError(reply.Status, reply.Body, redactedContext);
        var etag = reply.Header("ETag");
        PutCache(subpath, etag, reply.Body);
        return (reply.Body, etag);
    }

    public async Task<ServerSiteInfo?> ProbeSite(string? explicitIfNoneMatch = null, CancellationToken cancel = default)
    {
        const string subpath = "/site";
        var cached = GetCache(subpath);
        var ask = MakeAsk("GET", subpath, ifNoneMatch: explicitIfNoneMatch ?? cached?.Etag);
        var reply = await transport.Send(ask, cancel).ConfigureAwait(false);
        if (reply.Status == 304 && cached is not null)
            return ParseSiteInfo(cached.Body, cached.Etag);
        if (reply.Status == 404) return null;
        if (reply.Status != 200)
            throw DecodeError(reply.Status, reply.Body, "网站信息");
        var etag = reply.Header("ETag");
        var parsed = ParseSiteInfo(reply.Body, etag);
        if (parsed is null) return null;
        PutCache(subpath, etag, reply.Body);
        return parsed;
    }

    public async Task<(IReadOnlyList<ServerBookSummary> Books, string? Etag)> ListBooks(string? explicitIfNoneMatch = null, CancellationToken cancel = default)
    {
        var (data, etag) = await SendGet("/books", explicitIfNoneMatch, "文集列表", cancel).ConfigureAwait(false);
        if (ParseObject(data) is not { } obj || obj["books"] is not JsonArray arr)
            throw new ServerApiError(500, "bad_reply", "文集列表格式不可识别");
        return ([.. arr.OfType<JsonObject>().Select(ParseBookSummary).OfType<ServerBookSummary>()], etag);
    }

    public async Task<ServerBookDetail> GetBook(string folder, string? explicitIfNoneMatch = null, CancellationToken cancel = default)
    {
        var subpath = $"/book?folder={EncodeQuery(folder)}";
        var (data, etag) = await SendGet(subpath, explicitIfNoneMatch, "文集详情", cancel).ConfigureAwait(false);
        return ParseBookDetail(data, etag);
    }

    public async Task<ServerBookDetail> PutBook(
        string folder,
        IReadOnlyList<string>? docs = null,
        bool? auto = null,
        bool? few = null,
        string? ifMatch = null,
        CancellationToken cancel = default)
    {
        var subpath = $"/book?folder={EncodeQuery(folder)}";
        var payload = new JsonObject();
        if (docs is not null) payload["docs"] = new JsonArray([.. docs.Select(d => JsonValue.Create(d))]);
        if (auto is { } a) payload["auto"] = a;
        if (few is { } f) payload["few"] = f;

        var reply = await transport.Send(MakeAsk("PUT", subpath, payload, ifMatch: ifMatch), cancel).ConfigureAwait(false);
        if (reply.Status == 412) ClearCache(subpath);
        if (reply.Status != 200) throw DecodeError(reply.Status, reply.Body, "公开文集");
        var etag = reply.Header("ETag");
        PutCache(subpath, etag, reply.Body);
        return ParseBookDetail(reply.Body, etag);
    }

    public async Task DeleteBook(string folder, string? ifMatch = null, bool ignoreNotFoundOnRetry = false, CancellationToken cancel = default)
    {
        var subpath = $"/book?folder={EncodeQuery(folder)}";
        var reply = await transport.Send(MakeAsk("DELETE", subpath, ifMatch: ifMatch), cancel).ConfigureAwait(false);
        ClearCache(subpath);
        if (reply.Status == 204 || (ignoreNotFoundOnRetry && reply.Status == 404)) return;
        throw DecodeError(reply.Status, reply.Body, "取消公开文集");
    }

    public async Task<ServerNoteDetail> GetNote(string path, string? explicitIfNoneMatch = null, CancellationToken cancel = default)
    {
        var subpath = $"/note?path={EncodeQuery(path)}";
        var (data, etag) = await SendGet(subpath, explicitIfNoneMatch, "文章公开状态", cancel).ConfigureAwait(false);
        return ParseNoteDetail(data, etag);
    }

    public async Task<ServerNoteDetail> PutNote(string path, bool? few = null, string? ifMatch = null, CancellationToken cancel = default)
    {
        var subpath = $"/note?path={EncodeQuery(path)}";
        JsonObject? payload = few is { } f ? new JsonObject { ["few"] = f } : null;
        var reply = await transport.Send(MakeAsk("PUT", subpath, payload, ifMatch: ifMatch), cancel).ConfigureAwait(false);
        if (reply.Status == 412) ClearCache(subpath);
        if (reply.Status != 200) throw DecodeError(reply.Status, reply.Body, "公开单篇文章");
        var etag = reply.Header("ETag");
        PutCache(subpath, etag, reply.Body);
        return ParseNoteDetail(reply.Body, etag);
    }

    public async Task<ServerNoteDetail> DeleteNote(string path, string? ifMatch = null, CancellationToken cancel = default)
    {
        var subpath = $"/note?path={EncodeQuery(path)}";
        var reply = await transport.Send(MakeAsk("DELETE", subpath, ifMatch: ifMatch), cancel).ConfigureAwait(false);
        if (reply.Status == 412) ClearCache(subpath);
        if (reply.Status != 200) throw DecodeError(reply.Status, reply.Body, "收回公开文章");
        var etag = reply.Header("ETag");
        PutCache(subpath, etag, reply.Body);
        return ParseNoteDetail(reply.Body, etag);
    }

    public async Task<ServerQuestionsPage> ListQuestions(string? state = null, string? explicitIfNoneMatch = null, CancellationToken cancel = default)
    {
        var subpath = !string.IsNullOrEmpty(state) ? $"/questions?state={EncodeQuery(state)}" : "/questions";
        var (data, etag) = await SendGet(subpath, explicitIfNoneMatch, "访客问题列表", cancel).ConfigureAwait(false);
        if (ParseObject(data) is not { } obj)
            throw new ServerApiError(500, "bad_reply", "问题列表格式不可识别");
        var arr = obj["questions"] as JsonArray ?? [];
        var items = new List<ServerQuestionItem>();
        foreach (var q in arr.OfType<JsonObject>())
        {
            if (q["id"]?.GetValue<string>() is not { } id ||
                q["question"]?.GetValue<string>() is not { } question ||
                q["last"] is not JsonObject lastObj ||
                ParseMessage(lastObj) is not { } lastMsg)
            {
                continue;
            }
            items.Add(new ServerQuestionItem(
                id,
                question,
                q["state"]?.GetValue<string>() ?? "waiting",
                q["updated"]?.GetValue<string>() ?? "",
                q["count"]?.GetValue<int>() ?? 1,
                q["doc"]?.GetValue<string>(),
                lastMsg));
        }
        return new ServerQuestionsPage(
            obj["waiting"]?.GetValue<int>() ?? 0,
            obj["more"]?.GetValue<bool>() == true,
            items,
            etag);
    }

    public async Task<ServerQuestionThread> GetQuestion(string id, string? explicitIfNoneMatch = null, CancellationToken cancel = default)
    {
        var subpath = $"/questions/{Uri.EscapeDataString(id)}";
        var (data, etag) = await SendGet(subpath, explicitIfNoneMatch, "访客提问详情", cancel).ConfigureAwait(false);
        return ParseQuestionThread(data, etag);
    }

    public async Task<IReadOnlyList<ServerQuestionRef>> GetQuestionRefs(string id, string? explicitIfNoneMatch = null, CancellationToken cancel = default)
    {
        var subpath = $"/questions/{Uri.EscapeDataString(id)}/refs";
        var (data, _) = await SendGet(subpath, explicitIfNoneMatch, "候选引用段落", cancel).ConfigureAwait(false);
        if (ParseObject(data) is not { } obj || obj["refs"] is not JsonArray arr) return [];
        var list = new List<ServerQuestionRef>();
        foreach (var r in arr.OfType<JsonObject>())
        {
            if (r["title"]?.GetValue<string>() is not { } title ||
                r["path"]?.GetValue<string>() is not { } path ||
                r["link"]?.GetValue<string>() is not { } link)
            {
                continue;
            }
            list.Add(new ServerQuestionRef(
                title,
                r["section"]?.GetValue<string>(),
                r["url"]?.GetValue<string>() ?? "",
                path,
                r["text"]?.GetValue<string>() ?? "",
                link));
        }
        return list;
    }

    public async Task<ServerQuestionThread> ReplyQuestion(string id, string text, string? ifMatch = null, CancellationToken cancel = default)
    {
        var threadSubpath = $"/questions/{Uri.EscapeDataString(id)}";
        var payload = new JsonObject { ["text"] = text };
        var reply = await transport.Send(MakeAsk("POST", $"{threadSubpath}/messages", payload, ifMatch: ifMatch), cancel).ConfigureAwait(false);
        if (reply.Status == 412) ClearCache(threadSubpath);
        if (reply.Status != 200) throw DecodeError(reply.Status, reply.Body, "回复访客提问");
        var etag = reply.Header("ETag");
        PutCache(threadSubpath, etag, reply.Body);
        return ParseQuestionThread(reply.Body, etag);
    }

    public async Task<ServerQuestionThread> SetQuestionState(string id, string state, string? ifMatch = null, CancellationToken cancel = default)
    {
        var subpath = $"/questions/{Uri.EscapeDataString(id)}";
        var payload = new JsonObject { ["state"] = state };
        var reply = await transport.Send(MakeAsk("PUT", subpath, payload, ifMatch: ifMatch), cancel).ConfigureAwait(false);
        if (reply.Status == 412) ClearCache(subpath);
        if (reply.Status != 200) throw DecodeError(reply.Status, reply.Body, "更新问题状态");
        var etag = reply.Header("ETag");
        PutCache(subpath, etag, reply.Body);
        return ParseQuestionThread(reply.Body, etag);
    }

    public async Task<IReadOnlyList<ServerGapItem>> ListGaps(string? explicitIfNoneMatch = null, CancellationToken cancel = default)
    {
        var (data, _) = await SendGet("/gaps", explicitIfNoneMatch, "未覆盖提问列表", cancel).ConfigureAwait(false);
        if (ParseObject(data) is not { } obj || obj["gaps"] is not JsonArray arr) return [];
        var list = new List<ServerGapItem>();
        foreach (var g in arr.OfType<JsonObject>())
        {
            if (g["question"]?.GetValue<string>() is not { } question) continue;
            list.Add(new ServerGapItem(
                question,
                g["count"]?.GetValue<int>() ?? 1,
                g["last"]?.GetValue<string>() ?? "",
                g["doc"]?.GetValue<string>()));
        }
        return list;
    }

    public async Task DeleteGap(string question, bool ignoreNotFoundOnRetry = false, CancellationToken cancel = default)
    {
        var subpath = $"/gaps?question={EncodeQuery(question)}";
        var reply = await transport.Send(MakeAsk("DELETE", subpath), cancel).ConfigureAwait(false);
        ClearCache("/gaps");
        if (reply.Status == 204 || (ignoreNotFoundOnRetry && reply.Status == 404)) return;
        throw DecodeError(reply.Status, reply.Body, "忽略未覆盖提问");
    }

    private static string EncodeQuery(string value) =>
        Uri.EscapeDataString(value).Replace("%2F", "/", StringComparison.OrdinalIgnoreCase);

    private static JsonObject? ParseObject(byte[] data)
    {
        if (data.Length == 0) return null;
        try { return JsonNode.Parse(Encoding.UTF8.GetString(data)) as JsonObject; }
        catch { return null; }
    }

    private static ServerApiError DecodeError(int status, byte[] body, string redactedContext)
    {
        if (ParseObject(body)?["error"] is JsonObject errObj &&
            errObj["code"]?.GetValue<string>() is { } code &&
            errObj["message"]?.GetValue<string>() is { } msg)
        {
            return new ServerApiError(status, code, msg);
        }
        return status switch
        {
            401 => new ServerApiError(401, "unauthorized", "设备密码不对，或者已经收回"),
            404 => new ServerApiError(404, "not_found", $"没有找到{redactedContext}"),
            412 => new ServerApiError(412, "changed", "别处刚改过，先拿新的再改"),
            429 => new ServerApiError(429, "slow_down", "请求太频繁，稍后再试"),
            _ => new ServerApiError(status, "failed", $"{redactedContext}失败（{status}）"),
        };
    }

    private static ServerSiteInfo? ParseSiteInfo(byte[] data, string? etag)
    {
        if (ParseObject(data) is not { } obj ||
            obj["api"]?.GetValue<int>() is not { } api ||
            obj["name"]?.GetValue<string>() is not { } name ||
            obj["address"]?.GetValue<string>() is not { } address)
        {
            return null;
        }
        return new ServerSiteInfo(
            api,
            obj["version"]?.GetValue<string>() ?? "",
            name,
            address,
            obj["takesQuestions"]?.GetValue<bool>() == true,
            obj["answers"]?.GetValue<bool>() == true,
            obj["waiting"]?.GetValue<int>() ?? 0,
            obj["wechat"]?.GetValue<bool>() == true,
            etag);
    }

    private static ServerBookSummary? ParseBookSummary(JsonObject obj)
    {
        if (obj["folder"]?.GetValue<string>() is not { } folder ||
            obj["name"]?.GetValue<string>() is not { } name)
        {
            return null;
        }
        return new ServerBookSummary(
            folder,
            name,
            obj["color"]?.GetValue<int>() ?? 0,
            obj["docs"]?.GetValue<int>() ?? 0,
            obj["public"]?.GetValue<bool>() == true,
            obj["url"]?.GetValue<string>(),
            obj["auto"]?.GetValue<bool>() == true,
            obj["few"]?.GetValue<bool>() == true,
            obj["articles"]?.GetValue<int>() ?? 0,
            obj["changes"]?.GetValue<int>() ?? 0);
    }

    private static ServerBookDetail ParseBookDetail(byte[] data, string? etag)
    {
        if (ParseObject(data) is not { } obj || ParseBookSummary(obj) is not { } summary)
            throw new ServerApiError(500, "bad_reply", "文集详情格式不可识别");

        var notes = (obj["notes"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Select(n => n["path"]?.GetValue<string>() is { } p && n["title"]?.GetValue<string>() is { } t
                ? new ServerBookNoteItem(p, t, n["group"]?.GetValue<string>(), n["state"]?.GetValue<string>() ?? "", n["public"]?.GetValue<bool>() == true, n["url"]?.GetValue<string>())
                : null)
            .OfType<ServerBookNoteItem>()
            .ToList();

        var lost = (obj["lost"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Select(l => l["title"]?.GetValue<string>() is { } t ? new ServerLostLink(t, l["count"]?.GetValue<int>() ?? 0) : null)
            .OfType<ServerLostLink>()
            .ToList();

        var files = (obj["files"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Select(f => f["path"]?.GetValue<string>() is { } p ? new ServerPublicFile(p, f["size"]?.GetValue<long>() ?? 0L) : null)
            .OfType<ServerPublicFile>()
            .ToList();

        return new ServerBookDetail(summary, notes, lost, obj["pictures"]?.GetValue<int>() ?? 0, files, etag);
    }

    private static ServerNoteDetail ParseNoteDetail(byte[] data, string? etag)
    {
        if (ParseObject(data) is not { } obj ||
            obj["path"]?.GetValue<string>() is not { } path ||
            obj["title"]?.GetValue<string>() is not { } title)
        {
            throw new ServerApiError(500, "bad_reply", "单篇状态格式不可识别");
        }
        return new ServerNoteDetail(
            path,
            title,
            obj["group"]?.GetValue<string>(),
            obj["state"]?.GetValue<string>() ?? "",
            obj["public"]?.GetValue<bool>() == true,
            obj["url"]?.GetValue<string>(),
            obj["folder"]?.GetValue<string>() ?? "",
            obj["few"]?.GetValue<bool>() == true,
            etag);
    }

    private static ServerQuestionMessage? ParseMessage(JsonObject obj) =>
        obj["text"]?.GetValue<string>() is { } text
            ? new ServerQuestionMessage(obj["mine"]?.GetValue<bool>() == true, text, obj["time"]?.GetValue<string>() ?? "")
            : null;

    private static ServerQuestionThread ParseQuestionThread(byte[] data, string? etag)
    {
        if (ParseObject(data) is not { } obj ||
            obj["id"]?.GetValue<string>() is not { } id ||
            obj["question"]?.GetValue<string>() is not { } question)
        {
            throw new ServerApiError(500, "bad_reply", "问题对话格式不可识别");
        }
        var msgs = (obj["messages"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Select(ParseMessage)
            .OfType<ServerQuestionMessage>()
            .ToList();
        return new ServerQuestionThread(
            id,
            question,
            obj["state"]?.GetValue<string>() ?? "waiting",
            obj["updated"]?.GetValue<string>() ?? "",
            obj["count"]?.GetValue<int>() ?? msgs.Count,
            obj["doc"]?.GetValue<string>(),
            msgs,
            etag);
    }
}
