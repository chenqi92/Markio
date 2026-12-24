import AppKit
import MarkioAssist
import MarkioLibrary
import XCTest

@testable import Markio

/// 对选中的字做一件事：写在卡片里，点了才换上，一步能退回来。
@MainActor
final class AssistTests: AssistCase {
    private nonisolated static let old = "三月的头一次例会，定下来了几件事情，大家都没有什么意见。"
    private nonisolated static let new = "三月头一次例会定下了几件事，大家没有意见。"
    private static let path = "项目/会议纪要.md"

    private func ready(_ reply: @escaping @Sendable (FakeModel.Seen, Int) -> FakeModel.Answer = { _, _ in FakeModel.say(new) }, isKnown: Bool = true) async throws -> (FakeModel, AppModel, Editor) {
        try put(Self.notes)
        let fake = try FakeModel(reply), (_, model) = try await start(fake, isKnown: isKnown), editor = try await open(Self.path, model)
        return (fake, model, editor)
    }

    private func run(_ id: String, _ words: String, _ editor: Editor) throws -> JobRun {
        select(words, in: editor)
        editor.start(try job(id))
        return try XCTUnwrap(editor.job)
    }

    /// 像人那样打进去。
    private func type(_ words: String, at place: NSRange, _ editor: Editor) throws {
        let page = try XCTUnwrap(editor.surface as? PageView)
        page.setSelectedRange(place)
        page.insertText(words, replacementRange: place)
        editor.settle()
    }

    func test换上以后一步退回来() async throws {
        let (fake, _, editor) = try await ready(), before = editor.draft.text
        let run = try run("polish", Self.old, editor)
        try await until { run.stage == .done }
        XCTAssertEqual(editor.draft.text, before, "没点之前一个字都不动")
        XCTAssertFalse(run.lines.isEmpty)
        run.swap()
        XCTAssertNil(editor.job)
        XCTAssertEqual(editor.draft.text, before.replacingOccurrences(of: Self.old, with: Self.new))
        XCTAssertEqual(editor.words(in: try XCTUnwrap(editor.selection)), Self.new)
        editor.undoManager.undo()
        XCTAssertEqual(editor.draft.text, before)
        XCTAssertFalse(editor.undoManager.canUndo)
        // 只给它看选中的，没说过的不带。
        let sent = String(decoding: try XCTUnwrap(fake.seen.last).body, as: UTF8.self)
        XCTAssertTrue(sent.contains(Self.old))
        XCTAssertFalse(sent.contains("小林"))
        XCTAssertEqual(fake.seen.last?.path, "/v1/chat/completions")
    }

    func test放在后面和不要() async throws {
        let (_, _, editor) = try await ready(), before = editor.draft.text
        var run = try run("polish", Self.old, editor)
        try await until { run.stage == .done }
        run.put()
        XCTAssertEqual(editor.draft.text, before.replacingOccurrences(of: Self.old, with: Self.old + "\n\n" + Self.new))
        editor.undoManager.undo()
        XCTAssertEqual(editor.draft.text, before)
        run = try self.run("polish", Self.old, editor)
        try await until { run.stage == .done }
        run.close()
        XCTAssertNil(editor.job)
        XCTAssertEqual(editor.draft.text, before)
    }

    /// 等的时候前面写了字，照样换在对的地方；那一段自己改过了，就不换。
    func test原文改过() async throws {
        let (_, _, editor) = try await ready()
        var run = try run("polish", Self.old, editor)
        try await until { run.stage == .done }
        try type("前面添了一行\n\n", at: NSRange(location: 0, length: 0), editor)
        run.swap()
        XCTAssertTrue(editor.draft.text.hasPrefix("前面添了一行\n\n# 会议纪要\n\n" + Self.new + "\n"))

        editor.undoManager.undo()
        run = try self.run("polish", Self.old, editor)
        try await until { run.stage == .done }
        let at = (editor.draft.text as NSString).range(of: "头一次")
        try type("第一次", at: at, editor)
        let now = editor.draft.text
        run.swap()
        XCTAssertTrue(run.isLost)
        XCTAssertFalse(run.canSwap)
        XCTAssertEqual(editor.draft.text, now)
        XCTAssertTrue(run.canCopy)
    }

    func test停在半路的不能换() async throws {
        let (fake, _, editor) = try await ready { _, _ in FakeModel.say(Self.new, step: 2, pause: 0.12) }
        let run = try run("polish", Self.old, editor), before = editor.draft.text
        try await until { run.hasWords }
        run.stop()
        try await until { !run.isRunning }
        XCTAssertEqual(run.stage, .partial("停下了"))
        XCTAssertFalse(run.canSwap || run.canPlace)
        XCTAssertTrue(run.canCopy)
        XCTAssertEqual(editor.draft.text, before)
        try await until { fake.active == 0 }
        run.go()
        XCTAssertTrue(run.isRunning)
        run.close()
        try await until { fake.active == 0 }
    }

