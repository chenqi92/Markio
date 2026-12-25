using System.Text.Json.Nodes;
using Markio.Chat;
using Markio.Tests.Library;
using Markio.Text;
using Xunit;

namespace Markio.Tests.Chat;

/// <summary>带着什么：能翻哪里，重来用的是不是当时那几样，从前存的没记下来怎么办。</summary>
public partial class ChatTests
{
    private const string Trip = "# 行程\n\n去京都。#旅行\n", Diary = "# 计划\n\n买菜。\n", Sick = "# 病历\n\n挂号。#看病\n";

    private static Carry InTrip(Desktop it) => new(CarryKind.Folder, "旅行", it.Desk.Place, "旅行");

    private static (string, string)[] Trips => [("日记/计划.md", Diary), ("旅行/计划.md", Trip), ("旅行/清单.md", "# 清单\n\n- [ ] 护照 #旅行\n"), ("家里/病历.md", Sick)];

    [Fact]
    public void 带着文件夹翻笔记_标签也只数里面的() => With(async it =>
    {
        it.Chat.Now.Reads = true;
        it.Chat.Add(InTrip(it));
        it.Fake.Next.Enqueue(FakeModel.Uses(("list_tags", "{}")));
        await it.Chat.Send("有哪些标签");
        Assert.All(it.Fake.Seen, one => Assert.DoesNotContain("看病", one.Raw));
        Assert.Equal("旅行 2", Contents(it)[^1]);
        // 别的几样也都在里面，新建的也说不出外面有什么。
        foreach (var (name, input) in (IEnumerable<(string, string)>)[("search_notes", """{"query":"挂号"}"""), ("list_notes", "{}"), ("list_tasks", "{}"), ("read_note", """{"path":"病历"}""")])
        {
            it.Fake.Next.Enqueue(FakeModel.Uses((name, input)));
            await it.Chat.Send(name);
            Assert.DoesNotMatch("病历.md|挂号。|看病", Contents(it)[^1]);
        }
        // 没有带范围的，还是整个库。
        it.Chat.Start();
        it.Fake.Next.Enqueue(FakeModel.Uses(("list_tags", "{}")));
        await it.Chat.Send("有哪些标签");
        Assert.Contains("看病 1", Contents(it)[^1]);
    }, Trips);

    [Fact]
    public void 这一篇和文件夹一起带着_这一篇也翻得到_别的翻不到() => With(async it =>
    {
        await it.Open("日记/计划.md");
        it.Chat.Now.Reads = true;
        it.Chat.Add(InTrip(it));
        Assert.Equal([CarryKind.Here, CarryKind.Folder], it.Chat.With.Select(one => one.Kind));
        it.Fake.Next.Enqueue(FakeModel.Uses(("append_note", """{"path":"日记/计划.md","text":"订票。"}"""), ("append_note", """{"path":"家里/病历.md","text":"订票。"}"""), ("append_note", """{"path":"旅行/清单.md","text":"订票。"}""")));
        await it.Chat.Send("加到末尾");
        Assert.Equal(["日记/计划.md", "旅行/清单.md"], it.Last.Changes.Select(one => one.Path));
        Assert.Contains(Contents(it), one => one.StartsWith("没有 家里/病历.md 这一篇"));
        // 重来的也是同一个范围，不看现在开着哪一篇。
        it.Model.Doc = null;
        it.Fake.Next.Enqueue(FakeModel.Uses(("read_note", """{"path":"日记/计划"}"""), ("read_note", """{"path":"家里/病历"}""")));
        await it.Chat.Again(it.Last);
        Assert.Contains(Contents(it), one => one.Contains("买菜"));
        Assert.DoesNotContain(Contents(it), one => one.Contains("挂号"));
    }, Trips);

    private static void Tabs(Desktop it) => it.Chat.Add(new Carry(CarryKind.Tabs, "开着的 2 篇"));

