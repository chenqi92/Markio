using Markio.Design;
using Markio.Text;
using Markio.Writing;
using Xunit;
using Block = Markio.Writing.Block;

namespace Markio.Tests.Writing;

public class TableTests : DesktopBench
{
    /// <summary>每一格从哪里开始、到哪里为止，照字宽和间距加出来。</summary>
    private static List<(double Left, double Right)> Cells(Sheet.Row row, string text)
    {
        var (words, ruler, x, at) = (text.Substring(row.Start, row.Length).TrimEnd('\n'), new EvenRuler(), 0.0, 0);
        var spots = new double[words.Length + 1];
        while (at < words.Length)
        {
            var look = row.Look.Runs.FirstOrDefault(it => it.Range.Contains(at)) is { Range.IsEmpty: false } run ? run.Look : row.Look.Text;
            spots[at] = x;
            x += ruler.Width(words.Substring(at, 1), [new Dressed(new Span(0, 1), look)]);
            at++;
        }
        spots[words.Length] = x;
        return [.. row.Look.Cells.Select(it => (spots[it.Range.Start], spots[it.Range.End]))];
    }

    private const string Small = "| 茶 | 水温 | 头一泡 |\n| :-- | :-: | --: |\n| 龙井 | 80 | 40 秒 |\n| 白毫银针 | 90 | 60 秒 |\n\n完";

    [Theory]
    [InlineData("native")]
    [InlineData("ink")]
    [InlineData("manuscript")]
    [InlineData("celadon")]
    public void 每一栏对齐(string skin) => Writing(Small, open =>
    {
        var page = open.Editor.Page;
        open.Paper.Choose(open.Paper.Text.Length);
        var rows = ((int[])[0, 2, 3]).Select(it => open.Paper.Sheet.Rows[it]).ToList();
        Assert.All(rows, it => Assert.False(it.Look.IsWrapped));
        var cells = rows.ConvertAll(it => Cells(it, open.Paper.Text));
        var edge = page.TablePad;
        // 头一栏靠左、第二栏居中、第三栏靠右。
        Assert.All(cells, it => Assert.Equal(edge, it[0].Left, 1));
        Assert.All(cells, it => Assert.Equal((cells[0][1].Left + cells[0][1].Right) / 2, (it[1].Left + it[1].Right) / 2, 1));
        Assert.All(cells, it => Assert.Equal(cells[0][2].Right, it[2].Right, 1));
        // 表格和正文一样宽。
        Assert.InRange(cells[0][2].Right + edge, page.Width - 3, page.Width);
    }, Skins.Page(skin));

    private const string Long = "一个很长很长放不下的格子还要更长";

    [Fact]
    public void 放不下的表格光标在哪一行哪一行露出原文()
    {
        var row = $"| {Long} | {Long} | {Long} |";
        Writing($"{row}\n| --- | --- | --- |\n{row}\n\n完", open =>
        {
            var place = open.Paper.Text.LastIndexOf(row, StringComparison.Ordinal);
            open.Paper.Choose(open.Paper.Text.Length);
            Assert.True(open.Paper.Look(place).IsFolded);
            open.Paper.Choose(place + 4);
            Assert.False(open.Paper.Look(place).IsFolded);
            Assert.True(open.Paper.Look(0).IsFolded);
            open.Paper.Choose(open.Paper.Text.Length);
            Assert.True(open.Paper.Look(place).IsFolded);
        });
    }

    [Fact]
    public void 光标走了那一行就收起来_不管怎么走的()
    {
        var row = $"| {Long} | {Long} | {Long} |";
        Writing($"前\n\n{row}\n| --- | --- | --- |\n{row}", open =>
        {
            // 篇末那一行，光标停在最后也是在写它。
            open.Paper.Choose(open.Paper.Text.Length);
            var place = open.Paper.Text.LastIndexOf(row, StringComparison.Ordinal);
            Assert.False(open.Paper.Look(place).IsFolded);
            open.Paper.Choose(1);
            open.Paper.Put("\n多\n几\n行");
            // 光标在表格里的时候撤销上面的，光标跟着去了上面。
            open.Paper.Choose(open.Paper.Text.Length);
            open.Editor.Undo();
            Assert.True(open.Paper.Look(open.Paper.Text.LastIndexOf(row, StringComparison.Ordinal)).IsFolded);
            open.Paper.Choose(open.Paper.Text.Length);
            open.Editor.Write(false);
            Assert.True(open.Paper.Look(place).IsFolded);
        });
    }

    [Fact]
    public void 改窄以后别的行也恢复()
    {
        Writing($"| 甲 | 乙 |\n| --- | --- |\n| 短 | 短 |\n| {Long}{Long}{Long} | 短 |\n\n完", open =>
        {
            open.Paper.Choose(open.Paper.Text.Length);
            Assert.True(open.Paper.Look(0).IsWrapped);
            var from = open.Paper.Text.IndexOf(Long, StringComparison.Ordinal);
            open.Paper.Choose(from, from + Long.Length * 3);
            open.Paper.Put("短");
            open.Paper.Choose(open.Paper.Text.Length);
            Assert.All(open.Paper.Sheet.Rows, it => Assert.False(it.Look.IsWrapped));
            Assert.True(open.Paper.Sheet.Rows[0].Look.Height > 20);
            Assert.True(open.Paper.Sheet.Rows[2].Look.Height > 20);
            var cells = ((int[])[0, 2, 3]).Select(it => Cells(open.Paper.Sheet.Rows[it], open.Paper.Text)).ToList();
            Assert.All(cells, it => Assert.Equal(cells[0][1].Left, it[1].Left, 1));
        });
    }

    [Fact]
    public void 提示块的末一行也留着边() => Writing("> [!tip] 题\n> 一\n> 二\n\n完", open =>
    {
        open.Paper.Choose(open.Paper.Text.Length);
        var rows = open.Paper.Sheet.Rows;
        Assert.All(rows.Take(3), it => Assert.IsType<Block.Callout>(it.Look.Block));
        Assert.True(rows[0].Look.SpaceAbove > 0);
        Assert.Equal(rows[0].Look.SpaceAbove, rows[2].Look.SpaceBelow);
        Assert.Equal(0, rows[1].Look.SpaceBelow);
    });
}
