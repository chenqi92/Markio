namespace Markio;

/// <summary>字放大几倍，只有这几档。</summary>
public static class Zoom
{
    public static readonly IReadOnlyList<double> Steps = [0.8, 0.9, 1, 1.1, 1.25, 1.5, 1.75, 2];

    /// <summary>大一档、小一档，到头了不动。</summary>
    public static double Next(double now, int step)
    {
        var at = Steps.Index().MinBy(one => Math.Abs(one.Item - now)).Index;
        return Steps[Math.Clamp(at + step, 0, Steps.Count - 1)];
    }

    /// <summary>记着的不像话，就照原来大小。</summary>
    public static double Fit(double zoom) => zoom >= 0.5 && zoom <= 4 ? zoom : 1;

    public static string Name(double zoom) => $"{Math.Round(zoom * 100)}%";
}
