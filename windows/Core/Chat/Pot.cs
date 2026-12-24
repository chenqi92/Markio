using System.Diagnostics;
using System.Text;

namespace Markio.Chat;

/// <summary>
/// 在后台一直接着，界面隔一会儿来舀一次：字来得再快，界面一秒也只变二十几回。
/// </summary>
internal sealed class Pot
{
    /// <summary>隔多久舀一次。界面忙不过来就隔得久一点，最久 <see cref="Slowest"/>。</summary>
    private static readonly TimeSpan Pace = TimeSpan.FromMilliseconds(40), Slowest = TimeSpan.FromMilliseconds(400);

    private readonly Lock gate = new();
    private readonly StringBuilder text = new(), thinking = new();
    private readonly List<Call> calls = [];
    private long thinkingFrom, thinkingTo;

    /// <summary>接到现在的样子。</summary>
    public readonly record struct Scoop(string Text, string Thinking, double Seconds);

    public IReadOnlyList<Call> Calls => calls;
    public Heard.Usage? Usage { get; private set; }
    public Heard.End End { get; private set; } = new(EndKind.Cut);

    /// <summary>接到说完为止。界面那一边每隔一会儿叫一次 <paramref name="seen"/>，在叫的人的线程上。停下来的照停收尾，不抛。</summary>
    public async Task Fill(IAsyncEnumerable<Heard> flow, Action<Scoop> seen, CancellationToken cancel)
    {
        var work = Task.Run(async () =>
        {
            await foreach (var one in flow.WithCancellation(cancel).ConfigureAwait(false)) Take(one);
        }, CancellationToken.None);
        var (last, rest) = (default(Scoop), Pace);
        while (!work.IsCompleted)
        {
            var from = Stopwatch.GetTimestamp();
            await Task.WhenAny(work, Task.Delay(rest));
            // 该醒的时候没醒，是上一次摆的还没摆完。
            var late = Stopwatch.GetElapsedTime(from) - rest;
            from = Stopwatch.GetTimestamp();
            if (Now is var now && (now.Text.Length != last.Text?.Length || now.Thinking.Length != last.Thinking?.Length)) seen(last = now);
            // 忙一份，至少空两份，打字、滚动才插得进来。
            var busy = (late > TimeSpan.Zero ? late : TimeSpan.Zero) + Stopwatch.GetElapsedTime(from);
            rest = TimeSpan.FromTicks(Math.Clamp(busy.Ticks * 2, Pace.Ticks, Slowest.Ticks));
        }
        try
        {
            await work;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            End = new Heard.End(EndKind.Stopped);
        }
        seen(Now);
    }

    public Scoop Now
    {
        get
        {
            lock (gate) return new Scoop(text.ToString(), thinking.ToString(), thinkingFrom == 0 ? 0 : Stopwatch.GetElapsedTime(thinkingFrom, thinkingTo == 0 ? Stopwatch.GetTimestamp() : thinkingTo).TotalSeconds);
        }
    }

    private void Take(Heard one)
    {
        lock (gate)
        {
            switch (one)
            {
                case Heard.Thinking it:
                    if (thinkingFrom == 0) thinkingFrom = Stopwatch.GetTimestamp();
                    thinking.Append(it.Words);
                    break;
                case Heard.Text it:
                    if (thinkingFrom != 0 && thinkingTo == 0) thinkingTo = Stopwatch.GetTimestamp();
                    text.Append(it.Words);
                    break;
                case Heard.Tool it: calls.Add(it.Call); break;
                case Heard.Usage it: Usage = it; break;
                case Heard.End it:
                    if (thinkingFrom != 0 && thinkingTo == 0) thinkingTo = Stopwatch.GetTimestamp();
                    End = it;
                    break;
            }
        }
    }
}
