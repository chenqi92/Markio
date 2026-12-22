using Markio.Text;
using Xunit;

namespace Markio.Tests.Text;

public class FrontTests
{
    private static FrontValue? Value(string text) => Analysis.Analyze($"---\nk: {text}\n---\n").Front?["k"];

    private static FrontValue Word(string text) => new FrontValue.Text(text);

    private static FrontValue List(params Values<string> items) => new FrontValue.List(items);

    [Fact]
    public void 各种值()
    {
        Assert.Equal(Word("茶经"), Value("茶经 # 注释"));
        Assert.Equal(Word("a#b"), Value("a#b"));
        Assert.Equal(Word("a # b"), Value("\"a # b\" # c"));
        Assert.Equal(Word("https://a.com/x#y"), Value("https://a.com/x#y"));
        Assert.Equal(new FrontValue.Bool(true), Value("true"));
        Assert.Equal(new FrontValue.Number(3), Value("3"));
        Assert.Equal(Word("3"), Value("\"3\""));
        // 写回去会变样的不当数字。
        Assert.Equal(Word("1.10"), Value("1.10"));
        Assert.Equal(Word("2026-12-22"), Value("2026-12-22"));
        Assert.Equal(Word(""), Value(""));
        Assert.Equal(Word(""), Value("# 只有注释"));
        Assert.Equal(List("茶", "b, c", "d", "#e"), Value("[茶, \"b, c\", 'd', #e]"));
        Assert.Equal(List(), Value("[]"));
        Assert.Equal(List("a", "b"), Value("[a,\n  b]"));
    }

    [Fact]
    public void 多行的写法()
    {
        Assert.Equal(List("茶", "水: 泉", "b"), Value("\n  - 茶\n  - \"水: 泉\" # x\n  - 'b'"));
        // 和键对齐的列表也算。
        Assert.Equal(List("茶", "#水"), Value("\n- 茶\n- #水"));
        Assert.Equal(Word("第一行\n  缩进\n\n第二行"), Value("|\n  第一行\n    缩进\n\n  第二行"));
        Assert.Equal(Word("one two\nthree"), Value(">-\n  one\n  two\n\n  three"));
        Assert.Equal(Word("one two"), Value("one\n  two"));
    }

    [Theory]
    [InlineData("{a: 1}"), InlineData("&x 1"), InlineData("*x"), InlineData("!!str 1"), InlineData("[a, [b]]"), InlineData("[a: b]")]
    [InlineData("\"没写完"), InlineData("[没写完"), InlineData("\"a\" b")]
    public void 看不懂的原样留着(string raw) => Assert.Equal(new FrontValue.Raw(raw), Value(raw));

    [Fact]
    public void 嵌套的连着缩进一起留着()
    {
        Assert.Equal(new FrontValue.Raw("  name: 陆羽\n  born: 733"), Value("\n  name: 陆羽\n  born: 733"));
        Assert.Equal(new FrontValue.Raw("  - name: x\n    age: 1"), Value("\n  - name: x\n    age: 1"));
    }

    [Fact]
    public void 位置切出来正好()
    {
        const string text = "---\r\ntitle: \"茶经\"  # 注\r\ntags: [茶, 'b']\r\nempty:\r\nlist:\r\n  - x\r\n\r\n# 注释\r\nlast: 1\r\n---\r\n正文";
        var front = Analysis.Analyze(text).Front!;
        Assert.Equal(["title: \"茶经\"", "tags: [茶, 'b']", "empty:", "list:\r\n  - x", "last: 1"], front.Fields.Select(it => text.Cut(it.Range)));
        Assert.StartsWith("---\r\n", text.Cut(front.Range), StringComparison.Ordinal);
        Assert.EndsWith("\r\n---", text.Cut(front.Range), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(""), InlineData("正文"), InlineData("---"), InlineData("---\ntitle: x"), InlineData("---\n一段话\n---\n"), InlineData(" ---\na: 1\n---")]
    [InlineData("----\na: 1\n----"), InlineData("a\n---\nb: 1\n---")]
    public void 不是属性的当正文(string text) => Assert.Null(Analysis.Analyze(text).Front);

    [Fact]
    public void 边角情况()
    {
        Assert.Empty(Analysis.Analyze("---\n---").Front!.Fields);
        Assert.Empty(Analysis.Analyze("---\n\n# 只有注释\n--- \n正文").Front!.Fields);
        Assert.Single(Analysis.Analyze("\uFEFF---\na: 1\n---\n").Front!.Fields);
        Assert.Equal(["正文"], Analysis.Analyze("---\ra: 1\r---\r正文").Blocks.Select(it => it.Text));
        var odd = Analysis.Analyze("---\n\"a b\": 1\n'c:d' : 2\nmy key: 3\nhttp://x\n中文：全角\n---").Front!;
        Assert.Equal(["a b", "c:d", "my key"], odd.Fields.Select(it => it.Key));
    }

    [Fact]
    public void 标签可以写成一行()
    {
        // 井号前有空格，后面是注释。
        Assert.Equal(["茶", "读书/唐代"], Tags("tags: 茶, 读书/唐代 #水"));
        Assert.Equal(["茶", "水"], Tags("Tag: \"茶、水\""));
        Assert.Equal(["茶", "读书/唐代"], Tags("tags:\n  - 茶\n  - ' #读书/唐代/ '\n  - '#'"));
        Assert.Empty(Tags("tags:"));

        static IEnumerable<string> Tags(string text) => Analysis.Analyze($"---\n{text}\n---\n").Tags.Select(it => it.Name);
    }
}
