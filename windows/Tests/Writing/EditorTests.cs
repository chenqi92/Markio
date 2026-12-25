using Markio.Tests.Library;
using Markio.Text;
using Markio.Writing;
using Xunit;
using Bullet = Markio.Writing.Bullet;

namespace Markio.Tests.Writing;

/// <summary>在假的文本框里打字。</summary>
public class EditorTests : DesktopBench
{
    [Fact]
    public void 打着打着就成了标题() => Writing("", open =>
    {
        open.Paper.Type("## 标题");
        Assert.Equal(new PaintKind.Heading(2), open.Paper.Look(0).Kind);
        Assert.Empty(open.Paper.Hidden());
        open.Paper.Type("\n正文");
        Assert.Equal("## 标题\n\n正文", open.Paper.Text);
        Assert.IsType<PaintKind.Body>(open.Paper.Look(open.Paper.Text.Length).Kind);
        // 光标走开，井号就收起来。
        Assert.Contains("## ", open.Paper.Hidden());
    });

    [Fact]
    public void 列表接着往下写也能停() => Writing("- [ ] 一", open =>
    {
        open.Paper.Choose(7);
        open.Paper.Type("\n二\n");
        Assert.Equal("- [ ] 一\n- [ ] 二\n- [ ] ", open.Paper.Text);
        open.Paper.Type("\n");
        Assert.Equal("- [ ] 一\n- [ ] 二", open.Paper.Text.TrimEnd('\n'));
        Assert.Null(open.Paper.Look(open.Paper.Text.Length).Bullet);
    });

    [Fact]
    public void 退格先去掉圆点() => Writing("- 一", open =>
    {
        open.Paper.Choose(2);
        open.Paper.Erase();
        Assert.Equal("一", open.Paper.Text);
    });

    [Fact]
    public void 打拼音的时候不乱动字() => Writing("**粗**。", open =>
    {
        open.Paper.Choose(6);
        foreach (var part in (string[])["n", "ni", "nih", "niha", "nihao"])
        {
            open.Paper.Compose(part);
            Assert.Equal(open.Paper.Text, open.Editor.Draft.Text);
        }
        open.Paper.Commit("你好");
        Assert.Equal("**粗**。你好", open.Paper.Text);
        Assert.Equal(open.Paper.Text, open.Editor.Draft.Text);
        // 打拼音的过程不算，一步就回到打之前。
        open.Editor.Undo();
        Assert.Equal("**粗**。", open.Paper.Text);
        open.Editor.RedoStep();
        Assert.Equal("**粗**。你好", open.Paper.Text);
    });

    [Fact]
    public void 记号只在光标那里露出来() => Writing("一段**粗**字\n\n另一段", open =>
    {
        open.Paper.Choose(4);
        Assert.Empty(open.Paper.Hidden());
        open.Paper.Choose(open.Paper.Text.Length);
        Assert.Equal(["**", "**"], open.Paper.Hidden());
        // 不写了，哪里都收着。
        open.Paper.Choose(4);
        open.Editor.Write(false);
        Assert.Equal(["**", "**"], open.Paper.Hidden());
    });

    [Fact]
    public void 加粗选中的字() => Writing("先停写再恢复", open =>
    {
        open.Paper.Choose(1, 3);
        open.Editor.Press(TextKey.Strong);
        Assert.Equal("先**停写**再恢复", open.Paper.Text);
        Assert.Equal("停写", open.Paper.Text[open.Paper.Selection.Start..open.Paper.Selection.End]);
    });

    [Fact]
    public void 点方框不动光标() => Writing("# 清单\n\n- [ ] 一\n- [ ] 二", open =>
    {
        open.Paper.Choose(2);
        var place = open.Paper.Text.IndexOf("- [ ] 二", StringComparison.Ordinal);
        open.Editor.Check(place);
        Assert.Equal("# 清单\n\n- [ ] 一\n- [x] 二", open.Paper.Text);
        Assert.Equal(new Bullet.Task(true), open.Paper.Look(place).Bullet);
        Assert.Equal(Span.At(2), open.Paper.Selection);
        open.Editor.Undo();
        Assert.Equal(new Bullet.Task(false), open.Paper.Look(place).Bullet);
    });

