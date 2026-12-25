using System.Globalization;
using System.Text.RegularExpressions;

namespace Markio.Tests.Library;

/// <summary>进程里的 S3。每个请求都照收到的样子重新算一遍签名，写法有一点不一致就不认。</summary>
internal sealed partial class FakeS3(FakeS3.Manner? given = null, string prefix = "笔记/a+b &", Func<DateTimeOffset>? now = null) : ILooseServer
{
    public sealed record Manner
    {
        public bool GuardsPut { get; init; } = true;
        public bool GuardsDelete { get; init; } = true;
        public bool TellsTag { get; init; } = true;

        /// <summary>一页最多几条，逼着人翻页。</summary>
        public int Page { get; init; } = 4;

        /// <summary>桶名只能放在主机名里。</summary>
        public bool IsHostOnly { get; init; }
    }

    private sealed record Stored(byte[] Data, int Version, DateTimeOffset Modified)
    {
        public string Tag => $"\"{Version}-{Data.Length}\"";
    }

    public const string Endpoint = "https://s3.example", Bucket = "bi-ji";

    private readonly Lock gate = new();
    private readonly SortedDictionary<string, Stored> stored = new(StringComparer.Ordinal);
    private readonly List<HttpAsk> seen = [];
    private int next;

    public Manner Mood { get; set; } = given ?? new Manner();
    public string Prefix => prefix;
    public string Secret { get; set; } = "钥匙";
    public Func<HttpAsk, Fault?>? Plan { get; set; }

    public S3 Remote(ITransport? transport = null, string bucket = Bucket, string endpoint = Endpoint) =>
        new(new Uri(endpoint), "cn-north-1", bucket, prefix, "AKIDEXAMPLE", "钥匙", transport ?? this);

    public IRemote Over(ITransport transport) => Remote(transport);

    public bool IsList(HttpAsk ask) => IsListing(ask);

    private static bool IsListing(HttpAsk ask) => ask.Method == "GET" && ask.Url.Query.Contains("list-type=2");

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

    /// <summary>不带前面那一段。</summary>
    public IReadOnlyDictionary<string, string> All
    {
        get
        {
            lock (gate)
            {
                return new Dictionary<string, string>(stored.Where(one => one.Key.StartsWith(prefix + "/", StringComparison.Ordinal) && !Paths.Name(one.Key).StartsWith('.'))
                    .Select(one => KeyValuePair.Create(one.Key[(prefix.Length + 1)..], one.Value.Data.Exactly())), Paths.It);
            }
        }
    }

    public void Put(string text, string path) => PutOutside(text, $"{prefix}/{path}");

    /// <summary>桶里别人的东西。</summary>
    public void PutOutside(string text, string key)
    {
        lock (gate) Store(text.Bytes(), key);
    }

    public void Delete(string path)
    {
        lock (gate) stored.Remove($"{prefix}/{path}");
    }

