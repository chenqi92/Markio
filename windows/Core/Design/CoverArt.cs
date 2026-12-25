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

    public IReadOnlyCollection<string> Styles => styles.Keys;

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

/// <summary>按封面矢量路径数据求书名落点处的真实底色，并把书名墨色调到对比度不低于 4.5（完全按数据算，不看主题名）。</summary>
public static class CoverContrast
{
    public const double LeastRatio = 4.5;

    /// <summary>每种封面画法印书名的中心位置（按 150×204 封面坐标）及首选语义色。</summary>
    public static (Outline.Dot Spot, Use Preferred) TitleLayout(string style) => style switch
    {
        "thread" => (new Outline.Dot(30, 80), Use.CoverInk),
        "exercise" => (new Outline.Dot(75, 70), Use.CoverInk),
        "glaze" => (new Outline.Dot(75, 182), Use.CoverInk),
        "photogram" => (new Outline.Dot(60, 190), Use.CoverPaper),
        "plate" => (new Outline.Dot(60, 170), Use.CoverInk),
        "cloth" => (new Outline.Dot(60, 45), Use.CoverPaper),
        "block" => (new Outline.Dot(60, 175), Use.CoverInk),
        _ => (new Outline.Dot(60, 175), Use.CoverInk),
    };

    /// <summary>算出这本书在 <paramref name="style"/> 画法下的（书名墨色，书名底色）。</summary>
    public static (Tone Ink, Tone Ground) TitlePair(CoverArt art, Look look, string style, int index)
    {
        var (spot, preferred) = TitleLayout(style);
        var color = look.Cover(index);
        var ground = Ground(art.Marks(style, index), spot, color, look);
        return (Readable(look[preferred], ground, look, color), ground);
    }

    public static Tone TitleInk(IReadOnlyList<CoverArt.Mark> marks, Outline.Dot spot, Use preferred, Tone bookColor, Look look)
    {
        var ground = Ground(marks, spot, bookColor, look);
        return Readable(look[preferred], ground, look, bookColor);
    }

    /// <summary>在 <paramref name="marks"/> 叠画顺序下，算出 <paramref name="spot"/> 这一点合成后的实底颜色。</summary>
    public static Tone Ground(IReadOnlyList<CoverArt.Mark> marks, Outline.Dot spot, Tone bookColor, Look look)
    {
        var canvas = look[Use.Page];
        foreach (var mark in marks)
        {
            if (mark.Clip is { } clip && !Contains(clip, spot, isEvenOdd: false)) continue;
            if (mark.IsBurn)
            {
                if (!Contains(mark.Path, spot, mark.IsEvenOdd)) continue;
                var distance = Math.Sqrt(Math.Pow(spot.X - 75, 2) + Math.Pow(spot.Y - 92, 2)) / 143.0;
                if (distance > 0.62)
                {
                    var share = Math.Clamp((distance - 0.62) / (1.0 - 0.62), 0, 1) * 0.26;
                    canvas = Blend(canvas, Tone.Black, share);
                }
            }
            else if (mark.Fill is { } fill && mark.FillAlpha > 0 && Contains(mark.Path, spot, mark.IsEvenOdd))
            {
                var top = CoverArt.Paint(fill, bookColor, look);
                canvas = Blend(canvas, top, Math.Clamp(mark.FillAlpha * (top.A / 255.0), 0, 1));
            }
            if (mark.Stroke is { } stroke && mark.StrokeAlpha > 0 && mark.Thickness >= 2 && NearStroke(mark.Path, spot, mark.Thickness / 2))
            {
                var top = CoverArt.Paint(stroke, bookColor, look);
                canvas = Blend(canvas, top, Math.Clamp(mark.StrokeAlpha * (top.A / 255.0), 0, 1));
            }
        }
        return canvas;
    }

    /// <summary>在保留色相与明暗倾向的前提下，保证在 <paramref name="ground"/> 上的对比度不低于 <paramref name="least"/>。</summary>
    public static Tone Readable(Tone preferred, Tone ground, Look look, Tone bookColor, double least = LeastRatio)
    {
        if (preferred.Contrast(ground) >= least) return preferred;
        Tone[] candidates = [look[Use.CoverInk], look[Use.CoverPaper], look[Use.Ink], look[Use.Page], bookColor];
        Tone? bestPalette = null;
        var bestContrast = 0.0;
        foreach (var candidate in candidates)
        {
            var ratio = candidate.Contrast(ground);
            if (ratio >= least && ratio > bestContrast) (bestPalette, bestContrast) = (candidate, ratio);
        }
        if (bestPalette is { } chosen) return chosen;

        var pole = Tone.White.Contrast(ground) >= Tone.Black.Contrast(ground) ? Tone.White : Tone.Black;
        var baseTone = pole == Tone.White && preferred.Luminance < ground.Luminance ? look[Use.CoverPaper] : preferred;
        if (baseTone.Contrast(ground) >= least) return baseTone;

        var (low, high, result) = (0.0, 1.0, pole);
        for (var step = 0; step < 20; step++)
        {
            var mid = (low + high) / 2;
            var mixed = Blend(baseTone, pole, mid);
            if (mixed.Contrast(ground) >= least + 0.04)
            {
                result = mixed;
                high = mid;
            }
            else low = mid;
        }
        return result;
    }

