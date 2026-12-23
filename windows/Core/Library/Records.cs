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

    /// <summary>刚写好的一篇。</summary>
    public Shelf.Row Note(string path, byte[] data, PlaceId place, DocId? id, Folder folder)
    {
        var item = folder.Find(path) ?? throw new Trouble(TroubleCode.NotFound, $"“{Paths.Name(path)}”刚写好就不见了");
        var reading = new Reading(data);
        var row = Shelf.Note(item, reading, place, id);
        Passing.Try(() => Index.Put([new SearchIndex.Entry(row, reading)]));
        return row;
    }

    /// <summary>盖掉之前留一份。</summary>
    public void Keep(byte[] data, DocId id)
    {
        if (Reading.TryDecode(data) is { Text: var text }) Passing.Try(() => History.Keep(text, id));
    }

    public void Keep(byte[] data, string path, PlaceId place)
    {
        if (Shelf.Find(path, place) is { } row) Keep(data, row.Id);
    }

    public void Forget(DocId id)
    {
        Shelf.Lose([id]);
        Passing.Try(() => Index.Remove([id]));
    }
}
