using System.IO.Compression;
using Markio.Tests.Library;
using Markio.Tests.Writing;
using Markio.Text;
using Markio.Writing;
using Xunit;

namespace Markio.Tests.Model;

/// <summary>主窗口用到、不碰界面的那些：快捷键、标签那一栏、待办、结果怎么写、底下那一句、从系统里来的文件、带走一份。</summary>
public class ShellTests : DesktopBench
{
    private void Windowed(Func<AppModel, Desk, Task> work, params (string, string)[] files) => Loop.Run(async () =>
    {
        var desk = await Desk(files);
        var model = new AppModel(desk.Library, new Memory()) { IsDesk = true };
        await model.Refresh();
        await model.ShowTrees();
        await model.Restore();
        await work(model, desk);
        await model.Finished();
    });

    private static async Task<Editor> Opened(AppModel model, Desk desk, string path)
    {
        await model.Open(new Where(desk.Place, path));
        return (await model.Edit(model.Doc!.Value, Skins.Page(), new EvenRuler()))!;
    }

    // 快捷键

    /// <summary>定好的快捷键，一个都不能少，也不能换成别的。</summary>
    [Theory]
    [InlineData("Ctrl+K", Does.Quick), InlineData("Ctrl+P", Does.Quick), InlineData("Ctrl+Shift+F", Does.FindAll), InlineData("Ctrl+F", Does.Find)]
    [InlineData("Ctrl+1", Does.Source), InlineData("Ctrl+2", Does.Both), InlineData("Ctrl+3", Does.Page), InlineData("Ctrl+N", Does.NewDoc)]
    [InlineData("Ctrl+Shift+D", Does.Today), InlineData("Ctrl+W", Does.CloseTab), InlineData("Ctrl+Shift+T", Does.ReopenTab), InlineData("Ctrl+Tab", Does.NextUsed)]
    [InlineData("Ctrl+Shift+Tab", Does.LastUsed), InlineData("Ctrl+Shift+[", Does.LeftTab), InlineData("Ctrl+Shift+]", Does.RightTab), InlineData("Alt+1", Does.Tab)]
    [InlineData("Alt+9", Does.Tab), InlineData("Ctrl+Shift+L", Does.Side), InlineData("Ctrl+Shift+R", Does.Outline), InlineData("Ctrl+.", Does.Focus)]
    [InlineData("Ctrl+S", Does.Save), InlineData("Ctrl+O", Does.OpenFile), InlineData("Ctrl+Shift+O", Does.OpenFolder), InlineData("Ctrl+Y", Does.Redo), InlineData("Ctrl+Shift+Z", Does.Redo), InlineData("Ctrl+Shift+Y", Does.History)]
    [InlineData("Ctrl+E", Does.Export), InlineData("Ctrl+,", Does.Settings), InlineData("Ctrl+G", Does.GoLine), InlineData("Alt+Left", Does.Back)]
    [InlineData("Alt+Right", Does.Ahead), InlineData("Ctrl+D", Does.NextSame), InlineData("Alt+Shift+Up", Does.CaretAbove), InlineData("Alt+Up", Does.Tool)]
    [InlineData("Ctrl+Shift+K", Does.Tool), InlineData("Ctrl+/", Does.Tool), InlineData("Ctrl+F2", Does.Bookmark), InlineData("F2", Does.NextBookmark)]
    public void 定好的快捷键都在(string key, Does does) => Assert.Equal(does, Acts.Of(Chord.Parse(key), Reaches.Code)?.Does);

