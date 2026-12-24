import AppKit
import MarkioLibrary
import MarkioText
import XCTest

@testable import Markio

/// 源码那一面：和排好的那一面是同一篇，几十 MB 也跟手。
@MainActor
final class CodeTests: XCTestCase {
    func testBothSidesAreOne() async throws {
        let (window, code, page, editor) = try await openBoth("# 标题\n\n第一段。\n\n- 甲\n- 乙\n")
        window.makeFirstResponder(code)
        code.setSelectedRange(NSRange(location: 4, length: 0))
        code.insertText("改", replacementRange: NSRange(location: NSNotFound, length: 0))
        isSame(code, page, editor)
        XCTAssertTrue(editor.draft.text.hasPrefix("# 标题改\n"))
        // 列表接着往下编号、加记号，两面是一个规矩。
        code.setSelectedRange(NSRange(location: code.raw.length - 1, length: 0))
        code.insertNewline(nil)
        isSame(code, page, editor)
        XCTAssertTrue(editor.draft.text.hasSuffix("- 乙\n- \n"))
        XCTAssertEqual(code.selectedRange().location, code.raw.length - 1)
        // 换到排好的那一面接着写。
        window.makeFirstResponder(page)
        page.setSelectedRange(NSRange(location: 0, length: 5))
        page.insertText("## 换掉", replacementRange: NSRange(location: NSNotFound, length: 0))
        isSame(code, page, editor)
        while editor.undoManager.canUndo { editor.undoManager.undo() }
        isSame(code, page, editor)
        XCTAssertEqual(editor.draft.text, "# 标题\n\n第一段。\n\n- 甲\n- 乙\n")
    }

    /// 输入法还没定下来的先不算数，定下来只算一次。
    func testComposing() async throws {
        let (window, code, page, editor) = try await openBoth("一二\n三\n")
        window.makeFirstResponder(code)
        code.setSelectedRange(NSRange(location: 1, length: 0))
        let none = NSRange(location: NSNotFound, length: 0)
        code.setMarkedText("ni", selectedRange: NSRange(location: 2, length: 0), replacementRange: none)
        code.setMarkedText("nihao", selectedRange: NSRange(location: 5, length: 0), replacementRange: none)
        XCTAssertEqual(editor.draft.text, "一二\n三\n")
        code.insertText("你好", replacementRange: none)
        isSame(code, page, editor)
        XCTAssertEqual(editor.draft.text, "一你好二\n三\n")
    }

    /// 乱改一通，行号和两面的字都要对得上。
    func testLinesKeepUp() async throws {
        let (_, code, page, editor) = try await openBoth("a\r\nb\rc\n\n甲\r\n")
        var dice = SystemRandomNumberGenerator()
        let pieces = ["", "\n", "\r", "\r\n", "字", "ab\ncd", "\n\n", "\r\r\n\n", "长长的一段话"]
        for _ in 0..<400 {
            let count = code.raw.length, from = Int.random(in: 0...count, using: &dice), to = Int.random(in: from...min(count, from + 4), using: &dice)
            code.insertText(pieces.randomElement(using: &dice)!, replacementRange: NSRange(from..<to))
            XCTAssertEqual(code.lines, LineIndex(Array(code.string.utf16)))
            if code.string != editor.draft.text { break }
        }
        isSame(code, page, editor)
    }

    /// `KB=1024,20480` 照这几种大小量，结果打在记录里。
    func testSpeed() async throws {
        let sizes = ProcessInfo.processInfo.environment["KB"]?.split(separator: ",").compactMap { Int($0) } ?? []
        try XCTSkipIf(sizes.isEmpty)
        let line = "2026-12-23 10:22:31.120 INFO  [worker-3] 请求 /api/v1/items?id=%d 用了 12ms，返回 200\n"
        for kilo in sizes {
            var text = "", count = 0
            while text.utf16.count < kilo * 1024 { text += line.replacingOccurrences(of: "%d", with: String(count)); count += 1 }
            let words = NSTextStorage(string: text)
            XCTAssertEqual(words.length, text.utf16.count)
            let clock = ContinuousClock()
            let units = Array(text.utf16), map = clock.measure { _ = LineIndex(units) }
            print("SPEED \(kilo)KB 数行 \(map)")
        }
    }

