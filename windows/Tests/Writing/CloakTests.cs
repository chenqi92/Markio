using Markio.Tests.Library;
using Markio.Text;
using Markio.Writing;
using Xunit;

namespace Markio.Tests.Writing;

/// <summary>账号块里的字，除了自己打开来看，哪里都不出现。用的都是编出来的。</summary>
public class CloakTests : DesktopBench
{
    private const string Secret = "NOPE7391";
    private const string Text = "# 服务器\n\n前面提到 [[别的]]。\n\n```credential 生产\nhost: a.example\npassword: " + Secret + " #标签" + Secret + " [[别的]]\n- [ ] 事" + Secret + "\n# 题" + Secret + "\n```\n\n后面\n";

    [Fact]
    public void 收着的时候念不出来_打开了才念() => Writing(Text, open =>
    {
        open.Paper.Choose(0);
        var hidden = Cloak.In(open.Paper.Sheet);
        var only = Assert.Single(hidden);
        Assert.Equal(Text.IndexOf("```credential", StringComparison.Ordinal), only.Start);
        var read = Cloak.Cover(Text, 0, hidden);
        Assert.DoesNotContain(Secret, read);
        Assert.DoesNotContain("生产", read);
        Assert.Equal($"# 服务器\n\n前面提到 [[别的]]。\n\n{Cloak.Mask}\n\n后面\n", read);
        // 一个词一个词、一行一行地念，哪一段都不漏。
        for (var at = 0; at < Text.Length; at++)
        {
            foreach (var length in (int[])[1, 4, Secret.Length, 40])
            {
                var piece = Text.Substring(at, Math.Min(length, Text.Length - at));
                var safe = Cloak.Cover(piece, at, hidden);
                Assert.DoesNotContain(Secret, safe);
                if (at >= only.End || at + piece.Length <= only.Start) Assert.Equal(piece, safe);
            }
        }
        // 源码那一面，停在里面也只念有一块。
        var lines = Text.Split('\n');
        Assert.Equal(Enumerable.Range(4, 6), Enumerable.Range(0, lines.Length).Where(open.Editor.IsSecret));
        open.Paper.Choose(Text.IndexOf(Secret, StringComparison.Ordinal));
        Assert.Empty(Cloak.In(open.Paper.Sheet));
    });

    [Fact]
    public void 搜索_摘要_标签_待办_大纲_反向链接_导出_打印_带走都没有() => Writing(Text, async open =>
    {
        var (library, model) = (open.Desk.Library, open.Model);
        await model.Refresh();
        var seen = new List<string>();
        foreach (var words in (string[])[Secret, "生产", "example", "password", "服务器", "别的", "后面"])
        {
            var found = await library.Search(words);
            if (words is Secret or "生产" or "example" or "password") Assert.Empty(found);
            seen.AddRange(found.Select(it => $"{it.Card.Name} {it.Card.Excerpt} {it.Snippet}"));
            await foreach (var hits in library.Grep(new Query(words))) seen.AddRange(hits.Hits.Select(it => it.Text));
        }
        seen.AddRange(model.Docs.Select(it => $"{it.Name} {it.Excerpt}"));
        seen.AddRange(model.Tags.Select(it => it.Name));
        seen.AddRange((await library.Todos()).Select(it => it.Text));
        seen.AddRange((await library.Backlinks(await open.Desk.Id("别的.md"))).Select(it => it.Snippet));
        seen.AddRange(Analysis.Analyze(Text).Headings.Select(it => it.Text));
        var quick = new QuickOpen(model, []);
        foreach (var words in (string[])[Secret, "#题", "@标签"]) seen.AddRange((await quick.Look(words) ?? []).Select(it => it.ToString()!).Where(it => !it.StartsWith("Create", StringComparison.Ordinal)));
        seen.Add(await WebPage.Of(open.Editor, open.Editor.Page.Skin, names => names[0]));
        var plan = await library.Outgoing([open.Editor.Doc]);
        var folder = open.Desk.Home.Root;
        seen.AddRange(Directory.GetFiles(await library.HandOff(plan, folder, "带走"), "*.md", SearchOption.AllDirectories).Select(File.ReadAllText));
        Assert.True(seen.Count > 8);
        Assert.All(seen, it => Assert.DoesNotContain(Secret, it));
        Assert.Contains(seen, it => it.Contains("后面", StringComparison.Ordinal));
    }, others: ("别的.md", "# 别的\n"));
}
