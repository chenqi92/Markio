using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Markio.Chat;

/// <summary>
/// 别的软件来借工具时说的那种话（Model Context Protocol）。问一句答一句，前后不记账。
/// 照 2026-07-28 版写的：版本和能力每一句都带着，HTTP 头要和正文对得上；早两版先打招呼的也接。
/// </summary>
internal static class Mcp
{
    /// <summary>现在的版本。</summary>
    public const string Current = "2026-07-28";

    /// <summary>先打招呼的那两版，新的在前。</summary>
    public static readonly IReadOnlyList<string> Legacy = ["2025-11-25", "2025-06-18"];

    private const string Meta = "io.modelcontextprotocol/";
    private const int NotJson = -32700, NotRequest = -32600, NoMethod = -32601, BadInput = -32602, Broken = -32603, HeadersDiffer = -32020, NoSuchVersion = -32022;

    /// <summary>别的软件只能读。</summary>
    public static readonly IReadOnlyList<Tool> Tools = [.. Shared.Tools.Where(tool => !tool.Writes)];

    /// <summary>回过去的。<paramref name="Body"/> 空的就只有状态。</summary>
    public sealed record Reply(int Status, string? Body = null, bool IsStream = false);

    private sealed class Refusal(int status, int code, string message, JsonObject? data = null) : Exception(message)
    {
        public int Status => status;
        public int Code => code;
        public JsonObject? More => data;
    }

