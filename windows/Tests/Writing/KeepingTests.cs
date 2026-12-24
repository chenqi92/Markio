using System.Reflection;
using Markio.Design;
using Markio.Tests.Library;
using Markio.Text;
using Markio.Writing;
using Xunit;

namespace Markio.Tests.Writing;

/// <summary>没存进去的字不丢，只看不改的写不了，换了样子接着写，要走的时候存得完。</summary>
public class KeepingTests : DesktopBench
{
    private static async Task Until(Func<bool> isDone, string what) => await Handy.Until(() => Task.FromResult(isDone()), what);

    private static List<string> Told(AppModel model)
    {
        var told = new List<string>();
        model.Troubled += told.Add;
        return told;
    }

    /// <summary>再打开一遍，照界面那样把纸铺好。</summary>
    private static async Task<(Editor Editor, Paper Paper)> Again(Open open, DocId? id = null, PageStyle? page = null)
    {
        var editor = await open.Model.Edit(id ?? open.Editor.Doc, page ?? Skins.Page(), new EvenRuler()) ?? throw new InvalidOperationException("没打开");
        var paper = new Paper(editor);
        editor.Attach(paper);
        editor.Write(true);
        return (editor, paper);
    }

    private static void End(Paper paper) => paper.Choose(paper.Text.Length);

    // 没存进去的

    [Fact]
    public void 没存进去的下次打开接着写() => Writing("春茶\n", async open =>
    {
        var told = Told(open.Model);
        await open.Desk.Library.SetReadOnly(open.Desk.Place, true);
        End(open.Paper);
        open.Paper.Put("一两\n");
        Assert.False(await open.Editor.Save());
        Assert.Equal(TroubleCode.ReadOnly, open.Editor.Trouble?.Code);
        Assert.True(open.Editor.IsKept);
        Assert.Equal([open.Editor.Trouble!.Message], told);
        // 同一件事只说一次。
        Assert.False(await open.Editor.Save());
        Assert.Single(told);
        Assert.Equal("春茶\n", open.Disk);
        await Until(() => open.Model.Rescues.Count == 1, "列出没存进去的");
        Assert.False(await open.Editor.Close());

        // 别处又往前面加了一行，再打开时两边都在。
        open.Desk.Folder.Put("清明前\n春茶\n", "记.md");
        var (editor, paper) = await Again(open);
        Assert.EndsWith("一两\n", paper.Text);
        await Until(() => paper.Text == "清明前\n春茶\n一两\n", "合到一起");
        Assert.Single(await open.Desk.Library.Rescues());
        await open.Model.SetReadOnly(open.Desk.Place, false);
        await Until(() => open.Disk == "清明前\n春茶\n一两\n", "存进去");
        await Until(() => editor.Trouble is null && open.Model.Rescues.Count == 0, "不用再惦记");
        Assert.True(await editor.Close());
    });

    [Fact]
    public void 盘拔了再插上就存进去() => Writing("春茶\n", async open =>
    {
        var told = Told(open.Model);
        open.Editor.Beat = new Beat(TimeSpan.FromMilliseconds(30), TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(200));
        var (here, away) = (open.Desk.Folder.Root, open.Desk.Folder.Root + "拔了");
        Directory.Move(here, away);
        End(open.Paper);
        open.Paper.Put("一两\n");
        await Until(() => open.Editor.IsKept, "先留在这台电脑上");
        Assert.Equal("春茶\n一两\n", Assert.Single(await open.Desk.Library.Rescues()).Text);
        await Task.Delay(500);
        Assert.Single(told);
        // 不用人管，隔一会儿自己再试。
        Directory.Move(away, here);
        await Until(() => open.Editor.Trouble is null, "自己又存了一次");
        Assert.Equal("春茶\n一两\n", open.Disk);
        Assert.Empty(await open.Desk.Library.Rescues());
        Assert.Single(told);
    });

