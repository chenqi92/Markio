import AppKit
import MarkioAssist
import MarkioLibrary
import MarkioText
import SwiftUI
import XCTest

@testable import Markio

/// 卡片和旁边那一栏摆得下、点得准：窗口窄、连点两下、拼着字、键盘在哪里、读屏听得到什么。
@MainActor
final class CardTests: AssistCase {
    private nonisolated static let old = "三月的头一次例会，定下来了几件事情，大家都没有什么意见。"
    private nonisolated static let new = "三月头一次例会定下了几件事，大家没有意见。"
    private nonisolated static let hung = FakeModel.Answer(chunks: [FakeModel.line(["choices": [["index": 0, "delta": ["content": "一二三四"], "finish_reason": NSNull()]]])], hangs: true)
    private static let path = "项目/会议纪要.md"

    private func ready(isKnown: Bool = true, size: CGSize = CGSize(width: 1280, height: 820), _ reply: @escaping @Sendable (FakeModel.Seen, Int) -> FakeModel.Answer = { _, _ in FakeModel.say(new) }) async throws -> (fake: FakeModel, window: NSWindow, model: AppModel, editor: Editor) {
        try put(Self.notes)
        let fake = try FakeModel(reply), (window, model) = try await start(fake, size: size, isKnown: isKnown)
        return (fake, window, model, try await open(Self.path, model))
    }

    private func run(_ id: String, _ words: String, _ editor: Editor) throws -> JobRun {
        select(words, in: editor)
        editor.start(try job(id))
        return try XCTUnwrap(editor.job)
    }

    private func say(_ words: String, _ model: AppModel) async throws -> Showing {
        let count = model.talk.turns.count
        model.talk.words = words
        model.talk.send()
        try await finished(model, count + 1)
        return try XCTUnwrap(model.talk.turns.last)
    }

    private func page(_ editor: Editor) throws -> PageView { try XCTUnwrap(editor.surface as? PageView) }

    // MARK: 不悄悄丢

    /// 只看一眼的标签里叫它做事，就算留下了，再点开另一篇也还在写。
    func test只看一眼的叫它做事就留着() async throws {
        let (fake, _, model, _) = try await ready { _, _ in Self.hung }, place = model.places[0].id
        await model.open(Where(place: place, path: "茶/绿茶.md"), isPassing: true)
        try await until { model.talk.editor?.card.path == "茶/绿茶.md" && model.talk.editor?.surface != nil }
        let editor = try XCTUnwrap(model.talk.editor)
        XCTAssertEqual(model.tabs[editor.doc]?.isPassing, true)
        let run = try run("polish", "绿茶不发酵，喝的是鲜。", editor)
        try await until { run.hasWords }
        XCTAssertEqual(model.tabs[editor.doc]?.isPassing, false)
        await model.open(Where(place: place, path: "茶/红茶.md"), isPassing: true)
        try await until { model.talk.editor?.card.path == "茶/红茶.md" }
        try await Task.sleep(for: .seconds(2.5))
        XCTAssertEqual(fake.active, 1)
        XCTAssertTrue(editor.job === run)
        model.turn(to: editor.doc)
        try await until { model.talk.editor === editor }
        XCTAssertTrue(model.talk.editor?.job === run)
    }

    /// 停在半路、已经有字的，重来没成也放回来。
    func test重来没成半截的也还在() async throws {
        let (_, _, _, editor) = try await ready { _, at in at == 0 ? FakeModel.say("说了一半", stop: "length") : FakeModel.json([:], status: 401) }
        let run = try run("polish", Self.old, editor)
        try await until { !run.isRunning }
        XCTAssertEqual(run.stage, .partial("太长，到这里断了"))
        run.go()
        try await until { !run.isRunning }
        XCTAssertEqual(run.page.text, "说了一半")
        XCTAssertEqual(run.stage, .partial("太长，到这里断了"))
        XCTAssertEqual(run.redo, "密钥不对，或者没有权限")
        XCTAssertTrue(run.canCopy && !run.canSwap)
    }

