using System.Text;
using System.Text.Json.Nodes;
using Markio.Tests.Text;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>几端共用的同步用例，<c>sync/cases/</c> 里的每一个文件、每一条都跑。</summary>
public class SyncCaseTests
{
    internal static readonly string Folder = Path.GetFullPath(Path.Combine(Case.Folder, "../sync"));

    /// <summary>哪个文件归谁跑。名单照磁盘上的来：多出来一个没有人跑的，这一条就不过。</summary>
    private static readonly Dictionary<string, Action<JsonObject>> Runners = new()
    {
        ["git.json"] = Git, ["ignore.json"] = Ignore, ["login.json"] = Login, ["push.json"] = Push,
        ["onedrive.json"] = file => DriveCases.Run(file, isOne: true), ["dropbox.json"] = file => DriveCases.Run(file, isOne: false),
        ["sharepoint.json"] = file => DriveCases.Run(file, isOne: true), ["pause.json"] = DriveCases.Pause, ["names.json"] = DriveCases.Names,
        ["pair.json"] = PeerAndReadOnlyTests.RunPair, ["readonly.json"] = PeerAndReadOnlyTests.RunReadOnly,
        // 要接上假的对面才跑得动的，在 SceneTests 里走；这里只看写得对不对。
        ["scenes.json"] = SceneTests.Check,
    };

    public static TheoryData<string> Files => [.. Directory.GetFiles(Path.Combine(Folder, "cases")).Select(file => Path.GetFileName(file)!).Union(Runners.Keys).Order()];

    [Theory, MemberData(nameof(Files))]
    public void 共用的用例(string file)
    {
        Assert.True(Runners.ContainsKey(file), $"{file} 没有人跑");
        Runners[file](Read($"cases/{file}"));
    }

