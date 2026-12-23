using System.Text.Json;
using System.Text.Json.Serialization;

namespace Markio;

/// <summary>没存进去的一篇：盘拔了、满了、不让写。先放在应用自己这里，下次打开它时接着写。</summary>
/// <param name="Base">从哪一版开始写的。磁盘上的后来又变过，靠它合到一起。</param>
/// <param name="Version">那一版的版本号。</param>
public sealed record Rescue(
    [property: JsonPropertyName("id")] DocId Id, [property: JsonPropertyName("place")] PlaceId Place, [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("name")] string Name, [property: JsonPropertyName("text")] string Text, [property: JsonPropertyName("base")] string Base,
    [property: JsonPropertyName("version")] string Version, [property: JsonPropertyName("date")] DateTimeOffset Date)
{
    public static Rescue Of(DocCard card, string text, string origin, string version) => new(card.Id, card.Place, card.Path, card.Name, text, origin, version, DateTimeOffset.UtcNow);
}

/// <summary>全部底稿，一篇一个小文件。</summary>
internal sealed class Rescues(string folder)
{
    private readonly Dictionary<DocId, Rescue> all = Load(folder);
    private readonly Folder drawer = new(folder, hasWindowsRules: false);

    /// <summary>先说的先做完。不然晚写完的旧字会盖掉新的，存进去了、不要了的又会冒出来。</summary>
    private readonly SemaphoreSlim turn = new(1, 1);

    private static Dictionary<DocId, Rescue> Load(string folder)
    {
        var all = new Dictionary<DocId, Rescue>();
        if (!Directory.Exists(folder)) return all;
        foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
        {
            try
            {
                if (JsonSerializer.Deserialize(File.ReadAllBytes(file), Shapes.Default.Rescue) is { } one) all[one.Id] = one;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                // 读不出来的留在那里，别的照样接着用。
            }
        }
        return all;
    }

    /// <summary>最近写的在前。</summary>
    public IReadOnlyList<Rescue> All => [.. all.Values.OrderByDescending(one => one.Date).ThenBy(one => one.Path, Paths.Sorting)];

    public Rescue? Find(DocId id) => all.GetValueOrDefault(id);

    private static string Name(DocId id) => $"{id}.json";

    /// <summary>落到盘上才算留下了。返回和上次留的是不是不一样。</summary>
    public async Task<bool> Keep(Rescue one)
    {
        await turn.WaitAsync();
        try
        {
            if (Find(one.Id) is { } last && last.Text == one.Text && last.Version == one.Version) return false;
            var data = JsonSerializer.SerializeToUtf8Bytes(one, Shapes.Default.Rescue);
            await drawer.Run(it => it.Overwrite(data, Name(one.Id)));
            all[one.Id] = one;
            return true;
        }
        finally
        {
            turn.Release();
        }
    }

    /// <summary>存进去了，或者不要了。</summary>
    public async Task<Rescue?> Drop(DocId id)
    {
        await turn.WaitAsync();
        try
        {
            if (!all.Remove(id, out var old)) return null;
            await Task.Run(() => Erase(Path.Combine(folder, Name(id))));
            return old;
        }
        finally
        {
            turn.Release();
        }
    }

    /// <summary>杀毒软件正看着它的，等一等再删。这一次漏掉了，下次打开应用又会拿这些旧字来合。</summary>
    private static void Erase(string file)
    {
        try
        {
            Disk.Delete(file, "底稿");
        }
        catch (Exception error) when (error is Trouble or IOException or UnauthorizedAccessException)
        {
            // 真删不掉也只是多合一遍，字都在。
        }
    }
}
