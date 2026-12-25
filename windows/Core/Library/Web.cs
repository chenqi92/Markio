using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;

namespace Markio;

/// <summary>真的走网络。每处来源一个，认过的证书不串到别处去。</summary>
internal sealed class Web : ITransport, IStreams, IDisposable
{
    /// <summary>连到一台主机一个端口的，和最近一次不放行的证书。</summary>
    private sealed class Line : IDisposable
    {
        public required HttpClient Client { get; init; }
        public CertificateQuestion? Doubt { get; set; }

        public void Dispose() => Client.Dispose();
    }

    private readonly Lock gate = new();
    private readonly Dictionary<string, Line> lines = new(StringComparer.OrdinalIgnoreCase);
    private readonly Vouched? vouched;
    private readonly DeviceIdentity? peerClient;
    private readonly string? pinnedServerSpki;
    private readonly Action<byte[]>? serverSpkiRecorder;

    /// <summary>这么久没有动静就算断了。整个要多久不限，大文件慢慢来。</summary>
    private readonly TimeSpan patience;

    /// <summary>再大的不收，免得把内存撑满。</summary>
    private readonly long most;
    private bool isShut;

    /// <param name="vouched">系统不信的证书可以问人的，问过记在这里。不给就是一概不认。</param>
    public Web(
        TimeSpan? patience = null,
        long most = 512 << 20,
        Vouched? vouched = null,
        DeviceIdentity? peerClient = null,
        string? pinnedServerSpki = null,
        Action<byte[]>? serverSpkiRecorder = null)
    {
        this.most = most;
        this.patience = patience ?? TimeSpan.FromSeconds(30);
        this.vouched = vouched;
        this.peerClient = peerClient;
        this.pinnedServerSpki = pinnedServerSpki?.ToLowerInvariant();
        this.serverSpkiRecorder = serverSpkiRecorder;
    }

    /// <summary>系统信哪些根证书。只有测试才换。</summary>
    public System.Security.Cryptography.X509Certificates.X509ChainPolicy? Chain { get; init; }

