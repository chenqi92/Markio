using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Markio.Text;

namespace Markio.Tests.Text;

/// <summary><c>dialect/</c> 里的一条用例。几端的实现读的是同一份。</summary>
internal sealed class Case(string file, JsonObject fields)
{
    public string Name { get; } = fields["name"]?.GetValue<string>() ?? throw new InvalidDataException($"{file} 里有一条没有名字");

    public static string Folder { get; } = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Here())!, "../../../dialect"));

    private static string Here([CallerFilePath] string path = "") => path;

    /// <param name="known">认识的字段。多出来的多半是名字写错了，其实没检查，所以要报错。</param>
    public static List<Case> Load(string file, params string[] known)
    {
        var all = JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, file))) as JsonObject;
        if (all?["cases"] is not JsonArray cases || all.Any(it => it.Key is not ("about" or "cases"))) throw new InvalidDataException($"{file} 的样子不对");
        return [.. cases.Select(it =>
        {
            var item = new Case(file, it as JsonObject ?? throw new InvalidDataException($"{file} 里有一条不是对象"));
            var strange = item.Fields.Select(field => field.Key).Except(known).Where(key => key != "name").ToList();
            return strange.Count == 0 ? item : throw new InvalidDataException($"{file} 的“{item.Name}”里有不认识的 {string.Join("、", strange)}");
        })];
    }

    public JsonObject Fields => fields;

    public bool Has(string key) => fields.ContainsKey(key);

    public JsonNode? this[string key] => fields[key];

    public string Text(string key) => TryText(key) ?? throw new InvalidDataException($"“{Name}”里没有 {key}");

    public string? TryText(string key) => fields[key]?.GetValue<string>();

    public JsonObject Table(string key) => fields[key] as JsonObject ?? throw new InvalidDataException($"“{Name}”里没有 {key}");

    public static string[] Strings(JsonNode? node) => [.. ((JsonArray)node!).Select(it => it!.GetValue<string>())];

    /// <summary><paramref name="want"/> 写了的都要相等，没写的不管。列表的个数也要一样。对不上时说清楚是哪一处。</summary>
    public static string? Mismatch(JsonNode? mine, JsonNode? want, string path = "")
    {
        if (mine is JsonObject own && want is JsonObject wanted)
        {
            foreach (var (key, value) in wanted)
            {
                if (!own.TryGetPropertyValue(key, out var found)) return $"{path}：没有 {key} 这一项";
                if (Mismatch(found, value, $"{path}.{key}") is { } wrong) return wrong;
            }
            return null;
        }
        if (mine is JsonArray items && want is JsonArray others)
        {
            if (items.Count != others.Count) return $"{path}：有 {items.Count} 个，应该是 {others.Count} 个\n{items.ToJsonString()}\n{others.ToJsonString()}";
            return items.Select((it, at) => Mismatch(it, others[at], $"{path}[{at}]")).FirstOrDefault(it => it is not null);
        }
        return JsonNode.DeepEquals(mine, want) ? null : $"{path}：{mine?.ToJsonString() ?? "null"}，应该是 {want?.ToJsonString() ?? "null"}";
    }

    /// <summary>写成用例的样子：字段名照用例，位置换成从原文切出来的文字。</summary>
    public static JsonObject Json(Analysis found, string text)
    {
        return new JsonObject
        {
            ["title"] = found.Title,
            ["front"] = found.Front is not { } front ? null : new JsonObject
            {
                ["span"] = text.Cut(front.Range),
                ["fields"] = List(front.Fields, it => new JsonObject { ["key"] = it.Key, ["value"] = Value(it.Value), ["span"] = text.Cut(it.Range) }),
            },
            ["headings"] = List(found.Headings, it => new JsonObject { ["level"] = it.Level, ["text"] = it.Text, ["anchor"] = it.Anchor, ["span"] = text.Cut(it.Range) }),
            ["links"] = List(found.Links, it => new JsonObject
            {
                ["kind"] = NameOf(it.Kind), ["target"] = it.Target, ["anchor"] = it.Anchor, ["label"] = it.Label,
                ["span"] = text.Cut(it.Range), ["target_span"] = text.Cut(it.TargetRange), ["external"] = it.IsExternal,
            }),
            ["tags"] = List(found.Tags, it => new JsonObject { ["name"] = it.Name, ["span"] = text.Cut(it.Range) }),
            ["tasks"] = List(found.Tasks, it => new JsonObject { ["done"] = it.IsDone, ["text"] = it.Text, ["span"] = text.Cut(it.Range), ["mark"] = text.Cut(it.Mark) }),
            ["blocks"] = List(found.Blocks, it => new JsonObject { ["kind"] = NameOf(it.Kind), ["text"] = it.Text, ["section"] = it.Section, ["span"] = text.Cut(it.Range), ["id"] = it.Id }),
        };

        static JsonArray List<T>(IEnumerable<T> items, Func<T, JsonNode> write) => [.. items.Select(write)];
    }

    /// <summary>用例里写的名字，走的是存盘时的那一套。</summary>
    public static string NameOf<T>(T value) where T : struct, Enum => System.Text.Json.JsonSerializer.SerializeToNode(value)!.GetValue<string>();

    private static JsonNode? Value(FrontValue value) => value switch
    {
        FrontValue.Bool it => it.Value,
        FrontValue.Number it => Number(it.Value),
        FrontValue.Text it => it.Value,
        FrontValue.List it => new JsonArray([.. it.Items.Select(item => (JsonNode)item)]),
        FrontValue.Raw it => new JsonObject { ["raw"] = it.Value },
        _ => null,
    };

    /// <summary>用例里写的是 3，不是 3.0，比的时候要写成一样。</summary>
    private static JsonNode Number(double value) => value == Math.Truncate(value) && Math.Abs(value) < 1e15 ? (long)value : value;

    public static FrontValue Value(JsonNode? node) => node switch
    {
        JsonArray items => new FrontValue.List([.. Strings(items)]),
        JsonObject raw => new FrontValue.Raw(raw["raw"]!.GetValue<string>()),
        JsonValue value when value.TryGetValue(out bool flag) => new FrontValue.Bool(flag),
        JsonValue value when value.TryGetValue(out string? text) => new FrontValue.Text(text),
        JsonValue value => new FrontValue.Number(value.GetValue<double>()),
        _ => throw new InvalidDataException("不是属性的值"),
    };
}