    [Fact]
    public void 快捷键不重复_不和打字的键撞_名字也不重复()
    {
        var all = Acts.All.Concat(Acts.Go).Concat(Acts.Numbers).Distinct().ToList();
        var keys = all.SelectMany(act => new[] { act.Key, act.Also }.OfType<Chord>()).ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());
        // 欧洲的键盘上 Ctrl+Alt 就是 AltGr，是用来打字的。
        Assert.DoesNotContain(keys, key => key.With.HasFlag(Held.Ctrl | Held.Alt));
        // 没按着别的键就会打出字来的，不能拿来做事。
        Assert.DoesNotContain(keys, key => key.With is Held.None or Held.Shift && key.Code is < 0x70 or > 0x87);
        Assert.Equal(Does.Chat, Acts.Of(Chord.Parse("Ctrl+J"), Reaches.Anywhere)?.Does);
        Assert.Equal(all.Count, all.Select(act => act.Name).Distinct().Count());
        Assert.All(Enum.GetValues<Does>(), does => Assert.Contains(all, act => act.Does == does));
        Assert.All(all, act => Assert.True(act.Does != Does.Tool || act.Tool is not null));
        Assert.All(all, act => Assert.True(act.Does != Does.Format || act.Format is not null));
    }

    [Fact]
    public void 键盘不在正文里_正文的键不算()
    {
        Assert.Null(Acts.Of(Chord.Parse("Ctrl+B"), Reaches.Anywhere));
        Assert.Equal("加粗", Acts.Of(Chord.Parse("Ctrl+B"), Reaches.Text)?.Name);
        Assert.Null(Acts.Of(Chord.Parse("Alt+Up"), Reaches.Text));
        Assert.Equal(LineTool.MoveUp, Acts.Of(Chord.Parse("Alt+Up"), Reaches.Code)?.Tool);
        Assert.Equal("侧栏", Acts.Of(Chord.Parse("Ctrl+Shift+L"), Reaches.Anywhere)?.Name);
    }

    [Theory]
    [InlineData("Ctrl+Shift+N", "Ctrl+Shift+N"), InlineData("Alt+Left", "Alt+←"), InlineData("Shift+F3", "Shift+F3"), InlineData("Ctrl+,", "Ctrl+,"), InlineData("Alt+Shift+Down", "Alt+Shift+↓"), InlineData("Ctrl+Tab", "Ctrl+Tab")]
    public void 菜单上写的键(string key, string label) => Assert.Equal(label, Chord.Parse(key).Label);

    [Fact]
    public void 做不了的说得出来() => Windowed(async (model, desk) =>
    {
        bool Can(Does does) => Acts.One(does).Can(model);
        Assert.Equal((true, false, false, false, false), (Can(Does.NewDoc), Can(Does.Save), Can(Does.CloseAll), Can(Does.ReopenTab), Can(Does.Bookmark)));
        var editor = await Opened(model, desk, "配置.ini");
        Assert.Equal((true, true, true, false, false, true), (Can(Does.Save), Can(Does.CloseAll), Can(Does.Source), Can(Does.Page), Can(Does.Format), Can(Does.Fold)));
        Assert.False(Can(Does.DropMarked));
        editor.Bookmark(0);
        Assert.True(Can(Does.DropMarked));
        await Opened(model, desk, "文.md");
        Assert.Equal((true, true, true, false), (Can(Does.Both), Can(Does.Format), Can(Does.Replace), Can(Does.Fold)));
        await model.SetReadOnly(desk.Place, true);
        Assert.Equal((true, false, false), (Can(Does.Find), Can(Does.Replace), Can(Does.Format)));
    }, ("配置.ini", "a=1\n"), ("文.md", "字\n"));

    // 标签和待办

    [Fact]
    public void 标签照斜杠分层_点开列出文档() => Windowed(async (model, desk) =>
    {
        var tags = new TagList(model);
        Assert.Equal(["书 1", "项目 2"], Lines(tags));
        await tags.Toggle("项目");
        Assert.Equal(["书 1", "项目 2", "  乙 1", "  甲 2"], Lines(tags).Where(it => !it.EndsWith(" 0", StringComparison.Ordinal)).Take(4).OrderBy(it => it.StartsWith(' ')).ThenBy(it => it, StringComparer.Ordinal));
        await tags.Expose("项目/甲/细");
        Assert.Contains("    细 1", Lines(tags));
        Assert.Contains("      一", Lines(tags));
        // 点了收起，里面的都不见了；再展开还是原来那样。
        await tags.Toggle("项目");
        Assert.Equal(2, tags.Rows.Count);
    }, ("一.md", "#书 #项目/甲/细 #项目/甲\n"), ("二.md", "#项目/甲 #项目/乙\n"));

    private static List<string> Lines(TagList tags) => [.. tags.Rows.Select(row => new string(' ', row.Depth * 2) + row switch
    {
        TagRow.OfTag tag => $"{tag.Short} {tag.Count?.ToString() ?? "-"}",
        TagRow.OfDoc doc => doc.Card.Name,
        _ => "",
    })];

    [Fact]
    public void 待办勾了停一下才算_再点一下就是反悔() => Windowed(async (model, desk) =>
    {
        var chores = new Chores(model) { Grace = TimeSpan.FromMilliseconds(120) };
        await chores.Load();
        var (one, two) = (chores.All![0], chores.All[1]);
        var waiting = chores.Tick(one);
        Assert.True(chores.IsDone(one));
        await chores.Tick(one);
        await waiting;
        Assert.False(chores.IsDone(one));
        Assert.Equal("- [ ] 甲\n- [ ] 乙\n", desk.Folder.Text("事.md"));
        await chores.Tick(two);
        Assert.Equal("- [ ] 甲\n- [x] 乙\n", desk.Folder.Text("事.md"));
        Assert.Equal(["甲"], chores.All!.Select(todo => todo.Text));
        // 勾着就换去看别的了，马上写，不等。
        chores.Grace = TimeSpan.FromMinutes(5);
        _ = chores.Tick(chores.All![0]);
        await chores.Finish();
        Assert.Equal("- [x] 甲\n- [x] 乙\n", desk.Folder.Text("事.md"));
    }, ("事.md", "- [ ] 甲\n- [ ] 乙\n"));

    // 结果怎么写

    [Fact]
    public void 命中的前面太长_从附近说起_换的写在旧的后面()
    {
        var plain = HitWords.Of("  找到茶叶", [new Span(4, 5)], null);
        Assert.Equal(("找到茶叶", new Span(2, 3), 0), (plain.Text, plain.Marks[0], plain.Fresh.Count));
        var change = HitWords.Of("找到茶叶", [new Span(2, 3)], "水\n果");
        Assert.Equal(("找到茶水↵果叶", new Span(2, 3), new Span(3, 6)), (change.Text, change.Marks[0], change.Fresh[0]));
        var line = new string('长', 40) + "茶";
        var far = HitWords.Of(line, [new Span(40, 41)], null);
        Assert.Equal(("…" + new string('长', 10) + "茶", new Span(11, 12)), (far.Text, far.Marks[0]));
        // 不从表情的中间切开。
        Assert.Equal("…" + string.Concat(Enumerable.Repeat("👍", 5)) + "茶", HitWords.Of(string.Concat(Enumerable.Repeat("👍", 20)) + "茶", [new Span(40, 41)], null).Text);
        Assert.InRange(HitWords.Of("茶" + new string('x', 5000), [new Span(0, 1)], null).Text.Length, 1, 300);
        Assert.Equal("短", HitWords.Of("短", [new Span(3, 9)], null).Text);
    }

    [Fact]
    public void 改名标题能撤销() => Windowed(async (model, desk) =>
    {
        var id = await desk.Id("甲.md");
        var plan = await model.Library.Retitling(id, 0, "新的");
        await model.Side.Sweep.Retitle(plan, new HashSet<string>());
        Assert.Equal(("# 新的\n", "[[甲#新的]]\n"), (desk.Folder.Text("甲.md"), desk.Folder.Text("乙.md")));
        Assert.Equal((2, true), (model.Side.Sweep.Report!.Count, model.Side.Sweep.Report.CanUndo));
        await model.Side.Sweep.Undo();
        Assert.Equal(("# 旧的\n", "[[甲#旧的]]\n"), (desk.Folder.Text("甲.md"), desk.Folder.Text("乙.md")));
    }, ("甲.md", "# 旧的\n"), ("乙.md", "[[甲#旧的]]\n"));

    [Fact]
    public void 换到一半停下_改好的能撤销_没改到的说出来() => Windowed(async (model, desk) =>
    {
        var sweep = model.Side.Sweep;
        (sweep.IsReplacing, sweep.Filler, sweep.Query) = (true, "水", new Query("茶"));
        await sweep.Look(isAgain: true);
        Assert.Equal((60, true), (sweep.Files.Count, sweep.CanReplace));
        sweep.Changed += () =>
        {
            if (sweep.IsWriting) sweep.Stop();
        };
        await sweep.ReplaceAll();
        var report = sweep.Report!;
        Assert.Equal(60, report.Files.Count + report.Skipped.Count);
        Assert.Contains(report.Skipped, skip => skip.Why.Contains("停下", StringComparison.Ordinal));
        Assert.Equal(report.Files.Count, Enumerable.Range(0, 60).Count(at => desk.Folder.Text($"{at}.md") == "水\n"));
    }, [.. Enumerable.Range(0, 60).Select(at => ($"{at}.md", "茶\n"))]);

    [Fact]
    public void 底下那一句_存没存_同步得怎么样() => Windowed(async (model, desk) =>
    {
        Assert.Null(StatusLine.Of(model));
        var editor = await Opened(model, desk, "一.txt");
        var code = new CodePaper(editor);
        editor.Attach(code);
        Assert.Equal("已存好", StatusLine.Of(model)?.Words);
        code.Type("x");
        Assert.Equal("还没存", StatusLine.Of(model)?.Words);
        await editor.Save();
        Assert.Equal("已存好", StatusLine.Of(model)?.Words);
        await editor.Close();
    }, ("一.txt", "1"));

    [Fact]
    public void 能挪到哪些文件夹_自己在的和自己里面的不算() => Windowed((model, desk) =>
    {
        IEnumerable<string> Rooms(string path, string words = "") => model.Rooms([new Where(desk.Place, path)], words).Select(own => own.Path);
        Assert.Equal(["甲", "甲/子", "乙"], Rooms("篇.md").Order(StringComparer.Ordinal).OrderBy(it => it.StartsWith('乙')));
        Assert.Equal(["", "乙"], Rooms("甲/子"));
        Assert.Equal(["甲/子"], Rooms("篇.md", "子"));
        Assert.Empty(model.Rooms([]));
        return Task.CompletedTask;
    }, ("篇.md", "1"), ("甲/子/一.md", "1"), ("乙/二.md", "1"));

    // 从系统里来的

    [Fact]
    public void 命令行上的文件_带空格的_中文的_相对的()
    {
        using var folder = new Scratch();
        File.WriteAllText(folder.File("-怪名字.txt"), "");
        var files = Inbox.Files(["周 报.md", "--flag", "", "\"引号 里.txt\"", folder.File("整个.md"), "周 报.md", "-怪名字.txt", "子/../另.log", $"file://{folder.File("链接")}.md"], folder.Root);
        Assert.Equal(new[] { "周 报.md", "引号 里.txt", "整个.md", "-怪名字.txt", "另.log", "链接.md" }.Select(folder.File), files);
    }

    [Theory]
    [InlineData("装.EXE", true), InlineData("跳.lnk", true), InlineData("没有扩展名", true), InlineData("合同.pdf", false), InlineData("表.xlsx", false)]
    public void 点一下不替人运行程序(string name, bool isProgram) => Assert.Equal(isProgram, Inbox.IsProgram(name));

    [Fact]
    public void 图在标签里看_别的不开标签() => Windowed(async (model, desk) =>
    {
        var picture = new Where(desk.Place, "图/1.png");
        Assert.False(await model.Open(picture));
        Assert.Null(model.Doc);
        await model.View(picture, isPassing: true);
        Assert.Equal((picture.Path, true), (model.Known(model.Doc!.Value)!.Path, Assert.Single(model.Tabs.List).IsPassing));
        Assert.False(await model.Open(new Where(desk.Place, "合同.pdf")));
        Assert.Single(model.Tabs.List);
    }, ("图/1.png", "\0图"), ("合同.pdf", "\0\0\0"));

    [Fact]
    public void 窗口还没搭好就来的文件_先放着()
    {
        var (inbox, told) = (new Inbox(), 0);
        inbox.Put(["甲"]);
        inbox.Put([]);
        inbox.Listen(() => told++);
        Assert.Equal(1, told);
        Assert.Equal(["甲"], inbox.Take());
        inbox.Put(["乙", "丙"]);
        inbox.Put([]);
        Assert.Equal((2, 2, 0), (told, inbox.Take().Count, inbox.Take().Count));
    }

    [Fact]
    public async Task 又开一次时给的文件_一个不少地交到开着的那个手里()
    {
        using var home = new Scratch();
        var inbox = new Inbox();
        var arrived = new TaskCompletionSource();
        inbox.Listen(() => arrived.TrySetResult());
        using var first = OnlyOne.Claim(home.Root, words =>
        {
            inbox.Put(words);
            return true;
        });
        var files = Inbox.Files(["周 报（终稿）.md", "C 盘/日志 1.log"], home.Root);
        Assert.Null(await OnlyOne.Enter(home.Root, files, _ => true, TimeSpan.FromSeconds(5)));
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(files, inbox.Take());
    }

    // 带走

    [Fact]
    public void 带走一份_文件夹和压缩包() => Windowed(async (model, desk) =>
    {
        using var away = new Scratch();
        var parcel = new Parcel(model, [await desk.Id("周报.md")]);
        Assert.True(await parcel.Look(withLinked: false));
        Assert.Equal(("周报", 2, "没带上那一篇"), (parcel.Name, parcel.Count, Parcel.Why(Assert.Single(parcel.Plan!.Missed).Why)));
        Assert.True(await parcel.Look(withLinked: true));
        Assert.Equal((true, 3), (parcel.WithLinked, parcel.Count));
        parcel.Leave("图/1.png", true);
        Assert.Equal((2, true), (parcel.Count, parcel.IsLeaving("图/1.png")));
        var folder = await parcel.ToFolder(away.Root);
        Assert.Equal(["周报.md", "计划.md"], Directory.GetFiles(folder!).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        parcel.Leave("图/1.png", false);
        var zip = away.File("带走 的.zip");
        File.WriteAllText(zip, "挑名字的时候系统先放了一个空的");
        Assert.Equal(zip, await parcel.ToZip(zip, away.Root));
        Assert.Null(parcel.Step);
        using (var open = ZipFile.OpenRead(zip)) Assert.Equal(["周报/周报.md", "周报/图/1.png", "周报/计划.md"], open.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal));
        // 临时的都收干净了。
        Assert.Equal(["带走 的.zip", Path.GetFileName(folder)!], Directory.GetFileSystemEntries(away.Root).Select(it => Path.GetFileName(it)!).Order(StringComparer.Ordinal).OrderBy(it => it.StartsWith('周')));
        // 停在半路，不留半个。
        var other = away.File("停.zip");
        parcel.Changed += () =>
        {
            if (parcel.Step is { Done: > 0 }) parcel.Stop();
        };
        var stopping = parcel.ToZip(other, away.Root);
        parcel.Stop();
        Assert.Null(await stopping);
        Assert.False(File.Exists(other));
        Assert.Equal(2, Directory.GetFileSystemEntries(away.Root).Length);
    }, ("周报.md", "![图](图/1.png) [[计划]]\n"), ("计划.md", "字\n"), ("图/1.png", "图"));

    [Theory]
    [InlineData(12, "12 字节"), InlineData(1500, "1 KB"), InlineData(3 << 20, "3 MB"), InlineData((3 << 20) + 200_000, "3.2 MB"), InlineData(5L << 30, "5 GB")]
    public void 多大(long size, string words) => Assert.Equal(words, Parcel.Weigh(size));

    [Fact]
    public void 字的大小一档一档_记得住()
    {
        Assert.Equal((1.1, 0.9, 2, 0.8), (Zoom.Next(1, 1), Zoom.Next(1, -1), Zoom.Next(2, 1), Zoom.Next(0.8, -1)));
        Assert.Equal((1, "125%"), (Zoom.Fit(double.NaN), Zoom.Name(1.25)));
        using var folder = new Scratch();
        var memory = new SavedMemory(folder.File("m.json")) { Zoom = 1.25, ShowsOutline = true, Split = 0.4 };
        var again = new SavedMemory(folder.File("m.json"));
        Assert.Equal((1.25, true, 0.4), (again.Zoom, again.ShowsOutline, again.Split));
        Assert.Equal((1.25, 0.4), (memory.Zoom, memory.Split));
    }
}
