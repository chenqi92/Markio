using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI.Text;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace Markio.Ui;

/// <summary>一本书的封面，宽是 <c>width</c>，高照比例来。</summary>
internal sealed partial class CoverView : Canvas
{
    private readonly Look look;
    private readonly double unit;

    public CoverView(Book book, double width, Look? look = null)
    {
        this.look = look ?? Worn.Look;
        var (scale, color) = (width / CoverArt.Width, this.look.Cover(book.Color));
        // 印在封面上的字照封面宽度的百分之一算。
        unit = width / 100;
        (Width, Height) = (width, Math.Round(CoverArt.Height * scale));
        Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, Width, Height) };
        var marks = Worn.Covers.Marks(this.look.Skin.Slot.Cover, book.Color);
        foreach (var mark in marks) Children.Add(Draw(mark, color, scale));
        Print(book, color, marks);
    }

    private Path Draw(CoverArt.Mark mark, Tone color, double scale)
    {
        var path = new Path { Data = Shapes.Geometry(mark.Path, scale, isEvenOdd: mark.IsEvenOdd) };
        if (mark.IsBurn)
        {
            // 晒印四角压暗，中间保持原色。
            var burn = new RadialGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute, Center = new Windows.Foundation.Point(75 * scale, 92 * scale), GradientOrigin = new Windows.Foundation.Point(75 * scale, 92 * scale),
                RadiusX = 143 * scale, RadiusY = 143 * scale,
            };
            burn.GradientStops.Add(new GradientStop { Offset = 0.62, Color = Tone.Black.Faded(0).Color() });
            burn.GradientStops.Add(new GradientStop { Offset = 1, Color = Tone.Black.Faded(0.26).Color() });
            path.Fill = burn;
        }
        else if (mark.Fill is { } fill) path.Fill = Worn.Brush(CoverArt.Paint(fill, color, look).Faded(mark.FillAlpha));
        if (mark.Stroke is { } stroke)
        {
            (path.Stroke, path.StrokeThickness) = (Worn.Brush(CoverArt.Paint(stroke, color, look).Faded(mark.StrokeAlpha)), mark.Thickness * scale);
            if (mark.IsRound) (path.StrokeStartLineCap, path.StrokeEndLineCap) = (PenLineCap.Round, PenLineCap.Round);
        }
        if (mark.Clip is { } clip) path.Clip = Box(clip, scale);
        return path;
    }

    /// <summary>系统只能裁成方的；数据里要裁的也都是方的。</summary>
    private static RectangleGeometry Box(Outline outline, double scale)
    {
        var dots = outline.Steps.Where(it => it.Kind != Outline.Kind.Close).Select(it => it.End).ToList();
        var (left, top) = (dots.Min(it => it.X) * scale, dots.Min(it => it.Y) * scale);
        return new RectangleGeometry { Rect = new Windows.Foundation.Rect(left, top, dots.Max(it => it.X) * scale - left, dots.Max(it => it.Y) * scale - top) };
    }

    /// <summary>书名印在哪里、多大，跟着封面的画法走；墨色按封面矢量数据算，保证与底色对比度不低于 4.5。</summary>
    private void Print(Book book, Tone color, IReadOnlyList<CoverArt.Mark> marks)
    {
        var (style, high) = (look.Skin.Slot.Cover, Height / unit);
        var (spot, preferred) = CoverContrast.TitleLayout(style);
        var on = CoverContrast.TitleInk(marks, spot, preferred, color, look);
        switch (style)
        {
            case "thread":
                // 每个字一格，不管哪种字体都不会撑出书签。
                var letters = Letters(book.Name, 8);
                var size = Math.Min(12.5, 78 / (letters.Count * 1.18));
                var top = 8.67 + (89.33 - letters.Count * size * 1.18) / 2;
                for (var at = 0; at < letters.Count; at++) Put(letters[at], 8.67, top + at * size * 1.18, 22.67, size, 600, on, TextAlignment.Center);
                break;
            case "exercise":
                var words = Letters(book.Name, 5);
                for (var at = 0; at < words.Count; at++) Put(words[at], 15 + at * 14.27, 38.67 + (16.67 - 12 * 1.18) / 2, 14.27, 12, 400, on, TextAlignment.Center);
                break;
            case "glaze":
                Put(book.Name, 4, high - 9.4 - 11 * 1.18, 92, 11, 500, on, TextAlignment.Center, spacing: 60);
                break;
            case "photogram":
                Put(book.Name, 7, high - 3.6 - 10.5 * 1.18, 86, 10.5, 500, on, spacing: 60);
                break;
            case "plate":
                var countOn = CoverContrast.TitleInk(marks, new Outline.Dot(30, 30), Use.CoverInk, color, look);
                Put(book.Count.ToString("000"), 11.3, 16.5, 60, 9.3, 500, countOn, voice: Voice.Mono);
                Put(book.Name, 11.5, high - 14 - 13.5 * 1.18, 80, 13.5, 650, on);
                break;
            case "cloth":
                var cloth = book.Name.Length > 8 ? 14 : 19;
                Put(book.Lines(74.0 / cloth), 16, 13, 76, cloth, 800, on, lines: 3);
                break;
            case "block":
                var glyphOn = CoverContrast.TitleInk(marks, new Outline.Dot(45, 55), Use.CoverInk, color, look);
                Put(book.Glyph, 9, 6, 88, 52, 800, glyphOn);
                Put(book.Name, 11, high - 10 - 15 * 1.18, 81, 15, 700, on);
                break;
            default:
                Put(book.Glyph, 12, 15, 86, 50, 800, color);
                Put(book.Name, 13, high - 12 - 11.5 * 1.18, 77, 11.5, 600, on);
                break;
        }
    }

    private static List<string> Letters(string name, int most) => [.. name.EnumerateRunes().Take(most).Select(it => it.ToString())];

    /// <summary>字跟着封面大小走，不跟系统字号：放大了会印到封面外面去，书名在读屏里另有一份。</summary>
    private void Put(string text, double x, double y, double width, double size, int weight, Tone color, TextAlignment align = TextAlignment.Left, int spacing = 0, int lines = 1, Voice voice = Voice.Heading)
    {
        var words = new TextBlock
        {
            Text = text, FontFamily = Worn.Family(voice, look.Skin), FontSize = size * unit, FontWeight = new FontWeight((ushort)weight), Foreground = Worn.Brush(color), Width = width * unit,
            TextAlignment = align, CharacterSpacing = spacing, LineHeight = size * unit * 1.18, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, IsTextScaleFactorEnabled = false,
            TextWrapping = lines > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap, MaxLines = lines, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        SetLeft(words, x * unit);
        SetTop(words, y * unit);
        Children.Add(words);
    }
}
