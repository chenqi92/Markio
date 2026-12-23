using System.Globalization;

namespace Markio;

/// <summary>
/// 一个文件夹里的文件：列、读、写、回收站。写之前都先核对，写到一半断了也不会坏掉原来的。
/// </summary>
/// <remarks>
/// 这里的方法都会等磁盘，云盘里的还要等下载，不能在界面和 <see cref="Lane"/> 上直接叫，走 <see cref="Run{T}"/>。
/// </remarks>
/// <param name="hasWindowsRules">名字照不照 Windows 的规矩，只有测试才给。</param>
internal sealed partial class Folder(string root, bool? hasWindowsRules = null)
{
    /// <summary>写到一半的用这个开头。</summary>
    private const string Draft = ".markio-tmp-";

    /// <summary>链接、没权限的都要自己看见，不能悄悄跳过。</summary>
    private static readonly EnumerationOptions Everything = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    private readonly bool hasWindowsRules = hasWindowsRules ?? OperatingSystem.IsWindows();
    private readonly Lock writing = new();

    public string Root => root;

    /// <summary>怎么认出还没下载的，只有测试才换：别的系统上造不出这种文件。</summary>
    public Func<FileSystemInfo, bool> Away { get; init; } = Disk.IsAway;

    /// <summary>按名字找磁盘上的那一个。也只有测试才换，好在别的系统上装成不分大小写的磁盘。</summary>
    public Func<string, string> Locate { get; init; } = file => file;

    /// <summary>名字只差大小写的放不下两个。Windows 能给单个文件夹开区分，极少有人开，开了也只是少认出一次改名。</summary>
    public bool IsCaseBlind => hasWindowsRules;

    /// <param name="Stamp">大小和时间拼在一起，没变就不用重读。</param>
    /// <param name="IsAway">云盘里的，还没下载到这台电脑上。只列出来，不主动去读。</param>
    public sealed record Item(string Path, long Size, string Stamp, DateTimeOffset Modified, bool IsAway = false);

    public sealed class Listing
    {
        public List<Item> Items { get; } = [];

        /// <summary>没列成的文件夹。里面的文件不能当成没有了。</summary>
        public List<string> Unseen { get; } = [];

        public bool Hides(string path) => Unseen.Exists(folder => Paths.IsInside(path, folder));
    }

    /// <summary>要写的位置已经不是说好的样子。<paramref name="now"/> 是现在在那里的内容，没有就是空的。</summary>
    public sealed class Changed(byte[]? now) : Exception
    {
        public byte[]? Now => now;
    }

    /// <summary>挪到别的线程上做，不占着界面和别人。</summary>
    public Task<T> Run<T>(Func<Folder, T> work) => Task.Run(() => work(this));

    public Task Run(Action<Folder> work) => Task.Run(() => work(this));

    /// <summary>在磁盘上的完整位置。Windows 放不下的名字在这里拦住，一个都不能漏过去。</summary>
    public string Full(string path)
    {
        if (path.Length == 0) return root;
        if (hasWindowsRules && WindowsNames.Problem(path) is { } problem) throw new Trouble(TroubleCode.InvalidName, problem);
        return Locate(Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar)));
    }

    private static string Called(string path) => $"“{Paths.Name(path)}”";

    // 看

    public Listing List()
    {
        var (listing, folders) = (new Listing(), new Stack<string>([""]));
        while (folders.TryPop(out var folder))
        {
            try
            {
                foreach (var info in new DirectoryInfo(Full(folder)).EnumerateFileSystemInfos("*", Everything)) See(info, Paths.Join(folder, info.Name));
            }
            // 最外面都看不到，说明整个文件夹这会儿够不着。
            catch (Exception error) when (folder.Length == 0 && error is not Trouble)
            {
                throw Trouble.Of(error, "这个文件夹");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or Trouble)
            {
                listing.Unseen.Add(folder);
            }
        }
        return listing;

        void See(FileSystemInfo info, string path)
        {
            if (info.Name.StartsWith(Draft, StringComparison.Ordinal)) Sweep(info);
            if (Skipped.Hides(info.Name) || !info.Exists || Disk.IsLink(info)) return;
            if (Disk.IsFolder(info)) folders.Push(path);
            else if (info is FileInfo file) listing.Items.Add(Describe(path, file));
        }
    }

    /// <summary>写到一半被关掉留下的，放了一天的就清掉。</summary>
    private static void Sweep(FileSystemInfo info)
    {
        if (DateTime.UtcNow - info.LastWriteTimeUtc > TimeSpan.FromDays(1)) Disk.Drop(info.FullName);
    }

    /// <summary>加进来之前看一眼最外面，看不到就抛。</summary>
    public void Peek()
    {
        try
        {
            _ = Directory.EnumerateFileSystemEntries(root).Any();
        }
        catch (Exception error)
        {
            throw Trouble.Of(error, "这个文件夹");
        }
    }

    /// <summary>那里的一个文件，没有就是空的。Windows 上大小写不同的也算有。</summary>
    public Item? Find(string path)
    {
        try
        {
            return Disk.Look(Full(path)) is { } info && !Disk.IsFolder(info) && !Disk.IsLink(info) ? Describe(path, info) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw Trouble.Of(error, Called(path));
        }
    }

    /// <summary>
    /// 磁盘上真的有，而且就叫这个名字，大小写也一样。改名只改了大小写的，用 <see cref="Find"/> 分不出来。
    /// </summary>
    public bool Has(string path)
    {
        if (Find(path) is null) return false;
        var folder = "";
        foreach (var part in path.Split('/'))
        {
            if (!Directory.EnumerateFileSystemEntries(Full(folder)).Any(entry => Paths.Same(Path.GetFileName(entry), part))) return false;
            folder = Paths.Join(folder, part);
        }
        return true;
    }

    /// <summary>这些位置里有几个已经有东西了。一个文件夹只问一遍，网络盘问起来慢。</summary>
    public int Count(IEnumerable<string> paths) => paths.GroupBy(Paths.Folder, Paths.It).Sum(all =>
    {
        try
        {
            var names = Paths.Set(Directory.EnumerateFileSystemEntries(Full(all.Key)).Select(entry => Path.GetFileName(entry)));
            return all.Count(path => names.Contains(Paths.Name(path)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Trouble)
        {
            return 0;
        }
    });

    private Item Describe(string path, FileInfo info)
    {
        var written = info.LastWriteTimeUtc;
        var stamp = string.Create(CultureInfo.InvariantCulture, $"{info.Length}-{written.Ticks}-{info.CreationTimeUtc.Ticks}");
        return new Item(path, info.Length, stamp, written, Away(info));
    }

    public byte[] Read(string path)
    {
        try
        {
            GuardLinks(path);
            return Disk.Read(Full(path), Called(path));
        }
        catch (Exception error)
        {
            throw Trouble.Of(error, Called(path));
        }
    }

    /// <summary>中间哪一级是链接，就会写到文件夹外面去。</summary>
    private void GuardLinks(string path)
    {
        var at = "";
        foreach (var part in path.Split('/'))
        {
            at = Paths.Join(at, part);
            if (Disk.Look(Full(at)) is { } info && Disk.IsLink(info)) throw new Trouble(TroubleCode.NoPermission, $"“{at}”是个链接，指到别处去了，不跟过去");
        }
    }
}
