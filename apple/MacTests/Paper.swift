import AppKit
import MarkioLibrary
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
}
