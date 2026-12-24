using Xunit;

namespace Markio.Tests.Library;

/// <summary>推没推成说不清、推之前对面又变了：说好的那一版不能记错，记错了同一句话就会出现两遍，或者别处删掉的又回来。</summary>
public class GitRaceTests : GitBench
{
    // 对面清空了

    private static async Task<Engine.Report> Asked(Rig device, IReadOnlyDictionary<string, string> here)
    {
        var report = await device.Sync();
        Handy.Same(here, device.Disk.All());
        Assert.Empty(device.Folder.Trashed());
        return report;
    }

    /// <summary>问了还没答，只因为改过一篇、别人补回一篇，就当成答了，把别的都扔掉。</summary>
    [GitTheory, InlineData("清空"), InlineData("重建"), InlineData("补回一篇")]
    public async Task 清空以后改过一篇也不能不问就删(string how)
    {
        var (server, one, _) = await Five();
        if (how == "重建") server.Git("update-ref", "-d", "refs/heads/main");
        else server.Commit([.. server.All.Keys.Select(path => (path, (string?)null, ""))]);
        one.Put("0.md", "改过了\n\n" + Handy.Lines(0, 6));
        var here = one.Disk.All();
        Assert.Equal(5, (await Asked(one, here)).Held.Count);
        // 还没问清楚，改过的也先不往空仓库里推。
        Assert.Equal(0, Pushes(server));
        if (how == "补回一篇") server.Commit(("1.md", Handy.Lines(10, 16), GitEntry.Plain));
        one.Put("2.md", "问着的时候又改了一篇\n");
        here["2.md"] = "问着的时候又改了一篇\n";
        for (var turn = 0; turn < 2; turn++)
        {
            var held = (await Asked(one, here)).Held;
            Assert.Equal(how == "补回一篇" ? ["0.md", "2.md", "3.md", "4.md"] : ["0.md", "1.md", "2.md", "3.md", "4.md"], held);
        }
        using (var ledger = one.Ledger()) new Engine(one.Folder, server.Over(server), ledger, "书房").PutBack(one.Disk.All().Keys);
        await Fine(one);
        Handy.Same(here, server.All);
        Same(server, one);
    }

    /// <summary>答了是真删的：没改过的进回收站，改过的留下来推上去。</summary>
    [GitFact]
    public async Task 答了是真删的改过的那篇还在()
    {
        var (server, one, _) = await Five();
        server.Commit([.. server.All.Keys.Select(path => (path, (string?)null, ""))]);
        one.Put("0.md", "改过了");
        await one.Sync();
        await one.Sync(isApproving: true);
        await Fine(one);
        Handy.Same(new Dictionary<string, string> { ["0.md"] = "改过了" }, server.All);
        Same(server, one);
        Assert.Equal(4, one.Folder.Trashed().Count);
    }

    // 说好的那一版

    private static string Edited(string text) => text.Replace("第〔3〕段", "第〔3〕段，书房改过");

    /// <summary>对面删了、我改过，要重新传上去；还没传成，对面又放回来了：照原来说好的合，不能一句写两遍。</summary>
    [GitTheory, InlineData(true), InlineData(false)]
    public async Task 对面删了我改过推的时候又放回来了(bool isCutOff)
    {
        var (server, one, _) = await Five();
        var text = Handy.Lines(0, 6);
        server.Commit(("0.md", null, ""));
        one.Put("0.md", Edited(text));
        var first = Once();
        server.Plan = ask =>
        {
            if (!IsGreeting(ask) || !first()) return null;
            // 推之前打招呼的那一下断了，或者正好在这一下之前放回来。
            if (isCutOff) return new Fault.Lost();
            server.Commit(("0.md", text, GitEntry.Plain));
            return null;
        };
        if (isCutOff)
        {
            Assert.Equal(TroubleCode.Offline, (await one.Sync()).Stopped?.Code);
            server.Commit(("0.md", text, GitEntry.Plain));
        }
        await Fine(one);
        Assert.Equal(Edited(text), server.All["0.md"]);
        Assert.Equal(5, server.All.Count);
        Same(server, one);
    }

    /// <summary>头一次推没有回音，其实晚了一会儿才到，把第二次挤掉了。第一次写过什么不能跟着忘掉。</summary>
    [GitFact]
    public async Task 头一次推晚到了第二次被退回()
    {
        var (server, one, two) = await Five();
        var text = Handy.Lines(0, 6);
        Late(server, "0.md", text + "\n今天喝了茶\n", null, () => one.Put("0.md", text + "\n今天喝了茶，又喝了酒\n"));
        one.Put("0.md", text + "\n今天喝了茶\n");
        await Fine(one);
        Assert.Equal(text + "\n今天喝了茶，又喝了酒\n", server.All["0.md"]);
        await Fine(two);
        Same(server, one, two);
    }

