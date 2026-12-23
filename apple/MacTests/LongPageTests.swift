import AppKit
import XCTest

@testable import Markio

/// 长文：打开不等，翻到哪里哪里就是排好的，一边补一边写也不乱。
@MainActor
final class LongPageTests: XCTestCase {
    private static func text(_ count: Int) -> String {
        (0..<count).map { """
        ## 第 \($0) 节

        这一段是普通的文字，**加粗**、`代码` 和 [[别的一篇]]，写得长一点，好让它折成两三行。

        - 第一条
        - [ ] 第二条

        > 引一句话
        > 再引一句

        | 甲 | 乙 |
        | --- | --- |
        | 一 | \($0) |

        ```swift
        let a = \($0)
        ```

        """ }.joined(separator: "\n")
    }

    /// 每一行画成什么样。
    private func looks(_ page: PageView) -> [(range: NSRange, look: LineLook?)] {
        var out: [(NSRange, LineLook?)] = [], at = 0
        let words = page.words.string as NSString
        while at < words.length {
            let line = words.lineRange(for: NSRange(location: at, length: 0))
            out.append((line, page.words.attribute(.look, at: at, effectiveRange: nil) as? LineLook))
            at = NSMaxRange(line)
        }
        return out
    }

    private func settle(_ page: PageView) async throws {
        for _ in 0..<200 where looks(page).contains(where: { $0.look == nil }) { try await Task.sleep(for: .milliseconds(50)) }
    }

    /// 以前两百 KB 要等一分钟。
    func testOpensAtOnce() async throws {
        let text = Self.text(1000)
        XCTAssertGreaterThan(text.utf8.count, 200_000)
        let (_, page, editor) = try await open(text, height: 900)
        let start = ContinuousClock.now
        editor.surface = page
        page.textLayoutManager?.textViewportLayoutController.layoutViewport()
        XCTAssertLessThan(ContinuousClock.now - start, .seconds(2))
        XCTAssertNotNil(looks(page).first?.look)
    }

    func testFilledBitByBitLooksTheSame() async throws {
        let text = Self.text(600), (_, bits, slow) = try await open(text, height: 900), (_, whole, own) = try await open(text, height: 900)
        // 从头再摆一遍，看刚摆好、还没来得及补的样子。
        slow.surface = bits
        XCTAssertNil(looks(bits).last?.look, "这么长，还不该一下子全涂完")
        _ = own.spoken
        XCTAssertNotNil(looks(whole).last?.look)
        try await settle(bits)
        for (one, two) in zip(looks(bits), looks(whole)) {
            XCTAssertEqual(one.range, two.range)
            let (a, b) = try (XCTUnwrap(one.look), XCTUnwrap(two.look))
            guard a.isSame(as: b) else { return XCTFail("\(one.range) 不一样") }
        }
        for at in stride(from: 0, to: bits.words.length, by: 7) {
            XCTAssertEqual(bits.words.attribute(.font, at: at, effectiveRange: nil) as? NSFont, whole.words.attribute(.font, at: at, effectiveRange: nil) as? NSFont)
        }
    }

    func testGoesStraightToTheEnd() async throws {
        let text = Self.text(400), (_, page, editor) = try await open(text, height: 900), last = (text as NSString).range(of: "## 第 390 节")
        editor.reveal(last.location..<NSMaxRange(last))
        XCTAssertNotNil(page.words.attribute(.look, at: last.location, effectiveRange: nil))
        let top = try XCTUnwrap(page.topPlace)
        XCTAssert(top < last.location && last.location - top < 1500, "停在 \(top)，要去 \(last.location)")
        try await settle(page)
        let after = try XCTUnwrap(page.topPlace)
        XCTAssertLessThan(abs(after - top), 200)
    }

    func testWritingWhileItFills() async throws {
        let text = Self.text(300), (window, page, editor) = try await open(text, height: 900)
        XCTAssert(window.makeFirstResponder(page))
        for (at, words) in [(3, "头"), (page.words.length, "\n尾"), (page.words.length / 2, "中\n\n## 新的一节\n\n")] {
            page.setSelectedRange(NSRange(location: at, length: 0))
            page.insertText(words, replacementRange: NSRange(location: NSNotFound, length: 0))
            try await Task.sleep(for: .milliseconds(10))
        }
        try await settle(page)
        XCTAssertEqual(page.string, editor.draft.text)
        let (_, fresh, own) = try await open(editor.draft.text, height: 900)
        _ = own.spoken
        page.setSelectedRange(NSRange(location: 0, length: 0))
        window.makeFirstResponder(nil)
        for (one, two) in zip(looks(page), looks(fresh)) {
            XCTAssertEqual(one.look?.kind, two.look?.kind)
            XCTAssertEqual(one.look?.block, two.look?.block)
            XCTAssertEqual(one.look?.isFirst, two.look?.isFirst)
            XCTAssertEqual(one.look?.isLast, two.look?.isLast)
        }
    }
}
