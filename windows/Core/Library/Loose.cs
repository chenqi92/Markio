namespace Markio;

/// <summary>直接打开的一个文件：在资源管理器里双击的、从“打开文件”里挑的。</summary>
/// <remarks>不算哪个来源里的，不去看它旁边有什么，也不在旁边留下东西。以前的版本照样留着。</remarks>
internal sealed class Loose(DocId id, string file)
{
    /// <summary>自己是链接的，看它指到哪里，写的时候不会把链接换成文件。</summary>
    private readonly string real = Real(file);

    public DocId Id => id;

    /// <summary>整个路径。</summary>
    public string File => file;
    public string Name => Path.GetFileName(file);

    /// <summary>上次看的时候是哪一版。</summary>
    public string Version { get; set; } = "";

    public bool IsThere => Beside.Find(Path.GetFileName(real)) is not null;

    private Folder Beside => new(Path.GetDirectoryName(real)!);

    private static string Real(string file)
    {
        try
        {
            return new FileInfo(file).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? file;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return file;
        }
    }

    public byte[] Read()
    {
        if (Beside.Find(Path.GetFileName(real)) is { } item) Docs.CheckSize(item.Size);
        return Beside.Read(Path.GetFileName(real));
    }

    /// <summary>先写到旁边再换上去，写到一半断了原来的还在。那里还是 <paramref name="old"/> 才换，空的是文件已经没了。</summary>
    public void Write(byte[] data, byte[]? old)
    {
        if (old is null) Beside.Overwrite(data, Path.GetFileName(real));
        else Beside.Swap(data, Path.GetFileName(real), old);
    }

    /// <summary>旁边的一个文件：文档里引用的图。</summary>
    public string Near(string path) => Path.Combine(Path.GetDirectoryName(file)!, path.Replace('/', Path.DirectorySeparatorChar));

    /// <param name="text">不给就不看里面写着什么：也许是几十兆的日志，不为了问个名字读一遍。</param>
    public DocCard Card(string? text)
    {
        var modified = Beside.Find(Path.GetFileName(real))?.Modified ?? DateTimeOffset.UtcNow;
        // 配置、日志里的井号不是标题。
        if (!Paths.IsDoc(Name)) return new DocCard(id, id, Name, Name, "", modified);
        if (text is null) return new DocCard(id, id, Name, Paths.Stem(Name), "", modified);
        var reading = new Reading(System.Text.Encoding.UTF8.GetBytes(text));
        return new DocCard(id, id, Name, reading.Title ?? Paths.Stem(Name), reading.Excerpt, modified, Words: reading.Words);
    }
}
