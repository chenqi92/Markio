using System.Text.Json;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>没存进去的字先留在应用自己这里，不丢。</summary>
public class RescueTests : LibraryBench
{
    [Fact]
    public async Task 没存进去的下次打开还在()
    {
        var desk = await Desk(("读书/茶.md", "春茶\n"));
        var opened = await desk.Library.Open(await desk.Id("读书/茶.md"));
        Assert.Null(opened.Rescue);
        await desk.Library.SetReadOnly(desk.Place, true);
        Assert.Equal(TroubleCode.ReadOnly, (await Refuses(() => desk.Library.Save(opened.Card.Id, "春茶一两\n", opened.Version))).Code);
        var one = Rescue.Of(opened.Card, "春茶一两\n", opened.Text, opened.Version);
        await desk.Library.Keep(one);

        // 几端写成一样的，放在应用自己的地方。
        var file = desk.Home.File($"库/drafts/{opened.Card.Id}.json");
        using (var json = JsonDocument.Parse(await File.ReadAllBytesAsync(file)))
        {
            Assert.Equal(["base", "date", "id", "name", "path", "place", "text", "version"], json.RootElement.EnumerateObject().Select(field => field.Name).Order(StringComparer.Ordinal));
            Assert.Equal(("春茶一两\n", "春茶\n", "读书/茶.md", desk.Place), (
                json.RootElement.GetProperty("text").GetString(), json.RootElement.GetProperty("base").GetString(),
                json.RootElement.GetProperty("path").GetString(), json.RootElement.GetProperty("place").GetGuid()));
        }

        // 换一次打开应用也还在。
        await desk.Library.DisposeAsync();
        var again = Library(desk.Home);
        Assert.Equal([one], await again.Rescues());
        var next = await again.Open(opened.Card.Id);
        Assert.Equal(("春茶\n", one), (next.Text, next.Rescue));
        await again.Discard(opened.Card.Id);
        Assert.Empty(await again.Rescues());
        Assert.Null((await again.Open(opened.Card.Id)).Rescue);
        Assert.Empty(Directory.GetFiles(desk.Home.File("库/drafts")));
        // 不要了两次也不报错。
        await again.Discard(opened.Card.Id);
    }

    /// <summary>勾一条待办也是存这一篇，存的不是留着的那些字，不能把它清掉。</summary>
    [Fact]
    public async Task 别处存了这一篇底稿还留着()
    {
        var desk = await Desk(("茶.md", "- [ ] 春茶\n"));
        var opened = await desk.Library.Open(await desk.Id("茶.md"));
        await desk.Library.Keep(Rescue.Of(opened.Card, "- [ ] 春茶一两\n", opened.Text, opened.Version));
        await desk.Edit("茶.md", "- [x] 春茶\n");
        Assert.Equal("- [ ] 春茶一两\n", Assert.Single(await desk.Library.Rescues()).Text);
    }

    [Fact]
    public async Task 最近没存进去的在前坏了的不管()
    {
        var desk = await Desk(("一.md", "1"), ("二.md", "2"));
        var now = DateTimeOffset.UtcNow;
        foreach (var (path, at) in (IEnumerable<(string, int)>)[("一.md", 0), ("二.md", 1)])
        {
            var opened = await desk.Library.Open(await desk.Id(path));
            await desk.Library.Keep(Rescue.Of(opened.Card, "改过", opened.Text, opened.Version) with { Date = now.AddMinutes(at) });
        }
        Assert.Equal(["二", "一"], (await desk.Library.Rescues()).Select(one => one.Name));
        await desk.Library.DisposeAsync();
        await File.WriteAllTextAsync(desk.Home.File($"库/drafts/{await IdIn(desk, "一")}.json"), "{坏了");
        Assert.Equal(["二"], (await Library(desk.Home).Rescues()).Select(one => one.Name));
    }

