namespace Markio.Tests.Library;

/// <summary>
/// 几台设备轮着走：都停在请求前面时，照种子挑一台放行。线程怎么排都不影响结果，失败能原样重放。
/// </summary>
internal sealed class Stage(int count, Func<int, int> choose)
{
    private readonly Lock gate = new();
    private readonly List<(int Who, TaskCompletionSource Go)> parked = [];
    private int active = count;

    public Task Enter(int who)
    {
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate) parked.Add((who, go));
        Advance();
        return go.Task;
    }

    public void Leave()
    {
        lock (gate) active--;
        Advance();
    }

    private void Advance()
    {
        TaskCompletionSource go;
        lock (gate)
        {
            if (active == 0 || parked.Count < active) return;
            parked.Sort((one, other) => one.Who - other.Who);
            var at = choose(parked.Count);
            go = parked[at].Go;
            parked.RemoveAt(at);
        }
        go.SetResult();
    }
}

/// <summary>一台设备连着服务器的那根线。走到第几个请求时整个应用被关掉。</summary>
/// <param name="cut">就是关掉的那一刻。</param>
internal sealed class Line(int who, Stage stage, ITransport server, int left, Action<HttpAsk, string> trace, Action cut) : ITransport
{
    private int left = left;

    public async Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel)
    {
        await stage.Enter(who);
        if (--left < 0)
        {
            if (left == -1) cut();
            throw new OperationCanceledException();
        }
        try
        {
            var reply = await server.Send(ask, cancel);
            trace(ask, $"{reply.Status}");
            return reply;
        }
        catch (Exception error)
        {
            trace(ask, error.Message);
            throw;
        }
    }
}
