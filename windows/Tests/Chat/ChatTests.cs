using Markio.Chat;
using Markio.Tests.Library;
using Markio.Tests.Writing;
using Markio.Text;
using Markio.Writing;
using Xunit;

namespace Markio.Tests.Chat;

/// <summary>面板、选中的字、提议的改动：从界面叫的那一层起，一直到本机上的假模型。</summary>
public partial class ChatTests : DesktopBench
{
    private sealed class Desktop(AppModel model, Desk desk, FakeModel fake, Assistant assistant, Secrets secrets, string home)
    {
        public AppModel Model => model;
        public Desk Desk => desk;
        public FakeModel Fake => fake;
        public Assistant Assistant => assistant;
        public Secrets Secrets => secrets;
        public ChatState Chat => model.Chat!;
        public string Home => home;

        public async Task<Editor> Open(string path)
        {
            await model.Open(new Where(desk.Place, path));
            var editor = (await model.Edit(model.Doc!.Value, Skins.Page(), new EvenRuler()))!;
            editor.Attach(new Paper(editor));
            return editor;
        }

        public Turn.Said Last => (Turn.Said)Chat.Now.Turns[^1];

        /// <summary>最后一次问的整串话，最后一句。</summary>
        public string LastAsked => fake.Seen[^1].Body!["messages"]!.AsArray()[^1]!["content"]!.GetValue<string>();

        public async Task Done() => await Handy.Until(() => Task.FromResult(!Chat.Now.IsRunning), "说完");
    }

    private void With(Func<Desktop, Task> work, params (string, string)[] files) => Loop.Run(async () =>
    {
        var desk = await Desk(files);
        var (fake, secrets, memory) = (Own(new FakeModel()), new Secrets(), new Keeping());
        var assistant = new Assistant(desk.Home.File("库"), secrets, memory, Own(new Web()), (_, _) => Task.CompletedTask);
        var model = new AppModel(desk.Library, memory) { IsDesk = true, Assistant = assistant };
        await model.Refresh();
        await model.ShowTrees();
        assistant.SetBase(Shared.Provider("custom")!, fake.Base);
        assistant.Use(new Pick("custom", "m", "M"));
        model.Chat!.Consent = _ => Task.FromResult(true);
        // 一篇都没有的，不拿整个库去找。
        if (files.Length == 0) model.Chat.Drop(model.Chat.With[0]);
        await work(new Desktop(model, desk, fake, assistant, secrets, desk.Home.File("库")));
        await assistant.Leave();
        await model.CloseTabs([.. model.Tabs.List.Select(tab => tab.Id)], isSure: true);
        await model.Finished();
    });

    /// <summary>什么都记得住的。</summary>
    private sealed class Keeping : IMemory
    {
        public string Skin { get; set; } = "native";
        public Shade Shade { get; set; }
        public IReadOnlyDictionary<string, int> BookColors { get; set; } = new Dictionary<string, int>();
        public bool ShowsSide { get; set; } = true;
        public IReadOnlyList<int>? Window { get; set; }
        public Talking Talking { get; set; } = new();
    }

    private const string Tea = "# 茶\n\n## 水温\n\n龙井八十度，岩茶一百度。\n\n## 器具\n\n盖碗最合适。\n";

    // 面板

    [Fact]
    public void 问正看着的这一篇_回答存在本机() => With(async it =>
    {
        await it.Open("茶.md");
        Assert.Equal(["茶"], it.Chat.With.Select(one => one.Name));
        it.Fake.Next.Enqueue(FakeModel.Thinks("先看水温", "龙井", "八十度。"));
        var seen = 0;
        it.Chat.Now.Changed += () => seen++;
        Assert.True(await it.Chat.Send("龙井多少度"));
        Assert.Equal(("龙井八十度。", "先看水温", EndKind.Done, 100, 10), (it.Last.Text, it.Last.Thinking, it.Last.End, it.Last.In, it.Last.Out));
        Assert.True(seen > 2);
        Assert.Contains("【茶.md】\n" + Tea, it.LastAsked);
        Assert.EndsWith("龙井多少度", it.LastAsked);
        Assert.Equal("龙井多少度", it.Chat.Now.Name);

        // 接着问：前面的都带着，这一篇没变过，不再给一遍。
        await it.Chat.Send("岩茶呢");
        var body = it.Fake.Seen[^1].Body!["messages"]!.AsArray();
        Assert.Equal(["system", "user", "assistant", "user"], body.Select(one => one!["role"]!.GetValue<string>()));
        Assert.Equal("岩茶呢", it.LastAsked);
        Assert.Equal((200, 20), it.Chat.Now.Used);

        // 关了再开，还在；没说过话的不存。
        var card = Assert.Single(await it.Assistant.History());
        it.Chat.Start();
        Assert.Single(await it.Assistant.History());
        var again = new Chats(Path.Combine(it.Home, "chats")).Open(card.Id)!;
        Assert.Equal(["龙井多少度", "龙井八十度。", "岩茶呢", "好"], again.Turns.Select(turn => turn is Turn.Asked asked ? asked.Text : ((Turn.Said)turn).Text));
        await it.Chat.Open(card.Id);
        Assert.Equal((4, "龙井多少度"), (it.Chat.Now.Turns.Count, it.Chat.Now.Name));
    }, ("茶.md", Tea));

