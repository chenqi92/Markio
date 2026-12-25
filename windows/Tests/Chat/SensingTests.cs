using System.Text.Json.Nodes;
using Markio.Chat;
using Markio.Tests.Library;
using Markio.Tests.Writing;
using Xunit;

namespace Markio.Tests.Chat;

/// <summary>意思相近也找得到：算、存、改了只算改的、停、清，和字面的合着排。</summary>
public class SensingTests : LibraryBench
{
    private sealed class Keeping : IMemory
    {
        public string Skin { get; set; } = "native";
        public Shade Shade { get; set; }
        public IReadOnlyDictionary<string, int> BookColors { get; set; } = new Dictionary<string, int>();
        public bool ShowsSide { get; set; } = true;
        public IReadOnlyList<int>? Window { get; set; }
        public Talking Talking { get; set; } = new();
    }

    private sealed record Room(Library.Desk Desk, FakeModel Fake, Assistant Assistant, string Home)
    {
        public Sensing Sensing => Assistant.Sensing;
        public string Store => Path.Combine(Home, "vectors.db");

        /// <summary>问到算意思的那些次，每次给了哪几段。</summary>
        public List<List<string>> Sent => [.. Fake.Seen.Where(one => one.Path == "/v1/embeddings").Select(one => one.Body!["input"]!.AsArray().Select(it => it!.GetValue<string>()).ToList())];

        public async Task On(string model = "v1")
        {
            var pick = new Pick("custom", model, "");
            await Sensing.Use(pick, await Assistant.Route(pick));
        }
    }

    /// <summary>几个方向：喝的、做事的、动物，都不沾的自己一个方向。换一种说法，方向还是一样。</summary>
    private static float[] Sense(string text)
    {
        float Of(params string[] words) => words.Count(word => text.Contains(word, StringComparison.Ordinal));
        float[] all = [Of("茶", "龙井", "解渴", "喝"), Of("周报", "部署", "上线"), Of("猫", "狗")];
        return [.. all, all.Sum() > 0 ? 0 : 1];
    }

    private static FakeModel.Reply Made(FakeModel.Asked ask)
    {
        var all = ask.Body!["input"]!.AsArray().Select((it, at) => (JsonNode)new JsonObject { ["index"] = at, ["embedding"] = new JsonArray([.. Sense(it!.GetValue<string>()).Select(one => (JsonNode)one)]) }).Reverse();
        return FakeModel.Json(200, new JsonObject { ["data"] = new JsonArray([.. all]) }.ToJsonString());
    }

    private void With(Func<Room, Task> work, params (string, string)[] files) => Loop.Run(async () =>
    {
        var desk = await Desk(files);
        var fake = Own(new FakeModel { Answer = Made });
        var assistant = new Assistant(desk.Home.File("库"), new Secrets(), new Keeping(), Own(new Web()), (_, _) => Task.CompletedTask);
        assistant.SetBase(Shared.Provider("custom")!, fake.Base);
        // 算意思的和聊天的是同一家。
        assistant.Use(new Pick("custom", "m", ""));
        await work(new Room(desk, fake, assistant, desk.Home.File("库")));
        await assistant.Leave();
    });

    private const string Tea = "# 茶\n\n## 水温\n\n龙井八十度。\n\n## 器具\n\n盖碗泡茶最合适。\n", Week = "# 周报\n\n这一周把部署手册写完了。\n";

    [Fact]
    public void 默认关着_一个字也不发_没问过的地址也不发() => With(async it =>
    {
        it.Sensing.Begin(it.Desk.Library);
        Assert.False(it.Sensing.IsOn);
        Assert.Equal(Match.Nothing, (await it.Sensing.Ask(it.Desk.Library, "解渴", 12, null, default)).Match);
        Assert.Empty(it.Fake.Seen);
        // 选了可是没答应过这个地址。
        it.Assistant.Setup = it.Assistant.Setup with { Senses = new Pick("custom", "v1", "") };
        await it.Sensing.Restart();
        Assert.Contains("重新打开", it.Sensing.Fault);
        await it.Sensing.Ask(it.Desk.Library, "解渴", 12, null, default);
        Assert.Empty(it.Fake.Seen);
    }, ("茶.md", Tea));

