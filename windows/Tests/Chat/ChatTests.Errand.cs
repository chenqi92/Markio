using Markio.Chat;
using Markio.Tests.Library;
using Markio.Tests.Writing;
using Markio.Text;
using Markio.Writing;
using Xunit;

namespace Markio.Tests.Chat;

/// <summary>选中的字：什么时候能换上，换在哪里，放在哪一行后面。</summary>
public partial class ChatTests
{
    private static Paper PaperOf(Editor editor) => (Paper)Surface(editor);

    /// <summary>选着 <paramref name="words"/>，有好几处的说是第几处。</summary>
    private static void Choose(Editor editor, string words, int nth = 0)
    {
        var at = editor.Draft.Text.IndexOf(words, StringComparison.Ordinal);
        for (; nth > 0; nth--) at = editor.Draft.Text.IndexOf(words, at + 1, StringComparison.Ordinal);
        PaperOf(editor).Choose(at, at + words.Length);
    }

    [Fact]
    public void 没全给它看的_换不上_能放在后面() => With(async it =>
    {
        it.Assistant.Use(new Pick("custom", "m", "M", 1000));
        var editor = await it.Open("长.md");
        var old = editor.Draft.Text;
        PaperOf(editor).Choose(0, editor.Draft.Length);
        it.Fake.Next.Enqueue(FakeModel.Says("短"));
        var errand = await Do(it, "polish");
        Assert.True(errand.Left > 0);
        Assert.Equal((EndKind.Done, false, true), (errand.End, errand.CanReplace, errand.CanPut));
        Assert.False(errand.Replace());
        // 回车不会变成放在后面。
        Assert.Equal((false, false), (errand.CanMain, errand.Main()));
        Assert.Equal(old, editor.Draft.Text);
        Assert.True(errand.PutAfter());
        Assert.Equal(old + "\n短\n", editor.Draft.Text);
    }, ("长.md", string.Concat(Enumerable.Repeat("一二三四五六七八九\n", 200))));

    [Fact]
    public void 没好好说完的_只能拷贝或者重来_说完了才能换() => With(async it =>
    {
        var editor = await it.Open("茶.md");
        Choose(editor, "龙井八十度");
        var half = FakeModel.Says("只说了", "头一句");
        // 太长断了、不肯答、连接断了、对面说出错了、自己按停。
        foreach (var (reply, end) in new (FakeModel.Reply, EndKind)[]
        {
            (FakeModel.Ends("length", "只说了", "头一句"), EndKind.Long), (FakeModel.Ends("content_filter", "只说了", "头一句"), EndKind.Refused),
            (half with { Parts = [.. half.Parts.Take(2)], Breaks = true }, EndKind.Cut), (half with { Parts = [.. half.Parts.Take(2), "data: {\"error\":{\"message\":\"坏了\"}}\n\n"] }, EndKind.Failed), (half with { Parts = [.. half.Parts.Take(2)], Hangs = true }, EndKind.Stopped),
        })
        {
            it.Fake.Next.Enqueue(reply);
            var errand = it.Chat.Begin(Shared.Tasks.First(one => one.Id == "polish"))!;
            var work = errand.Start();
            if (reply.Hangs)
            {
                await Handy.Until(() => Task.FromResult(errand.Text == "只说了头一句"), "说到一半");
                errand.Stop();
            }
            await work;
            Assert.Equal((end, "只说了头一句"), (errand.End, errand.Text));
            Assert.Equal((false, false, false, false), (errand.CanReplace, errand.CanPut, errand.Replace(), errand.PutAfter()));
            Assert.Equal(Tea, editor.Draft.Text);
            if (end != EndKind.Long) continue;
            it.Fake.Next.Enqueue(FakeModel.Says("，后面说完"));
            await errand.GoOn();
            Assert.Equal((EndKind.Done, true, true), (errand.End, errand.CanReplace, errand.CanPut));
        }
    }, ("茶.md", Tea));

