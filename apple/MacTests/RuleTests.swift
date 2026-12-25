import AppKit
import MarkioAssist
import MarkioLibrary
import MarkioText
import XCTest

@testable import Markio

/// 复查以后补的规矩：什么时候能换进笔记，断了、点两下、开着两个窗口的时候字都在。
@MainActor
final class RuleTests: AssistCase {
    private nonisolated static let old = "三月的头一次例会，定下来了几件事情，大家都没有什么意见。"
    private static let path = "项目/会议纪要.md"

    private func ready(_ path: String = path, _ text: String? = nil, isKnown: Bool = true, _ reply: @escaping @Sendable (FakeModel.Seen, Int) -> FakeModel.Answer) async throws -> (fake: FakeModel, window: NSWindow, model: AppModel, editor: Editor) {
        try put(Self.notes)
        if let text { try put([path: text]) }
        let fake = try FakeModel(reply), (window, model) = try await start(fake, isKnown: isKnown), editor = try await open(path, model)
        return (fake, window, model, editor)
    }

    private func run(_ id: String, _ words: String, _ editor: Editor) throws -> JobRun {
        select(words, in: editor)
        editor.start(try job(id))
        return try XCTUnwrap(editor.job)
    }

    private func say(_ words: String, _ model: AppModel, _ count: Int = 1) async throws -> Showing {
        model.talk.words = words
        model.talk.send()
        try await finished(model, count)
        return try XCTUnwrap(model.talk.turns.last)
    }

    private func body(_ seen: FakeModel.Seen?) -> String { String(decoding: seen?.body ?? Data(), as: UTF8.self) }

    private func type(_ words: String, at place: Int, _ editor: Editor) throws {
        let page = try XCTUnwrap(editor.surface as? PageView), range = NSRange(location: place, length: 0)
        page.setSelectedRange(range)
        page.insertText(words, replacementRange: range)
        editor.settle()
    }

    /// 正文里别处改了几个字，光标不动。
    private func replace(_ old: String, _ new: String, _ editor: Editor) {
        let range = Range((editor.draft.text as NSString).range(of: old))!
        editor.change(TextChange(edits: [TextEdit(range: range, text: new)], select: range.lowerBound..<range.lowerBound + new.utf16.count))
        editor.settle()
    }

    // MARK: 换进笔记

    /// 太长没给它看全的，不能拿半截的结果换掉整段；回车也不会变成放在后面。
    func test没看全的不能换上() async throws {
        let line = "先把茶叶放进壶里，再倒水。\n", all = String(repeating: line, count: 300)
        let (_, window, model, editor) = try await ready("长.md", "# 长\n\n" + all) { _, _ in FakeModel.say("改好的。") }
        model.store.mind.change { $0.models["ollama"] = ModelInfo(id: "小的", context: 2000) }
        let run = try run("polish", String(all.dropLast()), editor), before = editor.draft.text
        try await until { run.stage == .done }
        XCTAssertGreaterThan(run.missing, 0)
        XCTAssertFalse(run.canSwap)
        XCTAssertTrue(run.canPlace && run.canCopy)
        run.swap()
        try await press(window)
        XCTAssertEqual(editor.draft.text, before)
        XCTAssertNotNil(editor.job)
    }

    /// 重来、换一种语言以后，也还是没给它看全，照样说出来。
    func test重来以后还是没看全() async throws {
        let line = "先把茶叶放进壶里，再倒水。\n", all = String(repeating: line, count: 300)
        let (fake, _, model, editor) = try await ready("长.md", "# 长\n\n" + all) { _, _ in FakeModel.say("改好的。") }
        model.store.mind.change { $0.models["ollama"] = ModelInfo(id: "小的", context: 2000) }
        let run = try run("polish", String(all.dropLast()), editor)
        try await until { run.stage == .done }
        let missing = run.missing
        XCTAssertGreaterThan(missing, 0)
        run.go()
        try await until { run.stage == .done && fake.seen.count == 2 }
        XCTAssertEqual(run.missing, missing)
        XCTAssertFalse(run.canSwap)
        XCTAssertEqual(fake.seen[1].last, fake.seen[0].last)
        // 前面添了字，也还是人选的那一整段。
        try type("前面添了一句。\n\n", at: 0, editor)
        run.go()
        try await until { run.stage == .done && fake.seen.count == 3 }
        XCTAssertEqual(run.missing, missing)
        XCTAssertEqual(fake.seen[2].last, fake.seen[0].last)
        let next = try self.run("translate", String(all.dropLast()), editor)
        try await until { next.stage == .done }
        let left = next.missing
        XCTAssertGreaterThan(left, 0)
        next.speak("日文")
        try await until { next.stage == .done && fake.seen.count == 5 }
        XCTAssertEqual(next.missing, left)
    }

    /// 光标在右边那一栏的输入框里，⌘ 回车是发那一句，不是点正文里的卡片。
    func test在输入框里按回车不碰卡片() async throws {
        let (fake, window, model, editor) = try await ready { _, _ in FakeModel.say("新的。") }, before = editor.draft.text
        let run = try run("polish", Self.old, editor)
        try await until { run.stage == .done }
        try await ask("另外问一句", window, model)
        try await press(window)
        XCTAssertEqual(editor.draft.text, before)
        XCTAssertTrue(editor.job === run)
        try await finished(model)
        XCTAssertEqual(model.talk.turns.map(\.turn.question), ["另外问一句"])
        XCTAssertEqual(fake.seen.count, 2)
        // 回到正文里，还是换上。
        window.makeFirstResponder(editor.surface as? PageView)
        try await press(window)
        XCTAssertEqual(editor.draft.text, before.replacingOccurrences(of: Self.old, with: "新的。"))
    }

