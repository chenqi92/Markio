import AppKit
import MarkioLibrary
import MarkioText
import XCTest

@testable import Markio

/// 没存进去的字不丢，只看不改的写不了，要走的时候存得完。
@MainActor
final class KeepingTests: XCTestCase {
    private func type(_ text: String, in page: PageView) { page.insertText(text, replacementRange: NSRange(location: page.words.length, length: 0)) }

    private func file(_ editor: Editor) async throws -> URL { try await editor.model.library.url(of: editor.doc) }
    private func text(_ editor: Editor) async throws -> String { try String(contentsOf: await file(editor), encoding: .utf8) }

    /// 停一会儿再看，最多等这么久。
    private func wait(_ limit: TimeInterval = 5, _ isDone: () async throws -> Bool) async throws {
        let end = Date.now.timeIntervalSinceReferenceDate + limit
        while try await !isDone() {
            if Date.now.timeIntervalSinceReferenceDate > end { return XCTFail("等了 \(limit) 秒还没好") }
            try await Task.sleep(for: .milliseconds(50))
        }
    }

    func testUnsavedWordsComeBack() async throws {
        let (_, page, editor) = try await open("春茶\n")
        let model = editor.model, place = editor.card.place
        try await model.refresh()
        try await model.library.setReadOnly(true, place: place)
        type("一两\n", in: page)
        await editor.save()
        XCTAssertEqual(editor.trouble?.code, .readOnly)
        XCTAssertEqual(model.trouble, editor.trouble?.message)
        // 同一件事只说一次。
        model.trouble = nil
        await editor.save()
        XCTAssertNil(model.trouble)
        try await wait { model.store.rescues.count == 1 }
        let last = try await text(editor)
        XCTAssertEqual(last, "春茶\n")
        await editor.close()

        // 别处又往前面加了一行，再打开时两边都在。
        try Data("清明前\n春茶\n".utf8).write(to: await file(editor))
        let opened = try await model.library.open(editor.doc)
        let again = Editor(model: model, opened: opened, page: editor.page), scroll = PageView.make(again)
        XCTAssertEqual((scroll.documentView as? PageView)?.string.hasSuffix("一两\n"), true)
        try await wait { again.draft.text == "清明前\n春茶\n一两\n" }
        await model.setReadOnly(false, place)
        try await wait { try await self.text(again) == "清明前\n春茶\n一两\n" }
        try await wait { model.store.rescues.isEmpty && again.trouble == nil }
        await again.close()
    }

    /// 改回了原样，就没有要留的了。
    func testNothingIsKeptAfterChangingBack() async throws {
        let (_, page, editor) = try await open("春茶\n")
        try await editor.model.library.setReadOnly(true, place: editor.card.place)
        type("一两", in: page)
        await editor.save()
        XCTAssertNotNil(editor.trouble)
        await editor.letGo()
        XCTAssertNil(editor.trouble)
        XCTAssertEqual(page.string, "春茶\n")
        let rescues = await editor.model.library.rescues
        XCTAssert(rescues.isEmpty)
    }

    func testLockedPageOnlyReads() async throws {
        let (window, page, editor) = try await open("- [ ] 浇花\n")
        try await editor.model.refresh()
        XCTAssertFalse(editor.isLocked)
        type("- [ ] 取快递\n", in: page)
        // 手上写到一半的先存好，再锁上。
        await editor.model.setReadOnly(true, editor.card.place)
        XCTAssert(editor.isLocked)
        let saved = try await text(editor)
        XCTAssertEqual(saved, "- [ ] 浇花\n- [ ] 取快递\n")
        page.lock(true)
        XCTAssert(window.makeFirstResponder(page))
        XCTAssertFalse(editor.isWriting)
        editor.check(at: 0)
        editor.replace(with: "没了")
        page.undo(nil)
        page.insertTab(nil)
        page.pasteAsPlainText(nil)
        // 写不了的时候按 tab 是去下一处，再点回来。
        XCTAssert(window.makeFirstResponder(page))
        XCTAssertFalse(editor.insert(files: [URL(filePath: "/图.png")]))
        XCTAssertEqual(page.string, saved)
        XCTAssertFalse(editor.undoManager.canUndo)
        page.lock(false)
        XCTAssert(editor.isWriting)
        await editor.model.setReadOnly(false, editor.card.place)
        editor.check(at: 0)
        XCTAssertEqual(page.string, "- [x] 浇花\n- [ ] 取快递\n")
    }

    /// 一直不停手，隔几秒也存一次。
    func testKeepsSavingWhileTyping() async throws {
        let (_, page, editor) = try await open("")
        let start = ContinuousClock.now
        while start.duration(to: .now) < .milliseconds(5_600) {
            type("字", in: page)
            try await Task.sleep(for: .milliseconds(200))
        }
        let saved = try await text(editor)
        XCTAssertGreaterThan(saved.count, 15)
    }

