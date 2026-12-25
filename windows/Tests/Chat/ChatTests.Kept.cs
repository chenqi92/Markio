using Markio.Chat;
using Markio.Tests.Library;
using Markio.Tests.Writing;
using Markio.Text;
using Markio.Writing;
using Xunit;

namespace Markio.Tests.Chat;

/// <summary>写好了的不悄悄丢，写过了的不写两遍，删掉的那一篇不留着旧字。</summary>
public partial class ChatTests
{
    /// <summary>写完了、还没来得及记下来就停住的库。</summary>
    public class Halting : System.Reflection.DispatchProxy
    {
        public ILibrary Own { get; set; } = null!;
        public TaskCompletionSource<bool> Written { get; } = new();
        public TaskCompletionSource<bool> Goes { get; } = new();
        public int Times { get; private set; }

        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
        {
            var result = method!.Invoke(Own, args);
            if (method.Name != nameof(ILibrary.Apply)) return result;
            Times++;
            return Late((Task<ReplaceReport>)result!);
        }

        private async Task<ReplaceReport> Late(Task<ReplaceReport> work)
        {
            var done = await work;
            Written.TrySetResult(true);
            await Goes.Task;
            return done;
        }
    }

    [Fact]
    public void 写到一半应用没了_重开以后不会再写一遍() => With(async it =>
    {
        var library = System.Reflection.DispatchProxy.Create<ILibrary, Halting>();
        var halting = (Halting)(object)library;
        halting.Own = it.Desk.Library;
        var first = new Assistant(it.Home, it.Secrets, new Keeping { Talking = it.Assistant.Setup }, Own(new Web()), (_, _) => Task.CompletedTask);
        var model = new AppModel(library, new Keeping()) { IsDesk = true, Assistant = first };
        await model.Refresh();
        model.Chat!.Consent = _ => Task.FromResult(true);
        model.Chat.Now.Reads = true;
        it.Fake.Next.Enqueue(FakeModel.Uses(("append_note", """{"path":"茶.md","text":"水要新鲜。"}"""), ("append_note", """{"path":"水.md","text":"水要新鲜。"}""")));
        await model.Chat.Send("加一句");
        var said = (Turn.Said)model.Chat.Now.Turns[^1];
        var writing = model.Chat.Apply(said, [said.Changes[0]]);
        await halting.Written.Task;
        Assert.Equal(Tea + "\n水要新鲜。\n", it.Desk.Folder.Text("茶.md"));

        // 这时候没了，另开一次。
        await Reopened(it, model.Chat.Now.Id, async chat =>
        {
            var now = (Turn.Said)chat.Now.Turns[^1];
            Assert.Equal([said.Changes[1].Id], now.Waiting.Select(one => one.Id));
            await chat.Apply(now, now.Changes);
            Assert.Equal(Tea + "\n水要新鲜。\n", it.Desk.Folder.Text("茶.md"));
            Assert.Equal("# 水\n\n水要新鲜。\n", it.Desk.Folder.Text("水.md"));
            chat.Refuse(now, now.Changes);
            Assert.DoesNotContain(said.Changes[0].Id, ((Turn.Said)chat.Now.Turns[^1]).Settled.Keys);
        });
        halting.Goes.SetResult(true);
        await writing;
        Assert.True(((Turn.Said)model.Chat.Now.Turns[^1]).Settled[said.Changes[0].Id]);
        await first.Leave();
    }, ("茶.md", Tea), ("水.md", "# 水\n"));

    private async Task Reopened(Desktop it, Guid id, Func<ChatState, Task> work)
    {
        var assistant = new Assistant(it.Home, it.Secrets, new Keeping { Talking = it.Assistant.Setup }, Own(new Web()), (_, _) => Task.CompletedTask);
        var other = new AppModel(it.Desk.Library, new Keeping()) { IsDesk = true, Assistant = assistant };
        await other.Refresh();
        await other.Chat!.Open(id);
        await work(other.Chat);
        await assistant.Leave();
    }

