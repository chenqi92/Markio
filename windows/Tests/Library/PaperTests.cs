using Markio.Text;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>文档以外的文字文件，直接打开的文件，编码和换行。</summary>
public class PaperTests : LibraryBench
{
    private static async Task<string> Written(Task<SaveResult> saving) => Assert.IsType<SaveResult.Written>(await saving).Version;

    private static byte[] Raw(Scratch folder, string path) => File.ReadAllBytes(folder.File(path));

    [Fact]
    public async Task 打开改存有以前的版本不进书架()
    {
        var desk = await Desk(("配置/config.yaml", "port: 80\n"), ("茶.md", "春茶\n"));
        var opened = await desk.Library.Open("配置/config.yaml", desk.Place);
        Assert.Equal(("port: 80\n", "config.yaml", "配置/config.yaml", false, false), (opened.Text, opened.Card.Name, opened.Card.Path, opened.Card.IsDoc, opened.Card.IsLoose));
        var version = await Written(desk.Library.Save(opened.Card.Id, "port: 81\n", opened.Version));
        Assert.Equal("port: 81\n", desk.Folder.Text("配置/config.yaml"));
        Assert.Equal(["port: 80\n"], (await desk.Library.History(opened.Card.Id)).Select(old => old.Text));
        await desk.Library.Refresh(desk.Place);
        var again = await desk.Library.Open("配置/config.yaml", desk.Place);
        Assert.Equal((opened.Card.Id, version), (again.Card.Id, again.Version));
        Assert.Equal(["茶.md"], await desk.All());
        Assert.Empty(await desk.Search("port"));
        Assert.Equal(desk.Folder.File("配置/config.yaml"), await desk.Library.FileOf(opened.Card.Id));
        // 关掉应用、目录丢了，都还是同一个。
        await desk.Library.DisposeAsync();
        File.Delete(desk.Home.File("库/catalog.sqlite"));
        Assert.Equal(opened.Card.Id, (await Library(desk.Home).Open("配置/config.yaml", desk.Place)).Card.Id);
    }

    [Fact]
    public async Task 文档从路径打开还是那一篇()
    {
        var desk = await Desk(("茶/绿茶.md", "嫩\n"));
        Assert.Equal(await desk.Id("茶/绿茶.md"), (await desk.Library.Open("茶/绿茶.md", desk.Place)).Card.Id);
        // 刚冒出来还没看到的也行。
        desk.Folder.Put("白\n", "茶/白茶.md");
        var fresh = await desk.Library.Open("茶/白茶.md", desk.Place);
        Assert.Equal(("白\n", true), (fresh.Text, fresh.Card.IsDoc));
        await desk.Library.Refresh(desk.Place);
        Assert.Equal(fresh.Card.Id, await desk.Id("茶/白茶.md"));
        Assert.Equal("“红茶.md”不在了", (await Refuses(() => desk.Library.Open("茶/红茶.md", desk.Place))).Message);
    }

    [Fact]
    public async Task 不是文字的和太大的不硬开()
    {
        var desk = await Desk();
        desk.Folder.Put([0, 1, 2, 3], "一.bin");
        desk.Folder.Put([0x61, 0xFF, 0x62], "二.txt");
        await using (var big = File.Create(desk.Folder.File("三.log"))) big.SetLength(100L * 1024 * 1024 + 1);
        Assert.Equal("“一.bin”不是文字文件", (await Refuses(() => desk.Library.Open("一.bin", desk.Place))).Message);
        Assert.Equal("“二.txt”认不出是什么编码，硬打开会写坏", (await Refuses(() => desk.Library.Open("二.txt", desk.Place))).Message);
        Assert.Equal(TroubleCode.TooLarge, (await Refuses(() => desk.Library.Open("三.log", desk.Place))).Code);
        var away = Scratch();
        File.Move(desk.Folder.File("三.log"), away.File("三.log"));
        Assert.Equal(TroubleCode.TooLarge, (await Refuses(() => desk.Library.OpenFile(away.File("三.log")))).Code);
    }

