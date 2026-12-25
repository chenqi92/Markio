using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace Markio.Tests.Library;

public class PeerAndReadOnlyTests : Bench
{
    private sealed class ScriptTransport(IReadOnlyList<JsonObject> steps) : ITransport
    {
        private int cursor;

        public bool IsExhausted => cursor == steps.Count;

        public Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel)
        {
            Assert.True(cursor < steps.Count, $"多余请求：{ask.Method} {ask.Url}");
            var step = steps[cursor++];
            Assert.Equal(Text(step, "method"), ask.Method);
            Assert.Equal(Text(step, "url"), ask.Url.AbsoluteUri);
            if (Maybe(step, "userAgent") is { } wantUa)
            {
                Assert.Equal(wantUa, ask.Header("User-Agent"));
            }
            if (Maybe(step, "auth") is { } wantAuth)
            {
                Assert.Equal(wantAuth, ask.Header("Authorization"));
            }
            if (step["noAuth"]?.GetValue<bool>() == true)
            {
                Assert.Null(ask.Header("Authorization"));
                Assert.DoesNotContain("access_token=", ask.Url.AbsoluteUri);
            }
            var headers = HttpAsk.Table();
            if (step["headers"] is JsonObject hdrObj)
            {
                foreach (var (k, v) in hdrObj)
                {
                    if (v is not null) headers[k] = v.GetValue<string>();
                }
            }
            var body = Encoding.UTF8.GetBytes(Maybe(step, "body") ?? "");
            return Task.FromResult(new HttpReply((int)Number(step, "status"), headers, body));
        }
    }

    private static string Text(JsonNode? node, string name) => node![name]!.GetValue<string>();
    private static string? Maybe(JsonNode? node, string name) => node![name]?.GetValue<string>();
    private static long Number(JsonNode? node, string name) => node![name]!.GetValue<long>();

    internal static void RunPair(JsonObject file)
    {
        SyncCaseTests.Known(file, "about", "sas", "links", "qr");

        foreach (var one in SyncCaseTests.Each(file["sas"], "name", "spkiA", "spkiB", "na", "nb", "commit", "code"))
        {
            var spkiA = PeerSAS.FromHex(Text(one, "spkiA"))!;
            var spkiB = PeerSAS.FromHex(Text(one, "spkiB"))!;
            var na = PeerSAS.FromHex(Text(one, "na"))!;
            var nb = PeerSAS.FromHex(Text(one, "nb"))!;
            Assert.Equal(Text(one, "commit"), PeerSAS.Commit(spkiB, spkiA, nb));
            Assert.Equal(Text(one, "code"), PeerSAS.Code(spkiA, spkiB, na, nb));
        }

        foreach (var one in SyncCaseTests.Each(file["links"], "name", "url", "kind", "host", "spki", "ticket", "address", "user", "invalid"))
        {
            var parsed = ConnectLink.Parse(Text(one, "url"));
            if (one["invalid"]?.GetValue<bool>() == true)
            {
                Assert.Null(parsed);
                continue;
            }
            Assert.NotNull(parsed);
            switch (Text(one, "kind"))
            {
                case "peer":
                {
                    var peer = Assert.IsType<ConnectLink.Peer>(parsed);
                    Assert.Equal(Text(one, "host"), peer.Host);
                    Assert.Equal(Text(one, "spki"), peer.Spki);
                    Assert.Equal(Maybe(one, "ticket") ?? "", peer.Ticket);
                    Assert.Equal(peer, ConnectLink.Parse(peer.UrlString));
                    break;
                }
                case "webdav":
                {
                    var dav = Assert.IsType<ConnectLink.WebDav>(parsed);
                    Assert.Equal(Text(one, "address"), dav.Address);
                    Assert.Equal(Maybe(one, "user") ?? "", dav.User);
                    Assert.Equal(dav, ConnectLink.Parse(dav.UrlString));
                    break;
                }
                default:
                    Assert.Fail($"未知类型：{Text(one, "kind")}");
                    break;
            }
        }

        foreach (var one in SyncCaseTests.Each(file["qr"], "text", "version", "size", "sha256", "first", "last"))
        {
            var qr = QrCode.Encode(Text(one, "text"));
            Assert.Equal((int)Number(one, "version"), qr.Version);
            Assert.Equal((int)Number(one, "size"), qr.Size);
            var lines = qr.Lines;
            Assert.Equal(Text(one, "first"), lines[0]);
            Assert.Equal(Text(one, "last"), lines[^1]);
            var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines))));
            Assert.Equal(Text(one, "sha256"), digest);
        }
    }

    internal static void RunReadOnly(JsonObject file)
    {
        SyncCaseTests.Known(file, "about", "implicit", "baidu", "alipan");

        var baiduService = Services.Find("baidu")!;
        Assert.True(Tokens.IsImplicit(baiduService));
        var implicitUrl = Tokens.Page(baiduService, "APP_BD", "http://127.0.0.1:47213/", "V", "ST").OriginalString;
        Assert.Contains("response_type=token", implicitUrl);
        Assert.DoesNotContain("code_challenge=", implicitUrl);

        foreach (var one in SyncCaseTests.Each(file["implicit"], "name", "url", "redirect", "state", "at", "out", "error"))
        {
            var err = Maybe(one, "error");
            if (err == "stranger")
            {
                Assert.Null(Tokens.Implicit(Text(one, "url"), Text(one, "redirect"), Text(one, "state"), Number(one, "at"), baiduService, "APP_BD"));
            }
            else if (err is not null)
            {
                var ex = Assert.Throws<Trouble>(() =>
                    Tokens.Implicit(Text(one, "url"), Text(one, "redirect"), Text(one, "state"), Number(one, "at"), baiduService, "APP_BD"));
                var got = ex.Code == TroubleCode.Cancelled ? "cancelled" : "login";
                Assert.Equal(err, got);
            }
            else
            {
                var outObj = SyncCaseTests.Known(one["out"], "access", "until");
                var grant = Tokens.Implicit(Text(one, "url"), Text(one, "redirect"), Text(one, "state"), Number(one, "at"), baiduService, "APP_BD")!;
                Assert.Equal(Text(outObj, "access"), grant.Inside.Access);
                Assert.Equal(Number(outObj, "until"), grant.Inside.Until);
            }
        }

        foreach (var one in SyncCaseTests.Each(file["baidu"], "name", "path", "exchanges", "files", "read", "error"))
        {
            VerifyBaidu(one).GetAwaiter().GetResult();
        }
        foreach (var one in SyncCaseTests.Each(file["alipan"], "name", "drive", "folderId", "exchanges", "files", "read", "error"))
        {
            VerifyAlipan(one).GetAwaiter().GetResult();
        }
    }

    private static async Task VerifyBaidu(JsonObject one)
    {
        var steps = SyncCaseTests.Each(one["exchanges"], "method", "url", "status", "headers", "body", "userAgent", "auth", "noAuth").ToList();
        var script = new ScriptTransport(steps);
        var grant = new Grant(new Grant.Shape("baidu", "APP", "T1"));
        var remote = new BaiduRemote(new Origin.Baidu(Path: Text(one, "path"), Account: "1001"), new Key(grant.Secret, new SignIn(script)), script);

        if (Maybe(one, "error") is { } wantErr)
        {
            var err = await Assert.ThrowsAsync<Trouble>(() => remote.List(CancellationToken.None));
            Assert.Equal(wantErr, err.Code.ToString(), ignoreCase: true);
            Assert.True(script.IsExhausted);
            return;
        }

        var listing = await remote.List(CancellationToken.None);
        Assert.True(listing.IsWhole);
        var expected = SyncCaseTests.Each(one["files"], "path", "size", "tag").ToList();
        Assert.Equal(expected.Count, listing.Files.Count);
        foreach (var (got, want) in listing.Files.Zip(expected))
        {
            Assert.Equal(Text(want, "path"), got.Path);
            Assert.Equal(Number(want, "size"), got.Version.Size);
            Assert.Equal(Text(want, "tag"), got.Version.Tag);
        }
        Assert.True(script.IsExhausted);

        if (one["read"] is not null)
        {
            var readPart = SyncCaseTests.Known(one["read"], "path", "tag", "exchanges", "text");
            var readSteps = SyncCaseTests.Each(readPart["exchanges"], "method", "url", "status", "headers", "body", "userAgent", "auth", "noAuth").ToList();
            var readScript = new ScriptTransport(readSteps);
            var readRemote = new BaiduRemote(new Origin.Baidu(Path: Text(one, "path"), Account: "1001"), new Key(grant.Secret, new SignIn(readScript)), readScript);
            var (data, _) = await readRemote.Read(Text(readPart, "path"), new RemoteVersion(Tag: Text(readPart, "tag"), IsSettled: true), CancellationToken.None);
            Assert.Equal(Text(readPart, "text"), Encoding.UTF8.GetString(data));
            Assert.True(readScript.IsExhausted);
        }

        var refused = await Assert.ThrowsAsync<Refused>(() =>
            remote.Write("x"u8.ToArray(), "a.md", null, new RemoteTraits(), CancellationToken.None));
        Assert.Equal(TroubleCode.ReadOnly, refused.Trouble.Code);
    }

    private static async Task VerifyAlipan(JsonObject one)
    {
        var steps = SyncCaseTests.Each(one["exchanges"], "method", "url", "status", "headers", "body", "userAgent", "auth", "noAuth").ToList();
        var script = new ScriptTransport(steps);
        var grant = new Grant(new Grant.Shape("alipan", "APP", "T1"));
        var origin = new Origin.Alipan(Id: Text(one, "folderId"), Path: "/读书", Drive: Text(one, "drive"));
        var remote = new AlipanRemote(origin, new Key(grant.Secret, new SignIn(script)), script);

        if (Maybe(one, "error") is { } wantErr)
        {
            var err = await Assert.ThrowsAsync<Trouble>(() => remote.List(CancellationToken.None));
            Assert.Equal(wantErr, err.Code.ToString(), ignoreCase: true);
            Assert.True(script.IsExhausted);
            return;
        }

        var listing = await remote.List(CancellationToken.None);
        Assert.True(listing.IsWhole);
        var expected = SyncCaseTests.Each(one["files"], "path", "size", "tag").ToList();
        Assert.Equal(expected.Count, listing.Files.Count);
        foreach (var (got, want) in listing.Files.Zip(expected))
        {
            Assert.Equal(Text(want, "path"), got.Path);
            Assert.Equal(Number(want, "size"), got.Version.Size);
            Assert.Equal(Text(want, "tag"), got.Version.Tag);
        }
        Assert.True(script.IsExhausted);

        if (one["read"] is not null)
        {
            var readPart = SyncCaseTests.Known(one["read"], "path", "tag", "exchanges", "text");
            var readSteps = SyncCaseTests.Each(readPart["exchanges"], "method", "url", "status", "headers", "body", "userAgent", "auth", "noAuth").ToList();
            var readScript = new ScriptTransport(readSteps);
            var readRemote = new AlipanRemote(origin, new Key(grant.Secret, new SignIn(readScript)), readScript);
            var (data, _) = await readRemote.Read(Text(readPart, "path"), new RemoteVersion(Tag: Text(readPart, "tag"), IsSettled: true), CancellationToken.None);
            Assert.Equal(Text(readPart, "text"), Encoding.UTF8.GetString(data));
            Assert.True(readScript.IsExhausted);
        }

        var refused = await Assert.ThrowsAsync<Refused>(() =>
            remote.Write("x"u8.ToArray(), "a.md", null, new RemoteTraits(), CancellationToken.None));
        Assert.Equal(TroubleCode.ReadOnly, refused.Trouble.Code);
    }

    [Fact]
    public async Task 两台设备双向TLS六位码配对后双向同步并支持移除授权()
    {
        var homeA = Scratch();
        var homeB = Scratch();
        await using var libA = new FileLibrary(Path.Combine(homeA.Root, "home"), Path.Combine(homeA.Root, "files"), "陈的电脑", new Secrets(), null, new Pace());
        await using var libB = new FileLibrary(Path.Combine(homeB.Root, "home"), Path.Combine(homeB.Root, "files"), "另一台电脑", new Secrets(), null, new Pace());

        var placeA = await libA.AddOwn("工作笔记");
        await libA.Create(placeA.Id, "", "提纲", "# 提纲\n\n第一版\n");

        var snap0 = await libA.OpenPeerPairing(placeA.Id);
        Assert.True(snap0.IsRunning && snap0.Port > 0 && snap0.IsAcceptingPairing);
        var hostAddr = $"127.0.0.1:{snap0.Port}";
        var ticket = "";
        if (snap0.QrLink is { } qr)
        {
            var link = Assert.IsType<ConnectLink.Peer>(ConnectLink.Parse(qr));
            Assert.Equal(snap0.Spki, link.Spki);
            ticket = link.Ticket;
        }

        var pairing = await libB.BeginPeerPairing(hostAddr, expectedSpki: snap0.Spki, ticket: ticket);
        var snap1 = await libA.PeerHostStatus(placeA.Id);
        Assert.Equal(6, pairing.Code.Length);
        Assert.Equal(pairing.Code, snap1.PendingCode);
        Assert.Equal("另一台电脑", snap1.PendingPeerName);

        Assert.NotNull(snap1.PendingSession);
        var sessId = snap1.PendingSession;
        await libA.ApprovePeerPairing(placeA.Id, sessId, matched: true);
        var peerOrigin = await libB.ConfirmPeerPairing(pairing, matched: true);
        Assert.NotNull(peerOrigin);

        var placeB = await libB.AddRemote("电脑工作笔记", peerOrigin!, "");
        await libB.Refresh(placeB.Id);

        var docsB = (await libB.Docs()).Where(d => d.Place == placeB.Id).ToList();
        Assert.Single(docsB);
        var openedB = await libB.Open(docsB[0].Id);
        Assert.Contains("第一版", openedB.Text);

        await libB.Save(docsB[0].Id, "# 提纲\n\n第一版\nWindows补充\n", openedB.Version);
        await libB.Create(placeB.Id, "子目录", "灵感", "# 灵感\n\n随时记\n");
        await libB.Refresh(placeB.Id);
        await libA.Refresh(placeA.Id);

        var docsA = (await libA.Docs()).Where(d => d.Place == placeA.Id).ToList();
        Assert.Equal(2, docsA.Count);
        var outlineA = docsA.Single(d => d.Path == "提纲.md");
        Assert.Contains("Windows补充", (await libA.Open(outlineA.Id)).Text);
        Assert.Contains(docsA, d => d.Path == "子目录/灵感.md");

        var snap2 = await libA.PeerHostStatus(placeA.Id);
        var pairedSpki = snap2.PairedPeers[0].Spki;
        await libA.RemovePairedPeer(pairedSpki, placeA.Id);
        var err = await Assert.ThrowsAsync<Trouble>(() => libB.Refresh(placeB.Id));
        Assert.Equal(TroubleCode.NoPermission, err.Code);
    }

    [Fact]
    public async Task 未打开配对页拒绝配对且连续三次不一致冷却一分钟()
    {
        var homeA = Scratch();
        var homeB = Scratch();
        await using var libA = new FileLibrary(Path.Combine(homeA.Root, "home"), Path.Combine(homeA.Root, "files"), "电脑A", new Secrets(), null, new Pace());
        await using var libB = new FileLibrary(Path.Combine(homeB.Root, "home"), Path.Combine(homeB.Root, "files"), "电脑B", new Secrets(), null, new Pace());

        var placeA = await libA.AddOwn("笔记");
        var running = await libA.StartPeerHost(placeA.Id);
        var hostAddr = $"127.0.0.1:{running.Port}";

        var closedErr = await Assert.ThrowsAsync<Trouble>(() => libB.BeginPeerPairing(hostAddr));
        Assert.Equal(TroubleCode.NoPermission, closedErr.Code);

        for (var i = 0; i < 3; i++)
        {
            await libA.OpenPeerPairing(placeA.Id);
            var s = await libB.BeginPeerPairing(hostAddr);
            Assert.Null(await libB.ConfirmPeerPairing(s, matched: false));
        }

        var cool = await libA.PeerHostStatus(placeA.Id);
        Assert.True(cool.CooldownSeconds > 0);
        var busyErr = await Assert.ThrowsAsync<Trouble>(() => libB.BeginPeerPairing(hostAddr));
        Assert.Equal(TroubleCode.Busy, busyErr.Code);
    }

    private sealed class FakeBaiduTransport : ITransport
    {
        public Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel)
        {
            var url = ask.Url.AbsoluteUri;
            if (url.Contains("method=uinfo", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpReply(200, HttpAsk.Table(("Content-Type", "application/json")), """{"errno":0,"uk":8899,"baidu_name":"chen"}"""u8.ToArray()));
            }
            if (url.Contains("method=listall", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpReply(200, HttpAsk.Table(("Content-Type", "application/json")), """{"errno":0,"has_more":0,"list":[{"fs_id":55,"path":"/笔记/读我.md","server_filename":"读我.md","isdir":0,"size":10,"md5":"ab","server_mtime":1700000000}]}"""u8.ToArray()));
            }
            if (url.Contains("method=list", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpReply(200, HttpAsk.Table(("Content-Type", "application/json")), """{"errno":0,"list":[]}"""u8.ToArray()));
            }
            if (url.Contains("method=filemetas", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpReply(200, HttpAsk.Table(("Content-Type", "application/json")), """{"errno":0,"list":[{"fs_id":55,"size":10,"md5":"ab","server_mtime":1700000000,"dlink":"https://d.pcs.baidu.com/file/55"}]}"""u8.ToArray()));
            }
            if (ask.Url.Host == "d.pcs.baidu.com")
            {
                return Task.FromResult(new HttpReply(200, HttpAsk.Table(), "# 只读内容\n"u8.ToArray()));
            }
            return Task.FromResult(new HttpReply(404));
        }
    }

    [Fact]
    public async Task 百度与阿里云盘来源强制只读不可改写()
    {
        var home = Scratch();
        await using var lib = new FileLibrary(Path.Combine(home.Root, "home"), Path.Combine(home.Root, "files"), "电脑", new Secrets(), new FakeBaiduTransport(), new Pace());
        var grant = new Grant(new Grant.Shape("baidu", "APP", "TOK"));
        var place = await lib.AddRemote("百度资料", new Origin.Baidu(Path: "/笔记"), grant.Secret);
        Assert.True(place.IsReadOnly);
        Assert.Equal(Direction.Receive, place.Habits.Direction);

        await lib.Refresh(place.Id);
        var docs = (await lib.Docs()).Where(d => d.Place == place.Id).ToList();
        Assert.Single(docs);

        var ro1 = await Assert.ThrowsAsync<Trouble>(() => lib.SetReadOnly(place.Id, false));
        Assert.Equal(TroubleCode.ReadOnly, ro1.Code);
        var ro2 = await Assert.ThrowsAsync<Trouble>(() => lib.SetHabits(place.Id, new Habits { Direction = Direction.Both }));
        Assert.Equal(TroubleCode.ReadOnly, ro2.Code);
        var ro3 = await Assert.ThrowsAsync<Trouble>(() => lib.Create(place.Id, "", "新篇", "不该写入"));
        Assert.Equal(TroubleCode.ReadOnly, ro3.Code);
    }
}
