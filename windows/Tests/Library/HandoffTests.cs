using System.Text;
using Markio.Text;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>带走几篇：抄出去的离开资料库也用得了，原来的一个字节都不动。</summary>
public class HandoffTests : LibraryBench
{
    private static readonly Dictionary<string, byte[]> Files = new()
    {
        ["项目/周报.md"] = Bytes("# 周报\n\n![图](图/1.png) ![[1.png]] [[计划#目标]]\n\n```server\npassword: NOPE7391\n```\n\n完\n"),
        ["项目/计划.md"] = Bytes("# 计划\r\n\r\n## 目标\r\n\r\n![](/公用/1.png) [[没带的]]\r\n"),
        ["项目/图/1.png"] = [1, 2, 3], ["公用/1.png"] = [4, 5, 6], ["没带的.md"] = Bytes("无关 NOPE"), ["项目/没用到.png"] = [7],
    };

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private sealed class Steps(Action<int> told) : IProgress<(int Done, int All)>
    {
        public void Report((int Done, int All) value) => told(value.Done);
    }

    private async Task<(Desk Desk, string Out)> Start(Dictionary<string, byte[]> files)
    {
        var (home, folder) = (Scratch(), Scratch());
        foreach (var (path, data) in files) Put(folder, path, data);
        var library = Library(home);
        var place = (await library.AddFolder(folder.Root, "资料")).Id;
        await library.Refresh(place);
        return (new Desk(library, place, home, folder), Scratch().Root);
    }

