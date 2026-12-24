using System.Text.RegularExpressions;
using Xunit;
using Dice = Markio.Tests.Text.Dice;

namespace Markio.Tests.Library;

/// <summary>
/// 两台设备，仓库里写明不要一个文件夹、有一种文件要放进大文件。文件在里外挪来挪去、边挪边改、抄几份、删掉，网也时断时续：没有被人亲手删掉的话，一句都不能没了；进过仓库的，也不能从仓库里没了。
/// </summary>
/// <remarks>种子和 <see cref="SimulationTests"/> 一样给。</remarks>
public partial class GitWanderTests : GitBench
{
    private static readonly string[] Names = ["一.md", "二.md", "读书/一.md", "读书/二.md", "草稿/一.md", "草稿/二.md", "草稿/深/一.md", "大/图.psd", "图.psd", "图.png"];

    [GeneratedRegex("〔(\\d+)〕")]
    private static partial Regex Marks();

    private static IEnumerable<int> Tokens(string text) => Marks().Matches(text).Select(match => int.Parse(match.Groups[1].Value));

    private static string Shape(IReadOnlyDictionary<string, string> all) => string.Join(' ', all.OrderBy(one => one.Key, StringComparer.Ordinal).Select(one => $"{one.Key}={string.Join(',', Tokens(one.Value))}"));

    private static bool IsOut(string path) => path.StartsWith("草稿/", StringComparison.Ordinal) || path.StartsWith("大/", StringComparison.Ordinal);

    [GitFact]
    public async Task 挪来挪去一句也不丢()
    {
        for (var seed = SimulationTests.From; seed < SimulationTests.From + (ulong)SimulationTests.Seeds * 2; seed++)
        {
            var log = new List<string>();
            try
            {
                await Wander(new Dice(seed + 77), log);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                if (Environment.GetEnvironmentVariable("MARKIO_LOG") is { } file) File.WriteAllLines(file, log);
                Assert.Fail($"种子 {seed}：{error.Message}\n{string.Join('\n', log)}");
            }
        }
    }