    func test在输入框里按回车不替人点头() async throws {
        let (fake, window, model, editor) = try await ready(isKnown: false) { _, _ in FakeModel.say("新的。") }, mind = model.store.mind
        let run = try run("polish", Self.old, editor)
        guard case .allowing = run.stage else { return XCTFail("\(run.stage)") }
        try await ask("另外问一句", window, model)
        try await press(window)
        XCTAssertFalse(mind.isAllowed(try XCTUnwrap(mind.provider)))
        XCTAssertTrue(fake.seen.isEmpty)
        guard case .allowing = run.stage else { return XCTFail("\(run.stage)") }
        XCTAssertNotNil(model.talk.asking, "问的是那一句能不能发")
    }

    /// 光标放进输入框，打一句。
    private func ask(_ words: String, _ window: NSWindow, _ model: AppModel) async throws {
        model.talk.open()
        try await until { (window.firstResponder as? NSTextView)?.isFieldEditor == true }
        try XCTUnwrap(window.firstResponder as? NSTextView).insertText(words, replacementRange: NSRange(location: NSNotFound, length: 0))
        try await until { model.talk.words == words }
    }

    /// 断在半路、太长、不肯答的，只能拷贝或者重来。
    func test没说完的回车什么都不做() async throws {
        let half = FakeModel.line(["choices": [["index": 0, "delta": ["content": "只有半句"], "finish_reason": NSNull()]]])
        let (fake, window, _, editor) = try await ready { _, at in
            switch at {
            case 0: FakeModel.Answer(chunks: [half])
            case 1: FakeModel.say("说了一半", stop: "length")
            case 2: FakeModel.say("我不能", stop: "content_filter")
            default: FakeModel.say("都写好了。")
            }
        }
        let run = try run("polish", Self.old, editor), before = editor.draft.text
        for (at, why) in ["连接断了", "太长，到这里断了", "这一段它不肯答"].enumerated() {
            try await until { fake.seen.count == at + 1 && !run.isRunning }
            XCTAssertEqual(run.stage, .partial(why))
            XCTAssertFalse(run.canSwap || run.canPlace)
            XCTAssertTrue(run.canCopy)
            run.swap()
            run.put()
            try await press(window)
            XCTAssertEqual(editor.draft.text, before)
            XCTAssertEqual(fake.seen.count, at + 1, "已经回了 200 的，断了也不自己重发")
            run.go()
        }
        try await until { run.stage == .done }
        // 按住不放接着来的那几下不算，松开再按才换上。
        try await press(window, isHeld: true)
        XCTAssertEqual(editor.draft.text, before)
        XCTAssertNotNil(editor.job)
        let isTaken = try await press(window)
        XCTAssertTrue(isTaken)
        XCTAssertEqual(editor.draft.text, before.replacingOccurrences(of: Self.old, with: "都写好了。"))
        XCTAssertNil(editor.job)
        // 收起来以后再按，什么都不多。
        let now = editor.draft.text
        run.swap()
        run.put()
        try await press(window, isHeld: true)
        XCTAssertEqual(editor.draft.text, now)
    }

    /// 两处密钥编了号，它调换了先后也各回各的；丢了一处就说不清，只能拷贝。
    func test两处密钥各回各的() async throws {
        let text = "先登陆，密码：first-1234-abcd。再联接，密码：second-5678-efgh。"
        let (fake, _, _, editor) = try await ready("家.md", "# 家\n\n\(text)\n") { _, at in
            FakeModel.say(at == 0 ? "先连接，密码：［像是密钥 2，没有发送］。再登录，密码：［像是密钥 1，没有发送］。" : "先登录，密码：［像是密钥 1，没有发送］。")
        }
        let run = try run("proof", text, editor)
        try await until { run.stage == .done }
        XCTAssertEqual(run.withheld, 2)
        XCTAssertTrue(run.canSwap)
        run.swap()
        XCTAssertEqual(editor.draft.text, "# 家\n\n先连接，密码：second-5678-efgh。再登录，密码：first-1234-abcd。\n")
        editor.undoManager.undo()
        let again = try self.run("proof", text, editor)
        try await until { again.stage == .done }
        XCTAssertFalse(again.canSwap)
        for seen in fake.seen { XCTAssertFalse(body(seen).contains("first-1234") || body(seen).contains("second-5678")) }
    }

    /// 同样的话有两处，等的时候前面改过，换的还是选中的那一处；两处都说不清就不换。
    func test一样的话有两处() async throws {
        let line = "水烧开以后放两分钟。", text = "# 茶\n\n\(line)\n\n中间。\n\n\(line)\n\n后面。\n"
        let (_, _, _, editor) = try await ready("两处.md", text) { _, _ in FakeModel.say("水开后放两分钟。") }
        func choose() throws -> JobRun {
            let range = (editor.draft.text as NSString).range(of: line, options: .backwards)
            editor.surface?.rewrite(select: range) { _ in }
            editor.start(try job("polish"))
            return try XCTUnwrap(editor.job)
        }
        var run = try choose()
        try await until { run.stage == .done }
        try type("前面添的。", at: 5, editor)
        run.swap()
        XCTAssertEqual(editor.draft.text, "# 茶\n\n前面添的。\(line)\n\n中间。\n\n水开后放两分钟。\n\n后面。\n")
        editor.undoManager.undo()

        run = try choose()
        try await until { run.stage == .done }
        // 前后都动过，剩两处一样的，说不清是哪一处。
        try type("又添。", at: 5, editor)
        try type("末尾。", at: editor.draft.units.count, editor)
        let now = editor.draft.text
        run.swap()
        XCTAssertEqual(editor.draft.text, now)
        XCTAssertTrue(run.isLost && !run.canSwap && !run.canPlace && run.canCopy)
    }

