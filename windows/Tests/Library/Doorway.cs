using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Markio.Tests.Library;

/// <summary>回应送出去之前动点手脚。</summary>
internal abstract record Trick
{
    /// <summary>说好这么长，只给前一半就挂断。</summary>
    public sealed record HangUp : Trick;

    /// <summary>收了请求，不回话。</summary>
    public sealed record Silent : Trick;

    public sealed record Redirect(string Goal) : Trick;
}

/// <summary>本机端口上一个真的 HTTP 服务器，收到的请求交给假服务器去答。用它来试真的走网络的那一段。</summary>
internal sealed class Doorway : IDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly ITransport server;
    private readonly List<HttpAsk> seen = [];

    public int Port { get; }
    public Func<HttpAsk, Trick?> Trick { get; set; } = _ => null;

    public Doorway(ITransport server)
    {
        this.server = server;
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = Task.Run(Listen);
    }

    public List<HttpAsk> Seen
    {
        get
        {
            lock (seen) return [.. seen];
        }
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
            await using var stream = client.GetStream();
            if (await Read(stream) is not { } ask) return;
            lock (seen) seen.Add(ask);
            var trick = Trick(ask);
            HttpReply reply;
            try
            {
                reply = trick is Trick.Redirect(var goal) ? new HttpReply(302, HttpAsk.Table(("location", goal)), []) : await server.Send(ask, stop.Token);
            }
            catch (Trouble)
            {
                reply = new HttpReply(500);
            }
            if (trick is Trick.Silent) await Task.Delay(Timeout.Infinite, stop.Token);
            var headers = new Dictionary<string, string>(reply.Headers, StringComparer.OrdinalIgnoreCase);
            headers.TryAdd("content-length", $"{reply.Body.Length}");
            // 204 不该有长度，有的系统见了会等下去。
            if (reply.Status == 204) headers.Remove("content-length");
            var head = $"HTTP/1.1 {reply.Status} X\r\n{string.Concat(headers.Select(one => $"{one.Key}: {one.Value}\r\n"))}connection: close\r\n\r\n";
            await stream.WriteAsync(head.Bytes());
            var body = ask.Method == "HEAD" ? [] : reply.Body;
            await stream.WriteAsync(trick is Trick.HangUp ? body.AsMemory(0, body.Length / 2) : body);
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or SocketException)
        {
        }
    }

    private async Task<HttpAsk?> Read(NetworkStream stream)
    {
        var (all, chunk) = (new MemoryStream(), new byte[65_536]);
        int end;
        while ((end = all.GetBuffer().AsSpan(0, (int)all.Length).IndexOf("\r\n\r\n"u8)) < 0)
        {
            if (!await More()) return null;
        }
        var lines = Encoding.UTF8.GetString(all.GetBuffer(), 0, end).Split("\r\n");
        var first = lines[0].Split(' ');
        var headers = HttpAsk.Table();
        foreach (var line in lines.Skip(1)) headers[line[..line.IndexOf(':')]] = line[(line.IndexOf(':') + 1)..].Trim();
        var size = headers.TryGetValue("Content-Length", out var length) ? int.Parse(length) : 0;
        while (all.Length < end + 4 + size)
        {
            if (!await More()) return null;
        }
        return new HttpAsk(first[0], Percent.Exact($"http://127.0.0.1:{Port}{first[1]}")!, headers, size > 0 ? all.ToArray()[(end + 4)..] : null);

        async Task<bool> More()
        {
            var got = await stream.ReadAsync(chunk, stop.Token);
            all.Write(chunk, 0, got);
            return got > 0;
        }
    }
}
