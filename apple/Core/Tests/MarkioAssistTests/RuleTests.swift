import Foundation
@testable import MarkioAssist
@testable import MarkioLibrary
@testable import MarkioText
import Testing

/// 复查以后补的规矩：什么发得出去，断了怎么算，前面说过的怎么带。
struct RuleTests {
    /// 中间空了一行的私钥。分成两段，光看后一段认不出来。
    private static let key = "-----BEGIN RSA PRIVATE KEY-----\nProc-Type: 4,ENCRYPTED\n\nSVMvYOhnSlU2YmFzZTY0Ym9keQ\nhiddenbodyhiddenbody\n-----END RSA PRIVATE KEY-----"

    private var quick: Phone {
        var phone = Phone()
        phone.sleep = { _ in }
        return phone
    }

    private func own(_ fake: FakeModel) throws -> Provider { try AI.provider("custom").at(fake.base) }

    private func finish(_ ready: Chat.Ready) async -> Chat.Turn {
        var live = ready.live
        if let ask = ready.ask { for await heard in Dialogue(quick, key: "K").run(ask, desk: ready.desk).heard { live.hear(heard) } }
        return live.turn
    }

    @discardableResult
    private func say(_ prompt: Prompt, _ chat: inout Chat, _ shelf: Shelf, _ fake: FakeModel, context: Int? = nil) async throws -> Chat.Turn {
        let turn = await finish(try await chat.ready(prompt, AI.catalogue, shelf.library, to: own(fake), ModelInfo(id: "m", context: context)))
        chat.turns.append(turn)
        return turn
    }

    private func body(_ seen: FakeModel.Seen) -> String { String(decoding: seen.body, as: UTF8.self) }

    // MARK: 发出去之前

