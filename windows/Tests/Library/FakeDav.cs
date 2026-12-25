using System.Text;

namespace Markio.Tests.Library;

/// <summary>进程里的 WebDAV 服务器。脾气可以调：认不认版本条件、给不给标记、能不能换名字。</summary>
internal sealed class FakeDav(FakeDav.Manner? given = null, Func<DateTimeOffset>? now = null) : ILooseServer
{
    public sealed record Manner
    {
        public Func<int, byte[], string?>? Tag { get; init; } = (version, _) => $"\"v{version}\"";
        public bool GuardsPut { get; init; } = true;
        public bool GuardsDelete { get; init; } = true;
        public bool GuardsMove { get; init; } = true;
        public bool CanMove { get; init; } = true;
        public bool HonorsOverwrite { get; init; } = true;

        /// <summary>直接往原来的文件里写，断了就剩前半截。</summary>
        public bool Tears { get; init; }
        public bool TellsTag { get; init; } = true;

        /// <summary>对着条件一律说不行。</summary>
        public bool HatesConditions { get; init; }
        public bool IsAbsolute { get; init; }
        public string Prefix { get; init; } = "/dav/笔记";
    }

    private sealed record Stored(byte[] Data, int Version, DateTimeOffset Modified);

    public const string Address = "https://nas.example/dav/%E7%AC%94%E8%AE%B0/";

    private readonly Lock gate = new();
    private readonly SortedDictionary<string, Stored> stored = new(StringComparer.Ordinal);
    private readonly SortedSet<string> folders = new(StringComparer.Ordinal) { "" };
    private readonly List<HttpAsk> seen = [];
    private int next;

    public Manner Mood { get; set; } = given ?? new Manner();
    public string Password { get; set; } = "密码";
    public Func<HttpAsk, Fault?>? Plan { get; set; }

    public WebDav Remote(ITransport? transport = null, int width = 4, string address = Address) => new(new Uri(address), "小陈", "密码", transport ?? this, width);

    public IRemote Over(ITransport transport) => Remote(transport, width: 1);

    public bool IsList(HttpAsk ask) => ask.Method == "PROPFIND";

    public IReadOnlyList<HttpAsk> Requests
    {
        get
        {
            lock (gate) return [.. seen];
        }
    }

    public void ForgetRequests()
    {
        lock (gate) seen.Clear();
    }

    public IReadOnlyDictionary<string, string> All
    {
        get
        {
            lock (gate) return new Dictionary<string, string>(stored.Where(one => !Paths.Name(one.Key).StartsWith('.')).Select(one => KeyValuePair.Create(one.Key, one.Value.Data.Exactly())), Paths.It);
        }
    }

    public List<string> Leftovers
    {
        get
        {
            lock (gate) return [.. stored.Keys.Where(path => Paths.Name(path).StartsWith('.'))];
        }
    }

    /// <summary>别的程序直接在服务器上改。</summary>
    public void Put(string text, string path) => Put(text.Bytes(), path);

    public void Put(byte[] data, string path, DateTimeOffset? modified = null)
    {
        lock (gate)
        {
            stored[path] = new Stored(data, ++next, modified ?? Now());
            for (var folder = Paths.Folder(path); folder.Length > 0; folder = Paths.Folder(folder)) folders.Add(folder);
        }
    }

    public void Delete(string path)
    {
        lock (gate) stored.Remove(path);
    }

    private DateTimeOffset Now() => now?.Invoke() ?? DateTimeOffset.UtcNow;

    // 接请求

