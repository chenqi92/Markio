using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Markio.Writing;

namespace Markio.Ui;

/// <summary>看样子用的：<c>MARKIO_CHROME</c> 指着一个 Chromium，就借它画图表，用的是同一页、同一段程序、同一套限制。没有指就当没装。</summary>
internal sealed class Drawer : IDiagramArtist
{
    public async Task<DiagramDrawing?> Draw(string source, string look, string lookDark, CancellationToken cancel)
    {
        if (Environment.GetEnvironmentVariable("MARKIO_CHROME") is not { Length: > 0 } chrome) throw new DiagramsMissing();
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var program = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "design", "diagrams", DiagramLook.Program), cancel);
        var page = DiagramLook.Page.Replace("<script", "<script src=\"first.js\"></script><script", StringComparison.Ordinal).Replace("<body>", "<body><script src=\"last.js\"></script>", StringComparison.Ordinal);
        _ = Serve(server, path => path switch
        {
            "/" => (Encoding.UTF8.GetBytes(page), "text/html"),
            "/first.js" => (Encoding.UTF8.GetBytes(DiagramLook.Script), "text/javascript"),
            "/last.js" => (Encoding.UTF8.GetBytes($"{DiagramLook.Call(1, source, look, lookDark)}.then(it => document.body.textContent = JSON.stringify(it))"), "text/javascript"),
            "/" + DiagramLook.Program => (program, "text/javascript"),
            _ => null,
        });
        var start = new ProcessStartInfo(chrome) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var word in (string[])["--headless", "--no-sandbox", "--disable-gpu", "--virtual-time-budget=20000", "--dump-dom", $"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/"]) start.ArgumentList.Add(word);
        using var browser = Process.Start(start)!;
        _ = browser.StandardError.ReadToEndAsync(cancel);
        var whole = await browser.StandardOutput.ReadToEndAsync(cancel);
        var body = whole[(whole.IndexOf("<body>", StringComparison.Ordinal) + 6)..whole.IndexOf("</body>", StringComparison.Ordinal)];
        return DiagramLook.Read(WebUtility.HtmlDecode(body)).Drawing;
    }

    public void Restart()
    {
    }

    private static async Task Serve(TcpListener server, Func<string, (byte[] Body, string Kind)?> find)
    {
        try
        {
            while (true)
            {
                using var caller = await server.AcceptTcpClientAsync();
                await using var stream = caller.GetStream();
                using var reader = new StreamReader(stream, leaveOpen: true);
                var path = (await reader.ReadLineAsync())?.Split(' ').ElementAtOrDefault(1) ?? "";
                while (await reader.ReadLineAsync() is { Length: > 0 }) { }
                var (body, kind) = find(path) ?? ([], "");
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {(kind.Length > 0 ? "200 OK" : "404 Not Found")}\r\nContent-Type: {kind}; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"));
                await stream.WriteAsync(body);
            }
        }
        catch (Exception error) when (error is SocketException or IOException or ObjectDisposedException)
        {
            // 画完就关了。
        }
    }
}
