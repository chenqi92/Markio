using Markio.Text;
using Xunit;

namespace Markio.Tests.Library;

public class SearchTests : LibraryBench
{
    private static string Cut(string text, Span span) => text[span.Start..span.End];

    [Theory]
    [InlineData("中")]
    [InlineData("文")]
    [InlineData("索")]
    [InlineData("中文")]
    [InlineData("检索")]
    [InlineData("文检索")]
    [InlineData("中文检索")]
    [InlineData("Swift")]
    [InlineData("swift")]
    [InlineData("SWIFT")]
    [InlineData("ｓｗｉｆｔ")]
    [InlineData("sw")]
    [InlineData("2026")]
    [InlineData("２０２６")]
    [InlineData("cafe")]
    [InlineData("Café")]
    [InlineData("第3章")]
    [InlineData("한국")]
    public async Task 一个字两个字大小写全角都找得到(string query)
    {
        var desk = await Desk(("甲.md", "说说中文检索。Swift 写的，2026 年的 café，第3章 한국어"), ("乙.md", "别的 bookmark 2025"));
        var hit = Assert.Single(await desk.Library.Search(query));
        Assert.Equal("甲.md", hit.Card.Path);
        Assert.NotEmpty(hit.Marks);
        Assert.All(hit.Marks, mark => Assert.True(Terms.Same(Cut(hit.Snippet, mark), query), $"标出来的是 {Cut(hit.Snippet, mark)}"));
    }

    [Fact]
    public async Task 连着的两段不算一个词()
    {
        var desk = await Desk(("甲.md", "天气好热\n\n水开了"), ("乙.md", "热水"));
        Assert.Equal(["乙.md"], await desk.Search("热水"));
        Assert.Empty(await desk.Search("水热"));
    }

    [Fact]
    public async Task 几个词都要有而且可以隔得很远()
    {
        var desk = await Desk(("甲.md", "春天喝茶\n\n一段\n\n又一段\n\n冬天喝酒"), ("乙.md", "春天喝茶"), ("丙.md", "冬天喝酒"));
        Assert.Empty(await desk.Search("春茶 冬酒"));
        Assert.Equal(["甲.md"], await desk.Search("春天  酒"));
        Assert.Equal(await desk.Search("喝 茶"), await desk.Search("　喝　茶"));
        foreach (var odd in (string[])["", " ", "\"", "*", "names :", "AND", "春 NOT 茶", "(", "'"]) await desk.Search(odd);
    }

    [Fact]
    public async Task 名字对得上的排在前面()
    {
        var desk = await Desk(
            ("正文里很多.md", string.Concat(Enumerable.Repeat("茶叶很好，茶叶很香。\n\n", 60))), ("茶叶.md", "没有提到"), ("有标题.md", "# 说茶叶\n\n正文"),
            ("有别名.md", "---\naliases: [茶叶笔记]\n---\n正文"));
        var found = await desk.Library.Search("茶叶");
        Assert.Equal(4, found.Count);
        Assert.Equal("正文里很多.md", found[^1].Card.Path);
        var only = found.Single(hit => hit.Card.Path == "茶叶.md");
        Assert.Null(only.Range);
        Assert.Empty(only.Marks);
    }

    [Fact]
    public async Task 命中的位置对得上原文()
    {
        const string text = "# 标题\n\n😀 前面有表情。\n\n- 买**茶叶**一斤\n";
        var desk = await Desk(("甲.md", text));
        var hit = Assert.Single(await desk.Library.Search("茶叶一"));
        Assert.Equal("茶叶一", Cut(hit.Snippet, hit.Marks[0]));
        Assert.Contains("**茶叶**一斤", Cut(text, hit.Range!.Value));
        Assert.NotNull(hit.WordRange);
        Assert.Equal("**茶叶**一", Cut(text, hit.JumpRange!.Value));
    }

    [Fact]
    public async Task 长段落只截命中的前后()
    {
        var desk = await Desk(("甲.md", string.Concat(Enumerable.Repeat("一二三四五😀", 200)) + "目标" + string.Concat(Enumerable.Repeat("六七八九十", 200))));
        var hit = Assert.Single(await desk.Library.Search("目标"));
        Assert.True(hit.Snippet.Length < 200);
        Assert.Equal("目标", Cut(hit.Snippet, Assert.Single(hit.Marks)));
        Assert.DoesNotContain(hit.Snippet.EnumerateRunes(), rune => rune.Value == 0xFFFD);
    }

    [Fact]
    public async Task 账号块搜不到也不在摘要里()
    {
        const string secret = "```server\nname: 家里的机器\nhost: nas.example\nuser: chen\npassword: qiaokeli2026\n```";
        var desk = await Desk(("机器.md", $"# 机器\n\n{secret}\n\n别的话\n"));
        foreach (var word in (string[])["qiaokeli2026", "nas", "chen", "家里"]) Assert.Empty(await desk.Search(word));
        Assert.Equal(["机器.md"], await desk.Search("别的话"));
        Assert.Equal("别的话", (await desk.Card("机器.md")).Excerpt);
        await desk.Library.DisposeAsync();
        // 索引和目录的文件里也没有。
        foreach (var file in Directory.GetFiles(desk.Home.File("库"))) Assert.Equal(-1, (await File.ReadAllBytesAsync(file)).AsSpan().IndexOf("qiaokeli"u8));
    }

