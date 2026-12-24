using System.Diagnostics;
using System.Text;
using Xunit;
using Xunit.Abstractions;

namespace Markio.Tests.Library;

/// <summary>一台、两台设备对着真的 git（<see cref="FakeGit"/>）：推上去、取下来、对面有我们不碰的东西。</summary>
public class GitTests(ITestOutputHelper output) : GitBench
{
    [GitTheory, InlineData("sha1"), InlineData("sha256")]
    public async Task 推上去是一个提交再取下来一个字不差(string format)
    {
        var (server, files) = (Git(format), new Dictionary<string, string>
        {
            ["首页.md"] = "# 首页\n", ["日记/12-24.md"] = Handy.Lines(1, 200), ["图/草图.bin"] = "\0\u0001\u0002", ["空.md"] = "", ["读书/a & b # 100% c.md"] = "茶", ["读书/深/更深/一.md"] = "一",
        });
        var (one, two) = (Device(server), Device(server, "手机"));
        one.Put(files);
        await Fine(one);
        Handy.Same(files, server.All);
        Assert.Equal(1, server.Count());
        Assert.Equal("更新 6 个文件\nchen <chen@127.0.0.1>", server.Git("log", "-1", "--format=%s%n%an <%ae>"));
        server.Check();
        await Fine(two);
        Handy.Same(files, two.Disk.All());
        // 没有变化的一趟，只问一句分支在哪里。
        foreach (var device in (Rig[])[one, two])
        {
            server.ForgetRequests();
            Assert.False((await Fine(device)).DidWork);
            Assert.True(server.Requests.Count == 1, string.Join("\n", server.Requests.Select(ask => ask.Body?.Text())));
        }
        two.Put("日记/12-24.md", files["日记/12-24.md"] + "\n晚上喝了一壶。\n");
        await Fine(two);
        Assert.Equal("更新 12-24", server.Git("log", "-1", "--format=%s"));
        await Fine(one);
        Handy.Same(two.Disk.All(), one.Disk.All());
        server.Check();
    }

    /// <summary>真的一起写、一起推，谁先谁后由机器定。</summary>
    [GitTheory, InlineData("sha1"), InlineData("sha256")]
    public async Task 两台同时写同一篇十二轮一个字不丢(string format)
    {
        var server = Git(format);
        var (one, two) = (Device(server), Device(server, "手机"));
        one.Put("茶.md", Handy.Lines(1, 6));
        await Fine(one);
        await Fine(two);
        var marks = new List<string>();
        for (var round = 1; round <= 12; round++)
        {
            foreach (var (device, who, at) in ((Rig, string, int)[])[(one, "甲", 0), (two, "乙", round % 3 == 0 ? 0 : 3)])
            {
                // 三轮里有一轮，两个人挤在同一段里写。
                var parts = device.Disk.Text("茶.md")!.Split("\n\n").ToList();
                marks.Add($"{who}〔{round}〕");
                parts[at] += $"，{marks[^1]}";
                parts.Insert(at + 1, $"{who}又写了一段〔{round}〕");
                marks.Add($"{who}又写了一段〔{round}〕");
                device.Put("茶.md", string.Join("\n\n", parts));
            }
            await Task.WhenAll(Task.Run(() => one.Sync()), Task.Run(() => two.Sync()));
        }
        for (var turn = 0; turn < 6; turn++) foreach (var device in (Rig[])[one, two]) await Fine(device);
        Handy.Same(server.All, one.Disk.All());
        Handy.Same(server.All, two.Disk.All());
        var all = string.Concat(server.All.Values);
        foreach (var mark in marks) Assert.True(all.Contains(mark), $"丢了 {mark}");
        // 一条直线，没有合并的提交，也没有谁把谁的历史盖掉。
        Assert.Equal("0", server.Git("rev-list", "--count", "--min-parents=2", "main"));
        Assert.All(marks, mark => Assert.Contains(mark, string.Concat(server.Git("log", "-p", "main"))));
        server.Check();
    }