    [Fact]
    public void 正在写记不下来的_就不写() => With(async it =>
    {
        var said = "";
        it.Model.Troubled += words => said = words;
        // 占着文件夹的名字，谁也写不进去。
        var folder = Path.Combine(it.Home, "chats");
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        await File.WriteAllTextAsync(folder, "");
        it.Chat.Now.Reads = true;
        it.Fake.Next.Enqueue(FakeModel.Uses(("append_note", """{"path":"茶.md","text":"水要新鲜。"}""")));
        await it.Chat.Send("加一句");
        await it.Chat.Apply(it.Last, it.Last.Changes);
        Assert.Equal((Tea, 1), (it.Desk.Folder.Text("茶.md"), it.Last.Waiting.Count()));
        Assert.EndsWith("，笔记没有动", said);
        // 又存得进去了，照样能改。
        File.Delete(folder);
        await it.Chat.Apply(it.Last, it.Last.Changes);
        Assert.Equal(Tea + "\n水要新鲜。\n", it.Desk.Folder.Text("茶.md"));
    }, ("茶.md", Tea));

    [Fact]
    public void 重来翻满了还没出字_原来的回答还在_接着问别的也在() => With(async it =>
    {
        it.Chat.Now.Reads = true;
        it.Fake.Next.Enqueue(FakeModel.Says("旧的"));
        await it.Chat.Send("翻");
        var old = it.Last;
        it.Fake.Answer = _ => FakeModel.Uses(("read_note", """{"path":"茶.md"}"""));
        await it.Chat.Again(it.Last);
        Assert.Contains(it.Chat.Now.Turns, turn => turn.Id == old.Id);
        Assert.Equal((EndKind.Long, true), (it.Last.End, it.Last.CanGoOn));
        it.Fake.Answer = _ => FakeModel.Says("别的回答");
        await it.Chat.Send("别的");
        Assert.Contains(it.Chat.Now.Turns, turn => turn.Id == old.Id);
        await it.Chat.Now.Save();
        var file = new Chats(Path.Combine(it.Home, "chats")).Open(it.Chat.Now.Id)!;
        Assert.Contains(file.Turns, turn => turn is Turn.Said { Text: "旧的" });
        // 一问一答还是对着的，后面的问话看得到旧的那句。
        Assert.Equal(file.Turns.Select(turn => turn is Turn.Asked), file.Turns.Select((_, at) => at % 2 == 0));
        Assert.Contains("旧的", Contents(it));
    }, ("茶.md", Tea));

    [Fact]
    public void 存成新的一篇_放到光标处_连点两下只算一次() => With(async it =>
    {
        var (editor, now) = (await it.Open("茶.md"), TimeSpan.Zero);
        it.Chat.Clock = () => now;
        it.Fake.Next.Enqueue(FakeModel.Says("# 秋天\n\n喝岩茶。"));
        await it.Chat.Send("写一篇");
        await Task.WhenAll(it.Chat.Keep(it.Last), it.Chat.Keep(it.Last));
        // 头一下已经存完了，第二下才到的也一样。
        await it.Chat.Keep(it.Last);
        Assert.Equal(["秋天.md", "茶.md"], (await it.Desk.All()).Order(StringComparer.Ordinal));
        // 过后再存，是人又要一篇。
        now += TimeSpan.FromSeconds(2);
        await it.Chat.Keep(it.Last);
        Assert.Equal(3, (await it.Desk.All()).Count);
        var id = it.Chat.Now.Id;
        await Task.WhenAll(it.Chat.Keep(id), it.Chat.Keep(id));
        Assert.Equal(4, (await it.Desk.All()).Count);

        await it.Model.Open(new Where(it.Desk.Place, "茶.md"));
        it.Fake.Next.Enqueue(FakeModel.Says("好水。"));
        await it.Chat.Send("一句");
        PaperOf(editor).Choose(0);
        Assert.True(it.Chat.Insert(it.Last));
        it.Chat.Insert(it.Last);
        Assert.Equal("好水。" + Tea, editor.Draft.Text);
        editor.Undo();
        Assert.Equal(Tea, editor.Draft.Text);
        // 撤掉以后马上又点，是真的又要放；过一会儿再点的也是。
        Assert.True(it.Chat.Insert(it.Last));
        Assert.Equal("好水。" + Tea, editor.Draft.Text);
        now += TimeSpan.FromSeconds(2);
        Assert.True(it.Chat.Insert(it.Last));
        Assert.Equal("好水。好水。" + Tea, editor.Draft.Text);
    }, ("茶.md", Tea));