    /// <param name="header">这次 HTTP 的头，没有的是空。</param>
    /// <param name="use">真的去翻笔记。</param>
    public static async Task<Reply> Answer(string body, Func<string, string?> header, Func<string, JsonObject, Task<Butler.Deed>> use)
    {
        JsonNode? id = null;
        try
        {
            JsonNode? all;
            try
            {
                all = JsonNode.Parse(body, documentOptions: new JsonDocumentOptions { MaxDepth = 32 });
            }
            catch (JsonException)
            {
                throw new Refusal(400, NotJson, "Parse error");
            }
            if (all is not JsonObject said || Words(said["jsonrpc"]) != "2.0" || Words(said["method"]) is not { } method) throw new Refusal(400, NotRequest, "Send one JSON-RPC request per POST");
            if (!said.ContainsKey("id")) return new Reply(202);
            if (said["id"] is not JsonValue own || own.GetValueKind() is not (JsonValueKind.String or JsonValueKind.Number)) throw new Refusal(400, NotRequest, "The id must be a string or an integer");
            id = own.DeepClone();
            if (said["params"] is not (null or JsonObject)) throw new Refusal(400, BadInput, "params must be an object");
            var input = said["params"] as JsonObject ?? [];
            var isModern = IsModern(method, input, header);
            if (isModern && method == "subscriptions/listen") return new Reply(200, Listen(id), IsStream: true);
            var result = method switch
            {
                "initialize" when !isModern => Hello(input),
                "ping" when !isModern => [],
                "server/discover" when isModern => Discover(),
                "tools/list" => List(input, isModern),
                "tools/call" => await Call(input, use).ConfigureAwait(false),
                _ => throw new Refusal(isModern ? 404 : 200, NoMethod, "Method not found"),
            };
            if (isModern)
            {
                result["resultType"] = "complete";
                result["_meta"] = new JsonObject { [Meta + "serverInfo"] = Self() };
            }
            return new Reply(200, Write(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result }));
        }
        catch (Refusal why)
        {
            var error = new JsonObject { ["code"] = why.Code, ["message"] = why.Message };
            if (why.More is not null) error["data"] = why.More;
            var answer = new JsonObject { ["jsonrpc"] = "2.0" };
            if (id is not null) answer["id"] = id;
            answer["error"] = error;
            return new Reply(why.Status, Write(answer));
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // 里面坏了，不把细节说给外面。
            return new Reply(200, Write(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = Broken, ["message"] = "Internal error" } }));
        }
    }

    private static string? Words(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? words) ? words : null;

    private static string Write(JsonObject all) => all.ToJsonString(Plain);

    private static readonly JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static JsonObject Self() => new() { ["name"] = "Markio", ["version"] = typeof(Mcp).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "2.0" };

    // 哪一版

    /// <summary>是现在这一版的说法。头和正文对不上、版本不认得，当场说清楚。</summary>
    private static bool IsModern(string method, JsonObject input, Func<string, string?> header)
    {
        var (meta, head) = (input["_meta"] as JsonObject, header("MCP-Protocol-Version"));
        var version = Words(meta?[Meta + "protocolVersion"]);
        // 老的不带版本就来打招呼；打过招呼的头上带着老版本，或者什么都不带。
        if (version is null && (method == "initialize" || head is null || Legacy.Contains(head))) return false;
        if (version is not null && head is null) throw new Refusal(400, HeadersDiffer, "Header mismatch: MCP-Protocol-Version is missing");
        if (version is not null && head != version) throw new Refusal(400, HeadersDiffer, "Header mismatch: MCP-Protocol-Version does not match the body");
        if (Legacy.Contains(head!)) return false;
        if (head != Current)
        {
            var known = new JsonArray([Current, .. Legacy.Select(one => (JsonNode)one)]);
            throw new Refusal(400, NoSuchVersion, "Unsupported protocol version", new JsonObject { ["supported"] = known, ["requested"] = head });
        }
        if (version is null || meta![Meta + "clientCapabilities"] is not JsonObject) throw new Refusal(400, BadInput, "_meta needs protocolVersion and clientCapabilities");
        if (header("Mcp-Method") != method) throw new Refusal(400, HeadersDiffer, "Header mismatch: Mcp-Method does not match the body");
        if (method == "tools/call" && Plainly(header("Mcp-Name")) != Words(input["name"])) throw new Refusal(400, HeadersDiffer, "Header mismatch: Mcp-Name does not match the body");
        return true;
    }

    /// <summary>头里放不下的字会包成 <c>=?base64?…?=</c>。</summary>
    private static string? Plainly(string? value)
    {
        const string head = "=?base64?", tail = "?=";
        if (value is null || value.Length < head.Length + tail.Length || !value.StartsWith(head, StringComparison.Ordinal) || !value.EndsWith(tail, StringComparison.Ordinal)) return value;
        try
        {
            return new UTF8Encoding(false, true).GetString(Convert.FromBase64String(value[head.Length..^tail.Length]));
        }
        catch (Exception error) when (error is FormatException or ArgumentException)
        {
            return null;
        }
    }

    // 几句回话

    private static JsonObject Hello(JsonObject input) => new()
    {
        ["protocolVersion"] = Words(input["protocolVersion"]) is { } asked && Legacy.Contains(asked) ? asked : Legacy[0],
        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() }, ["serverInfo"] = Self(),
    };

    private static JsonObject Discover() => new()
    {
        ["supportedVersions"] = new JsonArray([Current, .. Legacy.Select(one => (JsonNode)one)]), ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
        ["ttlMs"] = 3_600_000, ["cacheScope"] = "public",
    };

    /// <summary>工具不会变，没有什么好通知的：答应一声，就好好收尾，不占着一条线。</summary>
    private static string Listen(JsonNode id)
    {
        JsonObject Mine() => new() { [Meta + "subscriptionId"] = id.DeepClone() };
        var heard = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/subscriptions/acknowledged", ["params"] = new JsonObject { ["_meta"] = Mine(), ["notifications"] = new JsonObject() } };
        var over = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = new JsonObject { ["resultType"] = "complete", ["_meta"] = Mine() } };
        return $"data: {Write(heard)}\n\ndata: {Write(over)}\n\n";
    }

    private static JsonObject List(JsonObject input, bool isModern)
    {
        if (input["cursor"] is not null) throw new Refusal(isModern ? 400 : 200, BadInput, "Invalid cursor");
        var result = new JsonObject
        {
            ["tools"] = new JsonArray([.. Tools.Select(tool => new JsonObject
            {
                ["name"] = tool.Name, ["description"] = tool.Description, ["inputSchema"] = tool.Input.DeepClone(),
                ["annotations"] = new JsonObject { ["readOnlyHint"] = true, ["openWorldHint"] = false },
            })]),
        };
        if (isModern) (result["ttlMs"], result["cacheScope"]) = (3_600_000, "public");
        return result;
    }

    private static async Task<JsonObject> Call(JsonObject input, Func<string, JsonObject, Task<Butler.Deed>> use)
    {
        if (Words(input["name"]) is not { } name || Tools.All(tool => tool.Name != name)) throw new Refusal(200, BadInput, "Unknown tool");
        if (input["arguments"] is not (null or JsonObject)) throw new Refusal(200, BadInput, "arguments must be an object");
        var done = await use(name, input["arguments"] as JsonObject ?? []).ConfigureAwait(false);
        return new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = done.Text.Text }), ["isError"] = done.IsError };
    }
}
