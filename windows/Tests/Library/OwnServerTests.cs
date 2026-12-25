using System.Diagnostics;
using System.Text.RegularExpressions;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>给了编好的服务端才跑：<c>MARKIO_OWN=…/markio-server</c>。只听 127.0.0.1，文件放在临时文件夹里，自己开、自己关。</summary>
internal sealed class OwnFactAttribute : FactAttribute
{
    public static string? Program { get; } = Environment.GetEnvironmentVariable("MARKIO_OWN") is { Length: > 0 } file && File.Exists(file) ? file : null;

    public OwnFactAttribute()
    {
        if (Program is null) Skip = "没有给 MARKIO_OWN（server/ 编出来的程序）";
    }
}

/// <summary>对着真的服务端：两台设备都开着，一台写，另一台马上看到。</summary>
public class OwnServerTests : LibraryBench
{
    private const string Password = "abcdefghjkmnpqrs";

    private sealed class Own : IDisposable
    {
        private readonly Process process;

        public Scratch Home { get; } = new();
        public string Docs => Home.File("文档");
        public int Port { get; }

        public Own(int port = 0)
        {
            Directory.CreateDirectory(Docs);
            // 设备的密码只存算出来的那一份，照它的写法先放一台进去。
            Home.Put($$"""{"devices":[{"id":"d1","name":"书房","hash":"{{Digest.Hex(Password)}}","created":"2026-12-24T00:00:00Z"}]}""", "数据/keys.json");
            var about = new ProcessStartInfo(OwnFactAttribute.Program!, ["-docs", Docs, "-data", Home.File("数据"), "-listen", $"127.0.0.1:{port}"]) { RedirectStandardOutput = true, RedirectStandardError = true };
            process = Process.Start(about)!;
            process.ErrorDataReceived += (_, _) => { };
            process.BeginErrorReadLine();
            Port = int.Parse(Regex.Match(process.StandardOutput.ReadLine() ?? throw new InvalidOperationException("服务端没有起来"), @":(\d+)/").Groups[1].Value);
            // 后面印的也要有人读，不然它会卡住。
            _ = process.StandardOutput.ReadToEndAsync();
        }

        public void Dispose()
        {
            process.Kill();
            process.WaitForExit();
            process.Dispose();
            Home.Dispose();
        }
    }

    private static readonly Pace Slow = Still with { Settle = TimeSpan.FromMilliseconds(20), Doze = TimeSpan.Zero };

    [OwnFact]
    public async Task 一台写另一台马上看到()
    {
        using var server = new Own();
        var origin = new Origin.WebDav($"http://127.0.0.1:{server.Port}/dav/", "书房");
        var (one, two) = (Library(Scratch(), transport: new Web(), pace: Slow), Library(Scratch(), transport: new Web(), pace: Slow));
        var (here, there) = ((await one.AddRemote("家里", origin, Password)).Id, (await two.AddRemote("家里", origin, Password)).Id);
        one.Start();
        two.Start();
        var card = await one.Create(here, "茶", "水温", "春茶八十度\n");
        await Handy.Until(async () => (await two.Docs()).Any(card => card.Path == "茶/水温.md"), "头一篇", 20);
        // 都挂好了，再量一次从写到看见要多久。平常要一分钟看一次。
        await Task.Delay(1_000);
        var watch = Stopwatch.StartNew();
        await Markio.Tests.Library.Desk.Edit(one, card.Id, "春茶八十五度\n");
        await Handy.Until(async () => (await two.Docs()).Single(card => card.Path == "茶/水温.md") is var it && (await two.Open(it.Id, isQuiet: true)).Text == "春茶八十五度\n", "改的那一句", 20);
        Assert.InRange(watch.ElapsedMilliseconds, 0, 5_000);
        await Markio.Tests.Library.Desk.Edit(two, (await two.Docs())[0].Id, "春茶八十五度，出汤要快\n");
        await one.MoveFolder("茶", "喝的", here);
        await Handy.Until(async () => (await two.Docs()).Any(card => card.Path == "喝的/水温.md"), "整夹改名", 20);
        await Handy.Until(async () => (await one.Open(card.Id, isQuiet: true)).Text.Contains("出汤要快"), "那边写的", 20);
        // 直接在那台机器上放的，它不说；全看一遍才看得到。
        File.WriteAllText(Path.Combine(server.Docs, "放上去的.md"), "在那台机器上写的\n");
        await two.Refresh(there);
        Assert.Contains(await two.Docs(), card => card.Path == "放上去的.md");
        foreach (var (library, place) in ((FileLibrary, PlaceId)[])[(one, here), (two, there)])
        {
            await library.Refresh(place);
            Assert.Null((await library.Status(place)).Trouble);
            Handy.Same(AllIn(server.Docs), AllIn(await library.Location(place)));
        }
        Assert.Equal(TroubleCode.BadCredentials, (await Refuses(() => Library(Scratch(), transport: new Web()).AddRemote("家里", origin, "错的"))).Code);
    }

    /// <summary>服务端重开过：位置不作数了，全看一遍，接着挂。</summary>
    [OwnFact]
    public async Task 重开以后接着听()
    {
        var first = new Own();
        var library = Library(Scratch(), transport: new Web(), pace: Slow);
        var place = (await library.AddRemote("家里", new Origin.WebDav($"http://127.0.0.1:{first.Port}/dav/", "书房"), Password)).Id;
        library.Start();
        await library.Create(place, "", "一", "春茶\n");
        await Handy.Until(() => Task.FromResult(File.Exists(Path.Combine(first.Docs, "一.md"))), "传上去", 20);
        await Task.Delay(500);
        var port = first.Port;
        first.Dispose();
        using var second = new Own(port);
        File.WriteAllText(Path.Combine(second.Docs, "一.md"), "春茶\n");
        File.WriteAllText(Path.Combine(second.Docs, "二.md"), "黄酒\n");
        await Handy.Until(async () => (await library.Docs()).Any(card => card.Path == "二.md"), "接上了，全看一遍", 40);
        Assert.Equal(2, (await library.Docs()).Count);
    }
}
