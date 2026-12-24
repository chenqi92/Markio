import AppKit
import MarkioText
import XCTest

@testable import Markio

/// 输入法打到一半、藏在后面、别处正写着的时候，两面和文件都要对得上。
@MainActor
final class TogetherTests: XCTestCase {
    // MARK: 输入法

    /// 打到一半，别处改了这一篇：先不动，定下来再合。
    func testOthersWriteWhileComposing() async throws {
        for isCode in [true, false] {
            let (window, code, page, editor) = try await openBoth("一二\n三\n"), view: NSTextView = isCode ? code : page
            window.makeFirstResponder(view)
            view.setSelectedRange(NSRange(location: 1, length: 0))
            compose("nihao", in: view)
            try await write("前面多一行\n一二\n三\n", over: editor)
            try await Task.sleep(for: .milliseconds(500))
            XCTAssertTrue(view.hasMarkedText(), "正在选字，不能打断")
            type("你好", in: view)
            try await until { editor.draft.text == "前面多一行\n一你好二\n三\n" }
            isSame(code, page, editor)
            await editor.save()
            let saved = try await onDisk(editor)
            XCTAssertEqual(String(decoding: saved, as: UTF8.self), "前面多一行\n一你好二\n三\n")
        }
    }

    /// 打到一半又不要了，别处改的照样进来。
    func testOthersWriteThenComposingIsDropped() async throws {
        let (window, code, page, editor) = try await openBoth("一二\n三\n")
        window.makeFirstResponder(page)
        page.setSelectedRange(NSRange(location: 1, length: 0))
        compose("ni", in: page)
        try await write("一二\n三\n四\n", over: editor)
        try await Task.sleep(for: .milliseconds(300))
        compose("", in: page)
        page.unmarkText()
        try await until { editor.draft.text == "一二\n三\n四\n" }
        isSame(code, page, editor)
    }

    /// 打到一半换一种看法、换一个标签，打出来的字母留下，不能只留在一面。
    func testTurningWhileComposing() async throws {
        let (window, code, page, editor) = try await openBoth("一二\n三\n")
        window.makeFirstResponder(page)
        page.setSelectedRange(NSRange(location: 1, length: 0))
        compose("nihao", in: page)
        editor.turn(to: .code)
        XCTAssertFalse(page.hasMarkedText())
        XCTAssertEqual(editor.draft.text, "一nihao二\n三\n")
        isSame(code, page, editor)
        window.makeFirstResponder(code)
        code.setSelectedRange(NSRange(location: 6, length: 0))
        compose("ma", in: code)
        let both = try XCTUnwrap(window.contentView)
        window.contentView = NSView()
        XCTAssertEqual(editor.draft.text, "一nihaoma二\n三\n")
        isSame(code, page, editor)
        window.contentView = both
        editor.undoManager.undo()
        editor.undoManager.undo()
        XCTAssertEqual(editor.draft.text, "一二\n三\n")
        isSame(code, page, editor)
    }

    /// 换候选、取消、选定、撤销，夹着生僻字、组合音标，停在记号旁边。
    func testComposingAtTheEdges() async throws {
        let text = "看**重点**和`代码`，𠮷e\u{301}。\n\n- [ ] 事\n"
        let (window, code, page, editor) = try await openBoth(text)
        let whole = text as NSString
        let spots = ["**重点", "重点**", "`代码", "代码`", "𠮷", "e\u{301}", "。", "事"].flatMap { part -> [Int] in
            let range = whole.range(of: part)
            return [range.location, NSMaxRange(range)]
        }
        for view in [page, code] as [NSTextView] {
            window.makeFirstResponder(view)
            for spot in spots + [0, whole.length] {
                view.setSelectedRange(NSRange(location: spot, length: 0))
                for letters in ["n", "ni", "ni'h", "你", "nihao"] { compose(letters, in: view) }
                XCTAssertEqual(editor.draft.text, text, "没选定之前不算")
                // 取消。
                compose("", in: view)
                view.unmarkText()
                await Task.yield()
                XCTAssertEqual(view.string, text, "在 \(spot) 取消")
                compose("nihao", in: view)
                type("你好，𠮷", in: view)
                let want = whole.replacingCharacters(in: NSRange(location: spot, length: 0), with: "你好，𠮷")
                XCTAssertEqual(editor.draft.text, want, "在 \(spot) 选定")
                isSame(code, page, editor)
                XCTAssertEqual(view.selectedRange(), NSRange(location: spot + 5, length: 0))
                editor.undoManager.undo()
                XCTAssertEqual(editor.draft.text, text, "在 \(spot) 撤销")
                isSame(code, page, editor)
            }
        }
    }