    [Fact]
    public async Task 别处改过不盖掉还会说一声()
    {
        var desk = await Desk(("a.txt", "一\n"));
        var (opened, heard) = (await desk.Library.Open("a.txt", desk.Place), Listen(desk.Library));
        desk.Folder.Put("别处写的\n", "a.txt");
        await desk.Library.Refresh(desk.Place);
        await Handy.Until(() => Task.FromResult(heard(new LibraryEvent.Incoming(opened.Card.Id))), "说一声");
        Assert.Equal(new SaveResult.ChangedOnDisk("别处写的\n", Digest.Version("别处写的\n".Bytes())), await desk.Library.Save(opened.Card.Id, "我写的\n", opened.Version));
        Assert.Equal("别处写的\n", desk.Folder.Text("a.txt"));
        // 合不上的另一份也还是文字文件，认得出是从哪里分出来的。
        var copy = await desk.Library.SetAside(opened.Card.Id, "别处写的\n");
        Assert.Equal((opened.Card.Id, false), (copy.Original!.Value, copy.IsDoc));
        Assert.EndsWith(".txt", copy.Path);
    }

    [Fact]
    public async Task 底稿留得住()
    {
        var desk = await Desk(("a.txt", "一\n"));
        var opened = await desk.Library.Open("a.txt", desk.Place);
        var one = Rescue.Of(opened.Card, "没存进去的\n", opened.Text, opened.Version);
        await desk.Library.Keep(one);
        await desk.Library.DisposeAsync();
        var again = Library(desk.Home);
        Assert.Equal("没存进去的\n", (await again.Open("a.txt", desk.Place)).Rescue?.Text);
        // 另写一份还是文字文件。
        Assert.Equal("a 2.txt", (await again.Rebuild(one, desk.Place)).Path);
        Assert.Equal("没存进去的\n", desk.Folder.Text("a 2.txt"));
    }

    [Fact]
    public async Task 正写着的被删了再写回来扔掉的不写回来()
    {
        var desk = await Desk(("a.txt", "一\n"), ("b.txt", "二\n"));
        var (a, b) = (await desk.Library.Open("a.txt", desk.Place), await desk.Library.Open("b.txt", desk.Place));
        File.Delete(desk.Folder.File("a.txt"));
        await Written(desk.Library.Save(a.Card.Id, "一改\n", a.Version));
        Assert.Equal("一改\n", desk.Folder.Text("a.txt"));
        Assert.Equal(a.Card.Id, (await desk.Library.Open("a.txt", desk.Place)).Card.Id);
        await desk.Library.Trash(b.Card.Id);
        await Written(desk.Library.Save(b.Card.Id, "二改\n", b.Version));
        Assert.Null(desk.Folder.Text("b.txt"));
        Assert.Equal(2, (await desk.Library.Binned()).Count(one => one.Path == "b.txt"));
    }

    [Fact]
    public async Task 改名挪走引用跟着变历史还在()
    {
        var desk = await Desk(("茶/数据.csv", "a,b\n"), ("茶/绿茶.md", "[表](数据.csv)、![](图/叶.png)\n"), ("水.md", "[表](茶/数据.csv)\n"));
        desk.Folder.Put([1], "茶/图/叶.png");
        await desk.Library.Refresh(desk.Place);
        var opened = await desk.Library.Open("茶/数据.csv", desk.Place);
        await desk.Library.Save(opened.Card.Id, "a,c\n", opened.Version);
        Assert.Equal(new Moved("表/价格.csv", 2), await desk.Library.Move("茶/数据.csv", "表/价格.csv", desk.Place));
        Assert.Equal(("[表](../表/价格.csv)、![](图/叶.png)\n", "[表](表/价格.csv)\n"), (desk.Folder.Text("茶/绿茶.md"), desk.Folder.Text("水.md")));
        var again = await desk.Library.Open("表/价格.csv", desk.Place);
        Assert.Equal((opened.Card.Id, "a,c\n"), (again.Card.Id, again.Text));
        Assert.Equal(["a,b\n"], (await desk.Library.History(opened.Card.Id)).Select(old => old.Text));
        // 没有编号的图片也一样。名字里不能用的字照样换掉，扩展名写什么是什么。
        var picture = await desk.Library.Move("茶/图/叶.png", "茶/图/嫩?叶.png", desk.Place);
        Assert.Equal(new Moved("茶/图/嫩 叶.png", 1), picture);
        Assert.True(File.Exists(desk.Folder.File(picture.Path)) && !File.Exists(desk.Folder.File("茶/图/叶.png")));
        Assert.Equal(TroubleCode.Exists, (await Refuses(() => desk.Library.Move(picture.Path, "表/价格.csv", desk.Place))).Code);
        await Refuses(() => desk.Library.Move("没有.png", "有.png", desk.Place));
    }