    [Fact]
    public void 重来没成_写好的译文放回来_语言也换回去() => With(async it =>
    {
        var editor = await it.Open("茶.md");
        Choose(editor, "龙井八十度");
        it.Fake.Next.Enqueue(FakeModel.Says("Longjing at 80"));
        var errand = await Do(it, "translate");
        Assert.Equal(("Longjing at 80", "英文", true), (errand.Text, errand.Language, errand.CanPut));
        it.Fake.Next.Enqueue(FakeModel.Json(401, "{}"));
        await errand.Start();
        Assert.Equal(("Longjing at 80", EndKind.Done, true), (errand.Text, errand.End, errand.CanPut));
        it.Fake.Next.Enqueue(FakeModel.Json(401, "{}"));
        await errand.Start(language: "日文");
        Assert.Equal(("Longjing at 80", "英文", true), (errand.Text, errand.Language, errand.CanPut));
        Assert.NotEqual("日文", it.Assistant.Setup.Language);
        // 没点头的，也不收起来。
        it.Assistant.Setup = it.Assistant.Setup with { Allowed = [] };
        it.Chat.Consent = _ => Task.FromResult(false);
        await errand.Start();
        Assert.Equal(("Longjing at 80", false, true), (errand.Text, errand.IsMoot, errand.CanPut));
        // 还没出字就按停的，也一样。
        it.Chat.Consent = _ => Task.FromResult(true);
        it.Fake.Next.Enqueue(FakeModel.Says() with { Parts = [], Hangs = true });
        var seen = it.Fake.Seen.Count;
        var work = errand.Start();
        await Handy.Until(() => Task.FromResult(it.Fake.Seen.Count > seen), "正问着");
        errand.Stop();
        await work;
        Assert.Equal(("Longjing at 80", false, true), (errand.Text, errand.IsMoot, errand.CanPut));
        // 断在半路的，不如原来那一份。
        it.Fake.Next.Enqueue(FakeModel.Says("半句") with { Parts = [FakeModel.Says("半句").Parts[0]], Breaks = true });
        await errand.Start();
        Assert.Equal(("Longjing at 80", EndKind.Done), (errand.Text, errand.End));
        Assert.True(errand.PutAfter());
    }, ("茶.md", Tea));

    [Fact]
    public void 重来没成_不能换上的原因照原来那一份算() => With(async it =>
    {
        it.Assistant.Use(new Pick("custom", "m", "M", 1000));
        var editor = await it.Open("长.md");
        PaperOf(editor).Choose(0, editor.Draft.Length);
        it.Fake.Next.Enqueue(FakeModel.Says("短"));
        var errand = await Do(it, "polish");
        var left = errand.Left;
        Assert.True(left > 0);
        // 换成装得多的重来没成：写好的那份还是没全给它看过的。
        it.Assistant.Use(new Pick("custom", "大", "M"));
        it.Fake.Next.Enqueue(FakeModel.Json(401, "{}"));
        await errand.Start();
        Assert.Equal((left, false, true), (errand.Left, errand.CanReplace, errand.CanPut));
        await errand.Start();
        Assert.Equal((0, true), (errand.Left, errand.CanReplace));
    }, ("长.md", string.Concat(Enumerable.Repeat("一二三四五六七八九\n", 200))));

    // 删掉的那一篇

