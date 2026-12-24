using Markio.Text;
using Xunit;

namespace Markio.Tests.Text;

/// <summary>不解析的一篇、几处一起改、源码上色。</summary>
public class PlainTests
{
    [Fact]
    public void 隔得远的几处_中间的块原样接着用()
    {
        var page = string.Join('\n', Enumerable.Range(0, 200).Select(at => $"## 第 {at} 节\n\n一段话。\n"));
        var document = new Document(page);
        var before = document.Chunks;
        document.Edit([.. ((int[])[3, 900, 1800]).Select(at => new Step.Patch(document.Starts[document.Starts.LastAt(at)] + 1, "", "茶"))]);
        Assert.Equal(before.Length, document.Chunks.Length);
        Assert.True(document.Chunks.Count(before.Contains) >= before.Length - 9);
    }

    [Theory, InlineData(false), InlineData(true)]
    public void 一起改算一步_撤销重做光标都放回原处(bool isPlain)
    {
        var draft = new Draft("甲\n\n乙\n\n丙\n", isPlain);
        var change = new TextChange([new TextEdit(new Span(6, 7), ""), new TextEdit(new Span(0, 1), "一二")], [Span.At(2), Span.At(7)]);
        draft.Edit(change, [new Span(0, 1), new Span(6, 7)]);
        Assert.Equal("一二\n\n乙\n\n\n", draft.Text);
        Assert.Equal(new TextChange([new TextEdit(Span.At(7), "丙"), new TextEdit(new Span(0, 2), "甲")], [new Span(0, 1), new Span(6, 7)]), draft.Undo());
        Assert.Equal(change.Carets, draft.Redo()!.Carets);
        Assert.Equal("一二\n\n乙\n\n\n", draft.Text);
        draft.Undo();
        Assert.True(draft is { CanUndo: false, Text: "甲\n\n乙\n\n丙\n" });
    }

    [Fact]
    public void 粘贴另算一步()
    {
        var (now, carets) = (100.0, new Carets([Span.At(1), Span.At(3)]));
        var draft = new Draft("a\nb\n", isPlain: true) { Clock = () => TimeSpan.FromSeconds(now += 0.2) };
        foreach (var letter in "(xy") draft.Act(new CaretAction.Type(letter.ToString()), ref carets);
        draft.Act(new CaretAction.Delete(CaretStep.Left), ref carets);
        Assert.Equal("a(x)\nb(x)\n", draft.Text);
        draft.Act(new CaretAction.Paste("z"), ref carets);
        draft.Undo();
        Assert.Equal("a(x)\nb(x)\n", draft.Text);
        Assert.Equal([Span.At(1), Span.At(3)], draft.Undo()!.Carets);
        Assert.True(draft is { CanUndo: false, Text: "a\nb\n" });
    }

    [Fact]
    public void 不涂也不管加粗_只管回车和成对()
    {
        var draft = new Draft("  # 茶\n(", isPlain: true);
        Assert.True(draft.IsPlain && draft.Paint(0, Span.At(0)).Lines.Count == 0 && draft.LinesIn(new Span(0, 5)).Count == 0);
        Assert.Null(draft.Press(TextKey.Strong, new Span(2, 3)) ?? draft.Press(TextKey.Backspace, Span.At(7)));
        Assert.Equal(new TextChange([new TextEdit(Span.At(5), "\n  ")], Span.At(8)), draft.Press(TextKey.Enter, Span.At(5)));
        draft.Edit(Span.At(10), ")");
        Assert.Equal(new TextChange([new TextEdit(new Span(9, 11), "")], Span.At(9)), draft.Press(TextKey.Backspace, Span.At(10)));
        Assert.Equal("  # 茶\n  \n", draft.Text);
    }

    private static Carets Scattered(Dice dice, string text)
    {
        return new Carets(Enumerable.Range(0, dice.Roll(1, 4)).Select(_ => dice.Select(text, 0.5)));
    }

