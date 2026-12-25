using Markio.Tests.Text;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>一处来源自己的设置。旧版加一条忽略规则删过 5 篇：改了设置，两边的文件都不许动，重新管回来时合到一起。</summary>
public class HabitTests : HabitBench
{
    private static readonly Habits Plain = new();

    /// <summary>改来改去的几种，都把“茶”和“工作/旧”里的变成不管，或者换个方向。</summary>
    private static readonly (string Name, Habits Habits)[] Changes =
    [
        ("去掉一夹", Without("茶", "工作/旧")), ("只要一夹", Only("工作")), ("写明不要", new Habits { Ignored = "茶/\n/工作/旧/\n" }), ("按后缀不要", new Habits { Ignored = "*.md\n" }),
        ("只收", new Habits { Direction = Direction.Receive }), ("只发", new Habits { Direction = Direction.Send }), ("点开再取", new Habits { Attachments = Attaching.Asked }),
        ("几样一起", Only("工作") with { Direction = Direction.Send, Ignored = "旧/\n", Attachments = Attaching.Asked }),
    ];

    /// <summary>不管的：两边都一个字没动，哪一边都没有进回收站的。</summary>
    [Theory, Kinds(8)]
    public async Task 改了设置两边的文件都不动(int kind, int change)
    {
        var (server, one, two) = await Pair(kind);
        one.Habits = Changes[change].Habits;
        for (var turn = 0; turn < 3; turn++) await Settle(one);
        Handy.Same(Notes, server.All);
        Handy.Same(Notes, one.Disk.All());
        // 换回来也一样。
        one.Habits = Plain;
        for (var turn = 0; turn < 3; turn++) await Settle(one);
        await Settle(two);
        Handy.Same(Notes, server.All);
        Handy.Same(Notes, one.Disk.All());
        Handy.Same(Notes, two.Disk.All());
        Assert.Empty(one.Folder.Trashed());
        Assert.Empty(two.Folder.Trashed());
    }

    /// <summary>改设置的时候这边、那边都有还没同步的改动，还有一边删了、一边改了名：换过去、换回来，一个字都不丢，也没有哪一篇是因为改设置才删的。</summary>
    [Theory, Kinds(8)]
    public async Task 改设置的时候两边都有没同步的(int kind, int change)
    {
        var (server, one, two) = await Pair(kind);
        one.Put("茶/一.md", Notes["茶/一.md"] + "\n书房在茶里写的");
        one.Put("工作/旧/存.md", Notes["工作/旧/存.md"] + "\n书房在旧的里写的");
        one.Put("茶/新.md", "书房新写的\n");
        two.Put("茶/一.md", "手机在茶里写的\n\n" + Notes["茶/一.md"]);
        two.Put("茶/二.md", "手机改的二\n\n" + Notes["茶/二.md"]);
        two.Put("工作/会议.md", "手机改的会议\n\n" + Notes["工作/会议.md"]);
        two.Put("茶/别处新的.md", "手机新写的\n");
        await Settle(two);
        var (here, there) = (one.Disk.All(), server.All.ToDictionary(Paths.It));
        one.Habits = Changes[change].Habits;
        for (var turn = 0; turn < 2; turn++) await Settle(one);
        // 不管的那几个，两边都还是改设置那一刻的样子。
        foreach (var path in here.Keys.Union(there.Keys).Where(path => !one.Habits.Holds(path)))
        {
            Assert.Equal((path, here.GetValueOrDefault(path)), (path, one.Disk.All().GetValueOrDefault(path)));
            Assert.Equal((path, there.GetValueOrDefault(path)), (path, server.All.GetValueOrDefault(path)));
        }
        one.Habits = Plain;
        await Calm(one, two);
        Assert.Empty(one.Folder.Trashed());
        Handy.Same(server.All, one.Disk.All());
        Handy.Same(server.All, two.Disk.All());
        Holds(here.Values.Concat(there.Values), server.All);
        Assert.Contains("茶/新.md", server.All.Keys);
    }

