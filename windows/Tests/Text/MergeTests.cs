using System.Diagnostics;
using Markio.Text;
using Xunit;

namespace Markio.Tests.Text;

public class MergeTests
{
    /// <summary><paramref name="want"/> 是空的就是合不上。</summary>
    private static void Merges(string? start, string mine, string theirs, string? want) => Assert.Equal(want, Merge.Text(start, mine, theirs));

    [Fact]
    public void 只有一边改过就用那一边()
    {
        Merges("a\nb\n", "a\nB\n", "a\nb\n", "a\nB\n");
        Merges("a\nb\n", "a\nb\n", "a\n", "a\n");
        Merges("", "", "", "");
        Merges("a", "", "a", "");
    }

    [Fact]
    public void 文末单独的回车后面不会多出换行()
    {
        const string start = "甲\n乙\n丙\n丁\n戊";
        Merges(start, "甲改\n乙\n丙\n丁\n戊", start + "\r", "甲改\n乙\n丙\n丁\n戊\r");
        Merges(start, start + "\r", "甲改\n乙\n丙\n丁\n戊", "甲改\n乙\n丙\n丁\n戊\r");
    }

    [Fact]
    public void 改在不同地方都留下()
    {
        Merges("一\n\n二\n\n三\n", "一改\n\n二\n\n三\n", "一\n\n二\n\n三改\n", "一改\n\n二\n\n三改\n");
        Merges("- [ ] 买茶\n- [ ] 换水\n- [ ] 记账\n", "- [x] 买茶\n- [ ] 换水\n- [ ] 记账\n", "- [ ] 买茶\n- [x] 换水\n- [ ] 记账\n", "- [x] 买茶\n- [x] 换水\n- [ ] 记账\n");
    }

    [Fact]
    public void 在同一处各自添加都留下()
    {
        Merges("a\n", "a\n本地\n", "a\n对方\n", "a\n对方\n本地\n");
        Merges("a\n", "a\n同\n本地\n", "a\n同\n", "a\n同\n本地\n");
        // 末行没有换行也不能连成一行。
        Merges("a\n", "a\n本地", "a\n对方", "a\n对方\n本地");
        Merges("a", "a\n本地", "a\n对方", "a\n对方\n本地");
        Merges("a\n", "a\n同", "a\n同\n对方\n", "a\n同\n对方");
        Merges("", "本地\n", "对方\n", "对方\n本地\n");
    }

    [Fact]
    public void 只差一个字的两行都留下()
    {
        Merges("头\n", "头\n第〔1〕段\n", "头\n第〔9〕段\n", "头\n第〔9〕段\n第〔1〕段\n");
        Merges("头\n", "头\n第〔1〕段\n", "头\n第〔12〕段\n", "头\n第〔12〕段\n第〔1〕段\n");
        // 同一处换成不同的，不能拼成别的数。
        Merges("第〔1〕段\n", "第〔2〕段\n", "第〔3〕段\n", null);
        Merges("第〔1〕段\n", "第〔12〕段\n", "第〔13〕段\n", null);
    }

    [Fact]
    public void 一边删一边改留下改过的()
    {
        Merges("a\nb\nc\n", "a\nc\n", "a\nB\nc\n", "a\nB\nc\n");
        Merges("a\nb\nc\nd\n", "a\n", "a\nb\nC\nd\n", "a\nb\nC\nd\n");
        // 插在删掉的段落中间也不丢。
        Merges("a\nb\nc\nd\n", "a\nd\n", "a\nb\n新\nc\nd\n", "a\nb\n新\nc\nd\n");
    }

    [Fact]
    public void 一边插在前面一边改这行()
    {
        Merges("a\nb\n", "a\nB\n", "a\n新\nb\n", "a\n新\nB\n");
        Merges("a\nb\n", "a\n新\nb\n", "a\nB\n", "a\n新\nB\n");
        Merges("a\nb\n", "a\nB\n", "a\nb\n新\n", "a\nB\n新\n");
        Merges("a\nb\n", "新\na\nb\n", "b\n", "新\nb\n");
    }

