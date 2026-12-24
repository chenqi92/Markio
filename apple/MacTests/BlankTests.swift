import AppKit
import MarkioLibrary
import SwiftUI
import XCTest

@testable import Markio

/// 看得见的每一行都真的画出来了。在真的主窗口里看，光标落进去的那一行最容易空着。
@MainActor
final class BlankTests: XCTestCase {
    private static let notes = "# 会议纪要\n\n三月的第一次例会，来了五个人。\n\n## 结论\n\n- [ ] 写进清单\n- 再约\n\n> 一句引用\n\n| 甲 | 乙 |\n| --- | --- |\n| 一 | 二 |\n\n末尾。\n"

    private func start(_ isDark: Bool) async throws -> (window: NSWindow, model: AppModel) {
        let root = FileManager.default.temporaryDirectory.appending(path: UUID().uuidString), folder = root.appending(path: "资料")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        for name in ["甲", "乙"] { try Data(Self.notes.replacingOccurrences(of: "会议纪要", with: name).utf8).write(to: folder.appending(path: name + ".md")) }
        try Data("a: 1\n".utf8).write(to: folder.appending(path: "丙.yaml"))
        let store = try Store(home: root.appending(path: "home"), files: root.appending(path: "files"), device: "测试")
        _ = try await store.library.addFolder(folder, name: nil)
        let model = AppModel(store)
        await store.begin()
        let window = NSWindow(contentViewController: NSHostingController(rootView: MainWindow(model).themed(with: .named("native"), shade: isDark ? .dark : .light)))
        window.isReleasedWhenClosed = false
        window.appearance = NSAppearance(named: isDark ? .darkAqua : .aqua)
        window.setContentSize(CGSize(width: 1100, height: 760))
        window.makeKeyAndOrderFront(nil)
        addTeardownBlock { @MainActor in
            await store.saveAll()
            window.close()
            await store.library.stop()
        }
        try await until { model.isDesk && store.isRestored }
        return (window, model)
    }

    private func page(_ window: NSWindow, _ model: AppModel) async throws -> PageView {
        let find = { window.contentView?.descendants(PageView.self).first { $0.window != nil && $0.editor.doc == model.doc && $0.bounds.width > 0 } }
        try await until { find() != nil }
        return try XCTUnwrap(find())
    }

