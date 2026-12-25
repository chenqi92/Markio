using System.Text.Json.Nodes;
using Markio.Chat;
using Markio.Tests.Library;
using Markio.Text;
using Markio.Writing;
using Xunit;

namespace Markio.Tests.Chat;

/// <summary>接着往下做：断了重试、停在第十六轮、问长的一篇、点出处、关了再开。</summary>
public partial class ChatTests
{
    private static readonly string Busy = "data: {\"error\":{\"message\":\"Overloaded\",\"code\":529}}\n\n";

    private static IReadOnlyList<string> Roles(Desktop it) => [.. it.Fake.Seen[^1].Body!["messages"]!.AsArray().Select(one => one!["role"]!.GetValue<string>())];

    [Fact]
    public void 工具说到一半出了错_一个都不做_再试的只算一次() => With(async it =>
    {
        it.Chat.Now.Reads = true;
        var uses = FakeModel.Uses(("append_note", """{"path":"茶.md","text":"水要新鲜。"}"""));
        it.Fake.Next.Enqueue(new FakeModel.Reply([uses.Parts[0], Busy]));
        it.Fake.Next.Enqueue(uses);
        await it.Chat.Send("加一句");
        Assert.Equal((3, EndKind.Done), (it.Fake.Seen.Count, it.Last.End));
        Assert.Single(it.Last.Changes);
        // 出过字再断的不自己再试，那几样工具也不做。
        it.Fake.Next.Enqueue(new FakeModel.Reply([FakeModel.Says("先加上").Parts[0], uses.Parts[0]]));
        await it.Chat.Send("再加一句");
        Assert.Equal((4, EndKind.Cut, "先加上", 0, 0), (it.Fake.Seen.Count, it.Last.End, it.Last.Text, it.Last.Changes.Count, it.Last.Steps.Count()));
    }, ("茶.md", Tea));

    [Fact]
    public void 翻满十六轮_接着说带着读过的和工具() => With(async it =>
    {
        it.Chat.Now.Reads = true;
        var asked = 0;
        it.Fake.Answer = _ => ++asked == 1 ? FakeModel.Uses(("append_note", """{"path":"茶.md","text":"水要新鲜。"}""")) : FakeModel.Uses(("read_note", """{"path":"茶.md"}"""));
        await it.Chat.Send("翻");
        Assert.Equal((Conversation.MostRounds, EndKind.Long, Conversation.MostRounds, 1), (it.Fake.Seen.Count, it.Last.End, it.Last.Steps.Count(), it.Last.Changes.Count));
        Assert.Equal(Ending.Next.GoOn, Ending.Of(it.Last.End, it.Last.Why, it.Last.CanGoOn).Next);

        // 接着提的改动照前面提过的样子来，前面提的那一处还在。
        it.Fake.Answer = _ => FakeModel.Says("好");
        it.Fake.Next.Enqueue(FakeModel.Uses(("edit_note", """{"path":"茶.md","old":"水要新鲜","new":"水要现烧"}""")));
        await it.Chat.GoOn();
        Assert.Equal((EndKind.Done, "好", 2, 17), (it.Last.End, it.Last.Text, it.Last.Changes.Count, it.Last.Steps.Count()));
        var body = it.Fake.Seen[^2].Body!;
        Assert.NotNull(body["tools"]);
        var lines = body["messages"]!.AsArray();
        Assert.Equal(["system", "user", .. Enumerable.Repeat((string[])["assistant", "tool"], Conversation.MostRounds).SelectMany(one => one)], lines.Select(one => one!["role"]!.GetValue<string>()));
        Assert.Contains("龙井八十度", lines[^1]!["content"]!.GetValue<string>());
        Assert.All(lines.Where(one => one!["role"]!.GetValue<string>() == "assistant"), one => Assert.NotNull(one!["tool_calls"]));
        await it.Chat.Apply(it.Last, it.Last.Changes);
        Assert.Equal(Tea + "\n水要现烧。\n", it.Desk.Folder.Text("茶.md"));
    }, ("茶.md", Tea));

