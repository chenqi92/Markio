using Markio.Tests.Text;
using Markio.Text;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>标题换了说法，指着它的链接一起换：先看，再改，能撤销，别人改过的不盖。</summary>
public class HeadingTests : LibraryBench
{
    private static readonly Dictionary<string, string> Files = new()
    {
        ["茶.md"] = "# 茶\n\n## 水温\n\n见 [[#水温]]\n", ["笔记.md"] = "甲\n[[茶#水温]] [乙](茶.md#水温)\n",
        ["旧/茶.md"] = "# 茶\n\n## 水温\n\n[[#水温]]\n", ["别的.md"] = "[[茶#茶]] `[[茶#水温]]`\n",
    };

    private async Task<(Desk Desk, DocId Tea)> Start()
    {
        var desk = await Desk([.. Files.Select(one => (one.Key, one.Value))]);
        return (desk, await desk.Id("茶.md"));
    }

    [Fact]
    public async Task 先看再改一次撤销()
    {
        var (desk, tea) = await Start();
        var plan = await desk.Library.Retitling(tea, 1, "冲泡的水温");
        Assert.Equal((["茶.md", "笔记.md"], 3, 0), (plan.Files.Select(file => file.Path).ToArray(), plan.Links, plan.Skipped.Count), Pairs);
        Assert.Equal([true, false], plan.Files[0].Lines.Select(line => line.IsHeading));
        Assert.Equal([(2, "冲泡的水温"), (2, "冲泡的水温")], plan.Files[1].Lines.Select(line => (line.Hit.Line, line.New)));
        // 只是看，一个字节都没动。
        Handy.Same(Files, desk.Folder.All());
        var report = await desk.Library.Retitle(plan);
        Assert.Equal((4, 0, true), (report.Count, report.Skipped.Count, report.CanUndo));
        Assert.Equal("# 茶\n\n## 冲泡的水温\n\n见 [[#冲泡的水温]]\n", desk.Folder.Text("茶.md"));
        Assert.Equal("甲\n[[茶#冲泡的水温]] [乙](茶.md#冲泡的水温)\n", desk.Folder.Text("笔记.md"));
        Assert.Equal((Files["旧/茶.md"], Files["别的.md"]), (desk.Folder.Text("旧/茶.md"), desk.Folder.Text("别的.md")));
        var back = await desk.Library.Undo(report);
        Assert.Empty(back.Skipped);
        Handy.Same(Files, desk.Folder.All());
        await desk.Library.Undo(back);
        Assert.Equal("甲\n[[茶#冲泡的水温]] [乙](茶.md#冲泡的水温)\n", desk.Folder.Text("笔记.md"));
    }

    private static bool Pairs((string[] Paths, int, int) one, (string[] Paths, int, int) other) => one.Paths.SequenceEqual(other.Paths) && (one.Item2, one.Item3) == (other.Item2, other.Item3);

    /// <summary>在正文里直接改了标题，存好以后再来问。</summary>
    [Fact]
    public async Task 已经改好的标题也问得到()
    {
        var (desk, tea) = await Start();
        var opened = await desk.Library.Open(tea);
        await desk.Library.Save(tea, opened.Text.Replace("## 水温", "## 热水"), opened.Version);
        var plan = await desk.Library.Retitling(tea, Analysis.Analyze(opened.Text).Headings);
        Assert.Equal((3, false), (plan.Links, plan.Files.SelectMany(file => file.Lines).Any(line => line.IsHeading)));
        await desk.Library.Retitle(plan, new HashSet<string> { plan.Files[1].Lines[1].Id });
        Assert.Equal("甲\n[[茶#热水]] [乙](茶.md#水温)\n", desk.Folder.Text("笔记.md"));
        // 改了两个标题，或者删了一个，认不出谁是谁。
        var now = await desk.Library.Open(tea);
        await desk.Library.Save(tea, "# 茶叶\n\n## 冷水\n", now.Version);
        Assert.Empty((await desk.Library.Retitling(tea, Analysis.Analyze(now.Text).Headings)).Files);
    }