    /// 重来的那一回出了字才按停：留着那半句，也能换回原来写好的那一份，语言一起换回来。
    func test重来按停还能用原来那份() async throws {
        let (_, _, _, editor) = try await ready { _, at in at == 0 ? FakeModel.say("The first meeting of March.") : Self.hung }
        let run = try run("translate", Self.old, editor), language = run.language
        try await until { run.stage == .done }
        XCTAssertFalse(run.hasSpare)
        run.speak("日文")
        try await until { run.hasWords }
        run.stop()
        try await until { !run.isRunning }
        XCTAssertEqual(run.page.text, "一二三四")
        XCTAssertTrue(run.hasSpare)
        // 再来一回又停下，留的还是写好的那一份。
        run.go()
        try await until { run.hasWords }
        run.stop()
        try await until { !run.isRunning }
        run.takeBack()
        XCTAssertEqual(run.page.text, "The first meeting of March.")
        XCTAssertEqual(run.stage, .done)
        XCTAssertEqual(run.language, language)
        XCTAssertNil(run.redo)
        XCTAssertTrue(run.canPlace && !run.hasSpare)
        run.put()
        XCTAssertTrue(editor.draft.text.contains(Self.old + "\n\nThe first meeting of March."))
    }

    /// 正说着的时候又叫它总结：那一栏打开，说完接着问，不能什么都不发生。
    func test正说着又叫它总结() async throws {
        let (_, _, model, editor) = try await ready { _, at in FakeModel.say("第 \(at) 答，说得慢一点。", step: 1, pause: at == 0 ? 0.06 : 0) }, talk = model.talk
        talk.open()
        talk.words = "头一句"
        talk.send()
        try await until { talk.turns.last?.hasWords == true }
        talk.close()
        editor.start(try job("summary"))
        XCTAssertTrue(talk.isOpen)
        try await until { talk.turns.count == 2 && !talk.isBusy }
        XCTAssertEqual(talk.turns.map(\.turn.question), ["头一句", "总结"])
        XCTAssertEqual(talk.turns.map(\.turn.end), [.done, .done])
    }

    /// 光标停在空行上、什么都没选，叫它改写要说一声，不能什么都不发生。
    func test没有字的地方说一声() async throws {
        let (fake, _, model, editor) = try await ready(), page = try page(editor)
        page.setSelectedRange(NSRange(location: (editor.draft.text as NSString).range(of: "\n\n").location + 1, length: 0))
        model.talk.begin(try job("polish"), in: editor)
        XCTAssertNil(editor.job)
        XCTAssertEqual(model.trouble, "这里没有字，先选中一段")
        model.trouble = nil
        XCTAssertTrue(fake.seen.isEmpty)
    }

    // MARK: 连点两下、拼着字

    func test放到光标处连点两下只放一份() async throws {
        let (_, _, model, editor) = try await ready { _, _ in FakeModel.say("只放一份。") }, talk = model.talk, before = editor.draft.text
        talk.open()
        let showing = try await say("问一句", model)
        talk.insert(showing)
        talk.insert(showing)
        XCTAssertEqual(editor.draft.text.components(separatedBy: "只放一份。").count, 2)
        editor.undoManager.undo()
        XCTAssertEqual(editor.draft.text, before)
        // 过一会儿真想再放一份，放得进去。
        try await Task.sleep(for: .seconds(2))
        talk.insert(showing)
        XCTAssertEqual(editor.draft.text.components(separatedBy: "只放一份。").count, 2)
    }

    func test存成新的一篇连点两下只多一篇() async throws {
        let (_, _, model, _) = try await ready { _, _ in FakeModel.say("存下来。") }, talk = model.talk, count = Self.notes.count
        try await until { model.docs.count == count }
        talk.open()
        let showing = try await say("问一句", model)
        async let one: Void = talk.keep(showing)
        async let two: Void = talk.keep(showing)
        _ = await (one, two)
        await talk.keep(showing)
        XCTAssertEqual(model.docs.count, count + 1, "\(model.docs.map(\.path))")
        let id = talk.chat.id
        await talk.keep(id)
        await talk.keep(id)
        XCTAssertEqual(model.docs.count, count + 2)
    }

