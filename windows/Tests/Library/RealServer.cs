using System.Text;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>给了地址才跑。</summary>
internal sealed class RealFactAttribute : FactAttribute
{
    public RealFactAttribute()
    {
        if (RealServer.Address is null || RealServer.Served is null) Skip = "没有给 MARKIO_SERVER 和 MARKIO_SERVED";
    }
}

/// <summary>一个真的服务器上单独的一处地方。对面有什么，直接去它的文件夹里看。</summary>
internal sealed class RealServer : IFakeServer, IDisposable
{
    public static string? Address { get; } = Environment.GetEnvironmentVariable("MARKIO_SERVER");
    public static string? Served { get; } = Environment.GetEnvironmentVariable("MARKIO_SERVED");

    private readonly string folder;
    private readonly Web web = new(TimeSpan.FromSeconds(10));
    private readonly List<HttpAsk> seen = [];

    public Origin Origin { get; }
    public string Secret { get; }
    public Func<HttpAsk, Fault?>? Plan { private get; set; }

    private RealServer(string address, string served, string name)
    {
        var isS3 = address.StartsWith("s3+");
        var url = new UriBuilder(isS3 ? address[3..] : address);
        var user = Uri.UnescapeDataString(url.UserName);
        Secret = Uri.UnescapeDataString(url.Password);
        (url.UserName, url.Password) = ("", "");
        if (isS3)
        {
            var bucket = url.Path.Trim('/');
            url.Path = "";
            Origin = new Origin.S3(url.Uri.AbsoluteUri, "us-east-1", bucket, name, user);
            folder = Path.Combine(served, bucket, name);
        }
        else
        {
            Origin = new Origin.WebDav($"{url.Uri.AbsoluteUri.TrimEnd('/')}/{name}", user);
            folder = Path.Combine(served, name);
        }
    }

    public static async Task<RealServer> Open()
    {
        var server = new RealServer(Address!, Served!, $"试 {Guid.NewGuid()}");
        if (server.Origin is not Origin.WebDav dav) return server;
        // 地址指着的文件夹，用的人应该早就建好了。
        var login = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{dav.User}:{server.Secret}"));
        var made = await server.web.Send(new HttpAsk("MKCOL", new Uri(dav.Address), HttpAsk.Table(("Authorization", login)), null), CancellationToken.None);
        Assert.True(made.IsDone, $"建不了试用的文件夹：{made.Status}");
        return server;
    }

    public void Dispose() => web.Dispose();

    /// <summary>写完要隔多久才算核实过。写和删都认版本的不用等。</summary>
    public async Task<TimeSpan> Crossing() => await Over(this).Probe(true, CancellationToken.None) is { GuardsWrites: true, GuardsRemoval: true } ? TimeSpan.Zero : Engine.Crossing;

    public IReadOnlyDictionary<string, string> All => Scratch.All(folder);

    public IReadOnlyList<HttpAsk> Requests
    {
        get
        {
            lock (seen) return [.. seen];
        }
    }

    /// <summary>模拟里几台设备轮着走，每台一次只能有一个请求。</summary>
    public IRemote Over(ITransport transport) => Origin is Origin.WebDav dav
        ? new WebDav(new Uri(dav.Address), dav.User, Secret, transport, width: 1)
        : Origin.Remote(Secret, transport)!;

    public bool IsList(HttpAsk ask) => ask.Method == "PROPFIND" || ask.Url.Query.Contains("list-type");

    public async Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel)
    {
        lock (seen) seen.Add(ask);
        switch (Plan?.Invoke(ask))
        {
            case null: return await web.Send(ask, cancel);
            case Fault.Status(var code): return new HttpReply(code);
            case Fault.Login: return Fault.Page();
            case Fault.ReplyLost:
                await web.Send(ask, cancel);
                throw Fault.Broken();
            default: throw Fault.Broken();
        }
    }
}