    [Fact]
    public void 底稿和磁盘上的合不到一起两份都留着() => Writing("春茶\n", async open =>
    {
        await open.Desk.Library.SetReadOnly(open.Desk.Place, true);
        open.Paper.Choose(2);
        open.Paper.Type("一两");
        await open.Editor.Close();
        open.Desk.Folder.Put("春茶二两\n", "记.md");
        await open.Desk.Library.SetReadOnly(open.Desk.Place, false);
        await open.Model.Refresh();
        var (editor, paper) = await Again(open);
        await Handy.Until(async () => (await open.Desk.Library.Rescues()).Count == 0, "存进去");
        Assert.Equal(("春茶一两\n", "春茶一两\n"), (paper.Text, open.Disk));
        var copy = Assert.Single(await open.Desk.Library.Docs(), it => it.Original is not null);
        Assert.Equal("春茶二两\n", (await open.Desk.Library.Open(copy.Id)).Text);
        await editor.Close();
    });

    /// <summary>正开着的又去点“还没存进去”，不能另写一篇，不然关的时候又留一份底稿，越点越多。</summary>
    [Fact]
    public void 正开着的点了还是这一篇() => Writing("春茶\n", async open =>
    {
        await open.Desk.Library.AddOwn("随手记");
        await open.Model.Refresh();
        open.Model.Show(open.Editor.Doc);
        Directory.Move(open.Desk.Folder.Root, open.Desk.Folder.Root + "拔了");
        End(open.Paper);
        open.Paper.Put("一两\n");
        await open.Editor.Save();
        await open.Model.Resume(Assert.Single(await open.Desk.Library.Rescues()));
        Assert.Equal(open.Editor.Doc, open.Model.Doc);
        Assert.Single(await open.Desk.Library.Rescues());
        Directory.Move(open.Desk.Folder.Root + "拔了", open.Desk.Folder.Root);
    });

    [Fact]
    public void 改回了原样就没有要留的() => Writing("春茶\n", async open =>
    {
        await open.Desk.Library.SetReadOnly(open.Desk.Place, true);
        open.Paper.Choose(2);
        open.Paper.Type("一");
        Assert.False(await open.Editor.Save());
        open.Editor.Undo();
        Assert.True(await open.Editor.Save());
        Assert.Null(open.Editor.Trouble);
        Assert.Empty(await open.Desk.Library.Rescues());
    });

