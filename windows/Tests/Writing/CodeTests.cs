using Markio.Design;
using Markio.Tests.Library;
using Markio.Tests.Text;
using Markio.Text;
using Markio.Writing;
using Xunit;

namespace Markio.Tests.Writing;

/// <summary>源码那一面、三种看法、编码、手动保存。</summary>
public class CodeTests : DesktopBench
{
    private protected sealed record Bench(AppModel Model, Desk Desk, Editor Editor, CodePaper Code);

    /// <summary>用源码打开一个文件来写。</summary>
    private void Coding(string path, string text, Func<Bench, Task> work, bool savesItself = true) => Loop.Run(async () =>
    {
        var desk = await Desk((path, text));
        var model = new AppModel(desk.Library, new Kept { SavesItself = savesItself, OpensIn = ViewMode.Source }) { IsDesk = true };
        await model.Refresh();
        await model.Open(new Where(desk.Place, path));
        var editor = await model.Edit(model.Doc!.Value, Skins.Page(), new EvenRuler());
        var code = new CodePaper(editor!);
        editor!.Attach(code);
        await work(new Bench(model, desk, editor, code));
        Assert.Equal(editor.Draft.Text, code.Text);
        await editor.Close();
        await model.Finished();
    });

    private sealed class Kept : IMemory
    {
        public string Skin { get; set; } = "native";
        public Shade Shade { get; set; }
        public IReadOnlyDictionary<string, int> BookColors { get; set; } = new Dictionary<string, int>();
        public bool ShowsSide { get; set; } = true;
        public IReadOnlyList<int>? Window { get; set; }
        public ViewMode OpensIn { get; set; }
        public bool SavesItself { get; set; }
    }

    private static async Task Until(Func<bool> isDone, string what) => await Handy.Until(() => Task.FromResult(isDone()), what);

    [Theory]
    [InlineData("a.txt"), InlineData("a.md")]
    public void 一个换行是两个字的_光标不停在中间_删也不剩半个(string path) => Coding(path, "- 一 \r\n- 二二\r\n\r\n三 b\r\n  c\r\n", bench =>
    {
        var (editor, dice) = (bench.Editor, new Random(11));
        CaretStep[] steps = Enum.GetValues<CaretStep>();
        for (var turn = 0; turn < 4000; turn++)
        {
            var most = editor.Draft.Length;
            Span Any() => new Span(dice.Next(most + 1), dice.Next(most + 1)) is var one && one.Start <= one.End ? one : new Span(one.End, one.Start);
            // 点到哪里都行，从别处跳过来的也不管停在哪。
            if (dice.Next(4) == 0) editor.Hold(new Carets(Enumerable.Range(0, dice.Next(1, 4)).Select(_ => dice.Next(3) == 0 ? Any() : Span.At(dice.Next(most + 1)))));
            if (dice.Next(12) == 0) editor.Reveal(Any());
            var step = steps[dice.Next(steps.Length)];
            editor.Act(dice.Next(9) switch
            {
                0 => new CaretAction.Move(step), 1 => new CaretAction.Select(step), 2 => CaretAction.Enter, 3 => new CaretAction.Type("字"), 4 => new CaretAction.Paste("甲\n乙"),
                5 => dice.Next(2) == 0 ? CaretAction.Tab : CaretAction.BackTab, 6 => dice.Next(2) == 0 ? CaretAction.AddAbove : CaretAction.AddBelow, _ => new CaretAction.Delete(step),
            });
            // 换行全删光了的，新写的照平常的来，不看这一种。
            while (!editor.Draft.Text.Contains("\r\n") && editor.Draft.CanUndo) editor.Undo();
            Assert.DoesNotMatch("\r(?!\n)|(?<!\r)\n", editor.Draft.Text);
            foreach (var caret in editor.Carets.All) foreach (var at in (int[])[caret.Anchor, caret.Head]) Assert.False(at > 0 && at < editor.Draft.Length && editor.Draft.Text[at - 1] == '\r' && editor.Draft.Text[at] == '\n', $"第 {turn} 下，光标停在一对换行中间");
            if (editor.Draft.Length < 12) editor.Undo();
            if (editor.Draft.Length > 300) editor.Hold(new Carets([new Span(0, 200)]));
        }
        return Task.CompletedTask;
    });

