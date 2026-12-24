using System.Text.Json.Nodes;
using Markio.Text;
using Xunit;

namespace Markio.Tests.Text;

public class LineTests
{
    private static List<Case> All => Case.Load("lines.json", "text", "lines", "folds", "language", "do", "result");

    [Fact]
    public void 每条用例都查了一样()
    {
        foreach (var item in All) Assert.True(new[] { "lines", "folds", "do" }.Any(item.Has), item.Name);
    }

    [Fact]
    public void 怎么切成行()
    {
        foreach (var item in All.Where(it => it.Has("lines")))
        {
            var (text, want) = (item.Text("text"), Case.Strings(item["lines"]));
            var lines = new LineIndex(text);
            Assert.Equal((IEnumerable<string>)[item.Name, .. want], [item.Name, .. Enumerable.Range(0, lines.Count).Select(at => text.Cut(lines.Range(at)))]);
            Assert.Equal(lines, new Draft(text, isPlain: true).Lines);
        }
    }

    [Fact]
    public void 行工具()
    {
        foreach (var item in All.Where(it => it.Has("do")))
        {
            var (from, tool) = (new Marked(item.Text("text"), hasCarets: true), Enum.Parse<LineTool>(item.Text("do").Replace("_", ""), ignoreCase: true));
            var change = tool.Change(from.Text, [.. from.Carets.Select(it => it.Range)], item.TryText("language"));
            var result = change is null ? null : Marked.Put(change.Carets.Select(Carets.Caret.Over), from.Text.With(change.Edits));
            Assert.Equal((item.Name, item.TryText("result")), (item.Name, result));
        }
    }

    [Fact]
    public void 哪几段能折()
    {
        foreach (var item in All.Where(it => it.Has("folds")))
        {
            var text = item.Text("text");
            var folds = Folding.All(text, new LineIndex(text), item.TryText("language"));
            var want = ((JsonArray)item["folds"]!).Select(it => string.Join('-', it!.AsArray().Select(at => at!.ToString())));
            Assert.Equal((IEnumerable<string>)[item.Name, .. want], [item.Name, .. folds.Select(it => $"{it.Line}-{it.First}-{it.Last}")]);
        }
    }

    /// <summary>改一处只动后面的，和从头数的一样。</summary>
    [Fact]
    public void 随便改几处_行号一直对得上()
    {
        var dice = new Dice(31);
        string[] pieces = ["a", "\n", "\r", "\r\n", "\n\n", "茶", "\r\r\n", ""];
        for (var round = 0; round < 400; round++)
        {
            var draft = new Draft(Pick(20), isPlain: true);
            _ = draft.Lines;
            for (var step = 0; step < 12; step++)
            {
                var (text, edits, at) = (draft.Text, new List<TextEdit>(), 0);
                for (var count = dice.Roll(1, 4); count > 0 && at <= text.Length; count--)
                {
                    var start = dice.Roll(at, text.Length);
                    var end = dice.Roll(start, Math.Min(text.Length, start + 3));
                    edits.Add(new TextEdit(new Span(start, end), Pick(3)));
                    // 同一个位置插两次，说不清谁先谁后。
                    at = end + dice.Roll(start == end ? 1 : 0, 2);
                }
                edits.Reverse();
                draft.Edit(new TextChange([.. edits]));
                Assert.Equal(text.With(edits), draft.Text);
                Assert.True(new LineIndex(draft.Text).Equals(draft.Lines), $"{text.Show()} 改成 {draft.Text.Show()}");
                if (dice.Chance(0.2))
                {
                    draft.Undo();
                    Assert.Equal(new LineIndex(draft.Text), draft.Lines);
                }
            }
        }

        string Pick(int most) => string.Concat(Enumerable.Range(0, dice.Roll(0, most)).Select(_ => pieces[dice.Roll(0, pieces.Length - 1)]));
    }

    [Fact]
    public void 位置换成行号()
    {
        var lines = new LineIndex("甲\r\n乙\n");
        Assert.Equal([0, 0, 0, 1, 1, 2], Enumerable.Range(0, 6).Select(lines.LineAt));
        Assert.Equal((3, 5), (lines.Count, lines.Length));
    }

    [Fact]
    public void 排到一半不要了就停()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        var text = string.Concat(Enumerable.Range(0, 20_000).Select(at => $"{at * 7919 % 20_000}\n"));
        foreach (var tool in (LineTool[])[LineTool.Sort, LineTool.SortNumber, LineTool.Unique, LineTool.Trim])
        {
            Assert.ThrowsAny<OperationCanceledException>(() => tool.Change(text, [Span.At(0)], cancel: stop.Token));
        }
    }

    /// <summary>那一行那一列正好在一个字中间的，退到字的前面，接着打字才不会把表情拆开。</summary>
    [Theory]
    [InlineData(LineTool.Reverse, "a|b\n🚀", "|🚀\nab"), InlineData(LineTool.SortDown, "bb|\n👩‍🚀", "|👩‍🚀\nbb")]
    [InlineData(LineTool.Reverse, "ab|c\nae\u0301x", "a|e\u0301x\nabc"), InlineData(LineTool.Upper, "ŉ|🚀", "ʼ|N🚀"), InlineData(LineTool.Upper, "ßab🚀|", "SSAB|🚀")]
    public void 光标不落在一个字中间(LineTool tool, string before, string after)
    {
        var at = before.IndexOf('|');
        var text = before.Remove(at, 1);
        var change = tool.Change(text, [Span.At(at)])!;
        var now = Edits.Apply(change.Edits, text);
        Assert.Equal(after, now.Insert(Assert.Single(change.Carets).Start, "|"));
    }
}