    [Fact]
    public async Task 改了删了马上跟着变()
    {
        var desk = await Desk(("甲.md", "春茶"));
        await desk.Edit("甲.md", "秋茶");
        Assert.Empty(await desk.Search("春"));
        Assert.Equal(["甲.md"], await desk.Search("秋"));
        await desk.Library.Trash(await desk.Id("甲.md"));
        Assert.Empty(await desk.Search("秋"));
        await desk.Library.Restore("甲.md", desk.Place);
        Assert.Equal(["甲.md"], await desk.Search("秋"));
        desk.Folder.Put("冬茶，冬酒", "甲.md");
        await desk.Library.Refresh(desk.Place);
        Assert.Equal(["甲.md"], await desk.Search("冬"));
        Assert.Empty(await desk.Search("秋"));
    }

    [Fact]
    public async Task 反向链接看真的指到谁()
    {
        var desk = await Desk(
            ("周报.md", ""), ("周报总结.md", ""), ("旧/周报.md", ""), ("甲.md", "见[[周报]]"), ("乙.md", "见[[周报总结]]"), ("旧/丙.md", "见[[周报]]"),
            ("丁.md", "见 [那篇](旧/周报.md) 和 [[旧/周报]]"), ("戊.md", "周报两个字"));
        Assert.Equal(["甲.md"], await Links("周报.md"));
        Assert.Equal(["丁.md", "丁.md", "旧/丙.md"], await Links("旧/周报.md"));
        Assert.Equal(["乙.md"], await Links("周报总结.md"));
        var hit = (await desk.Library.Backlinks(await desk.Id("周报总结.md")))[0];
        Assert.Equal(("见周报总结", new Span(1, 5), new Span(1, 9)), (hit.Snippet, Assert.Single(hit.Marks), hit.Range));

        async Task<List<string>> Links(string path) => [.. (await desk.Library.Backlinks(await desk.Id(path))).Select(found => found.Card.Path).Order(Paths.Sorting)];
    }

    [Fact]
    public async Task 标签算上一级的()
    {
        var desk = await Desk(("甲.md", "#工作/周报 今天"), ("乙.md", "#工作 和 #Swift"), ("丙.md", "#工作室 #swift"), ("丁.md", "#工作/周报 #工作/会议"));
        var tags = (await desk.Library.Tags()).ToDictionary(tag => tag.Name.ToLowerInvariant(), tag => tag.Count);
        Assert.Equal(new() { ["工作"] = 3, ["工作/周报"] = 2, ["工作/会议"] = 1, ["工作室"] = 1, ["swift"] = 2 }, tags);
        Assert.Equal(["丁.md", "乙.md", "甲.md"], (await desk.Library.Docs("工作")).Select(card => card.Path).Order(Paths.Sorting));
        Assert.Equal(["丙.md", "乙.md"], (await desk.Library.Docs("#SWIFT")).Select(card => card.Path).Order(Paths.Sorting));
    }

    [Fact]
    public async Task 待办从索引里来()
    {
        const string text = "😀\n\n- [ ] 买茶\n- [x] 买酒\n- [ ] 泡茶\n";
        var desk = await Desk(("甲.md", text));
        var todos = await desk.Library.Todos();
        Assert.Equal(["买茶", "泡茶"], todos.Select(todo => todo.Text));
        Assert.All(todos, todo => Assert.Equal("[ ]", text[(todo.Mark - 1)..(todo.Mark + 2)]));
    }

    [Fact]
    public async Task 待办再多也不悄悄截掉()
    {
        var desk = await Desk(("甲.md", string.Concat(Enumerable.Range(1, 260).Select(it => $"- [ ] 第 {it} 件\n"))));
        Assert.Equal(Enumerable.Range(1, 260).Select(it => $"第 {it} 件"), (await desk.Library.Todos()).Select(todo => todo.Text));
    }

    [Fact]
    public async Task 索引坏了自己重建不影响读写()
    {
        var desk = await Desk(("甲.md", "春茶"), ("乙.md", "黄酒"));
        Assert.Equal(["甲.md"], await desk.Search("春茶"));
        // 开着的时候被别的东西写坏了。
        foreach (var name in (string[])["库/index.sqlite", "库/index.sqlite-wal"])
        {
            if (!File.Exists(desk.Home.File(name))) continue;
            await using var file = new FileStream(desk.Home.File(name), FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            file.Write([.. Enumerable.Repeat((byte)0x5a, 300_000)]);
        }
        await desk.Edit("甲.md", "秋茶");
        Assert.Equal("秋茶", desk.Folder.Text("甲.md"));
        Assert.Equal(2, (await desk.Library.Docs()).Count);
        try
        {
            await desk.Library.Search("茶");
        }
        catch (Trouble)
        {
        }
        await desk.Library.Refresh(desk.Place);
        Assert.Equal(["甲.md"], await desk.Search("秋茶"));
        Assert.Equal(["乙.md"], await desk.Search("黄酒"));
        Assert.Empty(await desk.Search("春茶"));
        // 坏着的时候关掉，下次打开也一样。
        await desk.Library.DisposeAsync();
        desk.Home.Put([.. Enumerable.Repeat((byte)0x5a, 200_000)], "库/index.sqlite");
        var again = Library(desk.Home);
        await again.Refresh(desk.Place);
        Assert.Equal("甲.md", Assert.Single(await again.Search("秋茶")).Card.Path);
    }

    [Fact]
    public async Task 索引文件换成别的东西也打得开()
    {
        var (home, folder) = (Scratch(), Scratch());
        folder.Put("春茶", "甲.md");
        home.Put("这不是数据库", "库/index.sqlite");
        var library = Library(home);
        await library.Refresh((await library.AddFolder(folder.Root)).Id);
        Assert.Single(await library.Search("春"));
    }
}
