using Markio.Chat;
using Markio.Tests.Library;
using Markio.Text;
using Markio.Writing;
using Xunit;

namespace Markio.Tests.Chat;

/// <summary>重来、接着说：该带的都带上，没成的放得回去。</summary>
public partial class ChatTests
{
    /// <summary>刚开始备就按停，什么都还没备好。</summary>
    private static async Task StopEarly(Desktop it, string words)
    {
        it.Chat.Now.Changed += Stop;
        await it.Chat.Send(words);
        it.Chat.Now.Changed -= Stop;
        Assert.Equal((EndKind.Stopped, 0), (it.Last.End, it.Fake.Seen.Count));

        void Stop()
        {
            if (it.Chat.Now.IsRunning) it.Chat.Now.Stop();
        }
    }

    /// <summary>关了再开：另一个应用从盘上读同一次对话。</summary>
    private async Task Reopened(Desktop it, Func<ChatState, Task> work)
    {
        var assistant = new Assistant(it.Home, it.Secrets, new Keeping { Talking = it.Assistant.Setup }, Own(new Web()), (_, _) => Task.CompletedTask);
        var other = new AppModel(it.Desk.Library, new Keeping()) { IsDesk = true, Assistant = assistant };
        await other.Chat!.Open(it.Chat.Now.Id);
        other.Chat.Consent = _ => Task.FromResult(true);
        await work(other.Chat);
        await assistant.Leave();
    }

    private static IReadOnlyList<string> Contents(Desktop it) => [.. it.Fake.Seen[^1].Body!["messages"]!.AsArray().Select(one => one!["content"]?.GetValue<string>() ?? "")];

    [Fact]
    public void 没备好就停下的_重来照样带着那一篇() => With(async it =>
    {
        await it.Open("茶.md");
        await StopEarly(it, "总结");
        await it.Chat.Again(it.Last);
        Assert.Contains("【茶.md】\n" + Tea, it.LastAsked);
        Assert.EndsWith("总结", it.LastAsked);
        Assert.Equal((EndKind.Done, "好", 2), (it.Last.End, it.Last.Text, it.Chat.Now.Turns.Count));
        // 备好了的再重来，还照当时给的。
        await it.Chat.Again(it.Last);
        Assert.Contains("【茶.md】\n" + Tea, it.LastAsked);
    }, ("茶.md", Tea));

    [Fact]
    public void 没备好就停下的_重来照样去找() => With(async it =>
    {
        await StopEarly(it, "龙井多少度");
        await it.Chat.Again(it.Last);
        Assert.Contains("[1] 茶 › 水温\n龙井八十度", it.LastAsked);
        Assert.Contains(((Turn.Asked)it.Chat.Now.Turns[0]).Cites, one => one is { Number: 1, Section: "水温" });
        // 一段都没有的，也还是直说。
        it.Chat.Start();
        it.Chat.Now.Changed += Stop;
        await it.Chat.Send("指纹解锁");
        it.Chat.Now.Changed -= Stop;
        var before = it.Fake.Seen.Count;
        await it.Chat.Again(it.Last);
        Assert.Equal(("笔记里没有写过这个。", before), (it.Last.Text, it.Fake.Seen.Count));

        void Stop() => it.Chat.Now.Stop();
    }, ("茶.md", Tea));