    private Stored Store(byte[] data, string key) => stored[key] = new Stored(data, ++next, Now());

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
                // 对面整个收好才算数，断在半路就是没写。
                case Fault.Lost or Fault.Cut: throw Fault.Broken();
                case Fault.Silent: throw Fault.Late();
                case Fault.Login: return Fault.Page();
                case Fault.Status(var code): return new HttpReply(code);
                case Fault.HalfList when IsListing(ask):
                    var whole = Answer(ask);
                    return whole with { Body = whole.Body[..(whole.Body.Length * 2 / 3)] };
                case Fault.EmptyList when IsListing(ask): return Page([], null);
                case Fault.ReplyLost:
                    Answer(ask);
                    throw Fault.Broken();
                default: return Answer(ask);
            }
        }
    }

    private HttpReply Reply(int status, byte[]? body = null, params ReadOnlySpan<(string, string?)> headers)
    {
        var table = HttpAsk.Table(("date", HttpDate.Write(Now())), ("content-length", $"{body?.Length ?? 0}"));
        foreach (var (name, value) in headers)
        {
            if (value is not null) table[name] = value;
        }
        return new HttpReply(status, table, body ?? []);
    }

    private HttpReply Refuse(int status, string code) => Reply(status, $"<?xml version=\"1.0\"?><Error><Code>{code}</Code></Error>".Bytes());

    private HttpReply Answer(HttpAsk ask)
    {
        if (!IsSigned(ask)) return Refuse(403, "SignatureDoesNotMatch");
        var isHostStyle = ask.Url.Host.StartsWith(Bucket + ".", StringComparison.Ordinal);
        if (Mood.IsHostOnly && !isHostStyle) return Refuse(400, "InvalidRequest");
        var path = ask.Url.AbsolutePath[1..];
        var slash = path.IndexOf('/');
        if (!isHostStyle && (slash < 0 || path[..slash] != Bucket)) return Refuse(404, "NoSuchBucket");
        if (Percent.Decode(isHostStyle ? path : path[(slash + 1)..]) is not { } key) return Refuse(400, "InvalidURI");
        if (IsListing(ask)) return List(ask);
        var file = stored.GetValueOrDefault(key);
        (string, string?)[] about = [("last-modified", file is null ? "" : HttpDate.Write(file.Modified)), ("etag", file?.Tag)];
        switch (ask.Method)
        {
            case "HEAD": return file is null ? Reply(404) : Reply(200, null, [.. about, ("content-length", $"{file.Data.Length}")]);
            case "GET": return file is null ? Refuse(404, "NoSuchKey") : Reply(200, file.Data, about);
            case "PUT":
                if (Mood.GuardsPut)
                {
                    if (ask.Header("If-Match") is { } wanted && wanted != file?.Tag) return file is null ? Refuse(404, "NoSuchKey") : Refuse(412, "PreconditionFailed");
                    if (ask.Header("If-None-Match") is not null && file is not null) return Refuse(412, "PreconditionFailed");
                }
                var fresh = Store(ask.Body ?? [], key);
                return Reply(200, null, ("etag", Mood.TellsTag ? fresh.Tag : null));
            case "DELETE":
                if (Mood.GuardsDelete && ask.Header("If-Match") is { } same && file is not null && same != file.Tag) return Refuse(412, "PreconditionFailed");
                stored.Remove(key);
                return Reply(204);
            default: return Refuse(405, "MethodNotAllowed");
        }
    }

    [GeneratedRegex(@"^AWS4-HMAC-SHA256 Credential=AKIDEXAMPLE/((\d{8})/(.*?)/s3/aws4_request), SignedHeaders=(.*?), Signature=([0-9a-f]{64})$")]
    private static partial Regex Signed();

    private bool IsSigned(HttpAsk ask)
    {
        var match = Signed().Match(ask.Header("Authorization") ?? "").Groups;
        if (!match[0].Success || ask.Header("X-Amz-Date") is not { } time || ask.Header("X-Amz-Content-Sha256") is not { } hash || hash != Digest.Version(ask.Body ?? [])) return false;
        var names = match[4].Value.Split(';');
        if (!names.Contains("host") || !names.SequenceEqual(names.Order(StringComparer.Ordinal))) return false;
        var lines = string.Concat(names.Select(name => $"{name}:{(name == "host" ? ask.Url.Authority : ask.Header(name))}\n"));
        var query = string.Join('&', ask.Url.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal));
        var whole = string.Join('\n', ask.Method, ask.Url.AbsolutePath, query, lines, match[4].Value, hash);
        var key = ((string[])[match[2].Value, match[3].Value, "s3", "aws4_request"]).Aggregate($"AWS4{Secret}".Bytes(), Digest.Sign);
        return Convert.ToHexStringLower(Digest.Sign(key, $"AWS4-HMAC-SHA256\n{time}\n{match[1].Value}\n{Digest.Hex(whole)}")) == match[5].Value;
    }

    private HttpReply List(HttpAsk ask)
    {
        var asked = ask.Url.Query.TrimStart('?').Split('&').Select(one => one.Split('=', 2)).ToDictionary(one => Percent.Decode(one[0])!, one => Percent.Decode(one[1])!);
        var keys = stored.Keys.Where(key => key.StartsWith(asked["prefix"], StringComparison.Ordinal)).ToList();
        if (asked.ContainsKey("delimiter")) return Shelf(keys, asked["prefix"]);
        var from = asked.TryGetValue("continuation-token", out var token) ? int.Parse(token[3..], CultureInfo.InvariantCulture) : 0;
        var some = keys.Skip(from).Take(Mood.Page).ToList();
        return Page(some, from + some.Count < keys.Count ? $"页/={from + some.Count}" : null, asked["prefix"]);
    }

    /// <summary>只看一层：直接在里面的，和里面有哪些文件夹。</summary>
    private HttpReply Shelf(List<string> keys, string start)
    {
        var folders = keys.Select(key => key[start.Length..]).Where(rest => rest.Contains('/')).Select(rest => start + rest[..(rest.IndexOf('/') + 1)]).Distinct().ToList();
        var own = keys.Where(key => !key[start.Length..].Contains('/')).ToList();
        var xml = $"<?xml version=\"1.0\"?>\n<ListBucketResult><Name>{Bucket}</Name><Prefix>{Plain(start)}</Prefix><KeyCount>{own.Count + folders.Count}</KeyCount><EncodingType>url</EncodingType><IsTruncated>false</IsTruncated>"
            + string.Concat(own.Select(key => $"<Contents><Key>{Plain(key)}</Key><LastModified>{stored[key].Modified.UtcDateTime:yyyy-MM-ddTHH:mm:ss.fffZ}</LastModified><ETag>{stored[key].Tag.Replace("\"", "&quot;")}</ETag><Size>{stored[key].Data.Length}</Size></Contents>"))
            + string.Concat(folders.Select(folder => $"<CommonPrefixes><Prefix>{Plain(folder)}</Prefix></CommonPrefixes>")) + "</ListBucketResult>";
        return Reply(200, xml.Bytes(), ("content-type", "application/xml"));
    }

    /// <summary>名字照要求编过码，空格写成加号。</summary>
    private HttpReply Page(List<string> keys, string? token, string? start = null)
    {
        var items = keys.Select(key => (Key: key, File: stored[key])).Select(one =>
            $"<Contents><Key>{Plain(one.Key)}</Key><LastModified>{one.File.Modified.UtcDateTime:yyyy-MM-ddTHH:mm:ss.fffZ}</LastModified>"
            + $"<ETag>{one.File.Tag.Replace("\"", "&quot;")}</ETag><Size>{one.File.Data.Length}</Size></Contents>");
        var more = token is null ? "" : $"<NextContinuationToken>{token}</NextContinuationToken>";
        var xml = $"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<ListBucketResult xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><Name>{Bucket}</Name><Prefix>{Plain(start ?? prefix + "/")}</Prefix>"
            + $"<KeyCount>{keys.Count}</KeyCount><EncodingType>url</EncodingType><IsTruncated>{(token is null ? "false" : "true")}</IsTruncated>{more}{string.Concat(items)}</ListBucketResult>";
        return Reply(200, xml.Bytes(), ("content-type", "application/xml"));
    }

    private static string Plain(string text) => Percent.Encode(text).Replace("%20", "+");
}
