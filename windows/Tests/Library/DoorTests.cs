using Xunit;

namespace Markio.Tests.Library;

/// <summary>连接页上用得着的：地址怎么补全、是哪一家、一层一层挑文件夹、换了地址是不是同一处。</summary>
public class DoorTests : HabitBench
{
    [Theory]
    [InlineData("synology", "nas.example.com", "", "https://nas.example.com:5006/")]
    [InlineData("synology", "192.168.1.2:5001", "", "https://192.168.1.2:5006/")]
    [InlineData("synology", "http://192.168.1.2:5000", "", "http://192.168.1.2:5005/")]
    [InlineData("synology", "http://192.168.1.2", "", "http://192.168.1.2:5005/")]
    [InlineData("synology", "https://nas.example.com:8443/笔记", "", "https://nas.example.com:8443/%E7%AC%94%E8%AE%B0/")]
    [InlineData("synology", "[fd00::2]", "", "https://[fd00::2]:5006/")]
    [InlineData("jianguoyun", "随便", "", "https://dav.jianguoyun.com/dav/")]
    [InlineData("nextcloud", "cloud.example.com", "chen@a", "https://cloud.example.com/remote.php/dav/files/chen%40a/")]
    [InlineData("nextcloud", "https://example.com/nextcloud/index.php/apps/files", "chen", "https://example.com/nextcloud/remote.php/dav/files/chen/")]
    [InlineData("nextcloud", "https://cloud.example.com/remote.php/webdav", "chen", "https://cloud.example.com/remote.php/dav/files/chen/")]
    [InlineData("nextcloud", "https://cloud.example.com/remote.php/dav/files/li/笔记", "", "https://cloud.example.com/remote.php/dav/files/li/%E7%AC%94%E8%AE%B0/")]
    [InlineData("markio", "docs.example.com", "", "https://docs.example.com/dav/")]
    [InlineData("markio", "https://docs.example.com/desk", "", "https://docs.example.com/dav/")]
    [InlineData("markio", "http://127.0.0.1:7420/dav/茶", "", "http://127.0.0.1:7420/dav/%E8%8C%B6/")]
    [InlineData("other", "nas.example.com/dav", "", "https://nas.example.com/dav/")]
    public void 填个主机名就补全(string id, string host, string user, string want)
    {
        var kind = DavKind.All.Single(one => one.Id == id);
        Assert.Equal(want, kind.Address($" {host} ", user));
        if (id is "synology" && !host.Contains("8443") || id is "nextcloud" or "jianguoyun") Assert.Equal(id, DavKind.Of(want).Id);
        // 补全的再补一遍还是它。
        if (kind.Fixed is null) Assert.Equal(want, kind.Address(want, user));
    }

    [Theory]
    [InlineData("synology", "mynas", "QuickConnect")]
    [InlineData("synology", "https://mynas.quickconnect.to", "QuickConnect")]
    [InlineData("synology", "", "要填服务器的地址")]
    [InlineData("nextcloud", "cloud.example.com", "先填账号")]
    [InlineData("other", "ftp://a.b", "不对")]
    public void 补不全的说清楚(string id, string host, string why) =>
        Assert.Contains(why, Assert.Throws<Trouble>(() => DavKind.All.Single(one => one.Id == id).Address(host)).Message);

    [Theory]
    [InlineData("https://github.com/chen/notes", "github", "GitHub", "https://github.com/settings/personal-access-tokens/new", true, false)]
    [InlineData("git@github.com:chen/notes.git", "github", "GitHub", "https://github.com/settings/personal-access-tokens/new", true, false)]
    [InlineData("https://gitlab.com/chen/a/b/-/tree/main/笔记", "gitlab", "GitLab", "https://gitlab.com/-/user_settings/personal_access_tokens", true, false)]
    [InlineData("gitee.com/chen/notes", "gitee", "Gitee", "https://gitee.com/profile/personal_access_tokens/new", false, true)]
    [InlineData("https://bitbucket.org/chen/notes/src/main/", "bitbucket", "Bitbucket", "https://id.atlassian.com/manage-profile/security/api-tokens", false, false)]
    [InlineData("https://codeberg.org/chen/notes", "codeberg", "Codeberg", "https://codeberg.org/user/settings/applications", false, true)]
    [InlineData("https://dev.azure.com/chen/a/_git/b", "azure", "Azure DevOps", "https://dev.azure.com/_usersSettings/tokens", false, false)]
    [InlineData("https://git.example.com:3000/chen/notes.git", "own", "git.example.com", null, false, false)]
    public void 粘上地址就认得是哪一家(string address, string id, string name, string? page, bool canLogin, bool needsUser)
    {
        var host = GitHost.Of(address)!;
        Assert.Equal((id, name, page, canLogin, needsUser), (host.Id, host.Name, host.TokenPage?.AbsoluteUri, host.Login is not null, host.NeedsUser));
    }

