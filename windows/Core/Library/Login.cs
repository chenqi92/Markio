using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Markio;

/// <summary>
/// WebDAV 的账号密码怎么递过去。
/// </summary>
/// <remarks>走 https 的直接给，少跑一趟。明文的先问对面要哪一种：会摘要认证的就不把密码原样发出去。</remarks>
internal sealed partial class Login(string user, string password, bool isEncrypted)
{
    private readonly Lock gate = new();
    private Dictionary<string, string>? digest;
    private bool sendsBasic = isEncrypted;
    private int count;

    public HttpAsk Sign(HttpAsk ask)
    {
        if (user.Length == 0 && password.Length == 0) return ask;
        lock (gate)
        {
            if (Header(ask) is not { } header) return ask;
            return ask with { Headers = new Dictionary<string, string>(ask.Headers, StringComparer.OrdinalIgnoreCase) { ["Authorization"] = header } };
        }
    }

    /// <summary>被拦下来以后看看对面要什么。换了一种给法、值得再试一次时是真。</summary>
    public bool Learn(HttpReply reply)
    {
        if (reply.Status != 401 || reply.Header("WWW-Authenticate") is not { } asks) return false;
        lock (gate)
        {
            if (asks.IndexOf("digest ", StringComparison.OrdinalIgnoreCase) is >= 0 and var start)
            {
                var fields = Fields(asks[(start + 7)..]);
                var isNew = digest?.GetValueOrDefault("nonce") != fields.GetValueOrDefault("nonce");
                (digest, count) = (fields, 0);
                return isNew;
            }
            if (sendsBasic || !asks.Contains("basic", StringComparison.OrdinalIgnoreCase)) return false;
            return sendsBasic = true;
        }
    }

    private string? Header(HttpAsk ask)
    {
        if (digest is not null) return Answer(digest, ask);
        return sendsBasic ? "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}")) : null;
    }

    private string Answer(Dictionary<string, string> asked, HttpAsk ask)
    {
        var algorithm = asked.GetValueOrDefault("algorithm");
        var isLong = algorithm?.StartsWith("SHA-256", StringComparison.OrdinalIgnoreCase) == true;
        string Hash(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            // 老服务器只会 MD5，标准就是这么定的。
            return Convert.ToHexStringLower(isLong ? SHA256.HashData(bytes) : MD5.HashData(bytes));
        }

        var (realm, nonce) = (asked.GetValueOrDefault("realm", ""), asked.GetValueOrDefault("nonce", ""));
        var (turn, own, target) = ((++count).ToString("x8"), Guid.NewGuid().ToString("N"), ask.Url.PathAndQuery);
        var secret = Hash($"{user}:{realm}:{password}");
        if (algorithm?.EndsWith("-sess", StringComparison.OrdinalIgnoreCase) == true) secret = Hash($"{secret}:{nonce}:{own}");
        var what = Hash($"{ask.Method}:{target}");
        var hasQuality = asked.GetValueOrDefault("qop")?.Contains("auth") == true;
        var response = Hash(hasQuality ? $"{secret}:{nonce}:{turn}:{own}:auth:{what}" : $"{secret}:{nonce}:{what}");
        var header = $"Digest username=\"{user}\", realm=\"{realm}\", nonce=\"{nonce}\", uri=\"{target}\", response=\"{response}\"";
        if (hasQuality) header += $", qop=auth, nc={turn}, cnonce=\"{own}\"";
        if (algorithm is not null) header += $", algorithm={algorithm}";
        if (asked.TryGetValue("opaque", out var opaque)) header += $", opaque=\"{opaque}\"";
        return header;
    }

    /// <summary><c>realm="…", nonce="…", qop="auth,auth-int"</c>，引号里可以有逗号。</summary>
    private static Dictionary<string, string> Fields(string text)
    {
        var fields = new Dictionary<string, string>();
        foreach (Match match in Field().Matches(text))
        {
            fields.TryAdd(match.Groups[1].Value.ToLowerInvariant(), match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Value);
        }
        return fields;
    }

    [GeneratedRegex("""([A-Za-z]+)\s*=\s*(?:"([^"]*)"|([^\s,]+))""")]
    private static partial Regex Field();
}
