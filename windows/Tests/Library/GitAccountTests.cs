using System.Text;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>登录换来的令牌：只换一次、换了就存、只给它自己家。</summary>
public class GitAccountTests : GitPlaceBench
{
    /// <summary>令牌被收回了：换一次，先存好再用。</summary>
    [GitFact]
    public async Task 不认了换一次接着做()
    {
        var server = Git();
        server.Commit(("一.md", "春茶", GitEntry.Plain));
        var secrets = new Secrets();
        var isLooking = false;
        var town = new Town(server, body =>
        {
            Assert.Contains($"refresh_token={Hidden}", body);
            return Token(FakeGit.Token, Hidden + "2");
        });
        // 新令牌第一次用出去的时候，密钥库里已经是它了。
        var saved = new List<bool>();
        server.Plan = ask =>
        {
            if (isLooking && Encoding.UTF8.GetString(Convert.FromBase64String(ask.Header("Authorization")?[6..] ?? "")).EndsWith(":" + FakeGit.Token)) saved.Add(secrets.All.Values.Single().Contains(Hidden + "2"));
            return null;
        };
        var home = Scratch();
        var library = Library(home, secrets, town);
        var place = (await library.AddRemote("笔记", new Origin.Git(Lab), FakeGit.Token)).Id;
        await library.Refresh(place);
        await library.Stop();
        isLooking = true;
        // 密钥库里换成一份已经作废的。
        secrets.All[secrets.All.Keys.Single()] = Grant("作废了的");
        library = Library(home, secrets, town);
        await library.Create(place, "", "二", "黄酒");
        await library.Refresh(place);
        Assert.Equal((1, "黄酒"), (town.Renewed, server.All["二.md"]));
        Assert.True(saved.Count > 0 && saved.All(isSaved => isSaved));
        await library.Refresh(place);
        Assert.Equal(1, town.Renewed);
        await library.Stop();
        NoWhere(home);
    }

    /// <summary>续期令牌也不认了：说要重新登录，不再敲门，文件都在；登录好了接着同步。</summary>
    [GitFact]
    public async Task 换不了就要重新登录()
    {
        var server = Git();
        server.Commit(("一.md", "春茶", GitEntry.Plain));
        var town = new Town(server, _ => new HttpReply(400, HttpAsk.Table(), $$"""{"error":"invalid_grant","error_description":"{{Hidden}}"}""".Bytes()));
        var kit = await Connect(server, town, address: Lab);
        await kit.Library.Reconnect(kit.Place, (await kit.Library.Places()).Single().Origin, null);
        Assert.Equal("要重新登录（invalid_grant）", (await Refuses(() => kit.Library.Reconnect(kit.Place, new Origin.Git(Lab), Grant("作废了的")))).Message);
        // 没连成的不改原来的。
        await kit.Refresh();

        var home = kit.Desk.Home;
        await kit.Library.Stop();
        kit.Secrets.All[kit.Secrets.All.Keys.Single()] = Grant("作废了的");
        var library = Library(home, kit.Secrets, town);
        await library.Create(kit.Place, "", "二", "黄酒");
        var trouble = await Refuses(() => library.Refresh(kit.Place));
        Assert.Equal((TroubleCode.BadCredentials, "要重新登录（invalid_grant）"), (trouble.Code, trouble.Message));
        Assert.DoesNotContain(Hidden, $"{trouble}{(await library.Status(kit.Place)).Trouble}");
        Assert.Equal(2, (await library.Docs()).Count);
        server.ForgetRequests();
        await library.Flush();
        Assert.Empty(server.Requests);
        await library.Reconnect(kit.Place, new Origin.Git(Lab), FakeGit.Token);
        await library.Refresh(kit.Place);
        Assert.Equal("黄酒", server.All["二.md"]);
        Assert.Null((await library.Status(kit.Place)).Trouble);
    }

    /// <summary>拿着登录换来的那一份直接连，长的也存得下。</summary>
    [GitFact]
    public async Task 登录换来的直接当密码交进去()
    {
        var server = Git();
        var town = new Town(server);
        var kit = await Connect(server, town, secret: new Grant(new Grant.Shape("gitlab", "我的", FakeGit.Token, new string('长', 2_000))).Secret, address: Lab);
        Assert.True(kit.Secrets.All.Count > 1 && kit.Secrets.All.Values.All(part => Encoding.UTF8.GetByteCount(part) <= 2_560));
        await kit.Library.Create(kit.Place, "", "一", "春茶");
        await kit.Refresh();
        Assert.Equal("春茶", server.All["一.md"]);
        await kit.Library.Remove(kit.Place);
        Assert.Empty(kit.Secrets.All);
    }

