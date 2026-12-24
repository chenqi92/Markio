using Markio.Tests.Library;
using Markio.Text;
using Markio.Writing;
using Xunit;

namespace Markio.Tests.Writing;

/// <summary>同一篇在两个窗口里开着。</summary>
public class TogetherTests : DesktopBench
{
    private sealed record Two(AppModel Main, AppModel Side, Desk Desk, Editor One, Editor Other, Paper Left, Paper Right)
    {
        public void Same()
        {
            Assert.Same(One.Draft, Other.Draft);
            Assert.Equal(One.Draft.Text, Left.Text);
            Assert.Equal(One.Draft.Text, Right.Text);
            Assert.Equal(Left.Sheet.Rows.Select(it => (it.Start, it.Length, it.Look.Kind)), Right.Sheet.Rows.Select(it => (it.Start, it.Length, it.Look.Kind)));
        }
    }

    private static async Task<(Editor, Paper)> Opened(AppModel model, DocId id)
    {
        model.Show(id);
        var editor = (await model.Edit(id, Skins.Page(), new EvenRuler()))!;
        var paper = new Paper(editor);
        editor.Attach(paper);
        editor.Write(true);
        return (editor, paper);
    }

    private void Both(string text, Func<Two, Task> work, bool savesItself = true) => Loop.Run(async () =>
    {
        var desk = await Desk([("记.md", text), ("别的.md", "别的\n")]);
        var main = new AppModel(desk.Library, new Memory()) { IsDesk = true, SavesItself = savesItself };
        await main.Refresh();
        var side = main.Branch();
        await side.Refresh();
        var id = await desk.Id("记.md");
        var (one, left) = await Opened(main, id);
        var (other, right) = await Opened(side, id);
        await work(new Two(main, side, desk, one, other, left, right));
        await side.Part();
        await main.CloseTabs([.. main.Tabs.List.Select(it => it.Id)], isSure: true);
        await main.Finished();
    });

    [Fact]
    public void 哪一边写另一边当场跟上_光标各是各的_只存一份() => Both("一二三\n\n```js\na\n```\n\n四", async two =>
    {
        Assert.NotSame(two.One, two.Other);
        two.Left.Choose(1);
        two.Right.Choose(two.Right.Text.Length);
        two.Left.Type("甲乙");
        two.Same();
        Assert.Equal(two.Right.Text.Length, two.Right.Selection.Start);
        two.Right.Type("五\n");
        two.Same();
        Assert.Equal(3, two.Left.Selection.Start);
        // 样子各涂各的：这边光标在代码块里露着围栏，那边收着。
        two.Left.Choose(two.Left.Text.IndexOf("a\n", StringComparison.Ordinal));
        Assert.DoesNotContain("```js", two.Left.Hidden());
        Assert.Contains("```js", two.Right.Hidden());
        two.Right.Type("六");
        two.Same();
        Assert.False(two.Other.IsSaved);
        Assert.False(two.One.IsSaved);
        Assert.True(await two.Other.Save());
        Assert.True(two.One.IsSaved && two.Other.IsSaved);
        Assert.Equal(two.Left.Text, two.Desk.Folder.Text("记.md"));
        // 没有冲突的另一份，历史也只有一条线。
        Assert.Equal(["别的.md", "记.md"], await two.Desk.All());
    });

    [Fact]
    public void 撤销是同一条线_哪边都能撤() => Both("一\n", two =>
    {
        two.Left.Choose(1);
        two.Left.Type("甲");
        two.Right.Choose(0);
        two.Right.Type("乙");
        Assert.Equal("乙一甲\n", two.Left.Text);
        two.One.Undo();
        Assert.Equal("一甲\n", two.Right.Text);
        two.Same();
        two.Other.Undo();
        Assert.Equal("一\n", two.Left.Text);
        two.Other.RedoStep();
        two.One.RedoStep();
        Assert.Equal("乙一甲\n", two.Right.Text);
        two.Same();
        return Task.CompletedTask;
    });

