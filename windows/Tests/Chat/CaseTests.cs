using System.Text;
using System.Text.Json.Nodes;
using Markio.Chat;
using Markio.Tests.Library;
using Markio.Tests.Text;
using Markio.Text;
using Xunit;
using Line = Markio.Chat.Line;

namespace Markio.Tests.Chat;

/// <summary>几端共用的用例，<c>ai/cases/</c> 里的每一个文件、每一条都跑。</summary>
public class CaseTests : Bench
{
    private static readonly string Folder = Path.GetFullPath(Path.Combine(Case.Folder, "../ai"));

    /// <summary>哪个文件归谁跑。名单照磁盘上的来：多出来一个没有人跑的，这一条就不过。</summary>
    private static readonly Dictionary<string, Action<JsonObject>> Runners = new()
    {
        ["after.json"] = Afters, ["clean.json"] = Clean, ["errors.json"] = Errors, ["find.json"] = Find, ["held.json"] = Held, ["models.json"] = Models, ["place.json"] = Places, ["request.json"] = Requests, ["stream.json"] = Streams, ["tidy.json"] = Tidy,
    };

    public static TheoryData<string> Files => [.. Directory.GetFiles(Path.Combine(Folder, "cases")).Select(file => Path.GetFileName(file)!).Union(Runners.Keys).Order()];