    [Fact]
    public void 没选模型_没问过人_都不发() => With(async it =>
    {
        var said = "";
        it.Model.Troubled += words => said = words;
        it.Chat.Consent = _ => Task.FromResult(false);
        Assert.False(await it.Chat.Send("在吗"));
        Assert.Empty(it.Chat.Now.Turns);
        string? host = null;
        it.Chat.Consent = route =>
        {
            host = route.Host;
            return Task.FromResult(true);
        };
        Assert.True(await it.Chat.Send("在吗"));
        Assert.Equal("127.0.0.1", host);
        // 问过一次就不再问；换了端口是另一个地址，还要问。
        it.Chat.Consent = _ => throw new InvalidOperationException("不该再问");
        Assert.True(await it.Chat.Send("还在吗"));
        it.Assistant.SetBase(Shared.Provider("custom")!, "http://127.0.0.1:1/v1");
        Assert.True(it.Assistant.NeedsAsking(await it.Assistant.Route()));

        it.Assistant.Setup = it.Assistant.Setup with { Now = null };
        Assert.False(await it.Chat.Send("在吗"));
        Assert.Equal("先选一个模型", said);
        it.Assistant.Use(new Pick("deepseek", "m", "M"));
        Assert.False(await it.Chat.Send("在吗"));
        Assert.Equal("先填 DeepSeek 的密钥", said);
        Assert.Equal(2, it.Fake.Seen.Count);
    });

    [Fact]
    public void 密钥只在凭据里_不在设置和对话里() => With(async it =>
    {
        const string key = "钥匙-abc123";
        await it.Assistant.SetKey("custom", $" {key} \n");
        // 记的是哪一家、哪个地址的。
        Assert.Equal(key, it.Secrets.All[$"ai:custom http://127.0.0.1:{it.Fake.Port}"]);
        await it.Chat.Send("在吗");
        Assert.Equal($"Bearer {key}", it.Fake.Seen[^1].Headers["authorization"]);
        await it.Assistant.Leave();
        foreach (var file in Directory.EnumerateFiles(it.Home, "*", SearchOption.AllDirectories).Where(file => file.EndsWith(".json"))) Assert.DoesNotContain("abc123", File.ReadAllText(file));
        await it.Assistant.SetKey("custom", "");
        Assert.Empty(it.Secrets.All);
        await it.Chat.Send("在吗");
        Assert.False(it.Fake.Seen[^1].Headers.ContainsKey("authorization"));
    });

    [Fact]
    public void 换了地址_旧密钥不跟过去_换回来还认得() => With(async it =>
    {
        var (own, other) = (Shared.Provider("custom")!, Own(new FakeModel()));
        await it.Assistant.SetKey("custom", "K1");
        Assert.True(await it.Assistant.HasKey("custom"));
        it.Assistant.SetBase(own, other.Base);
        Assert.False(await it.Assistant.HasKey("custom"));
        other.Answer = _ => FakeModel.Json(200, """{"data":[{"id":"m"}]}""");
        Assert.Equal(["m"], (await it.Assistant.Names(own)).Select(one => one.Id));
        await it.Assistant.Senses(own);
        other.Answer = _ => FakeModel.Says("好");
        Assert.Null(await it.Assistant.Try());
        await it.Chat.Send("在吗");
        Assert.Equal((4, "好"), (other.Seen.Count, it.Last.Text));
        Assert.All(other.Seen, one => Assert.False(one.Headers.ContainsKey("authorization")));
        // 新地址有新地址的密钥。
        await it.Assistant.SetKey("custom", "K2");
        await it.Chat.Send("在吗");
        Assert.Equal("Bearer K2", other.Seen[^1].Headers["authorization"]);
        // 只改了路径的还是那一处。
        it.Assistant.SetBase(own, other.Base + "/beta/");
        Assert.True(await it.Assistant.HasKey("custom"));
        it.Assistant.SetBase(own, it.Fake.Base);
        await it.Chat.Send("在吗");
        Assert.Equal("Bearer K1", it.Fake.Seen[^1].Headers["authorization"]);
        Assert.DoesNotContain("K1", it.Assistant.Setup.ToString());
    });

    [Fact]
    public void 选中的带进来_账号不发_说得出几处() => With(async it =>
    {
        var editor = await it.Open("账号.md");
        var text = editor.Draft.Text;
        var from = text.IndexOf("用户", StringComparison.Ordinal);
        editor.Reveal(default);
        ((Paper)Surface(editor)).Choose(from, text.Length);
        var chosen = it.Chat.Chosen!;
        it.Chat.Add(chosen);
        it.Chat.Drop(it.Chat.With[0]);
        Assert.Equal([CarryKind.Chosen], it.Chat.With.Select(one => one.Kind));
        await it.Chat.Send("这是什么");
        Assert.Contains(Cleaned.Account, it.LastAsked);
        Assert.DoesNotContain("芝麻", it.Fake.Seen[^1].Raw);
        Assert.Equal(1, ((Turn.Asked)it.Chat.Now.Turns[^2]).Hidden);
        // 选中的只带一次。
        Assert.Empty(it.Chat.With);
        await it.Chat.Send("再说说");
        Assert.Equal("再说说", it.LastAsked);
    }, ("账号.md", "# 家\n\n```server\n地址: nas\n用户: 小陈\n暗号: 芝麻开门\n```\n\n后面\n"));

