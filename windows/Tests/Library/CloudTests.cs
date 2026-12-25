using System.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace Markio.Tests.Library;

/// <summary>引擎对着假的 OneDrive、Dropbox：平常的一来一回，和问了几次。</summary>
public class CloudTests(ITestOutputHelper output) : CloudBench
{
    [GitTheory, Clouds]
    public async Task 传上去再取下来一个字不差(bool isOne)
    {
        var server = Cloud(isOne);
        var (one, two) = (Device(server), Device(server, "手机"));
        one.Put("茶.md", "春茶\n");
        one.Put("读书/a & b # 100% c.md", "带怪字的\n");
        one.Put("读书/深/𠮷.md", "四个字节的\n");
        one.Put("空的.md", "");
        one.Disk.Put(Noise(70_000), "图/草图.bin");
        await Fine(one);
        await Fine(two);
        Same(server, one, two);
        Assert.Equal(Noise(70_000), File.ReadAllBytes(two.Disk.File("图/草图.bin")));
        Assert.Equal(5, server.All.Count);
        two.Put("茶.md", "春茶一两\n");
        two.Put("空的.md", "不空了\n");
        File.Delete(two.Disk.File("读书/深/𠮷.md"));
        await Fine(two);
        await Fine(one);
        Same(server, one, two);
        Assert.Equal(("春茶一两\n", "不空了\n", 4), (one.Disk.Text("茶.md"), one.Disk.Text("空的.md"), server.All.Count));
        // 删光了字的也传得过去，别处写的不会因此回来。
        one.Put("茶.md", "");
        await Fine(one);
        await Fine(two);
        Assert.Equal("", two.Disk.Text("茶.md"));
        Same(server, one, two);
    }

    /// <summary>真的一起写、一起传，谁先谁后由机器定。</summary>
    [GitTheory, Clouds]
    public async Task 两台同时写同一篇十二轮一个字不丢(bool isOne)
    {
        var server = Cloud(isOne);
        var (one, two) = (Device(server), Device(server, "手机"));
        one.Put("茶.md", Handy.Lines(1, 6));
        await Fine(one);
        await Fine(two);
        var (marks, clashes) = (new List<string>(), 0);
        for (var round = 1; round <= 12; round++)
        {
            foreach (var (device, who, at) in ((Rig, string, int)[])[(one, "甲", 0), (two, "乙", round % 3 == 0 ? 0 : 3)])
            {
                var parts = device.Disk.Text("茶.md")!.Split("\n\n").ToList();
                marks.Add($"{who}〔{round}〕");
                parts[at] += $"，{marks[^1]}";
                parts.Insert(at + 1, $"{who}又写了一段〔{round}〕");
                marks.Add($"{who}又写了一段〔{round}〕");
                device.Put("茶.md", string.Join("\n\n", parts));
            }
            // 两台都看过目录了，才放行第一次写。
            using var both = new Barrier(2);
            var waits = new[] { Once(), Once() };
            await Task.WhenAll(((Rig[])[one, two]).Select((device, who) => Task.Run(() => device.Sync(over: new Meddler(server, (ask, reply) =>
            {
                if (reply.Status is 409 or 412 && !server.IsList(ask)) Interlocked.Increment(ref clashes);
                return reply;
            }, ask =>
            {
                if ((FakeCloud.IsWrite(ask) || ask.Url.AbsolutePath.EndsWith("/createUploadSession", StringComparison.Ordinal)) && waits[who]()) Assert.True(both.SignalAndWait(TimeSpan.FromSeconds(5)));
            })))));
        }
        for (var turn = 0; turn < 6; turn++) foreach (var device in (Rig[])[one, two]) await Fine(device);
        Same(server, one, two);
        var all = string.Concat(server.All.Values);
        foreach (var mark in marks) Assert.True(all.Contains(mark), $"丢了 {mark}");
        // 对面核对不上、没收下的有几次：一次都没有，就等于没有真的撞上。挤在一段里、要先存一份副本的那几轮，撞不上。
        Assert.True(clashes >= 8, $"只撞上 {clashes} 次");
        output.WriteLine($"撞上 {clashes} 次");
    }

