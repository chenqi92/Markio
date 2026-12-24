using Xunit;

namespace Markio.Tests.Library;

/// <summary>两家网盘都要跑一遍的。</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class CloudsAttribute : Xunit.Sdk.DataAttribute
{
    public override IEnumerable<object[]> GetData(System.Reflection.MethodInfo test) => [[true], [false]];
}

/// <summary>对着假的 OneDrive、Dropbox 的几组测试都要用的。</summary>
public abstract class CloudBench : Bench
{
    private protected FakeCloud Cloud(bool isOne) => Own(new FakeCloud(isOne));

    private protected Rig Device(FakeCloud server, string name = "书房", bool isBlind = false, int width = 1) => Own(new Rig(server) { Name = name, IsBlind = isBlind, Width = width });

    private protected static void Fine(Engine.Report report) =>
        Assert.True(report is { Stopped: null, Refused: null } && report.Troubles.Count == 0 && report.Held.Count == 0,
            $"{report.Stopped?.Message}{report.Refused}{string.Join('\n', report.Troubles)}{string.Join('、', report.Held)}");

    private protected static async Task<Engine.Report> Fine(Rig device)
    {
        var report = await device.Sync();
        Fine(report);
        return report;
    }

    /// <summary>两台都有同样的五篇，对面也是。</summary>
    private protected async Task<(FakeCloud Server, Rig One, Rig Two)> Five(bool isOne)
    {
        var server = Cloud(isOne);
        var (one, two) = (Device(server), Device(server, "手机"));
        for (var at = 0; at < 5; at++) one.Put($"{at}.md", Handy.Lines(at * 10, at * 10 + 6));
        await Fine(one);
        await Fine(two);
        server.ForgetRequests();
        return (server, one, two);
    }

    /// <summary>对面和每一台都一个字不差，没有多带、少带令牌的，也没有落下试本领、换名字用的东西。</summary>
    private protected static void Same(FakeCloud server, params ReadOnlySpan<Rig> devices)
    {
        foreach (var device in devices) Handy.Same(server.All, device.Disk.All());
        Assert.Empty(server.Wrong);
        Assert.Empty(server.Leftovers);
    }

    private protected static int Count(FakeCloud server, Func<HttpAsk, bool> which) => server.Requests.Count(which);

    /// <summary>只对付这个文件的请求。OneDrive 里靠编号认。</summary>
    private protected static bool Names(FakeCloud server, HttpAsk ask, string path) =>
        $"{ask.Url.OriginalString} {ask.Header("Dropbox-API-Arg")} {(FakeCloud.IsWrite(ask) ? "" : ask.Body?.Text())}" is var all
        && (all.Contains(Percent.EncodeAll(Paths.Name(path)), StringComparison.Ordinal) || all.Contains(Json.Quote(Paths.Name(path), isPlain: true).Trim('"'), StringComparison.Ordinal) || all.Contains(Paths.Name(path), StringComparison.Ordinal));

    /// <summary>钟由测试来推，歇多久不用真的等。</summary>
    private protected static IRemote Paced(FakeCloud server, Func<long> clock, ITransport? over = null)
    {
        var remote = server.Over(over ?? server);
        var caller = remote.GetType().GetField("caller", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(remote)!;
        var field = caller.GetType().GetField("breather", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        field.SetValue(caller, new Breather(server.IsOne ? "OneDrive" : "Dropbox") { Clock = clock });
        return remote;
    }

    private protected static void Move(Rig device, string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(device.Disk.File(to))!);
        File.Move(device.Disk.File(from), device.Disk.File(to));
    }

    private protected static byte[] Noise(int size, int seed = 1)
    {
        var data = new byte[size];
        new Random(seed).NextBytes(data);
        return data;
    }
}