    func testLeavingSavesEverything() async throws {
        let (_, page, editor) = try await open("春茶\n")
        type("最后几个字\n", in: page)
        await editor.model.store.leave(within: .seconds(5))
        let saved = try await text(editor)
        XCTAssertEqual(saved, "春茶\n最后几个字\n")
    }

    func testStopsWaitingInTime() async {
        let start = ContinuousClock.now
        let isDone = await within(.milliseconds(200)) { try? await Task.sleep(for: .seconds(20)) }
        XCTAssertFalse(isDone)
        XCTAssertLessThan(start.duration(to: .now), .seconds(2))
    }

    func testSecretsAreNotReadAloud() async throws {
        let (window, page, editor) = try await open("前面\n\n```server\nhost: nas\npassword: 春天的茶\n```\n\n后面\n")
        window.makeFirstResponder(nil)
        editor.isWriting = false
        page.layoutSubtreeIfNeeded()
        let spoken = try XCTUnwrap(page.accessibilityValue())
        XCTAssert(spoken.contains("前面") && spoken.contains("后面"))
        XCTAssertFalse(spoken.contains("春天的茶"), spoken)
        XCTAssertEqual(spoken.utf16.count, page.words.length)
        let whole = page.accessibilityAttributedString(for: NSRange(location: 0, length: page.words.length))
        XCTAssertEqual(whole?.string, spoken)
    }

    /// 链接写明了哪一节，打开就翻到那里。
    func testGoesToTheSection() async throws {
        let text = "# 部署\n\n" + String(repeating: "一行。\n\n", count: 60) + "## 回滚\n\n先停写。\n"
        let (_, page, editor) = try await open(text, height: 400)
        editor.reveal(.heading("回滚"))
        XCTAssertEqual(page.selectedRange().location, (text as NSString).range(of: "## 回滚").location)
        page.setSelectedRange(NSRange(location: 0, length: 0))
        editor.reveal(.heading("没有这一节"))
        XCTAssertEqual(page.selectedRange().location, 0)
    }

    // MARK: 自己按 ⌘S 才存

    private func byHand(_ work: () async throws -> Void) async rethrows {
        UserDefaults.standard.set(false, forKey: "savesItself")
        defer { UserDefaults.standard.removeObject(forKey: "savesItself") }
        try await work()
    }

    /// 平时只留底稿；别处改了、撤销回原样，都不算有没存的。
    func testSavingByHand() async throws {
        try await byHand {
            let (_, page, editor) = try await open("春茶\n"), library = editor.model.library
            try await write("清明前\n春茶\n", over: editor)
            try await until { editor.draft.text == "清明前\n春茶\n" }
            try await Task.sleep(for: .milliseconds(1200))
            XCTAssertFalse(editor.isWaiting, "只是别处改了")
            type("一两\n", in: page)
            await editor.save()
            var kept = await library.rescues
            XCTAssertEqual(kept.map(\.text), [page.string])
            XCTAssertTrue(editor.isWaiting)
            var saved = try await text(editor)
            XCTAssertEqual(saved, "清明前\n春茶\n")
            editor.undoManager.undo()
            XCTAssertEqual(editor.draft.text, "清明前\n春茶\n")
            await editor.save()
            XCTAssertFalse(editor.isWaiting, "撤销回了原样")
            kept = await library.rescues
            XCTAssertEqual(kept.count, 0)
            type("二两\n", in: page)
            await editor.saveNow()
            saved = try await text(editor)
            XCTAssertEqual(saved, page.string)
            XCTAssertFalse(editor.isWaiting)
            type("三两\n", in: page)
            await editor.save()
            await editor.discard()
            XCTAssertEqual(page.string, saved)
            XCTAssertFalse(editor.isWaiting)
            kept = await library.rescues
            XCTAssertEqual(kept.count, 0)
        }
    }

    // MARK: 别处也在改

    /// 同一行两边改得不一样：我写的留在这一篇，别处的另存一份，一个字都不少。
    func testClashKeepsBoth() async throws {
        let (_, page, editor) = try await open("春茶\n"), library = editor.model.library
        page.insertText("一两", replacementRange: NSRange(location: 2, length: 0))
        try Data("春茶三两\n".utf8).write(to: await file(editor))
        await editor.save()
        try await wait { !editor.isWaiting }
        let mine = try await text(editor)
        XCTAssertEqual(mine, "春茶一两\n")
        XCTAssertEqual(page.string, mine)
        var others: [String] = []
        for card in try await library.docs() where card.id != editor.doc { others.append(try await library.open(card.id).text) }
        XCTAssertEqual(others, ["春茶三两\n"])
    }

