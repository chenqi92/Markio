using System.Text;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>一篇文档从新建到扔掉。</summary>
public class LibraryTests : LibraryBench
{
    [Fact]
    public async Task 新建打开改存()
    {
        var desk = await Desk();
        var library = desk.Library;
        var card = await library.Create(desk.Place, "日记", "十二月", "# 冬至\n\n吃饺子。\n");
        Assert.Equal(("日记/十二月.md", "冬至", "吃饺子。", "日记", "十二月.md"), (card.Path, card.Name, card.Excerpt, card.Folder, card.File));
        Assert.Equal(7, card.Words);
        var opened = await library.Open(card.Id);
        Assert.Equal("# 冬至\n\n吃饺子。\n", opened.Text);
        var written = Assert.IsType<SaveResult.Written>(await library.Save(card.Id, "# 冬至\n\n吃汤圆。\n", opened.Version));
        Assert.Equal("# 冬至\n\n吃汤圆。\n", desk.Folder.Text("日记/十二月.md"));
        Assert.Equal(written.Version, (await library.Open(card.Id)).Version);
        var now = await desk.Card("日记/十二月.md");
        Assert.Equal("吃汤圆。", now.Excerpt);
        Assert.NotNull(now.Opened);
        Assert.Equal(["# 冬至\n\n吃饺子。\n"], (await library.History(card.Id)).Select(old => old.Text));
    }

    [Fact]
    public async Task 撞名自动编号()
    {
        var desk = await Desk();
        for (var turn = 0; turn < 3; turn++) await desk.Library.Create(desk.Place, "", "未命名", "");
        Assert.Equal(["未命名 2.md", "未命名 3.md", "未命名.md"], await desk.All());
        Assert.Equal(3, (await desk.Library.Docs()).DistinctBy(card => card.Id).Count());
    }

    [Fact]
    public async Task 没起名字的离开时收拾好()
    {
        var desk = await Desk(("买菜.md", "旧的"));
        async Task<DocId> Write(string text)
        {
            var card = await desk.Library.Create(desk.Place, "", "未命名", "");
            if (text.Length > 0) await desk.Library.Save(card.Id, text, (await desk.Library.Open(card.Id)).Version);
            await desk.Library.Tidy(card.Id);
            return card.Id;
        }
        await Write("");
        Assert.Equal(["买菜.md"], await desk.All());
        Assert.Empty(await desk.Library.Binned());
        var id = await Write("\n买菜\n记得带袋子。");
        Assert.Equal("买菜 2.md", (await desk.Library.Docs()).First(it => it.Id == id).Path);
        await Write("# 冬至：吃/什么\n\n饺子");
        await Write("- 先温杯。再投茶");
        await Write("```\nlet a = 1\n```");
        Assert.Equal(["买菜.md", "买菜 2.md", "冬至：吃 什么.md", "先温杯.md", "未命名.md"], (await desk.All()).ToHashSet());

        // 起过名字的不动；写过又清空的也留着。
        foreach (var (path, text) in new[] { ("先温杯.md", ""), ("未命名.md", " \n") })
        {
            var one = await desk.Id(path);
            await desk.Library.Save(one, text, (await desk.Library.Open(one)).Version);
            await desk.Library.Tidy(one);
        }
        Assert.Equal(5, (await desk.All()).Count);
    }

    [Fact]
    public async Task 磁盘上已经变了就不盖()
    {
        var desk = await Desk(("茶.md", "春茶"));
        var id = await desk.Id("茶.md");
        var version = (await desk.Library.Open(id)).Version;
        desk.Folder.Put("别处写的", "茶.md");
        Assert.Equal(new SaveResult.ChangedOnDisk("别处写的", Digest.Hex("别处写的")), await desk.Library.Save(id, "我写的", version));
        Assert.Equal("别处写的", desk.Folder.Text("茶.md"));
        // 合不到一起的放在旁边，看得出是从哪一篇来的。
        var aside = await desk.Library.SetAside(id, "我写的");
        Assert.Equal(id, aside.Original);
        Assert.Contains("冲突 书房", aside.Path);
        Assert.Equal("我写的", desk.Folder.Text(aside.Path));
    }

