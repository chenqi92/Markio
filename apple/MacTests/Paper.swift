import AppKit
import MarkioLibrary
import MarkioText
import XCTest

@testable import Markio

/// 铺一张纸来试。设了 `MARKIO_SHOTS` 就把样子存成图，给人看。
@MainActor
extension XCTestCase {
    func open(_ text: String, skin: String = "native", isDark: Bool = false, height: CGFloat = 1500) async throws -> (window: NSWindow, page: PageView, editor: Editor) {
        let home = FileManager.default.temporaryDirectory.appending(path: UUID().uuidString)
        let model = try AppModel(Store(home: home.appending(path: "home"), files: home.appending(path: "files"), device: "测试"))
        let place = try await model.library.addOwn(name: "测试")
        let card = try await model.library.create(in: place.id, folder: "", name: "记", text: text)
        let editor = Editor(model: model, opened: try await model.library.open(card.id), page: PageStyle(skin: .named(skin), room: 760, isCompact: false))
        let window = NSWindow(contentRect: CGRect(x: 40, y: 40, width: 760, height: height), styleMask: [.borderless], backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        window.appearance = NSAppearance(named: isDark ? .darkAqua : .aqua)
        window.backgroundColor = Skin.named(skin).platformColor(.page)
        let scroll = PageView.make(editor)
        window.contentView = scroll
        window.orderFront(nil)
        let page = try XCTUnwrap(scroll.documentView as? PageView)
        page.fit()
        addTeardownBlock { @MainActor in
            window.close()
            await editor.close()
            await model.library.stop()
        }
        return (window, page, editor)
    }

    /// 左边源码，右边排好的，和对照的时候一样两面都有。
    func openBoth(_ text: String, skin: String = "native", isDark: Bool = false, height: CGFloat = 900) async throws -> (window: NSWindow, code: CodeView, page: PageView, editor: Editor) {
        let (window, page, editor) = try await open(text, skin: skin, isDark: isDark, height: height)
        let frame = CodeView.make(editor), both = NSView(frame: CGRect(x: 0, y: 0, width: 1400, height: height)), scroll = try XCTUnwrap(window.contentView)
        window.setContentSize(both.frame.size)
        window.contentView = both
        both.addSubview(scroll)
        both.addSubview(frame)
        frame.frame = CGRect(x: 0, y: 0, width: 640, height: height)
        scroll.frame = CGRect(x: 640, y: 0, width: 760, height: height)
        frame.layoutSubtreeIfNeeded()
        page.fit()
        return (window, frame.view, page, editor)
    }

    /// 两面和编辑器手里的是同一篇。
    func isSame(_ code: CodeView, _ page: PageView, _ editor: Editor, _ line: UInt = #line) {
        XCTAssertEqual(code.string, editor.draft.text, "源码那一面", line: line)
        XCTAssertEqual(page.string, editor.draft.text, "排好的那一面", line: line)
        XCTAssertEqual(code.lines, LineIndex(Array(code.string.utf16)), "每一行的开头", line: line)
    }

    /// 换一块自己的剪贴板，用完换回来。
    func ownBoard() -> NSPasteboard {
        let board = NSPasteboard.withUniqueName()
        Clip.board = board
        addTeardownBlock { @MainActor in
            Clip.board = .general
            board.releaseGlobally()
        }
        return board
    }

    /// 打一个字。
    func type(_ words: String, in view: NSTextView) { view.insertText(words, replacementRange: NSRange(location: NSNotFound, length: 0)) }

    /// 拼音打到一半。
    func compose(_ letters: String, in view: NSTextView) {
        view.setMarkedText(letters, selectedRange: NSRange(location: letters.utf16.count, length: 0), replacementRange: NSRange(location: NSNotFound, length: 0))
    }

    /// 别处把这一篇写成了这样。
    func write(_ text: String, over editor: Editor) async throws {
        try Data(text.utf8).write(to: await editor.model.library.url(of: editor.doc))
        editor.model.store.wrote(editor.doc, by: nil)
    }

    /// 磁盘上现在是什么。
    func onDisk(_ editor: Editor) async throws -> Data { try Data(contentsOf: await editor.model.library.url(of: editor.doc)) }

    static var folder: URL? { ProcessInfo.processInfo.environment["MARKIO_SHOTS"].map { URL(filePath: $0) } }

    func keep(_ data: Data?, _ name: String) throws {
        guard let folder = Self.folder else { return }
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        try data?.write(to: folder.appending(path: name))
    }

    func shoot(_ window: NSWindow, _ page: PageView, _ name: String) throws {
        page.layoutSubtreeIfNeeded()
        page.textLayoutManager?.textViewportLayoutController.layoutViewport()
        guard Self.folder != nil, let view = window.contentView,
              let map = view.bitmapImageRepForCachingDisplay(in: view.bounds) else { return }
        window.effectiveAppearance.performAsCurrentDrawingAppearance {
            NSGraphicsContext.saveGraphicsState()
            NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: map)
            window.backgroundColor.setFill()
            view.bounds.fill()
            NSGraphicsContext.restoreGraphicsState()
        }
        view.cacheDisplay(in: view.bounds, to: map)
        try keep(map.representation(using: .png, properties: [:]), name + ".png")
    }

    /// 等到这样为止，最多四秒。
    func until(_ line: UInt = #line, _ isDone: @escaping () -> Bool) async throws {
        var left = 200
        while left > 0, !isDone() {
            try await Task.sleep(for: .milliseconds(20))
            left -= 1
        }
        XCTAssertTrue(left > 0, "等不到", line: line)
    }
}

extension NSView {
    /// 里面所有这种的。
    func descendants<View: NSView>(_ kind: View.Type) -> [View] { ((self as? View).map { [$0] } ?? []) + subviews.flatMap { $0.descendants(kind) } }
}