    private static ISurface Surface(Editor editor) => (ISurface)typeof(Editor).GetField("surface", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(editor)!;

    [Fact]
    public void 太长的说得出少了多少() => With(async it =>
    {
        it.Assistant.Use(new Pick("custom", "m", "M", 1000));
        await it.Open("长.md");
        await it.Chat.Send("总结");
        var asked = (Turn.Asked)it.Chat.Now.Turns[0];
        Assert.InRange(Budget.Size(it.LastAsked), 1, 750);
        Assert.Equal(1800, asked.Left + Budget.Count(asked.Given.AsSpan(asked.Given.IndexOf('\n') + 1)));
        // 越说越长，前面的放不下就不带，说得出有几句。
        for (var turn = 0; turn < 6; turn++)
        {
            it.Fake.Next.Enqueue(FakeModel.Says(new string('答', 150)));
            await it.Chat.Send($"第 {turn} 问");
        }
        Assert.True(it.Last.Dropped > 0);
        Assert.True(it.Fake.Seen[^1].Body!["messages"]!.AsArray().Sum(one => Budget.Size(one!["content"]!.GetValue<string>())) < 900);
    }, ("长.md", string.Concat(Enumerable.Repeat("一二三四五六七八九\n", 200))));

    [Fact]
    public void 几兆的一篇_不整个洗完才发_停也不用等() => With(async it =>
    {
        var log = string.Concat(Enumerable.Repeat("2026-12-24 08:00 INFO worker-7 平常的一行日志，没有什么可说的\n", 120_000)) + "```\n末尾\n```\n";
        var route = await it.Assistant.Route();
        it.Assistant.Allow(route);
        var whole = await Timed(() => Task.Run(() => Cleaned.Of(log)));
        var all = new Span(0, log.Length);
        foreach (var words in (string[])["总结", "再短一点"])
        {
            var used = await Timed(() => it.Chat.Now.Ask(route, 2_000, words, [], [new("日志", log, all)]));
            Assert.True(used < whole / 2, $"整个洗要 {whole}，问一句用了 {used}");
            Assert.Contains("【日志】", it.LastAsked);
        }
        // 只选了末尾几个字，整篇都要认一遍；停下来不等它认完。
        var stopped = await Timed(async () =>
        {
            var asking = it.Chat.Now.Ask(route, 2_000, "这一句", [], [new("日志", log, all with { Start = log.Length - 6 })]);
            await Task.Delay(20);
            it.Chat.Now.Stop();
            await asking;
        });
        Assert.Equal((EndKind.Stopped, 2), (it.Last.End, it.Fake.Seen.Count));
        Assert.True(stopped < whole / 2, $"整个洗要 {whole}，停下来用了 {stopped}");

        static async Task<TimeSpan> Timed(Func<Task> work)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            await work();
            return watch.Elapsed;
        }
    });

    [Fact]
    public void 想的过程只在一轮工具里还给它_别处都不带() => With(async it =>
    {
        it.Chat.Now.Reads = true;
        var uses = FakeModel.Uses(("list_tags", "{}"));
        it.Fake.Next.Enqueue(uses with { Parts = [FakeModel.Thinks("先看标签").Parts[0], .. uses.Parts] });
        it.Fake.Next.Enqueue(FakeModel.Thinks("看完了", "没有标签。"));
        await it.Chat.Send("有哪些标签");
        Assert.Equal(["先看标签"], Kept());
        await it.Chat.Send("那就算了");
        Assert.Empty(Kept());
        it.Assistant.Use(new Pick("custom", "另一个", ""));
        await it.Chat.Send("还在吗");
        Assert.Empty(Kept());

        List<string> Kept() => [.. it.Fake.Seen[^1].Body!["messages"]!.AsArray().Select(one => one!["reasoning_content"]?.GetValue<string>()).OfType<string>()];
    }, ("茶.md", Tea));

    [Fact]
    public void 停下来的字留着_重来换掉它_前面的重来不动原来的() => With(async it =>
    {
        it.Fake.Next.Enqueue(FakeModel.Says("说到一半") with { Parts = [FakeModel.Says("说到一半").Parts[0]], Hangs = true });
        var asking = it.Chat.Send("讲讲茶");
        await Handy.Until(() => Task.FromResult(it.Chat.Now.Turns.Count == 2 && it.Last.Text.Length > 0), "出来字");
        Assert.True(it.Chat.Now.IsRunning);
        it.Chat.Now.Stop();
        await asking;
        Assert.Equal(("说到一半", EndKind.Stopped, false), (it.Last.Text, it.Last.End, it.Chat.Now.IsRunning));
        it.Fake.Next.Enqueue(FakeModel.Says("整个的"));
        await it.Chat.Again(it.Last);
        Assert.Equal(("整个的", 2), (it.Last.Text, it.Chat.Now.Turns.Count));
        await it.Chat.Send("第二问");
        var first = (Turn.Said)it.Chat.Now.Turns[1];
        it.Fake.Next.Enqueue(FakeModel.Says("又一遍"));
        await it.Chat.Again(first);
        Assert.Equal(["讲讲茶", "整个的", "第二问", "好", "讲讲茶", "又一遍"], it.Chat.Now.Turns.Select(turn => turn is Turn.Asked asked ? asked.Text : ((Turn.Said)turn).Text));
    });

    [Fact]
    public void 太长断了_接着说接在后面() => With(async it =>
    {
        it.Fake.Next.Enqueue(FakeModel.Ends("length", "说到"));
        await it.Chat.Send("讲讲茶");
        Assert.Equal((EndKind.Long, "说到"), (it.Last.End, it.Last.Text));
        it.Fake.Next.Enqueue(FakeModel.Says("这里"));
        await it.Chat.GoOn();
        Assert.Equal((EndKind.Done, "说到这里", 2), (it.Last.End, it.Last.Text, it.Chat.Now.Turns.Count));
        Assert.Equal(["user", "assistant", "user"], it.Fake.Seen[^1].Body!["messages"]!.AsArray().Skip(1).Select(one => one!["role"]!.GetValue<string>()));
        it.Fake.Next.Enqueue(FakeModel.Json(401, "{}"));
        await it.Chat.Send("再来");
        Assert.Equal((EndKind.Failed, "密钥不对，或者没有权限"), (it.Last.End, it.Last.Why));
        it.Fake.Next.Enqueue(FakeModel.Ends("content_filter"));
        await it.Chat.Again(it.Last);
        Assert.Equal(EndKind.Refused, it.Last.End);
    });