    [Fact]
    public void 放过一次的_再按一下不再放() => With(async it =>
    {
        var editor = await it.Open("茶.md");
        Choose(editor, "龙井");
        it.Fake.Next.Enqueue(FakeModel.Says("Longjing"));
        var errand = await Do(it, "translate");
        Assert.True(errand.PutAfter());
        var once = editor.Draft.Text;
        Assert.False(errand.PutAfter());
        Assert.Equal(once, editor.Draft.Text);
        // 新字以旧字开头的，原来那几个字还找得到。
        Choose(editor, "龙井");
        it.Fake.Next.Enqueue(FakeModel.Says("龙井茶"));
        errand = await Do(it, "polish");
        Assert.True(errand.Main());
        Assert.False(errand.Main());
        Assert.Equal(once.Replace("龙井", "龙井茶"), editor.Draft.Text);
    }, ("茶.md", Tea));

    [Fact]
    public void 原来那一段在哪里_和一个字一个字比的一样()
    {
        var dice = new Random(7);
        for (var turn = 0; turn < 3000; turn++)
        {
            var was = string.Concat(Enumerable.Range(0, dice.Next(1, 40)).Select(_ => "茶水\n"[dice.Next(3)]));
            var (cut, gone) = (dice.Next(was.Length + 1), dice.Next(4));
            var now = was[..cut] + new string('壶', dice.Next(3)) + was[Math.Min(was.Length, cut + gone)..];
            var from = dice.Next(was.Length);
            var range = new Span(from, dice.Next(from + 1, was.Length + 1));
            var at = Aim.Place(was, range, now);
            if (at is { } found) Assert.Equal(was[range.Start..range.End], now[found.Start..found.End]);
            // 改的地方在它前面、后面的，一定找得到。
            if (cut >= range.End) Assert.Equal(range, at);
        }
        var big = new string('茶', 300_000);
        Assert.Equal(new Span(200_003, 200_007), Aim.Place(big, new Span(200_000, 200_004), "水水水" + big));
    }

    [Fact]
    public void 一样的字有两处_换的是选的那一处_说不清的只能拷贝() => With(async it =>
    {
        var editor = await it.Open("茶.md");
        var paper = PaperOf(editor);
        Choose(editor, "喝茶", 1);
        it.Fake.Next.Enqueue(FakeModel.Says("品茶") with { Rest = 60 });
        var work = Do(it, "polish");
        paper.Choose(0);
        editor.Insert("今天要做的：");
        var errand = await work;
        Assert.True(errand.Replace());
        Assert.Equal("今天要做的：喝茶，然后再去品茶。\n", editor.Draft.Text);

        editor.Undo();
        Choose(editor, "喝茶", 1);
        errand = await Do(it, "polish");
        editor.Swap(Span.At(0), "记：");
        editor.Swap(Span.At(editor.Draft.Length), "完\n");
        Assert.Equal((false, false, true), (errand.CanReplace, errand.CanPut, errand.IsLost));
    }, ("茶.md", "喝茶，然后再去喝茶。\n"));

    [Fact]
    public void 选到行尾的CRLF_换上不多出空行() => With(async it =>
    {
        const string old = "| 茶 | 水温 |\r\n| --- | --- |\r\n| 龙井 | 80 |\r\n| 岩茶 | 100 |\r\n";
        var editor = await it.Open("表.md");
        var from = old.IndexOf("| 龙井", StringComparison.Ordinal);
        // 排好的那一面把 \r 画成空格，按 Shift+End 停在它后面。
        PaperOf(editor).Choose(from, old.IndexOf('\n', from));
        it.Fake.Next.Enqueue(FakeModel.Says("| 龙井 | 85 |"));
        var errand = await Do(it, "polish");
        Assert.True(errand.Replace());
        await editor.SaveNow();
        Assert.Equal(old.Replace("80", "85"), it.Desk.Folder.Text("表.md"));
        // 从两个字符中间选起的也一样。
        from = editor.Draft.Text.IndexOf("| 岩茶", StringComparison.Ordinal);
        PaperOf(editor).Choose(from - 1, editor.Draft.Text.Length);
        it.Fake.Next.Enqueue(FakeModel.Says("| 岩茶 | 98 |"));
        errand = await Do(it, "polish");
        Assert.True(errand.Replace());
        await editor.SaveNow();
        Assert.Equal(old.Replace("80", "85").Replace("100", "98"), it.Desk.Folder.Text("表.md"));
    }, ("表.md", "| 茶 | 水温 |\r\n| --- | --- |\r\n| 龙井 | 80 |\r\n| 岩茶 | 100 |\r\n"));