    /// 换行是两个字符的文件：一个字没改就说没有要改的，换上、放在后面以后还是它原来的换行，不多出空行。
    func test换行照文件的写() async throws {
        let text = "# 茶\r\n\r\n| 茶 | 水温 |\r\n| --- | --- |\r\n| 龙井 | 80 |\r\n| 岩茶 | 100 |\r\n\r\n第一行\r\n第二行\r\n\r\n后面。\r\n"
        let (_, _, model, editor) = try await ready("行.md", text) { seen, _ in FakeModel.say(seen.last.contains("80") ? "| 龙井 | 85 |" : seen.last.contains("第一行") ? "第一行\n第二行" : "后面一。\n\n后面二。") }
        var run = try run("proof", "第一行\r\n第二行", editor)
        try await until { run.stage == .done }
        XCTAssertTrue(run.isSame && !run.canSwap)
        run = try self.run("proof", "| 龙井 | 80 |", editor)
        try await until { run.stage == .done }
        run.swap()
        for isSwap in [true, false] {
            let before = editor.draft.text, saved = try self.text("行.md")
            run = try self.run("polish", "后面。", editor)
            try await until { run.stage == .done }
            isSwap ? run.swap() : run.put()
            await model.store.saveAll()
            let after = editor.draft.text, disk = try self.text("行.md")
            XCTAssertEqual(disk.unicodeScalars.map(\.value), before.replacingOccurrences(of: "后面。", with: (isSwap ? "" : "后面。\r\n\r\n") + "后面一。\r\n\r\n后面二。").unicodeScalars.map(\.value))
            // 存过以后一步就退回原样，再一步又回来。
            editor.undoManager.undo()
            XCTAssertEqual(editor.draft.text.unicodeScalars.map(\.value), before.unicodeScalars.map(\.value))
            editor.undoManager.redo()
            XCTAssertEqual(editor.draft.text.unicodeScalars.map(\.value), after.unicodeScalars.map(\.value))
            editor.undoManager.undo()
            await model.store.saveAll()
            if !isSwap { XCTAssertEqual(try self.text("行.md").unicodeScalars.map(\.value), saved.unicodeScalars.map(\.value)) }
        }
        XCTAssertTrue(try self.text("行.md").contains("| 龙井 | 85 |\r\n| 岩茶"))
    }

    /// 续写的光标在表格、文件头里，放到整块后面；在代码里就接着写，它自己包的围栏拆掉。
    func test续写不把整块弄坏() async throws {
        let table = "| 茶 | 水温 |\n| --- | --- |\n| 龙井 | 80 |\n| 岩茶 | 100 |\n", code = "```py\na = 1\n\n```\n后\n"
        let (_, _, model, editor) = try await ready("表.md", table) { seen, _ in FakeModel.say(seen.last.contains("a = 1") ? "```py\nprint(a)\n```" : "再说一句。") }
        func go(_ editor: Editor, _ place: Int) async throws -> JobRun {
            editor.surface?.rewrite(select: NSRange(location: place, length: 0)) { _ in }
            editor.start(try job("continue"))
            let run = try XCTUnwrap(editor.job)
            try await until { run.stage == .done }
            return run
        }
        try await go(editor, (table as NSString).range(of: "80 |").upperBound).put()
        XCTAssertEqual(editor.draft.text, table + "\n再说一句。\n")
        try put(["码.md": code])
        try await model.refresh()
        let next = try await open("码.md", model)
        try await go(next, 12).put()
        XCTAssertEqual(next.draft.text, "```py\na = 1\nprint(a)\n```\n后\n")
    }

    /// 光标在哪里就从哪里接着写：不粘住上一句，不进标题，不多一个空的列表项，代码里换得了行。
    func test续写接得上() async throws {
        let cases = [
            ("The water is hot.⏐\n", " Then pour it.", "The water is hot. Then pour it.\n"), ("Hot water,⏐\n", "then tea.", "Hot water, then tea.\n"), ("# 春游⏐\n", "\n\n四月的风还有点凉。", "# 春游\n\n四月的风还有点凉。\n"),
            ("- 买茶\n- ⏐\n", "- 洗壶\n- 擦桌子", "- 买茶\n- 洗壶\n- 擦桌子\n"), ("```py\na = 1⏐\n```\n", "\nprint(a)", "```py\na = 1\nprint(a)\n```\n"), ("# 春游\n\n⏐\n", "四月的风还有点凉。", "# 春游\n\n四月的风还有点凉。\n"),
        ]
        let (_, _, model, _) = try await ready { _, at in FakeModel.say(cases[at].1) }
        for (at, (marked, _, want)) in cases.enumerated() {
            let place = (marked as NSString).range(of: "⏐").location
            try put(["续 \(at).md": marked.replacing("⏐", with: "")])
            try await model.refresh()
            let editor = try await open("续 \(at).md", model)
            editor.surface?.rewrite(select: NSRange(location: place, length: 0)) { _ in }
            editor.start(try job("continue"))
            let run = try XCTUnwrap(editor.job)
            try await until { run.stage == .done }
            run.put()
            XCTAssertEqual(editor.draft.text, want, marked)
            editor.undoManager.undo()
            XCTAssertEqual(editor.draft.text, marked.replacing("⏐", with: ""), "一步退回来")
        }
    }

