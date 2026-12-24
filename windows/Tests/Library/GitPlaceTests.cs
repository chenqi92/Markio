using System.Diagnostics;
using Markio.Tests.Writing;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>从资料库这一层看 Git：看看仓库、连上、不让写。</summary>
public class GitPlaceTests : GitPlaceBench
{
    [GitTheory, InlineData("sha1"), InlineData("sha256")]
    public async Task 看看仓库连上写了传回去再打开还在(string format)
    {
        var server = Git(format);
        server.Commit(("日记/一.md", "春茶", GitEntry.Plain), ("读书/深/二.md", "二", GitEntry.Plain), (".github/a.yml", "a", GitEntry.Plain));
        server.Commit("feature/茶", ("茶/一.md", "茶", GitEntry.Plain));
        var library = Library(Scratch(), transport: server);
        var seen = await library.Survey(new Origin.Git(server.Address), FakeGit.Token);
        Assert.Equal(["feature/茶", "main"], seen.Branches);
        Assert.Equal(["日记", "读书", "读书/深"], seen.Folders);
        Assert.Equal((server.Address, "main", "Markio"), (seen.Origin.Address, seen.Origin.Branch, seen.Origin.Author.Length > 0 ? "Markio" : ""));
        // 分支名字里有斜杠，后面还跟着文件夹。
        var other = await library.Survey(new Origin.Git(server.Address, "feature", "茶/茶"), FakeGit.Token);
        Assert.Equal(("feature/茶", "茶"), (other.Origin.Branch, other.Origin.Path));
        Assert.Equal("账号或令牌不对", (await Refuses(() => library.Survey(new Origin.Git(server.Address), "错的"))).Message);
        Assert.Equal("对面没有“没有的”这条分支", (await Refuses(() => library.Survey(new Origin.Git(server.Address, "没有的"), FakeGit.Token))).Message);
        Assert.Empty(await library.Places());

        var kit = await Connect(server);
        var place = Assert.Single(await kit.Library.Places());
        // 分支、名字、邮箱都定下来写进名单，以后对面换了默认的分支也不跟着跑。
        Assert.True(place.Origin is Origin.Git { Branch: "main", Path: "", Author.Length: > 0, Mail: var mail } && mail.EndsWith("@127.0.0.1"));
        await kit.Desk.Edit("日记/一.md", "春茶一两");
        await kit.Library.Create(kit.Place, "日记", "二", "黄酒");
        Assert.Equal(2, await kit.Library.Unsent(kit.Place));
        await kit.Refresh();
        Assert.Equal(0, await kit.Library.Unsent(kit.Place));
        Assert.Equal(("春茶一两", "黄酒"), (server.All["日记/一.md"], server.All["日记/二.md"]));
        Assert.True(await kit.Status() is { Trouble: null, Refused: null, LastSynced: not null, IsSyncing: false });
        Assert.Equal(TroubleCode.Exists, (await Refuses(() => kit.Library.AddRemote("又一个", new Origin.Git(server.Address + "/"), FakeGit.Token))).Code);
        await kit.Library.Stop();

        var again = Library(kit.Desk.Home, kit.Secrets, server);
        Assert.Equal(place.Origin, Assert.Single(await again.Places()).Origin);
        server.ForgetRequests();
        await again.Refresh(kit.Place);
        Assert.Single(server.Requests);
    }

    [GitFact]
    public async Task 空仓库也连得上第一次推就有了分支()
    {
        var server = Git();
        var kit = await Connect(server);
        Assert.Null(server.Head());
        await kit.Library.Create(kit.Place, "", "一", "春茶");
        await kit.Refresh();
        Assert.Equal((1, "春茶"), (server.Count(), server.All["一.md"]));
    }

