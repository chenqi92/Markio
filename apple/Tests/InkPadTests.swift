import MarkioLibrary
import MarkioText
import PencilKit
import XCTest

@testable import Markio

/// 手写存好以后认出写了什么。
@MainActor
final class InkPadTests: XCTestCase {
    private var window: UIWindow!
    private var model: AppModel!

    override func setUp() async throws {
        let home = FileManager.default.temporaryDirectory.appending(path: UUID().uuidString)
        model = try AppModel(Store(home: home.appending(path: "home"), files: home.appending(path: "files"), device: "测试"))
        await model.store.begin()
        let scene = try XCTUnwrap(UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }.first)
        window = UIWindow(windowScene: scene)
        window.rootViewController = UIViewController()
        window.makeKeyAndVisible()
    }

    override func tearDown() async throws {
        window.isHidden = true
        window = nil
        await model.library.stop()
    }

    private func line(_ points: [(Double, Double)]) -> InkFile.Stroke {
        var along: [InkFile.Point] = []
        for (from, to) in zip(points, points.dropFirst()) {
            for step in 0...12 {
                let part = Double(step) / 12
                along.append(InkFile.Point(
                    x: from.0 + (to.0 - from.0) * part, y: from.1 + (to.1 - from.1) * part, time: Double(along.count) / 120,
                    width: 5, height: 5, opacity: 1, force: 1, azimuth: 0, altitude: 1
                ))
            }
        }
        return InkFile.Stroke(pen: .ink, points: along)
    }

    /// 写了“大王 TEA”，存好以后搜得到。
    func testInkIsSearchable() async throws {
        let place = try XCTUnwrap(model.places.first)
        let card = try await model.library.create(in: place.id, folder: "", name: "画", text: "# 画\n\n")
        let editor = Editor(model: model, opened: try await model.library.open(card.id), page: PageStyle(skin: .named("native"), room: 390, isCompact: true))
        let view = PageView.make(editor)
        window.rootViewController!.view.addSubview(view)
        view.frame = window.bounds
        view.selectedRange = NSRange(location: view.textStorage.length, length: 0)
        let pad = InkPadModel(editor)
        await pad.load()
        pad.canvas.frame = CGRect(x: 0, y: 0, width: 800, height: 400)
        pad.canvas.drawing = InkFile(width: 800, height: 400, strokes: [
            line([(60, 80), (140, 80)]), line([(100, 40), (97, 80), (82, 112), (56, 136)]), line([(101, 80), (118, 112), (146, 134)]),
            line([(180, 50), (256, 50)]), line([(186, 92), (250, 92)]), line([(174, 136), (262, 136)]), line([(218, 50), (218, 136)]),
            line([(330, 44), (400, 44)]), line([(365, 44), (365, 136)]),
            line([(476, 44), (424, 44), (424, 136), (478, 136)]), line([(424, 88), (468, 88)]),
            line([(500, 136), (532, 44), (566, 136)]), line([(512, 104), (554, 104)]),
        ], text: nil).drawing
        await pad.save()
        XCTAssertNil(pad.trouble)
        XCTAssert(view.textStorage.string.contains("![](手写/"), view.textStorage.string)
        await pad.read()
        XCTAssert(view.textStorage.string.contains("大王"), view.textStorage.string)
        XCTAssert(view.textStorage.string.contains("TEA"), view.textStorage.string)
        for _ in 0..<40 where try await model.library.search("大王").isEmpty { try await Task.sleep(for: .milliseconds(100)) }
        let hits = try await model.library.search("大王")
        XCTAssertEqual(hits.map(\.card.id), [card.id])
        await editor.close()
    }
}
