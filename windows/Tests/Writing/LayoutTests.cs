using System.Diagnostics;
using Markio.Text;
using Markio.Writing;
using Xunit;
using Xunit.Abstractions;

namespace Markio.Tests.Writing;

/// <summary>源码那一面的排法：折行、几截、多远、收着的行、上下走。</summary>
public class LayoutTests(ITestOutputHelper output)
{
    /// <summary>西文一格 10，汉字 18，不是正好两格，和真的字体一样对不齐。</summary>
    private sealed class Ruler : ICodeRuler
    {
        public int Asked { get; private set; }
        public double Cell => 10;

        public double Width(string letter)
        {
            Asked++;
            return letter[0] is '\u200B' ? 0 : letter.Length > 1 || letter[0] >= 0x2E80 ? 18 : 10;
        }
    }

    private static (Draft Draft, CodeLayout Layout) Lay(string text, double room = double.PositiveInfinity)
    {
        var draft = new Draft(text, isPlain: true);
        var layout = new CodeLayout(draft, new Ruler());
        layout.Use(room);
        return (draft, layout);
    }

    private static string[] Shown(Draft draft, CodeLayout layout) => [.. Enumerable.Range(0, layout.Count).Select(at => draft.Words(layout.Row(at).Range))];

    [Fact]
    public void 不折行_一行文字就是一行()
    {
        var (draft, layout) = Lay("一\r\ntwo\n\n末");
        Assert.Equal(["一", "two", "", "末"], Shown(draft, layout));
        Assert.Equal((3, 2, 1, 0), (layout.At(draft.Length), layout.At(7), layout.At(5), layout.At(1)));
        Assert.Equal((0, 18, 28), (layout.X(layout.Row(3), 8), layout.X(layout.Row(3), 9), Lay("好a").Layout.X(new CodeRow(0, 0, new Span(0, 2), true), 2)));
        Assert.Equal(30, layout.Widest);
    }

    [Fact]
    public void 西文在词中间不断开_汉字哪里都能折_标点不放在行首()
    {
        Assert.Equal(["one two ", "three"], Split("one two three", 100));
        Assert.Equal(["abcdefghij", "klm"], Split("abcdefghijklm", 100));
        Assert.Equal(["一二三四", "五，六"], Split("一二三四五，六", 90));
        Assert.Equal(["一二三四", "五。"], Split("一二三四五。", 90));
        // 词后面的一个空格可以伸出去，不拿到下一行开头。
        Assert.Equal(["abcdefghij ", "k"], Split("abcdefghij k", 100));
        Assert.Equal(["a汉字汉字", "汉"], Split("a汉字汉字汉", 90));

        string[] Split(string text, double room)
        {
            var (draft, layout) = Lay(text, room);
            return Shown(draft, layout);
        }
    }

    /// <summary>全是西文的走近路，和一个字一个字走的折在一样的地方。</summary>
    [Fact]
    public void 全是西文的行_折的地方和慢慢走一样()
    {
        var random = new Random(3);
        string[] bits = ["a", "word", " ", "  ", "/", "-x", ",", "(", ")", "longlonglongword", "|"];
        for (var step = 0; step < 400; step++)
        {
            var text = string.Concat(Enumerable.Range(0, 30).Select(_ => bits[random.Next(bits.Length)]));
            // 末尾添一个占一格的字，就只能慢慢走，前面折的地方应该一样。
            var (even, slow) = (Lay(text + "z", 100), Lay(text + "é", 100));
            Assert.Equal([.. Shown(even.Draft, even.Layout).Select(it => it.Replace('z', 'é'))], Shown(slow.Draft, slow.Layout));
        }
    }

    [Fact]
    public void 制表符到下一个四的倍数_切成两截画()
    {
        var (_, layout) = Lay("\tab\t好\tc");
        var row = layout.Row(0);
        Assert.Equal([new CodePiece(new Span(1, 3), 40), new CodePiece(new Span(4, 5), 80), new CodePiece(new Span(6, 7), 120)], layout.Pieces(row));
        Assert.Equal((40, 80, 98, 120), (layout.X(row, 1), layout.X(row, 4), layout.X(row, 5), layout.X(row, 6)));
        Assert.Equal((0, 1, 1), (layout.Place(row, 19), layout.Place(row, 21), layout.Place(row, 44)));
        Assert.Equal([0, 60, 98], layout.Stops(row));
        Assert.Equal(4, layout.Indent(0));
        Assert.Equal(-1, Lay(" \t").Layout.Indent(0));
    }

    [Fact]
    public void 折过来的半截里有制表符_重新对齐()
    {
        var (draft, layout) = Lay("aaaa bb\t\tccc", 100);
        Assert.Equal(["aaaa ", "bb\t\t", "ccc"], Shown(draft, layout));
        Assert.Equal((40, 80), (layout.X(layout.Row(1), 8), layout.X(layout.Row(1), 9)));
    }