    /// 放回以前的一版，算一步撤销，放回之前的那一版也还在。
    func testOldVersionComesBack() async throws {
        let (_, page, editor) = try await open("第一版\n"), library = editor.model.library
        page.insertText("又", replacementRange: NSRange(location: 0, length: 0))
        await editor.save()
        let old = try await library.history(of: editor.doc)
        let first = try XCTUnwrap(old.first { $0.text == "第一版\n" })
        editor.replace(with: first.text)
        await editor.save()
        var saved = try await text(editor)
        XCTAssertEqual(saved, "第一版\n")
        XCTAssertEqual(page.string, saved)
        editor.undoManager.undo()
        await editor.save()
        saved = try await text(editor)
        XCTAssertEqual(saved, "又第一版\n")
    }

    /// 写到一半没了权限：原件不动，字留在底稿里；权限回来，正好存进去一次。
    func testLosingPermission() async throws {
        let (_, page, editor) = try await open("春茶\n"), url = try await file(editor), folder = url.deletingLastPathComponent().path(percentEncoded: false)
        let lock = { (isOn: Bool) in try FileManager.default.setAttributes([.posixPermissions: isOn ? 0o555 : 0o755], ofItemAtPath: folder) }
        try lock(true)
        defer { try? lock(false) }
        type("一两\n", in: page)
        await editor.save()
        XCTAssertNotNil(editor.trouble)
        XCTAssertEqual(try String(contentsOf: url, encoding: .utf8), "春茶\n")
        let kept = await editor.model.library.rescues
        XCTAssertEqual(kept.map(\.text), ["春茶\n一两\n"])
        try lock(false)
        await editor.saveNow()
        XCTAssertNil(editor.trouble)
        XCTAssertEqual(try String(contentsOf: url, encoding: .utf8), "春茶\n一两\n")
        let left = await editor.model.library.rescues
        XCTAssertEqual(left.count, 0)
    }

    /// 打完马上关掉、换走、退出，最后一段正好在一次；写到一半别处给它改了名，也存到新名字那里。
    func testLastWordsAreSavedOnce() async throws {
        for way in 0..<4 {
            let (window, page, editor) = try await open("春茶\n"), library = editor.model.library
            var url = try await file(editor)
            for at in 0..<20 { type("第\(at)行\n", in: page) }
            switch way {
            case 0: await editor.close()
            case 1:
                window.contentView = nil
                await editor.save()
            case 2: await editor.model.store.leave(within: .seconds(5))
            default:
                let new = url.deletingLastPathComponent().appending(path: "改了名.md")
                try FileManager.default.moveItem(at: url, to: new)
                url = new
                await editor.save()
            }
            let want = "春茶\n" + (0..<20).map { "第\($0)行\n" }.joined()
            XCTAssertEqual(try String(contentsOf: url, encoding: .utf8), want, "第 \(way) 种")
            let docs = try await library.docs()
            XCTAssertEqual(docs.count, 1, "第 \(way) 种")
        }
    }

    // MARK: 编码

    /// 没存进去的时候换一种编码重读，手上的字不能没了。
    func testRereadingKeepsUnsavedWords() async throws {
        let (_, page, editor) = try await open("春茶\n")
        try await editor.model.library.setReadOnly(true, place: editor.card.place)
        type("一两\n", in: page)
        await editor.save()
        XCTAssertNotNil(editor.trouble)
        await editor.reread(as: .utf8)
        XCTAssertEqual(editor.draft.text, "春茶\n一两\n")
        XCTAssertTrue(editor.isWaiting)
        try await editor.model.library.setReadOnly(false, place: editor.card.place)
        try await byHand {
            type("二两\n", in: page)
            await editor.reread(as: .utf16LE)
            XCTAssertEqual(editor.draft.text, "春茶\n一两\n二两\n")
            let saved = try await text(editor)
            XCTAssertEqual(saved, "春茶\n", "没按过 ⌘S，不能替人写进文件")
        }
    }

    /// 改编码的那一会儿里打的字，也要存进去。
    func testTypingWhileRecoding() async throws {
        let (_, page, editor) = try await open(String(repeating: "一行差不多这么长的字\n", count: 20_000))
        for round in 0..<40 {
            let work = Task { await editor.recode(Coding(.utf8, round % 2 == 0 ? .crlf : .lf)) }
            try await Task.sleep(for: .microseconds(round * 400))
            page.insertText("新", replacementRange: NSRange(location: 0, length: 0))
            await work.value
            XCTAssertNil(editor.model.trouble)
            if editor.draft.text.prefix(round + 1) != String(repeating: "新", count: round + 1) { return XCTFail("第 \(round) 次") }
        }
        try await wait(8) { !editor.isWaiting }
        let saved = try await text(editor)
        XCTAssertEqual(saved.prefix(40), String(repeating: "新", count: 40)[...])
        XCTAssertFalse(saved.utf8.contains(13))
    }

