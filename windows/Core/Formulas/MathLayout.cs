using System.Text;
using Markio.Design;
using Markio.Text;
using static Markio.Formulas.MathFont.Constant;

namespace Markio.Formulas;

/// <summary>把公式的语法树排成一块，规则是 TeX 的那一套，尺寸照数学字体里的表。</summary>
/// <param name="measure">夹在公式里的几个字用正文的字体，有多宽由界面来量。</param>
public sealed class MathLayout(double size, Func<string, MathVoice, double, double> measure)
{
    private readonly MathFont font = MathFont.Own;

    /// <param name="IsCramped">分母、根号里面的上标抬得低一点。</param>
    private readonly record struct Way(MathStyle Style, bool IsCramped = false)
    {
        public Way Script => this with { Style = Style < MathStyle.Script ? MathStyle.Script : MathStyle.Tiny };
        public Way Lower => Script with { IsCramped = true };
        public Way Cramped => this with { IsCramped = true };
        public Way Inside => this with { Style = Style == MathStyle.Tiny ? MathStyle.Tiny : Style + 1 };
        public bool IsDisplay => Style == MathStyle.Display;
    }

    public MathPicture Picture(Formula formula, bool isDisplay) => Box(formula.Root, new Way(isDisplay ? MathStyle.Display : MathStyle.Text)).Picture();

    private double Size(Way way) => way.Style switch { MathStyle.Script => size * font.ScriptScale, MathStyle.Tiny => size * font.TinyScale, _ => size };

    /// <summary>字体单位换成这一层的大小。</summary>
    private double Unit(Way way) => Size(way) / font.Em;

    private double Of(MathFont.Constant which, Way way) => font[which] * Unit(way);

    // 一样东西

    private MathBox Box(MathNode node, Way way)
    {
        switch (node)
        {
            case MathNode.Row it: return Row(it.Nodes, way);
            case MathNode.Sign it: return Sign(it, way);
            case MathNode.Name it: return Letters(it.Text, way) ?? Words(it.Text, MathVoice.Plain, way);
            case MathNode.Words it: return Words(it.Text, it.Voice, way);
            case MathNode.Space it: return new MathBox { Width = it.Width * Size(way) };
            case MathNode.Fraction it: return Fraction(it, it.Style is { } own && way.Style < MathStyle.Script ? way with { Style = own } : way);
            case MathNode.Root it: return Root(it, way);
            case MathNode.Scripts it: return Scripts(it, way);
            case MathNode.Fenced it: return Fenced(it, way);
            case MathNode.Sized it: return Delimiter(it.Text, it.Height * Size(way), way);
            case MathNode.Accent it: return Accent(it, way);
            case MathNode.Arrow it: return Arrow(it, way);
            case MathNode.Grid it: return Grid(it, way);
            case MathNode.Styled it: return Box(it.Inside, way with { Style = it.Style });
            case MathNode.Roled it: return Box(it.Inside, way);
            case MathNode.Phantom it:
                var box = Box(it.Inside, way);
                box.Clear();
                return box;
            case MathNode.Boxed it:
                var (inside, pad) = (Box(it.Inside, way), Size(way) * 0.3);
                box = new MathBox { Width = inside.Width + 2 * pad };
                box.Add(inside, pad);
                (box.Ascent, box.Descent) = (inside.Ascent + pad, inside.Descent + pad);
                box.Frame(Of(FractionRuleThickness, way));
                return box;
            case MathNode.Cancelled it:
                box = Box(it.Inside, way);
                box.Cross(Of(FractionRuleThickness, way));
                return box;
            default: return new MathBox();
        }
    }

    /// <summary>正文字体里的几个字。汉字顶天立地，西文矮一点。</summary>
    private MathBox Words(string text, MathVoice voice, Way way)
    {
        var own = Size(way) * (voice == MathVoice.Mono ? 0.92 : 0.95);
        var isTall = text.Any(it => it >= '\u2E80');
        var box = new MathBox { Width = measure(text, voice, own), Ascent = own * (isTall ? 0.86 : 0.74), Descent = own * (isTall ? 0.12 : 0.21) };
        if (text.Length > 0) box.Say(text, voice, own);
        else (box.Ascent, box.Descent) = (0, 0);
        return box;
    }

