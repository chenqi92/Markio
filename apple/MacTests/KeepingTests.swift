import AppKit
import MarkioLibrary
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

    // MARK: 去哪一栏

    func testGoingSomewhereClosesThePage() async throws {
        let (_, _, editor) = try await open("字")
        let model = editor.model
        try await model.refresh()
        model.show(editor.doc)
        model.go(to: .todos)
        XCTAssertNil(model.doc)
        // 并排的时候正文留着。
        (model.isSplit, model.doc) = (true, editor.doc)
        model.go(to: .all)
        XCTAssertEqual(model.doc, editor.doc)
        model.go(to: .shelf)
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