    [Fact]
    public async Task 看过以后又变了的不动()
    {
        var (desk, tea) = await Start();
        var (library, folder) = (desk.Library, desk.Folder);
        var plan = await library.Retitling(tea, 1, "热水");
        folder.Put("别人写的\n[[茶#水温]]\n", "笔记.md");
        var report = await library.Retitle(plan);
        Assert.Equal(("茶.md", "笔记.md"), (Assert.Single(report.Files).Path, Assert.Single(report.Skipped).Path));
        Assert.Equal("别人写的\n[[茶#水温]]\n", folder.Text("笔记.md"));
        // 标题在的那一篇变了，别的也一处都不动。
        await library.Undo(report);
        plan = await library.Retitling(tea, 1, "热水");
        folder.Put("# 茶\n\n别人写的\n\n## 水温\n", "茶.md");
        report = await library.Retitle(plan);
        Assert.Equal((0, "茶.md"), (report.Files.Count, Assert.Single(report.Skipped).Path));
        Assert.Equal("别人写的\n[[茶#水温]]\n", folder.Text("笔记.md"));
        // 撤销的时候，后来又改过的留着。
        plan = await library.Retitling(tea, 1, "热水");
        report = await library.Retitle(plan);
        folder.Put("后来写的 [[茶#热水]]\n", "笔记.md");
        Assert.Equal("笔记.md", Assert.Single((await library.Undo(report)).Skipped).Path);
        Assert.Equal("后来写的 [[茶#热水]]\n", folder.Text("笔记.md"));
    }

    [Fact]
    public async Task 去掉标题那一处就什么都不改()
    {
        var (desk, tea) = await Start();
        var plan = await desk.Library.Retitling(tea, 1, "热水");
        Assert.Equal(0, (await desk.Library.Retitle(plan, new HashSet<string> { plan.Files[0].Lines[0].Id })).Count);
        Handy.Same(Files, desk.Folder.All());
        Assert.Equal(TroubleCode.InvalidName, (await Refuses(() => desk.Library.Retitling(tea, 1, " "))).Code);
        Assert.Contains("不在了", (await Refuses(() => desk.Library.Retitling(tea, 9, "热水"))).Message);
    }

    /// <summary>底稿还没存进去的那一篇不改，说出来。</summary>
    [Fact]
    public async Task 还有没存进去的字的不动()
    {
        var (desk, tea) = await Start();
        var card = await desk.Card("笔记.md");
        await desk.Library.Keep(Rescue.Of(card, "写了一半\n[[茶#水温]]\n", Files["笔记.md"], "旧的"));
        var plan = await desk.Library.Retitling(tea, 1, "热水");
        Assert.Equal((1, "笔记.md"), (plan.Links, Assert.Single(plan.Skipped).Path));
        await desk.Library.Retitle(plan);
        Assert.Equal(Files["笔记.md"], desk.Folder.Text("笔记.md"));
    }

    [Fact]
    public async Task 编码和换行都照旧()
    {
        var desk = await Desk(("茶.md", "# 水温\n"));
        var tea = await desk.Id("茶.md");
        TextEncoding[] all = [TextEncoding.Utf8, TextEncoding.Utf8Bom, TextEncoding.Utf16Le, TextEncoding.Utf16Be, TextEncoding.Gb18030];
        foreach (var encoding in all) File.WriteAllBytes(desk.Folder.File($"{encoding}.md"), TextCodec.Encode("甲\r\n[[茶#水温]]\n乙", encoding));
        await desk.Library.Refresh(desk.Place);
        var report = await desk.Library.Retitle(await desk.Library.Retitling(tea, 0, "热水"));
        Assert.Equal((6, 0), (report.Files.Count, report.Skipped.Count));
        foreach (var encoding in all) Assert.Equal(TextCodec.Encode("甲\r\n[[茶#热水]]\n乙", encoding), File.ReadAllBytes(desk.Folder.File($"{encoding}.md")));
    }

    [Fact]
    public async Task 只看不改的不给改()
    {
        var (desk, tea) = await Start();
        await desk.Library.SetReadOnly(desk.Place, true);
        await Refuses(() => desk.Library.Retitling(tea, 1, "热水"));
        Handy.Same(Files, desk.Folder.All());
    }
}