    [Fact]
    public void 换了一种原因要再说一次() => Writing("春茶\n", async open =>
    {
        var told = Told(open.Model);
        // 不许它自己插进来存一次。
        open.Editor.Beat = new Beat(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        await open.Desk.Library.SetReadOnly(open.Desk.Place, true);
        End(open.Paper);
        open.Paper.Put("一两\n");
        await open.Editor.Save();
        await open.Desk.Library.SetReadOnly(open.Desk.Place, false);
        Directory.Move(open.Desk.Folder.Root, open.Desk.Folder.Root + "拔了");
        await open.Editor.Save();
        Directory.Move(open.Desk.Folder.Root + "拔了", open.Desk.Folder.Root);
        Assert.Equal((2, 2), (told.Count, told.Distinct().Count()));
    });

    [Fact]
    public void 连底稿也留不下就叫人先复制() => Writing("春茶\n", async open =>
    {
        var told = Told(open.Model);
        open.Desk.Home.Put("占着", "库/drafts");
        await open.Desk.Library.SetReadOnly(open.Desk.Place, true);
        End(open.Paper);
        open.Paper.Put("一两\n");
        Assert.False(await open.Editor.Save());
        await open.Editor.Save();
        Assert.False(open.Editor.IsKept);
        Assert.Contains("先把字复制出来", Assert.Single(told));
    });

    /// <summary>自己隔一会儿再试的不出声；人点的“再试一次”还是没成，要让他知道点到了。</summary>
    [Fact]
    public void 人点的再试没成也说一声() => Writing("春茶\n", async open =>
    {
        var told = Told(open.Model);
        await open.Desk.Library.SetReadOnly(open.Desk.Place, true);
        End(open.Paper);
        open.Paper.Put("一两\n");
        await open.Editor.Save();
        Assert.False(await open.Editor.Retry());
        Assert.Equal([open.Editor.Trouble!.Message, open.Editor.Trouble!.Message], told);
        await open.Editor.Save();
        Assert.Equal(2, told.Count);
    });

    /// <summary>盘满了，文件里、底稿里都写不下。换一篇看，不能把这一篇的字换没了。</summary>
    [Fact]
    public void 哪儿都留不下的再打开还在() => Writing("春茶\n", async open =>
    {
        open.Desk.Home.Put("占着", "库/drafts");
        await open.Desk.Library.SetReadOnly(open.Desk.Place, true);
        End(open.Paper);
        open.Paper.Put("一两\n");
        await open.Model.Refresh();
        Assert.False(await open.Editor.Close());
        Assert.False(open.Editor.IsKept);
        // 关窗口的时候也还拦得住。
        Assert.Equal([open.Editor], await open.Model.SaveAll());
        var (other, _) = await Again(open, await open.Desk.Id("另一篇.md"));
        Assert.True(await other.Close());

        var (editor, paper) = await Again(open);
        Assert.Equal("春茶\n一两\n", paper.Text);
        await open.Model.SetReadOnly(open.Desk.Place, false);
        await Until(() => open.Disk == "春茶\n一两\n", "能写了就存进去");
        Assert.True(await editor.Close());
        Assert.Empty(open.Model.Editors);
    }, others: ("另一篇.md", "别的"));

    [Fact]
    public void 存不进去的另存一份() => Writing("春茶\n", async open =>
    {
        var other = await open.Desk.Library.AddOwn("随手记");
        await open.Desk.Library.SetReadOnly(open.Desk.Place, true);
        End(open.Paper);
        open.Paper.Put("一两\n");
        await open.Editor.Save();
        await open.Editor.SaveCopy(other.Id);
        var copy = open.Model.Card(open.Model.Doc!.Value)!;
        Assert.Equal((other.Id, "记.md"), (copy.Place, copy.Path));
        Assert.Equal("春茶\n一两\n", (await open.Desk.Library.Open(copy.Id)).Text);
        // 字已经在那一份里，这一篇回到磁盘上的样子。
        Assert.Equal("春茶\n", open.Paper.Text);
        Assert.Null(open.Editor.Trouble);
        Assert.Empty(await open.Desk.Library.Rescues());
        Assert.True(await open.Editor.Close());
    });

    [Fact]
    public void 不要了就回到磁盘上的样子() => Writing("春茶\n", async open =>
    {
        await open.Desk.Library.SetReadOnly(open.Desk.Place, true);
        End(open.Paper);
        open.Paper.Put("一两\n");
        Assert.Equal([open.Editor], await open.Model.SaveAll());
        await open.Editor.GiveUp();
        Assert.Equal("春茶\n", open.Paper.Text);
        Assert.True(open.Editor is { IsSaved: true, IsKept: false, Trouble: null });
        Assert.Empty(await open.Desk.Library.Rescues());
        // 关窗口的时候不会再被它拦住。
        Assert.Empty(await open.Model.SaveAll());
        Assert.True(await open.Editor.Close());
        Assert.Empty(await open.Desk.Library.Rescues());
    });

    /// <summary>出了没料到的错，等不了界面线程轮到谁，当场就要留下。</summary>
    [Fact]
    public void 出事了当场先留一份() => Writing("春茶\n", async open =>
    {
        End(open.Paper);
        open.Paper.Put("一两\n");
        // 中间没有让出去过：界面线程正卡在出错的那个地方。
        open.Model.KeepNow(TimeSpan.FromSeconds(5));
        Assert.True(File.Exists(open.Desk.Home.File($"库/drafts/{open.Editor.Doc}.json")));
        Assert.Equal("春茶\n", open.Disk);
        // 没死成就照常存，留的那份也清掉。
        Assert.True(await open.Editor.Save());
        Assert.Equal("春茶\n一两\n", open.Disk);
        Assert.Empty(await open.Desk.Library.Rescues());
    });

    [Fact]
    public void 另存没成的不许丢字() => Writing("春茶\n", async open =>
    {
        await open.Desk.Library.SetReadOnly(open.Desk.Place, true);
        End(open.Paper);
        open.Paper.Put("一两\n");
        await open.Editor.Save();
        await open.Editor.SaveCopy(open.Desk.Place);
        Assert.Equal("春茶\n一两\n", open.Paper.Text);
        Assert.Single(await open.Desk.Library.Rescues());
    });

    // 多久存一次

    [Fact]
    public void 一直不停笔也隔一会儿就存() => Writing("", async open =>
    {
        Assert.Equal(new Beat(TimeSpan.FromMilliseconds(800), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30)), open.Editor.Beat);
        // 停笔要等很久才存，这里存下来的只能是因为到了最多那么久。
        open.Editor.Beat = new Beat(TimeSpan.FromSeconds(60), TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(60));
        for (var round = 1; round <= 2; round++)
        {
            var before = open.Disk;
            await Until(() =>
            {
                open.Paper.Type("字");
                return open.Disk != before;
            }, $"打着打着存第 {round} 次");
        }
    });

