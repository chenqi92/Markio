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
    internal static async Task Play(Func<Func<DateTimeOffset>, IFakeServer> server, bool losesBooks = false, int days = 30, ulong? seed = null, bool isMixed = false)
    {
        var (failures, holds, cuts, isBatched) = (new List<string>(), 0, 0, false);
        var (from, count) = seed is { } only ? (only, 1) : (From, Seeds);
        for (var next = from; next < from + (ulong)count; next++)
        {
            using var world = new World(next, server, losesBooks, isMixed);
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
        }
        Assert.True(failures.Count == 0, string.Join('\n', failures));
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

    [Fact]
    public Task 有的磁盘不分大小写() => Play(now => new FakeDav(now: now), isMixed: true);

    [Fact]
    public Task 有的磁盘不分大小写服务器又什么都不会() =>
        Play(now => new FakeDav(new() { GuardsPut = false, GuardsDelete = false, GuardsMove = false, CanMove = false, Tears = true }, now), isMixed: true);
}