    /// <summary>数学字体里的几个字挨着排。有一个字没有就不算。</summary>
    private MathBox? Letters(string text, Way way)
    {
        var boxes = new List<MathBox>();
        foreach (var letter in text.EnumerateRunes())
        {
            if (font.Glyph(letter.Value) is not { } glyph) return null;
            boxes.Add(Glyph(glyph, way));
        }
        return boxes.Count == 0 ? new MathBox() : MathBox.Row(boxes);
    }

    private MathBox Glyph(int glyph, Way way)
    {
        var (unit, around) = (Unit(way), font.Box(glyph));
        var box = new MathBox { Width = font.Advance(glyph) * unit, Ascent = Math.Max(0, around.Top * unit), Descent = Math.Max(0, -around.Bottom * unit), Italic = font.Italic(glyph) * unit, Peak = font.Peak(glyph) * unit, Glyph = glyph };
        box.Draw(font.Shape(glyph), unit);
        return box;
    }

    private MathBox Sign(MathNode.Sign it, Way way)
    {
        if (Letters(it.Text, way) is not { } own) return Words(it.Text, MathVoice.Plain, way);
        if (it.Role != MathRole.Large || own.Glyph is not { } glyph) return own;
        // 大号的求和、积分，中间对着分数线那么高。
        var variants = way.IsDisplay ? font.Variants(glyph, isTall: true) : [];
        var ink = variants.Length == 0 ? own : Glyph(variants.FirstOrDefault(one => one.Size >= font.DisplayHeight, variants[^1]).Glyph, way);
        var box = new MathBox { Width = ink.Width, Italic = ink.Italic };
        box.Add(ink, 0, Of(AxisHeight, way) - (ink.Ascent - ink.Descent) / 2);
        return box;
    }

    // 一串

    private static MathRole? RoleOf(MathNode node) => node switch
    {
        MathNode.Sign it => it.Role,
        MathNode.Roled it => it.Role,
        MathNode.Sized it => it.Role,
        MathNode.Name => MathRole.Large,
        MathNode.Space => null,
        MathNode.Fenced or MathNode.Fraction => MathRole.Inner,
        MathNode.Arrow => MathRole.Relation,
        MathNode.Scripts it => RoleOf(it.Base),
        MathNode.Accent { Mark: "⏞" or "⏟" } it => RoleOf(it.Base),
        _ => MathRole.Ordinary,
    };

    /// <summary>两样东西挨着空多少，单位是 1/18 字宽。负的表示写在上下标里就不空。</summary>
    private static readonly int[][] gaps =
    [
        // 普 大 二 关 开 收 点 内
        [0, 3, -4, -5, 0, 0, 0, -3], [3, 3, 0, -5, 0, 0, 0, -3], [-4, -4, 0, 0, -4, 0, 0, -4], [-5, -5, 0, 0, -5, 0, 0, -5],
        [0, 0, 0, 0, 0, 0, 0, 0], [0, 3, -4, -5, 0, 0, 0, -3], [-3, -3, 0, -3, -3, -3, -3, -3], [-3, 3, -4, -5, -3, 0, -3, -3],
    ];

    private MathBox Row(Values<MathNode> nodes, Way way)
    {
        var roles = new MathRole?[nodes.Count];
        var last = -1;
        for (var at = 0; at < roles.Length; at++)
        {
            if (RoleOf(nodes[at]) is not { } own) continue;
            // 前面没有东西可减的减号，是负号。
            if (own == MathRole.Binary && (last < 0 || roles[last] is MathRole.Binary or MathRole.Large or MathRole.Relation or MathRole.Opening or MathRole.Punctuation)) own = MathRole.Ordinary;
            if (last >= 0 && roles[last] == MathRole.Binary && own is MathRole.Relation or MathRole.Closing or MathRole.Punctuation) roles[last] = MathRole.Ordinary;
            (roles[at], last) = (own, at);
        }
        if (last >= 0 && roles[last] == MathRole.Binary) roles[last] = MathRole.Ordinary;
        var boxes = new List<MathBox>();
        MathRole? before = null;
        for (var at = 0; at < roles.Length; at++)
        {
            if (roles[at] is { } own)
            {
                var gap = before is { } one ? gaps[(int)one][(int)own] : 0;
                if (gap > 0 || gap < 0 && way.Style < MathStyle.Script) boxes.Add(new MathBox { Width = Math.Abs(gap) / 18.0 * Size(way) });
                before = own;
            }
            boxes.Add(Box(nodes[at], way));
        }
        return MathBox.Row(boxes);
    }