    private async Task Wander(Dice dice, List<string> log)
    {
        var server = Git();
        server.Commit((".gitignore", "草稿/\n", GitEntry.Plain), (".gitattributes", "大/*.psd filter=lfs\n", GitEntry.Plain), ("底.md", "一直在\n", GitEntry.Plain));
        Rig[] devices = [Device(server), Device(server, "手机")];
        var (alive, pushed, count) = (new HashSet<int>(), new HashSet<int>(), 0);
        // 挪走以后老地方又写了别的：仓库里那一处换成新的，是人自己盖掉的。
        var (moved, covered) = (new HashSet<(string, string)>(), new HashSet<int>());
        // 在应用外面挪到不推的地方、又换了名字、又改了内容，三样一起就认不出来了，照删除算。
        var renamed = new HashSet<(string, string)>();
        foreach (var device in devices) await Fine(device);
        for (var step = 0; step < 40; step++)
        {
            var device = devices[dice.Roll(0, 1)];
            var here = device.Disk.All();
            here.Remove("底.md");
            var (name, roll) = (Names[dice.Roll(0, Names.Length - 1)], dice.Roll(0, 99));
            var from = here.Count == 0 ? null : here.Keys.Order(StringComparer.Ordinal).ElementAt(dice.Roll(0, here.Count - 1));
            void Cover()
            {
                if (moved.Remove((device.Name, name))) covered.UnionWith(Tokens(server.All.GetValueOrDefault(name) ?? ""));
            }

            switch (roll)
            {
                case < 35:
                    alive.Add(++count);
                    log.Add($"{device.Name}：写 {name} 〔{count}〕");
                    Cover();
                    if (IsOut(name) && renamed.Contains((device.Name, name))) covered.UnionWith(Tokens(here[name]));
                    device.Put(name, $"{here.GetValueOrDefault(name)}\n〔{count}〕\n");
                    break;
                case < 55 when from is not null && !here.ContainsKey(name):
                    log.Add($"{device.Name}：挪 {from} → {name}");
                    Directory.CreateDirectory(Path.GetDirectoryName(device.Disk.File(name))!);
                    Cover();
                    moved.Add((device.Name, from));
                    if (renamed.Remove((device.Name, from)) || Paths.Name(from) != Paths.Name(name)) renamed.Add((device.Name, name));
                    if (IsOut(name) && renamed.Contains((device.Name, name)) && server.All.GetValueOrDefault(from) != here[from]) covered.UnionWith(Tokens(here[from]));
                    File.Move(device.Disk.File(from), device.Disk.File(name));
                    break;
                case < 60 when from is not null && !here.ContainsKey(name):
                    log.Add($"{device.Name}：抄 {from} → {name}");
                    Cover();
                    device.Put(name, here[from]);
                    break;
                case < 65 when from is not null:
                    log.Add($"{device.Name}：删 {from} {string.Join(',', Tokens(here[from]))}");
                    alive.ExceptWith(Tokens(here[from]));
                    renamed.Remove((device.Name, from));
                    File.Delete(device.Disk.File(from));
                    break;
                default:
                    var (kind, isHolding, isPausing) = (dice.Roll(0, 9), dice.Roll(0, 9) < 2, dice.Roll(0, 9) < 2);
                    var left = dice.Roll(1, 6);
                    server.Plan = kind > 2 ? null : _ => --left != 0 ? null : kind == 0 ? new Fault.Lost() : kind == 1 ? new Fault.ReplyLost() : new Fault.Status(500);
                    log.Add($"{device.Name}：同步 {(kind > 2 ? "" : $"第 {left} 个请求出岔子 {kind}")}{(isHolding ? " 只收" : "")}{(isPausing ? " 等停笔" : "")}");
                    var before = server.All;
                    try
                    {
                        // 人不一定马上答；答的都说不是真删的，这样谁少了都看得出来。
                        await device.Sync(isHolding: isHolding, pause: isPausing ? TimeSpan.FromMinutes(10) : default);
                    }
                    catch (Exception error) when (error is Trouble or Refused)
                    {
                        log.Add($"    {error.Message}");
                    }
                    server.Plan = null;
                    var after = server.All;
                    foreach (var path in before.Keys.Union(after.Keys).Order(StringComparer.Ordinal).Where(path => before.GetValueOrDefault(path) != after.GetValueOrDefault(path)))
                    {
                        log.Add($"    仓库 {path}：{string.Join(',', Tokens(before.GetValueOrDefault(path) ?? ""))} → {(after.TryGetValue(path, out var now) ? string.Join(',', Tokens(now)) : "没了")}");
                    }
                    break;
            }
            Whole($"第 {step} 步");
        }
        log.Add("—— 网好了 ——");
        var stuck = Paths.Set();
        for (var round = 0; ; round++)
        {
            var isQuiet = true;
            stuck.Clear();
            foreach (var device in devices)
            {
                device.Clock.Pass(700);
                var report = await device.Sync(isApproving: true);
                Assert.True(report.Stopped is null && report.Refused is null, $"{report.Stopped?.Message}{report.Refused}");
                log.Add($"{device.Name}：同步，仓库 {Shape(server.All)}；这里 {Shape(device.Disk.All())}{(report.Held.Count > 0 ? $"；问 {string.Join('、', report.Held)}" : "")}{(report.Clashes.Count > 0 ? $"；冲突 {string.Join('、', report.Clashes)}" : "")}");
                foreach (var (path, why) in report.Troubles) log.Add($"    {device.Name} {path}：{why}");
                Assert.All(report.Troubles, one => Assert.True(one.Value.Contains("LFS") || one.Value.Contains("推不上去"), $"{one}"));
                stuck.UnionWith(report.Troubles.Keys);
                isQuiet &= !report.DidWork && report.Held.Count == 0 && report.Pulled.Count == 0;
            }
            if (isQuiet) break;
            Assert.True(round < 12, "停不下来");
        }
        Whole("最后");
        var there = server.All;
        foreach (var device in devices)
        {
            var here = device.Disk.All();
            foreach (var path in here.Keys.Union(there.Keys, Paths.It))
            {
                // 照规矩不推的只在自己这里；推不上去的说过了。
                if (stuck.Contains(path) || IsOut(path) && !there.ContainsKey(path)) continue;
                Assert.True(here.GetValueOrDefault(path) == there.GetValueOrDefault(path), $"{device.Name} {path}：这里 {here.GetValueOrDefault(path)}，对面 {there.GetValueOrDefault(path)}");
            }
        }
        server.Check();

        void Whole(string when)
        {
            var there = server.All.Values.SelectMany(Tokens).ToHashSet();
            pushed.UnionWith(there);
            var lost = alive.Except(devices.SelectMany(device => device.Disk.All().Values).SelectMany(Tokens)).Except(there).ToList();
            Assert.True(lost.Count == 0, $"{when}丢了 {string.Join('、', lost)}");
            // 只看哪里还有一份是不够的：挪走的那台自己总还有，别的设备上却没了。
            var gone = pushed.Intersect(alive).Except(covered).Except(there).ToList();
            Assert.True(gone.Count == 0, $"{when}仓库里没了 {string.Join('、', gone)}");
        }
    }
}
