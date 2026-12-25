using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>照 <c>onedrive.json</c>、<c>dropbox.json</c>、<c>sharepoint.json</c> 里写的一来一回，一个请求都不多、不少。</summary>
internal static partial class DriveCases
{
    /// <summary>照着念台词的对面。令牌只许去它自己那一台，换来的要先存好才许用。</summary>
    private sealed partial class Script : ITransport
    {
        private JsonArray exchanges = [];
        private int at;
        private string? due;

        /// <summary>要传的内容。</summary>
        public byte[] Data { get; set; } = [];

        /// <summary>密钥库里现在存着的。</summary>
        public Grant.Shape Stored { get; set; } = null!;

        public void Begin(JsonArray more) => (exchanges, at) = (more, 0);

        public void End()
        {
            Skip(null);
            Assert.True(at == exchanges.Count, $"少问了：{exchanges.ElementAtOrDefault(at)?[0]?.ToJsonString()}");
        }

        /// <summary>问不问都行的，对不上就跳过去。</summary>
        private void Skip(HttpAsk? ask)
        {
            while (at < exchanges.Count && exchanges[at]![0]!["optional"] is not null && (ask is null || exchanges[at]![0]!["url"]!.GetValue<string>() != ask.Url.OriginalString)) at++;
        }

        public Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel)
        {
            Skip(ask);
            Assert.True(at < exchanges.Count, $"多问了一次：{ask.Method} {ask.Url.OriginalString}");
            var pair = exchanges[at++]!.AsArray();
            var want = SyncCaseTests.Known(pair[0], "method", "url", "headers", "body", "part", "optional");
            Assert.Equal((want["method"]!.GetValue<string>(), want["url"]!.GetValue<string>()), (ask.Method, ask.Url.OriginalString));
            Guard(ask);
            var headers = want["headers"]?.AsObject().ToDictionary(one => one.Key, one => one.Value?.GetValue<string>()) ?? [];
            headers.TryAdd("authorization", ask.Url.AbsolutePath.EndsWith("/token", StringComparison.Ordinal) ? null : "Bearer T1");
            foreach (var (name, value) in headers)
            {
                if (name != "dropbox-api-arg") Assert.Equal((name, value), (name, ask.Header(name)));
                else
                {
                    Assert.All(ask.Header(name)!, unit => Assert.True(unit < 0x7f, $"头里只能是 ASCII：{ask.Header(name)}"));
                    Same(value!, ask.Header(name)!);
                }
            }
            if (want["body"]?.GetValue<string>() is { } body) Same(body, ask.Body!.Text());
            if (want["part"] is { } part) Assert.True(Data[part[0]!.GetValue<int>()..part[1]!.GetValue<int>()].AsSpan().SequenceEqual(ask.Body), $"正文不是 {part.ToJsonString()} 那一段");
            if (pair[1]!["lost"] is not null)
            {
                SyncCaseTests.Known(pair[1], "lost");
                throw Fault.Broken();
            }
            var say = SyncCaseTests.Known(pair[1], "status", "headers", "body");
            var replies = HttpAsk.Table([.. (say["headers"]?.AsObject() ?? []).Select(one => (one.Key, one.Value!.GetValue<string>()))]);
            var answer = say["body"]?.GetValue<string>() ?? "";
            if (ask.Url.AbsolutePath.EndsWith("/token", StringComparison.Ordinal) && say["status"]!.GetValue<int>() == 200) due = JsonNode.Parse(answer)!["refresh_token"]?.GetValue<string>();
            return Task.FromResult(new HttpReply(say["status"]!.GetValue<int>(), replies, Encoding.UTF8.GetBytes(answer)));
        }

        /// <summary>每一条都查的几样。</summary>
        private void Guard(HttpAsk ask)
        {
            var (key, at) = (ask.Header("Authorization") ?? "", ask.Url.GetLeftPart(UriPartial.Authority));
            // 比的是哪一台，不是像不像：别的单位的也是这个结尾。
            if (key.StartsWith("Bearer T", StringComparison.Ordinal)) Assert.True(Apis.Contains(at), $"接口的令牌送到了 {at}");
            if (key.StartsWith("Bearer S", StringComparison.Ordinal)) Assert.Equal($"https://{Stored.Site?.Host}", at);
            Assert.DoesNotMatch(Secrets(), ask.Url.Query);
            if (key.Length > 0 && due is not null) Assert.Equal(due, Stored.Refresh);
        }

