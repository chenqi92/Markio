using System.Diagnostics;
using System.Text.Json.Nodes;
using Markio.Chat;
using Markio.Tests.Library;
using Xunit;

namespace Markio.Tests.Chat;

/// <summary>问整个库、替模型翻笔记、把人点过头的改动写进去。</summary>
public class LibraryTests : LibraryBench
{
    private const string Tea = "# 茶\n\n开头一句。\n\n## 水温\n\n龙井八十度，岩茶一百度。\n\n- 先烫杯子\n- 再放茶叶\n\n## 器具\n\n盖碗最合适。\n";

    private static async Task<Butler.Deed> Run(Butler butler, string name, string input) => await butler.Run(name, (JsonObject)JsonNode.Parse(input)!);

    [Fact]
    public async Task 问得到段落_跳得回原文_范围管用()
    {
        var desk = await Desk(("茶.md", Tea), ("项目/周报.md", "# 周报\n\n这一周把部署手册写完了。\n"), ("项目/手册.md", "# 手册\n\n## 部署\n\n部署之前先备份数据库。\n"));
        var found = await desk.Library.Ask("龙井用什么水温");
        Assert.Equal(("茶.md", "水温"), (found.Found[0].Card.Path, found.Found[0].Section));
        Assert.Equal("龙井八十度，岩茶一百度。\n\n- 先烫杯子\n- 再放茶叶", Tea[found.Found[0].Range.Start..found.Found[0].Range.End].Trim());
        Assert.Contains(found.Found[0].Marks, mark => found.Found[0].Quote[mark.Start..mark.End] == "龙井");
        Assert.Equal(Match.Nothing, (await desk.Library.Ask("支持指纹解锁吗")).Match);
        // 文件夹、几篇：分数照全库算，只是别处的不列。
        var inside = await desk.Library.Ask("部署", 12, new Scope.InFolder(desk.Place, "项目"));
        Assert.Equal(["项目/周报.md", "项目/手册.md"], inside.Found.Select(one => one.Card.Path).ToHashSet().Order(StringComparer.Ordinal));
        Assert.Empty((await desk.Library.Ask("龙井", 12, new Scope.InFolder(desk.Place, "项目"))).Found);
        Assert.Equal(await Scores(null), await Scores(new Scope.InPlace(desk.Place)));
        Assert.Single((await desk.Library.Ask("部署", 12, new Scope.InDocs([await desk.Id("项目/手册.md")]))).Found);

        // 一个字拆不出词来，照平常的搜索找，不能说没写过。
        Assert.Equal((Match.Maybe, "茶.md"), (await desk.Library.Ask("碗")) is var one ? (one.Match, one.Found[0].Card.Path) : default);
        Assert.Empty((await desk.Library.Ask("碗", 12, new Scope.InFolder(desk.Place, "项目"))).Found);
        Assert.Equal(Match.Nothing, (await desk.Library.Ask("鳜")).Match);
        // 改了、删了，跟着变；账号块里的找不到。
        await desk.Edit("茶.md", "# 茶\n\n```server\n暗号: 紫砂壶\n```\n\n白毫银针九十度。\n");
        Assert.Empty((await desk.Library.Ask("紫砂壶")).Found);
        Assert.Empty((await desk.Library.Ask("龙井")).Found);
        Assert.Single((await desk.Library.Ask("白毫银针")).Found);
        await desk.Library.Trash(await desk.Id("茶.md"));
        Assert.Empty((await desk.Library.Ask("白毫银针")).Found);

        async Task<List<double>> Scores(Scope? scope) => [.. (await desk.Library.Ask("部署手册", 12, scope)).Found.Select(one => one.Score)];
    }

