import AppKit
import MarkioLibrary
import MarkioText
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

    /// 只列同一处来源里的；同名的写明在哪里，挑中哪一篇就真的连到哪一篇。
    func testLinksPointWhereTheySay() async throws {
        let (window, page, editor) = try await open(""), library = editor.model.library, place = editor.card.place
        let other = try await library.addOwn(name: "别处")
        for (folder, name, room) in [("", "周报", place), ("项目", "周报", place), ("归档", "独一份", place), ("", "C#和[别的]", place), ("", "别处的周报", other.id)] {
            _ = try await library.create(in: room, folder: folder, name: name, text: "# \(name)\n")
        }
        try await editor.model.refresh()
        XCTAssert(window.makeFirstResponder(page))
        let cards = editor.model.docs.filter { $0.place == place && $0.id != editor.doc }
        XCTAssertEqual(cards.count, 4)
        for card in cards {
            page.setSelectedRange(NSRange(location: 0, length: page.words.length))
            type("见 [[" + card.name.prefix(2), in: page)
            XCTAssertFalse(editor.choices.contains { $0.name == "别处的周报" }, "别的来源里的连不过去")
            let same = editor.choices.filter { $0.name == card.name }
            XCTAssertEqual(Set(same.map(\.id)).count, same.count)
            let choice = try XCTUnwrap(same.count == 1 ? same[0] : same.first { $0.note == (card.folder.isEmpty ? "测试" : card.folder) }, "\(same.map(\.note))")
            editor.choose(choice)
            let link = try XCTUnwrap(analyze(page.string).links.first, page.string)
            let found = try await library.follow(link.target, from: editor.doc)
            XCTAssertEqual(found.map(\.path), [card.path], page.string)
            XCTAssertEqual(page.selectedRange().location, page.words.length)
        }
        XCTAssertEqual(page.string.contains("[["), !page.string.contains("]("))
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

    /// 贴进来的图放在旁边的“附件”里，同名的不盖掉前面的，重开还看得到。
    func testPastedPicturesAreKept() async throws {
        let (window, page, editor) = try await open("图：\n"), board = ownBoard()
        XCTAssert(window.makeFirstResponder(page))
        page.setSelectedRange(NSRange(location: page.words.length, length: 0))
        for color in [NSColor.red, .blue, .green] {
            board.clearContents()
            board.writeObjects([NSImage(size: NSSize(width: 40, height: 20), flipped: false) { color.setFill(); $0.fill(); return true }])
            page.paste(nil)
        }
        let targets = { page.string.components(separatedBy: "![").dropFirst().compactMap { $0.split(separator: "(").last?.split(separator: ")").first.map(String.init) } }
        try await until { targets().count == 3 }
        XCTAssertEqual(Set(targets()).count, 3, page.string)
        XCTAssert(targets().allSatisfy { $0.hasPrefix("附件/") }, page.string)
        await editor.save()
        let again = Editor(model: editor.model, opened: try await editor.model.library.open(editor.doc), page: editor.page)
        XCTAssertEqual(again.draft.text, page.string)
        var bytes: [Data] = []
        for target in targets() {
            let found = await again.pictures.bytes(target)
            bytes.append(try XCTUnwrap(found, target).bytes)
        }
        XCTAssertEqual(Set(bytes).count, 3)
        await again.close()
    }

    /// 贴进来的照原样放，不替人配括号、不缩进；一步撤销。
    func testPastingIsPlain() async throws {
        let (window, code, page, editor) = try await openBoth("甲\n"), board = ownBoard()
        for view in [code, page] as [NSTextView] {
            window.makeFirstResponder(view)
            for text in ["(", "\n", "\t", "if a {\n  b\n}\n", "𠮷e\u{301}\r\n"] {
                view.setSelectedRange(NSRange(location: 1, length: 0))
                board.clearContents()
                board.setString(text, forType: .string)
                view.paste(nil)
                XCTAssertEqual(editor.draft.text, "甲" + text.replacingOccurrences(of: "\r\n", with: "\n") + "\n", "换行照这一篇的来")
                isSame(code, page, editor)
                editor.undoManager.undo()
                XCTAssertEqual(editor.draft.text, "甲\n")
            }
        }
    }

    /// 列表接着往下，空的一项就停；表格里按 tab 走格子，到头了多一行；代码里回车接着缩进。
    func testKeysInBlocks() async throws {
        let (window, page, editor) = try await open("")
        XCTAssert(window.makeFirstResponder(page))
        func put(_ text: String, at words: String? = nil) {
            page.setSelectedRange(NSRange(location: 0, length: page.words.length))
            page.insertText(text, replacementRange: NSRange(location: NSNotFound, length: 0))
            let place = words.map { NSMaxRange((text as NSString).range(of: $0)) } ?? page.words.length
            page.setSelectedRange(NSRange(location: place, length: 0))
        }
        put("- [ ] 浇花")
        page.insertNewline(nil)
        type("取快递", in: page)
        page.insertTab(nil)
        XCTAssertEqual(page.string, "- [ ] 浇花\n  - [ ] 取快递")
        page.insertBacktab(nil)
        XCTAssertEqual(page.string, "- [ ] 浇花\n- [ ] 取快递")
        page.insertNewline(nil)
        page.insertNewline(nil)
        type("完", in: page)
        XCTAssertEqual(page.string, "- [ ] 浇花\n- [ ] 取快递\n\n完")
        put("1. 一\n2. 二", at: "一")
        page.insertNewline(nil)
        type("新", in: page)
        XCTAssertEqual(page.string, "1. 一\n2. 新\n3. 二")
        put("| 甲 | 乙 |\n| --- | --- |\n| 一 | 二 |", at: "| 甲")
        for word in ["乙", "一", "二"] {
            page.insertTab(nil)
            XCTAssertEqual((page.string as NSString).substring(with: page.selectedRange()), word)
        }
        page.insertBacktab(nil)
        XCTAssertEqual((page.string as NSString).substring(with: page.selectedRange()), "一")
        page.insertTab(nil)
        page.insertTab(nil)
        type("三", in: page)
        XCTAssertEqual(page.string.components(separatedBy: "\n").filter { $0.hasPrefix("|") }.count, 4)
        XCTAssert(page.string.contains("| 三 |"), page.string)
        put("```swift\nif a {\n    b\n```", at: "    b")
        page.insertNewline(nil)
        type("c", in: page)
        XCTAssertEqual(page.string, "```swift\nif a {\n    b\n    c\n```")
        XCTAssertEqual(page.string, editor.draft.text)
    }

    /// 光标进到哪一段，哪一段的记号就露出来，出去就收起来；没写完、写错的照原文放着。
    func testMarkersShowAtTheCaret() async throws {
        // 每一样：原文、收起来的记号、光标放在哪几个字里。
        let kinds: [(text: String, mark: String, inside: String)] = [
            ("看**重点**在这", "**", "重点"), ("看*强调*在这", "*", "强调"), ("看~~删掉~~在这", "~~", "删掉"), ("看==划线==在这", "==", "划线"), ("看`代码`在这", "`", "代码"),
            ("看[官网](https://example.com/a)在这", "[", "官网"), ("看[[周报|上周]]在这", "[[周报|", "上周"), ("## 小节", "## ", "小节"), ("### 小小节", "### ", "小小节"),
        ]
        for (text, mark, inside) in kinds {
            let whole = "头一段。\n\n\(text)\n\n末一段。\n", (window, page, editor) = try await open(whole)
            XCTAssert(window.makeFirstResponder(page))
            let place = (whole as NSString).range(of: mark).location, inner = (whole as NSString).range(of: inside)
            /// 收起来的记号不占地方。
            func width() -> CGFloat {
                let font = page.words.attribute(.font, at: place, effectiveRange: nil) as? NSFont
                return font?.pointSize ?? 0
            }
            page.setSelectedRange(NSRange(location: 1, length: 0))
            XCTAssertLessThan(width(), 2, "\(text)：光标在外面，记号要收起来")
            page.setSelectedRange(NSRange(location: inner.location + 1, length: 0))
            XCTAssertGreaterThan(width(), 8, "\(text)：光标在里面，记号要露出来")
            type("字", in: page)
            XCTAssertGreaterThan(width(), 8, "\(text)：打着字，记号还露着")
            page.setSelectedRange(NSRange(location: page.words.length, length: 0))
            XCTAssertLessThan(width(), 2, "\(text)：走开了，记号要收起来")
            XCTAssertEqual(page.string, (whole as NSString).replacingCharacters(in: NSRange(location: inner.location + 1, length: 0), with: "字"))
            XCTAssertEqual(page.string, editor.draft.text)
        }
        // 没收尾、嵌错了的，一个字都不少，也不收起什么。
        for text in ["看**重点在这", "看`代码在这", "[官网](https://", "[[周报", "$$\nx^2", "| 甲 | 乙 |\n| 一 |", "```swift\nlet a", "####### 七个"] {
            let (_, page, editor) = try await open("头。\n\n" + text)
            XCTAssertEqual(page.string, "头。\n\n" + text)
            page.setSelectedRange(NSRange(location: 0, length: 0))
            let place = 4, font = page.words.attribute(.font, at: place, effectiveRange: nil) as? NSFont
            if !text.hasPrefix("```"), !text.hasPrefix("$$") { XCTAssertGreaterThan(font?.pointSize ?? 0, 8, text) }
            page.setSelectedRange(NSRange(location: page.words.length, length: 0))
            type("续", in: page)
            XCTAssertEqual(page.string, "头。\n\n" + text + "续")
            XCTAssertEqual(page.string, editor.draft.text)
        }
    }

    /// 没有字的命中、写错的正则、空文件、过了头的行号，都停得下来，不越界。
    func testOddSearchesAndPlaces() async throws {
        let (window, code, page, editor) = try await openBoth("一\n\n三\r\n四")
        window.makeFirstResponder(code)
        let finding = editor.finding
        finding.take(.replace)
        finding.query = Query("^", isRegex: true)
        try await until { finding.hits.count == 4 }
        for _ in 0..<9 { finding.go(back: false) }
        for _ in 0..<9 { finding.go(back: true) }
        finding.filler = "> "
        finding.replaceAll()
        XCTAssertEqual(editor.draft.text, "> 一\n> \n> 三\r\n> 四")
        isSame(code, page, editor)
        editor.undoManager.undo()
        XCTAssertEqual(editor.draft.text, "一\n\n三\r\n四")
        finding.query = Query("(", isRegex: true)
        XCTAssertNotNil(finding.failure)
        finding.replaceAll()
        XCTAssertEqual(editor.draft.text, "一\n\n三\r\n四")
        finding.close()
        // 只在选中的里面换。
        code.setSelectedRange(NSRange(location: 0, length: 3))
        finding.take(.find)
        finding.toggleScope()
        finding.query = Query("$", isRegex: true)
        try await until { !finding.hits.isEmpty }
        XCTAssert(finding.hits.allSatisfy { $0.range.upperBound <= 3 }, "\(finding.hits)")
        finding.close()
        for (line, column, place) in [(3, 2, 4), (99, 1, 7), (-4, 0, 0), (1, 99, 1), (4, 1, 6)] {
            editor.go(line: line, column: column)
            XCTAssertEqual(code.selectedRange().location, place, "\(line):\(column)")
        }
        try await until { editor.caret == Editor.Caret(line: 4, column: 1, picked: 0, count: 1, place: 6) }
        // 选中几个字，换行不算；几处一起选的加在一起。
        code.setSelectedRange(NSRange(location: 0, length: 6))
        try await until { editor.caret.picked == 2 && editor.caret.line == 4 && editor.caret.column == 1 }
        code.hold(Carets([0..<1, 3..<4, 6..<7]))
        try await until { editor.caret.picked == 3 && editor.caret.count == 3 }
        // 一个字都没有。
        editor.replace(with: "")
        isSame(code, page, editor)
        for tool in [LineTool.moveDown, .duplicate, .unique, .sort, .delete, .reverse] {
            editor.run(tool)
            while editor.undoManager.canUndo, !editor.draft.text.isEmpty { editor.undoManager.undo() }
            isSame(code, page, editor)
        }
        editor.go(line: 5, column: 5)
        XCTAssertEqual(code.selectedRange().location, editor.draft.text.utf16.count)
    }

    func testBiggerWords() async throws {
        let (_, page, editor) = try await open("字")
        let before = editor.page.size
        editor.zoom = 1.5
        XCTAssertEqual(editor.page.size, before * 1.5, accuracy: 0.6)
        XCTAssertEqual((page.textStorage?.attribute(.font, at: 0, effectiveRange: nil) as? NSFont)?.pointSize ?? 0, editor.page.size, accuracy: 0.1)
    }
}