    [Fact]
    public void 别处改了就合进来() => Writing("第一段。\n\n第二段。\n", async open =>
    {
        open.Paper.Choose(4);
        open.Paper.Type("我加的。");
        open.Desk.Folder.Put("第一段。\n\n第二段，别处改的。\n", "记.md");
        await open.Editor.Save();
        Assert.Equal("第一段。我加的。\n\n第二段，别处改的。\n", open.Paper.Text);
        Assert.Equal(open.Paper.Text, open.Disk);
        Assert.Equal(Span.At("第一段。我加的。".Length), open.Paper.Selection);
        Assert.Equal(["记.md"], await open.Desk.All());
    });

    [Fact]
    public void 合不到一起两份都留着() => Writing("第一段。\n", async open =>
    {
        open.Paper.Choose(3);
        open.Paper.Type("甲");
        open.Desk.Folder.Put("第一段乙。\n", "记.md");
        await open.Editor.Save();
        Assert.Equal("第一段甲。\n", open.Paper.Text);
        Assert.Equal("第一段甲。\n", open.Disk);
        var copy = Assert.Single(await open.Desk.Library.Docs(), it => it.Original is not null);
        Assert.Equal("第一段乙。\n", (await open.Desk.Library.Open(copy.Id)).Text);
    });

    [Fact]
    public void 正打着拼音不许换掉字() => Writing("第一段。\n\n第二段。\n", async open =>
    {
        open.Paper.Choose(4);
        open.Paper.Compose("wo");
        open.Desk.Folder.Put("第一段。\n\n别处改的。\n", "记.md");
        await open.Editor.Save();
        Assert.Equal("第一段。wo\n\n第二段。\n", open.Paper.Text);
        open.Paper.Commit("我");
        await open.Editor.Save();
        Assert.Equal("第一段。我\n\n别处改的。\n", open.Paper.Text);
        Assert.Equal(open.Paper.Text, open.Disk);
    });

    [Fact]
    public void 双链给出名字() => Writing("", async open =>
    {
        open.Paper.Type("看[[备");
        Assert.Equal("备", open.Editor.Linking);
        open.Editor.Link(await open.Desk.Card("数据库备份.md"));
        Assert.Equal("看[[数据库备份]]", open.Paper.Text);
        Assert.Equal(Span.At(open.Paper.Text.Length), open.Paper.Selection);
        Assert.Null(open.Editor.Linking);
        Assert.Single(open.Paper.Look(0).Leads);
    }, others: ("数据库备份.md", "# 备份"));

    [Fact]
    public void 刚打的才问要连哪一篇() => Writing("看[[备\n\n```\n码\n```\n", open =>
    {
        open.Paper.Choose(4);
        Assert.Null(open.Editor.Linking);
        open.Paper.Type("份");
        Assert.Equal("备份", open.Editor.Linking);
        open.Paper.Choose(4);
        Assert.Equal("备", open.Editor.Linking);
        open.Paper.Choose(1);
        Assert.Null(open.Editor.Linking);
        open.Paper.Choose(4);
        Assert.Null(open.Editor.Linking);
        open.Paper.Choose(open.Paper.Text.IndexOf('码') + 1);
        open.Paper.Type("[[");
        Assert.Null(open.Editor.Linking);
    });