    [Fact]
    public void 撤销掉它新建的一篇_标签跟着关_同名再建的是新的() => With(async it =>
    {
        it.Chat.Now.Reads = true;
        it.Fake.Next.Enqueue(FakeModel.Uses(("create_note", """{"path":"秋天.md","text":"旧的正文\n"}""")));
        await it.Chat.Send("建一篇");
        await it.Chat.Apply(it.Last, it.Last.Changes);
        var old = await it.Open("秋天.md");
        PaperOf(old).Choose(0, 2);
        it.Fake.Next.Enqueue(FakeModel.Says("慢") with { Parts = [], Hangs = true });
        var errand = it.Chat.Begin(Job("polish"))!;
        await it.Chat.Take(errand, NotAsked);
        var (seen, work) = (it.Fake.Seen.Count, errand.Start());
        await Handy.Until(() => Task.FromResult(it.Fake.Seen.Count > seen), "正问着");
        await it.Chat.Undo(it.Last);
        await it.Model.Finished();
        await work;
        Assert.True(errand.IsDropped);
        Assert.Null(it.Desk.Folder.Text("秋天.md"));
        Assert.DoesNotContain(it.Model.Tabs.List, tab => tab.Path == "秋天.md");
        Assert.True(old.IsClosed);
        await it.Model.Make("秋天", new Where(it.Desk.Place, ""), isFolder: false);
        var fresh = (await it.Model.Edit(it.Model.Doc!.Value, Skins.Page(), new EvenRuler()))!;
        fresh.Attach(new Paper(fresh));
        Assert.Equal("", fresh.Draft.Text);
        PaperOf(fresh).Put("新");
        await fresh.SaveNow();
        Assert.Equal("新", it.Desk.Folder.Text("秋天.md"));
    }, ("茶.md", Tea));

    [Fact]
    public void 别处删掉又建了同名的_开着的跟上新的_不写回旧字() => With(async it =>
    {
        var old = await it.Open("日记/今天.md");
        File.Delete(it.Desk.Folder.File("日记/今天.md"));
        await it.Desk.Library.Refresh(it.Desk.Place);
        await it.Model.Refresh();
        await it.Model.Make("今天", new Where(it.Desk.Place, "日记"), isFolder: false);
        var now = (await it.Model.Edit(it.Model.Doc!.Value, Skins.Page(), new EvenRuler()))!;
        now.Attach(new Paper(now));
        await Handy.Until(() => Task.FromResult(now.Draft.Text == ""), $"还是旧字：{now.Draft.Text}");
        PaperOf(now).Put("新");
        await now.SaveNow();
        Assert.Equal("新", it.Desk.Folder.Text("日记/今天.md"));
    }, ("日记/今天.md", "旧的正文\n"));

    [Fact]
    public void 一篇里两处只成了一处_记在真写成的那一处上() => With(async it =>
    {
        it.Chat.Now.Reads = true;
        it.Fake.Next.Enqueue(FakeModel.Uses(("edit_note", """{"path":"茶.md","old":"龙井八十度","new":"龙井八十五度"}"""), ("edit_note", """{"path":"茶.md","old":"盖碗最合适","new":"紫砂壶最合适"}""")));
        await it.Chat.Send("改两处");
        var (one, two) = (it.Last.Changes[0].Id, it.Last.Changes[1].Id);
        // 头一处后来在别处改过了。
        await it.Desk.Edit("茶.md", Tea.Replace("龙井八十度", "龙井九十度"));
        await it.Chat.Apply(it.Last, it.Last.Changes);
        Assert.Contains("紫砂壶最合适", it.Desk.Folder.Text("茶.md"));
        Assert.Equal([one], it.Last.Waiting.Select(change => change.Id));
        Assert.True(it.Last.Settled[two]);
        await it.Chat.Undo(it.Last);
        Assert.Equal([one, two], it.Last.Waiting.Select(change => change.Id));
        Assert.Contains("盖碗最合适", it.Desk.Folder.Text("茶.md"));
    }, ("茶.md", Tea));

    // 手上的卡片

    private static ChatTask Job(string id) => Shared.Tasks.First(one => one.Id == id);