    // 上下标

    private MathBox Scripts(MathNode.Scripts it, Way way)
    {
        var own = Box(it.Base, way);
        var isSlanted = it.Base is MathNode.Sign { Role: MathRole.Large };
        if (it.IsLimits && (way.IsDisplay || !isSlanted && it.Base is not MathNode.Name)) return Limits(own, it, way);
        var (low, high) = (it.Below is { } below ? Box(below, way.Lower) : null, it.Above is { } above ? Box(above, way.Script) : null);
        var (up, down) = (Of(way.IsCramped ? SuperscriptShiftUpCramped : SuperscriptShiftUp, way), Of(SubscriptShiftDown, way));
        if (own.Glyph is null) (up, down) = (Math.Max(up, own.Ascent - Of(SuperscriptBaselineDropMax, way)), Math.Max(down, own.Descent + Of(SubscriptBaselineDropMin, way)));
        if (high is not null) up = Math.Max(up, high.Descent + Of(SuperscriptBottomMin, way));
        if (low is not null) down = Math.Max(down, low.Ascent - Of(SubscriptTopMax, way));
        if (low is not null && high is not null)
        {
            var (gap, least) = (up - high.Descent - (low.Ascent - down), Of(SubSuperscriptGapMin, way));
            if (gap < least)
            {
                down += least - gap;
                var lift = Of(SuperscriptBottomMaxWithSubscript, way) - (up - high.Descent);
                if (lift > 0) (up, down) = (up + lift, down - lift);
            }
        }
        var (back, ahead) = (isSlanted ? own.Italic : 0, isSlanted ? 0 : own.Italic);
        var box = new MathBox();
        box.Add(own, 0);
        if (low is not null) box.Add(low, own.Width - back, -down);
        if (high is not null) box.Add(high, own.Width + ahead, up);
        box.Width = own.Width + Math.Max((low?.Width ?? 0) - back, high is null ? 0 : high.Width + ahead) + Of(SpaceAfterScript, way);
        return box;
    }

    private MathBox Limits(MathBox own, MathNode.Scripts it, Way way)
    {
        var (low, high) = (it.Below is { } below ? Box(below, way.Lower) : null, it.Above is { } above ? Box(above, way.Script) : null);
        var width = Math.Max(own.Width, Math.Max(low?.Width ?? 0, high?.Width ?? 0));
        var box = new MathBox { Width = width };
        box.Add(own, (width - own.Width) / 2);
        if (high is not null) box.Add(high, (width - high.Width) / 2 + own.Italic / 2, own.Ascent + Math.Max(Of(UpperLimitGapMin, way) + high.Descent, Of(UpperLimitBaselineRiseMin, way)));
        if (low is not null) box.Add(low, (width - low.Width) / 2 - own.Italic / 2, -own.Descent - Math.Max(Of(LowerLimitGapMin, way) + low.Ascent, Of(LowerLimitBaselineDropMin, way)));
        return box;
    }

    // 分数和根号

    private MathBox Fraction(MathNode.Fraction it, Way way)
    {
        var (isDisplay, thick, axis) = (way.IsDisplay, it.HasLine ? Of(FractionRuleThickness, way) : 0, Of(AxisHeight, way));
        var (over, under) = (Box(it.Top, way.Inside), Box(it.Bottom, way.Inside.Cramped));
        double up, down;
        if (it.HasLine)
        {
            up = Math.Max(Of(isDisplay ? FractionNumeratorDisplayStyleShiftUp : FractionNumeratorShiftUp, way), axis + thick / 2 + Of(isDisplay ? FractionNumDisplayStyleGapMin : FractionNumeratorGapMin, way) + over.Descent);
            down = Math.Max(Of(isDisplay ? FractionDenominatorDisplayStyleShiftDown : FractionDenominatorShiftDown, way), under.Ascent + Of(isDisplay ? FractionDenomDisplayStyleGapMin : FractionDenominatorGapMin, way) - axis + thick / 2);
        }
        else
        {
            (up, down) = (Of(isDisplay ? StackTopDisplayStyleShiftUp : StackTopShiftUp, way), Of(isDisplay ? StackBottomDisplayStyleShiftDown : StackBottomShiftDown, way));
            var lacks = Of(isDisplay ? StackDisplayStyleGapMin : StackGapMin, way) - (up - over.Descent - under.Ascent + down);
            if (lacks > 0) (up, down) = (up + lacks / 2, down + lacks / 2);
        }
        var side = Size(way) * 0.12;
        var width = Math.Max(over.Width, under.Width) + (it.HasLine ? Size(way) * 0.1 : 0);
        var box = new MathBox { Width = width + 2 * side };
        box.Add(over, side + (width - over.Width) / 2, up);
        box.Add(under, side + (width - under.Width) / 2, -down);
        if (it.HasLine) box.Rule(side, axis - thick / 2, width, thick);
        return box;
    }

