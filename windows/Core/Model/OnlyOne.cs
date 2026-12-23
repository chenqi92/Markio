using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Markio;

/// <summary>一套资料同一时候只许一个程序开着，两个会抢着同步。头一个守在这里听着，后来的把要做的事说给它，自己就走。</summary>
public sealed class OnlyOne : IDisposable
{
    /// <summary>连上了又不说话的，不等它。</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);

    private readonly Mutex claim;
    private readonly CancellationTokenSource stop = new();
    private readonly Task listening;

    private OnlyOne(Mutex claim, string name, Func<IReadOnlyList<string>, bool> hear)
    {
        this.claim = claim;
        listening = Task.Run(() => Listen(name, hear));
    }

    /// <summary>没有开着的就自己守着；有，把话说给它听，返回空，自己就走。它正在退的，等它退完再开。</summary>
    /// <param name="most">它一直不答应，最多等这么久。</param>
    public static async Task<OnlyOne?> Enter(string home, IReadOnlyList<string> words, Func<IReadOnlyList<string>, bool> hear, TimeSpan most)
    {
        var start = Environment.TickCount64;
        do
        {
            if (Claim(home, hear) is { } mine) return mine;
            if (await Tell(home, words, TimeSpan.FromSeconds(1)).ConfigureAwait(false)) return null;
        }
        while (Environment.TickCount64 - start < most.TotalMilliseconds);
        return null;
    }

    /// <param name="home">哪一套资料。</param>
    /// <param name="hear">后来的说了什么，返回接不接。正在退的时候不接，让它等着自己开。在后台线程上叫。</param>
    /// <returns>已经有一个开着了，返回空。</returns>
    public static OnlyOne? Claim(string home, Func<IReadOnlyList<string>, bool> hear)
    {
        var name = Name(home);
        try
        {
            var claim = new Mutex(false, $@"Global\{name}", out var isFirst);
            if (isFirst) return new OnlyOne(claim, name, hear);
            claim.Dispose();
        }
        catch (UnauthorizedAccessException)
        {
            // 头一个是用管理员身份开的，碰不得，也是有一个了。
        }
        return null;
    }

    /// <summary>说给开着的那一个。它正听着别人说，就等一等再说。返回它接了没有。</summary>
    public static async Task<bool> Tell(string home, IReadOnlyList<string> words, TimeSpan most)
    {
        using var limit = new CancellationTokenSource(most);
        while (!limit.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeClientStream(".", Name(home), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.ConnectAsync(limit.Token).ConfigureAwait(false);
                await pipe.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(words) + "\n"), limit.Token).ConfigureAwait(false);
                // 它答一声才算接了。
                if (await pipe.ReadAsync(new byte[1], limit.Token).ConfigureAwait(false) == 1) return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                // 它没顾上，或者正在走。
            }
            await Task.Delay(30).ConfigureAwait(false);
        }
        return false;
    }

    /// <summary>路径里有不能用在名字里的字，也可能太长，换成一串一样长的。</summary>
    private static string Name(string home) => $"Markio-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(home)))[..24]}";

    private async Task Listen(string name, Func<IReadOnlyList<string>, bool> hear)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stop.Token);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                limit.CancelAfter(Patience);
                using var reader = new StreamReader(pipe, leaveOpen: true);
                if (await reader.ReadLineAsync(limit.Token) is not { } line || JsonSerializer.Deserialize<string[]>(line) is not { } words) continue;
                if (!hear(words)) continue;
                await pipe.WriteAsync(new byte[1], limit.Token);
                // 那一头读走了再断开。
                await reader.ReadLineAsync(limit.Token);
            }
            catch (Exception) when (!stop.IsCancellationRequested)
            {
                // 说到一半走了，或者说的听不懂。接着听下一个，歇一下免得一直出错。
                await Task.Delay(100);
            }
            catch (Exception)
            {
                return;
            }
        }
    }

    /// <summary>不守了，后来的可以自己开。</summary>
    public void Dispose()
    {
        stop.Cancel();
        listening.Wait(Patience);
        claim.Dispose();
    }
}
