import AppKit
import MarkioAssist
import MarkioLibrary
import SwiftUI
import XCTest

@testable import Markio

/// 说话的那一栏：带着什么、边说边排、点编号跳过去、它提议的改动。
@MainActor
final class TalkTests: AssistCase {
    private func ready(_ path: String = "茶/绿茶.md", _ reply: @escaping @Sendable (FakeModel.Seen, Int) -> FakeModel.Answer) async throws -> (FakeModel, AppModel, Editor) {
        try put(Self.notes)
        let fake = try FakeModel(reply), (_, model) = try await start(fake), editor = try await open(path, model)
        model.talk.open()
        return (fake, model, editor)
    }

    private func say(_ words: String, _ model: AppModel, _ count: Int = 1) async throws -> Showing {
        model.talk.words = words
        model.talk.send()
        XCTAssertEqual(model.talk.words, "")
        try await finished(model, count)
        return try XCTUnwrap(model.talk.turns.last)
    }

    private func body(_ seen: FakeModel.Seen?) -> String { String(decoding: seen?.body ?? Data(), as: UTF8.self) }

    func test带着这一篇接着问() async throws {
        let (fake, model, editor) = try await ready { _, at in FakeModel.say(at == 0 ? "八十度。" : "七十五度。", thinking: "看看水温那一节") }
        XCTAssertEqual(model.talk.carries.compactMap(model.talk.name), ["绿茶"])
        let first = try await say("水温多少？", model)
        XCTAssertEqual(first.turn.answer, "八十度。")
        XCTAssertEqual(first.turn.thinking, "看看水温那一节")
        XCTAssertEqual(first.turn.carried, ["绿茶"])
        XCTAssertEqual(first.turn.usage, Usage(read: 120, wrote: 34))
        XCTAssertTrue(body(fake.seen[0]).contains("水温八十度左右最合适"))
        XCTAssertTrue(body(fake.seen[0]).contains("茶/绿茶.md"))
        let second = try await say("嫩芽呢？", model, 2)
        XCTAssertEqual(second.turn.answer, "七十五度。")
        // 前面发过的一个字不变地还在，后面才接新的。
        let (one, two) = (fake.seen[0].json["messages"] as? [[String: Any]] ?? [], fake.seen[1].json["messages"] as? [[String: Any]] ?? [])
        XCTAssertEqual(two.count, one.count + 2)
        for (a, b) in zip(one, two) { XCTAssertEqual(a["content"] as? String, b["content"] as? String) }
        XCTAssertEqual(model.talk.chat.usage, Usage(read: 240, wrote: 68))

        model.talk.insert(second)
        XCTAssertTrue(editor.draft.text.contains("七十五度。"))
        editor.undoManager.undo()
        XCTAssertFalse(editor.draft.text.contains("七十五度。"))
    }