    [Fact]
    public async Task 几处改动一次写进去_一次撤回来()
    {
        var desk = await Desk(("茶.md", Tea), ("水.md", "山泉最好。\r\n\r\n井水其次。\r\n"));
        Proposal Of(ProposalKind kind, string path, string old, string now) => new(Guid.NewGuid(), kind, desk.Place, path, old, now);
        var report = await desk.Library.Apply(
        [
            Of(ProposalKind.Edit, "茶.md", "八十度", "八十五度"), Of(ProposalKind.Edit, "茶.md", "盖碗最合适。", "盖碗、紫砂壶都行。"), Of(ProposalKind.Append, "水.md", "", "\n自来水要静置。\n第二行\n"),
            Of(ProposalKind.Edit, "茶.md", "度", "度"), Of(ProposalKind.Edit, "茶.md", "没有这句", "x"), Of(ProposalKind.Create, "新的/器具.md", "", "# 器具\n"), Of(ProposalKind.Edit, "没有.md", "a", "b"),
        ]);
        Assert.Equal(Tea.Replace("八十度", "八十五度").Replace("盖碗最合适。", "盖碗、紫砂壶都行。"), desk.Folder.Text("茶.md"));
        Assert.Equal("山泉最好。\r\n\r\n井水其次。\r\n\r\n自来水要静置。\r\n第二行\r\n", desk.Folder.Text("水.md"));
        Assert.Equal("# 器具\n", desk.Folder.Text("新的/器具.md"));
        Assert.Equal(["新的/器具.md 1", "水.md 1", "茶.md 2"], report.Files.Select(one => $"{one.Path} {one.Count}").Order(Paths.Sorting).Order(StringComparer.Ordinal));
        Assert.Equal(["没有.md", "茶.md", "茶.md"], report.Skipped.Select(one => one.Path).Order(StringComparer.Ordinal));
        Assert.Contains(report.Skipped, one => one.Why.Contains("好几处"));
        Assert.Equal(Tea, (await desk.Library.History(await desk.Id("茶.md")))[0].Text);

        var back = await desk.Library.Undo(report);
        Assert.Empty(back.Skipped);
        Assert.Equal((Tea, "山泉最好。\r\n\r\n井水其次。\r\n", null), (desk.Folder.Text("茶.md"), desk.Folder.Text("水.md"), desk.Folder.Text("新的/器具.md")));
        Assert.Contains(await desk.Library.Binned(), one => one.Path == "新的/器具.md");
    }

    [Fact]
    public async Task 看过以后又改过的_写之前认得出来_撤销也不盖掉后写的()
    {
        var desk = await Desk(("茶.md", Tea));
        var one = new Proposal(Guid.NewGuid(), ProposalKind.Edit, desk.Place, "茶.md", "八十度", "八十五度");
        await desk.Edit("茶.md", Tea.Replace("龙井八十度", "龙井七十度"));
        Assert.Single((await desk.Library.Apply([one])).Skipped);
        await desk.Edit("茶.md", Tea + "多写一句。\n");
        var report = await desk.Library.Apply([one, one with { Id = Guid.NewGuid(), Old = "八十五度，", New = "八十五度；" }]);
        // 后一处改的是前一处改出来的，照先后都算。
        Assert.Equal(Tea.Replace("八十度，", "八十五度；") + "多写一句。\n", desk.Folder.Text("茶.md"));
        await desk.Edit("茶.md", "别处写的");
        Assert.Equal(("别处写的", 1), (desk.Folder.Text("茶.md"), (await desk.Library.Undo(report)).Skipped.Count));
    }