    [GitFact]
    public async Task 几台一起推只有一个写得进去别的重看一趟()
    {
        var server = Git();
        var all = Enumerable.Range(0, 4).Select(at => Device(server, $"第 {at} 台")).ToList();
        for (var at = 0; at < all.Count; at++) for (var file = 0; file < 5; file++) all[at].Put($"{at}/{file}.md", $"第 {at} 台写的 {file}");
        await Task.WhenAll(all.Select(device => Task.Run(() => device.Sync())));
        foreach (var device in all) await Fine(device);
        foreach (var device in all) await Fine(device);
        Assert.Equal(20, server.All.Count);
        foreach (var device in all) Handy.Same(server.All, device.Disk.All());
        Assert.Equal(4, server.Count());
        server.Check();
    }

    [GitFact]
    public async Task 两边本来就一样的一个文件都不用取()
    {
        var server = Git();
        var (one, two) = (Device(server), Device(server, "手机"));
        for (var at = 0; at < 30; at++) foreach (var device in (Rig[])[one, two]) device.Put($"{at}.md", $"第 {at} 篇");
        await Fine(one);
        server.ForgetRequests();
        await Fine(two);
        Assert.Equal((0, 0), (Blobs(server), Pushes(server)));
        Assert.Equal(1, server.Count());
    }

    [GitFact]
    public async Task 改名认得出来不用再传一遍也不用再取一遍()
    {
        var server = Git();
        var (one, two) = (Device(server), Device(server, "手机"));
        one.Put("茶.md", Handy.Lines(1, 9));
        one.Put("酒.md", "黄酒");
        await Fine(one);
        await Fine(two);
        Directory.CreateDirectory(one.Disk.File("读书"));
        File.Move(one.Disk.File("茶.md"), one.Disk.File("读书/岩茶.md"));
        // 另一台同时在旧名字上接着写。
        two.Put("茶.md", Handy.Lines(1, 9) + "手机上加的\n");
        await Fine(one);
        Assert.Equal(2, server.Count());
        Assert.Equal("R100\t茶.md\t读书/岩茶.md", server.Git("show", "--format=", "--name-status", "-M", "main"));
        server.ForgetRequests();
        await Fine(two);
        Assert.Equal(0, Blobs(server));
        Assert.Equal(Handy.Lines(1, 9) + "手机上加的\n", two.Disk.Text("读书/岩茶.md"));
        await Fine(one);
        Handy.Same(server.All, one.Disk.All());
        Handy.Same(new Dictionary<string, string> { ["读书/岩茶.md"] = Handy.Lines(1, 9) + "手机上加的\n", ["酒.md"] = "黄酒" }, server.All);
    }

    [GitFact]
    public async Task 删了进回收站空了的文件夹也不留()
    {
        var server = Git();
        var (one, two) = (Device(server), Device(server, "手机"));
        foreach (var name in (string[])["一.md", "二.md", "三.md", "旧的/四.md"]) one.Put(name, name);
        await Fine(one);
        await Fine(two);
        File.Delete(one.Disk.File("旧的/四.md"));
        await Fine(one);
        Assert.DoesNotContain("旧的/四.md", server.Tree().Keys);
        Assert.Equal("删除 四", server.Git("log", "-1", "--format=%s"));
        await Fine(two);
        Assert.False(Directory.Exists(two.Disk.File("旧的")));
        Assert.Equal(["旧的/四.md"], two.Folder.Trashed().Select(one => one.Path));
    }

