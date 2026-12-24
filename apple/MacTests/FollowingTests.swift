import AppKit
import MarkioLibrary
import MarkioText
import SwiftUI
import XCTest

@testable import Markio

/// 标题换了说法，指着它的链接跟着走；带走几篇。
@MainActor
final class FollowingTests: XCTestCase {
    private static let tea = "# 茶\n\n## 水温\n\n八十五度。\n\n## 冲泡\n\n三分钟。\n"

    /// 一篇开着，另一篇里有两处指着它的“水温”。
    private func start() async throws -> (page: PageView, editor: Editor, other: DocID) {
        let (_, page, editor) = try await open(Self.tea)
        let other = try await editor.model.library.create(in: editor.card.place, folder: "", name: "笔记", text: "[[记#水温]] 和 [看这里](记.md#水温)\n")
        try await until { editor.titles?.count == 3 }
        return (page, editor, other.id)
    }

    private func swap(_ old: String, _ new: String, _ page: PageView) {
        // 像人那样选中了再打，光标留在这一行。
        page.setSelectedRange((page.string as NSString).range(of: old))
        page.insertText(new, replacementRange: NSRange(location: NSNotFound, length: 0))
    }

    private func text(_ id: DocID, _ editor: Editor) async throws -> String { try await editor.model.library.open(id, quietly: true).text }

    func testAsksOnceTheTitleIsLeft() async throws {
        let (page, editor, other) = try await start()
        swap("水温", "冲泡的水温", page)
        await editor.saveNow()
        // 光标还在这一行，也许还没改完。
        try await until { editor.waitsForTitles }
        try await Task.sleep(for: .milliseconds(300))
        XCTAssertNil(editor.offer)
        page.setSelectedRange(NSRange(location: (page.string as NSString).length, length: 0))
        try await until { editor.offer != nil }
        let offer = try XCTUnwrap(editor.offer)
        XCTAssertEqual(offer.links, 2)
        XCTAssertEqual(offer.old, "水温")
        // 只是问，没点就一个字都不写。
        var now = try await text(other, editor)
        XCTAssertEqual(now, "[[记#水温]] 和 [看这里](记.md#水温)\n")
        let plan = try await editor.model.library.retitling(offer.doc, was: try XCTUnwrap(offer.was)), report = await editor.model.library.retitle(plan)
        XCTAssertEqual(report.count, 2)
        now = try await text(other, editor)
        XCTAssertEqual(now, "[[记#冲泡的水温]] 和 [看这里](记.md#冲泡的水温)\n")
        editor.forgetTitles()
        editor.refreshState()
        try await Task.sleep(for: .milliseconds(700))
        XCTAssertNil(editor.offer, "问过了不再问")
        _ = await editor.model.library.undo(report)
        now = try await text(other, editor)
        XCTAssertEqual(now, "[[记#水温]] 和 [看这里](记.md#水温)\n")
    }

    func testOfferGoesAway() async throws {
        let (page, editor, _) = try await start()
        swap("水温", "热水", page)
        await editor.saveNow()
        page.setSelectedRange(NSRange(location: (page.string as NSString).length, length: 0))
        try await until { editor.offer != nil }
        // 又改回去了，链接没断。
        swap("热水", "水温", page)
        await editor.saveNow()
        page.setSelectedRange(NSRange(location: (page.string as NSString).length, length: 0))
        try await until { editor.offer == nil }
        // 没有人指着的，不问。
        swap("冲泡", "怎么泡", page)
        await editor.saveNow()
        page.setSelectedRange(NSRange(location: (page.string as NSString).length, length: 0))
        try await until { editor.titles?.last?.text == "怎么泡" }
        XCTAssertNil(editor.offer)
    }

    func testKeepsQuietWhenUnsure() async throws {
        let (page, editor, _) = try await start()
        // 少了一个，认不出谁是谁。
        swap("## 水温\n", "", page)
        await editor.saveNow()
        try await until { editor.titles?.count == 2 }
        XCTAssertNil(editor.offer)
        // 一口气改了两个。
        page.insertText("# 茶叶\n\n## 冲水\n", replacementRange: NSRange(location: 0, length: (page.string as NSString).length))
        await editor.saveNow()
        try await until { editor.titles?.first?.text == "茶叶" }
        XCTAssertNil(editor.offer)
    }

