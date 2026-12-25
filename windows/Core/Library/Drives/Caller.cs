using System.Diagnostics;
using System.Globalization;

namespace Markio;

/// <summary>对面让歇一会儿的时候，整处来源都不再问：接着问的也算次数，只会歇得更久。</summary>
internal sealed class Breather(string name)
{
    /// <summary>没说歇多久的，从这里起一次比一次久。</summary>
    private static readonly TimeSpan First = TimeSpan.FromSeconds(5), Longest = TimeSpan.FromMinutes(5);

    /// <summary>再久的不信，隔这么久还是去看一眼。</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromHours(6);

    private readonly Lock gate = new();
    private long until;
    private int times;

    /// <summary>只往前走的钟：人把电脑的时间往回拨，不能跟着多歇。</summary>
    public Func<long> Clock { get; init; } = Stopwatch.GetTimestamp;

    /// <summary>还在歇着的，一个字节都不往外送。</summary>
    public void Check()
    {
        lock (gate)
        {
            if (until - Clock() is > 0 and var left) throw Busy(Stopwatch.GetElapsedTime(0, left));
        }
    }

    /// <summary>对面说太快了。</summary>
    /// <param name="told">它说歇多久。</param>
    public Trouble Take(TimeSpan? told)
    {
        lock (gate)
        {
            // 几个一起问的，一起被挡回来，只算一次。
            var now = Clock();
            var isResting = until > now;
            // 中间列目录、开会话成了的不算好了：收不下的就是写。隔了一阵没再说，才从头算。
            if (!isResting) times = until > 0 && now - until <= (long)(Longest.TotalSeconds * Stopwatch.Frequency) ? times + 1 : 1;
            if (told is not null || !isResting)
            {
                var wait = told ?? new[] { First * Math.Pow(2, Math.Min(times, 10) - 1), Longest }.Min();
                wait = new[] { new[] { wait, TimeSpan.FromSeconds(1) }.Max(), Limit }.Min();
                until = Math.Max(until, now + (long)(wait.TotalSeconds * Stopwatch.Frequency));
            }
            return Busy(Stopwatch.GetElapsedTime(now, until));
        }
    }

    private Trouble Busy(TimeSpan wait) => new(TroubleCode.Busy, $"{name} 让歇一会儿，过 {Math.Ceiling(wait.TotalSeconds):0} 秒再试") { Wait = wait };
}

/// <summary>和一家网盘说话：带上令牌，不认了换一次再问；让歇就歇。</summary>
/// <param name="service">是哪一家登录的。别家的令牌一次都不送。</param>
/// <param name="hosts">令牌只给这几台，而且只走加密的门。</param>
internal sealed class Caller(string name, string service, Key key, ITransport transport, params string[] hosts)
{
    private readonly Breather breather = new(name);

    /// <summary>单位的盘在哪一台 SharePoint 上。问不出来的是空的。只有 OneDrive 有。</summary>
    public Func<CancellationToken, Task<string?>>? Home { get; init; }

    /// <summary>那一家的 SharePoint 都叫这个结尾。</summary>
    public string Family { get; init; } = "";

    /// <summary>带着令牌问。</summary>
    public Task<HttpReply> Ask(HttpAsk ask, CancellationToken cancel) => Ask(ask, isFollowing: true, cancel);

    private async Task<HttpReply> Ask(HttpAsk ask, bool isFollowing, CancellationToken cancel)
    {
        breather.Check();
        // 人自己填的密码也不行：那是给别的服务器的。
        if (key.ServiceId != service) throw Tokens.Elsewhere();
        if (!IsOurs(ask.Url)) throw new Trouble(TroubleCode.BadServer, $"{name} 给的地址指到别处去了，没有跟过去");
        var secret = await key.Ready(cancel);
        var reply = await Go(secret);
        if (reply.Status == 401 && await key.Again(secret, cancel) is { } fresh) reply = await Go(fresh);
        return reply.Status == 401 ? throw key.Rejected() : Heard(reply);

        Task<HttpReply> Go(string secret) => !isFollowing ? transport.Send(Signed(ask, secret), cancel)
            : new Server(new Uri(ask.Url.GetLeftPart(UriPartial.Authority)), transport, one => Signed(one, secret)).Send(ask, cancel);
    }

    private static HttpAsk Signed(HttpAsk ask, string? secret) => secret is null ? ask
        : ask with { Headers = new Dictionary<string, string>(ask.Headers, StringComparer.OrdinalIgnoreCase) { ["Authorization"] = $"Bearer {secret}" } };

