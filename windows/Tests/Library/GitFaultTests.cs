using System.Text;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>对着真的 git 出各种岔子。每一条都说清楚两边最后各剩什么。</summary>
public class GitFaultTests : GitBench
{
    // 推的时候

    /// <summary>推成了，回音丢了：看一眼分支头是我们的提交，当成推成了，不再推第二遍。</summary>
    [GitTheory, InlineData("sha1"), InlineData("sha256")]
    public async Task 推成了没等到回音(string format)
    {
        var (server, one, two) = await Five(format);
        one.Put("0.md", "改过了");
        one.Put("新.md", "新的");
        File.Delete(one.Disk.File("1.md"));
        await server.Break(new { method = "POST", path = "git-receive-pack", lose = true });
        await Fine(one);
        Assert.Equal((2, 1), (server.Count(), Pushes(server)));
        using (var ledger = one.Ledger()) Assert.False(ledger.IsWaiting || ledger.Leaving().Count > 0);
        await Fine(two);
        Same(server, one, two);
        Assert.Equal((5, "改过了"), (server.All.Count, two.Disk.Text("0.md")));
    }

    /// <summary>回音只来了几个字节：同样说不清，同样看一眼就清楚。</summary>
    [GitTheory, InlineData(1), InlineData(6), InlineData(20)]
    public async Task 推成了回音断在半截(int bytes)
    {
        var (server, one, two) = await Five();
        one.Put("0.md", "改过了");
        await server.Break(new { method = "POST", path = "git-receive-pack", cut = bytes });
        await Fine(one);
        Assert.Equal(2, server.Count());
        await Fine(two);
        Same(server, one, two);
    }

    /// <summary>没等到回音，接着网也断了：两边都不动，记着打算写过什么。网好了认出来是自己写的，不留副本。</summary>
    [GitTheory, InlineData(true), InlineData(false)]
    public async Task 没等到回音网也断了(bool isWritten)
    {
        var (server, one, two) = await Five();
        one.Put("0.md", "改过了\n\n" + one.Disk.Text("0.md"));
        one.Put("新.md", "新的一篇\n");
        var isOut = false;
        server.Plan = ask =>
        {
            if (isOut) return new Fault.Lost();
            if (!FakeGit.IsPush(ask)) return null;
            isOut = true;
            return isWritten ? new Fault.ReplyLost() : new Fault.Lost();
        };
        Assert.Equal(TroubleCode.Offline, (await one.Sync()).Stopped?.Code);
        Assert.Equal(isWritten ? 2 : 1, server.Count());
        // 这会儿人又接着写，另一台也在同一篇上写了，还删了刚推上去的那一篇。
        one.Put("0.md", one.Disk.Text("0.md") + "\n书房接着写的\n");
        server.Plan = null;
        await Fine(two);
        two.Put("0.md", "手机写在最前面\n\n" + two.Disk.Text("0.md"));
        await Fine(two);
        await Fine(one);
        await Fine(two);
        await Fine(one);
        Same(server, one, two);
        Assert.Equal(6, server.All.Count);
        // 三处写的都在，原来的也在，没有哪一句写了两遍。
        foreach (var said in (string[])["手机写在最前面", "改过了", Handy.Lines(0, 6), "书房接着写的"]) Assert.Equal(2, server.All["0.md"].Split(said).Length);
    }

    /// <summary>根本没送到：对面还是老样子，当成没写成，马上再推一次。</summary>
    [GitFact]
    public async Task 推的那一下没送到()
    {
        var (server, one, two) = await Five();
        one.Put("0.md", "改过了");
        var first = Once();
        server.Plan = ask => FakeGit.IsPush(ask) && first() ? new Fault.Lost() : null;
        await Fine(one);
        Assert.Equal((2, 2), (server.Count(), Pushes(server)));
        await Fine(two);
        Same(server, one, two);
    }

    /// <summary>东西只传过去一半：对面拆不开，什么都没动。再推一次。</summary>
    [GitFact]
    public async Task 推到一半断了()
    {
        var (server, one, two) = await Five();
        one.Put("0.md", "改过了");
        var first = Once();
        server.Plan = ask => FakeGit.IsPush(ask) && first() ? new Fault.Cut() : null;
        await Fine(one);
        Assert.Equal(2, server.Count());
        await Fine(two);
        Same(server, one, two);
    }

