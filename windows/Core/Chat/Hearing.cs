using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Markio.Chat;

/// <summary>说到哪里、为什么停。</summary>
public enum EndKind
{
    /// <summary>说完了；太长断了；要用工具；不肯答；出错了；没说完连接就断了。</summary>
    Done, Long, Tool, Refused, Failed, Cut,

    /// <summary>原样接着发一次就会往下说。</summary>
    Pause,

    /// <summary>人点了停。</summary>
    Stopped,
}

/// <summary>听到的一样。</summary>
public abstract record Heard
{
    private Heard() { }

    public sealed record Text(string Words) : Heard;

    public sealed record Thinking(string Words) : Heard;

    /// <summary>攒齐了才给。</summary>
    public sealed record Tool(Call Call) : Heard;

    /// <param name="In">读进去的，连同用缓存的。</param>
    public sealed record Usage(int In, int Out) : Heard;

    /// <param name="Content">原样的一块块，下次带回去。</param>
    /// <param name="Keep">附在外面、下次要带回去的。</param>
    public sealed record End(EndKind Kind, string? Code = null, string? Message = null, JsonArray? Content = null, JsonObject? Keep = null) : Heard;
}

/// <summary>一次回答，一个字节一个字节地听。怎么切成几包来，听出来的都一样。</summary>
internal sealed class Hearing(Wire wire)
{
    private readonly MemoryStream line = new();
    private readonly StringBuilder data = new();
    private readonly List<Heard> heard = [];

    /// <summary>不是流，一次给完的：整个攒着。</summary>
    private MemoryStream? whole;
    private bool isStarted, isOver;

    private EndKind? end;
    private (string Code, string Message)? fault;
    private int read, wrote;
    private bool hasUsage;

    /// <summary>已经出来过字，或者思考。</summary>
    public bool HasSpoken { get; private set; }

    public bool IsOver => isOver;

    /// <summary>回来的是网页，不是接口。对面不会这么说，是这里认出来的。</summary>
    public const string WebPage = "web_page";