    [Fact]
    public async Task 原来是什么编码还是什么编码()
    {
        var desk = await Desk();
        byte[] Wide(string text) => [0xff, 0xfe, .. Encoding.Unicode.GetBytes(text)];
        desk.Folder.Put(Wide("春茶\r\n"), "茶.md");
        await desk.Library.Refresh(desk.Place);
        await desk.Edit("茶.md", "秋茶\r\n");
        Assert.Equal(Wide("秋茶\r\n"), await File.ReadAllBytesAsync(desk.Folder.File("茶.md")));
        Assert.Single(await desk.Library.Search("秋茶"));
    }

    [Fact]
    public async Task 不是文字的打不开也不会写坏()
    {
        var desk = await Desk();
        byte[] odd = [0x4d, 0x5a, 0, 1, 2, 3, 0, 0];
        desk.Folder.Put(odd, "假的.md");
        await desk.Library.Refresh(desk.Place);
        var id = await desk.Id("假的.md");
        Assert.Equal(TroubleCode.Unreadable, (await Refuses(() => desk.Library.Open(id))).Code);
        Assert.Equal(odd, await desk.Library.Read("假的.md", desk.Place));
    }

    [Fact]
    public async Task 开着的时候被别处改了名还存得回去()
    {
        var desk = await Desk(("茶.md", "春茶"));
        var id = await desk.Id("茶.md");
        var version = (await desk.Library.Open(id)).Version;
        File.Move(desk.Folder.File("茶.md"), desk.Folder.File("春天的茶.md"));
        Assert.IsType<SaveResult.Written>(await desk.Library.Save(id, "春茶一两", version));
        Assert.Equal("春茶一两", Assert.Single(desk.Folder.All()).Value);
        Assert.Equal("春天的茶.md", (await desk.Library.Open(id)).Card.Path);
    }

    [Fact]
    public async Task 开着的时候被别处删了就重新写一份()
    {
        var desk = await Desk(("茶.md", "春茶"));
        var id = await desk.Id("茶.md");
        var version = (await desk.Library.Open(id)).Version;
        File.Delete(desk.Folder.File("茶.md"));
        await desk.Library.Refresh(desk.Place);
        Assert.Empty(await desk.All());
        Assert.IsType<SaveResult.Written>(await desk.Library.Save(id, "春茶一两", version));
        Assert.Equal("春茶一两", desk.Folder.Text("茶.md"));
        Assert.Equal(id, await desk.Id("茶.md"));
    }

    [Fact]
    public async Task 刚扔掉的还有几个字没存就跟进回收站()
    {
        var desk = await Desk(("茶.md", "春茶"));
        var id = await desk.Id("茶.md");
        var version = (await desk.Library.Open(id)).Version;
        await desk.Library.Trash(id);
        await desk.Library.Save(id, "春茶一两", version);
        Assert.Empty(desk.Folder.All());
        Assert.Equal(2, (await desk.Library.Trashed(desk.Place)).Count);
    }

    [Fact]
    public async Task 外面改名挪地方还是同一篇()
    {
        var desk = await Desk(("茶.md", "春茶"), ("酒.md", "黄酒"));
        var (tea, wine) = (await desk.Id("茶.md"), await desk.Id("酒.md"));
        Directory.CreateDirectory(desk.Folder.File("喝的"));
        File.Move(desk.Folder.File("茶.md"), desk.Folder.File("喝的/绿茶.md"));
        await desk.Library.Refresh(desk.Place);
        Assert.Equal((tea, wine), (await desk.Id("喝的/绿茶.md"), await desk.Id("酒.md")));
        // 先不见了，过一会儿才在别处出现。
        File.Move(desk.Folder.File("酒.md"), desk.Home.File("酒.md"));
        await desk.Library.Refresh(desk.Place);
        Assert.Equal(["喝的/绿茶.md"], await desk.All());
        File.Move(desk.Home.File("酒.md"), desk.Folder.File("喝的/黄酒.md"));
        await desk.Library.Refresh(desk.Place);
        Assert.Equal(wine, await desk.Id("喝的/黄酒.md"));
    }

