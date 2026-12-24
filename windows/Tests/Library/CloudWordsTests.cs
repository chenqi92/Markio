using System.Text.Json.Nodes;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>复查网盘那一步时查出来的：都是接着改、接着挪以后，字倒退、写两遍、没了的几种走法。每一条都比原样的内容，不只看还在不在。</summary>
public class CloudWordsTests : CloudBench
{
    private static bool Opens(HttpAsk ask) => ask.Url.AbsolutePath.EndsWith("/createUploadSession", StringComparison.Ordinal);

    /// <summary>账本上说好的就是对面现在的那一版。</summary>
    private static void Agreed(FakeCloud server, Rig device, string path)
    {
        using var ledger = device.Ledger();
        Assert.Equal(Digest.Version(server.All[path].Bytes()), ledger.Bases()[path].Hash);
    }

    // 说好的不能退回去

    /// <summary>丢过一次回音，接着改、传成了，再改：照最新的那一版合，撤回去的留得住，写长的不变成两句，删掉的不回来。</summary>
    [GitTheory, CloudsAnd("撤回", "写长", "删掉")]
    public async Task 丢过回音以后再改照最新的合(bool isOne, string how)
    {
        var (server, one, two) = await Five(isOne);
        const string start = "开头\n第二段\n结尾\n";
        one.Put("n.md", start);
        await Fine(one);
        await Fine(one);
        var first = how == "撤回" ? start + "新写的\n" : "开头\n第二段改过\n结尾\n";
        var second = how == "撤回" ? "开头\n结尾\n新写的\n" : first + "今天\n";
        var third = how == "写长" ? first + "今天下雨\n" : first;
        one.Put("n.md", first);
        var once = Once();
        server.Plan = ask => FakeCloud.IsWrite(ask) && once() ? new Fault.ReplyLost() : null;
        Assert.Contains("n.md", (await one.Sync()).Troubles.Keys);
        server.Plan = null;
        one.Put("n.md", second);
        await Fine(one);
        Assert.Equal(second, server.All["n.md"]);
        Agreed(server, one, "n.md");
        one.Put("n.md", third);
        await Fine(one);
        await Fine(one);
        Assert.Equal((third, third), (one.Disk.Text("n.md"), server.All["n.md"]));
        Agreed(server, one, "n.md");
        await Fine(two);
        Same(server, one, two);
    }

    /// <summary>
    /// 刚传上去就撤回来，目录却慢了半拍、还说是传以前的那一版：内容正好和撤回来的一样，也不能就当成说好了。那样下一次看到自己传的，撤掉的又回来。
    /// </summary>
    [GitTheory, CloudsAnd("n.md", "n.bin")]
    public async Task 目录慢半拍的时候撤回来的留得住(bool isOne, string path)
    {
        var (server, one, two) = await Five(isOne);
        const string start = "开头\n第二段\n结尾\n";
        one.Put(path, start);
        await Fine(one);
        await Fine(one);
        one.Put(path, "开头\n第二段\n多写的\n结尾\n");
        await Fine(one);
        one.Put(path, start);
        // 说得有头有尾，就是没提刚才传的那一次。
        server.Plan = ask => server.IsList(ask) ? new Fault.EmptyList() : null;
        await one.Sync();
        Assert.Equal(start, one.Disk.Text(path));
        server.Plan = null;
        for (var turn = 0; turn < 2; turn++) await Fine(one);
        Assert.Equal((start, start), (one.Disk.Text(path), server.All[path]));
        await Fine(two);
        Same(server, one, two);
    }

