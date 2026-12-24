using Markio.Design;

namespace Markio.Writing;

/// <summary>版面：字多大、一行多宽、行距多少。主题和这个窗口一起决定。长度都是有效像素。</summary>
/// <param name="Room">这一栏有多宽。</param>
/// <param name="Scale">比主题定的大几倍。</param>
/// <param name="Face">一串候选字体里，这台机器上用哪个。</param>
public sealed record PageStyle(Look Look, double Room, bool IsCompact, double Scale, Func<IReadOnlyList<string>, string> Face)
{
    public Skin Skin => Look.Skin;
    public double Size { get; } = Math.Round(Look.Skin.Type.Size * Scale * 2) / 2;

    /// <summary>一张条子：夹在别的东西中间，两边留得少，有多宽用多宽，和上下的对得齐。</summary>
    public const double SlipMargin = 18;
    public bool IsSlip { get; init; }

    /// <summary>一行有多宽。</summary>
    public double Width => IsSlip ? Math.Max(Size * 6, Math.Floor(Room - 2 * SlipMargin)) : Math.Floor(Math.Max(Size * 8, Math.Min(Room - 2 * (IsCompact ? 22 : 48), Math.Round(Skin.Type.Measure * Size))));

    /// <summary>两边各留多少。</summary>
    public double Margin => Math.Max(0, Math.Floor((Room - Width) / 2));

    public Tone this[Use use] => Look[use];

    public double LineHeight => Math.Round(Size * Skin.Type.Leading);
    public bool IsRuled => Skin.Slot.Surface == "ruled" && !IsSlip;

    /// <summary>段和段之间。印着横线的纸上空一整行，字才落得在线上。</summary>
    public double Gap => IsRuled ? LineHeight : Math.Round(Size * 0.95);

    /// <summary>每进一层列表、引用，往里缩多少。</summary>
    public double Step => Math.Round(Size * 1.55);
    public double QuoteStep => Math.Round(Skin.Slot.Quote == "hang" ? Size * (IsCompact ? 1 : 2) : Size * 1.1);

    /// <summary>表格外边留多少。只有横线的表格贴着正文两边。</summary>
    public double TablePad => Skin.Slot.Table == "plain" ? 0 : Math.Round(Size * 0.6);

    /// <summary>表格里自己折行的一格，行距比正文紧一点。</summary>
    public double CellLine => Math.Round(LineHeight * 0.88);
    public double CodeSize => Math.Round(Size * 0.83 * 2) / 2;

    public double HeadingSize(int level) => level switch
    {
        1 => IsCompact ? Size * 1.72 : Skin.Type.TitleSize * Size / Skin.Type.Size,
        2 => Size * 1.3,
        3 => Size * 1.13,
        _ => Size,
    };

    public int HeadingWeight(int level) => Math.Max(Skin.Type.HeadingWeight, level > 2 ? 600 : 0);

    public string Font(Voice voice) => Face(Skin.Fonts(voice));

    /// <summary>行内代码的底色，两头比字宽出多少。</summary>
    public static double WashPad(double size) => Math.Round(size * 0.26);

    /// <summary>中文字身的正中在基线上面多少。</summary>
    public static double Middle(double size) => size * 0.38;
}
