using System.Text.RegularExpressions;
using Dice = Markio.Tests.Text.Dice;

namespace Markio.Tests.Library;

/// <summary>三台设备各写各的，网络时断时续，应用随时被关掉。</summary>
/// <remarks>
/// 每次写进去的字都带一个独一无二的记号，“第〔1〕段”和“第〔9〕段”只差一个字。没有被人亲手删掉的，最后必须还在。
/// </remarks>
internal sealed partial class World : IDisposable
{
    public static readonly string[] Names = ["茶.md", "读书/水经注.md", "网络/旁路由.md", "日记/12-22.md", "图/草图.bin", "清单.md", "读书/a & b # 100% c.md", "Cafe\u0301.md"];

    /// <summary>只差大小写的几个，<see cref="isMixed"/> 时才用。</summary>
    private static readonly string[] Twins = ["Tea.md", "tea.md", "Notes/Wine.md", "notes/wine.md", "notes/Milk.md", "Notes/Milk.md", "清单.md", "图/A.bin"];

    private sealed record Device(string Name, bool IsBlind) : IDisposable
    {
        public Scratch Disk { get; } = new();
        public Scratch Books { get; } = new();
        public Folder Folder => IsBlind ? Blind.Over(Disk.Root) : new(Disk.Root);

        /// <summary>在这台设备上算不算同一个名字。</summary>
        public bool IsSame(string one, string other) => Paths.Same(one, other) || IsBlind && Blind.IsSame(one, other);

        public void Dispose()
        {
            Disk.Dispose();
            Books.Dispose();
        }
    }

    private readonly Dice dice;
    private readonly Clock clock = new();
    private readonly IFakeServer server;
    private readonly List<Device> devices;

    /// <summary>两台的磁盘不分大小写，一台分。</summary>
    private readonly bool isMixed;

    /// <summary>写过、没被人删掉的记号。</summary>
    private readonly HashSet<int> alive = [];

    /// <summary>同步记录偶尔会坏掉、从头再来。挡不住同时写的服务器上，丢了记录就看不出谁盖了谁，不测这个。</summary>
    private readonly bool losesBooks;

    /// <summary>对面是攒着推的：还没停笔的时候只收不推。</summary>
    public bool IsBatched { get; }
    private int count;

    /// <summary>半路被关掉过几次。</summary>
    private int cuts;

    /// <summary>只收不推的有几趟，半路被关掉的有几次：一次都没有，就等于没测到。</summary>
    public int Holds { get; private set; }
    public int Cuts => cuts;

    public List<string> Log { get; } = [];

    public World(ulong seed, Func<Func<DateTimeOffset>, IFakeServer> server, bool losesBooks = false, bool isMixed = false)
    {
        (dice, this.server, this.losesBooks, this.isMixed) = (new Dice(seed), server(clock.Now), losesBooks, isMixed);
        IsBatched = this.server is FakeGit;
        devices = [new("手机", false), new("电脑", isMixed), new("平板", isMixed)];
    }

    public void Dispose() => devices.ForEach(device => device.Dispose());

    private bool Percent(int odds) => dice.Roll(0, 99) < odds;

    // 追一个记号

    /// <summary>只为查错：盯着这个记号在哪几个地方的哪几篇里，变了就记一笔。</summary>
    private static readonly string? Watched = Environment.GetEnvironmentVariable("MARKIO_TOKEN");
    private List<string> spots = [];

    private void Watch(string what)
    {
        if (Watched is null) return;
        var mark = $"〔{Watched}〕";
        List<(string Who, IReadOnlyDictionary<string, string> All)> places = [("对面", server.All), .. devices.Select(device => (device.Name, (IReadOnlyDictionary<string, string>)device.Disk.All()))];
        var now = places.SelectMany(place => place.All.Where(one => one.Value.Contains(mark)).Select(one => $"{place.Who}:{one.Key}")).Order().ToList();
        if (now.SequenceEqual(spots)) return;
        Log.Add($"    ★{Watched} {what}：{string.Join("、", now)}");
        foreach (var path in now.Concat(spots).Select(spot => spot[(spot.IndexOf(':') + 1)..]).Distinct())
        {
            Log.AddRange(places.Select(place => $"      {place.Who} {path} {(place.All.GetValueOrDefault(path) ?? "没有").Replace("\n", "⏎")}"));
        }
        spots = now;
    }

    private void Trace(int who, HttpAsk ask, string result)
    {
        if (Watched is null) return;
        Log.Add($"    {devices[who].Name} {ask.Method} {ask.Url.AbsolutePath.Split('/')[^1]} {ask.Header("Destination")?.Split('/')[^1]} {result} {string.Join(',', Tokens(ask.Body?.Text() ?? "").Order())}");
        Watch($"{devices[who].Name} {ask.Method}");
    }

    // 人在改

    private string Token()
    {
        alive.Add(++count);
        return $"〔{count}〕";
    }

    [GeneratedRegex("〔(\\d+)〕")]
    private static partial Regex Marks();

    private static HashSet<int> Tokens(string text) => [.. Marks().Matches(text).Select(match => int.Parse(match.Groups[1].Value))];