    [Fact]
    public void CRLF的几行一字没改_说得出没有要改的() => With(async it =>
    {
        var editor = await it.Open("行.md");
        PaperOf(editor).Choose(0, editor.Draft.Length);
        it.Fake.Next.Enqueue(FakeModel.Says("第一行\n第二行\n第三行"));
        var errand = await Do(it, "proof");
        Assert.NotEmpty(errand.Pieces);
        Assert.All(errand.Pieces, one => Assert.Equal(ContrastKind.Same, one.Kind));
        Assert.Equal((true, false), (errand.IsSame, errand.Main()));
        it.Fake.Next.Enqueue(FakeModel.Says("第一行\n第二排\n第三行"));
        await errand.Start();
        Assert.Equal("第一行\n第二[行][排]\n第三行\n", string.Concat(errand.Pieces.Select(one => one.Kind == ContrastKind.Same ? one.Text : $"[{one.Text}]")));
        Assert.True(errand.Replace());
        await editor.SaveNow();
        Assert.Equal("第一行\r\n第二排\r\n第三行\r\n", it.Desk.Folder.Text("行.md"));
    }, ("行.md", "第一行\r\n第二行\r\n第三行\r\n"));

    [Fact]
    public void 原文的引导句留着_选中的空格空行还在() => With(async it =>
    {
        var editor = await it.Open("记.md");
        Choose(editor, "这周要做的事：\n- 买茶\n- 洗壶");
        it.Fake.Next.Enqueue(FakeModel.Says("Here is what we need this week:\n- Buy tea\n- Wash the pot"));
        var errand = await Do(it, "translate");
        Assert.StartsWith("Here is", errand.Text);
        Choose(editor, "quick ");
        it.Fake.Next.Enqueue(FakeModel.Says("swift"));
        Assert.True((await Do(it, "polish")).Replace());
        Choose(editor, "\n\nThe swift");
        it.Fake.Next.Enqueue(FakeModel.Says("A swift"));
        Assert.True((await Do(it, "polish")).Replace());
        Assert.Equal("这周要做的事：\n- 买茶\n- 洗壶\n\n# 题\n\nA swift brown fox\n", editor.Draft.Text);
    }, ("记.md", "这周要做的事：\n- 买茶\n- 洗壶\n\n# 题\n\nThe quick brown fox\n"));

    [Theory]
    [InlineData("前\n\n| 茶 | 水温 |\n| --- | --- |\n| 【龙井】 | 80 |\n| 岩茶 | 100 |\n\n后\n", "| 岩茶 | 100 |\n\nTea\n\n后\n")]
    [InlineData("```js\n// 【先烧水】\n\nlet a = 1\n```\n后\n", "let a = 1\n```\n\nTea\n\n后\n")]
    [InlineData("---\ntitle: 【茶】\ntags: [水]\n---\n\n正文\n", "tags: [水]\n---\n\nTea\n\n正文\n")]
    [InlineData("第一段【几个字】还有\n\n第二段\n", "第一段几个字还有\n\nTea\n\n第二段\n")]
    public void 放在后面_不插进表格_代码_文件头(string text, string end) => With(async it =>
    {
        var editor = await it.Open("记.md");
        var from = text.IndexOf('【');
        PaperOf(editor).Choose(from, text.IndexOf('】') - 1);
        it.Fake.Next.Enqueue(FakeModel.Says("Tea"));
        Assert.True((await Do(it, "translate")).PutAfter());
        Assert.EndsWith(end, editor.Draft.Text);
        Assert.StartsWith(text[..from], editor.Draft.Text);
        Assert.Equal(text.Contains("tags") ? 2 : 0, Analysis.Analyze(editor.Draft.Text).Front?.Fields.Count ?? 0);
    }, ("记.md", text.Replace("【", "").Replace("】", "")));

