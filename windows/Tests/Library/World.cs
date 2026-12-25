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

    /// <summary>附件多几个，<see cref="isRuled"/> 时才用：没取的多半是它们。</summary>
    private static readonly string[] Loaded = [.. Names, "图/照片.bin", "图/深/细节.bin", "归档/旧图.bin", "网络/拓扑.bin", "照片.bin"];

    /// <summary>只差大小写的几个，<see cref="isMixed"/> 时才用。</summary>
    private static readonly string[] Twins = ["Tea.md", "tea.md", "Notes/Wine.md", "notes/wine.md", "notes/Milk.md", "Notes/Milk.md", "清单.md", "图/A.bin"];

    private sealed record Device(string Name, bool IsBlind) : IDisposable
    {
        public Scratch Disk { get; } = new();
        public Scratch Books { get; } = new();
        public Folder Folder => IsBlind ? Blind.Over(Disk.Root) : new(Disk.Root);

        /// <summary>这台怎么同步，<see cref="isRuled"/> 时一直在换。</summary>
        public Habits Habits { get; set; } = new();
        public bool IsMetered { get; set; }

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

    /// <summary>名字只差大小写的混着用。两台的磁盘不分大小写，一台分；对面自己就不分的，三台都不分。</summary>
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

    /// <summary>
    /// 只在一开始就说好的几篇里添行、换行、删行，不新建、不改名、不整篇删。合并的起点要是用错了，哪怕一个字没丢，也会有一句写成两句、删掉的又回来：这样走才看得出来。
    /// </summary>
    private readonly bool isPlain;

    /// <summary>每台的设置一直在换：方向、勾哪些文件夹、不要哪些、附件什么时候取。最后都换回平常的，两边还得一样，一个字不少。</summary>
    private readonly bool isRuled;

    /// <summary>换过几次设置，点开取过几个附件。</summary>
    public int Changes { get; private set; }
    public int Brought { get; private set; }

    public World(ulong seed, Func<Func<DateTimeOffset>, IFakeServer> server, bool losesBooks = false, bool isMixed = false, bool isPlain = false, bool isRuled = false)
    {
        (dice, this.server, this.losesBooks, this.isMixed, this.isPlain, this.isRuled) = (new Dice(seed), server(clock.Now), losesBooks, isMixed, isPlain, isRuled);
        IsBatched = this.server is FakeGit;
        devices = [new("手机", isMixed && this.server is FakeCloud), new("电脑", isMixed), new("平板", isMixed)];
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
        foreach (var path in spots.Select(spot => spot[(spot.IndexOf(':') + 1)..]).Distinct()) Log.Add($"      {devices[who].Name} 的账本 {path} {Noted(who, path)}");
    }

    /// <summary>账本上说好的那一版里有没有盯着的记号，是哪一版，还有几笔没把握的。</summary>
    private string Noted(int who, string path)
    {
        using var ledger = new Ledger(devices[who].Books.File("同步.sqlite"));
        var sent = string.Join('、', ledger.SentTo(path).Select(one => $"{(one.IsHeard ? "写好了" : "没回音")} {Has(one.Before)}→{Has(one.Mine)}"));
        return ledger.Bases().GetValueOrDefault(path) is { } agreed ? $"{Has(agreed.Hash)} @{agreed.Version.Tag} {sent}" : $"没说好 {sent}";

        string Has(string? hash) => hash is null ? "空" : ledger.Text(hash)?.Text() is not { } text ? "原文没留" : text.Contains($"〔{Watched}〕") ? "有" : "无";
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
        var (names, files) = (isMixed ? Twins : isRuled ? Loaded : Names, device.Disk.All());
        var (wanted, roll) = (names[dice.Roll(0, names.Length - 1)], dice.Roll(0, 99));
        if (isPlain)
        {
            Tweak(who, dice.Roll(0, 2) + ".md");
            return;
        }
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

    /// <summary>一份副本都没留过，删掉的有没有回来才看得准。</summary>
    public bool IsClean { get; private set; }

    /// <summary>删掉过的记号，不许再回来。</summary>
    private readonly HashSet<int> dead = [];

    /// <summary>
    /// 每一行是谁写的。只换、只删自己的那几行，也只在自己的一行后面添：两台不会把同一行改成两样，也不会添在别人正好删掉的一段中间。
    /// 那两种照规矩宁可多留，删掉的会回来，分不清是不是合错了。
    /// </summary>
    private readonly Dictionary<int, int> owners = [];

    private string Line(int who)
    {
        var line = $"第{Token()}段";
        owners[count] = who;
        return line;
    }

    /// <summary>添一行、换一行、删一行。每一行只有一个记号。</summary>
    private void Tweak(int who, string name)
    {
        var device = devices[who];
        if (device.Disk.Text(name) is not { } old) return;
        var (lines, roll) = (old.Split('\n').Where(line => line.Length > 0).ToList(), dice.Roll(0, 99));
        var own = Enumerable.Range(0, lines.Count).Where(at => Tokens(lines[at]).All(token => owners[token] == who)).ToList();
        if (own.Count == 0) lines.Insert(dice.Roll(0, 1) * lines.Count, Line(who));
        else if (roll < 45) lines.Insert(own[dice.Roll(0, own.Count - 1)] + 1, Line(who));
        else if (own[dice.Roll(0, own.Count - 1)] is var at && roll < 75) lines[at] = Line(who);
        else lines.RemoveAt(at);
        var text = string.Concat(lines.Select(line => line + "\n"));
        dead.UnionWith(Tokens(old).Except(Tokens(text)));
        Log.Add($"{device.Name}：{name} +{string.Join(',', Tokens(text).Except(Tokens(old)))} -{string.Join(',', Tokens(old).Except(Tokens(text)))}");
        Write(text, name, old, who);
    }

    /// <summary>几台都有一样的三篇，才开始各写各的。</summary>
    private async Task Agree()
    {
        for (var at = 0; at < 3; at++) devices[0].Disk.Put(string.Concat(Enumerable.Range(0, 6).Select(line => Line(line % 3) + "\n")), $"{at}.md");
        await Calm();
    }

    // 同步

    private (Engine, Ledger) Open(int who, ITransport transport)
    {
        var ledger = new Ledger(devices[who].Books.File("同步.sqlite"));
        var device = devices[who];
        return (new Engine(device.Folder, server.Over(transport), ledger, device.Name)
        {
            Width = 1, Now = clock.Now, Rest = (_, _) => Task.CompletedTask, Habits = device.Habits, IsMetered = () => device.IsMetered, Journal = new Journal(ledger, clock.Now, () => []), Rechoose = habits =>
            {
                Log.Add($"{device.Name}：跟着改名，勾 {habits.Folders.ToString().Replace('\n', ' ')} 不要 {habits.Ignored.Replace('\n', ' ')}");
                device.Habits = habits;
                return Task.CompletedTask;
            },
        }, ledger);
    }

    private string[] Shelves => isMixed ? ["Notes", "notes", "图", ""] : ["读书", "网络", "日记", "图", "归档", ""];

    /// <summary>换一台的设置。</summary>
    private void Rule()
    {
        var device = devices[dice.Roll(0, devices.Count - 1)];
        var folders = FolderTicks.All;
        for (var times = dice.Roll(0, 3); times > 0; times--) folders = folders.With(Shelves[dice.Roll(0, Shelves.Length - 1)], Percent(40));
        device.Habits = new Habits
        {
            Direction = (Direction)new[] { 0, 0, 0, 1, 2 }[dice.Roll(0, 4)], Folders = folders, Ignored = new[] { "", "", "*.bin\n", "日记/\n", isMixed ? "Notes/\n" : "读书/水*\n", "清单.md\n" }[dice.Roll(0, 5)],
            Attachments = (Attaching)new[] { 0, 1, 2, 2, 2 }[dice.Roll(0, 4)],
        };
        device.IsMetered = Percent(40);
        Changes++;
        Log.Add($"{device.Name}：设置换成 {device.Habits.Direction} 勾 {folders.ToString().Replace('\n', ' ')} 不要 {device.Habits.Ignored.Trim()} 附件 {device.Habits.Attachments} {(device.IsMetered ? "算流量" : "")}");
    }

    /// <summary>点开一个没取的附件，或者给它挪个地方。</summary>
    private async Task Touch()
    {
        var who = dice.Roll(0, devices.Count - 1);
        var (engine, ledger) = Open(who, server);
        using var _ = ledger;
        if (ledger.Laters() is not { Count: > 0 } laters) return;
        var one = laters[dice.Roll(0, laters.Count - 1)];
        if (Percent(40))
        {
            var goal = $"{Shelves[dice.Roll(0, Shelves.Length - 1)]}/挪过 {dice.Roll(0, 9)}.bin".TrimStart('/');
            if (ledger.LaterAt(goal) is not null || devices[who].Disk.Text(goal) is not null) return;
            Log.Add($"{devices[who].Name}：没取的 {one.Path} → {goal}");
            ledger.MoveLaters([(one.Path, goal)]);
            return;
        }
        Log.Add($"{devices[who].Name}：点开 {one.Path}");
        try
        {
            await engine.Bring(one.Path, default);
            Brought++;
        }
        catch (Exception error) when (error is Trouble or Refused)
        {
            Log.Add($"    没取成：{error.Message}");
        }
    }

    private void BreakNetwork(int odds)
    {
        var fate = new Dice((ulong)dice.Roll(0, int.MaxValue - 1));
        // 网盘还会嫌太快；OneDrive 的标记没人动也会长。
        var (cloud, kinds) = (server as FakeCloud, server is FakeCloud ? 7 : 5);
        server.Plan = ask => fate.Roll(0, 99) >= odds ? null : (server.Verb(ask), fate.Roll(0, kinds)) switch
        {
            (_, 6) => new Fault.Slow(1),
            (_, 7) => Grow(),
            ("LIST", 0) => new Fault.HalfList(),
            ("LIST", 1) => new Fault.EmptyList(),
            ("LIST", 2) or ("GET", 0) => new Fault.Login(),
            ("PUT", 0 or 1) => new Fault.Cut(),
            (_, 3) => new Fault.Status(500),
            (_, 4) => new Fault.Lost(),
            _ => new Fault.ReplyLost(),
        };

        Fault? Grow()
        {
            if (cloud!.IsOne) cloud.Bump();
            return null;
        }
    }

    /// <summary>有人在网页上给一整夹改名、挪地方，里面有什么都跟着走。Dropbox 会当成旧的都没了、新的都来了。</summary>
    private void Shuffle()
    {
        if (server is not FakeCloud cloud || isMixed || !Percent(20)) return;
        var folders = cloud.Folders.Where(path => !Skipped.HidesPath(path)).ToList();
        if (folders.Count == 0) return;
        var (from, to) = (folders[dice.Roll(0, folders.Count - 1)], new[] { "读书", "网络", "日记", "图", "归档", "归档/旧的" }[dice.Roll(0, 5)]);
        // 挪到自己里面、名字有人占着的不算。
        if (folders.Contains(to, Paths.It) || Paths.IsInside(to, from)) return;
        Log.Add($"网页：整夹 {from} → {to}");
        cloud.Move(from, to);
        Shuffles++;
    }

    public int Shuffles { get; private set; }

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
            var books = devices[who].Books;
            // 真的被关掉，是当场就没了：后面收尾的那几步一步都没走，同步记录停在那一刻。
            List<(string File, byte[] Data)>? then = null;
            var (engine, ledger) = Open(who, new Line(who, stage, server, limits[at], (ask, result) => Trace(who, ask, result), () => then = Shot(books)));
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
                if (then is not null)
                {
                    foreach (var file in Directory.GetFiles(books.Root)) File.Delete(file);
                    foreach (var (file, data) in then) File.WriteAllBytes(file, data);
                }
                stage.Leave();
            }
        })));
    }

    /// <summary>同步记录这一刻在磁盘上的样子。还没并进去的那一份也要，共用的那一份打开时会重建。</summary>
    private static List<(string, byte[])> Shot(Scratch books) => [.. Directory.GetFiles(books.Root).Where(file => !file.EndsWith("-shm", StringComparison.Ordinal)).Select(file =>
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        return (file, data);
    })];

    /// <summary>网络好了，也没人再改，轮流同步到没事可做。</summary>
    private async Task Calm()
    {
        foreach (var device in devices) device.IsMetered = false;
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
                // 对面有两个只差大小写的，不分大小写的那台放不下，说出来就好。只收的、有一夹不管的，本地那一个传不上去，也会这样挡着；设置换回来就好了。
                var isPartial = isRuled && devices[who].Habits != new Habits { Attachments = Attaching.All };
                foreach (var path in devices[who].IsBlind ? report.Troubles.Keys.Where(path => (HasTwin(path) || isPartial) && report.Troubles[path].Contains("只差大小写")).ToList() : [])
                {
                    Log.Add($"{devices[who].Name}：{path} {report.Troubles[path]}");
                    report.Troubles.Remove(path);
                }
                // 挪到不同步的地方又改过的，对面那份一直留着，一直说，不算没完没了。
                if (isRuled) foreach (var path in report.Troubles.Where(one => one.Value.Contains("还留着") || one.Value.Contains("没有挪过去")).Select(one => one.Key).ToList()) report.Troubles.Remove(path);
                if (round > 25 && report.Troubles.Count > 0) throw new InvalidOperationException($"有文件一直同步不了：{string.Join('、', report.Troubles)}");
                if (report.DidWork || report.Held.Count > 0 || report.Troubles.Count > 0) isQuiet = false;
            }
            if (isQuiet) return;
        }
        throw new InvalidOperationException("同步停不下来");
    }

    private bool HasTwin(string path) => server.All.Keys.Any(other => !Paths.Same(other, path) && Blind.IsSame(other, path));

    /// <summary>设置还没换回来的时候：都同步的那几台，归它管的和对面一样；写过的字，对面没有的，总在哪一台上。</summary>
    private void CheckRuled()
    {
        var there = server.All;
        foreach (var (who, device) in devices.Index())
        {
            if (device.Habits.Direction != Direction.Both) continue;
            using var ledger = new Ledger(device.Books.File("同步.sqlite"));
            var (here, laters) = (device.Disk.All(), Paths.Set(ledger.Laters().Select(one => one.There)));
            // 挪到了不管的地方、原来那份还留着的，本地没有。
            var odd = here.Keys.Union(there.Keys, Paths.It).Where(path => device.Habits.Holds(path) && !laters.Contains(path) && here.GetValueOrDefault(path) != there.GetValueOrDefault(path))
                .Where(path => here.ContainsKey(path) || !ledger.Bases().ContainsKey(path)).ToList();
            if (odd.Count > 0) throw new InvalidOperationException($"设置还在时，{device.Name}（{who}）管着的和对面不一样：{string.Join('、', odd)}");
        }
        var lost = alive.Except(there.Values.Concat(devices.SelectMany(device => device.Disk.All().Values)).SelectMany(Tokens)).Order().ToList();
        if (lost.Count > 0) throw new InvalidOperationException($"设置还在时就丢了 {string.Join('、', lost)}");
    }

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
        if (isPlain)
        {
            var twice = there.SelectMany(one => Tokens(one.Value).Where(token => Count(one.Value, token) > 1).Select(token => $"{one.Key} {token}")).ToList();
            if (twice.Count > 0) throw new InvalidOperationException($"写了两遍 {string.Join('、', twice)}");
            // 合不上、留了两份的，删掉的那一行在另一份里，不算。
            IsClean = there.Count == 3;
            var back = dead.Intersect(there.Values.SelectMany(Tokens)).Order().ToList();
            if (IsClean && back.Count > 0) throw new InvalidOperationException($"删掉的又回来了 {string.Join('、', back)}");
        }
        if (server is FakeCloud { Wrong: { Count: > 0 } wrong }) throw new InvalidOperationException(string.Join('\n', wrong));
    }

    public async Task Play(int days = 30)
    {
        if (isPlain) await Agree();
        for (var day = 0; day < days; day++)
        {
            for (var times = dice.Roll(0, 3); times > 0; times--) Edit(dice.Roll(0, devices.Count - 1));
            Shuffle();
            if (isRuled && Percent(35)) Rule();
            if (isRuled && Percent(50)) await Touch();
            Watch("人改的");
            if (Percent(50)) BreakNetwork(20);
            else server.Plan = null;
            await SyncSome();
        }
        await Calm();
        if (isRuled)
        {
            // 只差大小写的混着用时，哪一个算哪一个要看各自的磁盘，这里不细分，换回来以后再查。
            if (!isMixed) CheckRuled();
            Log.Add("—— 设置都换回平常的 ——");
            foreach (var device in devices) device.Habits = new Habits { Attachments = Attaching.All };
            await Calm();
        }
        Check();
    }
}