    [Theory, MemberData(nameof(Files))]
    public void 共用的用例(string file)
    {
        Assert.True(Runners.ContainsKey(file), $"{file} 没有人跑");
        Runners[file]((JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, "cases", file)))!);
    }

    [Fact]
    public void 名单和共用的那一份一字不差()
    {
        Assert.Equal(Read("providers.json")["providers"]!.AsArray().Count, Shared.Providers.Count);
        Assert.Equal(Read("tasks.json")["tasks"]!.AsArray().Select(it => it!["id"]!.GetValue<string>()), Shared.Tasks.Select(it => it.Id));
        Assert.Equal(Read("tools.json")["tools"]!.AsArray().Select(it => it!["name"]!.GetValue<string>()), Shared.Tools.Select(it => it.Name));
        foreach (var (one, node) in Shared.Tools.Zip(Read("tools.json")["tools"]!.AsArray())) Assert.True(JsonNode.DeepEquals(one.Input, node!["input"]));
        Assert.Equal(Read("secrets.json")["rules"]!.AsArray().Select(it => it!["pattern"]!.GetValue<string>()), Shared.Secrets.Rules.Select(it => it.Pattern));
        Assert.Equal(Read("secrets.json")["columns"]!.AsArray().Count, Shared.Secrets.Columns.Count);
        Assert.All(Shared.Providers, one => Assert.True(one.Base.Length == 0 ? one.Local : one.Local || one.Base.StartsWith("https://", StringComparison.Ordinal)));
        Assert.True(Shared.Provider("custom") is { Local: true, Keyless: true });
        // 不认识的字段要报错，不能悄悄漏掉。
        Assert.Throws<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize<Provider>("""{"id":"a","name":"a","wire":"openai","base":"","新的":1}""", Shared.Strict));
        Assert.Throws<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize<Provider>("""{"id":"a","wire":"openai","base":""}""", Shared.Strict));
    }

    private static JsonObject Read(string file) => (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, file)))!;

    // 读

    private static void Known(JsonObject node, params ReadOnlySpan<string> known)
    {
        foreach (var (key, _) in node) Assert.True(known.Contains(key), $"不认识的字段 {key}：{node.ToJsonString()}");
    }

    private static IEnumerable<JsonObject> All(JsonObject file, params string[] known)
    {
        Known(file, "about", "cases");
        foreach (var one in file["cases"]!.AsArray().Cast<JsonObject>())
        {
            Known(one, ["name", .. known]);
            yield return one;
        }
    }

    /// <summary>拆开写的先连起来。</summary>
    private static string Words(JsonNode? node) => node is JsonArray parts ? string.Concat(parts.Select(it => it!.GetValue<string>())) : node?.GetValue<string>() ?? "";

    private static void Same(JsonObject at, object? want, object? got) => Assert.True(Equals(want, got), $"“{at["name"]}”要 {want ?? "空的"}，是 {got ?? "空的"}");

    private static void SameJson(JsonObject at, JsonNode? want, JsonNode? got) =>
        Assert.True(JsonNode.DeepEquals(want, got), $"“{at["name"]}”要\n{want?.ToJsonString()}\n是\n{got?.ToJsonString()}");

    // 跑

    private static void Clean(JsonObject file)
    {
        foreach (var one in All(file, "text", "out", "count"))
        {
            var cleaned = Cleaned.Of(Words(one["text"]));
            Same(one, Words(one["out"]), cleaned.Text);
            Same(one, one["count"]!.GetValue<int>(), cleaned.Count);
        }
    }

    /// <summary>几十兆的一篇只洗到装得下的那一行，藏掉的要和洗整篇时一样。</summary>
    [Theory]
    [InlineData("cases/clean.json")]
    [InlineData("cases/held.json")]
    public void 断在哪一行_藏的都和整篇一样(string file)
    {
        foreach (var one in Read(file)["cases"]!.AsArray().Cast<JsonObject>())
        {
            var text = Words(one["text"]);
            for (var at = text.IndexOf('\n'); at >= 0; at = text.IndexOf('\n', at + 1)) Same(one, Cleaned.Of(text, new Span(0, at)).Text, Cleaned.Of(text[..at]).Text);
        }
    }

    private static void Held(JsonObject file)
    {
        foreach (var one in All(file, "text", "part", "out", "replies"))
        {
            var (text, part) = (Words(one["text"]), one["part"] is { } own ? Words(own) : null);
            var from = part is null ? 0 : text.IndexOf(part, StringComparison.Ordinal);
            Assert.True(from >= 0, $"“{one["name"]}”里没有这一段");
            var cleaned = Cleaned.Of(text, new Span(from, from + (part ?? text).Length)).Numbered();
            Same(one, Words(one["out"]), cleaned.Text);
            foreach (var reply in one["replies"]!.AsArray().Cast<JsonObject>())
            {
                Known(reply, "text", "out");
                Same(one, reply["out"]?.GetValue<string>(), cleaned.Restore(Words(reply["text"])));
            }
        }
    }

    private static void Tidy(JsonObject file)
    {
        foreach (var one in All(file, "before", "text", "out", "isAfter")) Same(one, Words(one["out"]), Tidied.Of(Words(one["text"]), Words(one["before"]), one["isAfter"]?.GetValue<bool>() == true));
    }

    /// <summary>【】括着的那一段，和去掉以后的字。没有括着的是空的。</summary>
    private static (string Text, Span? Range) Picked(string text)
    {
        var (from, to) = (text.IndexOf('【'), text.IndexOf('】'));
        return from < 0 ? (text, null) : (text.Remove(to, 1).Remove(from, 1), new Span(from, to - 1));
    }

    private static void Places(JsonObject file)
    {
        foreach (var one in All(file, "was", "now"))
        {
            var ((was, range), (now, want)) = (Picked(Words(one["was"])), Picked(Words(one["now"])));
            Same(one, want, Aim.Place(was, range!.Value, now));
        }
    }

    private static void Afters(JsonObject file)
    {
        foreach (var one in All(file, "text", "line"))
        {
            // 换行是一个字还是两个字，都是那一行。
            foreach (var newline in (string[])["\n", "\r\n"])
            {
                var (text, range) = Picked(Words(one["text"]).Replace("\n", newline));
                var at = Aim.After(text, range!.Value);
                Same(one, one["line"]!.GetValue<int>(), text.AsSpan(0, at).Count('\n') + 1);
                Assert.True(at == text.Length || text.AsSpan(at).StartsWith(newline), $"“{one["name"]}”不在行尾");
            }
        }
    }

    private static void Errors(JsonObject file)
    {
        foreach (var one in All(file, "status", "body", "after", "tries", "say", "more", "retry", "wait"))
        {
            var mishap = Mishap.Of(one["status"]!.GetValue<int>(), Words(one["body"]), one["after"]?.GetValue<string>(), one["tries"]?.GetValue<int>() ?? 0);
            Same(one, Words(one["say"]), mishap.Say);
            Same(one, one["more"]?.GetValue<string>(), mishap.More);
            Same(one, one["retry"]?.GetValue<bool>() == true, mishap.Wait is not null);
            Same(one, one["wait"]?.GetValue<double>(), mishap.Wait?.TotalSeconds);
        }
    }

    private static void Models(JsonObject file)
    {
        foreach (var one in All(file, "provider", "url", "body", "out", "next"))
        {
            var provider = Shared.Provider(Words(one["provider"]))!;
            var from = Phrasing.Link(new Route(provider, "", provider.Base, ""), ModelNames.Path(provider));
            Same(one, Words(one["url"]), from.OriginalString);
            var (names, next) = ModelNames.Read(provider, from, one["body"]);
            SameJson(one, one["out"], new JsonArray([.. names.Select(it => new JsonArray(it.Id, it.Name, it.Context))]));
            Same(one, one["next"]?.GetValue<string>(), next?.OriginalString);
            // 翻到最后一页，地址不会越接越长。
            if (next is not null) Same(one, next.OriginalString, ModelNames.Read(provider, next, one["body"]).Next?.OriginalString);
        }
    }

    private static void Requests(JsonObject file)
    {
        foreach (var one in All(file, "provider", "model", "base", "key", "system", "tools", "messages", "url", "headers", "body"))
        {
            var provider = Shared.Provider(Words(one["provider"]))!;
            var route = new Route(provider, Words(one["model"]), one["base"] is { } own ? Words(own) : provider.Base, one["key"] is { } key ? Words(key) : "K");
            var tools = one["tools"]?.AsArray().Cast<JsonObject>().Select(it =>
            {
                Known(it, "name", "description", "input");
                return new Tool(Words(it["name"]), Words(it["description"]), it["input"]!.AsObject());
            }).ToList();
            var ask = Phrasing.Of(route, new Speech(one["system"] is { } system ? Cleaned.Of(Words(system)) : null, [.. one["messages"]!.AsArray().Cast<JsonObject>().Select(LineOf)], tools));
            Same(one, Words(one["url"]), ask.Url.OriginalString);
            Same(one, "POST", ask.Method);
            SameJson(one, one["headers"], new JsonObject(ask.Headers.OrderBy(it => it.Key).Select(it => KeyValuePair.Create(it.Key, (JsonNode?)it.Value))));
            SameJson(one, one["body"], JsonNode.Parse(ask.Body!));
        }
    }

    private static Line LineOf(JsonObject node)
    {
        Known(node, "role", "text", "from", "content", "calls", "results");
        switch (Words(node["role"]))
        {
            case "user": return new Line.Asked(Cleaned.Of(Words(node["text"])));
            case "tool":
                return new Line.Found([.. node["results"]!.AsArray().Cast<JsonObject>().Select(it =>
                {
                    Known(it, "id", "text", "isError");
                    return new CallResult(Words(it["id"]), Cleaned.Of(Words(it["text"])), it["isError"]?.GetValue<bool>() == true);
                })]);
            case "assistant":
                var from = node["from"] is JsonArray both ? new Speaker(Words(both[0]), Words(both[1])) : null;
                if (node["content"] is JsonArray content) return Line.Said.Of(from, content);
                return new Line.Said(from, Words(node["text"]), [.. (node["calls"]?.AsArray() ?? []).Cast<JsonObject>().Select(it =>
                {
                    Known(it, "id", "name", "input", "extra");
                    return new Call(Words(it["id"]), Words(it["name"]), it["input"]!.AsObject(), it["extra"]?.AsObject());
                })]);
            case var role: throw new InvalidDataException($"不认识的 role {role}");
        }
    }

    private static void Streams(JsonObject file)
    {
        foreach (var one in All(file, "wire", "stream", "text", "thinking", "tools", "usage", "end", "error", "content", "keep"))
        {
            var bytes = Encoding.UTF8.GetBytes(Words(one["stream"]));
            // 整个喂、一个字节一个字节地喂，再照别的几种大小切。
            foreach (var size in (int[])[bytes.Length, 1, 2, 7, 64])
            {
                var hearing = new Hearing(Words(one["wire"]) == "anthropic" ? Wire.Messages : Wire.Completions);
                var heard = new List<Heard>();
                foreach (var chunk in bytes.Chunk(Math.Max(1, size))) heard.AddRange(hearing.Feed(chunk));
                heard.AddRange(hearing.Close());
                Same(one, Words(one["text"]), string.Concat(heard.OfType<Heard.Text>().Select(it => it.Words)));
                Same(one, Words(one["thinking"]), string.Concat(heard.OfType<Heard.Thinking>().Select(it => it.Words)));
                SameJson(one, one["tools"] ?? new JsonArray(), new JsonArray([.. heard.OfType<Heard.Tool>().Select(it => Json(it.Call))]));
                SameJson(one, one["usage"], heard.OfType<Heard.Usage>().LastOrDefault() is { } usage ? new JsonArray(usage.In, usage.Out) : null);
                var end = Assert.IsType<Heard.End>(heard[^1]);
                Assert.Single(heard.OfType<Heard.End>());
                Same(one, Words(one["end"]), end.Kind.ToString().ToLowerInvariant());
                if (one["error"] is JsonObject error)
                {
                    Known(error, "code", "message");
                    Same(one, (Words(error["code"]), Words(error["message"])), (end.Code, end.Message));
                }
                if (one["content"] is { } content) SameJson(one, content, end.Content);
                SameJson(one, one["keep"], end.Keep);
            }
        }
    }

    private static JsonObject Json(Call call)
    {
        var node = new JsonObject { ["id"] = call.Id, ["name"] = call.Name, ["input"] = call.Input.DeepClone() };
        if (call.Extra is { } extra) node["extra"] = extra.DeepClone();
        return node;
    }

    private static void Find(JsonObject file)
    {
        Known(file, "about", "solid", "terms", "passages", "asks", "quotes");
        Assert.Equal(Case.Strings(file["solid"]).Order(), Question.Solid.Order());
        foreach (var one in file["terms"]!.AsArray().Cast<JsonObject>())
        {
            Known(one, "text", "out");
            Assert.Equal(Case.Strings(one["out"]).Order(StringComparer.Ordinal), Question.Terms(Words(one["text"])));
        }
        var passages = file["passages"]!.AsArray().Cast<JsonObject>().ToList();
        foreach (var one in passages) Known(one, "title", "section", "text");
        // 打分的是真的那份索引，不是另写一个：标题相同的放在一篇里，几段照先后排。
        using var folder = new Scratch();
        using var index = new SearchIndex(folder.File("找.sqlite"));
        var ids = new List<(DocId Doc, string Text)>();
        foreach (var same in passages.GroupBy(one => Words(one["title"])))
        {
            var id = Guid.NewGuid();
            var reading = new Reading([]);
            foreach (var one in same)
            {
                reading.Parts.Add(new Reading.Part(0, 0, Words(one["section"]), Words(one["text"]), new Span(ids.Count, ids.Count)));
                ids.Add((id, Words(one["text"])));
            }
            index.Put([new SearchIndex.Entry(new Shelf.Row(id, Guid.NewGuid(), $"{id}.md", default) { Title = same.Key }, reading)]);
        }
        Assert.Equal(passages.Select(one => Words(one["text"])), ids.Select(one => one.Text));
        foreach (var one in file["asks"]!.AsArray().Cast<JsonObject>())
        {
            Known(one, "question", "match", "found");
            one["name"] = Words(one["question"]);
            var (found, _) = index.Answers(Words(one["question"]), 3);
            SameJson(one, one["found"], new JsonArray([.. found.Select(it => new JsonArray(it.Range.Start, Round(it.Score), Round(it.Cover)))]));
            Same(one, Words(one["match"]), Question.Judge(found.Select(it => it.Cover)).ToString().ToLowerInvariant());
        }
        foreach (var one in file["quotes"]!.AsArray().Cast<JsonObject>())
        {
            Known(one, "passage", "question", "most", "out");
            one["name"] = Words(one["question"]);
            var (text, marks) = Question.Quote(ids[one["passage"]!.GetValue<int>()].Text, Question.Terms(Words(one["question"])), one["most"]!.GetValue<int>());
            foreach (var mark in marks.AsEnumerable().Reverse()) text = text.Insert(mark.End, "]").Insert(mark.Start, "[");
            Same(one, Words(one["out"]), text);
        }

        // 用例里写的是 1，不是 1.0，比的时候要写成一样。
        static JsonNode Round(double value) => Math.Round(value, 4) is var one && one == Math.Truncate(one) ? (long)one : (decimal)one;
    }
}
