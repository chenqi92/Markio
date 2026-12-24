namespace Markio.Tests.Library;

/// <summary>一次请求要出什么岔子。</summary>
internal abstract record Fault
{
    /// <summary>没到对面。</summary>
    public sealed record Lost : Fault;

    /// <summary>连上了，等很久也没有回应。</summary>
    public sealed record Silent : Fault;

    /// <summary>对面做完了，回应丢了。</summary>
    public sealed record ReplyLost : Fault;

    /// <summary>只收到前半截就断了。</summary>
    public sealed record Cut : Fault;

    /// <summary>给一份登录页，状态还是 200。</summary>
    public sealed record Login : Fault;

    /// <summary>列目录列到一半断了，可是样子像完整的回应。</summary>
    public sealed record HalfList : Fault;

    /// <summary>声称一切正常，却说里面什么都没有。</summary>
    public sealed record EmptyList : Fault;

    public sealed record Status(int Code) : Fault;

    /// <summary>太快了，让歇几秒。</summary>
    public sealed record Slow(int Seconds, int Code = 429) : Fault;

    public static Trouble Broken() => new(TroubleCode.Offline, "断了");

    public static Trouble Late() => new(TroubleCode.Slow, "等了很久，服务器没有回应");

    public static HttpReply Page() => new(200, HttpAsk.Table(("content-type", "text/html")), "<html><body>请登录</body></html>".Bytes());
}

/// <summary>对面的服务器，模拟只需要知道这些。</summary>
internal interface IFakeServer : ITransport
{
    /// <summary>看得见的文件。</summary>
    IReadOnlyDictionary<string, string> All { get; }

    IReadOnlyList<HttpAsk> Requests { get; }

    /// <summary>接下来的请求照这个出岔子。</summary>
    Func<HttpAsk, Fault?>? Plan { set; }

    /// <summary>一次只发一个请求的那种。</summary>
    IRemote Over(ITransport transport);

    /// <summary>这一个是不是在列目录。</summary>
    bool IsList(HttpAsk ask);

    /// <summary>算哪一种请求：列目录的是 LIST，取的是 GET，写的是 PUT。</summary>
    string Verb(HttpAsk ask) => IsList(ask) ? "LIST" : ask.Method;
}

/// <summary>进程里的，能绕过请求直接动里面的东西。</summary>
internal interface ILooseServer : IFakeServer
{
    /// <summary>别的程序直接在服务器上改。</summary>
    void Put(string text, string path);

    void Delete(string path);

    void ForgetRequests();
}
