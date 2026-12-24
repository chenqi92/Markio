namespace Markio;

internal sealed record HttpAsk(string Method, Uri Url, IReadOnlyDictionary<string, string> Headers, byte[]? Body = null)
{
    /// <summary>名字不分大小写。</summary>
    public static Dictionary<string, string> Table(params ReadOnlySpan<(string Name, string Value)> headers)
    {
        var table = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in headers) table[name] = value;
        return table;
    }

    /// <summary>说好了要挂着等的，等这么久没有动静才算断了。平常的不写。</summary>
    public TimeSpan? Patience { get; init; }

    public string? Header(string name) => Headers.GetValueOrDefault(name);
}

internal sealed record HttpReply(int Status, IReadOnlyDictionary<string, string> Headers, byte[] Body)
{
    public HttpReply(int status) : this(status, HttpAsk.Table(), []) { }

    public bool IsDone => Status is >= 200 and < 300;

    public string? Header(string name) => Headers.GetValueOrDefault(name);

    /// <summary>对面的钟。拿它和文件的时间比，两边的钟差多少都不要紧。</summary>
    public DateTimeOffset Date => HttpDate.Read(Header("Date")) ?? DateTimeOffset.UtcNow;

    /// <summary>说好的长度，没说就是空的。</summary>
    public long? Promised => long.TryParse(Header("Content-Length"), out var size) ? size : null;

    /// <summary>没做成的原因，一句能给人看的话。4xx 是对面明说不收，其余的说不清成没成。</summary>
    public Exception Refusal(string doing)
    {
        var (code, why) = Status switch
        {
            401 => (TroubleCode.BadCredentials, "账号或密码不对"),
            403 => (TroubleCode.NoPermission, $"{doing}：服务器不许（403）"),
            404 or 410 => (TroubleCode.NotFound, $"{doing}：找不到"),
            413 => (TroubleCode.TooLarge, $"{doing}：文件太大，服务器不收"),
            423 => (TroubleCode.Other, $"{doing}：正被别的程序占着，过一会儿再试"),
            429 => (TroubleCode.Offline, $"{doing}：问得太勤，服务器让歇一会儿"),
            507 => (TroubleCode.Full, $"{doing}：服务器上没有空间了"),
            >= 500 => (TroubleCode.BadServer, $"{doing}：服务器出错了（{Status}）"),
            _ => (TroubleCode.BadServer, $"{doing}：服务器的回应看不懂（{Status}）"),
        };
        if (Status == 412) return Refused.Changed();
        return Status is >= 400 and < 500 and not 408 or 507 ? Refused.No(code, why) : new Trouble(code, why);
    }
}

/// <summary>把请求送出去，拿回应。测试时换成进程里的假服务器。</summary>
internal interface ITransport
{
    /// <summary>不跟着跳转，不自己加账号。</summary>
    Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel);
}

/// <summary>边收边看的：回应的头先到，内容来一点给一点。</summary>
internal interface IStreams
{
    /// <summary>不跟着跳转，免得把密钥带到没说好的地方。</summary>
    /// <param name="patience">这么久没有动静就算断了。</param>
    Task<HttpFlow> Open(HttpAsk ask, TimeSpan patience, CancellationToken cancel);
}

/// <summary>正在来的一个回应。用完要关，没收完的就此不收。</summary>
/// <param name="read">取一点，没有了是 0。断了、等太久了抛 <see cref="Trouble"/>。</param>
internal sealed class HttpFlow(int status, IReadOnlyDictionary<string, string> headers, Func<Memory<byte>, CancellationToken, ValueTask<int>> read, Action close) : IAsyncDisposable
{
    public int Status => status;

    public string? Header(string name) => headers.GetValueOrDefault(name);

    public ValueTask<int> Read(Memory<byte> into, CancellationToken cancel) => read(into, cancel);

    /// <summary>全收下来，最多 <paramref name="most"/> 个字节。</summary>
    public async Task<string> Text(int most, CancellationToken cancel)
    {
        var (body, chunk) = (new MemoryStream(), new byte[16_384]);
        while (body.Length < most && await read(chunk, cancel).ConfigureAwait(false) is > 0 and var size) body.Write(chunk, 0, size);
        return System.Text.Encoding.UTF8.GetString(body.GetBuffer(), 0, (int)Math.Min(body.Length, most));
    }

    public ValueTask DisposeAsync()
    {
        close();
        return ValueTask.CompletedTask;
    }
}

/// <summary>一台服务器：带上凭据，跟着跳转。</summary>
/// <param name="authorize">给请求加上凭据。只对用户填的那台主机调用。</param>
internal sealed class Server(Uri home, ITransport transport, Func<HttpAsk, HttpAsk> authorize)
{
    public async Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel)
    {
        ask = ask with { Headers = new Dictionary<string, string>(ask.Headers, StringComparer.OrdinalIgnoreCase) { ["Accept-Encoding"] = "identity" } };
        for (var turn = 0; turn < 6; turn++)
        {
            // 跳到别的主机就不带账号密码。
            var reply = await transport.Send(IsHome(ask.Url) ? authorize(ask) : ask, cancel);
            // 转到别处去取的，那里不认，和这边的账号没有关系：不能叫人重新登录，也不用换令牌。
            if (reply.Status == 401 && !IsHome(ask.Url)) throw Refused.No(TroubleCode.BadServer, $"{ask.Url.Host} 不让取，下次再试");
            if (reply.Status is not (301 or 302 or 303 or 307 or 308) || reply.Header("Location") is not { } to || Next(ask.Url, to) is not { } next) return reply;
            // 只有下载可以转到别处，很多网盘这么给下载地址。写的内容不能送到没说好的地方。
            if (!IsHome(next) && ask.Method != "GET" || next.Scheme != "https" && home.Scheme != "http")
            {
                throw new Trouble(TroubleCode.BadServer, $"服务器让转到 {next.Scheme}://{next.Host}，没有跟过去。请直接填那个地址");
            }
            ask = ask with { Url = next };
        }
        throw new Trouble(TroubleCode.BadServer, "服务器让来回转个不停");
    }

    private static Uri? Next(Uri from, string to)
    {
        if (to.Contains("://", StringComparison.Ordinal)) return Percent.Exact(to);
        return Uri.TryCreate(from, to, out var next) && next.Scheme is "http" or "https" ? next : null;
    }

    private bool IsHome(Uri url) => url.Host.Equals(home.Host, StringComparison.OrdinalIgnoreCase) && url.Scheme == home.Scheme && url.Port == home.Port;
}
