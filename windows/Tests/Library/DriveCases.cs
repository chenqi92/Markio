using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>照 <c>onedrive.json</c>、<c>dropbox.json</c> 里写的一来一回，一个请求都不多、不少。</summary>
internal static class DriveCases
{
    /// <summary>照着念台词的对面。</summary>
    private sealed class Script(JsonArray exchanges) : ITransport
    {
        private int at;

        public bool IsOver => at == exchanges.Count;

        public Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel)
        {
            Assert.True(at < exchanges.Count, $"多问了一次：{ask.Method} {ask.Url.OriginalString}");
            var pair = exchanges[at++]!.AsArray();
            var want = SyncCaseTests.Known(pair[0], "method", "url", "headers", "body");
            Assert.Equal((want["method"]!.GetValue<string>(), want["url"]!.GetValue<string>()), (ask.Method, ask.Url.OriginalString));
            var headers = want["headers"]?.AsObject().ToDictionary(one => one.Key, one => one.Value?.GetValue<string>()) ?? [];
            // 换令牌的那一次不带，别的都带。
            headers.TryAdd("authorization", ask.Url.AbsolutePath.EndsWith("/token", StringComparison.Ordinal) ? null : "Bearer T1");
            foreach (var (name, value) in headers) Assert.Equal((name, value), (name, ask.Header(name)));
            if (want["body"]?.GetValue<string>() is { } body) Same(Meant(body, ask), ask.Body!.Text());
            var say = SyncCaseTests.Known(pair[1], "status", "headers", "body");
            var replies = HttpAsk.Table([.. (say["headers"]?.AsObject() ?? []).Select(one => (one.Key, one.Value!.GetValue<string>()))]);
            return Task.FromResult(new HttpReply(say["status"]!.GetValue<int>(), replies, Encoding.UTF8.GetBytes(say["body"]?.GetValue<string>() ?? "")));
        }

        /// <summary>
        /// 用例里替换时开会话写的是空的 <c>{}</c>。文档写着没说明的就是撞了不收，要写明是替换：用例改好以前，在这里照对的比。改好以后这一处就用不上了。
        /// </summary>
        private static string Meant(string body, HttpAsk ask) =>
            body == "{}" && ask.Url.AbsolutePath.EndsWith("/createUploadSession", StringComparison.Ordinal) ? "{\"item\":{\"@microsoft.graph.conflictBehavior\":\"replace\"}}" : body;