    [Fact]
    public void 点在哪里就是哪里_折行的末尾停在前一个字()
    {
        var (_, layout) = Lay("abcdefghijklm", 100);
        var row = layout.Row(0);
        Assert.Equal((0, 1, 3), (layout.Place(row, 4), layout.Place(row, 6), layout.Place(row, 34)));
        // 第十个字后面已经是下一截的开头了。
        Assert.Equal(9, layout.Place(row, 500));
        Assert.Equal(13, layout.Place(layout.Row(1), 500));
        Assert.Equal((1, 0), (layout.At(10), layout.At(9)));
    }

    [Fact]
    public void 拼在一起的表情不从中间切开()
    {
        const string family = "👨‍👩‍👧";
        var (draft, layout) = Lay($"a{family}b");
        var row = layout.Row(0);
        Assert.Equal(1 + family.Length, layout.Place(row, 25));
        Assert.Equal(28, layout.X(row, 1 + family.Length));
        Assert.Equal(38, layout.X(row, draft.Length));
    }

    [Fact]
    public void 收着的行不占地方_上下走跳过去()
    {
        var (draft, layout) = Lay("甲\n乙\n丙\n丁\n戊");
        layout.Hide([new Span(1, 3)]);
        Assert.Equal(["甲", "丁", "戊"], Shown(draft, layout));
        Assert.Equal((0, 0, 1), (layout.At(2), layout.At(5), layout.At(6)));
        Assert.Equal((0, 0, 1), (layout.Top(0), layout.Top(2), layout.Top(3)));
        Assert.Equal([Span.At(6)], layout.Step(Carets.At(0), 1, false).Ranges);
        // 收在末尾的也一样。
        layout.Hide([new Span(3, 5)]);
        Assert.Equal(["甲", "乙", "丙"], Shown(draft, layout));
    }

    [Fact]
    public void 上下走_走过短的还回到原来那么远()
    {
        var (_, layout) = Lay("abcdef\nx\nabcdef");
        var carets = layout.Step(Carets.At(5), 1, false);
        Assert.Equal([Span.At(8)], carets.Ranges);
        carets = layout.Step(carets, 1, false);
        Assert.Equal([Span.At(14)], carets.Ranges);
        Assert.Equal([Span.At(15)], layout.Step(carets, 1, false).Ranges);
        // 左右走过就照新的地方算。
        layout.Forget();
        Assert.Equal([new Span(8, 14)], layout.Step(Carets.At(14), -1, true).Ranges);
        Assert.Equal([Span.At(0)], layout.Step(Carets.At(3), -1, false).Ranges);
    }

    [Fact]
    public void 折着的一行里_上下走是走到上一截下一截()
    {
        var (_, layout) = Lay("abcdefghijklmnopqrst\nz", 100);
        Assert.Equal([Span.At(13)], layout.Step(Carets.At(3), 1, false).Ranges);
        Assert.Equal([Span.At(3)], layout.Step(Carets.At(13), -1, false).Ranges);
    }

    [Fact]
    public void 改过字_只重数那几行_和从头数的一样()
    {
        var random = new Random(7);
        string[] bits = ["甲乙丙", "a", "word ", "\n", "\r\n", "\t", "，", "长长的一句话在这里，", "👍🏽"];
        foreach (var room in (double[])[100, double.PositiveInfinity])
        {
            var draft = new Draft(string.Concat(Enumerable.Range(0, 60).Select(_ => bits[random.Next(bits.Length)])), isPlain: true);
            var layout = new CodeLayout(draft, new Ruler());
            layout.Use(room);
            for (var step = 0; step < 300; step++)
            {
                var from = random.Next(draft.Length + 1);
                var edit = new TextEdit(new Span(from, Math.Min(draft.Length, from + random.Next(12))), random.Next(3) == 0 ? "" : bits[random.Next(bits.Length)]);
                draft.Edit(edit.Range, edit.Text);
                layout.Edited([edit]);
                var fresh = new CodeLayout(draft, new Ruler());
                fresh.Use(room);
                Assert.Equal(Shown(draft, fresh), Shown(draft, layout));
            }
        }
    }

    [Fact]
    public void 几处一起改_撤销_也对得上()
    {
        var (draft, layout) = Lay(string.Join('\n', Enumerable.Repeat("甲乙丙丁戊己", 40)), 80);
        var change = new TextChange([new TextEdit(new Span(100, 110), "x\ny\nz"), new TextEdit(new Span(50, 52), ""), new TextEdit(Span.At(3), "\n")]);
        draft.Edit(change);
        layout.Edited([.. change.Edits]);
        Check();
        layout.Edited([.. draft.Undo()!.Edits]);
        Check();

        void Check()
        {
            var fresh = new CodeLayout(draft, new Ruler());
            fresh.Use(80);
            Assert.Equal(Shown(draft, fresh), Shown(draft, layout));
        }
    }