    [Fact]
    public void 名单和共用的那一份一字不差()
    {
        var all = Read("services.json")["services"]!.AsArray();
        Assert.Equal(all.Select(one => one!["id"]!.GetValue<string>()), Services.All.Select(one => one.Id));
        foreach (var (one, node) in Services.All.Zip(all))
        {
            Assert.Equal(node!["authorize"]?.GetValue<string>(), one.Authorize);
            Assert.Equal(node["device"]?.GetValue<string>(), one.Device);
            Assert.Equal(node["token"]!.GetValue<string>(), one.Token);
            Assert.Equal(node["scope"]!.GetValue<string>(), one.Scope);
            Assert.Equal(node["redirects"]?["windows"]!.GetValue<string>(), one.Redirects?.Windows);
            // 总有一种办法能登录，都走加密的。
            Assert.True(one.Authorize is not null || one.Device is not null);
            Assert.All(new[] { one.Authorize, one.Device, one.Token }.OfType<string>(), url => Assert.StartsWith("https://", url));
        }
        // 不认识的字段要报错，不能悄悄漏掉。
        Assert.Throws<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize("""{"about":"","services":[{"id":"a","name":"","app":"","token":"","scope":"","register":"","新的":1}]}""", Services.ServiceShape.Default.Page));
        Assert.Throws<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize("""{"about":"","services":[{"id":"a","name":"","app":"","scope":"","register":""}]}""", Services.ServiceShape.Default.Page));
        Assert.Equal("github", Services.For(new Origin.Git("https://github.com/chen/notes.git"))?.Id);
        Assert.Null(Services.For(new Origin.Git("https://git.example.com/chen/notes.git")));
    }

    // 读

    private static JsonObject Read(string file) => (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, file)))!;

    internal static JsonObject Known(JsonNode? node, params ReadOnlySpan<string> known)
    {
        var one = Assert.IsType<JsonObject>(node);
        foreach (var (key, _) in one) Assert.True(known.Contains(key), $"不认识的字段 {key}：{one.ToJsonString()}");
        return one;
    }

    internal static IEnumerable<JsonObject> Each(JsonNode? list, params string[] known)
    {
        var all = Assert.IsType<JsonArray>(list);
        Assert.NotEmpty(all);
        foreach (var one in all) yield return Known(one, known);
    }

    private static string Text(JsonNode? node, string name) => node![name]!.GetValue<string>();

    private static string? Maybe(JsonNode? node, string name) => node![name]?.GetValue<string>();

    private static long Number(JsonNode? node, string name) => node![name]!.GetValue<long>();

    private static byte[] Bytes(JsonNode? node, string name) => Convert.FromBase64String(Text(node, name));

    private static void Same(JsonNode at, object? want, object? got) => Assert.True(Equals(want, got), $"{at.ToJsonString()}\n要 {want ?? "空的"}，是 {got ?? "空的"}");

    // 不同步的

    private static void Ignore(JsonObject file)
    {
        Known(file, "about", "paths", "cases");
        var paths = Case.Strings(file["paths"]);
        foreach (var one in Each(file["cases"], "name", "rules", "out"))
        {
            var rules = new Ignoring(Text(one, "rules"));
            Same(one, string.Join('、', Case.Strings(one["out"]).Order()), string.Join('、', paths.Where(rules.Holds).Order()));
        }
    }

    // 登录

    private static Service ServiceOf(JsonNode? node)
    {
        var one = Known(node, "authorize", "scope", "extra");
        return new Service("a", "A", "", "https://a.example/token", Text(one, "scope"), "", Text(one, "authorize"),
            Extra: one["extra"]!.AsObject().ToDictionary(it => it.Key, it => it.Value!.GetValue<string>()));
    }

    private static Dictionary<string, string> Table(string form) =>
        form.Split('&').Select(part => part.Split('=')).ToDictionary(part => Uri.UnescapeDataString(part[0]), part => Uri.UnescapeDataString(part[1]));

    private static Dictionary<string, string> Table(JsonNode? node) => node!.AsObject().ToDictionary(it => it.Key, it => it.Value!.GetValue<string>());

    private static string Fault(Func<object?> work)
    {
        var trouble = Assert.Throws<Trouble>(() => { work(); });
        return trouble.Code switch
        {
            TroubleCode.BadCredentials => "login", TroubleCode.BadServer => "badServer", TroubleCode.Cancelled => "cancelled", TroubleCode.Slow => "expired", _ => trouble.Code.ToString(),
        };
    }

    private static void Login(JsonObject file)
    {
        Known(file, "about", "challenge", "authorize", "returns", "exchange", "tokens", "renew", "device", "git", "addresses", "messages");
        foreach (var one in Each(file["challenge"], "verifier", "out")) Same(one, Text(one, "out"), Tokens.Challenge(Text(one, "verifier")));

        var asked = Known(file["authorize"], "service", "redirect", "verifier", "state", "query");
        var (service, back, verifier, state) = (ServiceOf(asked["service"]), Text(asked, "redirect"), Text(asked, "verifier"), Text(asked, "state"));
        var page = Tokens.Page(service, "APP", back, verifier, state).OriginalString.Split('?');
        Assert.Equal(service.Authorize, page[0]);
        Assert.Equal(Table(asked["query"]).OrderBy(it => it.Key), Table(page[1]).OrderBy(it => it.Key));

        foreach (var one in Each(file["returns"], "name", "url", "out", "error"))
        {
            // 不是我们发起的，不认，接着等。
            if (Maybe(one, "error") is null or "stranger") Same(one, Maybe(one, "out"), Tokens.Code(Text(one, "url"), back, state));
            else Same(one, Text(one, "error"), Fault(() => Tokens.Code(Text(one, "url"), back, state)));
        }

        Assert.Equal(Table(Known(file["exchange"], "form")["form"]).OrderBy(it => it.Key), Table(Tokens.Exchange("APP", "C1", back, verifier)).OrderBy(it => it.Key));

        foreach (var one in Each(file["tokens"], "name", "before", "body", "at", "out", "error"))
        {
            var before = one["before"] is { } old ? new Grant(Shape(old)) : null;
            Grant Got() => Tokens.Read(Encoding.UTF8.GetBytes(Text(one, "body")), Number(one, "at"), service, "APP", before);
            if (Maybe(one, "error") is { } error) Same(one, error, Fault(Got));
            else Same(one, Shape(one["out"]), Got().Inside);
        }

        foreach (var one in Each(file["renew"], "name", "until", "at", "out")) Same(one, one["out"]!.GetValue<bool>(), Tokens.IsDue(one["until"]?.GetValue<long>(), Number(one, "at")));

        foreach (var one in Each(file["device"], "body", "interval", "out", "next"))
        {
            int? Got() => Tokens.Pause(Encoding.UTF8.GetBytes(Text(one, "body")), (int)Number(one, "interval"));
            if (Text(one, "out") is "wait" or "done") Same(one, (int?)one["next"]?.GetValue<long>(), Got());
            else Same(one, Text(one, "out"), Fault(() => Got()));
        }

        foreach (var one in Each(file["git"], "host", "user", "token", "oauth", "out"))
        {
            Same(one, Text(one, "out"), $"{GitAddress.UserFor(Text(one, "host"), Text(one, "user"), one["oauth"]!.GetValue<bool>())}:{Text(one, "token")}");
        }

        foreach (var one in Each(file["addresses"], "text", "out", "branch", "folder", "user", "token"))
        {
            var got = GitAddress.Read(Text(one, "text"));
            Same(one, Maybe(one, "out"), got?.Address);
            Same(one, Maybe(one, "branch") ?? "", got?.Branch ?? "");
            Same(one, Maybe(one, "folder") ?? "", got?.Folder ?? "");
            Same(one, Maybe(one, "user") ?? "", got?.User ?? "");
            Same(one, Maybe(one, "token") ?? "", got?.Token ?? "");
        }

        foreach (var one in Each(file["messages"], "put", "new", "gone", "out")) Same(one, Text(one, "out"), GitMessage.Of(Case.Strings(one["put"]), Case.Strings(one["new"]), Case.Strings(one["gone"])));

        static Grant.Shape Shape(JsonNode? node)
        {
            var one = Known(node, "access", "refresh", "until");
            return new Grant.Shape("a", "APP", Text(one, "access"), Maybe(one, "refresh"), one["until"]?.GetValue<long>());
        }
    }

    // Git

    private static void Git(JsonObject file)
    {
        Known(file, "about", "packets", "repos", "reports", "pointers");
        foreach (var one in Each(file["packets"], "name", "bytes", "out", "error"))
        {
            List<Packets.Packet> Got() => Packets.Read(Bytes(one, "bytes"));
            if (one["error"] is not null) Assert.Throws<Trouble>(Got);
            else Same(one, one["out"]!.ToJsonString(), new JsonArray([.. Got().Select(it => it.Mark is { } mark ? (JsonNode)(int)mark : Encoding.UTF8.GetString(it.Data.Span))]).ToJsonString());
        }
        foreach (var one in Each(file["reports"], "name", "bytes", "out", "say"))
        {
            var got = GitWire.ReadPushed(Bytes(one, "bytes"), "refs/heads/main");
            Same(one, Text(one, "out"), got.IsTaken switch { true => "ok", false => "rejected", null => "unknown" });
            Same(one, Maybe(one, "say") ?? "", got.Say);
        }
        foreach (var one in Each(file["pointers"], "text", "size")) Same(one, one["size"]?.GetValue<long>(), GitPointer.Size(Encoding.UTF8.GetBytes(Text(one, "text"))));

        var formats = new List<string>();
        foreach (var repo in Each(file["repos"], "format", "advert", "refs", "fetches", "error", "commit"))
        {
            formats.Add(Text(repo, "format"));
            Repo(repo);
        }
        Assert.Equal(["sha1", "sha256"], formats.Order());
    }

    private static void Push(JsonObject file)
    {
        Known(file, "about", "refusals", "refs", "hops");
        foreach (var one in Each(file["refusals"], "say", "aside", "out"))
        {
            var verdict = new GitVerdict(false, Text(one, "say"), Text(one, "aside"));
            Same(one, Text(one, "out"), verdict.IsRace ? "race" : verdict.IsPolicy ? "policy" : "later");
        }
        foreach (var one in Each(file["refs"], "name", "branch", "bytes", "out"))
        {
            object Got()
            {
                try
                {
                    var refs = GitWire.ReadRefs(Bytes(one, "bytes"), GitFormat.Sha1);
                    var branch = Text(one, "branch") is { Length: > 0 } wanted ? wanted : refs.Default;
                    return refs.Tip(branch) is { } head ? new JsonObject { ["head"] = head, ["branch"] = branch }.ToJsonString() : "empty";
                }
                catch (Trouble trouble)
                {
                    return trouble.Code switch { TroubleCode.NotFound => "missing", TroubleCode.BadServer => "cut", _ => trouble.Message };
                }
            }
            Same(one, one["out"] is JsonObject at ? Known(at, "head", "branch").ToJsonString() : Text(one, "out"), Got());
        }
        foreach (var one in Each(file["hops"], "from", "to", "out", "key"))
        {
            var (follows, keepsKey) = GitAddress.Hop(new Uri(Text(one, "from")), new Uri(Text(one, "to")));
            Same(one, (Text(one, "out"), one["key"]!.GetValue<bool>()), (follows ? "follow" : "stop", follows && keepsKey));
        }
    }

    private static void Repo(JsonObject repo)
    {
        var talents = GitWire.Greeting(Bytes(repo, "advert"));
        var format = talents.Format;
        Assert.Equal(Text(repo, "format"), format.Name);
        Assert.True(talents is { CanFilter: true, TellsUnborn: true });
        // 从推拉用的那个地址来的，前面会多一段。
        var longer = new MemoryStream();
        longer.Line("# service=git-upload-pack");
        longer.Put(Packets.Mark.End);
        Assert.Equal(talents, GitWire.Greeting([.. longer.ToArray(), .. Bytes(repo, "advert")]));

        var refs = Known(repo["refs"], "bytes", "head", "out");
        var got = GitWire.ReadRefs(Bytes(refs, "bytes"), format);
        Assert.Equal(Text(refs, "head"), got.Head);
        Assert.False(got.IsUnborn);
        Assert.Equal(Table(refs["out"]), got.Branches);
        Assert.Throws<Trouble>(() => GitWire.ReadRefs(Bytes(refs, "bytes")[..^4], format));

        var error = Known(repo["error"], "bytes", "say");
        Assert.EndsWith(Text(error, "say"), Assert.Throws<Trouble>(() => GitWire.ReadFetch(Bytes(error, "bytes"))).Message);

        var known = new Dictionary<string, GitItem>();
        GitSight? last = null;
        foreach (var one in Each(repo["fetches"], "name", "request", "want", "have", "noFiles", "bytes", "commit", "shallow", "tree", "files", "blob"))
        {
            var ask = GitWire.AskFetch(talents, [Text(one, "want")], Maybe(one, "have"), isWhole: one["blob"] is null, onlyFolders: one["noFiles"] is not null);
            // 样本里那一条说了 thin-pack，我们不说，别的一字不差。
            Assert.Equal(Encoding.UTF8.GetString(Bytes(one, "request")).Replace("000ethin-pack\n", ""), Encoding.UTF8.GetString(ask));
            var body = Bytes(one, "bytes");
            var pack = GitWire.ReadFetch(body);
            var isThin = one["have"] is not null;
            if (isThin) Assert.Throws<Trouble>(() => GitPack.Read(pack, format));
            var found = GitPack.Read(pack, format, known.GetValueOrDefault);
            foreach (var (id, item) in found) Assert.Equal(id, format.Id(item.Kind, item.Data));
            // 断在哪里、哪一个字节坏了，都不能当成好的。
            foreach (var cut in (int[])[4, body.Length / 2, body.Length - 5]) Assert.Throws<Trouble>(() => GitPack.Read(GitWire.ReadFetch(body[..cut]), format, known.GetValueOrDefault));
            foreach (var at in (int[])[13, pack.Length / 2, pack.Length - 1])
            {
                var broken = (byte[])pack.Clone();
                broken[at] ^= 0x10;
                Assert.Throws<Trouble>(() => GitPack.Read(broken, format, known.GetValueOrDefault));
            }
            if (one["blob"] is not null)
            {
                Assert.Equal(Bytes(one, "blob"), found[Text(one, "want")].Data);
                Assert.Single(found);
                continue;
            }
            foreach (var (id, item) in found) known[id] = item;
            var commit = Text(one, "commit");
            var trees = known.Where(it => it.Value.Kind == "tree").ToDictionary(it => it.Key, it => it.Value.Data);
            last = new GitSight(format, commit, GitCommit.TreeOf(known[commit].Data), trees);
            Assert.True(last.IsWhole([]));
            Assert.Equal(TreeOf(one["tree"]), Flat(last));
            foreach (var (path, data) in Table(one["files"] ?? new JsonObject())) Assert.Equal(Convert.FromBase64String(data), known[last.Find(path)!.Id].Data);
            Assert.Equal(one["noFiles"] is not null, !found.Values.Any(it => it.Kind == "blob"));
            // 原样再装一遍，读回来还是那些。
            Assert.Equal(found.Keys.Order(), GitPack.Read(GitPack.Write(found.Values, format), format).Keys.Order());
            foreach (var (id, data) in trees) Assert.Equal(id, format.Id("tree", GitTree.Write(GitTree.Read(data, format))));
        }

        var made = Known(repo["commit"], "on", "put", "gone", "author", "when", "zone", "message", "tree", "root", "id");
        var changes = Table(made["put"]).ToDictionary(it => it.Key, it => new GitSight.Change(format.Id("blob", Convert.FromBase64String(it.Value)), last!.Find(it.Key)?.Mode ?? GitEntry.Plain));
        foreach (var path in Case.Strings(made["gone"])) changes[path] = new GitSight.Change(null);
        Assert.Equal(Text(made, "on"), last!.Commit);
        var fresh = new Dictionary<string, byte[]>();
        var root = last.With(changes, fresh);
        Assert.Equal(Text(made, "root"), root);
        Assert.Equal(TreeOf(made["tree"]), Flat(new GitSight(format, null, root, last.Objects.Concat(fresh).ToDictionary(it => it.Key, it => it.Value))));
        var who = Text(made, "author").Split(" <");
        var when = DateTimeOffset.FromUnixTimeSeconds(Number(made, "when")).ToOffset(TimeSpan.FromHours(int.Parse(Text(made, "zone")[..3])));
        Assert.Equal(Text(made, "id"), format.Id("commit", new GitCommit(root, last.Commit, who[0], who[1].TrimEnd('>'), when, Text(made, "message")).Bytes()));
    }

    private static SortedDictionary<string, string> TreeOf(JsonNode? node) =>
        new(node!.AsObject().ToDictionary(it => it.Key, it => string.Join(' ', Case.Strings(it.Value))), StringComparer.Ordinal);

    private static SortedDictionary<string, string> Flat(GitSight sight)
    {
        var all = new SortedDictionary<string, string>(StringComparer.Ordinal);
        Walk(sight.Root!, "");
        return all;

        void Walk(string id, string folder)
        {
            foreach (var entry in sight.Entries(id)!)
            {
                if (entry.IsFolder) Walk(entry.Id, $"{folder}{entry.Text}/");
                else all[folder + entry.Text] = $"{entry.Mode} {entry.Id}";
            }
        }
    }
}