    /// <summary>每一步的文字、行号都和从头来的一样，撤销到底回到原来。</summary>
    [Fact]
    public void 随便改随便撤()
    {
        var dice = new Dice(51);
        CaretAction[] writes = [new CaretAction.Type("茶"), new CaretAction.Type("("), new CaretAction.Type("\""), CaretAction.Enter, new CaretAction.Paste("a\nb"), CaretAction.Tab, CaretAction.BackTab];
        for (var round = 0; round < 150; round++)
        {
            var start = dice.Scramble(30);
            var draft = new Draft(start, isPlain: round % 3 > 0);
            var (text, carets, states) = (start, Scattered(dice, start), new Dictionary<long, string> { [draft.State] = start });
            for (var step = 0; step < 20; step++)
            {
                if (dice.Chance(0.3)) carets = Scattered(dice, text);
                TextChange? change;
                switch (dice.Roll(0, 6))
                {
                    case 0 or 1:
                        var (from, to) = (dice.Select(text, 0.5), dice.Scramble(2));
                        change = from.IsEmpty && to.Length == 0 ? null : new TextChange([new TextEdit(from, to)]);
                        draft.Edit(from, to);
                        break;
                    case 2: change = draft.Undo(); break;
                    case 3: change = draft.Redo(); break;
                    case 4:
                        var way = (CaretStep)dice.Roll(0, 9);
                        CaretAction[] moves = [new CaretAction.Move(way), new CaretAction.Select(way), new CaretAction.Delete(way), CaretAction.AddBelow, CaretAction.Next, CaretAction.All];
                        change = draft.Act(moves[dice.Roll(0, moves.Length - 1)], ref carets);
                        break;
                    default: change = draft.Act(writes[dice.Roll(0, writes.Length - 1)], ref carets); break;
                }
                if (change is not null) text = text.With(change.Edits);
                Assert.Equal(text.Length, draft.Length);
                if (dice.Chance(0.5)) Assert.Equal(text, draft.Text);
                if (dice.Chance(0.5)) Assert.Equal(new LineIndex(text), draft.Lines);
                Assert.True(draft.Holds(text));
                // 同一个数，一定是同一份文字。
                Assert.Equal(text, states.TryAdd(draft.State, text) ? text : states[draft.State]);
                if (change is { Edits.Count: > 0 }) carets = change.Carets.Count > 0 ? new Carets(change.Carets) : Carets.At(dice.Edge(text));
            }
            while (draft.Undo() is not null) { }
            Assert.Equal(start, draft.Text);
            Assert.Equal(start, states[draft.State]);
        }
    }

    [Fact]
    public void 光标怎么动都不出界()
    {
        var dice = new Dice(61);
        for (var round = 0; round < 400; round++)
        {
            var text = dice.Scramble(14);
            var carets = new Carets(Enumerable.Range(0, dice.Roll(1, 4)).Select(_ => Span.At(dice.Edge(text))));
            for (var step = 0; step < 8; step++)
            {
                var (one, other) = ((CaretStep)dice.Roll(0, 9), (CaretStep)dice.Roll(0, 9));
                CaretAction[] all =
                [
                    new CaretAction.Move(one), new CaretAction.Select(other), CaretAction.AddAbove, CaretAction.AddBelow, CaretAction.Next, CaretAction.All, CaretAction.Split,
                    CaretAction.Single, new CaretAction.Box(dice.Roll(0, 4), dice.Roll(0, 6), dice.Roll(0, 4), dice.Roll(0, 6)),
                ];
                (var change, carets) = carets.Act(all[dice.Roll(0, all.Length - 1)], text);
                Assert.Empty(change.Edits);
                var ranges = carets.Ranges;
                Assert.True(ranges.Count > 0 && carets.Main < ranges.Count && ranges.All(it => IsEdge(it.Start) && IsEdge(it.End)), text.Show());
                Assert.True(ranges.Zip(ranges.Skip(1)).All(it => it.First.End < it.Second.Start || it.First.End == it.Second.Start && !it.First.IsEmpty && !it.Second.IsEmpty), $"{ranges}");
            }

            bool IsEdge(int at) => at == text.Length || at >= 0 && at < text.Length && !char.IsLowSurrogate(text[at]);
        }
    }

    [Fact]
    public void 太大的Markdown照样接列表()
    {
        var carets = Carets.At(9);
        Assert.Equal([new TextEdit(Span.At(3), "\n- ")], new Draft("- 茶", isPlain: true, "md").Act(CaretAction.Enter, ref carets).Edits);
        Assert.Equal([new TextEdit(new Span(2, 3), "C")], LineTool.Upper.Change("abc", [new Span(2, 9)])!.Edits);
    }

    // 长文先涂一段

