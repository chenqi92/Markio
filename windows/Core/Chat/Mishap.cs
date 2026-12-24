using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Markio.Chat;

/// <summary>没成：怎么跟人说，要不要自己再试。</summary>
/// <param name="More">对面的原话，说得清楚才给。</param>
/// <param name="Wait">等多久再试。空的是不试了。</param>
public sealed record Mishap(string Say, string? More = null, TimeSpan? Wait = null)
{
    private const int MostTries = 2;
    private static readonly TimeSpan MostWait = TimeSpan.FromSeconds(20);

    public string Words => More is null ? Say : $"{Say}：{More}";

    /// <param name="status">HTTP 的状态，0 是连不上。</param>
    /// <param name="after">对面说的 <c>retry-after</c>。</param>
    /// <param name="tries">已经试过几次。</param>
    internal static Mishap Of(int status, string body, string? after = null, int tries = 0) => Of(status, Codes(body), Message(body), after, tries);

    /// <summary>没有回话的。等太久的不自己再试：对面也许还在算，再问就是再花一份钱。</summary>
    internal static Mishap Of(Trouble trouble, int tries = 0) => trouble.Code switch
    {
        TroubleCode.Offline => Of(0, "", null, tries),
        TroubleCode.Slow => new Mishap("等了很久，它没有回应"),
        // 证书不对、地址写错的，再试也一样。
        _ => new Mishap(trouble.Message),
    };

    /// <summary>已经接下来了才断的，都不自己重发。</summary>
    internal static Mishap Lost(Trouble? trouble) => trouble is { Code: not TroubleCode.Offline } ? Of(trouble) : new Mishap("连接断了");

    /// <summary>流里来的错，没有状态，只有一个名字。</summary>
    internal static Mishap Of(string code, string message, int tries = 0)
    {
        if (code == Hearing.WebPage) return new Mishap("这个地址回的是网页，不是接口");
        var status = int.TryParse(code, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : code switch
        {
            "authentication_error" => 401,
            "billing_error" => 402,
            "permission_error" => 403,
            "not_found_error" => 404,
            "request_too_large" => 413,
            "invalid_request_error" => 400,
            "rate_limit_error" or "rate_limit_exceeded" => 429,
            "timeout_error" => 504,
            "overloaded_error" => 529,
            "api_error" or "server_error" or "internal_error" or "internal_server_error" => 500,
            _ => Unnamed,
        };
        return Of(status, code, message.Length > 0 ? message : null, null, tries);
    }

    private static Mishap Of(int status, string code, string? message, string? after, int tries)
    {
        var about = $"{code} {message}".ToLowerInvariant();
        var isBroke = Has("insufficient_quota", "exceeded_current_quota", "arrearage", "insufficient balance", "credit balance", "余额", "欠费");
        var isLong = Has("context_length", "context length", "context window", "prompt is too long", "too many tokens", "maximum context", "上下文长度");
        var (say, more, isPassing) = status switch
        {
            0 => ("连不上，看看网络和地址", null, true),
            401 => ("密钥不对，或者没有权限", null, false),
            402 => (Broke, null, false),
            403 when !isBroke => ("密钥不对，或者没有权限", message, false),
            404 => ("没有这个模型，或者地址不对", null, false),
            413 => (Long, null, false),
            >= 300 and < 400 => ("没有这个模型，或者地址不对", null, false),
            >= 400 and < 500 or Unnamed when isBroke => (Broke, null, false),
            408 => (Busy, null, false),
            429 => ("问得太快了，等一会儿再试", null, true),
            >= 400 and < 500 or Unnamed when isLong => (Long, null, false),
            >= 400 and < 500 => ("它不认这个请求", message, false),
            502 or 503 or 504 or 529 => (Busy, null, true),
            _ => ("对面出错了，等一会儿再试", message, status == 500),
        };
        return new Mishap(say, more, isPassing && tries < MostTries ? Pause(after, tries) : null);

        bool Has(params ReadOnlySpan<string> signs)
        {
            foreach (var sign in signs) if (about.Contains(sign, StringComparison.Ordinal)) return true;
            return false;
        }
    }

    private const string Broke = "账户里的余额不够了", Long = "太长了，它装不下", Busy = "对面太忙了，等一会儿再试";

    /// <summary>流里只说错了，没说是哪一种。再试多半还是错，不自己再试。</summary>
    private const int Unnamed = 599;

    /// <summary>账户的事，少给一点也没用。</summary>
    internal bool IsBroke => Say == Broke;

    private static TimeSpan? Pause(string? after, int tries)
    {
        if (after is null) return TimeSpan.FromSeconds(tries == 0 ? 1 : 3);
        var wait = double.TryParse(after, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds) ? TimeSpan.FromSeconds(Math.Min(seconds, 1e6))
            : HttpDate.Read(after) is { } date ? date - DateTimeOffset.UtcNow : TimeSpan.FromSeconds(1);
        return wait > MostWait ? null : wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
    }

    private static JsonNode? Node(string body)
    {
        try
        {
            return JsonNode.Parse(body);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) && text.Trim().Length > 0 ? text.Trim() : null;

    private static string Codes(string body)
    {
        if (Node(body) is not JsonObject node) return "";
        var error = node["error"] as JsonObject ?? node;
        return $"{Text(error["code"])} {Text(error["type"])}";
    }

    private static string? Message(string body)
    {
        if (Node(body) is not JsonObject node) return null;
        var words = Text((node["error"] as JsonObject)?["message"]) ?? Text(node["error"]) ?? Text(node["message"]) ?? Text(node["detail"]);
        return words is { Length: > 300 } ? words[..300] + "…" : words;
    }
}
