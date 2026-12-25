using Markio.Text;

namespace Markio;

/// <summary>写、挪、删。同一处一次只有一个在写。</summary>
internal sealed partial class Folder
{
    /// <summary>先写到旁边再换上去。返回换下来的那一份。</summary>
    /// <param name="version">那里现在该是哪一版，空的是还没有东西。不是就抛 <see cref="Changed"/>。</param>
    public byte[]? Write(byte[] data, string path, string? version) => Change(path, file =>
    {
        var now = Contents(file, path);
        if (version is null && Twin(path) is { } twin) throw new Changed(TryRead(twin));
        if (version is null ? now is not null : now is null || Digest.Version(now) != version) throw new Changed(now);
        Put(data, file, now, path);
        return now;
    });

    /// <summary>
    /// 那里还是刚读到的 <paramref name="old"/> 才换。大文件一个字节一个字节地比，比再算一遍是哪一版快。
    /// </summary>
    public void Swap(byte[] data, string path, byte[] old) => Change(path, file =>
    {
        var now = Contents(file, path);
        if (now is null || !now.AsSpan().SequenceEqual(old)) throw new Changed(now);
        Put(data, file, now, path);
        return true;
    });

    /// <summary>不管原来有没有，直接换。</summary>
    public byte[]? Overwrite(byte[] data, string path) => Change(path, file =>
    {
        var now = Contents(file, path);
        Put(data, file, now, path);
        return now;
    });

    private static void Put(byte[] data, string file, byte[]? now, string path)
    {
        if (now is not null && now.AsSpan().SequenceEqual(data)) return;
        Disk.MakeFolder(file);
        var draft = Path.Combine(Path.GetDirectoryName(file)!, Draft + Guid.NewGuid().ToString("N"));
        try
        {
            Disk.Create(draft, data);
            if (now is not null) Disk.Replace(draft, file, Called(path));
            else if (!Disk.Place(draft, file, Called(path))) throw new Changed(TryReadFile(file));
        }
        finally
        {
            Disk.Drop(draft);
        }
    }

    /// <summary>只差重音字母拼法的另一个文件。磁盘会当成两个，别的设备上却放不下两个。</summary>
    private string? Twin(string path)
    {
        foreach (var other in (string[])[path.Normalize(System.Text.NormalizationForm.FormC), path.Normalize(System.Text.NormalizationForm.FormD)])
        {
            if (other != path && Disk.Look(Full(other)) is not null) return other;
        }
        return null;
    }

    /// <summary>名字撞了就往后编号，返回最后用的那个。</summary>
    public string Add(byte[] data, string path)
    {
        foreach (var name in Paths.Numbered(path))
        {
            if (Reserved(name)) continue;
            try
            {
                Write(data, name, version: null);
                return name;
            }
            catch (Changed)
            {
            }
        }
        throw new Trouble(TroubleCode.Exists, $"“{path}”放不进去");
    }

    /// <summary><paramref name="to"/> 已经有东西就不动。只改大小写的不算撞名。</summary>
    /// <param name="isForced">对面自己挪过去的，那里没取的那一个已经不在了。</param>
    public void Move(string from, string to, bool isForced = false) => Change(to, file =>
    {
        GuardLinks(from);
        if (!isForced && Reserved(to)) throw new Changed(null);
        var old = Full(from);
        if (Disk.Look(old) is null) throw new Trouble(TroubleCode.NotFound, $"{Called(from)}不在了");
        Disk.MakeFolder(file);
        if (Disk.Look(file) is not null)
        {
            // 磁盘不分大小写，看到的就是要改名的那一个。
            var isItself = from != to && from.Equals(to, StringComparison.OrdinalIgnoreCase) && !Has(to);
            if (!isItself) throw new Changed(null);
            var goal = Path.Combine(Path.GetDirectoryName(file)!, Paths.Name(to));
            Busy.Wait(Called(from), () => File.Move(old, goal));
            return true;
        }
        if (Twin(to) is { } twin && twin != from || !Disk.Place(old, file, Called(from))) throw new Changed(null);
        return true;
    });