    [Fact]
    public void 带着开着的几篇_重来还是当时那几篇() => With(async it =>
    {
        await it.Open("旅行/清单.md");
        await it.Open("旅行/计划.md");
        Tabs(it);
        await it.Chat.Send("头一问");
        Assert.Contains("护照", it.LastAsked);
        await it.Chat.Send("第二问");
        await it.Model.CloseTabs([.. it.Model.Tabs.List.Select(tab => tab.Id)]);
        await it.Open("家里/病历.md");
        await it.Open("日记/计划.md");
        await it.Chat.Again((Turn.Said)it.Chat.Now.Turns[1]);
        // 前面给过、没变过的不再给一遍，看整串话里有没有。
        Assert.DoesNotMatch("挂号|买菜", it.Fake.Seen[^1].Raw);
        Assert.Contains("护照", it.Fake.Seen[^1].Raw);
        Assert.Contains("去京都", it.Fake.Seen[^1].Raw);
        // 关了再开也一样；对话里不存没洗过的整篇。
        await it.Chat.Now.Save();
        await Reopened(it, async chat =>
        {
            // 改过的，照现在的样子再给一遍。
            await it.Desk.Edit("旅行/清单.md", "# 清单\n\n- [ ] 雨伞\n");
            await chat.Again((Turn.Said)chat.Now.Turns[1]);
            Assert.DoesNotMatch("挂号|买菜", it.Fake.Seen[^1].Raw);
            Assert.Contains("雨伞", it.LastAsked);
        });
    }, Trips);

    [Fact]
    public void 当时带的那一篇不在了_说一声_不发() => With(async it =>
    {
        var said = "";
        it.Model.Troubled += words => said = words;
        await it.Open("旅行/计划.md");
        await it.Chat.Send("说了什么");
        await it.Chat.Send("还有呢");
        var (first, before) = ((Turn.Said)it.Chat.Now.Turns[1], it.Chat.Now.Turns.ToList());
        await it.Model.Trash([new Where(it.Desk.Place, "旅行/计划.md")]);
        // 没有发的不念“说完了”。
        var (reporting, heard) = (new Reporting(), new List<string>());
        it.Chat.Now.Changed += () =>
        {
            if (reporting.Of(it.Chat.Now) is { } words) heard.Add(words);
        };
        await it.Chat.Again(first);
        Assert.Empty(heard);
        Assert.Equal((2, "带着的“行程”不在了，没有发"), (it.Fake.Seen.Count, said));
        Assert.Equal(before, it.Chat.Now.Turns);
        // 最后一条备好了的，照存着的再问，不受影响。
        await it.Chat.Again(it.Last);
        Assert.Equal(3, it.Fake.Seen.Count);
        // 没备好就停下的，重来也说一声，原来的留着。
        it.Chat.Start();
        await it.Open("旅行/清单.md");
        await Early("总结");
        var old = it.Last;
        await it.Model.Trash([new Where(it.Desk.Place, "旅行/清单.md")]);
        await it.Chat.Again(it.Last);
        Assert.Equal((3, "带着的“清单”不在了，没有发", old), (it.Fake.Seen.Count, said, it.Last));

        async Task Early(string words)
        {
            it.Chat.Now.Changed += Stop;
            await it.Chat.Send(words);
            it.Chat.Now.Changed -= Stop;
        }

        void Stop()
        {
            if (it.Chat.Now.IsRunning) it.Chat.Now.Stop();
        }
    }, Trips);

    [Fact]
    public void 带着的文件夹里没有笔记了_说一声_不发() => With(async it =>
    {
        var said = "";
        it.Model.Troubled += words => said = words;
        it.Chat.Add(InTrip(it));
        it.Chat.Now.Reads = true;
        await it.Chat.Send("去哪里");
        Assert.Single(it.Fake.Seen);
        var old = it.Last;
        await it.Desk.Library.TrashFolder("旅行", it.Desk.Place);
        await it.Model.Refresh();
        await it.Chat.Again(it.Last);
        Assert.Equal((1, "带着的“旅行”里没有笔记了，没有发", old), (it.Fake.Seen.Count, said, it.Last));
        Assert.False(await it.Chat.Send("再问"));
        Assert.Equal((1, 2), (it.Fake.Seen.Count, it.Chat.Now.Turns.Count));
    }, Trips);

