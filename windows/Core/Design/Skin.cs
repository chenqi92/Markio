using System.Text.Json;

namespace Markio.Design;

/// <summary>颜色只按用途叫，不按色相叫。名字和 <c>design/themes</c> 里的键对应，首字母小写。</summary>
public enum Use
{
    Desk, Bar, BarInk, BarInk2, Side, SideInk, SideInk2, SideLine, SideWash, SideWashInk,
    List, Page, Raised, Sunk, Ink, Ink2, Ink3, Heading, Line, Edge, Rule,
    Accent, OnAccent, Link, Wash, WashInk, Mark, Sel, Syn, Need, OnNeed, NeedWash, Lamp, Ok, Bad,
    CoverPaper, CoverInk, K1, K2, K3, K4, K5,
}

public enum Voice { Text, Heading, Ui, Mono }

/// <summary>一套主题。数据来自 <c>design/themes</c>，各平台读同一份，这里只负责解开。</summary>
/// <remarks>代码里不许出现某套主题的名字：组件只认位置和取值，加一套主题不用改代码。</remarks>
public sealed class Skin
{
    /// <summary>第一次打开用的那一套。</summary>
    public const string First = "native";

    private readonly Tone[] light, dark, covers, coversDark;
    private readonly Dictionary<Voice, string[]> fonts;

    public string Id { get; }
    public string Name { get; }
    public int Order { get; }
    public Metrics Type { get; }
    public Slots Slot { get; }

    /// <summary>圆角：小的给按钮、行，大的给成片的底。</summary>
    public double Radius { get; }
    public double RadiusLarge { get; }
    public double Line { get; }

    /// <summary>字多大、行多宽。</summary>
    public sealed record Metrics(double Size, double Leading, double Measure, int HeadingWeight, double TitleSize, double Tracking, double RowSize);

    /// <summary>每个位置用哪种画法。</summary>
    public sealed record Slots(string Surface, string Title, string Quote, string Link, string Table, string Cover, string Digits);

    private Skin(JsonElement data)
    {
        Id = Text(data, "id");
        Name = Text(data, "name");
        Order = data.GetProperty("order").GetInt32();
        var type = data.GetProperty("type");
        double Number(string key) => type.GetProperty(key).GetDouble();
        Type = new Metrics(Number("size"), Number("leading"), Number("measure"), (int)Number("headingWeight"), Number("titleSize"), Number("tracking"), Number("rowSize"));
        var slots = data.GetProperty("slots");
        Slot = new Slots(
            Text(slots, "surface"), Text(slots, "title"), Text(slots, "quote"), Text(slots, "link"), Text(slots, "table"), Text(slots, "cover"), Text(slots, "digits"));
        Radius = data.GetProperty("shape").GetProperty("radius").GetDouble();
        RadiusLarge = data.GetProperty("shape").GetProperty("radiusLarge").GetDouble();
        Line = data.GetProperty("chrome").GetProperty("line").GetDouble();
        var families = data.GetProperty("fonts");
        fonts = Enum.GetValues<Voice>().ToDictionary(it => it, it => Strings(families, it.ToString().ToLowerInvariant()));
        light = Palette(data.GetProperty("light"));
        dark = Palette(data.GetProperty("dark"));
        covers = [.. Strings(data, "covers").Select(Tone.Hex)];
        coversDark = [.. Strings(data, "coversDark").Select(Tone.Hex)];
    }

    public static Skin Parse(string text)
    {
        using var data = JsonDocument.Parse(text);
        return new Skin(data.RootElement);
    }

    /// <summary>候选的字体，前面的优先。最后一个是通用的类别。</summary>
    public IReadOnlyList<string> Fonts(Voice voice) => fonts[voice];

    public Tone Color(Use use, bool isDark) => (isDark ? dark : light)[(int)use];

    /// <summary>第几个文集用哪种封皮颜色。</summary>
    public Tone Cover(int index, bool isDark) => (isDark ? coversDark : covers) is var all ? all[index % all.Length] : default;

    private static Tone[] Palette(JsonElement data) =>
        [.. Enum.GetNames<Use>().Select(it => Tone.Hex(data.TryGetProperty(char.ToLowerInvariant(it[0]) + it[1..], out var value) ? value.GetString() : null))];

    private static string Text(JsonElement data, string key) => data.GetProperty(key).GetString()!;

    private static string[] Strings(JsonElement data, string key) => [.. data.GetProperty(key).EnumerateArray().Select(it => it.GetString()!)];
}

/// <summary>眼下用的主题和明暗。</summary>
public sealed record Look(Skin Skin, bool IsDark)
{
    public Tone this[Use use] => Skin.Color(use, IsDark);

    public Tone Cover(int index) => Skin.Cover(index, IsDark);
}