    /// <summary>不管的地方，两边各改各的、各删各的：哪边都看不到另一边的，重新管回来才合。</summary>
    [Theory, Kinds]
    public async Task 不管的时候各改各的(int kind)
    {
        var (server, one, two) = await Pair(kind, Without("茶"));
        one.Put("茶/一.md", "书房自己的一\n");
        Delete(one, "茶/二.md");
        two.Put("茶/一.md", "手机自己的一\n");
        Delete(two, "茶/图/壶.png");
        two.Put("清单.md", "手机改的清单\n");
        await Settle(two);
        await Settle(one);
        Assert.Equal(("书房自己的一\n", "手机改的清单\n"), (one.Disk.Text("茶/一.md"), one.Disk.Text("清单.md")));
        Assert.Null(one.Disk.Text("茶/二.md"));
        Assert.Equal("手机自己的一\n", server.All["茶/一.md"]);
        Assert.True(server.All.ContainsKey("茶/二.md") && !server.All.ContainsKey("茶/图/壶.png"));
        one.Habits = Plain;
        await Calm(one, two);
        // 哪边有的都留着，两边各写的都在。
        Handy.Same(server.All, one.Disk.All());
        Holds(["书房自己的一", "手机自己的一", Notes["茶/二.md"], "壶"], server.All);
        Assert.Empty(one.Folder.Trashed());
    }

    /// <summary>问着“一大批不见了”的时候去掉那一夹：不再问，也不删；管回来是从还有的那一边补齐。没去掉的那几篇接着问。</summary>
    [Theory, Kinds]
    public async Task 问着一大批不见了的时候改设置(int kind)
    {
        var server = Server(kind);
        var (one, two) = (Own(new Rig(server)), Own(new Rig(server) { Name = "手机" }));
        for (var at = 0; at < 12; at++) two.Put($"{(at < 6 ? "甲" : "乙")}/{at}.md", Handy.Lines(at * 10, at * 10 + 4));
        await Settle(two);
        await Settle(one);
        var all = one.Disk.All();
        foreach (var path in all.Keys) Delete(two, path);
        await Settle(two);
        Assert.Equal(12, (await two.Sync(isApproving: true)).Held.Count);
        await Settle(two);
        Assert.Empty(server.All);
        Assert.Equal(12, (await one.Sync()).Held.Count);

        one.Habits = Without("甲");
        for (var turn = 0; turn < 3; turn++) Assert.Equal(Under(all, "乙").Keys.Order(Paths.Sorting), (await one.Sync()).Held);
        Handy.Same(all, one.Disk.All());
        Assert.Empty(server.All);
        one.Habits = Plain;
        // 管回来的那几篇，以前说好的已经忘了：对面没有，就传上去。还问着的不动。
        await one.Sync();
        Handy.Same(all, one.Disk.All());
        Handy.Same(Under(all, "甲"), server.All);
        Assert.Equal(6, (await one.Sync()).Held.Count);
        Assert.Empty(one.Folder.Trashed());
    }

    // 挪过边界

    /// <summary>本地挪到不管的地方：没改过的，对面也跟着过去；以后两边都不再管它。</summary>
    [Theory, Kinds]
    public async Task 本地挪到不管的地方对面也跟着过去(int kind)
    {
        var (server, one, two) = await Pair(kind, Without("草稿"));
        Move(one, "茶/一.md", "草稿/一.md");
        await Settle(one);
        Assert.Equal(Notes["茶/一.md"], server.All["草稿/一.md"]);
        Assert.False(server.All.ContainsKey("茶/一.md"));
        // 别处看到的是挪了地方，不是删了一篇。
        await Settle(two);
        Handy.Same(server.All, two.Disk.All());
        two.Put("草稿/一.md", "手机后来改的\n");
        one.Put("草稿/一.md", "书房后来改的\n");
        await Settle(two);
        await Settle(one);
        Assert.Equal(("手机后来改的\n", "书房后来改的\n"), (server.All["草稿/一.md"], one.Disk.Text("草稿/一.md")));
        Assert.Empty(one.Folder.Trashed());
    }