    [Fact]
    public void 正打着拼音不存打完马上补上() => Writing("春茶", async open =>
    {
        open.Editor.Beat = new Beat(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(30));
        End(open.Paper);
        foreach (var part in (string[])["y", "yi", "yil", "yili", "yilia", "yilian", "yiliang"])
        {
            open.Paper.Compose(part);
            await Task.Delay(80);
        }
        Assert.Equal("春茶", open.Disk);
        open.Editor.Beat = open.Editor.Beat with { Pause = TimeSpan.FromSeconds(20) };
        open.Paper.Commit("一两");
        await Until(() => open.Disk != "春茶", "打完就存");
        Assert.Equal("春茶一两", open.Disk);
    });

    // 只看不改

    [Fact]
    public void 锁住了就只能看() => Writing("- [ ] 浇花\n", async open =>
    {
        Assert.False(open.Editor.IsLocked);
        End(open.Paper);
        open.Paper.Put("- [ ] 取快递\n");
        // 手上写到一半的先存好，再锁上。
        await open.Model.SetReadOnly(open.Desk.Place, true);
        Assert.True(open.Editor.IsLocked);
        Assert.False(open.Editor.IsWriting);
        const string saved = "- [ ] 浇花\n- [ ] 取快递\n";
        Assert.Equal(saved, open.Disk);

        open.Editor.Check(2);
        open.Editor.Undo();
        open.Editor.RedoStep();
        open.Editor.Insert("粘贴的");
        open.Editor.Replace("没了");
        Assert.False(open.Editor.Press(TextKey.Strong));
        await Assert.ThrowsAsync<Trouble>(() => open.Editor.Attach([1], "图.png", "附件"));
        Assert.Equal((saved, saved), (open.Paper.Text, open.Editor.Draft.Text));
        // 文本框没拦住的，也退回去。
        open.Paper.Put("漏进来的");
        Assert.Equal((saved, saved), (open.Paper.Text, open.Editor.Draft.Text));
        Assert.Null(open.Editor.Trouble);

        await open.Model.SetReadOnly(open.Desk.Place, false);
        Assert.False(open.Editor.IsLocked);
        Assert.True(open.Editor.IsWriting);
        open.Editor.Check(2);
        Assert.Equal("- [x] 浇花\n- [ ] 取快递\n", open.Paper.Text);
    });

    [Fact]
    public void 锁上和打开都说一声() => Writing("字", async open =>
    {
        var seen = new List<bool>();
        open.Editor.Changed += () => seen.Add(open.Editor.IsLocked);
        await open.Model.SetReadOnly(open.Desk.Place, true);
        Assert.Contains(true, seen);
        seen.Clear();
        await open.Model.SetReadOnly(open.Desk.Place, false);
        Assert.Contains(false, seen);
    });

    // 翻到哪一节

    private static readonly string Long = "# 部署\n\n" + string.Concat(Enumerable.Repeat("一行。\n\n", 60)) + "## 回滚\n\n先停写。\n";