    /// <summary>建一个文件夹，上面几层没有的一起建。那里已经有东西就不动。</summary>
    public void MakeFolder(string path) => Change(path, file =>
    {
        if (IsTaken(path) || Reserved(path)) throw new Changed(null);
        Directory.CreateDirectory(file);
        return true;
    });

    /// <summary>整个文件夹挪过去，那里已经有东西就不动。只改大小写的不算。</summary>
    public void MoveFolder(string from, string to) => Change(to, _ =>
    {
        GuardLinks(from);
        if (!IsFolder(from)) throw new Trouble(TroubleCode.NotFound, $"{Called(from)}不在了");
        var goal = Path.Combine(Full(Paths.Folder(to)), Paths.Name(to));
        if (IsTaken(to, from))
        {
            // 那里要是有个空文件夹，正好换掉。
            if (!IsFolder(to) || Names(to).Count > 0) throw new Changed(null);
            Directory.Delete(Full(to));
        }
        Disk.MakeFolder(goal);
        Busy.Wait(Called(from), () => Directory.Move(Full(from), goal));
        return true;
    });

    /// <summary>真的删掉。只给内容别处已经有了的用，对不上就不删。</summary>
    public void Remove(string path, string version) => Change(path, file =>
    {
        if (Contents(file, path) is not { } now) return false;
        if (Digest.Version(now) != version) throw new Changed(now);
        Disk.Delete(file, Called(path));
        return true;
    });

    /// <summary>里面的刚被拿走。空了的文件夹一级一级往上收掉，还有东西的不动。</summary>
    public void Tidy(string folder)
    {
        lock (writing)
        {
            for (var at = folder; at.Length > 0 && Drop(at); at = Paths.Folder(at))
            {
            }
        }
    }

    /// <summary>连里面的空文件夹一起收掉。</summary>
    public void Sweep(string folder)
    {
        lock (writing)
        {
            foreach (var name in Names(folder))
            {
                if (IsFolder(Paths.Join(folder, name))) Sweep(Paths.Join(folder, name));
            }
            Drop(folder);
        }
    }

    /// <summary>空的才删得掉：看不清里面有什么的时候，系统也不会让删。</summary>
    private bool Drop(string path)
    {
        try
        {
            var it = new DirectoryInfo(Full(path));
            var rest = it.EnumerateFileSystemInfos("*", Everything).ToList();
            if (rest.Exists(info => Disk.IsFolder(info) || Disk.IsLink(info) || !Skipped.IsLitter(info.Name))) return false;
            foreach (var info in rest)
            {
                info.Attributes = FileAttributes.Normal;
                info.Delete();
            }
            // 换过图标的文件夹带着只读的记号，不去掉删不了。
            if (it.Attributes.HasFlag(FileAttributes.ReadOnly)) it.Attributes &= ~FileAttributes.ReadOnly;
            it.Delete();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Trouble)
        {
            // 收不掉就留着，多一个空文件夹不碍事。
            return false;
        }
    }

    // 底下的几步

    private T Change<T>(string path, Func<string, T> work)
    {
        lock (writing)
        {
            try
            {
                GuardLinks(path);
                return work(Full(path));
            }
            catch (Exception error) when (error is not Changed)
            {
                throw Trouble.Of(error, Called(path));
            }
        }
    }

    private static byte[]? Contents(string file, string path)
    {
        if (Disk.Look(file) is not { } info) return null;
        return Disk.IsFolder(info) ? throw new Trouble(TroubleCode.Exists, $"{Called(path)}是个文件夹") : Disk.Read(file, Called(path));
    }

    private byte[]? TryRead(string path) => TryReadFile(Full(path));

    private static byte[]? TryReadFile(string file)
    {
        try
        {
            return File.ReadAllBytes(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