    [Fact]
    public void 行首打斜杠列出能放的_挑中了换上去_撤销一次就回来() => Writing("上\n\n", open =>
    {
        var editor = open.Editor;
        open.Paper.Choose(3);
        open.Paper.Type("/");
        Assert.Equal(["大标题", "标题", "小标题", "列表", "编号", "待办", "引用", "图片", "手写", "表格", "代码块", "公式", "图表", "提示块", "分隔线"], editor.Choices.Select(it => it.Name));
        // 拼音、首字母、英文、汉字都找得到，说得正好的排在前面。
        open.Paper.Type("bt");
        Assert.Equal("标题", editor.Choices[0].Name);
        foreach (var (words, name) in ((string, string)[])[("bg", "表格"), ("biaog", "表格"), ("math", "公式"), ("代码", "代码块"), ("H3", "小标题"), ("tsk", "提示块")])
        {
            open.Paper.Choose(4, open.Paper.Text.Length);
            open.Paper.Put("");
            open.Paper.Put(words);
            Assert.True(editor.Choices.Count > 0 && editor.Choices[0].Name == name, $"{words}：{string.Join(' ', editor.Choices.Select(it => it.Name))}");
        }
        open.Paper.Choose(4, open.Paper.Text.Length);
        open.Paper.Put("bg");
        Assert.True(editor.Choose(ChoiceStep.Accept));
        Assert.Equal("上\n\n|  |  |\n| --- | --- |\n|  |  |\n\n", open.Paper.Text);
        Assert.Equal(Span.At(5), open.Paper.Selection);
        Assert.Empty(editor.Choices);
        editor.Undo();
        Assert.Equal("上\n\n/bg", open.Paper.Text);
        Assert.Empty(editor.Choices);
        editor.RedoStep();
        Assert.StartsWith("上\n\n|  |", open.Paper.Text, StringComparison.Ordinal);
    });

    [Fact]
    public void 斜杠只在行首问_列表里也算_上下挑退出收() => Writing("- 甲", open =>
    {
        var editor = open.Editor;
        open.Paper.Choose(3);
        open.Paper.Type("/");
        Assert.Empty(editor.Choices);
        open.Paper.Erase();
        open.Paper.Type("\n、");
        Assert.Equal(15, editor.Choices.Count);
        Assert.True(editor.Choose(ChoiceStep.Up));
        Assert.Equal(14, editor.Chosen);
        editor.Choose(ChoiceStep.Down);
        editor.Choose(ChoiceStep.Down);
        Assert.Equal(1, editor.Chosen);
        // 按了退出就不再出来，接着打也不出来；回车照平常的来。
        editor.Choose(ChoiceStep.Cancel);
        Assert.Empty(editor.Choices);
        open.Paper.Type("b");
        Assert.Empty(editor.Choices);
        Assert.False(editor.Choose(ChoiceStep.Accept));
        // 没有像的，不列；空格以后也不列。
        open.Paper.Type("\n/没有这个");
        Assert.Empty(editor.Choices);
    });

    [Fact]
    public void 斜杠挑待办_图片() => Writing("/db", open =>
    {
        var (editor, asked) = (open.Editor, new List<Does>());
        editor.Reach = act => asked.Add(act.Does);
        open.Paper.Choose(3);
        open.Paper.Erase();
        open.Paper.Type("b");
        Assert.Equal("待办", editor.Choices[0].Name);
        editor.Choose(editor.Choices[0]);
        Assert.Equal("- [ ] ", open.Paper.Text);
        open.Paper.Type("买茶\n\n");
        Assert.Equal("- [ ] 买茶\n\n", open.Paper.Text);
        open.Paper.Type("/tp");
        editor.Choose(ChoiceStep.Accept);
        Assert.Equal("- [ ] 买茶\n\n", open.Paper.Text);
        Assert.Equal([Does.Picture], asked);
        // 工具栏上点的，也把打了一半的 /… 换掉。
        open.Paper.Type("/");
        Assert.True(editor.Take(Acts.Inserts[1]));
        Assert.Equal("- [ ] 买茶\n\n```\n\n```\n\n", open.Paper.Text);
        Assert.False(editor.Take(Acts.Inserts[1]));
    });

