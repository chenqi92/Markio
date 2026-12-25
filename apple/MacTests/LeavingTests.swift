import AppKit
@testable import MarkioLibrary
import Network
import SwiftUI
import XCTest

@testable import Markio

/// 攒着推的来源，停笔三十秒才推。离开这一篇、去用别的软件，不等那三十秒。
///
/// 对面是本机端口上的一扇门，谁来都说“坏了”，只数敲了几次：敲门就是去推了。
@MainActor
final class LeavingTests: XCTestCase {
    private final class Door: @unchecked Sendable {
        private let listener: NWListener, lock = NSLock()
        private var knocks = 0
        var count: Int { lock.withLock { knocks } }

        init() throws {
            let settings = NWParameters.tcp
            settings.requiredLocalEndpoint = .hostPort(host: "127.0.0.1", port: .any)
            listener = try NWListener(using: settings)
            listener.newConnectionHandler = { [weak self] line in
                line.start(queue: .global())
                line.receive(minimumIncompleteLength: 1, maximumLength: 65_536) { [weak self] _, _, _, _ in self?.answer(line) }
            }
        }

        private func answer(_ line: NWConnection) {
            lock.withLock { knocks += 1 }
            line.send(content: Data("HTTP/1.1 503 X\r\nContent-Length: 0\r\nConnection: close\r\n\r\n".utf8), isComplete: true, completion: .contentProcessed { _ in line.cancel() })
        }

        func open() async throws -> UInt16 {
            listener.start(queue: .global())
            while listener.port == nil || listener.port == .any { try await Task.sleep(for: .milliseconds(5)) }
            return listener.port!.rawValue
        }

        func close() { listener.cancel() }
    }

    func testLeavingPushesAtOnce() async throws {
        let root = FileManager.default.temporaryDirectory.appending(path: UUID().uuidString), door = try Door(), port = try await door.open(), pocket = Pocket()
        let place = Place(name: "仓库", origin: .git(.init("http://127.0.0.1:\(port)/notes.git", branch: "main")))
        // 还没有连接页，先照连好的样子写进名单。
        var roster = Roster()
        roster.entries = [.init(place: place)]
        try roster.save(root.appending(path: "home"))
        try pocket.set("T1", for: Library.secretName(place.id))
        let store = try Store(home: root.appending(path: "home"), files: root.appending(path: "files"), device: "测试", secrets: pocket)
        for name in ["甲", "乙"] { _ = try await store.library.create(in: place.id, folder: "", name: name, text: "# \(name)\n") }
        let model = AppModel(store)
        await store.begin()
        let window = NSWindow(contentViewController: NSHostingController(rootView: MainWindow(model).themed(with: .named("native"), shade: .light)))
        window.isReleasedWhenClosed = false
        window.setContentSize(CGSize(width: 1100, height: 760))
        window.makeKeyAndOrderFront(nil)
        addTeardownBlock { @MainActor in
            await store.saveAll()
            window.close()
            await store.library.stop()
            door.close()
            try? FileManager.default.removeItem(at: root)
        }
        try await until { model.isDesk && store.isRestored }
        func open(_ name: String) async throws -> PageView {
            await model.open(Where(place: place.id, path: name))
            let find = { window.contentView?.descendants(PageView.self).first { $0.window != nil && $0.editor.doc == model.doc && $0.editor.card.path == name } }
            try await until { find() != nil }
            return try XCTUnwrap(find())
        }
        /// 写一句，存好，等一会儿：这时候不该有人去敲门。
        func write(_ page: PageView) async throws -> Int {
            type("新的一句", in: page)
            await store.saveAll()
            let before = door.count
            try await Task.sleep(for: .seconds(2))
            XCTAssertEqual(door.count, before, "还没停笔就推了")
            return before
        }

        let first = try await open("甲.md")
        // 打开时自己先看一趟，没连上，歇下来。
        while await store.library.status(of: place.id).trouble == nil { try await Task.sleep(for: .milliseconds(20)) }
        while await store.library.status(of: place.id).isSyncing { try await Task.sleep(for: .milliseconds(20)) }
        var before = try await write(first)
        let second = try await open("乙.md")
        try await until { door.count > before }

        while await store.library.status(of: place.id).isSyncing { try await Task.sleep(for: .milliseconds(20)) }
        before = try await write(second)
        let opener = Opener()
        opener.start(store) {}
        XCTAssertFalse(Opener.shared === opener)
        opener.applicationDidResignActive(Notification(name: NSApplication.didResignActiveNotification))
        try await until { door.count > before }
    }
}