    [Fact]
    public void 翻过几轮又说到太长_接着说两样都带() => With(async it =>
    {
        it.Chat.Now.Reads = true;
        it.Fake.Next.Enqueue(FakeModel.Uses(("read_note", """{"path":"茶.md"}""")));
        it.Fake.Next.Enqueue(FakeModel.Ends("length", "说到"));
        await it.Chat.Send("讲讲茶");
        it.Fake.Next.Enqueue(FakeModel.Ends("length", "这里"));
        await it.Chat.GoOn();
        Assert.Equal(["system", "user", "assistant", "tool", "assistant", "user"], Roles(it));
        Assert.Equal((EndKind.Long, "说到这里"), (it.Last.End, it.Last.Text));
        it.Fake.Next.Enqueue(FakeModel.Uses(("list_tags", "{}")));
        it.Fake.Next.Enqueue(FakeModel.Ends("length", "又说"));
        await it.Chat.GoOn();
        Assert.Equal("说到这里", it.Fake.Seen[^2].Body!["messages"]!.AsArray()[^2]!["content"]!.GetValue<string>());
        await it.Chat.GoOn();
        Assert.Equal(["system", "user", "assistant", "tool", "assistant", "user", "assistant", "tool", "assistant", "user"], Roles(it));
        Assert.Equal("说到这里\n\n又说好", it.Last.Text);
    }, ("茶.md", Tea));

    [Fact]
    public void 一个字都没有的太长_不给接着说_点了也是重来() => With(async it =>
    {
        var editor = await it.Open("茶.md");
        it.Fake.Next.Enqueue(FakeModel.Ends("length") is var end ? end with { Parts = [FakeModel.Thinks("想了很久").Parts[0], .. end.Parts] } : end);
        await it.Chat.Send("讲讲茶");
        Assert.Equal((EndKind.Long, false), (it.Last.End, it.Last.CanGoOn));
        Assert.Equal(("太长，到这里断了", Ending.Next.Redo), Ending.Of(it.Last.End, it.Last.Why, it.Last.CanGoOn));
        await it.Chat.GoOn();
        Assert.Equal((EndKind.Done, "好", 2), (it.Last.End, it.Last.Text, it.Chat.Now.Turns.Count));
        Assert.Equal(["system", "user"], Roles(it));

        Choose(editor, "龙井八十度");
        it.Fake.Next.Enqueue(FakeModel.Ends("length"));
        var errand = await Do(it, "polish");
        Assert.Equal((EndKind.Long, false), (errand.End, errand.CanGoOn));
        it.Fake.Next.Enqueue(FakeModel.Says("龙井用八十度的水"));
        await errand.GoOn();
        Assert.Equal((EndKind.Done, true), (errand.End, errand.CanReplace));
        Assert.Equal(["system", "user"], Roles(it));
    }, ("茶.md", Tea));

    [Fact]
    public void 停下来等着的_原样接着发一次_还停就是没说完() => With(async it =>
    {
        var editor = await it.Open("茶.md");
        it.Fake.Next.Enqueue(FakeModel.Ends("pause_turn", "龙井用"));
        it.Fake.Next.Enqueue(FakeModel.Ends("pause_turn", "八十度"));
        await it.Chat.Send("讲讲茶");
        Assert.Equal((EndKind.Long, "没说完，停在这里", "龙井用八十度", 2), (it.Last.End, it.Last.Why, it.Last.Text, it.Fake.Seen.Count));

        Choose(editor, "龙井八十度");
        it.Fake.Next.Enqueue(FakeModel.Ends("pause_turn", "龙井用"));
        it.Fake.Next.Enqueue(FakeModel.Says("八十五度的水"));
        var errand = await Do(it, "polish");
        Assert.Equal((EndKind.Done, "龙井用八十五度的水", true), (errand.End, errand.Text, errand.CanReplace));
        Assert.Equal("龙井用", it.LastAsked);
        it.Fake.Next.Enqueue(FakeModel.Ends("pause_turn", "龙井用"));
        it.Fake.Next.Enqueue(FakeModel.Ends("pause_turn", "八十五度的水"));
        errand = await Do(it, "polish");
        Assert.Equal((EndKind.Long, false), (errand.End, errand.CanReplace));
    }, ("茶.md", Tea));