    /// <summary>真正用的地址不带 <c>.git</c>：关掉再打开还接着原来的记录，也不能再加一遍。</summary>
    [GitFact]
    public async Task 不认尾巴的服务器关掉再开删的不会回来()
    {
        var server = Git();
        server.Commit([.. Enumerable.Range(0, 6).Select(at => ($"{at}.md", (string?)Handy.Lines(at * 10, at * 10 + 4), GitEntry.Plain))]);
        var over = new GitDoorTests.Tailless(server);
        var kit = await Connect(server, over);
        Assert.Equal(TroubleCode.Exists, (await Refuses(() => kit.Library.AddRemote("又一个", new Origin.Git(server.Address), FakeGit.Token))).Code);
        for (var turn = 0; turn < 2; turn++)
        {
            await kit.Library.Stop();
            File.Delete(await kit.File($"{turn + 1}.md"));
            File.AppendAllText(await kit.File("0.md"), $"\n关着的时候写的 {turn}\n");
            var library = Library(kit.Desk.Home, kit.Secrets, over);
            kit = kit with { Desk = new Desk(library, kit.Place, kit.Desk.Home, kit.Desk.Home) };
            for (var times = 0; times < 2; times++) await kit.Refresh();
        }
        Assert.Equal(["0.md", "3.md", "4.md", "5.md"], server.All.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(Handy.Lines(0, 4) + "\n关着的时候写的 0\n\n关着的时候写的 1\n", server.All["0.md"]);
        Assert.Equal(4, (await kit.Library.Docs()).Count);
    }

    /// <summary>对面有、这里不碰的，说得出是哪几个，不算出错。</summary>
    [GitFact]
    public async Task 不碰的在状态里说得出来()
    {
        var server = Git();
        server.Commit(("一.md", "春茶", GitEntry.Plain), ("别名.md", "一.md", GitEntry.Link), ("子仓库", new string('1', 40), GitEntry.Module));
        var kit = await Connect(server);
        var status = await kit.Status();
        Assert.Null(status.Trouble);
        Assert.Equal(["别名.md", "子仓库"], status.Untouched.Select(one => one.Path).Order(StringComparer.Ordinal));
        Assert.Contains("链接", status.Untouched.Single(one => one.Path == "别名.md").Why);
    }

    /// <summary>不会只给目录的服务器，看一眼就要把整个仓库拉下来：不列文件夹，照样连得上。</summary>
    [GitFact]
    public async Task 不会只给目录的服务器不为了看一眼全取下来()
    {
        var server = Git();
        server.Commit(("日记/一.md", "春茶", GitEntry.Plain));
        server.Git("config", "uploadpack.allowFilter", "false");
        var library = Library(Scratch(), transport: server);
        var seen = await library.Survey(new Origin.Git(server.Address), FakeGit.Token);
        Assert.Null(seen.Folders);
        Assert.Equal(["main"], seen.Branches);
        Assert.DoesNotContain(server.Requests, ask => ask.Body?.Text().Contains("deepen 1") == true);
        var place = (await library.AddRemote("笔记", seen.Origin with { Path = "日记" }, FakeGit.Token)).Id;
        await library.Refresh(place);
        Assert.Equal(["一.md"], (await library.Docs()).Select(card => card.Path));
    }

    /// <summary>看仓库的时候别的照常用。</summary>
    [GitFact]
    public async Task 看仓库不耽误别的()
    {
        var server = Git();
        server.Commit(("日记/一.md", "春茶", GitEntry.Plain));
        var library = Library(Scratch(), transport: new Meddler(server, before: ask =>
        {
            if (ask.Body?.Text().Contains("deepen 1") == true) Thread.Sleep(1_500);
        }));
        var looking = library.Survey(new Origin.Git(server.Address), FakeGit.Token);
        await Task.Delay(300);
        var clock = Stopwatch.StartNew();
        await library.Docs();
        Assert.True(clock.ElapsedMilliseconds < 500, $"等了 {clock.ElapsedMilliseconds} 毫秒");
        Assert.False(looking.IsCompleted);
        Assert.Equal(["日记"], (await looking).Folders);
    }

    /// <summary>写在地址里的密码不进名单。</summary>
    [GitFact]
    public async Task 地址里的密码不留()
    {
        var server = Git();
        var home = Scratch();
        var library = Library(home, transport: server);
        await library.AddRemote("笔记", new Origin.Git(server.Address.Replace("://", $"://chen:{Hidden}@")), FakeGit.Token);
        Assert.True(Assert.Single(await library.Places()).Origin is Origin.Git { User: "chen" } origin && origin.Address == server.Address);
        await library.Stop();
        NoWhere(home);
    }

    /// <summary>换到另一个空仓库：当成头一次连，全推过去，一篇都不删。换回来也一样。</summary>
    [GitFact]
    public async Task 换到空仓库不删本地的()
    {
        var (server, other) = (Git(), Git("sha256"));
        server.Commit([.. Enumerable.Range(0, 20).Select(at => ($"{at}.md", (string?)$"第 {at} 篇", GitEntry.Plain))]);
        var kit = await Connect(server);
        await kit.Library.Reconnect(kit.Place, new Origin.Git(other.Address), null);
        await kit.Refresh();
        Assert.Empty((await kit.Status()).Held);
        Assert.Equal(20, (await kit.Library.Docs()).Count);
        Handy.Same(server.All, other.All);
        await kit.Desk.Edit("3.md", "在新的仓库里改过");
        await kit.Refresh();
        await kit.Library.Reconnect(kit.Place, new Origin.Git(server.Address), null);
        await kit.Refresh();
        Assert.Equal(20, (await kit.Library.Docs()).Count(card => !card.Path.Contains('（')));
        Assert.Contains("在新的仓库里改过", string.Concat(server.All.Values));
        Assert.Contains("第 3 篇", string.Concat(server.All.Values));
        // 对面没有的分支、连不上的地址，还是老样子。
        await Refuses(() => kit.Library.Reconnect(kit.Place, new Origin.Git(other.Address, "没有的"), null));
        Assert.True((await kit.Library.Places()).Single().Origin is Origin.Git { Branch: "main" } origin && origin.Address == server.Address);
    }

    // 不让写

    [GitFact]
    public async Task 不让写的说出原话只收点了再试接着推()
    {
        var server = Git();
        server.Commit(("一.md", "春茶", GitEntry.Plain));
        var kit = await Connect(server);
        var hook = Path.Combine(server.Repo, "hooks", "update");
        Directory.CreateDirectory(Path.GetDirectoryName(hook)!);
        File.WriteAllText(hook, "#!/bin/sh\necho '这条分支受保护' >&2\nexit 1\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        await kit.Library.Create(kit.Place, "", "二", "黄酒");
        await kit.Refresh();
        var status = await kit.Status();
        Assert.Equal(TroubleCode.NoPermission, status.Kind);
        Assert.StartsWith("服务器不让写，改成只收了：", status.Trouble);
        Assert.Contains("这条分支受保护", status.Refused);
        Assert.Equal(1, await kit.Library.Unsent(kit.Place));

        // 以后照收，不再去推；重新打开应用也一样。
        await kit.Library.Stop();
        var library = Library(kit.Desk.Home, kit.Secrets, server);
        server.Commit(("三.md", "别人写的", GitEntry.Plain));
        server.ForgetRequests();
        await library.Refresh(kit.Place);
        Assert.Equal(3, (await library.Docs()).Count);
        Assert.DoesNotContain(server.Requests, FakeGit.IsPush);
        Assert.Contains("这条分支受保护", (await library.Status(kit.Place)).Refused);

        // 还是不让，再说一遍；让了就推上去。
        await library.Retry(kit.Place);
        Assert.NotNull((await library.Status(kit.Place)).Refused);
        File.Delete(hook);
        await library.Retry(kit.Place);
        Assert.True(await library.Status(kit.Place) is { Refused: null, Trouble: null });
        Assert.Equal("黄酒", server.All["二.md"]);
    }

    [GitFact]
    public async Task 人设成只看的只取不传()
    {
        var server = Git();
        server.Commit(("一.md", "春茶", GitEntry.Plain));
        var kit = await Connect(server);
        await kit.Library.SetReadOnly(kit.Place, true);
        server.Commit(("一.md", "秋茶", GitEntry.Plain));
        server.ForgetRequests();
        await kit.Refresh();
        Assert.Equal("秋茶", (await kit.Library.Open(await kit.Desk.Id("一.md"))).Text);
        Assert.DoesNotContain(server.Requests, ask => ask.Url.AbsoluteUri.Contains("receive-pack"));
    }

    /// <summary>应用里把一整夹挪进不要的文件夹：里面的链接跟着改了，内容和原来不一样，也还是那几篇，一篇都不能从仓库里没了。</summary>
    [GitTheory, InlineData(true), InlineData(false)]
    public async Task 应用里挪一夹到不要的地方仓库里还在(bool isStarted)
    {
        var server = Git();
        server.Commit([(".gitignore", "草稿/\n", GitEntry.Plain), ("首页.md", "[零](日记/0.md)\n", GitEntry.Plain),
            .. Enumerable.Range(0, 6).Select(at => ($"日记/{at}.md", (string?)$"{Handy.Lines(at * 10, at * 10 + 4)}\n[回首页](../首页.md) [下一篇]({(at + 1) % 6}.md)\n", GitEntry.Plain))]);
        var kit = await Connect(server, pace: Still with { Gap = TimeSpan.Zero, Pause = Ever });
        await kit.Library.Create(kit.Place, "草稿", "一直在的", "从来不推");
        await kit.Refresh();
        if (isStarted) kit.Library.Start();
        await kit.Library.MoveFolder("日记", "草稿/深/日记", kit.Place);
        await kit.Refresh();
        Assert.True(await kit.Status() is { Trouble: null, Held.Count: 0 }, (await kit.Status()).Trouble);
        Assert.Equal([".gitignore", .. Enumerable.Range(0, 6).Select(at => $"草稿/深/日记/{at}.md"), "首页.md"], server.Tree().Keys.Order(StringComparer.Ordinal));
        Assert.Contains("[回首页](../../../首页.md)", server.All["草稿/深/日记/0.md"]);
        Assert.Contains("草稿/深/日记/0.md", server.All["首页.md"]);
        Assert.Equal(2, server.Count());
        // 再挪一次、改一个字，照常。
        await kit.Library.MoveFolder("草稿/深/日记", "草稿/日记", kit.Place);
        await kit.Desk.Edit("草稿/日记/3.md", "改过了");
        await kit.Refresh();
        Assert.Equal("改过了", server.All["草稿/日记/3.md"]);
        Assert.Equal(7, server.All.Count);
        // 应用里真的删，就是删。
        await kit.Library.TrashFolder("草稿/日记", kit.Place);
        await kit.Refresh();
        Assert.Equal(["首页.md"], server.All.Keys);
    }

    /// <summary>没同步之前挪了好几次，从最早的那里算起；挪回来的就是没挪过。</summary>
    [GitFact]
    public async Task 接连挪几次认得出原来那一篇()
    {
        var server = Git();
        server.Commit((".gitignore", "草稿/\n", GitEntry.Plain), ("首页.md", "首页\n", GitEntry.Plain), ("一.md", "[首页](首页.md)\n", GitEntry.Plain), ("二.md", "[首页](首页.md)\n\n二\n", GitEntry.Plain));
        var kit = await Connect(server);
        await kit.Library.Move(await kit.Desk.Id("一.md"), "读书/一.md");
        await kit.Library.Move(await kit.Desk.Id("读书/一.md"), "草稿/深/一.md");
        await kit.Library.Move(await kit.Desk.Id("二.md"), "草稿/二.md");
        await kit.Library.Move(await kit.Desk.Id("草稿/二.md"), "二.md");
        await kit.Refresh();
        Assert.Null((await kit.Status()).Trouble);
        Assert.Equal([".gitignore", "二.md", "草稿/深/一.md", "首页.md"], server.Tree().Keys.Order(StringComparer.Ordinal));
        Assert.Contains("../../首页.md", server.All["草稿/深/一.md"]);
    }
}