    [Fact]
    public void 专注时只有正写的一段清楚_光标那一行不动_出来还在原来的地方() => Writing("甲\n乙\n\n丙\n\n```\n码\n\n码\n```\n\n尾", open =>
    {
        var (editor, paper) = (open.Editor, open.Paper);
        string? Clear() => paper.Focus is { } focus ? paper.Text[focus.Start..focus.End] : null;
        paper.Choose(1);
        paper.Top = 3;
        editor.IsDim = true;
        Assert.Equal(("甲\n乙\n", 1), (Clear(), paper.Centered));
        // 没有动过，出来还翻在进去时的地方。
        paper.Top = 9;
        editor.IsDim = false;
        Assert.Equal((null, 3), (Clear(), paper.Top));
        editor.IsDim = true;
        paper.Centered = null;
        paper.Choose(5);
        Assert.Equal("丙\n", Clear());
        // 用鼠标点的不跳，打了字才摆正。
        Assert.Null(paper.Centered);
        paper.Type("一");
        Assert.Equal(6, paper.Centered);
        paper.Type("\n");
        Assert.Equal(paper.Selection.Start, paper.Centered);
        // 代码块中间的空行不隔开。
        paper.Choose(paper.Text.IndexOf('码'));
        Assert.Equal("```\n码\n\n码\n```\n", Clear());
        // 键盘走开了就都照平常画，回来接着。
        editor.Write(false);
        Assert.Null(Clear());
        editor.Write(true);
        Assert.NotNull(Clear());
        // 写过字的，出来停在写的地方。
        paper.Top = 12;
        editor.IsDim = false;
        Assert.Equal((null, 12), (Clear(), paper.Top));
    });

    /// <summary>源码那一面短，一屏放得下，翻不动；回来还得在原处。</summary>
    [Fact]
    public void 来回换十次_字_选区_翻到的地方都不变() => Loop.Run(async () =>
    {
        const string text = "# 题\r\n\r\n用**山水**上，$x^2$ 和 😀\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n![图](a.png)\n\n```js\nlet a\n```\n\n末 ";
        var desk = await Desk([("记.md", text)]);
        var model = new AppModel(desk.Library, new Memory()) { IsDesk = true, OpensIn = ViewMode.Page };
        await model.Refresh();
        var editor = (await model.Edit(await desk.Id("记.md"), Skins.Page(), new EvenRuler()))!;
        var paper = new Paper(editor);
        editor.Attach(paper);
        editor.Write(true);
        var (whole, top) = (editor.Draft.Text, editor.Draft.Text.IndexOf("```", StringComparison.Ordinal));
        var select = new Span(whole.IndexOf("山水", StringComparison.Ordinal), whole.IndexOf("上，", StringComparison.Ordinal));
        paper.Choose(select.Start, select.End);
        paper.Top = top;
        for (var time = 0; time < 10; time++)
        {
            var next = time % 2 == 0 ? ViewMode.Source : ViewMode.Page;
            editor.Detach();
            editor.Turn(next);
            if (next == ViewMode.Source)
            {
                var code = new CodePaper(editor) { Most = 0 };
                editor.Attach(code);
                Assert.Equal((whole, select), (code.Text, code.Carets.All[0].Range));
            }
            else
            {
                paper = new Paper(editor);
                editor.Attach(paper);
                Assert.Equal((whole, select, top), (paper.Text, paper.Selection, paper.Top));
            }
        }
        // 中间自己翻过的，照翻到的地方来。
        editor.Detach();
        editor.Turn(ViewMode.Source);
        var last = new CodePaper(editor);
        editor.Attach(last);
        last.Top = 0;
        editor.Detach();
        editor.Turn(ViewMode.Page);
        paper = new Paper(editor);
        editor.Attach(paper);
        Assert.Equal(0, paper.Top);
        Assert.True(editor.IsSaved);
        await editor.Close();
        Assert.Equal(text, desk.Folder.Text("记.md"));
    });

    [Fact]
    public void 连着几个一样的字中间插一个() => Writing("啊啊啊", open =>
    {
        open.Paper.Choose(1);
        open.Paper.Type("啊");
        open.Editor.Undo();
        Assert.Equal(Span.At(1), open.Paper.Selection);
    });

    [Fact]
    public void 表情不会剩半个() => Writing("😀😁", open =>
    {
        open.Paper.Choose(0, 2);
        open.Paper.Put("😂");
        Assert.Equal("😂😁", open.Editor.Draft.Text);
        open.Editor.Undo();
        Assert.Equal("😀😁", open.Paper.Text);
        open.Paper.Choose(2, 4);
        open.Paper.Put("😀");
        Assert.Equal("😀😀", open.Editor.Draft.Text);
    });

