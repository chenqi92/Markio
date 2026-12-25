using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>测试里现造的证书。</summary>
internal static class Papers
{
    public static ECDsa Key() => ECDsa.Create(ECCurve.NamedCurves.nistP256);

    /// <summary>自己签的一张。</summary>
    /// <param name="name">写给谁的，IP 也行。</param>
    /// <param name="from">从现在起几天以后开始用，负的是以前。</param>
    public static X509Certificate2 Own(ECDsa key, string name = "127.0.0.1", int from = -10, int until = 300) =>
        Ready(Request(key, name).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(from), DateTimeOffset.UtcNow.AddDays(until)));

    private static CertificateRequest Request(ECDsa key, string name)
    {
        var ask = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        if (IPAddress.TryParse(name, out var address)) names.AddIpAddress(address);
        else names.AddDnsName(name);
        ask.CertificateExtensions.Add(names.Build());
        return ask;
    }

    /// <summary>一家签发的，和它签给 <paramref name="name"/> 的一张。</summary>
    public static (X509Certificate2 Root, X509Certificate2 Leaf) Signed(string name = "127.0.0.1")
    {
        var (own, key) = (Key(), Key());
        var ask = new CertificateRequest("CN=测试用的一家", own, HashAlgorithmName.SHA256);
        ask.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        var root = ask.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-10), DateTimeOffset.UtcNow.AddDays(300));
        using var leaf = Request(key, name).Create(root, DateTimeOffset.UtcNow.AddDays(-5), DateTimeOffset.UtcNow.AddDays(200), RandomNumberGenerator.GetBytes(8));
        return (root, Ready(leaf.CopyWithPrivateKey(key)));
    }

    /// <summary>Windows 上刚造好的不能直接当服务端的，存一遍再读回来。</summary>
    private static X509Certificate2 Ready(X509Certificate2 fresh)
    {
        using (fresh) return X509CertificateLoader.LoadPkcs12(fresh.Export(X509ContentType.Pkcs12), null);
    }
}

/// <summary>本机端口上一个真的 HTTPS 服务器，证书随时能换。握完手才收得到的字节都记下来。</summary>
internal sealed class Cliff : IDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly ITransport server;
    private readonly List<string> heard = [];
    private int knocks;

    public X509Certificate2 Paper { get; set; }
    public int Port { get; }

    /// <summary>有几次来连。握手没握成的也算。</summary>
    public int Knocks => Volatile.Read(ref knocks);

    /// <summary>每个请求从头到尾的原样。</summary>
    public List<string> Heard
    {
        get
        {
            lock (heard) return [.. heard];
        }
    }

    /// <summary>不给假服务器答，自己回一个。</summary>
    public Func<HttpAsk, HttpReply?> Trick { get; set; } = _ => null;

    public Cliff(X509Certificate2 paper, ITransport server)
    {
        (Paper, this.server) = (paper, server);
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = Task.Run(Listen);
    }

    public void Dispose()
    {
        stop.Cancel();
        listener.Dispose();
    }

    private async Task Listen()
    {
        try
        {
            while (true)
            {
                var client = await listener.AcceptTcpClientAsync(stop.Token);
                Interlocked.Increment(ref knocks);
                _ = Task.Run(() => Serve(client));
            }
        }
        catch (Exception error) when (error is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }
    }

    private async Task Serve(TcpClient client)
    {
        using var _ = client;
        try
        {
            await using var stream = new SslStream(client.GetStream());
            await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = Paper }, stop.Token);
            var (all, chunk) = (new MemoryStream(), new byte[65_536]);
            int end;
            while ((end = all.GetBuffer().AsSpan(0, (int)all.Length).IndexOf("\r\n\r\n"u8)) < 0)
            {
                var got = await stream.ReadAsync(chunk, stop.Token);
                if (got == 0) return;
                all.Write(chunk, 0, got);
            }
            var head = all.ToArray()[..end].Text();
            var size = head.Split("\r\n").FirstOrDefault(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) is { } line ? int.Parse(line[15..]) : 0;
            while (all.Length < end + 4 + size)
            {
                var got = await stream.ReadAsync(chunk, stop.Token);
                if (got == 0) return;
                all.Write(chunk, 0, got);
            }
            lock (heard) heard.Add(all.ToArray().Text());
            var headers = HttpAsk.Table();
            foreach (var one in head.Split("\r\n").Skip(1)) headers[one[..one.IndexOf(':')]] = one[(one.IndexOf(':') + 1)..].Trim();
            var ask = new HttpAsk(head.Split(' ')[0], Percent.Exact($"https://127.0.0.1:{Port}{head.Split(' ')[1]}")!, headers, size > 0 ? all.ToArray()[(end + 4)..] : null);
            var reply = Trick(ask) ?? await server.Send(ask, stop.Token);
            var about = new Dictionary<string, string>(reply.Headers, StringComparer.OrdinalIgnoreCase) { ["content-length"] = reply.Header("content-length") ?? $"{reply.Body.Length}" };
            if (reply.Status == 204) about.Remove("content-length");
            await stream.WriteAsync($"HTTP/1.1 {reply.Status} X\r\n{string.Concat(about.Select(one => $"{one.Key}: {one.Value}\r\n"))}connection: close\r\n\r\n".Bytes());
            await stream.WriteAsync(head.StartsWith("HEAD", StringComparison.Ordinal) ? [] : reply.Body);
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or SocketException or System.Security.Authentication.AuthenticationException or ObjectDisposedException)
        {
        }
    }
}
