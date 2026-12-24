using System.Diagnostics;
using System.Xml.Linq;
using Markio.Formulas;
using Xunit;
using static Markio.Formulas.MathNode;

namespace Markio.Tests.Formulas;

public class FormulaTests
{
    /// <summary>常见的写法，和服务端、别的几端用的是同一份。</summary>
    internal static readonly string[] Samples =
    [
        """E = mc^2""",
        """x = \frac{-b \pm \sqrt{b^2 - 4ac}}{2a}""",
        """\sum_{i=1}^{n} i = \frac{n(n+1)}{2}""",
        """\int_0^\infty e^{-x^2}\,dx = \frac{\sqrt{\pi}}{2}""",
        """T(t) = T_{\text{室}} + (T_0 - T_{\text{室}})\,e^{-kt}, \qquad t = \frac{1}{k}\ln\frac{T_0 - T_{\text{室}}}{T - T_{\text{室}}}""",
        """\lim_{x \to 0} \frac{\sin x}{x} = 1""",
        """\left( \frac{a}{b} \right)^{n}""",
        """f'(x) = \lim_{h\to0}\frac{f(x+h)-f(x)}{h}""",
        """f''_{xy}(x)""",
        """A = \begin{pmatrix} a & b \\ c & d \end{pmatrix}""",
        """f(x) = \begin{cases} x^2 & x \ge 0 \\ -x & \text{其他情况} \end{cases}""",
        """\begin{aligned} a &= b + c \\ &= d + e + f \end{aligned}""",
        """\begin{align*} x &= 1 & y &= 2 \\ z &= 3 & w &= 4 \end{align*}""",
        """\mathbb{R}^n \to \mathbb{C}""",
        """\mathcal{L}(\theta) = -\sum_i \log p(x_i \mid \theta)""",
        """\hat{y} = \vec{w} \cdot \vec{x} + b""",
        """\overline{AB} \parallel \overrightarrow{CD}""",
        """\underbrace{a + b + \cdots + z}_{26\text{ 个}}""",
        """\binom{n}{k} = \frac{n!}{k!(n-k)!}""",
        """\nabla \times \mathbf{E} = -\frac{\partial \mathbf{B}}{\partial t}""",
        """\oint_{\partial S} \mathbf{B} \cdot d\boldsymbol{\ell} = \mu_0 I""",
        """a \not= b, \; a \notin S, \; \{x \mid x > 0\}""",
        """\operatorname*{arg\,max}_{x} f(x)""",
        """x \equiv 1 \pmod{7}""",
        """\sqrt[3]{x+y}""",
        """\left. \frac{df}{dx} \right|_{x=0}""",
        """\Bigl( \sum_i x_i \Bigr)""",
        """A \xrightarrow[\text{加热}]{\text{催化剂}} B""",
        """|x| \le \|v\|""",
        """e^{i\pi} + 1 = 0 \tag{1}""",
        """a \over b""",
        """{n \choose k}""",
        """\prod_{\substack{p \le n \\ p \text{ 素数}}} p""",
        """3.14 \times 10^{-5}""",
        """\bf x + y""",
        """水温 = 85""",
        """\begin{array}{l|c} a & b \\ \hline c & d \end{array}""",
        """\boxed{x = 1}""",
        """\displaystyle \sum_{i} x_i""",
        """x_1^2 + x_2^{2}""",
        """α + β \leq γ""",
        """\det A = \begin{vmatrix} a & b \\ c & d \end{vmatrix}""",
        """\left\{ x \,\middle|\, x > 0 \right\}""",
        """2\sin^2\theta + \cos 2\theta = 1""",
        """\lfloor x \rfloor""",
        """H_2O""",
        """^{14}_{6}\mathrm{C}""",
        """\text{若 $x>0$ 则}""",
    ];

    public static TheoryData<string> Common => [.. Samples, "a % 注释\n+ b"];

    [Theory]
    [MemberData(nameof(Common))]
    public void 常见的都认得(string source) => Assert.NotNull(Formula.Of(source));

    public static TheoryData<string> Broken =>
    [
        """\unknowncommand x""", """\frac{a}""", "{a", "a}", """\left( x""", """\begin{pmatrix} a""", """\begin{a}x\end{b}""", "x_1_2", "a $ b", "\\", "#", "", "  ",
        new('{', 5000), new('x', MathParser.Most + 1), """\left( \left( x \right)""", """\left( x \right""", """\left""", """\left( x \right) + \left( y""", """\left( x \middle""",
    ];

    [Theory]
    [MemberData(nameof(Broken))]
    public void 看不懂就不认(string source) => Assert.Null(Formula.Of(source));

    /// <summary>落单的半个字认不认都行，不能出错。</summary>
    [Fact]
    public void 半个字也不出错()
    {
        foreach (var half in (char[])['\ud835', '\udc65']) _ = Formula.Of($"x + {half}");
    }

    private static Sign Letter(string it) => new(it, MathRole.Ordinary);