    private static Task<bool> NotAsked(Errand _) => throw new InvalidOperationException("不该问");

    [Fact]
    public void 写好了还没点的_去看别的一篇再回来还在() => With(async it =>
    {
        // 只是看一眼的那种标签。
        it.Model.Glance(await it.Desk.Id("茶.md"));
        var editor = (await it.Model.Edit(it.Model.Doc!.Value, Skins.Page(), new EvenRuler()))!;
        editor.Attach(new Paper(editor));
        Choose(editor, "龙井八十度");
        var errand = it.Chat.Begin(Job("translate"))!;
        Assert.True(await it.Chat.Take(errand, NotAsked));
        it.Fake.Next.Enqueue(FakeModel.Says("Long", "jing") with { Rest = 40 });
        var work = errand.Start();
        it.Model.Glance(await it.Desk.Id("水.md"));
        await work;
        Assert.Equal(["茶.md", "水.md"], it.Model.Tabs.List.Select(tab => tab.Path));
        Assert.Equal((errand, "Longjing", false), (it.Chat.ErrandOf(editor.Doc), errand.Text, editor.IsClosed));
        // 换主题、藏得太久拆掉了那一页：编辑器还是那一个，换得上去。
        editor.Detach();
        Assert.Same(editor, await it.Model.Edit(editor.Doc, Skins.Page(), new EvenRuler()));
        editor.Attach(new Paper(editor));
        Assert.Same(errand, it.Chat.ErrandOf(editor.Doc));
        Assert.True(errand.PutAfter());
        Assert.Contains("Longjing", editor.Draft.Text);
        Assert.Empty(it.Chat.Unused([editor.Doc]));
    }, ("茶.md", Tea), ("水.md", "# 水\n"));

    [Fact]
    public void 关标签之前说得出哪几张还没用上_关了就收掉() => With(async it =>
    {
        var editor = await it.Open("茶.md");
        Choose(editor, "龙井八十度");
        var errand = it.Chat.Begin(Job("polish"))!;
        await it.Chat.Take(errand, NotAsked);
        Assert.Empty(it.Chat.Unused());
        await errand.Start();
        Assert.Equal([errand], it.Chat.Unused([editor.Doc]));
        Assert.Equal([errand], it.Chat.Unused());
        // 拷走了的不算丢；又重来的又算。
        errand.Copied();
        Assert.Empty(it.Chat.Unused());
        await errand.Start();
        Assert.Single(it.Chat.Unused());
        it.Fake.Next.Enqueue(FakeModel.Says("慢") with { Parts = [], Hangs = true });
        var (seen, gone) = (it.Fake.Seen.Count, it.Fake.Gone);
        var work = errand.Start();
        await Handy.Until(() => Task.FromResult(it.Fake.Seen.Count > seen), "正问着");
        // 原来那份还没用上，正重来着也算。
        Assert.Single(it.Chat.Unused());
        await it.Model.CloseTabs([editor.Doc]);
        await work;
        await Handy.Until(() => Task.FromResult(it.Fake.Gone > gone), "停下来了");
        Assert.Equal((null, true), (it.Chat.ErrandOf(editor.Doc), errand.IsDropped));
        // 收掉的不会又开始，那一篇关了也拿不回来。
        await errand.Start();
        Assert.Equal((seen + 1, false), (it.Fake.Seen.Count, it.Chat.Return(errand)));
    }, ("茶.md", Tea));

    [Fact]
    public void 按错退出键收起来的_拿得回来() => With(async it =>
    {
        var editor = await it.Open("茶.md");
        Choose(editor, "龙井八十度");
        var errand = it.Chat.Begin(Job("polish"))!;
        await it.Chat.Take(errand, NotAsked);
        it.Fake.Next.Enqueue(FakeModel.Says("龙井用八十度的水"));
        await errand.Start();
        it.Chat.Drop(errand);
        Assert.Equal((null, true, true), (it.Chat.ErrandOf(editor.Doc), errand.IsDropped, errand.IsUnused));
        Assert.True(it.Chat.Return(errand));
        Assert.Equal((errand, false, true), (it.Chat.ErrandOf(editor.Doc), errand.IsDropped, errand.CanReplace));
        // 已经摆着别的一张，就不顶掉它。
        it.Chat.Drop(errand);
        await it.Chat.Take(it.Chat.Begin(Job("proof"))!, NotAsked);
        Assert.False(it.Chat.Return(errand));
    }, ("茶.md", Tea));

