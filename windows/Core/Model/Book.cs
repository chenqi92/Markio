namespace Markio;

/// <summary>书架上的一本：来源里最外层的一个文件夹。没放进文件夹的那些，合成一本，用来源的名字。</summary>
/// <param name="Color">用第几种封皮颜色。定下来就不变，加了新的也不会让别的跟着换颜色。</param>
public sealed record Book(string Id, PlaceId Place, string Folder, string Name, int Count, int Color)
{
    /// <summary>封面上的大字。</summary>
    public string Glyph => Name.EnumerateRunes().FirstOrDefault(System.Text.Rune.IsLetterOrDigit) is { Value: > 0 } letter ? letter.ToString() : "记";

    public static string Of(DocCard card) => $"{card.Place}/{Top(card)}";

    private static string Top(DocCard card) => card.Path.IndexOf('/') is >= 0 and var at ? card.Path[..at] : "";

    /// <summary>常写的排在前面。</summary>
    public static IReadOnlyList<Book> Sort(IReadOnlyList<DocCard> docs, IReadOnlyList<Place> places, IMemory memory)
    {
        var groups = docs.GroupBy(Of).Select(it => (Id: it.Key, Cards: it.ToList())).ToList();
        var colors = Colors(groups.Select(it => it.Id), memory);
        return [.. groups.Select(group =>
        {
            var (first, folder) = (group.Cards[0], Top(group.Cards[0]));
            var name = folder.Length > 0 ? folder : places.FirstOrDefault(it => it.Id == first.Place)?.Name ?? "随手记";
            return new Book(group.Id, first.Place, folder, name, group.Cards.Count, colors[group.Id]);
        })];
    }

    private static IReadOnlyDictionary<string, int> Colors(IEnumerable<string> ids, IMemory memory)
    {
        var known = memory.BookColors;
        var fresh = ids.Where(it => !known.ContainsKey(it)).ToList();
        if (fresh.Count == 0) return known;
        var next = known.Count == 0 ? 0 : known.Values.Max() + 1;
        var all = new Dictionary<string, int>(known);
        foreach (var id in fresh) all[id] = next++;
        memory.BookColors = all;
        return all;
    }
}