    [Fact]
    public void 正看着的那一篇在别处删掉了_带的还是它_不会变成整个库() => With(async it =>
    {
        await it.Open("旅行/计划.md");
        File.Delete(it.Desk.Folder.File("旅行/计划.md"));
        await it.Desk.Library.Refresh(it.Desk.Place);
        await it.Model.Refresh();
        Assert.Equal([(CarryKind.Here, "行程")], it.Chat.With.Select(one => (one.Kind, one.Name)));
        await it.Chat.Send("说了什么");
        Assert.Contains("去京都", it.LastAsked);
        Assert.DoesNotMatch("挂号|买菜|护照", it.Fake.Seen[^1].Raw);
        // 看着一张图也一样，没有说要整个库就不去翻。
        it.Chat.Start();
        await it.Model.View(new Where(it.Desk.Place, "图.png"));
        Assert.Empty(it.Chat.With);
        // 停在书架上的才是整个库。
        it.Model.Doc = null;
        Assert.Equal([CarryKind.All], it.Chat.With.Select(one => one.Kind));
    }, [.. Trips, ("图.png", "x")]);

    // 从前存的

    /// <summary>把盘上的一次对话改成从前存的样子，再从盘上打开。</summary>
    private async Task Older(Desktop it, Action<JsonArray> change, Func<ChatState, List<string>, Task> work)
    {
        await it.Chat.Now.Save();
        var file = Path.Combine(it.Home, "chats", $"{it.Chat.Now.Id}.json");
        var body = JsonNode.Parse(await File.ReadAllTextAsync(file))!;
        change(body["turns"]!.AsArray());
        await File.WriteAllTextAsync(file, body.ToJsonString());
        var assistant = new Assistant(it.Home, it.Secrets, new Keeping { Talking = it.Assistant.Setup }, Own(new Web()), (_, _) => Task.CompletedTask);
        var (other, said) = (new AppModel(it.Desk.Library, new Keeping()) { IsDesk = true, Assistant = assistant }, new List<string>());
        await other.Refresh();
        other.Troubled += said.Add;
        await other.Chat!.Open(it.Chat.Now.Id);
        other.Chat.Consent = _ => Task.FromResult(true);
        await work(other.Chat, said);
        await assistant.Leave();
    }

    private const string Untold = "这一问当时带的是什么没有记下来，重新带上再问";

    [Fact]
    public void 从前存的没记下开着哪几篇_照原样能重发_要重新备的说一声() => With(async it =>
    {
        await it.Open("旅行/清单.md");
        await it.Open("旅行/计划.md");
        Tabs(it);
        await it.Chat.Send("头一问");
        await Older(it, turns =>
        {
            foreach (var one in turns[0]!["with"]!.AsArray()) one!.AsObject().Remove("among");
            turns[1]!.AsObject().Remove("writing");
        }, async (chat, said) =>
        {
            // 原样放得下的，照原样再问。
            await chat.Again((Turn.Said)chat.Now.Turns[1]);
            Assert.Contains("护照", it.LastAsked);
            Assert.Equal((2, 0), (it.Fake.Seen.Count, said.Count));
            // 让它自己翻的，不知道能翻哪里，不发，原来的留着。
            var old = chat.Now.Turns.ToList();
            chat.Now.Reads = true;
            await chat.Again((Turn.Said)chat.Now.Turns[1]);
            Assert.Equal((2, Untold), (it.Fake.Seen.Count, Assert.Single(said)));
            Assert.Equal(old, chat.Now.Turns);
            // 不是最后一句的要重新备，也不发。
            chat.Now.Reads = false;
            chat.Drop(chat.With[0]);
            await chat.Send("第二问");
            await chat.Again((Turn.Said)chat.Now.Turns[1]);
            Assert.Equal((3, 2, 4), (it.Fake.Seen.Count, said.Count, chat.Now.Turns.Count));
            // 又存又读，还是不知道。
            await chat.Now.Save();
            Assert.DoesNotContain("among", File.ReadAllText(Path.Combine(it.Home, "chats", $"{chat.Now.Id}.json")));
        });
    }, Trips);

