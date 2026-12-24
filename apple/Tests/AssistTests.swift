import MarkioAssist
import MarkioLibrary
import SwiftUI
import XCTest

@testable import Markio

/// 只放在内存里的密钥，不碰模拟器的钥匙串。
private final class Pocket: SecretStore, @unchecked Sendable {
    private let lock = NSLock()
    private var all: [String: String] = [:]

    func secret(for name: String) throws -> String? { lock.withLock { all[name] } }
    func set(_ secret: String?, for name: String) throws { lock.withLock { all[name] = secret } }
}

/// 手机和平板上的助手。模型是本机端口上假的那个。平板和手机各跑一遍。
@MainActor
final class AssistTests: XCTestCase {
    private var root: URL!
    private nonisolated static let old = "三月的头一次例会，定下来了几件事情，大家都没有什么意见。", new = "三月头一次例会定下了几件事，大家没有意见。"
    private static let notes = [
        "会议纪要.md": "# 会议纪要\n\n\(old)\n\n小林周三交清单。\n",
        "绿茶.md": "# 绿茶\n\n绿茶不发酵。\n\n## 水温\n\n水温八十度左右最合适，太烫了会苦。\n",
    ]

    override func setUp() async throws { root = FileManager.default.temporaryDirectory.appending(path: "assist-\(UUID().uuidString)") }
    override func tearDown() async throws { try? FileManager.default.removeItem(at: root) }