    public IReadOnlyList<Heard> Feed(ReadOnlySpan<byte> bytes)
    {
        heard.Clear();
        if (!isStarted)
        {
            while (bytes.Length > 0 && bytes[0] is (byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'\t' or 0xEF or 0xBB or 0xBF) bytes = bytes[1..];
            if (bytes.Length == 0) return heard;
            isStarted = true;
            if (bytes[0] is (byte)'{') whole = new MemoryStream();
            // 要登录的、填错了地方的，回来的是一张网页。
            else if (bytes[0] is (byte)'<') Fail(WebPage, "");
        }
        if (whole is not null)
        {
            whole.Write(bytes);
            return heard;
        }
        while (!isOver && bytes.IndexOf((byte)'\n') is >= 0 and var at)
        {
            line.Write(bytes[..at]);
            bytes = bytes[(at + 1)..];
            Line();
        }
        if (!isOver) line.Write(bytes);
        return heard;
    }

    /// <summary>连接关了。说过停的算说完，没说过的是断了。</summary>
    public IReadOnlyList<Heard> Close()
    {
        heard.Clear();
        if (isOver) return heard;
        if (whole is not null) Whole();
        else
        {
            if (line.Length > 0) Line();
            Dispatch();
        }
        if (!isOver) Over();
        return heard;
    }

    private void Line()
    {
        var words = line.GetBuffer().AsSpan(0, (int)line.Length);
        if (words is [.. var rest, (byte)'\r']) words = rest;
        if (words.IsEmpty) Dispatch();
        // 冒号开头的是保活；event、id、retry 用不着，是哪一种里面写着。
        else if (words.StartsWith("data:"u8))
        {
            words = words[5..];
            if (words is [(byte)' ', ..]) words = words[1..];
            if (data.Length > 0) data.Append('\n');
            data.Append(Encoding.UTF8.GetString(words));
            // 有的家两条之间不空行。
            if (data.Length > 0 && data[^1] is '}' or ']') TryDispatch();
        }
        line.SetLength(0);
    }

    private void TryDispatch()
    {
        var text = data.ToString();
        if (text == "[DONE]" || Parse(text) is not null) Dispatch();
    }

    private static JsonObject? Parse(string text)
    {
        try
        {
            return JsonNode.Parse(text) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private void Dispatch()
    {
        if (data.Length == 0 || isOver) return;
        var text = data.ToString();
        data.Clear();
        if (text.Trim() == "[DONE]")
        {
            end ??= EndKind.Done;
            Over();
        }
        else if (Parse(text) is { } node) Take(node);
    }

    private void Take(JsonObject node)
    {
        try
        {
            if (wire == Wire.Messages) Event(node);
            else Chunk(node);
        }
        catch (Exception error) when (error is InvalidOperationException or FormatException or NullReferenceException)
        {
            // 样子不对的一条，跳过去。
        }
    }

    // 出来的

    private void Say(string? words)
    {
        if (string.IsNullOrEmpty(words)) return;
        HasSpoken = true;
        heard.Add(new Heard.Text(words));
    }

    private void Think(string? words)
    {
        if (string.IsNullOrEmpty(words)) return;
        HasSpoken = true;
        heard.Add(new Heard.Thinking(words));
    }

    /// <summary>有的家写成一张表，有的家就一句话。</summary>
    private void Fail(JsonNode error) => Fail(CodeOf(error), Text((error as JsonObject)?["message"]) ?? Text(error) ?? "");

    private void Fail(string code, string message)
    {
        fault = (code, message);
        end = EndKind.Failed;
        Over();
    }

    private void Over()
    {
        if (isOver) return;
        isOver = true;
        Drain();
        var tools = wire == Wire.Messages ? Finished() : Assembled();
        var kind = end ?? EndKind.Cut;
        // 出错、断了的那一次说的都不作数，工具一个都不做。
        if (kind is EndKind.Failed or EndKind.Cut) tools = [];
        foreach (var call in tools) heard.Add(new Heard.Tool(call));
        if (hasUsage) heard.Add(new Heard.Usage(read, wrote));
        // 停法写成 stop，可是有工具要做；说要用工具，可是没有一个是完整的。
        if (kind == EndKind.Done && tools.Count > 0) kind = EndKind.Tool;
        else if (kind == EndKind.Tool && tools.Count == 0) kind = EndKind.Cut;
        heard.Add(new Heard.End(kind, fault?.Code, fault?.Message, wire == Wire.Messages ? Content() : null, wire == Wire.Completions ? Keep(tools.Count > 0) : null));
    }

    private static EndKind Reason(string reason) => reason switch
    {
        "max_tokens" or "length" or "model_context_window_exceeded" => EndKind.Long,
        "tool_use" or "tool_calls" or "function_call" => EndKind.Tool,
        "refusal" or "content_filter" => EndKind.Refused,
        "pause_turn" => EndKind.Pause,
        _ => EndKind.Done,
    };

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static int? Number(JsonNode? node) => node is JsonValue value && value.TryGetValue(out int number) ? number : null;

    private static JsonObject? Table(string text) => text.Length == 0 ? [] : Parse(text);

    // 一块一块来的

    private sealed class Piece(JsonObject block)
    {
        public JsonObject Block => block;
        public StringBuilder Words { get; } = new();
        public StringBuilder Signature { get; } = new();
        public string Kind { get; } = Text(block["type"]) ?? "";
    }

    private readonly SortedDictionary<int, Piece> pieces = [];

    private void Event(JsonObject node)
    {
        switch (Text(node["type"]))
        {
            case "message_start":
                Count(node["message"]?["usage"]);
                break;
            case "content_block_start":
                var piece = pieces[node["index"]!.GetValue<int>()] = new Piece((JsonObject)node["content_block"]!.DeepClone());
                Grow(piece, piece.Kind == "text" ? Text(piece.Block["text"]) : null, piece.Kind == "thinking" ? Text(piece.Block["thinking"]) : null);
                break;
            case "content_block_delta":
                if (!pieces.TryGetValue(node["index"]!.GetValue<int>(), out var own)) break;
                var delta = node["delta"]!;
                Grow(own, Text(delta["text"]), Text(delta["thinking"]));
                if (Text(delta["partial_json"]) is { } more) own.Words.Append(more);
                if (Text(delta["signature"]) is { } signature) own.Signature.Append(signature);
                break;
            case "message_delta":
                if (Text(node["delta"]?["stop_reason"]) is { } reason) end = Reason(reason);
                Count(node["usage"]);
                break;
            case "message_stop":
                end ??= EndKind.Done;
                Over();
                break;
            case "error":
                Fail(node["error"] ?? node);
                break;
        }
    }

    private void Grow(Piece piece, string? text, string? thinking)
    {
        piece.Words.Append(text).Append(thinking);
        Say(text);
        Think(thinking);
    }

    private void Count(JsonNode? usage)
    {
        if (usage is not JsonObject) return;
        hasUsage = true;
        if (Number(usage["input_tokens"]) is { } input) read = input + (Number(usage["cache_read_input_tokens"]) ?? 0) + (Number(usage["cache_creation_input_tokens"]) ?? 0);
        if (Number(usage["output_tokens"]) is { } output) wrote = output;
    }

    private List<Call> Finished() =>
    [
        .. pieces.Values.Where(piece => piece.Kind == "tool_use").Select(piece => InputOf(piece) is { } input ? new Call(Text(piece.Block["id"]) ?? "", Text(piece.Block["name"]) ?? "", input) : null).OfType<Call>(),
    ];

    /// <summary>参数断在半截的不能当工具做。</summary>
    private static JsonObject? InputOf(Piece piece) => piece.Words.Length == 0 && piece.Block["input"] is JsonObject { Count: > 0 } ready ? (JsonObject)ready.DeepClone() : Table(piece.Words.ToString());

    private JsonArray? Content()
    {
        var all = new JsonArray();
        foreach (var piece in pieces.Values)
        {
            var block = (JsonObject)piece.Block.DeepClone();
            switch (piece.Kind)
            {
                case "text" when piece.Words.Length == 0:
                // 没有签名的思考带回去对面不认。
                case "thinking" when piece.Signature.Length == 0:
                    continue;
                case "text": block["text"] = piece.Words.ToString(); break;
                case "thinking": (block["thinking"], block["signature"]) = (piece.Words.ToString(), piece.Signature.ToString()); break;
                case "tool_use" when InputOf(piece) is not { } input: continue;
                case "tool_use": block["input"] = InputOf(piece); break;
            }
            all.Add(block);
        }
        return all.Count > 0 ? all : null;
    }

    // 一小截一小截来的

    /// <summary>攒着的一个工具。</summary>
    private sealed class Part
    {
        public string? Id { get; set; }
        public string Name { get; set; } = "";
        public StringBuilder Arguments { get; } = new();
        public JsonObject Extra { get; } = [];
    }

    private readonly SortedDictionary<int, Part> parts = [];
    private readonly SortedDictionary<int, JsonObject> details = [];
    private readonly StringBuilder reasoning = new();

    private void Chunk(JsonObject node)
    {
        if (node["error"] is { } error)
        {
            Fail(error);
            return;
        }
        if (node["usage"] is JsonObject usage)
        {
            hasUsage = true;
            (read, wrote) = (Number(usage["prompt_tokens"]) ?? read, Number(usage["completion_tokens"]) ?? wrote);
        }
        if (node["choices"] is not JsonArray { Count: > 0 } choices || choices[0] is not JsonObject choice) return;
        // 一次给完的写在 message 里。
        if ((choice["delta"] ?? choice["message"]) is JsonObject delta) Delta(delta);
        if (choice["error"] is { } wrong)
        {
            Fail(wrong);
            return;
        }
        if (Text(choice["finish_reason"]) is { } reason) end = Reason(reason);
    }

    private static string CodeOf(JsonNode error) => error is not JsonObject ? "" : Text(error["code"]) ?? Number(error["code"])?.ToString(CultureInfo.InvariantCulture) ?? Text(error["type"]) ?? "";

    private void Delta(JsonObject delta)
    {
        if (Text(delta["reasoning_content"]) is { } thought)
        {
            reasoning.Append(thought);
            Think(thought);
        }
        else Think(Text(delta["reasoning"]));
        if (delta["reasoning_details"] is JsonArray notes) foreach (var note in notes.OfType<JsonObject>()) Note(note);
        if (Text(delta["content"]) is { Length: > 0 } words) Open(words);
        if (delta["tool_calls"] is not JsonArray calls) return;
        foreach (var call in calls.OfType<JsonObject>())
        {
            var at = Number(call["index"]) ?? parts.Count;
            if (!parts.TryGetValue(at, out var part)) parts[at] = part = new Part();
            if (Text(call["id"]) is { Length: > 0 } id) part.Id = id;
            if (Text(call["function"]?["name"]) is { Length: > 0 } name) part.Name = name;
            part.Arguments.Append(Text(call["function"]?["arguments"]));
            if (call["extra_content"] is { } extra) part.Extra["extra_content"] = extra.DeepClone();
        }
    }

    /// <summary>同一个号码的拼成一条：字接起来，别的后来的算数。</summary>
    private void Note(JsonObject note)
    {
        var at = Number(note["index"]) ?? details.Count;
        if (!details.TryGetValue(at, out var known))
        {
            details[at] = (JsonObject)note.DeepClone();
            return;
        }
        foreach (var (name, value) in note)
        {
            if (value is null) continue;
            known[name] = name is "text" or "summary" or "data" && Text(known[name]) is { } old ? old + Text(value) : value.DeepClone();
        }
    }

    private List<Call> Assembled() =>
    [
        .. parts.Where(it => it.Value.Name.Length > 0).Select(it => Table(it.Value.Arguments.ToString().Trim()) is { } input
            ? new Call(it.Value.Id ?? $"call_{it.Key}", it.Value.Name, input, it.Value.Extra.Count > 0 ? it.Value.Extra : null) : null).OfType<Call>(),
    ];

    /// <summary>
    /// 分段的思考原样带回去。用着工具的那一轮，<c>reasoning_content</c> 也要还：有的家收不到就说请求不对。
    /// </summary>
    private JsonObject? Keep(bool hasTools)
    {
        var keep = new JsonObject();
        if (details.Count > 0) keep["reasoning_details"] = List(details.Values);
        if (hasTools && reasoning.Length > 0) keep["reasoning_content"] = reasoning.ToString();
        return keep.Count > 0 ? keep : null;
    }

    private static JsonArray List(IEnumerable<JsonNode> all) => new([.. all]);

    // 本机的模型把思考写在正文开头的 <think> 里

    private const string Opener = "<think>", Closer = "</think>";

    /// <summary>还没定是不是思考；在思考里；思考刚完，后面的空行不要；平常的字。</summary>
    private enum Place { Start, Inside, After, Open }

    private Place place;
    private string held = "";

    private void Open(string more)
    {
        if (place == Place.Open)
        {
            Say(more);
            return;
        }
        held += more;
        while (held.Length > 0)
        {
            switch (place)
            {
                case Place.Start:
                    var head = held.AsSpan().TrimStart();
                    if (head.Length < Opener.Length && Opener.AsSpan().StartsWith(head)) return;
                    if (head.StartsWith(Opener)) (place, held) = (Place.Inside, head[Opener.Length..].TrimStart().ToString());
                    else Pass();
                    break;
                case Place.Inside:
                    var stop = held.IndexOf(Closer, StringComparison.Ordinal);
                    if (stop >= 0)
                    {
                        Think(held[..stop].TrimEnd());
                        (place, held) = (Place.After, held[(stop + Closer.Length)..]);
                        break;
                    }
                    // 末尾可能是半个结尾，或者结尾前面的空行，先留着。
                    var keep = held.Length;
                    for (var size = Math.Min(Closer.Length - 1, held.Length); size > 0; size--)
                    {
                        if (!Closer.AsSpan().StartsWith(held.AsSpan(held.Length - size))) continue;
                        keep = held.Length - size;
                        break;
                    }
                    while (keep > 0 && char.IsWhiteSpace(held[keep - 1])) keep--;
                    // 刚开头的空行也不要。
                    Think(HasSpoken ? held[..keep] : held[..keep].TrimStart());
                    held = held[keep..];
                    return;
                case Place.After:
                    held = held.TrimStart();
                    if (held.Length == 0) return;
                    Pass();
                    break;
                default:
                    Pass();
                    break;
            }
        }

        void Pass()
        {
            (place, var words) = (Place.Open, held);
            held = "";
            Say(words);
        }
    }

    /// <summary>说完了，还留着的给出来。</summary>
    private void Drain()
    {
        var rest = held;
        held = "";
        if (place == Place.Inside) Think(rest.TrimEnd());
        else if (place == Place.Start) Say(rest);
    }

    // 一次给完的

    private void Whole()
    {
        if (Parse(Encoding.UTF8.GetString(whole!.GetBuffer(), 0, (int)whole.Length)) is not { } node) return;
        if (wire == Wire.Completions || node["error"] is not null)
        {
            if (node["error"] is { } error) Fail(error);
            else Take(node);
            return;
        }
        if (node["content"] is not JsonArray blocks) return;
        foreach (var (at, block) in blocks.OfType<JsonObject>().Index())
        {
            var piece = pieces[at] = new Piece((JsonObject)block.DeepClone());
            if (piece.Kind == "thinking") piece.Signature.Append(Text(block["signature"]));
            Grow(piece, piece.Kind == "text" ? Text(block["text"]) : null, piece.Kind == "thinking" ? Text(block["thinking"]) : null);
        }
        Count(node["usage"]);
        if (Text(node["stop_reason"]) is { } reason) end = Reason(reason);
    }
}