    /// <summary>推的前一刻别人先推了：不强推，看过别人的再推，两个人写的都在。</summary>
    [GitTheory, InlineData(true), InlineData(false)]
    public async Task 推的前一刻别人先推了(bool isSame)
    {
        var (server, one, _) = await Five();
        one.Put("0.md", one.Disk.Text("0.md") + "\n书房写的\n");
        var first = Once();
        // 在打过招呼以后插进去，靠对面核对旧编号才挡得住。
        server.Plan = ask =>
        {
            if (FakeGit.IsPush(ask) && first()) server.Commit((isSame ? "0.md" : "别的.md", isSame ? "别人写的\n\n" + Handy.Lines(0, 6) : "别人的", GitEntry.Plain));
            return null;
        };
        await Fine(one);
        Assert.Equal((3, 2), (server.Count(), Pushes(server)));
        Same(server, one);
        Assert.Equal((isSame ? "别人写的\n\n" : "") + Handy.Lines(0, 6) + "\n书房写的\n", server.All["0.md"]);
        Assert.Equal(isSame ? 5 : 6, server.All.Count);
    }

    /// <summary>受保护的分支：看两眼还是不行，就只收不发，把服务器的原话说出来。本地写的、删的都原样留着，别人的照样进来。</summary>
    [GitTheory, InlineData("update"), InlineData("pre-receive")]
    public async Task 不让写的分支改成只收(string hook)
    {
        var (server, one, two) = await Five();
        var file = Path.Combine(server.Repo, "hooks", hook);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "#!/bin/sh\necho 'GH006: Protected branch update failed.' >&2\nexit 1\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        one.Put("0.md", one.Disk.Text("0.md") + "\n书房写的\n");
        one.Put("新.md", "新的一篇");
        File.Delete(one.Disk.File("1.md"));
        File.Move(one.Disk.File("2.md"), one.Disk.File("二.md"));
        var report = await one.Sync();
        Assert.Contains("hook declined", report.Refused);
        Assert.Contains("GH006: Protected branch update failed.", report.Refused);
        Assert.Null(report.Stopped);
        Assert.Equal((2, 1), (Pushes(server), server.Count()));

        // 以后只收：别人推的进来，自己的不再去推，删的、改名的也没有被补回来。
        File.Delete(file);
        server.Commit(("别人的.md", "别人写的", GitEntry.Plain), ("0.md", "别人写在前面\n\n" + Handy.Lines(0, 6), GitEntry.Plain));
        server.ForgetRequests();
        report = await one.Sync();
        Assert.Contains("hook declined", report.Refused);
        Assert.Equal(0, Pushes(server));
        Handy.Same(new Dictionary<string, string>
        {
            ["0.md"] = "别人写在前面\n\n" + Handy.Lines(0, 6) + "\n书房写的\n", ["二.md"] = Handy.Lines(20, 26), ["3.md"] = Handy.Lines(30, 36), ["4.md"] = Handy.Lines(40, 46),
            ["新.md"] = "新的一篇", ["别人的.md"] = "别人写的",
        }, one.Disk.All());

        // 人点了再试，攒着的一次全推上去。
        using (var ledger = one.Ledger()) Engine.Forgive(ledger);
        await Fine(one);
        await Fine(two);
        Same(server, one, two);
        Assert.Equal((3, 6), (server.Count(), server.All.Count));
    }