    private func start(_ reply: @escaping @Sendable (FakeModel.Seen, Int) -> FakeModel.Answer) async throws -> (fake: FakeModel, model: AppModel, editor: Editor, window: UIWindow) {
        let folder = root.appending(path: "资料"), fake = try FakeModel(reply)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        for (path, text) in Self.notes { try Data(text.utf8).write(to: folder.appending(path: path)) }
        let store = try Store(home: root.appending(path: "home"), files: root.appending(path: "files"), device: "测试", secrets: Pocket())
        _ = try await store.library.addFolder(folder, name: nil)
        store.mind.change {
            $0.provider = "ollama"
            $0.bases["ollama"] = fake.base
            $0.models["ollama"] = ModelInfo(id: "试的模型")
            $0.allowed = ["http://127.0.0.1:\(fake.port)"]
        }
        let model = AppModel(store)
        await store.begin()
        let scene = try XCTUnwrap(UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }.first), window = UIWindow(windowScene: scene)
        window.rootViewController = UIHostingController(rootView: MainWindow(model).themed(with: .named("native"), shade: .light))
        window.makeKeyAndVisible()
        addTeardownBlock { @MainActor in
            model.talk.stop()
            await store.saveAll()
            window.isHidden = true
            window.rootViewController = nil
            await store.library.stop()
            fake.stop()
        }
        try await until { model.isRestored && model.docs.count == Self.notes.count }
        await model.open(Where(place: model.places[0].id, path: "会议纪要.md"))
        try await until { model.talk.editor?.card.path == "会议纪要.md" && model.talk.editor?.surface != nil }
        return (fake, model, try XCTUnwrap(model.talk.editor), window)
    }

    private func until(_ line: UInt = #line, _ isDone: @escaping () -> Bool) async throws {
        var left = 400
        while left > 0, !isDone() {
            try await Task.sleep(for: .milliseconds(20))
            left -= 1
        }
        XCTAssertTrue(left > 0, "等不到", line: line)
    }

    private func select(_ words: String, _ editor: Editor) throws {
        let range = (editor.draft.text as NSString).range(of: words)
        XCTAssertNotEqual(range.location, NSNotFound)
        editor.surface?.rewrite(select: range) { _ in }
    }

    private func job(_ id: String) throws -> Job { try XCTUnwrap(Mind.catalogue.job(id)) }

    func test换上以后一步退回来() async throws {
        let (fake, _, editor, _) = try await start { _, _ in FakeModel.say(Self.new) }, before = editor.draft.text
        try select(Self.old, editor)
        XCTAssertEqual(editor.helpMenu?.title, "助手")
        editor.start(try job("polish"))
        let run = try XCTUnwrap(editor.job)
        try await until { run.stage == .done }
        XCTAssertEqual(editor.draft.text, before)
        XCTAssertFalse(String(decoding: fake.seen[0].body, as: UTF8.self).contains("小林"))
        run.swap()
        XCTAssertEqual(editor.draft.text, before.replacingOccurrences(of: Self.old, with: Self.new))
        editor.undoManager.undo()
        XCTAssertEqual(editor.draft.text, before)
    }

    func test问整个库点编号跳过去() async throws {
        let (fake, model, _, _) = try await start { _, _ in FakeModel.say("八十度左右 [1]。") }, talk = model.talk
        talk.open()
        talk.drop(.here)
        talk.carry(.library)
        talk.words = "绿茶水温多少合适？"
        talk.send()
        try await until { !talk.isBusy && talk.turns.count == 1 }
        XCTAssertEqual(talk.turns[0].turn.end, .done, talk.turns[0].turn.trouble ?? "")
        XCTAssertEqual(talk.turns[0].turn.answer, "八十度左右 [1]。")
        XCTAssertTrue(String(decoding: fake.seen[0].body, as: UTF8.self).contains("太烫了会苦"))
        try await until { talk.turns[0].page.height > 10 }
        talk.follow(Goal(target: "[1]", anchor: nil, isExternal: false)) { _ in }
        try await until { model.talk.editor?.card.path == "绿茶.md" && model.talk.editor?.surface != nil }
        // 手机上它盖着正文，点了就收起来；平板上留在旁边。
        XCTAssertEqual(talk.isOpen, model.isDesk)
    }

    private func show(_ page: AnswerPage, _ width: CGFloat = 370) throws -> UIWindow {
        let scene = try XCTUnwrap(UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }.first), window = UIWindow(windowScene: scene)
        window.rootViewController = UIHostingController(rootView: Follower { AnswerView(page: page).frame(width: width) }.themed(with: .named("native"), shade: .light))
        window.makeKeyAndVisible()
        addTeardownBlock { @MainActor in
            window.isHidden = true
            window.rootViewController = nil
        }
        return window
    }

    private func scroll(_ page: AnswerPage) throws -> UIScrollView { try XCTUnwrap(sequence(first: page.sheet.superview, next: { $0?.superview }).lazy.compactMap { $0 as? UIScrollView }.first) }

    /// 停在最底下，只摆露出来的那一截，最后一行在里面。
    private func atEnd(_ page: AnswerPage, _ line: UInt = #line) async throws {
        let sheet = page.sheet, view = try scroll(page), holder = try XCTUnwrap(sheet.superview)
        try await until(line) { abs(sheet.frame.maxY - page.height) < 1 && abs(view.contentOffset.y - (view.contentSize.height + view.adjustedContentInset.bottom - view.bounds.height)) < 1 }
        XCTAssertEqual(holder.bounds.height, page.height, accuracy: 1, line: line)
        XCTAssertEqual(sheet.contentOffset.y, sheet.frame.minY, line: line)
        XCTAssertLessThan(sheet.frame.height, 1800, line: line)
        let last = sheet.subviews.flatMap { [$0] + $0.subviews }.map { $0.convert($0.bounds, to: holder).maxY }.max() ?? 0
        XCTAssertGreaterThan(last, page.height - 60, line: line)
    }

    /// 边来边长高，和一次给齐的一样高，每一行都在。停在底下的跟着走，人往上翻了就不动。
    func test回答边来边长高() async throws {
        let page = AnswerPage(), window = try show(page), pieces = (1...30).map { "第 \($0) 段，水温八十度左右最合适，太烫了会苦，太凉了泡不出香气。\n\n" }
        for piece in pieces {
            page.append(piece)
            try await Task.sleep(for: .milliseconds(15))
        }
        try await atEnd(page)
        let grown = page.height
        func tops(_ page: AnswerPage) -> String {
            var out: [Int] = []
            page.sheet.textLayoutManager?.enumerateTextLayoutFragments(from: nil, options: []) { out.append(Int($0.layoutFragmentFrame.minY)); return true }
            return out.map(String.init).joined(separator: " ")
        }
        let was = tops(page), view = try scroll(page)
        view.contentOffset.y -= 400
        try await Task.sleep(for: .milliseconds(150))
        let place = view.contentOffset.y
        page.append("\n\n后来又添的。")
        try await Task.sleep(for: .milliseconds(200))
        XCTAssertEqual(view.contentOffset.y, place, accuracy: 1)
        view.contentOffset.y = view.contentSize.height + view.adjustedContentInset.bottom - view.bounds.height
        try await Task.sleep(for: .milliseconds(150))
        page.append("\n\n再添一段。")
        try await atEnd(page)
        window.isHidden = true
        // 以前的对话打开来，看到的也是最后说的。
        let whole = AnswerPage(pieces.joined())
        _ = try show(whole)
        try await until { whole.height > 600 }
        XCTAssertEqual(grown, whole.height, accuracy: 1, was + "\n" + tops(whole))
        try await atEnd(whole)
    }

    /// 两万字的后面接着来，摆上屏也不卡。
    func test两万字边说边摆() async throws {
        let piece = "水温八十度左右最合适，**太烫了**会苦，太凉了泡不出香气 [1]。\n\n- 嫩芽 `75°`\n- 老叶高一点\n\n"
        let page = AnswerPage(String(repeating: piece, count: 20_000 / piece.count), numbers: [1]), window = try show(page)
        try await until { page.height > 5000 }
        try await Task.sleep(for: .milliseconds(300))
        var spent: [Double] = []
        for _ in 0..<60 {
            let start = ContinuousClock.now
            page.append(String(piece.prefix(24)))
            window.rootViewController?.view.setNeedsLayout()
            window.layoutIfNeeded()
            CATransaction.flush()
            spent.append((ContinuousClock.now - start) / .milliseconds(1))
            try await Task.sleep(for: .milliseconds(16))
        }
        spent.sort()
        print("SPEED 两万字后面接着来，添上再摆好：一半 \(spent[30].formatted(.number.precision(.fractionLength(1)))) 毫秒，最慢 \(spent[59].formatted(.number.precision(.fractionLength(1)))) 毫秒，高 \(Int(page.height))")
        XCTAssertLessThan(spent[30], 30)
    }

    /// 系统自己的那套正则碰上一行上百万字的，后面的密码也认得。
    func test一百万字的一行后面的密码也不发() {
        for piece in ["iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJ", "password=", "密码 a ", "token:\"", "a|", "sk-"] {
            let long = String(repeating: piece, count: 1_000_000 / piece.count), start = ContinuousClock.now
            XCTAssertFalse(Cleaned(cleaning: long + "\n密码：abc12345\n").text.contains("abc12345"), piece)
            XCTAssertLessThan((ContinuousClock.now - start) / .seconds(1), 8, piece)
        }
    }

    func test停下还留着() async throws {
        let (fake, model, _, _) = try await start { _, _ in FakeModel.say("一二三四五六七八九十一二三四五六七八九十", step: 1, pause: 0.1) }, talk = model.talk
        talk.open()
        talk.words = "数一数"
        talk.send()
        try await until { talk.turns.last?.hasWords == true }
        talk.stop()
        try await until { !talk.isBusy }
        XCTAssertEqual(talk.turns[0].turn.end, .stopped)
        XCTAssertFalse(talk.turns[0].turn.answer.isEmpty)
        try await until { fake.active == 0 }
    }

    func test像问话的先摆原文() async throws {
        let (_, model, _, _) = try await start { _, _ in FakeModel.say("") }, quotes = Quotes()
        await quotes.look("绿茶水温多少合适？", in: .all, model)
        XCTAssertEqual(quotes.found.first?.card.path, "绿茶.md")
        await quotes.look("绿茶", in: .all, model)
        XCTAssertTrue(quotes.found.isEmpty)
    }

    func test系统的写作工具绕开密码块() async throws {
        let (_, model, editor, _) = try await start { _, _ in FakeModel.say("") }
        _ = model
        let page = try XCTUnwrap(editor.surface as? PageView), secret = "\n\n```server\npassword: 我的密码\n```\n"
        page.selectedRange = NSRange(location: (editor.draft.text as NSString).length, length: 0)
        editor.press(.insert(block: secret.trimmingCharacters(in: .newlines)))
        try await until { !editor.secrets.isEmpty }
        let text = editor.draft.text as NSString, own = text.range(of: "我的密码")
        let shut = page.textView(page, writingToolsIgnoredRangesInEnclosingRange: NSRange(location: 0, length: text.length)).map(\.rangeValue)
        XCTAssertTrue(shut.contains { NSIntersectionRange($0, own) == own }, "\(shut)")
    }
}