    private MathBox Root(MathNode.Root it, Way way)
    {
        var (own, thick, gap) = (Box(it.Inside, way.Cramped), Of(RadicalRuleThickness, way), Of(way.IsDisplay ? RadicalDisplayStyleVerticalGap : RadicalVerticalGap, way));
        var sign = Stretched("√", own.Height + gap + thick, way, isTall: true);
        gap += Math.Max(0, sign.Height - thick - own.Height - gap) / 2;
        var (top, x, box) = (own.Ascent + gap + thick, 0.0, new MathBox());
        if (it.Index is { } index)
        {
            var (degree, lead) = (Box(index, new Way(MathStyle.Tiny)), Of(RadicalKernBeforeDegree, way));
            x = Math.Max(0, lead + degree.Width + Of(RadicalKernAfterDegree, way));
            box.Add(degree, Math.Max(0, lead), top - sign.Height + font.DegreeRaise * sign.Height + degree.Descent);
        }
        box.Add(sign, x, top - sign.Ascent);
        box.Rule(x + sign.Width, top - thick, own.Width + Size(way) * 0.06, thick);
        box.Add(own, x + sign.Width);
        box.Width = x + sign.Width + own.Width + Size(way) * 0.1;
        box.Ascent = Math.Max(box.Ascent, top + Of(RadicalExtraAscender, way));
        return box;
    }

    // 会长高、变宽的

    /// <summary>照着要的大小挑一个现成的，再大就一段段拼。</summary>
    private MathBox Stretched(string text, double goal, Way way, bool isTall)
    {
        if (font.Glyph(Rune.GetRuneAt(text, 0).Value) is not { } own) return Words(text, MathVoice.Plain, way);
        var natural = Glyph(own, way);
        if ((isTall ? natural.Height : natural.Width) >= goal) return natural;
        var (variants, unit) = (font.Variants(own, isTall), Unit(way));
        foreach (var (glyph, length) in variants) if (length * unit >= goal) return Glyph(glyph, way);
        var parts = font.Parts(own, isTall);
        if (parts.Length > 0) return Assembled(parts, goal, way, isTall);
        return variants.Length > 0 ? Glyph(variants[^1].Glyph, way) : natural;
    }

    private MathBox Assembled(MathFont.Part[] parts, double goal, Way way, bool isTall)
    {
        var (unit, overlap) = (Unit(way), font.Overlap * Unit(way));
        double Least(List<MathFont.Part> all) => all.Sum(it => it.Full * unit) - (all.Count - 1) * overlap;
        List<MathFont.Part> all = [.. parts];
        for (var count = 2; Least(all) < goal && count <= 200 && parts.Any(it => it.IsExtender); count++) all = [.. parts.SelectMany(it => Enumerable.Repeat(it, it.IsExtender ? count : 1))];
        // 拼得太长就多叠一点。
        var extra = Math.Max(0, Least(all) - goal) / Math.Max(1, all.Count - 1);
        var (box, at) = (new MathBox(), 0.0);
        for (var index = 0; index < all.Count; index++)
        {
            var part = all[index];
            if (index > 0) at -= Math.Min(Math.Max(overlap, Math.Min(all[index - 1].End, part.Start) * unit), overlap + extra);
            var around = font.Box(part.Glyph);
            if (isTall)
            {
                box.Draw(font.Shape(part.Glyph), unit, 0, at - around.Bottom * unit);
                box.Width = Math.Max(box.Width, font.Advance(part.Glyph) * unit);
            }
            else
            {
                box.Draw(font.Shape(part.Glyph), unit, at);
                (box.Ascent, box.Descent) = (Math.Max(box.Ascent, around.Top * unit), Math.Max(box.Descent, -around.Bottom * unit));
            }
            at += part.Full * unit;
        }
        if (isTall) box.Ascent = at;
        else box.Width = at;
        return box;
    }