    /// 自己写的要求里也有密码的，算在“没发几处”里，换上的时候放得回去。
    func test要求里的密码也说没发() async throws {
        let (fake, _, _, editor) = try await ready("家.md", "登录方式：短信\n") { _, _ in FakeModel.say("登录方式：短信，密码 ［像是密钥，没有发送］") }
        let run = try run("ask", "登录方式：短信", editor)
        run.words = "后面加上密码 tea-2026-home"
        run.order()
        try await until { run.stage == .done }
        XCTAssertEqual(run.withheld, 1)
        XCTAssertFalse(body(fake.seen.last).contains("tea-2026"))
        run.swap()
        XCTAssertEqual(editor.draft.text, "登录方式：短信，密码 tea-2026-home\n")
    }

    func test放在后面不插进表格() async throws {
        let (_, _, _, editor) = try await ready("表.md", "# 表\n\n| 茶 | 度数 |\n|---|---|\n| 绿茶 | 八十 |\n| 红茶 | 一百 |\n\n下一段。\n") { _, _ in FakeModel.say("Green tea") }
        let run = try run("translate", "绿茶", editor)
        try await until { run.stage == .done }
        run.put()
        XCTAssertEqual(editor.draft.text, "# 表\n\n| 茶 | 度数 |\n|---|---|\n| 绿茶 | 八十 |\n| 红茶 | 一百 |\n\nGreen tea\n\n下一段。\n")
    }

    func test放到光标处不盖掉选中的() async throws {
        let (_, _, model, editor) = try await ready { _, _ in FakeModel.say("一句回答。") }
        model.talk.open()
        let showing = try await say("说一句", model)
        select(Self.old, in: editor)
        model.talk.insert(showing)
        XCTAssertTrue(editor.draft.text.contains(Self.old + "\n\n一句回答。\n\n## 结论"), editor.draft.text)
        // 选着连换行的整行，也不粘到下一行前头去。
        for (at, (text, line, want)) in [
            ("```\na\n```\n后面\n", "a\n", "```\na\n```\n\n一句回答。\n\n后面\n"), ("第一段\n# 标题\n", "第一段\n", "第一段\n\n一句回答。\n\n# 标题\n"),
            ("| 茶 | 度 |\n| --- | --- |\n| 甲 | 1 |\n| 乙 | 2 |\n", "| 甲 | 1 |\n", "| 茶 | 度 |\n| --- | --- |\n| 甲 | 1 |\n| 乙 | 2 |\n\n一句回答。\n"),
        ].enumerated() {
            try put(["行\(at).md": text])
            try await model.refresh()
            let editor = try await open("行\(at).md", model)
            select(line, in: editor)
            model.talk.insert(showing)
            XCTAssertEqual(editor.draft.text, want)
        }
    }

    /// 等着点“发”的时候正文变了，账号块的围栏也不在选中的里面了，照样洗得掉。
    func test等着点头的时候正文变了() async throws {
        let (fake, _, _, editor) = try await ready("家.md", "# 家\n\n```server\nname: 书房\npassword: 不能出去的\n```\n", isKnown: false) { _, _ in FakeModel.say("好") }
        let run = try run("explain", "name: 书房\npassword: 不能出去的", editor)
        guard case .allowing = run.stage else { return XCTFail("\(run.stage)") }
        try type("前面添了一句。\n\n", at: 5, editor)
        // 围栏也没了：照问的那一刻的整篇认。
        replace("```server\n", "", editor)
        run.allow()
        try await until { run.stage == .done }
        XCTAssertFalse(body(fake.seen.last).contains("不能出去的"))
        XCTAssertEqual(run.withheld, 1)
        // 那一段删掉了就不发。
        run.close()
        let next = try self.run("explain", "前面添了一句。", editor), count = fake.seen.count
        try await until { !next.isRunning }
        replace("前面添了一句。", "", editor)
        next.go()
        XCTAssertEqual(next.redo, "原来那一段没有了")
        XCTAssertEqual(next.said, "好", "写好的那份还在")
        XCTAssertEqual(fake.seen.count, count + 1)
    }

    /// 不发，写好的说法还在；换了说法从头来，没换的按几下都不重来。
    func test不发的时候说法还在() async throws {
        let (fake, _, _, editor) = try await ready(isKnown: false) { _, _ in FakeModel.say("一二三四五六七八九十", step: 1, pause: 0.1) }
        let run = try run("ask", Self.old, editor)
        run.words = "写得客气一点"
        run.order()
        guard case .allowing = run.stage else { return XCTFail("\(run.stage)") }
        run.decline()
        XCTAssertEqual(run.stage, .asking)
        XCTAssertEqual(run.words, "写得客气一点")
        XCTAssertNotNil(editor.job)
        run.order()
        run.allow()
        try await until { run.hasWords }
        run.order()
        XCTAssertEqual(fake.seen.count, 1)
        run.words = "写得短一点"
        run.order()
        try await until { fake.seen.count == 2 }
        XCTAssertTrue(body(fake.seen[1]).contains("写得短一点"))
        run.close()
        try await until { fake.active == 0 }
    }

    // MARK: 往外发

    /// 系统自己的那套正则碰上一行上百万字的，后面的密码也认得。
    func test一百万字的一行后面的密码也不发() {
        for piece in ["iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJ", "password=", "密码 a ", "token:\"", "a|", "sk-"] {
            let long = String(repeating: piece, count: 1_000_000 / piece.count), start = ContinuousClock.now
            XCTAssertFalse(Cleaned(cleaning: long + "\n密码：abc12345\n").text.contains("abc12345"), piece)
            XCTAssertLessThan((ContinuousClock.now - start) / .seconds(1), 8, piece)
        }
    }

