using System.Globalization;

namespace Markio.Design;

/// <summary>一个颜色。界面框架各有各的颜色类型，画的时候再换过去。</summary>
public readonly record struct Tone(byte A, byte R, byte G, byte B)
{
    public static readonly Tone Black = new(255, 0, 0, 0);
    public static readonly Tone White = new(255, 255, 255, 255);

    /// <summary>写坏了的颜色显示成洋红，一眼看得见，不悄悄退回黑色。</summary>
    public static Tone Hex(string? text)
    {
        var digits = (text ?? "").TrimStart('#');
        if (digits.Length == 3) digits = string.Concat(digits.Select(it => $"{it}{it}"));
        return digits.Length == 6 && uint.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)
            ? new Tone(255, (byte)(value >> 16), (byte)(value >> 8), (byte)value)
            : new Tone(255, 255, 0, 255);
    }

    public Tone Faded(double alpha) => this with { A = (byte)Math.Round(A * Math.Clamp(alpha, 0, 1)) };

    /// <summary>掺进 <paramref name="share"/> 这么多的另一个颜色。</summary>
    public Tone Mixed(Tone other, double share)
    {
        byte Mix(byte one, byte two) => (byte)Math.Round(one + (two - one) * share);
        return new Tone(Mix(A, other.A), Mix(R, other.R), Mix(G, other.G), Mix(B, other.B));
    }

    /// <summary>有多亮，0 是黑，1 是白。</summary>
    public double Luminance
    {
        get
        {
            static double Linear(byte value) => value / 255.0 is var it && it <= 0.04045 ? it / 12.92 : Math.Pow((it + 0.055) / 1.055, 2.4);
            return 0.2126 * Linear(R) + 0.7152 * Linear(G) + 0.0722 * Linear(B);
        }
    }

    /// <summary>和另一个颜色的对比度，1 到 21。</summary>
    public double Contrast(Tone other)
    {
        var (one, two) = (Luminance + 0.05, other.Luminance + 0.05);
        return Math.Max(one, two) / Math.Min(one, two);
    }
}