    /// <summary>
    /// 核对证书的那一步只知道主机名，不知道端口，所以要问人的一个端口一条线。别的共用一条。
    /// </summary>
    private Line LineTo(Uri url)
    {
        var at = peerClient is not null && url.Scheme == "https"
            ? $"peer:{pinnedServerSpki ?? "probe"}:{url.Authority}"
            : vouched is not null && url.Scheme == "https" ? url.Authority : "";
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(isShut, this);
            if (lines.TryGetValue(at, out var ready)) return ready;
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                AutomaticDecompression = DecompressionMethods.None,
                // 比等回应的短一点，好分清是敲不开门，还是进了门等不到回应。
                ConnectTimeout = patience * 2 / 3,
                // 换了网络、换了地址，老连接别一直用下去。
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                // 摘要认证要把账号和对面报的名字原样写在头里，不说清楚的话中文发不出去、读进来是乱码。
                RequestHeaderEncodingSelector = (_, _) => Encoding.UTF8,
                ResponseHeaderEncodingSelector = (_, _) => Encoding.UTF8,
            };
            if (Chain is not null) handler.SslOptions.CertificateChainPolicy = Chain;
            var line = new Line { Client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan } };
            if (peerClient is not null && url.Scheme == "https")
            {
                handler.SslOptions.ClientCertificates = [peerClient.Certificate];
                handler.SslOptions.LocalCertificateSelectionCallback = (_, _, _, _, _) => peerClient.Certificate;
                handler.SslOptions.CertificateRevocationCheckMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck;
                handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                {
                    if (certificate is null) return false;
                    using var copy = new System.Security.Cryptography.X509Certificates.X509Certificate2(certificate);
                    var spkiDer = copy.PublicKey.ExportSubjectPublicKeyInfo();
                    if (spkiDer.Length == 0) return false;
                    serverSpkiRecorder?.Invoke(spkiDer);
                    if (!string.IsNullOrEmpty(pinnedServerSpki))
                    {
                        var actualHex = PeerSAS.SpkiFingerprint(spkiDer);
                        return PeerSAS.ConstantTimeEquals(actualHex, pinnedServerSpki);
                    }
                    return true;
                };
            }
            else if (at.Length > 0)
            {
                handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, chain, errors) =>
                {
                    if (certificate is null) return false;
                    using var copy = new System.Security.Cryptography.X509Certificates.X509Certificate2(certificate);
                    // 握手就停在这里，请求一个字节都还没发。
                    line.Doubt = vouched!.Judge(url.IdnHost, url.Port, copy, errors, chain);
                    return line.Doubt is null;
                };
            }
            return lines[at] = line;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            isShut = true;
            foreach (var line in lines.Values) line.Dispose();
            lines.Clear();
        }
    }

    public async Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel)
    {
        var patience = ask.Patience ?? this.patience;
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        idle.CancelAfter(patience);
        var line = LineTo(ask.Url);
        try
        {
            using var request = Request(ask, () => idle.CancelAfter(patience));
            using var reply = await line.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, idle.Token);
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
            throw idle.IsCancellationRequested ? new Trouble(TroubleCode.Slow, "等了很久，服务器没有回应", error) : new Trouble(TroubleCode.Offline, "连不上这台服务器", error);
        }
        catch (HttpRequestException error)
        {
            throw Explain(error, line.Doubt);
        }
        // 刚接通对面就挂断的，系统有时不包一层，直接扔出来。
        catch (Exception error) when (error is IOException or SocketException)
        {
            throw new Trouble(TroubleCode.Offline, "网络断了", error);
        }
    }

    public async Task<HttpFlow> Open(HttpAsk ask, TimeSpan patience, CancellationToken cancel)
    {
        var client = LineTo(ask.Url).Client;
        var idle = new CancellationTokenSource();
        HttpResponseMessage? reply = null;
        try
        {
            using var request = Request(ask, () => idle.CancelAfter(patience));
            // 头发出去就等着，等的时候人也能停。
            reply = await Guarded(token => client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token), idle, patience, cancel).ConfigureAwait(false);
            var headers = HttpAsk.Table();
            foreach (var (name, values) in reply.Headers.NonValidated) headers[name] = values.ToString();
            var body = await reply.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
            var own = reply;
            return new HttpFlow((int)reply.StatusCode, headers,
                (into, stop) => new ValueTask<int>(Guarded(token => body.ReadAsync(into, token).AsTask(), idle, patience, stop)), () =>
                {
                    own.Dispose();
                    idle.Dispose();
                });
        }
        catch
        {
            reply?.Dispose();
            idle.Dispose();
            throw;
        }
    }

    /// <summary>做一步，太久没动静、断了都换成 <see cref="Trouble"/>。</summary>
    private static async Task<T> Guarded<T>(Func<CancellationToken, Task<T>> step, CancellationTokenSource idle, TimeSpan patience, CancellationToken cancel)
    {
        idle.CancelAfter(patience);
        using var both = CancellationTokenSource.CreateLinkedTokenSource(idle.Token, cancel);
        try
        {
            return await step(both.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancel);
        }
        catch (OperationCanceledException error)
        {
            throw idle.IsCancellationRequested ? new Trouble(TroubleCode.Slow, "等了很久，服务器没有回应", error) : new Trouble(TroubleCode.Offline, "连不上这台服务器", error);
        }
        catch (HttpRequestException error)
        {
            throw Explain(error);
        }
        // 刚接通对面就挂断的，系统有时不包一层，直接扔出来。
        catch (Exception error) when (error is IOException or SocketException)
        {
            throw new Trouble(TroubleCode.Offline, "网络断了", error);
        }
        finally
        {
            if (!idle.IsCancellationRequested) idle.CancelAfter(Timeout.InfiniteTimeSpan);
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
            Arriving.Tell(body.Length, reply.Content.Headers.ContentLength);
            if (body.Length > most) throw TooLarge();
        }
        return body.ToArray();
    }

    private static Trouble TooLarge() => new(TroubleCode.TooLarge, "对面的文件太大，这台电脑放不下");

    /// <param name="doubt">系统不信、正等着人认的那一张。</param>
    private static Trouble Explain(HttpRequestException error, CertificateQuestion? doubt = null)
    {
        if (error.HttpRequestError == HttpRequestError.SecureConnectionError && doubt is not null)
        {
            return new Trouble(TroubleCode.Untrusted, doubt.IsChanged ? $"{doubt.Address} 换了证书，先停下来了" : $"系统不信 {doubt.Address} 的证书", error) { Certificate = doubt };
        }
        var socket = (error.InnerException as SocketException)?.SocketErrorCode;
        var (code, why) = error.HttpRequestError switch
        {
            HttpRequestError.NameResolutionError => (TroubleCode.Offline, "找不到这台服务器，看看地址对不对"),
            HttpRequestError.SecureConnectionError => (TroubleCode.BadServer, "服务器的证书有问题，不敢连"),
            HttpRequestError.InvalidResponse or HttpRequestError.VersionNegotiationError => (TroubleCode.BadServer, "对面回的不是网页协议"),
            HttpRequestError.ProxyTunnelError => (TroubleCode.Offline, "系统设置的代理连不过去"),
            HttpRequestError.ConnectionError when socket is SocketError.NetworkUnreachable or SocketError.NetworkDown => (TroubleCode.Offline, "没有连上网络"),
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

/// <summary>单独取一个大文件时，来了多少说一声。跟着这一次取的走，中间隔着几层都听得见。</summary>
internal static class Arriving
{
    private static readonly AsyncLocal<Action<long, long?>?> ear = new();

    public static void Tell(long done, long? all) => ear.Value?.Invoke(done, all);

    /// <summary>做 <paramref name="work"/> 的时候，来了多少都告诉 <paramref name="hear"/>。</summary>
    public static async Task Heard(Action<long, long?> hear, Func<Task> work)
    {
        ear.Value = hear;
        await work();
    }
}
