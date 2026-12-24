using Markio.Tests.Writing;
using Xunit;

namespace Markio.Tests.Model;

public class LayersTests
{
    private enum Answer { None, Yes }

    /// <summary>假的对话框，和系统的一样：开着一个的时候再开就抛错。</summary>
    private sealed class Box(string name, List<string> seen)
    {
        private static Box? open;
        private TaskCompletionSource<Answer>? waiting;

        public Task<Answer> Show()
        {
            if (open is not null) throw new InvalidOperationException("同时只能开一个");
            open = this;
            seen.Add($"开{name}");
            waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return waiting.Task;
        }

        public void Hide() => End(Answer.None);

        public void End(Answer answer)
        {
            if (open != this) return;
            open = null;
            seen.Add($"收{name}");
            waiting!.SetResult(answer);
        }
    }

    private static async Task Settle()
    {
        for (var round = 0; round < 5; round++) await Task.Delay(1);
    }

    private static void On(Func<Layers, List<string>, Func<string, Box>, Task> work) => Loop.Run(() =>
    {
        var seen = new List<string>();
        return work(new Layers(), seen, name => new Box(name, seen));
    });

    private static Task<Answer> Open(Layers layers, Box box) => layers.Show(box, box.Show, box.Hide);

    [Fact]
    public void 后开的关了先开的再回来() => On(async (layers, seen, box) =>
    {
        var (settings, name) = (box("设置"), box("改名"));
        var first = Open(layers, settings);
        var second = Open(layers, name);
        await Settle();
        Assert.Equal(["开设置", "收设置", "开改名"], seen);
        Assert.False(first.IsCompleted);
        name.End(Answer.Yes);
        Assert.Equal(Answer.Yes, await second);
        // 下面的还要回来，键盘先别还给对话框底下。
        Assert.False(layers.IsEmpty);
        await Settle();
        Assert.Equal("开设置", seen[^1]);
        Assert.False(first.IsCompleted);
        settings.End(Answer.None);
        Assert.Equal(Answer.None, await first);
    });

    [Fact]
    public void 一连开几个最后的在最上面() => On(async (layers, seen, box) =>
    {
        var all = ((string[])["一", "二", "三"]).Select(box).ToList();
        var answers = all.Select(it => Open(layers, it)).ToList();
        await Settle();
        Assert.Equal("开三", seen[^1]);
        foreach (var at in (int[])[2, 1, 0])
        {
            Assert.Equal($"开{"一二三"[at]}", seen[^1]);
            all[at].End(Answer.Yes);
            Assert.Equal(Answer.Yes, await answers[at]);
            await Settle();
        }
    });

    /// <summary>按下“好”的同时又开了一个，按过的算数，不能再问一遍。</summary>
    [Fact]
    public void 已经答过的不再摆回来() => On(async (layers, seen, box) =>
    {
        var (one, two) = (box("一"), box("二"));
        var first = Open(layers, one);
        one.End(Answer.Yes);
        var second = Open(layers, two);
        Assert.Equal(Answer.Yes, await first);
        await Settle();
        Assert.Equal("开二", seen[^1]);
        two.Hide();
        await second;
        Assert.Single(seen, "开一");
    });

    /// <summary>连服务器连上了，正好被别的盖着，不用再摆出来。</summary>
    [Fact]
    public void 盖着的时候办完了就不回来了() => On(async (layers, seen, box) =>
    {
        var (form, ask) = (box("表单"), box("问"));
        var (first, second) = (Open(layers, form), Open(layers, ask));
        await Settle();
        layers.Close(form);
        Assert.Equal(Answer.None, await first);
        ask.End(Answer.Yes);
        await second;
        await Settle();
        Assert.Single(seen, "开表单");
        // 开着的直接收起来。
        var third = Open(layers, form);
        layers.Close(form);
        Assert.Equal(Answer.None, await third);
        Assert.Equal("收表单", seen[^1]);
    });

    [Fact]
    public void 开不出来的不挡着别的() => On(async (layers, seen, box) =>
    {
        await Assert.ThrowsAsync<IOException>(() => layers.Show(new object(), Task<Answer> () => throw new IOException("坏了"), () => { }));
        var fine = box("好的");
        var answer = Open(layers, fine);
        await Settle();
        fine.End(Answer.Yes);
        Assert.Equal(Answer.Yes, await answer);
    });
}