    [GitTheory, Clouds]
    public async Task 两边本来就一样的附件不用取(bool isOne)
    {
        var server = Cloud(isOne);
        var (one, two) = (Device(server), Device(server, "手机"));
        // 先连好，试本领的不算。
        await Fine(two);
        for (var at = 0; at < 8; at++) foreach (var device in (Rig[])[one, two]) device.Disk.Put(Noise(4_000, at), $"图/{at}.png");
        foreach (var device in (Rig[])[one, two]) device.Put("茶.md", "春茶\n");
        await Fine(one);
        server.ForgetRequests();
        await Fine(two);
        // Dropbox 的散列信得过，字也不用取；OneDrive 的隔着几行对调看不出来，字还是取来看。
        Assert.Equal((isOne ? 1 : 0, 0), (Count(server, FakeCloud.IsRead), Count(server, FakeCloud.IsWrite)));
        Same(server, one, two);
    }

    [GitTheory, Clouds]
    public async Task 改名认得出来不用再传一遍(bool isOne)
    {
        var (server, one, two) = await Five(isOne);
        one.Disk.Put(Noise(5_000), "图.png");
        await Fine(one);
        await Fine(two);
        server.ForgetRequests();
        Move(one, "0.md", "读书/岩茶.md");
        Move(one, "图.png", "读书/图.png");
        // 另一台同时在旧名字上接着写。
        two.Put("0.md", two.Disk.Text("0.md") + "手机上加的\n");
        await Fine(one);
        Assert.Equal((2, 0, 0), (Count(server, FakeCloud.IsMove), Count(server, FakeCloud.IsWrite), Count(server, FakeCloud.IsRemoval)));
        server.ForgetRequests();
        await Fine(two);
        Assert.Equal(0, Count(server, FakeCloud.IsRead));
        Assert.Equal(Handy.Lines(0, 6) + "手机上加的\n", two.Disk.Text("读书/岩茶.md"));
        Assert.Empty(two.Folder.Trashed());
        await Fine(one);
        Same(server, one, two);
        Assert.Equal(6, server.All.Count);
    }

    /// <summary>对面给一整夹改了名、挪了地方：OneDrive 里面的一个都不会说，Dropbox 说成旧的都没了、新的都来了。照样跟得上，一篇都不删。</summary>
    [GitTheory, CloudsAnd(false, true)]
    public async Task 对面给一夹改名里面的跟着走(bool isOne, bool isDeep)
    {
        var server = Cloud(isOne);
        var one = Device(server);
        for (var at = 0; at < 8; at++) one.Put($"旧/里面/{at}.md", Handy.Lines(at * 10, at * 10 + 6));
        one.Put("别的.md", "不动的\n");
        await Fine(one);
        one.Put("旧/里面/3.md", one.Disk.Text("旧/里面/3.md") + "还没传的\n");
        server.Move("旧", isDeep ? "归档/新" : "新");
        server.ForgetRequests();
        await Fine(one);
        Assert.Empty(one.Folder.Trashed());
        Same(server, one);
        Assert.Equal(9, server.All.Count);
        Assert.Equal(Handy.Lines(30, 36) + "还没传的\n", server.All[$"{(isDeep ? "归档/" : "")}新/里面/3.md"]);
    }

    /// <summary>整夹从别处挪进来：对面只说这一夹，里面有什么要自己去看。挪出去的，进回收站以前先问。</summary>
    [GitFact]
    public async Task 整夹挪进来挪出去()
    {
        var server = Cloud(isOne: true);
        var one = Device(server);
        one.Put("茶.md", "春茶\n");
        await Fine(one);
        for (var at = 0; at < 6; at++) server.PutOutside("旅行", $"{at}.md", $"第 {at} 天\n");
        await Fine(one);
        Assert.Single(one.Disk.All());
        server.Move("旅行", "旅行", fromOutside: server.Other);
        await Fine(one);
        Same(server, one);
        Assert.Equal(7, one.Disk.All().Count);
        server.Move("旅行", "旅行", outside: server.Other);
        Assert.Equal(6, (await one.Sync(isApproving: true)).Held.Count);
        Assert.Equal(7, one.Disk.All().Count);
        await Fine(one);
        Same(server, one);
        Assert.Equal(6, one.Folder.Trashed().Count);
    }