    func test第一次往那里发先问一句() async throws {
        let (fake, model, editor) = try await ready(isKnown: false)
        var run = try run("polish", Self.old, editor)
        XCTAssertEqual(run.stage, .allowing("选中的字和你问到的笔记会发到 127.0.0.1:\(fake.port)"))
        run.close()
        run = try self.run("polish", Self.old, editor)
        guard case .allowing = run.stage else { return XCTFail("没点头就还要问") }
        XCTAssertTrue(fake.seen.isEmpty)
        run.allow()
        try await until { run.stage == .done }
        run.close()
        run = try self.run("polish", Self.old, editor)
        XCTAssertTrue(run.isRunning)
        try await until { run.stage == .done }
        // 换了地址又要问。
        run.close()
        let other = try FakeModel { _, _ in FakeModel.say("好") }
        addTeardownBlock { other.stop() }
        model.store.mind.setBase(other.base, for: "ollama")
        run = try self.run("polish", Self.old, editor)
        XCTAssertEqual(run.stage, .allowing("选中的字和你问到的笔记会发到 127.0.0.1:\(other.port)"))
        XCTAssertTrue(other.seen.isEmpty)
    }

    func test出错了说原因还能重来() async throws {
        let (fake, _, editor) = try await ready { _, at in at == 0 ? FakeModel.json(["error": ["message": "no"]], status: 401) : FakeModel.say(Self.new) }
        let run = try run("polish", Self.old, editor)
        try await until { !run.isRunning }
        XCTAssertEqual(run.stage, .failed("密钥不对，或者没有权限"))
        XCTAssertFalse(run.canSwap || run.canPlace || run.canCopy)
        run.go()
        try await until { run.stage == .done }
        XCTAssertEqual(fake.seen.count, 2)
    }

    func test只看不改的来源只能看和拷贝() async throws {
        let (_, model, editor) = try await ready()
        await model.attempt { try await model.library.setReadOnly(true, place: editor.card.place) }
        try await until { editor.isLocked }
        let run = try run("polish", Self.old, editor)
        try await until { run.stage == .done }
        XCTAssertFalse(run.canSwap || run.canPlace)
        XCTAssertTrue(run.canCopy)
    }

    func test说要怎么改_没选就是光标那一段() async throws {
        let (fake, _, editor) = try await ready()
        select("小林", in: editor)
        editor.surface?.rewrite(select: NSRange(location: (editor.draft.text as NSString).range(of: "小林").location, length: 0)) { _ in }
        editor.start(try job("ask"))
        let run = try XCTUnwrap(editor.job)
        XCTAssertEqual(run.stage, .asking)
        run.go()
        XCTAssertEqual(run.stage, .asking, "没说要怎么改就不发")
        run.words = "写成一句话"
        run.go()
        try await until { run.stage == .done }
        let sent = String(decoding: try XCTUnwrap(fake.seen.last).body, as: UTF8.self)
        XCTAssertTrue(sent.contains("写成一句话"))
        XCTAssertTrue(sent.contains("小林下周三之前要把清单交上来，小周负责写文档，周五给初稿。"))
        XCTAssertFalse(sent.contains("例会"))
        run.swap()
        XCTAssertTrue(editor.draft.text.hasSuffix("- [ ] 把手册发给大家\n\n" + Self.new + "\n"))
    }

    func test翻译换一种文字重来() async throws {
        let (fake, model, editor) = try await ready { _, _ in FakeModel.say("The first meeting of March.") }
        let run = try run("translate", Self.old, editor)
        try await until { run.stage == .done }
        XCTAssertTrue(run.canPlace)
        XCTAssertFalse(run.isSwapFirst)
        run.speak("日文")
        try await until { run.stage == .done && fake.seen.count == 2 }
        XCTAssertTrue(String(decoding: fake.seen[1].body, as: UTF8.self).contains("翻译成日文"))
        XCTAssertEqual(model.store.mind.saved.language, "日文")
        run.put()
        XCTAssertTrue(editor.draft.text.contains(Self.old + "\n\nThe first meeting of March.\n\n## 结论"))
    }