    [Fact]
    public void 两个窗口看同一次_谁也不盖掉谁() => With(async it =>
    {
        var other = it.Model.Branch();
        await other.Join();
        other.Chat!.Consent = _ => Task.FromResult(true);
        await it.Chat.Send("一边问的");
        await other.Chat.Open(it.Chat.Now.Id);
        Assert.Same(it.Chat.Now, other.Chat.Now);
        other.Chat.Drop(other.Chat.With[0]);
        await other.Chat.Send("另一边问的");
        Assert.Equal(4, it.Chat.Now.Turns.Count);
        // 一边正说着，另一边不能再问，字当场都看得见。
        it.Fake.Next.Enqueue(FakeModel.Says("慢") with { Rest = 60 });
        var slow = it.Chat.Send("慢慢说");
        await Handy.Until(() => Task.FromResult(other.Chat.Now.IsRunning), "正在说");
        Assert.False(await other.Chat.Send("插一句"));
        await slow;
        Assert.Equal(6, other.Chat.Now.Turns.Count);
        // 一边删了，另一边换成新的，不会又写出来。
        await it.Assistant.Delete(it.Chat.Now.Id);
        Assert.Empty(other.Chat.Now.Turns);
        Assert.Empty(await it.Assistant.History());
        await other.Part();
    });

    [Fact]
    public void 盘上的别处又写过_合到一起()
    {
        var home = Scratch();
        var (one, two) = (new Chats(home.File("chats")), new Chats(home.File("chats")));
        var start = new ChatFile(Guid.NewGuid(), "茶", DateTimeOffset.Now, DateTimeOffset.Now) { Turns = [new Turn.Asked(Guid.NewGuid(), At(0), "头一句")] };
        one.Save(start);
        var (mine, theirs) = (one.Open(start.Id)!, two.Open(start.Id)!);
        one.Save(mine with { Turns = [.. mine.Turns, new Turn.Asked(Guid.NewGuid(), At(2), "甲说的")], Changed = At(2) });
        var both = two.Save(theirs with { Turns = [.. theirs.Turns, new Turn.Asked(Guid.NewGuid(), At(1), "乙说的")], Changed = At(3), Name = "改过名", IsNamed = true })!;
        Assert.Equal(["头一句", "乙说的", "甲说的"], both.Turns.Select(turn => ((Turn.Asked)turn).Text));
        Assert.Equal((3, "改过名"), (one.Open(start.Id)!.Turns.Count, one.Open(start.Id)!.Name));
        // 找得到名字，也找得到说过的；坏了的不列。
        home.Put("{坏了", $"chats/{Guid.NewGuid()}.json");
        Assert.Single(one.All("甲说"));
        Assert.Single(one.All("改过 乙说的"));
        Assert.Empty(one.All("没有"));
        two.Delete(start.Id);
        Assert.Null(one.Save(mine with { Turns = [.. mine.Turns, new Turn.Asked(Guid.NewGuid(), At(5), "晚了")] }));
        Assert.Empty(one.All());
        Assert.Equal(new ChatFile(Guid.NewGuid(), "空的", At(0), At(0)).Turns, one.Save(new ChatFile(Guid.NewGuid(), "空的", At(0), At(0)))!.Turns);
        Assert.Empty(one.All());

        static DateTimeOffset At(int seconds) => new DateTimeOffset(2026, 12, 24, 8, 0, 0, TimeSpan.Zero).AddSeconds(seconds);
    }

    // 问整个库

    [Fact]
    public void 问整个库_编号点得动_对不上的去掉() => With(async it =>
    {
        Assert.Equal([CarryKind.All], it.Chat.With.Select(one => one.Kind));
        it.Fake.Next.Enqueue(FakeModel.Says("龙井八十度 [1]，", "听说还有 [9]。"));
        await it.Chat.Send("龙井多少度");
        Assert.Contains("[1] 茶 › 水温\n龙井八十度", it.LastAsked);
        Assert.DoesNotContain("部署", it.LastAsked);
        var cite = Assert.Single(((Turn.Asked)it.Chat.Now.Turns[0]).Cites, one => one.Section == "水温");
        Assert.Equal((1, "茶.md"), (cite.Number, cite.Path));
        Assert.Equal($"龙井八十度 [\\[1\\]]({Citing.Scheme}1)，听说还有。", Citing.Shown(it.Last.Text, it.Chat.Now.Numbers));
        Assert.Equal("龙井八十度  [[茶]]，听说还有。", it.Chat.Now.Plain(it.Last));
        it.Chat.Go(1);
        await Handy.Until(() => Task.FromResult(it.Model.Doc is not null), "跳过去");
        Assert.Equal("龙井八十度，岩茶一百度。", Tea[it.Model.Place!.Value.Start..it.Model.Place.Value.End].Trim());

        // 后面的编号接着往下排，单看不知道在问什么的连着上一句找。
        it.Model.Doc = null;
        it.Fake.Next.Enqueue(FakeModel.Says("一百度 [1]"));
        await it.Chat.Send("岩茶呢？");
        Assert.True(((Turn.Asked)it.Chat.Now.Turns[2]).Cites.All(one => one.Number > 1));

        // 一段都没有的，直说，不发。
        it.Chat.Start();
        var before = it.Fake.Seen.Count;
        await it.Chat.Send("指纹解锁");
        Assert.Equal(("笔记里没有写过这个。", before, null), (it.Last.Text, it.Fake.Seen.Count, it.Last.From));
    }, ("茶.md", Tea), ("手册.md", "# 手册\n\n部署之前先备份。\n"));

    [Theory]
    [InlineData("见 [1][2]。", "见 <1><2>。"), InlineData("[1]: http://a", "[1]: http://a"), InlineData("见 [1, 9、2]", "见 <1><2>"), InlineData("没有 [9]。", "没有。"), InlineData("`a[1]` 和 [1]", "`a[1]` 和 <1>")]
    [InlineData("```\na[1]\n```\n[1]", "```\na[1]\n```\n<1>"), InlineData("[1](http://a) [字] [ ] 做", "[1](http://a) [字] [ ] 做"), InlineData("a[1]: b", "a[1]: b"), InlineData("[12345]", "[12345]")]
    public void 编号怎么换(string text, string want) => Assert.Equal(want, Citing.Plain(text, [1, 2], number => $"<{number}>"));

