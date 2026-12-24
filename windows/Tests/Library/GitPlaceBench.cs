using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Markio.Tests.Writing;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>从资料库这一层看 Git 要用的。</summary>
public abstract class GitPlaceBench : DesktopBench
{
    private protected const string Hidden = "xuqilingpaibunengloudao";

    /// <summary>假服务上的那个仓库，装成是 GitLab 上的：登录换来的令牌只给它自己家。</summary>
    private protected const string Lab = "https://gitlab.com/chen/notes.git";

    /// <summary>仓库在假服务上，换令牌的地方在测试里。别的主机一概不认，只记下有没有人把密码送过去。</summary>
    private protected sealed class Town(FakeGit git, Func<string, HttpReply>? clerk = null) : ITransport, IDisposable
    {
        private int renewed;
        private bool isShut;

        public int Renewed => renewed;

        /// <summary>换令牌之前先等这个。</summary>
        public Func<Task> Before { get; init; } = () => Task.CompletedTask;

        /// <summary>找到别处去的：去了哪里，带没带密码。</summary>
        public ConcurrentQueue<(string Url, bool HasKey)> Strays { get; } = [];

        public async Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel)
        {
            var url = ask.Url.AbsoluteUri;
            if (ask.Url.Host == "127.0.0.1") return await git.Send(ask, cancel);
            if (url.StartsWith(Lab, StringComparison.Ordinal)) return await git.Send(ask with { Url = new Uri(url.Replace(Lab, git.Address)) }, cancel);
            if (url != Services.Find("gitlab")!.Token)
            {
                Strays.Enqueue((url, ask.Header("Authorization") is not null));
                return new HttpReply(401, HttpAsk.Table(("WWW-Authenticate", "Basic realm=\"git\"")), []);
            }
            Interlocked.Increment(ref renewed);
            await Before();
            var reply = (clerk ?? throw new InvalidOperationException("没想到会来换令牌"))(ask.Body!.Text());
            // 和真的网络一样：关掉了，正在路上的就断了。
            return isShut ? throw Fault.Broken() : reply;
        }

        public void Dispose() => isShut = true;
    }

    private protected static HttpReply Token(string access, string refresh) =>
        new(200, HttpAsk.Table(), $$"""{"access_token":"{{access}}","refresh_token":"{{refresh}}","expires_in":7200}""".Bytes());

    private protected static string Grant(string access, long left = 7_200) =>
        new Grant(new Grant.Shape("gitlab", "我的", access, Hidden, DateTimeOffset.UtcNow.ToUnixTimeSeconds() + left)).Secret;

    private protected FakeGit Git(string format = "sha1") => Own(new FakeGit(format));

    private protected sealed record Kit(Desk Desk, FakeGit Server, Secrets Secrets)
    {
        public FileLibrary Library => Desk.Library;
        public PlaceId Place => Desk.Place;
        public Task Refresh() => Library.Refresh(Place);
        public Task<PlaceStatus> Status() => Library.Status(Place);
        public int Pushes => Server.Requests.Count(FakeGit.IsPush);

        /// <summary>这一处的文件夹里的一个，绕过应用直接动它的时候用。</summary>
        public async Task<string> File(string path) => Path.Combine(await Library.Location(Place), path);
    }

    private protected async Task<Kit> Connect(FakeGit server, ITransport? over = null, Pace? pace = null, string secret = FakeGit.Token, string? address = null)
    {
        var (home, secrets) = (Scratch(), new Secrets());
        var library = Library(home, secrets, over ?? server, pace);
        var place = (await library.AddRemote("笔记", new Origin.Git(address ?? server.Address), secret)).Id;
        await library.Refresh(place);
        return new Kit(new Desk(library, place, home, home), server, secrets);
    }

    private protected static void NoWhere(Scratch home)
    {
        var files = Directory.GetFiles(home.Root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 });
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var data = new MemoryStream();
            stream.CopyTo(data);
            Assert.Equal(-1, data.ToArray().AsSpan().IndexOf(Encoding.UTF8.GetBytes(Hidden)));
        }
    }

    private protected static readonly TimeSpan Ever = TimeSpan.FromHours(1);

    /// <summary>打开着的，自己会看、会推。推的时刻都记下来。</summary>
    private protected async Task<(Kit Kit, List<long> Pushed)> Awake(Pace pace, FakeGit? server = null)
    {
        server ??= Git();
        server.Commit(("一.md", "春茶", GitEntry.Plain), ("二.md", "黄酒", GitEntry.Plain));
        var kit = await Connect(server, pace: pace);
        var pushed = new List<long>();
        server.Plan = ask =>
        {
            if (FakeGit.IsPush(ask)) lock (pushed) pushed.Add(Stopwatch.GetTimestamp());
            return null;
        };
        kit.Library.Start();
        await Handy.Until(async () => await kit.Status() is { LastSynced: not null, IsSyncing: false });
        await kit.Refresh();
        server.ForgetRequests();
        return (kit, pushed);
    }
}