    [Fact]
    public void 语法树()
    {
        Assert.Equal(new Scripts(Letter("𝑥"), null, Letter("2"), false), Formula.Of("x^2")!.Root);
        Assert.Equal(new Fraction(Letter("𝑎"), Letter("2"), true, null), Formula.Of("""\frac{a}{2}""")!.Root);
        Assert.Equal(new Scripts(new Sign("∑", MathRole.Large), Letter("𝑖"), null, true), Formula.Of("""\sum_i""")!.Root);
        Assert.Equal(new Scripts(new Sign("∫", MathRole.Large), Letter("0"), null, false), Formula.Of("""\int_0""")!.Root);
        Assert.Equal(new Row([Letter("ℝ"), new Words("茶水", MathVoice.Plain)]), Formula.Of("""\mathbb{R} 茶水""")!.Root);
        Assert.Equal(new Scripts(Letter("𝑓"), null, Letter("′′"), false), Formula.Of("f''")!.Root);
        Assert.Equal("3", Formula.Of("""x \tag{3}""")!.Tag);
    }

    /// <summary>一层套一层的各种写法：开头、最里面、结尾。</summary>
    private static readonly (string Open, string Inside, string Close)[] nests =
    [
        ("""\left(""", "x", """\right)"""), ("""\left( a + """, "x", """ - b \right)"""), ("""\left\{ a + \left[""", "x", """\right] \middle| b \right\}"""), ("{", "x", "}"), ("x^{", "2", "}"), ("x_{", "1", "}"),
        ("""\frac{1}{""", "x", "}"), ("""\sqrt{""", "x", "}"), ("""\sqrt[""", "3", "]{x}"), ("""\hat""", " x", ""), ("""\displaystyle """, "x", ""), ("""{\bf """, "x", "}"),
        ("""\begin{pmatrix} 1 & """, "x", """\end{pmatrix}"""), ("""\substack{""", "x", "}"), ("""\overset{""", "x", "}{y}"), ("""\xrightarrow[""", "x", "]{y}"),
        ("""\underbrace{""", "x", "}_{n}"), ("""{a \over """, "x", "}"), ("""\boxed{""", "x", "}"), ("""\mathbf{""", "x", "}"), ("""\mathop{""", "x", "}"),
    ];

    private static string Nested((string Open, string Inside, string Close) one, int count) => string.Concat(Enumerable.Repeat(one.Open, count)) + one.Inside + string.Concat(Enumerable.Repeat(one.Close, count));

    /// <summary>平常写得到的深浅都排得出来，再深就照原文放着，不能把线程的栈用完。</summary>
    [Fact]
    public void 一层套一层()
    {
        // 栈放得很小，真往里钻就会垮掉。
        Exception? failure = null;
        var small = new Thread(() =>
        {
            try
            {
                foreach (var one in nests)
                {
                    Assert.True(Formula.Of(Nested(one, 12)) is not null, $"十二层 {one.Open}");
                    foreach (var count in (int[])[MathParser.Deepest / 2 - 1, MathParser.Deepest - 1, 500])
                    {
                        if (Formula.Of(Nested(one, count)) is { } formula)
                        {
                            Assert.True(count < 500, $"{count} 层 {one.Open}");
                            WebMath.Of(formula, "", true);
                            Assert.Equal(formula, Formula.Of(Nested(one, count)));
                        }
                        // 没收尾的，多半认不得；认得的也不能太深。
                        var open = Formula.Of(string.Concat(Enumerable.Repeat(one.Open, count)));
                        Assert.True(open is null || count < 500, $"没收尾 {count} 层 {one.Open}");
                    }
                }
            }
            catch (Exception error)
            {
                failure = error;
            }
        }, 256 << 10);
        small.Start();
        small.Join();
        Assert.Null(failure);
        // 一个挨一个的不算套着。
        Assert.NotNull(Formula.Of(string.Concat(Enumerable.Repeat("""\left( x \right) + """, 200)) + "y"));
    }

    /// <summary>嵌得再深、写得再乱，也要很快有个结果。</summary>
    [Fact]
    public void 重复很多遍也不慢()
    {
        foreach (var one in (string[])["""\frac{a}{""", "x^{", """\left(""", """\sqrt{""", "a_b ", "& ", """\\ """, "'", """\text{a}""", """\hat """, """{a \over """, """\text{$""", """\begin{matrix}"""])
        {
            var watch = Stopwatch.StartNew();
            _ = Formula.Of(string.Concat(Enumerable.Repeat(one, MathParser.Most / one.Length)));
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"{one} 用了 {watch.Elapsed}");
        }
    }

    [Fact]
    public void 写成网页的标签都配对_原文带在注解里()
    {
        foreach (var source in Samples)
        {
            var math = XElement.Parse(WebMath.Of(Formula.Of(source)!, source, isDisplay: true));
            Assert.Equal(source, math.Descendants("annotation").Single().Value);
        }
        var plain = WebMath.Of(Formula.Of("a < b")!, "a < b", isDisplay: false);
        Assert.DoesNotContain("display=", plain);
        Assert.Contains("&lt;", plain);
        Assert.Contains("<msup>", WebMath.Of(Formula.Of("x^2")!, "x^2", false));
        // 负号挨着后面的字，减号两边空开。
        Assert.Contains("""<mi mathvariant="normal">−</mi>""", WebMath.Of(Formula.Of("-x")!, "-x", false));
        Assert.Contains("""stretchy="false">−</mo>""", WebMath.Of(Formula.Of("a-x")!, "a-x", false));
    }
}