    /// <summary>排好的那一面把 \r 画成空格，按 End 停在它后面、\n 前面。</summary>
    [Theory]
    [InlineData("第一行好的\r\n第二行\r\n", 0), InlineData("第一行你好\r\n第二行\r\n", 1), InlineData("第一行\r\n\r\n\r\n第二行\r\n", 2), InlineData("第一行\r\n第二行\r\n第二行\r\n", 3), InlineData("**第一行**\r\n第二行\r\n", 4), InlineData("第一行好的\r\n第二行\r\n", 5)]
    public void 行尾写字_不从这里断成两行(string want, int way) => Writing("第一行\r\n第二行\r\n", async open =>
    {
        var (editor, paper) = (open.Editor, open.Paper);
        paper.Choose(way == 4 ? 0 : 4, 4);
        paper.IsLate = way == 5;
        if (way is 0 or 5)
        {
            paper.Put("好");
            await Task.Yield();
            Assert.Equal("第一行好\r\n第二行\r\n", paper.Text);
            // 接着打的，光标已经在前面了。
            paper.Put("的");
        }
        else if (way == 1)
        {
            // 拼音还没定下来的时候不能动屏幕上的字，定下来再挪。
            editor.IsComposing = true;
            paper.Put("n");
            await Task.Yield();
            Assert.Equal("第一行\rn\n第二行\r\n", paper.Text);
            paper.Choose(4, 5);
            paper.Put("你");
            editor.IsComposing = false;
            await Task.Yield();
            paper.Put("好");
        }
        else if (way == 2) editor.Press(TextKey.Enter);
        else if (way == 3) editor.Insert("\r\n第二行");
        else editor.Press(TextKey.Strong);
        Assert.True(await editor.SaveNow());
        Assert.Equal(want, open.Desk.Folder.Text("记.md"));
        Assert.Equal((want, want), (editor.Draft.Text, paper.Text));
        while (editor.Draft.CanUndo)
        {
            editor.Undo();
            // 撤到半路也不能停在拆开的地方，这时候存了就断成两行。
            Assert.Equal(paper.Text.Count(it => it == '\r'), paper.Text.Split("\r\n").Length - 1);
        }
        Assert.Equal("第一行\r\n第二行\r\n", paper.Text);
    });

    [Fact]
    public void 拼得再慢_撤销也不停在拆开的地方() => Writing("第一行\r\n第二行\r\n", async open =>
    {
        var (editor, paper, now) = (open.Editor, open.Paper, TimeSpan.Zero);
        editor.Draft.Clock = () => now += TimeSpan.FromSeconds(2);
        paper.Choose(4);
        paper.Compose("h");
        paper.Compose("ha");
        paper.Commit("hao");
        Assert.True(await editor.SaveNow());
        Assert.Equal("第一行hao\r\n第二行\r\n", open.Disk);
        paper.Put("的");
        Assert.True(await editor.SaveNow());
        for (var turn = 0; turn < 2; turn++)
        {
            foreach (var want in (string[])["第一行hao\r\n第二行\r\n", "第一行\r\n第二行\r\n"])
            {
                editor.Undo();
                Assert.Equal((want, want), (paper.Text, editor.Draft.Text));
                Assert.True(await editor.SaveNow());
                Assert.Equal(want, open.Disk);
            }
            foreach (var want in (string[])["第一行hao\r\n第二行\r\n", "第一行hao的\r\n第二行\r\n"])
            {
                editor.RedoStep();
                Assert.Equal((want, want), (paper.Text, editor.Draft.Text));
            }
        }
    });