    private static int Count(string text, int token) => Regex.Count(text, $"〔{token}〕");

    private void Write(string text, string path, string old, int who)
    {
        // 重复的两句，两个人各删一句，就是真的都删了，所以少一处就算删过。
        alive.ExceptWith(Tokens(old).Where(token => Count(text, token) < Count(old, token)));
        Quietly(() => devices[who].Folder.Overwrite(text.Bytes(), path));
    }

    private void Quietly(Action work)
    {
        try
        {
            work();
        }
        catch (Exception error) when (error is Trouble or Folder.Changed)
        {
            Log.Add($"    没弄成：{error.Message}");
        }
    }

    /// <summary>随手改点什么。</summary>
    private void Edit(int who)
    {
        clock.Pass(dice.Roll(1, 4_999) / 1_000.0);
        var device = devices[who];
        var (names, files) = (isMixed ? Twins : Names, device.Disk.All());
        var (wanted, roll) = (names[dice.Roll(0, names.Length - 1)], dice.Roll(0, 99));
        // 磁盘上可能是另一种拼法。
        var name = files.Keys.FirstOrDefault(path => Paths.Same(path, wanted)) ?? files.Keys.FirstOrDefault(path => device.IsSame(path, wanted)) ?? wanted;
        if (name != wanted && Blind.IsSame(name, wanted) && !Paths.Same(name, wanted) && roll < 30)
        {
            // 只改大小写。文件夹的那一段磁盘不会跟着变。
            Log.Add($"{device.Name}：改名 {name} → {wanted}");
            Quietly(() => device.Folder.Move(name, wanted));
            return;
        }
        if (!files.TryGetValue(name, out var old))
        {
            var sorted = files.Keys.Order(StringComparer.Ordinal).ToList();
            if (roll < 30 && sorted.Count > 0)
            {
                var from = sorted[dice.Roll(0, sorted.Count - 1)];
                Log.Add($"{device.Name}：改名 {from} → {name}");
                Quietly(() => device.Folder.Move(from, name));
                return;
            }
            var fresh = "# 标题\n" + string.Concat(Enumerable.Range(0, dice.Roll(1, 5)).Select(_ => $"\n第{Token()}段\n")) + (name.EndsWith(".bin") ? "\0" : "");
            Log.Add($"{device.Name}：新建 {name} {string.Join(',', Tokens(fresh))}");
            Write(fresh, name, "", who);
            return;
        }
        if (roll < 7)
        {
            Log.Add($"{device.Name}：删除 {name} {string.Join(',', Tokens(old))}");
            alive.ExceptWith(Tokens(old));
            Quietly(() => device.Folder.Trash(name));
            return;
        }
        var lines = old.Split('\n').ToList();
        var at = dice.Roll(0, lines.Count - 1);
        switch (roll)
        {
            case < 55: lines.Insert(at, $"第{Token()}段"); break;
            case < 70: lines[at] = $"第{Token()}段"; break;
            case < 82 when lines[at].Length > 0: lines[at] += $"，又{Token()}"; break;
            case < 92: lines.RemoveAt(at); break;
            default: lines.Add($"末尾{Token()}"); break;
        }
        var text = string.Join('\n', lines);
        Log.Add($"{device.Name}：{name} 第 {at} 行 +{string.Join(',', Tokens(text).Except(Tokens(old)))} -{string.Join(',', Tokens(old).Except(Tokens(text)))}");
        Write(text, name, old, who);
    }

    // 同步

    private (Engine, Ledger) Open(int who, ITransport transport)
    {
        var ledger = new Ledger(devices[who].Books.File("同步.sqlite"));
        return (new Engine(devices[who].Folder, server.Over(transport), ledger, devices[who].Name) { Width = 1, Now = clock.Now, Rest = (_, _) => Task.CompletedTask }, ledger);
    }

    private void BreakNetwork(int odds)
    {
        var fate = new Dice((ulong)dice.Roll(0, int.MaxValue - 1));
        server.Plan = ask => fate.Roll(0, 99) >= odds ? null : (server.IsList(ask) ? "LIST" : ask.Method, fate.Roll(0, 5)) switch
        {
            ("LIST", 0) => new Fault.HalfList(),
            ("LIST", 1) => new Fault.EmptyList(),
            ("LIST", 2) or ("GET", 0) => new Fault.Login(),
            ("PUT", 0 or 1) => new Fault.Cut(),
            (_, 3) => new Fault.Status(500),
            (_, 4) => new Fault.Lost(),
            _ => new Fault.ReplyLost(),
        };
    }

