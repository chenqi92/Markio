using Markio.Chat;
using Markio.Tests.Library;
using Xunit;

namespace Markio.Tests.Chat;

/// <summary>对话里的回答：放到光标处，提议的改动写进去、撤回来，重来，存在盘上。</summary>
public partial class ChatTests
{
    [Fact]
    public void 放到光标处_选着的字还在() => With(async it =>
    {
        var editor = await it.Open("茶.md");
        Choose(editor, "龙井八十度");
        it.Chat.Add(it.Chat.Chosen!);
        it.Fake.Next.Enqueue(FakeModel.Says("说的是水温。"));
        await it.Chat.Send("这段说了什么");
        Assert.True(it.Chat.Insert(it.Last));
        Assert.Equal(Tea.Replace("龙井八十度", "龙井八十度说的是水温。"), editor.Draft.Text);
        // 放在哪里看得见，光标停在后面。
        Assert.Equal("说的是水温。", editor.Draft.Text[PaperOf(editor).Shown!.Value.Start..PaperOf(editor).Shown!.Value.End]);
        Assert.Equal(Markio.Text.Span.At(PaperOf(editor).Shown!.Value.End), editor.Selected);
    }, ("茶.md", Tea));

    [Theory]
    [InlineData("| 茶 |\n| --- |\n| 【龙井】 |\n| 岩茶 |\n", "好", "| 茶 |\n| --- |\n| 龙井 |\n| 岩茶 |\n\n好\n")]
    [InlineData("第一段【几个字】还有\n第二行\n", "- 甲\n- 乙", "第一段几个字还有\n\n- 甲\n- 乙\n\n第二行\n")]
    public void 放到光标处_好几行的_表格里的_另起一段(string text, string words, string want) => With(async it =>
    {
        var editor = await it.Open("记.md");
        it.Fake.Next.Enqueue(FakeModel.Says(words));
        await it.Chat.Send("在吗");
        PaperOf(editor).Choose(text.IndexOf('【'), text.IndexOf('】') - 1);
        Assert.True(it.Chat.Insert(it.Last));
        Assert.Equal(want, editor.Draft.Text);
    }, ("记.md", text.Replace("【", "").Replace("】", "")));

    [Theory]
    [InlineData("```\n【a\n】```\n后面\n", "```\na\n```\n\n好\n\n后面\n")]
    [InlineData("【第一段\n】# 标题\n", "第一段\n\n好\n\n# 标题\n")]
    [InlineData("【段一\n】\n段二\n", "段一\n\n好\n\n段二\n")]
    [InlineData("| 茶 |\n| --- |\n【| 龙井 |\n】| 岩茶 |\n", "| 茶 |\n| --- |\n| 龙井 |\n| 岩茶 |\n\n好\n")]
    [InlineData("---\ntitle: 茶\n【tags: [水]\n】---\n\n正文\n", "---\ntitle: 茶\ntags: [水]\n---\n\n好\n\n正文\n")]
    [InlineData("段一【\n\n】段二\n", "段一\n\n好\n\n段二\n")]
    public void 放到光标处_选着整行的另起一段(string text, string want)
    {
        foreach (var newline in (string[])["\n", "\r\n"])
        {
            var own = text.Replace("\n", newline);
            var (from, to, bare) = (own.IndexOf('【'), own.IndexOf('】') - 1, own.Replace("【", "").Replace("】", ""));
            var edit = Aim.Insert(bare, new Markio.Text.Span(from, to), "好");
            Assert.Equal(want, bare.Remove(edit.Range.Start, edit.Range.Length).Insert(edit.Range.Start, edit.Text).Replace("\r\n", "\n"));
        }
    }

    [Fact]
    public void 放到光标处_不插进一对换行符中间() => With(async it =>
    {
        var editor = await it.Open("行.md");
        await it.Chat.Send("在吗");
        PaperOf(editor).Choose(0, "第一行\r".Length);
        Assert.True(it.Chat.Insert(it.Last));
        await editor.SaveNow();
        Assert.Equal("第一行好\r\n第二行\r\n", it.Desk.Folder.Text("行.md"));
    }, ("行.md", "第一行\r\n第二行\r\n"));