    [Fact]
    public async Task 改成文档就进书架编号不变()
    {
        var desk = await Desk(("记.txt", "# 茶\n\n春茶\n"));
        var opened = await desk.Library.Open("记.txt", desk.Place);
        await desk.Library.Save(opened.Card.Id, "# 茶\n\n绿茶\n", opened.Version);
        await desk.Library.Move("记.txt", "记.md", desk.Place);
        for (var turn = 0; turn < 2; turn++)
        {
            Assert.Equal(opened.Card.Id, await desk.Id("记.md"));
            Assert.Single(await desk.Search("绿茶"));
            Assert.Single(await desk.Library.History(opened.Card.Id));
            await desk.Library.Refresh(desk.Place);
        }
    }

    [Fact]
    public async Task 在别处改了名也还是它()
    {
        var desk = await Desk(("a.txt", "一\n"));
        var opened = await desk.Library.Open("a.txt", desk.Place);
        File.Move(desk.Folder.File("a.txt"), desk.Folder.File("b.txt"));
        await desk.Library.Refresh(desk.Place);
        Assert.Equal(opened.Card.Id, (await desk.Library.Open("b.txt", desk.Place)).Card.Id);
        Assert.Equal("b.txt", (await desk.Library.Open(opened.Card.Id)).Card.Path);
        // 改成了文档，进书架的也还是它。
        File.Move(desk.Folder.File("b.txt"), desk.Folder.File("b.md"));
        await desk.Library.Refresh(desk.Place);
        Assert.Equal(opened.Card.Id, await desk.Id("b.md"));
    }

    [Fact]
    public async Task 再来一份()
    {
        var desk = await Desk(("茶/绿茶.md", "嫩\n"), ("a.tar.gz", "z"));
        Assert.Equal("茶/绿茶 2.md", await desk.Library.Duplicate("茶/绿茶.md", desk.Place));
        Assert.Equal("茶/绿茶 3.md", await desk.Library.Duplicate("茶/绿茶.md", desk.Place));
        var copy = await desk.Library.Duplicate("a.tar.gz", desk.Place);
        Assert.Equal(("z", "嫩\n"), (desk.Folder.Text(copy), desk.Folder.Text("茶/绿茶 3.md")));
        Assert.Equal(3, (await desk.Library.Docs()).DistinctBy(card => card.Id).Count());
        Assert.Equal(FileKind.Other, (await desk.Library.Tree(desk.Place)).Node(copy)?.Kind);
    }

    [Fact]
    public async Task 扔掉的附件还原得回来()
    {
        var desk = await Desk(("a.csv", "1\n"));
        var opened = await desk.Library.Open("a.csv", desk.Place);
        await desk.Library.Trash("a.csv", desk.Place);
        Assert.Null(desk.Folder.Text("a.csv"));
        await desk.Library.Restore(Assert.Single(await desk.Library.Binned()));
        Assert.Equal(opened.Card.Id, (await desk.Library.Open("a.csv", desk.Place)).Card.Id);
        await Refuses(() => desk.Library.Trash("没有.csv", desk.Place));
    }

    // 文字文件怎么同步