    /// 卡片还开着，地址改成了明文的公网：不问，也不发。
    func test卡片也看地址能不能用() async throws {
        let (fake, _, model, editor) = try await ready { _, _ in FakeModel.say("新的。") }, mind = model.store.mind
        var run = try run("polish", Self.old, editor)
        try await until { run.stage == .done }
        mind.setBase("http://api.example.com/v1", for: "ollama")
        run.go()
        XCTAssertEqual(run.redo, "这个地址要用 https")
        XCTAssertTrue(run.canSwap, "写好的那份还在")
        // 没有写好的，正等着点头的时候改的地址，也一样。
        run.close()
        mind.setBase(fake.base, for: "ollama")
        mind.change { $0.allowed = [] }
        run = try self.run("polish", Self.old, editor)
        guard case .allowing = run.stage else { return XCTFail("\(run.stage)") }
        mind.setBase("http://api.example.com/v1", for: "ollama")
        run.allow()
        XCTAssertEqual(run.stage, .failed("这个地址要用 https"))
        XCTAssertEqual(fake.seen.count, 1)
        XCTAssertFalse(mind.isAllowed(try XCTUnwrap(mind.provider)))
    }

    /// 写好了还没点的，重来没成就放回来；换语言没成的，语言也一起换回来。
    func test卡片重来没成写好的还在() async throws {
        let (fake, _, model, editor) = try await ready { _, at in
            switch at {
            case 0: FakeModel.say("The first meeting of March.")
            case 1: FakeModel.json([:], status: 401)
            case 2: FakeModel.Answer(chunks: [], hangs: true)
            default: FakeModel.say("三月の最初の例会。")
            }
        }, mind = model.store.mind, run = try run("translate", Self.old, editor)
        try await until { run.stage == .done }
        run.speak("日文")
        XCTAssertTrue(run.isRunning)
        try await until { !run.isRunning }
        XCTAssertEqual(run.redo, "密钥不对，或者没有权限")
        XCTAssertEqual(run.page.text, "The first meeting of March.")
        XCTAssertEqual(run.language, "英文")
        XCTAssertTrue(run.canPlace)
        run.go()
        try await until { fake.active == 1 }
        // 等的时候前面写了字，放回来的那份还找得到原处。
        try type("前面添了一句。\n\n", at: 0, editor)
        run.stop()
        try await until { !run.isRunning }
        XCTAssertEqual(run.redo, "停下了")
        XCTAssertTrue(run.canPlace)
        // 没点头的也一样。
        mind.change { $0.allowed = [] }
        run.go()
        guard case .allowing = run.stage else { return XCTFail("\(run.stage)") }
        run.decline()
        XCTAssertTrue(run.canPlace && editor.job === run)
        run.go()
        run.allow()
        try await until { run.stage == .done && fake.seen.count == 4 }
        XCTAssertNil(run.redo)
        XCTAssertEqual(run.said, "三月の最初の例会。")
        run.put()
        XCTAssertTrue(editor.draft.text.contains(Self.old + "\n\n三月の最初の例会。\n\n## 结论"), editor.draft.text)
    }

    /// 答应过聊天的，不算答应过把整个库发出去；换了地址两样都要重来。
    func test整个库要单独答应() async throws {
        let (fake, _, model, _) = try await ready { seen, _ in seen.path.hasSuffix("/embeddings") ? FakeModel.json(["data": (seen.json["input"] as? [String] ?? []).indices.map { ["index": $0, "embedding": [1, 0]] as [String: Any] }]) : FakeModel.say("好") }
        let mind = model.store.mind, near = model.store.near
        XCTAssertTrue(mind.isAllowed(try XCTUnwrap(mind.provider)))
        near.follow()
        near.run(after: .zero)
        try await Task.sleep(for: .milliseconds(300))
        XCTAssertNil(near.finder)
        XCTAssertTrue(fake.seen.isEmpty)
        near.turnOn("换算的")
        try await until { near.state == .idle(5) }
        let other = try FakeModel { _, _ in FakeModel.json([:], status: 500) }
        addTeardownBlock { other.stop() }
        mind.setBase(other.base, for: "ollama")
        mind.allow(try XCTUnwrap(mind.provider))
        near.follow()
        near.run(after: .zero)
        try await Task.sleep(for: .milliseconds(300))
        XCTAssertNil(near.finder)
        XCTAssertEqual(near.state, .failed("换了一家，要重新打开"))
        XCTAssertTrue(other.seen.isEmpty)
    }

    /// 正算着的时候笔记又变了，不从头等起，算完再跟一次。
    func test正算着又变了接着算() async throws {
        let (fake, _, model, _) = try await ready { seen, _ in FakeModel.json(["data": (seen.json["input"] as? [String] ?? []).indices.map { ["index": $0, "embedding": [1, 0]] as [String: Any] }]) }
        let near = model.store.near
        near.turnOn("换算的")
        near.follow()
        near.follow()
        try await until { near.state == .idle(5) }
        near.calm = .milliseconds(100)
        // 说好的那二十秒还没过，再变一次照新的等。
        try put(["新的.md": "# 新的\n\n后来添的一篇。\n"])
        try await model.refresh()
        near.follow()
        try await until { near.state == .idle(6) }
        XCTAssertTrue(body(fake.seen.last).contains("后来添的一篇"))
    }