    /// 正文里拼音还没定下来，先照现在的样子定下，再放进去。
    func test拼着字也放得进去() async throws {
        let (_, window, model, editor) = try await ready { _, _ in FakeModel.say("放进来的。") }, page = try page(editor)
        model.talk.open()
        let showing = try await say("问一句", model), before = editor.draft.text
        window.makeFirstResponder(page)
        page.setSelectedRange(NSRange(location: (before as NSString).length, length: 0))
        compose("hao", in: page)
        XCTAssertTrue(editor.isComposing)
        model.talk.insert(showing)
        XCTAssertFalse(editor.isComposing)
        XCTAssertTrue(editor.draft.text.contains("hao\n\n放进来的。"), editor.draft.text)
        editor.undoManager.undo()
        XCTAssertEqual(editor.draft.text, before + "hao")
    }

    // MARK: 摆得下

    /// 卡片再窄，底下几个钮上的字也看得全：摆不下就多占几行，不挤成省略号。
    func test卡片的钮看得全() async throws {
        let (_, _, _, editor) = try await ready(), run = try run("polish", Self.old, editor)
        try await until { run.stage == .done }
        // 字那一块压到一样高，高出来的就是钮多占的几行。
        func tall(_ width: CGFloat) -> CGFloat {
            NSHostingView(rootView: JobCard(run: run, most: 40).frame(width: width).fixedSize(horizontal: false, vertical: true).themed(with: .named("native"), shade: .light)).fittingSize.height
        }
        let one = tall(400)
        XCTAssertGreaterThan(tall(220), one + 20)
        XCTAssertGreaterThan(tall(136), one + 40)
        for width in [136.0, 220, 400] {
            let window = NSWindow(contentRect: CGRect(x: 0, y: 0, width: width, height: 460), styleMask: [.titled], backing: .buffered, defer: false)
            window.isReleasedWhenClosed = false
            window.contentView = NSHostingView(rootView: JobCard(run: run, most: 200).frame(width: width).themed(with: .named("native"), shade: .light))
            window.setContentSize(CGSize(width: width, height: 460))
            window.orderFront(nil)
            try await shoot(window, "助手-卡片-宽\(Int(width))")
            window.close()
        }
    }

    /// 旁边那一栏打开了，正文也不会挤成一条：先收侧栏，关了再放回来，窗口还是原来那么宽。
    private func narrow(_ width: CGFloat) async throws {
        let (_, window, model, editor) = try await ready(size: CGSize(width: width, height: 620)), page = try page(editor), before = page.visibleRect.width
        XCTAssertTrue(model.side.isOut)
        for round in 0..<2 {
            model.talk.open()
            try await Task.sleep(for: .seconds(1))
            XCTAssertGreaterThanOrEqual(page.visibleRect.width, 380, "\(width)")
            if round == 0, width == 720 {
                let run = try run("polish", Self.old, editor)
                try await until { run.stage == .done }
                try await shoot(window, "助手-窄-720")
                run.close()
            }
            model.talk.close()
            try await Task.sleep(for: .seconds(1))
            XCTAssertTrue(model.side.isOut && model.side.isShown, "\(width)")
            XCTAssertEqual(window.frame.width, width, accuracy: 1, "\(width)")
            XCTAssertEqual(page.visibleRect.width, before, accuracy: 2, "\(width)")
        }
        try await shoot(window, "助手-窄-关了-\(Int(width))")
        // 开着的时候人又把侧栏叫出来，就听他的，关的时候不去动它。
        model.talk.open()
        try await Task.sleep(for: .seconds(1))
        if !model.side.isOut { model.side.toggle() }
        try await Task.sleep(for: .seconds(1))
        model.talk.close()
        try await Task.sleep(for: .milliseconds(500))
        XCTAssertTrue(model.side.isOut)
    }

    func test窗口窄也不挤正文_720() async throws { try await narrow(720) }
    func test窗口窄也不挤正文_900() async throws { try await narrow(900) }
    func test窗口窄也不挤正文_1024() async throws { try await narrow(1024) }

