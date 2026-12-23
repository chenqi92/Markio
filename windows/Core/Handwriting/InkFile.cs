using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Markio.Design;

namespace Markio.Handwriting;

/// <summary><paramref name="Code"/> 是几端共用的叫法，<paramref name="Paint"/> 是写进 SVG 里的颜色。</summary>
public sealed record Pen(string Code, string Paint, Use Use)
{
    public static readonly Pen Ink = new("ink", "var(--ink)", Use.Ink);
    public static readonly Pen Marker = new("marker", "#f2c94c", Use.Mark);
    public static readonly Pen Red = new("red", "#c23b2a", Use.Need);

    public static Pen Of(string? code) => code switch { "marker" => Marker, "red" => Red, _ => Ink };
}

/// <summary>
/// 笔画上的一点。<paramref name="Time"/> 是从落笔算起的秒数，<paramref name="Width"/> 是笔画在这里多宽。
/// 后面几个这里用不上，原样带着，回到 iPad 上还是原来那支笔写的样子。
/// </summary>
public readonly record struct InkPoint(
    double X, double Y, double Time, double Width, double Height, double Opacity = 1, double Force = 1, double Azimuth = 0, double Altitude = 1.571)
{
    public double Radius => Math.Max(0.3, Math.Min(Width, Height) / 2);
}

public sealed class InkStroke(Pen pen, IReadOnlyList<InkPoint> points)
{
    private Outline? outline;

    public Pen Pen => pen;
    public IReadOnlyList<InkPoint> Points => points;

    /// <summary>画到屏幕上和写进 SVG 用同一份外形。</summary>
    public Outline Outline => outline ??= InkOutline.Of(points);
}

/// <summary>
/// 一张手写。文件是普通的 SVG，别的软件里也看得到；笔画的采样点存在里面，拿回来还能接着写。格式几端一样。
/// </summary>
/// <param name="text">认出来的字，搜得到这一张。</param>
public sealed class InkFile(double width, double height, IReadOnlyList<InkStroke> strokes, string? text = null)
{
    private const string Open = "<metadata id=\"markio-ink\">";
    private const string Close = "</metadata>";

    public double Width => width;
    public double Height => height;
    public IReadOnlyList<InkStroke> Strokes => strokes;
    public string? Text => text;

    /// <summary>从纸的哪里开始有字。上面空着的不放进正文，坐标不变，再打开时还在原来的位置。</summary>
    public double Top { get; } = Math.Max(0, strokes.SelectMany(it => it.Points).Select(it => it.Y - it.Width / 2).DefaultIfEmpty(16).Min() - 16);

    /// <summary>荧光笔压在字下面，先画。</summary>
    public IEnumerable<InkStroke> Drawn => strokes.OrderBy(it => it.Pen == Pen.Marker ? 0 : 1);

    public byte[] Svg()
    {
        var (w, h) = (InkOutline.Number(width), InkOutline.Number(height - Top));
        var lines = new List<string> { $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 {InkOutline.Number(Top)} {w} {h}\" width=\"{w}\" height=\"{h}\">" };
        if (text is not null) lines.Add($"<desc>{text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")}</desc>");
        lines.Add(Open + Convert.ToBase64String(Encoding.UTF8.GetBytes(Json())) + Close);
        lines.Add("<style>:root{--ink:#1b1b1b}@media(prefers-color-scheme:dark){:root{--ink:#eee}}</style>");
        foreach (var stroke in Drawn)
        {
            var opacity = stroke.Pen == Pen.Marker ? " fill-opacity=\".55\"" : "";
            lines.Add($"<path d=\"{InkOutline.Svg(stroke.Outline)}\" fill=\"{stroke.Pen.Paint}\"{opacity}/>");
        }
        lines.Add("</svg>\n");
        return Encoding.UTF8.GetBytes(string.Join('\n', lines));
    }

    private string Json()
    {
        static double Short(double value) => Math.Round(value * 1000) / 1000;
        var data = new JsonObject { ["width"] = width, ["height"] = height };
        if (text is not null) data["text"] = text;
        data["strokes"] = new JsonArray([.. strokes.Select(stroke => new JsonObject
        {
            ["pen"] = stroke.Pen.Code,
            ["values"] = new JsonArray([.. stroke.Points
                .SelectMany(p => (double[])[p.X, p.Y, p.Time, p.Width, p.Height, p.Opacity, p.Force, p.Azimuth, p.Altitude]).Select(it => (JsonNode)Short(it))]),
        })]);
        return data.ToJsonString();
    }

    /// <summary>不是自己写的 SVG 返回空的。</summary>
    public static InkFile? Parse(byte[] svg)
    {
        var words = Encoding.UTF8.GetString(svg);
        if (words.IndexOf(Open, StringComparison.Ordinal) is not (>= 0 and var open)) return null;
        var from = open + Open.Length;
        if (words.IndexOf(Close, from, StringComparison.Ordinal) is not (>= 0 and var to)) return null;
        try
        {
            using var data = JsonDocument.Parse(Convert.FromBase64String(words[from..to]));
            return Read(data.RootElement);
        }
        catch (Exception error) when (error is JsonException or FormatException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    private static InkFile? Read(JsonElement data)
    {
        var (width, height) = (data.GetProperty("width").GetDouble(), data.GetProperty("height").GetDouble());
        if (width <= 0 || height <= 0) return null;
        var strokes = data.GetProperty("strokes").EnumerateArray().Select(stroke =>
        {
            var v = stroke.GetProperty("values").EnumerateArray().Select(it => it.GetDouble()).ToArray();
            return new InkStroke(Pen.Of(stroke.GetProperty("pen").GetString()), [.. Enumerable.Range(0, v.Length / 9).Select(at =>
                new InkPoint(v[at * 9], v[at * 9 + 1], v[at * 9 + 2], v[at * 9 + 3], v[at * 9 + 4], v[at * 9 + 5], v[at * 9 + 6], v[at * 9 + 7], v[at * 9 + 8]))]);
        });
        return new InkFile(width, height, [.. strokes], data.TryGetProperty("text", out var text) && text.GetString() is { Length: > 0 } words ? words : null);
    }
}
