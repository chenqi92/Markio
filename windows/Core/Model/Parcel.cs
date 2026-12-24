using System.IO.Compression;

namespace Markio;

/// <summary>带走几篇：先看都有什么、多大、什么带不上，去掉不要的，再抄成一个文件夹或者一个压缩包。只在界面线程上用。</summary>
public sealed class Parcel(AppModel model, IReadOnlyList<DocId> docs)
{
    private readonly HashSet<string> leaving = [];
    private CancellationTokenSource? work;

    public event Action? Changed;

    /// <summary>有什么，空的是还在看。</summary>
    public Outgoing? Plan { get; private set; }

    /// <summary>链接指到的几篇也带上。</summary>
    public bool WithLinked { get; private set; }

    /// <summary>抄到第几个了，空的是没在抄。</summary>
    public (int Done, int All)? Step { get; private set; }

    public bool IsLeaving(string path) => leaving.Contains(path);

    public int Count => Plan?.Files.Count(file => !leaving.Contains(file.Path)) ?? 0;

    public long Size => Plan?.Files.Where(file => !leaving.Contains(file.Path)).Sum(file => file.Size) ?? 0;

    /// <summary>一共有什么，一句话。</summary>
    public string Summary => $"{Count} 个文件，{Weigh(Size)}";

    /// <summary>文件夹、压缩包先叫什么。</summary>
    public string Name => docs.Count == 1 && model.Known(docs[0]) is { } card ? card.Name : $"{docs.Count} 篇";

    public static string Weigh(long size) => size switch
    {
        < 1024 => $"{size} 字节",
        < 1024 * 1024 => $"{Math.Max(1, Math.Round(size / 1024.0))} KB",
        < 1024L * 1024 * 1024 => $"{size / 1024.0 / 1024:0.#} MB",
        _ => $"{size / 1024.0 / 1024 / 1024:0.##} GB",
    };

    public static string Why(Text.Handoff.Why why) => why switch
    {
        Text.Handoff.Why.Missing => "找不到",
        Text.Handoff.Why.Network => "在网上，不下载",
        Text.Handoff.Why.Doc => "没带上那一篇",
        _ => "写不进新的链接",
    };

    /// <summary>看看都有什么。返回看成了没有。</summary>
    public async Task<bool> Look(bool withLinked)
    {
        Stop();
        var mine = work = new CancellationTokenSource();
        (Plan, WithLinked) = (null, withLinked);
        Changed?.Invoke();
        // 手上写到一半的先存好，带走的才是全的。
        await model.SaveAll(TimeSpan.FromSeconds(5));
        try
        {
            var plan = await model.Library.Outgoing(docs, withLinked, mine.Token);
            if (mine.IsCancellationRequested) return false;
            Plan = plan;
            leaving.IntersectWith(plan.Files.Select(file => file.Path));
            Changed?.Invoke();
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Trouble trouble)
        {
            model.Say(trouble.Message);
            return false;
        }
    }

    /// <summary>这一个带不带。</summary>
    public void Leave(string path, bool isLeaving)
    {
        if (isLeaving ? leaving.Add(path) : leaving.Remove(path)) Changed?.Invoke();
    }

    public void Stop() => work?.Cancel();

    /// <summary>在 <paramref name="folder"/> 里放一个新文件夹，返回它在哪里。停下了、没做成是空的。</summary>
    public Task<string?> ToFolder(string folder) => Copy((plan, progress, cancel) => model.Library.HandOff(plan, folder, Name, leaving.ToHashSet(), progress, cancel));

    /// <summary>
    /// 压成一个 <c>.zip</c>。先抄到临时的地方再压，压好了才换成正式的名字，停在半路不留半个包。
    /// </summary>
    /// <param name="temporary">临时的地方，用完就清掉。</param>
    public Task<string?> ToZip(string file, string temporary) => Copy(async (plan, progress, cancel) =>
    {
        var room = Path.Combine(temporary, $"markio-{Guid.NewGuid():N}");
        var draft = $"{file}.{Guid.NewGuid().ToString("N")[..8]}.new";
        Directory.CreateDirectory(room);
        try
        {
            // 抄占一半，压占一半。
            var half = new Progress(one => progress.Report((one.Done, one.All * 2)));
            var whole = await model.Library.HandOff(plan, room, Name, leaving.ToHashSet(), half, cancel);
            await Task.Run(() => Zip(whole, draft, progress, cancel), cancel);
            cancel.ThrowIfCancellationRequested();
            File.Move(draft, file, overwrite: true);
            return file;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw Trouble.Of(error, $"“{Path.GetFileName(file)}”");
        }
        finally
        {
            Clear(() => Directory.Delete(room, recursive: true));
            Clear(() => File.Delete(draft));
        }
    });

    private static void Zip(string folder, string goal, IProgress<(int, int)> progress, CancellationToken cancel)
    {
        var files = Directory.GetFiles(folder, "*", SearchOption.AllDirectories);
        using var zip = ZipFile.Open(goal, ZipArchiveMode.Create);
        foreach (var (at, file) in files.Index())
        {
            cancel.ThrowIfCancellationRequested();
            // 压缩包里一律用正斜杠，别的系统上才认得出文件夹。
            zip.CreateEntryFromFile(file, Path.GetRelativePath(Path.GetDirectoryName(folder)!, file).Replace('\\', '/'));
            progress.Report((files.Length + at + 1, files.Length * 2));
        }
    }

    private static void Clear(Action act)
    {
        try
        {
            act();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 临时的东西，系统自己也会清。
        }
    }

    private sealed class Progress(Action<(int Done, int All)> hear) : IProgress<(int Done, int All)>
    {
        public void Report((int Done, int All) value) => hear(value);
    }

    private async Task<string?> Copy(Func<Outgoing, IProgress<(int, int)>, CancellationToken, Task<string>> act)
    {
        if (Plan is not { } plan || Step is not null) return null;
        var mine = work = new CancellationTokenSource();
        Step = (0, 1);
        Changed?.Invoke();
        try
        {
            return await act(plan, new Progress<(int, int)>(one =>
            {
                if (Step is null || mine.IsCancellationRequested) return;
                Step = one;
                Changed?.Invoke();
            }), mine.Token);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Trouble trouble)
        {
            model.Say(trouble.Message);
            return null;
        }
        finally
        {
            Step = null;
            Changed?.Invoke();
        }
    }
}