    /// 别处改的标题，链接由那边跟着改。
    func testOthersTitlesAreTheirs() async throws {
        let (page, editor, _) = try await start()
        try await write(Self.tea.replacingOccurrences(of: "## 水温", with: "## 热水"), over: editor)
        try await until { page.string.contains("## 热水") }
        try await until { editor.titles?.contains { $0.text == "热水" } == true }
        try await Task.sleep(for: .milliseconds(500))
        XCTAssertNil(editor.offer)
    }

    // MARK: 两张单子的样子

    private func library() async throws -> AppModel {
        let root = FileManager.default.temporaryDirectory.appending(path: "follow-\(UUID().uuidString)")
        let files = [
            "资料/项目/周报.md": "# 周报\n\n![图](图/1.png) [[计划#目标]] ![网上](https://example.com/a.png)\n\n```server\npassword: NOPE\n```\n",
            "资料/项目/计划.md": "# 计划\n\n## 目标\n\n[[没带的]]\n", "资料/没带的.md": "# 没带的\n\n[[计划#目标]] 和 [目标](项目/计划.md#目标)\n",
        ]
        for (path, text) in files {
            let url = root.appending(path: path)
            try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try Data(text.utf8).write(to: url)
        }
        try FileManager.default.createDirectory(at: root.appending(path: "资料/项目/图"), withIntermediateDirectories: true)
        try Data(count: 40_000).write(to: root.appending(path: "资料/项目/图/1.png"))
        let store = try Store(home: root.appending(path: "home"), files: root.appending(path: "files"), device: "测试")
        _ = try await store.library.addFolder(root.appending(path: "资料"), name: nil)
        await store.begin()
        try await store.library.refresh(store.places[0].id)
        addTeardownBlock { @MainActor in
            await store.library.stop()
            try? FileManager.default.removeItem(at: root)
        }
        return AppModel(store)
    }

    private func show(_ view: some View, _ name: String, isDark: Bool = false) async throws {
        let window = NSWindow(contentViewController: NSHostingController(rootView: view.themed(with: .named("native"), shade: isDark ? .dark : .light)))
        window.isReleasedWhenClosed = false
        window.appearance = NSAppearance(named: isDark ? .darkAqua : .aqua)
        window.orderFront(nil)
        try await Task.sleep(for: .milliseconds(1200))
        if let frame = window.contentView?.superview, let map = frame.bitmapImageRepForCachingDisplay(in: frame.bounds) {
            frame.cacheDisplay(in: frame.bounds, to: map)
            try keep(map.representation(using: .png, properties: [:]), name + ".png")
        }
        window.close()
    }

    func testFolderGoesWhole() async throws {
        let model = try await library(), place = model.places[0].id
        await model.handOff([Where(place: place, path: "项目")])
        let ask = try XCTUnwrap(model.handing)
        XCTAssertEqual(ask.docs.count, 2)
        XCTAssertEqual(ask.name, "项目")
        let plan = try await model.library.outgoing(ask.docs)
        XCTAssertEqual(plan.files.map(\.goal), ["周报.md", "计划.md", "图/1.png"])
        XCTAssertEqual(plan.secrets, 1)
        try await show(HandoffSheet(ask: ask).environment(model), "带走")
        try await show(HandoffSheet(ask: ask).environment(model), "带走-夜", isDark: true)
        let doc = try XCTUnwrap(ask.docs.last)
        try await show(RetitleSheet(ask: RetitleAsk(doc: doc, at: 1, old: "目标")).environment(model), "改标题")
        let opened = try await model.library.open(doc), was = analyze(opened.text).headings
        _ = try await model.library.save(doc, text: opened.text.replacingOccurrences(of: "## 目标", with: "## 今年的目标"), from: opened.version)
        try await show(RetitleSheet(ask: RetitleAsk(doc: doc, at: 1, old: "目标", was: was, links: 3)).environment(model), "改标题-已经改了", isDark: true)
    }
}