    /// <summary>挪过去又改过、说不准是不是它的：对面原来那一份先不删，说一声。早就在那里的一份一样的，不能当成是挪过去的。</summary>
    [Theory, Kinds]
    public async Task 挪到不管的地方又改过的原来那份先不删(int kind)
    {
        var (server, one, _) = await Pair(kind, Without("草稿"));
        Move(one, "茶/一.md", "草稿/一.md");
        one.Put("草稿/一.md", Notes["茶/一.md"].Replace("第〔12〕段", "第〔12〕段，挪完改的"));
        for (var turn = 0; turn < 3; turn++)
        {
            one.Clock.Pass(61);
            Assert.Contains("还留着", (await one.Sync()).Troubles["茶/一.md"]);
            Assert.Equal(Notes["茶/一.md"], server.All["茶/一.md"]);
            Assert.False(server.All.ContainsKey("草稿/一.md"));
        }
        // 挪回来就接着同步。
        Move(one, "草稿/一.md", "茶/一.md");
        await Settle(one);
        Assert.Contains("挪完改的", server.All["茶/一.md"]);

        one.Put("草稿/二.md", Notes["茶/二.md"]);
        await Settle(one);
        Delete(one, "茶/二.md");
        await Settle(one);
        Assert.False(server.All.ContainsKey("茶/二.md"));
        Assert.False(server.All.ContainsKey("草稿/二.md"));
        Assert.Equal(Notes["茶/二.md"], one.Disk.Text("草稿/二.md"));
    }

    /// <summary>别处挪到这里不管的地方：这里没改过的也挪过去，不当成删了；改过的，原来的位置再传一份。</summary>
    [Theory, Kinds]
    public async Task 别处挪到不管的地方(int kind)
    {
        var (server, one, two) = await Pair(kind, Without("归档"));
        one.Put("茶/二.md", Notes["茶/二.md"] + "\n书房写的");
        Move(two, "茶/一.md", "归档/一.md");
        Move(two, "茶/二.md", "归档/二.md");
        await Settle(two);
        await Settle(one);
        Assert.Null(one.Disk.Text("茶/一.md"));
        Assert.Equal(Notes["茶/一.md"], one.Disk.Text("归档/一.md"));
        Assert.Empty(one.Folder.Trashed());
        Assert.Contains("书房写的", server.All["茶/二.md"]);
        Assert.Equal(Notes["茶/二.md"], server.All["归档/二.md"]);
        Assert.Equal(server.All["茶/二.md"], one.Disk.Text("茶/二.md"));
    }

    /// <summary>从不管的地方挪进来的，就是新的一篇；不管的那一边不动。</summary>
    [Theory, Kinds]
    public async Task 从不管的地方挪进来(int kind)
    {
        var (server, one, two) = await Pair(kind, Without("草稿"));
        Move(one, "草稿/想法.md", "茶/想法.md");
        await Settle(one);
        Assert.Equal((Notes["草稿/想法.md"], Notes["草稿/想法.md"]), (server.All["茶/想法.md"], server.All["草稿/想法.md"]));
        await Settle(two);
        Move(two, "草稿/想法.md", "工作/想法.md");
        await Settle(two);
        await Settle(one);
        Assert.Equal(Notes["草稿/想法.md"], one.Disk.Text("工作/想法.md"));
    }

    // 整夹改名

    /// <summary>勾上的那一夹在这台上改了名，在资源管理器里改的也是：勾跟着走，对面跟着改名，不会一边没人管、一边又多一份。</summary>
    [Theory, Kinds(2)]
    public async Task 勾上的一夹改了名(int kind, int isThere)
    {
        var (server, one, two) = await Pair(kind, Only("茶"));
        one.Put("茶/一.md", Notes["茶/一.md"] + "\n改名之前写的");
        if (isThere == 1)
        {
            Move(two, "茶", "喝的");
            await Settle(two);
        }
        else Move(one, "茶", "喝的");
        await Settle(one);
        await Settle(one);
        Assert.Equal(Only("喝的").Folders, one.Habits.Folders);
        Assert.DoesNotContain(server.All.Keys, path => Paths.IsInside(path, "茶"));
        Assert.Equal(3, Under(server.All, "喝的").Count);
        Assert.Contains("改名之前写的", server.All["喝的/一.md"]);
        Handy.Same(Under(server.All, "喝的"), Under(one.Disk.All(), "喝的"));
        Assert.Empty(one.Folder.Trashed());
        await Settle(two);
        Handy.Same(server.All, two.Disk.All());
        // 以后还是这一夹在同步。
        two.Put("喝的/三.md", "手机写的\n");
        await Settle(two);
        await Settle(one);
        Assert.Equal("手机写的\n", one.Disk.Text("喝的/三.md"));
    }