    /// 只有一篇的窗口没有侧栏可收，那一栏盖在正文上面，叫它做事、放进去以后让开。
    func test一篇的窗口里盖在上面() async throws {
        let (_, _, model, editor) = try await ready { _, _ in FakeModel.say("放进来的。") }, store = model.store
        let window = NSWindow(contentViewController: NSHostingController(rootView: DocWindow(store: store, doc: editor.doc).themed(with: .named("native"), shade: .light)))
        window.isReleasedWhenClosed = false
        window.setContentSize(CGSize(width: 560, height: 620))
        window.orderFront(nil)
        addTeardownBlock { @MainActor in window.close() }
        try await until { store.windows.allObjects.contains { $0.isAlone && $0.talk.editor?.surface != nil } }
        let own = try XCTUnwrap(store.windows.allObjects.first(where: \.isAlone)), mine = try XCTUnwrap(own.talk.editor), page = try page(mine), before = page.visibleRect.width
        own.talk.open()
        let showing = try await say("问一句", own)
        XCTAssertEqual(page.visibleRect.width, before, accuracy: 2)
        try await shoot(window, "助手-窄-盖着")
        own.talk.insert(showing)
        XCTAssertFalse(own.talk.isOpen)
        XCTAssertTrue(mine.draft.text.contains("放进来的。"))
        // 那一栏开着，没做成的事也说得出来。
        own.talk.open()
        own.trouble = "试着说一声"
        try await until { window.attachedSheet != nil }
        own.trouble = nil
        try await until { window.attachedSheet == nil }
        own.talk.close()
        // 顺着链接走开再退回来，写好的卡片还在。
        let run = try run("polish", Self.old, mine)
        try await until { run.stage == .done }
        own.show(try XCTUnwrap(own.docs.first { $0.path == "茶/绿茶.md" }?.id))
        try await until { own.talk.editor?.card.path == "茶/绿茶.md" }
        try await Task.sleep(for: .seconds(2))
        own.travel(back: true)
        try await until { own.talk.editor === mine }
        XCTAssertTrue(mine.job === run && run.stage == .done)
        // 那一篇删掉了，替它写着的一起收掉。
        await own.trash(mine.card)
        XCTAssertNil(mine.job)
    }

    /// 标签关了，写好还没放进去的那一份留着，开回来还在。
    func test关了标签开回来卡片还在() async throws {
        let (_, _, model, editor) = try await ready(), run = try run("polish", Self.old, editor)
        try await until { run.stage == .done }
        await model.closeTabs([editor.doc])
        try await Task.sleep(for: .seconds(2))
        await model.reopenTab()
        try await until { model.talk.editor?.surface != nil }
        XCTAssertTrue(model.talk.editor === editor && editor.job === run)
        run.swap()
        XCTAssertTrue(editor.draft.text.contains(Self.new))
        await model.closeTabs([editor.doc])
        try await until { model.editing(editor.doc) == nil }
    }

    // MARK: 键盘

