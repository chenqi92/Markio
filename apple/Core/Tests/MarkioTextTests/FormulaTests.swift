import Foundation
import Testing
@testable import MarkioText

@Suite struct FormulaTests {
    /// 常见的写法，和服务端用的是同一份。
    static let samples = [
        #"E = mc^2"#,
        #"x = \frac{-b \pm \sqrt{b^2 - 4ac}}{2a}"#,
        #"\sum_{i=1}^{n} i = \frac{n(n+1)}{2}"#,
        #"\int_0^\infty e^{-x^2}\,dx = \frac{\sqrt{\pi}}{2}"#,
        #"T(t) = T_{\text{室}} + (T_0 - T_{\text{室}})\,e^{-kt}, \qquad t = \frac{1}{k}\ln\frac{T_0 - T_{\text{室}}}{T - T_{\text{室}}}"#,
        #"\lim_{x \to 0} \frac{\sin x}{x} = 1"#,
        #"\left( \frac{a}{b} \right)^{n}"#,
        #"f'(x) = \lim_{h\to0}\frac{f(x+h)-f(x)}{h}"#,
        #"f''_{xy}(x)"#,
        #"A = \begin{pmatrix} a & b \\ c & d \end{pmatrix}"#,
        #"f(x) = \begin{cases} x^2 & x \ge 0 \\ -x & \text{其他情况} \end{cases}"#,
        #"\begin{aligned} a &= b + c \\ &= d + e + f \end{aligned}"#,
        #"\begin{align*} x &= 1 & y &= 2 \\ z &= 3 & w &= 4 \end{align*}"#,
        #"\mathbb{R}^n \to \mathbb{C}"#,
        #"\mathcal{L}(\theta) = -\sum_i \log p(x_i \mid \theta)"#,
        #"\hat{y} = \vec{w} \cdot \vec{x} + b"#,
        #"\overline{AB} \parallel \overrightarrow{CD}"#,
        #"\underbrace{a + b + \cdots + z}_{26\text{ 个}}"#,
        #"\binom{n}{k} = \frac{n!}{k!(n-k)!}"#,
        #"\nabla \times \mathbf{E} = -\frac{\partial \mathbf{B}}{\partial t}"#,
        #"\oint_{\partial S} \mathbf{B} \cdot d\boldsymbol{\ell} = \mu_0 I"#,
        #"a \not= b, \; a \notin S, \; \{x \mid x > 0\}"#,
        #"\operatorname*{arg\,max}_{x} f(x)"#,
        #"x \equiv 1 \pmod{7}"#,
        #"\sqrt[3]{x+y}"#,
        #"\left. \frac{df}{dx} \right|_{x=0}"#,
        #"\Bigl( \sum_i x_i \Bigr)"#,
        #"A \xrightarrow[\text{加热}]{\text{催化剂}} B"#,
        #"|x| \le \|v\|"#,
        #"e^{i\pi} + 1 = 0 \tag{1}"#,
        #"a \over b"#,
        #"{n \choose k}"#,
        #"\prod_{\substack{p \le n \\ p \text{ 素数}}} p"#,
        #"3.14 \times 10^{-5}"#,
        #"\bf x + y"#,
        #"水温 = 85"#,
        #"\begin{array}{l|c} a & b \\ \hline c & d \end{array}"#,
        #"\boxed{x = 1}"#,
        #"\displaystyle \sum_{i} x_i"#,
        #"x_1^2 + x_2^{2}"#,
        #"α + β \leq γ"#,
        #"\det A = \begin{vmatrix} a & b \\ c & d \end{vmatrix}"#,
        #"\left\{ x \,\middle|\, x > 0 \right\}"#,
        #"2\sin^2\theta + \cos 2\theta = 1"#,
        #"\lfloor x \rfloor"#,
        #"H_2O"#,
        #"^{14}_{6}\mathrm{C}"#,
        #"\text{若 $x>0$ 则}"#,
    ]

    @Test(arguments: samples + ["a % 注释\n+ b"]) func 常见的都认得(_ source: String) { #expect(Formula(source) != nil) }

    @Test(arguments: [
        #"\unknowncommand x"#, #"\frac{a}"#, "{a", "a}", #"\left( x"#, #"\begin{pmatrix} a"#, #"\begin{a}x\end{b}"#, "x_1_2", "a $ b", "\\", "#", "", "  ",
        String(repeating: "{", count: 5000), String(repeating: "x", count: MathParser.most + 1),
    ]) func 看不懂就不认(_ source: String) { #expect(Formula(source) == nil) }

    @Test func 语法树() throws {
        #expect(try #require(Formula(#"x^2"#)).root == .scripts(.sign("𝑥", .ordinary), below: nil, above: .sign("2", .ordinary), isLimits: false))
        #expect(try #require(Formula(#"\frac{a}{2}"#)).root == .fraction(.sign("𝑎", .ordinary), .sign("2", .ordinary), hasLine: true, style: nil))
        #expect(try #require(Formula(#"\sum_i"#)).root == .scripts(.sign("∑", .large), below: .sign("𝑖", .ordinary), above: nil, isLimits: true))
        #expect(try #require(Formula(#"\int_0"#)).root == .scripts(.sign("∫", .large), below: .sign("0", .ordinary), above: nil, isLimits: false))
        #expect(try #require(Formula(#"\mathbb{R} 茶水"#)).root == .row([.sign("ℝ", .ordinary), .words("茶水", .plain)]))
        #expect(try #require(Formula(#"f''"#)).root == .scripts(.sign("𝑓", .ordinary), below: nil, above: .sign("′′", .ordinary), isLimits: false))
        #expect(try #require(Formula(#"x \tag{3}"#)).tag == "3")
    }

    /// 嵌得再深、写得再乱，也要很快有个结果。
    @Test func 重复很多遍也不慢() {
        for one in [#"\frac{a}{"#, "x^{", #"\left("#, #"\sqrt{"#, "a_b ", "& ", #"\\ "#, "'", #"\text{a}"#, #"\hat "#, #"{a \over "#, #"\text{$"#, #"\begin{matrix}"#] {
            let start = ContinuousClock.now
            _ = Formula(String(repeating: one, count: MathParser.most / one.count))
            #expect(ContinuousClock.now - start < .seconds(5), "\(one)")
        }
    }
}
