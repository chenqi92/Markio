using Markio.Text;
using Xunit;

namespace Markio.Tests.Text;

public class DraftTests
{
    /// <summary>时间由测试说了算的一篇。</summary>
    private sealed class Desk
    {
        public Draft Draft { get; }
        public double Now { get; set; } = 100;

        public Desk(string text) => Draft = new Draft(text) { Clock = () => TimeSpan.FromSeconds(Now) };

        /// <summary>一个字一个字地打，每个字隔 0.2 秒。</summary>
        public void Type(string words, int at)
        {
            foreach (var letter in words.EnumerateRunes())
            {
                Now += 0.2;
                Draft.Edit(Span.At(at), letter.ToString());
                at += letter.Utf16SequenceLength;
            }
        }
    }

    [Fact]
    public void 连着打的字算一步()
    {
        var desk = new Desk("茶");
        var draft = desk.Draft;
        Assert.False(draft.CanUndo || draft.CanRedo);
        Assert.Null(draft.Undo() ?? draft.Redo());
        desk.Type("经之源😀", 1);
        Assert.Equal("茶经之源😀", draft.Text);
        Assert.Equal(new TextChange([new TextEdit(new Span(1, 6), "")], Span.At(1)), draft.Undo());
        Assert.True(draft is { Text: "茶", CanUndo: false, CanRedo: true });
        Assert.Equal(new TextChange([new TextEdit(Span.At(1), "经之源😀")], Span.At(6)), draft.Redo());
        Assert.Equal("茶经之源😀", draft.Text);
    }

    [Fact]
    public void 停下来_换了位置_按了键_都另起一步()
    {
        var desk = new Desk("");
        var draft = desk.Draft;
        desk.Type("甲乙", 0);
        desk.Now += 1.5;
        desk.Type("丙", 2);
        desk.Type("丁", 0);
        draft.Press(TextKey.Enter, Span.At(4));
        desk.Type("戊", 6);
        Assert.Equal("丁甲乙丙\n\n戊", draft.Text);
        var seen = new List<string>();
        while (draft.Undo() is not null) seen.Add(draft.Text);
        Assert.Equal(["丁甲乙丙\n\n", "丁甲乙丙", "甲乙丙", "甲乙", ""], seen);
        while (draft.Redo() is not null) { }
        Assert.Equal("丁甲乙丙\n\n戊", draft.Text);
    }

    [Fact]
    public void 打字中间退格也在同一步里()
    {
        var desk = new Desk("茶");
        desk.Type("精", 1);
        desk.Draft.Edit(new Span(1, 2), "");
        desk.Type("经", 1);
        Assert.Equal("茶经", desk.Draft.Text);
        desk.Draft.Undo();
        Assert.True(desk.Draft is { Text: "茶", CanUndo: false });
    }

    [Fact]
    public void 撤销以后再写就没有重做了()
    {
        var desk = new Desk("");
        desk.Type("甲", 0);
        desk.Draft.Undo();
        desk.Type("乙", 0);
        Assert.True(desk.Draft is { Text: "乙", CanRedo: false });
    }

    [Fact]
    public void 整篇换掉只动不一样的地方()
    {
        var draft = new Draft("甲\n\n乙\n\n丙\n");
        Assert.Null(draft.Replace("甲\n\n乙\n\n丙\n"));
        Assert.False(draft.CanUndo);
        Assert.Equal([new TextEdit(Span.At(7), "丁"), new TextEdit(Span.At(1), "一")], draft.Replace("甲一\n\n乙\n\n丙丁\n")!.Edits);
        Assert.Equal("甲一\n\n乙\n\n丙丁\n", draft.Text);
        draft.Undo();
        Assert.True(draft is { Text: "甲\n\n乙\n\n丙\n", CanUndo: false });
    }

    [Fact]
    public void 重音换了写法也算换了()
    {
        var draft = new Draft("Caf\u00E9 茶\n");
        Assert.Equal([new Span(3, 4)], draft.Replace("Cafe\u0301 茶\n")!.Edits.Select(it => it.Range));
        Assert.Equal("Cafe\u0301 茶\n", draft.Text);
        draft.Undo();
        Assert.Equal("Caf\u00E9 茶\n", draft.Text);
    }

    /// <summary>界面给的位置可能已经过时，不能崩。</summary>
    [Fact]
    public void 位置出界的收回来()
    {
        var draft = new Draft("茶");
        draft.Edit(new Span(5, 9), "水");
        Assert.Equal("茶水", draft.Text);
        draft.Edit(new Span(1, 0), "山");
        Assert.Equal("茶山水", draft.Text);
        draft.Edit(new Span(-3, 1), "");
        Assert.Equal("山水", draft.Text);
        Assert.NotEmpty(draft.Paint(0, new Span(-1, 99)).Lines);
    }

    [Fact]
    public void 随便改随便换随便撤_文字一直对得上()
    {
        var dice = new Dice(11);
        for (var round = 0; round < 120; round++)
        {
            var desk = new Desk(dice.Scramble(40));
            var draft = desk.Draft;
            var (history, at) = (new List<string> { draft.Text }, 0);
            for (var step = 0; step < 25; step++)
            {
                var screen = draft.Text;
                TextChange? change;
                switch (dice.Roll(0, 5))
                {
                    case 0 or 1:
                        var start = dice.Edge(screen);
                        var (range, with) = (new Span(start, dice.Edge(screen, start, start + 5)), dice.Scramble(3));
                        desk.Now += 10;
                        draft.Edit(range, with);
                        change = range.IsEmpty && with.Length == 0 ? null : new TextChange([new TextEdit(range, with)]);
                        break;
                    case 2:
                        change = draft.Replace(dice.Scramble(40));
                        break;
                    case 3:
                        change = draft.Undo();
                        if (change is not null) at -= 2;
                        break;
                    case 4:
                        change = draft.Redo();
                        break;
                    default:
                        change = draft.Press(TextKey.Enter, Span.At(dice.Edge(screen)));
                        if (change is { Edits.Count: 0 }) change = null;
                        break;
                }
                if (change is null) continue;
                Assert.Equal(screen.With(change.Edits), draft.Text);
                Assert.Equal(draft.Text, draft.Document.Text.Text(0, draft.Document.Text.Count));
                at++;
                if (at < history.Count && history[at] == draft.Text) continue;
                history.RemoveRange(at, history.Count - at);
                history.Add(draft.Text);
            }
            while (draft.Undo() is not null) { }
            Assert.Equal(history[0], draft.Text);
            while (draft.Redo() is not null) { }
            Assert.True(draft.Text == history[^1] || at < history.Count - 1);
        }
    }
}
