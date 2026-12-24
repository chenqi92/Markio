using Xunit;

namespace Markio.Tests.Library;

/// <summary>对着真的 git 的几组测试都要用的。</summary>
public abstract class GitBench : Bench
{
    private protected FakeGit Git(string format = "sha1") => Own(new FakeGit(format));

    private protected Rig Device(FakeGit server, string name = "书房", bool isBlind = false) => Own(new Rig(server) { Name = name, IsBlind = isBlind });

    private static bool IsFetch(HttpAsk ask) => ask.Body is { } body && !FakeGit.IsPush(ask) && body.Text().Contains("command=fetch");

    /// <summary>单独去要文件内容的有几次。</summary>
    private protected static int Blobs(FakeGit server) => server.Requests.Count(ask => IsFetch(ask) && !server.IsList(ask));

    private protected static int Pushes(FakeGit server) => server.Requests.Count(FakeGit.IsPush);

    private protected static bool IsRefs(HttpAsk ask) => ask.Body is { } body && !FakeGit.IsPush(ask) && body.Text().Contains("ls-refs");

    /// <summary>推之前打的那一次招呼。</summary>
    private protected static bool IsGreeting(HttpAsk ask) => ask.Method == "GET" && ask.Url.Query.Contains("git-receive-pack");

    private protected static void Fine(Engine.Report report) =>
        Assert.True(report is { Stopped: null, Refused: null } && report.Troubles.Count == 0 && report.Held.Count == 0,
            $"{report.Stopped?.Message}{report.Refused}{string.Join('\n', report.Troubles)}{string.Join('、', report.Held)}");

    private protected static async Task<Engine.Report> Fine(Rig device)
    {
        var report = await device.Sync();
        Fine(report);
        return report;
    }

    /// <summary>两台都有同样的五篇，对面也是。</summary>
    private protected async Task<(FakeGit Server, Rig One, Rig Two)> Five(string format = "sha1")
    {
        var server = Git(format);
        var (one, two) = (Device(server), Device(server, "手机"));
        for (var at = 0; at < 5; at++) one.Put($"{at}.md", Handy.Lines(at * 10, at * 10 + 6));
        await Fine(one);
        await Fine(two);
        server.ForgetRequests();
        return (server, one, two);
    }

    private protected static void Same(FakeGit server, params Rig[] devices)
    {
        foreach (var device in devices) Handy.Same(server.All, device.Disk.All());
        server.Check();
    }

    private protected static byte[] Noise(int size, int seed = 1)
    {
        var data = new byte[size];
        new Random(seed).NextBytes(data);
        return data;
    }
}
