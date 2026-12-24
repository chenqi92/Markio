import AppKit
import MarkioText
import XCTest

@testable import Markio

/// 几个光标一起写，和一行一行的那些事，在真的视图上做一遍。
@MainActor
final class CaretTests: XCTestCase {
    private static let none = NSRange(location: NSNotFound, length: 0)

    private func openCode(_ text: String) async throws -> (code: CodeView, editor: Editor, window: NSWindow) {
        let (window, code, _, editor) = try await openBoth(text, height: 600)
        window.makeFirstResponder(code)
        return (code, editor, window)
    }

    private func key(_ code: CodeView, _ name: String) { code.doCommand(by: Selector(name + ":")) }

    func testTypingEverywhere() async throws {
        let (code, editor, window) = try await openCode("甲 = 1\n乙 = 2\n丙 = 3\n")
        code.setSelectedRange(NSRange(location: 0, length: 0))
        code.act(.addBelow)
        code.act(.addBelow)
        XCTAssertEqual(code.carets.ranges, [0..<0, 6..<6, 12..<12])
        code.insertText("第", replacementRange: Self.none)
        XCTAssertEqual(editor.draft.text, "第甲 = 1\n第乙 = 2\n第丙 = 3\n")
        XCTAssertEqual(code.string, editor.draft.text)
        // 走到行尾，加一对括号，光标在里面。
        key(code, "moveToEndOfLine")
        code.insertText("(", replacementRange: Self.none)
        code.insertText("x", replacementRange: Self.none)
        XCTAssertEqual(editor.draft.text, "第甲 = 1(x)\n第乙 = 2(x)\n第丙 = 3(x)\n")
        if Self.folder != nil {
            code.enclosingScrollView?.superview?.layoutSubtreeIfNeeded()
            code.showCarets()
            code.ink(anew: true)
            try shoot(window, try XCTUnwrap(editor.surface as? PageView), "几个光标")
        }
        // 退回去，光标也回去。
        editor.undoManager.undo()
        XCTAssertEqual(editor.draft.text, "第甲 = 1\n第乙 = 2\n第丙 = 3\n")
        XCTAssertEqual(code.carets.all.count, 3)
        editor.undoManager.redo()
        XCTAssertEqual(editor.draft.text, "第甲 = 1(x)\n第乙 = 2(x)\n第丙 = 3(x)\n")
        XCTAssertEqual(code.string, editor.draft.text)
        key(code, "deleteWordBackward")
        key(code, "deleteBackward")
        XCTAssertEqual(editor.draft.text, "第甲 = 1\n第乙 = 2\n第丙 = 3\n")
        while editor.undoManager.canUndo { editor.undoManager.undo() }
        XCTAssertEqual(editor.draft.text, "甲 = 1\n乙 = 2\n丙 = 3\n")
        // esc 回到一个；点别处也是。
        key(code, "cancelOperation")
        XCTAssertNil(code.held)
        code.act(.addBelow)
        XCTAssertNotNil(code.held)
        code.setSelectedRange(NSRange(location: 3, length: 0))
        XCTAssertNil(code.held)
    }

    func testComposingEverywhere() async throws {
        let (code, editor, _) = try await openCode("一\n二\n三\n")
        code.setSelectedRange(NSRange(location: 1, length: 0))
        code.act(.addBelow)
        code.setMarkedText("ni", selectedRange: NSRange(location: 2, length: 0), replacementRange: Self.none)
        code.setMarkedText("nihao", selectedRange: NSRange(location: 5, length: 0), replacementRange: Self.none)
        XCTAssertEqual(editor.draft.text, "一\n二\n三\n")
        code.insertText("你好", replacementRange: Self.none)
        XCTAssertEqual(editor.draft.text, "一你好\n二你好\n三\n")
        XCTAssertEqual(code.string, editor.draft.text)
        XCTAssertEqual(code.carets.ranges, [3..<3, 7..<7])
        XCTAssertEqual(code.selectedRange(), NSRange(location: 7, length: 0))
    }