    /// <summary>搜索会忽然用不了的库。</summary>
    public class Faulty : System.Reflection.DispatchProxy
    {
        public ILibrary Own { get; set; } = null!;
        public bool IsDown { get; set; }

        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args) =>
            IsDown && method!.Name == nameof(ILibrary.Ask) ? throw new Trouble(TroubleCode.Other, "搜索暂时用不了") : method!.Invoke(Own, args);
    }

    [Fact]
    public void 备的时候出了错_再试照样去找() => With(async it =>
    {
        var library = System.Reflection.DispatchProxy.Create<ILibrary, Faulty>();
        var faulty = (Faulty)(object)library;
        (faulty.Own, faulty.IsDown) = (it.Desk.Library, true);
        var (own, route) = (it.Assistant.New(library), await it.Assistant.Route());
        it.Assistant.Allow(route);
        await own.Ask(route, 60_000, "龙井多少度", [new Carry(CarryKind.All, "整个库")], []);
        Assert.Equal(("搜索暂时用不了", 0), (((Turn.Said)own.Turns[1]).Why, it.Fake.Seen.Count));
        faulty.IsDown = false;
        await own.Again(route, 60_000, _ => Task.FromResult<IReadOnlyList<Shown>>([]));
        Assert.Contains("[1] 茶 › 水温\n龙井八十度", it.LastAsked);
        Assert.Equal((2, "好"), (own.Turns.Count, ((Turn.Said)own.Turns[1]).Text));
    }, ("茶.md", Tea));

    [Fact]
    public void 没备好就停下的_选中的字重开以后也还在() => With(async it =>
    {
        var editor = await it.Open("家.md");
        Choose(editor, "用户: 小陈\n暗号: 芝麻开门\n```\n\n后面");
        it.Chat.Add(it.Chat.Chosen!);
        it.Chat.Drop(it.Chat.With[0]);
        await StopEarly(it, "这是什么");
        var file = Path.Combine(it.Home, "chats", $"{it.Chat.Now.Id}.json");
        await Handy.Until(() => Task.FromResult(File.Exists(file) && File.ReadAllText(file).Contains("后面")), "选中的字存进去");
        Assert.DoesNotContain("芝麻", File.ReadAllText(file));
        await Reopened(it, async chat =>
        {
            await chat.Again((Turn.Said)chat.Now.Turns[^1]);
            Assert.Contains("里选中的】\n" + Cleaned.Account + "\n\n后面", it.LastAsked);
            Assert.Equal((2, 1), (chat.Now.Turns.Count, ((Turn.Asked)chat.Now.Turns[0]).Hidden));
        });
    }, ("家.md", "# 家\n\n```server\n地址: nas\n用户: 小陈\n暗号: 芝麻开门\n```\n\n后面\n"));

    [Fact]
    public void 翻笔记时问的_关了翻笔记再重来_先找好再问() => With(async it =>
    {
        it.Chat.Now.Reads = true;
        await it.Chat.Send("龙井多少度");
        Assert.DoesNotContain("八十度", it.LastAsked);
        it.Chat.Now.Reads = false;
        await it.Chat.Again(it.Last);
        Assert.Contains("[1] 茶 › 水温\n龙井八十度", it.LastAsked);
    }, ("茶.md", Tea));

    private static readonly string Long = "这一篇的开头\n" + string.Concat(Enumerable.Repeat("一二三四五六七八九\n", 55));

    [Fact]
    public void 前面附着的正文带不上_说得出来() => With(async it =>
    {
        it.Assistant.Use(new Pick("custom", "m", "M", 1000));
        await it.Open("甲.md");
        await it.Chat.Send("讲讲");
        // 还是这一篇的，这次又给了一遍，没有丢。
        await it.Chat.Send("再讲讲");
        Assert.Equal((0, 0), (it.Last.Bared, it.Last.Dropped));
        await it.Open("乙.md");
        await it.Chat.Send("和刚才那篇比呢");
        Assert.DoesNotContain(Contents(it), one => one.Contains("这一篇的开头"));
        Assert.Equal((2, 0), (it.Last.Bared, it.Last.Dropped));
        Assert.Equal(["太长，前面 2 次附着的正文没带上"], Ending.Notes(0, 0, dropped: it.Last.Dropped, bared: it.Last.Bared));
        // 装得多的就都带得上。
        it.Assistant.Use(new Pick("custom", "m", "M"));
        await it.Chat.Again(it.Last);
        Assert.Equal(0, it.Last.Bared);
        Assert.Contains(Contents(it), one => one.Contains("这一篇的开头"));
    }, ("甲.md", Long), ("乙.md", "# 乙\n\n短的\n"));

    [Fact]
    public void 换成装得少的_重来和接着说都还带着正文() => With(async it =>
    {
        await it.Open("长.md");
        await it.Chat.Send("第一问");
        it.Fake.Next.Enqueue(FakeModel.Ends("length", "说到"));
        await it.Chat.Send("第二问");
        Assert.Equal("第二问", it.LastAsked);
        var old = it.Chat.Now.Turns[2];

        it.Assistant.Use(new Pick("custom", "m", "M", 1000));
        await it.Chat.GoOn();
        Assert.Contains("这一篇的开头", Contents(it)[^3]);
        Assert.Equal(("说到好", 0), (it.Last.Text, it.Last.Bared));
        Assert.InRange(Contents(it).Sum(one => Budget.Size(one)), 500, 800);
        await it.Chat.Again(it.Last);
        Assert.Contains("【长.md】\n这一篇的开头", it.LastAsked);
        Assert.EndsWith("第二问", it.LastAsked);
        Assert.Equal((4, 0), (it.Chat.Now.Turns.Count, it.Last.Bared));
        Assert.NotEqual(old, it.Chat.Now.Turns[2]);
    }, ("长.md", Long));

    [Fact]
    public void 换成装得少的_重来没成_一问一答都放回去() => With(async it =>
    {
        await it.Open("长.md");
        await it.Chat.Send("第一问");
        await it.Chat.Send("第二问");
        var (asked, said) = (it.Chat.Now.Turns[2], it.Last);
        it.Assistant.Use(new Pick("custom", "m", "M", 1000));
        it.Fake.Next.Enqueue(FakeModel.Json(401, "{}"));
        await it.Chat.Again(it.Last);
        Assert.Contains("这一篇的开头", it.LastAsked);
        Assert.Equal((asked, said.Id, EndKind.Failed), (it.Chat.Now.Turns[2], it.Last.Id, it.Last.End));
    }, ("长.md", Long));

    [Fact]
    public void 重来翻满十六轮_还没出字也能接着说_说不出来才放回旧的() => With(async it =>
    {
        it.Chat.Now.Reads = true;
        it.Fake.Next.Enqueue(FakeModel.Says("旧的"));
        await it.Chat.Send("翻");
        var old = it.Last;
        await Turned();
        var kept = new Chats(Path.Combine(it.Home, "chats"));
        await it.Chat.Now.Save();
        Assert.True(((Turn.Said)kept.Open(it.Chat.Now.Id)!.Turns[^1]).CanGoOn);
        it.Fake.Answer = _ => FakeModel.Says("看完了");
        await it.Chat.GoOn();
        Assert.Equal(Conversation.MostRounds, Roles(it).Count(one => one == "tool"));
        Assert.Equal(("看完了", EndKind.Done, 2), (it.Last.Text, it.Last.End, it.Chat.Now.Turns.Count));

        // 接着说也没说出来的，才回到旧的那句；中间又重来过一次也一样。
        old = it.Last;
        await Turned();
        await it.Chat.Again(it.Last);
        Assert.Equal(EndKind.Long, it.Last.End);
        it.Fake.Next.Enqueue(FakeModel.Json(401, "{}"));
        await it.Chat.GoOn();
        Assert.Equal((old.Id, "看完了", EndKind.Failed), (it.Last.Id, it.Last.Text, it.Last.End));

        // 又问了别的，旧的就不会再跑回来。
        await Turned();
        it.Fake.Next.Enqueue(FakeModel.Json(401, "{}"));
        await it.Chat.Send("别的");
        Assert.Equal((4, "", EndKind.Failed), (it.Chat.Now.Turns.Count, it.Last.Text, it.Last.End));

        async Task Turned()
        {
            it.Fake.Answer = _ => FakeModel.Uses(("read_note", """{"path":"茶.md"}"""));
            await it.Chat.Again(it.Last);
            Assert.Equal((EndKind.Long, "翻了 16 次，先停在这里", Conversation.MostRounds), (it.Last.End, it.Last.Why, it.Last.Steps.Count()));
            Assert.Equal(Ending.Next.GoOn, Ending.Of(it.Last.End, it.Last.Why, it.Last.CanGoOn).Next);
        }
    }, ("茶.md", Tea));

    [Fact]
    public void 关了翻笔记再接着说_不许用工具_还要用的不当成说完了() => With(async it =>
    {
        it.Chat.Now.Reads = true;
        it.Fake.Answer = _ => FakeModel.Uses(("read_note", """{"path":"茶.md"}"""));
        await it.Chat.Send("翻");
        Assert.Null(it.Fake.Seen[^1].Body!["tool_choice"]);
        it.Chat.Now.Reads = false;
        await it.Chat.GoOn();
        Assert.Equal((Conversation.MostRounds + 1, EndKind.Long, "没说完，停在这里"), (it.Fake.Seen.Count, it.Last.End, it.Last.Why));
        Assert.Equal("none", it.Fake.Seen[^1].Body!["tool_choice"]!.GetValue<string>());
        Assert.NotNull(it.Fake.Seen[^1].Body!["tools"]);
        it.Fake.Answer = _ => FakeModel.Says("好");
        await it.Chat.GoOn();
        Assert.Equal(("好", EndKind.Done), (it.Last.Text, it.Last.End));
    }, ("茶.md", Tea));

    [Fact]
    public void 说完了念一句_旧的放回来的也念() => With(async it =>
    {
        var (reporting, heard) = (new Reporting(), new List<string>());
        it.Chat.Now.Changed += () =>
        {
            if (reporting.Of(it.Chat.Now) is { } words) heard.Add(words);
        };
        await it.Chat.Send("讲讲茶");
        Assert.Equal(["说完了"], heard);
        it.Fake.Next.Enqueue(FakeModel.Json(401, "{}"));
        await it.Chat.Again(it.Last);
        Assert.Equal(["说完了", "密钥不对，或者没有权限"], heard);
        it.Fake.Next.Enqueue(FakeModel.Says() with { Parts = [], Hangs = true });
        var asking = it.Chat.Again(it.Last);
        await Handy.Until(() => Task.FromResult(it.Fake.Seen.Count == 3), "正问着");
        it.Chat.Now.Stop();
        await asking;
        Assert.Equal(("好", 3, "停下了"), (it.Last.Text, heard.Count, heard[^1][..3]));
        // 换到别的对话，说完了的不再念。
        it.Chat.Start();
        Assert.Null(reporting.Of(it.Chat.Now));
    });

    [Fact]
    public void 选中的太长_重开以后重来还说得出少了多少() => With(async it =>
    {
        it.Assistant.Use(new Pick("custom", "m", "M", 400));
        var editor = await it.Open("长.md");
        PaperOf(editor).Choose(0, editor.Draft.Length);
        it.Chat.Add(it.Chat.Chosen!);
        it.Chat.Drop(it.Chat.With[0]);
        await it.Chat.Send("讲讲");
        await it.Chat.Send("还有呢");
        var left = ((Turn.Asked)it.Chat.Now.Turns[0]).Left;
        Assert.True(left > 100);
        await it.Chat.Now.Save();
        await Reopened(it, async chat =>
        {
            await chat.Again((Turn.Said)chat.Now.Turns[1]);
            Assert.Equal(6, chat.Now.Turns.Count);
            Assert.InRange(((Turn.Asked)chat.Now.Turns[^2]).Left, left, left + 100);
        });
    }, ("长.md", Long));

    // 出处

    [Theory]
    [InlineData("# 茶叶\n\n清明前采的最嫩。\n", "茶", "# 茶叶")]
    [InlineData("# 记\n\n```mermaid\ngraph TD\n壶 --> 杯\n```\n", "壶", "```mermaid\ngraph TD\n壶 --> 杯\n```")]
    public void 只问一个字_落在标题和图上的也跳得过去(string text, string word, string want) => With(async it =>
    {
        var said = "";
        it.Model.Troubled += words => said = words;
        it.Fake.Next.Enqueue(FakeModel.Says("写过 [1]。"));
        await it.Chat.Send(word);
        Assert.Equal(want, await Landed(text));
        // 上面又加了字，挪了位置的也跟得过去。
        await it.Desk.Edit("记.md", "前言\n\n" + text);
        Assert.Equal((want, ""), (await Landed("前言\n\n" + text), said));

        async Task<string> Landed(string now)
        {
            it.Model.Place = null;
            it.Chat.Go(1);
            await Handy.Until(() => Task.FromResult(it.Model.Place is not null || said.Length > 0), "跳过去");
            return it.Model.Place is { } at ? now[at.Start..at.End].Trim() : said;
        }
    }, ("记.md", text));
}