    private static Tone Blend(Tone below, Tone above, double alpha) => below.Mixed(above with { A = 255 }, Math.Clamp(alpha, 0, 1)) with { A = 255 };

    private static bool Contains(Outline outline, Outline.Dot point, bool isEvenOdd)
    {
        var winding = 0;
        var crossings = 0;
        foreach (var (from, to) in Segments(outline))
        {
            if (from.Y <= point.Y)
            {
                if (to.Y > point.Y)
                {
                    var cross = (to.X - from.X) * (point.Y - from.Y) - (point.X - from.X) * (to.Y - from.Y);
                    if (cross > 0) winding++;
                    if (from.X + (point.Y - from.Y) / (to.Y - from.Y) * (to.X - from.X) > point.X) crossings++;
                }
            }
            else if (to.Y <= point.Y)
            {
                var cross = (to.X - from.X) * (point.Y - from.Y) - (point.X - from.X) * (to.Y - from.Y);
                if (cross < 0) winding--;
                if (from.X + (point.Y - from.Y) / (to.Y - from.Y) * (to.X - from.X) > point.X) crossings++;
            }
        }
        return isEvenOdd ? (crossings & 1) == 1 : winding != 0;
    }

    private static bool NearStroke(Outline outline, Outline.Dot point, double halfWidth)
    {
        var limit = halfWidth * halfWidth;
        foreach (var (from, to) in Segments(outline, openToo: true))
        {
            var (dx, dy) = (to.X - from.X, to.Y - from.Y);
            var lengthSq = dx * dx + dy * dy;
            var t = lengthSq <= 1e-9 ? 0 : Math.Clamp(((point.X - from.X) * dx + (point.Y - from.Y) * dy) / lengthSq, 0, 1);
            var (px, py) = (from.X + t * dx - point.X, from.Y + t * dy - point.Y);
            if (px * px + py * py <= limit) return true;
        }
        return false;
    }

    private static IEnumerable<(Outline.Dot From, Outline.Dot To)> Segments(Outline outline, bool openToo = false)
    {
        const int slices = 16;
        var (start, now, hasSubpath) = (new Outline.Dot(), new Outline.Dot(), false);
        foreach (var step in outline.Steps)
        {
            switch (step.Kind)
            {
                case Outline.Kind.Move:
                    if (!openToo && hasSubpath && (now.X != start.X || now.Y != start.Y)) yield return (now, start);
                    start = now = step.One;
                    hasSubpath = true;
                    break;
                case Outline.Kind.Line:
                    yield return (now, step.One);
                    now = step.One;
                    break;
                case Outline.Kind.Quad:
                    var previousQuad = now;
                    for (var i = 1; i <= slices; i++)
                    {
                        var t = (double)i / slices;
                        var inv = 1 - t;
                        var next = new Outline.Dot(
                            inv * inv * now.X + 2 * inv * t * step.One.X + t * t * step.Two.X,
                            inv * inv * now.Y + 2 * inv * t * step.One.Y + t * t * step.Two.Y);
                        yield return (previousQuad, next);
                        previousQuad = next;
                    }
                    now = step.Two;
                    break;
                case Outline.Kind.Cubic:
                    var previousCubic = now;
                    for (var i = 1; i <= slices; i++)
                    {
                        var t = (double)i / slices;
                        var inv = 1 - t;
                        var next = new Outline.Dot(
                            inv * inv * inv * now.X + 3 * inv * inv * t * step.One.X + 3 * inv * t * t * step.Two.X + t * t * t * step.Three.X,
                            inv * inv * inv * now.Y + 3 * inv * inv * t * step.One.Y + 3 * inv * t * t * step.Two.Y + t * t * t * step.Three.Y);
                        yield return (previousCubic, next);
                        previousCubic = next;
                    }
                    now = step.Three;
                    break;
                case Outline.Kind.Close:
                    if (hasSubpath && (now.X != start.X || now.Y != start.Y)) yield return (now, start);
                    now = start;
                    hasSubpath = false;
                    break;
            }
        }
        if (!openToo && hasSubpath && (now.X != start.X || now.Y != start.Y)) yield return (now, start);
    }
}
