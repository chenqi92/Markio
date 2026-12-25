using Xunit;

namespace Markio.Tests.Library;

/// <summary>
/// 跑更多种子：<c>MARKIO_SEEDS=500 MARKIO_FROM=100 dotnet test --filter SimulationTests</c>，重放一个再加 <c>MARKIO_LOG=文件</c>。
/// </summary>
public class SimulationTests
{
    internal static ulong From { get; } = ulong.TryParse(Environment.GetEnvironmentVariable("MARKIO_FROM"), out var from) ? from : 0;
    internal static int Seeds { get; } = int.TryParse(Environment.GetEnvironmentVariable("MARKIO_SEEDS"), out var seeds) ? seeds : 2;

    /// <summary><paramref name="seed"/> 给了就只跑这一个。</summary>
    internal static async Task Play(Func<Func<DateTimeOffset>, IFakeServer> server, bool losesBooks = false, int days = 30, ulong? seed = null, bool isMixed = false, bool isPlain = false, bool isRuled = false)
    {
        var (failures, holds, cuts, isBatched, shuffles, cleans, changes, brought) = (new List<string>(), 0, 0, false, 0, 0, 0, 0);
        var (from, count) = seed is { } only ? (only, 1) : (From, Seeds);
        for (var next = from; next < from + (ulong)count; next++)
        {
            using var world = new World(next, server, losesBooks, isMixed, isPlain, isRuled);
            try
            {
                await world.Play(days);
            }
            catch (Exception error)
            {
                failures.Add($"种子 {next}：{(error is InvalidOperationException ? error.Message : error)}");
                if (Environment.GetEnvironmentVariable("MARKIO_LOG") is { } file) File.WriteAllLines(file, world.Log);
            }
            (holds, cuts, isBatched) = (holds + world.Holds, cuts + world.Cuts, world.IsBatched);
            (shuffles, changes, brought) = (shuffles + world.Shuffles, changes + world.Changes, brought + world.Brought);
            if (world.IsClean) cleans++;
        }
        Assert.True(failures.Count == 0, string.Join('\n', failures));
        if (Environment.GetEnvironmentVariable("MARKIO_LOG") is { } counts) File.AppendAllText(counts + ".counts", $"{count} 个种子，半路关掉 {cuts} 次，整夹挪过 {shuffles} 次，没留过副本的 {cleans} 个，换过 {changes} 次设置，点开取过 {brought} 个\n");
        Assert.True(!isRuled || changes > 0, "没换过设置：没测到");
        Assert.True(!isBatched || holds > 0 && cuts > 0, $"只收不推 {holds} 趟，半路关掉 {cuts} 次：没测到");
    }

    [Fact]
    public Task 样样都会的服务器() => Play(now => new FakeDav(now: now), losesBooks: true);

    [Fact]
    public Task 只有写的时候认版本() => Play(now => new FakeDav(new() { GuardsDelete = false, GuardsMove = false, Tears = true, TellsTag = false }, now));

    [Fact]
    public Task 不认版本但能换名字() => Play(now => new FakeDav(new() { GuardsPut = false, GuardsDelete = false, GuardsMove = false }, now));

    [Fact]
    public Task 什么都不会的服务器() => Play(now => new FakeDav(new() { GuardsPut = false, GuardsDelete = false, GuardsMove = false, CanMove = false, Tears = true }, now));

    [Fact]
    public Task 认条件的S3() => Play(now => new FakeS3(now: now), losesBooks: true);

    [Fact]
    public Task 不认条件的S3() => Play(now => new FakeS3(new() { GuardsPut = false, GuardsDelete = false }, now: now));

    [Fact]
    public Task 连标记都不给的服务器() =>
        Play(now => new FakeDav(new() { Tag = null, GuardsPut = false, GuardsDelete = false, GuardsMove = false, Tears = true, TellsTag = false }, now));

    /// <summary>三台设备，四十轮，对面是真的 git。</summary>
    [GitTheory, InlineData("sha1"), InlineData("sha256")]
    public Task Git仓库(string format) => Play(_ => new FakeGit(format), losesBooks: true, days: 40);

    [GitFact]
    public Task Git仓库有的磁盘不分大小写() => Play(_ => new FakeGit(), days: 40, isMixed: true);

    /// <summary>三台设备，四十轮，对面是照文档写的假网盘。</summary>
    /// <remarks>单位的一页只给三个，列一夹的时候也是：要翻页的都翻得到底。</remarks>
    [GitTheory, InlineData(true, false), InlineData(true, true), InlineData(false, false)]
    public Task 网盘(bool isOne, bool isWork) => Play(_ => new FakeCloud(isOne, isWork, more: isWork ? "page=3" : ""), losesBooks: true, days: 40);

    /// <summary>单位的盘，上传、下载都要另外带那台主机的令牌。换令牌的那一步也会断。</summary>
    [GitFact]
    public Task 单位的盘要带令牌() => Play(_ => new FakeCloud(isOne: true, isWork: true, more: $"host={FakeCloud.Host}&content=host"), losesBooks: true, days: 40);

    [GitTheory, InlineData(true), InlineData(false)]
    public Task 网盘和磁盘都不分大小写(bool isOne) => Play(_ => new FakeCloud(isOne), days: 40, isMixed: true);

    /// <summary>只在说好的几篇里添行、换行、删行：没丢还不够，一句都不能写成两句，删掉的一句都不能回来。</summary>
    [GitTheory, InlineData(0), InlineData(1), InlineData(2), InlineData(3), InlineData(4)]
    public Task 一句都不多一句都不少(int kind) => Play(now => kind switch
    {
        0 => new FakeCloud(isOne: true), 1 => new FakeCloud(isOne: true, isWork: true, isMute: true), 2 => new FakeCloud(isOne: false), 3 => new FakeGit(), _ => new FakeDav(now: now),
    }, days: 40, isPlain: true);

    /// <summary>一边同步，一边随便换方向、勾文件夹、写不要哪些、附件什么时候取，还有点开取、挪没取的、半路被关掉：五种来源都一样，管着的一直和对面一样，都换回来以后一个字不少。最后两种是名字只差大小写的混着用。</summary>
    [GitTheory, InlineData(0), InlineData(1), InlineData(2), InlineData(3), InlineData(4), InlineData(5), InlineData(6), InlineData(7), InlineData(8)]
    public Task 设置一直在换(int kind) => Play(now => kind switch
    {
        0 or 7 => new FakeDav(now: now), 8 => new FakeCloud(isOne: true), 1 => new FakeS3(now: now), 2 => new FakeGit(), 3 => new FakeCloud(isOne: true), 4 => new FakeCloud(isOne: false),
        5 => new FakeDav(new() { GuardsPut = false, GuardsDelete = false, GuardsMove = false, CanMove = false, Tears = true }, now), _ => new FakeS3(new() { GuardsPut = false, GuardsDelete = false }, now: now),
    }, losesBooks: kind < 5, days: 40, isMixed: kind > 6, isRuled: true);

    [Fact]
    public Task 有的磁盘不分大小写() => Play(now => new FakeDav(now: now), isMixed: true);

    [Fact]
    public Task 有的磁盘不分大小写服务器又什么都不会() =>
        Play(now => new FakeDav(new() { GuardsPut = false, GuardsDelete = false, GuardsMove = false, CanMove = false, Tears = true }, now), isMixed: true);
}
