using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;

namespace Markio;

/// <summary>真的走网络。</summary>
internal sealed class Web : ITransport, IDisposable
{
    /// <summary>一趟最多这么久，再慢也不等了。</summary>
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(10);

    private readonly HttpClient client;

    /// <summary>这么久没有动静就算断了。</summary>
    private readonly TimeSpan patience;

    /// <summary>再大的不收，免得把内存撑满。</summary>
    private readonly long most;

    public Web(TimeSpan? patience = null, long most = 512 << 20)
    {
        this.most = most;
        this.patience = patience ?? TimeSpan.FromSeconds(30);
        client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = this.patience,
            // 换了网络、换了地址，老连接别一直用下去。
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            // 摘要认证要把账号和对面报的名字原样写在头里，不说清楚的话中文发不出去、读进来是乱码。
            RequestHeaderEncodingSelector = (_, _) => Encoding.UTF8,
            ResponseHeaderEncodingSelector = (_, _) => Encoding.UTF8,
        }) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public void Dispose() => client.Dispose();

    public async Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel)
    {
        using var whole = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        whole.CancelAfter(Longest);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(whole.Token);
        idle.CancelAfter(patience);
        try
        {
            using var request = Request(ask, () => idle.CancelAfter(patience));
            using var reply = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, idle.Token);
            var body = await Body(reply, () => idle.CancelAfter(patience), idle.Token);
            var headers = HttpAsk.Table();
            foreach (var (name, values) in reply.Headers.NonValidated) headers[name] = values.ToString();
            foreach (var (name, values) in reply.Content.Headers.NonValidated) headers[name] = values.ToString();
            return new HttpReply((int)reply.StatusCode, headers, body);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancel);
        }
        catch (OperationCanceledException error)
        {
            throw new Trouble(TroubleCode.Offline, "等了很久，服务器没有回应", error);
        }
        catch (HttpRequestException error)
        {
            throw Explain(error);
        }
        catch (IOException error)
        {
            throw new Trouble(TroubleCode.Offline, "网络断了", error);
        }
    }

    private static HttpRequestMessage Request(HttpAsk ask, Action tick)
    {
        var request = new HttpRequestMessage(new HttpMethod(ask.Method), ask.Url);
        if (ask.Body is not null) request.Content = new Parcel(ask.Body, tick);
        foreach (var (name, value) in ask.Headers)
        {
            // 内容的那几个头要写在内容上。
            if (!request.Headers.TryAddWithoutValidation(name, value)) request.Content?.Headers.TryAddWithoutValidation(name, value);
        }
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Markio", "1.0"));
        return request;
    }

    private async Task<byte[]> Body(HttpResponseMessage reply, Action tick, CancellationToken cancel)
    {
        // 一开头就说了太大的，一个字节都不用收。
        if (reply.Content.Headers.ContentLength > most) throw TooLarge();
        await using var stream = await reply.Content.ReadAsStreamAsync(cancel);
        using var body = new MemoryStream((int)Math.Clamp(reply.Content.Headers.ContentLength ?? 0, 0, 1 << 24));
        var chunk = new byte[65_536];
        while (await stream.ReadAsync(chunk, cancel) is > 0 and var size)
        {
            tick();
            body.Write(chunk, 0, size);
            if (body.Length > most) throw TooLarge();
        }
        return body.ToArray();
    }

    private static Trouble TooLarge() => new(TroubleCode.TooLarge, "对面的文件太大，这台电脑放不下");

    private static Trouble Explain(HttpRequestException error)
    {
        var socket = (error.InnerException as SocketException)?.SocketErrorCode;
        var (code, why) = error.HttpRequestError switch
        {
            HttpRequestError.NameResolutionError => (TroubleCode.Offline, "找不到这台服务器，看看地址对不对"),
            HttpRequestError.SecureConnectionError => (TroubleCode.BadServer, "服务器的证书有问题，不敢连"),
            HttpRequestError.InvalidResponse or HttpRequestError.VersionNegotiationError => (TroubleCode.BadServer, "对面回的不是网页协议"),
            HttpRequestError.ProxyTunnelError => (TroubleCode.Offline, "系统设置的代理连不过去"),
            HttpRequestError.ConnectionError when socket is SocketError.NetworkUnreachable or SocketError.NetworkDown => (TroubleCode.Offline, "没有连上网络"),
            HttpRequestError.ConnectionError when socket is SocketError.TimedOut => (TroubleCode.Offline, "等了很久，服务器没有回应"),
            HttpRequestError.ConnectionError => (TroubleCode.Offline, "连不上这台服务器"),
            _ => (TroubleCode.Offline, "网络断了"),
        };
        return new Trouble(code, why, error);
    }

    /// <summary>一段一段地送，送出去一段就说一声：大文件在慢网上要传很久，不能当成断了。</summary>
    private sealed class Parcel(byte[] data, Action tick) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancel)
        {
            for (var at = 0; at < data.Length; at += 65_536)
            {
                await stream.WriteAsync(data.AsMemory(at, Math.Min(65_536, data.Length - at)), cancel);
                tick();
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = data.Length;
            return true;
        }
    }
}
