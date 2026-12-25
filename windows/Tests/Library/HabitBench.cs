using Xunit;

namespace Markio.Tests.Library;

/// <summary>五种来源都要跑一遍的。本机没有那个假服务的，只跑进程里的两种。</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class KindsAttribute(params int[] more) : Xunit.Sdk.DataAttribute
{
    /// <summary>后面再跟一个数，从 0 数到它前面。</summary>
    public override IEnumerable<object[]> GetData(System.Reflection.MethodInfo test)
    {
        var kinds = FakeHost.Program is null ? 2 : 5;
        for (var kind = 0; kind < kinds; kind++)
        {
            if (more.Length == 0) yield return [kind];
            else for (var at = 0; at < more[0]; at++) yield return [kind, at];
        }
    }
}

/// <summary>一处来源自己的设置那几组测试都要用的：一台照设置来，另一台什么都同步，当作别处。</summary>
public abstract class HabitBench : LibraryBench
{
    private protected static readonly string[] Names = ["WebDAV", "S3", "Git", "OneDrive", "Dropbox"];

    private protected IFakeServer Server(int kind) => kind switch
    {
        0 => new FakeDav(), 1 => new FakeS3(), 2 => Own(new FakeGit()), 3 => Own(new FakeCloud(isOne: true)), _ => Own(new FakeCloud(isOne: false)),
    };

    private protected static Dictionary<string, string> Notes { get; } = new(Paths.It)
    {
        ["清单.md"] = Handy.Lines(1, 6), ["茶/一.md"] = Handy.Lines(10, 16), ["茶/二.md"] = Handy.Lines(20, 26), ["茶/图/壶.png"] = "壶", ["工作/会议.md"] = Handy.Lines(30, 36),
        ["工作/旧/存.md"] = Handy.Lines(40, 46), ["工作/旧/档.md"] = Handy.Lines(50, 56), ["草稿/想法.md"] = Handy.Lines(60, 66),
    };

    /// <summary>两台都有一样的几篇，都核实过了，才换上这份设置。</summary>
    private protected async Task<(IFakeServer Server, Rig One, Rig Two)> Pair(int kind, Habits? habits = null)
    {
        var server = Server(kind);
        var (one, two) = (Own(new Rig(server)), Own(new Rig(server) { Name = "手机" }));
        two.Put(Notes);
        await Settle(two);
        await Settle(one);
        one.Habits = habits ?? new Habits();
        await Settle(one);
        return (server, one, two);
    }

    /// <summary>来回同步到没事可做。</summary>
    private protected static async Task<Engine.Report> Settle(Rig device, bool isFine = true)
    {
        for (var turn = 0; turn < 8; turn++)
        {
            device.Clock.Pass(61);
            var report = await device.Sync();
            if (isFine) Assert.True(report is { Stopped: null, Refused: null } && report.Troubles.Count == 0, $"{report.Stopped?.Message}{report.Refused}{string.Join('\n', report.Troubles)}");
            if (!report.DidWork) return report;
        }
        throw new InvalidOperationException("同步停不下来");
    }

    /// <summary>几台轮着同步，到都没事可做。</summary>
    private protected static async Task Calm(params Rig[] devices)
    {
        for (var turn = 0; turn < 12; turn++)
        {
            var isQuiet = true;
            foreach (var device in devices)
            {
                device.Clock.Pass(61);
                isQuiet &= !(await device.Sync()).DidWork;
            }
            if (isQuiet) return;
        }
        throw new InvalidOperationException("同步停不下来");
    }

    private protected static void Move(Rig device, string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(device.Disk.File(to))!);
        if (Directory.Exists(device.Disk.File(from))) Directory.Move(device.Disk.File(from), device.Disk.File(to));
        else File.Move(device.Disk.File(from), device.Disk.File(to));
    }

    private protected static void Delete(Rig device, string path) => File.Delete(device.Disk.File(path));

    /// <summary>只要这些文件夹。</summary>
    private protected static Habits Only(params string[] folders) => new() { Folders = folders.Aggregate(FolderTicks.All.With("", false), (all, folder) => all.With(folder, true)) };

    /// <summary>除了这些都要。</summary>
    private protected static Habits Without(params string[] folders) => new() { Folders = folders.Aggregate(FolderTicks.All, (all, folder) => all.With(folder, false)) };

    /// <summary>一夹里面的，或者别处的。</summary>
    private protected static Dictionary<string, string> Under(IReadOnlyDictionary<string, string> all, params string[] folders) =>
        new(all.Where(one => folders.Any(folder => Paths.IsInside(one.Key, folder))), Paths.It);

    /// <summary>每一行都还在。</summary>
    private protected static void Holds(IEnumerable<string> lines, IReadOnlyDictionary<string, string> all)
    {
        var there = all.Values.SelectMany(text => text.Split('\n')).ToHashSet();
        var lost = lines.SelectMany(text => text.Split('\n')).Where(line => line.Length > 0 && !there.Contains(line)).ToList();
        Assert.True(lost.Count == 0, $"丢了：{string.Join('、', lost)}");
    }
}
