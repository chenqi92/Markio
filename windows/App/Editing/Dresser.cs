using Markio.Writing;
using Microsoft.UI.Text;

namespace Markio.Ui.Editing;

/// <summary>把一行的样子交给文本框。长度在这里换成磅：文本框里一律是磅。</summary>
internal sealed class Dresser(RichEditTextDocument document)
{
    public const double Point = 0.75;

    private readonly record struct Shape(double Above, double Below, double Height, double Left, double Right, bool IsCentered);

    private readonly Dictionary<TextLook, ITextCharacterFormat> inks = [];
    private readonly Dictionary<Shape, ITextParagraphFormat> shapes = [];

    /// <summary>纸的左右留白。写在段落上，不写在文本框上，这样它报的位置总是从同一个地方算起。</summary>
    public double Margin { get; set; }

    /// <summary>头一行上面、末一行下面多留的。</summary>
    public double Top { get; set; }
    public double Bottom { get; set; }

    /// <summary>重新给这几行穿上样子。挨着的几行一样，就一起穿。</summary>
    public void Dress(Sheet sheet, IReadOnlyCollection<int> rows)
    {
        var all = sheet.Rows;
        document.BatchDisplayUpdates();
        try
        {
            foreach (var (first, last) in Together(rows, (one, other) => ShapeOf(one, all) == ShapeOf(other, all)))
            {
                document.GetRange(all[first].Start, End(all, last)).ParagraphFormat = Paragraph(ShapeOf(first, all));
            }
            foreach (var (first, last) in Together(rows, (one, other) => all[one].Look.Text == all[other].Look.Text))
            {
                document.GetRange(all[first].Start, End(all, last)).CharacterFormat = Characters(all[first].Look.Text);
            }
            foreach (var at in rows)
            {
                var row = all[at];
                var tail = at == all.Count - 1 ? row.Length : row.Length - 1;
                foreach (var (range, look) in row.Look.Runs)
                {
                    var end = Math.Min(range.End, tail);
                    if (look != row.Look.Text && end > range.Start) document.GetRange(row.Start + range.Start, row.Start + end).CharacterFormat = Characters(look);
                }
            }
        }
        finally
        {
            document.ApplyDisplayUpdates();
        }
    }

    /// <summary>篇末还有文本框自己的一个换行符，样子也算在末一行上。</summary>
    private static int End(IReadOnlyList<Sheet.Row> rows, int at) => at == rows.Count - 1 ? rows[at].End + 1 : rows[at].End;

    private static IEnumerable<(int First, int Last)> Together(IReadOnlyCollection<int> rows, Func<int, int, bool> isSame)
    {
        (int First, int Last)? open = null;
        foreach (var at in rows)
        {
            if (open is { } now)
            {
                if (at == now.Last + 1 && isSame(now.First, at))
                {
                    open = (now.First, at);
                    continue;
                }
                yield return now;
            }
            open = (at, at);
        }
        if (open is { } rest) yield return rest;
    }

    private Shape ShapeOf(int at, IReadOnlyList<Sheet.Row> rows)
    {
        var look = rows[at].Look;
        return new Shape(look.SpaceAbove + (at == 0 ? Top : 0), look.SpaceBelow + (at == rows.Count - 1 ? Bottom : 0), look.Height, Margin + look.Indent,
            // 对齐好的表格正好和正文一样宽，差一点点就会折行，右边松一松。
            look.Cells.Count > 0 && !look.IsWrapped ? Math.Max(0, Margin - 24) : Margin, look.IsCentered);
    }

    private ITextParagraphFormat Paragraph(Shape shape)
    {
        if (shapes.TryGetValue(shape, out var known)) return known;
        var format = document.GetDefaultParagraphFormat().GetClone();
        format.SpaceBefore = (float)(shape.Above * Point);
        format.SpaceAfter = (float)(shape.Below * Point);
        format.SetLineSpacing(LineSpacingRule.Exactly, (float)(shape.Height * Point));
        format.SetIndents(0, (float)(shape.Left * Point), (float)(shape.Right * Point));
        format.Alignment = shape.IsCentered ? ParagraphAlignment.Center : ParagraphAlignment.Left;
        format.WidowControl = FormatEffect.Off;
        return shapes[shape] = format;
    }

    private ITextCharacterFormat Characters(TextLook look)
    {
        if (inks.TryGetValue(look, out var known)) return known;
        var format = document.GetDefaultCharacterFormat().GetClone();
        format.Name = look.Face;
        format.Size = (float)(look.Size * Point);
        format.Weight = look.Weight;
        format.ForegroundColor = look.Ink.Color();
        format.Spacing = (float)(look.Spacing * Point);
        format.Italic = look.IsLeaning ? FormatEffect.On : FormatEffect.Off;
        format.Strikethrough = look.IsStruck ? FormatEffect.On : FormatEffect.Off;
        format.Underline = look.IsUnderlined ? UnderlineType.Single : UnderlineType.None;
        format.Hidden = look.IsHidden ? FormatEffect.On : FormatEffect.Off;
        // 同一个字，中文、日文的写法不一样，要说清楚。
        format.LanguageTag = "zh-CN";
        return inks[look] = format;
    }
}