    /// 有字存不进原来的编码：原件和底稿都在，说清楚是哪个字，照它说的改存成 UTF-8 就好了。
    func testLetterThatDoesNotFit() async throws {
        let home = FileManager.default.temporaryDirectory.appending(path: UUID().uuidString), url = home.appending(path: "旧.txt")
        try FileManager.default.createDirectory(at: home, withIntermediateDirectories: true)
        let old = try TextCodec.encode("第一行原稿\r\n今天读书，明天写字。\r\n", as: .gb18030)
        try old.write(to: url)
        let model = try AppModel(Store(home: home.appending(path: "home"), files: home.appending(path: "files"), device: "测试"))
        let opened = await model.open(url), doc = try XCTUnwrap(opened)
        let editor = Editor(model: model, opened: try await model.library.open(doc), page: PageStyle(skin: .named("native"), room: 760, isCompact: false))
        XCTAssertEqual(editor.coding, Coding(.gb18030, .crlf))
        let frame = CodeView.make(editor)
        editor.codeSheet = frame
        frame.view.setSelectedRange(NSRange(location: 0, length: 0))
        type("\u{E5E5}", in: frame.view)
        await editor.save()
        XCTAssertEqual(editor.trouble?.code, .unencodable)
        XCTAssertEqual(try Data(contentsOf: url), old)
        let kept = await model.library.rescues
        XCTAssertEqual(kept.map(\.text), [editor.draft.text])
        await editor.recode(Coding(.utf8, .crlf))
        XCTAssertNil(editor.trouble)
        XCTAssertEqual(try Data(contentsOf: url), Data("\u{E5E5}第一行原稿\r\n今天读书，明天写字。\r\n".utf8))
        let left = await model.library.rescues
        XCTAssertEqual(left.count, 0)
        await editor.close()
        await model.library.stop()
    }

    // MARK: 去哪一栏

    func testGoingSomewhereClosesThePage() async throws {
        let (_, _, editor) = try await open("字")
        let model = editor.model
        try await model.refresh()
        model.show(editor.doc)
        model.go(to: .todos)
        XCTAssertNil(model.doc)
        // 从搜索点进标签，还算在搜索里。
        model.go(to: .search)
        model.section = .tag("茶")
        XCTAssertEqual(model.root, .search)
        XCTAssert(model.docs(in: .tag("茶")).isEmpty)
    }

    func testNewDocsGoWhereTheyCanBeWritten() async throws {
        let (_, _, editor) = try await open("字")
        let model = editor.model, locked = editor.card.place
        let other = try await model.library.addOwn(name: "能写的")
        await model.setReadOnly(true, locked)
        model.section = .place(locked)
        XCTAssertNil(model.room(in: model.section))
        await model.newDoc()
        let card = try XCTUnwrap(model.doc.flatMap(model.card))
        XCTAssertEqual(card.place, other.id)
        await model.setReadOnly(true, other.id)
        await model.today()
        XCTAssertEqual(model.trouble, "没有能写的来源，先添加一个文件夹")
    }

    /// 原来的来源断开了，没存进去的字另写一篇。
    func testRescueIsRebuiltElsewhere() async throws {
        let (_, page, editor) = try await open("春茶\n")
        let model = editor.model
        try await model.refresh()
        // 平常由窗口自己来登记，断开来源时才知道要让哪几个让开。
        model.store.windows.add(model)
        let place = try XCTUnwrap(model.places.first)
        try await model.library.setReadOnly(true, place: place.id)
        type("一两\n", in: page)
        await editor.save()
        let other = try await model.library.addOwn(name: "随手记")
        try await model.refresh()
        model.show(editor.doc)
        await model.leave(place)
        XCTAssertNil(model.doc)
        let one = try XCTUnwrap(model.store.rescues.first)
        await model.resume(one)
        let card = try XCTUnwrap(model.doc.flatMap(model.card))
        XCTAssertEqual(card.place, other.id)
        let text = try await model.library.open(card.id).text
        XCTAssertEqual(text, "春茶\n一两\n")
        try await wait { model.store.rescues.isEmpty }
    }

    /// 卡住的那张图不能让后面的都画不出来。写错了的不算卡住。
    func testDiagramsRecover() async {
        let skin = Skin.named("native")
        let bad = await Diagrams.shared.picture("这不是图表", skin: skin, size: 17)
        XCTAssertNil(bad)
        let good = await Diagrams.shared.picture("flowchart LR\n  A --> B", skin: skin, size: 17)
        XCTAssertNotNil(good)
    }
}