    [Fact]
    public void 链接写明了哪一节就翻到那里() => Writing("看[[部署手册#回滚]]", async open =>
    {
        var id = await open.Desk.Id("部署手册.md");
        open.Model.Show(id, "回滚");
        // 大纲要过一会儿才有，刚打开也要翻得到。
        var editor = await open.Model.Edit(id, Skins.Page(), new EvenRuler());
        Assert.True(editor!.Arrive());
        var paper = new Paper(editor);
        editor.Attach(paper);
        var at = Span.At(Long.IndexOf("## 回滚", StringComparison.Ordinal));
        // 摆到最上面：只露出个标题，底下写的什么还得自己往下翻。
        Assert.Equal((at.Start, at), (paper.Top, paper.Selection));
        // 看过就清掉，不会每次都翻回来。
        Assert.False(editor.Arrive());

        // 点的正是开着的这一篇，也要翻。
        paper.Choose(0);
        var moves = 0;
        open.Model.Moved += () => moves++;
        open.Model.Show(id, "回滚");
        Assert.Equal(1, moves);
        paper.Top = 0;
        Assert.True(editor.Arrive());
        Assert.Equal((at.Start, at), (paper.Top, paper.Selection));

        // 没有这一节，停在原处，也不出声。
        var told = Told(open.Model);
        paper.Choose(0);
        open.Model.Show(id, "没有这一节");
        editor.Arrive();
        Assert.Equal(Span.At(0), paper.Selection);
        Assert.Empty(told);
        await editor.Close();
    }, others: ("部署手册.md", Long));

    [Fact]
    public void 待办和搜索还是翻到那几个字() => Writing("一二三四", open =>
    {
        open.Model.Show(open.Editor.Doc, new Span(1, 3));
        Assert.True(open.Editor.Arrive());
        Assert.Equal(new Span(1, 3), open.Paper.Shown);
        Assert.Null(open.Model.Place);
    });

    // 待办

    private static async Task Tick(Open open, int at = 0)
    {
        var todos = await open.Desk.Library.Todos();
        await open.Model.Complete(todos[at]);
    }

    [Fact]
    public void 在待办页勾了开着的那篇跟着变() => Writing("- [ ] 浇花\n- [ ] 取快递\n", async open =>
    {
        open.Paper.Choose(4);
        await Tick(open, 1);
        await Until(() => open.Paper.Text == "- [ ] 浇花\n- [x] 取快递\n", "跟着打上勾");
        Assert.Equal(open.Paper.Text, open.Disk);
        Assert.Equal(Span.At(4), open.Paper.Selection);
        // 也能一步撤回来。
        open.Editor.Undo();
        Assert.Equal("- [ ] 浇花\n- [ ] 取快递\n", open.Paper.Text);
    });

    [Fact]
    public void 勾的时候手上写到一半的也在() => Writing("- [ ] 浇花\n", async open =>
    {
        End(open.Paper);
        open.Paper.Put("- [ ] 取快递\n");
        await Tick(open);
        await Until(() => open.Paper.Text == "- [x] 浇花\n- [ ] 取快递\n", "两样都在");
        await Until(() => open.Disk == open.Paper.Text, "都存进去");
        Assert.Single(await open.Desk.All());
    });

    /// <summary>方框当场打了勾，没勾成要能退回来，所以得知道什么时候做完。</summary>
    [Fact]
    public void 勾完了才回来() => Writing("- [ ] 浇花\n", async open =>
    {
        var todo = Assert.Single(await open.Desk.Library.Todos());
        await open.Model.Complete(todo);
        Assert.Equal("- [x] 浇花\n", open.Disk);
        Assert.Empty(await open.Desk.Library.Todos());
        // 位置已经对不上的不乱改。
        await open.Model.Complete(todo with { Mark = 1 });
        Assert.Equal("- [x] 浇花\n", open.Disk);
    });

    // 换样子

