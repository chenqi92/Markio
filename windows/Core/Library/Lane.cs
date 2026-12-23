namespace Markio;

/// <summary>
/// 一条单行道：同一时刻只有一件在跑，等东西的时候让给别人。资料库的状态只在这上面动，不用锁。
/// </summary>
/// <remarks>等的时候写 <c>await</c> 就会回到这条道上，不要加 <c>ConfigureAwait(false)</c>。</remarks>
internal sealed class Lane
{
    private readonly TaskScheduler scheduler = new ConcurrentExclusiveSchedulerPair().ExclusiveScheduler;
    private readonly Lock gate = new();
    private readonly HashSet<Task> running = [];
    private bool isClosed;

    public Task<T> Run<T>(Func<Task<T>> work)
    {
        lock (gate)
        {
            if (isClosed) throw new Trouble(TroubleCode.Other, "资料库已经关上了");
            var task = Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.DenyChildAttach, scheduler).Unwrap();
            running.Add(task);
            task.ContinueWith(Leave, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return task;
        }
    }

    public Task Run(Func<Task> work) => Run(async () =>
    {
        await work();
        return 0;
    });

    private void Leave(Task task)
    {
        lock (gate) running.Remove(task);
    }

    /// <summary>不再收新的，等手上的都做完。</summary>
    public async Task Close()
    {
        Task[] all;
        lock (gate) (isClosed, all) = (true, [.. running]);
        await Task.WhenAll(all.Select(Crowd.Ended)).ConfigureAwait(false);
    }
}

/// <summary>在后台一直做着的一件事，可以叫停。</summary>
internal sealed class Chore
{
    private readonly CancellationTokenSource stop = new();
    private readonly Task work;

    public Chore(Lane lane, Func<CancellationToken, Task> work) => this.work = lane.Run(() => work(stop.Token));

    public void Cancel() => stop.Cancel();

    public Task Ended() => Crowd.Ended(work);
}