    /// <summary>一个换行是两个字的，删的时候不会剩下半个，也不会多出一行。</summary>
    [Theory]
    // 行尾往后删、行首往回删：两行接成一行。
    [InlineData("第一行⏐\r\n第二行\r\n", "\r", "第一行第二行\r\n")]
    [InlineData("第一行\r⏐\n第二行\r\n", "\n", "第一行第二行\r\n")]
    // 空着的一行删掉，别的不动。
    [InlineData("第一行\r\n⏐\r\n第二行\r\n", "\r", "第一行\r\n第二行\r\n")]
    // 从行尾选到下一行的行尾、选到行尾为止、从行首选到行尾。
    [InlineData("第一行\r⏐\n第二行\r\n第三行\r\n", "\n第二行", "第一行\r\n第三行\r\n")]
    [InlineData("第一行\r⏐\n第二行\r\n第三行\r\n", "\n第二行\r", "第一行\r\n第三行\r\n")]
    [InlineData("第一⏐行\r\n第二行\r\n", "行\r", "第一\r\n第二行\r\n")]
    [InlineData("⏐第一行\r\n第二行\r\n", "第一行\r", "\r\n第二行\r\n")]
    public void 删掉半个换行的_补成整个(string text, string gone, string want)
    {
        var (at, bare) = (text.IndexOf('⏐'), text.Replace("⏐", ""));
        Writing(bare, async open =>
        {
            var (editor, paper) = (open.Editor, open.Paper);
            paper.Choose(at, at + gone.Length);
            paper.Put("");
            await Task.Yield();
            Assert.Equal((want, want), (paper.Text, editor.Draft.Text));
            Assert.True(await editor.SaveNow());
            Assert.Equal((want, want), (open.Disk, editor.Draft.Text));
            // 一步就撤得回来，半路上也没有半个换行。
            editor.Undo();
            Assert.Equal((bare, false), (editor.Draft.Text, editor.Draft.CanUndo));
            editor.RedoStep();
            Assert.Equal(want, editor.Draft.Text);
        });
    }

    [Fact]
    public void 光标停在一对换行中间的_往回删的是前面那个字() => Writing("第一行 \r\n第二行\r\n\r\n末\r\n", async open =>
    {
        var (editor, paper) = (open.Editor, open.Paper);
        // 按 End 停在 \r 后面。
        paper.Choose(5);
        paper.Erase();
        await Task.Yield();
        Assert.Equal("第一行\r\n第二行\r\n\r\n末\r\n", editor.Draft.Text);
        paper.Choose(4);
        paper.Erase();
        await Task.Yield();
        Assert.Equal("第一\r\n第二行\r\n\r\n末\r\n", editor.Draft.Text);
        // 空着的一行上往回删，上面那个换行整个去掉。
        paper.Choose(9);
        paper.Erase();
        await Task.Yield();
        Assert.Equal("第一\r\n第二行\r\n末\r\n", editor.Draft.Text);
        editor.Undo();
        Assert.Equal("第一\r\n第二行\r\n\r\n末\r\n", editor.Draft.Text);
        // 行首往回删，接上去；选着字换成别的，也不拆开。
        paper.Choose(4);
        paper.Erase();
        await Task.Yield();
        Assert.Equal("第一第二行\r\n\r\n末\r\n", editor.Draft.Text);
        paper.Choose(3, 6);
        paper.Put("条");
        await Task.Yield();
        Assert.Equal("第一第条\r\n\r\n末\r\n", editor.Draft.Text);
        // 拼着字换掉的，定下来再补。
        paper.Choose(3, 5);
        editor.IsComposing = true;
        paper.Put("t");
        await Task.Yield();
        Assert.Equal("第一第t\n\r\n末\r\n", paper.Text);
        paper.Choose(3, 4);
        paper.Put("条子");
        editor.IsComposing = false;
        await Task.Yield();
        Assert.Equal(("第一第条子\r\n\r\n末\r\n", paper.Text), (editor.Draft.Text, editor.Draft.Text));
        await editor.SaveNow();
        Assert.Equal(editor.Draft.Text, open.Disk);
        while (editor.Draft.CanUndo)
        {
            editor.Undo();
            Assert.DoesNotMatch("\r(?!\n)|(?<!\r)\n", editor.Draft.Text);
        }
    });