    /// <summary>没丢过回音也一样：只有标记变了、内容没变，同时本地有要传的。</summary>
    [GitFact]
    public async Task 只有标记变了又有要传的也记最新的()
    {
        var server = Own(new FakeCloud(isOne: true) { IsWork = true, IsMute = true });
        var one = Device(server);
        const string start = "开头\n第二段\n结尾\n";
        for (var at = 0; at < 5; at++) server.Put(Handy.Lines(at * 10, at * 10 + 6), $"{at}.md");
        server.Put(start, "n.md");
        await Fine(one);
        await Fine(one);
        server.Move("n.md", "临时.md");
        server.Move("临时.md", "n.md");
        one.Put("n.md", start + "今天\n");
        await Fine(one);
        Agreed(server, one, "n.md");
        one.Put("n.md", start);
        await Fine(one);
        await Fine(one);
        Assert.Equal((start, start), (one.Disk.Text("n.md"), server.All["n.md"]));
    }

    // 删光了字的

    /// <summary>删光了字要先删再建：删成了、新的没收下，人又撤回来，那一篇要留在这里、传回去，不能当成别人删的。</summary>
    [GitTheory, InlineData(507), InlineData(403), InlineData(423), InlineData(400), InlineData(409)]
    public async Task 删光了字没建成又撤回来还在(int status)
    {
        var (server, one, two) = await Five(isOne: true);
        var text = one.Disk.Text("0.md")!;
        one.Put("0.md", "");
        server.Plan = ask => FakeCloud.IsWrite(ask) ? new Fault.Status(status) : null;
        await one.Sync();
        one.Put("0.md", text);
        await one.Sync();
        Assert.Equal(text, one.Disk.Text("0.md"));
        Assert.Empty(one.Folder.Trashed());
        server.Plan = null;
        for (var turn = 0; turn < 2; turn++) foreach (var device in (Rig[])[one, two]) await Fine(device);
        Same(server, one, two);
        Assert.Equal((5, text), (server.All.Count, server.All["0.md"]));
        Assert.Empty(one.Folder.Trashed());
    }

    // 传的时候、删的时候别人给它换了名字、挪走了

    /// <summary>我要删的那一刻，别人刚给它换了名字：留着，别处的也留着。</summary>
    [GitTheory, Clouds]
    public async Task 要删的刚被别人换了名字就不删(bool isOne)
    {
        var (server, one, two) = await Five(isOne);
        File.Delete(one.Disk.File("0.md"));
        var first = Once();
        server.Plan = ask =>
        {
            if (FakeCloud.IsRemoval(ask) && first()) server.Move("0.md", "改了名.md");
            return null;
        };
        await one.Sync();
        server.Plan = null;
        for (var turn = 0; turn < 2; turn++) foreach (var device in (Rig[])[one, two]) await Fine(device);
        Same(server, one, two);
        Assert.Equal((5, Handy.Lines(0, 6)), (server.All.Count, server.All.GetValueOrDefault("改了名.md")));
    }

    /// <summary>别人刚把它挪出要同步的文件夹：那里已经不归这边管，删、换名字都不能跟过去。</summary>
    [GitTheory, InlineData(false), InlineData(true)]
    public async Task 刚被别人挪出去的不跟过去动(bool isRenaming)
    {
        var (server, one, two) = await Five(isOne: true);
        if (isRenaming) Move(one, "0.md", "换过.md");
        else File.Delete(one.Disk.File("0.md"));
        var first = Once();
        server.Plan = ask =>
        {
            if ((isRenaming ? FakeCloud.IsMove(ask) : FakeCloud.IsRemoval(ask)) && first()) server.Move("0.md", "归档过.md", outside: server.Other);
            return null;
        };
        await one.Sync();
        server.Plan = null;
        for (var turn = 0; turn < 2; turn++) foreach (var device in (Rig[])[one, two]) await Fine(device);
        Same(server, one, two);
        Assert.Equal(Handy.Lines(0, 6), server.Outside("归档过.md"));
        Assert.Equal(isRenaming ? Handy.Lines(0, 6) : null, server.All.GetValueOrDefault("换过.md"));
    }

