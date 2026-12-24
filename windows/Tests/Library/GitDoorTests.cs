using System.Collections.Concurrent;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>地址和门：换个写法还是那个仓库，令牌只从加密的门进去。</summary>
public class GitDoorTests : GitBench
{
    /// <summary>不认 <c>.git</c> 这个尾巴的服务器。</summary>
    internal sealed class Tailless(FakeGit git) : ITransport
    {
        public Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel) => ask.Url.AbsoluteUri is var url && url.Contains("/notes.git/")
            ? Task.FromResult(new HttpReply(404)) : git.Send(ask with { Url = new Uri(url.Replace("/notes/", "/notes.git/")) }, cancel);
    }

    /// <summary>真正用的地址不带尾巴，仓库还是那个仓库：记录不能因为这个一遍遍作废。</summary>
    [GitFact]
    public async Task 不认尾巴的服务器也一直是同一个仓库()
    {
        var server = Git();
        var over = new Tailless(server);
        var remote = server.Over(over);
        var before = remote.Identity;
        await remote.Probe(isWriting: true, CancellationToken.None);
        Assert.Equal(before, remote.Identity);
        Assert.Equal(before, remote.Settled!.Remote(FakeGit.Token, over)!.Identity);

        var device = Device(server);
        for (var at = 0; at < 5; at++) device.Put($"{at}.md", Handy.Lines(at * 10, at * 10 + 6));
        Fine(await device.Sync(over: over));
        for (var turn = 0; turn < 2; turn++)
        {
            // 对面加一句，这边改一句、删一篇。
            server.Commit(("0.md", $"别处加的 {turn}\n\n{server.All["0.md"]}", GitEntry.Plain));
            device.Put("0.md", device.Disk.Text("0.md") + $"\n书房加的 {turn}\n");
            File.Delete(device.Disk.File($"{turn + 1}.md"));
            Fine(await device.Sync(over: over));
            Fine(await device.Sync(over: over));
        }
        Assert.Equal(["0.md", "3.md", "4.md"], server.All.Keys.Order(StringComparer.Ordinal));
        Assert.Equal($"别处加的 1\n\n别处加的 0\n\n{Handy.Lines(0, 6)}\n书房加的 0\n\n书房加的 1\n", server.All["0.md"]);
        Same(server, device);
    }

    /// <summary>不加密的门让转到加密的，加密的那边才问密码。</summary>
    private sealed class Upgrading(FakeGit git) : ITransport
    {
        public ConcurrentQueue<(string Scheme, bool HasKey)> Seen { get; } = [];
        public Func<HttpAsk, int?> Break { get; set; } = _ => null;

        public Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel)
        {
            Assert.Equal("git.example.com", ask.Url.Host);
            Seen.Enqueue((ask.Url.Scheme, ask.Header("Authorization") is not null));
            if (ask.Url.Scheme == "http") return Reply(301, ("Location", ask.Url.AbsoluteUri.Replace("http://", "https://")));
            if (Break(ask) is { } status) return Reply(status);
            if (ask.Header("Authorization") is null) return Reply(401, ("WWW-Authenticate", "Basic realm=\"git\""));
            return git.Send(ask with { Url = new Uri(git.Address.Replace("/notes.git", "") + ask.Url.PathAndQuery) }, cancel);
        }

        private static Task<HttpReply> Reply(int status, params ReadOnlySpan<(string, string)> headers) => Task.FromResult(new HttpReply(status, HttpAsk.Table(headers), []));
    }

    /// <summary>转到加密的以后再也不退回去：令牌一次都不能明着送。</summary>
    [GitFact]
    public async Task 转到加密的以后令牌不再走不加密的()
    {
        var server = Own(new FakeGit { As = origin => origin with { Address = "http://git.example.com/notes.git" } });
        server.Commit(("一.md", "春茶", GitEntry.Plain));
        var (over, device) = (new Upgrading(server), Device(server));
        Fine(await device.Sync(over: over));
        // 再打开的时候服务器坏了一下，要重新打招呼。
        var first = Once();
        over.Break = ask => IsRefs(ask) && first() ? 502 : null;
        device.Put("二.md", "黄酒");
        Fine(await device.Sync(over: over));
        Assert.False(first());
        Assert.DoesNotContain(("http", true), over.Seen);
        Assert.Equal("黄酒", server.All["二.md"]);

        // 还没连上的，名单里直接记加密的那个地址。
        var remote = server.Over(over);
        await remote.Probe(isWriting: true, CancellationToken.None);
        Assert.Equal("https://git.example.com/notes.git", Assert.IsType<Origin.Git>(remote.Settled).Address);
    }

    /// <summary>不加密的地方要密码才给，给过了转去加密的，再回来也不给。</summary>
    [GitFact]
    public async Task 别处要密码不等于这里要()
    {
        var server = Own(new FakeGit { As = origin => origin with { Address = "http://git.example.com/notes.git" } });
        var over = new Upgrading(server);
        var remote = server.Over(over);
        await remote.Probe(isWriting: true, CancellationToken.None);
        for (var turn = 0; turn < 3; turn++) await remote.Probe(isWriting: true, CancellationToken.None);
        Assert.DoesNotContain(("http", true), over.Seen);
    }
}