    [Fact]
    public void 一边拼着字的时候_另一边照写_不存半截拼音() => Both("一二\n", async two =>
    {
        two.Left.Choose(1);
        two.Left.Compose("ni");
        two.Right.Choose(two.Right.Text.IndexOf('二') + 1);
        two.Right.Type("三");
        Assert.Equal("一ni二三\n", two.Left.Text);
        two.One.Beat = new Beat(TimeSpan.FromMilliseconds(5), TimeSpan.FromMilliseconds(5), TimeSpan.FromSeconds(9));
        two.Right.Type("四");
        await Task.Delay(80);
        Assert.Equal("一二\n", two.Desk.Folder.Text("记.md"));
        two.Left.Commit("你");
        two.Same();
        Assert.True(await two.One.Save());
        Assert.Equal("一你二三四\n", two.Desk.Folder.Text("记.md"));
    });

    [Fact]
    public void 别处改了文件_两边都并进来() => Both("一\n\n二\n", async two =>
    {
        two.Right.Choose(1);
        two.Right.Type("甲");
        two.Desk.Folder.Put("一\n\n二\n\n别处加的\n", "记.md");
        Assert.True(await two.Other.Save());
        Assert.Equal("一甲\n\n二\n\n别处加的\n", two.Left.Text);
        two.Same();
        Assert.Equal(2, two.Right.Selection.Start);
    });

    [Fact]
    public void 主窗口先关掉那一篇_另一个窗口接着写接着存() => Both("一\n", async two =>
    {
        two.Left.Choose(1);
        two.Left.Type("甲");
        // 字还在另一个窗口里，不用问存不存。
        Assert.Empty(await two.Main.CloseTabs([two.One.Doc]));
        await two.Main.Finished();
        Assert.False(two.One.IsClosed);
        two.Right.Choose(0);
        two.Right.Type("乙");
        await two.Other.SaveNow();
        Assert.Equal("乙一甲\n", two.Desk.Folder.Text("记.md"));
        // 主窗口又打开，接的还是同一份。
        var (again, paper) = await Opened(two.Main, two.One.Doc);
        Assert.Same(two.One, again);
        paper.Type("丙");
        Assert.Equal(paper.Text, two.Right.Text);
        // 这回另一个窗口先关。
        await two.Side.CloseTabs([two.One.Doc], isSure: true);
        await two.Side.Finished();
        Assert.True(two.Other.IsClosed && !again.IsClosed);
        paper.Type("丁");
        await again.SaveNow();
        Assert.Equal(paper.Text, two.Desk.Folder.Text("记.md"));
    }, savesItself: false);

    [Fact]
    public void 只在另一个窗口里开的_关了自动存也问_关掉就收好() => Loop.Run(async () =>
    {
        var desk = await Desk([("记.md", "一\n")]);
        var main = new AppModel(desk.Library, new Memory()) { IsDesk = true, SavesItself = false };
        await main.Refresh();
        var side = main.Branch();
        await side.Refresh();
        var id = await desk.Id("记.md");
        var (editor, paper) = await Opened(side, id);
        Assert.Empty(main.Tabs.List);
        paper.Type("甲");
        Assert.Equal([id], await side.CloseTabs([id]));
        await editor.SaveNow();
        Assert.Empty(await side.CloseTabs([id]));
        await side.Finished();
        await main.Finished();
        Assert.Empty(side.Editors);
        Assert.Empty(main.Editors);
        Assert.Equal("甲一\n", desk.Folder.Text("记.md"));
        await side.Part();
    });

    [Fact]
    public void 两个窗口同时打开同一篇_也只读成一份() => Loop.Run(async () =>
    {
        var desk = await Desk([("记.md", "一\n")]);
        var main = new AppModel(desk.Library, new Memory()) { IsDesk = true };
        await main.Refresh();
        var (left, right) = (main.Branch(), main.Branch());
        await Task.WhenAll(left.Refresh(), right.Refresh());
        var id = await desk.Id("记.md");
        var all = await Task.WhenAll(left.Edit(id, Skins.Page(), new EvenRuler()), right.Edit(id, Skins.Page(), new EvenRuler()), main.Edit(id, Skins.Page(), new EvenRuler()));
        Assert.Single(all.Select(it => it!.Draft).Distinct());
        Assert.Equal(3, all.Distinct().Count());
        foreach (var one in all) await one!.Close();
        Assert.Empty(main.Editors);
    });
}