        /// <summary>是 JSON 的比内容，别的比字节。</summary>
        private static void Same(string want, string got)
        {
            JsonNode? node;
            try
            {
                node = JsonNode.Parse(want);
            }
            catch (System.Text.Json.JsonException)
            {
                Assert.Equal(want, got);
                return;
            }
            Assert.True(JsonNode.DeepEquals(node, JsonNode.Parse(got)), $"要 {want}，是 {got}");
        }
    }

    private static readonly RemoteTraits Sure = new() { GuardsWrites = true, GuardsRemoval = true, CanMove = true, GuardsNewMove = true, TellsTag = true };

    public static void Run(JsonObject file, bool isOne)
    {
        SyncCaseTests.Known(file, "about", "cases");
        foreach (var one in SyncCaseTests.Each(file["cases"], "name", "known", "do", "exchanges", "out", "refused", "error", "wait"))
        {
            try
            {
                Play(one, isOne).GetAwaiter().GetResult();
            }
            catch (Exception error) when (error is not Xunit.Sdk.XunitException)
            {
                Assert.Fail($"{one["name"]}：{error}");
            }
            catch (Exception error)
            {
                Assert.Fail($"{one["name"]}：{error.Message}");
            }
        }
    }

    private static async Task Play(JsonObject one, bool isOne)
    {
        using var scratch = new Scratch();
        using var ledger = new Ledger(scratch.File("同步.sqlite"));
        var script = new Script(one["exchanges"]!.AsArray());
        var secret = new Grant(new Grant.Shape(isOne ? "onedrive" : "dropbox", "APP", "T1", "R1")).Secret;
        var remote = (isOne ? new Origin.OneDrive("F", "笔记") : (Origin)new Origin.Dropbox("/笔记")).Remote(secret, script)!;
        var work = SyncCaseTests.Known(one["do"], "list", "create", "replace", "remove", "move", "read", "in", "to", "text", "over");
        var list = work.ContainsKey("list") ? work["list"]?.GetValue<string>() : "上次的";
        Recall(ledger, one["known"], work, list, isOne);
        remote.Use(ledger, isWriting: true);

        object? got;
        try
        {
            got = await Do();
        }
        catch (Refused refused) when (refused.IsChanged)
        {
            got = "refused";
        }
        catch (Trouble trouble)
        {
            got = (trouble.Code switch
            {
                TroubleCode.BadServer => "badServer", TroubleCode.NotFound => "notFound", TroubleCode.Busy => "slow", TroubleCode.BadCredentials => "badCredentials", _ => trouble.ToString(),
            }, trouble.Wait?.TotalSeconds);
        }
        Assert.True(script.IsOver, "少问了一次");
        if (one["error"] is { } error) Assert.Equal((error.GetValue<string>(), one["wait"]?.GetValue<double>()), got);
        else if (one["refused"] is not null) Assert.Equal("refused", got);
        else if (one["out"] is JsonValue) Assert.Equal(true, got);
        else if (got is RemoteVersion version)
        {
            var want = SyncCaseTests.Known(one["out"], "id", "cTag", "rev", "hash");
            var thing = Assert.Single(ThingsOf(remote), thing => thing.Name == Paths.Name((work["to"] ?? work["create"] ?? work["replace"])!.GetValue<string>()));
            Assert.Equal((want[isOne ? "cTag" : "rev"]!.GetValue<string>(), want["hash"]!.GetValue<string>(), want["id"]?.GetValue<string>() ?? thing.Id), (version.Tag, thing.Hash, thing.Id));
        }
        else Listed(one["out"], (RemoteListing)got!, ledger, isOne);

        async Task<object?> Do()
        {
            var text = Encoding.UTF8.GetBytes(work["text"]?.GetValue<string>() ?? "");
            var over = work["over"] is { } old ? new RemoteVersion(old[isOne ? "cTag" : "rev"]!.GetValue<string>(), IsSettled: true) : null;
            if (work["in"] is { } folder) Assert.Equal("F", folder.GetValue<string>());
            if (work.ContainsKey("list")) return await remote.List(default);
            if (work["create"] is { } fresh) return await remote.Write(text, fresh.GetValue<string>(), null, Sure, default);
            if (work["replace"] is { } path) return await remote.Write(text, path.GetValue<string>(), over, Sure, default);
            if (work["move"] is { } from) return await remote.Move(from.GetValue<string>(), work["to"]!.GetValue<string>(), over!, Sure, default);
            if (work["read"] is { } wanted) return await remote.Read(wanted.GetValue<string>(), over, default);
            await remote.Remove(work["remove"]!.GetValue<string>(), over!, Sure, default);
            return true;
        }
    }

    private static List<Thing> ThingsOf(IRemote remote) => [.. ((Atlas)remote.GetType().GetField("atlas", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(remote)!).Things.Values];

    /// <summary>上次记着的。</summary>
    private static void Recall(Ledger ledger, JsonNode? known, JsonObject work, string? marker, bool isOne)
    {
        if (marker is null) return;
        var things = new Dictionary<string, Thing>();
        if (isOne) things["F"] = new Thing("F", null, "笔记", Thing.Sort.Folder);
        if (known is not null) SyncCaseTests.Known(known, "files", "folders");
        var folders = known?["folders"]?.AsObject().ToDictionary(one => one.Key, one => (Path: one.Value![0]!.GetValue<string>(), Up: one.Value[1]?.GetValue<string>())) ?? [];
        foreach (var (id, (path, up)) in folders) if (up is not null) things[id] = new Thing(id, up, Paths.Name(path), Thing.Sort.Folder);
        var files = known?["files"]?.AsObject().ToDictionary(one => one.Key, one => one.Value) ?? [];
        if (work["over"] is { } over) files[(work["replace"] ?? work["remove"] ?? work["move"] ?? work["read"])!.GetValue<string>()] = over;
        foreach (var (path, about) in files)
        {
            SyncCaseTests.Known(about, "id", "cTag", "rev", "hash");
            var up = !isOne ? Folder(Paths.Folder(path)) : folders.FirstOrDefault(one => one.Value.Path == Paths.Folder(path)).Key ?? "F";
            var id = isOne ? about!["id"]!.GetValue<string>() : path.ToLowerInvariant();
            things[id] = new Thing(id, up, Paths.Name(path), Thing.Sort.File) { CTag = about![isOne ? "cTag" : "rev"]!.GetValue<string>(), Hash = about["hash"]!.GetValue<string>() };
        }
        ledger.SetThings(things.Values, [], marker);

        string Folder(string path)
        {
            if (path.Length > 0) things.TryAdd(path.ToLowerInvariant(), new Thing(path.ToLowerInvariant(), Folder(Paths.Folder(path)), Paths.Name(path), Thing.Sort.Folder));
            return path.ToLowerInvariant();
        }
    }

    private static void Listed(JsonNode? node, RemoteListing got, Ledger ledger, bool isOne)
    {
        var want = SyncCaseTests.Known(node, "files", "unclear", "cursor", "folders");
        var things = ledger.Things();
        string PathOf(Thing thing) => thing.Up is null || !things.TryGetValue(thing.Up, out var up) || up.Up is null && isOne ? thing.Name : Paths.Join(PathOf(up), thing.Name);
        var files = want["files"]!.AsObject().ToDictionary(one => one.Key, one => one.Value!);
        Assert.Equal(files.Keys.Order(StringComparer.Ordinal), got.Files.Select(file => file.Path).Order(StringComparer.Ordinal));
        foreach (var file in got.Files)
        {
            var (about, thing) = (SyncCaseTests.Known(files[file.Path], "id", "cTag", "rev", "hash"), things.Values.Single(one => one.IsFile && PathOf(one) == file.Path));
            Assert.Equal((about[isOne ? "cTag" : "rev"]!.GetValue<string>(), about["hash"]!.GetValue<string>()), (file.Version.Tag, thing.Hash));
            if (isOne) Assert.Equal(about["id"]!.GetValue<string>(), thing.Id);
        }
        Assert.Equal((want["unclear"]?.AsArray() ?? []).Select(one => one!.GetValue<string>()).Order(StringComparer.Ordinal), got.Unseen.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(want["cursor"]!.GetValue<string>(), ledger.Fact(Ledger.MarkerFact));
        if (want["folders"] is not JsonObject folders) return;
        Assert.Equal(folders.Select(one => (one.Key, one.Value![0]!.GetValue<string>(), one.Value[1]?.GetValue<string>())).Order(),
            things.Values.Where(thing => thing.IsFolder).Select(thing => (thing.Id, thing.Up is null ? "" : PathOf(thing), thing.Up)).Order());
    }
}