    func test不用模型了后台马上停() async throws {
        let (fake, _, model, _) = try await ready { _, _ in FakeModel.Answer(chunks: [], hangs: true) }
        let near = model.store.near
        near.turnOn("换算的")
        try await until { fake.active == 1 }
        model.store.mind.choose(provider: nil)
        XCTAssertEqual(near.state, .failed("换了一家，要重新打开"))
        try await until { fake.active == 0 }
        near.follow()
        near.run(after: .zero)
        try await Task.sleep(for: .milliseconds(300))
        XCTAssertEqual(fake.seen.count, 1)
    }

    /// 等着点头的时候又改了几个字，发出去的是改完的那一句，不会没了。
    func test等着点头的时候还能改话() async throws {
        let (fake, _, model, _) = try await ready(isKnown: false) { _, _ in FakeModel.say("好") }, talk = model.talk
        talk.open()
        talk.words = "头一句"
        talk.send()
        XCTAssertNotNil(talk.asking)
        XCTAssertEqual(talk.words, "头一句")
        talk.words = "改过的一句"
        talk.answer(true)
        try await finished(model)
        XCTAssertEqual(talk.turns.map(\.turn.question), ["改过的一句"])
        XCTAssertTrue(body(fake.seen.last).contains("改过的一句"))
        // 说着的时候再打的字留在框里。
        talk.words = "下一句"
        talk.send()
        XCTAssertTrue(talk.isBusy)
        talk.words = "再下一句"
        talk.send()
        XCTAssertEqual(talk.words, "再下一句")
        try await finished(model, 2)
    }

    /// 很长的一篇还在洗，按停马上停，一个字都不发。
    func test备料的时候也停得下来() async throws {
        try put(["长.md": String(repeating: "密码写在别处，编号 abcd1234 只是样子。\n", count: 30_000)])
        let (fake, _, model, _) = try await ready { _, _ in FakeModel.say("好") }, talk = model.talk
        try await until { model.docs.contains { $0.path == "长.md" } }
        talk.open()
        talk.carry(.doc(try XCTUnwrap(model.docs.first { $0.path == "长.md" }?.id, "\(model.docs.map(\.path))")))
        talk.words = "总结一下"
        talk.send()
        try await Task.sleep(for: .milliseconds(30))
        let start = ContinuousClock.now
        talk.stop()
        try await until { !talk.isBusy }
        XCTAssertLessThan((ContinuousClock.now - start) / .milliseconds(1), 700)
        XCTAssertTrue(fake.seen.isEmpty)
        XCTAssertEqual(talk.turns.last?.turn.end, .stopped)
    }

    func test模型名字打全了的排第一() {
        let all = ["gpt-5-mini", "gpt-5", "GPT-5-pro", "o9"].map { ModelInfo(id: $0) }
        XCTAssertEqual(ModelPicker.found(all, "gpt-5").map(\.id), ["gpt-5", "gpt-5-mini", "GPT-5-pro"])
        XCTAssertEqual(ModelPicker.entered(all, "GPT-5")?.id, "gpt-5")
        XCTAssertEqual(ModelPicker.entered(all, "没有的")?.id, "没有的")
        XCTAssertEqual(ModelPicker.entered(all, "o9")?.id, "o9")
        XCTAssertEqual(ModelPicker.entered(all, "mini")?.id, "gpt-5-mini")
        XCTAssertNil(ModelPicker.entered(all, "gpt"), "好几个都像，不替人挑")
        XCTAssertNil(ModelPicker.entered(all, ""))
    }

    // MARK: 对话

    /// 新的一个字都没有，旧的还在；说出字来了才换掉。
    func test重来没成旧的还在() async throws {
        let (fake, _, model, _) = try await ready { _, at in
            switch at {
            case 0: FakeModel.say("旧的回答。")
            case 1: FakeModel.json(["error": ["message": "no"]], status: 401)
            default: FakeModel.say("新的回答。", step: 1, pause: 0.05)
            }
        }, talk = model.talk
        talk.open()
        let old = try await say("问一句", model)
        talk.again(old)
        XCTAssertTrue(talk.isBusy)
        XCTAssertTrue(talk.turns.last === old, "新的还没出来，先留着旧的")
        XCTAssertEqual(old.redo, "")
        try await until { !talk.isBusy }
        XCTAssertTrue(talk.turns.last === old)
        XCTAssertEqual(old.redo, "密钥不对，或者没有权限")
        XCTAssertEqual(old.turn.answer, "旧的回答。")
        var kept = await model.store.mind.chats.open(talk.chat.id)
        XCTAssertEqual(kept?.turns.map(\.answer), ["旧的回答。"])
        talk.again(old)
        try await until { !talk.isBusy && fake.seen.count == 3 }
        XCTAssertEqual(talk.turns.map(\.turn.answer), ["新的回答。"])
        XCTAssertEqual(talk.chat.turns.map(\.answer), ["新的回答。"])
        try await Task.sleep(for: .milliseconds(200))
        kept = await model.store.mind.chats.open(talk.chat.id)
        XCTAssertEqual(kept?.turns.map(\.answer), ["新的回答。"])
        XCTAssertEqual(fake.seen[2].last, fake.seen[0].last)
    }

