using System.Text.Json;
using Markio.Design;
using Markio.Writing;
using Xunit;

namespace Markio.Tests.Writing;

public class DiagramLookTests
{
    public static TheoryData<string> Files => [.. Skins.All.Select(it => it.File)];

    [Theory]
    [MemberData(nameof(Files))]
    public void 每套主题的颜色都给得出来_字看得清(string file)
    {
        var skin = Skins.All.First(it => it.File == file).Skin;
        foreach (var isDark in (bool[])[false, true])
        {
            using var data = JsonDocument.Parse(DiagramLook.Of(skin, 17, isDark));
            var theme = data.RootElement.GetProperty("themeVariables");
            double Contrast(string one, string other) => Tone.Hex(theme.GetProperty(one).GetString()).Contrast(Tone.Hex(theme.GetProperty(other).GetString()));
            Assert.True(Contrast("primaryTextColor", "primaryColor") > 4.5);
            Assert.True(Contrast("noteTextColor", "noteBkgColor") > 4.5);
            for (var at = 0; at < 8; at++)
            {
                Assert.True(Contrast($"cScaleLabel{at}", $"cScale{at}") >= 4.5, $"{file} {isDark} 第 {at} 块 {Contrast($"cScaleLabel{at}", $"cScale{at}"):0.0}");
                Assert.True(Contrast("pieSectionTextColor", $"pie{at + 1}") >= 4.5, $"{file} {isDark} 饼图第 {at} 块 {Contrast("pieSectionTextColor", $"pie{at + 1}"):0.0}");
            }
            Assert.True(Enumerable.Range(1, 12).Select(at => theme.GetProperty($"pie{at}").GetString()).Distinct().Count() >= 3, $"{file} {isDark}");
            Assert.Equal("strict", data.RootElement.GetProperty("securityLevel").GetString());
            Assert.Equal("15px", theme.GetProperty("fontSize").GetString());
        }
    }

    [Fact]
    public void 原文当字交过去_回来的话读得懂()
    {
        // 里面写了引号、反斜杠、换行、收尾的标签，都不能变成程序。
        var call = DiagramLook.Call(7, "a\"]);alert(1)//\\\n</script>\u2028", "{}", "{}");
        Assert.StartsWith("markioDraw(7, \"", call, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", call, StringComparison.Ordinal);
        Assert.DoesNotContain("</script>", call, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2028", call, StringComparison.Ordinal);
        Assert.DoesNotContain("a\"]", call, StringComparison.Ordinal);
        Assert.Equal((7, null), DiagramLook.Read("""{"id":7,"error":"Parse error"}"""));
        var (id, drawing) = DiagramLook.Read("""{"id":8,"width":20,"height":10,"svg":"<svg/>","svgDark":"<svg />","png":"AQI=","pngDark":"Aw=="}""");
        Assert.Equal((8, 20.0, 10.0, "<svg/>", 2, 1), (id, drawing!.Width, drawing.Height, drawing.Svg, drawing.Png.Length, drawing.PngDark.Length));
    }

    [Fact]
    public void 那一页不许从外面取东西()
    {
        Assert.Contains("default-src 'none'", DiagramLook.Page);
        Assert.DoesNotContain("connect-src", DiagramLook.Page);
        Assert.DoesNotContain("http", DiagramLook.Page.Replace("http-equiv", "", StringComparison.Ordinal));
    }
}
