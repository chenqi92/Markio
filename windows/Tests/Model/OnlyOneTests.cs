using System.Collections.Concurrent;
using Markio.Tests.Library;
using Xunit;

namespace Markio.Tests.Model;

public class OnlyOneTests
{
    private readonly string home = $"/测试/{Guid.NewGuid():N}";
    private readonly BlockingCollection<IReadOnlyList<string>> heard = [];

    /// <summary>等不到的等这么久就够了；等得到的多等一会儿，机器忙的时候也不冤枉它。</summary>
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(400), Long = TimeSpan.FromSeconds(10);

    private bool Hear(IReadOnlyList<string> words)
    {
        heard.Add(words);
        return true;
    }

    private IReadOnlyList<string>? Next() => heard.TryTake(out var words, TimeSpan.FromSeconds(5)) ? words : null;

    [Fact]
    public async Task 后来的把话说给头一个()
    {
        using var first = OnlyOne.Claim(home, Hear);
        Assert.NotNull(first);
        Assert.Null(OnlyOne.Claim(home, Hear));
        Assert.True(await OnlyOne.Tell(home, [@"C:\笔记\春茶.md", "带 空格\n换行"], Long));
        Assert.Equal([@"C:\笔记\春茶.md", "带 空格\n换行"], Next());
        // 说过一回，接着还听得见。什么都没带的也要叫到前面来。
        Assert.True(await OnlyOne.Tell(home, [], Long));
        Assert.Equal([], Next());
    }

    [Fact]
    public async Task 走了就让给别人()
    {
        OnlyOne.Claim(home, Hear)!.Dispose();
        Assert.False(await OnlyOne.Tell(home, [], Short));
        using var next = OnlyOne.Claim(home, Hear);
        Assert.NotNull(next);
    }

    [Fact]
    public void 不是同一套资料的各开各的()
    {
        using var one = OnlyOne.Claim(home, Hear);
        using var other = OnlyOne.Claim(home + "另一套", Hear);
        Assert.NotNull(other);
    }

    [Fact]
    public async Task 开着一个就交给它自己不开()
    {
        using var first = await OnlyOne.Enter(home, ["甲"], Hear, Short);
        Assert.NotNull(first);
        Assert.Empty(heard);
        Assert.Null(await OnlyOne.Enter(home, ["乙"], Hear, Long));
        Assert.Equal(["乙"], Next());
    }

    /// <summary>头一个窗口已经关了，还在传最后几个文件。这时候再点图标，不能点了没反应。</summary>
    [Fact]
    public async Task 头一个正在走就等它走了自己开()
    {
        var first = OnlyOne.Claim(home, _ => false);
        var second = OnlyOne.Enter(home, ["乙"], Hear, TimeSpan.FromSeconds(20));
        await Task.Delay(500);
        Assert.False(second.IsCompleted);
        first!.Dispose();
        using var mine = await second;
        Assert.NotNull(mine);
        Assert.Empty(heard);
    }

    /// <summary>头一个卡死了，不能跟着一直等。</summary>
    [Fact]
    public async Task 头一个不答应也不一直等()
    {
        using var first = OnlyOne.Claim(home, _ => false);
        Assert.Null(await OnlyOne.Enter(home, [], Hear, Short).WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task 几个一起来都听得见()
    {
        using var first = OnlyOne.Claim(home, Hear);
        var told = await Task.WhenAll(Enumerable.Range(0, 8).Select(it => OnlyOne.Tell(home, [$"{it}"], Long)));
        Assert.All(told, Assert.True);
        Assert.Equal(Enumerable.Range(0, 8).Select(it => $"{it}"), Enumerable.Range(0, 8).Select(_ => Next()![0]).Order());
    }

    /// <summary>听的那一头出了错，不许从此就聋了。</summary>
    [Fact]
    public async Task 听的人出错了还接着听()
    {
        using var first = OnlyOne.Claim(home, words =>
        {
            if (words.Count > 0) throw new InvalidOperationException("坏了");
            return Hear(words);
        });
        await OnlyOne.Tell(home, ["坏"], Short);
        Assert.True(await OnlyOne.Tell(home, [], Long));
        Assert.Equal([], Next());
    }
}
