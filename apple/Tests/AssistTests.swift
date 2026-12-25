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

    /// 切到别的应用，也许就回不来了：问的、已经写出来的、打了一半的都在盘上。
    func test切走以前先存好() async throws {
        let half = FakeModel.line(["choices": [["index": 0, "delta": ["content": "一二三四"], "finish_reason": NSNull()]]])
        let (_, model, _, _) = try await start { _, _ in FakeModel.Answer(chunks: [half], hangs: true) }, talk = model.talk, home = root.appending(path: "home")
        talk.open()
        talk.drop(.here)
        talk.words = "说长一点"
        talk.send()
        try await until { talk.turns.last?.hasWords == true }
        talk.words = "下一句的一半"
        model.store.goAway()
        var turn: Chat.Turn?, stand: Stand?
        for _ in 0..<200 where turn?.answer != "一二三四" || stand?.words != "下一句的一半" {
            try await Task.sleep(for: .milliseconds(20))
            let mind = Mind(home: home, secrets: Pocket())
            turn = await mind.chats.open(talk.chat.id)?.turns.last
            stand = await mind.stands.stand(of: [model.mark])
        }
        XCTAssertEqual(turn?.question, "说长一点")
        XCTAssertEqual(turn?.answer, "一二三四")
        XCTAssertEqual(turn?.end, .cut)
        XCTAssertEqual(stand, Stand(isOpen: true, chat: talk.chat.id, words: "下一句的一半", carries: []))
        model.store.comeBack()
        XCTAssertTrue(talk.isBusy, "存一下，不打断它")
        talk.stop()
        try await until { !talk.isBusy && talk.filed > 0 }
        // 这个窗口被收走了，再开一次还是它。
        let next = AppModel(model.store)
        next.mark = model.mark
        next.isDesk = model.isDesk
        await next.restore()
        XCTAssertEqual(next.talk.carries, [])
        XCTAssertEqual(next.talk.words, "下一句的一半")
        try await until { next.talk.turns.map(\.turn.question) == ["说长一点"] }
        // 手机上它盖住一整页，一打开不先看见它。
        XCTAssertEqual(next.talk.isOpen, model.isDesk)
    }

    // MARK: 手机上一次只看一篇

    /// 手机上才有的几样，平板上不跑。
    private func onPhone(_ model: AppModel) throws { if model.isDesk { throw XCTSkip("平板上有标签，那一栏也不盖着正文") } }

    private func rewrite(_ editor: Editor) async throws -> JobRun {
        try select(Self.old, editor)
        editor.start(try job("polish"))
        let run = try XCTUnwrap(editor.job)
        try await until { run.stage == .done }
        return run
    }

    private func ask(_ words: String, _ talk: Talk) async throws -> Showing {
        let count = talk.turns.count
        talk.words = words
        talk.send()
        try await until { !talk.isBusy && talk.turns.count == count + 1 }
        return try XCTUnwrap(talk.turns.last)
    }

    /// 切走以后，系统给的那一会儿等正写着的写完再还，不用重来再付一遍。
    func test切走了也听它说完() async throws {
        let (_, model, editor, _) = try await start { _, _ in FakeModel.say("一二三四五六七八九十一二三四五六七八九十", step: 1, pause: 0.12) }, talk = model.talk
        talk.words = "数一数"
        talk.send()
        try await until { talk.turns.last?.hasWords == true }
        await model.store.goAway().value
        XCTAssertFalse(talk.isBusy)
        XCTAssertEqual(talk.turns.last?.turn.end, .done)
        let mind = Mind(home: root.appending(path: "home"), secrets: Pocket()), kept = await mind.chats.open(talk.chat.id)
        XCTAssertEqual(kept?.turns.last?.answer, "一二三四五六七八九十一二三四五六七八九十")
        model.store.comeBack()
        // 卡片也一样。
        try select(Self.old, editor)
        editor.start(try job("polish"))
        let run = try XCTUnwrap(editor.job)
        try await until { run.hasWords }
        await model.store.goAway().value
        XCTAssertEqual(run.stage, .done)
        // 回来了就不再占着。
        model.store.comeBack()
        run.go()
        try await until { run.hasWords }
        let away = model.store.goAway(), start = ContinuousClock.now
        model.store.comeBack()
        await away.value
        XCTAssertLessThan((ContinuousClock.now - start) / .seconds(1), 1.5)
        XCTAssertTrue(run.isRunning)
        run.close()
    }

    /// 这一篇摆在哪一摞里。
    private func rail(_ editor: Editor) throws -> UINavigationController {
        let page = try XCTUnwrap(editor.surface as? UIResponder)
        return try XCTUnwrap(sequence(first: page) { $0.next }.lazy.compactMap { $0 as? UINavigationController }.first)
    }

    /// 返回先收卡片，正写着的先停下，再退才回书架。
    func test返回先收卡片() async throws {
        let (fake, model, editor, _) = try await start { _, at in FakeModel.say(Self.new, step: 2, pause: at == 1 ? 0.15 : 0) }, doc = editor.doc
        try onPhone(model)
        let run = try await rewrite(editor), nav = try rail(editor)
        try await until { nav.topViewController?.navigationItem.hidesBackButton == true }
        // 系统自己退出去的也一样：收了卡片，还回到这一篇。
        nav.popViewController(animated: false)
        try await until { editor.job == nil }
        XCTAssertFalse(run.isRunning)
        try await Task.sleep(for: .seconds(2))
        XCTAssertEqual(model.doc, doc)
        XCTAssertTrue(model.talk.editor === editor)
        XCTAssertEqual(try rail(editor).viewControllers.count, 2, "屏幕上也还是这一篇")
        XCTAssertNotNil((editor.surface as? PageView)?.window)
        try select(Self.old, editor)
        editor.start(try job("polish"))
        let next = try XCTUnwrap(editor.job)
        try await until { next.hasWords }
        model.stepBack()
        try await until { !next.isRunning && fake.active == 0 }
        XCTAssertEqual(next.stage, .partial("停下了"))
        XCTAssertTrue(editor.job === next && model.doc == doc)
        model.stepBack()
        XCTAssertTrue(editor.job == nil && model.doc == doc)
        try await until { nav.topViewController?.navigationItem.hidesBackButton == false }
        model.stepBack()
        XCTAssertNil(model.doc)
    }

    /// 写好了还没放进去，点编号去看别的一篇，再回来还在。用掉以后才收走。
    func test去看别的再回来卡片还在() async throws {
        let (_, model, editor, _) = try await start { seen, _ in FakeModel.say(seen.last.contains("改得更通顺") ? Self.new : "八十度左右 [1]。") }, talk = model.talk
        try onPhone(model)
        let run = try await rewrite(editor)
        talk.open()
        talk.drop(.here)
        talk.carry(.library)
        _ = try await ask("绿茶水温多少合适？", talk)
        talk.follow(Goal(target: "[1]", anchor: nil, isExternal: false)) { _ in }
        try await until { model.talk.editor?.card.path == "绿茶.md" }
        XCTAssertFalse(talk.isOpen)
        try await Task.sleep(for: .seconds(2.5))
        model.show(editor.doc)
        try await until { model.talk.editor?.card.path == "会议纪要.md" && model.talk.editor?.surface != nil }
        XCTAssertTrue(model.talk.editor === editor && editor.job === run && run.stage == .done)
        run.swap()
        XCTAssertTrue(editor.draft.text.contains(Self.new))
        model.doc = nil
        try await until { model.editing(editor.doc) == nil }
    }

    /// 放进去以后让开，看得见放在哪里。存成新的一篇不跳走，“这一篇”还是原来那一篇。
    func test手机上放好就让开存好不跳走() async throws {
        let (_, model, editor, _) = try await start { _, _ in FakeModel.say("放进来的。") }, talk = model.talk, count = model.docs.count
        try onPhone(model)
        talk.open()
        let showing = try await ask("问一句", talk)
        await talk.keep(showing)
        await talk.keep(showing)
        XCTAssertEqual(model.doc, editor.doc)
        XCTAssertEqual(model.docs.count, count + 1)
        XCTAssertEqual(talk.stored?.name, "问一句")
        XCTAssertTrue(talk.isOpen)
        talk.insert(showing)
        XCTAssertFalse(talk.isOpen)
        XCTAssertTrue(editor.draft.text.contains("放进来的。"))
    }

    /// 从那一页里点“改写”，键盘不该又从正文里冒出来。
    func test从那一页里叫它改不冒键盘() async throws {
        let (_, model, editor, _) = try await start { _, _ in FakeModel.say(Self.new) }, talk = model.talk, page = try XCTUnwrap(editor.surface as? PageView)
        try onPhone(model)
        XCTAssertTrue(page.becomeFirstResponder())
        try await Task.sleep(for: .milliseconds(500))
        talk.open()
        try await Task.sleep(for: .seconds(1))
        talk.begin(try job("polish"), in: editor)
        try await until { editor.job != nil }
        try await Task.sleep(for: .seconds(2))
        XCTAssertFalse(page.isFirstResponder)
        XCTAssertFalse(talk.isOpen)
        XCTAssertNotNil(editor.job)
    }

    /// 接着键盘的，esc 收得掉卡片，上下键还是走光标。
    func test按esc收卡片() async throws {
        let (_, _, editor, _) = try await start { _, _ in FakeModel.say(Self.new) }, page = try XCTUnwrap(editor.surface as? PageView)
        func keys(_ view: UIView) -> [String] { (view.keyCommands ?? []).compactMap(\.input).filter { [UIKeyCommand.inputEscape, UIKeyCommand.inputUpArrow, UIKeyCommand.inputDownArrow].contains($0) } }
        XCTAssertEqual(keys(page), [])
        _ = try await rewrite(editor)
        XCTAssertEqual(keys(page), [UIKeyCommand.inputEscape])
        editor.turn(to: .code)
        try await until { editor.code != nil }
        let code = try XCTUnwrap(editor.code as? CodeView), esc = try XCTUnwrap(code.keyCommands?.first { $0.input == UIKeyCommand.inputEscape }?.action)
        code.perform(esc)
        XCTAssertNil(editor.job)
        XCTAssertEqual(keys(code), [])
    }

    /// 回答里的编号，读屏转着选得到，选了就跳过去。
    func test回答里的编号读屏点得到() async throws {
        let (_, model, _, _) = try await start { _, _ in FakeModel.say("八十度左右 [1]，再说一遍 [1]。") }, talk = model.talk
        talk.open()
        talk.drop(.here)
        talk.carry(.library)
        let showing = try await ask("绿茶水温多少合适？", talk)
        try await until { showing.page.height > 10 }
        let actions = showing.page.sheet.accessibilityCustomActions ?? []
        XCTAssertEqual(actions.map(\.name), ["出处 1：绿茶"])
        let one = try XCTUnwrap(actions.first)
        XCTAssertEqual(one.actionHandler?(one), true)
        try await until { model.talk.editor?.card.path == "绿茶.md" }
    }

    /// 系统问能不能连家里的网，要说到模型。
    func test问本地网络的那句话说到模型() {
        let words = Bundle.main.object(forInfoDictionaryKey: "NSLocalNetworkUsageDescription") as? String ?? ""
        XCTAssertTrue(words.contains("模型") && words.contains("发给"), words)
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
