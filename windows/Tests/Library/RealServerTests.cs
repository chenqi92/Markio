using Xunit;
using Xunit.Abstractions;

namespace Markio.Tests.Library;

/// <summary>
/// 对着真的服务器跑。平时跳过，给了地址才跑，比如先 <c>rclone serve webdav 文件夹 --addr 127.0.0.1:18080 --user 用户 --pass 密码</c>，再
/// <c>MARKIO_SERVER=http://用户:密码@127.0.0.1:18080/ MARKIO_SERVED=文件夹 dotnet test --filter RealServerTests</c>。
/// S3 的地址写成 <c>s3+http://钥匙号:钥匙@127.0.0.1:18081/桶</c>。
/// </summary>
public class RealServerTests(ITestOutputHelper output) : LibraryBench
{
    [RealFact]
    public async Task 会些什么()
    {
        var server = Own(await RealServer.Open());
        output.WriteLine($"它会：{await server.Over(server).Probe(true, default)}");
        Assert.True(server.All.Count == 0, "试完要收拾干净");
    }

    [RealFact]
    public async Task 两台设备从头到尾走一遍()
    {
        var (server, files) = (Own(await RealServer.Open()), NetworkTests.Files);
        var (first, second) = (Library(Scratch(), transport: Own(new Web())), Library(Scratch(), transport: Own(new Web())));
        var one = (await first.AddRemote("家里", server.Origin, server.Secret)).Id;
        foreach (var (path, text) in files) await first.Write(text.Bytes(), path, one);
        await first.Refresh(one);
        Assert.Null((await first.Status(one)).Trouble);
        Handy.Same(files, server.All);

        var two = (await second.AddRemote("家里", server.Origin, server.Secret)).Id;
        await second.Refresh(two);
        foreach (var (path, text) in files) Assert.Equal(text, (await second.Read(path, two)).Text());

        // 不设防的服务器上，刚写的要等核实过，别处删了才算数。
        await Task.Delay(await server.Crossing());
        await first.Refresh(one);

        // 两台同时改同一篇的不同地方，再改名、删除。
        var (here, there) = (new Desk(first, one, Scratch(), Scratch()), new Desk(second, two, Scratch(), Scratch()));
        var text2 = files["长的.md"];
        await here.Edit("长的.md", "开头加的。\n" + text2);
        await there.Edit("长的.md", text2 + "结尾加的。\n");
        await second.Move(await there.Id("c#d.md"), "空 格/换了 名#字.md");
        await second.Trash(await there.Id("空 格/中 文.md"));
        for (var turn = 0; turn < 2; turn++)
        {
            await first.Refresh(one);
            await second.Refresh(two);
        }
        await first.Refresh(one);
        var all = server.All;
        Assert.Equal("开头加的。\n" + text2 + "结尾加的。\n", all["长的.md"]);
        Assert.Equal((files.Count - 1, "2"), (all.Count, all["空 格/换了 名#字.md"]));
        Assert.Equal(all.Keys.Order(Paths.Sorting), await here.All());
        Assert.Null((await second.Status(two)).Trouble);
    }

    [RealFact]
    public async Task 随机模拟()
    {
        // 每个种子一处新地方。
        for (var at = 0; at < SimulationTests.Seeds; at++)
        {
            var server = Own(await RealServer.Open());
            await SimulationTests.Play(_ => server, seed: SimulationTests.From + (ulong)at);
        }
    }
}
