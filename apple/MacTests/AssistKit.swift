import AppKit
import MarkioAssist
import MarkioLibrary
import SwiftUI
import XCTest

@testable import Markio

/// 只放在内存里的密钥，不碰这台机器的钥匙串。
final class Pocket: SecretStore, @unchecked Sendable {
    private let lock = NSLock()
    private var all: [String: String] = [:]
    private var isShut = false

    /// 像系统的钥匙串打不开那样。
    func shut() { lock.withLock { isShut = true } }
    func secret(for name: String) throws -> String? {
        try lock.withLock {
            if isShut { throw Trouble(.noPermission, "钥匙串打不开") }
            return all[name]
        }
    }
    func set(_ secret: String?, for name: String) throws { lock.withLock { all[name] = secret } }
}

/// 开一个完整的主窗口，模型是本机端口上假的那个。
@MainActor
class AssistCase: XCTestCase {
    private(set) var root: URL!
    let pocket = Pocket()

    override func setUp() async throws {
        root = FileManager.default.temporaryDirectory.appending(path: "assist-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: root.appending(path: "资料"), withIntermediateDirectories: true)
    }
    override func tearDown() async throws { try? FileManager.default.removeItem(at: root) }

    func put(_ files: [String: String]) throws {
        for (path, text) in files {
            let url = root.appending(path: "资料").appending(path: path)
            try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try Data(text.utf8).write(to: url)
        }
    }

    func text(_ path: String) throws -> String { try String(contentsOf: root.appending(path: "资料").appending(path: path), encoding: .utf8) }

    static let notes: [String: String] = [
        "从这里开始.md": "# 从这里开始\n\n写下来的每一篇都是一个文件。\n",
        "茶/绿茶.md": """
            # 绿茶

            绿茶不发酵，喝的是鲜。 #茶

            ## 水温

            水温八十度左右最合适，太烫了会苦，太凉了泡不出香气。嫩芽再低一点，七十五度就行。

            ## 存放

            绿茶怕热怕潮，要放在冰箱里，密封好。开封以后一个月之内喝完。

            """,
        "茶/红茶.md": "# 红茶\n\n红茶全发酵，要用刚烧开的水冲，闷三分钟。 #茶\n\n## 加奶\n\n加奶的话茶要泡得浓一点。\n",
        "日记/2026-12-21.md": "# 十二月二十一日\n\n冬至，吃了饺子。 #生活\n",
        "项目/会议纪要.md": "# 会议纪要\n\n三月的头一次例会，定下来了几件事情，大家都没有什么意见。\n\n## 结论\n\n- [x] 确认部署方案\n- [ ] 把手册发给大家\n\n小林下周三之前要把清单交上来，小周负责写文档，周五给初稿。\n",
    ]

    /// `isKnown` 是假的那个已经选好、也点过头了。
    func start(_ fake: FakeModel?, _ skin: String = "native", isDark: Bool = false, size: CGSize = CGSize(width: 1280, height: 820), isKnown: Bool = true) async throws -> (window: NSWindow, model: AppModel) {
        let store = try Store(home: root.appending(path: "home"), files: root.appending(path: "files"), device: "测试", secrets: pocket)
        if await store.library.places.isEmpty { _ = try await store.library.addFolder(root.appending(path: "资料"), name: nil) }
        if let fake {
            store.mind.change {
                $0.provider = "ollama"
                $0.bases["ollama"] = fake.base
                $0.models["ollama"] = ModelInfo(id: "试的模型")
                if isKnown { $0.allowed = ["http://127.0.0.1:\(fake.port)"] }
            }
        }
        let model = AppModel(store)
        await store.begin()
        let host = NSHostingController(rootView: MainWindow(model).themed(with: .named(skin), shade: isDark ? .dark : .light))
        host.sceneBridgingOptions = .all
        let window = NSWindow(contentViewController: host)
        window.isReleasedWhenClosed = false
        window.styleMask = [.titled, .closable, .resizable, .miniaturizable, .fullSizeContentView]
        window.toolbarStyle = .unified
        window.appearance = NSAppearance(named: isDark ? .darkAqua : .aqua)
        window.setContentSize(size)
        window.setFrameOrigin(CGPoint(x: 40, y: 40))
        window.makeKeyAndOrderFront(nil)
        addTeardownBlock { @MainActor in
            model.talk.stop()
            await store.saveAll()
            window.close()
            await store.library.stop()
            fake?.stop()
        }
        try await until { model.isDesk && store.isRestored && !store.trees.isEmpty && store.trees.values.allSatisfy { !$0.isPartial } }
        // 放进去的几篇都列进来了，后面才找得到。
        let count = FileManager.default.enumerator(at: root.appending(path: "资料"), includingPropertiesForKeys: nil)?.count { ($0 as? URL)?.pathExtension == "md" } ?? 0
        try await until { store.docs.count >= count }
        return (window, model)
    }

    /// 打开一篇，等它上了屏。
    func open(_ path: String, _ model: AppModel) async throws -> Editor {
        await model.open(Where(place: model.places[0].id, path: path))
        try await until { model.talk.editor?.card.path == path && model.talk.editor?.surface != nil }
        return try XCTUnwrap(model.talk.editor)
    }

    /// 选中这几个字。
    func select(_ words: String, in editor: Editor) {
        let range = (editor.draft.text as NSString).range(of: words)
        XCTAssertNotEqual(range.location, NSNotFound)
        editor.surface?.rewrite(select: range) { _ in }
    }

    /// 整个窗口存成图，连顶栏一起。
    func shoot(_ window: NSWindow, _ name: String) async throws {
        try await Task.sleep(for: .milliseconds(500))
        guard Self.folder != nil, let view = window.contentView?.superview, let map = view.bitmapImageRepForCachingDisplay(in: view.bounds) else { return }
        view.cacheDisplay(in: view.bounds, to: map)
        try keep(map.representation(using: .png, properties: [:]), name + ".png")
    }

    /// 说完了没有。
    func finished(_ model: AppModel, _ count: Int = 1) async throws {
        try await until { !model.talk.isBusy && model.talk.turns.count == count && !(model.talk.turns.last?.isLive ?? true) }
    }

    /// 按一下 ⌘ 回车。`isHeld` 是按住不放接着来的那一下。返回有没有哪个按钮认了它。
    @discardableResult
    func press(_ window: NSWindow, isHeld: Bool = false) async throws -> Bool {
        try await Task.sleep(for: .milliseconds(250))
        let event = try XCTUnwrap(NSEvent.keyEvent(
            with: .keyDown, location: .zero, modifierFlags: .command, timestamp: ProcessInfo.processInfo.systemUptime, windowNumber: window.windowNumber, context: nil, characters: "\r", charactersIgnoringModifiers: "\r",
            isARepeat: isHeld, keyCode: 36))
        // 要从系统的队里走一遍，`currentEvent` 才是它。
        NSApp.postEvent(event, atStart: true)
        let own = try XCTUnwrap(NSApp.nextEvent(matching: .keyDown, until: .distantPast, inMode: .default, dequeue: true))
        XCTAssertEqual(NSApp.currentEvent?.isARepeat, isHeld)
        let isTaken = window.performKeyEquivalent(with: own)
        try await Task.sleep(for: .milliseconds(150))
        return isTaken
    }

    func job(_ id: String) throws -> Job { try XCTUnwrap(Mind.catalogue.job(id)) }
}
