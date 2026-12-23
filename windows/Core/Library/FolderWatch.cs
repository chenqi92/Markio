namespace Markio;

/// <summary>系统说文件夹里有变化时叫一声。说的可能不全，所以听到以后总是整个再看一遍。</summary>
internal sealed class FolderWatch : IDisposable
{
    /// <summary>一次改动往往连着响好几声，隔这么久合成一声。</summary>
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(200);

    private readonly FileSystemWatcher watcher;
    private readonly Timer timer;
    private readonly Action stirred;
    private int isWaiting;
    private volatile bool isBroken;

    public string Root { get; }

    /// <summary>断了线的（网络盘掉了、文件夹没了），要重新建一个。</summary>
    public bool IsBroken => isBroken;

    private FolderWatch(string root, Action stirred)
    {
        (Root, this.stirred) = (root, stirred);
        timer = new Timer(_ => Ring());
        // 缓冲最大只能这么大，网络盘上再大会直接失败。
        watcher = new FileSystemWatcher(root)
        {
            IncludeSubdirectories = true, InternalBufferSize = 64 * 1024,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.Attributes,
        };
        watcher.Created += Hear;
        watcher.Changed += Hear;
        watcher.Deleted += Hear;
        watcher.Renamed += Hear;
        watcher.Error += (_, error) =>
        {
            // 缓冲满了只是漏了几声，它自己还会接着听；别的都是听不下去了。
            if (error.GetException() is not InternalBufferOverflowException) isBroken = true;
            Stir();
        };
    }

    /// <summary>听不了的（有的网络盘、系统给的名额用完了）就是空的，那就隔一会儿自己看。</summary>
    public static FolderWatch? Over(string root, Action stirred)
    {
        FolderWatch? watch = null;
        try
        {
            watch = new FolderWatch(root, stirred);
            watch.watcher.EnableRaisingEvents = true;
            return watch;
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            watch?.Dispose();
            return null;
        }
    }

    private void Hear(object sender, FileSystemEventArgs what)
    {
        // 写到一半的、回收站里的，是我们自己弄出来的动静。改了名的看新名字。
        if (what.Name?.Split(Path.DirectorySeparatorChar, '/').Any(part => part.StartsWith(".markio", StringComparison.Ordinal)) != true) Stir();
    }

    private void Stir()
    {
        if (Interlocked.Exchange(ref isWaiting, 1) == 1) return;
        try
        {
            timer.Change(Pause, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void Ring()
    {
        Interlocked.Exchange(ref isWaiting, 0);
        stirred();
    }

    public void Dispose()
    {
        watcher.Dispose();
        timer.Dispose();
    }
}
