import MarkioLibrary
import MarkioText
import UIKit
import XCTest

@testable import Markio

/// 在真的文本视图里打字。只重涂变了的几行，结果要和整篇从头排的一样。
@MainActor
final class PageTests: XCTestCase {
    private var window: UIWindow!
    private var model: AppModel!

    private static let long = "一个很长很长放不下的格子还要更长"

    override func setUp() async throws {
        let home = FileManager.default.temporaryDirectory.appending(path: UUID().uuidString)
        model = try AppModel(Store(home: home.appending(path: "home"), files: home.appending(path: "files"), device: "测试"))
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

    private func open(_ text: String, skin: String = "native") async throws -> (Editor, PageView) {
        let place = try await model.library.addOwn(name: "测试")
        let card = try await model.library.create(in: place.id, folder: "", name: "记", text: text)
        let editor = Editor(model: model, opened: try await model.library.open(card.id), page: PageStyle(skin: .named(skin), room: 390, isCompact: true))
        let view = PageView.make(editor), host = window.rootViewController!.view!
        view.frame = host.bounds
        host.addSubview(view)
        host.layoutIfNeeded()
        XCTAssert(view.becomeFirstResponder())
        return (editor, view)
    }

    // MARK: 比

    /// 一处不一样，后面的就不用比了。
    private struct Odd: Error {
        init(_ what: String) { XCTFail(what) }
    }

    /// 每一段字挂着什么样子，写成字好比。
    private func dump(_ text: NSTextStorage) -> [String] {
        var out: [String] = []
        let light = UITraitCollection(userInterfaceStyle: .light)
        for at in 0..<text.length {
            let own = text.attributes(at: at, effectiveRange: nil)
            var parts: [String] = []
            // 中文字体是系统后来换上的，换没换不算。
            if let font = own[.font] as? UIFont { parts.append("\(font.pointSize) \(font.fontDescriptor.symbolicTraits.contains(.traitBold))") }
            if let color = own[.foregroundColor] as? UIColor { parts.append("\(color.resolvedColor(with: light))") }
            if let kern = own[.kern] as? CGFloat { parts.append(String(format: "距 %.2f", kern)) }
            if let shape = own[.paragraphStyle] as? NSParagraphStyle { parts.append("行 \(shape.minimumLineHeight) 缩 \(shape.headIndent) \(shape.tailIndent) \(shape.alignment.rawValue)") }
            if let look = own[.look] as? LineLook {
                let cells = look.cells.map { "\($0.start)-\($0.end)@\($0.left)+\($0.width) \($0.words.string)" }
                parts.append("\(look.kind) \(String(describing: look.block)) \(look.indent) \(look.edge) \(look.baseline) \(look.above) \(look.below) \(look.isFolded) \(look.isWrapped) \(look.isFirst) \(look.isLast) \(cells)")
            }
            for key in [NSAttributedString.Key.wash, .dots, .goal, .underlineStyle, .strikethroughStyle] where own[key] != nil { parts.append(key.rawValue) }
            out.append(parts.joined(separator: "，"))
        }
        return out
    }

    private func check(_ editor: Editor, _ view: PageView, _ what: String) throws {
        let text = view.textStorage.string, select = view.selectedRange
        guard text == editor.draft.text else { throw Odd("\(what)：文字不一样\n\(text)\n====\n\(editor.draft.text)") }
        let fresh = NSTextStorage(string: text)
        let styler = Styler(page: editor.page) { LineLook.Picture(target: $0, label: "") } diagram: { [page = editor.page] in Diagrams.shared.state($0, skin: page.skin, size: page.size, isOpen: $1) {} }
        styler.lay(Draft(text).paint(since: 0, select: Range(select)!).lines, into: fresh, caret: select)
        let (want, have) = (dump(fresh), dump(view.textStorage))
        guard let at = want.indices.first(where: { want[$0] != have[$0] }) else { return }
        let words = text as NSString, line = words.substring(with: words.lineRange(for: NSRange(location: at, length: 0)))
        throw Odd("\(what)，光标在 \(select)，第 \(at) 个字，这一行是“\(line)”\n该是：\(want[at])\n现在：\(have[at])\n====\n\(text)")
    }

    private func put(_ view: PageView, _ from: Int, _ to: Int, _ words: String) throws {
        let start = try XCTUnwrap(view.position(from: view.beginningOfDocument, offset: from))
        let end = try XCTUnwrap(view.position(from: view.beginningOfDocument, offset: to))
        view.replace(try XCTUnwrap(view.textRange(from: start, to: end)), withText: words)
    }

    // MARK: 表格

    func testNarrowerTableComesBack() async throws {
        // 平板上纸宽，要长一点才放不下。
        let wide = String(repeating: Self.long, count: 4), (editor, view) = try await open("| 甲 | 乙 |\n| --- | --- |\n| 短 | 短 |\n| \(wide) | 短 |\n\n完")
        view.selectedRange = NSRange(location: view.textStorage.length, length: 0)
        XCTAssertEqual(editor.look(at: 0)?.isWrapped, true)
        let long = (view.textStorage.string as NSString).range(of: wide)
        try put(view, long.location, NSMaxRange(long), "短")
        view.selectedRange = NSRange(location: view.textStorage.length, length: 0)
        XCTAssertEqual(editor.look(at: 0)?.isWrapped, false)
        try check(editor, view, "改窄了")
    }

    func testWideTableFoldsHoweverTheCaretLeaves() async throws {
        let row = "| \(Self.long) | \(Self.long) | \(Self.long) |"
        let (editor, view) = try await open("前\n\n\(row)\n| --- | --- | --- |\n\(row)")
        let isFolded = { editor.look(at: (view.textStorage.string as NSString).range(of: row, options: .backwards).location)?.isFolded }
        // 篇末那一行，光标停在最后也是在写它。
        view.selectedRange = NSRange(location: view.textStorage.length, length: 0)
        XCTAssertEqual(isFolded(), false)
        view.selectedRange = NSRange(location: 1, length: 0)
        XCTAssertEqual(isFolded(), true)
        view.insertText("\n多\n几\n行")
        // 光标在表格里的时候撤销上面的，光标跟着去了上面。
        view.selectedRange = NSRange(location: view.textStorage.length, length: 0)
        view.undoManager?.undo()
        XCTAssertEqual(isFolded(), true)
        view.selectedRange = NSRange(location: view.textStorage.length, length: 0)
        XCTAssertEqual(isFolded(), false)
        view.resignFirstResponder()
        XCTAssertEqual(isFolded(), true)
    }

    func testRestOfTheTableLinesUpWhenARowGoes() async throws {
        let (editor, view) = try await open("| 甲 | 乙 |\n| --- | --- |\n| 短 | 短 |\n| 长一些的字 | 短 |\n\n完")
        let row = (view.textStorage.string as NSString).range(of: "| 长一些的字 | 短 |\n")
        try put(view, row.location, NSMaxRange(row), "")
        view.selectedRange = NSRange(location: view.textStorage.length, length: 0)
        try check(editor, view, "删了一行")
    }

    // MARK: 随手乱改

    private struct Dice: RandomNumberGenerator {
        var state: UInt64
        mutating func next() -> UInt64 {
            state &+= 0x9E37_79B9_7F4A_7C15
            var word = state
            word = (word ^ (word >> 30)) &* 0xBF58_476D_1CE4_E5B9
            word = (word ^ (word >> 27)) &* 0x94D0_49BB_1331_11EB
            return word ^ (word >> 31)
        }
    }

    private func shake(_ seed: UInt64, skin: String = "native") async throws {
        let long = Self.long
        let start = "# 标题\n\n一段**粗**字和`代码`。\n\n- [ ] 一\n- 二\n  1. 三\n\n> 引用\n> [!tip] 提示\n\n| 甲 | 乙 |\n| --- | --- |\n| 1 | 2 |\n| \(long)\(long) | 2 |\n\n```js\nlet a\n```\n"
        let bits = ["\n", "\n\n", "**", "`", "- ", "> ", "# ", "|", "字", "ab", " ", "```\n", "[[", "]]", "| 三 |\n", long, "| \(long) | 四 |\n"]
        let (editor, view) = try await open(start, skin: skin)
        var dice = Dice(state: seed)
        for turn in 0..<120 {
            let text = view.textStorage.string as NSString
            let place = Int.random(in: 0...text.length, using: &dice)
            let line = text.lineRange(for: NSRange(location: place, length: 0))
            switch Int.random(in: 0..<9, using: &dice) {
            case 0: view.undoManager?.undo()
            // 整行地删、整行地插。
            case 1: try put(view, line.location, NSMaxRange(line), "")
            case 2: try put(view, line.location, line.location, ["| \(long) | 四 |\n", "| 三 | 四 |\n", "| 三 |\n", "> 五\n"].randomElement(using: &dice)!)
            case 3:
                view.selectedRange = NSRange(location: place, length: 0)
                view.insertText("\n")
            case 4:
                view.selectedRange = NSRange(location: place, length: 0)
                view.deleteBackward()
            default:
                let length = Int.random(in: 0..<3, using: &dice) == 0 ? min(text.length - place, Int.random(in: 0..<20, using: &dice)) : 0
                try put(view, place, place + length, bits.randomElement(using: &dice)!)
            }
            try check(editor, view, "\(seed) 第 \(turn) 次")
            if Int.random(in: 0..<3, using: &dice) == 0 {
                view.selectedRange = NSRange(location: Int.random(in: 0...view.textStorage.length, using: &dice), length: 0)
                try check(editor, view, "\(seed) 第 \(turn) 次以后")
            }
        }
    }

    func testAnyEdits1() async throws { try await shake(1) }
    func testAnyEdits2() async throws { try await shake(2) }
    func testAnyEdits3() async throws { try await shake(3, skin: "manuscript") }

    // MARK: 输入法

    /// 换候选、取消、选定、撤销，夹着生僻字、组合音标，停在记号旁边，两面都一样。
    func testComposingAtTheEdges() async throws {
        let text = "看**重点**和`代码`，𠮷e\u{301}。\n\n- [ ] 事\n", whole = text as NSString
        let (editor, page) = try await open(text), code = CodeView.make(editor), host = window.rootViewController!.view!
        editor.codeSheet = code
        code.frame = host.bounds
        host.addSubview(code)
        host.layoutIfNeeded()
        func check(_ what: String, _ want: String) {
            XCTAssertEqual(editor.draft.text, want, what)
            XCTAssertEqual(page.textStorage.string, want, "排版，\(what)")
            XCTAssertEqual(code.own.string, want, "源码，\(what)")
        }
        let spots = ["**重点", "重点**", "`代码", "代码`", "𠮷", "e\u{301}", "。", "事"].flatMap { part -> [Int] in
            let range = whole.range(of: part)
            return [range.location, NSMaxRange(range)]
        }
        for (name, view) in [("排版", page as UITextView), ("源码", code)] {
            XCTAssert(view.becomeFirstResponder())
            for spot in spots + [0, whole.length] {
                func compose(_ letters: String) { view.setMarkedText(letters, selectedRange: NSRange(location: letters.utf16.count, length: 0)) }
                view.selectedRange = NSRange(location: spot, length: 0)
                for letters in ["n", "ni", "ni'h", "你", "nihao"] { compose(letters) }
                XCTAssertEqual(editor.draft.text, text, "没选定之前不算")
                compose("")
                view.unmarkText()
                await Task.yield()
                check("\(name)在 \(spot) 取消", text)
                compose("nihao")
                view.insertText("你好，𠮷")
                check("\(name)在 \(spot) 选定", whole.replacingCharacters(in: NSRange(location: spot, length: 0), with: "你好，𠮷"))
                XCTAssertEqual(view.selectedRange, NSRange(location: spot + 5, length: 0))
                view.undoManager?.undo()
                check("\(name)在 \(spot) 撤销", text)
            }
            // 打到一半换一种看法，打出来的字母留下。
            view.selectedRange = NSRange(location: 1, length: 0)
            view.setMarkedText("ma", selectedRange: NSRange(location: 2, length: 0))
            editor.turn(to: view === page ? .code : .page)
            XCTAssertNil(view.markedTextRange)
            check("\(name)打到一半换看法", whole.replacingCharacters(in: NSRange(location: 1, length: 0), with: "ma"))
            view.undoManager?.undo()
            check("\(name)换完撤销", text)
            // 新的一面上了屏才摆好，摆好之前没有人能在上面写。
            _ = (editor.settled(.code), editor.settled(.page))
        }
    }

    // MARK: 账号块

    /// 旁白不念，系统改写要跳过，分享的原文里没有；两面都一样。
    /// 接着上次的地方打开，只是来看的，键盘不自己冒出来；刚新建的马上能写。
    func testKeyboardWaitsToBeAsked() async throws {
        let place = try await model.library.addOwn(name: "测试"), host = window.rootViewController!.view!
        for (mode, isNew) in [(ViewMode.page, false), (.code, false), (.page, true), (.code, true)] {
            let card = try await model.library.create(in: place.id, folder: "", name: "\(mode) \(isNew)", text: "# 茶\n\n一段字。\n")
            model.fresh = isNew ? card.id : nil
            let editor = Editor(model: model, opened: try await model.library.open(card.id), page: PageStyle(skin: .named("native"), room: 390, isCompact: true))
            editor.restore(mode, Perch(place: 3), NSRange(location: 3, length: 0))
            let view: UIView = mode == .page ? PageView.make(editor) : CodeView.make(editor)
            view.frame = host.bounds
            host.addSubview(view)
            host.layoutIfNeeded()
            try await Task.sleep(for: .milliseconds(300))
            XCTAssertEqual(view.isFirstResponder, isNew, "\(mode) \(isNew)")
            view.removeFromSuperview()
            await editor.close()
        }
    }

    func testSecretsStayHome() async throws {
        let text = "前面\n\n```server\nhost: nas\npassword: 春天的茶\n```\n\n后面\n", whole = text as NSString
        let (editor, page) = try await open(text), code = CodeView.make(editor), host = window.rootViewController!.view!
        editor.codeSheet = code
        code.frame = host.bounds
        host.addSubview(code)
        host.layoutIfNeeded()
        XCTAssertFalse(editor.handed.contains("春天的茶"))
        for view in [page as UITextView, code] {
            page.resignFirstResponder()
            view.selectedRange = NSRange(location: 0, length: 0)
            for words in [view.accessibilityValue, view.accessibilityAttributedValue?.string] {
                XCTAssertFalse(words?.contains("春天的茶") == true, words ?? "")
                XCTAssert(words?.contains("后面") == true)
                XCTAssertEqual(words?.utf16.count, whole.length)
            }
            let skipped = view.delegate?.textView?(view, writingToolsIgnoredRangesInEnclosingRange: NSRange(location: 0, length: whole.length)).map(\.rangeValue) ?? []
            XCTAssertTrue(skipped.contains { NSIntersectionRange($0, whole.range(of: "春天的茶")).length == 4 })
            XCTAssertNotNil(view.textDragDelegate)
            XCTAssertTrue(editor.holdsSecret(whole.range(of: "天的")))
            XCTAssertFalse(editor.holdsSecret(whole.range(of: "后面")))
        }
    }

    // MARK: 存

    /// 等着存的有好几个，前一次存完，不许有谁在原地打转。
    func testSavingFromSeveralPlacesAtOnce() async throws {
        let (editor, view) = try await open("一")
        for word in ["二", "三"] {
            view.insertText(word)
            let saves = (0..<4).map { _ in Task { await editor.save() } }
            for save in saves { await save.value }
        }
        let saved = try await model.library.open(editor.doc)
        XCTAssertEqual(saved.text, view.textStorage.string)
        XCTAssertNil(editor.trouble)
    }

    // MARK: 换行是两个字符的

    /// 方向键走的那一下，系统自己的。
    private func step(_ view: UITextView, _ name: String) throws {
        let action = NSSelectorFromString(name)
        guard view.responds(to: action) else { throw XCTSkip("系统没有 \(name)") }
        typealias Move = @convention(c) (AnyObject, Selector, Bool, AnyObject?) -> Unmanaged<AnyObject>?
        _ = unsafeBitCast(view.method(for: action), to: Move.self)(view, action, false, nil)
    }

    /// 左右走不停在换行的两个字符中间。从那里打的字，存好以后不把一行断成两行。
    func testArrowsStepOverTheWholeNewline() async throws {
        let text = "第一行\r\n第二行\r\n", (editor, view) = try await open(text)
        view.selectedRange = NSRange(location: 3, length: 0)
        try step(view, "_moveRight:withHistory:")
        XCTAssertEqual(view.selectedRange, NSRange(location: 5, length: 0))
        try step(view, "_moveLeft:withHistory:")
        XCTAssertEqual(view.selectedRange, NSRange(location: 3, length: 0))
        // 不是从隔壁走过来的，算在这一行的末尾。
        view.selectedRange = NSRange(location: 0, length: 0)
        view.selectedRange = NSRange(location: 4, length: 0)
        view.insertText("hao")
        await editor.save()
        var saved = try await onDisk(editor)
        XCTAssertEqual(saved, "第一行hao\r\n第二行\r\n")
        // 拼音也一样。
        view.selectedRange = NSRange(location: 0, length: 0)
        view.selectedRange = NSRange(location: 7, length: 0)
        view.setMarkedText("ni", selectedRange: NSRange(location: 2, length: 0))
        view.setMarkedText("你", selectedRange: NSRange(location: 1, length: 0))
        view.unmarkText()
        await editor.save()
        saved = try await onDisk(editor)
        XCTAssertEqual(saved, "第一行hao你\r\n第二行\r\n")
        // 在下一行的开头退格，两行并成一行，不剩半个换行。
        view.selectedRange = NSRange(location: (view.textStorage.string as NSString).range(of: "第二行").location, length: 0)
        view.deleteBackward()
        await editor.save()
        saved = try await onDisk(editor)
        XCTAssertEqual(saved, "第一行hao你第二行\r\n")
        XCTAssertEqual(editor.draft.text, view.textStorage.string)
    }

    /// 源码那一面也一样。
    func testArrowsStepOverTheWholeNewlineInSource() async throws {
        let (editor, _) = try await open("第一行\r\n第二行\r\n"), code = CodeView.make(editor), host = window.rootViewController!.view!
        code.frame = host.bounds
        host.addSubview(code)
        host.layoutIfNeeded()
        editor.turn(to: .code)
        XCTAssert(code.becomeFirstResponder())
        code.selectedRange = NSRange(location: 3, length: 0)
        try step(code, "_moveRight:withHistory:")
        XCTAssertEqual(code.selectedRange.location, 5)
        try step(code, "_moveLeft:withHistory:")
        XCTAssertEqual(code.selectedRange.location, 3)
        code.selectedRange = NSRange(location: 0, length: 0)
        code.selectedRange = NSRange(location: 4, length: 0)
        code.insertText("hao")
        await editor.save()
        var saved = try await onDisk(editor)
        XCTAssertEqual(saved, "第一行hao\r\n第二行\r\n")
        code.selectedRange = NSRange(location: 8, length: 0)
        code.deleteBackward()
        await editor.save()
        saved = try await onDisk(editor)
        XCTAssertEqual(saved, "第一行hao第二行\r\n")
    }

    /// 选着字往外伸也不停在中间；一个字一个字的换行不受影响。
    func testSeam() {
        let text = "第一行\r\n第二行\r\n" as NSString
        for (was, now, want) in [(3..<3, 4..<4, 5..<5), (5..<5, 4..<4, 3..<3), (0..<0, 4..<4, 3..<3), (1..<3, 1..<4, 1..<5), (5..<7, 4..<7, 3..<7), (3..<3, 3..<4, 3..<5), (5..<5, 4..<5, 3..<5), (1..<5, 1..<4, 1..<3), (7..<7, 8..<8, 8..<8), (8..<8, 9..<9, 10..<10)] {
            var seam = Seam()
            _ = seam.settle(NSRange(was), in: text)
            XCTAssertEqual(seam.settle(NSRange(now), in: text), NSRange(want), "\(was) 到 \(now)")
        }
        var seam = Seam()
        XCTAssertEqual(seam.settle(NSRange(location: 4, length: 0), in: "第一行\n第二行\n"), NSRange(location: 4, length: 0))
    }

    private func onDisk(_ editor: Editor) async throws -> String { String(decoding: try Data(contentsOf: await model.library.url(of: editor.doc)), as: UTF8.self) }

    // MARK: 连哪一篇

    func testLinkNamesAreOfferedOnlyWhileTyping() async throws {
        let (editor, view) = try await open("看[[备\n\n```\n码\n```\n")
        view.selectedRange = NSRange(location: 4, length: 0)
        XCTAssertNil(editor.asking?.words)
        view.insertText("份")
        XCTAssertEqual(editor.asking?.words, "备份")
        view.selectedRange = NSRange(location: 4, length: 0)
        XCTAssertEqual(editor.asking?.words, "备")
        view.selectedRange = NSRange(location: 1, length: 0)
        XCTAssertNil(editor.asking?.words)
        view.selectedRange = NSRange(location: 4, length: 0)
        XCTAssertNil(editor.asking?.words)
        view.selectedRange = NSRange(location: (view.textStorage.string as NSString).range(of: "码").location + 1, length: 0)
        view.insertText("[[")
        XCTAssertNil(editor.asking?.words)
    }
}