    /// <summary>取内容：有的直接给，有的转到接口自己的地址（照带令牌），有的转到自己就是凭据的地址，单位的转到那台 SharePoint。</summary>
    public async Task<HttpReply> Fetch(HttpAsk ask, CancellationToken cancel)
    {
        ask = ask with { Headers = new Dictionary<string, string>(ask.Headers, StringComparer.OrdinalIgnoreCase) { ["Accept-Encoding"] = "identity" } };
        for (var turn = 0; turn < 6; turn++)
        {
            var isOurs = IsOurs(ask.Url);
            var reply = isOurs ? await Ask(ask, isFollowing: false, cancel) : await Bare(ask, cancel);
            // 转到别处去取的，那里不认，和这边的账号没有关系：不能叫人重新登录，也不用换令牌。
            if (reply.Status == 401 && !isOurs) throw Refused.No(TroubleCode.BadServer, $"{ask.Url.Host} 不让取，下次再试");
            if (reply.Status is not (301 or 302 or 303 or 307 or 308) || reply.Header("Location") is not { } to) return reply;
            var next = to.Contains("://", StringComparison.Ordinal) ? Percent.Exact(to) : Uri.TryCreate(ask.Url, to, out var near) ? near : null;
            ask = ask with { Url = next ?? throw Json.Broken() };
        }
        throw new Trouble(TroubleCode.BadServer, "服务器让来回转个不停");
    }

    /// <summary>
    /// 不带令牌的：上传、下载的地址本身就是凭据，带了反而不认。单位的盘以后不给这种地址，要带那台 SharePoint 自己的令牌：它说不认了，又真是这个账号的盘在的那一台，才去换一张。
    /// 接口的令牌、那一张令牌，都绝不送给别的主机。
    /// </summary>
    public async Task<HttpReply> Bare(HttpAsk ask, CancellationToken cancel)
    {
        breather.Check();
        if (ask.Url.Scheme != "https") throw new Trouble(TroubleCode.BadServer, $"{name} 给的地址不加密，没有跟过去");
        // 说过一次要带的，以后直接带。地址里写着 tempauth 的，还是它自己算数。
        var isKnown = IsSite(ask.Url) && ask.Url.Host.Equals(key.Host, StringComparison.OrdinalIgnoreCase) && !ask.Url.Query.Contains("tempauth=", StringComparison.OrdinalIgnoreCase);
        var secret = isKnown ? await key.For(key.Host!, null, cancel) : null;
        var reply = await transport.Send(Signed(ask, secret), cancel);
        if (reply.Status == 401 && await IsHome(ask.Url, cancel))
        {
            // 刚换来的那一张，两次都不认：是权限不够，再换多少张也一样。一篇换一次的话，几千篇就把登录的服务器问烦了。
            if (secret is not null && secret == spurned) throw Tokens.Barred();
            if (await key.For(ask.Url.Host.ToLowerInvariant(), secret, cancel) is not { } fresh) return Heard(reply);
            reply = await transport.Send(Signed(ask, fresh), cancel);
            spurned = reply.Status == 401 ? fresh : null;
        }
        else if (secret is not null && reply.Status != 401) spurned = null;
        return Heard(reply);
    }

    /// <summary>刚换来，头一次用就被退回来的那一张。</summary>
    private volatile string? spurned;

    /// <summary>样子像那一家的 SharePoint。</summary>
    private bool IsSite(Uri url) => Family.Length > 0 && url.Scheme == "https" && url.IsDefaultPort && url.UserInfo.Length == 0 && url.Host.Length > Family.Length && url.Host.EndsWith(Family, StringComparison.OrdinalIgnoreCase);

    /// <summary>问到过的，不用再问。</summary>
    private string? home;

    /// <summary>就是这个账号的盘在的那一台。光看名字像不行：别的单位的也是这个结尾。</summary>
    private async Task<bool> IsHome(Uri url, CancellationToken cancel) =>
        IsSite(url) && Home is not null && url.Host.Equals(home ??= await Home(cancel), StringComparison.OrdinalIgnoreCase);

    public bool IsOurs(Uri url) => url.Scheme == "https" && url.IsDefaultPort && hosts.Contains(url.Host, StringComparer.OrdinalIgnoreCase);

    private HttpReply Heard(HttpReply reply)
    {
        return reply.Status is 429 or 503 ? throw breather.Take(Told(reply)) : reply;
    }

    /// <summary>对面换了一种说法让歇一会儿。</summary>
    public Trouble Rest() => breather.Take(null);

    /// <summary>断了、对面出了岔子，隔一会儿再试同一片，一次比一次久。</summary>
    /// <param name="times">第几次。</param>
    public static Task Pause(int times, CancellationToken cancel) => Task.Delay(TimeSpan.FromMilliseconds(100 << Math.Min(times, 6)), cancel);

    /// <summary>让歇多久，没说的是空的。有的写秒数，有的写时刻，有的写在正文里。</summary>
    private static TimeSpan? Told(HttpReply reply)
    {
        var text = reply.Header("Retry-After");
        if (double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds)) return TimeSpan.FromSeconds(Math.Min(seconds, 1e6));
        if (HttpDate.Read(text) is { } date) return date - reply.Date;
        return Json.Maybe(reply.Body)?.Get("error")?.Number("retry_after") is { } said ? TimeSpan.FromSeconds(Math.Clamp(said, 0, 1_000_000)) : null;
    }
}