    [Fact]
    public void 换个说法也找得到_字面的照样算() => With(async it =>
    {
        it.Sensing.Begin(it.Desk.Library);
        await it.On();
        Assert.Equal((null, (3, 3)), (it.Sensing.Fault, it.Sensing.Progress));
        var found = await it.Sensing.Ask(it.Desk.Library, "解渴", 12, null, default);
        Assert.Equal(Match.Maybe, found.Match);
        Assert.Equal(["茶.md"], found.Found.Select(one => one.Card.Path).Distinct());
        // 只照字面的找不到，范围也管用。
        Assert.Equal(Match.Nothing, (await it.Desk.Library.Ask("解渴")).Match);
        Assert.Empty((await it.Sensing.Ask(it.Desk.Library, "解渴", 12, new Scope.InDocs([await it.Desk.Id("周报.md")]), default)).Found);
        // 字面、意思都对的排在最前。
        var both = await it.Sensing.Ask(it.Desk.Library, "龙井", 12, null, default);
        Assert.Equal((Match.Clear, "水温"), (both.Match, both.Found[0].Section));
        // 名次从 1 数起，第 n 名加 1/(60+n)。
        Assert.Equal(1 / 61.0 + 1 / 61.0, both.Found[0].Score, 1e-9);
        // 哪样都不沾的，还是没写过。
        Assert.Equal(Match.Nothing, (await it.Sensing.Ask(it.Desk.Library, "指纹解锁", 12, null, default)).Match);
        // 对面不在了，照字面的来。
        it.Fake.Answer = _ => FakeModel.Json(500, "{}");
        Assert.Equal(Match.Clear, (await it.Sensing.Ask(it.Desk.Library, "龙井", 12, null, default)).Match);
    }, ("茶.md", Tea), ("周报.md", Week));

    [Fact]
    public void 改了哪段重算哪段_一样的不再算_换了模型全部重来() => With(async it =>
    {
        it.Sensing.Begin(it.Desk.Library);
        await it.On();
        Assert.Equal(3, it.Sent.Sum(one => one.Count));
        await it.Desk.Edit("茶.md", Tea.Replace("八十度", "八十五度"));
        await it.Sensing.Restart();
        Assert.Equal(["茶 › 水温\n龙井八十五度。"], it.Sent[^1].Select(one => one.Trim()));
        var before = it.Sent.Count;
        // 挪个地方、什么都没改，都不用再算。
        await it.Desk.Library.Move(await it.Desk.Id("茶.md"), "喝的/茶.md");
        await it.Sensing.Restart();
        Assert.Equal(before, it.Sent.Count);
        await it.On("v2");
        Assert.Equal((3, "v2"), (it.Sent[^1].Count, it.Fake.Seen[^1].Body!["model"]!.GetValue<string>()));
        // 关了再开着，存着的接着用。
        await it.Sensing.Restart();
        Assert.Equal(before + 1, it.Sent.Count);
    }, ("茶.md", Tea), ("周报.md", Week));

    [Fact]
    public void 改完歇一会儿自己接着算_停着的时候不动() => With(async it =>
    {
        it.Sensing.Calm = TimeSpan.FromMilliseconds(80);
        it.Sensing.Begin(it.Desk.Library);
        await it.On();
        await it.Desk.Edit("茶.md", Tea.Replace("八十度", "八十五度"));
        await Handy.Until(() => Task.FromResult(it.Sent.Count == 2 && !it.Sensing.IsRunning), "自己又算了一趟");
        Assert.Contains("八十五度", Assert.Single(it.Sent[^1]));
        it.Sensing.Pause();
        await it.Desk.Edit("茶.md", Tea.Replace("八十度", "九十度"));
        await Task.Delay(300);
        Assert.Equal(2, it.Sent.Count);
    }, ("茶.md", Tea));

    [Fact]
    public void 账号和密钥不发() => With(async it =>
    {
        it.Sensing.Begin(it.Desk.Library);
        await it.On();
        var all = string.Join('\n', it.Fake.Seen.Select(one => one.Raw));
        Assert.Contains("普通的一句", all);
        Assert.DoesNotContain("紫砂壶", all);
        Assert.DoesNotContain("sk-abcdefghijklmnopqrstuvwxyz123456", all);
    }, ("账号.md", "# 账号\n\n普通的一句。\n\n```server\n暗号: 紫砂壶\n```\n\n密钥是 sk-abcdefghijklmnopqrstuvwxyz123456 这个。\n"));

