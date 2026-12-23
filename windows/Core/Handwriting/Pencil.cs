namespace Markio.Handwriting;

/// <summary>正写着的一笔。笔照压感定粗细；手指和鼠标没有压感，照快慢：慢的粗，快的细，和真笔一样。</summary>
/// <param name="began">什么时候落的笔，毫秒。</param>
public sealed class Pencil(Pen pen, bool hasPressure, double began)
{
    private readonly List<InkPoint> points = [];

    public Pen Pen => pen;
    public IReadOnlyList<InkPoint> Points => points;

    /// <summary>离上一点太近的不要，返回有没有留下。</summary>
    public bool Add(double x, double y, double time, double pressure, double azimuth, double altitude)
    {
        var seconds = (time - began) / 1000;
        InkPoint? before = points.Count > 0 ? points[^1] : null;
        var far = before is { } near ? Math.Sqrt(Math.Pow(x - near.X, 2) + Math.Pow(y - near.Y, 2)) : 0;
        if (before is not null && far < 0.4) return false;
        var force = Math.Clamp(pressure, 0, 1);
        var aim = pen == Pen.Marker ? 18
            : hasPressure ? 1.2 + 3.6 * force
            // 刚落笔还不知道快慢。
            : before is not { } last ? 2.6
            : 4 - 2.2 * Math.Min(1, far / Math.Max(1, (seconds - last.Time) * 1000) / 1.6);
        var width = before is not { } old || pen == Pen.Marker ? aim : old.Width * 0.65 + aim * 0.35;
        points.Add(new InkPoint(x, y, seconds, width, width, Force: hasPressure ? force : 1, Azimuth: azimuth, Altitude: altitude));
        return true;
    }

    public InkStroke Stroke() => new(pen, [.. points]);
}