    /// 没备好就停下的，重来的时候照当时带着的重新备，换了一篇开着、选了别处也一样。
    func test没备好就停下的重来一样不少() async throws {
        try put(["长.md": String(repeating: "密码写在别处，编号 abcd1234 只是样子。\n", count: 30_000) + "长篇最后一句。\n"])
        let (fake, _, model, editor) = try await ready { _, _ in FakeModel.say("好") }, talk = model.talk
        try await until { model.docs.contains { $0.path == "长.md" } }
        select(Self.old, in: editor)
        talk.open()
        talk.drop(.here)
        talk.carry(.doc(try XCTUnwrap(model.docs.first { $0.path == "长.md" }?.id)))
        let names = talk.carries.compactMap(talk.name)
        XCTAssertEqual(names.count, 2)
        talk.words = "说了什么"
        talk.send()
        try await Task.sleep(for: .milliseconds(20))
        talk.stop()
        try await until { !talk.isBusy }
        XCTAssertTrue(fake.seen.isEmpty)
        select("小林", in: editor)
        _ = try await open("茶/绿茶.md", model)
        talk.carries.forEach(talk.drop)
        let stopped = try XCTUnwrap(talk.turns.last)
        XCTAssertEqual(stopped.turn.carried, names)
        talk.again(stopped)
        try await until { !talk.isBusy && fake.seen.count == 1 }
        XCTAssertTrue(fake.seen[0].last.contains(Self.old) && fake.seen[0].last.contains("密码写在别处"))
        XCTAssertFalse(fake.seen[0].last.contains("绿茶不发酵"))
        XCTAssertEqual(talk.turns.map(\.turn.carried), [names])
        XCTAssertEqual(talk.turns.last?.turn.answer, "好")
    }

    /// 重来的那一回翻满十六轮、一个字没说，旧的还摆着，也能接着说；工具关掉了就写明不许再用。
    func test重来翻满十六轮还能接着说() async throws {
        let (fake, _, model, _) = try await ready { _, at in
            switch at {
            case 0: FakeModel.say("旧的回答。")
            case 1...16: FakeModel.call([("read_note", ["path": "茶/红茶.md"])])
            case 17: FakeModel.json([:], status: 401)
            default: FakeModel.say("新的回答。")
            }
        }, talk = model.talk
        model.store.mind.change { $0.usesTools = true }
        talk.open()
        talk.carry(.library)
        let old = try await say("红茶闷几分钟", model)
        talk.again(old)
        try await until { !talk.isBusy && fake.seen.count == 17 }
        XCTAssertTrue(talk.turns.last === old && old.next != nil)
        XCTAssertEqual(old.turn.answer, "旧的回答。")
        XCTAssertTrue(old.redo?.contains("16") == true, old.redo ?? "")
        talk.goOn(old)
        try await until { !talk.isBusy && fake.seen.count == 18 }
        XCTAssertTrue(talk.turns.last === old && old.next != nil, "没说出来，还能再接着说")
        XCTAssertEqual(old.redo, "密钥不对，或者没有权限")
        model.store.mind.change { $0.usesTools = false }
        talk.goOn(old)
        try await until { !talk.isBusy && fake.seen.count == 19 }
        XCTAssertEqual(fake.seen[18].json["tool_choice"] as? String, "none")
        XCTAssertEqual((fake.seen[18].json["messages"] as? [[String: Any]])?.count { $0["role"] as? String == "tool" }, 16)
        XCTAssertFalse(body(fake.seen[18]).contains("旧的回答"))
        XCTAssertEqual(talk.turns.map(\.turn.answer), ["新的回答。"])
        try await Task.sleep(for: .milliseconds(200))
        let kept = await model.store.mind.chats.open(talk.chat.id)
        XCTAssertEqual(kept?.turns.map(\.answer), ["新的回答。"])
    }

    /// 接着说没说出来，还能再接着说。
    func test接着说没成还能接着说() async throws {
        let (_, _, model, _) = try await ready { _, at in at == 0 ? FakeModel.say("说了一半，", stop: "length") : at == 1 ? FakeModel.json([:], status: 401) : FakeModel.say("后一半。") }, talk = model.talk
        talk.open()
        let showing = try await say("说长一点", model)
        XCTAssertTrue(showing.turn.canGoOn)
        talk.goOn(showing)
        try await until { !talk.isBusy }
        XCTAssertEqual(showing.redo, "密钥不对，或者没有权限")
        XCTAssertTrue(showing.turn.canGoOn)
        talk.goOn(showing)
        try await until { !talk.isBusy && showing.turn.end == .done }
        XCTAssertEqual(showing.turn.answer, "说了一半，后一半。")
        XCTAssertNil(showing.redo)
    }

    /// 重开以后再来一遍，当时选中的字照样带着；选中的已经不在了也一样。
    func test重开以后重来还带着选中的() async throws {
        let (fake, _, model, editor) = try await ready { _, _ in FakeModel.say("好") }, talk = model.talk
        select(Self.old, in: editor)
        talk.open()
        talk.drop(.here)
        XCTAssertEqual(talk.carries, [.selection])
        _ = try await say("这段说什么", model)
        let id = talk.chat.id, next = AppModel(model.store)
        await next.talk.load(id)
        next.talk.again(try XCTUnwrap(next.talk.turns.last))
        try await until { !next.talk.isBusy && fake.seen.count == 2 }
        XCTAssertEqual(fake.seen[1].last, fake.seen[0].last)
        XCTAssertTrue(fake.seen[1].last.contains(Self.old))
    }

    /// 存不进去要说，能再试。
    func test没存进去看得见() async throws {
        let (_, _, model, _) = try await ready { _, _ in FakeModel.say("好") }, talk = model.talk, folder = root.appending(path: "home/assist/chats")
        try? FileManager.default.removeItem(at: folder)
        try Data().write(to: folder)
        talk.open()
        _ = try await say("问一句", model)
        try await until { talk.isUnsaved }
        XCTAssertNil(model.trouble)
        XCTAssertEqual(talk.turns.count, 1)
        await talk.saveAgain()
        XCTAssertTrue(talk.isUnsaved)
        try FileManager.default.removeItem(at: folder)
        await talk.saveAgain()
        XCTAssertFalse(talk.isUnsaved)
        let kept = await Chats(home: root.appending(path: "home/assist")).open(talk.chat.id)
        XCTAssertEqual(kept?.turns.map(\.answer), ["好"])
    }