    [Fact]
    public void 提议的一处_写完那一下再点_不写两遍() => With(async it =>
    {
        it.Chat.Now.Reads = true;
        it.Fake.Next.Enqueue(FakeModel.Uses(("append_note", """{"path":"茶.md","text":"水要新鲜。"}""")));
        await it.Chat.Send("加一句");
        var (said, again) = (it.Last, Task.CompletedTask);
        // 刚写完，名单还没重新列好的那一会儿，按钮还在。
        void Look()
        {
            if (it.Model.Side.Sweep.IsWriting) return;
            it.Model.Side.Sweep.Changed -= Look;
            again = it.Chat.Apply(said, said.Changes);
        }
        it.Model.Side.Sweep.Changed += Look;
        await it.Chat.Apply(said, said.Changes);
        await again;
        await it.Chat.Apply(said, said.Changes);
        Assert.Equal(Tea + "\n水要新鲜。\n", it.Desk.Folder.Text("茶.md"));
        Assert.Empty(it.Last.Waiting);
        await it.Chat.Undo(it.Last);
        Assert.Equal((Tea, 1), (it.Desk.Folder.Text("茶.md"), it.Last.Waiting.Count()));
    }, ("茶.md", Tea));

    [Fact]
    public void 紧跟着点了两处_两处都写进去_撤销点两下只撤一次() => With(async it =>
    {
        it.Chat.Now.Reads = true;
        it.Fake.Next.Enqueue(FakeModel.Uses(("append_note", """{"path":"茶.md","text":"水要新鲜。"}"""), ("append_note", """{"path":"茶.md","text":"壶要先温。"}""")));
        await it.Chat.Send("加两句");
        var said = it.Last;
        var (one, two) = (it.Chat.Apply(said, [said.Changes[0]]), it.Chat.Apply(said, [said.Changes[1]]));
        Assert.All(said.Changes, change => Assert.True(it.Chat.Now.IsTaken(change.Id)));
        // 正写着的，这时候点“不要”不算。
        it.Chat.Refuse(said, said.Changes);
        await Task.WhenAll(one, two);
        Assert.Equal(Tea + "\n水要新鲜。\n\n壶要先温。\n", it.Desk.Folder.Text("茶.md"));
        Assert.All(it.Last.Changes, change => Assert.True(it.Last.Settled[change.Id] && !it.Chat.Now.IsTaken(change.Id)));
        await Task.WhenAll(it.Chat.Undo(said), it.Chat.Undo(said));
        Assert.Equal((Tea, 2, false), (it.Desk.Folder.Text("茶.md"), it.Last.Waiting.Count(), it.Chat.CanUndo(said)));
    }, ("茶.md", Tea));

    [Fact]
    public void 撤销只成了一部分_没撤成的还算改了() => With(async it =>
    {
        it.Chat.Now.Reads = true;
        it.Fake.Next.Enqueue(FakeModel.Uses(("edit_note", """{"path":"茶.md","old":"盖碗","new":"紫砂壶"}"""), ("append_note", """{"path":"水.md","text":"水要新鲜。"}"""), ("create_note", """{"path":"新.md","text":"又一篇\n"}""")));
        await it.Chat.Send("改");
        await it.Chat.Apply(it.Last, it.Last.Changes);
        Assert.Empty(it.Last.Waiting);
        var made = Assert.Single(await it.Desk.All(), path => path is not ("茶.md" or "水.md"));
        await it.Desk.Edit("水.md", it.Desk.Folder.Text("水.md") + "后来写的\n");
        await it.Desk.Edit(made, "又一篇\n后来写的\n");
        await it.Chat.Undo(it.Last);
        Assert.Equal(Tea, it.Desk.Folder.Text("茶.md"));
        Assert.Equal(["茶.md"], it.Last.Waiting.Select(one => one.Path));
        await it.Chat.Apply(it.Last, [.. it.Last.Waiting]);
        Assert.Equal("# 水\n\n水要新鲜。\n后来写的\n", it.Desk.Folder.Text("水.md"));
        Assert.Equal(3, (await it.Desk.All()).Count);
        // 刚又改的那一处还撤得回来。
        await it.Chat.Undo(it.Last);
        Assert.Equal((Tea, 1), (it.Desk.Folder.Text("茶.md"), it.Last.Waiting.Count()));
    }, ("茶.md", Tea), ("水.md", "# 水\n"));