    [Fact]
    public void 说到一半的编号先不给看()
    {
        Assert.Equal("见", Citing.Shown("见 [", [1], isGrowing: true));
        Assert.Equal("见", Citing.Shown("见 [1", [1], isGrowing: true));
        Assert.Equal("见 [1", Citing.Shown("见 [1", [1]));
        Assert.Equal("- [x", Citing.Shown("- [x", [1], isGrowing: true));
    }

    [Fact]
    public void 某个文件夹_某个标签() => With(async it =>
    {
        it.Chat.Add(new Carry(CarryKind.Folder, "项目", it.Desk.Place, "项目"));
        Assert.Equal([CarryKind.Folder], it.Chat.With.Select(one => one.Kind));
        await it.Chat.Send("备份怎么做");
        Assert.Equal(["项目/手册.md"], ((Turn.Asked)it.Chat.Now.Turns[0]).Cites.Select(one => one.Path));
        it.Chat.Start();
        it.Chat.Add(new Carry(CarryKind.Tag, "#喝的", Path: "喝的"));
        await it.Chat.Send("备份怎么做");
        Assert.Equal(["茶.md"], ((Turn.Asked)it.Chat.Now.Turns[0]).Cites.Select(one => one.Path));
    }, ("茶.md", "# 茶\n\n备份一点茶叶。#喝的\n"), ("项目/手册.md", "# 手册\n\n先备份数据库。\n"));

    [Fact]
    public void 挑带什么_双链认得出_没写过的能不带笔记直接问() => With(async it =>
    {
        async Task<string> Names(CarryKind kind, string words) => string.Join(' ', (await it.Chat.Offer(kind, words)).Select(one => one.Name).Order(StringComparer.Ordinal));
        Assert.Equal("手册 茶", await Names(CarryKind.Doc, ""));
        Assert.Equal("手册", await Names(CarryKind.Doc, "项目/"));
        Assert.Equal("项目 项目/甲", await Names(CarryKind.Folder, ""));
        Assert.Equal("项目/甲", await Names(CarryKind.Folder, "甲"));
        Assert.Equal("#喝的", await Names(CarryKind.Tag, "喝"));
        Assert.Single(await it.Chat.Offer(CarryKind.Doc, "", most: 1));

        Assert.Equal("项目/甲/手册.md", Assert.Single(await it.Chat.Follow("手册")).Path);
        await it.Open("茶.md");
        Assert.Equal("项目/甲/手册.md", Assert.Single(await it.Chat.Follow("项目/甲/手册")).Path);
        Assert.Empty(await it.Chat.Follow("没有这一篇"));

        it.Chat.Start();
        it.Chat.Drop(it.Chat.With[0]);
        it.Chat.Add(new Carry(CarryKind.All, "整个库"));
        await it.Chat.Send("指纹解锁");
        var asked = it.Fake.Seen.Count;
        Assert.Null(it.Last.From);
        it.Fake.Next.Enqueue(FakeModel.Says("按一下就行。"));
        await it.Chat.Bare(it.Last);
        Assert.Equal((asked + 1, "指纹解锁", "按一下就行。", 4), (it.Fake.Seen.Count, it.LastAsked, it.Last.Text, it.Chat.Now.Turns.Count));
    }, ("茶.md", "# 茶\n\n烫杯子。#喝的\n"), ("项目/甲/手册.md", "# 手册\n\n先备份数据库。\n"));

    [Fact]
    public void 不用了就什么都不发_删密钥把那一家也忘掉() => With(async it =>
    {
        var paid = Shared.Providers.First(one => !one.Keyless);
        await it.Assistant.SetKey(paid.Id, " 假的 ");
        it.Assistant.Use(new Pick(paid.Id, "x", "X"));
        Assert.True(await it.Assistant.HasKey(paid.Id));
        await it.Assistant.DropKey(paid);
        Assert.False(await it.Assistant.HasKey(paid.Id));
        Assert.Null(it.Assistant.Now);
        Assert.Equal(["custom"], it.Assistant.Setup.Used.Select(one => one.Provider));
        it.Assistant.Use(it.Assistant.Setup.Used[0]);
        it.Assistant.Rest();
        var before = it.Fake.Seen.Count;
        Assert.False(await it.Chat.Send("在吗"));
        Assert.Equal((before, 1), (it.Fake.Seen.Count, it.Assistant.Setup.Used.Count));
    }, ("茶.md", Tea));

    [Theory]
    [InlineData(EndKind.Done, null, null, Ending.Next.Nothing), InlineData(EndKind.Stopped, null, null, Ending.Next.Nothing), InlineData(EndKind.Long, null, "太长，到这里断了", Ending.Next.GoOn)]
    [InlineData(EndKind.Failed, "密钥不对", "密钥不对", Ending.Next.Again), InlineData(EndKind.Cut, null, "连接断了", Ending.Next.Again), InlineData(EndKind.Cut, "等了很久", "等了很久", Ending.Next.Again), InlineData(EndKind.Refused, null, "这一段它不肯答", Ending.Next.Nothing)]
    public void 说完了没有_写什么_接着能做什么(EndKind end, string? why, string? words, Ending.Next next) => Assert.Equal((words, next), Ending.Of(end, why));

    // 自己翻

