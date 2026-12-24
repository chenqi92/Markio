using Markio.Text;

namespace Markio.Writing;

/// <summary>停在哪里：最上面露着的是哪一行文字，这一行有几成已经翻过去了。两面高矮不一样，按行对才对得齐。</summary>
/// <param name="Place">这一行从哪个字开始。</param>
/// <param name="IsEnd">翻到底了，另一面也到底。</param>
public readonly record struct Perch(int Place, double Part, bool IsEnd)
{
    /// <summary>对照的时候，正文区不到这么宽就只给源码。</summary>
    public const double Enough = 760;

    /// <summary>每一面最少多宽。</summary>
    public const double Least = 300;

    /// <summary>放不下两面的，只给一面。</summary>
    public static ViewMode Fit(ViewMode mode, double room) => mode == ViewMode.Both && room < Enough ? ViewMode.Source : mode;

    /// <summary>左边占多宽。</summary>
    public static double Split(double share, double room) => Math.Round(Math.Clamp(room * share, Least, Math.Max(Least, room - Least)));

    /// <param name="top">顶上翻过去多少。</param>
    /// <param name="most">最多能翻多少。</param>
    /// <param name="lineAt">这么远的地方是哪一行：从哪个字开始，它的顶在多远，多高。</param>
    public static Perch Of(double top, double most, Func<double, (int Place, double Top, double High)> lineAt)
    {
        if (top <= 0) return new Perch(0, 0, false);
        var (place, from, high) = lineAt(top);
        return new Perch(place, high > 0 ? Math.Clamp((top - from) / high, 0, 1) : 0, top >= most - 1);
    }

    /// <summary>另一面翻到多远才对得齐。</summary>
    /// <param name="line">这个字在那一面的哪一行：顶在多远，多高。</param>
    public double Offset(double most, Func<int, (double Top, double High)> line)
    {
        if (IsEnd) return most;
        if (Place == 0 && Part == 0) return 0;
        var (top, high) = line(Place);
        return Math.Clamp(top + high * Part, 0, most);
    }
}
