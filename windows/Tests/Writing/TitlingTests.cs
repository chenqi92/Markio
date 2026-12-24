using System.Reflection;
using Markio.Tests.Library;
using Markio.Text;
using Markio.Writing;
using Xunit;

namespace Markio.Tests.Writing;

/// <summary>在正文里直接改了标题的说法：存好了、光标离开那一行，才问链接要不要跟着改。不点就一个字都不写。</summary>
public class TitlingTests : DesktopBench
{
    private const string Tea = "# 茶\n\n## 水温\n\n字\n\n## 时间\n\n完\n", Notes = "甲 [[茶#水温]] [乙](茶.md#水温)\n";

    /// <summary>数一数问了几次有几处链接。平常打字的时候一次都不该问。</summary>
    public class Spy : DispatchProxy
    {
        internal ILibrary Library { get; set; } = null!;
        public int Asked { get; private set; }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(ILibrary.Retitling)) Asked++;
            try
            {
                return method.Invoke(Library, args);
            }
            catch (TargetInvocationException error)
            {
                throw error.InnerException!;
            }
        }
    }

    private sealed record Bench(AppModel Model, Desk Desk, Editor Editor, Paper Paper, Spy Spy)
    {
        public string Notes => Desk.Folder.Text("笔记.md")!;

        /// <summary>光标放到 <paramref name="words"/> 后面。</summary>
        public void Go(string words) => Paper.Choose(Paper.Text.IndexOf(words, StringComparison.Ordinal) + words.Length);

        /// <summary>把 <paramref name="old"/> 选中，照着打成 <paramref name="now"/>。</summary>
        public void Reword(string old, string now)
        {
            var at = Paper.Text.IndexOf(old, StringComparison.Ordinal);
            Paper.Choose(at, at + old.Length);
            Paper.Type(now);
        }

        /// <summary>大纲跟上了，字也存好了。</summary>
        public Task Settled() => Until(() => Editor.IsSaved && Editor.Headings.Select(it => it.Text).SequenceEqual(Analysis.Analyze(Editor.Draft.Text).Headings.Select(it => it.Text)));

        /// <summary>跟上以后再等一等，真的没有问。</summary>
        public async Task Quiet(int asked)
        {
            await Settled();
            await Task.Delay(450);
            Assert.Null(Editor.Offer);
            Assert.Equal(asked, Spy.Asked);
        }

        public async Task<TitleOffer> Offered()
        {
            await Until(() => Editor.Offer is not null);
            return Editor.Offer!;
        }
    }

    private static Task Until(Func<bool> isDone) => Handy.Until(() => Task.FromResult(isDone()), "一直没等到");

    private void Titled(Func<Bench, Task> work, bool isEarly = false, bool savesItself = true, string path = "茶.md", string tea = Tea) => Loop.Run(async () =>
    {
        var desk = await Desk((path, tea), ("笔记.md", Notes));
        var library = DispatchProxy.Create<ILibrary, Spy>();
        var spy = (Spy)(object)library;
        spy.Library = desk.Library;
        var model = new AppModel(library, new Memory()) { IsDesk = true, SavesItself = savesItself };
        await model.Refresh();
        await model.Open(new Where(desk.Place, path));
        var editor = (await model.Edit(model.Doc!.Value, Skins.Page(), new EvenRuler()))!;
        editor.Beat = Beat.Usual with { Pause = TimeSpan.FromMilliseconds(60) };
        var paper = new Paper(editor);
        editor.Attach(paper);
        editor.Write(true);
        // 头一回数过标题以后再动手。
        if (!isEarly && path.EndsWith(".md", StringComparison.Ordinal)) await Until(() => editor.Headings.Count > 0);
        await work(new Bench(model, desk, editor, paper, spy));
        if (!editor.IsClosed) await editor.Close();
        await model.Finished();
    });

    [Fact]
    public void 改了说法_离开那一行才问_点了才写_撤得回来() => Titled(async bench =>
    {
        var (model, editor) = (bench.Model, bench.Editor);
        bench.Reword("水温", "热水");
        // 存好了，光标还在那一行，不急着问。
        await bench.Quiet(asked: 0);
        bench.Go("字");
        var offer = await bench.Offered();
        Assert.Equal(("水温", "热水", 2, 1), (offer.Old, offer.New, offer.Links, bench.Spy.Asked));
        await Task.Delay(200);
        Assert.Equal(Notes, bench.Notes);
        var plan = await model.Library.Retitling(editor.Doc, offer.Was);
        var report = (await model.Side.Sweep.Retitle(plan, new HashSet<string>()))!;
        editor.ForgetOffer();
        Assert.Equal((2, "甲 [[茶#热水]] [乙](茶.md#热水)\n", null), (report.Count, bench.Notes, editor.Offer));
        // 改过了，接着写别的不再问。
        var asked = bench.Spy.Asked;
        bench.Paper.Type("多");
        await bench.Quiet(asked);
        await model.Side.Sweep.Undo();
        Assert.Equal((Notes, "热水"), (bench.Notes, editor.Headings[1].Text));
        await bench.Quiet(asked);
        // 标题自己也撤回去：现在指着旧名字的链接又对上了，没有话说。
        editor.Undo();
        editor.Undo();
        Assert.Equal(Tea, editor.Draft.Text);
        await bench.Settled();
        await Task.Delay(300);
        Assert.Null(editor.Offer);
    });

    [Fact]
    public void 两个标题都改了_不问_从现在的重新看() => Titled(async bench =>
    {
        bench.Reword("水温", "热水");
        bench.Reword("时间", "多久");
        bench.Go("完");
        await bench.Quiet(asked: 0);
        // 从头看起以后，再改一个就认得它原来叫什么。
        bench.Reword("热水", "烫水");
        bench.Go("完");
        await Until(() => bench.Spy.Asked == 1);
        // 没有链接指着“热水”。
        await bench.Quiet(asked: 1);
    });

    [Fact]
    public void 问着的时候又改了另一个标题_那一句收起来() => Titled(async bench =>
    {
        bench.Reword("水温", "热水");
        bench.Go("字");
        await bench.Offered();
        bench.Reword("时间", "多久");
        await Until(() => bench.Editor.Offer is null);
        bench.Go("完");
        await bench.Quiet(asked: 1);
    });

    [Fact]
    public void 删掉一个标题_添一个标题_不问() => Titled(async bench =>
    {
        bench.Reword("## 水温\n", "");
        bench.Go("完");
        await bench.Quiet(asked: 0);
        bench.Reword("完", "完\n## 新的");
        bench.Go("字");
        await bench.Quiet(asked: 0);
    });

    [Fact]
    public void 改回原来的说法_那一句自己收起来() => Titled(async bench =>
    {
        bench.Reword("水温", "热水");
        bench.Go("字");
        await bench.Offered();
        while (bench.Editor.Draft.Text != Tea) bench.Editor.Undo();
        await Until(() => bench.Editor.Offer is null);
        await bench.Quiet(asked: 1);
        // 换一种说法，还是认得原来叫什么。
        bench.Reword("水温", "凉水");
        bench.Go("字");
        Assert.Equal(("水温", "凉水"), await bench.Offered() is var next ? (next.Old, next.New) : default);
    });

    [Fact]
    public void 问着的时候接着改这个标题_等离开了照最早的名字再问() => Titled(async bench =>
    {
        bench.Reword("水温", "热水");
        bench.Go("字");
        await bench.Offered();
        bench.Go("热水");
        bench.Paper.Type("温度");
        await Until(() => bench.Editor.Offer is null);
        await bench.Quiet(asked: 1);
        bench.Go("字");
        var offer = await bench.Offered();
        Assert.Equal(("水温", "热水温度", 2), (offer.Old, offer.New, offer.Links));
    });

    [Fact]
    public void 问着的时候写别的_那一句还在_不重新算() => Titled(async bench =>
    {
        bench.Reword("水温", "热水");
        bench.Go("字");
        var offer = await bench.Offered();
        bench.Paper.Type("一二三");
        await bench.Settled();
        await Task.Delay(400);
        Assert.Equal((true, 1), (ReferenceEquals(offer, bench.Editor.Offer), bench.Spy.Asked));
        // 说了不改，就不再问这一次。
        bench.Editor.ForgetOffer();
        bench.Paper.Type("四");
        await bench.Quiet(asked: 1);
        Assert.Equal(Notes, bench.Notes);
    });

    [Fact]
    public void 没有链接指着的_不出声_下一个照样认得() => Titled(async bench =>
    {
        bench.Reword("时间", "多久");
        bench.Go("完");
        await Until(() => bench.Spy.Asked == 1);
        await bench.Quiet(asked: 1);
        bench.Reword("水温", "热水");
        bench.Go("字");
        Assert.Equal("水温", (await bench.Offered()).Old);
    });

    [Fact]
    public void 别处改的标题不问_自己改到一半的也从头看起() => Titled(async bench =>
    {
        // 别的软件把标题改了。
        bench.Go("字");
        bench.Desk.Folder.Put(Tea.Replace("水温", "热水"), "茶.md");
        await bench.Desk.Library.Refresh(bench.Desk.Place);
        await Until(() => bench.Editor.Draft.Text.Contains("热水", StringComparison.Ordinal));
        await bench.Quiet(asked: 0);
        // 自己正改着一个，别处又并进来一段：不问。
        bench.Reword("时间", "多久");
        await bench.Settled();
        bench.Desk.Folder.Put(bench.Editor.Draft.Text.Replace("完", "完了"), "茶.md");
        await bench.Desk.Library.Refresh(bench.Desk.Place);
        await Until(() => bench.Editor.Draft.Text.Contains("完了", StringComparison.Ordinal));
        bench.Go("字");
        await bench.Quiet(asked: 0);
        Assert.Equal(["茶", "热水", "多久"], bench.Editor.Headings.Select(it => it.Text));
    });

    [Fact]
    public void 正拼着字_那一句不出来_拼完了再说() => Titled(async bench =>
    {
        bench.Reword("水温", "热水");
        await bench.Settled();
        bench.Go("字");
        bench.Paper.Compose("ni");
        await Task.Delay(700);
        Assert.Equal((null, "ni"), (bench.Editor.Offer, bench.Paper.Text.Substring(bench.Paper.Selection.Start - 2, 2)));
        bench.Paper.Commit("你");
        await bench.Offered();
        // 已经问着的，拼字的时候也不收。
        bench.Go("时间");
        bench.Paper.Compose("chang");
        await Task.Delay(700);
        Assert.NotNull(bench.Editor.Offer);
        bench.Paper.Commit("长");
        await Until(() => bench.Editor.Offer is null);
    });

    [Fact]
    public void 刚打开还没数过标题就改_也认得原来叫什么() => Titled(async bench =>
    {
        bench.Reword("水温", "热水");
        bench.Go("字");
        Assert.Equal(("水温", 2), await bench.Offered() is var offer ? (offer.Old, offer.Links) : default);
    }, isEarly: true);

    [Fact]
    public void 关了自动保存的_按了存才问_没存就关了的下次接着认得() => Titled(async bench =>
    {
        var (model, editor) = (bench.Model, bench.Editor);
        bench.Reword("水温", "热水");
        bench.Go("字");
        await Until(() => editor.Headings[1].Text == "热水");
        await Task.Delay(300);
        Assert.Equal((null, 0, false), (editor.Offer, bench.Spy.Asked, editor.IsSaved));
        await editor.Close();
        var again = (await model.Edit(editor.Doc, Skins.Page(), new EvenRuler()))!;
        again.Attach(new Paper(again));
        await Until(() => again.Headings.Count > 0);
        Assert.Equal(("热水", null), (again.Headings[1].Text, again.Offer));
        Assert.True(await again.SaveNow());
        await Until(() => again.Offer is not null);
        Assert.Equal(("水温", 2), (again.Offer!.Old, again.Offer.Links));
        await again.Close();
    }, savesItself: false);

    [Fact]
    public void 源码那一面也问_有一个光标还在那一行就不问() => Titled(async bench =>
    {
        var editor = bench.Editor;
        editor.Detach();
        editor.Turn(ViewMode.Source);
        var code = new CodePaper(editor);
        editor.Attach(code);
        var at = code.Text.IndexOf("水温", StringComparison.Ordinal);
        code.Choose(new Span(at, at + 2));
        code.Type("热水");
        await bench.Settled();
        code.Choose(Span.At(0), Span.At(at + 2));
        await bench.Quiet(asked: 0);
        code.Choose(Span.At(0), Span.At(code.Text.Length));
        Assert.Equal(2, (await bench.Offered()).Links);
    });

    [Theory]
    [InlineData("茶.txt"), InlineData("茶.md")]
    public void 文字文件_只看不改的_不问(string path) => Titled(async bench =>
    {
        bench.Reword("水温", "热水");
        bench.Go("字");
        if (path == "茶.md")
        {
            await bench.Offered();
            await bench.Model.SetReadOnly(bench.Desk.Place, true);
        }
        await Task.Delay(700);
        Assert.Null(bench.Editor.Offer);
    }, path: path);

    [Fact]
    public void 单独打开的文件不问() => Titled(async bench =>
    {
        var away = Scratch();
        away.Put(Tea, "外面.md");
        await bench.Model.Open(away.File("外面.md"));
        var editor = (await bench.Model.Edit(bench.Model.Doc!.Value, Skins.Page(), new EvenRuler()))!;
        editor.Beat = Beat.Usual with { Pause = TimeSpan.FromMilliseconds(60) };
        var paper = new Paper(editor);
        editor.Attach(paper);
        editor.Write(true);
        await Until(() => editor.Headings.Count > 0);
        var loose = bench with { Editor = editor, Paper = paper };
        loose.Reword("水温", "热水");
        loose.Go("字");
        await loose.Quiet(asked: 0);
        await editor.Close();
    });

    [Fact]
    public void 两个窗口开着_只在改的那个窗口里问_它关了就到这边来() => Titled(async bench =>
    {
        var side = bench.Model.Branch();
        await side.Refresh();
        side.Show(bench.Editor.Doc);
        var other = (await side.Edit(bench.Editor.Doc, Skins.Page(), new EvenRuler()))!;
        var paper = new Paper(other);
        other.Attach(paper);
        other.Write(true);
        // 这边的光标停在那个标题上，不碍事：问的是正在写的那个窗口。
        bench.Go("水温");
        var there = bench with { Editor = other, Paper = paper };
        there.Reword("水温", "热水");
        await there.Quiet(asked: 0);
        there.Go("字");
        Assert.Equal(2, (await there.Offered()).Links);
        Assert.Null(bench.Editor.Offer);
        await side.Part();
        Assert.Equal("水温", bench.Editor.Offer?.Old);
        bench.Editor.ForgetOffer();
        Assert.Null(bench.Editor.Offer);
    });
}