    [Fact]
    public void 自己翻笔记_提议的改动点了才写_一次撤回来() => With(async it =>
    {
        it.Chat.Now.Reads = true;
        it.Fake.Next.Enqueue(FakeModel.Uses(("search_notes", """{"query":"龙井水温"}"""), ("list_tags", "{}")));
        it.Fake.Next.Enqueue(FakeModel.Uses(("read_note", """{"path":"茶.md"}""")));
        it.Fake.Next.Enqueue(FakeModel.Uses(("edit_note", """{"path":"茶.md","old":"龙井八十度","new":"龙井八十五度"}"""), ("append_note", """{"path":"茶.md","text":"水要新鲜。"}""")));
        it.Fake.Next.Enqueue(FakeModel.Uses(("create_note", """{"path":"新的.md","text":"# 新的\n"}""")));
        it.Fake.Next.Enqueue(FakeModel.Says("提了三处，见 [[茶]]。"));
        await it.Chat.Send("把龙井改成八十五度");
        Assert.Equal(["找“龙井水温”", "看有哪些标签", "读 茶.md", "提议改 茶.md", "提议在 茶.md 末尾加一段", "提议新建 新的.md"], it.Last.Steps);
        Assert.Equal(("提了三处，见 [[茶]]。", 3, EndKind.Done), (it.Last.Text, it.Last.Changes.Count, it.Last.End));
        Assert.Equal(Tea, it.Desk.Folder.Text("茶.md"));
        var body = it.Fake.Seen[^1].Body!;
        Assert.Equal(["system", "user", "assistant", "tool", "tool", "assistant", "tool", "assistant", "tool", "tool", "assistant", "tool"], body["messages"]!.AsArray().Select(one => one!["role"]!.GetValue<string>()));
        Assert.Equal(Shared.Tools.Count, body["tools"]!.AsArray().Count);

        await it.Chat.Apply(it.Last, [it.Last.Changes[0]]);
        Assert.Equal(Tea.Replace("龙井八十度", "龙井八十五度"), it.Desk.Folder.Text("茶.md"));
        Assert.Equal(2, it.Last.Waiting.Count());
        it.Chat.Refuse(it.Last, [it.Last.Changes[2]]);
        await it.Chat.Apply(it.Last, [.. it.Last.Waiting]);
        Assert.Equal(Tea.Replace("龙井八十度", "龙井八十五度") + "\n水要新鲜。\n", it.Desk.Folder.Text("茶.md"));
        Assert.Empty(it.Last.Waiting);
        Assert.Null(it.Desk.Folder.Text("新的.md"));
        Assert.True(it.Chat.CanUndo(it.Last));
        await it.Chat.Undo(it.Last);
        Assert.Equal(Tea, it.Desk.Folder.Text("茶.md"));
        Assert.Equal(2, it.Last.Waiting.Count());

        // 接着问的时候，前面翻过的不再带一遍，也没有对不上号的工具。
        await it.Chat.Send("还有呢");
        Assert.DoesNotContain(it.Fake.Seen[^1].Body!["messages"]!.AsArray(), one => one!["role"]!.GetValue<string>() == "tool" || one["tool_calls"] is not null);
    }, ("茶.md", Tea));

    [Fact]
    public void 翻笔记时藏掉的_也说得出几处() => With(async it =>
    {
        it.Chat.Now.Reads = true;
        it.Fake.Next.Enqueue(FakeModel.Uses(("read_note", """{"path":"家里.md"}""")));
        it.Fake.Next.Enqueue(FakeModel.Uses(("search_notes", """{"query":"机身型号"}"""), ("list_tags", "{}")));
        it.Fake.Next.Enqueue(FakeModel.Says("好"));
        await it.Chat.Send("家里的密码是什么");
        Assert.All(it.Fake.Seen, one => Assert.DoesNotMatch("芝麻|abc12345|xyz98765", one.Raw));
        Assert.Equal((3, 0), (it.Last.Hidden, ((Turn.Asked)it.Chat.Now.Turns[^2]).Hidden));
        // 重来的不和上一次的加在一起。
        it.Fake.Next.Enqueue(FakeModel.Uses(("read_note", """{"path":"家里.md"}""")));
        await it.Chat.Again(it.Last);
        Assert.Equal(2, it.Last.Hidden);
    }, ("家里.md", "# 家里\n\n```server\n地址: nas\n暗号: 芝麻开门\n```\n\n密码：abc12345\n"), ("设备.md", "# 设备\n\n口令：xyz98765，机身型号在底下。\n"));

    [Fact]
    public void 一直翻个不停的_到十六次停下() => With(async it =>
    {
        it.Chat.Now.Reads = true;
        it.Fake.Answer = _ => FakeModel.Uses(("list_tags", "{}"));
        await it.Chat.Send("翻");
        Assert.Equal((Conversation.MostRounds, EndKind.Long, "翻了 16 次，先停在这里"), (it.Fake.Seen.Count, it.Last.End, it.Last.Why));
        // 翻到一半也停得下来。
        it.Fake.Answer = _ => FakeModel.Uses(("list_tags", "{}")) with { Rest = 60 };
        var asking = it.Chat.Send("再翻");
        await Handy.Until(() => Task.FromResult(it.Chat.Now.Turns.Count == 4 && it.Last.Steps.Any()), "翻了一次");
        it.Chat.Now.Stop();
        await asking;
        Assert.Equal(EndKind.Stopped, it.Last.End);
        // 停在半截的那一轮有工具没有结果，下次带上去对面会说不认，所以只带说过的字。
        it.Fake.Answer = _ => FakeModel.Says("好");
        await it.Chat.Send("算了");
        Assert.Equal("好", it.Last.Text);
    }, ("茶.md", Tea));

    [Fact]
    public void 开着的一篇也改_光标和没存的字都在() => With(async it =>
    {
        var editor = await it.Open("茶.md");
        it.Chat.Now.Reads = true;
        it.Fake.Next.Enqueue(FakeModel.Uses(("edit_note", """{"path":"茶.md","old":"盖碗","new":"紫砂壶"}""")));
        it.Fake.Next.Enqueue(FakeModel.Says("好了"));
        await it.Chat.Send("改");
        ((Paper)Surface(editor)).Choose(0);
        editor.Insert("前言\n");
        await it.Chat.Apply(it.Last, it.Last.Changes);
        await Handy.Until(() => Task.FromResult(editor.Draft.Text == "前言\n" + Tea.Replace("盖碗", "紫砂壶")), editor.Draft.Text);
        await editor.Save();
        Assert.Equal(editor.Draft.Text, it.Desk.Folder.Text("茶.md"));
    }, ("茶.md", Tea));

