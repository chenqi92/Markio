using System.Buffers.Binary;
using System.Reflection;
using Markio.Design;

namespace Markio.Formulas;

/// <summary>数学字体，和字体里那张专门的表：上下标抬多高、分数线多粗、括号怎么一段段拼长。</summary>
/// <remarks>用的是 <c>design/fonts</c> 里排公式的那一份，装在程序里，每台机器上排出来都一样。</remarks>
public sealed class MathFont
{
    /// <summary>按字体单位存着，用的时候乘上字号。</summary>
    internal enum Constant
    {
        AxisHeight = 1, AccentBaseHeight = 2,
        SubscriptShiftDown = 4, SubscriptTopMax, SubscriptBaselineDropMin, SuperscriptShiftUp, SuperscriptShiftUpCramped, SuperscriptBottomMin,
        SuperscriptBaselineDropMax, SubSuperscriptGapMin, SuperscriptBottomMaxWithSubscript, SpaceAfterScript,
        UpperLimitGapMin, UpperLimitBaselineRiseMin, LowerLimitGapMin, LowerLimitBaselineDropMin,
        StackTopShiftUp, StackTopDisplayStyleShiftUp, StackBottomShiftDown, StackBottomDisplayStyleShiftDown, StackGapMin, StackDisplayStyleGapMin,
        FractionNumeratorShiftUp = 28, FractionNumeratorDisplayStyleShiftUp, FractionDenominatorShiftDown, FractionDenominatorDisplayStyleShiftDown,
        FractionNumeratorGapMin, FractionNumDisplayStyleGapMin, FractionRuleThickness, FractionDenominatorGapMin, FractionDenomDisplayStyleGapMin,
        OverbarVerticalGap = 39, OverbarRuleThickness, OverbarExtraAscender, UnderbarVerticalGap, UnderbarRuleThickness, UnderbarExtraDescender,
        RadicalVerticalGap, RadicalDisplayStyleVerticalGap, RadicalRuleThickness, RadicalExtraAscender, RadicalKernBeforeDegree, RadicalKernAfterDegree,
    }

    /// <summary>拼长括号用的一段。</summary>
    internal readonly record struct Part(int Glyph, int Start, int End, int Full, bool IsExtender);

    private sealed record Making((int Glyph, int Size)[] Variants, Part[] Parts);

    private readonly Woff font;
    private readonly byte[] math;
    private readonly int constants;
    private readonly Dictionary<int, int> letters = [], italics, peaks;
    private readonly Dictionary<int, Making> tall = [], wide = [];
    private readonly int[] advances;

    /// <summary>一个字身有多少单位。</summary>
    internal double Em { get; }
    internal double Overlap { get; }

    private static readonly Lazy<MathFont> own = new(() => new MathFont(File()));

    /// <summary>原来的字体文件，装进导出的网页里，别的机器上看也一样。</summary>
    internal static byte[] File()
    {
        using var file = Assembly.GetExecutingAssembly().GetManifestResourceStream("markio-math.woff2")!;
        using var whole = new MemoryStream();
        file.CopyTo(whole);
        return whole.ToArray();
    }

    /// <summary>头一次用到才解开。哪个线程都能要。</summary>
    public static MathFont Own => own.Value;

    private MathFont(byte[] file)
    {
        font = new Woff(file);
        math = font.Tables["MATH"];
        Em = U16(font.Tables["head"], 18);
        advances = new int[font.Glyphs.Length];
        var (count, widths) = (U16(font.Tables["hhea"], 34), font.Tables["hmtx"]);
        for (var glyph = 0; glyph < advances.Length; glyph++) advances[glyph] = U16(widths, Math.Min(glyph, count - 1) * 4);
        ReadLetters(font.Tables["cmap"]);
        constants = U16(math, 4);
        var (info, variants) = (U16(math, 6), U16(math, 8));
        (italics, peaks) = (Marked(info + U16(math, info)), Marked(info + U16(math, info + 2)));
        Overlap = U16(math, variants);
        var (up, across, most) = (Covered(variants + U16(math, variants + 2)), Covered(variants + U16(math, variants + 4)), U16(math, variants + 6));
        for (var at = 0; at < up.Count; at++) tall[up[at]] = Made(variants + U16(math, variants + 10 + at * 2));
        for (var at = 0; at < across.Count; at++) wide[across[at]] = Made(variants + U16(math, variants + 10 + (most + at) * 2));
    }