    /// <summary>换了地址、密码空着：登录来的令牌只给原来那一家，不送到别人那里去。</summary>
    [GitTheory, InlineData("https://git.example.com/chen/notes.git"), InlineData("http://git.example.com/chen/notes.git"), InlineData("https://github.com/chen/notes.git")]
    public async Task 换了地方不把令牌带过去(string elsewhere)
    {
        var server = Git();
        server.Commit(("一.md", "春茶", GitEntry.Plain));
        var town = new Town(server);
        var kit = await Connect(server, town, secret: Grant(FakeGit.Token), address: Lab);
        var error = await Record.ExceptionAsync(() => kit.Library.Reconnect(kit.Place, new Origin.Git(elsewhere), null));
        Assert.DoesNotContain(town.Strays, one => one.HasKey);
        var trouble = Assert.IsType<Trouble>(error);
        Assert.Equal((TroubleCode.BadCredentials, "换了地方，要重新登录"), (trouble.Code, trouble.Message));
        Assert.Equal(0, town.Renewed);
        // 直接拿着它去连别处也一样。
        Assert.Equal(TroubleCode.BadCredentials, (await Refuses(() => kit.Library.AddRemote("别处", new Origin.Git(elsewhere), Grant(FakeGit.Token)))).Code);
        Assert.DoesNotContain(town.Strays, one => one.HasKey);
        // 原来那一处还好好的。
        await kit.Library.Create(kit.Place, "", "二", "黄酒");
        await kit.Refresh();
        Assert.Equal("黄酒", server.All["二.md"]);
    }

    /// <summary>自己家的地址写成不加密的，也只走加密的门。</summary>
    [GitFact]
    public async Task 自己家写成不加密的也走加密的()
    {
        var server = Git();
        server.Commit(("一.md", "春茶", GitEntry.Plain));
        var town = new Town(server);
        var kit = await Connect(server, town, secret: Grant(FakeGit.Token), address: Lab.Replace("https", "http"));
        Assert.Equal(Lab, Assert.IsType<Origin.Git>(Assert.Single(await kit.Library.Places()).Origin).Address);
        Assert.Empty(town.Strays);
        Assert.Single(await kit.Library.Docs());
    }

    /// <summary>先看看仓库、再连上，手里是同一份登录：看的时候就换过令牌的，连的时候要用新的那一份。</summary>
    [GitFact]
    public async Task 看仓库的时候换过的令牌接着用()
    {
        var (server, used) = (Git(), new HashSet<string>());
        server.Commit(("日记/一.md", "春茶", GitEntry.Plain));
        // 一份续期令牌只认一次。
        var town = new Town(server, body => used.Add(body.Split("refresh_token=")[1].Split('&')[0])
            ? Token(FakeGit.Token, Hidden + "2") : new HttpReply(400, HttpAsk.Table(), """{"error":"invalid_grant"}""".Bytes()));
        var (home, secrets) = (Scratch(), new Secrets());
        var library = Library(home, secrets, town);
        var secret = Grant("快到期的", left: 100);
        Assert.Equal(["日记"], (await library.Survey(new Origin.Git(Lab), secret)).Folders);
        await library.Survey(new Origin.Git(Lab, "main"), secret);
        var place = (await library.AddRemote("笔记", new Origin.Git(Lab), secret)).Id;
        await library.Refresh(place);
        Assert.Equal(1, town.Renewed);
        Assert.Contains(Hidden + "2", Assert.Single(secrets.All).Value);
        // 换一次密码，拿来的还是登录时的那一份。
        await library.Reconnect(place, new Origin.Git(Lab), secret);
        await library.Refresh(place);
        Assert.Equal(1, town.Renewed);
        Assert.Contains(Hidden + "2", Assert.Single(secrets.All).Value);
    }

    /// <summary>正换着令牌的时候关掉应用：旧的已经作废，新的要等它存好才走。</summary>
    [GitFact]
    public async Task 换令牌的时候关掉应用新的也存得下()
    {
        var server = Git();
        server.Commit(("一.md", "春茶", GitEntry.Plain));
        var gate = new TaskCompletionSource();
        var kit = await Connect(server, new Town(server), address: Lab);
        await kit.Library.Stop();
        kit.Secrets.All[kit.Secrets.All.Keys.Single()] = Grant("作废了的");
        var town = new Town(server, _ => Token(FakeGit.Token, Hidden + "2")) { Before = () => gate.Task };
        var library = Library(kit.Desk.Home, kit.Secrets, town);
        var going = library.Refresh(kit.Place);
        await Handy.Until(() => Task.FromResult(town.Renewed == 1), "来换令牌");
        var closing = library.DisposeAsync().AsTask();
        await Task.Delay(200);
        gate.SetResult();
        await Record.ExceptionAsync(() => going);
        await closing;
        Assert.Contains(Hidden + "2", Assert.Single(kit.Secrets.All).Value);

        var later = new Town(server);
        library = Library(kit.Desk.Home, kit.Secrets, later);
        await library.Create(kit.Place, "", "二", "黄酒");
        await library.Refresh(kit.Place);
        Assert.Equal(("黄酒", 0), (server.All["二.md"], later.Renewed));
    }

    /// <summary>换令牌的地方一直没有回音，关应用也不能一直等。</summary>
    [GitFact]
    public async Task 换令牌没有回音也关得掉()
    {
        var server = Git();
        var kit = await Connect(server, new Town(server), address: Lab);
        await kit.Library.Stop();
        kit.Secrets.All[kit.Secrets.All.Keys.Single()] = Grant("作废了的");
        var gate = new TaskCompletionSource();
        var town = new Town(server) { Before = () => gate.Task };
        var library = Library(kit.Desk.Home, kit.Secrets, town);
        var going = library.Refresh(kit.Place);
        await Handy.Until(() => Task.FromResult(town.Renewed == 1), "来换令牌");
        await library.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(8));
        await Record.ExceptionAsync(() => going);
        gate.SetException(Fault.Broken());
    }
}