    /// <summary>正好撞上别人在写：对面说锁着，多等几次就好，不能当成不让写。</summary>
    [GitFact]
    public async Task 分支正锁着等一等再推()
    {
        var (server, one, two) = await Five();
        var name = Path.Combine(server.Repo, "refs/heads/main.lock");
        File.WriteAllText(name, "");
        one.Put("0.md", "改过了");
        var turns = 0;
        server.Plan = ask =>
        {
            if (FakeGit.IsPush(ask) && ++turns == 3) File.Delete(name);
            return null;
        };
        await Fine(one);
        Assert.Equal((3, 2), (Pushes(server), server.Count()));
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)], one.Rests);
        await Fine(two);
        Same(server, one, two);
    }

    /// <summary>有权限看、没权限写：说出来，本地的都在，对面没动。</summary>
    [GitFact]
    public async Task 令牌只能看不能写()
    {
        var (server, one, _) = await Five();
        var before = server.Head();
        one.Put("0.md", "改过了");
        server.Plan = ask => ask.Url.AbsoluteUri.Contains("git-receive-pack") ? new Fault.Status(403) : null;
        var report = await one.Sync();
        Assert.Null(report.Refused);
        Assert.Equal(TroubleCode.NoPermission, report.Stopped?.Code);
        Assert.Equal((before, "改过了"), (server.Head(), one.Disk.Text("0.md")));
        server.Plan = null;
        await Fine(one);
        Assert.Equal("改过了", server.All["0.md"]);
    }

    // 看的时候

    /// <summary>每一步、每一种不对的回应：两边一个字节都不动，好了以后照常同步完。</summary>
    [GitTheory]
    [InlineData("refs", 409), InlineData("refs", 412), InlineData("refs", 429), InlineData("refs", 500), InlineData("refs", 503), InlineData("refs", 404), InlineData("refs", 0)]
    [InlineData("fetch", 409), InlineData("fetch", 412), InlineData("fetch", 429), InlineData("fetch", 500), InlineData("fetch", 404), InlineData("fetch", 0)]
    [InlineData("greet", 409), InlineData("greet", 412), InlineData("greet", 429), InlineData("greet", 500), InlineData("greet", 404), InlineData("greet", 0)]
    [InlineData("push", 409), InlineData("push", 412), InlineData("push", 429), InlineData("push", 500), InlineData("push", 503), InlineData("push", 0)]
    public async Task 哪一步说不行两边都不动(string step, int status)
    {
        var (server, one, two) = await Five();
        two.Put("4.md", "手机改的");
        await Fine(two);
        one.Put("0.md", "书房改的");
        File.Delete(one.Disk.File("1.md"));
        var (here, there) = (one.Disk.All(), server.Head());
        bool Is(HttpAsk ask) => step switch
        {
            "refs" => IsRefs(ask), "fetch" => ask.Body is not null && !IsRefs(ask) && !FakeGit.IsPush(ask), "greet" => ask.Method == "GET", _ => FakeGit.IsPush(ask),
        };
        server.ForgetRequests();
        // 0 是给一份登录页，状态还是 200。
        server.Plan = ask => Is(ask) ? status == 0 ? new Fault.Login() : new Fault.Status(status) : null;
        var report = await one.TrySync();
        Assert.True(report is null || report.Stopped is not null || report.Troubles.Count > 0);
        Assert.Equal(there, server.Head());
        // 目录看清楚了的，对面改的那一篇可以先进来；自己的两处一样都不少。
        here["4.md"] = one.Disk.Text("4.md")!;
        Handy.Same(here, one.Disk.All());
        Assert.Null(report?.Refused);
        // 推不过去的说得出原因，也不会一趟里推个没完。
        if (step == "push" && status >= 500) Assert.Equal((TroubleCode.BadServer, 2), (report!.Stopped!.Code, Pushes(server)));
        server.Plan = null;
        await Fine(one);
        await Fine(two);
        Same(server, one, two);
        Handy.Same(new Dictionary<string, string> { ["0.md"] = "书房改的", ["2.md"] = Handy.Lines(20, 26), ["3.md"] = Handy.Lines(30, 36), ["4.md"] = "手机改的" }, server.All);
    }

    /// <summary>目录断在哪一个字节都不算列全：不删、不推，下次从上回的地方接着来。</summary>
    [GitFact]
    public async Task 目录没列全的时候不删()
    {
        var (server, one, _) = await Five();
        server.Commit(("0.md", null, ""), ("1.md", null, ""), ("别的.md", "别人的", GitEntry.Plain));
        var here = one.Disk.All();
        foreach (var bytes in (int[])[1, 40, 90, 120])
        {
            foreach (var skip in (int[])[0, 1])
            {
                await server.Break(new { method = "POST", path = "git-upload-pack", cut = bytes, skip });
                Assert.Null(await one.TrySync());
                Handy.Same(here, one.Disk.All());
            }
        }
        foreach (var fault in (Fault[])[new Fault.HalfList(), new Fault.EmptyList()])
        {
            server.Plan = ask => server.IsList(ask) ? fault : null;
            // 说自己什么都没有的，最多是问人，不会删。
            if (await one.TrySync() is { } report) Assert.Equal(5, report.Held.Count);
            Handy.Same(here, one.Disk.All());
        }
        server.Plan = null;
        // 问过还没答的，真少了的那两篇也等人说了才删。
        Assert.Equal(["0.md", "1.md"], (await one.Sync(isApproving: true)).Held);
        await one.Sync();
        Same(server, one);
        Assert.Equal(["0.md", "1.md"], one.Folder.Trashed().Select(gone => gone.Path).Order());
    }

    /// <summary>要文件内容的时候断了：没取到的下次再取，取到的不白取，本地没有半截的文件。</summary>
    [GitFact]
    public async Task 取内容的时候断了()
    {
        var (server, one, _) = await Five();
        server.Commit([.. Enumerable.Range(0, 8).Select(at => ($"新{at}.md", (string?)Handy.Lines(at, at + 40), GitEntry.Plain))]);
        await server.Break(new { method = "POST", path = "git-upload-pack", cut = 700, skip = 2 });
        await one.TrySync();
        foreach (var (path, text) in one.Disk.All()) Assert.Equal(server.All[path], text);
        await Fine(one);
        Same(server, one);
    }

    /// <summary>对面清理过，上次那个提交已经没有了：从头要一遍目录，一样对得上。</summary>
    [GitFact]
    public async Task 对面忘了上次那个提交()
    {
        var (server, one, two) = await Five();
        var tree = server.Git("commit-tree", "main^{tree}", "-m", "历史压成一个");
        server.Git("update-ref", "refs/heads/main", tree);
        server.Git("reflog", "expire", "--expire=now", "--all");
        server.Git("-c", "gc.auto=1", "gc", "--prune=now", "-q");
        one.Put("0.md", "改过了");
        await Fine(one);
        await Fine(two);
        Same(server, one, two);
        Assert.Equal(2, server.Count());
    }

    // 对面被人动过

    /// <summary>别人强推回了旧的：照对面的来，被退掉的那些字在“以前的版本”和回收站里，还没推的本地改动并进去。</summary>
    [GitFact]
    public async Task 别人强推回了旧的()
    {
        var (server, one, two) = await Five();
        var old = server.Head()!;
        one.Put("0.md", "推过又被人退掉的");
        one.Put("新.md", "推过又被人退掉的新的一篇");
        await Fine(one);
        await Fine(two);
        server.Git("update-ref", "refs/heads/main", old);
        one.Put("1.md", one.Disk.Text("1.md") + "\n还没推的\n");
        one.Kept.Clear();
        await Fine(one);
        Assert.Equal(["推过又被人退掉的"], one.Kept);
        Assert.Equal(["新.md"], one.Folder.Trashed().Select(gone => gone.Path));
        await Fine(two);
        Same(server, one, two);
        Assert.Equal((Handy.Lines(0, 6), Handy.Lines(10, 16) + "\n还没推的\n"), (server.All["0.md"], server.All["1.md"]));
        // 是接着旧的往下推，没有把别人退掉的又推回来。
        Assert.Equal(old, server.Git("rev-parse", "main~1"));
    }

    /// <summary>对面被清空：一篇都不删，先问人。说不是的，从本地补回去。</summary>
    [GitTheory, InlineData(true), InlineData(false)]
    public async Task 对面清空了先问人(bool isGone)
    {
        var (server, one, _) = await Five();
        var here = one.Disk.All();
        server.Commit([.. here.Keys.Select(path => (path, (string?)null, ""))]);
        var report = await one.Sync();
        Assert.Equal(5, report.Held.Count);
        Handy.Same(here, one.Disk.All());
        Assert.Equal(0, Pushes(server));
        using (var ledger = one.Ledger())
        {
            var engine = new Engine(one.Folder, server.Over(server), ledger, "书房");
            if (isGone) engine.Approve(report.Held);
            else engine.PutBack(report.Held);
        }
        await one.Sync();
        Handy.Same(isGone ? new Dictionary<string, string>() : here, server.All);
        Same(server, one);
        Assert.Equal(isGone ? 5 : 0, one.Folder.Trashed().Count);
    }

    /// <summary>整个仓库删了重建，一个提交都没有：和清空一样先问，不会悄悄把本地的全推上去，也不会全删掉。</summary>
    [GitFact]
    public async Task 仓库重建了一个提交都没有()
    {
        var (server, one, _) = await Five();
        var here = one.Disk.All();
        server.Git("update-ref", "-d", "refs/heads/main");
        var report = await one.Sync();
        Assert.Equal(5, report.Held.Count);
        Handy.Same(here, one.Disk.All());
        Assert.Null(server.Head());
        using (var ledger = one.Ledger()) new Engine(one.Folder, server.Over(server), ledger, "书房").PutBack(report.Held);
        await Fine(one);
        Assert.Equal(1, server.Count());
        Same(server, one);
    }

    /// <summary>只是这条分支没了，别的还在：说出来，两边都不动。</summary>
    [GitFact]
    public async Task 这条分支没了()
    {
        var (server, one, _) = await Five();
        var here = one.Disk.All();
        server.Git("branch", "dev", "main");
        server.Git("update-ref", "-d", "refs/heads/main");
        var trouble = await Assert.ThrowsAsync<Trouble>(() => one.Sync());
        Assert.Equal((TroubleCode.NotFound, "对面没有“main”这条分支"), (trouble.Code, trouble.Message));
        Handy.Same(here, one.Disk.All());
        Assert.Equal("", server.Git("for-each-ref", "refs/heads/main"));
    }

    // 地址

    private sealed class Plain(Func<HttpAsk, HttpReply> answer) : ITransport
    {
        public List<HttpAsk> Seen { get; } = [];

        public Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel)
        {
            Seen.Add(ask);
            return Task.FromResult(answer(ask));
        }
    }

    private static Task<Trouble> Probe(ITransport line) =>
        Assert.ThrowsAsync<Trouble>(() => new Origin.Git("https://git.example.com/chen/notes").Remote("秘密的令牌", line)!.Probe(true, CancellationToken.None));

    [Theory]
    [InlineData("http://git.example.com/chen/notes.git/info/refs?service=git-upload-pack", "http://git.example.com", TroubleCode.BadServer)]
    [InlineData("/users/sign_in", "权限", TroubleCode.NotFound)]
    [InlineData("https://other.example.com/users/sign_in", "权限", TroubleCode.NotFound)]
    public async Task 退到不加密的转去登录页的都不跟(string to, string say, TroubleCode code)
    {
        var line = new Plain(_ => new HttpReply(302, HttpAsk.Table(("Location", to)), []));
        var trouble = await Probe(line);
        Assert.Contains(say, trouble.Message);
        Assert.Equal(code, trouble.Code);
        Assert.All(line.Seen, ask => Assert.Equal("https://git.example.com", ask.Url.GetLeftPart(UriPartial.Authority)));
    }

    /// <summary>搬到了别的主机、别的端口：跟过去看一眼，密码一次都不带；那边要密码的，说清楚搬到了哪里。</summary>
    [Theory]
    [InlineData("https://other.example.com", 401)]
    [InlineData("https://other.example.com", 404)]
    [InlineData("https://git.example.com:8443", 401)]
    public async Task 搬到别处的跟过去不带密码(string there, int status)
    {
        var line = new Plain(ask => ask.Url.AbsoluteUri.StartsWith("https://git.example.com/", StringComparison.Ordinal)
            ? new HttpReply(301, HttpAsk.Table(("Location", there + ask.Url.PathAndQuery)), []) : new HttpReply(status, HttpAsk.Table(("WWW-Authenticate", "Basic realm=\"git\"")), []));
        var trouble = await Probe(line);
        Assert.Equal((TroubleCode.BadCredentials, $"这个仓库搬到了 {there}，密码没有带过去。请直接填那个地址"), (trouble.Code, trouble.Message));
        Assert.Equal([true, false], line.Seen.Select(ask => ask.Header("Authorization") is not null));
    }

    /// <summary>公开的仓库搬了家，照样看得到，以后直接去那边，密码还是不带。</summary>
    [GitFact]
    public async Task 公开的仓库搬到别处照样看得到()
    {
        var server = Git();
        server.Commit(("一.md", "春茶", GitEntry.Plain));
        const string old = "https://git.example.com/chen/notes.git", there = "https://other.example.com/notes.git";
        var seen = new List<(string Host, bool HasKey)>();
        var line = new Meddler(new Away(async (ask, cancel) =>
        {
            seen.Add((ask.Url.Host, ask.Header("Authorization") is not null));
            if (ask.Url.AbsoluteUri.StartsWith(old, StringComparison.Ordinal)) return new HttpReply(302, HttpAsk.Table(("Location", ask.Url.AbsoluteUri.Replace(old, there))), []);
            // 假的那边都要密码，这里替它放行，装成公开的。
            var headers = new Dictionary<string, string>(ask.Headers) { ["Authorization"] = "Basic " + Convert.ToBase64String($"chen:{FakeGit.Token}".Bytes()) };
            return await server.Send(ask with { Url = new Uri(ask.Url.AbsoluteUri.Replace(there, server.Address)), Headers = headers }, cancel);
        }));
        var device = Device(server);
        for (var turn = 0; turn < 2; turn++)
        {
            using var ledger = device.Ledger();
            await new Engine(device.Folder, new Origin.Git(old, "main").Remote("秘密的令牌", line)!, ledger, "书房") { IsWriting = false }.Run();
        }
        Assert.Equal("春茶", device.Disk.Text("一.md"));
        Assert.All(seen, one => Assert.Equal(one.Host == "git.example.com", one.HasKey));
        Assert.Equal("other.example.com", seen[^1].Host);
        Assert.Single(seen, one => one.Host == "git.example.com");
    }

    private sealed class Away(Func<HttpAsk, CancellationToken, Task<HttpReply>> answer) : ITransport
    {
        public Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel) => answer(ask, cancel);
    }

    [Theory]
    [InlineData("001e# service=git-upload-pack\n000000355201a1216ae040f0437c574723a3feaf25b5201a HEAD\0ok\n0000", "太旧")]
    [InlineData("<html>欢迎</html>", "不是 Git 仓库")]
    [InlineData("", "太旧")]
    [InlineData("000eversion 2\n0019object-format=sha512\n0000", "sha512")]
    public async Task 不是认得的仓库说清楚(string body, string say) =>
        Assert.Contains(say, (await Probe(new Plain(_ => new HttpReply(200, HttpAsk.Table(), Encoding.UTF8.GetBytes(body))))).Message);

    /// <summary>仓库改过名，还在同一台主机上：跟过去，以后直接用新的，令牌照给。</summary>
    [GitFact]
    public async Task 同一台主机里搬了家跟过去()
    {
        var server = Git();
        server.Commit(("一.md", "一", GitEntry.Plain));
        var moved = new Moved(server);
        var device = Device(server);
        var origin = new Origin.Git(server.Address.Replace("notes.git", "old.git"), "main");
        using var ledger = device.Ledger();
        var engine = new Engine(device.Folder, origin.Remote(FakeGit.Token, moved)!, ledger, "书房");
        Assert.Null((await engine.Run()).Stopped);
        Assert.Equal("一", device.Disk.Text("一.md"));
        moved.Turned = 0;
        await engine.Run();
        Assert.Equal(0, moved.Turned);
    }

    private sealed class Moved(FakeGit server) : ITransport
    {
        public int Turned { get; set; }

        public Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel)
        {
            if (!ask.Url.AbsolutePath.Contains("/old.git/")) return server.Send(ask, cancel);
            Turned++;
            return Task.FromResult(new HttpReply(301, HttpAsk.Table(("Location", ask.Url.AbsoluteUri.Replace("/old.git/", "/notes.git/"))), []));
        }
    }
}