    /// <summary>去掉的、写明不要的那一夹改了名，还是不要：不能一改名就传出去、取过来。</summary>
    [Theory, Kinds(4)]
    public async Task 不要的一夹改了名还是不要(int kind, int how)
    {
        var (server, one, two) = await Pair(kind, how % 2 == 0 ? Without("草稿") : new Habits { Ignored = "草稿/\n" });
        one.Put("草稿/私.md", "只在书房\n");
        two.Put("草稿/公.md", "只在手机\n");
        await Settle(two);
        await Settle(one);
        if (how < 2) Move(one, "草稿", "别的草稿");
        else
        {
            Move(two, "草稿", "别的草稿");
            await Settle(two);
        }
        var (here, there) = (one.Disk.All(), server.All.ToDictionary(Paths.It));
        for (var turn = 0; turn < 3; turn++) await Settle(one);
        Handy.Same(here, one.Disk.All());
        Handy.Same(there, server.All);
        Assert.False(one.Habits.Holds("别的草稿/私.md"));
        Assert.True(one.Habits.Holds("茶/一.md"));
    }

    /// <summary>挪进原来就有的一夹里，不算改名：那一夹有它自己的勾。</summary>
    [Theory, Kinds]
    public async Task 挪进原来就有的一夹不算改名(int kind)
    {
        var (server, one, _) = await Pair(kind, Without("草稿"));
        Move(one, "草稿/想法.md", "工作/想法.md");
        Directory.Delete(one.Disk.File("草稿"));
        await Settle(one);
        Assert.True(one.Habits.Holds("工作/会议.md"));
        Assert.True(server.All.ContainsKey("工作/会议.md") && server.All.ContainsKey("草稿/想法.md"));
        Assert.Equal(Without("草稿").Folders, one.Habits.Folders);
    }

    // 只发、只收

    /// <summary>只发：对面多出来、改过、删掉的，一样都不拿、不盖、不跟着删，说一声；说过的不再说第二遍。这里改的照常传过去。</summary>
    [Theory, Kinds]
    public async Task 只发的时候对面的一样都不拿也不盖(int kind)
    {
        var (server, one, two) = await Pair(kind, new Habits { Direction = Direction.Send });
        two.Put("多出来的.md", "手机的\n");
        two.Put("茶/一.md", "手机改的一\n");
        two.Put("工作/会议.md", "手机改的会议\n");
        Delete(two, "茶/二.md");
        await Settle(two);
        one.Put("茶/一.md", "书房改的一\n");
        one.Put("清单.md", "书房改的清单\n");
        one.Put("新的.md", "书房新写的\n");
        Delete(one, "工作/旧/存.md");
        Delete(one, "工作/会议.md");
        var report = await Settle(one);
        Assert.Equal(((string[])["多出来的.md", "茶/一.md", "茶/二.md", "工作/会议.md"]).Order(Paths.Sorting), report.Left.Select(one => one.Path));
        Assert.Equal(("手机改的一\n", "手机改的会议\n", "手机的\n"), (server.All["茶/一.md"], server.All["工作/会议.md"], server.All["多出来的.md"]));
        Assert.Equal(("书房改的清单\n", "书房新写的\n"), (server.All["清单.md"], server.All["新的.md"]));
        Assert.False(server.All.ContainsKey("茶/二.md") || server.All.ContainsKey("工作/旧/存.md"));
        Assert.Equal(("书房改的一\n", Notes["茶/二.md"]), (one.Disk.Text("茶/一.md"), one.Disk.Text("茶/二.md")));
        Assert.Null(one.Disk.Text("多出来的.md"));
        using (var ledger = one.Ledger())
        {
            var said = ledger.Passes(100).SelectMany(pass => ledger.Steps(pass.Id)).Where(step => step.Kind == StepKind.Left).Select(step => step.Path).ToList();
            Assert.Equal(said.Distinct().Count(), said.Count);
            Assert.Subset(said.ToHashSet(), new HashSet<string> { "多出来的.md", "茶/一.md", "茶/二.md", "工作/会议.md" });
        }
        // 换成两边都同步：对面的拿过来，这边改的传过去，谁也不删。
        one.Habits = Plain;
        await Calm(one, two);
        Handy.Same(server.All, one.Disk.All());
        Handy.Same(server.All, two.Disk.All());
        Holds(["手机的", "手机改的一", "书房改的一", "手机改的会议", Notes["茶/二.md"], "书房改的清单", "书房新写的"], server.All);
        Assert.Empty(one.Folder.Trashed());
    }