    /// <summary>带名字、位置的那个标记没人动也一直在长：看过还在原处的，删得掉，也换得了名字，不会一直说有人在改。</summary>
    [GitTheory, InlineData(false), InlineData(true)]
    public async Task 标记一直在长也删得掉换得了名字(bool isRenaming)
    {
        var (server, one, two) = await Five(isOne: true);
        if (isRenaming) Move(one, "0.md", "换过.md");
        else File.Delete(one.Disk.File("0.md"));
        server.Plan = ask =>
        {
            if (ask.Header("If-Match") is not null) server.Bump();
            return null;
        };
        await Fine(one);
        server.Plan = null;
        await Fine(two);
        Same(server, one, two);
        Assert.Equal((isRenaming ? 5 : 4, false), (server.All.Count, server.All.ContainsKey("0.md")));
        Assert.Equal(0, Count(server, FakeCloud.IsWrite));
    }

    /// <summary>正传着，别人给它换了名字：字进了那一个里，这边跟着改名，接着写的照样传得过去。</summary>
    [GitTheory, InlineData("改了名.md"), InlineData("新夹/茶.md")]
    public async Task 正传着别人给它换了名字跟着改(string goal)
    {
        var (server, one, two) = await Five(isOne: true);
        // 一直开着的，和应用里一样。
        using var ledger = one.Ledger();
        var engine = new Engine(one.Folder, server.Over(server), ledger, "书房") { Now = one.Clock.Now };
        Fine(await engine.Run());
        if (goal.Contains('/'))
        {
            server.Put("早就在的\n", "新夹/别的.md");
            Fine(await engine.Run());
        }
        var text = Handy.Lines(0, 6) + "书房加的\n";
        one.Put("0.md", text);
        var first = Once();
        server.Plan = ask =>
        {
            if (Opens(ask) && first()) server.Move("0.md", goal);
            return null;
        };
        for (var turn = 0; turn < 2; turn++) Fine(await engine.Run());
        server.Plan = null;
        Assert.Equal((text, null), (server.All.GetValueOrDefault(goal), server.All.GetValueOrDefault("0.md")));
        Same(server, one);
        one.Put(goal, text + "又写的\n");
        Fine(await engine.Run());
        Assert.Equal(text + "又写的\n", server.All[goal]);
        Assert.Empty(one.Folder.Trashed());
        await Fine(two);
        Same(server, one, two);
    }

    /// <summary>正传着，别人把它挪到要同步的文件夹外面去了：我刚写的字还要在里面。</summary>
    [GitFact]
    public async Task 正传着别人把它挪出去了字还在里面()
    {
        var (server, one, two) = await Five(isOne: true);
        using var ledger = one.Ledger();
        var engine = new Engine(one.Folder, server.Over(server), ledger, "书房") { Now = one.Clock.Now };
        Fine(await engine.Run());
        var text = Handy.Lines(0, 6) + "书房加的\n";
        one.Put("0.md", text);
        var first = Once();
        server.Plan = ask =>
        {
            if (Opens(ask) && first()) server.Move("0.md", "归档过.md", outside: server.Other);
            return null;
        };
        Assert.Contains("0.md", (await engine.Run()).Troubles.Keys);
        server.Plan = null;
        for (var turn = 0; turn < 2; turn++) Fine(await engine.Run());
        Assert.Equal((text, text), (one.Disk.Text("0.md"), server.All.GetValueOrDefault("0.md")));
        Assert.Empty(one.Folder.Trashed());
        await Fine(two);
        Same(server, one, two);
    }

    // 改名断在半路