    [Fact]
    public void 私钥的正文自己成一段_也不发() => With(async it =>
    {
        it.Sensing.Begin(it.Desk.Library);
        await it.On();
        var all = string.Join('\n', it.Fake.Seen.Select(one => one.Raw));
        Assert.Contains("普通的一句", all);
        Assert.DoesNotContain("lQdG", all);
        // 问整个库的时候给模型看的也一样，藏了几处说得出。
        var given = await Gathered.Of(it.Desk.Library, (words, most, scope) => it.Desk.Library.Ask(words, most, scope), "lQdGBF3 abcdefgh", null, [], [new Carry(CarryKind.All, "整个库")], 50_000, 1, false, default);
        Assert.NotEmpty(given.Cites);
        Assert.DoesNotContain("lQdG", given.Given.Text);
        Assert.True(given.Hidden > 0);
    }, ("钥匙.md", $"# 钥匙\n\n普通的一句。\n\n{LibraryTests.Pgp}\n"));

    [Fact]
    public void 只答应过聊天的地址_不发整个库() => With(async it =>
    {
        it.Sensing.Begin(it.Desk.Library);
        await it.On();
        var other = Own(new FakeModel { Answer = Made });
        it.Assistant.SetBase(Shared.Provider("custom")!, other.Base);
        // 聊天的那一问答应了新地址，不算答应发整个库。
        it.Assistant.Allow(await it.Assistant.Route(new Pick("custom", "m", "")));
        await it.Sensing.Restart();
        await it.Sensing.Ask(it.Desk.Library, "解渴", 12, null, default);
        Assert.Empty(other.Seen);
        Assert.Contains("重新打开", it.Sensing.Fault);
    }, ("茶.md", Tea));

    [Fact]
    public void 不用模型了_后台也不再发() => With(async it =>
    {
        it.Sensing.Calm = TimeSpan.FromMilliseconds(80);
        it.Sensing.Begin(it.Desk.Library);
        await it.On();
        it.Assistant.Use(new Pick("custom", "m", ""));
        var before = it.Sent.Count;
        var changed = 0;
        it.Sensing.Changed += () => changed++;
        it.Assistant.Rest();
        Assert.True(changed > 0);
        await it.Desk.Edit("茶.md", Tea.Replace("八十度", "八十五度"));
        await Task.Delay(300);
        await it.Sensing.Ask(it.Desk.Library, "解渴", 12, null, default);
        Assert.Equal((before, false), (it.Sent.Count, it.Sensing.IsOn));
        // 算好的留着，再打开不用从头来。
        it.Assistant.Use(new Pick("custom", "m", ""));
        await it.On();
        Assert.Equal(["茶 › 水温\n龙井八十五度。"], it.Sent.Skip(before).SelectMany(one => one).Select(one => one.Trim()));
    }, ("茶.md", Tea));

    [Fact]
    public void 聊天换成别的一家_原来那一家不再收到一个字() => With(async it =>
    {
        it.Sensing.Calm = TimeSpan.FromMilliseconds(80);
        it.Sensing.Begin(it.Desk.Library);
        await it.On();
        // 同一家换个模型，照旧。
        it.Assistant.Use(new Pick("custom", "另一个", ""));
        Assert.True(it.Sensing.IsOn);
        it.Assistant.SetBase(Shared.Provider("ollama")!, "http://127.0.0.1:1/v1");
        it.Assistant.Use(new Pick("ollama", "m", ""));
        Assert.Equal((false, null), (it.Sensing.IsOn, it.Assistant.Setup.SensesAt));
        var before = it.Sent.Count;
        await it.Desk.Edit("茶.md", Tea.Replace("八十度", "八十五度"));
        await Task.Delay(300);
        await it.Sensing.Restart();
        await it.Sensing.Ask(it.Desk.Library, "解渴", 12, null, default);
        Assert.Equal(before, it.Sent.Count);
        // 换回来也还是关着，要人再开。
        it.Assistant.Use(new Pick("custom", "m", ""));
        Assert.False(it.Sensing.IsOn);
    }, ("茶.md", Tea));

    /// <summary>同一份设置，另开一次应用。</summary>
    private async Task Again(Room it, Talking setup, Func<Assistant, Keeping, Task> work)
    {
        var memory = new Keeping { Talking = setup };
        var assistant = new Assistant(it.Home, new Secrets(), memory, Own(new Web()), (_, _) => Task.CompletedTask);
        await work(assistant, memory);
        await assistant.Leave();
    }