    [Fact]
    public void 几个光标写完存进文件_撤销一次回去() => Coding("配置.ini", "a=1\nb=2\n", async bench =>
    {
        var (editor, code) = (bench.Editor, bench.Code);
        Assert.True(editor is { Mode: ViewMode.Source, IsCoding: true, Modes: [ViewMode.Source], Draft.IsPlain: true });
        code.Choose(Span.At(3), Span.At(7));
        code.Type("0(");
        Assert.Equal("a=10()\nb=20()\n", code.Text);
        Assert.Equal(new CaretPlace(2, 6, 0, 2), editor.Caret);
        Assert.False(editor.IsSaved);
        Assert.True(await editor.Save());
        Assert.Equal("a=10()\nb=20()\n", bench.Desk.Folder.Text("配置.ini"));
        editor.Undo();
        Assert.Equal("a=1\nb=2\n", code.Text);
        Assert.Equal([Span.At(3), Span.At(7)], code.Carets.Ranges);
        Assert.False(editor.IsSaved);
        editor.RedoStep();
        // 回到存过的那一份，就不用再存。
        Assert.True(editor.IsSaved);
    });

    [Fact]
    public void 行工具_跳到第几行_选了多少字() => Coding("名单.txt", "第10节\n第2节\n第1节\n", async bench =>
    {
        var (editor, code) = (bench.Editor, bench.Code);
        Assert.True(await editor.Run(LineTool.Sort));
        // 这里的排序是数字一个字一个字地比。
        Assert.Equal("第10节\n第1节\n第2节\n", code.Text);
        editor.Go(2, 3);
        Assert.Equal((Span.At(7), new CaretPlace(2, 3, 0, 1)), (code.Shown, editor.Caret));
        editor.Go(99);
        Assert.Equal(4, editor.Caret.Line);
        editor.Go(1, 99);
        Assert.Equal(new CaretPlace(1, 5, 0, 1), editor.Caret);
        editor.Act(new CaretAction.Select(CaretStep.Bottom));
        Assert.Equal(6, editor.Caret.Picked);
        editor.Undo();
        Assert.Equal("第10节\n第2节\n第1节\n", code.Text);
    });

    /// <summary>长的在后台算，算的时候又写了字，照新的再来。</summary>
    [Fact]
    public void 长文在后台排_中间写的字不丢() => Coding("长.txt", string.Concat(Enumerable.Range(0, 60_000).Select(at => $"{at * 7919 % 60_000:D5}\n")), async bench =>
    {
        var (editor, code) = (bench.Editor, bench.Code);
        var sorting = editor.Run(LineTool.Sort);
        Assert.True(editor.IsBusy);
        code.Choose(Span.At(0));
        code.Type("9");
        Assert.True(await sorting);
        Assert.False(editor.IsBusy);
        Assert.Equal("00001\n00002\n", code.Text[..12]);
        Assert.Equal("900000", Assert.Single(code.Text.Split('\n'), line => line.Length == 6));
        Assert.Equal(360_001, code.Text.Length);
        // 不要了就停，一个字也没动。
        var again = editor.Run(LineTool.Reverse);
        editor.StopWork();
        Assert.False(await again);
        Assert.Equal("00001", code.Text[..5]);
    });