    [Fact]
    public async Task 改名时别处的链接跟着改()
    {
        var desk = await Desk(
            ("笔记/茶.md", "看[目录](../目录.md)"), ("目录.md", "[[茶]]和[茶](笔记/茶.md)，还有[[茶叶]]"), ("茶叶.md", "不相干"), ("酒.md", "[[茶|喝这个]]"));
        var id = await desk.Id("笔记/茶.md");
        Assert.Equal(2, await desk.Library.Move(id, "喝的/春天/绿茶.md"));
        Assert.Equal(id, await desk.Id("喝的/春天/绿茶.md"));
        var text = desk.Folder.Text("目录.md");
        Assert.Contains("[茶](喝的/春天/绿茶.md)，还有[[茶叶]]", text);
        Assert.DoesNotContain("[[茶]]", text);
        Assert.Equal("看[目录](../../目录.md)", desk.Folder.Text("喝的/春天/绿茶.md"));
        Assert.Contains("绿茶|喝这个]]", desk.Folder.Text("酒.md"));
        Assert.Equal(["目录.md", "酒.md"], (await desk.Library.Backlinks(id)).Select(found => found.Card.Path).Distinct().Order(Paths.Sorting));
        Assert.Equal([id], (await desk.Library.Follow("绿茶", await desk.Id("酒.md"))).Select(card => card.Id));
    }

    [Fact]
    public async Task 改名撞上别的就不动()
    {
        var desk = await Desk(("茶.md", "春茶"), ("酒.md", "黄酒"));
        var id = await desk.Id("茶.md");
        Assert.Equal(TroubleCode.Exists, (await Refuses(() => desk.Library.Move(id, "酒.md"))).Code);
        Handy.Same(new Dictionary<string, string> { ["茶.md"] = "春茶", ["酒.md"] = "黄酒" }, desk.Folder.All());
        Assert.Equal(0, await desk.Library.Move(id, "茶.md"));
        await desk.Library.Move(id, "喝的/x*y?.md");
        Assert.Equal(id, await desk.Id("喝的/x y.md"));
        await desk.Library.Move(id, "喝的/con");
        Assert.Equal(id, await desk.Id("喝的/con_.md"));
    }

    [Fact]
    public async Task 回收站还原回来还是原来那一篇()
    {
        var desk = await Desk(("喝的/茶.md", "春茶"));
        var id = await desk.Id("喝的/茶.md");
        await desk.Library.Trash(id);
        Assert.Empty(await desk.All());
        await Refuses(() => desk.Library.Open(id));
        Assert.Equal(["喝的/茶.md"], (await desk.Library.Trashed(desk.Place)).Select(one => one.Path));
        await desk.Library.Restore("喝的/茶.md", desk.Place);
        Assert.Equal(id, await desk.Id("喝的/茶.md"));
        await desk.Edit("喝的/茶.md", "春茶一两");
        Assert.Equal("春茶一两", desk.Folder.Text("喝的/茶.md"));
    }