    /// <summary>子模块、链接、大文件的条子、看不懂的名字、点开头的：我们不碰，提交的时候原样带回去。</summary>
    [GitTheory, InlineData("sha1"), InlineData("sha256")]
    public async Task 不碰的东西原样带回去(string format)
    {
        const string pointer = "version https://git-lfs.github.com/spec/v1\noid sha256:4d7a214614ab2935c943f9e0ff69d22eadbb8f32b1258daaa5e2ca24d17e2393\nsize 12345\n";
        var server = Git(format);
        server.Commit(("首页.md", "# 首页\n", GitEntry.Plain), ("别名.md", "首页.md", GitEntry.Link), ("子仓库", new string('1', format == "sha1" ? 40 : 64), GitEntry.Module),
            ("图/大.psd", pointer, GitEntry.Plain), ("脚本/跑.sh", "#!/bin/sh\necho 好\n", "100755"), (".github/workflows/a.yml", "on: push\n", GitEntry.Plain), ("脚本/搬.sh", "搬", "100755"));
        // 名字不是 UTF-8 的，用真的 git 放进去一个。
        var strange = server.Raw("怪".Bytes(), "hash-object", "-w", "--stdin").Text().Trim();
        var top = server.Raw([.. server.Raw(null, "ls-tree", "-z", "main"), .. $"100644 blob {strange}\t".Bytes(), 0xff, 0xfe, (byte)'a', 0], "mktree", "-z").Text().Trim();
        server.Git("update-ref", "refs/heads/main", server.Git("commit-tree", top, "-p", "main", "-m", "怪名字"));

        var device = Device(server);
        var report = await Fine(device);
        // 说不清的不落地，也不当成出了错，但是说得出有哪几个。
        Assert.Equal(["\ufffd\ufffda", "别名.md", "图/大.psd", "子仓库"], report.Untouched.Select(one => one.Path).Order(StringComparer.Ordinal).OrderBy(path => path[0] == '\ufffd' ? 0 : 1));
        Assert.Equal("名字不是 UTF-8，没有动它", report.Untouched.Single(one => one.Path[0] == '\ufffd').Why);
        Handy.Same(new Dictionary<string, string> { ["首页.md"] = "# 首页\n", ["脚本/跑.sh"] = "#!/bin/sh\necho 好\n", ["脚本/搬.sh"] = "搬" }, device.Disk.All());
        var before = Raw();
        device.Put("首页.md", "# 首页\n\n改过了\n");
        device.Put("脚本/跑.sh", "#!/bin/sh\necho 改过了\n");
        device.Put("新.md", "新的");
        File.Move(device.Disk.File("脚本/搬.sh"), device.Disk.File("脚本/搬过.sh"));
        await Fine(device);
        var after = Raw();
        foreach (var name in (string[])["首页.md", "脚本/跑.sh", "脚本/搬.sh"]) before.Remove(name);
        foreach (var (name, was) in before) Assert.Equal(was, after[name]);
        Assert.Equal(before.Count + 4, after.Count);
        // 可执行的还是可执行的，改名也跟着走。
        Assert.Equal(("100755", "100755"), (server.Tree()["脚本/跑.sh"].Mode, server.Tree()["脚本/搬过.sh"].Mode));
        server.Check();
        // 条子只取过一次，认得以后不再取。
        server.ForgetRequests();
        await Fine(device);
        Assert.Single(server.Requests);

        Dictionary<string, string> Raw() => Encoding.Latin1.GetString(server.Raw(null, "ls-tree", "-r", "-z", "main")).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('\t')).ToDictionary(parts => Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(parts[1])), parts => parts[0]);
    }

    /// <summary>整个文件夹的名字都不是 UTF-8 的（从老 Windows 上来的）：里面的说不出，旁边的照常，也不会挡着本地同名的。</summary>
    [GitFact]
    public async Task 名字是旧编码的文件夹说得出来()
    {
        var server = Git();
        var blob = server.Raw("旧".Bytes(), "hash-object", "-w", "--stdin").Text().Trim();
        var inside = server.Raw($"100644 blob {blob}\ta.md\n".Bytes(), "mktree").Text().Trim();
        // “笔记”和“日记”写成 GBK。
        var top = server.Raw([.. $"040000 tree {inside}\t".Bytes(), 0xb1, 0xca, 0xbc, 0xc7, 0, .. $"040000 tree {inside}\t".Bytes(), 0xc8, 0xd5, 0xbc, 0xc7, 0], "mktree", "-z").Text().Trim();
        server.Git("update-ref", "refs/heads/main", server.Git("commit-tree", top, "-m", "旧编码"));
        var device = Device(server);
        var report = await Fine(device);
        Assert.Equal(2, report.Untouched.Select(one => one.Path).Distinct().Count());
        Assert.All(report.Untouched, one => Assert.Contains("UTF-8", one.Why));
        Assert.Empty(device.Disk.All());
        device.Put("笔记/新的.md", "新的");
        await Fine(device);
        Assert.Equal("新的", server.All["笔记/新的.md"]);
        Assert.Equal(2, server.Git("ls-tree", "main").Split('\n').Count(line => line.Contains(inside)));
        server.Check();
    }

    [GitFact]
    public async Task 本地正好有个同名的不能把对面的链接和子模块盖掉()
    {
        var server = Git();
        server.Commit(("首页.md", "首页", GitEntry.Plain), ("别名.md", "首页.md", GitEntry.Link), ("子仓库", new string('1', 40), GitEntry.Module));
        var device = Device(server);
        device.Put("别名.md", "我自己写的");
        device.Put("子仓库/一.md", "也是我写的");
        device.Put("二.md", "这一篇没事");
        var before = server.Tree();
        var report = await device.Sync();
        Assert.Equal(["别名.md", "子仓库/一.md"], report.Troubles.Keys.Order(StringComparer.Ordinal));
        Assert.Contains("链接", report.Troubles["别名.md"]);
        var after = server.Tree();
        Assert.Equal((before["别名.md"], before["子仓库"], "这一篇没事"), (after["别名.md"], after["子仓库"], server.All["二.md"]));
        Assert.Equal(("我自己写的", "也是我写的"), (device.Disk.Text("别名.md"), device.Disk.Text("子仓库/一.md")));
    }

    [GitFact]
    public async Task 仓库里写明不要的新文件不推早就在里面的照常()
    {
        var server = Git();
        server.Commit((".gitignore", "草稿/\n*.tmp\n", GitEntry.Plain), ("草稿/早就在的.md", "旧", GitEntry.Plain), ("首页.md", "首页", GitEntry.Plain));
        var device = Device(server);
        await Fine(device);
        device.Put("草稿/新的.md", "不推");
        device.Put("a.tmp", "不推");
        device.Put("草稿/早就在的.md", "改过了");
        device.Put("茶.md", "推");
        await Fine(device);
        Assert.Equal([".gitignore", "茶.md", "草稿/早就在的.md", "首页.md"], server.Tree().Keys.Order(StringComparer.Ordinal));
        Assert.Equal("改过了", server.All["草稿/早就在的.md"]);
        Assert.Equal("不推", device.Disk.Text("草稿/新的.md"));
        // 不要的也不算“还没传的”。
        using (var ledger = device.Ledger()) Assert.Equal(0, Engine.Unsent(device.Folder, ledger));
        // 规矩改了，下一趟就照新的来。
        server.Commit((".gitignore", "*.tmp\n", GitEntry.Plain));
        await Fine(device);
        Assert.Equal("不推", server.All["草稿/新的.md"]);
        Assert.DoesNotContain("a.tmp", server.Tree().Keys);
    }

    [GitFact]
    public async Task 只同步仓库里的一个文件夹()
    {
        var server = Own(new FakeGit { As = origin => origin with { Path = "笔记/我的" } });
        server.Commit((".gitignore", "笔记/我的/草稿/\n", GitEntry.Plain), ("README.md", "别的", GitEntry.Plain), ("笔记/我的/一.md", "一", GitEntry.Plain), ("笔记/别人的.md", "别人", GitEntry.Plain));
        var device = Device(server);
        await Fine(device);
        Handy.Same(new Dictionary<string, string> { ["一.md"] = "一" }, device.Disk.All());
        device.Put("二.md", "二");
        device.Put("草稿/三.md", "不推");
        File.Delete(device.Disk.File("一.md"));
        await device.Sync(isApproving: true);
        await Fine(device);
        Assert.Equal([".gitignore", "README.md", "笔记/别人的.md", "笔记/我的/二.md"], server.Tree().Keys.Order(StringComparer.Ordinal));
        using (var ledger = device.Ledger()) Assert.Equal(0, Engine.Unsent(device.Folder, ledger));
    }

    [GitFact]
    public async Task 要放进大文件的和太大的不推别的照推()
    {
        var server = Git();
        server.Commit((".gitattributes", "*.psd filter=lfs diff=lfs merge=lfs -text\n", GitEntry.Plain));
        var device = Device(server);
        device.Put("图/大.psd", "原图");
        using (var file = File.Create(device.Disk.File("录像.mp4"))) file.SetLength(GitRemote.Largest + 1);
        device.Put("一.md", "照推");
        var report = await device.Sync();
        Assert.Equal(["图/大.psd", "录像.mp4"], report.Troubles.Keys.Order(Paths.Sorting));
        Assert.Contains("LFS", report.Troubles["图/大.psd"]);
        Assert.Contains("50 MB", report.Troubles["录像.mp4"]);
        Handy.Same(new Dictionary<string, string> { ["一.md"] = "照推" }, server.All);
        Assert.True(File.Exists(device.Disk.File("录像.mp4")));
    }

    [GitFact]
    public async Task 一次攒不下的分几个提交中间隔够时间()
    {
        var server = Git();
        var device = Own(new Rig(server) { Gap = TimeSpan.FromSeconds(15) });
        var random = new Random(1);
        for (var at = 0; at < 5; at++)
        {
            var data = new byte[9 << 20];
            random.NextBytes(data);
            device.Disk.Put(data, $"图/{at}.png");
        }
        device.Put("一.md", "![](图/0.png)");
        await Fine(device);
        Assert.Equal(2, server.Count());
        Assert.Equal(6, server.Tree().Count);
        // 图在前面那个提交里，提到它们的那一篇在后面。
        Assert.DoesNotContain("一.md", server.Git("ls-tree", "-r", "--name-only", "main~1"));
        Assert.Equal([TimeSpan.FromSeconds(15)], device.Rests);
        server.Check();
        var two = Own(new Rig(server) { Name = "手机", Width = 4 });
        await Fine(two);
        Handy.Same(device.Disk.All(), two.Disk.All());
    }

    [GitFact]
    public async Task 挡在前面的收不了那么大就分小一点()
    {
        var server = Git();
        var device = Device(server);
        for (var at = 0; at < 8; at++) device.Put($"{at}.bin", string.Concat(Enumerable.Range(0, 200).Select(turn => Digest.Hex($"{at} {turn}"))));
        // 前面的代理只收得下几千个字节。
        var refused = 0;
        server.Plan = ask => FakeGit.IsPush(ask) && ask.Body!.Length > 20_000 && ++refused > 0 ? new Fault.Status(413) : null;
        var report = await device.Sync();
        Fine(report);
        Assert.True(refused > 0 && server.Count() > 1, $"退回 {refused} 次，{server.Count()} 个提交");
        Assert.Equal(8, server.All.Count);
        // 连一个文件都收不下的，说出来，不一直推。
        server.Plan = ask => FakeGit.IsPush(ask) ? new Fault.Status(413) : null;
        device.Put("大.bin", "大");
        server.ForgetRequests();
        report = await device.Sync();
        Assert.Contains("太大", report.Troubles["大.bin"]);
        Assert.Equal(1, Pushes(server));
        Assert.Equal("大", device.Disk.Text("大.bin"));
    }

    [GitFact]
    public async Task Windows放不下的名字说出来不删对面的也不反复取()
    {
        var server = Git();
        server.Commit(("a:b.md", "冒号", GitEntry.Plain), ("CON.md", "设备", GitEntry.Plain), ("尾巴./一.md", "点", GitEntry.Plain), ("Tea.md", "大写", GitEntry.Plain), ("tea.md", "小写", GitEntry.Plain),
            ("好的.md", "好的", GitEntry.Plain));
        var device = Device(server, isBlind: true);
        var report = await device.Sync();
        Assert.Equal(["CON.md", "a:b.md", "尾巴./一.md"], report.Troubles.Keys.Where(path => !path.Equals("tea.md", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal));
        Assert.Contains("只差大小写", Assert.Single(report.Troubles, one => one.Key.Equals("tea.md", StringComparison.OrdinalIgnoreCase)).Value);
        Assert.Equal("好的", device.Disk.Text("好的.md"));
        server.ForgetRequests();
        report = await device.Sync();
        Assert.Equal(4, report.Troubles.Count);
        Assert.Single(server.Requests);
        // 别的照样推，放不下的都还在对面。
        device.Put("好的.md", "改过了");
        await device.Sync();
        Assert.Equal((6, "改过了", "冒号"), (server.All.Count, server.All["好的.md"], server.All["a:b.md"]));
    }

    /// <summary>名字看起来一样、编码不同的两篇，仓库里放得下。只落一篇，说出来，另一篇原样在对面。</summary>
    [GitFact]
    public async Task 两个名字看起来一样的都不丢()
    {
        const string composed = "R\u00e9sum\u00e9.md", apart = "Re\u0301sume\u0301.md";
        var server = Git();
        server.Commit((composed, "甲写的", GitEntry.Plain), (apart, "乙写的", GitEntry.Plain));
        var device = Device(server);
        var report = await device.Sync();
        Assert.Contains("看起来一样", Assert.Single(report.Troubles).Value);
        var mine = Assert.Single(device.Disk.All());
        var before = server.Tree();
        device.Put(mine.Key, mine.Value + "，又改了");
        await device.Sync();
        var after = server.Tree();
        Assert.Equal(2, after.Count);
        var other = mine.Value == "甲写的" ? apart : composed;
        Assert.Equal(before[other], after[other]);
        Assert.Equal(mine.Value + "，又改了", server.Git("show", $"main:{(other == apart ? composed : apart)}"));
        // 本地删掉的只是自己的那一篇。
        File.Delete(device.Disk.File(device.Disk.All().Keys.Single()));
        await device.Sync(isApproving: true);
        Assert.Contains(other, server.Tree().Keys);
    }

    /// <summary>同一秒里改的、大小也一样，看编号就知道变了。</summary>
    [GitFact]
    public async Task 大小一样的改动也看得到()
    {
        var server = Git();
        var (one, two) = (Device(server), Device(server, "手机"));
        one.Put("清单.md", "买 1 斤苹果\n\n买 1 斤梨\n");
        await Fine(one);
        await Fine(two);
        two.Put("清单.md", "买 9 斤苹果\n\n买 1 斤梨\n");
        await Fine(two);
        one.Put("清单.md", "买 1 斤苹果\n\n买 5 斤梨\n");
        await Fine(one);
        await Fine(two);
        Assert.Equal("买 9 斤苹果\n\n买 5 斤梨\n", server.All["清单.md"]);
        Handy.Same(one.Disk.All(), two.Disk.All());
    }

    [GitFact]
    public async Task 对面不会只给目录也同步得了()
    {
        var server = Git();
        server.Git("config", "uploadpack.allowFilter", "false");
        var (one, two) = (Device(server), Device(server, "手机"));
        for (var at = 0; at < 12; at++) one.Put($"{at}.md", $"第 {at} 篇");
        await Fine(one);
        server.ForgetRequests();
        await Fine(two);
        // 文件跟着目录一起来了，不用再要一遍。
        Assert.Equal(0, Blobs(server));
        Handy.Same(server.All, two.Disk.All());
        two.Put("3.md", "手机改的");
        await Fine(two);
        await Fine(one);
        Assert.Equal("手机改的", one.Disk.Text("3.md"));
    }

    [GitFact]
    public async Task 还没到推的时候只取不传本地的一样不动()
    {
        var server = Git();
        var (one, two) = (Device(server), Device(server, "手机"));
        foreach (var name in (string[])["一.md", "二.md", "三.md", "四.md", "五.md"]) one.Put(name, Handy.Lines(1, 5) + name);
        await Fine(one);
        await Fine(two);
        two.Put("一.md", "手机写在前面\n\n" + two.Disk.Text("一.md"));
        two.Put("六.md", "手机的新的一篇");
        await Fine(two);
        var before = server.Head();

        one.Put("一.md", one.Disk.Text("一.md") + "\n\n书房写在后面");
        one.Put("七.md", "书房的新的一篇");
        File.Delete(one.Disk.File("二.md"));
        File.Move(one.Disk.File("三.md"), one.Disk.File("新三.md"));
        server.ForgetRequests();
        var report = await one.Sync(isHolding: true);
        Fine(report);
        Assert.True(report.IsWaiting);
        Assert.Equal((before, 0), (server.Head(), Pushes(server)));
        // 对面的进来了，本地删的、改名的没有被补回来。
        Handy.Same(new Dictionary<string, string>
        {
            ["一.md"] = "手机写在前面\n\n" + Handy.Lines(1, 5) + "一.md\n\n书房写在后面", ["四.md"] = Handy.Lines(1, 5) + "四.md", ["五.md"] = Handy.Lines(1, 5) + "五.md",
            ["六.md"] = "手机的新的一篇", ["七.md"] = "书房的新的一篇", ["新三.md"] = Handy.Lines(1, 5) + "三.md",
        }, one.Disk.All());
        Fine(await one.Sync());
        Handy.Same(one.Disk.All(), server.All);
        // 攒着的一次推完。
        Assert.Equal(1, Pushes(server));
        Assert.False((await one.Sync(isHolding: true)).IsWaiting);
    }

    /// <summary>两千篇，四十个文件夹。次数是死的，时间印出来看。</summary>
    [GitTheory, InlineData("sha1"), InlineData("sha256")]
    public async Task 两千篇问几次(string format)
    {
        var server = Git(format);
        var (one, two) = (Own(new Rig(server) { Width = 4 }), Own(new Rig(server) { Name = "手机", Width = 4 }));
        for (var at = 0; at < 2_000; at++) one.Put($"第 {at % 40} 夹/{at}.md", $"# 第 {at} 篇\n\n{Handy.Lines(at, at + 20)}");
        // 碰一次壁、打两次招呼、看三次分支、推一次。
        await Turn("第一次推", one, asks: 8);
        Assert.Equal((2_000, 1), (server.Tree().Count, server.Count()));
        // 前面那几次以外，目录一次，内容每次两百篇。
        await Turn("第一次取", two, asks: 16);
        Handy.Same(one.Disk.All(), two.Disk.All());
        await Turn("没有变化", one, asks: 1);
        await Turn("没有变化", two, asks: 1);
        one.Put("第 7 夹/7.md", "改了一篇");
        await Turn("推一篇", one, asks: 4);
        await Turn("取一篇", two, asks: 3);
        Assert.Equal("改了一篇", two.Disk.Text("第 7 夹/7.md"));
        server.Check();
        output.WriteLine($"放在 {new DriveInfo(one.Disk.Root).DriveFormat} 上");

        async Task Turn(string what, Rig device, int asks)
        {
            server.ForgetRequests();
            var clock = Stopwatch.StartNew();
            await Fine(device);
            var sent = server.Requests.Sum(ask => ask.Body?.Length ?? 0);
            output.WriteLine($"{format} {what}：{clock.ElapsedMilliseconds} 毫秒，{server.Requests.Count} 次请求，发出 {sent / 1024} KB");
            Assert.True(server.Requests.Count <= asks, $"{what}：{server.Requests.Count} 次");
        }
    }
}