    [Fact]
    public void 代码里接着写的_还在代码里() => With(async it =>
    {
        var editor = await it.Open("记.md");
        PaperOf(editor).Choose("```py\na = 1\n".Length);
        it.Fake.Next.Enqueue(FakeModel.Says("# 打出来\nprint(a)"));
        Assert.True((await Do(it, "continue")).PutAfter());
        Assert.Equal("```py\na = 1\n# 打出来\nprint(a)\n```\n后\n", editor.Draft.Text);
    }, ("记.md", "```py\na = 1\n\n```\n后\n"));

    [Fact]
    public void 笔记以代码开头的_回来的围栏照样拆开_开场白照样去() => With(async it =>
    {
        var editor = await it.Open("记.md");
        PaperOf(editor).Choose("```py\na = 1\n".Length);
        it.Fake.Next.Enqueue(FakeModel.Says("```py\nprint(a)\n```"));
        Assert.True((await Do(it, "continue")).PutAfter());
        Assert.Equal("```py\na = 1\nprint(a)\n```\n后\n", editor.Draft.Text);
        // 整篇的事，回答的头一行和笔记的头一行没有关系。
        editor.Swap(new Span(0, editor.Draft.Length), "今天：\n买茶\n");
        it.Fake.Next.Enqueue(FakeModel.Says("以下是待办：\n\n- [ ] 买茶"));
        Assert.Equal("- [ ] 买茶", (await Do(it, "tasks")).Text);
        // 选中的就是代码块的，还是不拆。
        editor.Swap(new Span(0, editor.Draft.Length), "```js\n// 你好\n```\n");
        PaperOf(editor).Choose(0, editor.Draft.Length);
        it.Fake.Next.Enqueue(FakeModel.Says("```js\n// hello\n```"));
        Assert.Equal("```js\n// hello\n```", (await Do(it, "translate")).Text);
    }, ("记.md", "```py\na = 1\n\n```\n后\n"));

    [Theory]
    [InlineData("| 茶 | 水温 |\n| --- | --- |\n| 龙井 | 80 |⏐\n| 岩茶 | 100 |\n\n后\n", "| 铁观音 | 95 |", "| 岩茶 | 100 |\n\n| 铁观音 | 95 |\n\n后\n")]
    [InlineData("| 茶 | 水温 |\n| --- | --- |\n| 龙井 | 80 |⏐\n", "其次是岩茶。", "| 龙井 | 80 |\n\n其次是岩茶。\n")]
    [InlineData("---\ntitle: 茶⏐\ntags: [水]\n---\n\n正文\n", "第一句。\n\n第二句。", "tags: [水]\n---\n\n第一句。\n\n第二句。\n\n正文\n")]
    [InlineData("前\n\n```server\nname: 家里⏐\npassword: s3cret\n```\n", "后来呢。", "password: s3cret\n```\n\n后来呢。\n")]
    [InlineData("```py\na = 1\n```⏐\n后\n", "接着说。", "a = 1\n```\n\n接着说。\n\n后\n")]
    [InlineData("```py⏐\na = 1\n```\n", "print(a)", "```py\na = 1\n```\n\nprint(a)\n")]
    [InlineData("```py\na = ⏐\n```\n后\n", "1", "```py\na = 1\n```\n后\n")]
    [InlineData("$$\na + ⏐\n$$\n", "b", "$$\na + b\n$$\n")]
    [InlineData("```py\na = ⏐", "1", "```py\na = 1")]
    [InlineData("第一句。⏐\n\n第二段\n", "第二句。", "第一句。第二句。\n\n第二段\n")]
    public void 续写_不插进表格_文件头_代码里的还在代码里(string text, string words, string end) => With(async it =>
    {
        foreach (var (file, newline) in new[] { ("记.md", "\n"), ("行.md", "\r\n") })
        {
            var editor = await it.Open(file);
            PaperOf(editor).Choose(text.Replace("\n", newline).IndexOf('⏐'));
            it.Fake.Next.Enqueue(FakeModel.Says(words));
            Assert.True((await Do(it, "continue")).PutAfter());
            var now = editor.Draft.Text.Replace(newline, "\n");
            Assert.StartsWith(text[..text.IndexOf('⏐')], now);
            Assert.EndsWith(end, now);
        }
    }, ("记.md", text.Replace("⏐", "")), ("行.md", text.Replace("⏐", "").Replace("\n", "\r\n")));