    [GitTheory, Clouds]
    public async Task 删了进回收站空了的文件夹也不留(bool isOne)
    {
        var (server, one, two) = await Five(isOne);
        one.Put("深/里/一.md", "一\n");
        await Fine(one);
        await Fine(two);
        File.Delete(one.Disk.File("深/里/一.md"));
        await Fine(one);
        Assert.Equal(1, Count(server, FakeCloud.IsRemoval));
        await Fine(two);
        Assert.Equal(["深/里/一.md"], two.Folder.Trashed().Select(gone => gone.Path));
        Assert.False(Directory.Exists(two.Disk.File("深")));
        Same(server, one, two);
    }

    /// <summary>对面整夹删了：小的跟着删，里面改过的留下来传回去。</summary>
    [GitTheory, Clouds]
    public async Task 对面整夹删了改过的留下来(bool isOne)
    {
        var (server, one, _) = await Five(isOne);
        one.Put("深/一.md", "一\n");
        one.Put("深/二.md", "二\n");
        // 自己传的，再看一遍才进目录的记录。
        await Fine(one);
        await Fine(one);
        one.Put("深/二.md", "二，改过了\n");
        server.Delete("深");
        await Fine(one);
        Assert.Equal(["深/一.md"], one.Folder.Trashed().Select(gone => gone.Path));
        Same(server, one);
        Assert.Equal("二，改过了\n", server.All["深/二.md"]);
        // 别人又建了同名的一夹，早先删掉的不会跟着冒出来。
        await Fine(one);
        server.Delete("深");
        await one.Sync(isApproving: true);
        await Fine(one);
        server.Put("三\n", "深/三.md");
        server.ForgetRequests();
        await Fine(one);
        Same(server, one);
        Assert.Equal((6, 1), (server.All.Count, Count(server, FakeCloud.IsRead)));
    }

    // 问几次

    /// <summary>两千篇，四十个文件夹。次数是死的，时间印出来看。</summary>
    [GitTheory, Clouds]
    public async Task 两千篇问几次(bool isOne)
    {
        var server = Cloud(isOne);
        var (one, two) = (Device(server, width: 4), Device(server, "手机", width: 4));
        for (var at = 0; at < 2_000; at++) one.Put($"第 {at % 40} 夹/{at}.md", $"# 第 {at} 篇\n\n{Handy.Lines(at, at + 20)}");
        // 每篇一次。OneDrive 的文件夹要自己建，每个一次；试本领、列目录十几次。
        await Turn("第一次传", one, 2_000 + (isOne ? 40 : 0));
        Assert.Equal(2_000, server.All.Count);
        // OneDrive 取一篇要转一次；从别处来的文件夹各看一眼。
        await Turn("第一次取", two, isOne ? 4_000 : 2_000);
        Handy.Same(one.Disk.All(), two.Disk.All());
        // 自己建的文件夹，关掉重开以后头一次看见，也各看一眼。
        await Turn("重开以后头一次看", one, 0, most: isOne ? 40 : 0);
        foreach (var device in (Rig[])[one, two])
        {
            await Turn("没有变化", device, 0, most: 0);
            Assert.Single(server.Requests);
        }
        one.Put("第 7 夹/7.md", "改了一篇\n");
        await Turn("传一篇", one, isOne ? 2 : 1, most: 3);
        await Turn("取一篇", two, isOne ? 2 : 1, most: 1);
        Assert.Equal("改了一篇\n", two.Disk.Text("第 7 夹/7.md"));
        Same(server, one, two);
        output.WriteLine($"放在 {new DriveInfo(one.Disk.Root).DriveFormat} 上");

        // 列目录的不算在 asks 里：假的一页只有五个，真的一页有几百、两千个。
        async Task Turn(string what, Rig device, int asks, int most = 60)
        {
            server.ForgetRequests();
            var clock = Stopwatch.StartNew();
            await Fine(device);
            var (all, lists) = (server.Requests.Count, Count(server, server.IsList));
            output.WriteLine($"{(isOne ? "OneDrive" : "Dropbox")} {what}：{clock.ElapsedMilliseconds} 毫秒，{all} 次请求，其中列目录 {lists} 次（一页五个）");
            Assert.True(all - lists >= asks && all - lists <= asks + most, $"{what}：{all - lists} 次");
        }
    }
}
