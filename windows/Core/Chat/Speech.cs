using System.Text.Json;
using System.Text.Json.Nodes;

namespace Markio.Chat;

/// <summary>模型要用的一次工具。</summary>
/// <param name="Extra">对面附带的，要原样还给它。</param>
public sealed record Call(string Id, string Name, JsonObject Input, JsonObject? Extra = null);

/// <summary>一次工具给回去的。</summary>
public sealed record CallResult(string Id, Cleaned Text, bool IsError = false);

/// <summary>哪一家的哪个模型。</summary>
public sealed record Speaker(string Provider, string Model);

/// <summary>一串话里的一句。</summary>
public abstract record Line
{
    private Line() { }

    public sealed record Asked(Cleaned Text) : Line;

    /// <summary>模型说过的。</summary>
    /// <param name="From">当时是谁说的。思考和附带的东西只还给它自己。</param>
    /// <param name="Content">当时原样的一块块，连思考和签名。</param>
    /// <param name="Keep">当时附在外面、要原样带回去的。</param>
    public sealed record Said(Speaker? From, string Text, IReadOnlyList<Call> Calls, JsonArray? Content = null, JsonObject? Keep = null) : Line
    {
        /// <summary>只有原样那一份的，从里面取出字和工具。</summary>
        public static Said Of(Speaker? from, JsonArray content) => new(from, string.Concat(content.Where(it => Kind(it) == "text").Select(it => it!["text"]!.GetValue<string>())),
            [.. content.Where(it => Kind(it) == "tool_use").Select(it => new Call(it!["id"]!.GetValue<string>(), it["name"]!.GetValue<string>(), (JsonObject)it["input"]!))], content);

        private static string? Kind(JsonNode? node) => node?["type"]?.GetValue<string>();
    }

    public sealed record Found(IReadOnlyList<CallResult> Results) : Line;
}

/// <summary>一次要说的全部。</summary>
/// <param name="System">先交代的。</param>
/// <param name="IsMute">前面用过工具的，单子不能不带，可是这次不许再用。</param>
public sealed record Speech(Cleaned? System, IReadOnlyList<Line> Lines, IReadOnlyList<Tool>? Tools = null, bool IsMute = false);

/// <summary>往哪里发、用哪个模型、拿什么密钥。</summary>
/// <remarks>不用 record：它会把密钥写进 <see cref="object.ToString"/>，说不定哪天就进了日志。</remarks>
public sealed class Route(Provider provider, string model, string address, string key)
{
    public Provider Provider => provider;
    public string Model => model;
    internal string Key => key;

    /// <summary>末尾的斜杠不算。</summary>
    public string Base { get; } = address.Trim().TrimEnd('/');

    public Speaker Speaker => new(provider.Id, model);

    /// <summary>主机名，给人看的。</summary>
    public string Host => Uri.TryCreate(Base, UriKind.Absolute, out var link) ? link.Host : Base;

    /// <summary>问过没有照它记：协议、主机、端口。</summary>
    public string Door { get; } = DoorOf(address);

    internal static string DoorOf(string address) => Uri.TryCreate(address.Trim(), UriKind.Absolute, out var link) ? link.GetLeftPart(UriPartial.Authority).ToLowerInvariant() : address.Trim().TrimEnd('/');

    /// <summary>地址用不了的原因，空的是能用。</summary>
    public string? Fault => !Uri.TryCreate(Base, UriKind.Absolute, out var link) || link.Host.Length == 0 || link.Scheme is not ("http" or "https") ? "先填一个地址"
        : link.Scheme == "http" && !provider.Local ? "这个地址要用 https"
        : link.UserInfo.Length > 0 || link.Query.Length > 0 || link.Fragment.Length > 0 ? "地址里只写到路径就行" : null;

    public Route With(string other) => new(provider, other, address, key);
}

/// <summary>一串话变成一次请求。两种说话方式都在这里。</summary>
internal static class Phrasing
{
    private const int Limit = 16_000;
    private const string Version = "2026-10-21";

    public static HttpAsk Of(Route route, Speech speech)
    {
        var body = route.Provider.Wire == Wire.Messages ? Messages(route, speech) : Completions(route, speech);
        return new HttpAsk("POST", Link(route, route.Provider.Wire == Wire.Messages ? "/v1/messages" : "/chat/completions"), Headers(route, true), JsonSerializer.SerializeToUtf8Bytes(body, Plain));
    }

    /// <summary>汉字照原样写，不写成一串 <c>\u</c>，发出去的短一半。</summary>
    internal static readonly JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static Uri Link(Route route, string path) => route.Fault is { } fault ? throw new Trouble(TroubleCode.Other, fault) : new Uri(route.Base + path);