    [Fact]
    public void 编码和换行改了马上写进文件() => Coding("旧.txt", "你好\n茶\n", async bench =>
    {
        var editor = bench.Editor;
        Assert.True(await editor.Recode(new Coding(TextEncoding.Gb18030, Newline.CrLf)));
        byte[] gb = [0xC4, 0xE3, 0xBA, 0xC3, 0x0D, 0x0A, 0xB2, 0xE8, 0x0D, 0x0A];
        Assert.Equal(gb, File.ReadAllBytes(bench.Desk.Folder.File("旧.txt")));
        Assert.Equal((new Coding(TextEncoding.Gb18030, Newline.CrLf), true), (editor.Coding, editor.IsSaved));
        Assert.Equal("你好\r\n茶\r\n", bench.Code.Text);
        // 有字存不下：说是哪一个，原件不动，字留着。
        bench.Code.Choose(Span.At(0));
        bench.Code.Type("\uE5E5");
        Assert.False(await editor.Save());
        Assert.Equal((TroubleCode.Unencodable, true), (editor.Trouble!.Code, editor.IsKept));
        Assert.Equal(gb, File.ReadAllBytes(bench.Desk.Folder.File("旧.txt")));
        // 人点了改存成 UTF-8，就存进去了。
        Assert.True(await editor.Recode(new Coding(TextEncoding.Utf8, Newline.Lf)));
        Assert.Null(editor.Trouble);
        Assert.Equal("\uE5E5你好\n茶\n", bench.Desk.Folder.Text("旧.txt"));
        Assert.Empty(await bench.Desk.Library.Rescues());
        // 照别的编码读不通，还是原来的样子。
        Assert.False(await editor.Reread(TextEncoding.Gb18030));
        Assert.Equal((TextEncoding.Utf8, "\uE5E5你好\n茶\n"), (editor.Coding.Encoding, bench.Code.Text));
    });

    [Fact]
    public void 认错了的重新读() => Coding("短.txt", "ab", async bench =>
    {
        Assert.True(await bench.Editor.Reread(TextEncoding.Utf16Le));
        Assert.Equal(("扡", TextEncoding.Utf16Le, true), (bench.Code.Text, bench.Editor.Coding.Encoding, bench.Editor.IsSaved));
    });

    /// <summary>粘贴进来的换行照这一篇的；存了以后和文件里一字不差。</summary>
    [Fact]
    public void 换行照这一篇的来() => Coding("a.txt", "一\r\n二\r\n", async bench =>
    {
        bench.Code.Choose(Span.At(6));
        bench.Editor.Act(new CaretAction.Paste("三\n四\n"));
        bench.Editor.Wrote(Span.At(0), "零\n");
        await bench.Editor.Save();
        Assert.Equal("零\r\n一\r\n二\r\n三\r\n四\r\n", bench.Desk.Folder.Text("a.txt"));
        Assert.Equal(bench.Desk.Folder.Text("a.txt"), bench.Code.Text);
        Assert.True(bench.Editor.IsSaved);
    });

    // 手动保存