    /// <summary>只改大小写的那一下没等到回音，内容也改过：换掉的那一行不能两行都在，删掉的不能回来。</summary>
    [GitTheory, CloudsAnd("换一行", "删一行")]
    public async Task 只改大小写丢了回音照原来的合(bool isOne, string how)
    {
        // Dropbox 要挪两次：断在第一次之后、第二次的回音丢了，都试。
        for (var broken = isOne ? 1 : 0; broken < 2; broken++)
        {
            var server = Cloud(isOne);
            var (one, two) = (Device(server, isBlind: true), Device(server, "手机", isBlind: true));
            const string start = "清单\n买 2 盒\n第三行\n第四行\n第五行\n";
            one.Put("tea.md", start);
            one.Put("别的.md", "别的\n");
            await Fine(one);
            await Fine(two);
            one.Folder.Move("tea.md", "Tea.md");
            var want = how == "换一行" ? start.Replace("买 2 盒", "买 3 盒") : start.Replace("第三行\n", "");
            one.Put("Tea.md", want);
            var (moves, isOut) = (0, false);
            server.Plan = ask =>
            {
                if (isOut) return new Fault.Lost();
                if (!FakeCloud.IsMove(ask) || ++moves != (isOne ? 1 : broken + 1)) return null;
                isOut = true;
                return new Fault.ReplyLost();
            };
            await one.TrySync();
            server.Plan = null;
            for (var turn = 0; turn < 4; turn++) await one.TrySync();
            await Fine(one);
            await Fine(two);
            Assert.Equal((want, want), (one.Disk.Text("Tea.md"), server.All.GetValueOrDefault("Tea.md")));
            Assert.Equal(["Tea.md", "别的.md"], server.All.Keys.Order(StringComparer.Ordinal));
            Same(server, one, two);
        }
    }

    /// <summary>平常的改名没等到回音、应用当场被关掉，再打开以前人又改了一行：照原来的合，不写两遍。</summary>
    [GitTheory, CloudsAnd("换一行", "删一行")]
    public async Task 改名时被关掉再改照原来的合(bool isOne, string how)
    {
        var (server, one, two) = await Five(isOne);
        const string start = "清单\n买 2 盒\n第三行\n第四行\n第五行\n";
        one.Put("茶.md", start);
        await Fine(one);
        await Fine(one);
        Move(one, "茶.md", "酒.md");
        Rig? late = null;
        await one.TrySync(new Meddler(server, (ask, reply) =>
        {
            // 对面改成了，这边还没听见就没了电。
            if (FakeCloud.IsMove(ask)) late ??= Copy(server, one);
            return reply;
        }));
        var want = how == "换一行" ? start.Replace("买 2 盒", "买 3 盒") : start.Replace("第三行\n", "");
        late!.Put("酒.md", want);
        for (var turn = 0; turn < 3; turn++) await Fine(late);
        Assert.Equal((want, want), (late.Disk.Text("酒.md"), server.All.GetValueOrDefault("酒.md")));
        await Fine(two);
        Same(server, late, two);
    }

    // 应用被当场关掉