    public async Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel)
    {
        Fault? fault;
        lock (gate)
        {
            seen.Add(ask);
            fault = Plan?.Invoke(ask);
        }
        await Task.Yield();
        lock (gate)
        {
            switch (fault)
            {
                case Fault.Lost: throw Fault.Broken();
                case Fault.Silent: throw Fault.Late();
                case Fault.Cut when ask.Method == "PUT":
                    if (PathOf(ask.Url) is { } torn && (Mood.Tears || torn.Contains(".markio-tmp")) && ask.Body is { } body && Allows(ask, torn)) Put(body[..(body.Length / 2)], torn);
                    throw Fault.Broken();
                case Fault.Login: return Fault.Page();
                case Fault.Status(var code): return new HttpReply(code);
                case Fault.HalfList when ask.Method == "PROPFIND":
                    var whole = Answer(ask);
                    return whole with { Body = whole.Body[..(whole.Body.Length * 2 / 3)] };
                case Fault.EmptyList when ask.Method == "PROPFIND" && ask.Header("Depth") == "1":
                    return PathOf(ask.Url) is { } path && folders.Contains(path) ? List([Entry(path, null)]) : Reply(404);
                case Fault.ReplyLost or Fault.Cut:
                    Answer(ask);
                    throw Fault.Broken();
                default: return Answer(ask);
            }
        }
    }

    private string? PathOf(Uri url)
    {
        if (Percent.Decode(url.AbsolutePath) is not { } whole) return null;
        var folder = whole.EndsWith('/') ? whole[..^1] : whole;
        if (folder == Mood.Prefix) return "";
        return folder.StartsWith(Mood.Prefix + "/", StringComparison.Ordinal) ? folder[(Mood.Prefix.Length + 1)..] : null;
    }

    private string? Tag(string path) => stored.GetValueOrDefault(path) is { } file ? Mood.Tag?.Invoke(file.Version, file.Data) : null;

    private HttpReply Reply(int status, byte[]? body = null, params ReadOnlySpan<(string, string?)> headers)
    {
        var table = HttpAsk.Table(("date", HttpDate.Write(Now())), ("content-length", $"{body?.Length ?? 0}"));
        foreach (var (name, value) in headers)
        {
            if (value is not null) table[name] = value;
        }
        return new HttpReply(status, table, body ?? []);
    }

    private bool Allows(HttpAsk ask, string path)
    {
        var isGuarded = ask.Method == "PUT" && Mood.GuardsPut || ask.Method == "DELETE" && Mood.GuardsDelete;
        var isThere = stored.ContainsKey(path);
        if (ask.Header("If-Match") is { } wanted && (Mood.HatesConditions || isGuarded && (!isThere || Tag(path) != wanted || wanted.StartsWith("W/", StringComparison.Ordinal)))) return false;
        return ask.Header("If-None-Match") is null || !Mood.HatesConditions && !(isGuarded && isThere);
    }

    private HttpReply Answer(HttpAsk ask)
    {
        if (ask.Header("Authorization") != "Basic " + Convert.ToBase64String($"小陈:{Password}".Bytes())) return Reply(401, null, ("www-authenticate", "Basic realm=\"nas\""));
        if (PathOf(ask.Url) is not { } path) return Reply(404);
        var file = stored.GetValueOrDefault(path);
        switch (ask.Method)
        {
            case "PROPFIND": return Propfind(path, ask.Header("Depth") ?? "1");
            case "GET":
                return file is null ? Reply(404) : Reply(200, file.Data, ("last-modified", HttpDate.Write(file.Modified)), ("etag", Tag(path)));
            case "PUT":
                if (!folders.Contains(Paths.Folder(path))) return Reply(409);
                if (!Allows(ask, path)) return Reply(412);
                Put(ask.Body ?? [], path);
                return Reply(file is null ? 201 : 204, null, ("etag", Mood.TellsTag ? Tag(path) : null));
            case "DELETE":
                if (file is null && !folders.Contains(path)) return Reply(404);
                if (!Allows(ask, path)) return Reply(412);
                foreach (var inside in stored.Keys.Where(one => one == path || one.StartsWith(path + "/", StringComparison.Ordinal)).ToList()) stored.Remove(inside);
                return Reply(204);
            case "MKCOL":
                return Reply(!folders.Contains(Paths.Folder(path)) ? 409 : folders.Add(path) ? 201 : 405);
            case "MOVE": return Move(path, ask);
            default: return Reply(405);
        }
    }

    private HttpReply Move(string from, HttpAsk ask)
    {
        if (!Mood.CanMove) return Reply(501);
        if (stored.GetValueOrDefault(from) is not { } file) return Reply(404);
        if (Percent.Exact(ask.Header("Destination") ?? "") is not { } url || PathOf(url) is not { } goal) return Reply(502);
        if (ask.Header("If") is { } condition && (Mood.HatesConditions || Mood.GuardsMove && !condition.Contains($"([{Tag(goal) ?? "没有"}])"))) return Reply(412);
        var isNew = !stored.ContainsKey(goal);
        if (!isNew && ask.Header("Overwrite") == "F" && Mood.HonorsOverwrite) return Reply(412);
        stored.Remove(from);
        Put(file.Data, goal);
        return Reply(isNew ? 201 : 204);
    }

    private HttpReply Propfind(string path, string depth)
    {
        if (stored.TryGetValue(path, out var file)) return List([Entry(path, file)]);
        if (!folders.Contains(path)) return Reply(404);
        List<string> entries = [Entry(path, null)];
        if (depth == "1")
        {
            entries.AddRange(folders.Where(one => one.Length > 0 && Paths.Folder(one) == path).Select(one => Entry(one, null)));
            entries.AddRange(stored.Where(one => Paths.Folder(one.Key) == path).Select(one => Entry(one.Key, one.Value)));
        }
        return List(entries);
    }

    private HttpReply List(List<string> entries)
    {
        var xml = $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<D:multistatus xmlns:D=\"DAV:\">{string.Concat(entries)}</D:multistatus>";
        return Reply(207, xml.Bytes(), ("content-type", "application/xml"));
    }

    /// <summary>没有文件的是文件夹。</summary>
    private string Entry(string path, Stored? file)
    {
        var href = (Mood.IsAbsolute ? "https://nas.example" : "") + Percent.Encode($"{Mood.Prefix}/{path}{(file is null && path.Length > 0 ? "/" : "")}");
        var about = new StringBuilder();
        if (file is null) about.Append("<D:resourcetype><D:collection/></D:resourcetype>");
        else
        {
            about.Append($"<D:resourcetype/><D:getcontentlength>{file.Data.Length}</D:getcontentlength><D:getlastmodified>{HttpDate.Write(file.Modified)}</D:getlastmodified>");
            if (Tag(path) is { } tag) about.Append($"<D:getetag>{tag.Replace("\"", "&quot;")}</D:getetag>");
        }
        return $"<D:response><D:href>{href}</D:href><D:propstat><D:prop>{about}</D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>";
    }
}