    [Fact]
    public void 同一行改了不同的词逐词合()
    {
        Merges("先烧水。再洗杯。最后投茶。\n", "先烧水到九十度。再洗杯。最后投茶。\n", "先烧水。再洗杯。最后投三克茶。\n", "先烧水到九十度。再洗杯。最后投三克茶。\n");
        Merges("the quick brown fox\n", "the slow brown fox\n", "the quick brown dog\n", "the slow brown dog\n");
    }

    [Fact]
    public void 同一处改得不一样合不上()
    {
        Merges("头\n茶很好\n尾\n", "头\n茶很香\n尾\n", "头\n茶很苦\n尾\n加\n", null);
        // 接在同一个地方，先后说不清。
        Merges("今天\n", "今天喝茶\n", "今天修灯\n", null);
        // 改掉一大半的不逐词拼。
        Merges("今天天气很好\n", "昨天下了雨\n", "今天心情很好\n", null);
    }

    [Fact]
    public void 换行符跟着改过的那一边()
    {
        Merges("a\r\nb\r\nc\r\n", "A\r\nb\r\nc\r\n", "a\nb\nC\n", "A\nb\nC\n");
        Merges("a\nb\nc\n", "A\r\nb\r\nc\r\n", "a\nb\nC\n", "A\r\nb\r\nC\r\n");
    }

    [Fact]
    public void 属性里同一个键加了两遍就不硬合()
    {
        const string start = "---\ntitle: 茶\n---\n正文\n", mine = "---\ntitle: 茶\ntags: [泡法]\n---\n正文\n";
        Merges(start, mine, "---\ntitle: 茶\ntags: [产地]\n---\n正文\n", null);
        Merges(start, mine, "---\ntitle: 茶\nslug: tea\n---\n正文\n", "---\ntitle: 茶\nslug: tea\ntags: [泡法]\n---\n正文\n");
        Merges("正文\n", "---\ntitle: 茶\n---\n正文\n", "---\nslug: tea\n---\n正文\n", "---\nslug: tea\ntitle: 茶\n---\n正文\n");
    }

    [Fact]
    public void 各自新建的过半相同才合()
    {
        const string template = "# 12 月 22 日\n\n## 今天\n\n## 想到的\n\n";
        var phone = template.Replace("## 今天\n", "## 今天\n- 取快递\n", StringComparison.Ordinal);
        var laptop = template.Replace("## 想到的\n", "## 想到的\n- 封面换成线装\n", StringComparison.Ordinal);
        Merges(null, phone, laptop, "# 12 月 22 日\n\n## 今天\n- 取快递\n\n## 想到的\n- 封面换成线装\n\n");
        // 正好一半不算过半。
        Merges(null, "# 茶\n水温\n", "# 茶\n产地\n", null);
        Merges(null, "# 茶\n水温\n", "# 路由\n旁路由\n", null);
        Merges(null, "", "写了\n", "写了\n");
        Merges(null, "写了\n", "\n", "写了\n");
    }

    [Fact]
    public void 很长的一篇也合得快()
    {
        string[] start = [.. Enumerable.Range(0, 20_000).Select(it => $"第 {it} 行，随便写点什么")];
        var mine = start.Select((line, at) => at % 40 == 0 ? line + "，自己改的" : line);
        var theirs = start.Select((line, at) => at % 40 == 20 ? line + "，对方改的" : line);
        var clock = Stopwatch.StartNew();
        var text = Merge.Text(string.Join('\n', start), string.Join('\n', mine), string.Join('\n', theirs))!;
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), clock.Elapsed.ToString());
        Assert.Equal((500, 500), (text.AsSpan().Count("自己改的"), text.AsSpan().Count("对方改的")));
    }
}
