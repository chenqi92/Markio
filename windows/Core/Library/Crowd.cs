namespace Markio;

/// <summary>同时做几件事，做完一件才接着拿下一件。</summary>
internal static class Crowd
{
    /// <param name="next">拿下一件，这会儿没有就给空的；别的做完以后还会再来问。</param>
    /// <param name="done">做完一件叫一次，一次只有一个。</param>
    public static async Task Run<T>(int width, Func<Func<CancellationToken, Task<T>>?> next, Action<T> done, CancellationToken cancel)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var running = new List<Task<T>>();
        try
        {
            while (true)
            {
                while (running.Count < width && !cancel.IsCancellationRequested && next() is { } work) running.Add(work(stop.Token));
                if (running.Count == 0) break;
                var one = await Task.WhenAny(running);
                running.Remove(one);
                done(await one);
            }
        }
        catch
        {
            await stop.CancelAsync();
            // 都收好尾再走，不然走了以后它们还在动文件。
            await Task.WhenAll(running.Select(Ended));
            throw;
        }
        cancel.ThrowIfCancellationRequested();
    }

    /// <summary>等到它停，成没成都行。</summary>
    public static async Task Ended(Task task) => await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
}
