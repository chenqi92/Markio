using Xunit;

namespace Markio.Tests.Library;

/// <summary>挪地方、抄一份：挪到仓库不收的地方不是删除，对面已经有的内容不用再传。</summary>
public class GitMoveTests : GitBench
{
    private static void Move(Rig device, string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(device.Disk.File(to))!);
        File.Move(device.Disk.File(from), device.Disk.File(to));
    }

    /// <summary>草稿不要、大图要放进大文件、有一处是别的仓库。里面两篇，两台都有。</summary>
    private async Task<(FakeGit Server, Rig One, Rig Two)> Picky()
    {
        var server = Git();
        server.Commit((".gitignore", "草稿/\n", GitEntry.Plain), (".gitattributes", "大/*.psd filter=lfs\n", GitEntry.Plain), ("子仓库", new string('1', 40), GitEntry.Module),
            ("日记.md", Handy.Lines(1, 9), GitEntry.Plain), ("画.psd", "原图", GitEntry.Plain), ("别的.md", "别的", GitEntry.Plain), ("三.md", "三", GitEntry.Plain));
        var (one, two) = (Device(server), Device(server, "手机"));
        await Fine(one);
        await Fine(two);
        return (server, one, two);
    }

    /// <summary>挪走又接着写，新的还在等停笔：旧的也先留着，两样一起过去，别处不会看见它没了一阵子。</summary>
    [GitTheory, InlineData("读书/日记.md"), InlineData("读书/换了名字.md")]
    public async Task 挪走还在写的旧的也先不删(string now)
    {
        var (server, one, _) = await Picky();
        Move(one, "日记.md", now);
        one.Put(now, "写在前面\n\n" + Handy.Lines(1, 9));
        server.ForgetRequests();
        var report = await one.Sync(pause: TimeSpan.FromMinutes(10));
        Assert.True(report.IsWaiting);
        Assert.Equal((0, Handy.Lines(1, 9)), (Pushes(server), server.All["日记.md"]));
        await Fine(one);
        Assert.Equal((1, false), (Pushes(server), server.All.ContainsKey("日记.md")));
        Same(server, one);
    }

    /// <summary>早就在仓库里的，挪到了写明不要的文件夹里：还是那一篇，跟着改名，以后照常同步。</summary>
    [GitTheory, InlineData(true), InlineData(false)]
    public async Task 挪进不要的文件夹不能从仓库里删掉(bool isHeldFirst)
    {
        var (server, one, two) = await Picky();
        one.Put("草稿/一直在的.md", "从来不推");
        await Fine(one);
        Move(one, "日记.md", "草稿/日记.md");
        // 正写着别的，先只收一趟，也不能把它忘了。
        if (isHeldFirst) Assert.True((await one.Sync(isHolding: true)).IsWaiting);
        await Fine(one);
        await Fine(two);
        Assert.Equal((null, Handy.Lines(1, 9)), (server.All.GetValueOrDefault("日记.md"), server.All.GetValueOrDefault("草稿/日记.md")));
        Handy.Same(server.All, two.Disk.All());
        Assert.Empty(two.Folder.Trashed());
        two.Put("草稿/日记.md", "手机改的\n\n" + Handy.Lines(1, 9));
        await Fine(two);
        await Fine(one);
        Assert.Equal("手机改的\n\n" + Handy.Lines(1, 9), one.Disk.Text("草稿/日记.md"));
        Assert.DoesNotContain("草稿/一直在的.md", server.Tree().Keys);
        server.Check();
    }

    /// <summary>挪过去又改过：说不准是不是要推，新的不推，对面原来的也不删，说出来。人把它删了，才是真的删。</summary>
    [GitFact]
    public async Task 挪进去又改过的先不删对面的()
    {
        var (server, one, two) = await Picky();
        Move(one, "日记.md", "草稿/日记.md");
        one.Put("草稿/日记.md", Handy.Lines(1, 9) + "又写了一句\n");
        for (var turn = 0; turn < 2; turn++)
        {
            var report = await one.Sync();
            Assert.Contains("草稿/日记.md", report.Troubles["日记.md"]);
            Assert.Equal((Handy.Lines(1, 9), null), (server.All.GetValueOrDefault("日记.md"), server.All.GetValueOrDefault("草稿/日记.md")));
        }
        await Fine(two);
        Assert.Equal(Handy.Lines(1, 9), two.Disk.Text("日记.md"));
        File.Delete(one.Disk.File("草稿/日记.md"));
        await Fine(one);
        await Fine(two);
        Assert.DoesNotContain("日记.md", server.All.Keys);
        Same(server, one, two);
    }

    /// <summary>不要的文件夹里一直有一份一样的，那不是挪过去的：删就是删，不要的也不能因此推上去。</summary>
    [GitFact]
    public async Task 早就在那里的不算挪过去的()
    {
        var (server, one, two) = await Picky();
        one.Put("草稿/日记.md", Handy.Lines(1, 9));
        await Fine(one);
        File.Delete(one.Disk.File("日记.md"));
        await Fine(one);
        await Fine(two);
        Assert.DoesNotContain(server.Tree().Keys, path => path.EndsWith("日记.md"));
        Assert.Equal(["日记.md"], two.Folder.Trashed().Select(gone => gone.Path));
        Assert.Equal(Handy.Lines(1, 9), one.Disk.Text("草稿/日记.md"));
    }

    /// <summary>新的地方根本推不上去（别的仓库里、要放进大文件的）：对面原来那份留着，说出来。</summary>
    [GitTheory, InlineData("日记.md", "子仓库/日记.md", false), InlineData("日记.md", "子仓库/换了名字.md", false), InlineData("画.psd", "大/画.psd", true)]
    public async Task 挪到推不上去的地方对面原来的留着(string old, string now, bool isEdited)
    {
        var (server, one, two) = await Picky();
        var text = server.All[old];
        Move(one, old, now);
        if (isEdited) one.Put(now, "改过的图");
        for (var turn = 0; turn < 2; turn++)
        {
            var report = await one.Sync();
            Assert.Contains(now, report.Troubles.Keys);
            Assert.Contains(now, report.Troubles.GetValueOrDefault(old));
            Assert.Equal(text, server.All.GetValueOrDefault(old));
        }
        await Fine(two);
        Assert.Equal(text, two.Disk.Text(old));
        // 挪回来就没事了。
        Move(one, now, old);
        await Fine(one);
        await Fine(two);
        Same(server, one, two);
    }

    /// <summary>留着的那份，不能因为别处新写了一篇同名的就删了：光名字一样，不等于挪到了那里。</summary>
    [GitFact]
    public async Task 别处新写一篇同名的留着的还留着()
    {
        var (server, one, two) = await Picky();
        Move(one, "日记.md", "草稿/日记.md");
        one.Put("草稿/日记.md", "写在前面\n\n" + Handy.Lines(1, 9));
        Assert.Contains("日记.md", (await one.Sync()).Troubles.Keys);
        one.Put("读书/日记.md", "完全是另一篇");
        await one.Sync();
        Assert.Equal((Handy.Lines(1, 9), "完全是另一篇"), (server.All.GetValueOrDefault("日记.md"), server.All["读书/日记.md"]));
        await Fine(two);
        Assert.Equal(Handy.Lines(1, 9), two.Disk.Text("日记.md"));
    }

    /// <summary>不要的文件夹里原来就有一篇草稿，挪过去把它盖掉了：位置不新，内容是新的，也认得出。</summary>
    [GitFact]
    public async Task 挪过去盖掉原来的草稿也认得出()
    {
        var (server, one, two) = await Picky();
        one.Put("草稿/旧的.md", "从来没有推过");
        await Fine(one);
        File.Delete(one.Disk.File("草稿/旧的.md"));
        Move(one, "日记.md", "草稿/旧的.md");
        await Fine(one);
        Assert.Equal((null, Handy.Lines(1, 9)), (server.All.GetValueOrDefault("日记.md"), server.All.GetValueOrDefault("草稿/旧的.md")));
        await Fine(two);
        Same(server, one, two);
    }

    /// <summary>对面已经有一样的，抄多少份都不用再传；这台上有一样的，也不用再取。</summary>
    [GitTheory, InlineData("sha1"), InlineData("sha256")]
    public async Task 抄一份挪一夹都不再传一遍内容(string format)
    {
        var server = Git(format);
        var (one, two) = (Device(server), Device(server, "手机"));
        // 两个一模一样的，挪的时候认不出谁是谁。
        one.Disk.Put(Noise(1 << 20), "图/a.png");
        one.Disk.Put(Noise(1 << 20), "图/b.png");
        one.Put("一.md", "![](图/a.png)");
        await Fine(one);
        await Fine(two);

        one.Disk.Put(Noise(1 << 20), "归档/a.png");
        await Turn("抄一份");
        Directory.Move(one.Disk.File("图"), one.Disk.File("挪过的图"));
        await Turn("挪一夹");
        Assert.Equal(["一.md", "归档/a.png", "挪过的图/a.png", "挪过的图/b.png"], server.Tree().Keys.Order(StringComparer.Ordinal));

        async Task Turn(string what)
        {
            server.ForgetRequests();
            await Fine(one);
            var sent = server.Requests.Where(FakeGit.IsPush).Sum(ask => ask.Body!.Length);
            Assert.True(sent < 100_000, $"{what}：发了 {sent} 个字节");
            server.ForgetRequests();
            await Fine(two);
            Assert.True(Blobs(server) == 0, $"{what}：又取了 {Blobs(server)} 次");
            foreach (var device in (Rig[])[one, two]) Assert.True(server.Tree().Keys.All(path => File.Exists(device.Disk.File(path))));
            Assert.Equal(File.ReadAllBytes(one.Disk.File("归档/a.png")), File.ReadAllBytes(two.Disk.File("归档/a.png")));
            server.Check();
        }
    }
}
