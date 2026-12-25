using Markio.Design;
using Markio.Text;

namespace Markio.Writing;

/// <summary>整行的底子：用什么字体、多大、多高、属于哪一片。</summary>
/// <param name="IsProse">是不是平常的文章，中文和西文之间要空一点。</param>
internal readonly record struct Ground(TextLook Text, LineLook Look, bool IsProse = true);

internal sealed class Grounds(PageStyle page, Func<string, Picture> picture, Figures figures)
{
    /// <summary>成片的底色里，字离左边多远。</summary>
    private const double Inset = 14;

    /// <summary>一片底色的上下内边距。</summary>
    public static double Pad(Block? block, PageStyle page) => block switch
    {
        Block.Callout => 11,
        Block.Quote => page.Skin.Slot.Quote == "box" ? 13 : 0,
        Block.Code or Block.Front or Block.Credential => 13,
        _ => 0,
    };

    public Ground Of(PaintLine line, bool isFolded, Figure? figure = null)
    {
        var size = page.Size;
        var plain = new LineLook { Block = line.Quote > 0 ? Block.Quote.It : null };
        var body = new Ground(
            new TextLook(page.Font(Voice.Text), size, 400, page[line.Quote > 0 ? Use.Ink2 : Use.Ink], page.Skin.Type.Tracking * size),
            plain with { Height = page.LineHeight, Pad = Pad(plain.Block, page) });
        var code = new Ground(new TextLook(page.Font(Voice.Mono), page.CodeSize, 400, page[Use.Ink]), plain with { Height = Math.Round(page.CodeSize * 1.7) }, IsProse: false);
        Ground Slab(Block block, Use ink = Use.Ink) => code with { Text = code.Text with { Ink = page[ink] }, Look = code.Look with { Block = block, Indent = Inset, Pad = Pad(block, page) } };

        switch (line.Kind)
        {
            case PaintKind.Gap:
                return body with { Look = body.Look with { Height = page.Gap } };
            case PaintKind.Heading heading:
                return Heading(heading.Level, line.Range.Start == 0, body);
            case PaintKind.Code or PaintKind.Math:
                return Slab(Block.Code.It);
            case PaintKind.Fence:
                var fence = Slab(Block.Code.It, Use.Syn);
                return isFolded ? fence with { Look = fence.Look with { Height = 10, Pad = 4 } } : fence;
            case PaintKind.Drawing { IsOpen: false } drawing:
                // 收着的几行每行还占一点，从图上面空着的里头扣。
                var less = drawing.IsFirst ? drawing.Source.Count(it => it == '\n') + (drawing.IsFence ? 3 : 1) : 0;
                return code with { Text = code.Text with { Ink = page[Use.Syn] }, Look = plain with { Height = 1, Pad = Pad(plain.Block, page), Figure = figure, Above = figures.Room(figure, less) } };
            case PaintKind.Drawing drawing:
                var slab = Slab(Block.Code.It, drawing.IsFence ? Use.Syn : Use.Ink);
                return slab with { Look = slab.Look with { Figure = figure, Below = figures.Room(figure) } };
            case PaintKind.Credential:
                return Slab(Block.Credential.It);
            case PaintKind.Front:
                return Slab(Block.Front.It, Use.Ink3);
            case PaintKind.Html:
                return code with { Text = code.Text with { Ink = page[Use.Ink3] } };
            case PaintKind.TableHead or PaintKind.Table:
                var isHead = line.Kind is PaintKind.TableHead;
                return new Ground(
                    body.Text with { Weight = isHead ? 600 : 400, Size = Math.Round(size * 0.94 * 2) / 2, Ink = page[isHead ? Use.Ink2 : Use.Ink] },
                    plain with { Height = Math.Round(page.LineHeight * 1.18), Block = Block.Table.It });
            case PaintKind.TableRule:
                return code with { Text = code.Text with { Ink = page[Use.Syn] }, Look = plain with { Block = Block.Table.It, Height = isFolded ? 1 : code.Look.Height } };
            case PaintKind.Rule:
                return body with { Text = body.Text with { Ink = page[Use.Syn] } };
            case PaintKind.Picture shown:
                var (cleanLabel, reqWidth) = Pictures.SplitWidthLabel(shown.Label);
                var own = Pictures.ApplyRequestedWidth(picture(shown.Target), reqWidth, page.Width) with { Label = cleanLabel };
                return code with
                {
                    Text = code.Text with { Ink = page[Use.Syn] },
                    Look = plain with { Picture = own, Above = Styler.Room(own, page), Height = isFolded ? 4 : code.Look.Height },
                };
            case PaintKind.Callout callout:
                return body with
                {
                    Text = body.Text with { Weight = 600, Ink = page[Use.Ink] },
                    Look = body.Look with { Block = new Block.Callout(callout.Kind), Indent = page.Step, Pad = Pad(new Block.Callout(callout.Kind), page) },
                };
            case PaintKind.Footnote:
                return body with { Text = body.Text with { Size = Math.Round(size * 0.9 * 2) / 2, Ink = page[Use.Ink2] } };
            default:
                return body;
        }
    }

    private Ground Heading(int level, bool isTop, Ground body)
    {
        var (size, slot) = (page.HeadingSize(level), page.Skin.Slot.Title);
        var text = new TextLook(page.Font(Voice.Heading), size, page.HeadingWeight(level), page[Use.Heading], page.Skin.Type.Tracking * size);
        var look = body.Look with { Height = Math.Round(size * (level == 1 ? 1.28 : 1.45)), IsCentered = level == 1 && slot == "center" };
        if (slot == "band" && level == 1 && isTop && !page.IsSlip) return new Ground(text with { Ink = page[Use.BarInk] }, look with { IsBand = true, Below = 24 });
        var above = isTop ? 0 : Math.Round(page.Size * level switch { 1 => 1.4, 2 => 1.2, 3 => 0.6, _ => 0.3 });
        if (!page.IsRuled) return new Ground(text, look with { Above = above, Below = level == 1 ? Math.Round(page.Size * 0.2) : 0 });
        // 占整数行，前后空一行，后面的字才还落在线上。
        return new Ground(text, look with { Height = page.LineHeight * Math.Ceiling(size * 1.15 / page.LineHeight), Above = above > 0 ? page.LineHeight : 0 });
    }
}