    [Fact]
    public void 认不出是地址的是空的() => Assert.Null(GitHost.Of("随便写写"));

    /// <summary>WebDAV、S3、Git 也一层一层点着挑，点进去的那个拿来就能连；能新建，重名的说有了。</summary>
    [Theory, Kinds]
    public async Task 一层一层挑文件夹(int kind)
    {
        if (kind > 2) return;
        var server = Server(kind);
        var two = Own(new Rig(server));
        two.Put(Notes);
        await Settle(two);
        Origin top = kind switch
        {
            0 => new Origin.WebDav(FakeDav.Address, "小陈"), 1 => new Origin.S3(FakeS3.Endpoint, "cn-north-1", FakeS3.Bucket, "笔记/a+b &", "AKIDEXAMPLE"), _ => ((FakeGit)server).Origin with { Branch = "" },
        };
        var secret = kind switch { 0 => "密码", 1 => "钥匙", _ => FakeGit.Token };
        var library = Library(Scratch(), transport: server);
        Assert.Equal(["工作", "茶", "草稿"], (await library.Folders(top, secret)).Select(one => one.Name).Order(Paths.Sorting));
        var work = (await library.Folders(top, secret)).Single(one => one.Name == "工作");
        Assert.Equal(["旧"], (await library.Folders(work.Origin, secret)).Select(one => one.Name));
        var made = await library.MakeFolder(" 新的 & 一夹 ", work.Origin, secret);
        Assert.Empty(kind == 2 ? [] : await library.Folders(made.Origin, secret));
        Assert.Equal(kind == 2 ? 1 : 2, (await library.Folders(work.Origin, secret)).Count);
        Assert.Equal(TroubleCode.Exists, (await Refuses(() => library.MakeFolder("旧", work.Origin, secret))).Code);
        foreach (var name in (string[])["", "a/b", ".藏"]) Assert.Equal(TroubleCode.InvalidName, (await Refuses(() => library.MakeFolder(name, work.Origin, secret))).Code);
        Assert.NotEqual(TroubleCode.Other, (await Refuses(() => library.Folders(top, "错的"))).Code);

        var place = (await library.AddRemote("旧的", (await library.Folders(work.Origin, secret)).Single(one => one.Name == "旧").Origin, secret)).Id;
        await library.Refresh(place);
        Assert.Equal(["存.md", "档.md"], (await library.Docs()).Select(card => card.Path).Order(Paths.Sorting));
        // 已经连着的，换到新建的那一夹。
        Assert.Equal(["工作", "茶", "草稿"], (await library.Folders(top, place)).Select(one => one.Name).Order(Paths.Sorting));
        await library.Reconnect(place, made.Origin, null);
        await library.Refresh(place);
        Assert.Equal(Notes["工作/旧/存.md"], server.All["工作/新的 & 一夹/存.md"]);
        Assert.Equal(Notes["工作/旧/存.md"], server.All["工作/旧/存.md"]);
        Assert.Equal(2, (await library.Docs()).Count);
    }

    // 换地址

    private static Origin At(int kind, string host) => kind == 0 ? new Origin.WebDav(FakeDav.Address.Replace("nas.example", host), "小陈")
        : new Origin.S3(FakeS3.Endpoint.Replace("s3.example", host), "cn-north-1", FakeS3.Bucket, "笔记/a+b &", "AKIDEXAMPLE");

    private static string Password(int kind) => kind == 0 ? "密码" : "钥匙";