    /// <summary>应用这一刻被关掉、停了电：磁盘和同步记录就是这个样子，后面的一步都没走。</summary>
    private Rig Copy(FakeCloud server, Rig one)
    {
        var late = Device(server, one.Name);
        foreach (var (from, to) in ((Scratch, Scratch)[])[(one.Disk, late.Disk), (one.Books, late.Books)])
        {
            foreach (var file in Directory.GetFiles(from.Root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
            {
                var goal = to.File(Path.GetRelativePath(from.Root, file));
                Directory.CreateDirectory(Path.GetDirectoryName(goal)!);
                File.Copy(file, goal, overwrite: true);
            }
        }
        return late;
    }

    /// <summary>别处改了文件夹的名字，本地还有没传的；正取着一个大文件时被关掉。再打开照原来的合。</summary>
    [GitFact]
    public async Task 跟着改完名就被关掉照原来的合()
    {
        var (server, one, two) = await Five(isOne: true);
        const string start = "清单\n买 2 盒\n第三行\n第四行\n第五行\n";
        one.Put("旧/a.md", start);
        await Fine(one);
        await Fine(one);
        var want = "清单\n买 3 盒\n第三行\n第五行\n";
        one.Put("旧/a.md", want);
        server.Move("旧", "新");
        server.Put(Noise(4_000), "大.bin");
        Rig? late = null;
        server.Plan = ask =>
        {
            // 从这一刻起什么都没有再送出去。
            if (FakeCloud.IsRead(ask)) late ??= Copy(server, one);
            return late is null ? null : new Fault.Lost();
        };
        await one.TrySync();
        server.Plan = null;
        Assert.Equal(want, late!.Disk.Text("新/a.md"));
        for (var turn = 0; turn < 3; turn++) await Fine(late);
        Assert.Equal((want, want), (late.Disk.Text("新/a.md"), server.All.GetValueOrDefault("新/a.md")));
        await Fine(two);
        Same(server, late, two);
    }

    /// <summary>头一次连上，字都取下来了，正取着大文件时被关掉；人改了一行再打开：照取下来的那一版合。</summary>
    [GitTheory, Clouds]
    public async Task 头一次取到一半被关掉照取下来的合(bool isOne)
    {
        var server = Cloud(isOne);
        const string start = "清单\n买 2 盒\n第三行\n第四行\n第五行\n";
        for (var at = 0; at < 20; at++) server.Put(start, $"{at}.md");
        server.Put(Noise(4_000), "大.bin");
        var one = Device(server);
        one.Put("0.md", start);
        Rig? late = null;
        var size = 0;
        await one.TrySync(new Meddler(server, (ask, reply) =>
        {
            if (FakeCloud.IsRead(ask) && (size = reply.Body.Length) == 4_000) late ??= Copy(server, one);
            return reply;
        }));
        Assert.Equal(20, late!.Disk.All().Count);
        // 本来两边就有的、刚取下来的，都接着改。
        var want = start.Replace("买 2 盒", "买 3 盒").Replace("第四行\n", "");
        late.Put("0.md", want);
        late.Put("7.md", want);
        for (var turn = 0; turn < 3; turn++) await Fine(late);
        foreach (var path in (string[])["0.md", "7.md"]) Assert.Equal((want, want), (late.Disk.Text(path), server.All[path]));
        Same(server, late);
    }

    // 挪到说不清的地方

    /// <summary>挪进了一个文件夹，对面同名的却是笔记本这类碰不得的：新的传不过去，对面原来那份就一直留着。</summary>
    [GitFact]
    public async Task 挪进碰不得的文件夹里原来那份还在()
    {
        var (server, one, two) = await Five(isOne: true);
        server.MakeFolder("", "会议");
        var line = new Meddler(server, (ask, reply) =>
        {
            if (!server.IsList(ask) || reply.Status != 200) return reply;
            var page = JsonNode.Parse(reply.Body)!;
            foreach (var item in page["value"]!.AsArray().Where(item => item!["name"]?.GetValue<string>() == "会议").ToList())
            {
                item!.AsObject().Remove("folder");
                item["package"] = new JsonObject { ["type"] = "oneNote" };
            }
            return reply with { Body = page.ToJsonString().Bytes() };
        });
        Move(one, "0.md", "会议/0.md");
        for (var turn = 0; turn < 2; turn++)
        {
            var report = await one.Sync(over: line);
            Assert.Contains("会议/0.md", report.Troubles.Keys);
            Assert.Contains("会议/0.md", report.Troubles.GetValueOrDefault("0.md"));
            Assert.Equal(Handy.Lines(0, 6), server.All.GetValueOrDefault("0.md"));
        }
        await two.Sync(over: line);
        Assert.Equal(Handy.Lines(0, 6), two.Disk.Text("0.md"));
    }

    // 对面靠不住的时候，写之前先看

    /// <summary>对面建的时候、改名的时候都会盖掉同名的：写之前那一刻先看一眼，别人刚写的盖不掉。</summary>
    [GitTheory, CloudsAnd(false, true)]
    public async Task 会盖掉同名的写之前先看(bool isOne, bool isMoving)
    {
        var (server, one, two) = await Five(isOne);
        foreach (var device in (Rig[])[one, two])
        {
            using var books = device.Ledger();
            books.Traits = new RemoteTraits { TellsTag = true, CanMove = true };
        }
        // 装成不管有没有同名的都照收：有的先拿掉，再放上去。
        ITransport careless = new Overwriting(server);
        two.Put("新.md", "手机的\n");
        if (isMoving) Move(one, "0.md", "新.md");
        else one.Put("新.md", "书房的\n");
        var first = Once();
        await one.Sync(over: new Meddler(careless, before: ask =>
        {
            // 书房列完了目录，正要动手，手机先传好了，过了一会儿也看过没事。
            if (server.IsList(ask) || FakeCloud.IsRead(ask) || !first()) return;
            for (var turn = 0; turn < 2; turn++)
            {
                Task.Run(() => two.Sync()).GetAwaiter().GetResult();
                two.Clock.Pass(60);
            }
        }));
        for (var turn = 0; turn < 4; turn++)
        {
            foreach (var device in (Rig[])[one, two])
            {
                device.Clock.Pass(60);
                await device.Sync(over: careless);
            }
        }
        var all = string.Concat(server.All.Values);
        Assert.Contains("手机的\n", all);
        Assert.Contains(isMoving ? Handy.Lines(0, 6) : "书房的\n", all);
        Handy.Same(server.All, one.Disk.All());
        Handy.Same(server.All, two.Disk.All());
        // 每一次动手之前，都紧挨着看过那个位置。
        await Looked(isOne, isMoving);
    }

    private async Task Looked(bool isOne, bool isMoving)
    {
        var (server, one, _) = await Five(isOne);
        using (var books = one.Ledger()) books.Traits = new RemoteTraits { TellsTag = true, CanMove = true };
        if (isMoving) Move(one, "0.md", "新.md");
        else one.Put("新.md", "书房的\n");
        server.ForgetRequests();
        await Fine(one);
        var asks = server.Requests.ToList();
        var at = asks.FindIndex(ask => isMoving ? FakeCloud.IsMove(ask) : FakeCloud.IsWrite(ask));
        Assert.Contains(asks[..at], ask => (isOne ? ask.Method == "GET" : ask.Url.AbsolutePath.EndsWith("/get_metadata", StringComparison.Ordinal)) && Names(server, ask, "新.md"));
    }

    /// <summary>有同名的就先拿掉再放。</summary>
    private sealed class Overwriting(FakeCloud server) : ITransport
    {
        public async Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel)
        {
            var reply = await server.Send(ask, cancel);
            if (reply.Status != 409 || !(FakeCloud.IsWrite(ask) || FakeCloud.IsMove(ask)) || !Names(server, ask, "新.md") || !server.All.ContainsKey("新.md")) return reply;
            server.Delete("新.md");
            return await server.Send(ask, cancel);
        }
    }

    // 别的程序留下的草稿

    /// <summary>别的程序写到一半留下的草稿也叫那个开头，后面是一串编号：不是改名改到一半，别替它换成看得见的文件。</summary>
    [GitTheory, InlineData("N"), InlineData("D")]
    public async Task 留下的草稿不当成改名改到一半(string format)
    {
        var (server, one, two) = await Five(isOne: false);
        server.Put("半篇草稿", ".markio-tmp-" + Guid.NewGuid().ToString(format));
        server.ForgetRequests();
        for (var turn = 0; turn < 3; turn++) foreach (var device in (Rig[])[one, two]) await Fine(device);
        Assert.Equal((5, 5, 5), (server.All.Count, one.Disk.All().Count, two.Disk.All().Count));
        Assert.Equal(0, Count(server, FakeCloud.IsMove));
        Assert.Single(server.Leftovers);
    }
}
