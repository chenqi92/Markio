using System.Globalization;
using Markio.Design;

namespace Markio.Handwriting;

/// <summary>把一串有粗细的点变成一笔的外形：两边各走一遍，两头收圆。</summary>
internal static class InkOutline
{
    public static Outline Of(IReadOnlyList<InkPoint> points)
    {
        var steps = new List<Outline.Step>();
        if (points.Count == 0) return new Outline(steps);
        var first = points[0];
        var thin = new List<InkPoint> { first };
        foreach (var point in points)
        {
            if (Far(point, thin[^1]) > 0.6) thin.Add(point);
        }
        if (thin.Count == 1)
        {
            steps.Add(new Outline.Step(Outline.Kind.Move, new Outline.Dot(first.X + first.Radius, first.Y)));
            Arc(first, 0, 2 * Math.PI, steps);
            steps.Add(new Outline.Step(Outline.Kind.Close, steps[0].One));
            return new Outline(steps);
        }
        var (left, right) = (new Outline.Dot[thin.Count], new Outline.Dot[thin.Count]);
        for (var at = 0; at < thin.Count; at++)
        {
            var (point, from, to) = (thin[at], thin[Math.Max(0, at - 1)], thin[Math.Min(thin.Count - 1, at + 1)]);
            var length = Math.Max(0.001, Far(to, from));
            var (dx, dy) = (-(to.Y - from.Y) / length * point.Radius, (to.X - from.X) / length * point.Radius);
            left[at] = new Outline.Dot(point.X + dx, point.Y + dy);
            right[thin.Count - 1 - at] = new Outline.Dot(point.X - dx, point.Y - dy);
        }
        var last = thin[^1];
        var turn = Math.Atan2(last.Y - thin[^2].Y, last.X - thin[^2].X);
        var start = Math.Atan2(thin[1].Y - first.Y, thin[1].X - first.X);
        steps.Add(new Outline.Step(Outline.Kind.Move, left[0]));
        Smooth(left, steps);
        Arc(last, turn + Math.PI / 2, -Math.PI, steps);
        Smooth(right, steps);
        Arc(first, start - Math.PI / 2, -Math.PI, steps);
        steps.Add(new Outline.Step(Outline.Kind.Close, left[0]));
        return new Outline(steps);
    }

    private static double Far(InkPoint one, InkPoint other) => Math.Sqrt(Math.Pow(one.X - other.X, 2) + Math.Pow(one.Y - other.Y, 2));

    /// <summary>采样点当控制点，中点当端点，折线就顺了。</summary>
    private static void Smooth(Outline.Dot[] points, List<Outline.Step> steps)
    {
        for (var at = 1; at < points.Length; at++)
        {
            var (before, now) = (points[at - 1], points[at]);
            steps.Add(new Outline.Step(Outline.Kind.Quad, before, new Outline.Dot((before.X + now.X) / 2, (before.Y + now.Y) / 2)));
        }
        steps.Add(new Outline.Step(Outline.Kind.Line, points[^1]));
    }

    /// <summary>一段圆弧，每四分之一圈一段曲线。</summary>
    private static void Arc(InkPoint center, double from, double sweep, List<Outline.Step> steps)
    {
        var count = Math.Max(1, (int)Math.Round(Math.Abs(sweep) / (Math.PI / 2)));
        var (each, r) = (sweep / count, center.Radius);
        var k = 4.0 / 3 * Math.Tan(each / 4) * r;
        for (var at = 0; at < count; at++)
        {
            var (a, b) = (from + each * at, from + each * (at + 1));
            var ((sa, ca), (sb, cb)) = (Math.SinCos(a), Math.SinCos(b));
            steps.Add(new Outline.Step(Outline.Kind.Cubic,
                new Outline.Dot(center.X + r * ca - k * sa, center.Y + r * sa + k * ca),
                new Outline.Dot(center.X + r * cb + k * sb, center.Y + r * sb - k * cb),
                new Outline.Dot(center.X + r * cb, center.Y + r * sb)));
        }
    }

    public static string Svg(Outline outline) => string.Concat(outline.Steps.Select(it => it.Kind switch
    {
        Outline.Kind.Move => $"M{Dot(it.One)}",
        Outline.Kind.Line => $"L{Dot(it.One)}",
        Outline.Kind.Quad => $"Q{Dot(it.One)} {Dot(it.Two)}",
        Outline.Kind.Cubic => $"C{Dot(it.One)} {Dot(it.Two)} {Dot(it.Three)}",
        _ => "Z",
    }));

    private static string Dot(Outline.Dot dot) => $"{Number(dot.X)} {Number(dot.Y)}";

    public static string Number(double value) => (Math.Round(value * 10) / 10).ToString("0.#", CultureInfo.InvariantCulture) is var text && text == "-0" ? "0" : text;
}
