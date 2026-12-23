using Xunit;

namespace Markio.Tests.Library;

/// <summary>来源：加进来、断开、搬家、名单坏了。</summary>
public class PlaceTests : LibraryBench
{
    [Fact]
    public async Task 重新打开应用还是那些编号()
    {
        var desk = await Desk(("茶.md", "春茶"), ("喝的/酒.md", "黄酒"));
        var before = await desk.Library.Docs();
        await desk.Library.DisposeAsync();
        var again = Library(desk.Home);
        Assert.Equal(before, await again.Docs());
        Assert.Equal(["资料"], (await again.Places()).Select(place => place.Name));
        await again.DisposeAsync();
        // 目录整个丢了，从位置算出来的还是一样。
        foreach (var file in Directory.GetFiles(desk.Home.File("库"), "*.sqlite*")) File.Delete(file);
        var fresh = Library(desk.Home);
        await fresh.Refresh(desk.Place);
        Assert.Equal(before.Select(card => card.Id).Order(), (await fresh.Docs()).Select(card => card.Id).Order());
    }

    [Fact]
    public async Task 断开以后文件都在再连上接着用()
    {
        var library = Library(Scratch());
        var place = await library.AddOwn("随手记");
        var card = await library.Create(place.Id, "", "茶", "春茶");
        var folder = await library.Location(place.Id);
        await library.Remove(place.Id);
        Assert.Empty(await library.Places());
        Assert.Empty(await library.Docs());
        Assert.Empty(await library.Search("春茶"));
        Assert.Equal("春茶", await File.ReadAllTextAsync(Path.Combine(folder, "茶.md")));
        Assert.Equal(TroubleCode.NotFound, (await Refuses(() => library.Location(place.Id))).Code);
        var again = await library.AddOwn("随手记");
        await library.Refresh(again.Id);
        Assert.Equal(card.Id, Assert.Single(await library.Docs()).Id);
    }

    [Fact]
    public async Task 来源名单坏了从文件夹找回来()
    {
        var home = Scratch();
        var first = Library(home);
        var place = await first.AddOwn("随手记");
        await first.Create(place.Id, "", "茶", "春茶");
        await first.DisposeAsync();
        home.Put("不是应用建的", "文稿/用户自己的/甲.md");
        home.Put("{坏了", "库/places.json");
        var second = Library(home);
        var found = Assert.Single(await second.Places());
        Assert.Equal((place.Id, "随手记"), (found.Id, found.Name));
        Assert.Equal("茶.md", Assert.Single(await second.Docs()).Path);
        // 坏的那份挪到一边，没有扔。
        Assert.Contains(Directory.GetFiles(home.File("库")), file => Path.GetFileName(file).StartsWith("places.坏的"));
    }

    [Fact]
    public async Task 自己建的来源就在看得见的地方()
    {
        var home = Scratch();
        home.Put("用户自己放的", "文稿/随手记/别动.md");
        var library = Library(home);
        foreach (var (name, want) in ((string, string)[])
            [("随手记", "随手记 2"), ("随手记", "随手记 3"), ("工作/2026: v1.2?", "工作 2026 v1.2"), ("工作/2026: v1.2?", "工作 2026 v1.2 2"), ("..", "资料"), ("aux", "aux_")])
        {
            Assert.Equal(want, Path.GetFileName(await library.Location((await library.AddOwn(name)).Id)));
        }
        Assert.Equal(["随手记", "随手记", "工作/2026: v1.2?", "工作/2026: v1.2?", "..", "aux"], (await library.Places()).Select(place => place.Name));
        Assert.Equal("用户自己放的", home.Text("文稿/随手记/别动.md"));
        Assert.Equal(TroubleCode.InvalidName, (await Refuses(() => library.AddOwn("  "))).Code);
    }

    [Fact]
    public async Task 整个挪到别处再打开什么都在()
    {
        var (old, now, server, secrets) = (Scratch(), Scratch(), new FakeDav(), new Secrets());
        server.Put("黄酒", "酒.md");
        var first = Library(old, secrets, server);
        var own = (await first.AddOwn("随手记")).Id;
        var far = (await first.AddRemote("家里", new Origin.WebDav(FakeDav.Address, "小陈"), "密码")).Id;
        var tea = await first.Create(own, "喝的", "茶", "春茶");
        await Markio.Tests.Library.Desk.Edit(first, tea.Id, "秋茶");
        await first.Trash((await first.Create(own, "", "扔", "不要了")).Id);
        foreach (var place in (PlaceId[])[own, far]) await first.Refresh(place);
        var (places, docs) = (await first.Places(), await first.Docs());
        await first.DisposeAsync();

        // 名单里没有记下挪之前的位置。
        var files = Directory.GetFiles(old.Root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 });
        Assert.Contains(old.File("库/places.json"), files);
        foreach (var file in files) Assert.Equal(-1, File.ReadAllBytes(file).AsSpan().IndexOf(Path.GetFileName(old.Root).Bytes()));
        foreach (var name in (string[])["库", "文稿"]) Directory.Move(old.File(name), now.File(name));

