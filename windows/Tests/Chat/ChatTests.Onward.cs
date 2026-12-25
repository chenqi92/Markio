using Markio.Tests.Library;
using Markio.Text;
using Xunit;

namespace Markio.Tests.Chat;

/// <summary>续写：接在哪里，中间空不空，跟着几格缩进。</summary>
public partial class ChatTests
{
    [Theory]
    // 西文接西文空一格，汉字不空。
    [InlineData("The water is hot.⏐", "Then pour it.", "The water is hot. Then pour it.")]
    [InlineData("Boil the water⏐\n", "and wait 2 minutes.", "Boil the water and wait 2 minutes.\n")]
    [InlineData("Boil the water ⏐\n", "and wait.", "Boil the water and wait.\n")]
    [InlineData("The water⏐ is hot.", "in the pot", "The water in the pot is hot.")]
    [InlineData("第一句。⏐", "第二句。", "第一句。第二句。")]
    [InlineData("水烧到 80⏐", "度就好。", "水烧到 80度就好。")]
    [InlineData("要用 Longjing。⏐", "Then pour.", "要用 Longjing。Then pour.")]
    // 光标前面只有记号的，重复的那一个去掉。
    [InlineData("- 买茶\n- ⏐", "- 洗壶", "- 买茶\n- 洗壶")]
    [InlineData("- 买茶\n- ⏐\n", "- 洗壶\n- 晾干", "- 买茶\n- 洗壶\n- 晾干\n")]
    [InlineData("- [ ] ⏐", "- [ ] 洗壶\n- [ ] 晾干", "- [ ] 洗壶\n- [ ] 晾干")]
    [InlineData("- ⏐", "- [ ] 洗壶", "- [ ] 洗壶")]
    [InlineData("1. 买茶\n2. ⏐", "2. 洗壶\n3. 晾干", "1. 买茶\n2. 洗壶\n3. 晾干")]
    [InlineData("> ⏐", "> 引的一句\n> 第二句", "> 引的一句\n> 第二句")]
    [InlineData("## ⏐", "## 水温", "## 水温")]
    [InlineData("- ⏐", "洗壶", "- 洗壶")]
    // 缩进的跟着缩进。
    [InlineData("- 茶\n  - 买茶\n  - ⏐", "- 洗壶\n- 晾干", "- 茶\n  - 买茶\n  - 洗壶\n  - 晾干")]
    [InlineData("- 茶\n  - ⏐", "洗壶\n  - 晾干", "- 茶\n  - 洗壶\n  - 晾干")]
    [InlineData("- 茶\n  - 买茶⏐", "- 洗壶\n- 晾干", "- 茶\n  - 买茶\n  - 洗壶\n  - 晾干")]
    [InlineData("- 茶\n  - 买茶⏐\n- 水\n", "- 洗壶\n  - 小的", "- 茶\n  - 买茶\n  - 洗壶\n    - 小的\n- 水\n")]
    [InlineData("> - 买茶\n> - ⏐", "- 洗壶\n- 晾干", "> - 买茶\n> - 洗壶\n> - 晾干")]
    [InlineData("- 茶\n  ⏐", "- 洗壶\n- 晾干", "- 茶\n  - 洗壶\n  - 晾干")]
    public void 续写_接得上_不多出一个空的(string text, string words, string want) => With(async it =>
    {
        foreach (var (file, newline) in new[] { ("记.md", "\n"), ("行.md", "\r\n") })
        {
            // 只有一行的，看不出是哪种换行。
            if (!text.Contains('\n') && file == "行.md") continue;
            var editor = await it.Open(file);
            PaperOf(editor).Choose(text.Replace("\n", newline).IndexOf('⏐'));
            it.Fake.Next.Enqueue(FakeModel.Says(words));
            Assert.True((await Do(it, "continue")).PutAfter());
            Assert.Equal(want.Replace("\n", newline), editor.Draft.Text);
        }
    }, ("记.md", text.Replace("⏐", "")), ("行.md", text.Replace("⏐", "").Replace("\n", "\r\n")));

    [Theory]
    [InlineData("The water is hot.⏐", "Then pour it.", "The water is hot. Then pour it.")]
    [InlineData("- 买茶\n- ⏐", "- 洗壶\n- 晾干", "- 买茶\n- 洗壶\n- 晾干")]
    [InlineData("第一句。⏐", "第二句。", "第一句。第二句。")]
    public void 放到光标处的_也接得上(string text, string words, string want) => With(async it =>
    {
        var editor = await it.Open("记.md");
        it.Fake.Next.Enqueue(FakeModel.Says(words));
        await it.Chat.Send("在吗");
        PaperOf(editor).Choose(text.IndexOf('⏐'));
        Assert.True(it.Chat.Insert(it.Last));
        Assert.Equal(want, editor.Draft.Text);
    }, ("记.md", text.Replace("⏐", "")));

    [Theory]
    [InlineData("# 春", "# 初春", "# 初春游\n\n今天去了植物园，花开了。")]
    [InlineData("植物园，", "植物园，我", "# 春游\n\n今天去了植物园，花开了。我")]
    public void 等续写的时候改了前面几个字_还放得进光标那里(string old, string now, string want) => With(async it =>
    {
        var editor = await it.Open("记.md");
        PaperOf(editor).Choose(editor.Draft.Length);
        it.Fake.Next.Enqueue(FakeModel.Says("花开了。") with { Rest = 60 });
        var work = Do(it, "continue");
        var at = editor.Draft.Text.IndexOf(old, StringComparison.Ordinal);
        editor.Swap(new Span(at, at + old.Length), now);
        var errand = await work;
        Assert.Equal((true, false), (errand.CanPut, errand.IsLost));
        Assert.True(errand.PutAfter());
        Assert.Equal(want, editor.Draft.Text);
    }, ("记.md", "# 春游\n\n今天去了植物园，"));
}