    [Fact]
    public void 上面多了几行_说得出多了几行()
    {
        var (draft, layout) = Lay("1\n2\n3\n4\n5\n6");
        draft.Edit(Span.At(2), "新\n新\n");
        Assert.Equal(2, layout.Edited([new TextEdit(Span.At(2), "新\n新\n")], top: 4));
        draft.Edit(new Span(0, 4), "");
        Assert.Equal(-2, layout.Edited([new TextEdit(new Span(0, 4), "")], top: 5));
        // 正看着的那一行里改的，不挪。
        draft.Edit(Span.At(draft.Length), "\n7");
        Assert.Equal(0, layout.Edited([new TextEdit(Span.At(draft.Length - 2), "\n7")], top: 1));
    }

    [Fact]
    public void 折着的几行跟着字挪()
    {
        var (draft, layout) = Lay("# 甲\n一\n二\n# 乙\n三");
        layout.Hide([new Span(1, 3)]);
        draft.Edit(Span.At(0), "头\n");
        layout.Edited([new TextEdit(Span.At(0), "头\n")]);
        Assert.Equal(["头", "# 甲", "# 乙", "三"], Shown(draft, layout));
    }

    [Fact]
    public void 选一列_过了行尾接着往外数()
    {
        var (_, layout) = Lay("好的\nab");
        Assert.Equal((0, 2, 4, 6), (layout.Column(layout.Row(0), 3), layout.Column(layout.Row(0), 20), layout.Column(layout.Row(0), 37), layout.Column(layout.Row(0), 56)));
        Assert.Equal(9, layout.Column(layout.Row(1), 90));
    }

    [Fact]
    public void 很长很长的一行_从中间量和从头量一样()
    {
        var text = string.Concat(Enumerable.Range(0, 5000).Select(at => at % 7 == 0 ? "好" : at % 11 == 0 ? "👍" : "x"));
        var (_, layout) = Lay(text);
        var row = layout.Row(0);
        var x = 0.0;
        for (var at = 0; at < text.Length;)
        {
            if (at % 97 == 0) Assert.Equal(x, layout.X(row, at), 3);
            var next = char.IsHighSurrogate(text[at]) ? at + 2 : at + 1;
            var width = next - at == 2 || text[at] == '好' ? 18 : 10;
            if (at % 97 == 0) Assert.Equal(at, layout.Place(row, x + width / 2.0 - 1));
            (x, at) = (x + width, next);
        }
        Assert.Equal(x, layout.Widest, 3);
        var pieces = layout.Pieces(row, 30_000, 30_500);
        Assert.InRange(pieces[0].X, 29_900, 30_000);
        Assert.InRange(pieces[0].Range.Length, 20, 70);
    }

    [Fact]
    public void 点两下选一个词_点行号选整行()
    {
        var (_, layout) = Lay("let 名字 = 1;\n第二行\n");
        Assert.Equal((new Span(0, 3), new Span(4, 6), new Span(7, 8)), (layout.Word(1), layout.Word(5), layout.Word(7)));
        Assert.Equal((new Span(12, 16), new Span(0, 16)), (layout.Whole(1, 1), layout.Whole(1, 0)));
    }

    [Fact]
    public void 二十兆的日志_摆好和打一个字都够快()
    {
        var line = "2026-12-23 08:00:00.000 INFO  server/request.go:128 处理完一条请求 id=000000 status=200 took=12ms\n";
        var text = string.Concat(Enumerable.Repeat(line, 20 * (1 << 20) / System.Text.Encoding.UTF8.GetByteCount(line)));
        var draft = new Draft(text, isPlain: true, "log");
        var ruler = new Ruler();
        _ = draft.Lines;
        var layout = new CodeLayout(draft, ruler);
        var watch = Stopwatch.StartNew();
        layout.Use(700);
        _ = layout.Count;
        var laid = watch.Elapsed.TotalMilliseconds;
        // 头几下要等编译，看中间那一下。
        var keys = new List<double>();
        for (var at = 0; at < 21; at++)
        {
            var place = draft.Length / 2 + at;
            watch.Restart();
            draft.Edit(Span.At(place), "x");
            layout.Edited([new TextEdit(Span.At(place), "x")], 10);
            _ = layout.Row(layout.At(place));
            keys.Add(watch.Elapsed.TotalMilliseconds);
        }
        keys.Sort();
        output.WriteLine($"{draft.Lines.Count} 行，折成 {layout.Count} 行：摆好 {laid:F0} 毫秒，一个字 {keys[10]:F1} 毫秒，问了 {ruler.Asked} 次宽窄");
        Assert.InRange(laid, 0, 3000);
        Assert.InRange(keys[10], 0, 48);
        Assert.InRange(ruler.Asked, 0, 100);
    }
}