    // 选中的字

    private static async Task<Errand> Do(Desktop it, string job, string? words = null)
    {
        var errand = it.Chat.Begin(Shared.Tasks.First(one => one.Id == job))!;
        await errand.Start(words);
        return errand;
    }

    [Fact]
    public void 改写选中的_换上只算一步() => With(async it =>
    {
        var editor = await it.Open("茶.md");
        var at = Tea.IndexOf("龙井", StringComparison.Ordinal);
        ((Paper)Surface(editor)).Choose(at, at + "龙井八十度".Length);
        it.Fake.Next.Enqueue(FakeModel.Says("好的，以下是改写后的内容：\n\n", "龙井用八十五度的水"));
        var errand = await Do(it, "polish");
        Assert.EndsWith("原样留着。\n\n龙井八十度", it.LastAsked);
        Assert.Equal(("龙井用八十五度的水", EndKind.Done, true), (errand.Text, errand.End, errand.CanReplace));
        Assert.Equal("龙井[用]八十[五]度[的水]", string.Concat(errand.Pieces.Select(one => one.Kind == ContrastKind.Same ? one.Text : $"[{one.Text}]")));
        Assert.Equal(Tea, editor.Draft.Text);
        Assert.True(errand.Replace());
        Assert.Equal(Tea.Replace("龙井八十度", "龙井用八十五度的水"), editor.Draft.Text);
        // 光标停在新字后面，接着写就行。
        Assert.Equal(Span.At(editor.Draft.Text.IndexOf("的水，", StringComparison.Ordinal) + 2), editor.Selected);
        editor.Undo();
        Assert.Equal(Tea, editor.Draft.Text);
    }, ("茶.md", Tea));

    [Fact]
    public void 等的时候改过前面_照原来的字找_找不到就只能拷贝() => With(async it =>
    {
        var editor = await it.Open("茶.md");
        var paper = (Paper)Surface(editor);
        var at = Tea.IndexOf("盖碗", StringComparison.Ordinal);
        paper.Choose(at, at + 2);
        it.Fake.Next.Enqueue(FakeModel.Says("紫砂壶") with { Rest = 80 });
        var work = Do(it, "polish");
        paper.Choose(0);
        editor.Insert("盖碗的来历\n\n");
        var errand = await work;
        Assert.True(errand.Replace());
        Assert.Equal("盖碗的来历\n\n" + Tea.Replace("盖碗", "紫砂壶"), editor.Draft.Text);

        at = editor.Draft.Text.IndexOf("岩茶一百度", StringComparison.Ordinal);
        paper.Choose(at, at + 5);
        errand = await Do(it, "polish");
        editor.Swap(new Span(at, at + 5), "没了");
        Assert.Equal((false, false, true), (errand.CanReplace, errand.CanPut, errand.IsLost));
        Assert.False(errand.Replace());
    }, ("茶.md", Tea));

    [Fact]
    public void 放在后面_另起一段_没选就是光标那一段() => With(async it =>
    {
        var editor = await it.Open("茶.md");
        var paper = (Paper)Surface(editor);
        paper.Choose(Tea.IndexOf("岩茶", StringComparison.Ordinal));
        it.Fake.Next.Enqueue(FakeModel.Says("Longjing at 80°C."));
        var errand = await Do(it, "translate");
        Assert.Contains("翻译成英文", it.LastAsked);
        Assert.EndsWith("\n\n龙井八十度，岩茶一百度。", it.LastAsked);
        Assert.False(errand.CanReplace);
        Assert.True(errand.PutAfter());
        Assert.Equal(Tea.Replace("一百度。\n", "一百度。\n\nLongjing at 80°C.\n"), editor.Draft.Text);

        // 续写接在光标那里；整篇的放在末尾。
        await editor.SaveNow();
        paper.Choose(editor.Draft.Length - 1);
        it.Fake.Next.Enqueue(FakeModel.Says("其次是紫砂壶。"));
        Assert.True((await Do(it, "continue")).PutAfter());
        Assert.EndsWith("盖碗最合适。其次是紫砂壶。\n", editor.Draft.Text);
        it.Fake.Next.Enqueue(FakeModel.Says("- [ ] 买盖碗"));
        Assert.True((await Do(it, "tasks")).PutAfter());
        Assert.EndsWith("其次是紫砂壶。\n\n- [ ] 买盖碗\n", editor.Draft.Text);
        it.Fake.Next.Enqueue(FakeModel.Says("没有。"));
        errand = await Do(it, "tasks");
        Assert.Equal((true, false), (errand.IsNothing, errand.CanPut));
        it.Fake.Next.Enqueue(FakeModel.Says("说的是茶。"));
        errand = await Do(it, "summary");
        Assert.Equal((false, true, "说的是茶。"), (errand.CanReplace, errand.CanPut, errand.Text));
    }, ("茶.md", Tea));