    [Fact]
    public void 重来没成_旧的回答放回去() => With(async it =>
    {
        it.Fake.Next.Enqueue(FakeModel.Says("整个的"));
        await it.Chat.Send("讲讲茶");
        var old = it.Last;
        it.Fake.Next.Enqueue(FakeModel.Json(401, "{}"));
        await it.Chat.Again(it.Last);
        Assert.Equal((old.Id, "整个的", EndKind.Failed, "密钥不对，或者没有权限"), (it.Last.Id, it.Last.Text, it.Last.End, it.Last.Why));
        await it.Assistant.History();
        Assert.Equal("整个的", ((Turn.Said)new Chats(Path.Combine(it.Home, "chats")).Open(it.Chat.Now.Id)!.Turns[^1]).Text);
        // 自己按停的，和没重来过一样；还没出字的时候存盘，存的也是旧的。
        it.Fake.Next.Enqueue(FakeModel.Says("整个的"));
        await it.Chat.Again(it.Last);
        it.Fake.Next.Enqueue(FakeModel.Says() with { Parts = [], Hangs = true });
        var asking = it.Chat.Again(it.Last);
        await Handy.Until(() => Task.FromResult(it.Fake.Seen.Count == 4), "正问着");
        Assert.Equal("", it.Last.Text);
        await it.Chat.Now.Rename("茶的事");
        Assert.Equal("整个的", ((Turn.Said)new Chats(Path.Combine(it.Home, "chats")).Open(it.Chat.Now.Id)!.Turns[^1]).Text);
        it.Chat.Now.Stop();
        await asking;
        Assert.Equal(("整个的", EndKind.Done, 2), (it.Last.Text, it.Last.End, it.Chat.Now.Turns.Count));
        // 说完了却什么也没说，也算没成；出了字的才换掉，断在半路也是新的。
        it.Fake.Next.Enqueue(FakeModel.Says());
        await it.Chat.Again(it.Last);
        Assert.Equal(("整个的", EndKind.Failed, "这次什么也没说"), (it.Last.Text, it.Last.End, it.Last.Why));
        it.Fake.Next.Enqueue(FakeModel.Ends("length", "新的"));
        await it.Chat.Again(it.Last);
        Assert.Equal(("新的", EndKind.Long), (it.Last.Text, it.Last.End));
    });

    [Fact]
    public void 写进笔记的那一句_重来是另起一问() => With(async it =>
    {
        it.Chat.Now.Reads = true;
        it.Fake.Next.Enqueue(FakeModel.Uses(("edit_note", """{"path":"茶.md","old":"盖碗","new":"紫砂壶"}""")));
        await it.Chat.Send("改");
        var said = it.Last;
        await it.Chat.Apply(said, said.Changes);
        await it.Chat.Again(it.Last);
        Assert.Equal((4, said.Id), (it.Chat.Now.Turns.Count, it.Chat.Now.Turns[1].Id));
        Assert.True(it.Chat.CanUndo(said));
        await it.Chat.Undo(said);
        Assert.Equal(Tea, it.Desk.Folder.Text("茶.md"));
    }, ("茶.md", Tea));

    [Fact]
    public void 两句撞在一起_没问成的还给人() => With(async it =>
    {
        var answer = new TaskCompletionSource<bool>();
        it.Chat.Consent = _ => answer.Task;
        var (one, two) = (it.Chat.Send("甲"), it.Chat.Send("乙"));
        answer.SetResult(true);
        var isFirst = await one;
        Assert.NotEqual(isFirst, await two);
        Assert.Equal([isFirst ? "甲" : "乙"], it.Chat.Now.Turns.OfType<Turn.Asked>().Select(turn => turn.Text));
    });