    [Fact]
    public void 新的一件换掉旧的之前先问() => With(async it =>
    {
        var editor = await it.Open("茶.md");
        Choose(editor, "龙井八十度");
        var first = it.Chat.Begin(Job("polish"))!;
        await it.Chat.Take(first, NotAsked);
        await first.Start();
        Errand? asked = null;
        var second = it.Chat.Begin(Job("translate"))!;
        Assert.False(await it.Chat.Take(second, old => Task.FromResult((asked = old) is null)));
        Assert.Equal((first, first, false, true), (asked, it.Chat.ErrandOf(editor.Doc), first.IsDropped, first.CanReplace));
        Assert.True(await it.Chat.Take(second, _ => Task.FromResult(true)));
        Assert.Equal((second, true), (it.Chat.ErrandOf(editor.Doc), first.IsDropped));
        // 还没出字的、放进去了的，不用问。
        var third = it.Chat.Begin(Job("polish"))!;
        Assert.True(await it.Chat.Take(third, NotAsked));
        it.Fake.Next.Enqueue(FakeModel.Says("龙井用八十度的水"));
        await third.Start();
        Assert.True(third.Replace());
        Assert.True(await it.Chat.Take(it.Chat.Begin(Job("polish"))!, NotAsked));
    }, ("茶.md", Tea));

    [Fact]
    public void 重来说到一半按停_留着那半句_原来那份还要得回来() => With(async it =>
    {
        var editor = await it.Open("茶.md");
        Choose(editor, "龙井八十度");
        it.Fake.Next.Enqueue(FakeModel.Says("Longjing at 80"));
        var errand = await Do(it, "translate");
        Assert.False(errand.CanGoBack);
        await Half("半", "日文");
        Assert.Equal(("半", EndKind.Stopped, true, "日文"), (errand.Text, errand.End, errand.CanGoBack, it.Assistant.Setup.Language));
        // 又停一次，要回来的还是头一份。
        await Half("又半", "法文");
        errand.GoBack();
        Assert.Equal(("Longjing at 80", EndKind.Done, false, "英文", "英文"), (errand.Text, errand.End, errand.CanGoBack, errand.Language, it.Assistant.Setup.Language));
        Assert.Null(errand.Missed);
        // 说得出为什么没重来成；再重来成了，就换掉它。
        it.Fake.Next.Enqueue(FakeModel.Json(401, "{}"));
        await errand.Start(language: "日文");
        Assert.Equal((EndKind.Failed, "密钥不对，或者没有权限"), errand.Missed);
        await errand.Start(language: "日文");
        Assert.Equal(("好", "日文", "日文", null, false), (errand.Text, errand.Language, it.Assistant.Setup.Language, errand.Missed, errand.CanGoBack));

        async Task Half(string words, string language)
        {
            it.Fake.Next.Enqueue(FakeModel.Says(words) with { Parts = [FakeModel.Says(words).Parts[0]], Hangs = true });
            var work = errand.Start(language: language);
            await Handy.Until(() => Task.FromResult(errand.Text == words), "出来字");
            errand.Stop();
            await work;
        }
    }, ("茶.md", Tea));