    /// 不去催它重画，就看现在屏幕上是什么。
    private func check(_ page: PageView, _ what: String, _ line: UInt = #line) throws {
        let manager = try XCTUnwrap(page.textLayoutManager), seen = page.visibleRect, origin = page.textContainerOrigin
        let map = try XCTUnwrap(page.bitmapImageRepForCachingDisplay(in: seen))
        page.cacheDisplay(in: seen, to: map)
        let scale = CGFloat(map.pixelsWide) / seen.width, blank = map.colorAt(x: 2, y: 2)
        var count = 0
        manager.enumerateTextLayoutFragments(from: manager.documentRange.location, options: []) { one in
            let box = one.layoutFragmentFrame.offsetBy(dx: origin.x - seen.minX, dy: origin.y - seen.minY)
            let words = ((one.textElement as? NSTextParagraph)?.attributedString.string ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            guard box.minY < seen.height else { return false }
            count += 1
            XCTAssertEqual(one.state, .layoutAvailable, "\(what)：“\(words)”没排", line: line)
            XCTAssertGreaterThan(box.height, 0, "\(what)：“\(words)”没有高", line: line)
            // 收起来的记号本来就不画。
            guard !words.isEmpty, !words.hasPrefix("| ---") else { return true }
            var hasInk = false
            for y in stride(from: max(0, Int(box.minY * scale)), to: min(map.pixelsHigh, Int(box.maxY * scale)), by: 2) where !hasInk {
                hasInk = stride(from: max(0, Int(box.minX * scale)), to: min(map.pixelsWide, Int((box.minX + 300) * scale)), by: 2).contains { map.colorAt(x: $0, y: y) != blank }
            }
            XCTAssertTrue(hasInk, "\(what)：“\(words)”是空白的", line: line)
            return true
        }
        XCTAssertGreaterThan(count, 10, what, line: line)
    }

    func testNothingIsBlank() async throws {
        for (round, isDark) in [false, true, false, true].enumerated() {
            let (window, model) = try await start(isDark), place = try XCTUnwrap(model.places.first?.id)
            func open(_ name: String) async { await model.open(Where(place: place, path: name)) }
            await open("丙.yaml")
            await open("甲.md")
            var page = try await page(window, model)
            for wait in [100, 600] {
                try await Task.sleep(for: .milliseconds(wait))
                try check(page, "第 \(round) 个窗口，打开 \(wait)")
            }
            // 换标签，头一次打开的和换回来的。
            await open("乙.md")
            page = try await self.page(window, model)
            try await Task.sleep(for: .milliseconds(200))
            try check(page, "第 \(round) 个窗口，另开一篇")
            model.turn(to: model.tabs.list.first { $0.path == "甲.md" }?.id)
            page = try await self.page(window, model)
            try await Task.sleep(for: .milliseconds(200))
            try check(page, "第 \(round) 个窗口，换回来")
            // 换看法。
            for mode in [ViewMode.code, .page, .both, .page] {
                page.editor.turn(to: mode)
                try await Task.sleep(for: .milliseconds(250))
                if mode != .code { try check(try await self.page(window, model), "第 \(round) 个窗口，换成 \(mode)") }
            }
            // 别处改了光标在的那一行。
            page = try await self.page(window, model)
            page.setSelectedRange(NSRange(location: 3, length: 0))
            page.editor.replace(with: page.string.replacingOccurrences(of: "# 甲", with: "# 甲乙丙\n\n多了一段"))
            try await Task.sleep(for: .milliseconds(200))
            try check(page, "第 \(round) 个窗口，别处改了")
            try await write(page.string + "\n别处接上的一段。\n", over: page.editor)
            try await until { page.string.hasSuffix("接上的一段。\n") }
            try await Task.sleep(for: .milliseconds(200))
            try check(page, "第 \(round) 个窗口，文件变了")
            window.close()
        }
    }

    /// 正写着换标签，键盘跟着走；换走又马上换回来，还在原来这一篇里接着写。
    func testKeysFollowTheTab() async throws {
        let (window, model) = try await start(false), place = try XCTUnwrap(model.places.first?.id)
        func open(_ name: String) async { await model.open(Where(place: place, path: name)) }
        await open("甲.md")
        let one = try await page(window, model), doc = try XCTUnwrap(model.doc)
        try await until { window.firstResponder === one }
        // 还没读过的一篇，读到之前又换回来。
        await open("乙.md")
        model.turn(to: doc)
        try await Task.sleep(for: .milliseconds(500))
        XCTAssertTrue(window.firstResponder === one, String(describing: window.firstResponder))
        one.setSelectedRange(NSRange(location: 3, length: 0))
        type("新", in: one)
        for index in 0..<10 {
            let id = model.tabs.list[index % 2].id
            model.turn(to: id)
            try await until { (window.firstResponder as? PageView)?.editor.doc == id }
            type("字", in: try XCTUnwrap(window.firstResponder as? PageView))
        }
        await model.store.saveAll()
        for (name, count) in [("甲.md", 5), ("乙.md", 5)] {
            let text = try await model.library.open(path: name, in: place).text
            XCTAssertEqual(text.filter { $0 == "字" }.count, count, name)
        }
    }

    /// 收掉的时候视图还在窗口里：接着画、接着翻、点来点去都不出错，画的还是原来的字；离开窗口字才放掉。
    func testClosedWhileStillInAWindow() async throws {
        let text = String(repeating: "## 一节\n\n    缩进的 **字** 和别的\t字\n", count: 400)
        for mode in ViewMode.allCases {
            let (window, code, page, editor) = try await openBoth(text, height: 600)
            editor.turn(to: mode)
            _ = (editor.settled(.code), editor.settled(.page))
            window.makeFirstResponder(mode == .page ? page : code)
            code.know(try Folds.Section.all(in: editor.draft.units, lines: editor.draft.lines, language: "markdown"))
            code.toggleFold(3)
            code.toggleFlag(6)
            code.restyle(CodeStyle(skin: .named("native"), scale: 1, isWrapped: true, showsBlanks: true))
            editor.finding.take(.find)
            editor.finding.query.words = "字"
            try await until { !editor.finding.hits.isEmpty }
            /// 整个窗口真的画一遍。
            func draw() throws {
                let view = try XCTUnwrap(window.contentView), map = try XCTUnwrap(view.bitmapImageRepForCachingDisplay(in: view.bounds))
                view.cacheDisplay(in: view.bounds, to: map)
                window.displayIfNeeded()
            }
            await editor.close()
            try draw()
            XCTAssertEqual(code.string, text, "\(mode)：还在窗口里，字不能没了")
            XCTAssertEqual(page.string, text, "\(mode)")
            for view in [code, page] as [NSTextView] {
                view.scrollToEndOfDocument(nil)
                view.setSelectedRange(NSRange(location: 40, length: 6))
                window.makeFirstResponder(view)
                try draw()
            }
            window.makeFirstResponder(nil)
            window.setContentSize(NSSize(width: 900, height: 500))
            try draw()
            // 离开窗口，字放掉。源码那一面这时候再画也不出错。
            let both = try XCTUnwrap(window.contentView)
            window.contentView = NSView()
            XCTAssertEqual(code.string, "")
            XCTAssertEqual(page.words.length, 0)
            both.addSubview(try XCTUnwrap(code.enclosingScrollView?.superview))
            page.enclosingScrollView?.removeFromSuperview()
            window.contentView = both
            try draw()
            XCTAssertEqual(editor.draft.text, text)
            let saved = try await onDisk(editor)
            XCTAssertEqual(String(decoding: saved, as: UTF8.self), text, "\(mode)：文件不能跟着空了")
        }
    }
}
