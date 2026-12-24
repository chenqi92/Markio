import AppKit
import MarkioLibrary
import MarkioText
import XCTest

@testable import Markio

/// 拿一套编码、换行各不相同的样本，走真的打开、编辑、保存，再在外面逐个字节去比。
///
/// `MARKIO_CASES` 是放样本的文件夹，里面有 `sample-U`、`sample-E`、`sample-R`。没给就跳过。
@MainActor
final class FixtureTests: XCTestCase {
    private var root: URL!
    private var model: AppModel!
    private var home: URL!

    override func setUp() async throws {
        let path = ProcessInfo.processInfo.environment["MARKIO_CASES"] ?? ""
        try XCTSkipIf(path.isEmpty)
        root = URL(filePath: path, directoryHint: .isDirectory)
        home = FileManager.default.temporaryDirectory.appending(path: UUID().uuidString)
        model = try AppModel(Store(home: home.appending(path: "home"), files: home.appending(path: "files"), device: "测试"))
    }

    override func tearDown() async throws { await model?.library.stop() }

    /// 照窗口里的样子打开：从系统来的文件，两面都摆上，关掉时存好。
    private func work(_ doc: DocID, _ change: (NSWindow, CodeView, PageView, Editor) async throws -> Void) async throws {
        let seat = Seat(), taken = await seat.take(doc, model, .named("native")), editor = try XCTUnwrap(taken)
        let frame = CodeView.make(editor), scroll = PageView.make(editor), page = try XCTUnwrap(scroll.documentView as? PageView)
        (editor.codeSheet, editor.sheet) = (frame, scroll)
        let window = NSWindow(contentRect: CGRect(x: 40, y: 40, width: 1200, height: 700), styleMask: [.borderless], backing: .buffered, defer: false), both = NSView(frame: CGRect(x: 0, y: 0, width: 1200, height: 700))
        window.isReleasedWhenClosed = false
        window.contentView = both
        both.addSubview(frame)
        both.addSubview(scroll)
        (frame.frame, scroll.frame) = (CGRect(x: 0, y: 0, width: 600, height: 700), CGRect(x: 600, y: 0, width: 600, height: 700))
        window.orderFront(nil)
        both.layoutSubtreeIfNeeded()
        page.fit()
        try await change(window, frame.view, page, editor)
        window.close()
        seat.leave(editor)
        await editor.close()
    }

    private func open(_ url: URL) async throws -> DocID {
        let doc = await model.open(url)
        return try XCTUnwrap(doc, "\(url.lastPathComponent)：\(model.trouble ?? "")")
    }

    /// 换着看、翻来翻去、选一选，什么都不改。
    private func look(_ window: NSWindow, _ code: CodeView, _ page: PageView, _ editor: Editor) async throws {
        for _ in 0..<5 {
            for mode in editor.modes + [.code] {
                editor.turn(to: mode)
                _ = (editor.settled(.code), editor.settled(.page))
                window.makeFirstResponder(mode == .page ? page : code)
                code.sit(at: Perch(place: 0, part: 0, isEnd: true))
                page.sit(at: Perch(place: 0, part: 0, isEnd: true))
                code.selectAll(nil)
                code.sit(at: Perch())
            }
        }
        try await Task.sleep(for: .milliseconds(900))
        await editor.save()
        XCTAssertFalse(editor.isWaiting)
    }

    func testLookingChangesNothing() async throws {
        let root = root.appending(path: "sample-U"), loose = root.appending(path: "散件")
        for name in try FileManager.default.contentsOfDirectory(atPath: loose.path(percentEncoded: false)).sorted() {
            let url = loose.appending(path: name)
            if name == "不可解码.txt" || name == "二进制.txt" {
                let doc = await model.open(url)
                XCTAssertNil(doc, name)
                XCTAssertNotNil(model.trouble, name)
                model.trouble = nil
                continue
            }
            try await work(open(url), look)
        }
        let place = try await model.library.addFolder(root.appending(path: "库"), name: nil)
        try await model.refresh()
        for path in ["首页.md", "项目/周报.md", "归档/周报.md", "项目/只读样本.md"] { try await work(model.library.id(of: path, in: place.id), look) }
        // 从系统打开的已经在库里，就是库里的那一篇。
        let same = await model.open(root.appending(path: "库/首页.md")), own = try await model.library.id(of: "首页.md", in: place.id)
        XCTAssertEqual(same, own)
    }

    func testEditingKeepsTheCoding() async throws {
        let loose = root.appending(path: "sample-E/散件")
        for name in ["UTF8", "BOM", "LE", "BE", "GB", "mixed"] {
            try await work(open(loose.appending(path: name + ".txt"))) { window, code, _, editor in
                window.makeFirstResponder(code)
                let place = code.raw.range(of: "原稿")
                XCTAssertEqual(editor.draft.lines.line(at: place.location), 0)
                code.setSelectedRange(place)
                self.type("已校对", in: code)
                await editor.save()
                XCTAssertNil(editor.trouble, name)
            }
        }
    }

    func testReplacingWithGroups() async throws {
        let sample = root.appending(path: "sample-R")
        /// 这一步停下来的样子留一份，交给脚本去比。
        func keep(_ stage: String) throws { try FileManager.default.copyItem(at: sample, to: root.appending(path: "sample-R-" + stage)) }
        try await work(open(sample.appending(path: "散件/批次.txt"))) { window, code, _, editor in
            window.makeFirstResponder(code)
            let finding = editor.finding, old = editor.draft.text
            let ask = { @MainActor in
                finding.take(.replace)
                finding.query = Query("ID-([0-9]{3})(?![0-9])", isRegex: true, isCaseSensitive: true)
                finding.filler = "NO-$1"
                try await self.until { !finding.hits.isEmpty }
                XCTAssertEqual(finding.hits.count, 2)
            }
            try await ask()
            finding.close()
            await editor.save()
            try keep("cancel")
            try await ask()
            finding.replaceAll()
            try await self.until { !editor.isBusy && editor.draft.text != old }
            await editor.save()
            editor.undoManager.undo()
            XCTAssertEqual(editor.draft.text, old)
            XCTAssertFalse(editor.undoManager.canUndo, "一步就退回去了")
            await editor.save()
            try keep("undo")
            editor.undoManager.redo()
            await editor.save()
            try keep("redo")
        }
    }
}