    [Fact]
    public void 关了自动保存_按了才写_底稿一直留着() => Coding("a.txt", "一\n", async bench =>
    {
        var editor = bench.Editor;
        editor.Beat = new Beat(TimeSpan.FromMilliseconds(20), TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1));
        bench.Code.Choose(Span.At(1));
        bench.Code.Type("二");
        await Until(() => editor.IsKept, "留了底稿");
        Assert.Equal(("一\n", false, null), (bench.Desk.Folder.Text("a.txt"), editor.IsSaved, editor.Trouble));
        Assert.Equal("一二\n", Assert.Single(await bench.Desk.Library.Rescues()).Text);
        // 关标签要先问一句。
        Assert.Equal([editor.Doc], await bench.Model.CloseTabs([editor.Doc]));
        Assert.Single(bench.Model.Tabs.List);
        Assert.True(await editor.SaveNow());
        Assert.Equal("一二\n", bench.Desk.Folder.Text("a.txt"));
        Assert.Empty(await bench.Desk.Library.Rescues());
        // “不存”：回到文件里的样子。
        bench.Code.Type("三");
        await editor.Save();
        await editor.GiveUp();
        Assert.Equal(("一二\n", true), (bench.Code.Text, editor.IsSaved));
        Assert.Empty(await bench.Model.CloseTabs([editor.Doc]));
        Assert.Empty(await bench.Desk.Library.Rescues());
        Assert.Equal("一二\n", bench.Desk.Folder.Text("a.txt"));
    }, savesItself: false);

    [Fact]
    public void 没按保存就退出_重开还在() => Loop.Run(async () =>
    {
        var desk = await Desk(("a.txt", "一\n"));
        var model = new AppModel(desk.Library, new Kept { SavesItself = false }) { IsDesk = true };
        await model.Refresh();
        await model.Open(new Where(desk.Place, "a.txt"));
        var editor = await model.Edit(model.Doc!.Value, Skins.Page(), new EvenRuler());
        editor!.Attach(new CodePaper(editor));
        editor.Act(new CaretAction.Type("新"));
        await model.Quit();
        Assert.Equal("一\n", desk.Folder.Text("a.txt"));
        var again = new AppModel(Library(desk.Home), new Kept { SavesItself = false }) { IsDesk = true };
        await again.Refresh();
        await again.Open(new Where(desk.Place, "a.txt"));
        editor = await again.Edit(again.Doc!.Value, Skins.Page(), new EvenRuler());
        Assert.Equal(("新一\n", false), (editor!.Draft.Text, editor.IsSaved));
        Assert.Equal("一\n", desk.Folder.Text("a.txt"));
        Assert.True(await editor.SaveNow());
        Assert.Equal("新一\n", desk.Folder.Text("a.txt"));
        await editor.Close();
    });

    // 折叠、书签、颜色

    [Fact]
    public void 折叠跟着字挪_光标进去就打开() => Coding("a.cs", "class A\n{\n    int a;\n    int b;\n}\nclass B\n{\n    int c;\n}\n", async bench =>
    {
        var (editor, code) = (bench.Editor, bench.Code);
        await Until(() => editor.Folds.Count == 2, "数好哪里能折");
        editor.Fold(editor.Folds[1], true);
        editor.Fold(editor.Folds[0], true);
        Assert.Equal([new Span(2, 4), new Span(7, 8)], editor.HiddenLines);
        // 上面多了一行，折着的还是那两节。
        code.Choose(Span.At(0));
        code.Type("// 注\n");
        await Until(() => editor.Folds.Count == 2 && editor.Folds[0].Line == 2, "重新数好");
        Assert.Equal([new Span(3, 5), new Span(8, 9)], editor.HiddenLines);
        Assert.Equal(2, editor.Stance.Folded.Count);
        editor.Go(4);
        Assert.Equal([new Span(8, 9)], editor.HiddenLines);
        editor.FoldAll(true);
        Assert.Equal(2, editor.HiddenLines.Count);
        // 光标在里面的时候折起来，挪到露着的那一行。
        editor.FoldAll(false);
        editor.Go(4);
        editor.Fold(editor.Folds[0], true);
        Assert.Equal(3, editor.Caret.Line);
    });

    [Fact]
    public void 书签跟着那一行走() => Coding("a.txt", "一\n二\n三\n四\n", async bench =>
    {
        var (editor, code) = (bench.Editor, bench.Code);
        editor.Bookmark(1);
        editor.Bookmark(3);
        Assert.Equal([1, 3], editor.Bookmarks);
        code.Choose(Span.At(0));
        code.Type("零\n");
        Assert.Equal([2, 4], editor.Bookmarks);
        editor.Go(3);
        await editor.Run(LineTool.MoveUp);
        Assert.Equal(("零\n二\n一\n三\n四\n", 1), (code.Text, editor.Bookmarks[0]));
        await editor.Run(LineTool.SortDown);
        Assert.Equal(["二", "四"], editor.Bookmarks.Select(line => editor.Draft.Words(editor.Draft.Lines.Range(line)).TrimEnd('\n')).Order());
        editor.Go(1);
        editor.NextBookmark();
        var first = editor.Caret.Line;
        editor.NextBookmark();
        editor.NextBookmark();
        Assert.Equal(first, editor.Caret.Line);
        // 只留带书签的行；删掉的行，书签也没了。
        await editor.Run(LineTool.Keep, onlyMarked: true);
        Assert.Equal(["二", "四"], code.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Order());
        Assert.Equal(2, editor.Bookmarks.Count);
        await editor.Run(LineTool.Delete, onlyMarked: true);
        Assert.Equal(("", 0), (code.Text, editor.Bookmarks.Count));
    });

    [Fact]
    public void 颜色照用途给() => Coding("a.md", "# 题\n\n**粗** `码` #标签\n", async bench =>
    {
        var (editor, text) = (bench.Editor, bench.Editor.Draft.Text);
        string Of(Use use) => string.Join('|', editor.Inks(new Span(0, text.Length)).Where(ink => ink.Use == use).Select(ink => text.Cut(ink.Range).TrimEnd('\n')));
        Assert.Equal(("# 题", "**粗**", "`码`", "#标签"), (Of(Use.Link), Of(Use.Heading), Of(Use.K2), Of(Use.K1)));
        Assert.Contains("**", Of(Use.Syn));
        await Task.CompletedTask;
    });

    // 三种看法

    [Fact]
    public void 三种看法来回换_字光标撤销都在() => Loop.Run(async () =>
    {
        var desk = await Desk(("记.md", "# 春茶\n\n正文\n"));
        var model = new AppModel(desk.Library, new Memory()) { IsDesk = true };
        await model.Refresh();
        model.Show(await desk.Id("记.md"));
        var editor = await model.Edit(model.Doc!.Value, Skins.Page(), new EvenRuler());
        Assert.Equal(ViewMode.Page, editor!.Mode);
        var paper = new Paper(editor);
        editor.Attach(paper);
        editor.Write(true);
        paper.Choose(8);
        paper.Type("甲");
        for (var turn = 0; turn < 10; turn++)
        {
            editor.Detach();
            editor.Turn(turn % 2 == 0 ? ViewMode.Source : ViewMode.Page);
            if (turn % 2 == 0)
            {
                var code = new CodePaper(editor);
                editor.Attach(code);
                Assert.Equal([Span.At(9 + turn)], code.Carets.Ranges);
                code.Type("乙");
            }
            else
            {
                paper = new Paper(editor);
                editor.Attach(paper);
                Assert.Equal(Span.At(9 + turn), paper.Selection);
                paper.Type("丙");
            }
        }
        Assert.Equal("# 春茶\n\n正文甲乙丙乙丙乙丙乙丙乙丙\n", editor.Draft.Text);
        while (editor.Draft.CanUndo) editor.Undo();
        Assert.Equal("# 春茶\n\n正文\n", editor.Draft.Text);
        Assert.Equal(editor.Draft.Text, paper.Text);
        await editor.Close();
        Assert.Equal("# 春茶\n\n正文\n", desk.Folder.Text("记.md"));
    });

    [Fact]
    public void 对照的时候两边都能写() => Loop.Run(async () =>
    {
        var desk = await Desk(("记.md", "春茶\n"));
        var model = new AppModel(desk.Library, new Memory()) { IsDesk = true };
        await model.Refresh();
        model.Show(await desk.Id("记.md"));
        var editor = await model.Edit(model.Doc!.Value, Skins.Page(), new EvenRuler());
        editor!.Turn(ViewMode.Both);
        var (code, paper) = (new CodePaper(editor), new Paper(editor));
        editor.Attach(code);
        editor.Attach(paper);
        editor.Write(true);
        paper.Choose(2);
        paper.Type("一");
        Assert.Equal("春茶一\n", code.Text);
        editor.Lead(isCoding: true);
        code.Choose(Span.At(0));
        code.Type("新，");
        Assert.Equal(("新，春茶一\n", "新，春茶一\n"), (code.Text, paper.Text));
        // 源码那边写，这边的光标跟着原来的字。
        Assert.Equal(Span.At(5), paper.Selection);
        editor.Undo();
        Assert.Equal((code.Text, "春茶一\n"), (paper.Text, paper.Text));
        await editor.Close();
    });

    /// <summary>两面乱写一气、换来换去、别处插一脚：两面、手上的、文件里的一直是同一份，撤销能一路退回去。</summary>
    [Theory, InlineData("记.md"), InlineData("码.cs")]
    public void 随便写都对得上(string path) => Loop.Run(async () =>
    {
        var seed = Environment.GetEnvironmentVariable("MARKIO_SEED") is { } given ? int.Parse(given) : 20261223;
        var turns = Environment.GetEnvironmentVariable("MARKIO_TURNS") is { } count ? int.Parse(count) : 600;
        var random = new Random(seed);
        const string first = "# 春茶\n\n- [ ] 买**茶** 👨‍👩‍👧\n- 水\n\n| 甲 | 乙 |\n| --- | --- |\n| 1 | 𠮷 |\n\n```c\nint a;\n```\n\n[[链接#节]] 完\n";
        var desk = await Desk((path, first));
        var model = new AppModel(desk.Library, new Memory()) { IsDesk = true };
        await model.Refresh();
        await model.Open(new Where(desk.Place, path));
        var editor = await model.Edit(model.Doc!.Value, Skins.Page(), new EvenRuler());
        CodePaper? code = null;
        Paper? paper = null;
        Lay();
        string[] words = ["茶", "a", "  ", "\n", "**", "`", "(", "[[", "- ", "# ", "|", "👩‍🚀", "é", "一\n二\n三", "```\n", "\t"];
        var log = new Queue<string>();
        for (var turn = 0; turn < turns; turn++)
        {
            var what = random.Next(100);
            log.Enqueue($"{turn}:{what}");
            if (log.Count > 12) log.Dequeue();
            var text = editor!.Draft.Text;
            if (what < 12) editor.Hold(new Carets(Enumerable.Range(0, random.Next(1, 5)).Select(_ => Range(text)).OrderBy(it => it.Start).ToArray()));
            else if (what < 45 && code is not null) editor.Act(Pick(random));
            else if (what < 60 && paper is not null)
            {
                editor.Lead(isCoding: false);
                editor.Write(true);
                var range = Range(text);
                paper.Choose(range.Start, random.Next(3) == 0 ? range.End : range.Start);
                if (random.Next(3) == 0 && paper.Selection.Start > 0 && Aligned(text, paper.Selection.Start - 1)) paper.Erase();
                else paper.Type(words[random.Next(words.Length)].Replace("\t", " "));
            }
            else if (what < 66)
            {
                var tool = (LineTool)random.Next(Enum.GetValues<LineTool>().Length);
                log.Enqueue($"{tool} {editor.Carets.Ranges} {text.Show()}");
                await editor.Run(tool);
            }
            else if (what < 74) editor.Undo();
            else if (what < 80) editor.RedoStep();
            else if (what < 83) editor.Bookmark();
            else if (what < 85) editor.FoldAll(random.Next(2) == 0);
            else if (what < 90 && editor.Modes.Count > 1)
            {
                editor.Detach();
                editor.Turn(editor.Modes[random.Next(3)]);
                Lay();
            }
            else if (what < 95)
            {
                Assert.True(await editor.Save(), Tale());
                Assert.True(desk.Folder.Text(path) == editor.Draft.Text, Tale());
            }
            else if (what < 97)
            {
                Assert.True(await editor.Save(), Tale());
                var there = editor.Draft.Text + "别处加的\n";
                desk.Folder.Put(there, path);
                await desk.Library.Refresh(desk.Place);
                await Handy.Until(() => Task.FromResult(editor.Draft.Text == there), "并进来");
            }
            else if (what < 98)
            {
                var id = editor.Doc;
                editor.Detach();
                await model.CloseTabs([id]);
                await model.Finished();
                await model.ReopenTab();
                editor = await model.Edit(id, Skins.Page(), new EvenRuler());
                Lay();
            }
            Check();
        }
        while (editor!.Draft.CanUndo) editor.Undo();
        Check();
        while (editor.Draft.CanRedo) editor.RedoStep();
        Check();
        var last = editor.Draft.Text;
        await model.Quit();
        Assert.Equal(last, desk.Folder.Text(path));

        void Lay()
        {
            (code, paper) = (null, null);
            if (editor!.Mode != ViewMode.Page) editor.Attach(code = new CodePaper(editor));
            if (editor.Mode != ViewMode.Source) editor.Attach(paper = new Paper(editor));
        }

        void Check()
        {
            var text = editor!.Draft.Text;
            if (code is not null) Assert.True(code.Text == text && code.Carets.Ranges == editor.Carets.Ranges, Tale());
            if (paper is not null) Assert.True(paper.Text == text && paper.Selection.End <= text.Length, Tale());
            var ranges = editor.Carets.Ranges;
            for (var at = 0; at < ranges.Count; at++)
            {
                Assert.True(ranges[at].Start <= ranges[at].End && ranges[at].End <= text.Length && Aligned(text, ranges[at].Start) && Aligned(text, ranges[at].End), Tale());
                Assert.True(at == 0 || ranges[at].Start >= ranges[at - 1].End, Tale());
            }
            Assert.True(new LineIndex(text).Count == editor.Draft.Lines.Count, Tale());
            foreach (var hidden in editor.HiddenLines) Assert.True(hidden.Start > 0 && hidden.Start < hidden.End, Tale());
            foreach (var mark in editor.Bookmarks) Assert.True(mark < editor.Draft.Lines.Count, Tale());
        }

        string Tale() => $"种子 {seed}，{string.Join(' ', log)}\n{editor!.Draft.Text.Show()}\n{code?.Text.Show()}\n{paper?.Text.Show()}\n{editor.Carets.Ranges}";

        static bool Aligned(string text, int at) => at <= 0 || at >= text.Length || !(char.IsLowSurrogate(text[at]) && char.IsHighSurrogate(text[at - 1]));

        Span Range(string text)
        {
            var (from, to) = (Spot(), Spot());
            return random.Next(2) == 0 ? Span.At(from) : new Span(Math.Min(from, to), Math.Max(from, to));

            int Spot()
            {
                var at = random.Next(text.Length + 1);
                return Aligned(text, at) ? at : at - 1;
            }
        }

        CaretAction Pick(Random random) => random.Next(16) switch
        {
            < 6 => new CaretAction.Type(words[random.Next(words.Length)]),
            6 => new CaretAction.Paste(words[random.Next(words.Length)]),
            7 => new CaretAction.Delete((CaretStep)random.Next(Enum.GetValues<CaretStep>().Length)),
            8 => new CaretAction.Move((CaretStep)random.Next(Enum.GetValues<CaretStep>().Length)),
            9 => new CaretAction.Select((CaretStep)random.Next(Enum.GetValues<CaretStep>().Length)),
            10 => CaretAction.Enter,
            11 => random.Next(2) == 0 ? CaretAction.Tab : CaretAction.BackTab,
            12 => random.Next(2) == 0 ? CaretAction.AddAbove : CaretAction.AddBelow,
            13 => random.Next(2) == 0 ? CaretAction.Next : CaretAction.All,
            14 => random.Next(3) switch { 0 => CaretAction.Split, 1 => CaretAction.Single, _ => CaretAction.Everything },
            _ => new CaretAction.Box(random.Next(8), random.Next(12), random.Next(8), random.Next(12)),
        };
    });

    // 这一篇里找和换

    [Fact]
    public void 找到第几处_全部替换一步撤销() => Coding("a.txt", "茶 水 茶\n茶水\n", async bench =>
    {
        var (editor, code, finding) = (bench.Editor, bench.Code, bench.Editor.Finding);
        code.Choose(new Span(4, 5));
        finding.Open(isReplacing: true);
        Assert.Equal("茶", finding.Query.Words);
        await Until(() => finding.At is not null, "找完");
        Assert.Equal("2 / 3", finding.Summary);
        finding.Go(isBackward: false);
        Assert.Equal((3, 2), (code.Marks.Ranges.Count, code.Marks.Now!.Value));
        finding.Go(isBackward: false);
        Assert.Equal("1 / 3", finding.Summary);
        finding.Filler = "酒";
        await finding.Replace();
        Assert.Equal(("酒 水 茶\n茶水\n", "1 / 2"), (code.Text, finding.Summary));
        Assert.Equal(2, await finding.ReplaceAll());
        Assert.Equal(("酒 水 酒\n酒水\n", "没有"), (code.Text, finding.Summary));
        editor.Undo();
        Assert.Equal("酒 水 茶\n茶水\n", code.Text);
        finding.Query = new Query("(", IsRegex: true);
        await Until(() => finding.Failure is not null, "说写错了");
        Assert.Contains("没有配上", finding.Summary);
        Assert.Equal(0, await finding.ReplaceAll());
        // 只在选中的里面。
        finding.Query = new Query("[茶水]", IsRegex: true);
        code.Choose(new Span(0, 5));
        await finding.ToggleScope();
        Assert.Equal(2, finding.Hits.Count);
        finding.PickAll();
        Assert.Equal([new Span(2, 3), new Span(4, 5)], editor.Carets.Ranges);
        Assert.False(finding.IsShown);
        code.Type("x");
        Assert.Equal("酒 x x\n茶水\n", code.Text);
    });

    /// <summary>20 MB 的日志：打开、打字、存，走真的那一套。</summary>
    [Fact]
    public void 很大的日志打开改存()
    {
#if DEBUG
        const int lines = 20_000;
#else
        const int lines = 210_000;
#endif
        var log = string.Concat(Enumerable.Range(0, lines).Select(at => $"2026-12-23 10:15:36.{at % 900 + 100} INFO  worker-{at % 9} request id={at + 100_000} path=/api/items status=200 took={at % 90 + 10}ms\n"));
        Loop.Run(async () =>
        {
            var desk = await Desk(("大.log", log));
            var model = new AppModel(desk.Library, new Memory()) { IsDesk = true };
            await model.Refresh();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            await model.Open(new Where(desk.Place, "大.log"));
            var editor = await model.Edit(model.Doc!.Value, Skins.Page(), new EvenRuler());
            editor!.Attach(new Blank());
            _ = editor.Draft.Lines;
            var opened = clock.Elapsed.TotalMilliseconds;
            editor.Go(lines / 2);
            var spent = new List<double>();
            for (var turn = 0; turn < 60; turn++)
            {
                clock.Restart();
                editor.Act(new CaretAction.Type("字"));
                _ = editor.Caret;
                spent.Add(clock.Elapsed.TotalMilliseconds);
            }
            spent.Sort();
            clock.Restart();
            Assert.True(await editor.Save());
            Console.WriteLine($"{log.Length / 1e6:F1} MB：打开到能写 {opened:F0} ms，按一个键中位 {spent[30]:F2} ms、p95 {spent[57]:F2} ms，存 {clock.Elapsed.TotalMilliseconds:F0} ms");
            Assert.True(opened < 3000 && spent[57] < 48, $"{opened} {spent[57]}");
            await editor.Close();
            var disk = desk.Folder.Text("大.log")!;
            Assert.Equal(log.Length + 60, disk.Length);
            Assert.Equal(log, disk.Remove(disk.IndexOf('字'), 60));
        });
    }

    /// <summary>不留一份字的那一面，和真的一样。</summary>
    private sealed class Blank : ICodeSurface
    {
        public void Renew() { }
        public void Rewrite(IReadOnlyList<TextEdit> edits, Carets carets) { }
        public void Hold(Carets carets) { }
        public void Show(Span range) { }
    }

    /// <summary>排好的那一面里公式、图表整块收着，源码里还是要看清写的是什么，不能都当记号涂淡。</summary>
    [Fact]
    public void 源码里公式和图表的字不涂淡() => Coding("说明.md", "> 设 **粗** $x^2$ 为\n\n$$\na+b\n$$\n\n```mermaid\npie\n```\n", async bench =>
    {
        var editor = bench.Editor;
        List<string> Of(Use use) => [.. editor.Inks(new Span(0, editor.Draft.Length)).Where(it => it.Use == use).Select(it => editor.Draft.Words(it.Range).Trim())];
        Assert.Equal(["$x^2$"], Of(Use.K2));
        Assert.Equal(["$$", "$$", "```mermaid", "```"], Of(Use.Syn).Where(it => it is not (">" or "**")));
        await Task.CompletedTask;
    });

    [Fact]
    public void 代码块里照写着的语言上色_从中间看也认得() => Coding("说明.md", "字\n\n> ```swift\n> let a = 1\n> ```\n\n```py\nx = 1  # 甲\n\ndef f(): pass\n```\n\n```没听过\nlet b\n```\n\n    let c\n", bench =>
    {
        var editor = bench.Editor;
        IEnumerable<string> Inked(Span range) => editor.Inks(range).Where(it => it.Use is >= Use.K1 and <= Use.K5).Select(it => $"{editor.Draft.Words(it.Range).Trim()} {it.Use}");
        var all = Inked(new Span(0, editor.Draft.Length)).ToList();
        Assert.Contains("let K1", all);
        Assert.Contains("def K1", all);
        Assert.Contains(all, it => it.StartsWith("# 甲", StringComparison.Ordinal));
        Assert.Single(all, it => it.StartsWith("let", StringComparison.Ordinal));
        // 只看最后一行的时候，也知道它在哪种语言里。
        var at = editor.Draft.Text.IndexOf("def", StringComparison.Ordinal);
        Assert.Contains("def K1", Inked(new Span(at, at + 13)));
        return Task.CompletedTask;
    });
}