    func testNextAndCopy() async throws {
        let (code, editor, _) = try await openCode("let a = b\nlet b = a\nlet ab = a\n")
        code.setSelectedRange(NSRange(location: 4, length: 0))
        code.act(.next)
        XCTAssertEqual(code.selectedRange(), NSRange(location: 4, length: 1))
        code.act(.next)
        code.act(.next)
        XCTAssertEqual(code.carets.ranges, [4..<5, 18..<19, 29..<30])
        let board = ownBoard()
        code.copy(nil)
        XCTAssertEqual(board.string(forType: .string), "a\na\na")
        board.clearContents()
        board.setString("甲\n乙\n丙", forType: .string)
        code.paste(nil)
        XCTAssertEqual(editor.draft.text, "let 甲 = b\nlet b = 乙\nlet ab = 丙\n")
        code.act(.single)
        code.selectAll(nil)
        XCTAssertEqual(code.selectedRange().length, code.raw.length)
    }

    func testMouse() async throws {
        let (code, _, _) = try await openCode("一二三四\nabcdefgh\n短\n12345678\n")
        func spot(_ place: Int) throws -> CGPoint {
            let box = try XCTUnwrap(code.caretBox(at: place)), origin = code.textContainerOrigin
            return CGPoint(x: box.minX + origin.x + 1, y: box.midY + origin.y)
        }
        XCTAssertEqual(code.corner(at: try spot(2)).column, 4)
        XCTAssertEqual(code.corner(at: try spot(9)).column, 4)
        // 点在短的那一行右边很远，也算得出是第几列。
        let far = code.corner(at: CGPoint(x: try spot(15).x + code.style.cell * 6, y: try spot(15).y))
        XCTAssertEqual(far.line, 2)
        XCTAssertEqual(far.column, 8)
        code.setSelectedRange(NSRange(location: 0, length: 0))
        code.toggle(7, code.carets)
        XCTAssertEqual(code.carets.ranges, [0..<0, 7..<7])
        code.toggle(7, code.carets)
        XCTAssertEqual(code.carets.ranges, [0..<0])
    }

    func testLines() async throws {
        let (code, editor, _) = try await openCode("丙3\n甲1\n乙2\n甲1\n")
        code.setSelectedRange(NSRange(location: 1, length: 0))
        editor.run(.moveDown)
        XCTAssertEqual(editor.draft.text, "甲1\n丙3\n乙2\n甲1\n")
        XCTAssertEqual(code.selectedRange().location, 4)
        editor.run(.duplicate)
        XCTAssertEqual(editor.draft.text, "甲1\n丙3\n丙3\n乙2\n甲1\n")
        editor.run(.unique)
        XCTAssertEqual(editor.draft.text, "甲1\n丙3\n乙2\n")
        editor.run(.sortNumberDown)
        XCTAssertEqual(editor.draft.text, "丙3\n乙2\n甲1\n")
        XCTAssertEqual(code.string, editor.draft.text)
        for _ in 0..<4 { editor.undoManager.undo() }
        XCTAssertEqual(code.selectedRange().location, 1)
        XCTAssertEqual(editor.draft.text, "丙3\n甲1\n乙2\n甲1\n")
    }