    private async Task<(FileLibrary Library, PlaceId Place, FakeDav Server)> Far(params (string Path, string Text)[] files)
    {
        var server = new FakeDav();
        foreach (var (path, text) in files) server.Put(text, path);
        var library = Library(Scratch(), transport: server);
        var place = (await library.AddRemote("家里", new Origin.WebDav(FakeDav.Address, "小陈"), "密码")).Id;
        await library.Refresh(place);
        return (library, place, server);
    }

    [Fact]
    public async Task 改过的传出去改名也跟着()
    {
        var (library, place, server) = await Far(("config.yaml", "port: 80\n"), ("茶.md", "[配置](config.yaml)\n"));
        var opened = await library.Open("config.yaml", place);
        var version = await Written(library.Save(opened.Card.Id, "port: 81\n", opened.Version));
        await library.Refresh(place);
        Assert.Equal("port: 81\n", server.All["config.yaml"]);
        // 传完接着存，一个字节一样长的也传得出去。
        await library.Save(opened.Card.Id, "port: 82\n", version);
        await library.Move("config.yaml", "配置/主.yaml", place);
        await library.Refresh(place);
        Handy.Same(new Dictionary<string, string> { ["配置/主.yaml"] = "port: 82\n", ["茶.md"] = "[配置](配置/主.yaml)\n" }, server.All);
        Assert.Equal((null, 0), ((await library.Status(place)).Trouble, await library.Unsent(place)));
    }

    [Fact]
    public async Task 对面改了会知道旧的留着()
    {
        var (library, place, server) = await Far(("config.yaml", "port: 80\n"));
        var (opened, heard) = (await library.Open("config.yaml", place), Listen(library));
        server.Put("port: 90\n", "config.yaml");
        await library.Refresh(place);
        await Handy.Until(() => Task.FromResult(heard(new LibraryEvent.Incoming(opened.Card.Id))), "说一声");
        Assert.Equal("port: 90\n", (await library.Open(opened.Card.Id)).Text);
        Assert.Equal(["port: 80\n"], (await library.History(opened.Card.Id)).Select(old => old.Text));
    }

    [Fact]
    public async Task 里面一层整个改名扔掉不用问()
    {
        var files = Enumerable.Range(0, 12).Select(at => ($"茶/云南/{at}.md", $"第 {at} 篇\n")).Append(("茶/云南/表.csv", "a\n")).ToArray();
        var (library, place, server) = await Far(files);
        await library.MoveFolder("茶/云南", "茶/滇", place);
        await library.Refresh(place);
        Assert.Equal(files.Select(one => one.Item1.Replace("云南", "滇")).Order(StringComparer.Ordinal), server.All.Keys.Order(StringComparer.Ordinal));
        Assert.Empty((await library.Status(place)).Held);
        await library.TrashFolder("茶/滇", place);
        await library.Refresh(place);
        Assert.Empty(server.All);
        Assert.Empty((await library.Status(place)).Held);
    }

    // 编码和换行

    private static readonly byte[] Gb = [0xC4, 0xE3, 0xBA, 0xC3, 0x0D, 0x0A, 0xB2, 0xE8, 0xD2, 0xB6, 0x0D, 0x0A];

    [Fact]
    public async Task 原来是什么存回去还是什么()
    {
        var desk = await Desk();
        desk.Folder.Put(Gb, "旧.txt");
        desk.Folder.Put("一\r\n二\n三\r四", "混.txt");
        var old = await desk.Library.Open("旧.txt", desk.Place);
        Assert.Equal(("你好\r\n茶叶\r\n", new Coding(TextEncoding.Gb18030, Newline.CrLf)), (old.Text, old.Coding));
        await Written(desk.Library.Save(old.Card.Id, "好\r\n茶叶\r\n", old.Version));
        Assert.Equal(Gb[2..], Raw(desk.Folder, "旧.txt"));
        var mixed = await desk.Library.Open("混.txt", desk.Place);
        Assert.Equal(new Coding(TextEncoding.Utf8, Newline.Mixed), mixed.Coding);
        await Written(desk.Library.Save(mixed.Card.Id, mixed.Text + "五\r\n", mixed.Version, mixed.Coding));
        Assert.Equal("一\r\n二\n三\r四五\r\n", desk.Folder.Text("混.txt"));
    }