        var second = Library(now, secrets, server);
        Assert.Equal(places, await second.Places());
        Assert.Equal(docs, await second.Docs());
        Assert.Equal(tea.Id, Assert.Single(await second.Search("秋茶")).Card.Id);
        Assert.Equal("秋茶", (await second.Open(tea.Id)).Text);
        Assert.Equal(["春茶"], (await second.History(tea.Id)).Select(one => one.Text));
        Assert.Equal(["扔.md"], (await second.Trashed(own)).Select(one => one.Path));
        Assert.StartsWith(now.Root, await second.Location(own));
        // 同步也接得上：没有把谁当成新的，也没有谁被当成删了。
        foreach (var place in (PlaceId[])[own, far]) await second.Refresh(place);
        Assert.Equal(docs.Select(card => card.Id), (await second.Docs()).Select(card => card.Id));
        Assert.Equal("黄酒", Assert.Single(server.All).Value);
        Assert.Equal("秋茶", now.Text("文稿/随手记/喝的/茶.md"));
        Assert.False(Directory.Exists(old.File("文稿")));
    }

    [Fact]
    public async Task 自己建的文件夹在外面改了名还认得()
    {
        var home = Scratch();
        var library = Library(home);
        var place = (await library.AddOwn("随手记")).Id;
        var card = await library.Create(place, "", "茶", "春茶");
        var version = (await library.Open(card.Id)).Version;
        // 开着的时候改。
        Directory.Move(home.File("文稿/随手记"), home.File("文稿/喝的"));
        Assert.IsType<SaveResult.Written>(await library.Save(card.Id, "春茶一两", version));
        Assert.Equal("春茶一两", home.Text("文稿/喝的/茶.md"));
        Assert.False(Directory.Exists(home.File("文稿/随手记")));
        Directory.Move(home.File("文稿/喝的"), home.File("文稿/茶酒"));
        Assert.Equal("春茶一两", (await library.Open(card.Id)).Text);
        await library.DisposeAsync();
        // 关着的时候改。
        Directory.Move(home.File("文稿/茶酒"), home.File("文稿/别的"));
        var again = Library(home);
        await again.Refresh(place);
        Assert.Equal(card.Id, Assert.Single(await again.Docs()).Id);
    }

    [Theory]
    [InlineData("catalog.sqlite")]
    [InlineData("history.sqlite")]
    public async Task 记账的坏了照样能写而且会换新的(string name)
    {
        var desk = await Desk(("茶.md", "春茶"));
        await desk.Edit("茶.md", "夏茶");
        var id = await desk.Id("茶.md");
        await desk.Library.DisposeAsync();
        desk.Home.Put([.. Enumerable.Repeat((byte)0x5a, 100_000)], $"库/{name}");
        var library = Library(desk.Home);
        await library.Refresh(desk.Place);
        Assert.Equal(id, Assert.Single(await library.Docs()).Id);
        foreach (var text in (string[])["秋茶", "冬茶"]) await Markio.Tests.Library.Desk.Edit(library, id, text);
        Assert.Equal("冬茶", desk.Folder.Text("茶.md"));
        Assert.Equal("秋茶", (await library.History(id))[0].Text);
        // 坏的那份挪到一边，没有扔。
        Assert.Contains(Directory.GetFiles(desk.Home.File("库")), file => Path.GetFileName(file).StartsWith($"{name}.坏的"));
    }

    [Fact]
    public async Task 关上以后什么都不占着()
    {
        var home = Scratch();
        var library = Library(home, pace: new() { Look = TimeSpan.FromMilliseconds(10) });
        await library.AddOwn("随手记");
        library.Start();
        await Handy.Until(async () => (await library.Places()).Count == 1);
        await library.DisposeAsync();
        await library.DisposeAsync();
        Assert.Contains("关上", (await Refuses(library.Places)).Message);
        if (!OperatingSystem.IsLinux()) return;
        // 打开着的文件里没有它的了，在 Windows 上就能挪、能删。
        var held = Directory.GetFiles("/proc/self/fd").Select(link => new FileInfo(link).LinkTarget ?? "").Where(target => target.StartsWith(home.Root));
        Assert.Empty(held);
    }

    [Fact]
    public async Task 同一个文件夹不加两次()
    {
        var desk = await Desk(("里面/茶.md", "春茶"));
        foreach (var path in (string[])[desk.Folder.Root, desk.Folder.Root + "/", desk.Folder.File("里面"), desk.Folder.File("里面/.."), Path.GetDirectoryName(desk.Folder.Root)!])
        {
            Assert.Equal(TroubleCode.Exists, (await Refuses(() => desk.Library.AddFolder(path))).Code);
        }
        Assert.Equal(TroubleCode.NotFound, (await Refuses(() => desk.Library.AddFolder(desk.Home.File("没有")))).Code);
        // 名字开头一样的不是里面。
        Directory.CreateDirectory(desk.Home.File("甲"));
        Directory.CreateDirectory(desk.Home.File("甲乙"));
        foreach (var name in (string[])["甲", "甲乙"]) Assert.Equal(name, (await desk.Library.AddFolder(desk.Home.File(name))).Name);
        // 断开再加，还是原来那一处。
        await desk.Library.Remove(desk.Place);
        Assert.Equal(desk.Place, (await desk.Library.AddFolder(desk.Folder.Root)).Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task 看着文件夹外面一变就知道(bool isWatching)
    {
        var (home, folder) = (Scratch(), Scratch());
        folder.Put("春茶", "茶.md");
        // 系统会说的，靠它说；不会说的，靠隔一会儿自己看。
        var look = isWatching ? TimeSpan.FromHours(1) : TimeSpan.FromMilliseconds(50);
        var library = Library(home, pace: new() { Look = look });
        var place = (await library.AddFolder(folder.Root)).Id;
        var heard = Listen(library);
        library.Start();
        await Handy.Until(() => Task.FromResult(heard(new LibraryEvent.Docs(place))), "列表");
        var id = Assert.Single(await library.Docs()).Id;
        folder.Put("春茶一两", "茶.md");
        await Handy.Until(() => Task.FromResult(heard(new LibraryEvent.Incoming(id))), "开着的那篇");
        Assert.Equal("春茶一两", (await library.Open(id)).Text);
        folder.Put("黄酒", "新的/酒.md");
        await Handy.Until(async () => (await library.Docs()).Count == 2, "新文件夹里的");
        await library.Stop();
    }
}
