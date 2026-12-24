namespace Markio;

/// <summary>对着磁盘做的几步，路径都是完整的。每一步要么做成，要么原来的还在。</summary>
internal static class Disk
{
    /// <summary>没下载到这台电脑上的：读它会触发下载（RECALL_ON_DATA_ACCESS、RECALL_ON_OPEN），或者根本不在（OFFLINE）。</summary>
    private const FileAttributes Away = (FileAttributes)0x0040_0000 | (FileAttributes)0x0004_0000 | FileAttributes.Offline;

    /// <summary>那里有什么，没有就是空的。问不到（没权限、断网）会抛。</summary>
    public static FileInfo? Look(string file)
    {
        var info = new FileInfo(file);
        return (int)info.Attributes == -1 ? null : info;
    }

    public static bool IsFolder(FileSystemInfo info) => info.Attributes.HasFlag(FileAttributes.Directory);

    public static bool IsAway(FileSystemInfo info) => (info.Attributes & Away) != 0;

    /// <summary>软链接和联接点，可能指到外面，或者绕成一圈。OneDrive 的占位文件也带着重解析标记，那个不算。</summary>
    public static bool IsLink(FileSystemInfo info) => info.Attributes.HasFlag(FileAttributes.ReparsePoint) && info.LinkTarget is not null;

    public static byte[] Read(string file, string what)
    {
        try
        {
            // 先不许别人同时写，免得读到写了一半的。
            return Busy.Wait(what, () => Read(file, FileShare.Read | FileShare.Delete));
        }
        catch (Trouble trouble) when (trouble.InnerException is { } error && Busy.IsIt(error))
        {
            // 有的程序一直开着不放，也得让人看得见。
            return Busy.Wait(what, () => Read(file, FileShare.ReadWrite | FileShare.Delete));
        }
    }

    private static byte[] Read(string file, FileShare share)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, share, bufferSize: 0, FileOptions.SequentialScan);
        using var data = new MemoryStream((int)Math.Min(stream.Length, int.MaxValue / 2));
        stream.CopyTo(data);
        return data.ToArray();
    }

    /// <summary>落到盘上才算写完，不然断电以后换上去的可能是空的。</summary>
    public static void Create(string file, byte[] data)
    {
        using var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 0);
        stream.Write(data);
        stream.Flush(flushToDisk: true);
    }

    /// <summary>先在旁边写好、落到盘上，再换名过去。断电、写不下的时候原来的还在。</summary>
    public static void Save(string file, byte[] data, string what)
    {
        MakeFolder(file);
        var draft = Path.Combine(Path.GetDirectoryName(file)!, $".{Path.GetFileNameWithoutExtension(file)}.new");
        // 上次写到一半留下的。
        Drop(draft);
        try
        {
            Create(draft, data);
            Busy.Wait(what, () => File.Move(draft, file, overwrite: true));
        }
        catch
        {
            Drop(draft);
            throw;
        }
    }

    /// <summary>用 <paramref name="draft"/> 换掉 <paramref name="file"/>。创建时间、权限这些跟着原来的走。</summary>
    public static void Replace(string draft, string file, string what) => Busy.Wait(what, () =>
    {
        try
        {
            File.Replace(draft, file, null, ignoreMetadataErrors: true);
        }
        catch (IOException error) when (!Busy.IsIt(error) && File.Exists(draft))
        {
            // 有的网络盘和 U 盘不支持上面那种；它还可能把原来的挪开了却没换上来。改名盖过去也是一步到位的。
            File.Move(draft, file, overwrite: true);
        }
    });

    /// <summary>挪过去，那里已经有东西就不动，返回假。</summary>
    public static bool Place(string from, string file, string what) => Busy.Wait(what, () =>
    {
        try
        {
            File.Move(from, file, overwrite: false);
            return true;
        }
        catch (IOException) when (Look(file) is not null)
        {
            return false;
        }
    });

    public static void Delete(string file, string what) => Busy.Wait(what, () => File.Delete(file));

    /// <summary>自己留下的，删不掉就算了，过一天会再来清。</summary>
    public static void Drop(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static void MakeFolder(string file)
    {
        if (Path.GetDirectoryName(file) is { } folder) Directory.CreateDirectory(folder);
    }

    /// <summary>点开头的在 Windows 上照样看得见，藏起来免得有人好奇删掉。</summary>
    public static void Hide(string folder)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            File.SetAttributes(folder, File.GetAttributes(folder) | FileAttributes.Hidden);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }
}