    // MARK: 藏在后面

    /// 标签不在前面的时候别处删了前面几行，回来还停在原来那个字上。
    func testHiddenPlaceFollowsTheWords() async throws {
        let (window, page, editor) = try await open("第一段很长很长很长\n\n第二段\n\n第三段\n")
        window.makeFirstResponder(page)
        page.setSelectedRange(NSRange(location: 17, length: 0))
        let scroll = try XCTUnwrap(window.contentView)
        window.contentView = NSView()
        editor.replace(with: "第二段\n\n第三段\n")
        XCTAssertEqual(editor.stance.select.location, 6)
        window.contentView = scroll
        page.needsLayout = true
        scroll.layoutSubtreeIfNeeded()
        XCTAssertEqual(page.selectedRange().location, 6)
    }

    func testHiddenThenEmptied() async throws {
        let (window, code, _, editor) = try await openBoth(String(repeating: "很长\n", count: 300))
        window.makeFirstResponder(code)
        code.setSelectedRange(NSRange(location: 900, length: 0))
        let both = try XCTUnwrap(window.contentView)
        window.contentView = NSView()
        editor.replace(with: "没了\n")
        window.contentView = both
        code.superview?.superview?.superview?.needsLayout = true
        both.layoutSubtreeIfNeeded()
        XCTAssertLessThanOrEqual(code.selectedRange().location, 3)
        editor.reveal(.words(1000..<1003))
        XCTAssertLessThanOrEqual(NSMaxRange(code.selectedRange()), code.raw.length)
    }

    /// 两面都有、窗口太窄只给了源码的时候，停在哪里照看得见的那一面算。
    func testStanceIsWhatIsSeen() async throws {
        let (window, code, _, editor) = try await openBoth("一\n二\n三\n四\n")
        editor.turn(to: .both)
        editor.lead(.code)
        _ = editor.settled(.code)
        window.makeFirstResponder(code)
        code.setSelectedRange(NSRange(location: 6, length: 0))
        XCTAssertEqual(editor.stance.select.location, 6)
    }

    // MARK: 几处一起改

    /// 换掉几千处，光标、书签、折着的都还在原来的地方，一步撤销。
    func testManyReplacementsKeepThePlace() async throws {
        let text = "# 甲\n\n" + String(repeating: "茶一\n", count: 5000) + "\n# 乙\n\n没有的\n"
        let (window, code, page, editor) = try await openBoth(text)
        window.makeFirstResponder(code)
        let finding = editor.finding
        finding.take(.find)
        finding.query.words = "茶"
        try await until { finding.hits.count == 5000 }
        code.toggleFlag(103)
        code.know(try Folds.Section.all(in: editor.draft.units, lines: editor.draft.lines, language: "markdown"))
        code.toggleFold(5003)
        code.setSelectedRange(NSRange(location: 5 + 302, length: 0))
        finding.filler = "咖啡"
        finding.replaceAll()
        try await until { !editor.isBusy && editor.draft.text.contains("咖啡") }
        XCTAssertEqual(code.selectedRange().location, 5 + 403)
        XCTAssertEqual(code.folds.flags, [5 + 404])
        XCTAssertTrue(code.isShut(5003))
        isSame(code, page, editor)
        editor.undoManager.undo()
        XCTAssertEqual(editor.draft.text, text)
        isSame(code, page, editor)
        XCTAssertEqual(code.selectedRange().location, 5 + 302)
    }

