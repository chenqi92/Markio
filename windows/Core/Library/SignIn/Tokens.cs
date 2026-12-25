using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Markio;

/// <summary>登录时要写的、要看懂的几样。只管文字，不碰网络。</summary>
/// <remarks>报错的话里只有对面给的错误名，绝不带回应的原文：里面可能有令牌。</remarks>
internal static class Tokens
{
    /// <summary>不到这么久就先换。</summary>
    public static readonly TimeSpan Early = TimeSpan.FromMinutes(5);

    /// <summary>随机的一串，验证码和记号都用它。</summary>
    public static string Random() => Url(RandomNumberGenerator.GetBytes(32));

    private static string Url(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string Challenge(string verifier) => Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    public static string Form(params ReadOnlySpan<(string Name, string Value)> fields)
    {
        var parts = new List<string>();
        foreach (var (name, value) in fields) parts.Add($"{Percent.EncodeAll(name)}={Percent.EncodeAll(value)}");
        return string.Join('&', parts);
    }

    /// <summary>简化模式（百度网盘 <c>response_type=token</c>）：令牌直接在回调片段或查询串里带回，不再走授权码换取。</summary>
    public static bool IsImplicit(Service service) => service.Extra?.GetValueOrDefault("response_type") == "token";

    /// <summary>要在浏览器里打开的网页。</summary>
    public static Uri Page(Service service, string app, string redirect, string verifier, string state) => IsImplicit(service)
        ? new($"{service.Authorize}?" + Form([
            ("client_id", app), ("redirect_uri", redirect), ("state", state), ("scope", service.Scope),
            .. (service.Extra ?? new Dictionary<string, string>()).Select(one => (one.Key, one.Value)),
        ]))
        : new($"{service.Authorize}?" + Form([
            ("client_id", app), ("response_type", "code"), ("redirect_uri", redirect), ("code_challenge", Challenge(verifier)), ("code_challenge_method", "S256"),
            ("state", state), ("scope", service.Scope), .. (service.Extra ?? new Dictionary<string, string>()).Select(one => (one.Key, one.Value)),
        ]));

    /// <summary>登录好以后回来的那个地址里的授权码。地址、记号有一样对不上就是空的：不是我们发起的。</summary>
    public static string? Code(string url, string redirect, string state)
    {
        var (at, query) = Split(url);
        if (at != Split(redirect).At || query.GetValueOrDefault("state") != state) return null;
        if (query.GetValueOrDefault("code") is { Length: > 0 } code) return code;
        throw query.GetValueOrDefault("error") is "access_denied" or "consent_required" ? Cancelled() : Expired(query.GetValueOrDefault("error"));
    }

    /// <summary>简化模式回调（支持 <c>#access_token=…</c> 片段与本机回环页转发的 <c>?access_token=…</c>）。不是这一次发起的返回空的。</summary>
    public static Grant? Implicit(string url, string redirect, string state, long at, Service service, string app)
    {
        var hashAt = url.IndexOf('#');
        var (basePart, fragment) = hashAt >= 0 ? (url[..hashAt], url[(hashAt + 1)..]) : (url, "");
        var (atUrl, query) = Split(basePart);
        if (atUrl != Split(redirect.Split('#')[0]).At) return null;
        if (fragment.Length > 0)
        {
            foreach (var part in fragment.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var equal = part.IndexOf('=');
                if (equal > 0 && Percent.Decode(part[..equal]) is { } name && Percent.Decode(part[(equal + 1)..].Replace('+', ' ')) is { } value)
                {
                    query[name] = value;
                }
            }
        }
        if (query.GetValueOrDefault("state") != state) return null;
        if (query.GetValueOrDefault("access_token") is { Length: > 0 } access)
        {
            var refresh = query.GetValueOrDefault("refresh_token") is { Length: > 0 } fresh ? fresh : null;
            return new Grant(new Grant.Shape(service.Id, app, access, refresh, Number(query, "expires_in") is { } left ? at + left : null));
        }
        throw query.GetValueOrDefault("error") is "access_denied" or "consent_required" ? Cancelled() : Expired(query.GetValueOrDefault("error"));
    }

    /// <summary>不带问号后面那一段的地址，和那一段里写的。</summary>
    private static (string At, Dictionary<string, string> Query) Split(string url)
    {
        var (mark, query) = (url.IndexOf('?'), new Dictionary<string, string>());
        var at = mark < 0 ? url : url[..mark];
        foreach (var part in mark < 0 ? [] : url[(mark + 1)..].Split('#')[0].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equal = part.IndexOf('=');
            if (equal > 0 && Percent.Decode(part[..equal]) is { } name && Percent.Decode(part[(equal + 1)..].Replace('+', ' ')) is { } value) query[name] = value;
        }
        // 只有主机的，末尾有没有斜杠都一样。
        return (at.EndsWith('/') && at.Count(unit => unit == '/') == 3 ? at[..^1] : at, query);
    }

    public static string Exchange(string app, string code, string redirect, string verifier) => Form(
        ("client_id", app), ("grant_type", "authorization_code"), ("code", code), ("redirect_uri", redirect), ("code_verifier", verifier));

    /// <param name="scope">微软要说清楚续哪些权限，别家的不写。</param>
    public static string Refresh(string app, string refresh, string? scope = null) => Form([("client_id", app), ("grant_type", "refresh_token"), ("refresh_token", refresh), .. scope is null ? [] : ((string, string)[])[("scope", scope)]]);

    /// <summary>换回来的令牌。</summary>
    /// <param name="at">这会儿，1970 年以来的秒数。</param>
    /// <param name="before">续之前的。没给新的续期令牌就接着用它的。</param>
    public static Grant Read(byte[] body, long at, Service service, string app, Grant? before = null)
    {
        var answer = Answer(body);
        if (answer.GetValueOrDefault("access_token") is not { Length: > 0 } access) throw Expired(answer.GetValueOrDefault("error"));
        var refresh = answer.GetValueOrDefault("refresh_token") is { Length: > 0 } fresh ? fresh : before?.Inside.Refresh;
        return new Grant(new Grant.Shape(service.Id, app, access, refresh, Number(answer, "expires_in") is { } left ? at + left : null, answer.GetValueOrDefault("account_id") ?? before?.Inside.Account, before?.Inside.Site));
    }

    /// <summary>要一台 SharePoint 的令牌时写的权限：登记时勾了哪些就是哪些。一次只能要一台主机的。</summary>
    public static string Site(string host) => $"https://{host}/.default offline_access";

    /// <summary>换回来的是一台 SharePoint 的：接口用的那一张不动，新的续期令牌接过来。</summary>
    public static Grant Site(byte[] body, long at, string host, Grant before)
    {
        var answer = Answer(body);
        if (answer.GetValueOrDefault("access_token") is not { Length: > 0 } access) throw Denied(answer.GetValueOrDefault("error"), IsConsent(body, answer));
        var refresh = answer.GetValueOrDefault("refresh_token") is { Length: > 0 } fresh ? fresh : before.Inside.Refresh;
        return new Grant(before.Inside with { Refresh = refresh, Site = new Grant.Site(host, access, Number(answer, "expires_in") is { } left ? at + left : null) });
    }

    /// <summary>
    /// 没换来那台 SharePoint 的令牌。写明了没人同意的、登记时没勾的，重新登录也没用；续期令牌不认了（改过密码、到了头）、要人再验一次的，重新登录就好。
    /// </summary>
    private static Trouble Denied(string? error, bool isConsent) => error switch
    {
        null => new Trouble(TroubleCode.BadServer, "登录的服务器回的看不懂"),
        "server_error" or "temporarily_unavailable" => Expired(error),
        "invalid_grant" or "interaction_required" when !isConsent => Expired(error),
        _ => Barred(),
    };

    /// <summary>不许写那台 SharePoint：登记时没勾、管理员没同意。</summary>
    public static Trouble Barred() => new(TroubleCode.BadCredentials, "这个单位账号要先允许 Markio 写 SharePoint");

    /// <summary>说的是没有人同意过。细的那个原因不一定给，编号、说明里也写着。</summary>
    private static bool IsConsent(byte[] body, Dictionary<string, string> answer) => answer.GetValueOrDefault("suberror") == "consent_required"
        || answer.GetValueOrDefault("error_description")?.StartsWith("AADSTS65001", StringComparison.Ordinal) == true
        || Json.Maybe(body)?.Get("error_codes") is { ValueKind: JsonValueKind.Array } codes && codes.EnumerateArray().Any(code => code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out var number) && number == 65001);