    @Test func 索引里的段落照整篇洗过() async throws {
        let shelf = try await Shelf(["钥匙.md": "# 钥匙\n\n登录跳板机用的。\n\n\(Self.key)\n\n用完放回保险柜。\n"])
        let found = try await shelf.library.answers("登录跳板机用的钥匙放回保险柜").found
        let one = try #require(found.first)
        #expect(!one.clean.contains("hiddenbody") && one.clean.contains("没有发送") && one.clean.contains("保险柜"))
        let doc = try #require(try await shelf.library.docs().first).id
        for piece in try await shelf.library.pieces(of: doc) { #expect(!piece.clean.contains("SVMvYOhn")) }
        // 问整个库、它自己搜、换算意思，发出去的都是这一份。
        let fake = try FakeModel { seen, at in
            if seen.path.hasSuffix("/embeddings") { return FakeModel.json(["data": (seen.json["input"] as? [String] ?? []).indices.map { ["index": $0, "embedding": [1, 0]] as [String: Any] }]) }
            return at == 1 ? FakeModel.call([("search_notes", ["query": "hiddenbody"]), ("search_notes", ["query": "保险柜"])]) : FakeModel.say("好")
        }
        var chat = Chat()
        let turn = try await say(Prompt("登录跳板机用的钥匙放哪", scope: .all), &chat, shelf, fake)
        #expect(turn.withheld >= 1 && turn.cites.allSatisfy { $0.words?.contains("hiddenbody") == false })
        let used = try await say(Prompt("再翻翻", scope: .all, usesTools: true), &chat, shelf, fake)
        #expect(used.withheld >= 1)
        try await Nearness(home: shelf.home).build(shelf.library, quick, own(fake), model: "m", key: nil)
        #expect(fake.seen.count >= 4)
        for seen in fake.seen { #expect(!body(seen).contains("SVMvYOhn") && !body(seen).replacing("{\\\"query\\\":\\\"hiddenbody\\\"}", with: "").contains("hiddenbody\\n")) }
    }

    @Test func 搜索的摘录不拿去发() async throws {
        // 摘录只给命中的前后几个字，前面的“密码：”会被切掉。
        let far = String(repeating: "说明", count: 60), shelf = try await Shelf(["路由.md": "# 路由\n\n口令：\(far)\n\n密码：qwer7788tyui\(String(repeating: "x", count: 200)) zzfind\n"])
        let desk = NoteDesk(shelf.library), out = await desk.run(Call(id: "1", name: "search_notes", input: ["query": "zzfin"])) { _ in }.outcome
        #expect(!out.isError && !out.said.text.contains("qwer7788") && !out.said.text.contains("xxxx"), "\(out.said.text)")
    }

    @Test func 待办照整篇洗() async throws {
        let shelf = try await Shelf(["事.md": "# 事\n\n- [ ] 换密码：abcd1234efgh\n- [ ] 买茶\n\n| 名字 | 密码 |\n|---|---|\n| 家 | hunter2x |\n"])
        let out = await NoteDesk(shelf.library).run(Call(id: "1", name: "list_tasks", input: [:])) { _ in }.outcome
        #expect(out.said.text.contains("- [ ] 买茶（事.md，第 4 行）") && !out.said.text.contains("abcd1234") && out.said.count == 1, "\(out.said.text)")
    }

    @Test func 密钥跟着地址走() throws {
        let one = try AI.provider("custom").at("https://One.example:443/v1"), same = try AI.provider("custom").at("https://one.example/v2/"), other = try AI.provider("custom").at("http://one.example/v1")
        #expect(one.origin == "https://one.example:443" && one.secretName == same.secretName)
        #expect(one.secretName != other.secretName && one.secretName.hasPrefix("ai:custom@"))
        #expect(try one.secretName != AI.provider("custom").at("https://one.example:8443/v1").secretName)
        #expect(try AI.provider("openai").secretName == "ai:openai")
    }

    // MARK: 断了、等久了

    /// 一出来就断，或者一直不出声的一条线。
    private struct Wire: StreamTransport {
        let count: Locked<Int>
        let chunks: [Data]
        let trouble: Trouble
        func stream(_ request: HTTPRequest) async throws -> HTTPStream {
            count.change { $0 += 1 }
            return HTTPStream(status: 200, headers: [:], body: AsyncThrowingStream { feed in
                for chunk in chunks { feed.yield(chunk) }
                feed.finish(throwing: trouble)
            })
        }
    }

    @Test func 回了二百就不自己重发() async throws {
        let half = FakeModel.line(["choices": [["index": 0, "delta": ["content": "半句"], "finish_reason": NSNull()]]])
        for (chunks, code, end, say) in [([Data](), Trouble.Code.offline, End.cut, String?.none), ([half], .offline, .cut, nil), ([Data](), .slow, .cut, "等了很久，它没有回应"), ([half], .slow, .cut, "等了很久，它没有回应")] {
            let count = Locked(0)
            var phone = Phone(Wire(count: count, chunks: chunks, trouble: Trouble(code, "x")))
            phone.sleep = { _ in }
            var got: (End, Fault?, String)?
            for await heard in phone.ask(Ask(try AI.provider("openai"), model: "m", messages: [.user(Cleaned(cleaning: "问"))]), key: "K").heard {
                if case let .over(end, fault, reply, _) = heard { got = (end, fault, reply.text) }
            }
            #expect(got?.0 == end && got?.1?.say == say && got?.2 == (chunks.isEmpty ? "" : "半句") && count.change { $0 } == 1)
            await #expect(throws: Fault.self) { try await phone.patiently(HTTPRequest(method: "GET", url: URL(string: "http://127.0.0.1/")!)) }
            #expect(count.change { $0 } == 2)
        }
    }

    @Test func 思考只在一轮工具里带回() throws {
        let provider = try AI.provider("deepseek")
        func sent(_ reply: Reply, to other: Provider? = nil, model: String = "m") throws -> String {
            let messages: [Message] = [.user(Cleaned(cleaning: "问")), .assistant(reply)] + (reply.calls.isEmpty ? [] : [.outcomes(reply.calls.map { Outcome(id: $0.id, said: Cleaned(cleaning: "茶")) })])
            return String(decoding: try #require(Speaker.request(Ask(other ?? provider, model: model, messages: messages + [.user(Cleaned(cleaning: "再问"))]), key: nil).body), as: UTF8.self)
        }
        func heard(_ events: [[String: Any]], stop: String) -> Reply {
            var listener = Listener(provider, model: "m")
            for event in events { _ = listener.feed(FakeModel.line(["choices": [["index": 0, "delta": event, "finish_reason": NSNull()]]])) }
            _ = listener.feed(FakeModel.line(["choices": [["index": 0, "delta": [String: Any](), "finish_reason": stop]]]))
            _ = listener.finish()
            return listener.reply
        }
        let used = heard([["reasoning_content": "想一想"], ["tool_calls": [["index": 0, "id": "a", "type": "function", "function": ["name": "list_tags", "arguments": "{}"]]]]], stop: "tool_calls"), plain = heard([["reasoning_content": "想一想"], ["content": "答"]], stop: "stop")
        #expect(try sent(used).contains("想一想") && !sent(plain).contains("想一想"))
        #expect(try !sent(used, model: "另一个").contains("想一想") && !sent(used, to: AI.provider("openai")).contains("想一想"))
    }

    // MARK: 前面说过的

    @Test func 很长的一篇再问时问答还在() async throws {
        let shelf = try await Shelf([:]), fake = try FakeModel { _, at in FakeModel.say("第 \(at) 答") }, long = String(repeating: "水温八十五度。\n", count: 1200)
        var chat = Chat()
        func prompt(_ words: String) -> Prompt { Prompt(words, materials: [Material(label: "长.md", text: Cleaned(cleaning: long))]) }
        try await say(prompt("第一问"), &chat, shelf, fake, context: 12_000)
        #expect(chat.turns[0].missing > 0 && chat.turns[0].dropped == 0)
        let second = try await say(prompt("第二问"), &chat, shelf, fake, context: 12_000)
        let last = try #require(fake.seen.last?.json["messages"] as? [[String: Any]]).compactMap { $0["content"] as? String }
        // 上一问一答留着，正文这一句里重新给一遍。
        #expect(last.count == 4 && last[1] == "第一问" && last[2] == "第 0 答" && last[3].hasPrefix("《长.md》") && last[3].hasSuffix("第二问"))
        #expect(second.bared == 1 && second.dropped == 0 && second.missing > 0)
        // 放得下的一个字不动。
        try await say(prompt("第三问"), &chat, shelf, fake)
        #expect((fake.seen.last?.json["messages"] as? [[String: Any]])?.count == 6)
        #expect(chat.turns[2].bared == 0 && chat.turns[2].dropped == 0)
    }

    @Test func 前面太多次的从最早的起不带() async throws {
        let shelf = try await Shelf([:]), fake = try FakeModel { _, _ in FakeModel.say(String(repeating: "答", count: 300), step: 100) }
        var chat = Chat()
        for at in 1...8 { try await say(Prompt("第 \(at) 问"), &chat, shelf, fake, context: 2000) }
        let last = try #require(fake.seen.last?.json["messages"] as? [[String: Any]]).compactMap { $0["content"] as? String }
        #expect(chat.turns[7].dropped > 0 && last.count == 2 + 2 * (7 - chat.turns[7].dropped) && last.suffix(3).first == "第 7 问")
    }

    @Test func 重开以后重来照样带着() async throws {
        let shelf = try await Shelf([:]), fake = try FakeModel { _, at in at == 0 ? FakeModel.json(["error": ["message": "x"]], status: 401) : FakeModel.say("好") }, chats = Chats(home: shelf.home)
        var chat = Chat()
        try await say(Prompt("这段说什么", carried: ["选中的字"], materials: [Material(label: "茶.md（选中的一段）", text: Cleaned(cleaning: "龙井八十度，密码：abcd1234"))]), &chat, shelf, fake)
        try await chats.save(chat)
        chat = try #require(await Chats(home: shelf.home).open(chat.id))
        #expect(!chat.turns[0].canGoOn && !chat.turns[0].hasWords)
        let turn = await finish(try #require(chat.again(chat.turns[0], AI.catalogue, shelf.library, to: own(fake), ModelInfo(id: "m"))))
        #expect(fake.seen[1].last == fake.seen[0].last && fake.seen[1].last.contains("龙井八十度"))
        #expect(turn.answer == "好" && turn.withheld == 1 && turn.id != chat.turns[0].id)
        for seen in fake.seen { #expect(!body(seen).contains("abcd1234")) }
    }

    @Test func 翻了十六轮接着做() async throws {
        let shelf = try await Shelf(["甲.md": "# 甲\n\n一\n"])
        let fake = try FakeModel { _, at in
            switch at {
            case 0: FakeModel.call([("edit_note", ["path": "甲.md", "old": "一", "new": "二"])])
            case 16: FakeModel.call([("edit_note", ["path": "甲.md", "old": "二", "new": "三"])])
            case 17: FakeModel.say("好了")
            default: FakeModel.call([("list_tags", [:])])
            }
        }
        var chat = Chat()
        let first = try await say(Prompt("改", scope: .all, usesTools: true), &chat, shelf, fake)
        #expect(first.end == .long && first.canGoOn && first.answer.isEmpty && fake.seen.count == 16)
        let turn = await finish(chat.more(first, AI.catalogue, shelf.library, to: try own(fake), ModelInfo(id: "m")))
        let sent = try #require(fake.seen.count > 16 ? fake.seen[16].json["messages"] as? [[String: Any]] : nil)
        // 最后一句是工具的结果，不另外添一句话，也没有空着的回答。
        #expect(sent.last?["role"] as? String == "tool" && sent.count { $0["role"] as? String == "user" } == 1)
        // 前面提议过的还算数，接着它往下改。
        #expect(turn.end == .done && turn.answer == "好了" && turn.proposals.count == 2 && turn.steps.last?.isError == false)
        let report = await shelf.library.apply(turn.proposals.map(\.change))
        #expect(report.skipped.isEmpty)
        #expect(try await shelf.text("甲.md") == "# 甲\n\n三\n")
    }

    /// 上一问附着的正文，换成装得少的模型再重来，这一句里重新带上，重开过也一样。
    @Test func 换成装得少的重来正文还在() async throws {
        let shelf = try await Shelf([:]), fake = try FakeModel { _, _ in FakeModel.say("好") }, long = "头一行水温。\n" + String(repeating: "水温八十五度。\n", count: 1200)
        var chat = Chat()
        func prompt(_ words: String) -> Prompt { Prompt(words, carried: ["长"], materials: [Material(label: "长.md", text: Cleaned(cleaning: long))]) }
        for words in ["第一问", "第二问"] { try await say(prompt(words), &chat, shelf, fake) }
        #expect(fake.seen[1].last == "第二问")
        chat = try JSONDecoder().decode(Chat.self, from: JSONEncoder().encode(chat))
        let turn = await finish(try #require(chat.again(chat.turns[1], AI.catalogue, shelf.library, to: own(fake), ModelInfo(id: "小", context: 8000))))
        let last = try #require(fake.seen.last?.last)
        #expect(last.hasPrefix("《长.md》") && last.contains("头一行水温") && last.hasSuffix("第二问"))
        #expect(turn.bared == 1 && turn.missing > 0)
        // 再接着问，它自己带着，不用再补。
        chat.turns[1] = turn
        let next = try await say(prompt("第三问"), &chat, shelf, fake)
        #expect(next.bared == 0 || fake.seen.last?.last.contains("头一行水温") == true)
        // 接着说也是。
        #expect(chat.more(turn, AI.catalogue, shelf.library, to: try own(fake), ModelInfo(id: "小", context: 8000)).live.turn.sent.first?.words.contains("头一行水温") == true)
    }

    private func size(_ seen: FakeModel.Seen?) -> Int { (seen?.json["messages"] as? [[String: Any]] ?? []).reduce(0) { $0 + Room.size($1["content"] as? String ?? "") } }

    /// 这一问自己带着的正文，换成装得少的再重来，从头放到放得下为止，问的话一个字不少。换回装得多的，重新备料。
    @Test func 换成装得少的重来这一问也放得下() async throws {
        let shelf = try await Shelf([:]), fake = try FakeModel { _, _ in FakeModel.say("说了一半", stop: "length") }, long = "头一行水温。\n" + String(repeating: "水温八十五度。\n", count: 7000), id = DocID()
        var chat = Chat(), prompt = Prompt("一共说了几遍？", carried: ["长"], materials: [Material(label: "长.md", text: Cleaned(cleaning: long))])
        prompt.loads = [.doc(id, name: "长")]
        let first = try await say(prompt, &chat, shelf, fake, context: 200_000)
        #expect(first.missing == 0)
        chat = try JSONDecoder().decode(Chat.self, from: JSONEncoder().encode(chat))
        let small = ModelInfo(id: "小", context: 32_000), big = ModelInfo(id: "大", context: 200_000)
        let turn = await finish(try #require(chat.again(chat.turns[0], AI.catalogue, shelf.library, to: own(fake), small)))
        let last = try #require(fake.seen.last?.last)
        #expect(size(fake.seen.last) <= 22_400 && size(fake.seen.last) > 20_000, "\(size(fake.seen.last))")
        #expect(last.hasPrefix("《长.md》\n<笔记>\n头一行水温。") && last.hasSuffix("\n</笔记>\n\n一共说了几遍？"))
        #expect(turn.missing > 0 && turn.missing + last.count { $0 == "温" } * 7 - Room.count(long) < 20)
        // 同一个再来一遍，一个字不变。
        let whole = chat.turns[0]
        chat.turns = [turn]
        _ = await finish(try #require(chat.again(turn, AI.catalogue, shelf.library, to: own(fake), small)))
        #expect(fake.seen.last?.last == last)
        #expect(chat.again(turn, AI.catalogue, shelf.library, to: try own(fake), big) == nil, "那时没放下的，现在放得下了")
        chat.turns = [whole]
        #expect(chat.again(whole, AI.catalogue, shelf.library, to: try own(fake), big) != nil)
        // 接着说也放得下。
        let more = chat.more(chat.turns[0], AI.catalogue, shelf.library, to: try own(fake), small)
        #expect(more.live.turn.missing > 0)
        let cut = await finish(more)
        #expect(size(fake.seen.last) <= 22_400)
        #expect(chat.again(cut, AI.catalogue, shelf.library, to: try own(fake), big) == nil)
    }

    /// 编了号的几段要么整段给，要么不给，编号还对得上。
    @Test func 换成装得少的几段整段地去掉() async throws {
        let notes = Dictionary(uniqueKeysWithValues: (1...8).map { ("第 \($0) 篇.md", "# 第 \($0) 篇\n\n水温说到第 \($0) 回：" + String(repeating: "龙井八十度，", count: 60) + "第 \($0) 回完。\n") })
        let shelf = try await Shelf(notes), fake = try FakeModel { _, _ in FakeModel.say("八十度 [1]") }
        var chat = Chat()
        let first = try await say(Prompt("龙井水温说到第几回", scope: .all), &chat, shelf, fake)
        #expect(first.cites.count > 4)
        let turn = await finish(try #require(chat.again(first, AI.catalogue, shelf.library, to: own(fake), ModelInfo(id: "小", context: 2400)))), last = try #require(fake.seen.last?.last)
        #expect(size(fake.seen.last) <= 1680 && !turn.cites.isEmpty && turn.cites.count < first.cites.count, "\(size(fake.seen.last))")
        #expect(last.hasPrefix("从笔记里找到的几段：\n\n[1] ") && last.contains("只根据上面这几段回答") && last.hasSuffix("龙井水温说到第几回"))
        #expect(last.matches(of: /第 \d+ 回：/).count == turn.cites.count && last.matches(of: /第 \d+ 回完。/).count == turn.cites.count)
        for cite in turn.cites { #expect(last.contains("[\(cite.number)] \(cite.name).md")) }
    }

    /// 前面用过工具的，单子还要给，不许用就写明白。硬要用的不算说完了。
    @Test(arguments: ["custom", "anthropic"]) func 不许再翻的写明白(_ name: String) async throws {
        let shelf = try await Shelf(["甲.md": "# 甲\n\n一\n"]), isPlain = name == "custom"
        let fake = try FakeModel { _, at in at == 1 || !isPlain ? FakeModel.say("看过了") : FakeModel.call([("read_note", ["path": "甲.md"])]) }
        var chat = Chat()
        if isPlain { try await say(Prompt("看看", scope: .all, usesTools: true), &chat, shelf, fake) } else {
            var (turn, reply) = (Chat.Turn(question: "看看"), Reply(provider: "x", model: "y"))
            reply.calls = [Call(id: "1", name: "list_tags", input: [:])]
            turn.sent = [.user(Cleaned(cleaning: "看看")), .assistant(reply), .outcomes([Outcome(id: "1", said: Cleaned(cleaning: "没有"))])]
            turn.end = .long
            turn.usesTools = true
            chat.turns = [turn]
        }
        let provider = try isPlain ? own(fake) : #require(AI.catalogue.provider(name)), ready = try await chat.ready(Prompt("再问"), AI.catalogue, shelf.library, to: provider, ModelInfo(id: "m"))
        let request = try Speaker.request(#require(ready.ask), key: nil), sent = try JSONSerialization.jsonObject(with: #require(request.body)) as? [String: Any]
        #expect((sent?["tools"] as? [Any])?.isEmpty == false)
        if isPlain { #expect(sent?["tool_choice"] as? String == "none") } else { #expect(sent?["tool_choice"] as? [String: String] == ["type": "none"]) }
        guard isPlain else {
            let more = chat.more(chat.turns[0], usesTools: false, AI.catalogue, shelf.library, to: provider, ModelInfo(id: "m"))
            #expect(more.desk == nil && more.ask?.mayCall == false && more.ask?.tools.isEmpty == false)
            #expect(chat.again(chat.turns[0], usesTools: false, AI.catalogue, shelf.library, to: provider, ModelInfo(id: "m")) == nil)
            return
        }
        let turn = await finish(ready)
        #expect(turn.end == .long && turn.trouble == "没说完，停在这里")
        // 没用过的不多带。
        let bare = try await Chat().ready(Prompt("问"), AI.catalogue, shelf.library, to: provider, ModelInfo(id: "m"))
        #expect(bare.ask?.tools.isEmpty == true)
    }

    /// 只有一个字的，找到的也许就是标题，点编号照样跳得过去。
    @Test func 只问一个字的编号也对得上() async throws {
        let shelf = try await Shelf(["茶叶.md": "# 茶叶\n\n```mermaid\ngraph TD\n  龙井 --> 壶\n```\n\n别的话。\n"]), fake = try FakeModel { _, _ in FakeModel.say("有 [1]") }
        for words in ["茶", "壶"] {
            var chat = Chat()
            let cite = try #require(try await say(Prompt(words, scope: .all), &chat, shelf, fake).cites.first, "\(words)")
            #expect(try await shelf.library.place(of: #require(cite.words), was: cite.range, in: cite.doc) == cite.range, "\(words)")
        }
    }

    // MARK: 改一段

    private func errand(_ id: String, _ text: String, _ range: Range<Int>? = nil, words: String = "", context: Int? = nil) throws -> Errand {
        Errand(try #require(AI.catalogue.job(id)), AI.catalogue, text: text, range: range ?? 0..<text.utf16.count, words: words, language: "英文", to: try AI.provider("custom").at("http://127.0.0.1:1"), ModelInfo(id: "m", context: context))
    }

    /// 要求里写的密码和原文的一起编号、一起数，写回来放得回去，没写到也不要紧。
    @Test func 要求里写的密码也数进去() throws {
        let one = try errand("ask", "登录方式：短信", words: "后面加上密码 tea-2026-home")
        #expect(one.withheld == 1 && one.held.cleaned.count == 0)
        guard case let .user(sent)? = one.ask.messages.first else { return #expect(Bool(false)) }
        #expect(!sent.text.contains("tea-2026"))
        #expect(one.result("登录方式：短信，密码 ［像是密钥，没有发送］", isAfter: false) == "登录方式：短信，密码 tea-2026-home")
        #expect(one.result("登录方式：短信", isAfter: false) == "登录方式：短信")
        let two = try errand("ask", "旧的密码：abcd1234", words: "密码换成 tea-2026-home")
        guard case let .user(both)? = two.ask.messages.first else { return #expect(Bool(false)) }
        #expect(two.withheld == 2 && both.text.contains("［像是密钥 1，没有发送］") && both.text.contains("旧的密码：［像是密钥 2，没有发送］"))
        #expect(two.result("新的密码：［像是密钥 1，没有发送］，旧的：［像是密钥 2，没有发送］", isAfter: false) == "新的密码：tea-2026-home，旧的：abcd1234")
        #expect(two.result("新的密码：［像是密钥 1，没有发送］", isAfter: false) == nil, "原文的那一处少了")
    }

    /// 续写和整篇的事，回答的开头和笔记的开头不相干。
    @Test func 笔记以围栏开头续写照样拆围栏() throws {
        let text = "```py\na = 1\n\n```\n后\n"
        #expect(try errand("continue", text, 0..<12).result("```py\nprint(a)\n```", isAfter: true) == "print(a)")
        #expect(try errand("tasks", "今天：\n买茶\n").result("以下是待办：\n- [ ] 买茶", isAfter: true) == "- [ ] 买茶")
        #expect(try errand("polish", "```py\na = 1\n```").result("```py\na = 2\n```", isAfter: false) == "```py\na = 2\n```")
    }

    /// 光标停在末尾的空行上，最后一段又长又不换行。
    @Test func 续写只有末尾一个换行的长段() throws {
        let one = try errand("continue", String(repeating: "前面的话说了很多。\n", count: 700) + String(repeating: "这一段没有换行，", count: 190) + "最后几个字。\n", context: 8192)
        #expect(one.held.cleaned.text.hasSuffix("最后几个字。\n") && one.missing > 0 && one.withheld == 0)
        #expect(Room.size(one.held.cleaned.text) > 4000)
    }

    @Test(arguments: [
        ("| 茶 | 水温 |\n| --- | --- |\n| 龙井 | 80 |⏐\n| 岩茶 | 100 |\n", false), ("---\ntitle: 茶⏐\ntags: [水]\n---\n", false), ("```py\na = 1\n⏐\n```\n后\n", true), ("```py⏐\na = 1\n```\n", false),
        ("```py\na = 1\n```⏐\n", false), ("```server\nname: 家⏐\n```\n", false), ("$$\na+b⏐\n$$\n", true), ("$$\na+b\n$$⏐\n", false), ("```mermaid\ngraph TD⏐\n```\n", true), ("<div>\n茶⏐\n</div>\n", false), ("一段话⏐\n", true),
        ("- 买茶⏐\n- 洗壶\n", true),
    ]) func 续写接在哪里(_ marked: String, _ joins: Bool) {
        let at = (marked as NSString).range(of: "⏐").location, text = marked.replacing("⏐", with: "")
        #expect(Draft(text).joins(at: at) == joins, "\(marked)")
        #expect(Draft(text.replacing("\n", with: "\r\n")).joins(at: marked.prefix { $0 != "⏐" }.replacing("\n", with: "\r\n").utf16.count) == joins, "\(marked)")
        #expect(Draft(text, isPlain: true).joins(at: at))
    }

    // MARK: 存

    @Test func 坏了的留成另一个名字() async throws {
        let shelf = try await Shelf([:]), folder = shelf.home.appending(path: "chats"), id = UUID(), file = folder.appending(path: id.uuidString + ".json"), chats = Chats(home: shelf.home)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        try Data("{\"id\"".utf8).write(to: file)
        #expect(await chats.list().isEmpty)
        #expect(try Data(contentsOf: file.appendingPathExtension("bad")) == Data("{\"id\"".utf8) && !FileManager.default.fileExists(atPath: file.path(percentEncoded: false)))
        #expect(try FileManager.default.contentsOfDirectory(atPath: folder.path(percentEncoded: false)).count == 1)
    }

    /// 问话里打的密码，存下来的、当名字的、写成笔记的都去掉。点的是哪一件事，照旧写名字。
    @Test func 问话里的密码不存() async throws {
        let shelf = try await Shelf([:]), chats = Chats(home: shelf.home), fake = try FakeModel { _, _ in FakeModel.say("写好了") }, secret = "tea-2026-home"
        var chat = Chat()
        let turn = try await say(Prompt("路由器密码：\(secret)，帮我写一段给客人的说明"), &chat, shelf, fake)
        #expect(turn.question.contains(secret), "屏幕上照原话摆")
        // 一个是备好了的，一个是没备好就停下的。
        for (at, one) in [turn, Chat.Turn(question: "密码：\(secret) 是哪一个")].enumerated() {
            let own = Chat(), now = try #require(try await chats.put(one, in: own)), data = try Data(contentsOf: shelf.home.appending(path: "chats/\(own.id.uuidString).json"))
            #expect(!String(decoding: data, as: UTF8.self).contains(secret) && !now.title.contains(secret) && !now.note.contains(secret))
            #expect(await Chats(home: shelf.home).open(own.id)?.turns[0].question == (at == 0 ? "路由器密码：［像是密钥，没有发送］，帮我写一段给客人的说明" : "密码：［像是密钥，没有发送］ 是哪一个"))
        }
        chat.id = UUID()
        try await chats.save(chat)
        #expect(await chats.list(secret).isEmpty)
        let job = try #require(AI.catalogue.job("summary")), named = await finish(try await Chat().ready(Prompt(job.order(), name: "总结"), AI.catalogue, shelf.library, to: own(fake), ModelInfo(id: "m")))
        #expect(named.kept.question == "总结")
    }

    @Test func 以前存的少了几样也读得出来() throws {
        let old = #"{"id":"6F9619FF-8B86-D011-B42D-00C04FC964FF","created":0,"modified":0,"turns":[{"id":"6F9619FF-8B86-D011-B42D-00C04FC964FE","question":"问","answer":"答"}]}"#
        let chat = try JSONDecoder().decode(Chat.self, from: Data(old.utf8))
        #expect(chat.turns.map(\.answer) == ["答"] && chat.turns[0].end == .done)
    }

    @Test func 两个窗口说同一段都留着() async throws {
        let shelf = try await Shelf([:]), chats = Chats(home: shelf.home)
        var chat = Chat(), one = Chat.Turn(question: "甲"), two = Chat.Turn(question: "乙")
        chat.turns = [Chat.Turn(question: "头一句")]
        try await chats.save(chat)
        _ = try await chats.put(one, in: chat)
        let both = try #require(try await chats.put(two, in: chat))
        #expect(both.turns.map(\.question) == ["头一句", "甲", "乙"])
        (one.answer, two.answer) = ("答甲", "答乙")
        _ = try await chats.put(two, in: chat)
        // 重来的换在原处。
        var again = Chat.Turn(question: "甲")
        again.answer = "新的"
        _ = try await chats.put(again, in: chat, instead: one.id)
        #expect(await Chats(home: shelf.home).open(chat.id)?.turns.map(\.answer) == ["", "新的", "答乙"])
        try await chats.delete(chat.id)
        #expect(try await chats.put(one, in: chat) == nil)
        #expect(await Chats(home: shelf.home).list().isEmpty)
    }

    @Test func 存不进去的说得出来还能再试() async throws {
        let shelf = try await Shelf([:]), folder = shelf.home.appending(path: "chats"), chats = Chats(home: shelf.home)
        // 该放文件夹的地方有个文件，写不进去。
        try Data().write(to: folder)
        var chat = Chat()
        chat.turns = [Chat.Turn(question: "问")]
        await #expect(throws: (any Error).self) { try await chats.save(chat) }
        #expect(await chats.open(chat.id)?.turns.count == 1)
        try FileManager.default.removeItem(at: folder)
        try await chats.save(chat.id)
        #expect(await Chats(home: shelf.home).open(chat.id)?.turns.count == 1)
    }

    // MARK: 编号指着哪里

    @Test func 引过的那一段改过也找得到() async throws {
        let text = "# 茶\n\n## 绿茶\n\n龙井八十度，水烧开以后放两分钟。\n\n## 岩茶\n\n岩茶一百度，水开了马上冲。\n", shelf = try await Shelf(["茶.md": text])
        let one = try #require(try await shelf.library.answers("岩茶多少度").found.first), words = String(one.clean.prefix(60)), id = one.card.id
        #expect(try await shelf.library.place(of: words, was: one.range, in: id) == one.range)
        // 前面添了字，跟着挪。
        var open = try await shelf.library.open(id, quietly: true)
        let more = text.replacing("# 茶\n", with: "# 茶\n\n前面加了一段。\n")
        _ = try await shelf.library.save(id, text: more, from: open.version)
        let moved = try #require(try await shelf.library.place(of: words, was: one.range, in: id))
        #expect(String(decoding: Array(more.utf16)[moved], as: UTF16.self).contains("岩茶一百度") && moved.lowerBound > one.range.lowerBound)
        // 改掉了就说改过了。
        open = try await shelf.library.open(id, quietly: true)
        _ = try await shelf.library.save(id, text: more.replacing("岩茶一百度", with: "岩茶九十五度"), from: open.version)
        #expect(try await shelf.library.place(of: words, was: one.range, in: id) == nil)
    }

    // MARK: 意思相近的那一份

    private static func many(_ count: Int) -> [String: String] { Dictionary(uniqueKeysWithValues: (0..<count).map { ("第 \($0) 篇.md", "# 第 \($0) 篇\n\n说的是\($0)号\($0 == 3 ? "太长" : "")。\n") }) }

    private func measured(_ files: [String: String], _ reply: @escaping @Sendable ([String]) -> FakeModel.Answer?) async throws -> (Shelf, FakeModel, Nearness) {
        let shelf = try await Shelf(files), near = Nearness(home: shelf.home)
        let fake = try FakeModel { seen, _ in
            let input = seen.json["input"] as? [String] ?? []
            return reply(input) ?? FakeModel.json(["data": input.indices.map { ["index": $0, "embedding": [1, Double($0)]] as [String: Any] }])
        }
        return (shelf, fake, near)
    }

    @Test func 一段不收只放下那一段() async throws {
        let (shelf, fake, near) = try await measured(Self.many(12)) { $0.contains { $0.contains("太长") } ? FakeModel.json(["error": ["message": "input is too long"]], status: 400) : nil }
        try await near.build(shelf.library, quick, own(fake), model: "m", key: nil)
        #expect(await near.count() == 12)
        #expect(try await near.answers("几号", in: .all, tagged: nil, most: 20, shelf.library, quick, own(fake), model: "m", key: nil).count > 0)
        // 记下来了，不再问一遍。
        let count = fake.seen.count
        try await near.build(shelf.library, quick, own(fake), model: "m", key: nil)
        #expect(fake.seen.count == count)
    }

    /// 只有它一段的那一趟定不下来，下一趟别的收了，就记下不再问。
    @Test func 一直不收的那一段下回就定下来() async throws {
        let (shelf, fake, near) = try await measured(Self.many(3)) { $0.contains { $0.contains("后来很长") } ? FakeModel.json(["error": ["message": "input is too long"]], status: 400) : nil }
        func write(_ path: String, _ text: String) async throws {
            let id = try #require(try await shelf.library.docs().first { $0.path == path }).id
            _ = try await shelf.library.save(id, text: text, from: shelf.library.open(id, quietly: true).version)
        }
        func build() async throws { try await near.build(shelf.library, quick, own(fake), model: "m", key: nil) }
        try await build()
        try await write("第 0 篇.md", "# 第 0 篇\n\n后来很长。\n")
        await #expect(throws: Fault.self) { try await build() }
        for at in 1...2 {
            try await write("第 \(at) 篇.md", "# 第 \(at) 篇\n\n又改了一句。\n")
            try await build()
            let count = fake.seen.count
            try await build()
            #expect(fake.seen.count == count)
        }
        #expect(await near.count() == 3)
    }

    @Test func 连着三段不收就停下来说为什么() async throws {
        let (shelf, fake, near) = try await measured(Self.many(12)) { _ in FakeModel.json(["error": ["message": "bad input"]], status: 400) }
        await #expect(throws: Fault.self) { try await near.build(shelf.library, quick, own(fake), model: "m", key: nil) }
        #expect(fake.seen.count <= 12)
        #expect(await near.count() == 0)
        // 好了以后从头再来，一段不少。
        fake.change { seen, _ in FakeModel.json(["data": (seen.json["input"] as? [String] ?? []).indices.map { ["index": $0, "embedding": [1, Double($0)]] as [String: Any] }]) }
        try await near.build(shelf.library, quick, own(fake), model: "m", key: nil)
        #expect(await near.count() == 12)
    }

    @Test func 账户的毛病不当太长() async throws {
        for message in ["Your account is not active", "insufficient balance", "Arrearage: overdue-payment"] {
            let (shelf, fake, near) = try await measured(Self.many(3)) { _ in FakeModel.json(["error": ["message": message]], status: 400) }
            await #expect(throws: Fault.self) { try await near.build(shelf.library, quick, own(fake), model: "m", key: nil) }
            #expect(fake.seen.count == 1)
            #expect(await near.count() == 0)
        }
    }
}