    /// 一面翻，另一面按段落跟上；换一种看法，停的地方、光标都还在。
    func testSidesStayTogether() async throws {
        let text = (1...300).map { $0 % 7 == 0 ? "## 第 \($0) 节" : "第 \($0) 段，" + String(repeating: "写着一些字。", count: $0 % 11 * 4 + 1) }.joined(separator: "\n\n")
        let (window, code, page, editor) = try await openBoth(text)
        editor.turn(to: .both)
        _ = (editor.settled(.page), editor.settled(.code))
        window.makeFirstResponder(code)
        for number in [40, 200, 120, 297] {
            let place = (text as NSString).range(of: "第 \(number) 段，").location
            guard place != NSNotFound else { continue }
            code.show(NSRange(location: place, length: 0), atTop: true)
            XCTAssertEqual(code.perch.place, code.perch.isEnd ? code.perch.place : place)
            XCTAssertEqual(page.perch.isEnd ? code.perch.place : page.perch.place, code.perch.place, "第 \(number) 段")
        }
        editor.lead(.page)
        page.show((text as NSString).range(of: "第 60 段，"), atTop: true)
        XCTAssertEqual(code.perch.place, page.perch.place)
        page.sit(at: Perch())
        XCTAssertEqual(code.perch, Perch())
    }

    /// 找到的都标出来，换掉算一步撤销。
    func testFindAndReplace() async throws {
        let text = "# 茶\n\n喝茶，买茶。Tea tea\n\n" + String(repeating: "别的一段。\n\n", count: 200) + "最后一杯茶。\n"
        let (window, code, page, editor) = try await openBoth(text)
        window.makeFirstResponder(code)
        let finding = editor.finding
        finding.take(.find)
        finding.query.words = "茶"
        try await until { finding.hits.count == 4 }
        XCTAssertEqual(finding.summary, "1 / 4")
        XCTAssertEqual(code.selectedRange(), NSRange(location: 2, length: 1))
        finding.go(back: true)
        XCTAssertEqual(finding.at, 3)
        XCTAssertEqual(code.selectedRange().location, (text as NSString).range(of: "茶", options: .backwards).location)
        try shoot(window, page, "查找")
        finding.filler = "咖啡"
        finding.replaceAll()
        isSame(code, page, editor)
        XCTAssertFalse(editor.draft.text.contains("茶"))
        editor.undoManager.undo()
        isSame(code, page, editor)
        XCTAssertEqual(editor.draft.text, text)
        // 正则、整个词、写错了的。
        finding.query = Query("t(e)a", isRegex: true)
        try await until { finding.hits.count == 2 }
        finding.filler = "$1!"
        finding.replace()
        try await until { finding.hits.count == 1 }
        XCTAssertTrue(editor.draft.text.contains("e! tea"))
        finding.query.words = "t(ea"
        XCTAssertNotNil(finding.failure)
        finding.close()
        XCTAssertTrue(finding.hits.isEmpty)
    }

    func testLooks() async throws {
        let text = """
            ---
            title: 源码
            tags: [茶, 笔记]
            ---

            # 源码那一面

            写的是 **原文**，==划重点==，`代码` 和 [链接](https://example.com) 都照原样露着。太长的一行会折下来，折下来的那几行前面没有行号，光标在哪一行，那一行的底色就深一点。

            - [ ] 浇花
            - [x] 买茶 #生活

            | 名字 | 产地 |
            | --- | --- |
            | 龙井 | 杭州 |

            ```swift
            // 一段代码
            let name = "茶", count = 3
            ```

            > 引用一句。

            """
        for (skin, isDark) in [("native", false), ("celadon", false), ("ink", true)] {
            let (window, code, page, _) = try await openBoth(text, skin: skin, isDark: isDark, height: 760)
            window.makeFirstResponder(code)
            code.setSelectedRange(NSRange(location: 62, length: 0))
            code.enclosingScrollView?.superview?.layoutSubtreeIfNeeded()
            code.ink(anew: true)
            try shoot(window, page, "源码-\(skin)\(isDark ? "-深" : "")")
        }
    }
}