    /// 折起来的不画、不占地方，字还都在；要去的地方藏着就自己打开。
    func testFolds() async throws {
        let text = "# 甲\n\n一段。\n\n## 乙\n\n里面\n再一行\n\n# 丙\n\n结尾\n"
        let (code, editor, window) = try await openCode(text)
        code.know(try Folds.Section.all(in: editor.draft.units, lines: editor.draft.lines, language: "markdown"))
        XCTAssertEqual(code.folds.all.map { code.lineNumber(at: $0.start) }, [0, 4, 9])
        let tall = try XCTUnwrap(code.caretBox(at: code.raw.length)).minY
        code.toggleFold(4)
        XCTAssertTrue(code.isShut(4))
        XCTAssertEqual(code.seenLines.map(\.line), [0, 1, 2, 3, 4, 8, 9, 10, 11, 12])
        XCTAssertEqual(try XCTUnwrap(code.caretBox(at: code.raw.length)).minY, tall - code.style.lineHeight * 3, accuracy: 1)
        XCTAssertEqual(code.string, text)
        // 往右走跳过去，前面打字跟着挪。
        let end = (text as NSString).range(of: "## 乙").upperBound
        code.setSelectedRange(NSRange(location: end, length: 0))
        key(code, "moveRight")
        XCTAssertEqual(code.selectedRange().location, (text as NSString).range(of: "再一行").upperBound + 1)
        key(code, "moveLeft")
        XCTAssertEqual(code.selectedRange().location, end)
        code.setSelectedRange(NSRange(location: 0, length: 0))
        code.insertText("前\n", replacementRange: Self.none)
        XCTAssertTrue(code.isShut(5))
        XCTAssertEqual(code.seenLines.map(\.line), [0, 1, 2, 3, 4, 5, 9, 10, 11, 12, 13])
        if Self.folder != nil {
            code.redraw()
            code.ink(anew: true)
            try shoot(window, try XCTUnwrap(editor.surface as? PageView), "折叠")
        }
        // 重开时照着折。
        let places = code.shutPlaces
        code.foldAll(false)
        XCTAssertTrue(code.folds.shut.isEmpty)
        code.shutPlaces = places
        XCTAssertTrue(code.isShut(5))
        // 找到的在里面，就打开。
        code.show((code.string as NSString).range(of: "里面"), atTop: false)
        XCTAssertFalse(code.isShut(5))
        code.foldAll(true)
        XCTAssertEqual(code.seenLines.map(\.line).prefix(2), [0, 1])
        editor.undoManager.undo()
        XCTAssertEqual(code.string, text)
        XCTAssertEqual(code.string, editor.draft.text)
        // 改到折着的里面去，就打开，字都重新排出来。
        code.foldAll(true)
        let inside = (text as NSString).range(of: "再一行").location
        editor.change(TextChange(edits: [TextEdit(range: inside..<inside, text: "又")]))
        XCTAssertTrue(code.folds.shut.allSatisfy { $0.lowerBound > inside || $0.upperBound < inside })
        XCTAssertEqual(code.seenLines.prefix(9).map(\.line), Array(0..<9))
    }

    func testFlags() async throws {
        let (code, editor, _) = try await openCode("一\n二\n三\n四\n")
        code.toggleFlag(1)
        code.toggleFlag(3)
        code.setSelectedRange(NSRange(location: 0, length: 0))
        code.insertText("零\n", replacementRange: Self.none)
        code.goFlag(back: false)
        XCTAssertEqual(code.selectedRange().location, 4)
        code.goFlag(back: false)
        code.goFlag(back: false)
        XCTAssertEqual(code.selectedRange().location, 4)
        code.dropFlagged(keeping: true)
        XCTAssertEqual(editor.draft.text, "二\n四\n")
        editor.undoManager.undo()
        XCTAssertEqual(editor.draft.text, "零\n一\n二\n三\n四\n")
    }

    /// 一千个光标一起打一个字，几十兆的日志打一个字，都要跟得上手。
    func testSpeed() async throws {
        let (many, first, _) = try await openCode(String(repeating: "一行差不多这么长的字，abc def\n", count: 1000))
        many.setSelectedRange(NSRange(location: 0, length: 0))
        many.hold(Carets((0..<1000).map { first.draft.lines.start(of: $0) }.map { $0..<$0 }))
        let clock = ContinuousClock()
        var took = clock.measure { many.insertText("字", replacementRange: Self.none) }
        XCTAssertEqual(first.draft.lines.count, 1001)
        print("SPEED 一千个光标打一个字 \(took)")
        XCTAssertLessThan(took, .milliseconds(150))
        var log = ""
        while log.utf8.count < 20 << 20 { log += "2026-12-23 10:22:31.120 INFO  [worker-3] 请求 /api/v1/items?id=\(log.utf8.count) 用了 12ms，返回 200\n" }
        let start = clock.now
        let (code, editor, _) = try await openCode(log)
        print("SPEED 20 MB 打开 \(clock.now - start)")
        XCTAssertTrue(editor.draft.isPlain)
        XCTAssertEqual(editor.modes, [.code])
        code.setSelectedRange(NSRange(location: code.raw.length / 2, length: 0))
        code.insertText("热", replacementRange: Self.none)
        took = (0..<5).map { _ in clock.measure { code.insertText("字", replacementRange: Self.none) } }.max()!
        print("SPEED 20 MB 中间打一个字 \(took)")
        XCTAssertLessThan(took, .milliseconds(48))
        took = clock.measure { code.insertNewline(nil) }
        print("SPEED 20 MB 中间回车 \(took)")
        XCTAssertLessThan(took, .milliseconds(48))
    }
}
