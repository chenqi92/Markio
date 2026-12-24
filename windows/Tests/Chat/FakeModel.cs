using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Markio.Tests.Chat;

/// <summary>本机端口上一个假的模型，只在测试里。收到什么都记着，照排好的一句一句答。</summary>
internal sealed class FakeModel : IDisposable
{
    /// <summary>一次回答。</summary>
    /// <param name="Parts">分几包送。</param>
    public sealed record Reply(IReadOnlyList<string> Parts, int Status = 200, string Headers = "")
    {
        /// <summary>送完这几包就不动了，等人来断开。</summary>
        public bool Hangs { get; init; }

        /// <summary>送完不好好收尾，直接断。</summary>
        public bool Breaks { get; init; }

        /// <summary>每一包之间歇多久。</summary>
        public int Rest { get; init; }
    }

    public sealed record Asked(string Method, string Path, Dictionary<string, string> Headers, JsonNode? Body, string Raw);

    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly List<Asked> seen = [];
    private int gone;

    public int Port { get; }
    public string Base => $"http://127.0.0.1:{Port}/v1";

    /// <summary>照问的来答。</summary>
    public Func<Asked, Reply> Answer { get; set; } = _ => Says("好");

    /// <summary>排着的几句，先答完它们。</summary>
    public Queue<Reply> Next { get; } = [];

    /// <summary>人停了、对面断开的有几次。</summary>
    public int Gone => Volatile.Read(ref gone);

    public FakeModel()
    {
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = Task.Run(Listen);
    }

    public List<Asked> Seen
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

    // 说的话写成流

    private static string Data(object node) => $"data: {JsonSerializer.Serialize(node, Shape)}\n\n";

    private static readonly JsonSerializerOptions Shape = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string Delta(object delta, string? finish = null) => Data(new { choices = new[] { new { index = 0, delta, finish_reason = finish } } });

    public static Reply Says(params string[] words) => new([.. words.Select(one => Delta(new { content = one })), Delta(new { }, "stop"), Data(new { choices = Array.Empty<int>(), usage = new { prompt_tokens = 100, completion_tokens = 10 } }), "data: [DONE]\n\n"]);

    public static Reply Ends(string finish, params string[] words) => new([.. words.Select(one => Delta(new { content = one })), Delta(new { }, finish), "data: [DONE]\n\n"]);

    public static Reply Thinks(string thought, params string[] words) => Says(words) is var said ? said with { Parts = [Delta(new { reasoning_content = thought }), .. said.Parts] } : said;

    public static Reply Uses(params (string Name, string Input)[] calls) => new([.. calls.Select((one, at) => Delta(new { tool_calls = new[] { new { index = at, id = $"c{at}", type = "function", function = new { name = one.Name, arguments = one.Input } } } })), Delta(new { }, "tool_calls"), "data: [DONE]\n\n"]);

    public static Reply Json(int status, string body, string headers = "") => new([body], status, headers);

    // 听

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
            Reply reply;
            lock (seen)
            {
                seen.Add(ask);
                reply = Next.TryDequeue(out var ready) ? ready : Answer(ask);
            }
            var kind = reply.Status == 200 && reply.Parts is [var first, ..] && first.StartsWith("data", StringComparison.Ordinal) ? "text/event-stream" : "application/json";
            await stream.WriteAsync(Encoding.UTF8.GetBytes($"HTTP/1.1 {reply.Status} X\r\ncontent-type: {kind}\r\ntransfer-encoding: chunked\r\n{reply.Headers}connection: close\r\n\r\n"));
            foreach (var part in reply.Parts)
            {
                var bytes = Encoding.UTF8.GetBytes(part);
                if (bytes.Length == 0) continue;
                await stream.WriteAsync(Encoding.UTF8.GetBytes($"{bytes.Length:x}\r\n"));
                // 一包拆成两半送，汉字也许正好断在中间。
                await stream.WriteAsync(bytes.AsMemory(0, bytes.Length / 2));
                await stream.FlushAsync();
                await stream.WriteAsync(bytes.AsMemory(bytes.Length / 2));
                await stream.WriteAsync("\r\n"u8.ToArray());
                if (reply.Rest > 0) await Task.Delay(reply.Rest, stop.Token);
            }
            if (reply.Hangs)
            {
                // 读到 0 就是对面走了。
                var rest = new byte[16];
                while (await stream.ReadAsync(rest, stop.Token) > 0) { }
                Interlocked.Increment(ref gone);
                return;
            }
            if (!reply.Breaks) await stream.WriteAsync("0\r\n\r\n"u8.ToArray());
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or SocketException)
        {
            if (error is not OperationCanceledException) Interlocked.Increment(ref gone);
        }
    }

    private async Task<Asked?> Read(NetworkStream stream)
    {
        var (all, chunk) = (new MemoryStream(), new byte[65_536]);
        int end;
        while ((end = all.GetBuffer().AsSpan(0, (int)all.Length).IndexOf("\r\n\r\n"u8)) < 0) if (!await More()) return null;
        var lines = Encoding.UTF8.GetString(all.GetBuffer(), 0, end).Split("\r\n");
        var first = lines[0].Split(' ');
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1)) headers[line[..line.IndexOf(':')]] = line[(line.IndexOf(':') + 1)..].Trim();
        var size = headers.TryGetValue("Content-Length", out var length) ? int.Parse(length) : 0;
        while (all.Length < end + 4 + size) if (!await More()) return null;
        var raw = Encoding.UTF8.GetString(all.GetBuffer(), end + 4, size);
        return new Asked(first[0], first[1], headers, size > 0 ? JsonNode.Parse(raw) : null, raw);

        async Task<bool> More()
        {
            var got = await stream.ReadAsync(chunk, stop.Token);
            all.Write(chunk, 0, got);
            return got > 0;
        }
    }
}
