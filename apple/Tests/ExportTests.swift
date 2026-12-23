import MarkioLibrary
import PDFKit
import XCTest

@testable import Markio

/// 手机上导出的 PDF 和网页，还有写字时列出来的那几样。
@MainActor
final class ExportTests: XCTestCase {
    private var window: UIWindow!
    private var model: AppModel!

    override func setUp() async throws {
        let home = FileManager.default.temporaryDirectory.appending(path: UUID().uuidString)
        model = try AppModel(Store(home: home.appending(path: "home"), files: home.appending(path: "files"), device: "测试"))
        window = UIWindow(windowScene: try XCTUnwrap(UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }.first))
        window.rootViewController = UIViewController()
        window.makeKeyAndVisible()
    }

    override func tearDown() async throws {
        window.isHidden = true
        window = nil
        await model.library.stop()
    }

    private func open(_ text: String) async throws -> (Editor, PageView) {
        let place = try await model.library.addOwn(name: "测试")
        let card = try await model.library.create(in: place.id, folder: "", name: "记", text: text)
        let editor = Editor(model: model, opened: try await model.library.open(card.id), page: PageStyle(skin: .named("native"), room: 390, isCompact: true))
        let view = PageView.make(editor), host = window.rootViewController!.view!
        view.frame = host.bounds
        host.addSubview(view)
        host.layoutIfNeeded()
        XCTAssert(view.becomeFirstResponder())
        return (editor, view)
    }

    func testPDFHasPagesAndWords() async throws {
        let long = (1...60).map { "第 \($0) 段。" }.joined(separator: "\n\n")
        let (editor, _) = try await open("# 茶经\n\n$x^2$\n\n```mermaid\nflowchart LR\nA-->B\n```\n\n```server\npassword: s3cr3t\n```\n\n\(long)")
        let data = try await Exporter.file(editor, as: .pdf), file = try XCTUnwrap(PDFDocument(data: data))
        let shot = XCTAttachment(image: try XCTUnwrap(file.page(at: 0)).thumbnail(of: CGSize(width: 893, height: 1263), for: .mediaBox))
        (shot.name, shot.lifetime) = ("PDF", .keepAlways)
        add(shot)
        XCTAssertGreaterThan(file.pageCount, 1)
        XCTAssertLessThan(file.pageCount, 6)
        XCTAssertEqual(file.string?.contains("60"), true)
        XCTAssertEqual(file.string?.contains("s3cr3t"), false)
        let html = try await String(decoding: Exporter.file(editor, as: .web), as: UTF8.self)
        XCTAssert(html.contains("<math") && html.contains("<svg"))
    }

    func testSlashWithTouchKeyboard() async throws {
        let (editor, view) = try await open("")
        view.insertText("/")
        XCTAssert(editor.choices.contains { $0.name == "手写" })
        XCTAssertNotNil(editor.spot)
        view.insertText("d")
        view.insertText("b")
        XCTAssertEqual(editor.choices.map(\.name), ["待办", "大标题"])
        view.insertText("\n")
        view.insertText("买水")
        XCTAssertEqual(view.text, "- [ ] 买水")
        editor.isSource = true
        XCTAssertGreaterThan((view.textStorage.attribute(.font, at: 0, effectiveRange: nil) as? UIFont)?.pointSize ?? 0, 10)
    }
}
