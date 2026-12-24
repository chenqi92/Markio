import AppKit
import XCTest

@testable import Markio

/// 公式、图表、代码在纸上画成什么样。设了 `MARKIO_SHOTS` 就把每一页存成图，给人看。
@MainActor
final class DrawnTests: XCTestCase {
    static let maths = #"""
        # 公式

        勾股定理 $a^2 + b^2 = c^2$，欧拉恒等式 $e^{i\pi} + 1 = 0$，求和 $\sum_{i=1}^{n} i = \frac{n(n+1)}{2}$，夹在一段长一点的话里也要折得好看，比如 $\hat{\beta} = (X^\top X)^{-1} X^\top y$ 这样。==壶越薄，$k$ 越大==，==$E = mc^2$ 也是==。

        $$
        \int_{-\infty}^{\infty} e^{-x^2} \, dx = \sqrt{\pi}
        $$

        $$
        f(x) = \begin{cases} x^2, & x \ge 0 \\ -x, & x < 0 \end{cases} \qquad \mathbf{A} = \begin{pmatrix} a_{11} & a_{12} \\ a_{21} & a_{22} \end{pmatrix} \tag{1}
        $$

        $$
        \begin{aligned}
        \nabla \cdot \mathbf{E} &= \frac{\rho}{\varepsilon_0} \\
        \nabla \times \mathbf{B} &= \mu_0 \mathbf{J} + \mu_0 \varepsilon_0 \frac{\partial \mathbf{E}}{\partial t}
        \end{aligned}
        $$

        $$\left( \sum_{k=1}^n a_k b_k \right)^2 \le \left( \sum_{k=1}^n a_k^2 \right) \left( \sum_{k=1}^n b_k^2 \right), \quad \sqrt[3]{1 + \sqrt{x + \frac{1}{y}}}, \quad \overline{AB} \cdot \vec{v} \cdot \widehat{xyz} \cdot \underbrace{a+b+c}_{\text{三项}}$$

        | 名字 | 式子 |
        | --- | --- |
        | 质能 | $E = mc^2$ |
        | 高斯 | $\frac{1}{\sigma\sqrt{2\pi}} e^{-\frac{(x-\mu)^2}{2\sigma^2}}$ |

        - 列表里的 $\lim_{x \to 0} \frac{\sin x}{x} = 1$
        > 引用里的 $\alpha \xrightarrow{f} \beta$，写错的 $\foo{x}$ 照原样。
        """#

    static let diagrams = """
        # 图表

        ```mermaid
        flowchart LR
            写[写下来] --> 存{存到哪里}
            存 -->|自己的设备| 本地[(文件夹)]
            存 -->|几台设备| 云[服务端]
            云 --> 读([别人也能看])
        ```

        ```mermaid
        sequenceDiagram
            手机->>服务端: 我改了这一篇
            服务端-->>电脑: 有新的
            Note over 电脑: 合起来
            电脑->>服务端: 两边都在
        ```

        ```mermaid
        这不是图表
        ```

