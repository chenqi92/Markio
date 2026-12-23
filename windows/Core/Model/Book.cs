namespace Markio;

/// <summary>书架上的一本：来源里最外层的一个文件夹。没放进文件夹的那些，合成一本，用来源的名字。</summary>
/// <param name="Color">用第几种封皮颜色。定下来就不变，加了新的也不会让别的跟着换颜色。</param>
public sealed record Book(string Id, PlaceId Place, string Folder, string Name, int Count, int Color)
{
    /// <summary>封面上的大字。</summary>
    public string Glyph => Name.EnumerateRunes().FirstOrDefault(System.Text.Rune.IsLetterOrDigit) is { Value: > 0 } letter ? letter.ToString() : "记";

    /// <summary>印在封面上分几行。几行差不多长，“帮助中心”分成两个两个，不把最后一个字单独留下。</summary>
    /// <param name="room">一行放得下几个汉字。</param>
    public string Lines(double room)
    {
        // 汉字一个一个断，西文整个词断。
        const char Wide = '\u2E80';
        var words = new List<string>();
        foreach (var letter in Name)
        {
            if (words.Count > 0 && letter < Wide && words[^1][^1] is var end && end < Wide && end != ' ') words[^1] += letter;
            else words.Add(letter.ToString());
        }
        List<string> Wrap(double room)
        {
            var (lines, used) = (new List<string> { "" }, 0.0);
            foreach (var word in words)
            {
                var width = word.Sum(it => it < Wide ? 0.6 : 1);
                if (used > 0 && used + width > room + 0.001) { lines.Add(""); used = 0; }
                lines[^1] += word;
                used += width;
            }
            return [.. lines.Select(it => it.Trim())];
        }
        var best = Wrap(room);
        if (best.Count == 1) return Name;
        for (var narrower = room - 0.25; narrower >= 1 && Wrap(narrower) is var next && next.Count == best.Count; narrower -= 0.25) best = next;
        return string.Join("\n", best);
    }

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
