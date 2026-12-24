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

    /// <summary>带着令牌问。让转到别处去取的跟过去，不带令牌。</summary>
    public async Task<HttpReply> Ask(HttpAsk ask, CancellationToken cancel)
    {
        breather.Check();
        // 人自己填的密码也不行：那是给别的服务器的。
        if (key.ServiceId != service) throw Tokens.Elsewhere();
        if (!IsOurs(ask.Url)) throw new Trouble(TroubleCode.BadServer, $"{name} 给的地址指到别处去了，没有跟过去");
        var secret = await key.Ready(cancel);
        var reply = await Go(secret);
        if (reply.Status == 401 && await key.Again(secret, cancel) is { } fresh) reply = await Go(fresh);
        return reply.Status == 401 ? throw key.Rejected() : Heard(reply);

        Task<HttpReply> Go(string secret) => new Server(new Uri(ask.Url.GetLeftPart(UriPartial.Authority)), transport, one =>
            one with { Headers = new Dictionary<string, string>(one.Headers, StringComparer.OrdinalIgnoreCase) { ["Authorization"] = $"Bearer {secret}" } }).Send(ask, cancel);
    }

    /// <summary>不带令牌的：上传的地址本身就是凭据，带了反而不认。</summary>
    public async Task<HttpReply> Bare(HttpAsk ask, CancellationToken cancel)
    {
        breather.Check();
        if (ask.Url.Scheme != "https") throw new Trouble(TroubleCode.BadServer, $"{name} 给的地址不加密，没有传过去");
        return Heard(await transport.Send(ask, cancel));
    }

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