    /// <summary>上下对着分数线那么高的括号。</summary>
    private MathBox Delimiter(string text, double height, Way way)
    {
        if (text.Length == 0) return new MathBox { Width = Size(way) * 0.1 };
        var own = Stretched(text, height, way, isTall: true);
        var box = new MathBox { Width = own.Width };
        box.Add(own, 0, Of(AxisHeight, way) - (own.Ascent - own.Descent) / 2);
        return box;
    }

    private MathBox Fenced(MathNode.Fenced it, Way way)
    {
        var boxes = it.Parts.ToList().ConvertAll(part => Box(part, way));
        var axis = Of(AxisHeight, way);
        var reach = boxes.Max(own => Math.Max(own.Ascent - axis, own.Descent + axis));
        // 和 TeX 一样，差一点点就不再长一级。
        var height = Math.Max(2 * reach * 0.901, 2 * reach - Size(way) * 0.5);
        var all = new List<MathBox> { Delimiter(it.Left, height, way) };
        for (var at = 0; at < boxes.Count; at++)
        {
            if (at > 0) all.AddRange([new MathBox { Width = Size(way) * 0.17 }, Delimiter(it.Middles[at - 1], height, way), new MathBox { Width = Size(way) * 0.17 }]);
            all.Add(boxes[at]);
        }
        all.Add(Delimiter(it.Right, height, way));
        return MathBox.Row(all);
    }

    // 帽子、横线、长箭头

    /// <summary>盖在一个字上的，底边在字体说的那个高度上，正中在零。字体里只有平常大小的那几个，尖角、横线、箭头照着要多宽自己画。</summary>
    private MathBox Cap(string mark, double width, Way way)
    {
        var (size, low, box) = (Size(way), Of(AccentBaseHeight, way), new MathBox());
        width = Math.Max(width, size * (mark is "^" or "~" ? 0.36 : 0.44));
        var high = size * mark switch { "^" => 0.13, "~" => 0.12, "‾" => 0.05, _ => 0.2 } + (mark is "^" or "~" ? Math.Min(size * 0.1, (width - size * 0.36) * 0.06) : 0);
        var from = low + size * 0.07;
        (box.Width, box.Ascent) = (width, from + high);
        switch (mark)
        {
            case "^":
                box.Peaked(-width / 2, from, width, high, size * 0.065);
                break;
            case "‾":
                box.Rule(-width / 2, from, width, high);
                break;
            case "~" or "→" or "←" or "↔" when font.Glyph(mark[0]) is { } glyph:
                box.Draw(Fitted(glyph, width, high), 1, -width / 2, from);
                break;
            default:
                if (font.Glyph(mark[0]) is not { } other) return new MathBox();
                var own = Glyph(other, way);
                box = new MathBox { Width = own.Width };
                box.Add(own, -(font.Box(other).Left + font.Box(other).Right) / 2.0 * Unit(way));
                break;
        }
        return box;
    }

    /// <summary>把一个字拉成这么宽、这么高，左下角在原点。</summary>
    private Outline Fitted(int glyph, double width, double height)
    {
        var (left, bottom, right, top) = font.Box(glyph);
        Outline.Dot At(Outline.Dot dot) => new((dot.X - left) * width / (right - left), (dot.Y - bottom) * height / (top - bottom));
        return new Outline([.. font.Shape(glyph).Steps.Select(it => new Outline.Step(it.Kind, At(it.One), At(it.Two), At(it.Three)))]);
    }