    [Fact]
    public async Task 改存成别的编码和换行()
    {
        var desk = await Desk(("a.txt", "你好\n茶\n"));
        var opened = await desk.Library.Open("a.txt", desk.Place);
        foreach (var (coding, bytes) in ((Coding, byte[])[])
        [
            (new Coding(TextEncoding.Utf8Bom, Newline.CrLf), [0xEF, 0xBB, 0xBF, .. "你好\r\n茶\r\n"u8]),
            (new Coding(TextEncoding.Utf16Le), [0xFF, 0xFE, 0x60, 0x4F, 0x7D, 0x59, 0x0A, 0, 0x36, 0x83, 0x0A, 0]),
            (new Coding(TextEncoding.Utf16Be), [0xFE, 0xFF, 0x4F, 0x60, 0x59, 0x7D, 0, 0x0A, 0x83, 0x36, 0, 0x0A]),
            (new Coding(TextEncoding.Gb18030, Newline.CrLf), [0xC4, 0xE3, 0xBA, 0xC3, 0x0D, 0x0A, 0xB2, 0xE8, 0x0D, 0x0A]),
            (new Coding(), [.. "你好\n茶\n"u8]),
        ])
        {
            await Written(desk.Library.Save(opened.Card.Id, opened.Text, opened.Version, coding));
            Assert.Equal(bytes, Raw(desk.Folder, "a.txt"));
            opened = await desk.Library.Open(opened.Card.Id);
            Assert.Equal((coding, "你好\n茶\n"), (opened.Coding, new Coding().Unify(opened.Text)));
        }
    }

    [Fact]
    public async Task 存不下的字说得出是哪个_文件不动()
    {
        var desk = await Desk();
        desk.Folder.Put(Gb, "旧.txt");
        var old = await desk.Library.Open("旧.txt", desk.Place);
        // 这个字 GB18030 里没有。
        var trouble = await Refuses(() => desk.Library.Save(old.Card.Id, "茶\n第二行\uE5E5\n", old.Version, old.Coding));
        Assert.Equal((TroubleCode.Unencodable, "第 2 行的“\uE5E5”存不进 GB18030，改存成 UTF-8 就行"), (trouble.Code, trouble.Message));
        Assert.Equal(Gb, Raw(desk.Folder, "旧.txt"));
        Assert.Empty(await desk.Library.History(old.Card.Id));
    }

    [Fact]
    public async Task 认错了的换一种重新读()
    {
        var desk = await Desk();
        // 没有标记的 UTF-16，自己认不出来。
        desk.Folder.Put([0x36, 0x83], "短.txt");
        await Refuses(() => desk.Library.Open("短.txt", desk.Place));
        var opened = await desk.Library.Open("短.txt", desk.Place, TextEncoding.Utf16Le);
        Assert.Equal(("茶", new Coding(TextEncoding.Utf16Le)), (opened.Text, opened.Coding));
        // 照它读的，存回去也照它，补上标记以后自己就认得了。
        Assert.Equal("茶", (await desk.Library.Open(opened.Card.Id)).Text);
        await Written(desk.Library.Save(opened.Card.Id, "茶茶", opened.Version));
        Assert.Equal([0xFF, 0xFE, 0x36, 0x83, 0x36, 0x83], Raw(desk.Folder, "短.txt"));
        Assert.Equal("茶茶", (await desk.Library.Open(opened.Card.Id)).Text);
        // 生僻字太少，自己认不出是 GB18030 的，存过以后也还照它读。
        desk.Folder.Put([0x81, 0x40], "僻.txt");
        await Refuses(() => desk.Library.Open("僻.txt", desk.Place));
        var odd = await desk.Library.Open("僻.txt", desk.Place, TextEncoding.Gb18030);
        Assert.Equal("丂", odd.Text);
        await Written(desk.Library.Save(odd.Card.Id, "丂丂", odd.Version));
        Assert.Equal("丂丂", (await desk.Library.Open(odd.Card.Id)).Text);
        Assert.Equal([0x81, 0x40, 0x81, 0x40], Raw(desk.Folder, "僻.txt"));
        // 照这种编码读不通的不硬来。
        Assert.Equal("“短.txt”照 UTF-8 读不通", (await Refuses(() => desk.Library.Reopen(opened.Card.Id, TextEncoding.Utf8))).Message);
        desk.Folder.Put("ab", "c.txt");
        var ascii = (await desk.Library.Open("c.txt", desk.Place)).Card.Id;
        Assert.Equal("扡", (await desk.Library.Reopen(ascii, TextEncoding.Utf16Le)).Text);
        Assert.Equal("ab", (await desk.Library.Reopen(ascii, TextEncoding.Utf8)).Text);
    }

