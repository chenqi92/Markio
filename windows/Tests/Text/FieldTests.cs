using Markio.Text;
using Xunit;

namespace Markio.Tests.Text;

public class FieldTests
{
    private static string Set(string text, string key, FrontValue value) => Edits.Apply(Edits.SetField(key, value, text), text);

    private static string Remove(string text, string key) => Edits.Apply(Edits.RemoveField(key, text), text);

    private static FrontValue Word(string text) => new FrontValue.Text(text);

    private static FrontValue List(params Values<string> items) => new FrontValue.List(items);

    private static string With(string text, string old, string now) => text.Replace(old, now, StringComparison.Ordinal);

    [Fact]
    public void 没有属性时在最前面加()
    {
        Assert.Equal("---\ntitle: 茶经\n---\n# 茶\n", Set("# 茶\n", "title", Word("茶经")));
        Assert.Equal("---\r\na: true\r\n---\r\n# 茶\r\n正文", Set("# 茶\r\n正文", "a", new FrontValue.Bool(true)));
        Assert.Equal("\uFEFF---\na: 1.5\n---\n正文", Set("\uFEFF正文", "a", new FrontValue.Number(1.5)));
        Assert.Equal("---\ntags: [茶, \"a, b\"]\n---\n", Set("", "tags", List("茶", "a, b")));
    }

    [Fact]
    public void 加了再删回到原样()
    {
        foreach (var text in (string[])["# 茶\n", "", "a\r\nb", "\uFEFF正文", "---\n正文\n---\n", "---\nx: 1 # 注\n---\n正文", "---\n---\n正文"])
        {
            foreach (var value in (FrontValue[])[Word("茶: 经"), List("a", "b"), List(), new FrontValue.Bool(false), Word("")])
            {
                Assert.Equal(text == "---\n---\n正文" ? "正文" : text, Remove(Set(text, "新加", value), "新加"));
            }
        }
    }

    [Fact]
    public void 只换值_引号和注释都留着()
    {
        const string text = "---\ntitle:  \"旧\"   # 注释\nauthor: '陆羽'\nyear: 760\n---\n正文";
        Assert.Equal(With(text, "\"旧\"", "\"新 \\\"名\\\"\""), Set(text, "title", Word("新 \"名\"")));
        Assert.Equal(With(text, "'陆羽'", "'it''s'"), Set(text, "author", Word("it's")));
        // 文字要加引号，否则又读成数字。
        Assert.Equal(With(text, "760", "\"760\""), Set(text, "year", Word("760")));
        Assert.Equal(With(text, "760", "761"), Set(text, "year", new FrontValue.Number(761)));
        Assert.Equal(text, Set(text, "year", new FrontValue.Number(760)));
    }

    [Fact]
    public void 值的种类可以变()
    {
        const string text = "---\r\na: x\r\nb:\r\n  - 1\r\n  - 2\r\nc:\r\n---\r\n";
        // 照着别的列表写。
        Assert.Equal(With(text, "a: x", "a:\r\n  - x\r\n  - z"), Set(text, "a", List("x", "z")));
        Assert.Equal("---\r\na: x\r\nb: 茶\r\nc:\r\n---\r\n", Set(text, "b", Word("茶")));
        Assert.Equal("---\r\na: x\r\nb: []\r\nc:\r\n---\r\n", Set(text, "b", List()));
        Assert.Equal(With(text, "c:", "c: 茶"), Set(text, "c", Word("茶")));
        Assert.Equal(With(text, "a: x", "a:"), Set(text, "a", Word("")));
        Assert.Equal("---\na: z\nb: 1\n---\n", Set("---\na: |\n  x\n  y\nb: 1\n---\n", "a", Word("z")));
    }

    [Fact]
    public void 每项一行的列表只动变了的那几行()
    {
        const string text = "---\ntags:\n  - \"茶\"  # 头\n  - \"水\"\n  - \"火\"\nx: 1\n---\n", head = "---\ntags:\n  - \"茶\"  # 头\n";
        Assert.Equal(With(text, "\"火\"", "\"火\"\n  - \"土\""), Tags("茶", "水", "火", "土"));
        Assert.Equal(With(text, "# 头", "# 头\n  - \"金\""), Tags("茶", "金", "水", "火"));
        Assert.Equal(With(text, "- \"茶\"", "- \"土\"\n  - \"茶\""), Tags("土", "茶", "水", "火"));
        Assert.Equal(head + "  - \"火\"\nx: 1\n---\n", Tags("茶", "火"));
        Assert.Equal(head + "  - \"水\"\nx: 1\n---\n", Tags("茶", "水"));
        Assert.Equal("---\ntags:\n  - \"水\"\n  - \"火\"\nx: 1\n---\n", Tags("水", "火"));
        Assert.Equal(With(text, "水", "金"), Tags("茶", "金", "火"));

        static string Tags(params Values<string> items) => Set(text, "tags", List(items));
    }