    [Fact]
    public void 从前就换过一家的_一读回来就停_写回去() => With(async it =>
    {
        it.Sensing.Begin(it.Desk.Library);
        await it.On();
        await it.Desk.Edit("茶.md", Tea.Replace("八十度", "八十五度"));
        var (before, old) = (it.Sent.Count, it.Assistant.Setup);
        await it.Assistant.Leave();
        foreach (var now in (Pick?[])[new Pick("ollama", "m", ""), null])
        {
            await Again(it, old with { Now = now }, async (assistant, memory) =>
            {
                Assert.Equal((false, null, null), (assistant.Sensing.IsOn, memory.Talking.Senses, memory.Talking.SensesAt));
                assistant.Sensing.Begin(it.Desk.Library);
                await assistant.Sensing.Restart();
                await Task.Delay(100);
                Assert.Equal(before, it.Sent.Count);
            });
        }
        // 没换过的，接着算没算完的。
        await Again(it, old, async (assistant, _) =>
        {
            assistant.Sensing.Begin(it.Desk.Library);
            await Handy.Until(() => Task.FromResult(it.Sent.Count > before && !assistant.Sensing.IsRunning), "接着算");
        });
    }, ("茶.md", Tea));

    [Fact]
    public void 人按了停的_重开也不自己接着传() => With(async it =>
    {
        it.Sensing.Begin(it.Desk.Library);
        await it.On();
        await it.Desk.Edit("茶.md", Tea.Replace("八十度", "八十五度"));
        it.Sensing.Pause();
        var (before, old) = (it.Sent.Count, it.Assistant.Setup);
        await it.Assistant.Leave();
        await Again(it, old, async (assistant, memory) =>
        {
            assistant.Sensing.Begin(it.Desk.Library);
            await Task.Delay(200);
            Assert.Equal((before, true), (it.Sent.Count, assistant.Sensing.IsPaused));
            // 停在哪里还说得出，数的时候什么都不发。
            await Handy.Until(() => Task.FromResult(assistant.Sensing.Progress == (1, 2)), "数出来停在哪里");
            await assistant.Sensing.Restart();
            Assert.Equal((before + 1, false, (2, 2)), (it.Sent.Count, assistant.Sensing.IsPaused, assistant.Sensing.Progress));
            old = memory.Talking;
        });
        // 接着算过的，下次照样自己接着。
        await it.Desk.Edit("茶.md", Tea.Replace("八十度", "九十度"));
        await Again(it, old, async (assistant, _) =>
        {
            assistant.Sensing.Begin(it.Desk.Library);
            await Handy.Until(() => Task.FromResult(it.Sent.Count == before + 2), "自己接着算");
        });
    }, ("茶.md", Tea));

    [Fact]
    public void 断过一次网_网好了自己接上_密钥不对的等人来() => With(async it =>
    {
        it.Sensing.Begin(it.Desk.Library);
        await it.On();
        await it.Desk.Edit("茶.md", Tea.Replace("八十度", "八十五度"));
        foreach (var (status, isPassing) in new[] { (503, true), (500, true), (429, true), (401, false), (402, false) })
        {
            it.Fake.Answer = _ => FakeModel.Json(status, "{}");
            await it.Sensing.Restart();
            Assert.NotNull(it.Sensing.Fault);
            var before = it.Sent.Count;
            it.Sensing.Resume();
            await Handy.Until(() => Task.FromResult(!it.Sensing.IsRunning), "停下来");
            Assert.Equal(isPassing, it.Sent.Count > before);
        }
        // 连不上的也一样；接上以后不用再接。
        var port = it.Fake.Base;
        it.Assistant.SetBase(Shared.Provider("custom")!, "http://127.0.0.1:1/v1");
        it.Assistant.Setup = it.Assistant.Setup with { SensesAt = "http://127.0.0.1:1" };
        await it.Sensing.Restart();
        Assert.Contains("连不上", it.Sensing.Fault);
        it.Assistant.SetBase(Shared.Provider("custom")!, port);
        it.Assistant.Setup = it.Assistant.Setup with { SensesAt = port.Replace("/v1", "") };
        it.Fake.Answer = Made;
        it.Sensing.Resume();
        await Handy.Until(() => Task.FromResult(!it.Sensing.IsRunning), "算完");
        Assert.Null(it.Sensing.Fault);
        var last = it.Sent.Count;
        it.Sensing.Resume();
        Assert.False(it.Sensing.IsRunning);
        // 人按了停的，网好了也不动。
        it.Sensing.Pause();
        it.Sensing.Resume();
        Assert.Equal((last, false), (it.Sent.Count, it.Sensing.IsRunning));
    }, ("茶.md", Tea));