    [Fact]
    public void 问长的一篇_再问时上一问一答还在_放不下的是正文() => With(async it =>
    {
        it.Assistant.Use(new Pick("custom", "m", "M", 1000));
        await it.Open("长.md");
        it.Fake.Next.Enqueue(FakeModel.Says("第一点是水温"));
        await it.Chat.Send("讲讲第一点");
        await it.Chat.Send("那第二点呢");
        var said = it.Fake.Seen[^1].Body!["messages"]!.AsArray().Select(one => one!["content"]!.GetValue<string>()).ToList();
        Assert.Equal((4, "讲讲第一点", "第一点是水温"), (said.Count, said[1], said[2]));
        Assert.Contains("这一篇的开头", said[3]);
        Assert.Equal(0, it.Last.Dropped);
        // 上一句答得很长也还留着，再往前的放不下才不带。
        it.Fake.Next.Enqueue(FakeModel.Says(new string('答', 480)));
        await it.Chat.Send("第三点呢");
        await it.Chat.Send("第四点呢");
        said = [.. it.Fake.Seen[^1].Body!["messages"]!.AsArray().Select(one => one!["content"]!.GetValue<string>())];
        Assert.Equal((4, "第三点呢"), (said.Count, said[1]));
        Assert.Equal(2, it.Last.Dropped);
        Assert.InRange(said.Sum(one => Budget.Size(one)), 500, 1000);
    }, ("长.md", "这一篇的开头\n" + string.Concat(Enumerable.Repeat("一二三四五六七八九\n", 55))));

    // 出处

    [Fact]
    public void 出处先对开头_挪了位置的跟过去_改没了的说出来() => With(async it =>
    {
        it.Fake.Next.Enqueue(FakeModel.Says("龙井八十度 [1]。"));
        await it.Chat.Send("龙井多少度");
        Assert.Equal("龙井八十度，岩茶一百度。", ((Turn.Asked)it.Chat.Now.Turns[0]).Cites[0].Opening);
        var editor = await it.Open("茶.md");
        editor.Swap(Span.At(0), "前言\n\n岩茶一百度。\n\n再加一段\n\n");
        Assert.StartsWith("龙井八十度，岩茶一百度。", await Went(it));
        // 存在盘上、关了再开的也一样；开头还在，后面改过的不要紧。
        var again = new Chats(Path.Combine(it.Home, "chats")).Open(it.Chat.Now.Id)!;
        Assert.Equal(((Turn.Asked)it.Chat.Now.Turns[0]).Cites[0], ((Turn.Asked)again.Turns[0]).Cites[0]);

        var said = "";
        it.Model.Troubled += words => said = words;
        editor.Swap(new Span(editor.Draft.Text.IndexOf("龙井八十度", StringComparison.Ordinal), editor.Draft.Text.IndexOf("龙井八十度", StringComparison.Ordinal) + 5), "龙井八十五度");
        it.Model.Place = null;
        it.Chat.Go(1);
        await Handy.Until(() => Task.FromResult(said.Length > 0), "说出来");
        Assert.Equal(("这一段后来改过了", null, editor.Doc), (said, it.Model.Place, it.Model.Doc!.Value));
    }, ("茶.md", Tea), ("手册.md", "# 手册\n\n部署之前先备份。\n"));

    private static async Task<string> Went(Desktop it)
    {
        it.Model.Place = null;
        it.Chat.Go(1);
        await Handy.Until(() => Task.FromResult(it.Model.Place is not null), "跳过去");
        var text = it.Model.EditorOf(it.Model.Doc)!.Draft.Text;
        return text[it.Model.Place!.Value.Start..it.Model.Place.Value.End].Trim();
    }

