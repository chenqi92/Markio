import AppKit
import MarkioLibrary
import SwiftUI
import XCTest

@testable import Markio

/// Mac 上的那张纸：打字、续列表、撤销、存、跳转、拖窗口。
@MainActor
final class MacPageTests: XCTestCase {
    private var window: NSWindow!
    private var model: AppModel!
    private var editor: Editor!
    private var page: PageView!
    private var card: DocCard!

    private func open(_ text: String) async throws {
        let home = FileManager.default.temporaryDirectory.appending(path: UUID().uuidString)
        model = try AppModel(Store(home: home.appending(path: "home"), files: home.appending(path: "files"), device: "测试"))
        let place = try await model.library.addOwn(name: "测试")
        card = try await model.library.create(in: place.id, folder: "", name: "记", text: text)
        editor = Editor(model: model, opened: try await model.library.open(card.id), page: PageStyle(skin: .named("native"), room: 700, isCompact: false))
        window = NSWindow(contentRect: CGRect(x: 40, y: 40, width: 760, height: 620), styleMask: [.titled, .resizable], backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        let scroll = PageView.make(editor)
        window.contentView = scroll
        window.makeKeyAndOrderFront(nil)
        page = try XCTUnwrap(scroll.documentView as? PageView)
        XCTAssert(window.makeFirstResponder(page))
        page.setSelectedRange(NSRange(location: (text as NSString).length, length: 0))
    }

    override func tearDown() async throws {
        window?.close()
        await editor?.close()
        await model?.library.stop()
    }

    private func type(_ text: String) { page.insertText(text, replacementRange: NSRange(location: NSNotFound, length: 0)) }

    func testTypingIsPaintedAndSaved() async throws {
        try await open("")
        type("# 标题")
        page.insertNewline(nil)
        type("- 一")
        page.insertNewline(nil)
        type("二")
        page.insertNewline(nil)
        page.insertNewline(nil)
        type("正文")
        let whole = "# 标题\n\n- 一\n- 二\n\n正文"
        XCTAssertEqual(page.string, whole)
        let big = page.textStorage?.attribute(.font, at: 3, effectiveRange: nil) as? NSFont, small = page.textStorage?.attribute(.font, at: page.words.length - 1, effectiveRange: nil) as? NSFont
        XCTAssertGreaterThan(try XCTUnwrap(big).pointSize, try XCTUnwrap(small).pointSize)
        XCTAssert(editor.undoManager.canUndo)
        page.undo(nil)
        XCTAssertNotEqual(page.string, whole)
        page.redo(nil)
        XCTAssertEqual(page.string, whole)
        await editor.save()
        let saved = try await model.library.open(card.id).text
        XCTAssertEqual(saved, page.string)
    }

    /// 拼音没选定之前，文件里不能出现字母。
    func testComposing() async throws {
        try await open("喝")
        page.setMarkedText("cha", selectedRange: NSRange(location: 3, length: 0), replacementRange: NSRange(location: NSNotFound, length: 0))
        XCTAssert(page.hasMarkedText())
        await editor.save()
        var saved = try await model.library.open(card.id).text
        XCTAssertEqual(saved, "喝")
        type("茶")
        XCTAssertFalse(page.hasMarkedText())
        XCTAssertEqual(page.string, "喝茶")
        await editor.save()
        saved = try await model.library.open(card.id).text
        XCTAssertEqual(saved, "喝茶")
        page.undo(nil)
        XCTAssertEqual(page.string, "喝")
    }

    func testJumpsLandInALongPage() async throws {
        let words = (0..<160).map { "第 \($0) 段，" + String(repeating: "写得长一点，窄的时候要折成好几行。", count: 1 + $0 % 7) }.joined(separator: "\n\n")
        try await open(words)
        for (at, width) in [(90, 760.0), (159, 760), (3, 480), (120, 480), (60, 1100), (0, 1100)] {
            window.setContentSize(CGSize(width: width, height: 620))
            let place = (words as NSString).range(of: "第 \(at) 段").location
            editor.reveal(place..<place)
            try await Task.sleep(for: .milliseconds(200))
            let sight = page.sight
            let caret = page.convert(window.convertFromScreen(page.firstRect(forCharacterRange: NSRange(location: place, length: 1), actualRange: nil)), from: nil).midY - page.textContainerOrigin.y
            XCTAssert(sight.contains(caret), "宽 \(width)，第 \(at) 段在 \(caret)，看得见的是 \(sight)")
        }
        let place = (words as NSString).range(of: "第 50 段").location
        page.show(NSRange(location: place, length: 0), atTop: true)
        XCTAssertEqual(page.topPlace, place)
    }
}