    [Fact]
    public void 续写长的_给到装得下为止_末尾只有一个换行的也给() => With(async it =>
    {
        it.Assistant.Use(new Pick("custom", "m", "M", 8192));
        var editor = await it.Open("长.md");
        PaperOf(editor).Choose(editor.Draft.Length);
        var errand = await Do(it, "continue");
        Assert.Equal((EndKind.Done, null, 0), (errand.End, errand.Why, errand.Hidden));
        Assert.EndsWith("说到这里\n", it.LastAsked);
        var room = Budget.Room(8192);
        Assert.InRange(Budget.Size(it.LastAsked), room * 9 / 10, room + 100);
        Assert.True(errand.Left > 0);
    }, ("长.md", string.Concat(Enumerable.Repeat("一二三四五六七八九\n", 600)) + "\n" + new string('茶', 1500) + "说到这里\n"));

    [Fact]
    public void 要求里写的密码也算一处_写回来的还是它() => With(async it =>
    {
        var editor = await it.Open("记.md");
        Choose(editor, "登录方式：短信");
        it.Fake.Next.Enqueue(FakeModel.Says($"登录方式：短信，密码：{Cleaned.Key}"));
        var errand = await Do(it, "ask", "后面加上密码：tea-2026-home");
        Assert.DoesNotContain("tea-2026", it.Fake.Seen[^1].Raw);
        Assert.Equal((1, "登录方式：短信，密码：tea-2026-home", true), (errand.Hidden, errand.Text, errand.CanReplace));
        // 没照着写的，原文里一处没少，还能换。
        it.Fake.Next.Enqueue(FakeModel.Says("登录方式：短信验证码"));
        await errand.Start();
        Assert.Equal((1, true), (errand.Hidden, errand.CanReplace));

        // 原文里也有一处的，编了号，不会拿错。
        Choose(editor, "路由器密码：abc12345");
        it.Fake.Answer = _ => FakeModel.Says("路由器密码：［像是密钥 1，没有发送］");
        errand = await Do(it, "ask", "密码：xyz98765，换成这个");
        Assert.Contains("［像是密钥 1，没有发送］，换成这个", it.LastAsked);
        Assert.EndsWith("路由器密码：［像是密钥 2，没有发送］", it.LastAsked);
        // 原文的那一处不见了，换上就没了。
        Assert.Equal((2, "路由器密码：xyz98765", true, false), (errand.Hidden, errand.Text, errand.IsOdd, errand.CanReplace));
        it.Fake.Answer = _ => FakeModel.Says("路由器密码：［像是密钥 2，没有发送］");
        await errand.Start();
        Assert.Equal(("路由器密码：abc12345", false), (errand.Text, errand.IsOdd));
    }, ("记.md", "登录方式：短信\n\n路由器密码：abc12345\n"));

