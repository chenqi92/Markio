using Markio.Handwriting;
using Markio.Tests.Writing;
using Xunit;

namespace Markio.Tests.Handwriting;

public class InkTests : DesktopBench
{
    private static InkStroke Stroke(Pen pen, double x, double y, double toX, double toY, int count = 20) =>
        new(pen, [.. Enumerable.Range(0, count + 1).Select(at => new InkPoint(x + (toX - x) * at / count, y + (toY - y) * at / count, at / 100.0, 3, 3))]);

    private static InkBoard Board(params InkStroke[] strokes)
    {
        var board = new InkBoard { Width = 390 };
        foreach (var stroke in strokes) board.Add(stroke);
        return board;
    }

    [Fact]
    public void 存了再读回来一样()
    {
        var board = Board(Stroke(Pen.Ink, 40, 100, 240, 130), Stroke(Pen.Marker, 40, 120, 240, 120), Stroke(Pen.Red, 10, 140, 12, 141));
        var back = Assert.IsType<InkFile>(InkFile.Parse(board.File().Svg()));
        Assert.Equal([Pen.Ink, Pen.Marker, Pen.Red], back.Strokes.Select(it => it.Pen));
        Assert.Equal(390, back.Width);
        Assert.InRange(back.Height, 130, 170);
        foreach (var (one, other) in board.Strokes.Zip(back.Strokes))
        {
            Assert.Equal(one.Points.Select(it => Math.Round(it.X, 3)), other.Points.Select(it => it.X));
            Assert.Equal(one.Outline.Steps.Count, other.Outline.Steps.Count);
        }
        Assert.Null(InkFile.Parse("<svg/>"u8.ToArray()));
    }

    /// <summary>别的软件打开看到的，就是这几条路径。</summary>
    [Fact]
    public void 写出来的是合格的图()
    {
        var svg = System.Xml.Linq.XDocument.Parse(System.Text.Encoding.UTF8.GetString(Board(Stroke(Pen.Ink, 10, 50, 100, 50), Stroke(Pen.Marker, 10, 50, 100, 50)).File().Svg()));
        var paths = svg.Root!.Elements().Where(it => it.Name.LocalName == "path").ToList();
        Assert.Equal(2, paths.Count);
        // 荧光笔压在字下面。
        Assert.Equal("#f2c94c", paths[0].Attribute("fill")!.Value);
        Assert.All(paths, it => Assert.NotEmpty(Markio.Design.Outline.Parse(it.Attribute("d")!.Value).Steps));
    }

    [Fact]
    public void 橡皮从中间擦过去断成两截_算一步()
    {
        // 写得快，两点隔得很远。
        var board = Board(Stroke(Pen.Ink, 40, 100, 300, 100, count: 2));
        board.StartErasing();
        for (var y = 60; y <= 140; y += 8) board.Erase(170, y, 11);
        board.StopErasing();
        Assert.Equal(2, board.Strokes.Count);
        Assert.All(board.Strokes[0].Points, it => Assert.True(it.X < 160));
        Assert.All(board.Strokes[1].Points, it => Assert.True(it.X > 180));
        board.Undo();
        Assert.Single(board.Strokes);
        board.Redo();
        Assert.Equal(2, board.Strokes.Count);
    }

    [Fact]
    public void 见过笔以后手指就不写了()
    {
        var board = Board();
        Assert.True(board.UsesFinger);
        board.SawPen();
        Assert.False(board.UsesFinger);
        board.UsesFinger = true;
        board.SawPen();
        Assert.True(board.UsesFinger);
    }

    [Fact]
    public void 用力就粗()
    {
        var (light, heavy) = (new Pencil(Pen.Ink, true, 0), new Pencil(Pen.Ink, true, 0));
        for (var at = 0; at < 20; at++)
        {
            light.Add(at * 3, 0, at * 8, 0.1, 0, 1);
            heavy.Add(at * 3, 0, at * 8, 0.9, 0, 1);
        }
        Assert.True(heavy.Points[^1].Width > light.Points[^1].Width + 1.5);
        Assert.False(light.Add(57.1, 0, 200, 0.1, 0, 1), "几乎没动，不用记");
    }

    [Fact]
    public void 新的一张只放一次再写就盖上去() => Writing("前面", async open =>
    {
        open.Paper.Choose(2);
        var sheet = new InkSheet(open.Editor, null);
        Assert.True(await sheet.Save());
        Assert.Equal("前面", open.Paper.Text);
        sheet.Board.Width = 390;
        sheet.Board.Add(Stroke(Pen.Ink, 0, 10, 90, 10));
        Assert.True(await sheet.Save());
        sheet.Board.Add(Stroke(Pen.Ink, 0, 40, 90, 40));
        Assert.True(await sheet.Save());
        var path = Assert.Single(Directory.GetFiles(open.Desk.Folder.File("手写")));
        Assert.Equal(2, InkFile.Parse(File.ReadAllBytes(path))!.Strokes.Count);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(open.Paper.Text, @"!\["));
    });

    [Fact]
    public void 读不出来的不许盖掉() => Writing("前面", async open =>
    {
        open.Desk.Folder.Put("<svg/>", "手写/别处的.svg");
        string? trouble = null;
        open.Model.Troubled += it => trouble = it;
        var sheet = new InkSheet(open.Editor, "手写/别处的.svg");
        Assert.False(await sheet.Load());
        Assert.NotNull(trouble);
        sheet.Board.Add(Stroke(Pen.Ink, 0, 10, 90, 10));
        await sheet.Save();
        Assert.Equal("<svg/>", open.Desk.Folder.Text("手写/别处的.svg"));
    });
}
