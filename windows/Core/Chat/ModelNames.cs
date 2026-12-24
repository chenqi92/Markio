using System.Text.Json;
using System.Text.Json.Nodes;

namespace Markio.Chat;

/// <summary>名单里的一个模型。</summary>
/// <param name="Context">上下文多长，没说的是空的。</param>
public sealed record ModelName(string Id, string Name, int? Context = null)
{
    /// <summary>名字里有这几个字的。打全了的排最前面，回车选的就是它；名单上没有的，照打的那样也能用，放在最后。</summary>
    public static IReadOnlyList<ModelName> Matching(IReadOnlyList<ModelName> all, string words)
    {
        var goal = words.Trim();
        if (goal.Length == 0) return all;
        bool Has(string name) => name.Contains(goal, StringComparison.OrdinalIgnoreCase);
        bool Is(string name) => name.Equals(goal, StringComparison.OrdinalIgnoreCase);
        List<ModelName> found = [.. all.Where(one => Has(one.Id) || Has(one.Name)).OrderBy(one => one.Id == goal ? 0 : Is(one.Id) ? 1 : Is(one.Name) ? 2 : 3)];
        if (all.All(one => one.Id != goal)) found.Add(new ModelName(goal, ""));
        return found;
    }
}

/// <summary>有哪些模型，问对面要。</summary>
internal static class ModelNames
{
    /// <summary>名单再长也不会有这么多页，免得对面让人没完没了地翻。</summary>
    private const int MostPages = 20;

    public static string Path(Provider provider) => provider.Wire == Wire.Messages ? "/v1/models?limit=1000" : "/models";

    public static async Task<IReadOnlyList<ModelName>> All(Route route, IStreams web, CancellationToken cancel, bool areVectors = false)
    {
        var all = new List<ModelName>();
        Uri? next = Phrasing.Link(route, Path(route.Provider));
        for (var page = 0; page < MostPages && next is not null; page++)
        {
            await using var flow = await web.Open(new HttpAsk("GET", next, Phrasing.Headers(route, false)), Outlet.Patience, cancel).ConfigureAwait(false);
            var body = await flow.Text(16 << 20, cancel).ConfigureAwait(false);
            if (flow.Status is < 200 or >= 300) throw new Trouble(TroubleCode.BadServer, Mishap.Of(flow.Status, body, null, int.MaxValue).Words);
            if (Outlet.IsPage(body)) throw new Trouble(TroubleCode.BadServer, Mishap.Of(Hearing.WebPage, "").Words);
            JsonNode? node;
            try
            {
                node = JsonNode.Parse(body);
            }
            catch (JsonException error)
            {
                throw new Trouble(TroubleCode.BadServer, "这个地址给的不是模型名单", error);
            }
            var (names, more) = Read(route.Provider, next, node, areVectors);
            all.AddRange(names);
            next = more;
        }
        return [.. all.DistinctBy(one => one.Id)];
    }

    /// <summary>一页名单，和下一页在哪里。</summary>
    /// <param name="areVectors">只要算意思的那一类，平常说话的不要。</param>
    public static (IReadOnlyList<ModelName> Names, Uri? Next) Read(Provider provider, Uri from, JsonNode? body, bool areVectors = false)
    {
        // 多数包在 data 里，也有直接给一个数组的。
        var list = body as JsonArray ?? body?["data"] as JsonArray ?? body?["models"] as JsonArray ?? [];
        var all = list.OfType<JsonObject>().Select(one => (Node: one, Id: Bare(Text(one["id"]) ?? Text(one["name"]) ?? ""))).Where(it => it.Id.Length > 0 && (areVectors ? IsVector(it.Id) || IsVector(Text(it.Node["type"]) ?? "") : !IsHidden(it.Id) && !IsHidden(Text(it.Node["type"]) ?? ""))).ToList();
        // 说了什么时候出来的，新的在前。
        if (provider.Wire == Wire.Completions) all = [.. all.OrderByDescending(it => Number(it.Node["created"]) ?? 0)];
        var names = all.ConvertAll(it => new ModelName(it.Id, Bare(Text(it.Node["display_name"]) ?? Text(it.Node["name"]) ?? it.Id),
            (int?)(Number(it.Node["context_length"]) ?? Number(it.Node["max_input_tokens"]) ?? Number(it.Node["context_window"]) ?? Number(it.Node["max_context_length"]))));
        var next = body is JsonObject page && page["has_more"] is JsonValue more && more.TryGetValue(out bool hasMore) && hasMore && Text(page["last_id"]) is { } last
            ? new Uri($"{Bare(from)}&after_id={Uri.EscapeDataString(last)}") : null;
        return (names, next);
    }

    private static string Bare(Uri from)
    {
        var at = from.OriginalString.IndexOf("&after_id=", StringComparison.Ordinal);
        return at < 0 ? from.OriginalString : from.OriginalString[..at];
    }

    private static string Bare(string id) => id.StartsWith("models/", StringComparison.Ordinal) ? id[7..] : id;

    private static bool IsHidden(string words) => Shared.Hides.Any(one => words.Contains(one, StringComparison.OrdinalIgnoreCase));

    /// <summary>算意思的那一类，名字里多半看得出来。</summary>
    private static bool IsVector(string words) => new[] { "embed", "bge-", "gte-", "m3e", "e5-" }.Any(one => words.Contains(one, StringComparison.OrdinalIgnoreCase)) && !words.Contains("rerank", StringComparison.OrdinalIgnoreCase);

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static double? Number(JsonNode? node) => node is JsonValue value && value.TryGetValue(out double number) && number is > 0 and < int.MaxValue * 16.0 ? number : null;
}