    private MathBox Accent(MathNode.Accent it, Way way)
    {
        var own = Box(it.Base, it.IsBelow ? way : way.Cramped);
        var box = new MathBox { Width = own.Width };
        if (it.IsWide && it.Mark is "‾" or "_")
        {
            var (gap, thick) = it.IsBelow ? (Of(UnderbarVerticalGap, way), Of(UnderbarRuleThickness, way)) : (Of(OverbarVerticalGap, way), Of(OverbarRuleThickness, way));
            box.Add(own, 0);
            box.Rule(0, it.IsBelow ? -own.Descent - gap - thick : own.Ascent + gap, own.Width, thick);
            if (it.IsBelow) box.Descent += Of(UnderbarExtraDescender, way);
            else box.Ascent += Of(OverbarExtraAscender, way);
            return box;
        }
        if (it.IsWide && it.Mark is not ("^" or "~"))
        {
            // 大括号、长箭头，跟着内容变宽。
            var (over, gap) = (Stretched(it.Mark, own.Width, way, isTall: false), Size(way) * 0.08);
            box.Width = Math.Max(own.Width, over.Width);
            box.Add(own, (box.Width - own.Width) / 2);
            box.Add(over, (box.Width - over.Width) / 2, it.IsBelow ? -own.Descent - gap - over.Ascent : own.Ascent + gap + over.Descent);
            return box;
        }
        var cap = Cap(it.Mark, it.IsWide ? own.Width : 0, way);
        box.Add(own, 0);
        // 对着字里标好的那一点。
        box.Add(cap, own.Glyph is null ? own.Width / 2 : own.Peak ?? (own.Width + own.Italic) / 2, Math.Max(0, own.Ascent - Of(AccentBaseHeight, way)));
        return box;
    }

    private MathBox Arrow(MathNode.Arrow it, Way way)
    {
        var (high, low) = (Box(it.Above, way.Script), it.Below is { } below ? Box(below, way.Lower) : null);
        var width = Math.Max(high.Width, low?.Width ?? 0) + Size(way);
        var (own, gap) = (Stretched(it.Mark, width, way, isTall: false), Size(way) * 0.12);
        var box = new MathBox { Width = Math.Max(own.Width, width) };
        box.Add(own, (box.Width - own.Width) / 2);
        box.Add(high, (box.Width - high.Width) / 2, own.Ascent + gap + high.Descent);
        if (low is not null) box.Add(low, (box.Width - low.Width) / 2, -own.Descent - gap - low.Ascent);
        return box;
    }

    // 矩阵、对齐

    private MathBox Grid(MathNode.Grid it, Way outside)
    {
        var way = it.IsTight ? outside.Script : outside with { Style = it.IsDisplay ? MathStyle.Display : outside.IsDisplay ? MathStyle.Text : outside.Style };
        var size = Size(way);
        // 对齐的等号写在一列的开头，前面照样要空开。
        MathBox Cell(MathNode node, int column) =>
            Box(it.IsDisplay && column % 2 == 1 ? new MathNode.Row([new MathNode.Words("", MathVoice.Plain), .. node is MathNode.Row row ? row.Nodes.ToList() : [node]]) : node, way);
        var cells = it.Rows.ToList().ConvertAll(row => row.ToList().Select(Cell).ToList());
        var count = cells.Count == 0 ? 0 : cells.Max(row => row.Count);
        if (count == 0) return new MathBox();
        var widths = Enumerable.Range(0, count).Select(column => cells.Max(row => column < row.Count ? row[column].Width : 0)).ToList();
        var isPaired = it.IsDisplay && it.Sides.Count == 2;
        double Gap(int column) => column == 0 ? 0 : isPaired ? column % 2 == 1 ? 0 : size * 2 : size * (it.IsTight ? 0.5 : 1);
        var (tall, deep, between) = (size * (it.IsTight ? 0.7 : 0.85), size * (it.IsTight ? 0.2 : 0.35), size * (it.IsTight ? 0.12 : it.IsDisplay ? 0.35 : 0.2));
        var (lines, y, bottom) = (new List<double>(), 0.0, 0.0);
        for (var at = 0; at < cells.Count; at++)
        {
            var up = Math.Max(tall, cells[at].Max(cell => cell.Ascent));
            y -= at == 0 ? up : bottom + between + up;
            bottom = Math.Max(deep, cells[at].Max(cell => cell.Descent));
            lines.Add(y);
        }
        var height = bottom - y;
        var lift = height / 2 + Of(AxisHeight, way);
        var box = new MathBox();
        for (var at = 0; at < cells.Count; at++)
        {
            var x = 0.0;
            for (var column = 0; column < cells[at].Count; column++)
            {
                x += Gap(column);
                var slack = widths[column] - cells[at][column].Width;
                box.Add(cells[at][column], x + it.Sides[column % it.Sides.Count] switch { MathSide.Start => 0, MathSide.Center => slack / 2, _ => slack }, lines[at] + lift);
                x += widths[column];
            }
        }
        box.Width = widths.Sum() + Enumerable.Range(0, count).Sum(Gap);
        (box.Ascent, box.Descent) = (Math.Max(box.Ascent, lift), Math.Max(box.Descent, height - lift));
        return box;
    }
}