    [Fact]
    public void 夹着密钥的_换回去还是原来的密钥() => With(async it =>
    {
        var editor = await it.Open("记.md");
        ((Paper)Surface(editor)).Choose(0, editor.Draft.Length);
        it.Fake.Next.Enqueue(FakeModel.Says($"新路由器密码：{Cleaned.Key}，别忘"));
        var errand = await Do(it, "polish");
        Assert.DoesNotContain("abc12345", it.Fake.Seen[^1].Raw);
        Assert.Equal((1, true, "新路由器密码：abc12345，别忘\n"), (errand.Hidden, errand.CanReplace, errand.Text));
        it.Fake.Next.Enqueue(FakeModel.Says("新路由器的密码别忘"));
        await errand.Start();
        Assert.Equal((true, false, true), (errand.IsOdd, errand.CanReplace, errand.CanPut));
        // 整段都是账号的不发。
        ((Paper)Surface(editor)).Choose(editor.Draft.Text.IndexOf("abc", StringComparison.Ordinal), editor.Draft.Text.IndexOf("abc", StringComparison.Ordinal) + 8);
        var before = it.Fake.Seen.Count;
        errand = await Do(it, "polish");
        Assert.Equal((before, EndKind.Failed), (it.Fake.Seen.Count, errand.End));
        Assert.Contains("没有发", errand.Why);
    }, ("记.md", "路由器密码：abc12345\n"));

    [Fact]
    public void 两处密钥_模型换了先后_各回各的位置() => With(async it =>
    {
        var editor = await it.Open("记.md");
        ((Paper)Surface(editor)).Choose(0, editor.Draft.Length);
        // 收到什么就把那两句对调着答回来。
        it.Fake.Answer = ask => ask.Body!["messages"]!.AsArray()[^1]!["content"]!.GetValue<string>().Trim().Split('\n') is [.., var one, var two] ? FakeModel.Says(two + "\n" + one) : FakeModel.Says("好");
        var errand = await Do(it, "polish");
        Assert.DoesNotMatch("aaa1111|bbb2222", it.Fake.Seen[^1].Raw);
        Assert.Equal((2, true, "NAS 密码：bbb2222\n路由器密码：aaa1111\n"), (errand.Hidden, errand.CanReplace, errand.Text));
        // 对不上号的换不上；占位的字也不写进笔记。
        it.Fake.Answer = _ => FakeModel.Says($"密码：{Cleaned.Key}、{Cleaned.Key}");
        await errand.Start();
        Assert.Equal((true, false, false), (errand.IsOdd, errand.CanReplace, errand.CanPut));
        // 少了一处的不能换掉原文，放在后面不要紧，原文还在。
        it.Fake.Answer = ask => FakeModel.Says(ask.Body!["messages"]!.AsArray()[^1]!["content"]!.GetValue<string>().Trim().Split('\n')[^1]);
        await errand.Start();
        Assert.Equal((true, false, true, "NAS 密码：bbb2222\n"), (errand.IsOdd, errand.CanReplace, errand.CanPut, errand.Text));
    }, ("记.md", "路由器密码：aaa1111\nNAS 密码：bbb2222\n"));

    [Fact]
    public void 等着点发的时候正文变了_还是照开始那一份洗() => With(async it =>
    {
        var editor = await it.Open("家.md");
        var text = editor.Draft.Text;
        ((Paper)Surface(editor)).Choose(text.IndexOf("用户", StringComparison.Ordinal), text.Length);
        it.Chat.Consent = _ =>
        {
            editor.Swap(Span.At(0), "加一行\n");
            return Task.FromResult(true);
        };
        var errand = await Do(it, "polish");
        Assert.DoesNotContain("芝麻", it.Fake.Seen[^1].Raw);
        Assert.Equal((1, EndKind.Done), (errand.Hidden, errand.End));
        // 摆着的时候前面又写了字，再来一遍也一样。
        editor.Swap(Span.At(0), "再加一行\n");
        await errand.Start();
        Assert.Equal((2, 1), (it.Fake.Seen.Count, errand.Hidden));
        Assert.DoesNotContain("芝麻", it.Fake.Seen[^1].Raw);
    }, ("家.md", "# 家\n\n```server\n地址: nas\n用户: 小陈\n暗号: 芝麻开门\n```\n\n后面\n"));

    [Fact]
    public void 太长的续写_藏掉的还说得出_换得回来() => With(async it =>
    {
        it.Assistant.Use(new Pick("custom", "m", "M", 1000));
        var editor = await it.Open("长.md");
        ((Paper)Surface(editor)).Choose(editor.Draft.Length);
        it.Fake.Next.Enqueue(FakeModel.Says($"密码还是{Cleaned.Key}"));
        var errand = await Do(it, "continue");
        Assert.DoesNotMatch("abc12345|xyz98765", it.Fake.Seen[^1].Raw);
        Assert.True(errand.Left > 0);
        Assert.Equal((1, "密码还是abc12345"), (errand.Hidden, errand.Text));
        Assert.True(errand.PutAfter());
        Assert.DoesNotContain("没有发送", editor.Draft.Text);
        Assert.EndsWith("末尾一句密码还是abc12345", editor.Draft.Text);
    }, ("长.md", "口令：xyz98765\n" + string.Concat(Enumerable.Repeat("一二三四五六七八九\n", 200)) + "密码：abc12345\n末尾一句"));

    [Fact]
    public void 只看不改的来源_看得到换不了_自己说的要先说() => With(async it =>
    {
        var editor = await it.Open("茶.md");
        await it.Model.SetReadOnly(it.Desk.Place, true);
        ((Paper)Surface(editor)).Choose(0, 5);
        var errand = await Do(it, "polish");
        Assert.Equal(("好", false, false, false), (errand.Text.Trim(), errand.CanReplace, errand.CanPut, errand.IsLost));
        var before = it.Fake.Seen.Count;
        errand = await Do(it, "ask");
        Assert.Equal((null, before), (errand.End, it.Fake.Seen.Count));
        await errand.Start("改得活泼一点");
        Assert.Contains("照这个要求改下面这段：改得活泼一点\n", it.LastAsked);
        Assert.True(Acts.Jobs[0].Can(it.Model));
        it.Assistant.Setup = it.Assistant.Setup with { Now = null };
        Assert.False(Acts.Jobs[0].Can(it.Model));
        Assert.True(Acts.Chat.Can(it.Model));
    }, ("茶.md", Tea));
}