        /// <summary>接口的令牌只给这几台。</summary>
        private static readonly HashSet<string> Apis = ["https://graph.microsoft.com", "https://microsoftgraph.chinacloudapi.cn", "https://api.dropboxapi.com", "https://content.dropboxapi.com"];

        /// <summary>是 JSON 的比内容，别的比字节。</summary>
        private static void Same(string want, string got)
        {
            JsonNode? node;
            try
            {
                node = JsonNode.Parse(want);
            }
            catch (JsonException)
            {
                Assert.Equal(want, got);
                return;
            }
            Assert.True(JsonNode.DeepEquals(node, JsonNode.Parse(got)), $"要 {want}，是 {got}");
        }
    }

    /// <summary>用例里的令牌都是一个字母加一个数。</summary>
    [GeneratedRegex(@"\b[TSR]\d\b")]
    private static partial Regex Secrets();

    private static readonly RemoteTraits Sure = new() { GuardsWrites = true, GuardsRemoval = true, CanMove = true, GuardsNewMove = true, TellsTag = true };

    public static void Run(JsonObject file, bool isOne)
    {
        SyncCaseTests.Known(file, "about", "cases");
        var wrong = new List<string>();
        foreach (var one in SyncCaseTests.Each(file["cases"], "name", "known", "china", "now", "do", "exchanges", "out", "refused", "error", "gone", "wait", "say", "stored", "then"))
        {
            try
            {
                Play(one, isOne).GetAwaiter().GetResult();
            }
            catch (Exception error)
            {
                wrong.Add($"{one["name"]}：{(error is Xunit.Sdk.XunitException ? error.Message : error)}");
            }
        }
        Assert.True(wrong.Count == 0, string.Join("\n\n", wrong));
    }

    private static async Task Play(JsonObject one, bool isOne)
    {
        using var scratch = new Scratch();
        using var ledger = new Ledger(scratch.File("同步.sqlite"));
        var isChina = one["china"] is not null;
        var known = one["known"] is null ? null : SyncCaseTests.Known(one["known"], "files", "folders", "site");
        var script = new Script();
        var secret = new Grant(new Grant.Shape(isChina ? Services.China.Id : isOne ? "onedrive" : "dropbox", "APP", "T1", "R1", Site: SiteOf(known?["site"]))).Secret;
        script.Stored = Grant.Of(secret)!.Inside;
        var now = DateTimeOffset.FromUnixTimeSeconds(one["now"]?.GetValue<long>() ?? 1_800_000_000);
        var key = new Key(secret, new SignIn(script) { Now = () => now }) { Store = text => script.Stored = Grant.Of(text)!.Inside };
        var remote = (isOne ? new Origin.OneDrive("F", "笔记", isChina) : (Origin)new Origin.Dropbox("/笔记")).Remote(secret, script, key)!;
        var ticks = 1L;
        Pace(remote, () => ticks);
        Recall(ledger, known, one["do"]!.AsObject(), isOne);
        remote.Use(ledger, isWriting: true);

        await Step(one);
        foreach (var next in one["then"]?.AsArray() ?? [])
        {
            var step = SyncCaseTests.Known(next, "after", "do", "exchanges", "out", "refused", "error", "gone", "wait", "say", "stored");
            ticks += (long)(step["after"]!.GetValue<double>() * Stopwatch.Frequency);
            await Step(step);
        }

        async Task Step(JsonObject step)
        {
            var work = SyncCaseTests.Known(step["do"], "list", "listen", "create", "replace", "remove", "move", "read", "in", "to", "text", "over", "size", "seed", "slice", "most");
            var seed = work["seed"]?.GetValue<int>() ?? 0;
            script.Data = work["size"]?.GetValue<int>() is { } size ? [.. Enumerable.Range(seed, size).Select(at => (byte)(at % 251))] : Encoding.UTF8.GetBytes(work["text"]?.GetValue<string>() ?? "");
            if (work["slice"]?.GetValue<int>() is { } slice)
            {
                if (remote is OneDrive drive) drive.Piece = slice;
                else ((Dropbox)remote).Pieces = (slice, slice);
            }
            if (work["most"]?.GetValue<int>() is { } most) ((OneDrive)remote).MostAsked = most;
            script.Begin(step["exchanges"]!.AsArray());
            var isUntouched = false;
            object? got;
            try
            {
                got = await Do(remote, work, script.Data, isOne);
            }
            catch (Refused refused) when (refused.IsChanged)
            {
                got = "refused";
            }
            catch (Exception error) when (error is Trouble or Refused)
            {
                Assert.DoesNotMatch(Secrets(), $"{error}");
                // “对面什么都没动”和“说不清”是两回事：前一种，准备要写的那一笔会撤掉。
                isUntouched = error is Refused;
                got = error is Refused no ? no.Trouble : error;
            }
            script.End();
            if (step["error"] is { } kind)
            {
                var trouble = Assert.IsType<Trouble>(got);
                Assert.Equal((kind.GetValue<string>(), step["wait"]?.GetValue<double>()), (Kind(trouble), trouble.Wait?.TotalSeconds));
                if (step["gone"] is not null) Assert.False(isUntouched, "原来那一份已经没了，不能说成对面什么都没动");
                if (step["say"] is { } say) Assert.Equal(say.GetValue<string>(), trouble.Message);
            }
            else if (step["refused"] is not null) Assert.Equal("refused", got as string ?? $"{got}");
            else Compare(step["out"]!, got, work, remote, ledger, isOne);
            if (step["stored"] is { } stored)
            {
                SyncCaseTests.Known(stored, "access", "refresh", "site");
                Assert.Equal((stored["access"]!.GetValue<string>(), stored["refresh"]!.GetValue<string>(), SiteOf(stored["site"])), (script.Stored.Access, script.Stored.Refresh, script.Stored.Site));
            }
        }
    }

    private static Grant.Site? SiteOf(JsonNode? node) =>
        node is null ? null : SyncCaseTests.Known(node, "host", "access", "until") is var one ? new Grant.Site(one["host"]!.GetValue<string>(), one["access"]!.GetValue<string>(), one["until"]!.GetValue<long>()) : null;

    private static string Kind(Trouble trouble) => trouble.Code switch
    {
        TroubleCode.BadServer => "badServer", TroubleCode.NotFound => "notFound", TroubleCode.Busy => "slow", TroubleCode.BadCredentials => "badCredentials", TroubleCode.Full => "full",
        TroubleCode.NoPermission => "noPermission", TroubleCode.InvalidName => "badName", TroubleCode.TooLarge => "tooLarge", TroubleCode.Other => "moved", _ => trouble.ToString(),
    };

    /// <summary>歇多久的钟由用例来推。</summary>
    internal static void Pace(IRemote remote, Func<long> clock)
    {
        const BindingFlags inside = BindingFlags.NonPublic | BindingFlags.Instance;
        var caller = remote.GetType().GetField("caller", inside)!.GetValue(remote)!;
        caller.GetType().GetField("breather", inside)!.SetValue(caller, new Breather(remote is OneDrive ? "OneDrive" : "Dropbox") { Clock = clock });
    }

    private static async Task<object?> Do(IRemote remote, JsonObject work, byte[] data, bool isOne)
    {
        var over = work["over"] is { } old ? new RemoteVersion(TagOf(old, isOne), IsSettled: true) : null;
        if (work["in"] is { } folder) Assert.Equal("F", folder.GetValue<string>());
        if (work.ContainsKey("list")) return await remote.List(default);
        if (work.ContainsKey("listen")) return await ((IListening)remote).Listen(default);
        if (work["create"] is { } fresh) return await remote.Write(data, fresh.GetValue<string>(), null, Sure, default);
        if (work["replace"] is { } path) return await remote.Write(data, path.GetValue<string>(), over, Sure, default);
        if (work["move"] is { } from) return await remote.Move(from.GetValue<string>(), work["to"]!.GetValue<string>(), over!, Sure, default);
        if (work["read"] is { } wanted) return (await remote.Read(wanted.GetValue<string>(), over, default)).Data.Text();
        await remote.Remove(work["remove"]!.GetValue<string>(), over!, Sure, default);
        return true;
    }

    private static string? Text(JsonNode? node, string name) => node?[name]?.GetValue<string>();

    /// <summary>认的是哪一版。没给 cTag 的照 eTag 认。</summary>
    private static string? TagOf(JsonNode node, bool isOne) => isOne ? Text(node, "cTag") ?? Text(node, "eTag") : Text(node, "rev");

    private static void Compare(JsonNode node, object? got, JsonObject work, IRemote remote, Ledger ledger, bool isOne)
    {
        switch (got)
        {
            case true: Assert.True(node.GetValue<bool>()); break;
            case string text: Assert.Equal(SyncCaseTests.Known(node, "text")["text"]!.GetValue<string>(), text); break;
            case ValueTuple<bool, TimeSpan>(var hasChanged, var pause):
                var ear = SyncCaseTests.Known(node, "changes", "backoff");
                Assert.Equal((ear["changes"]!.GetValue<bool>(), ear["backoff"]!.GetValue<double>()), (hasChanged, pause.TotalSeconds));
                break;
            case RemoteVersion version:
                var want = SyncCaseTests.Known(node, "id", "eTag", "cTag", "rev", "hash", "name");
                var name = Text(want, "name") ?? Paths.Name((work["to"] ?? work["create"] ?? work["replace"])!.GetValue<string>());
                var thing = Assert.Single(AtlasOf(remote).Things.Values, thing => thing.Name == name);
                Assert.Equal((TagOf(want, isOne), Text(want, "hash"), Text(want, "id") ?? thing.Id), (version.Tag, thing.Hash, thing.Id));
                if (want.ContainsKey("eTag")) Assert.Equal(Text(want, "eTag"), thing.ETag);
                break;
            default: Listed(node, (RemoteListing)got!, AtlasOf(remote), ledger, isOne); break;
        }
    }

    private static Atlas AtlasOf(IRemote remote) => (Atlas)remote.GetType().GetField("atlas", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(remote)!;

    /// <summary>上次记着的。</summary>
    private static void Recall(Ledger ledger, JsonObject? known, JsonObject work, bool isOne)
    {
        var marker = Text(work, "list") ?? Text(work, "listen") ?? (work.ContainsKey("list") ? null : "上次的");
        if (marker is null) return;
        var things = new Dictionary<string, Thing>();
        if (isOne) things["F"] = new Thing("F", null, "笔记", Thing.Sort.Folder);
        var folders = known?["folders"]?.AsObject().ToDictionary(one => one.Key, one => (Path: one.Value![0]!.GetValue<string>(), Up: one.Value[1]?.GetValue<string>())) ?? [];
        foreach (var (id, (path, up)) in folders) if (up is not null) things[id] = new Thing(id, up, Paths.Name(path), Thing.Sort.Folder);
        var files = known?["files"]?.AsObject().ToDictionary(one => one.Key, one => one.Value) ?? [];
        if (work["over"] is { } over) files[(work["replace"] ?? work["remove"] ?? work["move"] ?? work["read"])!.GetValue<string>()] = over;
        foreach (var (path, about) in files)
        {
            SyncCaseTests.Known(about, "id", "eTag", "cTag", "rev", "hash", "size");
            var up = !isOne ? Folder(Paths.Folder(path)) : folders.FirstOrDefault(one => one.Value.Path == Paths.Folder(path)).Key ?? "F";
            var id = isOne ? about!["id"]!.GetValue<string>() : path.ToLowerInvariant();
            things[id] = new Thing(id, up, Paths.Name(path), Thing.Sort.File) { ETag = Text(about, "eTag"), CTag = Text(about, isOne ? "cTag" : "rev"), Hash = Text(about, "hash"), Size = about!["size"]?.GetValue<long>() ?? -1 };
        }
        ledger.SetThings(things.Values, [], marker);

        string Folder(string path)
        {
            if (path.Length > 0) things.TryAdd(path.ToLowerInvariant(), new Thing(path.ToLowerInvariant(), Folder(Paths.Folder(path)), Paths.Name(path), Thing.Sort.Folder));
            return path.ToLowerInvariant();
        }
    }

    private static void Listed(JsonNode? node, RemoteListing got, Atlas atlas, Ledger ledger, bool isOne)
    {
        var want = SyncCaseTests.Known(node, "files", "unclear", "cursor", "folders");
        Assert.True(got.IsWhole);
        var files = want["files"]!.AsObject().ToDictionary(one => one.Key, one => one.Value!);
        Assert.Equal(files.Keys.Order(StringComparer.Ordinal), got.Files.Select(file => file.Path).Order(StringComparer.Ordinal));
        foreach (var file in got.Files)
        {
            var (about, thing) = (SyncCaseTests.Known(files[file.Path], "id", "eTag", "cTag", "rev", "hash"), atlas.Find(file.Path)!);
            Assert.Equal((file.Path, TagOf(about, isOne), Text(about, "hash")), (file.Path, file.Version.Tag, thing.Hash));
            if (isOne) Assert.Equal(Text(about, "id"), thing.Id);
            if (about.ContainsKey("eTag")) Assert.Equal(Text(about, "eTag"), thing.ETag);
        }
        Assert.Equal((want["unclear"]?.AsArray() ?? []).Select(one => one!.GetValue<string>()).Order(StringComparer.Ordinal), got.Unseen.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(want["cursor"]!.GetValue<string>(), ledger.Fact(Ledger.MarkerFact));
        if (want["folders"] is not JsonObject folders) return;
        var paths = atlas.All.ToDictionary(one => one.Thing.Id, one => one.Path);
        Assert.Equal(folders.Select(one => (one.Key, one.Value![0]!.GetValue<string>(), one.Value[1]?.GetValue<string>())).Order(),
            atlas.Things.Values.Where(thing => thing.IsFolder).Select(thing => (thing.Id, paths.GetValueOrDefault(thing.Id, ""), thing.Up)).Order());
    }

    // 歇多久、收不收的名字

    public static void Pause(JsonObject file)
    {
        SyncCaseTests.Known(file, "about", "replies", "series");
        foreach (var one in SyncCaseTests.Each(file["replies"], "name", "status", "headers", "body", "wait"))
        {
            foreach (var isOne in (bool[])[true, false])
            {
                var reply = new HttpReply(one["status"]!.GetValue<int>(), HttpAsk.Table([.. (one["headers"]?.AsObject() ?? []).Select(it => (it.Key, it.Value!.GetValue<string>()))]), one["body"]!.GetValue<string>().Bytes());
                var remote = (isOne ? new Origin.OneDrive("F") : (Origin)new Origin.Dropbox("/笔记")).Remote(new Grant(new Grant.Shape(isOne ? "onedrive" : "dropbox", "APP", "T1")).Secret, new Always(reply))!;
                Pace(remote, () => 1);
                var trouble = Record.ExceptionAsync(() => remote.List(default)).GetAwaiter().GetResult() as Trouble;
                Assert.Equal((one["name"]!.GetValue<string>(), "slow", one["wait"]!.GetValue<double>()), (one["name"]!.GetValue<string>(), trouble is null ? "没说歇" : Kind(trouble), trouble?.Wait?.TotalSeconds));
            }
        }
        foreach (var one in SyncCaseTests.Each(file["series"], "name", "refused"))
        {
            var now = 0L;
            var breather = new Breather("OneDrive") { Clock = () => now };
            foreach (var refused in SyncCaseTests.Each(one["refused"], "at", "told", "wait"))
            {
                now = 1 + refused["at"]!.GetValue<long>() * Stopwatch.Frequency;
                var told = refused["told"] is { } said ? TimeSpan.FromSeconds(said.GetValue<double>()) : (TimeSpan?)null;
                Assert.Equal((one["name"]!.GetValue<string>(), refused["at"]!.GetValue<long>(), refused["wait"]!.GetValue<double>()), (one["name"]!.GetValue<string>(), refused["at"]!.GetValue<long>(), breather.Take(told).Wait!.Value.TotalSeconds));
                Assert.Throws<Trouble>(breather.Check);
            }
        }
    }

    private sealed class Always(HttpReply reply) : ITransport
    {
        public Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel) => Task.FromResult(reply);
    }

    public static void Names(JsonObject file)
    {
        SyncCaseTests.Known(file, "about", "onedrive", "dropbox");
        foreach (var isOne in (bool[])[true, false])
        {
            foreach (var one in SyncCaseTests.Each(file[isOne ? "onedrive" : "dropbox"], "path", "above", "ok", "why"))
            {
                var origin = isOne ? new Origin.OneDrive("F", Text(one, "above") ?? "") : (Origin)new Origin.Dropbox("/笔记");
                var why = origin.Remote("", new Always(new HttpReply(500)))!.Objection(Text(one, "path")!, 6);
                Assert.True(one["ok"]!.GetValue<bool>() == why is null && why is null or { Code: TroubleCode.InvalidName }, $"{one.ToJsonString()} {why?.Message}");
            }
        }
    }
}