    /// <summary>只发的时候对面整个空了：反正不会跟着删，不用问人；这里的都留着，也不自己传回去。换成两边都同步才补上。</summary>
    [Theory, Kinds]
    public async Task 只发的时候对面空了不问也不删(int kind)
    {
        var (server, one, two) = await Pair(kind, new Habits { Direction = Direction.Send });
        foreach (var path in Notes.Keys) Delete(two, path);
        for (var turn = 0; turn < 3; turn++)
        {
            two.Clock.Pass(61);
            await two.Sync(isApproving: true);
        }
        Assert.Empty(server.All);
        for (var turn = 0; turn < 3; turn++)
        {
            var report = await one.Sync();
            Assert.Empty(report.Held);
            Assert.Equal(Notes.Count, report.Left.Count);
            one.Clock.Pass(61);
        }
        Handy.Same(Notes, one.Disk.All());
        Assert.Empty(server.All);
        one.Habits = Plain;
        await Settle(one);
        Handy.Same(Notes, server.All);
        Handy.Same(Notes, one.Disk.All());
    }

    /// <summary>对面有标记的，改过没改过一看就知道，只发的时候一次都不去取。</summary>
    [Theory, Kinds]
    public async Task 只发的时候不取对面的内容(int kind)
    {
        var (server, one, two) = await Pair(kind, new Habits { Direction = Direction.Send });
        two.Put("茶/一.md", "手机改的一\n");
        two.Put("多出来的.md", "手机的\n");
        await Settle(two);
        var gets = 0;
        server.Plan = ask =>
        {
            if (kind == 2 ? !server.IsList(ask) && ask.Body?.Text().Contains("command=fetch") == true : server.Verb(ask) == "GET") gets++;
            return null;
        };
        one.Put("清单.md", "书房改的清单\n");
        await Settle(one);
        // WebDAV 写完要读一遍核对自己写的那一篇，不算取。
        Assert.InRange(gets, 0, kind == 0 ? 1 : 0);
        Assert.Equal("书房改的清单\n", server.All["清单.md"]);
    }

    /// <summary>只发的时候改名：对面那一份没动过就跟着改；被改过的留着，新名字当成新的一篇。</summary>
    [Theory, Kinds]
    public async Task 只发的时候改名(int kind)
    {
        var (server, one, two) = await Pair(kind, new Habits { Direction = Direction.Send });
        two.Put("茶/一.md", "手机改的一\n");
        await Settle(two);
        Move(one, "茶/一.md", "茶/甲.md");
        Move(one, "茶/二.md", "茶/乙.md");
        await Settle(one);
        Assert.Equal(("手机改的一\n", Notes["茶/一.md"], Notes["茶/二.md"]), (server.All["茶/一.md"], server.All["茶/甲.md"], server.All["茶/乙.md"]));
        Assert.False(server.All.ContainsKey("茶/二.md"));
        Move(two, "工作/会议.md", "工作/开会.md");
        await Settle(two);
        await Settle(one);
        Assert.Equal(Notes["工作/会议.md"], one.Disk.Text("工作/会议.md"));
        Assert.Null(one.Disk.Text("工作/开会.md"));
        Assert.False(server.All.ContainsKey("工作/会议.md"));
    }