    [Fact]
    public void 长文先涂要的那一段_别的慢慢取()
    {
        var text = string.Concat(Enumerable.Range(0, 300).Select(at => $"## 第 {at} 节\n\n**一段**话。\n\n"));
        var (whole, draft) = (new Draft(text).Paint(0, null).Lines, new Draft(text));
        var paint = draft.Paint(0, null, new Span(0, 100));
        Assert.True(paint.Lines.Count is > 0 and < 40);
        Assert.Equal(whole.Take(paint.Lines.Count), paint.Lines);
        var (lines, at) = (paint.Lines.ToList(), paint.Lines[^1].Range.End);
        while (at < text.Length)
        {
            var more = draft.LinesIn(new Span(at, Math.Min(text.Length, at + 500)));
            lines.AddRange(more);
            at = more[^1].Range.End;
        }
        Assert.Equal(whole, lines.DistinctBy(it => it.Range.Start));
        Assert.Equal(whole.Where(it => it.Range.End > 1000 && it.Range.Start < 1100), draft.Looks(new Span(1000, 1100)));
        // 改过以后，那一次的样子就不能再给了。
        draft.Edit(Span.At(0), "字");
        Assert.Empty(draft.LinesIn(new Span(0, 10)));
        Assert.Single(draft.Paint(paint.Ticket, null).Lines);
    }

    // 源码上色

    private static string Inked(string text, string language) =>
        SourceInk.Runs(text, language).Reverse().Aggregate(text, (now, run) => now.Insert(run.Range.End, $"›{"ksnic"[(int)run.Ink]}").Insert(run.Range.Start, "‹"));

    [Theory]
    [InlineData("cs", "var a = \"茶\"; // 注", "‹var›k a = ‹\"茶\"›s; ‹// 注›c")]
    [InlineData("swift", "let id = 7 // x", "‹let›k id = ‹7›i ‹// x›c")]
    [InlineData("py", "def f(x): # 注\n  '''多\n行'''", "‹def›k ‹f›n(x): ‹# 注›c\n  ‹'''多\n行'''›s")]
    [InlineData("json", "{\"a\": [1.5, true, \"b\"]}", "{‹\"a\"›n: [‹1.5›i, ‹true›k, ‹\"b\"›s]}")]
    [InlineData("yaml", "name: 茶 # 注\nurl: a#b", "‹name›n: 茶 ‹# 注›c\n‹url›n: a#b")]
    [InlineData("html", "<a href=\"x\">if</a>", "<‹a›k ‹href›n=‹\"x\"›s>if</‹a›k>")]
    [InlineData("sql", "SELECT a FROM b -- 注", "‹SELECT›k a ‹FROM›k b ‹-- 注›c")]
    [InlineData("diff", "+加\n-减\n 没变\n@@ 1", "‹+加›s\n‹-减›k\n 没变\n‹@@ 1›n")]
    [InlineData("c", "/* 没收尾", "‹/* 没收尾›c")]
    [InlineData("css", "a { color: red; }", "a { ‹color›n: red; }")]
    public void 代码上色(string language, string text, string want) => Assert.Equal(want, Inked(text, language));

    [Fact]
    public void 照文件名认语言()
    {
        Assert.Equal(("cs", "dockerfile", null, null), (SourceInk.Language("甲/A.cs"), SourceInk.Language("Dockerfile"), SourceInk.Language("a.log"), SourceInk.Language("a.md")));
    }

    /// <summary>只算看得见的几行，跨行的注释也接得上。</summary>
    [Fact]
    public void 只给要的那几行上色()
    {
        var draft = new Draft("/*\n甲\n*/\nvar a;\nvar b;\n", isPlain: true, "cs");
        Assert.Equal([new InkRun(new Span(0, 7), CodeInk.Comment)], SourceInk.Runs(draft, new Span(3, 4), "cs").Select(it => it with { Range = new Span(it.Range.Start, 7) }));
        Assert.Equal([new InkRun(new Span(15, 18), CodeInk.Keyword)], SourceInk.Runs(draft, new Span(15, 21), "cs"));
    }

    /// <summary>长文只画了开头，后半截没画过就在别处被改掉了。</summary>
    [Fact]
    public void 没画过的旧块_不拿新的原文去算()
    {
        const string head = "# 开头\n\n一段\n\n";
        var tail = "```csharp\n" + string.Concat(Enumerable.Repeat("var a = 1; // 很长的一块代码\n", 20_000)) + "```\n";
        var draft = new Draft(head + "中间\n\n" + tail);
        var big = draft.Document.Chunks.First(it => it.Length > 100_000);
        var first = draft.Paint(0, null, new Span(0, head.Length));
        Assert.False(big.IsPainted);
        draft.Edit(new Span(head.Length, draft.Text.Length), "\n短\n");
        var next = draft.Paint(first.Ticket, null);
        // 旧的那一大块比现在的整篇还长，照它去读会读到外面去。
        Assert.False(big.IsPainted);
        Assert.Contains(next.Lines, it => it.Range.Start <= draft.Text.Length - 2 && draft.Text.Length - 2 < it.Range.End);
    }
}