    [Fact]
    public async Task 翻笔记的几样()
    {
        var desk = await Desk(("茶.md", Tea + "\n#喝的/茶\n\n- [ ] 买盖碗\n"), ("项目/甲/周报.md", "# 周报\n\n写完了部署手册。#项目\n\n- [ ] 发给小林\n- [x] 写完\n"), ("项目/空.md", ""),
            ("账号.md", "# 家里\n\n```server\n地址: nas\n暗号: 芝麻开门\n```\n\n第八行\n第九行\n"));
        var butler = new Butler(desk.Library, 10_000);
        var found = await Run(butler, "search_notes", """{"query":"龙井多少度"}""");
        Assert.Contains("茶.md › 水温（第 7 行）\n龙井八十度", found.Text.Text);
        Assert.Equal(("找“龙井多少度”", false), (found.Step, found.IsError));
        Assert.Contains("项目/甲/周报.md", (await Run(butler, "search_notes", """{"query":"部署手册","folder":"项目"}""")).Text.Text);
        Assert.StartsWith("没有找到", (await Run(butler, "search_notes", """{"query":"龙井","tag":"项目"}""")).Text.Text);
        Assert.Contains("茶.md", (await Run(butler, "search_notes", """{"query":"龙井","tag":"#喝的"}""")).Text.Text);

        Assert.Equal(Tea + "\n#喝的/茶\n\n- [ ] 买盖碗\n", (await Run(butler, "read_note", """{"path":"[[茶]]"}""")).Text.Text);
        Assert.Contains("盖碗最合适", (await Run(butler, "read_note", """{"path":"茶.md","from":14}""")).Text.Text);
        Assert.DoesNotContain("龙井", (await Run(butler, "read_note", """{"path":"茶.md","from":"14"}""")).Text.Text);
        // 从账号块中间接着读，也认得出来。
        var secret = await Run(butler, "read_note", """{"path":"账号","from":5}""");
        Assert.DoesNotContain("芝麻", secret.Text.Text);
        Assert.Contains("第九行", secret.Text.Text);
        Assert.Contains("像的有：项目/甲/周报.md", (await Run(butler, "read_note", """{"path":"周.md"}""")).Text.Text);
        Assert.True((await Run(butler, "read_note", """{"path":"周.md"}""")).IsError);

        Assert.Equal("项目/（2 篇）\n茶.md\n账号.md", string.Join('\n', (await Run(butler, "list_notes", "{}")).Text.Text.Split('\n').Order(StringComparer.Ordinal).OrderBy(it => !it.Contains('/'))));
        Assert.Equal("项目/甲/（1 篇）\n项目/空.md", (await Run(butler, "list_notes", """{"folder":"项目"}""")).Text.Text);
        Assert.Equal((await Run(butler, "list_notes", """{"folder":"项目"}""")).Text.Text, (await Run(butler, "list_notes", """{"folder":"资料/项目/"}""")).Text.Text);
        Assert.Contains("喝的 1", (await Run(butler, "list_tags", "{}")).Text.Text);
        Assert.Equal("项目/甲/周报.md 第 5 行：发给小林", (await Run(butler, "list_tasks", """{"folder":"项目"}""")).Text.Text);

        foreach (var (name, input) in (IEnumerable<(string, string)>)[("search_notes", "{}"), ("list_tags", """{"x":1}"""), ("没有这个", "{}"), ("list_notes", """{"folder":"没有"}""")]) Assert.True((await Run(butler, name, input)).IsError);
    }

    /// <summary>假的私钥，拆开写免得被当成泄露。头后面空着一行，正文自己成一段。</summary>
    internal static string Pgp { get; } = "-----BEGIN PGP PRI" + "VATE KEY BLOCK-----\n\n" + string.Concat(Enumerable.Range(0, 8).Select(at => $"lQdGBF{at}/abcdefgh/ijklmnopqrstuvwxyz/ABCDEFGHIJKLMNOPQRSTUVWXYZ/+{at}\n")) + "=abcd\n-----END PGP PRI" + "VATE KEY BLOCK-----";

    [Fact]
    public async Task 密钥从中间读起_搜到的只是半截_都认得出来()
    {
        // 摘录从命中的前面一点开始截，正好截掉“密码”两个字的一半。
        var line = "这台放在客厅的设备平常不用去管它，坏了再说。password: Kx7mQ2vR9tLp4wZ，机身型号" + string.Concat(Enumerable.Repeat("说明", 80));
        var desk = await Desk(("钥匙.md", $"# 钥匙\n\n开头。\n\n{Pgp}\n\n末尾一句。\n"), ("设备.md", $"# 设备\n\n{line}\n"), ("家里.md", "# 家里\n\n```server\n地址: nas\n暗号: 芝麻开门\n```\n\n密码：abc12345\n"));
        var butler = new Butler(desk.Library, 50_000);
        var read = await Run(butler, "read_note", """{"path":"钥匙","from":9}""");
        Assert.DoesNotContain("lQdG", read.Text.Text);
        Assert.Contains("末尾一句", read.Text.Text);
        Assert.Equal(1, read.Text.Count);
        foreach (var query in (string[])["lQdGBF3", "abcdefgh", "末尾一句"]) Assert.DoesNotContain("ijklmn", (await Run(butler, "search_notes", $$"""{"query":"{{query}}"}""")).Text.Text);

        Assert.DoesNotContain("Kx7mQ2", (await Run(butler, "search_notes", """{"query":"机"}""")).Text.Text);
        var given = await Gathered.Of(desk.Library, (words, most, scope) => desk.Library.Ask(words, most, scope), "机", null, [], [new Carry(CarryKind.All, "整个库")], 50_000, 1, false, default);
        Assert.Contains("机身型号", given.Given.Text);
        Assert.DoesNotContain("Kx7mQ2", given.Given.Text);
        Assert.Equal(1, given.Hidden);

        // 藏掉几处，读回去的也说得出来。
        Assert.Equal(2, (await Run(butler, "read_note", """{"path":"家里"}""")).Text.Count);
    }