    [Fact]
    public void 从前存的整个没有记_和什么都没带分得开_接着说不给工具() => With(async it =>
    {
        it.Chat.Drop(it.Chat.With[0]);
        it.Chat.Now.Reads = true;
        it.Fake.Next.Enqueue(FakeModel.Uses(("read_note", """{"path":"旅行/清单"}""")));
        it.Fake.Next.Enqueue(FakeModel.Ends("length", "说到"));
        await it.Chat.Send("要带什么");
        // 记着什么都没带的，照样翻得了整个库。
        await Older(it, _ => { }, async (chat, said) =>
        {
            await chat.GoOn();
            Assert.Null(it.Fake.Seen[^1].Body!["tool_choice"]);
            Assert.Empty(said);
        });
        await Older(it, turns => turns[0]!.AsObject().Remove("with"), async (chat, said) =>
        {
            var seen = it.Fake.Seen.Count;
            await chat.Again((Turn.Said)chat.Now.Turns[1]);
            Assert.Equal((seen, Untold), (it.Fake.Seen.Count, Assert.Single(said)));
            // 接着说的，翻到的还带着，可是不许再翻：不知道当时说好了能翻哪里。
            it.Fake.Next.Enqueue(FakeModel.Uses(("read_note", """{"path":"家里/病历"}""")));
            await chat.GoOn();
            Assert.Equal((seen + 1, "none"), (it.Fake.Seen.Count, it.Fake.Seen[^1].Body!["tool_choice"]!.GetValue<string>()));
            Assert.DoesNotContain("挂号", it.Fake.Seen[^1].Raw);
        });
    }, Trips);

    [Fact]
    public void 从前存的没记前面给过哪几篇_换成装得少的也补得上() => With(async it =>
    {
        await it.Open("长.md");
        await it.Chat.Send("第一问");
        await it.Chat.Send("第二问");
        it.Assistant.Use(new Pick("custom", "m", "M", 1000));
        await Older(it, turns => turns.OfType<JsonObject>().ToList().ForEach(one => one.Remove("seen")), async (chat, said) =>
        {
            await chat.Again((Turn.Said)chat.Now.Turns[^1]);
            Assert.Contains("【长.md】\n这一篇的开头", it.LastAsked);
            Assert.Empty(said);
        });
    }, ("长.md", Long));

    [Fact]
    public void 换了模型又不许翻的_接着说不带用工具的记录() => With(async it =>
    {
        it.Chat.Now.Reads = true;
        it.Fake.Next.Enqueue(FakeModel.Uses(("read_note", """{"path":"旅行/清单"}""")));
        it.Fake.Next.Enqueue(FakeModel.Ends("length", "说到"));
        await it.Chat.Send("要带什么");
        it.Chat.Now.Reads = false;
        it.Assistant.Use(new Pick("custom", "另一个", ""));
        await it.Chat.GoOn();
        var body = it.Fake.Seen[^1].Body!;
        Assert.Null(body["tools"]);
        Assert.DoesNotContain("tool", Roles(it));
        Assert.DoesNotContain(body["messages"]!.AsArray(), one => one!["tool_calls"] is not null);
        // 翻到的还在，说到一半的也接得上。
        Assert.Contains(Contents(it), one => one.Contains("护照"));
        Assert.Contains("说到", Contents(it));
        Assert.Equal(("说到好", EndKind.Done), (it.Last.Text, it.Last.End));
        await it.Chat.Send("还有呢");
        Assert.Null(it.Fake.Seen[^1].Body!["tools"]);
    }, Trips);
}