    func test续写接着光标写() async throws {
        let (fake, _, editor) = try await ready { _, _ in FakeModel.say("大家散会以后各自去忙。") }, before = editor.draft.text
        let end = NSMaxRange((before as NSString).range(of: Self.old))
        editor.surface?.rewrite(select: NSRange(location: end, length: 0)) { _ in }
        editor.start(try job("continue"))
        let run = try XCTUnwrap(editor.job)
        try await until { run.stage == .done }
        let sent = String(decoding: try XCTUnwrap(fake.seen.last).body, as: UTF8.self)
        XCTAssertTrue(sent.contains(Self.old))
        XCTAssertFalse(sent.contains("小林"), "光标后面的不带")
        run.put()
        XCTAssertEqual(editor.draft.text, before.replacingOccurrences(of: Self.old, with: Self.old + "大家散会以后各自去忙。"))
    }

    /// 密码块一个字都不出去，换上的时候原样还在。
    func test账号块不发出去() async throws {
        try put(["家里.md": "# 家里\n\n路由器在书房。\n\n```server\nname: 书房\npassword: 我的密码不能出去\n```\n\n改密码要按住重置键。\n"])
        let fake = try FakeModel { seen, _ in
            // 照着它看到的改，中间那一处原样留着。
            let said = seen.last, hole = "［这里有一段账号信息，没有发送］"
            return FakeModel.say(said.contains(hole) ? "路由器在书房里。\n\n\(hole)\n\n要改密码，就按住重置键。" : "没有洗过")
        }
        let (_, model) = try await start(fake), editor = try await open("家里.md", model), text = editor.draft.text as NSString
        let from = text.range(of: "路由器").location
        editor.surface?.rewrite(select: NSRange(location: from, length: text.length - from - 1)) { _ in }
        editor.start(try job("polish"))
        let run = try XCTUnwrap(editor.job)
        try await until { run.stage == .done }
        XCTAssertEqual(run.withheld, 1)
        for seen in fake.seen { XCTAssertFalse(String(decoding: seen.body, as: UTF8.self).contains("不能出去")) }
        XCTAssertTrue(run.canSwap)
        run.swap()
        XCTAssertEqual(editor.draft.text, "# 家里\n\n路由器在书房里。\n\n```server\nname: 书房\npassword: 我的密码不能出去\n```\n\n要改密码，就按住重置键。\n")
    }

    func test整篇的只看不改在旁边那一栏说() async throws {
        let (fake, model, editor) = try await ready { _, _ in FakeModel.say("定了部署方案。") }
        editor.start(try job("summary"))
        XCTAssertNil(editor.job)
        XCTAssertTrue(model.talk.isOpen)
        try await finished(model)
        XCTAssertEqual(model.talk.turns.last?.turn.question, "总结")
        XCTAssertEqual(model.talk.turns.last?.turn.answer, "定了部署方案。")
        XCTAssertTrue(String(decoding: try XCTUnwrap(fake.seen.last).body, as: UTF8.self).contains("小林下周三"))
    }

    /// 右键菜单、斜杠菜单里都找得到；没选好模型就一处都没有。
    func test菜单里有() async throws {
        let (_, model, editor) = try await ready()
        select(Self.old, in: editor)
        let titles = editor.helpMenu?.submenu?.items.map(\.title) ?? []
        XCTAssertTrue(["改写", "精简", "校对", "翻译", "解释"].allSatisfy(titles.contains), "\(titles)")
        XCTAssertTrue(["续写", "总结"].allSatisfy(titles.contains))
        model.store.mind.choose(provider: nil)
        XCTAssertNil(editor.helpMenu)
        XCTAssertTrue(editor.jobs.isEmpty)
    }

    /// 系统的写作工具也不许碰密码块。
    func test系统的写作工具绕开密码块() async throws {
        try put(["家里.md": "# 家里\n\n```server\npassword: 我的密码\n```\n\n平常的字。\n"])
        let (_, model) = try await start(nil), editor = try await open("家里.md", model)
        let page = try XCTUnwrap(editor.surface as? PageView), all = NSRange(location: 0, length: (editor.draft.text as NSString).length)
        let secret = (editor.draft.text as NSString).range(of: "我的密码")
        let shut = page.textView(page, writingToolsIgnoredRangesInEnclosingRange: all).map(\.rangeValue)
        XCTAssertTrue(shut.contains { NSIntersectionRange($0, secret) == secret }, "\(shut)")
        editor.turn(to: .code)
        try await until { editor.code != nil }
        let code = try XCTUnwrap(editor.code as? CodeView), same = code.textView(code, writingToolsIgnoredRangesInEnclosingRange: all).map(\.rangeValue)
        XCTAssertTrue(same.contains { NSIntersectionRange($0, secret) == secret }, "\(same)")
    }
}