    /// 源码那一面后来才摆上，没动过字也能折。
    func testFoldsAreReadyWithoutTyping() async throws {
        let (_, _, editor) = try await open("# 甲\n\n一段。\n\n## 乙\n\n里面\n")
        try await Task.sleep(for: .milliseconds(600))
        let frame = CodeView.make(editor)
        editor.codeSheet = frame
        try await until { frame.view.folds.all.count == 2 }
    }

    /// 选中折着的一整节打字，字都换掉，折着的也放开。
    func testTypingOverAFold() async throws {
        let text = "# 甲\n\n一段。\n\n## 乙\n\n里面\n再一行\n\n# 丙\n\n结尾\n"
        let (window, code, page, editor) = try await openBoth(text)
        window.makeFirstResponder(code)
        code.know(try Folds.Section.all(in: editor.draft.units, lines: editor.draft.lines, language: "markdown"))
        code.toggleFold(4)
        code.setSelectedRange((text as NSString).range(of: "## 乙\n\n里面\n再一行\n\n# 丙"))
        type("换", in: code)
        XCTAssertEqual(editor.draft.text, "# 甲\n\n一段。\n\n换\n\n结尾\n")
        isSame(code, page, editor)
        XCTAssertTrue(code.folds.shut.isEmpty)
    }

    /// 同一篇开在两个窗口里一起写，谁的字都不少。
    func testTwoWindows() async throws {
        let (_, page, one) = try await open("第一行\n\n中间\n\n最后\n")
        let model = one.model
        let two = Editor(model: model, opened: try await model.library.open(one.doc), page: one.page), scroll = PageView.make(two), other = try XCTUnwrap(scroll.documentView as? PageView)
        var (mine, theirs) = (0, 0)
        for round in 0..<150 {
            if Bool.random() { page.insertText("甲", replacementRange: NSRange(location: 3, length: 0)); mine += 1 }
            if Bool.random() { other.insertText("乙", replacementRange: NSRange(location: (other.string as NSString).range(of: "最后").upperBound, length: 0)); theirs += 1 }
            if round % 3 == 0 { Task { await one.save() } }
            if round % 4 == 0 { Task { await two.save() } }
            try await Task.sleep(for: .microseconds(Int.random(in: 0...6000)))
        }
        await one.save()
        await two.save()
        try await until { one.draft.text == two.draft.text && !one.isWaiting && !two.isWaiting }
        let saved = String(decoding: try await onDisk(one), as: UTF8.self)
        for (name, words) in [("一", one.draft.text), ("二", two.draft.text), ("文件", saved)] {
            XCTAssertEqual(words.filter { $0 == "甲" }.count, mine, name)
            XCTAssertEqual(words.filter { $0 == "乙" }.count, theirs, name)
        }
        let docs = try await model.library.docs()
        XCTAssertEqual(docs.count, 1, "\(docs.map(\.path))")
        await two.close()
    }

    // MARK: 宽窄

    /// 拖宽拖窄，行重新折过，读到哪里还停在哪里。
    func testResizingKeepsTheReadingPlace() async throws {
        let text = (0..<160).map { "第 \($0) 段，" + String(repeating: "写得长一点，窄的时候要折成好几行。", count: 1 + $0 % 7) }.joined(separator: "\n\n")
        let (window, code, page, editor) = try await openBoth(text, height: 600)
        _ = editor
        let frame = try XCTUnwrap(code.enclosingScrollView?.superview), scroll = try XCTUnwrap(page.enclosingScrollView), place = (text as NSString).range(of: "第 90 段").location
        code.show(NSRange(location: place, length: 0), atTop: true)
        page.show(NSRange(location: place, length: 0), atTop: true)
        for width in [480.0, 760, 330, 640, 900] {
            (frame.frame.size.width, scroll.frame.size.width) = (width, width)
            window.contentView?.layoutSubtreeIfNeeded()
            try await Task.sleep(for: .milliseconds(80))
            XCTAssertEqual(code.perch.place, place, "源码，宽 \(width)")
            XCTAssertEqual(page.perch.place, place, "排版，宽 \(width)")
        }
    }