    [Fact]
    public void 写在一行的列表()
    {
        Assert.Equal("---\ntags: [ 茶,'水', 火 ]\n---\n", Tags("茶", "水", "火"));
        Assert.Equal("---\ntags: [ 火, 茶,'水' ]\n---\n", Tags("火", "茶", "水"));
        Assert.Equal("---\ntags: [ 茶 ]\n---\n", Tags("茶"));
        Assert.Equal("---\ntags: [ '水' ]\n---\n", Tags("水"));
        Assert.Equal("---\ntags: [ a, b, c ]\n---\n", Tags("a", "b", "c"));
        Assert.Equal("---\ntags: []\n---\n", Tags());
        Assert.Equal("---\ntags: [a]\n---\n", Set("---\ntags: []\n---\n", "tags", List("a")));

        static string Tags(params Values<string> items) => Set("---\ntags: [ 茶,'水' ]\n---\n", "tags", List(items));
    }

    [Fact]
    public void 删字段()
    {
        const string text = "---\n# 说明\na: 1\nlist:\n  - x\n\nb: 2  # 注\n---\n正文";
        Assert.Equal("---\n# 说明\na: 1\n\nb: 2  # 注\n---\n正文", Remove(text, "list"));
        Assert.Equal("---\n# 说明\na: 1\nlist:\n  - x\n\n---\n正文", Remove(text, "b"));
        Assert.Equal(text, Remove(text, "没有"));
        Assert.Equal("正文", Remove("---\na: 1\n---\n正文", "a"));
        // 注释还在，整块就留着。
        Assert.Equal("---\n# 说明\n---\n正文", Remove("---\n# 说明\na: 1\n---\n正文", "a"));
        // 重复的一起删。
        Assert.Equal("---\nb: 2\n---\n", Remove("---\na: 1\nb: 2\na: 3\n---\n", "a"));
        Assert.Equal("---\n---\n---\nb: 2\n---\n", Remove("---\na: 1\n---\n---\nb: 2\n---\n", "a"));
    }

    [Fact]
    public void 看不懂的值原样搬()
    {
        var nested = new FrontValue.Raw("  name: 陆羽\n  born: 733");
        const string text = "---\na: 1\nz: 2\n---\n";
        var changed = Set(text, "a", nested);
        Assert.Equal("---\na:\n  name: 陆羽\n  born: 733\nz: 2\n---\n", changed);
        Assert.Empty(Edits.SetField("a", nested, changed));
        Assert.Equal("---\na: {x: 1}\nz: 2\n---\n", Set(text, "a", new FrontValue.Raw("{x: 1}")));
    }

    [Fact]
    public void 写不进去的要报错()
    {
        const string text = "---\na: 1\nz: 2\n---\n正文";
        foreach (var value in (FrontValue[])[
            new FrontValue.Raw("1\n---\n"), new FrontValue.Raw("[a\nz: 3"), new FrontValue.Raw("茶"), new FrontValue.Number(double.NaN), new FrontValue.Number(double.PositiveInfinity),
        ]) Refuses("a", value);
        foreach (var key in (string[])["", " ", "a\nb"]) Refuses(key, Word("x"));
        Assert.Equal("---\na: 1\nz: 2\n\"a: b\": x\n---\n正文", Set(text, "a: b", Word("x")));

        static void Refuses(string key, FrontValue value) =>
            Assert.Equal(EditFailure.Invalid, Assert.Throws<EditException>(() => Edits.SetField(key, value, text)).Failure);
    }

    [Theory]
    [InlineData("a\nb"), InlineData("a: b"), InlineData("#x"), InlineData(" x "), InlineData("'\"\\"), InlineData("true"), InlineData("---"), InlineData("- x")]
    [InlineData("\u0001"), InlineData("null"), InlineData("𠮷"), InlineData("a\r\nb"), InlineData("\u2028"), InlineData("yes"), InlineData("1e3"), InlineData("0x1F"), InlineData(".inf")]
    public void 带换行和怪字符的文字也读得回来(string value)
    {
        foreach (var text in (string[])["", "---\nk: x\n---\n", "---\nk: \"x\"\n---\n", "---\nk: 'x'\n---\n"])
        {
            Assert.Equal(Word(value), Analysis.Analyze(Set(text, "k", Word(value))).Front!["k"]);
        }
    }

    [Theory]
    [InlineData(3, "3"), InlineData(-0.5, "-0.5"), InlineData(0.1, "0.1"), InlineData(1e15, "1000000000000000"), InlineData(1e21, "1000000000000000000000")]
    [InlineData(1e-7, "0.0000001"), InlineData(123456789.125, "123456789.125")]
    public void 数字不用科学记数法(double value, string want) => Assert.Equal($"---\nk: {want}\n---\n", Set("", "k", new FrontValue.Number(value)));
}