    [Fact]
    public void 正算着的时候不用模型了_手上这一批以后就不发() => With(async it =>
    {
        it.Sensing.Begin(it.Desk.Library);
        var asked = 0;
        it.Fake.Answer = ask => ++asked == 2 ? new FakeModel.Reply([], 200) { Hangs = true } : Made(ask);
        var running = it.On();
        await Handy.Until(() => Task.FromResult(it.Fake.Seen.Count == 2), "问到第二回");
        it.Assistant.Rest();
        await running;
        Assert.Equal((2, false, null), (it.Sent.Count, it.Sensing.IsRunning, it.Sensing.Fault));
    }, [.. Enumerable.Range(0, 70).Select(at => ($"{at}.md", $"# 第 {at} 篇\n\n喝茶的第 {at} 天。\n"))]);

    [Fact]
    public void 停得下来_接着算没算完的_清了什么都不剩() => With(async it =>
    {
        it.Sensing.Begin(it.Desk.Library);
        var asked = 0;
        it.Fake.Answer = ask => ++asked == 2 ? new FakeModel.Reply([], 200) { Hangs = true } : Made(ask);
        var running = it.On();
        await Handy.Until(() => Task.FromResult(it.Fake.Seen.Count == 2), "问到第二回");
        Assert.True(it.Sensing.IsRunning);
        it.Sensing.Pause();
        await running;
        Assert.Equal((false, true, null), (it.Sensing.IsRunning, it.Sensing.IsPaused, it.Sensing.Fault));
        var (done, total) = it.Sensing.Progress;
        Assert.InRange(done, 1, total - 1);
        await it.Sensing.Restart();
        Assert.Equal((total, total), it.Sensing.Progress);
        // 头一回算好的没有再算一遍：一共是全部，加上停下的那一回。
        Assert.Equal(total + it.Sent[1].Count, it.Sent.Sum(one => one.Count));

        await it.Sensing.Clear();
        Assert.False(it.Sensing.IsOn);
        Assert.False(File.Exists(it.Store));
        var before = it.Fake.Seen.Count;
        Assert.Equal(Match.Nothing, (await it.Sensing.Ask(it.Desk.Library, "解渴", 12, null, default)).Match);
        Assert.Equal((before, false), (it.Fake.Seen.Count, File.Exists(it.Store)));
    }, [.. Enumerable.Range(0, 70).Select(at => ($"{at}.md", $"# 第 {at} 篇\n\n喝茶的第 {at} 天。\n"))]);

    [Fact]
    public void 一次收不了那么多就少给一点_一段也不肯的跳过_根本不会算的直说() => With(async it =>
    {
        it.Sensing.Begin(it.Desk.Library);
        it.Fake.Answer = ask => ask.Body!["input"]!.AsArray() is var all && (all.Count > 3 || all.Any(one => one!.GetValue<string>().Contains("第 7 天"))) ? FakeModel.Json(400, """{"error":{"message":"batch size"}}""") : Made(ask);
        await it.On();
        Assert.Equal((null, (12, 12)), (it.Sensing.Fault, it.Sensing.Progress));
        // 不肯的那一段记着，不一直去问。
        var before = it.Sent.Count;
        await it.Sensing.Restart();
        Assert.Equal(before, it.Sent.Count);

        it.Fake.Answer = _ => FakeModel.Json(400, "{}");
        await it.On("别的");
        Assert.Contains("换一个模型", it.Sensing.Fault);
        it.Fake.Answer = _ => FakeModel.Json(200, """{"data":[]}""");
        await it.Sensing.Restart();
        Assert.Contains("换一个模型", it.Sensing.Fault);
        it.Fake.Answer = _ => FakeModel.Json(401, "{}");
        await it.Sensing.Restart();
        Assert.Contains("密钥不对", it.Sensing.Fault);
    }, [.. Enumerable.Range(0, 12).Select(at => ($"{at}.md", $"# 第 {at} 篇\n\n喝茶的第 {at} 天。\n"))]);