    /// <summary>只收：对面的都拿过来，这里改的合在一起留在本地，不往外传，也不删对面的。</summary>
    [Theory, Kinds]
    public async Task 只收的时候这里的一样都不传(int kind)
    {
        var (server, one, two) = await Pair(kind, new Habits { Direction = Direction.Receive });
        one.Put("茶/一.md", Notes["茶/一.md"] + "\n书房写的");
        one.Put("新的.md", "书房新写的\n");
        Delete(one, "茶/二.md");
        two.Put("茶/一.md", "手机写的\n\n" + Notes["茶/一.md"]);
        Delete(two, "工作/会议.md");
        await Settle(two);
        var there = server.All.ToDictionary(Paths.It);
        await Settle(one);
        Handy.Same(there, server.All);
        Holds(["书房写的", "手机写的"], new Dictionary<string, string> { [""] = one.Disk.Text("茶/一.md")! });
        Assert.Equal(("书房新写的\n", Notes["茶/二.md"]), (one.Disk.Text("新的.md"), one.Disk.Text("茶/二.md")));
        Assert.Null(one.Disk.Text("工作/会议.md"));
        Delete(one, "茶/二.md");
        one.Habits = Plain;
        await Calm(one, two);
        // 只收的时候删掉的，不能因为换了方向就到对面去删。
        Assert.Equal(Notes["茶/二.md"], server.All["茶/二.md"]);
        Holds(["书房写的", "手机写的", "书房新写的"], server.All);
        Handy.Same(server.All, one.Disk.All());
    }

    /// <summary>几个方向换来换去，中间两边都删过、改过：不因为换方向删掉哪一篇。</summary>
    [Theory, Kinds]
    public async Task 方向换来换去不会多删(int kind)
    {
        var (server, one, two) = await Pair(kind);
        foreach (var (from, to) in from a in Enum.GetValues<Direction>() from b in Enum.GetValues<Direction>() where a != b select (a, b))
        {
            one.Habits = new Habits { Direction = from };
            await Settle(one);
            // 说好了不跟的那一边，这时候少了的。
            if (from == Direction.Send) Delete(two, "茶/一.md");
            if (from == Direction.Receive) Delete(one, "茶/二.md");
            await Settle(two);
            var (here, there) = (one.Disk.All(), server.All.ToDictionary(Paths.It));
            one.Habits = new Habits { Direction = to };
            await Settle(one);
            Assert.Empty(one.Folder.Trashed());
            foreach (var path in there.Keys) Assert.True(server.All.ContainsKey(path), $"{from}→{to}：对面的 {path} 没了");
            foreach (var path in here.Keys) Assert.True(one.Disk.Text(path) is not null, $"{from}→{to}：这里的 {path} 没了");
            one.Habits = Plain;
            await Calm(one, two);
            foreach (var (path, text) in Notes) if (server.All.GetValueOrDefault(path) != text) two.Put(path, text);
            await Calm(two, one);
            Handy.Same(Notes, server.All);
        }
    }

    // 勾

    [Fact]
    public void 勾和不勾都能在任何一层()
    {
        var all = FolderTicks.All;
        Assert.True(all.Holds("茶/旧") && all.IsAll);
        var some = all.With("茶", false).With("茶/新", true).With("工作/旧", false);
        Assert.Equal(new HashSet<string> { "-茶", "+茶/新", "-工作/旧" }, some.ToString().Split('\n').ToHashSet());
        Assert.Equal((false, true, true, false, true), (some.Holds("茶/旧"), some.Holds("茶/新/深"), some.Holds("工作"), some.Holds("工作/旧/深"), some.Holds("")));
        Assert.Equal((FolderTicks.Tick.Some, FolderTicks.Tick.On, FolderTicks.Tick.Off, FolderTicks.Tick.Some, FolderTicks.Tick.Some), (some.State("茶"), some.State("茶/新"), some.State("茶/旧"), some.State("工作"), some.State("")));
        // 整夹重新勾上，里面单独的都不算了；和上面一样的不记。
        Assert.Equal(FolderTicks.All.With("工作/旧", false), some.With("茶", true));
        Assert.Same(FolderTicks.All, some.With("", true));
        Assert.Equal(some, some.With("茶/旧", false));
        // 最外面也能去掉，名字只是开头一样的不算在里面。
        var only = Only("茶").Folders;
        Assert.Equal((false, true, false, false), (only.Holds(""), only.Holds("茶/旧"), only.Holds("茶叶"), new Habits { Folders = only }.Holds("清单.md")));
        Assert.Equal(Only("喝的").Folders, only.Moved("茶", "喝的"));
        Assert.Equal(Only("喝的/茶").Folders, Only("吃的/茶").Folders.Moved("吃的", "喝的"));
        Assert.Same(only, only.Moved("茶叶", "喝的"));
        // 重音字母的两种拼法是同一夹。
        Assert.False(Without("Cafe\u0301").Folders.Holds("Café/单子"));
    }