    // 问

    internal double this[Constant which] => Value((int)which);

    internal double ScriptScale => I16(math, constants) / 100.0;
    internal double TinyScale => I16(math, constants + 2) / 100.0;
    internal double DisplayHeight => U16(math, constants + 6);
    internal double DegreeRaise => Value(51) / 100.0;

    internal double Italic(int glyph) => italics.GetValueOrDefault(glyph);

    /// <summary>字母上面的帽子对着哪里。</summary>
    internal double? Peak(int glyph) => peaks.TryGetValue(glyph, out var at) ? at : null;

    internal (int Glyph, int Size)[] Variants(int glyph, bool isTall) => (isTall ? tall : wide).GetValueOrDefault(glyph)?.Variants ?? [];

    internal Part[] Parts(int glyph, bool isTall) => (isTall ? tall : wide).GetValueOrDefault(glyph)?.Parts ?? [];

    /// <summary>没有这个字就是空的。</summary>
    internal int? Glyph(int code) => letters.TryGetValue(code, out var glyph) ? glyph : null;

    internal double Advance(int glyph) => advances[glyph];

    internal (int Left, int Bottom, int Right, int Top) Box(int glyph) => font.Boxes[glyph];

    internal Outline Shape(int glyph) => font.Glyphs[glyph];

    // 读表

    private static int U16(byte[] data, int at) => BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at));

    private static int I16(byte[] data, int at) => BinaryPrimitives.ReadInt16BigEndian(data.AsSpan(at));

    private static int U32(byte[] data, int at) => checked((int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at)));

    private int Value(int index) => I16(math, constants + 8 + index * 4);

    private void ReadLetters(byte[] map)
    {
        for (var at = 0; at < U16(map, 2); at++)
        {
            var table = U32(map, 4 + at * 8 + 4);
            // 十二号表里连着编号的一段一段记，全部的字都在。
            if (U16(map, table) != 12) continue;
            for (var group = 0; group < U32(map, table + 12); group++)
            {
                var own = table + 16 + group * 12;
                var (from, to, glyph) = (U32(map, own), U32(map, own + 4), U32(map, own + 8));
                for (var code = from; code <= to; code++) letters[code] = glyph + code - from;
            }
            return;
        }
        throw new InvalidDataException("字体里没有认得的编号表");
    }

    private List<int> Covered(int at)
    {
        var (glyphs, count) = (new List<int>(), U16(math, at + 2));
        for (var one = 0; one < count; one++)
        {
            if (U16(math, at) == 1) glyphs.Add(U16(math, at + 4 + one * 2));
            else for (var glyph = U16(math, at + 4 + one * 6); glyph <= U16(math, at + 6 + one * 6); glyph++) glyphs.Add(glyph);
        }
        return glyphs;
    }

    private Dictionary<int, int> Marked(int at) => Covered(at + U16(math, at)).Select((glyph, index) => (glyph, I16(math, at + 4 + index * 4))).ToDictionary(it => it.glyph, it => it.Item2);

    private Making Made(int at)
    {
        var variants = new (int, int)[U16(math, at + 2)];
        for (var one = 0; one < variants.Length; one++) variants[one] = (U16(math, at + 4 + one * 4), U16(math, at + 6 + one * 4));
        if (U16(math, at) == 0) return new Making(variants, []);
        var own = at + U16(math, at);
        var parts = new Part[U16(math, own + 4)];
        for (var one = 0; one < parts.Length; one++)
        {
            var place = own + 6 + one * 10;
            parts[one] = new Part(U16(math, place), U16(math, place + 2), U16(math, place + 4), U16(math, place + 6), (U16(math, place + 8) & 1) == 1);
        }
        return new Making(variants, parts);
    }
}