    private static async Task<string> IdIn(Desk desk, string name)
    {
        foreach (var file in Directory.GetFiles(desk.Home.File("库/drafts")))
        {
            using var json = JsonDocument.Parse(await File.ReadAllBytesAsync(file));
            if (json.RootElement.GetProperty("name").GetString() == name) return Path.GetFileNameWithoutExtension(file);
        }
        throw new InvalidOperationException($"没有 {name}");
    }

    [Fact]
    public async Task 原来那一篇没了就另写一篇()
    {
        var desk = await Desk(("读书/茶.md", "春茶\n"));
        var opened = await desk.Library.Open(await desk.Id("读书/茶.md"));
        var one = Rescue.Of(opened.Card, "春茶一两\n", opened.Text, opened.Version);
        await desk.Library.Keep(one);
        await desk.Library.Remove(desk.Place);
        await Refuses(() => desk.Library.Open(one.Id));
        var own = await desk.Library.AddOwn("随手记");
        var card = await desk.Library.Rebuild(one, own.Id);
        Assert.Equal(("茶.md", "春茶一两\n"), (card.Path, (await desk.Library.Open(card.Id)).Text));
        Assert.Empty(await desk.Library.Rescues());
    }

    /// <summary>没写成之前不许清掉。</summary>
    [Fact]
    public async Task 另写一篇没写成底稿还在()
    {
        var desk = await Desk(("茶.md", "春茶\n"));
        var opened = await desk.Library.Open(await desk.Id("茶.md"));
        var one = Rescue.Of(opened.Card, "春茶一两\n", opened.Text, opened.Version);
        await desk.Library.Keep(one);
        await desk.Library.SetReadOnly(desk.Place, true);
        await Refuses(() => desk.Library.Rebuild(one, desk.Place));
        Assert.Equal([one], await desk.Library.Rescues());
    }

    [Fact]
    public async Task 留不下要说出来()
    {
        var desk = await Desk(("茶.md", "春茶\n"));
        var opened = await desk.Library.Open(await desk.Id("茶.md"));
        // 占着这个名字的是个文件，文件夹建不起来。
        desk.Home.Put("占着", "库/drafts");
        await Refuses(() => desk.Library.Keep(Rescue.Of(opened.Card, "春茶一两\n", opened.Text, opened.Version)));
        Assert.Empty(await desk.Library.Rescues());
    }

    /// <summary>底稿还在往盘上写，那一次正好存成了。晚写完的不能又冒出来，下次打开会拿旧字去合。</summary>
    [Fact]
    public async Task 正留着的时候说不要了也算数()
    {
        var desk = await Desk(("茶.md", "春茶\n"));
        var opened = await desk.Library.Open(await desk.Id("茶.md"));
        for (var turn = 0; turn < 20; turn++)
        {
            var keeping = desk.Library.Keep(Rescue.Of(opened.Card, $"春茶一两 {turn}\n", opened.Text, opened.Version));
            await desk.Library.Discard(opened.Card.Id);
            await keeping;
            Assert.Empty(await desk.Library.Rescues());
            Assert.Empty(Directory.GetFiles(desk.Home.File("库/drafts")));
        }
    }

    [Fact]
    public async Task 连着留几次盘上的是最后那次()
    {
        var desk = await Desk(("茶.md", "春茶\n"));
        var opened = await desk.Library.Open(await desk.Id("茶.md"));
        for (var turn = 0; turn < 20; turn++)
        {
            // 前面那次长，写得慢。
            var texts = new[] { new string('长', 200_000), $"短 {turn}" };
            await Task.WhenAll(texts.Select(text => desk.Library.Keep(Rescue.Of(opened.Card, text, opened.Text, opened.Version))));
            Assert.Equal(texts[^1], Assert.Single(await desk.Library.Rescues()).Text);
            using var json = JsonDocument.Parse(await File.ReadAllBytesAsync(desk.Home.File($"库/drafts/{opened.Card.Id}.json")));
            Assert.Equal(texts[^1], json.RootElement.GetProperty("text").GetString());
        }
    }
}