    /// <summary>同一个位置扔过两次，挑哪一次就还哪一次。</summary>
    [Fact]
    public async Task 回收站里挑一个放回去剩下的清空()
    {
        var desk = await Desk(("茶.md", "春茶"), ("图/杯.png", "杯"));
        await desk.Library.Trash(await desk.Id("茶.md"));
        await desk.Library.Create(desk.Place, "", "茶", "# 秋茶二两");
        await desk.Library.Trash(await desk.Id("茶.md"));
        new Folder(desk.Folder.Root).Trash("图/杯.png", date: DateTimeOffset.Now.AddMinutes(-1));
        var all = await desk.Library.Binned();
        Assert.Equal(["秋茶二两", "茶", "杯.png"], all.Select(one => one.Name));
        Assert.Equal(["", "", "图"], all.Select(one => one.Folder));
        await desk.Library.Restore(all[1]);
        Assert.Equal("春茶", desk.Folder.Text("茶.md"));
        Assert.Equal([all[0], all[2]], await desk.Library.Binned());
        await Refuses(() => desk.Library.Restore(all[1]));

        await desk.Library.SetReadOnly(desk.Place, true);
        Assert.Empty(await desk.Library.Binned());
        await desk.Library.EmptyBin();
        await desk.Library.SetReadOnly(desk.Place, false);
        Assert.Equal(2, (await desk.Library.Binned()).Count);
        File.SetAttributes(desk.Folder.File($".markio/回收站/{all[0].Date.UtcDateTime:yyyyMMdd-HHmmss}/茶.md"), FileAttributes.ReadOnly);
        await desk.Library.EmptyBin();
        Assert.Empty(await desk.Library.Binned());
        Assert.Equal(KeyValuePair.Create("茶.md", "春茶"), Assert.Single(desk.Folder.All()));
        await desk.Library.EmptyBin();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task 合不上的两份选一份(bool keepCopy)
    {
        var name = $"喝的/{Clash.Name("喝的/茶.md", "书房", DateTimeOffset.Now)}.md";
        var desk = await Desk(("喝的/茶.md", "对面的"), (name, "这边的"));
        var (copy, original) = (await desk.Card(name), await desk.Card("喝的/茶.md"));
        Assert.Equal(original.Id, copy.Original);
        Assert.Null(original.Original);
        await desk.Library.Settle(copy.Id, keepCopy);
        Assert.Equal(KeyValuePair.Create("喝的/茶.md", keepCopy ? "这边的" : "对面的"), Assert.Single(desk.Folder.All()));
        Assert.Equal(original.Id, Assert.Single(await desk.Library.Docs()).Id);
        Assert.Single(await desk.Library.Trashed(desk.Place));
    }

    [Fact]
    public async Task 只看不改的不让写()
    {
        var desk = await Desk(("茶.md", "春茶"));
        var (library, id) = (desk.Library, await desk.Id("茶.md"));
        await library.SetReadOnly(desk.Place, true);
        var version = (await library.Open(id)).Version;
        foreach (var work in (Func<Task>[])
            [() => library.Save(id, "改", version), () => library.Trash(id), () => library.Move(id, "酒.md"), () => library.Create(desk.Place, "", "新", ""), () => library.Attach([1], "图.png", "", desk.Place)])
        {
            Assert.Equal(TroubleCode.ReadOnly, (await Refuses(work)).Code);
        }
        Assert.Equal(KeyValuePair.Create("茶.md", "春茶"), Assert.Single(desk.Folder.All()));
        await library.SetReadOnly(desk.Place, false);
        await desk.Edit("茶.md", "秋茶");
    }

    [Fact]
    public async Task 附件放进去读出来()
    {
        var desk = await Desk(("笔记/茶.md", "![](附件/图.png)"));
        var (library, id) = (desk.Library, await desk.Id("笔记/茶.md"));
        byte[] bytes = [0, 1, 2, 255];
        Assert.Equal("笔记/附件/图.png", await library.Attach(bytes, "图.png", "笔记/附件", desk.Place));
        Assert.Equal("笔记/附件/图 2.png", await library.Attach(bytes, "图.png", "笔记/附件", desk.Place));
        Assert.Equal("笔记/附件/图.png", await library.Locate("附件/图.png", id));
        Assert.Equal("笔记/附件/图 2.png", await library.Locate("图 2.png", id));
        Assert.Null(await library.Locate("没有.png", id));
        await library.Write([9], "笔记/附件/图.png", desk.Place);
        Assert.Equal([9], await library.Read("笔记/附件/图.png", desk.Place));
        Assert.Equal(["笔记/茶.md"], await desk.All());
        await Refuses(() => library.Read("../外面.txt", desk.Place));
        await Refuses(() => library.Write(bytes, ".markio/x", desk.Place));
    }
}
