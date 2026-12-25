namespace Markio;

/// <summary>从系统里来的、要打开的几个文件。窗口还没搭好的时候先放着，搭好了一起拿。哪个线程都能放。</summary>
public sealed class Inbox
{
    private readonly List<string> waiting = [];

    /// <summary>有人来拿了，以后来一个说一声。</summary>
    private Action? hear;

    public void Put(IEnumerable<string> files)
    {
        Action? tell;
        lock (waiting)
        {
            var before = waiting.Count;
            waiting.AddRange(files);
            tell = waiting.Count > before ? hear : null;
        }
        tell?.Invoke();
    }

    public IReadOnlyList<string> Take()
    {
        lock (waiting)
        {
            var all = waiting.ToList();
            waiting.Clear();
            return all;
        }
    }

    /// <summary>窗口搭好了。先放着的马上说一声。</summary>
    public void Listen(Action act)
    {
        bool isWaiting;
        lock (waiting) (hear, isWaiting) = (act, waiting.Count > 0);
        if (isWaiting) act();
    }

    /// <summary>交给系统打开就等于运行它的。点一下只在资源管理器里指给人看，不替人运行。</summary>
    public static bool IsProgram(string path) => Path.GetExtension(path).ToLowerInvariant() is ".exe" or ".com" or ".msi" or ".msix" or ".appx" or ".scr" or ".pif" or ".lnk" or ".url" or ".hta" or ".cpl" or ".msc"
        or ".reg" or ".vbs" or ".vbe" or ".wsf" or ".wsh" or ".jse" or ".jar" or ".bat" or ".cmd" or ".ps1" or ".chm" or ".scf" or ".application" or ".gadget" or ".inf" or ".dll" or ".sys" or ".iso" or ".img" or ".vhd" or ".vhdx" or "";

    /// <summary>
    /// 命令行上给的几个文件、文件夹，换成从盘符起的整个路径：交给开着的那一个去打开时，它不知道是在哪个文件夹里敲的。不在了的也带上，好说出是哪一个打不开。
    /// </summary>
    /// <param name="words">系统已经照引号分好了的，带空格的路径是一整个。</param>
    /// <param name="folder">现在在哪个文件夹里。</param>
    public static IReadOnlyList<string> Files(IEnumerable<string> words, string folder)
    {
        var files = new List<string>();
        foreach (var word in words)
        {
            var clean = word.Trim().Trim('"');
            // 带横杠的是给程序的话，不是文件。
            if (clean.Length == 0 || clean.StartsWith('-') && !Path.Exists(Path.Combine(folder, clean))) continue;
            if (ConnectLink.Parse(clean) is not null || clean.StartsWith("markio:", StringComparison.OrdinalIgnoreCase))
            {
                if (!files.Contains(clean)) files.Add(clean);
                continue;
            }
            try
            {
                var path = Uri.TryCreate(clean, UriKind.Absolute, out var link) && link.IsFile && clean.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ? link.LocalPath : clean;
                var whole = Path.GetFullPath(path, folder);
                if (!files.Contains(whole)) files.Add(whole);
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // 不成路径的，没有东西可开。
            }
        }
        return files;
    }
}