    public static Dictionary<string, string> Headers(Route route, bool hasBody)
    {
        var headers = HttpAsk.Table();
        if (route.Provider.Wire == Wire.Messages) headers["anthropic-version"] = Version;
        if (route.Key.Length > 0 && route.Provider.Wire == Wire.Messages) headers["x-api-key"] = route.Key;
        if (route.Key.Length > 0 && route.Provider.Wire == Wire.Completions) headers["authorization"] = $"Bearer {route.Key}";
        if (hasBody) headers["content-type"] = "application/json";
        return headers;
    }

    private static JsonArray List(IEnumerable<JsonNode> all) => new([.. all]);

    private static JsonObject Messages(Route route, Speech speech)
    {
        var body = new JsonObject { ["model"] = route.Model, ["max_tokens"] = Limit, ["stream"] = true };
        if (speech.System is { Text.Length: > 0 } system)
        {
            body["system"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = system.Text, ["cache_control"] = new JsonObject { ["type"] = "ephemeral" } });
        }
        if (speech.Tools is { Count: > 0 } tools)
        {
            body["tools"] = List(tools.Select(tool => new JsonObject { ["name"] = tool.Name, ["description"] = tool.Description, ["input_schema"] = tool.Input.DeepClone() }));
            if (speech.IsMute) body["tool_choice"] = new JsonObject { ["type"] = "none" };
        }
        body["messages"] = List(speech.Lines.Select(line => line switch
        {
            Line.Asked it => new JsonObject { ["role"] = "user", ["content"] = it.Text.Text },
            Line.Said it => new JsonObject { ["role"] = "assistant", ["content"] = Content(it, it.From == route.Speaker) },
            Line.Found it => new JsonObject { ["role"] = "user", ["content"] = List(it.Results.Select(Result)) },
            _ => throw new NotSupportedException(),
        }));
        return body;
    }

    private static JsonObject Result(CallResult result)
    {
        var block = new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = result.Id, ["content"] = result.Text.Text };
        if (result.IsError) block["is_error"] = true;
        return block;
    }

    private static JsonArray Content(Line.Said said, bool isOwn)
    {
        if (isOwn && said.Content is { } whole) return (JsonArray)whole.DeepClone();
        var blocks = new JsonArray();
        if (said.Text.Length > 0) blocks.Add(new JsonObject { ["type"] = "text", ["text"] = Cleaned.Of(said.Text).Text });
        foreach (var call in said.Calls) blocks.Add(new JsonObject { ["type"] = "tool_use", ["id"] = call.Id, ["name"] = call.Name, ["input"] = Input(call, isOwn) });
        return blocks;
    }

    /// <summary>工具的参数是当时那个模型写的。带给别人之前也洗一遍。</summary>
    private static JsonNode Input(Call call, bool isOwn) => isOwn ? call.Input.DeepClone() : Cleaned.Of((JsonNode)call.Input)!;

    private static JsonObject Completions(Route route, Speech speech)
    {
        var body = new JsonObject { ["model"] = route.Model, [route.Provider.LimitKey] = Limit, ["stream"] = true };
        if (route.Provider.Usage) body["stream_options"] = new JsonObject { ["include_usage"] = true };
        if (speech.Tools is { Count: > 0 } tools)
        {
            body["tools"] = List(tools.Select(tool => new JsonObject
            {
                ["type"] = "function", ["function"] = new JsonObject { ["name"] = tool.Name, ["description"] = tool.Description, ["parameters"] = tool.Input.DeepClone() },
            }));
            if (speech.IsMute) body["tool_choice"] = "none";
        }
        var lines = new JsonArray();
        if (speech.System is { Text.Length: > 0 } system) lines.Add(new JsonObject { ["role"] = "system", ["content"] = system.Text });
        foreach (var line in speech.Lines)
        {
            switch (line)
            {
                case Line.Asked it: lines.Add(new JsonObject { ["role"] = "user", ["content"] = it.Text.Text }); break;
                case Line.Said it: lines.Add(Said(it, it.From == route.Speaker)); break;
                case Line.Found it:
                    foreach (var result in it.Results) lines.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = result.Id, ["content"] = result.Text.Text });
                    break;
            }
        }
        body["messages"] = lines;
        return body;
    }

    private static JsonObject Said(Line.Said said, bool isOwn)
    {
        var line = new JsonObject { ["role"] = "assistant", ["content"] = said.Text.Length > 0 ? isOwn ? said.Text : Cleaned.Of(said.Text).Text : null };
        if (said.Calls.Count > 0)
        {
            line["tool_calls"] = List(said.Calls.Select(call =>
            {
                var one = new JsonObject
                {
                    ["id"] = call.Id, ["type"] = "function", ["function"] = new JsonObject { ["name"] = call.Name, ["arguments"] = Input(call, isOwn).ToJsonString(Plain) },
                };
                if (isOwn && call.Extra is { } extra) foreach (var (name, value) in extra) one[name] = value?.DeepClone();
                return one;
            }));
        }
        if (isOwn && said.Keep is { } keep) foreach (var (name, value) in keep) line[name] = value?.DeepClone();
        return line;
    }
}