    private static void Put(Scratch folder, string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(folder.File(path))!);
        File.WriteAllBytes(folder.File(path), data);
    }

    private static Dictionary<string, byte[]> All(string root) =>
        Directory.GetFiles(root, "*", SearchOption.AllDirectories).ToDictionary(file => Path.GetRelativePath(root, file).Replace('\\', '/'), File.ReadAllBytes);

    private static void Untouched(Desk desk, Dictionary<string, byte[]> files)
    {
        var now = All(desk.Folder.Root);
        Assert.Equal(files.Keys.Order(StringComparer.Ordinal), now.Keys.Order(StringComparer.Ordinal));
        foreach (var (path, data) in files) Assert.Equal(data, now[path]);
    }

    [Fact]
    public async Task 离开原来的文件夹也看得到()
    {
        var (desk, away) = await Start(Files);
        var plan = await desk.Library.Outgoing([await desk.Id("项目/周报.md"), await desk.Id("项目/计划.md")]);
        Assert.Equal(["周报.md", "计划.md", "图/1.png", "附件/1.png"], plan.Files.Select(file => file.Goal));
        Assert.Equal((1, "[[没带的]]", Handoff.Why.Doc), (plan.Secrets, Assert.Single(plan.Missed).Link, plan.Missed[0].Why));
        Assert.Empty(All(away));
        var steps = new List<int>();
        var made = await desk.Library.HandOff(plan, away, "给同事", progress: new Steps(steps.Add));
        Untouched(desk, Files);
        Assert.Equal([1, 2, 3, 4], steps);
        Assert.Equal(Path.Combine(away, "给同事"), made);
        var all = All(made);
        Assert.Equal("# 周报\n\n![图](图/1.png) ![](图/1.png) [计划#目标](计划.md#目标)\n\n完\n", Encoding.UTF8.GetString(all["周报.md"]));
        Assert.Equal("# 计划\r\n\r\n## 目标\r\n\r\n![](附件/1.png) [[没带的]]\r\n", Encoding.UTF8.GetString(all["计划.md"]));
        Assert.Equal(([1, 2, 3], [4, 5, 6]), (all["图/1.png"], all["附件/1.png"]), (one, other) => one.Item1.SequenceEqual(other.Item1) && one.Item2.SequenceEqual(other.Item2));
        Assert.DoesNotContain(all.Values, data => Encoding.UTF8.GetString(data).Contains("NOPE"));
        // 原来的整个搬走，另一台电脑当一个新的资料库打开，链接和图都找得到。
        Directory.Move(desk.Folder.Root, Path.Combine(away, "搬走了"));
        Directory.CreateDirectory(desk.Folder.Root);
        var other = Library(Scratch());
        var place = (await other.AddFolder(made)).Id;
        await other.Refresh(place);
        var report = (await other.Docs()).Single(card => card.Path == "周报.md");
        Assert.Equal(["计划.md"], (await other.Follow("计划.md", report.Id)).Select(card => card.Path));
        Assert.Equal("图/1.png", await other.Locate("图/1.png", report.Id));
    }

    [Fact]
    public async Task 名字有人用了就编号不并进去()
    {
        var (desk, away) = await Start(Files);
        var plan = await desk.Library.Outgoing([await desk.Id("项目/周报.md")]);
        Directory.CreateDirectory(Path.Combine(away, "周报"));
        File.WriteAllText(Path.Combine(away, "周报", "别人的.txt"), "别人的");
        Assert.Equal("周报 2", Path.GetFileName(await desk.Library.HandOff(plan, away, "周报")));
        var made = await desk.Library.HandOff(plan, away, "周报", new HashSet<string> { "项目/图/1.png" });
        Assert.Equal("周报 3", Path.GetFileName(made));
        Assert.Equal(["别人的.txt"], All(Path.Combine(away, "周报")).Keys);
        var all = All(made);
        Assert.False(all.ContainsKey("图/1.png"));
        Assert.Contains("![图](图/1.png)", Encoding.UTF8.GetString(all["周报.md"]));
        Untouched(desk, Files);
    }

    [Fact]
    public async Task 出了错和停下来都不留半个()
    {
        var (desk, away) = await Start(Files);
        var plan = await desk.Library.Outgoing([await desk.Id("项目/周报.md")]);
        // 看完以后图没了。
        File.Delete(desk.Folder.File("项目/图/1.png"));
        await Refuses(() => desk.Library.HandOff(plan, away, "周报"));
        Assert.Empty(Directory.GetFileSystemEntries(away));
        await Refuses(() => desk.Library.HandOff(plan, Path.Combine(away, "没有这里"), "周报"));
        Assert.Empty(Directory.GetFileSystemEntries(away));
        // 抄到一半取消。
        var many = Enumerable.Range(0, 300).ToDictionary(at => $"图/{at}.png", _ => new byte[2000]);
        many["目录.md"] = Bytes(string.Concat(Enumerable.Range(0, 300).Select(at => $"![](图/{at}.png)\n")));
        (desk, away) = await Start(many);
        plan = await desk.Library.Outgoing([await desk.Id("目录.md")]);
        Assert.Equal(301, plan.Files.Count);
        using var stop = new CancellationTokenSource();
        var done = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => desk.Library.HandOff(plan, away, "一堆", progress: new Steps(at =>
        {
            done = at;
            if (at == 5) stop.Cancel();
        }), cancel: stop.Token));
        Assert.Equal(5, done);
        Assert.Empty(Directory.GetFileSystemEntries(away));
        Untouched(desk, many);
    }

    /// <summary>绕着链接进来的也认得出。</summary>
    [Fact]
    public async Task 不能放进自己的来源里()
    {
        var (desk, away) = await Start(Files);
        var plan = await desk.Library.Outgoing([await desk.Id("项目/周报.md")]);
        await Refuses(() => desk.Library.HandOff(plan, desk.Folder.File("项目"), "周报"));
        await Refuses(() => desk.Library.HandOff(plan, desk.Folder.Root, "周报"));
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(Path.Combine(away, "近路"), desk.Folder.Root);
            await Refuses(() => desk.Library.HandOff(plan, Path.Combine(away, "近路/项目"), "周报"));
        }
        Untouched(desk, Files);
    }

    [Fact]
    public async Task 编码照旧指到外面去的链接不跟()
    {
        var secret = Scratch();
        secret.Put("外面的", "a.png");
        var text = TextCodec.Encode("甲 ![](图/a.png) ![](b.png)\r\n", TextEncoding.Gb18030);
        var (desk, away) = await Start(new() { ["甲.md"] = text, ["b.png"] = [9] });
        if (!OperatingSystem.IsWindows()) Directory.CreateSymbolicLink(desk.Folder.File("图"), secret.Root);
        // 原来是只读的，抄出去那份改得动。
        File.SetAttributes(desk.Folder.File("b.png"), FileAttributes.ReadOnly);
        await desk.Library.Refresh(desk.Place);
        var plan = await desk.Library.Outgoing([await desk.Id("甲.md")]);
        Assert.Equal(["甲.md", "b.png"], plan.Files.Select(file => file.Path));
        Assert.Equal("![](图/a.png)", Assert.Single(plan.Missed).Link);
        var made = await desk.Library.HandOff(plan, away, "甲");
        Assert.Equal(text, File.ReadAllBytes(Path.Combine(made, "甲.md")));
        Assert.False(File.GetAttributes(Path.Combine(made, "b.png")).HasFlag(FileAttributes.ReadOnly));
        File.SetAttributes(desk.Folder.File("b.png"), FileAttributes.Normal);
    }
}