    /// 一行十万个字，跳到中间、在中间打字，看见的都是光标在的那一截。
    func testLongLineStaysPut() async throws {
        let text = String(repeating: "一二三四五六七八九十", count: 10_000)
        for isWrapped in [true, false] {
            let (window, code, _, editor) = try await openBoth(text, height: 600)
            code.restyle(CodeStyle(skin: .named("native"), scale: 1, isWrapped: isWrapped))
            window.contentView?.layoutSubtreeIfNeeded()
            window.makeFirstResponder(code)
            editor.lead(.code)
            for column in [50_001, 99_000, 200] {
                editor.go(line: 1, column: column)
                XCTAssertEqual(code.selectedRange().location, column - 1)
                for letter in ["字", "(", "，", "}"] {
                    type(letter, in: code)
                    let box = try XCTUnwrap(code.caretBox(at: code.selectedRange().location)), seen = code.visibleRect, origin = code.textContainerOrigin
                    XCTAssert(box.minY >= code.sight.minY - 1 && box.maxY <= code.sight.maxY + 1, "折行 \(isWrapped)，第 \(column) 列打了 \(letter)，光标在 \(box)，看得见 \(code.sight)")
                    XCTAssert(box.minX + origin.x >= seen.minX - 1 && box.minX + origin.x <= seen.maxX + 1, "折行 \(isWrapped)，第 \(column) 列打了 \(letter)，左右没跟上")
                }
            }
            XCTAssertEqual(code.string, editor.draft.text)
        }
    }

    // MARK: 来回换看法

    /// 源码和排版来回换十次，字、选中的、翻到哪里都不走样。
    func testTenTurnsDoNotDrift() async throws {
        var text = "---\ntitle: 长\n---\n\n"
        for at in 0..<120 {
            text += "## 第 \(at) 节\n\n一段写得长一点的字，有**重点**、`代码`和[[别的]]，窄的时候要折成好几行，𠮷也在。\n\n- [ ] 一条\n- 又一条\n\n"
            if at % 10 == 3 { text += "| 甲 | 乙 |\n| --- | --- |\n| 一 | 二 |\n\n```swift\nlet a = 1\n```\n\n$$\nx^2\n$$\n\n" }
        }
        let (window, code, page, editor) = try await openBoth(text, height: 600)
        window.makeFirstResponder(page)
        for section in [0, 3, 40, 77, 119] {
            let start = (text as NSString).range(of: "## 第 \(section) 节").location, select = NSRange(location: start + 12, length: 5)
            editor.reveal(start..<start, atTop: true)
            page.setSelectedRange(select)
            let first = page.perch
            for _ in 0..<5 {
                editor.turn(to: .code)
                _ = editor.settled(.code)
                XCTAssertEqual(code.selectedRange(), select)
                window.makeFirstResponder(code)
                editor.turn(to: .page)
                _ = editor.settled(.page)
                XCTAssertEqual(page.selectedRange(), select)
                window.makeFirstResponder(page)
            }
            let last = page.perch
            XCTAssertEqual(last.isEnd, first.isEnd, "第 \(section) 节，\(first) 变成 \(last)，源码那一面 \(code.perch)")
            if !first.isEnd { XCTAssertEqual(last.place, first.place, "第 \(section) 节") }
            isSame(code, page, editor)
        }
        XCTAssertEqual(editor.draft.text, text)
        XCTAssertFalse(editor.undoManager.canUndo)
    }
}