    [Fact]
    public void 换样子前后什么都不变() => Writing("第一行\n\n第二行\n\n第三行\n", async open =>
    {
        End(open.Paper);
        open.Paper.Type("第四行");
        open.Editor.Press(TextKey.Strong);
        var text = open.Paper.Text;
        open.Paper.Choose(6, 8);
        open.Paper.Top = 5;
        open.Editor.Detach();

        // 新的一页照新样子铺，拿到的还是这一篇，不用再读一遍。
        var editor = open.Editor;
        Assert.Same(editor, await open.Model.Edit(editor.Doc, Skins.Page("ink", 500), new EvenRuler()));
        var paper = new Paper(editor);
        editor.Attach(paper);
        Assert.Equal((text, new Span(6, 8), 5), (paper.Text, paper.Selection, paper.Top));
        Assert.Equal(500, editor.Page.Width + editor.Page.Margin * 2, 1);
        // 撤销一步一步都还在。
        editor.Undo();
        editor.Undo();
        Assert.DoesNotContain("**", paper.Text);
        while (editor.Draft.CanUndo) editor.Undo();
        Assert.Equal("第一行\n\n第二行\n\n第三行\n", paper.Text);
        while (editor.Draft.CanRedo) editor.RedoStep();
        Assert.Equal(text, paper.Text);
        await editor.Save();
        Assert.Equal(text, open.Disk);
    });

    [Fact]
    public void 旧的那一页后来的动静不算() => Writing("第一行\n", async open =>
    {
        open.Paper.Compose("ni");
        open.Editor.Detach();
        // 拼音打到一半换的，不能一直当成还在打。
        Assert.False(open.Editor.IsComposing);
        var text = open.Editor.Draft.Text;
        open.Editor.Heard("");
        Assert.Equal(text, open.Editor.Draft.Text);
        var paper = new Paper(open.Editor);
        open.Editor.Attach(paper);
        open.Editor.Write(true, paper);
        open.Editor.Heard("", open.Paper);
        open.Editor.SelectionChanged(open.Paper);
        open.Editor.Write(false, open.Paper);
        Assert.Equal((text, text, true), (open.Editor.Draft.Text, paper.Text, open.Editor.IsWriting));
        await Until(() => open.Disk == text, "照样存");
    });

    [Fact]
    public void 换样子的空当里别处改了选区跟着走() => Writing("第一段。\n\n第二段。\n", async open =>
    {
        open.Paper.Choose(6, 8);
        open.Paper.Top = 6;
        open.Editor.Detach();
        open.Desk.Folder.Put("加一行。\n\n第一段。\n\n第二段。\n", "记.md");
        await open.Desk.Library.Refresh(open.Desk.Place);
        await Until(() => open.Editor.Draft.Text.StartsWith("加一行", StringComparison.Ordinal), "并进来");
        var paper = new Paper(open.Editor);
        open.Editor.Attach(paper);
        Assert.Equal((new Span(12, 14), 12), (paper.Selection, paper.Top));
    });

    [Fact]
    public void 没人接的那一篇开别的时候关掉() => Writing("第一行\n", async open =>
    {
        End(open.Paper);
        open.Paper.Put("第二行\n");
        open.Editor.Detach();
        var (other, _) = await Again(open, await open.Desk.Id("另一篇.md"));
        Assert.Equal("第一行\n第二行\n", open.Disk);
        Assert.Equal([other], open.Model.Editors);
        await other.Close();
        Assert.Empty(open.Model.Editors);
    }, others: ("另一篇.md", "别的"));

    [Fact]
    public void 换了样子手写的那张图还插得进去() => Writing("第一行\n", async open =>
    {
        End(open.Paper);
        open.Editor.Detach();
        await open.Editor.Attach([1, 2, 3], "手写.svg", "手写");
        await open.Editor.Close();
        Assert.Contains("](手写/手写.svg)", open.Disk);
    });

    // 要走了

    /// <summary>和真的资料库一样，只是存起来没完没了。</summary>
    public class Stuck : DispatchProxy
    {
        internal ILibrary Real = null!;
        internal readonly List<string> Asked = [];
        internal bool IsStuck;
        internal readonly TaskCompletionSource Loose = new();

        /// <summary>这几样已经做完了，拖着不说。</summary>
        internal readonly Dictionary<string, Task> Slow = [];

