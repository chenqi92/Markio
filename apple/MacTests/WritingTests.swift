import AppKit
import MarkioLibrary
import XCTest

@testable import Markio

/// 写的时候帮一把的几样：行首的 `/`、`[[`、源码、专注、拖图片。
@MainActor
final class WritingTests: XCTestCase {
    private func type(_ text: String, in page: PageView) {
        for letter in text { page.insertText(String(letter), replacementRange: NSRange(location: NSNotFound, length: 0)) }
    }

    func testSlashPutsBlocks() async throws {
        let (window, page, editor) = try await open("第一段\n\n")
        XCTAssert(window.makeFirstResponder(page))
        page.setSelectedRange(NSRange(location: page.words.length, length: 0))
        type("/", in: page)
        XCTAssertEqual(editor.choices.count, FormatItem.commands.count)
        XCTAssertNotNil(editor.spot)
        page.moveDown(nil)
        XCTAssertEqual(editor.chosen, 1)
        type("bg", in: page)
        XCTAssertEqual(editor.choices.map(\.name), ["表格"])
        page.insertNewline(nil)
        XCTAssertEqual(page.string, "第一段\n\n|  |  |\n| --- | --- |\n|  |  |\n\n")
        XCTAssert(editor.choices.isEmpty)
        type("甲", in: page)
        XCTAssert(page.string.contains("| 甲 |  |"))
        page.undo(nil)
        page.undo(nil)

        // esc 收起来，接着打也不再冒出来；句子中间的斜线不管。
        page.setSelectedRange(NSRange(location: page.words.length, length: 0))
        type("/", in: page)
        XCTAssertFalse(editor.choices.isEmpty)
        page.cancelOperation(nil)
        XCTAssert(editor.choices.isEmpty)
        type("b", in: page)
        XCTAssert(editor.choices.isEmpty)
        type(" 上/下", in: page)
        XCTAssert(editor.choices.isEmpty)
    }

    func testLinkIsChosenWithKeys() async throws {
        let (window, page, editor) = try await open("")
        _ = try await editor.model.library.create(in: editor.card.place, folder: "", name: "茶经", text: "# 茶经")
        try await editor.model.refresh()
        XCTAssert(window.makeFirstResponder(page))
        type("见 [[茶", in: page)
        XCTAssertEqual(editor.choices.map(\.name), ["茶经"])
        page.insertTab(nil)
        XCTAssertEqual(page.string, "见 [[茶经]]")
        XCTAssertEqual(page.selectedRange().location, page.words.length)
        XCTAssert(editor.choices.isEmpty)
    }

    func testSourceShowsEverything() async throws {
        let text = "# 题\n\n- [ ] **粗** `码` [[茶]]\n\n| 甲 | 乙 |\n| --- | --- |\n| 1 | 2 |\n\n$$\nx^2\n$$\n"
        let (window, page, editor) = try await open(text, height: 420)
        let sign = (text as NSString).range(of: "**粗").location, size = { (page.textStorage?.attribute(.font, at: sign, effectiveRange: nil) as? NSFont)?.pointSize ?? 9 }
        XCTAssertLessThan(size(), 1)
        editor.isSource = true
        page.textStorage?.enumerateAttribute(.font, in: NSRange(location: 0, length: page.words.length)) { font, _, _ in
            XCTAssertGreaterThan((font as? NSFont)?.pointSize ?? 0, 10)
        }
        XCTAssertEqual(page.string, text)
        try shoot(window, page, "源码")
        editor.isSource = false
        XCTAssertLessThan(size(), 1)
    }

    func testFocusDimsTheRest() async throws {
        let text = (1...30).map { "第 \($0) 段，写着一些字，好让它有一行那么长。\n还是这一段。" }.joined(separator: "\n\n")
        let (window, page, editor) = try await open(text, height: 700)
        XCTAssert(window.makeFirstResponder(page))
        editor.isFocusing = true
        let place = { (words: String) in (page.string as NSString).range(of: words).location }
        page.setSelectedRange(NSRange(location: place("第 3 段") + 2, length: 0))
        XCTAssertEqual(editor.look(at: place("第 3 段"))?.isDim, false)
        XCTAssertEqual(editor.look(at: place("第 3 段") + 26)?.isDim, false)
        XCTAssertEqual(editor.look(at: place("第 4 段"))?.isDim, true)
        page.setSelectedRange(NSRange(location: place("第 20 段") + 2, length: 0))
        XCTAssertEqual(editor.look(at: place("第 3 段"))?.isDim, true)
        type("新", in: page)
        XCTAssertEqual(editor.look(at: place("第 2新0 段") == NSNotFound ? page.selectedRange().location - 1 : place("第 2新0 段"))?.isDim, false)
        // 正在写的一行停在中间偏上。
        let box = try XCTUnwrap(page.caretBox)
        XCTAssertEqual(box.midY, 700 * 0.42, accuracy: 60)
        try shoot(window, page, "专注")
        editor.isFocusing = false
        XCTAssertEqual(editor.look(at: place("第 4 段"))?.isDim, false)
    }

    func testPictureFilesAreKept() async throws {
        let (window, page, editor) = try await open("图：\n")
        XCTAssert(window.makeFirstResponder(page))
        page.setSelectedRange(NSRange(location: page.words.length, length: 0))
        let file = FileManager.default.temporaryDirectory.appending(path: "碗 \(UUID().uuidString.prefix(4)).png")
        let map = try XCTUnwrap(NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: 40, pixelsHigh: 20, bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0))
        try map.representation(using: .png, properties: [:])?.write(to: file)
        XCTAssert(editor.insert(files: [file]))
        XCTAssertFalse(editor.insert(files: [URL(filePath: "/tmp/a.txt")]))
        for _ in 0..<50 where !page.string.contains("![") { try await Task.sleep(for: .milliseconds(40)) }
        XCTAssert(page.string.contains("附件/碗"), page.string)
    }

    func testBiggerWords() async throws {
        let (_, page, editor) = try await open("字")
        let before = editor.page.size
        editor.zoom = 1.5
        XCTAssertEqual(editor.page.size, before * 1.5, accuracy: 0.6)
        XCTAssertEqual((page.textStorage?.attribute(.font, at: 0, effectiveRange: nil) as? NSFont)?.pointSize ?? 0, editor.page.size, accuracy: 0.1)
    }
}
