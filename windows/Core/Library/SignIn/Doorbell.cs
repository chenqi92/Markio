using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Markio;

/// <summary>在本机等浏览器带着结果回来。只听 127.0.0.1，等到了就关。</summary>
internal sealed class Doorbell : IDisposable
{
    private readonly TcpListener listener;

    /// <param name="registered">登记的地址。写了端口的只能用那一个，没写的随便挑一个空着的。</param>
    public Doorbell(string registered)
    {
        var url = new Uri(registered);
        var port = url.IsDefaultPort ? 0 : url.Port;
        // 不许别的程序也听同一个端口，不然授权码可能到了它手里。
        listener = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
        try
        {
            listener.Start();
        }
        catch (SocketException error)
        {
            listener.Dispose();
            throw new Trouble(TroubleCode.Other, $"端口 {port} 正被别的程序占着，关掉它再登录", error);
        }
        Address = port > 0 ? registered : $"{registered.TrimEnd('/')}:{((IPEndPoint)listener.LocalEndpoint).Port}";
    }

    /// <summary>回来的地址，要写进登录的网页里。</summary>
    public string Address { get; }

    public void Dispose() => listener.Dispose();

    /// <summary>等到对得上记号的那一次。别人来敲门的不理。</summary>
    public async Task<string> Wait(string state, CancellationToken cancel)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var found = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var listening = Listen();
        try
        {
            // 浏览器会先开几条什么也不说的连接，一条一条等会卡在那里，所以每条各看各的。
            return await await Task.WhenAny(found.Task, listening);
        }
        finally
        {
            stop.Cancel();
            listener.Stop();
            await Crowd.Ended(listening);
        }

        async Task<string> Listen()
        {
            while (true)
            {
                TcpClient caller;
                try
                {
                    caller = await listener.AcceptTcpClientAsync(stop.Token);
                }
                catch (SocketException)
                {
                    await Task.Delay(50, stop.Token);
                    continue;
                }
                _ = Serve(caller);
            }
        }

        async Task Serve(TcpClient caller)
        {
            using (caller)
            {
                try
                {
                    using var soon = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                    soon.CancelAfter(TimeSpan.FromSeconds(10));
                    var stream = caller.GetStream();
                    if (await Asked(stream, soon.Token) is not { } path) return;
                    string? code = null;
                    Trouble? trouble = null;
                    try
                    {
                        code = Tokens.Code(new Uri(Address).GetLeftPart(UriPartial.Authority) + path, Address, state);
                    }
                    catch (Trouble error)
                    {
                        trouble = error;
                    }
                    var isOurs = code is not null || trouble is not null;
                    try
                    {
                        // 先把网页给完再收工，不然浏览器显示的是连不上。
                        await Reply(stream, isOurs, trouble is null, CancellationToken.None);
                    }
                    finally
                    {
                        // 那一页已经关掉了、写不回去的，登录还是算数。
                        if (code is not null) found.TrySetResult(code);
                        else if (trouble is not null) found.TrySetException(trouble);
                    }
                }
                catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
                {
                }
            }
        }
    }

    /// <summary>简化模式：浏览器首次回来时井号片段不会发给服务器，先回一页极简脚本把 <c>#…</c> 换成 <c>?…</c> 再交回来。</summary>
    public async Task<Grant> WaitImplicit(string state, Func<long> now, Service service, string app, CancellationToken cancel)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var found = new TaskCompletionSource<Grant>(TaskCreationOptions.RunContinuationsAsynchronously);
        var expectedPath = new Uri(Address).AbsolutePath;
        var listening = Listen();
        try
        {
            return await await Task.WhenAny(found.Task, listening);
        }
        finally
        {
            stop.Cancel();
            listener.Stop();
            await Crowd.Ended(listening);
        }

        async Task<Grant> Listen()
        {
            while (true)
            {
                TcpClient caller;
                try
                {
                    caller = await listener.AcceptTcpClientAsync(stop.Token);
                }
                catch (SocketException)
                {
                    await Task.Delay(50, stop.Token);
                    continue;
                }
                _ = Serve(caller);
            }
        }

        async Task Serve(TcpClient caller)
        {
            using (caller)
            {
                try
                {
                    using var soon = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                    soon.CancelAfter(TimeSpan.FromSeconds(10));
                    var stream = caller.GetStream();
                    if (await Asked(stream, soon.Token) is not { } path) return;
                    if (!path.Contains('?') && (path == expectedPath || (expectedPath == "/" && path.Length == 0)))
                    {
                        await ReplyHashBridge(stream, CancellationToken.None);
                        return;
                    }
                    Grant? grant = null;
                    Trouble? trouble = null;
                    try
                    {
                        grant = Tokens.Implicit(new Uri(Address).GetLeftPart(UriPartial.Authority) + path, Address, state, now(), service, app);
                    }
                    catch (Trouble error)
                    {
                        trouble = error;
                    }
                    var isOurs = grant is not null || trouble is not null;
                    try
                    {
                        await Reply(stream, isOurs, trouble is null, CancellationToken.None);
                    }
                    finally
                    {
                        if (grant is not null) found.TrySetResult(grant);
                        else if (trouble is not null) found.TrySetException(trouble);
                    }
                }
                catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
                {
                }
            }
        }
    }

    private static async Task ReplyHashBridge(NetworkStream stream, CancellationToken cancel)
    {
        const string page = """
            <!doctype html><html lang="zh"><meta charset="utf-8"><meta name="color-scheme" content="light dark"><title>Markio</title>
            <body style="font:20px system-ui;display:grid;place-content:center;height:90vh">正在完成登录…<script>
            if(location.hash.length>1)location.replace(location.pathname+"?"+location.hash.slice(1));
            else document.body.textContent="没有收到登录结果，可以关掉这一页";
            </script>
            """;
        var body = Encoding.UTF8.GetBytes(page);
        var head = $"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync((byte[])[.. Encoding.ASCII.GetBytes(head), .. body], cancel);
        await stream.FlushAsync(cancel);
    }

    /// <summary>要的是哪个地址。只认 GET，头太长的不看。</summary>
    private static async Task<string?> Asked(NetworkStream stream, CancellationToken cancel)
    {
        var (head, size) = (new byte[32_768], 0);
        while (size < head.Length && head.AsSpan(0, size).IndexOf("\r\n\r\n"u8) < 0)
        {
            var more = await stream.ReadAsync(head.AsMemory(size), cancel);
            if (more == 0) return null;
            size += more;
        }
        var parts = Encoding.ASCII.GetString(head, 0, size).Split('\r')[0].Split(' ');
        return parts is ["GET", ['/', ..] path, ..] ? path : null;
    }

    private static async Task Reply(NetworkStream stream, bool isOurs, bool isDone, CancellationToken cancel)
    {
        // 地址栏里有授权码，页面一开就擦掉。
        var page = !isOurs ? "" : $"""
            <!doctype html><html lang="zh"><meta charset="utf-8"><meta name="color-scheme" content="light dark"><title>Markio</title>
            <body style="font:20px system-ui;display:grid;place-content:center;height:90vh">{(isDone ? "登录好了，可以关掉这一页" : "没有登录，可以关掉这一页")}<script>history.replaceState(null,"","/")</script>
            """;
        var body = Encoding.UTF8.GetBytes(page);
        var head = $"HTTP/1.1 {(isOurs ? "200 OK" : "404 Not Found")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync((byte[])[.. Encoding.ASCII.GetBytes(head), .. body], cancel);
        await stream.FlushAsync(cancel);
    }
}