        internal static (ILibrary Library, Stuck Stuck) Over(ILibrary real)
        {
            var library = Create<ILibrary, Stuck>();
            ((Stuck)library).Real = real;
            return (library, (Stuck)library);
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            lock (Asked) Asked.Add(method!.Name);
            if (Slow.TryGetValue(method.Name, out var wait)) return Linger((Task)method.Invoke(Real, args)!, wait);
            if (!IsStuck) return method.Invoke(Real, args);
            return method.Name switch
            {
                nameof(ILibrary.Save) => Late((DocId)args![0]!, (string)args[1]!, (string)args[2]!),
                nameof(IAsyncDisposable.DisposeAsync) => new ValueTask(Loose.Task),
                _ => method.Invoke(Real, args),
            };
        }

        private static async Task Linger(Task work, Task wait)
        {
            await work;
            await wait;
        }

        private async Task<SaveResult> Late(DocId id, string text, string version)
        {
            await Loose.Task;
            return await Real.Save(id, text, version);
        }
    }

    private void Leaving(Func<AppModel, Stuck, Desk, Editor, Paper, Task> work) => Loop.Run(async () =>
    {
        var desk = await Desk(("记.md", "春茶\n"));
        var (library, stuck) = Stuck.Over(desk.Library);
        var model = new AppModel(library, new Memory());
        await model.Refresh();
        if (await model.Edit(await desk.Id("记.md"), Skins.Page(), new EvenRuler()) is not { } editor) throw new InvalidOperationException("没打开");
        var paper = new Paper(editor);
        editor.Attach(paper);
        editor.Write(true);
        End(paper);
        paper.Put("最后几个字\n");
        await work(model, stuck, desk, editor, paper);
    });

    [Fact]
    public void 走之前先存好再传() => Leaving(async (model, stuck, desk, editor, _) =>
    {
        Assert.Empty(await model.SaveAll());
        Assert.Equal("春茶\n最后几个字\n", desk.Folder.Text("记.md"));
        model.Finish(editor.Close);
        await model.Leave();
        Assert.Empty(model.Editors);
        Assert.True(stuck.Asked.IndexOf(nameof(ILibrary.Flush)) > stuck.Asked.LastIndexOf(nameof(ILibrary.Save)));
    });

    [Fact]
    public void 存不完到点就走字先留下() => Leaving(async (model, stuck, desk, editor, _) =>
    {
        stuck.IsStuck = true;
        var start = Environment.TickCount64;
        Assert.Equal([editor], await model.SaveAll(TimeSpan.FromMilliseconds(300)));
        Assert.True(editor.IsKept);
        Assert.Equal("春茶\n最后几个字\n", Assert.Single(await desk.Library.Rescues()).Text);
        model.Finish(editor.Close);
        await model.Quit(TimeSpan.FromMilliseconds(300));
        Assert.InRange(Environment.TickCount64 - start, 500, 4000);
        Assert.Single(await desk.Library.Rescues());
    });

    [Fact]
    public void 卡住的那一篇不挡着再打开() => Leaving(async (model, stuck, desk, editor, _) =>
    {
        stuck.IsStuck = true;
        model.Patience = TimeSpan.FromMilliseconds(200);
        model.Finish(editor.Close);
        var again = await model.Edit(editor.Doc, Skins.Page(), new EvenRuler()).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("春茶\n最后几个字\n", again!.Draft.Text);
        // 后来两次都存成了，还是那些字，也没有多出一份。
        stuck.Loose.SetResult();
        Assert.True(await again.Close());
        await model.Finished();
        Assert.Equal("春茶\n最后几个字\n", desk.Folder.Text("记.md"));
        Assert.Equal(["记.md"], await desk.All());
        Assert.Empty(await desk.Library.Rescues());
    });

    [Fact]
    public void 卡住的后来存成了底稿就清掉() => Leaving(async (model, stuck, desk, editor, _) =>
    {
        stuck.IsStuck = true;
        await model.SaveAll(TimeSpan.FromMilliseconds(100));
        Assert.Single(await desk.Library.Rescues());
        stuck.Loose.SetResult();
        await Handy.Until(async () => (await desk.Library.Rescues()).Count == 0, "清掉");
        Assert.Equal("春茶\n最后几个字\n", desk.Folder.Text("记.md"));
        Assert.True(editor is { IsKept: false, Trouble: null });
    });

