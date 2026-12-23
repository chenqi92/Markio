using System.Text.Json;

namespace Markio.Design;

/// <summary>八种封面的画法。路径是数据，和主题放在一起，各平台画出来一个样；颜色在画的时候才定。</summary>
public sealed class CoverArt
{
    public const double Width = 150;
    public const double Height = 204;

    /// <summary>解开了的一笔，画很多次只解一次。</summary>
    public sealed record Mark(
        Outline Path, Outline? Clip, bool IsEvenOdd, string? Fill, double FillAlpha, string? Stroke, double StrokeAlpha, double Thickness, bool IsRound)
    {
        /// <summary>四角压暗，中间保持原色，不是一种颜色。</summary>
        public bool IsBurn => Fill == "burn";
    }

    private readonly Dictionary<string, string[]> styles;
    private readonly Dictionary<(string, int), IReadOnlyList<Mark>> opened = [];

    public CoverArt(string text)
    {
        using var data = JsonDocument.Parse(text);
        styles = data.RootElement.GetProperty("styles").EnumerateObject()
            .ToDictionary(it => it.Name, it => it.Value.EnumerateArray().Select(one => one.GetRawText()).ToArray());
    }

    /// <summary>同一本书每次画出来都一样，相邻的几本不重样。</summary>
    public IReadOnlyList<Mark> Marks(string style, int index)
    {
        if (!styles.TryGetValue(style, out var variants)) return [];
        var at = index % variants.Length;
        if (opened.TryGetValue((style, at), out var known)) return known;
        using var data = JsonDocument.Parse(variants[at]);
        return opened[(style, at)] = [.. data.RootElement.EnumerateArray().Select(Open)];
    }

    /// <summary>数据里写的颜色名换成真的颜色。<paramref name="color"/> 是这本书的颜色。</summary>
    public static Tone Paint(string name, Tone color, Look look) => name switch
    {
        "c" => color,
        "paper" => look[Use.CoverPaper],
        "ink" => look[Use.CoverInk],
        "lamp" => look[Use.Lamp],
        "glaze" => look[Use.CoverPaper].Mixed(color, 0.38),
        "paperLight" => look[Use.CoverPaper].Mixed(Tone.White, 0.22),
        _ => Tone.Hex(name),
    };

    private static Mark Open(JsonElement data)
    {
        string? Text(string key) => data.TryGetProperty(key, out var value) ? value.GetString() : null;
        double Number(string key) => data.TryGetProperty(key, out var value) ? value.GetDouble() : 1;
        bool Flag(string key) => data.TryGetProperty(key, out var value) && value.GetBoolean();
        return new Mark(
            Outline.Parse(Text("d")!), Text("clip") is { } clip ? Outline.Parse(clip) : null, Flag("evenOdd"),
            Text("fill"), Number("fillAlpha"), Text("stroke"), Number("strokeAlpha"), Number("width"), Flag("round"));
    }
}
