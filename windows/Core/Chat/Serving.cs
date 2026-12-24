using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Markio.Chat;

/// <summary>
/// 给别的软件开的那个小窗口：只在这台机器上听，要带对令牌，只能读。平时关着。
/// 设置在 <see cref="Talking.Serves"/>，令牌和密钥放在一处。
/// </summary>
public sealed class Serving
{
    private const string Path = "/mcp", Secret = "ai:serving";

    /// <summary>一次最多给这么多，读长的可以再来一次。</summary>
    private const int Room = 24_000;

    /// <summary>一分钟最多翻这么多次，写坏了打转的软件拖不住这边。</summary>
    internal int PerMinute { get; init; } = 240;

    /// <summary>连上来不说话的，等这么久。</summary>
    internal TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(20);

    private readonly Assistant assistant;
    private readonly ISecretStore secrets;
    private readonly SemaphoreSlim hands = new(2), changing = new(1);
    private readonly Lock counting = new();
    private readonly Queue<long> recent = [];
    private TcpListener? listener;
    private CancellationTokenSource? open;
    private Task running = Task.CompletedTask;
    private ILibrary? library;
    private volatile byte[]? lockOf;
    private int guests;

    internal Serving(Assistant assistant, ISecretStore secrets) => (this.assistant, this.secrets) = (assistant, secrets);

    /// <summary>开着没有、开不了的原因变了。</summary>
    public event Action? Changed;

    /// <summary>真的在听。</summary>
    public bool IsOpen { get; private set; }

    /// <summary>该开着，可是开不了，为什么。</summary>
    public string? Fault { get; private set; }

    public string Address => $"http://127.0.0.1:{assistant.Setup.Port}{Path}";

    /// <summary>程序起来了：上次开着的接着开。</summary>
    public async Task Begin(ILibrary shelves)
    {
        library = shelves;
        if (assistant.Setup.Serves) await Open();
    }

    /// <summary>开或者关，记着。</summary>
    public async Task Turn(bool isOn)
    {
        assistant.Setup = assistant.Setup with { Serves = isOn };
        if (isOn) await Open();
        else await Close();
    }

    /// <summary>这个端口有人占着，换一个空着的。</summary>
    public async Task Elsewhere()
    {
        for (var port = assistant.Setup.Port + 1; port < Math.Min(assistant.Setup.Port + 100, 65_535); port++)
        {
            if (!CanListen(port)) continue;
            assistant.Setup = assistant.Setup with { Port = port };
            break;
        }
        await Close();
        await Open();
    }