    private static long? Number(Dictionary<string, string> answer, string name) =>
        double.TryParse(answer.GetValueOrDefault(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value is > 0 and < 1e12 ? (long)value : null;

    /// <summary>回应里第一层的几样。</summary>
    private static Dictionary<string, string> Answer(byte[] body)
    {
        try
        {
            using var page = JsonDocument.Parse(body);
            if (page.RootElement.ValueKind == JsonValueKind.Object)
            {
                return page.RootElement.EnumerateObject().Where(one => one.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                    .GroupBy(one => one.Name).ToDictionary(same => same.Key, same => same.Last().Value.ToString());
            }
        }
        catch (JsonException)
        {
            // 原文、出错的位置都不往外带。
        }
        throw new Trouble(TroubleCode.BadServer, "登录的服务器回的看不懂");
    }

    /// <summary>该先换了。不知道什么时候到期的，等它说不行再换。</summary>
    public static bool IsDue(long? until, long at) => until is { } end && end - at <= (long)Early.TotalSeconds;

    /// <summary>设备码那种登录问了一次以后，还要等多久再问。空的是成了，<paramref name="body"/> 里就是令牌。</summary>
    public static int? Pause(byte[] body, int interval)
    {
        var answer = Answer(body);
        return answer.GetValueOrDefault("error") switch
        {
            null => null,
            "authorization_pending" => interval,
            "slow_down" => Number(answer, "interval") is { } told ? (int)Math.Max(told, interval) : interval + 5,
            "expired_token" => throw new Trouble(TroubleCode.Slow, "等太久，这几位字已经过期了，重新来一次"),
            "access_denied" or "authorization_declined" => throw Cancelled(),
            var error => throw Expired(error),
        };
    }

    /// <summary>对面给的几位字。</summary>
    public static DeviceCode Device(byte[] body, DateTimeOffset now)
    {
        var answer = Answer(body);
        if (answer.GetValueOrDefault("device_code") is not { Length: > 0 } code || answer.GetValueOrDefault("user_code") is not { Length: > 0 } words) throw Expired(answer.GetValueOrDefault("error"));
        // 要在浏览器里打开的，只认网页。
        if (!Uri.TryCreate(answer.GetValueOrDefault("verification_uri"), UriKind.Absolute, out var page) || page.Scheme != "https") throw new Trouble(TroubleCode.BadServer, "登录的服务器回的看不懂");
        return new DeviceCode(words, page, now.AddSeconds(Number(answer, "expires_in") ?? 900)) { Code = code, Interval = (int)(Number(answer, "interval") ?? 5) };
    }

    public static Trouble Cancelled() => new(TroubleCode.Cancelled, "没有同意登录");

    /// <summary>令牌、密码只给原来那一家，换了地方不跟过去。</summary>
    public static Trouble Elsewhere() => new(TroubleCode.BadCredentials, "换了地方，要重新登录");

    /// <summary>要重新登录。服务器自己出了错的不算。</summary>
    public static Trouble Expired(string? error = null) => error switch
    {
        "server_error" or "temporarily_unavailable" => new Trouble(TroubleCode.BadServer, $"登录的服务器出错了（{error}）"),
        // 编号填错了，重新登录多少次都没用。
        "invalid_client" or "unauthorized_client" or "incorrect_client_credentials" => new Trouble(TroubleCode.BadCredentials, $"应用编号不对（{error}）"),
        "device_flow_disabled" => new Trouble(TroubleCode.BadCredentials, "这个应用编号没有打开设备码登录"),
        { Length: > 0 and < 60 } when error.All(unit => char.IsAsciiLetterLower(unit) || unit == '_') => new Trouble(TroubleCode.BadCredentials, $"要重新登录（{error}）"),
        _ => new Trouble(TroubleCode.BadCredentials, "要重新登录"),
    };
}
