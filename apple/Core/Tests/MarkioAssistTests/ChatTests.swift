import Foundation
@testable import MarkioAssist
@testable import MarkioLibrary
@testable import MarkioText
import Testing

/// 一份放在临时文件夹里的资料库。
final class Shelf: Sendable {
    let home = FileManager.default.temporaryDirectory.appending(path: "assist-\(UUID().uuidString)")
    let library: Library
    let place: Place.ID

    init(_ files: [String: String], also more: [String: String]? = nil) async throws {
        library = try Library(home: home.appending(path: "home"), files: home.appending(path: "files"), device: "测试", secrets: NoSecrets())
        place = try await library.addOwn(name: "随手记").id
        try await Self.put(files, library, place)
        if let more { try await Self.put(more, library, library.addOwn(name: "工作").id) }
    }

    private static func put(_ files: [String: String], _ library: Library, _ place: Place.ID) async throws {
        for (path, text) in files.sorted(by: { $0.key < $1.key }) { _ = try await library.create(in: place, folder: Paths.folder(path), name: Paths.stem(path), text: text) }
    }

    deinit { try? FileManager.default.removeItem(at: home) }

    func text(_ path: String) async throws -> String { try await library.open(#require(library.docs().first { $0.path == path }).id, quietly: true).text }
}

struct NoSecrets: SecretStore {
    func secret(for name: String) throws -> String? { nil }
    func set(_ secret: String?, for name: String) throws {}
}

struct ChatTests {
    private static let notes = [
        "茶/水温.md": "# 水温\n\n## 绿茶\n\n龙井八十度，水烧开以后放两分钟。\n\n## 岩茶\n\n岩茶一百度，水开了马上冲。\n",
        "茶/用坚果云同步.md": "# 用坚果云同步\n\n## 检查的次数\n\n免费版每 30 分钟最多请求 600 次，所以隔 15 分钟才检查一次。\n\n## 填哪个密码\n\n到坚果云网页版的安全选项里新建一个应用密码，把它填进来。\n",
        "会议/十二月复盘.md": "# 十二月复盘会议\n\n#工作\n\n先把部署手册写完，再定上线时间。小林负责，周三之前给初稿。\n\n- [ ] 写部署手册\n- [x] 约时间\n",
        "家里.md": "# 家里\n\n```server\nname: 家里\nhost: 10.0.0.2\npassword: s3cret\n```\n\n路由器在书房。\n",
    ]

    private func model(_ fake: FakeModel) throws -> (Provider, ModelInfo) { (try AI.provider("custom").at(fake.base), ModelInfo(id: "m")) }

    /// 跑完一句，对话里多一轮。
    @discardableResult
    private func say(_ prompt: Prompt, _ chat: inout Chat, _ shelf: Shelf, _ fake: FakeModel) async throws -> Chat.Turn {
        let (provider, model) = try model(fake), ready = try await chat.ready(prompt, AI.catalogue, shelf.library, to: provider, model)
        var live = ready.live
        if let ask = ready.ask {
            var phone = Phone()
            phone.sleep = { _ in }
            for await heard in Dialogue(phone, key: "K").run(ask, desk: ready.desk).heard { live.hear(heard) }
        }
        chat.turns.append(live.turn)
        return live.turn
    }

    // MARK: 索引里的打分

    /// 只带了一个文件夹，断了接着说，也还是只许在那里翻。
    @Test func 接着说也不出原来的范围() async throws {
        let shelf = try await Shelf(Self.notes), fake = try FakeModel { _, at in
            switch at {
            case 0: FakeModel.call([("read_note", ["path": "家里.md"])])
            case 1: FakeModel.say("说了一半", stop: "length")
            case 2: FakeModel.call([("read_note", ["path": "家里.md"]), ("read_note", ["path": "茶/水温.md"])])
            default: FakeModel.say("好")
            }
        }
        var chat = Chat()
        let first = try await say(Prompt("看看", scope: .folder("茶", in: shelf.place), usesTools: true), &chat, shelf, fake)
        #expect(first.end == .long)
        // 存过再读出来的也一样。
        chat = try JSONDecoder().decode(Chat.self, from: JSONEncoder().encode(chat))
        let (provider, model) = try model(fake), ready = chat.more(chat.turns[0], AI.catalogue, shelf.library, to: provider, model)
        var live = ready.live
        for await heard in Dialogue(Phone(), key: nil).run(try #require(ready.ask), desk: ready.desk).heard { live.hear(heard) }
        #expect(live.turn.end == .done)
        #expect(fake.seen.count == 4)
        for seen in fake.seen { #expect(!String(decoding: seen.body, as: UTF8.self).contains("路由器在书房")) }
        #expect(String(decoding: fake.seen[3].body, as: UTF8.self).contains("龙井八十度"))
    }

    /// 去掉的编号不留空格，别处的空格一个不动。一个字一个字来也一样。
    @Test(arguments: [
        ("八十度 [1]，编的 [7]。", "八十度 [1]，编的。"), ("编的 [7]", "编的"), ("编的 [7]\n再说", "编的\n再说"), ("one [7] two", "one two"), ("a [ ] b ", "a [ ] b "),
        ("- [ ] 买茶", "- [ ] 买茶"), ("a  b [1] c", "a  b [1] c"), ("`x [7] ` y", "`x [7] ` y"), ("见 [7](a.md) ", "见 [7](a.md) "), ("半截 [1", "半截 [1"), ("空 ", "空 "), ("甲[7]乙", "甲乙"),
    ])
    func 去掉的编号不留空格(text: String, want: String) {
        for step in [1, 3, 100] {
            var (numbers, out, rest) = (Numbers([1, 2]), "", text[...])
            while !rest.isEmpty {
                out += numbers.feed(String(rest.prefix(step)))
                rest = rest.dropFirst(step)
            }
            #expect(out + numbers.finish() == want)
        }
    }

    @Test func 离开对话的编号写成双链() {
        let cites = [("水温", 1), ("红茶 [旧]", 2)].map { name, number in
            Cite(number: number, doc: DocID(), name: name, section: "", range: 0..<1)
        }
        #expect(Chat.linked("八十度 [1]，代码 `a[1]` 不动，[1](u) 也不动。[2][9]", cites) == "八十度 [[水温]]，代码 `a[1]` 不动，[1](u) 也不动。（红茶 [旧]）")
    }

    @Test func 索引里算的和摊开来算的一样() async throws {
        let shelf = try await Shelf(Self.notes)
        let texts = try await shelf.library.docs().asyncMap { card in (card, try await shelf.library.open(card.id, quietly: true).text) }
        let passages = texts.flatMap { card, text in Reading(Data(text.utf8)).passages(title: card.name).map { (card, $0) } }
        for question in ["坚果云多久检查一次", "龙井多少度", "谁负责部署手册", "填什么密码", "支持指纹解锁吗", "15 分钟", "怎么", "路由器在哪里", "s3cret"] {
            let want = Brute(passages.map(\.1.about)).find(question, most: 12).map { (passages[$0.at].0.path, passages[$0.at].1.range, $0.score, $0.cover) }
            let got = try await shelf.library.answers(question).found
            #expect(got.count == want.count, "\(question)")
            for (one, other) in zip(got.sorted { ($1.score, $0.id) < ($0.score, $1.id) }, want.sorted { $0.2 > $1.2 }) {
                #expect(abs(one.score - other.2) < 1e-9 && abs(one.cover - other.3) < 1e-9, "\(question)")
            }
        }
        let (match, found) = try await shelf.library.answers("坚果云多久检查一次")
        #expect(match == .clear && found.first?.section == "检查的次数" && found.first?.card.path == "茶/用坚果云同步.md")
        #expect(found[0].quote(for: "坚果云多久检查一次").parts.contains { $0.isHit && $0.text.contains("检查") })
        // 账号块里的字找不出来。
        #expect(try await shelf.library.answers("10.0.0.2 s3cret").found.isEmpty)
        #expect(try await shelf.library.answers("坚果云多久检查一次", in: .folder("会议", in: shelf.place)).found.isEmpty)
    }

    // MARK: 问

    @Test func 带着这一篇问只发一次() async throws {
        let shelf = try await Shelf(Self.notes), fake = try FakeModel { _, _ in FakeModel.say("八十度。") }
        var chat = Chat()
        let one = Material(label: "茶/水温.md", text: Cleaned(cleaning: Self.notes["茶/水温.md"]!))
        try await say(Prompt("龙井多少度", carried: ["水温"], materials: [one]), &chat, shelf, fake)
        try await say(Prompt("岩茶呢", carried: ["水温"], materials: [one]), &chat, shelf, fake)
        let last = try #require(fake.seen.last?.json["messages"] as? [[String: Any]])
        #expect(last.map { $0["role"] as? String } == ["system", "user", "assistant", "user"])
        #expect((last[1]["content"] as? String)?.contains("龙井八十度") == true)
        #expect(last[3]["content"] as? String == "岩茶呢")
        #expect(chat.usage == Usage(read: 240, wrote: 68) && chat.title == "龙井多少度")
    }

    @Test func 账号块和密钥发不出去() async throws {
        let shelf = try await Shelf(Self.notes), fake = try FakeModel { _, _ in FakeModel.say("好") }
        var chat = Chat()
        let text = Self.notes["家里.md"]!
        let turn = try await say(Prompt("路由器在哪，密码：abcd1234", materials: [Material(label: "家里.md", text: Cleaned(cleaning: text))]), &chat, shelf, fake)
        let sent = String(decoding: try #require(fake.seen.first).body, as: UTF8.self)
        #expect(!sent.contains("s3cret") && !sent.contains("10.0.0.2") && !sent.contains("abcd1234"))
        #expect(turn.withheld == 2)
    }

    @Test func 问整个库照编号答对不上的去掉() async throws {
        let shelf = try await Shelf(Self.notes), fake = try FakeModel { _, _ in FakeModel.say("隔 15 分钟检查一次 [1]，别的不知道 [9]。看代码 `a[0]`。[1, 2]", step: 1) }
        var chat = Chat()
        let turn = try await say(Prompt("坚果云多久检查一次", carried: ["整个库"], scope: .all), &chat, shelf, fake)
        #expect(fake.seen[0].last.contains("[1] 茶/用坚果云同步.md · 检查的次数"))
        #expect(turn.cites.first?.name == "用坚果云同步" && turn.cites.count >= 2)
        #expect(turn.answer == "隔 15 分钟检查一次 [1]，别的不知道。看代码 `a[0]`。[1][2]")
        let text = try await shelf.text("茶/用坚果云同步.md"), range = turn.cites[0].range
        #expect(String(decoding: Array(text.utf16)[range], as: UTF16.self).contains("隔 15 分钟"))
        // 接着问，编号往后接。
        let next = try await say(Prompt("应用密码在哪里新建", scope: .all), &chat, shelf, fake)
        #expect(next.cites.first?.number == turn.cites.count + 1)
        #expect(chat.note.contains("> 坚果云多久检查一次") && chat.note.contains("[[用坚果云同步]]"))
    }

    @Test func 一段都没找到就不发() async throws {
        let shelf = try await Shelf(Self.notes), fake = try FakeModel { _, _ in FakeModel.say("编的") }
        var chat = Chat()
        let turn = try await say(Prompt("支持指纹解锁吗", scope: .all), &chat, shelf, fake)
        #expect(fake.seen.isEmpty && turn.answer == "笔记里没有写过这个。")
        // 没发过的，后面也不带着。
        try await say(Prompt("坚果云多久检查一次", scope: .all), &chat, shelf, fake)
        #expect((fake.seen[0].json["messages"] as? [Any])?.count == 2)
    }

    @Test func 太长说出来有多少字没给它看() async throws {
        let shelf = try await Shelf([:]), fake = try FakeModel { _, _ in FakeModel.say("好") }
        var chat = Chat()
        let long = String(repeating: "水温八十五度。\n", count: 12_000)
        let turn = try await say(Prompt("总结", materials: [Material(label: "长", text: Cleaned(cleaning: long))]), &chat, shelf, fake)
        let sent = fake.seen[0].last
        #expect(turn.missing > 0 && Room.count(long) - turn.missing == sent.count { $0 == "温" } * 7)
    }

    @Test func 没成的不留着再问还是干净的() async throws {
        let shelf = try await Shelf([:]), fake = try FakeModel { _, at in at == 0 ? FakeModel.json(["error": ["message": "x"]], status: 401) : FakeModel.say("好") }
        var chat = Chat()
        let turn = try await say(Prompt("你好"), &chat, shelf, fake)
        #expect(turn.end == .failed && turn.trouble == "密钥不对，或者没有权限")
        try await say(Prompt("在吗"), &chat, shelf, fake)
        #expect((fake.seen[1].json["messages"] as? [[String: Any]])?.compactMap { $0["role"] as? String } == ["system", "user"])
    }

    // MARK: 存

    @Test func 存下来再读回来() async throws {
        let shelf = try await Shelf(Self.notes), fake = try FakeModel { _, _ in FakeModel.say("好，见 [1]", thinking: "想想") }, chats = Chats(home: shelf.home)
        try await chats.save(Chat())
        #expect(await chats.list().isEmpty)
        var chat = Chat()
        try await say(Prompt("坚果云多久检查一次", scope: .all), &chat, shelf, fake)
        try await chats.save(chat)
        let again = Chats(home: shelf.home), read = try #require(await again.open(chat.id))
        #expect(read.turns == chat.turns && read.turns[0].thinking == "想想")
        try await again.rename(chat.id, to: " 同步的事 ")
        #expect(await again.list().map(\.title) == ["同步的事"])
        #expect(await again.list("检查一次").count == 1)
        #expect(await again.list("没有的").isEmpty)
        try await again.delete(chat.id)
        #expect(await Chats(home: shelf.home).list().isEmpty)
        // 坏了的那一个不挡着别的。
        try Data("{".utf8).write(to: shelf.home.appending(path: "chats/坏的.json"))
        #expect(await Chats(home: shelf.home).list().isEmpty)
    }

    /// 带着的几样跟着存：是哪一篇、在哪一片里找，选中的只有洗过的那一份。
    @Test func 带着什么一起存下() throws {
        var chat = Chat(), turn = Chat.Turn(question: "问", carried: ["茶", "选中的 9 字", "整个库"]), id = DocID()
        let text = "前面\n\n密码：abcd1234，记好。\n", clean = Cleaned(cleaning: text, 4..<text.utf16.count)
        turn.loads = [.doc(id, name: "茶"), .part(clean, label: "家.md（选中的一段）"), .wide(.all, tag: "茶")]
        chat.turns = [turn]
        let data = try JSONEncoder().encode(chat), read = try JSONDecoder().decode(Chat.self, from: data).turns[0]
        #expect(read.loads == turn.loads && read.packed == turn.loads)
        #expect(!String(decoding: data, as: UTF8.self).contains("abcd1234"))
        // 以前存的没有这一样：单独一大片的认得出来，别的说不清。
        func old(_ change: (inout Chat.Turn) -> Void) -> [Load]? {
            var one = Chat.Turn(question: "问", carried: ["旅行"])
            change(&one)
            return one.packed
        }
        id = DocID()
        #expect(old { $0.carried = [] } == [])
        #expect(old { _ in } == nil)
        #expect(old { $0.scope = .folder("旅行", in: id) } == [.wide(.folder("旅行", in: id), tag: nil)])
        #expect(old { ($0.scope, $0.carried) = (.all, ["整个库", "茶"]) } == nil)
        // 读不懂的也当成没有记，别的照旧。
        let odd = String(decoding: data, as: UTF8.self).replacing("\"wide\"", with: "\"以后才有的\"")
        let half = try JSONDecoder().decode(Chat.self, from: Data(odd.utf8)).turns[0]
        #expect(half.loads == nil && half.question == "问" && half.carried == turn.carried)
    }

    /// 说到一半先存下的，别的窗口来看还是说之前的；重开以后照连接断了摆。写到一半的不能再点。
    @Test func 半截的先存下() async throws {
        let shelf = try await Shelf([:]), chats = Chats(home: shelf.home)
        var chat = Chat(), turn = Chat.Turn(question: "头一句"), old = Chat.Turn(question: "以前的")
        old.answer = "旧的"
        (turn.answer, turn.steps) = ("说了一半", [Step(id: "1", say: "在读", isDone: false)])
        turn.proposals = [Proposal(label: "甲", change: Suggestion(place: shelf.place, path: "甲.md", kind: .append("加")))]
        turn.proposals[0].state = .writing
        chat.turns = [old]
        try await chats.save(chat)
        #expect(try await chats.put(turn.half, in: chat, isHalf: true)?.turns.map(\.question) == ["以前的"])
        #expect(await chats.open(chat.id)?.turns.map(\.question) == ["以前的"])
        let read = try #require(await Chats(home: shelf.home).open(chat.id)?.turns.last)
        #expect(read.answer == "说了一半" && read.end == .cut && read.steps.allSatisfy(\.isDone))
        #expect(await Chats(home: shelf.home).peek(chat.id)?.turns.last == read)
        #expect(await Chats(home: shelf.home).peek(UUID()) == nil)
        #expect(await chats.peek(chat.id)?.turns.map(\.question) == ["以前的"])
        #expect(read.proposals[0].state == .failed("上次写到一半，先看看那一篇"))
        // 重来的说到一半，看到的还是旧的那一句。
        var again = Chat.Turn(question: "以前的")
        again.answer = "新的一半"
        #expect(try await chats.put(again.half, in: chat, instead: old.id, isHalf: true)?.turns.map(\.answer) == ["旧的"])
        #expect(try await chats.put(again, in: chat, instead: old.id)?.turns.map(\.answer) == ["新的一半"])
        #expect(try await chats.put(turn, in: chat)?.turns.map(\.answer) == ["新的一半", "说了一半"])
        #expect(await chats.open(chat.id)?.turns.last?.proposals[0].state == .writing)
    }

    // MARK: 自己翻

    @Test func 自己翻笔记再答() async throws {
        let shelf = try await Shelf(Self.notes)
        let fake = try FakeModel { seen, at in
            switch at {
            case 0: FakeModel.call([("search_notes", ["query": "部署手册谁负责"]), ("list_tags", [:])], saying: "我找找")
            case 1: FakeModel.call([("read_note", ["path": "会议/十二月复盘"]), ("list_tasks", [:]), ("list_notes", ["folder": "茶"])])
            default: FakeModel.say("小林负责，见 [[会议/十二月复盘]]。")
            }
        }
        var chat = Chat()
        let turn = try await say(Prompt("部署手册谁负责", scope: .all, usesTools: true), &chat, shelf, fake)
        #expect(turn.answer == "我找找\n\n小林负责，见 [[会议/十二月复盘]]。" && turn.end == .done)
        #expect(turn.steps.map(\.isDone) == [true, true, true, true, true] && turn.steps.allSatisfy { !$0.isError })
        #expect(turn.steps[2].say == "读了“十二月复盘会议”")
        let second = try #require(fake.seen[1].json["messages"] as? [[String: Any]]).filter { $0["role"] as? String == "tool" }.compactMap { $0["content"] as? String }
        #expect(second[0].hasPrefix("会议/十二月复盘.md（第 1 行）\n") && second[1] == "#工作 1")
        let third = try #require(fake.seen[2].json["messages"] as? [[String: Any]]).filter { $0["role"] as? String == "tool" }.suffix(3).compactMap { $0["content"] as? String }
        #expect(third[0].hasPrefix("会议/十二月复盘.md，共 9 行\n\n# 十二月复盘会议"))
        #expect(third[1] == "- [ ] 写部署手册（会议/十二月复盘.md，第 7 行）" && third[2].contains("水温.md"))
        #expect((fake.seen[0].json["tools"] as? [Any])?.count == 8)
        // 工具来回的话都留着，下一句接着带。
        try await say(Prompt("什么时候给", scope: .all, usesTools: true), &chat, shelf, fake)
        #expect((fake.seen[3].json["messages"] as? [Any])?.count == 11)
    }

    @Test func 工具给回去的也洗过() async throws {
        let shelf = try await Shelf(Self.notes), fake = try FakeModel { _, at in at == 0 ? FakeModel.call([("read_note", ["path": "家里.md"])]) : FakeModel.say("书房") }
        var chat = Chat()
        try await say(Prompt("路由器在哪", scope: .all, usesTools: true), &chat, shelf, fake)
        let sent = String(decoding: fake.seen[1].body, as: UTF8.self)
        #expect(!sent.contains("s3cret") && !sent.contains("10.0.0.2") && sent.contains("没有发送"))
    }

    @Test func 提议改的只是一张单子点了才写() async throws {
        let shelf = try await Shelf(Self.notes)
        let fake = try FakeModel { _, at in
            switch at {
            case 0: FakeModel.call([
                ("edit_note", ["path": "茶/水温.md", "old": "八十度", "new": "八十五度"]), ("edit_note", ["path": "茶/水温.md", "old": "度", "new": "℃"]),
                ("edit_note", ["path": "茶/水温.md", "old": "八十五度", "new": "85 度"]), ("append_note", ["path": "会议/十二月复盘.md", "text": "- [ ] 定上线时间"]),
                ("create_note", ["path": "茶/水温.md", "text": "撞了"]), ("create_note", ["path": "茶/红茶", "text": "# 红茶\n\n九十度。\n"]),
            ])
            default: FakeModel.say("提了几处。")
            }
        }
        var chat = Chat()
        let turn = try await say(Prompt("改一下", scope: .all, usesTools: true), &chat, shelf, fake)
        #expect(turn.steps.map(\.isError) == [false, true, false, false, true, false])
        #expect(turn.proposals.map(\.label) == ["茶/水温.md", "茶/水温.md", "会议/十二月复盘.md", "茶/红茶.md"])
        // 什么都还没写。
        #expect(try await shelf.text("茶/水温.md") == Self.notes["茶/水温.md"])
        let report = await shelf.library.apply(turn.proposals.map(\.change))
        #expect(report.skipped.isEmpty && report.count == 4, "\(report.skipped)")
        #expect(try await shelf.text("茶/水温.md").contains("龙井85 度"))
        #expect(try await shelf.text("茶/红茶.md") == "# 红茶\n\n九十度。\n")
        #expect(try await shelf.text("会议/十二月复盘.md").hasSuffix("- [x] 约时间\n\n- [ ] 定上线时间\n"))
        let back = await shelf.library.undo(report)
        #expect(back.skipped.isEmpty, "\(back.skipped)")
        #expect(try await shelf.text("茶/水温.md") == Self.notes["茶/水温.md"])
        #expect(try await shelf.text("会议/十二月复盘.md") == Self.notes["会议/十二月复盘.md"])
        #expect(try await !shelf.library.docs().contains { $0.path == "茶/红茶.md" })
    }

    @Test func 一处一处写也能一起退() async throws {
        let shelf = try await Shelf(["甲.md": "一\n二\n三\n"]), one = Suggestion(place: shelf.place, path: "甲.md", kind: .swap(old: "一", new: "壹")), two = Suggestion(place: shelf.place, path: "甲.md", kind: .swap(old: "三", new: "叁"))
        var report = await shelf.library.apply([one])
        report.add(await shelf.library.apply([two]))
        #expect(try await shelf.text("甲.md") == "壹\n二\n叁\n")
        _ = await shelf.library.undo(report)
        #expect(try await shelf.text("甲.md") == "一\n二\n三\n")
        // 只撤成了一部分：没撤成的还算写着，那一处改回来以后还能再撤。
        let pair = [Suggestion(place: shelf.place, path: "甲.md", kind: .swap(old: "一", new: "壹")), Suggestion(place: shelf.place, path: "乙.md", kind: .create("乙\n"))]
        report = await shelf.library.apply(pair)
        #expect(pair.allSatisfy(report.holds))
        let id = try #require(try await shelf.library.docs().first { $0.path == "甲.md" }).id, open = try await shelf.library.open(id, quietly: true)
        _ = try await shelf.library.save(id, text: open.text + "后来写的\n", from: open.version)
        let left = try #require(report.left(after: await shelf.library.undo(report)))
        #expect(left.holds(pair[0]) && !left.holds(pair[1]) && left.changed.count == 1)
        _ = try await shelf.library.save(id, text: open.text, from: shelf.library.open(id, quietly: true).version)
        #expect(left.left(after: await shelf.library.undo(left)) == nil)
        #expect(try await shelf.text("甲.md") == "一\n二\n三\n")
        // 写之前有人改过，对不上的就不写。
        let late = await shelf.library.apply([Suggestion(place: shelf.place, path: "甲.md", kind: .swap(old: "没有", new: "有"))])
        #expect(late.changed.isEmpty && late.skipped.count == 1)
    }

    @Test func 最多十六轮随时能停() async throws {
        let shelf = try await Shelf(Self.notes), fake = try FakeModel { _, _ in FakeModel.call([("list_tags", [:])]) }
        var chat = Chat()
        let turn = try await say(Prompt("一直翻", scope: .all, usesTools: true), &chat, shelf, fake)
        #expect(fake.seen.count == 16 && turn.end == .long && turn.steps.count == 16)
        let (provider, model) = try model(fake), ready = try await Chat().ready(Prompt("再翻", scope: .all, usesTools: true), AI.catalogue, shelf.library, to: provider, model)
        let call = Dialogue(Phone(), key: nil).run(try #require(ready.ask), desk: ready.desk)
        var live = ready.live
        for await heard in call.heard {
            live.hear(heard)
            if live.turn.steps.count == 2 { call.stop() }
        }
        #expect(live.turn.end == .stopped && live.turn.steps.count <= 3)
    }

    @Test func 几处来源的路径前面写上名字() async throws {
        let shelf = try await Shelf(["周报.md": "# 周报\n\n甲\n"], also: ["周报.md": "# 周报\n\n乙\n"])
        let desk = NoteDesk(shelf.library)
        func run(_ name: String, _ input: JSON) async -> Outcome { await desk.run(Call(id: "1", name: name, input: input)) { _ in }.outcome }
        #expect(await run("read_note", ["path": "周报"]).isError)
        #expect(await run("read_note", ["path": "工作/周报"]).said.text.hasSuffix("乙\n"))
        #expect(await run("list_notes", [:]).said.text == "随手记/（1 篇）\n工作/（1 篇）")
        #expect(await run("list_notes", ["folder": "工作"]).said.text == "周报.md")
        #expect(await NoteDesk(shelf.library, canWrite: false).run(Call(id: "1", name: "create_note", input: ["path": "a", "text": "b"])) { _ in }.outcome.isError)
        // 只让看一处的，别处的说没有。
        let only = NoteDesk(shelf.library, in: .place(shelf.place))
        #expect(await only.run(Call(id: "1", name: "read_note", input: ["path": "工作/周报"])) { _ in }.outcome.isError)
    }

    @Test func 太长的分几次读() async throws {
        let long = "# 长\n\n" + (1...3000).map { "第 \($0) 行说的是水温。\n" }.joined()
        let shelf = try await Shelf(["长.md": long]), desk = NoteDesk(shelf.library)
        func read(_ from: Int) async -> String { await desk.run(Call(id: "1", name: "read_note", input: ["path": "长", "from": .int(from)])) { _ in }.outcome.said.text }
        let first = await read(1), next = try #require(first.firstMatch(of: /从第 (\d+) 行接着读/).flatMap { Int($0.1) })
        #expect(first.contains("第 1 行说") && next > 100)
        let second = await read(next)
        #expect(second.contains("\n第 \(next - 2) 行说") && !second.contains("第 \(next - 3) 行说"))
    }

    // MARK: 替人做一件事

    @Test func 改一段放得回去() throws {
        let text = "前面\n\n先登陆，密码：abcd1234，再同步。\n\n后面\n", start = text.range(of: "先登陆")!.lowerBound.utf16Offset(in: text), end = text.range(of: "\n\n后面")!.lowerBound.utf16Offset(in: text)
        let (provider, model) = (try AI.provider("openai"), ModelInfo(id: "m")), job = try #require(AI.catalogue.job("proof"))
        let errand = Errand(job, AI.catalogue, text: text, range: start..<end, to: provider, model)
        guard case let .user(sent)? = errand.ask.messages.first else { throw Trouble(.other, "没有话") }
        #expect(sent.text.hasPrefix("只改下面这段里的错别字") && !sent.text.contains("abcd1234") && errand.missing == 0)
        #expect(errand.result("好的，以下是改好的：\n\n先登录，密码：［像是密钥，没有发送］，再同步。", isAfter: false) == "先登录，密码：abcd1234，再同步。")
        #expect(errand.result("先登录，再同步。", isAfter: false) == nil)
        let translate = Errand(try #require(AI.catalogue.job("translate")), AI.catalogue, text: "茶", range: 0..<1, language: "英文", to: provider, model)
        guard case let .user(order)? = translate.ask.messages.first else { return }
        #expect(order.text.hasPrefix("把下面这段翻译成英文。"))
    }

    @Test func 太长的只换给它看过的那一截() throws {
        let line = "先登陆，密码：abcd1234，再同步。\n", text = String(repeating: line, count: 3000), units = Array(text.utf16)
        let errand = Errand(try #require(AI.catalogue.job("proof")), AI.catalogue, text: text, range: 0..<units.count, to: try AI.provider("openai"), ModelInfo(id: "m", context: 20_000))
        #expect(errand.missing > 0 && errand.held.range.lowerBound == 0 && errand.held.range.upperBound % line.utf16.count == 0)
        let own = String(decoding: units[errand.held.range], as: UTF16.self)
        #expect(errand.held.restored(errand.held.cleaned.text) == own)
        // 光标前面的从后往前留。
        let tail = Errand(try #require(AI.catalogue.job("continue")), AI.catalogue, text: text, range: 0..<units.count, to: try AI.provider("openai"), ModelInfo(id: "m", context: 20_000))
        #expect(tail.held.range.upperBound == units.count && tail.held.range.lowerBound % line.utf16.count == 0 && tail.missing > 0)
        #expect(tail.held.restored(tail.held.cleaned.text) == String(decoding: units[tail.held.range], as: UTF16.self))
    }
}

extension Sequence {
    func asyncMap<T>(_ work: (Element) async throws -> T) async rethrows -> [T] {
        var out: [T] = []
        for one in self { out.append(try await work(one)) }
        return out
    }
}
