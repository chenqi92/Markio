import MarkioLibrary
import MarkioText
import PencilKit
import SwiftUI
import XCTest

@testable import Markio

/// 折叠屏开合、平板分屏拖动，都是整个界面换个宽窄。正写着的那一篇不能丢字，也不能跳走。
@MainActor
final class FoldTests: XCTestCase {
    /// iPhone Duo 外屏和内屏的大小。
    private static let shut = CGSize(width: 466, height: 678), open = CGSize(width: 951, height: 669), tall = CGSize(width: 669, height: 951)

    private var window: UIWindow!
    private var host: UIHostingController<AnyView>!
    private var model: AppModel!

    override func setUp() async throws {
        let home = FileManager.default.temporaryDirectory.appending(path: UUID().uuidString)
        model = try AppModel(Store(home: home.appending(path: "home"), files: home.appending(path: "files"), device: "测试"))
        await model.store.begin()
        let scene = try XCTUnwrap(UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }.first)
        window = UIWindow(windowScene: scene)
        host = UIHostingController(rootView: AnyView(RootView().environment(model).themed(with: .named("native"), shade: .light)))
        window.rootViewController = host
        window.makeKeyAndVisible()
    }

    override func tearDown() async throws {
        window.isHidden = true
        (window, host) = (nil, nil)
        await model.library.stop()
    }

    private func turn(_ size: CGSize) {
        host.traitOverrides.horizontalSizeClass = size.width < 600 ? .compact : .regular
        window.frame = CGRect(origin: .zero, size: size)
        window.layoutIfNeeded()
    }

    private func pages(_ view: UIView) -> [PageView] { ((view as? PageView).map { [$0] } ?? []) + view.subviews.flatMap(pages) }

    /// 换过来以后屏幕上那一张纸。
    private func page(_ what: String, _ isRight: (PageView) -> Bool = { _ in true }) async throws -> PageView {
        for _ in 0..<60 {
            if let page = pages(window).last(where: { $0.window != nil && isRight($0) }) { return page }
            try await Task.sleep(for: .milliseconds(50))
        }
        throw XCTSkip.failed("\(what)：等不到，屏幕上是 \(pages(window).map { $0.textStorage.string })")
    }

    /// 换完停下来，屏幕上正好有一张纸，铺满它那一层，字也在。
    private func settled(_ what: String, _ words: String) async throws {
        try await Task.sleep(for: .milliseconds(700))
        let all = pages(window)
        XCTAssertEqual(all.map(\.textStorage.string), [words], what)
        XCTAssertEqual(all.first?.frame, all.first?.superview?.bounds, what)
    }

    private func shoot(_ name: String) {
        let picture = UIGraphicsImageRenderer(size: window.bounds.size).image { _ in window.drawHierarchy(in: window.bounds, afterScreenUpdates: true) }
        let shot = XCTAttachment(image: picture)
        (shot.name, shot.lifetime) = (name, .keepAlways)
        add(shot)
    }

    func testFoldingKeepsTheSamePage() async throws {
        let place = try XCTUnwrap(model.places.first)
        for name in ["值班", "周报"] { _ = try await model.library.create(in: place.id, folder: "运维", name: name, text: "# \(name)\n\n先看昨天的。") }
        let card = try await model.library.create(in: place.id, folder: "运维", name: "备份", text: "# 备份\n\n")
        try await model.refresh()
        turn(Self.shut)
        model.show(card.id)
        var words = "# 备份\n\n"
        let sizes = [Self.shut, Self.open, Self.shut, Self.tall, Self.open]
        // 先是写完马上就开合，再是停一会儿看看。
        for (at, size) in (sizes + sizes).enumerated() {
            turn(size)
            let page = try await page("第 \(at) 次") { $0.textStorage.string == words }
            XCTAssertEqual(model.doc, card.id)
            page.selectedRange = NSRange(location: (words as NSString).length, length: 0)
            XCTAssert(page.becomeFirstResponder())
            page.insertText("写\(at)。")
            words += "写\(at)。"
            guard at >= sizes.count else { continue }
            try await settled("第 \(at) 次", words)
            shoot("\(at) \(Int(size.width))")
        }
        for section in [AppModel.Section.all, .shelf, .todos, .bin] {
            model.doc = section == .shelf ? nil : card.id
            model.section = section
            try await Task.sleep(for: .milliseconds(600))
            if section != .shelf { try await settled("\(section)", words) }
            shoot("展开 \(section)")
        }
        try await Task.sleep(for: .seconds(2))
        let saved = try await model.library.open(card.id).text
        XCTAssertEqual(saved, words)
        XCTAssertEqual(model.clashes.count, 0)
    }

    /// 屏幕最上面是第几段。
    private func top(_ page: PageView) -> Int? {
        let manager = page.textLayoutManager!
        let y = page.contentOffset.y + page.contentInset.top - page.textContainerInset.top + 4
        guard let there = manager.textLayoutFragment(for: CGPoint(x: 0, y: y)) else { return nil }
        let at = manager.offset(from: manager.documentRange.location, to: there.rangeInElement.location)
        return (page.textStorage.string as NSString).substring(to: at).components(separatedBy: "\n\n").count - 1
    }

    func testFoldingKeepsTheReadingPlace() async throws {
        let place = try XCTUnwrap(model.places.first)
        let words = (0..<160).map { "第 \($0) 段，" + String(repeating: "写得长一点，窄的时候要折成好几行。", count: 1 + $0 % 5) }.joined(separator: "\n\n")
        let card = try await model.library.create(in: place.id, folder: "", name: "长", text: words)
        try await model.refresh()
        turn(Self.shut)
        model.show(card.id)
        let first = try await page("打开") { $0.textStorage.string == words }
        try await settled("打开", words)
        for at in [90, 159, 3, 120] {
            let place = (words as NSString).range(of: "第 \(at) 段").location
            first.editor.reveal(place..<place)
            try await Task.sleep(for: .milliseconds(300))
            let sight = first.sight, caret = first.caretRect(for: first.selectedTextRange!.start).midY - first.textContainerInset.top
            XCTAssert(sight.contains(caret), "第 \(at) 段在 \(caret)，看得见的是 \(sight)")
        }
        first.show((words as NSString).range(of: "第 90 段"), atTop: true)
        try await Task.sleep(for: .milliseconds(300))
        let start = try XCTUnwrap(top(first))
        XCTAssertEqual(start, 90)
        for (at, size) in [Self.open, Self.shut, Self.tall, Self.shut, Self.open].enumerated() {
            turn(size)
            try await settled("第 \(at) 次", words)
            let now = try XCTUnwrap(top(pages(window)[0]))
            XCTAssertLessThanOrEqual(abs(now - start), 1, "第 \(at) 次，从 \(start) 跳到了 \(now)")
        }
    }

    /// 看着源码开合，也停在原来那一行。
    func testFoldingKeepsTheSourcePlace() async throws {
        let place = try XCTUnwrap(model.places.first)
        let words = (0..<160).map { "第 \($0) 段，" + String(repeating: "写得长一点，窄的时候要折成好几行。", count: 1 + $0 % 5) }.joined(separator: "\n\n")
        let card = try await model.library.create(in: place.id, folder: "", name: "长", text: words)
        try await model.refresh()
        turn(Self.shut)
        model.show(card.id)
        let editor = try await page("打开") { $0.textStorage.string == words }.editor!, start = (words as NSString).range(of: "第 90 段").location
        editor.turn(to: .code)
        try await Task.sleep(for: .milliseconds(500))
        try XCTUnwrap(sheets(window).first?.view as? CodeView).show(NSRange(location: start, length: 0), atTop: true)
        try await Task.sleep(for: .milliseconds(300))
        let own = try XCTUnwrap(sheets(window).first?.view as? CodeView)
        XCTAssertEqual(own.perch.place, start, "跳得过去")
        // 一截一截往上翻，露出来的字跟着一截一截往前，不能给拉到别处去。没排过的高矮是估的，所以看字，不看翻了多少点。
        var last = start
        for step in 1...20 {
            own.contentOffset.y -= 150
            own.layoutIfNeeded()
            let now = own.perch.place
            XCTAssertLessThanOrEqual(now, last, "第 \(step) 截")
            XCTAssertLessThan(last - now, 500, "第 \(step) 截")
            last = now
        }
        XCTAssertLessThan(last, start - 1000)
        own.show(NSRange(location: start, length: 0), atTop: true)
        try await Task.sleep(for: .milliseconds(200))
        for (at, size) in [Self.open, Self.shut, Self.tall, Self.shut, Self.open].enumerated() {
            turn(size)
            try await Task.sleep(for: .milliseconds(700))
            let code = try XCTUnwrap(sheets(window).first?.view as? CodeView)
            XCTAssertEqual(code.perch.place, start, "第 \(at) 次")
        }
    }

    /// 看得见的每一行都排了、画出来了：头一次打开、换标签、换看法、别处改了。
    func testNothingIsBlank() async throws {
        let place = try XCTUnwrap(model.places.first), text = "# 会议纪要\n\n三月的第一次例会。\n\n## 结论\n\n- [ ] 写进清单\n- 再约\n\n> 一句引用\n\n末尾。\n"
        var cards: [DocCard] = []
        for name in ["甲", "乙"] { cards.append(try await model.library.create(in: place.id, folder: "", name: name, text: text)) }
        try await model.refresh()
        for size in [Self.shut, Self.open] {
            turn(size)
            for (at, card) in [cards[0], cards[1], cards[0]].enumerated() {
                model.show(card.id)
                let page = try await page("第 \(at) 次") { $0.editor.doc == card.id }
                try await Task.sleep(for: .milliseconds(600))
                XCTAssert(page.becomeFirstResponder())
                try await Task.sleep(for: .milliseconds(100))
                try checkInk(page, "\(Int(size.width)) 第 \(at) 次")
            }
            let now = try await page("换看法")
            now.editor.turn(to: .code)
            try await Task.sleep(for: .milliseconds(500))
            now.editor.turn(to: .page)
            try await Task.sleep(for: .milliseconds(700))
            try checkInk(now, "\(Int(size.width)) 换看法")
            now.selectedRange = NSRange(location: 3, length: 0)
            now.editor.replace(with: now.textStorage.string.replacingOccurrences(of: "# 会议纪要", with: "# 会议纪要改了\n\n多一段"))
            try await Task.sleep(for: .milliseconds(200))
            try checkInk(now, "\(Int(size.width)) 别处改了")
        }
    }

    private func checkInk(_ page: PageView, _ what: String, _ line: UInt = #line) throws {
        let manager = try XCTUnwrap(page.textLayoutManager), sight = page.sight, side = page.textContainerInset, scale = 2.0
        let format = UIGraphicsImageRendererFormat()
        (format.scale, format.preferredRange) = (scale, .standard)
        let picture = UIGraphicsImageRenderer(size: page.bounds.size, format: format).image { _ in page.drawHierarchy(in: CGRect(origin: .zero, size: page.bounds.size), afterScreenUpdates: false) }
        let image = try XCTUnwrap(picture.cgImage), bytes = try XCTUnwrap(image.dataProvider?.data as Data?), pixel = image.bitsPerPixel / 8
        func color(_ x: Int, _ y: Int) -> [UInt8] { let at = y * image.bytesPerRow + x * pixel; return Array(bytes[at..<at + pixel]) }
        var count = 0
        manager.enumerateTextLayoutFragments(from: manager.documentRange.location, options: []) { one in
            let box = one.layoutFragmentFrame, top = box.minY + side.top - page.contentOffset.y
            let words = ((one.textElement as? NSTextParagraph)?.attributedString.string ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            guard box.maxY < sight.upperBound else { return false }
            count += 1
            XCTAssertEqual(one.state, .layoutAvailable, "\(what)：“\(words)”没排", line: line)
            XCTAssertGreaterThan(box.height, 0, "\(what)：“\(words)”没有高", line: line)
            guard !words.isEmpty else { return true }
            let (left, rows) = (Int((box.minX + side.left) * scale), max(0, Int(top * scale))..<min(image.height, Int((top + box.height) * scale)))
            guard let first = rows.first else { return true }
            let blank = color(2, first), hasInk = rows.contains { y in stride(from: left, to: min(image.width, left + 500), by: 2).contains { color($0, y) != blank } }
            XCTAssertTrue(hasInk, "\(what)：“\(words)”是空白的", line: line)
            return true
        }
        XCTAssertGreaterThan(count, 5, what, line: line)
    }

    /// 平板上换标签，屏幕上那张纸、键盘、存到哪个文件，都要跟着换。
    func testTurningTabsTurnsThePage() async throws {
        let place = try XCTUnwrap(model.places.first)
        var cards: [DocCard] = []
        for name in ["甲", "乙"] { cards.append(try await model.library.create(in: place.id, folder: "", name: name, text: "# \(name)\n\n")) }
        try await model.refresh()
        turn(Self.open)
        var words = [cards[0].id: "# 甲\n\n", cards[1].id: "# 乙\n\n"]
        for mode in [ViewMode.page, .code] {
            for at in 0..<6 {
                let card = cards[at % 2], whole = try XCTUnwrap(words[card.id])
                model.show(card.id)
                try await Task.sleep(for: .milliseconds(at < 2 ? 700 : 250))
                if at < 2 {
                    let editor = try XCTUnwrap(sheets(window).first?.editor)
                    editor.turn(to: mode)
                    try await Task.sleep(for: .milliseconds(300))
                }
                let all = sheets(window)
                XCTAssertEqual(all.map(\.words), [whole], "\(mode) 第 \(at) 次")
                guard let sheet = all.first, sheet.words == whole else { continue }
                XCTAssertEqual(sheet.editor.doc, card.id)
                XCTAssert(sheet.view.becomeFirstResponder())
                sheet.view.selectedRange = NSRange(location: (whole as NSString).length, length: 0)
                sheet.view.insertText("写\(at)")
                words[card.id] = whole + "写\(at)"
            }
        }
        try await Task.sleep(for: .seconds(2))
        for card in cards {
            let saved = try await model.library.open(card.id).text
            XCTAssertEqual(saved, words[card.id])
        }
    }

    /// 屏幕上的纸，排好的和源码都算。
    private func sheets(_ view: UIView) -> [(view: UITextView, editor: Editor, words: String)] {
        let own: [(UITextView, Editor, String)] = switch view {
        case let page as PageView: [(page, page.editor, page.textStorage.string)]
        case let code as CodeView: [(code, code.editor, code.own.string)]
        default: []
        }
        return own + view.subviews.flatMap(sheets)
    }

    private func stroke(_ y: CGFloat) -> InkFile.Stroke {
        InkFile.Stroke(pen: .ink, points: (0..<20).map {
            InkFile.Point(x: 40 + Double($0) * 30, y: y, time: Double($0) / 60, width: 3, height: 3, opacity: 1, force: 1, azimuth: 0, altitude: 1)
        })
    }

    private func canvas(_ view: UIView) -> PKCanvasView? { view as? PKCanvasView ?? view.subviews.lazy.compactMap(canvas).first }

    func testFoldingKeepsTheInk() async throws {
        let place = try XCTUnwrap(model.places.first)
        let svg = try XCTUnwrap(InkFile(width: 700, height: 200, strokes: [stroke(40)], text: nil).svg)
        let path = try await model.library.attach(svg, name: "草图.svg", folder: "手写", in: place.id)
        let card = try await model.library.create(in: place.id, folder: "", name: "画", text: "# 画\n\n![](手写/草图.svg)\n")
        try await model.refresh()
        turn(Self.open)
        model.show(card.id)
        try await page("打开").editor.write("手写/草图.svg")
        try await Task.sleep(for: .seconds(1))
        let paper = try XCTUnwrap(host.presentedViewController.flatMap { canvas($0.view) })
        XCTAssertEqual(paper.drawing.strokes.count, 1)
        // 正写着的时候合上，笔画还在，缩到放得下。
        paper.drawing.strokes.append(contentsOf: InkFile(width: 700, height: 200, strokes: [stroke(120)], text: nil).drawing.strokes)
        turn(Self.shut)
        try await Task.sleep(for: .milliseconds(800))
        XCTAssert(host.presentedViewController.flatMap { canvas($0.view) } === paper)
        XCTAssertEqual(paper.drawing.strokes.count, 2)
        XCTAssertLessThan(paper.zoomScale, 0.75)
        shoot("手写 合上")
        // 没点完成也自己存了。
        try await Task.sleep(for: .seconds(2))
        let saved = try await model.library.read(path, in: place.id)
        XCTAssertEqual(InkFile(svg: saved)?.strokes.count, 2)
        host.presentedViewController?.dismiss(animated: false)
    }
}

private extension XCTSkip {
    /// 直接抛别的错，异步测试里看不到原因。
    static func failed(_ what: String) -> CancellationError {
        XCTFail(what)
        return CancellationError()
    }
}