    /// 同一段对话开在两个窗口里：两边说的都留着，同一处改动只写一遍。
    func test两个窗口同一段对话() async throws {
        let (_, _, model, _) = try await ready { seen, _ in
            let isBack = (seen.json["messages"] as? [[String: Any]])?.last?["role"] as? String == "tool"
            return seen.last.contains("红茶") && !isBack ? FakeModel.call([("append_note", ["path": "茶/红茶.md", "text": "只加一遍。"])]) : FakeModel.say("好了")
        }, one = model.talk, next = AppModel(model.store), two = next.talk
        model.store.mind.change { $0.usesTools = true }
        one.open()
        one.carry(.library)
        let showing = try await say("给红茶加一句", model)
        XCTAssertEqual(showing.turn.proposals.count, 1)
        try await until { one.filed > 0 }
        await two.load(one.chat.id)
        let same = try XCTUnwrap(two.turns.first), ids = Set(showing.turn.proposals.map(\.id))
        async let first: Void = one.write(ids, in: showing)
        async let second: Void = two.write(ids, in: same)
        async let third: Void = one.write(ids, in: showing)
        _ = await (first, second, third)
        XCTAssertEqual(try text("茶/红茶.md").components(separatedBy: "只加一遍。").count, 2)
        await two.write(ids, in: same)
        XCTAssertEqual(try text("茶/红茶.md").components(separatedBy: "只加一遍。").count, 2)
        XCTAssertEqual(same.turn.proposals.map(\.state), [.written])

        (one.words, two.words) = ("甲问", "乙问")
        one.send()
        two.send()
        try await until { !one.isBusy && !two.isBusy }
        try await Task.sleep(for: .milliseconds(300))
        let kept = await model.store.mind.chats.open(one.chat.id)
        XCTAssertEqual(Set(kept?.turns.map(\.question) ?? []), ["给红茶加一句", "甲问", "乙问"])
        XCTAssertTrue(kept?.turns.allSatisfy { $0.answer.hasSuffix("好了") } ?? false)
    }

    /// 撤销只成了一部分：没撤成的还算写进去了，改回来以后还能再撤。写进去过的再问一遍，是另起一问。
    func test只撤成一部分() async throws {
        let (_, _, model, _) = try await ready { _, at in
            switch at {
            case 0: FakeModel.call([("append_note", ["path": "茶/红茶.md", "text": "加在红茶。"]), ("append_note", ["path": "日记/2026-12-21.md", "text": "加在日记。"])])
            default: FakeModel.say("两处。")
            }
        }, talk = model.talk, red = Self.notes["茶/红茶.md"]!
        model.store.mind.change { $0.usesTools = true }
        talk.open()
        talk.carry(.library)
        let showing = try await say("各加一句", model), ids = showing.turn.proposals.map(\.id)
        await talk.write([ids[0]], in: showing)
        await talk.write([ids[1]], in: showing)
        XCTAssertEqual(showing.turn.proposals.map(\.state), [.written, .written])
        let wrote = try text("茶/红茶.md")
        try put(["茶/红茶.md": wrote + "后来写的。\n"])
        await talk.undo(showing)
        XCTAssertEqual(showing.turn.proposals.map(\.state), [.written, .waiting])
        XCTAssertTrue(showing.canUndo)
        XCTAssertNotNil(model.trouble)
        model.trouble = nil
        try put(["茶/红茶.md": wrote])
        await talk.undo(showing)
        XCTAssertEqual(showing.turn.proposals.map(\.state), [.waiting, .waiting])
        XCTAssertEqual(try text("茶/红茶.md"), red)
        XCTAssertFalse(showing.canUndo)

        await talk.write([ids[0]], in: showing)
        XCTAssertEqual(showing.turn.proposals.map(\.state), [.written, .waiting])
        XCTAssertTrue(talk.turns.last === showing)
        talk.again(showing)
        try await until { !talk.isBusy && talk.turns.count == 2 }
        XCTAssertTrue(talk.turns[0] === showing)
        XCTAssertEqual(talk.turns.map(\.turn.question), ["各加一句", "各加一句"])
    }

    /// 编号指着的那一段挪了地方跟过去，改掉了说一声。
    func test引过的那一段改过了() async throws {
        let (_, _, model, _) = try await ready("日记/2026-12-21.md") { _, _ in FakeModel.say("八十度 [1]。") }, talk = model.talk
        talk.open()
        talk.drop(.here)
        talk.carry(.library)
        let showing = try await say("绿茶用多少度的水？", model), cite = try XCTUnwrap(showing.turn.cites.first { $0.words?.contains("水温八十度左右") == true }), goal = Goal(target: "[\(cite.number)]", anchor: nil, isExternal: false)
        let editor = try await open("茶/绿茶.md", model)
        try type("前面添了好长好长的一段话。\n\n", at: 6, editor)
        talk.follow(goal) { _ in }
        // 停在挪过去以后的那一段里。
        let want = (editor.draft.text as NSString).range(of: "## 水温")
        try await until { editor.selection.map { $0.location >= want.location && $0.location < want.location + 60 } ?? false }
        XCTAssertNil(model.trouble)
        replace("水温八十度", "水温九十度", editor)
        talk.follow(goal) { _ in }
        try await until { model.trouble == "这一段后来改过了" }
        model.trouble = nil
    }
}
