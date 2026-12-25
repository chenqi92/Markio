using Markio.Tests.Library;
using Markio.Tests.Writing;
using Markio.Text;
using Markio.Writing;
using Xunit;

namespace Markio.Tests.Model;

public class Node4WindowsTests : DesktopBench
{
    private void Windowed(Func<AppModel, Desk, Task> work, params (string, string)[] files) => Loop.Run(async () =>
    {
        var desk = await Desk(files);
        var model = new AppModel(desk.Library, new SavedMemory(Path.Combine(desk.Home.Root, "mem.json"))) { IsDesk = true };
        await model.Refresh();
        await model.ShowTrees();
        await model.Restore();
        await work(model, desk);
        await model.Finished();
    });

    private static async Task<(Editor Editor, Paper Paper)> OpenPage(AppModel model, Desk desk, string path)
    {
        await model.Open(new Where(desk.Place, path));
        var editor = (await model.Edit(model.Doc!.Value, Skins.Page(), new EvenRuler()))!;
        var paper = new Paper(editor);
        editor.Attach(paper);
        editor.Write(true, paper);
        return (editor, paper);
    }

    [Fact]
    public void 下划线_中英文空格_表格插入与网格粘贴_一步撤销() => Windowed(async (model, desk) =>
    {
        var (editor, paper) = await OpenPage(model, desk, "写.md");
        paper.Choose(0, 2);
        editor.ToggleUnderline();
        Assert.Equal("<u>重点</u>测试Apple和100%完成\n", editor.Draft.Text);

        paper.Choose(0, 0);
        Assert.True(editor.FormatCjkSpacing());
        Assert.Contains("测试 Apple 和 100% 完成", editor.Draft.Text);
        editor.Undo();
        Assert.Equal("<u>重点</u>测试Apple和100%完成\n", editor.Draft.Text);

        paper.Choose(editor.Draft.Length);
        editor.InsertTable(2, 2);
        Assert.NotNull(editor.LocatedTable());
        Assert.True(editor.TryPasteTableGrid("甲\t乙\t丙\n1\t2\t3"));
        Assert.Contains("| 甲 | 乙 | 丙 |", editor.Draft.Text);
    }, ("写.md", "重点测试Apple和100%完成\n"));

    [Fact]
    public void 补全_双链小节_标签_自然语言日期() => Windowed(async (model, desk) =>
    {
        var (editor, paper) = await OpenPage(model, desk, "写.md");

        paper.Choose(editor.Draft.Length);
        paper.Type("[[参#");
        // 首次异步预取目标文档标题后列出小节
        for (var i = 0; i < 20 && editor.Choices.Count == 0; i++) await Task.Delay(25);
        Assert.Contains(editor.Choices, c => c.Name == "第二节" && c.Replacement == "[[参#第二节]]");
        editor.Choose(ChoiceStep.Accept);
        Assert.Contains("[[参#第一节]]", editor.Draft.Text);

        paper.Type(" #项");
        Assert.Contains(editor.Choices, c => c.Replacement == "#项目/甲");
        editor.Choose(ChoiceStep.Accept);
        Assert.Contains("#项目/甲", editor.Draft.Text);

        paper.Type(" @明天");
        Assert.NotEmpty(editor.Choices);
        editor.Choose(ChoiceStep.Accept);
        Assert.Matches(@"@\d{4}-\d{2}-\d{2}", editor.Draft.Text);
    }, ("写.md", "#项目/甲\n"), ("参.md", "# 第一节\n\n## 第二节\n"));

    [Fact]
    public void 可配置日记_模板展开_单网址剪贴板新建_待办四组_最小order重排() => Windowed(async (model, desk) =>
    {
        model.Memory.DailyFolder = "日志";
        model.Memory.DailyTemplate = "日记.md";
        await model.OpenDaily(new CalendarDay(2026, 12, 25));
        Assert.Contains(model.Docs, d => d.Path == "日志/2026-12-25.md");
        Assert.Contains("2026-12-25 星期五", desk.Folder.Text("日志/2026-12-25.md"));

        await model.NewDocFromClipboard("https://example.com/docs/native-guide.html");
        var clipped = model.Docs.First(d => d.Name.Contains("native guide", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("source: https://example.com/docs/native-guide.html", desk.Folder.Text(clipped.Path));

        var chores = new Chores(model);
        await chores.Load();
        var grouped = chores.Grouped(new Templates.Moment(new CalendarDay(2026, 12, 25), 12, 0));
        Assert.Contains(grouped, g => g.Bucket == TaskDates.Bucket.Over && g.Items.Count == 1);
        Assert.Contains(grouped, g => g.Bucket == TaskDates.Bucket.Today && g.Items.Count == 1);
        Assert.Contains(grouped, g => g.Bucket == TaskDates.Bucket.Later && g.Items.Count == 1);
        Assert.Contains(grouped, g => g.Bucket == TaskDates.Bucket.None && g.Items.Count == 1);

        var book = model.Books.First(b => b.Folder == "书");
        var chapters = model.ChaptersOfBook(book);
        Assert.Single(chapters);
        await model.ReorderBookChapter(book.Id, chapters[0].Docs, chapters[0].Docs[^1].Id, 0);
        Assert.Equal(BookSortMode.Custom, model.GetBookSortMode(book.Id));
    },
    ("模板/日记.md", "# {{date}} {{weekday}}\n\n{{cursor}}\n"),
    ("事.md", "- [ ] 逾期 @2026-12-20\n- [ ] 今日 @2026-12-25 18:00\n- [ ] 将来 @2026-12-30\n- [ ] 随手\n"),
    ("书/第一章.md", "---\norder: 10\n---\n一\n"),
    ("书/第二章.md", "---\norder: 20\n---\n二\n"));

    [Fact]
    public void SavedMemory_第四节点设置持久化往返一致()
    {
        using var scratch = new Scratch();
        var file = scratch.File("memory.json");
        var mem = new SavedMemory(file)
        {
            SmartQuotes = true,
            ShowsSelectionBar = false,
            TrayEnabled = true,
            GlobalHotkey = "Win+Shift+N",
            AllowedImageDomains = new HashSet<string> { "img.example.com", "cdn.test.org" },
            DailyFolder = "日常",
            DailyFormat = "YYYY-MM-DD",
            DailyTemplate = "每日.md",
            QuickNoteDraft = "草稿不丢",
            SavedSearches = ["关键词A", "关键词B"],
            ShelfTimeline = true,
        };
        var reloaded = new SavedMemory(file);
        Assert.True(reloaded.SmartQuotes);
        Assert.False(reloaded.ShowsSelectionBar);
        Assert.True(reloaded.TrayEnabled);
        Assert.Equal("Win+Shift+N", reloaded.GlobalHotkey);
        Assert.Equal(["cdn.test.org", "img.example.com"], reloaded.AllowedImageDomains.Order(StringComparer.Ordinal));
        Assert.Equal(("日常", "YYYY-MM-DD", "每日.md", "草稿不丢", true),
            (reloaded.DailyFolder, reloaded.DailyFormat, reloaded.DailyTemplate, reloaded.QuickNoteDraft, reloaded.ShelfTimeline));
        Assert.Equal(["关键词A", "关键词B"], reloaded.SavedSearches);
        _ = mem;
    }
}