        ```swift
        /// 一篇文档。
        struct Doc: Identifiable {
            let id = UUID()
            var name = "未命名"   // 标题
            func words() -> Int { name.count + 42 }
        }
        ```
        """

    func testFormulasTakeTheirRoom() async throws {
        let (window, page, editor) = try await open(Self.maths)
        try shoot(window, page, "公式")
        // 收着的公式占住自己那么宽，行也够高。
        let at = (page.string as NSString).range(of: "$a^2 + b^2").location
        let math = try XCTUnwrap(page.textStorage?.attribute(.formula, at: at, effectiveRange: nil) as? InlineMath)
        XCTAssertGreaterThan(math.width, 60)
        XCTAssertEqual(page.textStorage?.attribute(.kern, at: at, effectiveRange: nil) as? CGFloat, math.width)
        let block = (page.string as NSString).range(of: "$$\n\\int").location, look = try XCTUnwrap(editor.look(at: block))
        XCTAssertGreaterThan(look.above, 40)
        XCTAssert(look.isFolded)
        // 光标进去就露出原文，底下看得到样子。
        XCTAssert(window.makeFirstResponder(page))
        page.setSelectedRange(NSRange(location: block + 5, length: 0))
        XCTAssertEqual(editor.look(at: block)?.isFolded, false)
        XCTAssertEqual(editor.look(at: (page.string as NSString).range(of: "\\sqrt{\\pi}\n").location + 11)?.figure?.isPreview, true)
        try shoot(window, page, "公式-正在写")
        page.setSelectedRange(NSRange(location: at + 3, length: 0))
        XCTAssertNil(page.textStorage?.attribute(.formula, at: at, effectiveRange: nil))
        try shoot(window, page, "公式-行内正在写")
    }

    /// 表格、代码在全文最末尾，后面只有一个换行。
    func testLastBlockEndsWhereItEnds() async throws {
        for (skin, text) in [("ink", "前面\n\n| 甲 | 乙 |\n| --- | --- |\n| 1 | 2 |\n"), ("gear", "前面\n\n```\nlet a = 1\n```\n"), ("manuscript", "前面\n\n最后一段\n")] {
            let (window, page, _) = try await open(text, skin: skin, height: 260)
            try shoot(window, page, "末尾-\(skin)")
        }
    }

    func testDiagramsAreDrawn() async throws {
        let (window, page, editor) = try await open(Self.diagrams)
        let first = (page.string as NSString).range(of: "```mermaid").location
        for _ in 0..<200 {
            if case .diagram? = editor.look(at: first)?.figure?.sight, editor.look(at: (page.string as NSString).range(of: "这不是").location)?.isFolded == false { break }
            try await Task.sleep(for: .milliseconds(100))
        }
        guard case let .diagram(picture)? = editor.look(at: first)?.figure?.sight else { return XCTFail("没画出来") }
        XCTAssertGreaterThan(picture.size.width, 200)
        XCTAssertEqual(editor.look(at: (page.string as NSString).range(of: "这不是").location)?.isFolded, false)
        try shoot(window, page, "图表")
        let (night, dark, _) = try await open(Self.diagrams, skin: "ink", isDark: true)
        try await Task.sleep(for: .seconds(2))
        try shoot(night, dark, "图表-夜里")
    }

    /// 写在颜色块上的字，八套主题、白天夜里都看得清。
    func testWordsOnBlocksAreClear() throws {
        XCTAssertEqual(Skin.all.count, 8)
        for skin in Skin.all {
            for isDark in [false, true] {
                let look = Diagrams.look(skin, size: 17, isDark: isDark), theme = try XCTUnwrap(look["themeVariables"] as? [String: Any]), when = "\(skin.name)\(isDark ? "夜里" : "白天")"
                func tone(_ name: String) throws -> DiagramTones.Tone { .init(try XCTUnwrap(theme[name] as? String, name)) }
                // 前面是字，后面是它底下那一块，照画图的程序自己的样式表来。
                var pairs = [
                    ("taskTextColor", "taskBkgColor"), ("taskTextColor", "critBkgColor"), ("taskTextDarkColor", "activeTaskBkgColor"), ("taskTextDarkColor", "doneTaskBkgColor"), ("taskTextOutsideColor", "background"),
                    ("nodeTextColor", "mainBkg"), ("primaryTextColor", "primaryColor"), ("secondaryTextColor", "secondaryColor"), ("tertiaryTextColor", "tertiaryColor"),
                    ("noteTextColor", "noteBkgColor"), ("actorTextColor", "actorBkg"), ("labelTextColor", "labelBoxBkgColor"), ("pieLegendTextColor", "background"), ("titleColor", "background"),
                ]
                for index in 0..<12 { pairs += [("pieSectionTextColor", "pie\(index + 1)"), ("cScaleLabel\(index)", "cScale\(index)")] }
                for index in 0..<8 { pairs += [("gitBranchLabel\(index)", "git\(index)"), ("textColor", "fillType\(index)")] }
                for (words, block) in pairs {
                    let much = try tone(words).contrast(tone(block))
                    XCTAssertGreaterThanOrEqual(much, 4.5, "\(when)：\(words) 写在 \(block) 上")
                }
                let own = try XCTUnwrap(look["themeCSS"] as? String), axis = try XCTUnwrap((isDark ? skin.dark : skin.light)["ink2"])
                XCTAssert(own.contains(".eventWrapper{filter:none}") && own.contains(".lineWrapper line{stroke:\(axis)}"), own)
                XCTAssertGreaterThanOrEqual(DiagramTones.Tone(axis).contrast(try tone("background")), 3, "\(when)：时间线的轴")
                XCTAssertGreaterThanOrEqual(Set((1...12).compactMap { theme["pie\($0)"] as? String }).count, 3, "\(when)：饼图几块分不开")
                XCTAssertEqual(Set(["taskBkgColor", "activeTaskBkgColor", "doneTaskBkgColor"].compactMap { theme[$0] as? String }).count, 3, "\(when)：没做、做着、做完分不开")
            }
        }
        XCTAssertEqual(DiagramTones.Tone("#000000").contrast(.init("#ffffff")), 21, accuracy: 0.01)
        XCTAssertEqual(DiagramTones.Tone("#777777").contrast(.init("#ffffff")), 4.48, accuracy: 0.01)
    }

    /// 饼图、甘特图、分支图各画一张。设了 `MARKIO_SHOTS` 就存下来，白天夜里都给人看一眼。
    func testBlocksAreDrawn() async throws {
        let kinds = [
            "饼图": "pie title 时间花在哪里\n    \"写\" : 42\n    \"改\" : 28\n    \"查\" : 18\n    \"想\" : 12",
            "甘特图": "gantt\n    title 搬家\n    dateFormat YYYY-MM-DD\n    section 准备\n    收拾 :done, a, 2026-12-01, 6d\n    打包 :active, b, after a, 6d\n    section 搬\n    搬运 :crit, c, after b, 5d\n    归位 :d, after c, 7d",
            "时间线": "timeline\n    title 一年\n    section 春\n      一月 : 搬家 : 换工作\n      三月 : 种树\n    section 秋\n      九月 : 写书\n      十一月 : 出门",
            "分支图": "gitGraph\n    commit id: \"开头\"\n    branch \"新功能\"\n    commit id: \"写\"\n    commit id: \"改\"\n    checkout main\n    branch \"修错\"\n    commit id: \"补\"\n    checkout main\n    merge \"新功能\" tag: \"发布\"",
        ]
        for skin in ["native", "gear", "contrast"].map({ Skin.named($0) }) {
            for (name, source) in kinds {
                let found = await Diagrams.shared.picture(source, skin: skin, size: 17), picture = try XCTUnwrap(found, name)
                for isDark in [false, true] {
                    let box = CGRect(x: 0, y: 0, width: (picture.size.width * 1.5).rounded(.up), height: (picture.size.height * 1.5).rounded(.up))
                    let map = try XCTUnwrap(NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: Int(box.width), pixelsHigh: Int(box.height), bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0))
                    let context = try XCTUnwrap(NSGraphicsContext(bitmapImageRep: map)).cgContext
                    context.setFillColor(NSColor(hex: (isDark ? skin.dark : skin.light)["page"]).cgColor)
                    context.fill(box)
                    // 它照往下是正的来画。
                    context.translateBy(x: 0, y: box.height)
                    context.scaleBy(x: 1, y: -1)
                    picture.draw(in: context, box: box, isDark: isDark)
                    try keep(map.representation(using: .png, properties: [:]), "图表-\(name)-\(skin.id)-\(isDark ? "夜里" : "白天").png")
                }
            }
        }
    }
}