    /// 回车就发，按着 Option 才换行。
    func test回车发出去() async throws {
        try put(Self.notes)
        let fake = try FakeModel { _, _ in FakeModel.say("好") }, (window, model) = try await start(fake)
        _ = try await open("茶/绿茶.md", model)
        model.talk.open()
        try await until { (window.firstResponder as? NSTextView)?.isFieldEditor == true }
        let field = try XCTUnwrap(window.firstResponder as? NSTextView)
        field.insertText("水温", replacementRange: NSRange(location: NSNotFound, length: 0))
        field.doCommand(by: #selector(NSResponder.insertNewlineIgnoringFieldEditor))
        field.insertText("多少？", replacementRange: NSRange(location: NSNotFound, length: 0))
        try await until { model.talk.words == "水温\n多少？" }
        XCTAssertTrue(fake.seen.isEmpty)
        field.doCommand(by: #selector(NSResponder.insertNewline))
        try await finished(model)
        XCTAssertEqual(model.talk.turns.count, 1)
        XCTAssertEqual(model.talk.words, "")
    }

    func test钥匙串打不开也能问本机的() async throws {
        pocket.shut()
        let (fake, model, _) = try await ready { _, _ in FakeModel.say("好") }, showing = try await say("在吗", model)
        XCTAssertEqual(showing.turn.end, .done, showing.turn.trouble ?? "")
        XCTAssertNil(fake.seen.last?.headers["authorization"])
    }

    func test带着的能加能去() async throws {
        let (fake, model, editor) = try await ready { _, _ in FakeModel.say("好") }, talk = model.talk
        select("绿茶不发酵，喝的是鲜。", in: editor)
        talk.carry(.selection)
        talk.drop(.here)
        XCTAssertEqual(talk.carries.compactMap(talk.name), ["选中的 11 字"])
        _ = try await say("解释一下", model)
        XCTAssertTrue(body(fake.seen.last).contains("绿茶不发酵，喝的是鲜。"))
        XCTAssertFalse(body(fake.seen.last).contains("八十度"))
        // 一次只在一个大范围里找。
        talk.carry(.library)
        talk.carry(.tag("茶"))
        XCTAssertFalse(talk.carries.contains(.library))
        XCTAssertTrue(talk.carries.contains(.tag("茶")))
    }

    func test问整个库点编号跳过去() async throws {
        let (fake, model, _) = try await ready("日记/2026-12-21.md") { _, _ in FakeModel.say("八十度左右 [1]，编的 [77]。") }, talk = model.talk
        talk.drop(.here)
        talk.carry(.library)
        let showing = try await say("绿茶用多少度的水？", model)
        let cite = try XCTUnwrap(showing.turn.cites.first)
        XCTAssertEqual(model.known(cite.doc)?.path, "茶/绿茶.md")
        XCTAssertEqual(showing.turn.answer, "八十度左右 [1]，编的。")
        XCTAssertTrue(body(fake.seen.last).contains("水温八十度左右最合适"))
        talk.follow(Goal(target: "[1]", anchor: nil, isExternal: false)) { _ in XCTFail("不该出去") }
        try await until { talk.editor?.card.path == "茶/绿茶.md" && talk.editor?.surface != nil }
        let editor = try XCTUnwrap(talk.editor)
        try await until { editor.selection.map { NSIntersectionRange($0, NSRange(cite.range)).length > 0 || cite.range.contains($0.location) } ?? false }
        // 离开了对话，编号换成双链。
        await talk.keep(showing)
        try await until { model.docs.contains { $0.name.hasPrefix("绿茶用多少度的水") } }
        let kept = try XCTUnwrap(model.docs.first { $0.name.hasPrefix("绿茶用多少度的水") })
        XCTAssertTrue(try text(kept.path).contains("八十度左右 [[绿茶]]"))
    }

    func test库里没写过就不发() async throws {
        let (fake, model, _) = try await ready { _, _ in FakeModel.say("编的") }
        model.talk.drop(.here)
        model.talk.carry(.library)
        let showing = try await say("量子纠缠的贝尔不等式怎么推导？", model)
        XCTAssertTrue(fake.seen.isEmpty)
        XCTAssertFalse(showing.turn.answer.isEmpty)
        XCTAssertTrue(showing.turn.cites.isEmpty)
    }

    func test停下和重来和接着说() async throws {
        let (fake, model, _) = try await ready { _, at in
            switch at {
            case 0: FakeModel.say("一二三四五六七八九十一二三四五六七八九十", step: 1, pause: 0.1)
            case 1: FakeModel.say("说了一半，", stop: "length")
            default: FakeModel.say("后一半。")
            }
        }
        let talk = model.talk
        talk.words = "数一数"
        talk.send()
        try await until { talk.turns.last?.hasWords == true }
        XCTAssertFalse(talk.canSend)
        talk.stop()
        try await finished(model)
        var last = try XCTUnwrap(talk.turns.last)
        XCTAssertEqual(last.turn.end, .stopped)
        XCTAssertFalse(last.turn.answer.isEmpty)
        try await until { fake.active == 0 }
        talk.again(last)
        try await until { !talk.isBusy && fake.seen.count == 2 }
        last = try XCTUnwrap(talk.turns.last)
        XCTAssertEqual(talk.turns.count, 1)
        XCTAssertEqual(last.turn.end, .long)
        talk.goOn(last)
        try await until { !talk.isBusy && fake.seen.count == 3 }
        XCTAssertEqual(talk.turns.count, 1)
        XCTAssertEqual(talk.turns[0].turn.answer, "说了一半，后一半。")
        XCTAssertEqual(talk.turns[0].page.text, "说了一半，后一半。")
        XCTAssertEqual(talk.turns[0].turn.end, .done)
    }

    /// 说到一半翻到别的一段去，已经出来的字还记在原来那一段；删掉的不会又冒出来。
    func test说到一半换一段对话() async throws {
        let (fake, model, _) = try await ready { _, _ in FakeModel.say("一二三四五六七八九十一二三四五六七八九十", step: 1, pause: 0.1) }, talk = model.talk, chats = model.store.mind.chats
        func begin(_ words: String) async throws -> UUID {
            talk.words = words
            talk.send()
            try await until { talk.turns.last?.hasWords == true }
            return talk.chat.id
        }
        let first = try await begin("头一段"), filed = talk.filed
        talk.fresh()
        XCTAssertTrue(talk.turns.isEmpty)
        XCTAssertFalse(talk.isBusy)
        let second = try await begin("第二段")
        XCTAssertNotEqual(first, second)
        try await until { talk.filed > filed }
        let old = await chats.open(first)
        XCTAssertEqual(old?.turns.first?.question, "头一段")
        XCTAssertEqual(old?.turns.first?.end, .stopped)
        XCTAssertTrue(talk.isBusy, "头一段收尾，不能把第二段也收了")
        await talk.delete(second)
        try await until { fake.active == 0 }
        try await Task.sleep(for: .milliseconds(300))
        let all = await chats.list().map(\.id)
        XCTAssertEqual(all, [first])
        XCTAssertTrue(talk.turns.isEmpty)
        XCTAssertTrue(talk.chat.turns.isEmpty)
    }

    /// 点头的是写着的那个地址。中间换了一家，接着说、重来，都要照新的再问。
    func test换了地址哪一条路都要再问() async throws {
        let (fake, model, _) = try await ready { _, _ in FakeModel.say("说了一半，", stop: "length") }, talk = model.talk, mind = model.store.mind
        let showing = try await say("说长一点", model)
        XCTAssertEqual(showing.turn.end, .long)
        let other = try FakeModel { _, _ in FakeModel.say("后一半。") }, third = try FakeModel { _, _ in FakeModel.say("别的") }
        addTeardownBlock {
            other.stop()
            third.stop()
        }
        mind.setBase(other.base, for: "ollama")
        talk.goOn(showing)
        XCTAssertEqual(talk.asking, "选中的字和你问到的笔记会发到 127.0.0.1:\(other.port)")
        talk.answer(false)
        talk.again(showing)
        XCTAssertNotNil(talk.asking)
        talk.answer(false)
        XCTAssertEqual(talk.turns.count, 1, "没点头，原来的回答还在")
        talk.goOn(showing)
        mind.setBase(third.base, for: "ollama")
        talk.answer(true)
        XCTAssertEqual(talk.asking, "选中的字和你问到的笔记会发到 127.0.0.1:\(third.port)")
        try await Task.sleep(for: .milliseconds(200))
        XCTAssertTrue(other.seen.isEmpty && third.seen.isEmpty)
        XCTAssertEqual(fake.seen.count, 1)
        talk.answer(true)
        try await until { !talk.isBusy && third.seen.count == 1 }
        XCTAssertTrue(other.seen.isEmpty)
    }

    func test对话存着能改名能搜能删() async throws {
        let (_, model, _) = try await ready { _, _ in FakeModel.say("答了") }, talk = model.talk, chats = model.store.mind.chats
        _ = try await say("第一段说茶", model)
        let first = talk.chat.id
        talk.fresh()
        XCTAssertTrue(talk.turns.isEmpty)
        _ = try await say("第二段说饺子", model)
        let all = await chats.list(), found = await chats.list("饺子")
        XCTAssertEqual(all.map(\.title), ["第二段说饺子", "第一段说茶"])
        XCTAssertEqual(found.map(\.title), ["第二段说饺子"])
        await talk.rename(first, to: "茶的事")
        await talk.load(first)
        XCTAssertEqual(talk.chat.title, "茶的事")
        XCTAssertEqual(talk.turns.map(\.turn.question), ["第一段说茶"])
        XCTAssertEqual(talk.turns.map(\.page.text), ["答了"])
        await talk.keep(first)
        try await until { model.docs.contains { $0.stem == "茶的事" } }
        let kept = try XCTUnwrap(model.docs.first { $0.stem == "茶的事" })
        XCTAssertEqual(try text(kept.path), "# 茶的事\n\n> 第一段说茶\n\n答了\n")
        await talk.delete(first)
        XCTAssertTrue(talk.turns.isEmpty)
        let left = await chats.list()
        XCTAssertEqual(left.map(\.title), ["第二段说饺子"])
    }

    /// 它自己翻，翻到了提议怎么改；点了才写，几处一起退回来。
    func test自己翻笔记再提议() async throws {
        let (fake, model, editor) = try await ready { _, at in
            switch at {
            case 0: FakeModel.call([("search_notes", ["query": "水温"])], saying: "我找找。")
            case 1: FakeModel.call([("read_note", ["path": "茶/红茶.md"])])
            case 2: FakeModel.call([
                ("edit_note", ["path": "茶/绿茶.md", "old": "水温八十度左右最合适", "new": "水温八十五度左右最合适"]),
                ("append_note", ["path": "茶/红茶.md", "text": "绿茶的水要凉一些。"]),
                ("create_note", ["path": "茶/水温.md", "text": "# 水温\n\n两种茶放在一起记。"]),
            ])
            default: FakeModel.say("想改三处。")
            }
        }
        let talk = model.talk, green = Self.notes["茶/绿茶.md"]!, red = Self.notes["茶/红茶.md"]!
        model.store.mind.change { $0.usesTools = true }
        talk.drop(.here)
        talk.carry(.library)
        let showing = try await say("把水温改准一点", model)
        XCTAssertEqual(showing.turn.end, .done, showing.turn.trouble ?? "")
        XCTAssertTrue(showing.turn.answer.hasSuffix("想改三处。"))
        XCTAssertEqual(showing.turn.proposals.count, 3)
        XCTAssertGreaterThanOrEqual(showing.turn.steps.count, 2)
        XCTAssertTrue(showing.turn.steps.allSatisfy(\.isDone))
        XCTAssertTrue(body(fake.seen[2]).contains("红茶全发酵"))
        XCTAssertEqual(try text("茶/绿茶.md"), green, "没点之前一个字都不写")

        let ids = showing.turn.proposals.map(\.id)
        await talk.drop(ids[1], in: showing)
        await talk.write([ids[0], ids[2]], in: showing)
        XCTAssertEqual(showing.turn.proposals.map(\.state), [.written, .dropped, .written])
        XCTAssertEqual(try text("茶/绿茶.md"), green.replacingOccurrences(of: "八十度左右", with: "八十五度左右"))
        XCTAssertEqual(try text("茶/红茶.md"), red)
        XCTAssertTrue(try text("茶/水温.md").contains("两种茶放在一起记。"))
        // 开着的那一篇跟着变。
        try await until { editor.draft.text.contains("八十五度") }
        await talk.undo(showing)
        XCTAssertEqual(try text("茶/绿茶.md"), green)
        XCTAssertFalse(FileManager.default.fileExists(atPath: root.appending(path: "资料/茶/水温.md").path))
        XCTAssertEqual(showing.turn.proposals.map(\.state), [.waiting, .dropped, .waiting])
        XCTAssertNil(model.trouble)
    }

    /// 提议以后别处改过了，就不写，说原因。
    func test提议的地方改过了就不写() async throws {
        let (_, model, _) = try await ready { _, at in
            at == 0 ? FakeModel.call([("edit_note", ["path": "茶/红茶.md", "old": "闷三分钟", "new": "闷五分钟"])]) : FakeModel.say("改一处。")
        }
        model.store.mind.change { $0.usesTools = true }
        model.talk.carry(.library)
        let showing = try await say("改红茶", model)
        let other = "# 红茶\n\n别处整篇重写了。\n"
        try put(["茶/红茶.md": other])
        await model.talk.write(Set(showing.turn.proposals.map(\.id)), in: showing)
        guard case .failed = showing.turn.proposals.first?.state else { return XCTFail("\(String(describing: showing.turn.proposals.first?.state))") }
        XCTAssertEqual(try text("茶/红茶.md"), other)
    }

    func test大纲和这一栏只露一个() async throws {
        defer { UserDefaults.standard.removeObject(forKey: "showsOutline") }
        let (_, model, _) = try await ready { _, _ in FakeModel.say("好") }
        XCTAssertTrue(model.talk.isOpen)
        model.showsOutline = true
        try await until { !model.talk.isOpen }
        model.talk.toggle()
        XCTAssertTrue(model.talk.isOpen)
        XCTAssertFalse(model.showsOutline)
    }

    // MARK: 不用模型

    func test像问话的先摆原文() async throws {
        try put(Self.notes)
        let (_, model) = try await start(nil), quotes = Quotes()
        await quotes.look("绿茶开封以后多久喝完？", in: .all, model)
        let first = try XCTUnwrap(quotes.found.first)
        XCTAssertEqual(first.card.path, "茶/绿茶.md")
        XCTAssertEqual(first.section, "存放")
        XCTAssertLessThanOrEqual(quotes.found.count, 3)
        await quotes.look("绿茶", in: .all, model)
        XCTAssertTrue(quotes.found.isEmpty, "不像问话的照旧")
        await quotes.look("绿茶开封以后多久喝完？", in: .folder("日记", in: model.places[0].id), model)
        XCTAssertFalse(quotes.found.contains { $0.card.path.hasPrefix("茶/") })
        XCTAssertFalse(model.store.mind.isReady)
    }

    func test设置里拉名单试一下() async throws {
        let fake = try FakeModel { seen, _ in
            if seen.path.hasSuffix("/models") { return FakeModel.roll(["甲-大", "乙-小", "文字嵌入-embedding"]) }
            return FakeModel.say("你好")
        }
        let (_, model) = try await start(fake), mind = model.store.mind, provider = try XCTUnwrap(mind.provider)
        let roll = try await mind.roll(provider)
        XCTAssertEqual(roll.map(\.id), ["甲-大", "乙-小"])
        _ = try await mind.roll(provider)
        XCTAssertEqual(fake.seen.count, 1, "拉过的记着")
        let seconds = try await mind.test(provider, roll[0])
        XCTAssertLessThan(seconds, 5)
        XCTAssertFalse(body(fake.seen.last).contains("绿茶"))
        fake.change { _, _ in FakeModel.json(["error": ["message": "no"]], status: 401) }
        do {
            _ = try await mind.test(provider, roll[0])
            XCTFail("该说密钥不对")
        } catch { XCTAssertEqual(error.localizedDescription, "密钥不对，或者没有权限") }
    }

    func test密钥只在钥匙串里() async throws {
        let fake = try FakeModel { _, _ in FakeModel.roll(["甲"]) }, (_, model) = try await start(fake), mind = model.store.mind
        mind.change { $0.provider = "custom" }
        mind.setBase(fake.base, for: "custom")
        let own = try XCTUnwrap(mind.provider)
        XCTAssertTrue(mind.takesKey(own))
        try await mind.setKey(" only-for-tests ", for: own)
        XCTAssertEqual(try pocket.secret(for: "ai:custom@http://127.0.0.1:\(fake.port)"), "only-for-tests")
        XCTAssertNil(try pocket.secret(for: "ai:custom"))
        _ = try await mind.roll(own)
        XCTAssertEqual(fake.seen.last?.headers["authorization"], "Bearer only-for-tests")
        try await until { FileManager.default.fileExists(atPath: self.root.appending(path: "home/assist/assist.json").path) }
        let files = FileManager.default.enumerator(at: root, includingPropertiesForKeys: [.isRegularFileKey])?.compactMap { $0 as? URL } ?? []
        for file in files { if let data = try? Data(contentsOf: file) { XCTAssertNil(data.range(of: Data("only-for-tests".utf8)), file.lastPathComponent) } }
        // 换了一个地址，原来的密钥不跟过去，不用等，马上就不认。
        let other = try FakeModel { _, _ in FakeModel.roll(["乙"]) }
        addTeardownBlock { other.stop() }
        mind.setBase(other.base, for: "custom")
        let moved = try XCTUnwrap(mind.provider)
        XCTAssertFalse(mind.hasKey(moved))
        let roll = try await mind.roll(moved)
        XCTAssertEqual(roll.map(\.id), ["乙"], "名单也是新的")
        XCTAssertEqual(other.seen.count, 1)
        XCTAssertNil(other.seen[0].headers["authorization"])
        // 换回来还认得。
        mind.setBase(fake.base, for: "custom")
        XCTAssertTrue(mind.hasKey(own))
        _ = try await mind.roll(own, isAgain: true)
        XCTAssertEqual(fake.seen.last?.headers["authorization"], "Bearer only-for-tests")
        // 重开以后也是。
        let again = Mind(home: root.appending(path: "home"), secrets: pocket)
        try await until { again.provider.map(again.hasKey) == true }
    }

    /// 先答应了才发；问的时候连字面不一样的一起找；关了就都删掉。
    func test意思相近的也找得到() async throws {
        try put(Self.notes)
        let topics = [["水温", "八十度", "烫手"], ["饺子", "冬至"], ["会议", "例会"]]
        let fake = try FakeModel { seen, _ in
            guard seen.path.hasSuffix("/embeddings") else { return FakeModel.say("八十度 [1]。") }
            let input = seen.json["input"] as? [String] ?? []
            return FakeModel.json(["data": input.enumerated().map { at, text in ["index": at, "embedding": topics.map { $0.contains(where: text.contains) ? 1.0 : 0.0 } + [0.2]] as [String: Any] }])
        }
        let (_, model) = try await start(fake), near = model.store.near, talk = model.talk
        near.follow()
        XCTAssertTrue(fake.seen.isEmpty, "没开就一个字都不发")
        XCTAssertNil(near.finder)
        near.turnOn("换算的")
        try await until { near.state == .idle(5) }
        talk.open()
        talk.drop(.here)
        talk.carry(.library)
        let showing = try await say("会不会烫手", model)
        XCTAssertTrue(showing.turn.cites.contains { $0.name == "绿茶" }, "\(showing.turn.cites.map(\.name))")
        // 换了一家，不问一声就不能把整个库发过去。
        let other = try FakeModel { _, _ in FakeModel.json(["data": [Any]()]) }
        addTeardownBlock { other.stop() }
        model.store.mind.setBase(other.base, for: "ollama")
        XCTAssertNil(near.finder)
        near.run(after: .zero)
        try await until { near.state == .failed("换了一家，要重新打开") }
        XCTAssertTrue(other.seen.isEmpty)
        near.turnOff()
        let file = root.appending(path: "home/assist/vectors.db")
        try await until { !FileManager.default.fileExists(atPath: file.path) }
    }

    // MARK: 给别的软件用

    private func post(_ port: Int, _ token: String?, _ method: String, _ params: [String: Any] = [:]) async throws -> (Int, [String: Any]) {
        var request = URLRequest(url: URL(string: "http://127.0.0.1:\(port)/mcp")!)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "content-type")
        request.setValue("application/json, text/event-stream", forHTTPHeaderField: "accept")
        if let token { request.setValue("Bearer " + token, forHTTPHeaderField: "authorization") }
        request.setValue("2026-07-28", forHTTPHeaderField: "mcp-protocol-version")
        request.setValue(method, forHTTPHeaderField: "mcp-method")
        if let name = params["name"] as? String { request.setValue(name, forHTTPHeaderField: "mcp-name") }
        let meta: [String: Any] = ["io.modelcontextprotocol/protocolVersion": "2026-07-28", "io.modelcontextprotocol/clientCapabilities": [String: Any]()]
        request.httpBody = try JSONSerialization.data(withJSONObject: ["jsonrpc": "2.0", "id": 1, "method": method, "params": params.merging(["_meta": meta]) { $1 }])
        let session = URLSession(configuration: .ephemeral)
        defer { session.finishTasksAndInvalidate() }
        let (data, answer) = try await session.data(for: request)
        return ((answer as? HTTPURLResponse)?.statusCode ?? 0, (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] ?? [:])
    }

    func test本机的口子() async throws {
        var notes = Self.notes
        notes["家里.md"] = "# 家里\n\n```server\npassword: 不能出去的\n```\n\n路由器在书房。\n"
        try put(notes)
        let (_, model) = try await start(nil), hall = model.store.hall
        XCTAssertEqual(hall.state, .closed)
        XCTAssertNil(try pocket.secret(for: Hall.secret), "没打开过，连令牌都没有")
        await hall.open()
        guard case let .open(port) = hall.state else { return XCTFail("\(hall.state)") }
        let token = try XCTUnwrap(pocket.secret(for: Hall.secret))
        XCTAssertTrue(hall.setup?.contains(token) == true && hall.setup?.contains("127.0.0.1:\(port)") == true)

        var (status, said) = try await post(port, nil, "tools/list")
        XCTAssertEqual(status, 401)
        (status, said) = try await post(port, token, "tools/list")
        XCTAssertEqual(status, 200)
        let tools = ((said["result"] as? [String: Any])?["tools"] as? [[String: Any]])?.compactMap { $0["name"] as? String } ?? []
        XCTAssertEqual(tools, ["search_notes", "read_note", "list_notes", "list_tags", "list_tasks"])
        func words(_ said: [String: Any]) -> String { (((said["result"] as? [String: Any])?["content"] as? [[String: Any]])?.first?["text"] as? String) ?? "" }
        (_, said) = try await post(port, token, "tools/call", ["name": "read_note", "arguments": ["path": "茶/绿茶.md"]])
        XCTAssertTrue(words(said).contains("水温八十度左右最合适"))
        (_, said) = try await post(port, token, "tools/call", ["name": "read_note", "arguments": ["path": "家里.md"]])
        XCTAssertTrue(words(said).contains("路由器在书房"))
        XCTAssertFalse(words(said).contains("不能出去的"))

        // 换了令牌，旧的进不来，端口还是那一个。
        await hall.renew()
        XCTAssertEqual(hall.state, .open(port))
        (status, _) = try await post(port, token, "tools/list")
        XCTAssertEqual(status, 401)
        let new = try XCTUnwrap(pocket.secret(for: Hall.secret))
        XCTAssertNotEqual(new, token)
        (status, _) = try await post(port, new, "tools/list")
        XCTAssertEqual(status, 200)

        hall.close()
        XCTAssertEqual(hall.state, .closed)
        do {
            _ = try await post(port, new, "tools/list")
            XCTFail("关了就连不上")
        } catch {}
        XCTAssertFalse(model.store.mind.saved.isGateOpen)
        XCTAssertEqual(model.store.mind.saved.port, port)
    }

    // MARK: 快不快

    /// 两万字的回答，一小段一小段地添，每一下都赶得上一帧。
    func test两万字边说边排() async throws {
        try put(Self.notes)
        let (_, model) = try await start(nil), page = AnswerPage()
        _ = model
        page.use(.named("native"), width: 340, scale: 1, fonts: 0)
        let piece = "水温八十度左右最合适，**太烫了**会苦，太凉了泡不出香气 [1]。\n\n- 嫩芽 `75°`\n- 老叶高一点\n\n"
        let all = String(repeating: piece, count: 20_000 / piece.count + 1)
        page.numbers = [1]
        var (rest, spent) = (all[...], [Double]())
        while !rest.isEmpty {
            let start = ContinuousClock.now
            page.append(String(rest.prefix(24)))
            spent.append((ContinuousClock.now - start) / .milliseconds(1))
            rest = rest.dropFirst(24)
        }
        let tail = spent.suffix(200).sorted(), head = spent.prefix(200).sorted()
        print("SPEED 两万字的回答，最后二百下：一半 \(tail[100].formatted(.number.precision(.fractionLength(2)))) 毫秒，最慢 \(tail[199].formatted(.number.precision(.fractionLength(2)))) 毫秒；开头一半 \(head[100].formatted(.number.precision(.fractionLength(2)))) 毫秒，共 \(spent.count) 下")
        XCTAssertGreaterThan(page.height, 5000)
        XCTAssertLessThan(tail[100], 8)
        XCTAssertEqual(page.text, all)
    }

    /// 停在底下的跟着走，人往上翻了就不动，翻回来又跟着。以前的对话打开来停在最后。
    func test字多起来跟着往下() async throws {
        let piece = "水温八十度左右最合适，太烫了会苦，太凉了泡不出香气。\n\n", page = AnswerPage(String(repeating: piece, count: 60))
        let window = NSWindow(contentViewController: NSHostingController(rootView: Follower { AnswerView(page: page) }.themed(with: .named("native"), shade: .light)))
        window.isReleasedWhenClosed = false
        window.setContentSize(CGSize(width: 420, height: 500))
        window.orderFront(nil)
        addTeardownBlock { @MainActor in window.close() }
        try await until { page.height > 1500 }
        let view = try XCTUnwrap(page.sheet.enclosingScrollView)
        func isAtEnd() -> Bool { abs(view.documentVisibleRect.maxY - (view.documentView?.frame.height ?? 0)) < 2 }
        func move(to y: CGFloat) async throws {
            view.contentView.scroll(to: CGPoint(x: 0, y: y))
            view.reflectScrolledClipView(view.contentView)
            try await Task.sleep(for: .milliseconds(150))
        }
        try await until { isAtEnd() }
        for _ in 0..<30 {
            page.append(piece)
            try await Task.sleep(for: .milliseconds(15))
        }
        try await until { isAtEnd() }
        let place = view.documentVisibleRect.minY - 300
        try await move(to: place)
        page.append(piece)
        try await Task.sleep(for: .milliseconds(200))
        XCTAssertEqual(view.documentVisibleRect.minY, place, accuracy: 1)
        try await move(to: (view.documentView?.frame.height ?? 0) - view.documentVisibleRect.height)
        page.append(piece)
        try await until { isAtEnd() }
    }

    /// 跟着往下的那一步慢了半拍，不算人翻走了；真往上翻了才停，翻回底下又跟着。
    func test慢半拍不算人翻走() {
        let start = Glimpse(top: 100, tall: 600, room: 500)
        var now = start, isAtEnd = true
        func go(_ top: CGFloat, _ tall: CGFloat) -> Bool {
            let next = Glimpse(top: top, tall: tall, room: 500)
            (isAtEnd, now) = (next.follows(after: now, isAtEnd), next)
            return isAtEnd
        }
        XCTAssertTrue(go(100, 700))
        XCTAssertTrue(go(140, 700), "才走到半路")
        XCTAssertTrue(go(140, 800))
        XCTAssertTrue(go(300, 800))
        XCTAssertFalse(go(200, 800), "人往上翻了")
        XCTAssertFalse(go(200, 900))
        XCTAssertFalse(go(250, 900), "往回翻了一点，还没到底")
        XCTAssertTrue(go(390, 900))
        XCTAssertTrue(go(390, 1000))
    }

    /// 连摆上屏一起算。
    func test两万字后面接着来摆上屏() async throws {
        let piece = "水温八十度左右最合适，**太烫了**会苦，太凉了泡不出香气 [1]。\n\n- 嫩芽 `75°`\n- 老叶高一点\n\n"
        let page = AnswerPage(String(repeating: piece, count: 20_000 / piece.count), numbers: [1])
        let window = NSWindow(contentViewController: NSHostingController(rootView: Follower { AnswerView(page: page) }.themed(with: .named("native"), shade: .light)))
        window.isReleasedWhenClosed = false
        window.setContentSize(CGSize(width: 360, height: 800))
        window.orderFront(nil)
        addTeardownBlock { @MainActor in window.close() }
        try await until { page.height > 5000 }
        try await Task.sleep(for: .milliseconds(300))
        var spent: [Double] = []
        for _ in 0..<60 {
            let start = ContinuousClock.now
            page.append(String(piece.prefix(24)))
            window.contentView?.needsLayout = true
            window.contentView?.layoutSubtreeIfNeeded()
            window.displayIfNeeded()
            CATransaction.flush()
            spent.append((ContinuousClock.now - start) / .milliseconds(1))
            try await Task.sleep(for: .milliseconds(16))
        }
        spent.sort()
        print("SPEED 两万字后面接着来，添上再摆好：一半 \(spent[30].formatted(.number.precision(.fractionLength(1)))) 毫秒，最慢 \(spent[59].formatted(.number.precision(.fractionLength(1)))) 毫秒，高 \(Int(page.height))")
        XCTAssertLessThan(spent[30], 16)
        XCTAssertEqual(page.sheet.frame.height, page.height, accuracy: 1)
    }
}
