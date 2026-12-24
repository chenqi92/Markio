package com.welape.markio.math

import com.welape.markio.math.MathNode.Fraction
import com.welape.markio.math.MathNode.Row
import com.welape.markio.math.MathNode.Scripts
import com.welape.markio.math.MathNode.Sign
import com.welape.markio.math.MathNode.Words
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertNotNull
import kotlin.test.assertNull

class FormulaTest {
    @Test fun `常见的都认得`() { for (source in SAMPLES + "a % 注释\n+ b") assertNotNull(Formula.of(source), source) }

    @Test fun `看不懂就不认`() {
        val broken = listOf(
            """\unknowncommand x""", """\frac{a}""", "{a", "a}", """\left( x""", """\begin{pmatrix} a""", """\begin{a}x\end{b}""", "x_1_2", "a $ b", "\\", "#", "", "  ",
            "{".repeat(5000), "x".repeat(MathParser.MOST + 1), """\left( \left( x \right)""", """\left( x \right""", """\left""", """\left( x \right) + \left( y""", """\left( x \middle""",
        )
        for (source in broken) assertNull(Formula.of(source), source.take(40))
    }

    @Test fun `半个字也不出错`() { for (half in listOf('\ud835', '\udc65')) Formula.of("x + $half") }

    private fun letter(it: String) = Sign(it, MathRole.ORDINARY)
    private fun root(source: String) = Formula.of(source)!!.root

    @Test fun `语法树`() {
        assertEquals(Scripts(letter("𝑥"), null, letter("2"), false), root("x^2"))
        assertEquals(Fraction(letter("𝑎"), letter("2"), true, null), root("""\frac{a}{2}"""))
        assertEquals(Scripts(Sign("∑", MathRole.LARGE), letter("𝑖"), null, true), root("""\sum_i"""))
        assertEquals(Scripts(Sign("∫", MathRole.LARGE), letter("0"), null, false), root("""\int_0"""))
        assertEquals(Row(listOf(letter("ℝ"), Words("茶水", MathVoice.PLAIN))), root("""\mathbb{R} 茶水"""))
        assertEquals(Scripts(letter("𝑓"), null, letter("′′"), false), root("f''"))
        assertEquals("3", Formula.of("""x \tag{3}""")!!.tag)
    }

    /** 一层套一层的各种写法：开头、最里面、结尾。 */
    private val nests = listOf(
        Triple("""\left(""", "x", """\right)"""), Triple("""\left( a + """, "x", """ - b \right)"""), Triple("""\left\{ a + \left[""", "x", """\right] \middle| b \right\}"""), Triple("{", "x", "}"),
        Triple("x^{", "2", "}"), Triple("x_{", "1", "}"), Triple("""\frac{1}{""", "x", "}"), Triple("""\sqrt{""", "x", "}"), Triple("""\sqrt[""", "3", "]{x}"), Triple("""\hat""", " x", ""),
        Triple("""\displaystyle """, "x", ""), Triple("""{\bf """, "x", "}"), Triple("""\begin{pmatrix} 1 & """, "x", """\end{pmatrix}"""), Triple("""\substack{""", "x", "}"),
        Triple("""\overset{""", "x", "}{y}"), Triple("""\xrightarrow[""", "x", "]{y}"), Triple("""\underbrace{""", "x", "}_{n}"), Triple("""{a \over """, "x", "}"), Triple("""\boxed{""", "x", "}"),
        Triple("""\mathbf{""", "x", "}"), Triple("""\mathop{""", "x", "}"), Triple("""\left(\frac{\left[""", "x", """\right]}{\left(y\right)}\right)"""),
    )

    /** 平常写得到的深浅都排得出来，再深就照原文放着，不能把线程的栈用完。 */
    @Test fun `一层套一层`() {
        var failure: Throwable? = null
        // 栈放得很小，真往里钻就会垮掉。
        val small = Thread(null, {
            try {
                for ((open, inside, close) in nests) {
                    fun nested(count: Int) = open.repeat(count) + inside + close.repeat(count)
                    for (count in listOf(1, 3, 7)) MathLayout(20.0) { text, _, size -> text.length * size }.picture(assertNotNull(Formula.of(nested(count)), nested(count)), true)
                    for (count in listOf(60, 400, 1000)) assertNull(Formula.of(nested(count)), "$open $count")
                    // 只有开头的、少了几个结尾的，也一样。
                    for (count in listOf(5, 2000)) if (close.isNotEmpty()) assertNull(Formula.of(open.repeat(count) + inside), open)
                }
            } catch (error: Throwable) {
                failure = error
            }
        }, "小", 512 * 1024)
        small.start()
        small.join()
        failure?.let { throw it }
    }

    companion object {
        val SAMPLES = listOf(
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
            """\text{若 ${'$'}x>0${'$'} 则}""",
        )
    }
}