    private static bool CanListen(int port)
    {
        using var one = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
        try
        {
            one.Start();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    // 令牌

    private async Task<string> Token(bool isNew = false)
    {
        var token = await Task.Run(() =>
        {
            if (!isNew && secrets.Secret(Secret) is { Length: > 0 } kept) return kept;
            var made = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
            secrets.Set(Secret, made);
            return made;
        });
        lockOf = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return token;
    }

    /// <summary>换一个令牌。拿着旧的那些从此进不来。</summary>
    public async Task Renew()
    {
        await Token(isNew: true);
        Changed?.Invoke();
    }

    /// <summary>贴进别的软件里的那一段。</summary>
    public async Task<string> Config() => new JsonObject
    {
        ["mcpServers"] = new JsonObject { ["markio"] = new JsonObject { ["type"] = "http", ["url"] = Address, ["headers"] = new JsonObject { ["Authorization"] = $"Bearer {await Token()}" } } },
    }.ToJsonString(new JsonSerializerOptions { WriteIndented = true });

    // 开和关

    private async Task Open()
    {
        await changing.WaitAsync();
        try
        {
            if (IsOpen || library is null) return;
            await Token();
            // 占着端口的别的程序不能和这边混着听。
            var one = new TcpListener(IPAddress.Loopback, assistant.Setup.Port) { ExclusiveAddressUse = true };
            one.Start(8);
            (listener, open, IsOpen, Fault) = (one, new CancellationTokenSource(), true, null);
            var stop = open.Token;
            running = Task.Run(() => Listen(one, stop), CancellationToken.None);
        }
        catch (SocketException)
        {
            Fault = $"端口 {assistant.Setup.Port} 有别的程序在用";
        }
        catch (Exception error) when (error is Trouble or IOException or InvalidOperationException)
        {
            Fault = error.Message;
        }
        finally
        {
            changing.Release();
            Changed?.Invoke();
        }
    }

    public async Task Close()
    {
        await changing.WaitAsync();
        try
        {
            open?.Cancel();
            listener?.Dispose();
            await running;
            open?.Dispose();
            (listener, open, IsOpen, Fault) = (null, null, false, null);
        }
        finally
        {
            changing.Release();
            Changed?.Invoke();
        }
    }

    // 听

    private async Task Listen(TcpListener own, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var guest = await own.AcceptTcpClientAsync(stop).ConfigureAwait(false);
                if (Interlocked.Increment(ref guests) <= 16) _ = Task.Run(() => Serve(guest, stop), CancellationToken.None);
                else
                {
                    Interlocked.Decrement(ref guests);
                    guest.Dispose();
                }
            }
            catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                // 这一个没接上，等下一个。
                await Task.Delay(50, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    [SuppressMessage("Design", "CA1031", Justification = "一个来访的出了什么错都不能带倒这边。")]
    private async Task Serve(TcpClient guest, CancellationToken stop)
    {
        try
        {
            using (guest)
            {
                guest.NoDelay = true;
                await using var stream = guest.GetStream();
                var desk = new HttpDesk(stream, Patience);
                while (await desk.Read(stop).ConfigureAwait(false) is { } ask)
                {
                    var reply = ask.Fault is { } status ? new Mcp.Reply(status) : await Reply(ask, guest.Client, stop).ConfigureAwait(false);
                    var isOver = ask.Fault is not null || ask.IsLast;
                    await desk.Write(reply, isOver, stop).ConfigureAwait(false);
                    if (isOver) return;
                }
            }
        }
        catch (Exception)
        {
            // 对面走了。
        }
        finally
        {
            Interlocked.Decrement(ref guests);
        }
    }

    private async Task<Mcp.Reply> Reply(HttpDesk.Ask ask, Socket socket, CancellationToken stop)
    {
        // 网页能把自己的域名指到这台机器上，靠这两条挡住。
        if (ask.Header("Host") is not { } host || !IsHere(host)) return new Mcp.Reply(403);
        if (ask.Header("Origin") is { } origin && !(Uri.TryCreate(origin, UriKind.Absolute, out var from) && from.Host is "127.0.0.1" or "localhost")) return new Mcp.Reply(403);
        if (!IsKnown(ask.Header("Authorization"))) return new Mcp.Reply(401);
        if (ask.Path.Split('?')[0] != Path) return new Mcp.Reply(404);
        if (ask.Method != "POST") return new Mcp.Reply(405);
        using var left = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var answer = Mcp.Answer(ask.Body, ask.Header, (name, input) => Use(name, input, left.Token));
        while (await Task.WhenAny(answer, Task.Delay(250, stop)).ConfigureAwait(false) != answer)
        {
            // 对面断开就是不要了。
            if (socket.Poll(0, SelectMode.SelectRead) && socket.Available == 0) await left.CancelAsync().ConfigureAwait(false);
            stop.ThrowIfCancellationRequested();
        }
        return await answer.ConfigureAwait(false);
    }

    private static bool IsHere(string host) => host.Split(':')[0] is "127.0.0.1" or "localhost";

    private bool IsKnown(string? words)
    {
        const string head = "Bearer ";
        return lockOf is { } own && words?.StartsWith(head, StringComparison.OrdinalIgnoreCase) == true
            && CryptographicOperations.FixedTimeEquals(own, SHA256.HashData(Encoding.UTF8.GetBytes(words[head.Length..].Trim())));
    }

    private async Task<Butler.Deed> Use(string name, JsonObject input, CancellationToken cancel)
    {
        if (!MayGo()) return new Butler.Deed(Cleaned.Of("问得太密了，过一分钟再来"), true, name);
        await hands.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            return await new Butler(library!, Room, reads: true).Run(name, input, cancel).ConfigureAwait(false);
        }
        finally
        {
            hands.Release();
        }
    }

    private bool MayGo()
    {
        lock (counting)
        {
            var now = Environment.TickCount64;
            while (recent.TryPeek(out var first) && now - first > 60_000) recent.Dequeue();
            if (recent.Count >= PerMinute) return false;
            recent.Enqueue(now);
            return true;
        }
    }
}

/// <summary>一条连接上的一问一答。只认这里用得着的那点 HTTP/1.1，多余的一概不收。</summary>
internal sealed class HttpDesk(Stream stream, TimeSpan patience)
{
    private const int MostHead = 32_768, MostBody = 1_048_576;

    private readonly byte[] buffer = new byte[MostHead];
    private int start, end;

    /// <summary>来的一次。<paramref name="Fault"/> 不空就是没法接着听的原因。</summary>
    public sealed record Ask(string Method, string Path, Dictionary<string, string> Headers, string Body, bool IsLast, int? Fault = null)
    {
        public string? Header(string name) => Headers.GetValueOrDefault(name);
    }

    private static Ask Bad(int status) => new("", "", [], "", true, status);

    /// <summary>空的是对面走了，或者一直不说话。</summary>
    public async Task<Ask?> Read(CancellationToken stop)
    {
        using var clock = CancellationTokenSource.CreateLinkedTokenSource(stop);
        clock.CancelAfter(patience);
        try
        {
            if (await Head(clock.Token).ConfigureAwait(false) is not { } head) return null;
            var lines = head.Split("\r\n");
            if (lines[0].Split(' ') is not [{ Length: > 0 } method, { Length: > 0 } path, "HTTP/1.1" or "HTTP/1.0"]) return Bad(400);
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in lines.Skip(1))
            {
                var colon = line.IndexOf(':');
                // 同一个头来两遍，两边可能各信各的，不收。
                if (colon <= 0 || line[..colon].Any(char.IsWhiteSpace) || !headers.TryAdd(line[..colon], line[(colon + 1)..].Trim(' ', '\t'))) return Bad(400);
            }
            var (length, coding) = (headers.GetValueOrDefault("Content-Length"), headers.GetValueOrDefault("Transfer-Encoding"));
            if (coding is not null && (length is not null || !coding.Equals("chunked", StringComparison.OrdinalIgnoreCase))) return Bad(400);
            if (length is not null && (length.Length is 0 or > 10 || !length.All(char.IsAsciiDigit))) return Bad(400);
            if (length is not null && long.Parse(length, System.Globalization.CultureInfo.InvariantCulture) > MostBody) return Bad(413);
            if (headers.GetValueOrDefault("Expect") is { } expect && expect.Equals("100-continue", StringComparison.OrdinalIgnoreCase)) await stream.WriteAsync("HTTP/1.1 100 Continue\r\n\r\n"u8.ToArray(), clock.Token).ConfigureAwait(false);
            var body = coding is not null ? await Chunks(clock.Token).ConfigureAwait(false) : await Take(length is null ? 0 : int.Parse(length, System.Globalization.CultureInfo.InvariantCulture), clock.Token).ConfigureAwait(false);
            if (body is null) return Bad(413);
            return new Ask(method, path, headers, Encoding.UTF8.GetString(body), lines[0].EndsWith("1.0", StringComparison.Ordinal) || headers.GetValueOrDefault("Connection")?.Contains("close", StringComparison.OrdinalIgnoreCase) == true);
        }
        catch (Exception error) when (error is InvalidDataException or OverflowException or FormatException)
        {
            return Bad(400);
        }
        catch (Exception error) when (error is EndOfStreamException or OperationCanceledException && !stop.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task<bool> More(CancellationToken cancel)
    {
        if (start > 0)
        {
            buffer.AsSpan(start, end - start).CopyTo(buffer);
            (start, end) = (0, end - start);
        }
        if (end == buffer.Length) throw new InvalidDataException();
        var count = await stream.ReadAsync(buffer.AsMemory(end), cancel).ConfigureAwait(false);
        end += count;
        return count > 0;
    }

    /// <summary>读到这一串为止，不带它。</summary>
    private async Task<string?> Until(byte[] mark, CancellationToken cancel)
    {
        for (var seen = 0; ;)
        {
            var at = buffer.AsSpan(start + seen, end - start - seen).IndexOf(mark);
            if (at >= 0)
            {
                var words = Encoding.ASCII.GetString(buffer, start, seen + at);
                start += seen + at + mark.Length;
                return words;
            }
            seen = Math.Max(0, end - start - mark.Length + 1);
            if (!await More(cancel).ConfigureAwait(false)) return end > start ? throw new EndOfStreamException() : null;
        }
    }

    private Task<string?> Head(CancellationToken cancel) => Until("\r\n\r\n"u8.ToArray(), cancel);

    private async Task<byte[]> Take(int count, CancellationToken cancel)
    {
        var all = new byte[count];
        var ready = Math.Min(count, end - start);
        buffer.AsSpan(start, ready).CopyTo(all);
        start += ready;
        if (ready < count) await stream.ReadExactlyAsync(all.AsMemory(ready), cancel).ConfigureAwait(false);
        return all;
    }

    /// <summary>空的是太长了。</summary>
    private async Task<byte[]?> Chunks(CancellationToken cancel)
    {
        using var all = new MemoryStream();
        var line = "\r\n"u8.ToArray();
        while (true)
        {
            var size = Convert.ToInt32((await Until(line, cancel).ConfigureAwait(false) ?? throw new EndOfStreamException()).Split(';')[0].Trim(), 16);
            if (size < 0 || all.Length + size > MostBody) return null;
            if (size > 0) all.Write(await Take(size, cancel).ConfigureAwait(false));
            if (size == 0)
            {
                while (await Until(line, cancel).ConfigureAwait(false) is { Length: > 0 }) { }
                return all.ToArray();
            }
            if (await Until(line, cancel).ConfigureAwait(false) is not "") throw new InvalidDataException();
        }
    }

    public async Task Write(Mcp.Reply reply, bool isLast, CancellationToken stop)
    {
        var body = Encoding.UTF8.GetBytes(reply.Body ?? "");
        var name = reply.Status switch { 200 => "OK", 202 => "Accepted", 400 => "Bad Request", 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found", 405 => "Method Not Allowed", 413 => "Content Too Large", _ => "Error" };
        var head = new StringBuilder($"HTTP/1.1 {reply.Status} {name}\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\n");
        if (reply.Body is not null) head.Append(reply.IsStream ? "Content-Type: text/event-stream\r\nX-Accel-Buffering: no\r\n" : "Content-Type: application/json\r\n");
        if (reply.Status == 401) head.Append("WWW-Authenticate: Bearer\r\n");
        if (reply.Status == 405) head.Append("Allow: POST\r\n");
        head.Append(isLast ? "Connection: close\r\n\r\n" : "Connection: keep-alive\r\n\r\n");
        using var clock = CancellationTokenSource.CreateLinkedTokenSource(stop);
        clock.CancelAfter(patience);
        await stream.WriteAsync((byte[])[.. Encoding.ASCII.GetBytes(head.ToString()), .. body], clock.Token).ConfigureAwait(false);
    }
}