    /// <summary>几台设备同时同步，有的半路被关掉，有的同步到一半人又在改。</summary>
    private async Task SyncSome()
    {
        var going = Enumerable.Range(0, devices.Count).Where(_ => Percent(66)).ToList();
        if (going.Count == 0) return;
        var (limits, holds) = (new List<int>(), new List<bool>());
        foreach (var who in going)
        {
            // Git 一趟也就几个请求，数到几十就碰不上了。
            limits.Add(Percent(33) ? dice.Roll(1, IsBatched ? 8 : 39) : int.MaxValue);
            holds.Add(IsBatched && Percent(40));
            if (holds[^1]) Holds++;
            var isLost = losesBooks && Percent(5);
            if (isLost) Database.Delete(devices[who].Books.File("同步.sqlite"));
            Log.Add($"{devices[who].Name}：{(isLost ? "记录坏了，从头" : "")}{(holds[^1] ? "只收不推" : "同步")}{(limits[^1] == int.MaxValue ? "" : $"，到第 {limits[^1]} 个请求被关掉")}");
        }
        var stage = new Stage(going.Count, count =>
        {
            Watch("在本地");
            if (Percent(3)) Edit(dice.Roll(0, devices.Count - 1));
            return dice.Roll(0, count - 1);
        });
        await Task.WhenAll(going.Select((who, at) => Task.Run(async () =>
        {
            var (engine, ledger) = Open(who, new Line(who, stage, server, limits[at], (ask, result) => Trace(who, ask, result)));
            try
            {
                await engine.Run(isHolding: holds[at]);
            }
            catch (Exception error) when (error is OperationCanceledException or Trouble or Refused)
            {
                // 关掉的、断网的，下回再来。
                if (error is OperationCanceledException) Interlocked.Increment(ref cuts);
            }
            finally
            {
                ledger.Dispose();
                stage.Leave();
            }
        })));
    }

    /// <summary>网络好了，也没人再改，轮流同步到没事可做。</summary>
    private async Task Calm()
    {
        server.Plan = null;
        Log.Add("—— 网络好了 ——");
        for (var round = 0; round < 40; round++)
        {
            var isQuiet = true;
            for (var who = 0; who < devices.Count; who++)
            {
                clock.Pass(61);
                var before = server.Requests.Count;
                var (engine, ledger) = Open(who, server);
                using var _ = ledger;
                var report = await engine.Run();
                if (round == 39) Log.AddRange(server.Requests.Skip(before).Select(ask => $"    {devices[who].Name} {ask.Method} {ask.Url.AbsolutePath}"));
                Watch($"{devices[who].Name} 同步完");
                engine.Approve(report.Held);
                if (report.Pulled.Count + report.Held.Count + report.Clashes.Count > 0)
                {
                    Log.Add($"{devices[who].Name}：取回 {string.Join('、', report.Pulled.Order())} 副本 {string.Join('、', report.Clashes)} 等确认 {string.Join('、', report.Held)}");
                }
                if (report.Stopped is { } stopped) throw new InvalidOperationException($"网络正常时停了：{stopped.Message}");
                // 对面有两个只差大小写的，不分大小写的那台放不下，说出来就好。
                foreach (var path in devices[who].IsBlind ? report.Troubles.Keys.Where(path => HasTwin(path) && report.Troubles[path].Contains("只差大小写")).ToList() : [])
                {
                    Log.Add($"{devices[who].Name}：{path} {report.Troubles[path]}");
                    report.Troubles.Remove(path);
                }
                if (round > 25 && report.Troubles.Count > 0) throw new InvalidOperationException($"有文件一直同步不了：{string.Join('、', report.Troubles)}");
                if (report.DidWork || report.Held.Count > 0 || report.Troubles.Count > 0) isQuiet = false;
            }
            if (isQuiet) return;
        }
        throw new InvalidOperationException("同步停不下来");
    }

    private bool HasTwin(string path) => server.All.Keys.Any(other => !Paths.Same(other, path) && Blind.IsSame(other, path));

    private void Check()
    {
        var there = server.All;
        foreach (var device in devices)
        {
            var here = device.Disk.All();
            var all = here.Keys.Union(there.Keys, Paths.It).Where(path => !device.IsBlind || !HasTwin(path));
            // 文件夹的大小写跟着这台磁盘上先有的那个走。
            string? Here(string path) => here.GetValueOrDefault(path) ?? here.FirstOrDefault(one => IsAlias(one.Key, path)).Value;
            string? There(string path) => there.GetValueOrDefault(path) ?? there.FirstOrDefault(one => IsAlias(one.Key, path)).Value;
            bool IsAlias(string one, string other) => device.IsBlind && Blind.IsSame(one, other) && Paths.Same(Paths.Name(one), Paths.Name(other));
            var odd = all.Where(path => Here(path) != There(path)).ToList();
            if (odd.Count > 0) throw new InvalidOperationException($"{device.Name}和对面不一样：{string.Join('、', odd)}");
        }
        var lost = alive.Except(there.Values.SelectMany(Tokens)).Order().ToList();
        if (lost.Count > 0) throw new InvalidOperationException($"丢了 {string.Join('、', lost)}");
    }

    public async Task Play(int days = 30)
    {
        for (var day = 0; day < days; day++)
        {
            for (var times = dice.Roll(0, 3); times > 0; times--) Edit(dice.Roll(0, devices.Count - 1));
            Watch("人改的");
            if (Percent(50)) BreakNetwork(20);
            else server.Plan = null;
            await SyncSome();
        }
        await Calm();
        Check();
    }
}
