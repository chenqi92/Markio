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

    /// 一层套一层的各种写法：开头、最里面、结尾。
    static let nests: [(open: String, inside: String, close: String)] = [
        (#"\left("#, "x", #"\right)"#), (#"\left( a + "#, "x", #" - b \right)"#), (#"\left\{ a + \left["#, "x", #"\right] \middle| b \right\}"#), ("{", "x", "}"), ("x^{", "2", "}"), ("x_{", "1", "}"),
        (#"\frac{1}{"#, "x", "}"), (#"\sqrt{"#, "x", "}"), (#"\sqrt["#, "3", "]{x}"), (#"\hat"#, " x", ""), (#"\displaystyle "#, "x", ""), (#"{\bf "#, "x", "}"),
        (#"\begin{pmatrix} 1 & "#, "x", #"\end{pmatrix}"#), (#"\substack{"#, "x", "}"), (#"\overset{"#, "x", "}{y}"), (#"\xrightarrow["#, "x", "]{y}"),
        (#"\underbrace{"#, "x", "}_{n}"), (#"{a \over "#, "x", "}"), (#"\boxed{"#, "x", "}"), (#"\mathbf{"#, "x", "}"), (#"\mathop{"#, "x", "}"),
    ]

    private static func nested(_ one: (open: String, inside: String, close: String), _ count: Int) -> String {
        String(repeating: one.open, count: count) + one.inside + String(repeating: one.close, count: count)
    }

    /// 平常写得到的深浅都排得出来，再深就照原文放着，不能把线程的栈用完。
    @Test func 一层套一层() {
        for one in Self.nests {
            #expect(Formula(Self.nested(one, 12)) != nil, "十二层 \(one.open)")
            #expect(Formula(Self.nested(one, 500)) == nil, "五百层 \(one.open)")
            #expect(Formula(String(repeating: one.open, count: 500)) == nil, "没收尾 \(one.open)")
        }
        // 只收了一半的、写到一半的。
        #expect(Formula(#"\left( \left( x \right)"#) == nil)
        #expect(Formula(#"\left( x \right"#) == nil)
        #expect(Formula(#"\left"#) == nil)
        #expect(Formula(#"\left( x \right) + \left( y"#) == nil)
        #expect(Formula(#"\left( x \middle"#) == nil)
        // 一个挨一个的不算套着。
        #expect(Formula(String(repeating: #"\left( x \right) + "#, count: 200) + "y") != nil)
    }

    /// 别的线程只有 512 KB 的栈，没优化过的也要够用，还得给调用它的留一半。写成网页在主线程，宽一些。
    @Test func 再深也用不了多少栈() {
        for one in Self.nests {
            for count in [MathParser.deepest / 4, MathParser.deepest / 2 - 1, MathParser.deepest - 1, 500] {
                for source in [Self.nested(one, count), String(repeating: one.open, count: count)] {
                    let reading = Self.stack { _ = Formula(source) }
                    #expect(reading < 256 << 10, "\(one.open) 套 \(count) 层，读用了 \(reading >> 10) KB")
                    guard let formula = Formula(source) else { continue }
                    let writing = Self.stack { _ = formula.web(source, isDisplay: true) }
                    #expect(writing < 512 << 10, "\(one.open) 套 \(count) 层，写用了 \(writing >> 10) KB")
                }
            }
        }
    }

    /// 在一条自己备好栈的线程里做，数一数用到了多深。
    private static func stack(_ work: @escaping () -> Void) -> Int {
        let size = 8 << 20, room = UnsafeMutableRawPointer.allocate(byteCount: size, alignment: 1 << 16)
        defer { room.deallocate() }
        room.initializeMemory(as: UInt8.self, repeating: 0xA5, count: size)
        var settings = pthread_attr_t()
        pthread_attr_init(&settings)
        pthread_attr_setstack(&settings, room, size)
        defer { pthread_attr_destroy(&settings) }
        final class Job { let work: () -> Void; init(_ work: @escaping () -> Void) { self.work = work } }
        let job = Unmanaged.passRetained(Job(work)).toOpaque()
        #if canImport(Darwin)
        var thread: pthread_t?
        guard pthread_create(&thread, &settings, { Unmanaged<Job>.fromOpaque($0).takeRetainedValue().work(); return nil }, job) == 0, let thread else { return .max }
        #else
        var thread = pthread_t()
        guard pthread_create(&thread, &settings, { Unmanaged<Job>.fromOpaque($0!).takeRetainedValue().work(); return nil }, job) == 0 else { return .max }
        #endif
        pthread_join(thread, nil)
        var clean = 0
        while clean < size, room.load(fromByteOffset: clean, as: UInt8.self) == 0xA5 { clean += 1 }
        return size - clean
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