    [Theory]
    [InlineData("""{"error":{"code":"Arrearage","message":"Access denied"}}""", "余额", 1), InlineData("""{"error":{"message":"API key not valid"}}""", "API key not valid", 10)]
    public void 算到一半账户出了问题_停下来说原因_好了接着算(string wrong, string want, int most) => With(async it =>
    {
        it.Sensing.Begin(it.Desk.Library);
        await it.On();
        for (var at = 0; at < 5; at++) await it.Desk.Edit($"{at}.md", $"# 第 {at} 篇\n\n改过的第 {at} 天。\n");
        var before = it.Sent.Count;
        it.Fake.Answer = _ => FakeModel.Json(400, wrong);
        await it.Sensing.Restart();
        Assert.Contains(want, it.Sensing.Fault);
        Assert.InRange(it.Sent.Count - before, 1, most);
        before = it.Sent.Count;
        it.Fake.Answer = Made;
        await it.Sensing.Restart();
        Assert.Null(it.Sensing.Fault);
        Assert.Equal(5, it.Sent.Skip(before).SelectMany(one => one).Distinct().Count(one => one.Contains("改过的")));
        before = it.Sent.Count;
        await it.Sensing.Restart();
        Assert.Equal(before, it.Sent.Count);
    }, [.. Enumerable.Range(0, 12).Select(at => ($"{at}.md", $"# 第 {at} 篇\n\n喝茶的第 {at} 天。\n"))]);

    [Fact]
    public void 只有一两段不肯的_后面又算成了才跳过它() => With(async it =>
    {
        it.Sensing.Begin(it.Desk.Library);
        await it.On();
        await it.Desk.Edit("3.md", "# 第 3 篇\n\n改过的第 3 天。\n");
        it.Fake.Answer = _ => FakeModel.Json(400, "{}");
        await it.Sensing.Restart();
        // 就这一段，说不准是它不行还是账户不行，下次还问。
        var before = it.Sent.Count;
        it.Fake.Answer = Made;
        await it.Sensing.Restart();
        Assert.Equal(before + 1, it.Sent.Count);
    }, [.. Enumerable.Range(0, 5).Select(at => ($"{at}.md", $"# 第 {at} 篇\n\n喝茶的第 {at} 天。\n"))]);

    [Fact]
    public void 不肯的排在最后_前面算成了也跳过它() => With(async it =>
    {
        it.Sensing.Begin(it.Desk.Library);
        await it.On();
        it.Fake.Answer = ask => ask.Body!["input"]!.AsArray().Any(one => one!.GetValue<string>().Contains("太长")) ? FakeModel.Json(400, "{}") : Made(ask);
        await it.Desk.Edit("3.md", "# 第 3 篇\n\n太长的第 3 天。\n");
        await it.Sensing.Restart();
        // 只有它一段的那一趟，说不准是谁的事。
        Assert.Equal((4, 5), it.Sensing.Progress);
        // 新改的排在前面，不肯的总是最后一段。
        await it.Desk.Edit("1.md", "# 第 1 篇\n\n改过的第 1 天。\n");
        await it.Sensing.Restart();
        Assert.Equal((null, (5, 5)), (it.Sensing.Fault, it.Sensing.Progress));
        var before = it.Sent.Count;
        await it.Sensing.Restart();
        Assert.Equal((before, (5, 5)), (it.Sent.Count, it.Sensing.Progress));
    }, [.. Enumerable.Range(0, 5).Select(at => ($"{at}.md", $"# 第 {at} 篇\n\n喝茶的第 {at} 天。\n"))]);

    [Fact]
    public async Task 压成一个字节一个数_像不像几乎不变_坏了重来()
    {
        var dice = new Random(7);
        float[] Any(int size) => [.. Enumerable.Range(0, size).Select(_ => (float)(dice.NextDouble() * 2 - 1))];
        foreach (var size in (int[])[3, 64, 1027])
        {
            var (one, two) = (Any(size), Any(size));
            double Dot(float[] a, float[] b) => a.Zip(b, (x, y) => (double)x * y).Sum();
            var real = Dot(one, two) / Math.Sqrt(Dot(one, one) * Dot(two, two));
            var unit = one.Select(it => (float)(it / Math.Sqrt(Dot(one, one)))).ToArray();
            Assert.Equal(real, Vectors.Like(unit, Vectors.Small(two))!.Value, 0.01);
        }
        Assert.Empty(Vectors.Small([0, 0]));
        Assert.Null(Vectors.Like([1, 0], Vectors.Small([1, 0, 0])));

        var file = Path.Combine(Directory.CreateTempSubdirectory().FullName, "vectors.db");
        await File.WriteAllTextAsync(file, "这不是数据库，长一点才看得出来".PadRight(4096, '坏'));
        using var store = new Vectors(file);
        store.Belong("a");
        store.Put([(1, [1, 0])]);
        Assert.Equal([2L], store.Missing([1, 2]));
        Assert.Single(store.Near("a", [1, 0.1f], 5));
        Assert.Empty(store.Near("b", [1, 0.1f], 5));
        store.Clear();
        Directory.Delete(Path.GetDirectoryName(file)!, true);
    }
}