    [Fact]
    public async Task 要改的只是提议_一篇里前后几处对得上()
    {
        var desk = await Desk(("茶.md", Tea), ("水.md", "一样一样\r\n第二行\r\n"));
        var butler = new Butler(desk.Library, 10_000);
        Assert.False((await Run(butler, "edit_note", """{"path":"茶","old":"八十度","new":"八十五度"}""")).IsError);
        // 接着读到的是改过以后的样子，接着改也照它来。
        Assert.Contains("八十五度", (await Run(butler, "read_note", """{"path":"茶"}""")).Text.Text);
        Assert.False((await Run(butler, "edit_note", """{"path":"茶","old":"八十五度，","new":"八十五度；"}""")).IsError);
        Assert.False((await Run(butler, "append_note", """{"path":"水","text":"末尾一句"}""")).IsError);
        Assert.False((await Run(butler, "edit_note", """{"path":"水","old":"一样\n第二行","new":"一样\n改过的"}""")).IsError);
        Assert.False((await Run(butler, "create_note", """{"path":"新的/一篇","text":"# 新的\n"}""")).IsError);
        foreach (var bad in (string[])["""{"path":"茶","old":"没有这句","new":"x"}""", """{"path":"水","old":"一样","new":"x"}""", """{"path":"茶","old":"盖碗","new":"盖碗"}""", $$"""{"path":"茶","old":"盖碗","new":"{{Cleaned.Key}}"}"""])
        {
            Assert.True((await Run(butler, "edit_note", bad)).IsError);
        }
        Assert.True((await Run(butler, "create_note", """{"path":"茶.md","text":"x"}""")).IsError);
        Assert.True((await Run(butler, "create_note", """{"path":"../外面.md","text":"x"}""")).IsError);
        Assert.Equal((5, Tea), (butler.Proposals.Count, desk.Folder.Text("茶.md")));
        var report = await desk.Library.Apply(butler.Proposals);
        Assert.Empty(report.Skipped);
        Assert.Equal((Tea.Replace("八十度，", "八十五度；"), "一样一样\r\n改过的\r\n\r\n末尾一句\r\n", "# 新的\n"), (desk.Folder.Text("茶.md"), desk.Folder.Text("水.md"), desk.Folder.Text("新的/一篇.md")));

        await desk.Library.SetReadOnly(desk.Place, true);
        Assert.True((await Run(new Butler(desk.Library, 1000), "edit_note", """{"path":"茶","old":"盖碗","new":"壶"}""")).IsError);
        Assert.StartsWith("没有 append_note", (await Run(new Butler(desk.Library, 1000, reads: true), "append_note", """{"path":"茶","text":"壶"}""")).Text.Text);
    }

    [Fact]
    public async Task 读得太多就停_说得出还有多少()
    {
        var desk = await Desk(("长.md", string.Concat(Enumerable.Range(0, 2000).Select(at => $"第 {at} 行一二三四五\n"))));
        var butler = new Butler(desk.Library, 9_000);
        var first = await Run(butler, "read_note", """{"path":"长"}""");
        Assert.Matches("（到第 \\d+ 行，一共 2001 行。接着读用 from=\\d+。）$", first.Text.Text);
        var next = int.Parse(first.Text.Text[(first.Text.Text.LastIndexOf('=') + 1)..^2]);
        var second = await Run(butler, "read_note", $$"""{"path":"长","from":{{next}}}""");
        Assert.StartsWith($"第 {next - 1} 行", second.Text.Text);
        Assert.Contains("装不下了", second.Text.Text);
        Assert.StartsWith("读过的已经够多了", (await Run(butler, "read_note", """{"path":"长","from":1900}""")).Text.Text);
    }

    [Fact]
    public async Task 几处来源里同一个位置的分得清()
    {
        var desk = await Desk(("茶.md", "资料里的茶\n"));
        var other = await desk.Library.AddOwn("随手记");
        await desk.Library.Create(other.Id, "", "茶", "随手记的茶\n");
        var butler = new Butler(desk.Library, 10_000);
        Assert.Contains("有好几篇", (await Run(butler, "read_note", """{"path":"茶.md"}""")).Text.Text);
        Assert.Equal("随手记的茶\n", (await Run(butler, "read_note", """{"path":"随手记/茶.md"}""")).Text.Text);
        Assert.Equal("资料里的茶\n", (await Run(new Butler(desk.Library, 1000, scope: new Scope.InPlace(desk.Place)), "read_note", """{"path":"茶.md"}""")).Text.Text);
    }
}
