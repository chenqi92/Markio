namespace Markio;

/// <summary>一次只做一趟。正做着的时候又有人要，后来的合用下一趟，看到的一定是要之后的样子。</summary>
internal sealed class Turns
{
    private sealed record Turn(Task Work, CancellationTokenSource Stop);

    private readonly Lock gate = new();
    private Turn? running, next;

    public Task Join(Func<CancellationToken, Task> work)
    {
        lock (gate)
        {
            if (next is null)
            {
                var stop = new CancellationTokenSource();
                next = new Turn(Go(running?.Work, work, stop.Token), stop);
            }
            return next.Work;
        }
    }

    /// <summary>就算马上被叫停也要走到换班那一步，不然 <see cref="next"/> 没人清，后面的全都白等。</summary>
    private async Task Go(Task? before, Func<CancellationToken, Task> work, CancellationToken cancel)
    {
        // 先出了锁再做。
        await Task.Yield();
        if (before is not null) await Crowd.Ended(before);
        lock (gate) (running, next) = (next, null);
        cancel.ThrowIfCancellationRequested();
        await work(cancel);
    }

    /// <summary>停下来，等手上的收好尾。</summary>
    public async Task Stop()
    {
        Turn?[] all;
        lock (gate) all = [running, next];
        foreach (var turn in all) turn?.Stop.Cancel();
        foreach (var turn in all)
        {
            if (turn is not null) await Crowd.Ended(turn.Work);
        }
    }
}