    [Fact]
    public void 删掉那一篇_手上的卡片和请求一起收() => With(async it =>
    {
        foreach (var (path, delete) in new (string, Func<DocId, Task>)[]
        {
            ("甲.md", _ => it.Model.Trash([new Where(it.Desk.Place, "甲.md")])),
            ("乙.md", async _ =>
            {
                // 在别处删的，标签还开着，手上的字也还在。
                File.Delete(it.Desk.Folder.File("乙.md"));
                await it.Desk.Library.Refresh(it.Desk.Place);
                await it.Model.Refresh();
            }),
        })
        {
            var editor = await it.Open(path);
            Choose(editor, "一段字");
            var errand = it.Chat.Begin(Job("polish"))!;
            await it.Chat.Take(errand, NotAsked);
            it.Fake.Next.Enqueue(FakeModel.Says("慢") with { Parts = [FakeModel.Says("慢").Parts[0]], Hangs = true });
            var (gone, work) = (it.Fake.Gone, errand.Start());
            await Handy.Until(() => Task.FromResult(errand.Text == "慢"), "出来字");
            await delete(editor.Doc);
            await work;
            await Handy.Until(() => Task.FromResult(it.Fake.Gone > gone), "停下来了");
            Assert.Equal((null, true), (it.Chat.ErrandOf(editor.Doc), errand.IsDropped));
        }
    }, ("甲.md", "一段字\n"), ("乙.md", "一段字\n"));

    [Fact]
    public void 开着的未命名和别的一起删_都进回收站_不会先改了名又留下() => With(async it =>
    {
        var editor = await it.Open("未命名.md");
        PaperOf(editor).Put("写了一句");
        await it.Model.Refresh();
        Assert.Equal(0, await it.Model.Trash([new Where(it.Desk.Place, "未命名.md"), new Where(it.Desk.Place, "茶.md")]));
        Assert.Empty(await it.Desk.All());
        Assert.Equal(2, (await it.Desk.Library.Binned()).Count);
    }, ("茶.md", Tea), ("未命名.md", ""));

    [Fact]
    public void 两份合不上的_没留下的那一份连标签带卡片一起收() => With(async it =>
    {
        var card = await it.Desk.Library.SetAside(await it.Desk.Id("茶.md"), "另一份\n");
        await it.Model.Refresh();
        var copy = it.Model.Docs.First(one => one.Id == card.Id);
        var editor = await it.Open(copy.Path);
        Choose(editor, "另一份");
        var errand = it.Chat.Begin(Job("polish"))!;
        await it.Chat.Take(errand, NotAsked);
        await errand.Start();
        it.Model.Choose(copy, keepsCopy: false);
        await Handy.Until(() => Task.FromResult(it.Model.Tabs.List.Count == 0 && editor.IsClosed), "收掉");
        Assert.Equal((null, true, Tea), (it.Chat.ErrandOf(copy.Id), errand.IsDropped, it.Desk.Folder.Text("茶.md")));
        Assert.Null(it.Desk.Folder.Text(copy.Path));
    }, ("茶.md", Tea));

    [Fact]
    public void 正写着的时候要走_写完手上这一篇_记下写成了哪几处() => With(async it =>
    {
        it.Chat.Now.Reads = true;
        it.Fake.Next.Enqueue(FakeModel.Uses([.. Enumerable.Range(0, 30).Select(at => ("append_note", $$"""{"path":"{{at}}.md","text":"加的。"}"""))]));
        await it.Chat.Send("都加一句");
        var said = it.Last;
        var writing = it.Chat.Apply(said, said.Changes);
        await Handy.Until(() => Task.FromResult(it.Desk.Folder.Text("1.md")!.Contains("加的")), "写了一两篇");
        // 排在后面的那一下，走的时候不再写。
        await it.Chat.Settled();
        Assert.True(writing.IsCompleted);
        await it.Chat.Now.Save();
        var now = (Turn.Said)new Chats(Path.Combine(it.Home, "chats")).Open(it.Chat.Now.Id)!.Turns[^1];
        Assert.Empty(now.Writing);
        foreach (var one in now.Changes) Assert.Equal(it.Desk.Folder.Text(one.Path)!.Contains("加的"), now.Settled.GetValueOrDefault(one.Id));
    }, [.. Enumerable.Range(0, 30).Select(at => ($"{at}.md", $"第 {at} 篇\n"))]);
}
