import MarkioLibrary
import MarkioText
import SwiftUI
import XCTest

@testable import Markio

/// 换标签的时候，屏幕上是哪一篇、字进到哪一篇。平板和手机各跑一遍。
@MainActor
final class TurnTests: XCTestCase {
    private var root: URL!

    override func setUp() async throws { root = FileManager.default.temporaryDirectory.appending(path: "turn-\(UUID().uuidString)") }
    override func tearDown() async throws { try? FileManager.default.removeItem(at: root) }

    private var isPad: Bool { UIDevice.current.userInterfaceIdiom == .pad }

    private func start(_ files: [String: String]) async throws -> (window: UIWindow, model: AppModel) {
        let folder = root.appending(path: "资料")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        for (path, text) in files { try Data(text.utf8).write(to: folder.appending(path: path)) }
        let store = try Store(home: root.appending(path: "home"), files: root.appending(path: "files"), device: "测试")
        _ = try await store.library.addFolder(folder, name: nil)
        let model = AppModel(store)
        await store.begin()
        let scene = try XCTUnwrap(UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }.first)
        let window = UIWindow(windowScene: scene)
        window.rootViewController = UIHostingController(rootView: MainWindow(model).themed(with: .named("native"), shade: .light))
        window.makeKeyAndVisible()
        addTeardownBlock { @MainActor in
            await store.saveAll()
            window.isHidden = true
            window.rootViewController = nil
            await store.library.stop()
        }
        try await until { model.isRestored && model.docs.count == files.keys.count { $0.hasSuffix(".md") } }
        return (window, model)
    }

    private func until(_ line: UInt = #line, _ isDone: @escaping () -> Bool) async throws {
        var left = 400
        while left > 0, !isDone() {
            try await Task.sleep(for: .milliseconds(20))
            left -= 1
        }
        XCTAssertTrue(left > 0, "等不到", line: line)
    }

    private func shown(_ window: UIWindow) -> [UITextView] {
        func all(_ view: UIView) -> [UITextView] { ((view is PageView || view is CodeView) ? [view as! UITextView] : []) + view.subviews.flatMap(all) }
        return all(window).filter { $0.window != nil && !$0.isHidden }
    }

    private func doc(_ view: UITextView) -> Editor? { (view as? PageView)?.editor ?? (view as? CodeView)?.editor }

    private func isRight(_ window: UIWindow, _ model: AppModel) -> Bool {
        let docs = Set(shown(window).compactMap { doc($0)?.doc })
        return model.doc.map { docs == [$0] } ?? docs.isEmpty
    }

    private func open(_ path: String, _ model: AppModel, _ window: UIWindow) async throws -> UITextView {
        await model.open(Where(place: model.places[0].id, path: path))
        try await until { self.isRight(window, model) }
        // 手机上推进来还要滑一下。
        try await Task.sleep(for: .milliseconds(500))
        return try XCTUnwrap(shown(window).first)
    }

    /// 窗口已经要看另一篇了，屏幕上还是上一篇。不管怎么把字弄进来，上一篇一个字节也不变。
    func testWordsStayHome() async throws {
        let (window, model) = try await start(["甲.md": "# 甲\n\n原来的字。\n", "乙.md": "# 乙\n", "丙.txt": "丙一\n丙二\n"])
        _ = try await open("乙.md", model, window)
        let other = try XCTUnwrap(model.doc)
        for path in ["甲.md", "丙.txt"] {
            let view = try await open(path, model, window), editor = try XCTUnwrap(doc(view)), file = root.appending(path: "资料/\(path)")
            view.becomeFirstResponder()
            view.selectedRange = NSRange(location: 1, length: 0)
            view.insertText("先")
            await editor.saveNow()
            let words = editor.draft.text, bytes = try Data(contentsOf: file)
            XCTAssertTrue(words.contains("先"))
            let ways: [(String, () -> Void)] = [
                ("打字", { view.insertText("字") }), ("成对的括号", { view.insertText("(") }), ("回车", { view.insertText("\n") }), ("缩进", { view.insertText("\t") }), ("退格", { view.deleteBackward() }),
                ("输入法", { view.setMarkedText("ni", selectedRange: NSRange(location: 2, length: 0)) }), ("带样子的输入法", { view.setAttributedMarkedText(NSAttributedString(string: "ni"), selectedRange: NSRange(location: 2, length: 0)) }),
                ("换掉建议的词", { if let all = view.textRange(from: view.beginningOfDocument, to: view.endOfDocument) { view.replace(all, withText: "换") } }),
                ("撤销", { editor.undoManager.undo() }), ("加粗", { editor.press(.strong) }), ("改大小写", { editor.run(.upper) }),
            ]
            model.doc = other
            for (name, way) in ways {
                view.selectedRange = NSRange(location: 1, length: 0)
                way()
                XCTAssertEqual(editor.draft.text, words, "\(path) \(name)")
                XCTAssertEqual(view.text, words, "\(path) \(name)")
                XCTAssertNil(view.markedTextRange, "\(path) \(name)")
            }
            try await until { self.isRight(window, model) }
            await editor.saveNow()
            XCTAssertEqual(try Data(contentsOf: file), bytes)
            let next = try XCTUnwrap(shown(window).first), own = try XCTUnwrap(doc(next))
            XCTAssertEqual(own.doc, other)
            next.insertText("接着写")
            XCTAssertTrue(own.draft.text.contains("接着写"))
            own.undoManager.undo()
        }
    }

    /// 平常拼字不打断；拼到一半换了一篇，拼着的留在原来那一篇里。
    func testComposingAcrossTurn() async throws {
        let (window, model) = try await start(["甲.md": "# 甲\n\n甲的。\n", "乙.md": "# 乙\n"])
        _ = try await open("乙.md", model, window)
        let other = try XCTUnwrap(model.doc), view = try await open("甲.md", model, window), editor = try XCTUnwrap(doc(view))
        view.becomeFirstResponder()
        view.selectedRange = NSRange(location: 0, length: 0)
        for text in ["n", "ni", "nihao"] {
            view.setMarkedText(text, selectedRange: NSRange(location: text.utf16.count, length: 0))
            XCTAssertEqual(view.markedTextRange.flatMap { view.text(in: $0) }, text)
        }
        view.insertText("你好")
        XCTAssertNil(view.markedTextRange)
        XCTAssertTrue(view.text.hasPrefix("你好"), view.text)
        XCTAssertFalse(view.text.contains("nihao"))
        view.setMarkedText("zai", selectedRange: NSRange(location: 3, length: 0))
        model.doc = other
        XCTAssertNil(view.markedTextRange)
        let words = editor.draft.text
        XCTAssertEqual(words.components(separatedBy: "zai").count, 2)
        view.setMarkedText("zaij", selectedRange: NSRange(location: 4, length: 0))
        view.insertText("再见")
        XCTAssertEqual(editor.draft.text, words)
    }

    /// 正看着的那一篇不会过一会儿就被收走；不看了，才收。
    func testCurrentStays() async throws {
        let model = try AppModel(Store(home: root.appending(path: "home"), files: root.appending(path: "files"), device: "测试")), seat = Seat()
        let place = try await model.library.addOwn(name: "测试")
        let card = try await model.library.create(in: place.id, folder: "", name: "甲", text: "# 甲\n")
        try await model.refresh()
        model.join(seat, .named("native"))
        // 没有哪一层界面来拿它。
        model.doc = card.id
        try await until { seat.editor(card.id) != nil }
        try await Task.sleep(for: .milliseconds(1500))
        XCTAssertNotNil(seat.editor(card.id))
        model.doc = nil
        try await until { seat.editor(card.id) == nil }
        await model.library.stop()
    }

    /// 从书架上连着点开还没读过的几篇，或者上一篇刚画好又换。最后停在哪一篇，屏幕上就是哪一篇。
    func testLastSwitchWins() async throws {
        guard isPad else { throw XCTSkip("手机上没有标签") }
        let (window, model) = try await start(["甲.md": "# 甲\n", "乙.md": "# 乙\n", "丙.txt": "丙\n", "丁.md": "# 丁\n"])
        func judge(_ lost: inout Int) async throws {
            var left = 60
            while !isRight(window, model), left > 0 {
                try await Task.sleep(for: .milliseconds(10))
                left -= 1
            }
            if !isRight(window, model) { lost += 1 }
        }
        var (cold, warm) = (0, 0)
        for turn in 0..<60 {
            for path in ["丙.txt", "甲.md", "乙.md", "丁.md", "甲.md"] {
                await model.open(Where(place: model.places[0].id, path: path))
                if turn % 3 == 2 { try await Task.sleep(for: .microseconds(turn * 131 % 4000)) }
            }
            try await judge(&cold)
            model.go(to: .shelf)
            await model.closeTabs(Set(model.tabs.list.map(\.id)))
            try await Task.sleep(for: .milliseconds(30))
        }
        for path in ["甲.md", "乙.md", "丙.txt", "丁.md"] { _ = try await open(path, model, window) }
        let ids = model.tabs.list.map(\.id)
        for turn in 0..<100 {
            try await Task.sleep(for: .microseconds(500 + turn * 377 % 3500))
            model.turn(to: ids[(turn * 3 + 1) % ids.count])
            if turn % 3 == 2 {
                try await Task.sleep(for: .microseconds(turn * 211 % 3000))
                model.turn(to: ids[(turn * 3 + 2) % ids.count])
            }
            try await judge(&warm)
        }
        print("SPEED 平板 从书架连着开 丢 \(cold) / 60，读好了再换 丢 \(warm) / 100")
        XCTAssertEqual([cold, warm], [0, 0])
    }
}
