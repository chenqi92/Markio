namespace Markio;

/// <summary>
/// 改文件的时候顺手要记的几本账：目录、索引、历史。都在文件写好以后再记，记不上不算没写成。
/// </summary>
internal sealed class Records(string home) : IDisposable
{
    public Shelf Shelf { get; } = new(Path.Combine(home, "catalog.sqlite"));
    public SearchIndex Index { get; } = new(Path.Combine(home, "index.sqlite"));
    public History History { get; } = new(Path.Combine(home, "history.sqlite"));

    public void Dispose()
    {
        Shelf.Dispose();
        Index.Dispose();
        History.Dispose();
    }

    /// <summary>
    /// 刚写好的一个，返回它是哪一篇、哪一版。文档进目录和索引，别的只记大小和时间，打开过的才有编号。
    /// </summary>
    public (DocId? Id, string Version) Note(string path, byte[] data, PlaceId place, DocId? id, Folder folder)
    {
        var item = folder.Find(path) ?? throw new Trouble(TroubleCode.NotFound, $"“{Paths.Name(path)}”刚写好就不见了");
        if (id is { } known && Shelf.PaperOf(known) is not null)
        {
            var version = Digest.Version(data);
            Shelf.Note(item, version, known);
            return (known, version);
        }
        if (!Paths.IsDoc(path))
        {
            Shelf.Put(item, place);
            return (null, "");
        }
        var row = Enshelve(item, data, place, id);
        return (row.Id, row.Hash);
    }

    /// <summary>当成文档记下。</summary>
    public Shelf.Row Enshelve(Folder.Item item, byte[] data, PlaceId place, DocId? id)
    {
        var reading = new Reading(data);
        var row = Shelf.Note(item, reading, place, id);
        Passing.Try(() => Index.Put([new SearchIndex.Entry(row, reading)]));
        return row;
    }

    /// <summary>盖掉之前留一份。</summary>
    /// <param name="always">不管隔了多久都要留。</param>
    public void Keep(byte[] data, DocId id, bool always = false)
    {
        var isSoon = false;
        if (!always) Passing.Try(() => isSoon = History.IsTooSoon(data.Length, id));
        if (!isSoon && Reading.TryDecode(data) is { Text: var text }) Passing.Try(() => History.Keep(text, id, always: always));
    }

    /// <summary>同步时要盖掉的。文字文件没打开过也留。</summary>
    public void Keep(byte[] data, string path, PlaceId place)
    {
        if (Shelf.Find(path, place) is { } row) Keep(data, row.Id);
        else if (FileNode.KindOf(path) == FileKind.Text) Keep(data, Shelf.PaperAt(path, place).Id);
    }

    /// <summary>刚挪好的一个文件，或者整个文件夹。</summary>
    public void Moved(string old, string now, bool isFolder, PlaceId place, Folder folder)
    {
        if (isFolder)
        {
            Shelf.RenameFolder(old, now, folder.List(now), place);
            return;
        }
        if (folder.Find(now) is not { } item) return;
        var (id, isShelved) = (Shelf.IdAt(old, place), Shelf.Find(old, place) is not null);
        Shelf.Rename(old, item, place);
        // 索引里记着名字，要跟着换。文字文件改名成了文档的，从这时起进书架。
        if (Paths.IsDoc(now) && (isShelved || !Paths.IsDoc(old))) Enshelve(item, folder.Read(now), place, id);
    }

    /// <summary>刚从 <paramref name="path"/> 拿走的一个。</summary>
    public void Forget(string path, PlaceId place)
    {
        if (Shelf.Find(path, place) is { } row) Forget(row.Id);
        Shelf.Drop(path, place);
    }

    public void Forget(params IReadOnlyCollection<DocId> ids)
    {
        Shelf.Lose(ids);
        Passing.Try(() => Index.Remove(ids));
    }
}