    [Fact]
    public void 别处来的换行补齐了_撤销还是一次() => Writing("第一行\r\n第二行\r\n", async open =>
    {
        // 文本框自己放进来的换行，编辑器事先不知道。
        open.Paper.Choose(3);
        open.Paper.Put("甲\n乙");
        Assert.True(await open.Editor.SaveNow());
        Assert.Equal(("第一行甲\r\n乙\r\n第二行\r\n", open.Disk), (open.Paper.Text, open.Paper.Text));
        open.Editor.Undo();
        Assert.Equal("第一行\r\n第二行\r\n", open.Paper.Text);
        open.Editor.RedoStep();
        // 光标跟着字走，不停在补换行的地方。
        Assert.Equal(("第一行甲\r\n乙\r\n第二行\r\n", Span.At(7)), (open.Paper.Text, open.Paper.Selection));
        // 放回一份换行不一样的旧版本，也是撤一次。
        open.Editor.Replace("旧的\n第二行\n");
        Assert.True(await open.Editor.SaveNow());
        Assert.Equal("旧的\r\n第二行\r\n", open.Disk);
        open.Editor.Undo();
        Assert.Equal("第一行甲\r\n乙\r\n第二行\r\n", open.Paper.Text);
    });

    [Fact]
    public void 粘贴的回车都换成一种() => Writing("头尾", open =>
    {
        open.Paper.Choose(1);
        open.Editor.Insert("一\r\n二\r三");
        Assert.Equal("头一\n二\n三尾", open.Paper.Text);
        Assert.Equal(open.Paper.Text, open.Editor.Draft.Text);
        Assert.Equal(3, open.Paper.Sheet.Rows.Count);
    });

    /// <summary>只有头的 PNG，量大小够了。</summary>
    internal static byte[] Png(byte width, byte height) => [0x89, .. "PNG\r\n"u8, 0x1A, 0x0A, 0, 0, 0, 13, .. "IHDR"u8, 0, 0, 0, width, 0, 0, 0, height, 8, 6, 0, 0, 0, 0, 0, 0, 0];

    [Fact]
    public void 粘贴的图各存各的_照相对路径写_关了再开还在() => Loop.Run(async () =>
    {
        var desk = await Desk([("读书/记 事.md", "上\n"), ("读书/附件/图片 1.png", "占着名字")]);
        var model = new AppModel(desk.Library, new Memory());
        await model.Refresh();
        var id = await desk.Id("读书/记 事.md");
        var editor = (await model.Edit(id, Skins.Page(), new EvenRuler()))!;
        var paper = new Paper(editor);
        editor.Attach(paper);
        editor.Write(true);
        paper.Choose(1);
        // 同一秒里贴了两张，名字一样；再加一张只差大小写的。
        var paths = new List<string>();
        foreach (var (name, size) in ((string, byte)[])[("图片 1.png", 40), ("图片 1.png", 60), ("图片 1.PNG", 80)]) paths.Add(await editor.Attach(Png(size, 20), name, "附件"));
        Assert.Equal(3, paths.Select(it => it.ToLowerInvariant()).Distinct().Count());
        Assert.Equal("占着名字", desk.Folder.Text("读书/附件/图片 1.png"));
        Assert.All(paths, it => Assert.StartsWith("读书/附件/", it, StringComparison.Ordinal));
        Assert.DoesNotContain("读书", editor.Draft.Text, StringComparison.Ordinal);
        await editor.Close();
        await model.Finished();
        var again = new Editor(model, await desk.Library.Open(id), Skins.Page(), new EvenRuler());
        var next = new Paper(again);
        again.Attach(next);
        var shown = next.Sheet.Rows.Select(it => it.Look.Picture?.Target).OfType<string>().ToList();
        Assert.Equal(3, shown.Count);
        foreach (var target in shown) Assert.NotNull(await again.Pictures.Get(target));
        Assert.Equal([20.0, 30, 40], shown.Select(it => again.Pictures.Find(it)!.Width));
        await again.Close();
    });

    [Fact]
    public void 公式和图表里回车只换行_制表键缩进() => Writing("$$\na\n$$\n\n```mermaid\ngraph TD\n```\n", open =>
    {
        open.Paper.Choose(4);
        open.Paper.Type("\nb");
        Assert.StartsWith("$$\na\nb\n$$", open.Paper.Text, StringComparison.Ordinal);
        open.Paper.Choose(open.Paper.Text.IndexOf("TD", StringComparison.Ordinal) + 2);
        open.Paper.Type("\n");
        Assert.True(open.Editor.Press(TextKey.Tab));
        open.Paper.Type("A\n");
        open.Paper.Type("B");
        Assert.Contains("graph TD\n    A\n    B\n```", open.Paper.Text, StringComparison.Ordinal);
        open.Editor.Press(TextKey.BackTab);
        Assert.Contains("    A\nB\n```", open.Paper.Text, StringComparison.Ordinal);
    });

