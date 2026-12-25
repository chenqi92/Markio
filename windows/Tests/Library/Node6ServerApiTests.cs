using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace Markio.Tests.Library;

public class Node6ServerApiTests : LibraryBench
{
    private static string RepoRoot
    {
        get
        {
            var cur = new DirectoryInfo(AppContext.BaseDirectory);
            while (cur is not null)
            {
                if (File.Exists(Path.Combine(cur.FullName, "server", "internal", "web", "testdata", "api.json")))
                    return cur.FullName;
                cur = cur.Parent;
            }
            throw new InvalidOperationException("找不到仓库根目录 server/internal/web/testdata/api.json");
        }
    }

    private sealed class StepTransport : ITransport
    {
        public int NextStatus { get; set; } = 200;
        public Dictionary<string, string> NextHeaders { get; set; } = HttpAsk.Table();
        public byte[] NextBody { get; set; } = [];
        public HttpAsk? LastAsk { get; private set; }

        public Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel)
        {
            LastAsk = ask;
            return Task.FromResult(new HttpReply(NextStatus, NextHeaders, NextBody));
        }
    }

    [Fact]
    public async Task 逐条回放服务端testdata_api_json全部契约步骤()
    {
        var fixturePath = Path.Combine(RepoRoot, "server", "internal", "web", "testdata", "api.json");
        var root = JsonNode.Parse(await File.ReadAllTextAsync(fixturePath, Encoding.UTF8))!.AsObject();
        var baseAddress = root["address"]!.GetValue<string>();
        var fixedQuestionId = root["id"]!.GetValue<string>();
        var steps = root["steps"]!.AsArray().OfType<JsonObject>().ToList();
        Assert.NotEmpty(steps);

        var transport = new StepTransport();
        var goodClient = new ServerApiClient(
            baseAddress,
            "",
            new ServerApiClient.AuthStyle.Basic("device", "secret-key"),
            transport);
        var lastEtagByResource = new Dictionary<string, string>(StringComparer.Ordinal);

        for (var idx = 0; idx < steps.Count; idx++)
        {
            var stepSeq = idx + 1;
            var step = steps[idx];
            var stepName = step["name"]?.GetValue<string>() ?? $"step-{stepSeq}";
            var method = step["method"]!.GetValue<string>();
            var resolvedPath = step["path"]!.GetValue<string>().Replace("{id}", fixedQuestionId, StringComparison.Ordinal);
            var expectedStatus = step["status"]!.GetValue<int>();
            var authKind = step["auth"]?.GetValue<string>() ?? "basic";
            var contentTypeOverride = step["contentType"]?.GetValue<string>();

            var client = authKind switch
            {
                "none" => new ServerApiClient(baseAddress, "", ServerApiClient.AuthStyle.None.It, transport),
                "wrong" => new ServerApiClient(baseAddress, "", new ServerApiClient.AuthStyle.Bearer("wrong-token"), transport),
                "bearer" => new ServerApiClient(baseAddress, "", new ServerApiClient.AuthStyle.Bearer("secret-key"), transport),
                _ => goodClient,
            };

            var replyNode = step["reply"];
            var replyBytes = replyNode is not null ? Encoding.UTF8.GetBytes(replyNode.ToJsonString()) : [];
            var etag = expectedStatus == 200 ? $"\"etag-{stepSeq}\"" : null;
            transport.NextStatus = expectedStatus;
            transport.NextHeaders = etag is not null
                ? HttpAsk.Table(("ETag", etag), ("Content-Type", "application/json; charset=utf-8"))
                : HttpAsk.Table();
            transport.NextBody = replyBytes;

            var sub = resolvedPath["/api/v1".Length..];
            var resourceKey = sub.EndsWith("/messages", StringComparison.Ordinal)
                ? sub[..^"/messages".Length]
                : sub;

            var ifNoneMatchArg = step["ifNoneMatch"]?.GetValue<string>() switch
            {
                "last" => lastEtagByResource.GetValueOrDefault(resourceKey),
                "old" => "\"outdated-etag\"",
                _ => null,
            };
            var ifMatchArg = step["ifMatch"]?.GetValue<string>() switch
            {
                "last" => lastEtagByResource.GetValueOrDefault(resourceKey),
                "old" => "\"outdated-etag\"",
                _ => null,
            };

            var bodyObj = step["body"] as JsonObject;
            if (contentTypeOverride is not null || bodyObj?.ContainsKey("docz") == true)
            {
                var ex = await Assert.ThrowsAsync<ServerApiError>(() => client.PutBook("茶", docs: [], ifMatch: ifMatchArg));
                Assert.Equal(expectedStatus, ex.Status);
                continue;
            }

            try
            {
                if (sub == "/site")
                {
                    var site = await client.ProbeSite(ifNoneMatchArg);
                    Assert.NotNull(site);
                    Assert.Equal("茶馆", site.Name);
                    Assert.Equal(1, site.Waiting);
                }
                else if (sub == "/books")
                {
                    var (books, _) = await client.ListBooks(ifNoneMatchArg);
                    Assert.Equal(2, books.Count);
                }
                else if (sub.StartsWith("/book?folder=", StringComparison.Ordinal))
                {
                    var folder = Uri.UnescapeDataString(sub["/book?folder=".Length..]);
                    if (method == "GET")
                    {
                        var detail = await client.GetBook(folder, ifNoneMatchArg);
                        Assert.Equal(folder, detail.Summary.Folder);
                    }
                    else if (method == "PUT")
                    {
                        var docs = (bodyObj?["docs"] as JsonArray)?.Select(n => n!.GetValue<string>()).ToList();
                        var auto = bodyObj?["auto"]?.GetValue<bool>();
                        var few = bodyObj?["few"]?.GetValue<bool>();
                        var detail = await client.PutBook(folder, docs, auto, few, ifMatchArg);
                        Assert.Equal(folder, detail.Summary.Folder);
                    }
                    else if (method == "DELETE")
                    {
                        await client.DeleteBook(folder, ifMatchArg);
                    }
                }
                else if (sub.StartsWith("/note?path=", StringComparison.Ordinal))
                {
                    var path = Uri.UnescapeDataString(sub["/note?path=".Length..]);
                    if (method == "GET")
                    {
                        var note = await client.GetNote(path, ifNoneMatchArg);
                        Assert.Equal(path, note.Path);
                    }
                    else if (method == "PUT")
                    {
                        var few = bodyObj?["few"]?.GetValue<bool>();
                        var note = await client.PutNote(path, few, ifMatchArg);
                        Assert.Equal(path, note.Path);
                    }
                    else if (method == "DELETE")
                    {
                        var note = await client.DeleteNote(path, ifMatchArg);
                        Assert.False(note.IsPublic);
                    }
                }
                else if (sub.StartsWith("/questions?state=", StringComparison.Ordinal))
                {
                    var state = sub["/questions?state=".Length..];
                    var page = await client.ListQuestions(state, ifNoneMatchArg);
                    Assert.Equal(1, page.Waiting);
                    Assert.Equal(fixedQuestionId, page.Questions[0].Id);
                }
                else if (sub.StartsWith("/questions/", StringComparison.Ordinal) && sub.EndsWith("/refs", StringComparison.Ordinal))
                {
                    var qid = sub["/questions/".Length..^"/refs".Length];
                    var refs = await client.GetQuestionRefs(qid, ifNoneMatchArg);
                    Assert.Equal("[[泡茶的水]]", refs[0].Link);
                }
                else if (sub.StartsWith("/questions/", StringComparison.Ordinal) && sub.EndsWith("/messages", StringComparison.Ordinal))
                {
                    var qid = sub["/questions/".Length..^"/messages".Length];
                    var text = bodyObj?["text"]?.GetValue<string>() ?? "";
                    var thread = await client.ReplyQuestion(qid, text, ifMatchArg);
                    Assert.Equal(2, thread.Messages.Count);
                }
                else if (sub.StartsWith("/questions/", StringComparison.Ordinal))
                {
                    var qid = sub["/questions/".Length..];
                    if (method == "GET")
                    {
                        var thread = await client.GetQuestion(qid, ifNoneMatchArg);
                        Assert.Equal(qid, thread.Id);
                    }
                    else if (method == "PUT")
                    {
                        var state = bodyObj?["state"]?.GetValue<string>() ?? "";
                        var thread = await client.SetQuestionState(qid, state, ifMatchArg);
                        Assert.Equal(state, thread.State);
                    }
                }
                else if (sub == "/gaps")
                {
                    var gaps = await client.ListGaps(ifNoneMatchArg);
                    Assert.Single(gaps);
                }
                else if (sub.StartsWith("/gaps?question=", StringComparison.Ordinal))
                {
                    var q = Uri.UnescapeDataString(sub["/gaps?question=".Length..]);
                    await client.DeleteGap(q);
                }
                else
                {
                    await client.GetNote("__unknown__");
                }

                Assert.True(expectedStatus is >= 200 and < 400, $"应当成功：{stepName}");
                if (etag is not null) lastEtagByResource[resourceKey] = etag;

                var sent = transport.LastAsk!;
                Assert.Equal(method, sent.Method);
                if (authKind == "bearer") Assert.Equal("Bearer secret-key", sent.Header("Authorization"));
                else if (authKind == "basic") Assert.StartsWith("Basic ", sent.Header("Authorization") ?? "");
                else if (authKind == "none") Assert.Null(sent.Header("Authorization"));

                if (ifNoneMatchArg is not null) Assert.Equal(ifNoneMatchArg, sent.Header("If-None-Match"));
                if (ifMatchArg is not null) Assert.Equal(ifMatchArg, sent.Header("If-Match"));
                if (sent.Body is not null) Assert.Equal("application/json", sent.Header("Content-Type"));
            }
            catch (ServerApiError err)
            {
                Assert.Equal(expectedStatus, err.Status);
                if ((replyNode as JsonObject)?["error"] is JsonObject errDict &&
                    errDict["code"]?.GetValue<string>() is { } expectedCode)
                {
                    Assert.Equal(expectedCode, err.Code);
                }
                Assert.DoesNotContain(fixedQuestionId, err.Message, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public async Task 非Markio的普通WebDAV返回404或HTML时静默退回且容忍未来新增字段()
    {
        var transport = new StepTransport();
        var client = new ServerApiClient("https://nas.example.com", "茶", new ServerApiClient.AuthStyle.Bearer("tok"), transport);

        transport.NextStatus = 404;
        transport.NextBody = "Not Found"u8.ToArray();
        Assert.Null(await client.ProbeSite());

        transport.NextStatus = 200;
        transport.NextBody = "<!doctype html><html><body>NAS</body></html>"u8.ToArray();
        Assert.Null(await client.ProbeSite());

        transport.NextStatus = 200;
        transport.NextHeaders = HttpAsk.Table(("ETag", "W/\"weak-tag-1\""));
        transport.NextBody = """{"path":"茶/水.md","title":"泡茶的水","state":"future_review_state","public":true,"folder":"茶","few":false,"futureField":123}"""u8.ToArray();
        var note = await client.GetNote(client.ServerPath("水.md"));
        Assert.Equal("茶/水.md", note.Path);
        Assert.Equal("future_review_state", note.State);
        Assert.Equal("W/\"weak-tag-1\"", note.Etag);

        transport.NextStatus = 304;
        transport.NextBody = [];
        var cachedNote = await client.GetNote(client.ServerPath("水.md"));
        Assert.Equal(note, cachedNote);
        Assert.Equal("W/\"weak-tag-1\"", transport.LastAsk?.Header("If-None-Match"));
    }
}