    [Fact]
    public void 夹着密钥的_没说完不说对不上() => With(async it =>
    {
        var editor = await it.Open("记.md");
        PaperOf(editor).Choose(0, editor.Draft.Length);
        it.Fake.Next.Enqueue(FakeModel.Ends("length", "新路由器"));
        var errand = await Do(it, "polish");
        Assert.Equal((EndKind.Long, false, false, false), (errand.End, errand.IsOdd, errand.IsMarked, errand.CanReplace));
        // 说完了还是少的，才是对不上。
        it.Fake.Next.Enqueue(FakeModel.Says("别忘"));
        await errand.GoOn();
        Assert.Equal((EndKind.Done, true, false), (errand.End, errand.IsOdd, errand.CanReplace));
        // 说完了的重来又断了，放回来的是说完的那份；头一次就断了的照样不说对不上。
        it.Fake.Next.Enqueue(FakeModel.Ends("length", $"{Cleaned.Key}{Cleaned.Key}"));
        await errand.Start();
        Assert.Equal((EndKind.Done, true, "别忘"), (errand.End, errand.IsOdd, errand.Text.Trim()[^2..]));
        it.Fake.Next.Enqueue(FakeModel.Ends("length", $"{Cleaned.Key}{Cleaned.Key}"));
        errand = await Do(it, "polish");
        Assert.Equal((EndKind.Long, false, false), (errand.End, errand.IsMarked, errand.CanPut));
    }, ("记.md", "路由器密码：abc12345\n"));

    [Theory]
    [InlineData("translate", "Longjing at 80°C.\nYancha at 100°C."), InlineData("polish", "龙井用八十度\n\n岩茶用一百度")]
    public void CRLF的一篇_放进去的一次就撤得回来(string job, string words) => With(async it =>
    {
        var editor = await it.Open("茶.md");
        var old = editor.Draft.Text;
        Choose(editor, "龙井八十度，岩茶一百度。");
        it.Fake.Next.Enqueue(FakeModel.Says(words));
        var errand = await Do(it, job);
        Assert.True(errand.Main());
        await Same(it, editor, old, words);
        // 放到光标处的、粘贴的也一样。
        Choose(editor, "盖碗最合适。");
        it.Fake.Next.Enqueue(FakeModel.Says(words));
        await it.Chat.Send("在吗");
        Assert.True(it.Chat.Insert(it.Last));
        await Same(it, editor, old, words);
        PaperOf(editor).Choose(0);
        editor.Insert(words);
        await Same(it, editor, old, null);
    }, ("茶.md", Tea.Replace("\n", "\r\n")));

    /// <summary>存过以后撤一次就是原来的，重做一次又是改过的。</summary>
    private static async Task Same(Desktop it, Editor editor, string old, string? words)
    {
        var now = editor.Draft.Text;
        Assert.DoesNotMatch("(?<!\r)\n", now);
        if (words is not null) Assert.Equal(words.Replace("\n", "\r\n"), now[PaperOf(editor).Shown!.Value.Start..PaperOf(editor).Shown!.Value.End].Trim());
        await editor.SaveNow();
        Assert.Equal(now, it.Desk.Folder.Text("茶.md"));
        editor.Undo();
        Assert.Equal(old, editor.Draft.Text);
        await editor.SaveNow();
        editor.RedoStep();
        Assert.Equal(now, editor.Draft.Text);
        editor.Undo();
        await editor.SaveNow();
        Assert.Equal((old, false), (it.Desk.Folder.Text("茶.md"), editor.Draft.CanUndo));
    }

    [Fact]
    public void 换行混着的_放进去的照这一篇头一个换行() => With(async it =>
    {
        var editor = await it.Open("混.md");
        PaperOf(editor).Choose(1);
        editor.Insert("乙\n丙");
        await editor.SaveNow();
        Assert.Equal("甲乙\r\n丙\r\n丁\n", it.Desk.Folder.Text("混.md"));
    }, ("混.md", "甲\r\n丁\n"));
}