    [GitFact]
    public async Task 头一次改名晚到了第二次被退回()
    {
        var (server, one, two) = await Five();
        var text = Handy.Lines(20, 26);
        Late(server, "二.md", text, "2.md", () => one.Put("二.md", Edited(text.Replace("〔23〕", "〔3〕"))));
        File.Move(one.Disk.File("2.md"), one.Disk.File("二.md"));
        await Fine(one);
        Assert.Equal(Edited(text.Replace("〔23〕", "〔3〕")), server.All["二.md"]);
        await Fine(two);
        Assert.Equal(5, server.All.Count);
        Same(server, one, two);
    }

    /// <summary>删的那一次晚到，人这时候又把它原样放了回来：是新放的，不能再跟着删一遍。</summary>
    [GitFact]
    public async Task 头一次删晚到了人又放回来()
    {
        var (server, one, two) = await Five();
        Late(server, "1.md", null, null, () => one.Put("1.md", Handy.Lines(10, 16)));
        File.Delete(one.Disk.File("1.md"));
        await Fine(one);
        Assert.Equal(Handy.Lines(10, 16), one.Disk.Text("1.md"));
        await Fine(two);
        Assert.Equal(Handy.Lines(10, 16), server.All.GetValueOrDefault("1.md"));
        Same(server, one, two);
    }

    /// <summary>头一次推没有回音；第二次打招呼的时候它才到，<paramref name="then"/> 是人这时候又做的。</summary>
    private static void Late(FakeGit server, string path, string? text, string? gone, Action then)
    {
        var (isFirst, greetings) = (Once(), 0);
        server.Plan = ask =>
        {
            if (FakeGit.IsPush(ask) && isFirst()) return new Fault.Lost();
            if (!IsGreeting(ask) || ++greetings != 2) return null;
            List<(string, string?, string)> all = [(path, text, GitEntry.Plain)];
            if (gone is not null) all.Add((gone, null, ""));
            server.Commit([.. all]);
            then();
            return null;
        };
    }

    /// <summary>推没推成说不清，别处接着删了末尾：Git 不会只收一半，短了就是真的删了，不能又添回来。</summary>
    [GitTheory, InlineData("头\n", "头\n\n书房加的\n"), InlineData("", "\n书房加的\n")]
    public async Task 没推成的时候别处删了末尾不能又回来(string cut, string both)
    {
        var (server, one, two) = await Five();
        one.Put("茶.md", "头\n\n尾\n");
        await Fine(one);
        await Fine(two);
        one.Put("茶.md", "头\n\n尾\n\n书房加的\n");
        var isOut = false;
        server.Plan = ask => isOut || (isOut = FakeGit.IsPush(ask)) ? new Fault.Lost() : null;
        Assert.Equal(TroubleCode.Offline, (await one.Sync()).Stopped?.Code);
        server.Plan = null;
        two.Put("茶.md", cut);
        await Fine(two);
        await Fine(one);
        await Fine(two);
        Same(server, one, two);
        Assert.Equal(both, server.All["茶.md"]);
        Assert.Equal(6, server.All.Count);
    }

    // 服务器出岔子

    /// <summary>服务器自己一时写不进去（盘满了、内部出错），不是不让写：这一趟算没推成，好了自己接着推，不用人来点。</summary>
    [GitFact]
    public async Task 服务器自己出岔子不能改成只收()
    {
        var (server, one, two) = await Five();
        one.Put("0.md", "改过了");
        var objects = Path.Combine(server.Repo, "objects");
        if (OperatingSystem.IsWindows()) return;
        var mode = File.GetUnixFileMode(objects);
        File.SetUnixFileMode(objects, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var report = await one.Sync();
            Assert.Null(report.Refused);
            Assert.Equal(TroubleCode.BadServer, report.Stopped?.Code);
            Assert.Contains("unpacker error", report.Stopped!.Message);
            Assert.Equal((2, "改过了"), (Pushes(server), one.Disk.Text("0.md")));
            using var ledger = one.Ledger();
            Assert.Null(ledger.Fact("refused"));
        }
        finally
        {
            File.SetUnixFileMode(objects, mode);
        }
        await Fine(one);
        await Fine(two);
        Same(server, one, two);
        Assert.Equal("改过了", server.All["0.md"]);
    }

    /// <summary>服务器让歇一会儿、不许写：整个请求都没收，后面的不再传，说得出原因，也等久一点再来。</summary>
    [GitTheory, InlineData(429, TroubleCode.Offline), InlineData(403, TroubleCode.NoPermission)]
    public async Task 整个不收的后面的先不传(int status, TroubleCode code)
    {
        var (server, one, _) = await Five();
        for (var at = 0; at < 5; at++) one.Disk.Put(Noise(9 << 20, at), $"图/{at}.png");
        server.Plan = ask => FakeGit.IsPush(ask) ? new Fault.Status(status) : null;
        var report = await one.Sync();
        Assert.Equal((code, 1), (report.Stopped?.Code, Pushes(server)));
        Assert.Null(report.Refused);
    }
}