    /// <summary>网络盘卡死了，另存到别处不能跟着一起等。</summary>
    [Fact]
    public void 卡住的也能另存一份() => Leaving(async (model, stuck, desk, editor, _) =>
    {
        var other = await desk.Library.AddOwn("随手记");
        await model.Refresh();
        stuck.IsStuck = true;
        Assert.Equal([editor], await model.SaveAll(TimeSpan.FromMilliseconds(100)));
        Assert.True(await editor.SaveCopy(other.Id).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("春茶\n最后几个字\n", (await desk.Library.Open(model.Doc!.Value)).Text);
        Assert.Empty(await desk.Library.Rescues());
        // 可以放心走了。
        Assert.Empty(await model.SaveAll(TimeSpan.FromMilliseconds(100)));
    });

    /// <summary>别的一篇存到一半卡住了，这一篇照样扔得掉。</summary>
    [Fact]
    public void 有一篇卡住了别的照样扔得掉() => Leaving(async (model, stuck, desk, editor, _) =>
    {
        var other = await desk.Library.Create(desk.Place, "", "旧的", "不要了");
        await model.Refresh();
        stuck.IsStuck = true;
        model.Patience = TimeSpan.FromMilliseconds(200);
        model.Finish(editor.Close);
        model.Trash(other);
        await Handy.Until(async () => (await desk.Library.Binned()).Any(), "扔掉");
        Assert.Equal(["记.md"], await desk.All());
    });

    /// <summary>刚存成、正清着底稿，又写了几个字，等不及存完又留了一份。这一份存成以后也要清掉，不然下次打开会拿旧字去合。</summary>
    [Fact]
    public void 正清着的时候又留下的也清得掉() => Leaving(async (model, stuck, desk, editor, paper) =>
    {
        var cleared = new TaskCompletionSource();
        stuck.IsStuck = true;
        await model.SaveAll(TimeSpan.FromMilliseconds(100));
        stuck.Slow[nameof(ILibrary.Discard)] = cleared.Task;
        stuck.Loose.SetResult();
        await Until(() => stuck.Asked.Contains(nameof(ILibrary.Discard)), "存成了，在清底稿");
        paper.Put("又写的\n");
        await model.SaveAll(TimeSpan.FromMilliseconds(100));
        Assert.Equal("春茶\n最后几个字\n又写的\n", Assert.Single(await desk.Library.Rescues()).Text);
        Assert.True(editor.IsKept);
        cleared.SetResult();
        Assert.True(await editor.Save());
        Assert.Equal("春茶\n最后几个字\n又写的\n", desk.Folder.Text("记.md"));
        Assert.Empty(await desk.Library.Rescues());
    });

    /// <summary>正说着没存进去，又打了几个字：这几个字还是停笔就存、就留，不能跟着等半分钟。</summary>
    [Fact]
    public void 没存进去的时候接着打的字也马上留() => Leaving(async (model, stuck, desk, editor, paper) =>
    {
        editor.Beat = new Beat(TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1));
        Directory.Move(desk.Folder.Root, desk.Folder.Root + "拔了");
        var kept = new TaskCompletionSource();
        stuck.Slow[nameof(ILibrary.Keep)] = kept.Task;
        var saving = editor.Save();
        await Until(() => stuck.Asked.Contains(nameof(ILibrary.Keep)), "正留着底稿");
        paper.Put("又写的\n");
        kept.SetResult();
        Assert.False(await saving);
        await Handy.Until(async () => (await desk.Library.Rescues()).Single().Text.EndsWith("又写的\n", StringComparison.Ordinal), "后来的字也留下");
        Directory.Move(desk.Folder.Root + "拔了", desk.Folder.Root);
    });

    /// <summary>两处一起要关它，后说的那个也要等存完、收好，不能先说关好了。</summary>
    [Fact]
    public void 正关着又叫一次关_等它真的关完() => Writing("一\n", async open =>
    {
        open.Paper.Choose(1);
        open.Paper.Type("二");
        var first = open.Editor.Close();
        Assert.True(await open.Editor.Close());
        Assert.True(first.IsCompleted);
        Assert.Equal(("一二\n", 0), (open.Disk, open.Model.Editors.Count));
    });
}
