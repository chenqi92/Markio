using Xunit;

namespace Markio.Tests.Library;

public class FolderWatchTests : Bench
{
    [Fact]
    public async Task 别人动了才叫自己弄的不算()
    {
        var (disk, count) = (Scratch(), 0);
        disk.Put("春茶", "喝的/茶.md");
        using var watch = FolderWatch.Over(disk.Root, () => Interlocked.Increment(ref count));
        Assert.NotNull(watch);
        // 写到一半的、回收站里的，都不值得再看一遍。
        disk.Put("x", "喝的/.markio-tmp-1");
        disk.Put("x", ".markio/回收站/20261222-120000/茶.md");
        await Task.Delay(500);
        Assert.Equal(0, count);
        // 一阵子连着动的合成几声。
        for (var at = 0; at < 300; at++) disk.Put("x", $"喝的/{at}.md");
        await Handy.Until(() => Task.FromResult(count > 0), "新文件");
        await Task.Delay(500);
        Assert.InRange(count, 1, 5);
        // 换上去的看新名字。
        var before = count;
        File.Move(disk.File("喝的/.markio-tmp-1"), disk.File("喝的/茶.md"), overwrite: true);
        await Handy.Until(() => Task.FromResult(count > before), "换上去的");
    }

    [Fact]
    public void 没有的文件夹听不了() => Assert.Null(FolderWatch.Over("/没有这里", () => { }));
}