    /// <summary>几个主机名，各是各的服务器。</summary>
    private sealed class Town(Func<string, ILooseServer> at) : ITransport
    {
        public Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel) => at(ask.Url.Host).Send(ask, cancel);
    }

    /// <summary>同一台，从局域网的地址换成域名：认得是同一处，说好的接着算。两边都改过的照原来的合，一句都不会写成两句。</summary>
    [Theory, InlineData(0), InlineData(1)]
    public async Task 换了地址还是同一处(int kind)
    {
        var server = Either(kind);
        for (var at = 0; at < 20; at++) server.Put(Handy.Lines(at * 10, at * 10 + 5), $"{at}.md");
        var library = Library(Scratch(), transport: new Town(_ => server));
        var place = (await library.AddRemote("家里", At(kind, "192.168.1.2"), Password(kind))).Id;
        await library.Refresh(place);
        var desk = new Desk(library, place, Scratch(), Scratch());
        await desk.Edit("3.md", Handy.Lines(30, 35).Replace("第〔32〕段", "第〔32〕段，没传上去的"));
        File.Delete(Path.Combine(await library.Location(place), "4.md"));

        var like = await library.Compare(place, At(kind, "nas.example.net"), null);
        Assert.Equal((new Likeness(true, 20, 20, 20), false), (like, like.IsDoubtful));
        Assert.True((await library.Compare(place, At(kind, "192.168.1.2"), Password(kind))).IsSame);
        await library.Reconnect(place, At(kind, "nas.example.net"), null);
        server.ForgetRequests();
        await library.Refresh(place);
        // 没变过的一个都不用重新取；没传上去的照原来的合；这边删过一篇，也不因为换地址到那边去删。
        Assert.InRange(server.Requests.Count(ask => ask.Method == "GET" && !server.IsList(ask)), 0, 3);
        Assert.Equal(Handy.Lines(30, 35).Replace("第〔32〕段", "第〔32〕段，没传上去的"), server.All["3.md"]);
        Assert.Equal(Handy.Lines(40, 45), server.All["4.md"]);
        Assert.Equal(20, (await library.Docs()).Count);
        Assert.Empty(await library.Binned());
    }

    /// <summary>换到的那里是别的东西、空的、一个月前的备份：说得出像不像，真换过去，两边合到一起，谁也不删，旧的不会盖掉新的。</summary>
    [Theory, CombinatorialData(2, 3)]
    public async Task 换到的不是同一处(int kind, int what)
    {
        var (server, other) = (Either(kind), Either(kind));
        for (var at = 0; at < 10; at++) server.Put($"第 {at} 篇，新的一版\n", $"{at}.md");
        if (what == 1) other.Put("别的东西\n", "别的.md");
        if (what == 2) for (var at = 0; at < 8; at++) other.Put($"第 {at} 篇，旧\n", $"{at}.md");
        var library = Library(Scratch(), transport: new Town(host => host == "nas.example.net" ? other : server));
        var place = (await library.AddRemote("家里", At(kind, "192.168.1.2"), Password(kind))).Id;
        await library.Refresh(place);
        var like = await library.Compare(place, At(kind, "nas.example.net"), null);
        Assert.Equal((false, what == 2 ? 8 : 0, 10, what < 2), (like.IsSame, like.Found, like.Known, like.IsDoubtful));
        // 只是看看，什么都没动。
        Assert.Equal((10, what == 1 ? 1 : what == 2 ? 8 : 0), (server.All.Count, other.All.Count));
        var there = other.All.ToDictionary(Paths.It);
        await library.Reconnect(place, At(kind, "nas.example.net"), null);
        for (var turn = 0; turn < 3; turn++) await library.Refresh(place);
        Holds(server.All.Values.Concat(there.Values), other.All);
        Handy.Same(other.All, AllIn(await library.Location(place)));
        Assert.Empty(await library.Binned());
        Assert.Equal(10, server.All.Count);
        // 连不上、密码不对的，不成就还是老样子。
        await Refuses(() => library.Reconnect(place, At(kind, "192.168.1.2"), "错的"));
        Assert.Equal(At(kind, "nas.example.net"), (await library.Places()).Single().Origin);
        await library.Refresh(place);
    }
}
