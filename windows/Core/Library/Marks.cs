using System.Text.Json;
using System.Text.Json.Serialization;
using Markio.Text;

namespace Markio;

/// <summary>收藏的一个文件或文件夹。</summary>
/// <param name="Doc">文件有编号，在别处改了名也找得到。文件夹没有。</param>
public sealed record Star(
    [property: JsonPropertyName("place")] PlaceId Place, [property: JsonPropertyName("path")] string Path, [property: JsonPropertyName("isFolder")] bool IsFolder,
    [property: JsonPropertyName("doc")] DocId? Doc = null)
{
    /// <summary>和树里显示的一样。</summary>
    [JsonIgnore] public string Name => IsFolder ? Paths.Name(Path) : FileNode.ShownName(Path);
}

/// <summary>最近打开过的一个，来源里的和直接打开的都算。</summary>
/// <param name="Place">直接打开的文件没有。</param>
/// <param name="Path">在来源里的位置，直接打开的是整个路径。</param>
public sealed record Recent(DocId Id, PlaceId? Place, string Path, string Name, DateTimeOffset Date);

/// <summary>收藏和最近打开，各存一个小文件。先写在旁边再换名，写到一半断了还是上次的。只在 <see cref="Lane"/> 上动。</summary>
internal sealed class Marks
{
    /// <summary>最近打开过的一个。来源里的 <c>Path</c> 是在它里面的位置，直接打开的是整个路径。</summary>
    public sealed record Visited(
        [property: JsonPropertyName("id")] DocId Id, [property: JsonPropertyName("place")] PlaceId? Place, [property: JsonPropertyName("path")] string Path,
        [property: JsonPropertyName("date")] DateTimeOffset Date);

    /// <summary>两种各记这么多。</summary>
    public const int Most = 50;

    private readonly string home;

    /// <summary>先收藏的在前。</summary>
    public List<Star> Stars { get; private set; }

    /// <summary>新的在前。</summary>
    public List<Visited> Entries { get; private set; }

    public Marks(string home)
    {
        this.home = home;
        Stars = Read("stars", Shapes.Default.ListStar);
        Entries = Read("recents", Shapes.Default.ListVisited);
    }

    private List<T> Read<T>(string name, System.Text.Json.Serialization.Metadata.JsonTypeInfo<List<T>> shape)
    {
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllBytes(Path.Combine(home, $"{name}.json")), shape) ?? [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    /// <summary>记不下来也不耽误用，下次照旧。</summary>
    private void Write(byte[] data, string name)
    {
        try
        {
            new Folder(home, hasWindowsRules: false).Overwrite(data, $"{name}.json");
        }
        catch (Trouble)
        {
        }
    }

    public void SetStars(List<Star> stars)
    {
        Stars = stars;
        Write(JsonSerializer.SerializeToUtf8Bytes(stars, Shapes.Default.ListStar), "stars");
    }

    public void SetEntries(List<Visited> entries)
    {
        Entries = entries;
        Write(JsonSerializer.SerializeToUtf8Bytes(entries, Shapes.Default.ListVisited), "recents");
    }

    public void Visit(DocId id, PlaceId? place, string path)
    {
        var (inside, loose) = (0, 0);
        SetEntries([.. Entries.Where(one => one.Id != id).Prepend(new Visited(id, place, path, DateTimeOffset.UtcNow)).Where(one => (one.Place is null ? ++loose : ++inside) <= Most)]);
    }

    /// <summary>应用里挪了一个文件或文件夹，记着的位置跟上。</summary>
    public void Follow(string old, string now, PlaceId place)
    {
        if (Stars.Exists(one => one.Place == place)) SetStars(Stars.ConvertAll(one => one.Place == place ? one with { Path = Links.Moved(one.Path, old, now) } : one));
        if (Entries.Exists(one => one.Place == place)) SetEntries(Entries.ConvertAll(one => one.Place == place ? one with { Path = Links.Moved(one.Path, old, now) } : one));
    }
}