    [Theory]
    [InlineData("第一段\n\n龙井八十度。\n\n末尾\n", "龙井八十度。", 5, "龙井八十度。")]
    [InlineData("龙井\n\n别的\n\n龙井\n\n别的\n\n龙井\n", "龙井", 9, "龙井")]
    [InlineData("- 甲\n- 乙\n\n# 节\n\n- 甲\n- 丙\n", "甲\n丙", 0, "甲\n- 丙")]
    [InlineData("前\n\n> 引的**这**一句\n", "引的这一句", 0, "引的**这**一句")]
    [InlineData("前\n\n密码：abc12345\n", "密码：［像是密钥，没有发送］", 0, "密码：abc12345")]
    [InlineData("龙井八十度，水要新鲜。\n", "龙井八十度", 0, "龙井八十度，水要新鲜。")]
    [InlineData("改没了\n", "龙井", 0, null)]
    [InlineData("老的对话没有记\n", "", 0, null)]
    [InlineData("前言\n\n# 茶叶\n\n茶叶好喝\n", "茶叶", 0, "# 茶叶")]
    [InlineData("甲\n\n```mermaid\ngraph TD\n```\n\n乙\n", "甲\n乙", 0, "甲\n\n```mermaid\ngraph TD\n```\n\n乙")]
    public void 出处现在在哪里(string text, string opening, int start, string? want)
    {
        var at = Citing.Find(new Cite(1, default, default, "", "", "", start, start + (want?.Length ?? 0)) { Opening = opening }, text);
        Assert.Equal(want, at is { } own ? text[own.Start..own.End].Trim() : null);
        // 有好几处一样的，是离得最近的那一处。
        if (start == 9) Assert.Equal(8, at!.Value.Start);
    }

    // 关了再开

    [Fact]
    public void 选中的字存在对话里_重开以后重来照样带着() => With(async it =>
    {
        var editor = await it.Open("家.md");
        Choose(editor, "用户: 小陈\n暗号: 芝麻开门\n```\n\n后面");
        it.Chat.Add(it.Chat.Chosen!);
        it.Chat.Drop(it.Chat.With[0]);
        await it.Chat.Send("这是什么");
        await it.Chat.Send("再说说");
        await it.Chat.Now.Save();
        Assert.DoesNotContain("芝麻", File.ReadAllText(Directory.EnumerateFiles(Path.Combine(it.Home, "chats")).Single()));

        // 另一个窗口从盘上重新打开。
        var assistant = new Assistant(it.Home, it.Secrets, new Keeping { Talking = it.Assistant.Setup }, Own(new Web()), (_, _) => Task.CompletedTask);
        var other = new AppModel(it.Desk.Library, new Keeping()) { IsDesk = true, Assistant = assistant };
        await other.Chat!.Open(it.Chat.Now.Id);
        other.Chat.Consent = _ => Task.FromResult(true);
        // 地方小，前面说过的带不全，看得出是不是真的又带了一遍。
        assistant.Use(new Pick("custom", "m", "M", 60));
        await other.Chat.Again((Turn.Said)other.Chat.Now.Turns[1]);
        Assert.EndsWith("———\n\n这是什么", it.LastAsked);
        Assert.Contains("里选中的】\n" + Cleaned.Account + "\n\n后面", it.LastAsked);
        Assert.Equal(1, ((Turn.Asked)other.Chat.Now.Turns[^2]).Hidden);
        Assert.DoesNotContain("芝麻", it.Fake.Seen[^1].Raw);
        await assistant.Leave();
    }, ("家.md", "# 家\n\n```server\n地址: nas\n用户: 小陈\n暗号: 芝麻开门\n```\n\n后面\n"));

