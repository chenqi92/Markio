namespace Markio.Tests.Library;

/// <summary>一台设备对着一个假服务器。</summary>
internal sealed class Rig(IFakeServer server) : IDisposable
{
    public Scratch Disk { get; } = new();
    public Scratch Books { get; } = new();
    public Clock Clock { get; } = new();

    /// <summary>换下来之前留过的底。</summary>
    public List<string> Kept { get; } = [];

    /// <summary>报过的进度：做完第几件，一共几件。</summary>
    public List<(int Done, int All)> Steps { get; } = [];

    /// <summary>歇过几次、各歇多久，不真的等。</summary>
    public List<TimeSpan> Rests { get; } = [];
    public IFakeServer Server => server;
    public Folder Folder => IsBlind ? Blind.Over(Disk.Root) : new(Disk.Root);

    /// <summary>照 Windows 的磁盘来：不分大小写，有的名字不许用。</summary>
    public bool IsBlind { get; init; }
    public int Width { get; init; } = 1;
    public TimeSpan Gap { get; init; }
    public string Name { get; init; } = "书房";

    /// <summary>这台怎么同步。勾过的文件夹改了名，它自己会跟着变。</summary>
    public Habits Habits { get; set; } = new();
    public bool IsMetered { get; set; }
    public bool IsReadOnly { get; set; }

    public void Dispose()
    {
        Disk.Dispose();
        Books.Dispose();
    }

    /// <summary>翻开同步记录看一眼，用完要关。</summary>
    public Ledger Ledger() => new(Books.File("同步.sqlite"));

    private Engine Engine(Ledger ledger, IRemote? remote, ITransport? over)
    {
        return new Engine(Folder, remote ?? server.Over(over ?? server), ledger, Name)
        {
            IsWriting = !IsReadOnly, Habits = Habits, IsMetered = () => IsMetered, Journal = new Journal(ledger, Clock.Now, () => []), Rechoose = habits =>
            {
                Habits = habits;
                return Task.CompletedTask;
            },
            Width = Width, Gap = Gap, Rest = (time, _) =>
            {
                Rests.Add(time);
                Clock.Pass(time.TotalSeconds);
                return Task.CompletedTask;
            }, Now = Clock.Now, Keep = (_, old) => Kept.Add(old.Text()), Progress = (done, all) => Steps.Add((done, all)),
        };
    }

    /// <summary>点开了才取的那一个。</summary>
    public async Task Bring(string path, ITransport? over = null, CancellationToken cancel = default)
    {
        using var ledger = Ledger();
        await Engine(ledger, null, over).Bring(path, cancel);
    }

    /// <summary>没取的有哪些。</summary>
    public List<string> Laters()
    {
        using var ledger = Ledger();
        return ledger.Laters().ConvertAll(one => one.Path);
    }

    public async Task<Engine.Report> Sync(IRemote? remote = null, ITransport? over = null, bool isApproving = false, bool isHolding = false, TimeSpan pause = default)
    {
        using var ledger = Ledger();
        var engine = Engine(ledger, remote, over);
        var report = await engine.Run(isHolding: isHolding, pause: pause);
        if (isApproving) engine.Approve(report.Held);
        return report;
    }

    /// <summary>成不成都行，断网、被关掉的都算。</summary>
    public async Task<Engine.Report?> TrySync(ITransport? over = null)
    {
        try
        {
            return await Sync(over: over);
        }
        catch (Exception error) when (error is Trouble or Refused or OperationCanceledException)
        {
            return null;
        }
    }

    public void Put(IEnumerable<KeyValuePair<string, string>> files)
    {
        foreach (var (path, text) in files) Disk.Put(text, path);
    }

    public void Put(string path, string text) => Disk.Put(text, path);
}

/// <summary>每条测试自己的一摊东西，测完一起收走。</summary>
public abstract class Bench : IDisposable
{
    private readonly Stack<IDisposable> all = [];

    private protected T Own<T>(T one) where T : IDisposable
    {
        all.Push(one);
        return one;
    }

    private protected Rig Rig(IFakeServer server) => Own(new Rig(server));

    private protected Rig Dav(FakeDav.Manner? manner = null) => Rig(new FakeDav(manner));

    private protected Scratch Scratch() => Own(new Scratch());

    /// <summary>一个文件夹里看得见的文件，和它们的内容。</summary>
    private protected static Dictionary<string, string> AllIn(string root) => Markio.Tests.Library.Scratch.All(root);

    private protected static Dictionary<string, string> Six { get; } = Enumerable.Range(0, 6).ToDictionary(at => $"{at}.md", at => $"第 {at} 篇", Paths.It);

    /// <summary>两种服务器都要试的时候用。</summary>
    private protected static ILooseServer Either(int kind) => kind == 0 ? new FakeDav() : new FakeS3();

    public void Dispose()
    {
        while (all.TryPop(out var one)) one.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>只在头一回做，之后都不做。</summary>
    private protected static Func<bool> Once()
    {
        var isDone = 0;
        return () => Interlocked.Exchange(ref isDone, 1) == 0;
    }

    /// <summary>什么都不会的服务器。</summary>
    private protected static FakeDav.Manner Careless { get; } = new() { GuardsPut = false, GuardsDelete = false, GuardsMove = false };
}

/// <summary>中间插一手的那根线。</summary>
internal sealed class Meddler(ITransport server, Func<HttpAsk, HttpReply, HttpReply>? change = null, Action<HttpAsk>? before = null) : ITransport
{
    public async Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel)
    {
        before?.Invoke(ask);
        var reply = await server.Send(ask, cancel);
        return change?.Invoke(ask, reply) ?? reply;
    }
}

/// <summary>没有网。</summary>
internal sealed class Nowhere : ITransport
{
    public Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel) => throw Fault.Broken();
}
