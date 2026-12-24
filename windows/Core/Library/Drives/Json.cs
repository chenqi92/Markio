using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Markio;

/// <summary>对面回的、要给对面写的 JSON。看不懂的一律当成服务器回坏了，绝不当成里面没有东西。</summary>
internal static class Json
{
    public static Trouble Broken() => new(TroubleCode.BadServer, "服务器的回应不完整");

    /// <summary>整个是一个对象，不是就报错。</summary>
    public static JsonElement Read(ReadOnlyMemory<byte> body) => Maybe(body) ?? throw Broken();

    /// <summary>不是对象就是空的。报错的原因常常不是 JSON，用这个看。</summary>
    public static JsonElement? Maybe(ReadOnlyMemory<byte> body)
    {
        try
        {
            using var page = JsonDocument.Parse(body);
            return page.RootElement.ValueKind == JsonValueKind.Object ? page.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>没有、是 <c>null</c>、自己不是对象的，都是空的。</summary>
    public static JsonElement? Get(this JsonElement at, string name) =>
        at.ValueKind == JsonValueKind.Object && at.TryGetProperty(name, out var one) && one.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ? one : null;

    public static string? Text(this JsonElement at, string name) => at.Get(name) is { ValueKind: JsonValueKind.String } one ? one.GetString() : null;

    public static long? Number(this JsonElement at, string name) => at.Get(name) is { ValueKind: JsonValueKind.Number } one && one.TryGetInt64(out var value) ? value : null;

    public static bool? Flag(this JsonElement at, string name) => at.Get(name)?.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };

    /// <summary>一串对象。不是一串就报错：少了这一项和里面是空的，是两回事。</summary>
    public static IEnumerable<JsonElement> List(this JsonElement at, string name) => at.Get(name) is { ValueKind: JsonValueKind.Array } all ? all.EnumerateArray() : throw Broken();

    public static DateTimeOffset? Date(this JsonElement at, string name) =>
        DateTimeOffset.TryParse(at.Text(name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date) ? date : null;

    /// <summary>写成带引号的一段。</summary>
    /// <param name="isPlain">只用 ASCII，放在头里的才要：别的字写成 <c>\u</c> 加四位，四个字节的写成两截。</param>
    public static string Quote(string text, bool isPlain = false)
    {
        var output = new StringBuilder(text.Length + 2).Append('"');
        foreach (var unit in text)
        {
            if (unit is '"' or '\\') output.Append('\\').Append(unit);
            else if (unit < ' ' || isPlain && unit >= '\x7f') output.Append(CultureInfo.InvariantCulture, $"\\u{(int)unit:x4}");
            else output.Append(unit);
        }
        return output.Append('"').ToString();
    }
}