    [Fact]
    public void 整篇给过以后又选一段_选的是哪一段还得说() => With(async it =>
    {
        var editor = await it.Open("茶.md");
        await it.Chat.Send("讲讲茶");
        Choose(editor, "盖碗最合适");
        it.Chat.Add(it.Chat.Chosen!);
        await it.Chat.Send("这句什么意思");
        Assert.Contains("【茶.md 里选中的】\n盖碗最合适", it.LastAsked);
        Assert.DoesNotContain("龙井", it.LastAsked);
    }, ("茶.md", Tea));

    // 卡片上

    [Fact]
    public void 正说着的时候换语言_换要求_都不算() => With(async it =>
    {
        var editor = await it.Open("茶.md");
        Choose(editor, "龙井八十度");
        it.Fake.Next.Enqueue(FakeModel.Says("Long", "jing") with { Rest = 60 });
        var errand = it.Chat.Begin(Shared.Tasks.First(one => one.Id == "translate"))!;
        var work = errand.Start(language: "英文");
        await errand.Start(language: "日文");
        Assert.True(errand.IsRunning);
        await work;
        Assert.Equal(("英文", "英文", 1), (errand.Language, it.Assistant.Setup.Language, it.Fake.Seen.Count));
        it.Fake.Next.Enqueue(FakeModel.Says("龙井", "真烫") with { Rest = 60 });
        errand = it.Chat.Begin(Shared.Tasks.First(one => one.Id == "ask"))!;
        work = errand.Start("甲");
        await errand.Start("乙");
        await work;
        Assert.Equal(("甲", 2), (errand.Words, it.Fake.Seen.Count));
        await errand.Start("乙");
        Assert.Contains("乙", it.LastAsked);
    }, ("茶.md", Tea));

    [Fact]
    public void 没让发的_写了要求的卡片留着_别的收起来() => With(async it =>
    {
        var editor = await it.Open("茶.md");
        Choose(editor, "龙井八十度");
        it.Chat.Consent = _ => Task.FromResult(false);
        var errand = await Do(it, "ask", "改得活泼一点");
        Assert.Equal((EndKind.Stopped, "改得活泼一点", false), (errand.End, errand.Words, errand.IsMoot));
        Assert.True((await Do(it, "polish")).IsMoot);
        Assert.Empty(it.Fake.Seen);
    }, ("茶.md", Tea));

    [Fact]
    public void 光标前面没有字的不能续写_说的不是这一篇空着() => With(async it =>
    {
        var editor = await it.Open("茶.md");
        string? said = null;
        it.Model.Troubled += words => said = words;
        PaperOf(editor).Choose(0, 0);
        Assert.Null(it.Chat.Begin(Shared.Tasks.First(one => one.Id == "continue")));
        Assert.Equal("光标前面还没有字", said);
        PaperOf(editor).Choose(editor.Draft.Length, editor.Draft.Length);
        Assert.NotNull(it.Chat.Begin(Shared.Tasks.First(one => one.Id == "continue")));
    }, ("茶.md", Tea));

    [Fact]
    public void 名字打全了的排第一个_没有的照打的用()
    {
        List<ModelName> all = [new("gpt-5-pro", "GPT 5 Pro"), new("gpt-5", "GPT 5"), new("claude-opus-5", "Opus 5"), new("a/GPT-5", "")];
        IEnumerable<string> Shown(string goal) => ModelName.Matching(all, goal).Select(one => one.Id);
        Assert.Equal(["gpt-5", "gpt-5-pro", "a/GPT-5"], Shown(" gpt-5 "));
        Assert.Equal(["claude-opus-5", "opus"], Shown("opus"));
        // 只差大小写的也是打全了，可是对面也许分大小写，照打的还给一条。
        Assert.Equal(["gpt-5", "gpt-5-pro", "a/GPT-5", "GPT-5"], Shown("GPT-5"));
        Assert.Equal(["claude-opus-5"], Shown("claude-opus-5"));
        // 照显示的名字打全了也算。
        Assert.Equal(["gpt-5-pro", "GPT 5 Pro"], Shown("GPT 5 Pro"));
        Assert.Equal(4, Shown("").Count());
        Assert.Equal(["没有的"], Shown("没有的"));
    }
}