    [Fact]
    public void 存成文字再读回来一样()
    {
        var habits = Only("茶", "工作/旧") with { Direction = Direction.Send, Ignored = "*.tmp\n", Attachments = Attaching.Asked, Rhythm = Rhythm.Asked };
        var place = new Place(Guid.NewGuid(), "家里", new Origin.WebDav("https://nas.example/dav", "小陈")) { Habits = habits };
        var text = System.Text.Json.JsonSerializer.Serialize(new Roster.Page([new Roster.Entry(place)], []), Shapes.Default.Page);
        Assert.Equal(place, System.Text.Json.JsonSerializer.Deserialize(text, Shapes.Default.Page)!.Entries[0].Place);
        // 从前的名单里没有这一样。
        var old = System.Text.Json.Nodes.JsonNode.Parse(text)!;
        old["Entries"]![0]!["Place"]!.AsObject().Remove("Habits");
        Assert.Equal(new Habits(), System.Text.Json.JsonSerializer.Deserialize(old.ToJsonString(), Shapes.Default.Page)!.Entries[0].Place.Habits);
    }

    /// <summary>写明不要的那一夹从哪一层算起；只指一夹的那一行，名字里有特别意思的字也只指它。</summary>
    [Fact]
    public void 不要的从哪一夹算起()
    {
        var realm = new Realm(Without("工作/旧") with { Ignored = "草稿/\n*.tmp\n" });
        Assert.Equal(("草稿", "工作/草稿", "工作/旧", null, null), (realm.Root("草稿/深/二.md"), realm.Root("工作/草稿/三.md"), realm.Root("工作/旧/深/四.md"), realm.Root("茶/a.tmp"), realm.Root("茶.md")));
        foreach (var name in (string[])["a*b", "a?b", "[方]", "反\\斜", "平常", " 空 格 "])
        {
            var rules = new Ignoring(Ignoring.Only($"工作/{name}"));
            Assert.True(rules.HoldsFolder($"工作/{name}") && rules.Holds($"工作/{name}/深/一.md"), name);
            Assert.False(rules.Holds("工作/axb/一.md") || rules.Holds("工作/方/一.md") || rules.Holds($"{name}/一.md") || rules.Holds($"工作/{name}"), name);
        }
        // 对面不分大小写的，勾的时候写的是哪一种都算。
        Assert.False(new Realm(Without("Notes"), isBlind: true).Holds("notes/a.md"));
        Assert.True(new Realm(Without("Notes")).Holds("notes/a.md"));
        var plain = new Habits { Ignored = "Notes/\n*.TMP\n" };
        Assert.Equal((false, false, true, true), (plain.Holds("notes/a.md", isBlind: true), plain.Holds("a.tmp", isBlind: true), plain.Holds("notes/a.md"), plain.Holds("a.tmp")));
    }

    /// <summary>来源这一页上写的，和共用用例里真的 git 的答案一样；另外勾掉的只会更少，不会挑回来。</summary>
    [Fact]
    public void 不同步的写法照共用的用例()
    {
        var file = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(Case.Folder, "../sync/cases/ignore.json")))!;
        var paths = file["paths"]!.AsArray().Select(one => one!.GetValue<string>()).ToList();
        foreach (var one in file["cases"]!.AsArray())
        {
            var (habits, want) = (new Habits { Ignored = one!["rules"]!.GetValue<string>() }, one["out"]!.AsArray().Select(path => path!.GetValue<string>()).Order().ToList());
            Assert.Equal((one["name"]!.GetValue<string>(), string.Join('、', want)), (one["name"]!.GetValue<string>(), string.Join('、', paths.Where(path => !habits.Holds(path)).Order())));
            var both = habits with { Folders = Without("日记").Folders };
            Assert.Equal(paths.Where(path => want.Contains(path) || path.StartsWith("日记/", StringComparison.Ordinal)), paths.Where(path => !both.Holds(path)));
        }
    }
}