    [Fact]
    public void 换行只在人选了才统一()
    {
        Assert.Equal("一\n二\n三\n四", new Coding().Unify("一\r\n二\r三\n四"));
        Assert.Equal("一\r\n二\r\n三\r\n\r\n四\r\n", new Coding(Newline: Newline.CrLf).Unify("一\r\n二\r三\n\n四\r"));
        Assert.Equal("一\r\n二\r三\n四", new Coding(Newline: Newline.Mixed).Unify("一\r\n二\r三\n四"));
    }

    // 直接打开的

    [Fact]
    public async Task 直接打开的改存留旧_旁边什么也不留()
    {
        var (home, away) = (Scratch(), Scratch());
        away.Put(Gb, "旧.txt");
        away.Put("旁边的\n", "别的.md");
        var library = Library(home);
        var card = await library.OpenFile(away.File("旧.txt"));
        Assert.Equal((true, "旧.txt", false), (card.IsLoose, card.Name, card.IsDoc));
        var opened = await library.Open(card.Id);
        Assert.Equal(new Coding(TextEncoding.Gb18030, Newline.CrLf), opened.Coding);
        await Written(library.Save(card.Id, opened.Text, opened.Version, new Coding()));
        Assert.Equal("你好\n茶叶\n", away.Text("旧.txt"));
        Assert.Equal(["你好\r\n茶叶\r\n"], (await library.History(card.Id)).Select(old => old.Text));
        Assert.Empty(await library.Docs());
        Assert.Equal(["别的.md", "旧.txt"], Directory.EnumerateFileSystemEntries(away.Root).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        // 再开一次还是它，关了应用再开也是。
        Assert.Equal(card.Id, (await library.OpenFile(away.File("旧.txt"))).Id);
        await library.DisposeAsync();
        library = Library(home);
        Assert.Equal("你好\n茶叶\n", (await library.Open(card.Id)).Text);
        Assert.Equal(card.Id, (await library.OpenFile(away.File("旧.txt"))).Id);
    }

    [Fact]
    public async Task 直接打开的别处改过不盖掉_挪走了写回原处()
    {
        var (library, away) = (Library(Scratch()), Scratch());
        away.Put("# 茶\n", "a.md");
        var (card, heard) = (await library.OpenFile(away.File("a.md")), Listen(library));
        Assert.Equal("茶", card.Name);
        var opened = await library.Open(card.Id);
        away.Put("# 酒\n", "a.md");
        await library.LookAgain();
        await Handy.Until(() => Task.FromResult(heard(new LibraryEvent.Incoming(card.Id))), "说一声");
        var changed = Assert.IsType<SaveResult.ChangedOnDisk>(await library.Save(card.Id, "# 水\n", opened.Version));
        Assert.Equal(("# 酒\n", "# 酒\n"), (changed.Text, away.Text("a.md")));
        File.Delete(away.File("a.md"));
        await Written(library.Save(card.Id, "# 水\n", changed.Version));
        Assert.Equal("# 水\n", away.Text("a.md"));
        // 合不上的另一份留在以前的版本里。
        Assert.Equal(card.Id, (await library.SetAside(card.Id, "# 别处\n")).Id);
        Assert.Contains("# 别处\n", (await library.History(card.Id)).Select(old => old.Text));
        Assert.Equal(["a.md"], away.All().Keys);
    }

    [Fact]
    public async Task 库里的从外面打开还是那一篇()
    {
        var desk = await Desk(("茶/绿茶.md", "嫩\n"), ("a.txt", "一\n"));
        Assert.Equal(await desk.Id("茶/绿茶.md"), (await desk.Library.OpenFile(desk.Folder.File("茶/绿茶.md"))).Id);
        Assert.Equal(await desk.Library.Find(desk.Folder.File("a.txt")), (await desk.Library.OpenFile(desk.Folder.File("a.txt"))).Id);
        Assert.Null(await desk.Library.Find(desk.Folder.File("没有.md")));
        // 先单独打开过，后来那个文件夹才加进来的，也只有一篇在书架上。
        var away = Scratch();
        away.Put("外\n", "外.md");
        Assert.Null(await desk.Library.Find(away.File("外.md")));
        Assert.True((await desk.Library.OpenFile(away.File("外.md"))).IsLoose);
        await desk.Library.Refresh((await desk.Library.AddFolder(away.Root)).Id);
        Assert.False((await desk.Library.OpenFile(away.File("外.md"))).IsLoose);
    }

    [Fact]
    public async Task 抄进来和另存()
    {
        var (desk, away) = (await Desk(("外.md", "占着\n")), Scratch());
        away.Put("外\n", "外.md");
        away.Put(Gb, "旧.txt");
        Assert.Equal("茶/外.md", (await desk.Library.Bring(away.File("外.md"), desk.Place, "茶")).Path);
        Assert.Equal("外 2.md", (await desk.Library.Bring(away.File("外.md"), desk.Place, "")).Path);
        Assert.Equal("旧.txt", (await desk.Library.Bring(away.File("旧.txt"), desk.Place, "")).Path);
        Assert.Equal(Gb, Raw(desk.Folder, "旧.txt"));
        Assert.Equal("外\n", away.Text("外.md"));

        var saved = await desk.Library.SaveAs("你好\n", new Coding(TextEncoding.Gb18030, Newline.CrLf), away.File("新.txt"));
        Assert.Equal(("新.txt", true), (saved.File, saved.IsLoose));
        Assert.Equal(Gb[..6], Raw(away, "新.txt"));
        // 重名的不动，说好了换才换。
        Assert.Equal(TroubleCode.Exists, (await Refuses(() => desk.Library.SaveAs("盖掉\n", new Coding(), away.File("外.md")))).Code);
        Assert.Equal("外\n", away.Text("外.md"));
        await desk.Library.SaveAs("盖掉\n", new Coding(), away.File("外.md"), isReplacing: true);
        Assert.Equal("盖掉\n", away.Text("外.md"));
        // 存到库里的，就是库里的一篇。
        Assert.Equal((desk.Place, "茶/新.md"), (await desk.Library.SaveAs("新的\n", new Coding(), desk.Folder.File("茶/新.md"))) is var card ? (card.Place, card.Path) : default);
        // 有字存不下，一个字节也不写。
        Assert.Equal(TroubleCode.Unencodable, (await Refuses(() => desk.Library.SaveAs("\uE5E5", new Coding(TextEncoding.Gb18030), away.File("坏.txt")))).Code);
        Assert.False(File.Exists(away.File("坏.txt")));
    }

    /// <summary>认不出编码的，人说是什么就照什么读，以后存也照它。</summary>
    [Fact]
    public async Task 直接打开的也能说照什么编码读()
    {
        var (library, away) = (Library(Scratch()), Scratch());
        away.Put([0x81, 0x40], "僻.txt");
        Assert.Equal(TroubleCode.Unreadable, (await Refuses(() => library.OpenFile(away.File("僻.txt")))).Code);
        var opened = await library.Open((await library.OpenFile(away.File("僻.txt"), TextEncoding.Gb18030)).Id);
        Assert.Equal("丂", opened.Text);
        await Written(library.Save(opened.Card.Id, "丂丂", opened.Version));
        Assert.Equal([0x81, 0x40, 0x81, 0x40], Raw(away, "僻.txt"));
    }
}
