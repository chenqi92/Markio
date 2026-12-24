using Markio.Tests.Library;
using Markio.Text;
using Markio.Writing;
using Xunit;

namespace Markio.Tests.Writing;

/// <summary>源码那一面的键盘和输入法：系统输入框里多了什么，原文里就写什么。</summary>
public class InputTests : DesktopBench
{
    private void Typing(string text, Action<Editor, CodeInput> work, bool isLocked = false) => Loop.Run(async () =>
    {
        var desk = await Desk(("一篇.txt", text));
        if (isLocked) await desk.Library.SetReadOnly(desk.Place, true);
        var model = new AppModel(desk.Library, new Memory()) { IsDesk = true };
        await model.Refresh();
        await model.Open(new Where(desk.Place, "一篇.txt"));
        var editor = await model.Edit(model.Doc!.Value, Skins.Page(), new EvenRuler());
        editor!.Attach(new CodePaper(editor));
        work(editor, new CodeInput(editor));
        await editor.Close();
        await model.Finished();
    });

    [Fact]
    public void 平常打字_框里往后添多少就写多少() => Typing("ab", (editor, input) =>
    {
        editor.Hold(Carets.At(1));
        input.Heard("x");
        input.Heard("xy");
        Assert.Equal(("axyb", Span.At(3)), (editor.Draft.Text, editor.Selected));
        Assert.True(input.Settle("xy"));
        input.Heard("");
        input.Heard("z");
        Assert.Equal("axyzb", editor.Draft.Text);
        Assert.True(input.Settle("z"));
        Assert.False(input.Settle(""));
        // 打半个括号照样成对，接着打的在里面。
        editor.Hold(Carets.At(5));
        input.Heard("(");
        input.Heard("(1");
        Assert.Equal("axyzb(1)", editor.Draft.Text);
    });

    [Fact]
    public void 拼音拼到一半就看得见_定下来换成汉字() => Typing("前后", (editor, input) =>
    {
        editor.Hold(new Carets([new Span(1, 2)]));
        input.Begin();
        foreach (var step in (string[])["n", "ni", "ni h", "ni hao"]) input.Heard(step);
        Assert.Equal(("前ni hao", new Span(1, 7), true), (editor.Draft.Text, input.Composing, editor.IsComposing));
        input.Heard("你好");
        input.End();
        Assert.Equal((null, false), (input.Composing, editor.IsComposing));
        input.Settle("你好");
        Assert.Equal(("前你好", Span.At(3)), (editor.Draft.Text, editor.Selected));
        editor.Undo();
        Assert.Equal("前后", editor.Draft.Text);
    });

    [Fact]
    public void 有的输入法先说完了才给最后的字_也只写一遍() => Typing("", (editor, input) =>
    {
        input.Begin();
        input.Heard("shi");
        input.End();
        input.Heard("是");
        input.Settle("是");
        Assert.Equal("是", editor.Draft.Text);
        // 拼到一半不要了，一个字也不留。
        input.Begin();
        input.Heard("bu");
        input.Heard("");
        input.End();
        input.Settle("");
        Assert.Equal("是", editor.Draft.Text);
    });

    /// <summary>打得快，框还没来得及清空，输入法就接着拼了：前面那几个不能再写一遍。</summary>
    [Fact]
    public void 框里还留着刚打的_接着拼_不重复写() => Typing("", (editor, input) =>
    {
        input.Heard("a");
        input.Begin();
        input.Heard("an");
        input.Heard("ani");
        Assert.Equal(("ani", new Span(1, 3)), (editor.Draft.Text, input.Composing));
        input.Heard("a你");
        input.End();
        Assert.True(input.Settle("a你"));
        input.Heard("");
        input.Heard("b");
        Assert.Equal("a你b", editor.Draft.Text);
        // 几个光标的时候也一样，只写新拼的。
        editor.Hold(new Carets([Span.At(0), Span.At(3)]));
        input.Begin();
        input.Heard("bhao");
        Assert.Equal("hao", input.Floating);
        input.Heard("b好");
        input.End();
        input.Settle("b好");
        Assert.Equal("好a你b好", editor.Draft.Text);
    });

    [Fact]
    public void 几个光标_定下来才写_每处都有_撤销一次() => Typing("a\nb\n", (editor, input) =>
    {
        editor.Hold(new Carets([Span.At(1), Span.At(3)]));
        input.Begin();
        input.Heard("hao");
        Assert.Equal(("a\nb\n", "hao", null), (editor.Draft.Text, input.Floating, input.Composing));
        input.Heard("好");
        input.End();
        input.Settle("好");
        Assert.Equal(("a好\nb好\n", null, 2), (editor.Draft.Text, input.Floating, editor.Carets.All.Count));
        editor.Undo();
        Assert.Equal("a\nb\n", editor.Draft.Text);
    });

    [Fact]
    public void 只看不改的_打什么都不写() => Typing("原样", (editor, input) =>
    {
        input.Heard("x");
        input.Begin();
        input.Heard("xni");
        input.End();
        input.Settle("xni");
        Assert.Equal(("原样", false), (editor.Draft.Text, editor.IsComposing));
    }, isLocked: true);

    [Fact]
    public void 表情这样两半的字_不从中间换() => Typing("", (editor, input) =>
    {
        input.Begin();
        input.Heard("😀");
        input.Heard("😃");
        input.End();
        input.Settle("😃");
        Assert.Equal("😃", editor.Draft.Text);
    });

    [Fact]
    public void 两面照行对齐_不是照比例()
    {
        // 源码每行 20 高，排好的那一面第二行有 100 高。
        (int, double, double) Code(double y) => ((int)(y / 20) * 10, Math.Floor(y / 20) * 20, 20);
        (double, double) Page(int place) => place switch { 0 => (0, 30), 10 => (30, 100), _ => (130, 30) };
        var perch = Perch.Of(30, 400, Code);
        Assert.Equal(new Perch(10, 0.5, false), perch);
        Assert.Equal(80, perch.Offset(1000, Page));
        Assert.Equal(1000, Perch.Of(400, 400, Code).Offset(1000, Page));
        Assert.Equal(0, Perch.Of(0, 400, Code).Offset(1000, Page));
        Assert.Equal((ViewMode.Source, ViewMode.Both, ViewMode.Page), (Perch.Fit(ViewMode.Both, 700), Perch.Fit(ViewMode.Both, 760), Perch.Fit(ViewMode.Page, 300)));
        Assert.Equal((500, 300, 460), (Perch.Split(0.5, 1000), Perch.Split(0.1, 1000), Perch.Split(0.9, 760)));
    }
}
