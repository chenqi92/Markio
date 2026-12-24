using Markio.Design;

namespace Markio.Writing;

/// <summary>画好的一张图表。白天、夜里各一份。</summary>
/// <param name="Svg">导出网页、打印时原样放进去。</param>
/// <param name="Png">屏幕上摆的，按两倍大小画的。</param>
public sealed record DiagramDrawing(double Width, double Height, string Svg, string SvgDark, byte[] Png, byte[] PngDark);

/// <summary>真正动手画的那一个。Windows 上是藏着的 WebView2，预览和测试里各有各的替身。</summary>
public interface IDiagramArtist
{
    /// <summary>画一张。写得不对就是空的；等不到、被系统收走了抛什么都行；机器上没有那个部件的抛 <see cref="DiagramsMissing"/>。</summary>
    Task<DiagramDrawing?> Draw(string source, string look, string lookDark, CancellationToken cancel);

    /// <summary>上一张卡住了，扔掉重来。</summary>
    void Restart();
}

/// <summary>这台机器画不了图表。</summary>
public sealed class DiagramsMissing(Exception? inner = null) : Exception("这台电脑没装 WebView2", inner);

/// <summary>画好了没有。</summary>
public abstract record DiagramState
{
    private DiagramState() { }

    public sealed record Loading : DiagramState { public static readonly Loading It = new(); }

    /// <summary>画不出来，照原文放着。</summary>
    public sealed record Broken : DiagramState { public static readonly Broken It = new(); }

    public sealed record Ready(DiagramDrawing Drawing) : DiagramState;
}

/// <summary>把 mermaid 写的图表画出来：一张一张排着画，画过的记着。只在界面线程上用。</summary>
public sealed class Diagrams(IDiagramArtist artist, TimeProvider? clock = null)
{
    /// <summary>有的写法会让它一直算下去。到点就不等了。</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(12);

    /// <summary>卡住了的，过这么久再试。</summary>
    public static readonly TimeSpan Rest = TimeSpan.FromSeconds(60);

    private const int MostKept = 150, MostLetters = 50_000;

    private readonly record struct Key(string Source, string Skin, double Size);

    private sealed record Job(Key Key, Skin Skin, bool IsSecond = false);

    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly Dictionary<Key, DiagramState> done = [];
    private readonly Dictionary<Key, DateTimeOffset> again = [];
    private readonly Dictionary<Key, List<Action>> waiting = [];
    private readonly List<Job> queue = [];
    private bool isBusy, isMissing;

    /// <summary>正在写的那一块，上一回画成的样子。写到一半画不出来时先留着它。</summary>
    private (string Source, DiagramDrawing Drawing)? last;

    /// <param name="isOpen">光标在里面，正在写。</param>
    /// <param name="arrived">还没画好的，画好了、画不成了叫一声。</param>
    public DiagramState State(string source, Skin skin, double size, bool isOpen, Action arrived)
    {
        if (isMissing || string.IsNullOrWhiteSpace(source) || source.Length > MostLetters) return DiagramState.Broken.It;
        var key = new Key(source, skin.Id, size);
        if (again.TryGetValue(key, out var time) && time <= clock.GetUtcNow())
        {
            again.Remove(key);
            done.Remove(key);
        }
        var now = done.GetValueOrDefault(key);
        if (now is DiagramState.Ready ready)
        {
            if (isOpen) last = (source, ready.Drawing);
            return ready;
        }
        if (now is null)
        {
            if (!waiting.TryGetValue(key, out var calls))
            {
                // 接着打字，前一个字的样子就不用画了。
                if (isOpen) queue.RemoveAll(it => it.Key.Skin == key.Skin && IsNear(it.Key.Source, source) && waiting.Remove(it.Key));
                waiting[key] = calls = [];
                queue.Add(new Job(key, skin));
            }
            // 光标来回走，同一个问了好几遍的只记一次。
            if (!calls.Contains(arrived)) calls.Add(arrived);
            if (!isBusy) Work();
        }
        if (isOpen && last is { } old && IsNear(old.Source, source)) return new DiagramState.Ready(old.Drawing);
        return now ?? DiagramState.Loading.It;
    }

    /// <summary>等它画好。导出、打印的时候用。画不出来就是空的。</summary>
    public async Task<DiagramDrawing?> Picture(string source, Skin skin, double size)
    {
        while (true)
        {
            var next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            switch (State(source, skin, size, isOpen: false, next.SetResult))
            {
                case DiagramState.Ready ready: return ready.Drawing;
                case DiagramState.Broken: return null;
            }
            await next.Task;
        }
    }

    /// <summary>是不是同一张图改了几个字。</summary>
    private static bool IsNear(string one, string other) => one.AsSpan().CommonPrefixLength(other) * 2 >= Math.Min(one.Length, other.Length);

    private async void Work()
    {
        isBusy = true;
        // 正在排版时来要的，等这一遍排完再动手。
        await Task.Yield();
        while (queue.Count > 0)
        {
            var job = queue[0];
            queue.RemoveAt(0);
            var state = isMissing ? DiagramState.Broken.It : await Draw(job);
            if (state is null && !job.IsSecond && !isMissing)
            {
                queue.Add(job with { IsSecond = true });
                continue;
            }
            if (done.Count >= MostKept)
            {
                done.Clear();
                again.Clear();
            }
            done[job.Key] = state ?? DiagramState.Broken.It;
            if (state is null) again[job.Key] = clock.GetUtcNow() + Rest;
            if (!waiting.Remove(job.Key, out var calls)) continue;
            foreach (var call in calls) call();
        }
        isBusy = false;
    }

    /// <summary>空的是卡住了，不是写法的事。</summary>
    private async Task<DiagramState?> Draw(Job job)
    {
        using var limit = new CancellationTokenSource();
        try
        {
            var drawing = artist.Draw(job.Key.Source, DiagramLook.Of(job.Skin, job.Key.Size, false), DiagramLook.Of(job.Skin, job.Key.Size, true), limit.Token);
            return await drawing.WaitAsync(Patience, clock) is { Width: > 0, Height: > 0 } made ? new DiagramState.Ready(made) : DiagramState.Broken.It;
        }
        catch (DiagramsMissing)
        {
            isMissing = true;
            return DiagramState.Broken.It;
        }
        catch (Exception)
        {
            limit.Cancel();
            artist.Restart();
            return null;
        }
    }
}
