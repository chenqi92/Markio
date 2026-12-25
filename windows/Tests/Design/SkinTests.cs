using Markio.Design;
using Markio.Tests.Writing;
using Xunit;

namespace Markio.Tests.Design;

public class SkinTests
{
    public static TheoryData<string> Files => [.. Skins.All.Select(it => it.File)];

    [Fact]
    public void 八套都读得出来()
    {
        Assert.Equal(8, Skins.All.Count);
        Assert.Contains(Skins.All, it => it.Skin.Id == Skin.First);
        Assert.Equal(8, Skins.All.Select(it => it.Skin.Order).Distinct().Count());
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void 用得到的颜色都写了(string file)
    {
        var skin = Skins.Named(file);
        // 正文、按钮、侧栏里的字，在各自的底上都看得清。
        (Use Ink, Use Ground, double Least)[] pairs =
        [
            (Use.Ink, Use.Page, 7), (Use.Ink2, Use.Page, 4.5), (Use.Ink3, Use.Page, 4.5), (Use.Heading, Use.Page, 4.5), (Use.Link, Use.Page, 4.5), (Use.Ink, Use.Raised, 7), (Use.Ink2, Use.List, 4.5),
            (Use.OnAccent, Use.Accent, 4.5), (Use.SideInk, Use.Side, 4.5), (Use.SideWashInk, Use.SideWash, 4.5), (Use.WashInk, Use.Wash, 4.5), (Use.BarInk, Use.Bar, 4.5), (Use.Need, Use.Page, 3), (Use.Bad, Use.Raised, 4.5),
        ];
        foreach (var isDark in (bool[])[false, true])
        {
            // 链接要么颜色不一样，要么画线，总得看得出来。
            Assert.True(skin.Slot.Link == "underline" || skin.Color(Use.Link, isDark) != skin.Color(Use.Ink, isDark), $"{file} 的链接看不出来");
            foreach (var use in Enum.GetValues<Use>()) Assert.True(skin.Color(use, isDark).A > 0, $"{file} 少了 {use}");
            foreach (var (ink, ground, least) in pairs)
            {
                var contrast = skin.Color(ink, isDark).Contrast(skin.Color(ground, isDark));
                Assert.True(contrast >= least, $"{file} {(isDark ? "夜里" : "白天")} {ink} 在 {ground} 上只有 {contrast:0.0}");
            }
        }
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void 每一种封面都画得出来(string file)
    {
        var skin = Skins.Named(file);
        var art = new CoverArt(File.ReadAllText(Path.Combine(Skins.Root, "design", "covers.json")));
        for (var book = 0; book < 12; book++)
        {
            var marks = art.Marks(skin.Slot.Cover, book);
            Assert.NotEmpty(marks);
            foreach (var mark in marks)
            {
                Assert.NotEmpty(mark.Path.Steps);
                foreach (var name in (string?[])[mark.IsBurn ? null : mark.Fill, mark.Stroke])
                {
                    if (name is not null) Assert.True(CoverArt.Paint(name, skin.Cover(book, false), new Look(skin, false)).A > 0, name);
                }
            }
        }
    }

    [Fact]
    public void 全部主题与封面画法书名对比度均达标()
    {
        var art = new CoverArt(File.ReadAllText(Path.Combine(Skins.Root, "design", "covers.json")));
        Assert.NotEmpty(art.Styles);
        foreach (var (file, skin) in Skins.All)
        {
            foreach (var isDark in (bool[])[false, true])
            {
                var look = new Look(skin, isDark);
                foreach (var style in art.Styles)
                {
                    for (var book = 0; book < 12; book++)
                    {
                        var (ink, ground) = CoverContrast.TitlePair(art, look, style, book);
                        var contrast = ink.Contrast(ground);
                        Assert.True(contrast >= CoverContrast.LeastRatio, $"{file} {(isDark ? "夜里" : "白天")} {style}#{book} 书名对比度只有 {contrast:0.00}");
                    }
                }
            }
        }
    }

    [Fact]
    public void 图标都解得开而且在格子里()
    {
        var all = typeof(Glyph).GetFields().Where(it => it.FieldType == typeof(Glyph)).ToList();
        Assert.True(all.Count > 40);
        foreach (var field in all)
        {
            var steps = ((Glyph)field.GetValue(null)!).Shape.Steps;
            Assert.NotEmpty(steps);
            Assert.All(steps.Where(it => it.Kind != Outline.Kind.Close), it =>
            {
                Assert.InRange(it.End.X, 0, Glyph.Side);
                Assert.InRange(it.End.Y, -Glyph.Side, 0);
            });
        }
    }

    [Theory]
    [InlineData("M1 2l3-4h-1.5V.5z", "M1,2 L4,-2 L2.5,-2 L2.5,0.5 Z")]
    [InlineData("m10 10 5 5-5 5", "M10,10 L15,15 L10,20")]
    [InlineData("M0 0q1 1 2 0t2 0", "M0,0 Q1,1 2,0 Q3,-1 4,0")]
    [InlineData("M0 0c0 1 1 2 2 2s2-1 2-2", "M0,0 C0,1 1,2 2,2 C3,2 4,1 4,0")]
    public void 路径的简写都认得(string text, string want)
    {
        static string Dot(Outline.Dot it) => FormattableString.Invariant($"{Math.Round(it.X, 3)},{Math.Round(it.Y, 3)}");
        Assert.Equal(want, string.Join(' ', Outline.Parse(text).Steps.Select(it => it.Kind switch
        {
            Outline.Kind.Move => $"M{Dot(it.One)}",
            Outline.Kind.Line => $"L{Dot(it.One)}",
            Outline.Kind.Quad => $"Q{Dot(it.One)} {Dot(it.Two)}",
            Outline.Kind.Cubic => $"C{Dot(it.One)} {Dot(it.Two)} {Dot(it.Three)}",
            _ => "Z",
        })));
    }
}