    [Fact]
    public void 图片取来以后照原来的大小排() => Writing("![说明](附件/图.png)\n\n后面\n", async open =>
    {
        open.Desk.Folder.Put(Png(120, 80), "附件/图.png");
        open.Editor.RefreshPictures();
        open.Paper.Choose(open.Paper.Text.Length);
        await Handy.Until(() => Task.FromResult(open.Paper.Look(0).Picture is { Width: 60, Height: 40 }), "图排好");
        Assert.True(open.Paper.Look(0).Above > 40);
        Assert.NotNull(open.Editor.Pictures.Find("附件/图.png"));
    });

    /// <summary>两份样子差在哪几项。</summary>
    private static string Odd(LineLook want, LineLook got) => string.Join('\n', typeof(LineLook).GetProperties().Where(it => !Equals(it.GetValue(want), it.GetValue(got)))
        .Select(it => $"{it.Name}：要 {it.GetValue(want)}，是 {it.GetValue(got)}"));

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    [InlineData(14)]
    public void 随手乱改和从头排的一样(int seed)
    {
        const string wide = "一个很长很长放不下的格子还要更长一个很长很长放不下的格子还要更长";
        const string start = "# 标题\n\n一段**粗**字和`代码`。\n\n- [ ] 一\n- 二\n  1. 三\n\n> 引用\n> [!tip] 提示\n\n| 甲 | 乙 |\n| --- | --- |\n| 1 | 2 |\n| " + wide + " | 2 |\n\n```js\nlet a\n```\n";
        string[] bits = ["\n", "\n\n", "**", "`", "- ", "> ", "# ", "|", "字", "ab", " ", "```\n", "[[", "]]", "| 三 |\n", "$", "$x^2$", "$$\n", "\\frac{a}{b}", "```js\n", "let a = \"b\"; ", wide, $"| {wide} | 四 |\n"];
        Writing(start, open =>
        {
            var dice = new Random(seed);
            for (var turn = 0; turn < 600; turn++)
            {
                var text = open.Paper.Text;
                var from = dice.Next(text.Length + 1);
                open.Paper.Choose(from, dice.Next(3) == 0 ? Math.Min(text.Length, from + dice.Next(6)) : null);
                if (dice.Next(12) == 0) open.Editor.Undo();
                else if (dice.Next(8) == 0)
                {
                    // 整行地删。
                    var row = open.Paper.Sheet.Rows[dice.Next(open.Paper.Sheet.Rows.Count)];
                    open.Paper.Choose(row.Start, row.Start + row.Length);
                    open.Paper.Put("");
                }
                else open.Paper.Put(dice.Next(4) == 0 ? "" : bits[dice.Next(bits.Length)]);
                Assert.Equal(open.Paper.Text, open.Editor.Draft.Text);
                if (turn % 5 != 0) continue;
                var (now, page) = (open.Paper.Text, Skins.Page());
                var fresh = new Sheet();
                fresh.Renew(now);
                new Styler(page, new EvenRuler(), it => new Picture(it), open.Editor.Maths, (_, _) => DiagramState.Broken.It).Lay(new Draft(now).Paint(0, open.Paper.Selection).Lines, fresh, now, open.Paper.Selection);
                Assert.Equal(fresh.Rows.Select(it => (it.Start, it.Length)), open.Paper.Sheet.Rows.Select(it => (it.Start, it.Length)));
                var odd = Enumerable.Range(0, fresh.Rows.Count).Where(it => fresh.Rows[it].Look != open.Paper.Sheet.Rows[it].Look)
                    .Select(it => $"第 {it} 行 {Odd(fresh.Rows[it].Look, open.Paper.Sheet.Rows[it].Look)}").ToList();
                if (odd.Count > 0) Assert.Fail($"第 {turn} 次，光标在 {open.Paper.Selection}：\n{now}\n{string.Join('\n', odd)}");
            }
        });
    }
}