    [Fact]
    public void 没问成的_选中的那一段还带着() => With(async it =>
    {
        var other = it.Model.Branch();
        await other.Join();
        await it.Chat.Send("头一句");
        await other.Chat!.Open(it.Chat.Now.Id);
        Assert.Same(it.Chat.Now, other.Chat.Now);
        other.Chat.Drop(other.Chat.With[0]);
        Choose(await it.Open("茶.md"), "龙井八十度");
        it.Chat.Add(it.Chat.Chosen!);
        // 还在问人发不发，另一个窗口先问了。
        var answer = new TaskCompletionSource<bool>();
        it.Assistant.Setup = it.Assistant.Setup with { Allowed = [] };
        (it.Chat.Consent, other.Chat.Consent) = (_ => answer.Task, _ => Task.FromResult(true));
        var asking = it.Chat.Send("这段说了什么");
        it.Fake.Next.Enqueue(FakeModel.Says("慢") with { Rest = 60 });
        var slow = other.Chat.Send("那边问的");
        await Handy.Until(() => Task.FromResult(it.Chat.Now.IsRunning), "正在说");
        answer.SetResult(true);
        Assert.False(await asking);
        Assert.Contains(it.Chat.With, one => one.Kind == CarryKind.Chosen);
        await slow;
        Assert.True(await it.Chat.Send("这段说了什么"));
        Assert.DoesNotContain(it.Chat.With, one => one.Kind == CarryKind.Chosen);
        Assert.Contains("龙井八十度", it.LastAsked);
    }, ("茶.md", Tea));

    [Fact]
    public void 没存进去的说出来_再试就好_走之前问得到() => With(async it =>
    {
        // 占着文件夹的名字，谁也写不进去。
        var folder = Path.Combine(it.Home, "chats");
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        await File.WriteAllTextAsync(folder, "");
        await it.Chat.Send("讲讲茶");
        await it.Chat.Now.Save();
        Assert.Contains("这次对话", it.Chat.Now.Unsaved);
        var lost = it.Chat.Now;
        it.Chat.Start();
        Assert.Null(it.Chat.Now.Unsaved);
        // 换了新的，以前的对话里还找得到它，点开还是那几句。
        Assert.Equal([lost.Id], (await it.Assistant.History("茶")).Select(card => card.Id));
        Assert.Empty(await it.Assistant.History("没说过的"));
        await it.Chat.Open(lost.Id);
        Assert.Same(lost, it.Chat.Now);
        Assert.Same(lost, await it.Assistant.Unsaved());
        lost.GiveUp();
        Assert.Null(await it.Assistant.Unsaved());
        await it.Chat.Send("还有呢");
        Assert.Same(lost, await it.Assistant.Unsaved());
        File.Delete(folder);
        await lost.Save();
        Assert.Null(lost.Unsaved);
        Assert.Equal(4, new Chats(folder).Open(lost.Id)!.Turns.Count);
    });

    [Fact]
    public void 盘上读不出来的一份_留着不盖掉()
    {
        var home = Scratch();
        var one = new ChatFile(Guid.NewGuid(), "茶", DateTimeOffset.Now, DateTimeOffset.Now) { Turns = [new Turn.Asked(Guid.NewGuid(), DateTimeOffset.Now, "头一句")] };
        // 断电以后长度还在、里面全是零的样子；上一次写到一半留下的也不碍事。
        var broken = new byte[64];
        home.Put(broken, $"chats/{one.Id}.json");
        home.Put("写到一半", $"chats/.{one.Id}.new");
        var chats = new Chats(home.File("chats"));
        Assert.NotNull(chats.Save(one));
        Assert.Equal("茶", new Chats(home.File("chats")).Open(one.Id)!.Name);
        Assert.Contains(Directory.EnumerateFiles(home.File("chats")), file => File.ReadAllBytes(file).SequenceEqual(broken));
        // 又坏了一次，先前留的那一份也还在。
        broken[0] = 1;
        home.Put(broken, $"chats/{one.Id}.json");
        Assert.NotNull(new Chats(home.File("chats")).Save(one));
        Assert.Equal(2, Directory.EnumerateFiles(home.File("chats"), "*.bad").Count());
    }
}