    /// 要求是在卡片里写的，换上以后键盘回到正文，接着打字、撤销都有人接。
    func test换上以后键盘还给正文() async throws {
        let (_, window, _, editor) = try await ready(), page = try page(editor), before = editor.draft.text
        func ask() async throws -> (JobRun, NSTextView) {
            window.makeFirstResponder(page)
            let run = try self.run("ask", Self.old, editor)
            try await until { (window.firstResponder as? NSTextView)?.isFieldEditor == true }
            return (run, try XCTUnwrap(window.firstResponder as? NSTextView))
        }
        var (run, field) = try await ask()
        type("短一点", in: field)
        try await until { run.words == "短一点" }
        field.doCommand(by: #selector(NSResponder.insertNewline))
        try await until { run.stage == .done }
        try await press(window)
        XCTAssertEqual(editor.draft.text, before.replacingOccurrences(of: Self.old, with: Self.new))
        try await until { window.firstResponder === page }
        page.undoManager?.undo()
        XCTAssertEqual(editor.draft.text, before)
        // 在那一格里按 esc，收卡片，键盘也还回来。
        (run, field) = try await ask()
        type("不改了", in: field)
        try await until { run.words == "不改了" }
        field.doCommand(by: #selector(NSResponder.cancelOperation))
        try await until { editor.job == nil }
        try await until { window.firstResponder === page }
        // 源码那一面也收得掉。
        editor.turn(to: .code)
        try await until { editor.code != nil }
        let code = try XCTUnwrap(editor.code as? CodeView)
        run = try self.run("polish", Self.old, editor)
        code.doCommand(by: #selector(NSResponder.cancelOperation))
        XCTAssertNil(editor.job)
    }

    /// 没选字叫它改的，灰底跟着那一段走。
    func test灰底跟着那一段走() async throws {
        let (_, _, _, editor) = try await ready { _, _ in Self.hung }, page = try page(editor)
        page.setSelectedRange(NSRange(location: (editor.draft.text as NSString).range(of: Self.old).location, length: 0))
        editor.start(try job("polish"))
        let run = try XCTUnwrap(editor.job)
        try await until { run.hasWords }
        XCTAssertEqual(page.marks.ranges, [run.range])
        page.setSelectedRange(NSRange(location: 0, length: 0))
        type("前面添了一行。\n\n", in: page)
        XCTAssertEqual(editor.words(in: NSRange(run.range)), Self.old)
        XCTAssertEqual(page.marks.ranges, [run.range])
        editor.finding.take(.find)
        editor.finding.query.words = "小林"
        try await until { page.marks.ranges != [run.range] }
        editor.finding.close()
        XCTAssertEqual(page.marks.ranges, [run.range])
        run.close()
        XCTAssertEqual(page.marks.ranges, [])
    }

    // MARK: 读屏

    /// 等人点头、备料时停下，都念一声；翻到别的一段去了，那边停下来的不念。
    func test每一步都念得出来() async throws {
        let (fake, _, model, editor) = try await ready(isKnown: false) { _, _ in Self.hung }, usual = Spoken.out, talk = model.talk
        var heard: [String] = []
        Spoken.out = { heard.append($0) }
        addTeardownBlock { @MainActor in Spoken.out = usual }
        let run = try run("polish", Self.old, editor)
        XCTAssertEqual(heard, ["选中的字和你问到的笔记会发到 127.0.0.1:\(fake.port)"])
        run.allow()
        run.stop()
        XCTAssertEqual(heard.last, "停下了")
        run.close()
        model.store.mind.change { $0.allowed = [] }
        (talk.words, heard) = ("说长一点", [])
        talk.send()
        XCTAssertEqual(heard, ["选中的字和你问到的笔记会发到 127.0.0.1:\(fake.port)"])
        talk.answer(true)
        try await until { talk.turns.last?.hasWords == true }
        heard = []
        talk.fresh()
        try await until { fake.active == 0 }
        try await Task.sleep(for: .milliseconds(200))
        XCTAssertEqual(heard, [])
    }

    func test对照念得出删掉和加上() {
        XCTAssertEqual(MixedLine.spoken([.init("三月", .kept), .init("的", .gone), .init("头一次", .kept), .init(" ", .gone), .init("例会", .new)]), "三月，删掉“的”，头一次，加上“例会”")
        XCTAssertEqual(MixedLine.spoken([.init("一个字都没改。", .kept)]), "一个字都没改。")
    }

    /// 回答里的编号和链接，读屏转着选得到，选了就跳过去。
    func test回答里的链接读屏点得到() async throws {
        let (_, _, model, _) = try await ready { _, _ in FakeModel.say("八十度 [1]，见 [[红茶]]。再说一遍 [1]。") }, talk = model.talk
        talk.open()
        talk.drop(.here)
        talk.carry(.library)
        let showing = try await say("绿茶用多少度的水？", model)
        try await until { showing.page.height > 10 }
        let actions = showing.page.sheet.accessibilityCustomActions() ?? [], name = try XCTUnwrap(showing.turn.cites.first?.name)
        XCTAssertEqual(actions.map(\.name), ["出处 1：\(name)", "红茶"])
        XCTAssertEqual(actions.last?.handler?(), true)
        try await until { model.talk.editor?.card.path == "茶/红茶.md" }
    }
}
