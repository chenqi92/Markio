import AppKit
import MarkioAssist
import MarkioLibrary
import SwiftUI
import XCTest

@testable import Markio

/// 翻走、收走、关掉窗口以后再回来：带着的、说过的、答应过的，都照当时的来。
@MainActor
final class RecallTests: AssistCase {
    private nonisolated static let diary = "日记/2026-12-21.md"
    /// 说了半句就挂着。
    private nonisolated static let hung = FakeModel.Answer(chunks: [FakeModel.line(["choices": [["index": 0, "delta": ["content": "一二三四"], "finish_reason": NSNull()]]])], hangs: true)
    private nonisolated static func measured(_ seen: FakeModel.Seen) -> FakeModel.Answer {
        FakeModel.json(["data": (seen.json["input"] as? [String] ?? []).indices.map { ["index": $0, "embedding": [1, Double($0)]] as [String: Any] }])
    }

    private var home: URL { root.appending(path: "home") }

    private func ready(_ path: String = "茶/绿茶.md", _ reply: @escaping @Sendable (FakeModel.Seen, Int) -> FakeModel.Answer) async throws -> (fake: FakeModel, window: NSWindow, model: AppModel, editor: Editor) {
        try put(Self.notes)
        let fake = try FakeModel(reply), (window, model) = try await start(fake), editor = try await open(path, model)
        model.talk.open()
        return (fake, window, model, editor)
    }

    private func say(_ words: String, _ model: AppModel, _ count: Int = 1) async throws -> Showing {
        let filed = model.talk.filed
        model.talk.words = words
        model.talk.send()
        try await finished(model, count)
        try await until { model.talk.filed > filed }
        return try XCTUnwrap(model.talk.turns.last)
    }

    private func body(_ seen: FakeModel.Seen?) -> String { String(decoding: seen?.body ?? Data(), as: UTF8.self) }
    private func doc(_ path: String, _ model: AppModel) throws -> DocCard { try XCTUnwrap(model.docs.first { $0.path == path }) }

    /// 从盘上读，像重开以后那样。
    private func kept(_ id: UUID) async -> Chat? { await Mind(home: home, secrets: pocket).chats.open(id) }

    private func kept(_ id: UUID, _ line: UInt = #line, _ isRight: (Chat) -> Bool) async throws {
        for _ in 0..<200 {
            if let one = await kept(id), isRight(one) { return }
            try await Task.sleep(for: .milliseconds(20))
        }
        XCTFail("等不到", line: line)
    }

    // MARK: 重来

    /// 翻到别的一段再翻回来，标签变回了这一篇，重来带的还是当时的整个库。
    func test翻走再翻回来重来带的还是当时的() async throws {
        let (fake, _, model, _) = try await ready(Self.diary) { _, _ in FakeModel.say("好") }, talk = model.talk
        talk.drop(.here)
        talk.carry(.library)
        let answer = try await say("量子纠缠的贝尔不等式怎么推导？", model).turn.answer, id = talk.chat.id
        XCTAssertTrue(fake.seen.isEmpty)
        talk.fresh()
        await talk.load(id)
        XCTAssertEqual(talk.carries, [.here])
        talk.again(try XCTUnwrap(talk.turns.last))
        try await until { !talk.isBusy }
        XCTAssertTrue(fake.seen.isEmpty, body(fake.seen.last))
        XCTAssertEqual(talk.turns.map(\.turn.answer), [answer])
        XCTAssertEqual(talk.turns.map(\.turn.carried), [["整个库"]])
    }

    /// 换成装得少的模型重来，附着的正文裁到放得下；换回装得多的，又给它看全。
    func test换了模型重来都放得下() async throws {
        let long = String(repeating: "水温八十五度。\n", count: 7000)
        try put(["长.md": "# 长\n\n" + long])
        let (fake, _, model, _) = try await ready { _, _ in FakeModel.say("好") }, talk = model.talk, mind = model.store.mind
        try await until { model.docs.contains { $0.path == "长.md" } }
        func use(_ context: Int) { mind.change { $0.models["ollama"] = ModelInfo(id: "装 \(context)", context: context) } }
        use(200_000)
        talk.drop(.here)
        talk.carry(.doc(try doc("长.md", model).id))
        let first = try await say("说了几遍", model), whole = try XCTUnwrap(fake.seen.last?.last)
        XCTAssertEqual(first.turn.missing, 0)
        for (at, context) in [32_000, 200_000].enumerated() {
            use(context)
            talk.again(try XCTUnwrap(talk.turns.last))
            try await until { !talk.isBusy && fake.seen.count == at + 2 }
            let last = try XCTUnwrap(fake.seen.last?.last)
            XCTAssertTrue(last.hasSuffix("说了几遍"))
            if at == 0 {
                XCTAssertLessThan(Room.size(last), 22_400)
                XCTAssertGreaterThan(talk.turns.last?.turn.missing ?? 0, 0)
            } else {
                XCTAssertEqual(last, whole)
                XCTAssertEqual(talk.turns.last?.turn.missing, 0)
            }
        }
    }

    /// 当时能自己翻，现在不许了：在当时的那个文件夹里找，不是拿正开着的这一篇。
    func test不许自己翻以后重来还是那个文件夹() async throws {
        let (fake, _, model, _) = try await ready(Self.diary) { _, _ in FakeModel.say("好") }, talk = model.talk
        model.store.mind.change { $0.usesTools = true }
        talk.drop(.here)
        talk.carry(.folder(Where(place: model.places[0].id, path: "茶")))
        _ = try await say("绿茶用多少度的水？", model)
        let id = talk.chat.id
        talk.fresh()
        await talk.load(id)
        model.store.mind.change { $0.usesTools = false }
        talk.again(try XCTUnwrap(talk.turns.last))
        try await until { !talk.isBusy && fake.seen.count == 2 }
        XCTAssertTrue(body(fake.seen[1]).contains("水温八十度左右最合适"))
        XCTAssertFalse(body(fake.seen[1]).contains("吃了饺子"))
    }

    /// 备到一半停下的，那一篇后来删了：说一声，不发，也不换成别的。
    func test当时带着的不在了就不发() async throws {
        try put(["长.md": String(repeating: "密码写在别处，编号 abcd1234 只是样子。\n", count: 30_000)])
        let (fake, _, model, _) = try await ready { _, _ in FakeModel.say("好") }, talk = model.talk
        try await until { model.docs.contains { $0.path == "长.md" } }
        let card = try doc("长.md", model)
        talk.drop(.here)
        talk.carry(.doc(card.id))
        talk.words = "说了什么"
        talk.send()
        try await Task.sleep(for: .milliseconds(20))
        talk.stop()
        try await until { !talk.isBusy }
        await model.trash(card)
        talk.again(try XCTUnwrap(talk.turns.last))
        try await until { !talk.isBusy }
        XCTAssertTrue(fake.seen.isEmpty)
        XCTAssertEqual(talk.turns.last?.turn.trouble, "当时带的“长”不在了")
        XCTAssertEqual(talk.turns.last?.turn.carried, ["长"])
    }

    /// 和文件夹一起带着的那一篇，读得了也改得了；别的还是没有。
    func test一起带着的那一篇也翻得到() async throws {
        let (fake, _, model, _) = try await ready { _, at in
            at == 0 ? FakeModel.call([("read_note", ["path": Self.diary]), ("edit_note", ["path": Self.diary, "old": "饺子", "new": "汤圆"]), ("read_note", ["path": "项目/会议纪要"])]) : FakeModel.say("改一处。")
        }, talk = model.talk
        model.store.mind.change { $0.usesTools = true }
        talk.drop(.here)
        talk.carry(.folder(Where(place: model.places[0].id, path: "茶")))
        talk.carry(.doc(try doc(Self.diary, model).id))
        let showing = try await say("把饺子改成汤圆", model)
        XCTAssertEqual(showing.turn.steps.map(\.isError), [false, false, true])
        XCTAssertEqual(showing.turn.proposals.map(\.label), [Self.diary])
        XCTAssertFalse(body(fake.seen.last).contains("小林"))
    }

    /// 替人做的事只说这一篇，不管那一栏里带着什么。
    func test总结只说这一篇() async throws {
        let (fake, _, model, editor) = try await ready { _, _ in FakeModel.say("好") }, talk = model.talk
        model.store.mind.change { $0.usesTools = true }
        talk.drop(.here)
        talk.carry(.library)
        _ = try await say("绿茶用多少度的水？", model)
        talk.close()
        select("绿茶不发酵", in: editor)
        editor.start(try job("summary"))
        try await finished(model, 2)
        let last = try XCTUnwrap(fake.seen.last)
        XCTAssertTrue(last.last.contains("开封以后一个月之内喝完") && last.last.contains("先说结论"))
        XCTAssertFalse(last.last.contains("从笔记里找到的几段") || last.last.contains("只根据上面这几段回答"))
        XCTAssertNotEqual(last.json["tool_choice"] as? String, "auto")
        XCTAssertEqual(talk.turns.last?.turn.carried, ["绿茶"])
        XCTAssertEqual(talk.turns.last?.turn.question, "总结")
        XCTAssertEqual(talk.carries, [.library])
    }

    // MARK: 存在哪里

    /// 对话、换算出来的数、答应过的地址都在一个不进备份的文件夹里。以前放在外面的搬进来。
    func test只留在这台设备上() async throws {
        var old = Chat()
        old.turns = [Chat.Turn(question: "以前问的")]
        try await Chats(home: home).save(old)
        try Data(#"{"language":"日文"}"#.utf8).write(to: home.appending(path: "assist.json"))
        let (_, _, model, _) = try await ready { seen, _ in seen.path.hasSuffix("/embeddings") ? Self.measured(seen) : FakeModel.say("好") }
        XCTAssertEqual(model.store.mind.saved.language, "日文")
        let titles = await model.store.mind.chats.list().map(\.title)
        XCTAssertEqual(titles, ["以前问的"])
        _ = try await say("在吗", model)
        model.store.near.turnOn("换算的")
        try await until { model.store.near.state == .idle(5) }
        let id = model.talk.chat.id
        let mine = (FileManager.default.enumerator(at: home, includingPropertiesForKeys: nil)?.compactMap { $0 as? URL } ?? []).filter { ["assist.json", "vectors.db", "vectors.db-wal", id.uuidString + ".json", old.id.uuidString + ".json"].contains($0.lastPathComponent) }
        XCTAssertGreaterThanOrEqual(mine.count, 4)
        for url in mine {
            // 自己不进，或者外面哪一层不进。
            var (at, isOut) = (url, false)
            while !isOut, at.lastPathComponent != "home" {
                isOut = try URL(filePath: at.path).resourceValues(forKeys: [.isExcludedFromBackupKey]).isExcludedFromBackup == true
                at.deleteLastPathComponent()
            }
            XCTAssertTrue(isOut, url.path)
        }
    }

    /// 问话里打的密码：屏幕上照原话，存下来的、当名字的、写成笔记的都没有。
    func test问话里的密码不留下() async throws {
        let (_, _, model, _) = try await ready { _, _ in FakeModel.say("写好了") }, talk = model.talk, secret = "tea-2026-home"
        let showing = try await say("路由器密码：\(secret)，写一段说明", model)
        XCTAssertTrue(showing.turn.question.contains(secret))
        XCTAssertFalse(talk.chat.title.contains(secret), talk.chat.title)
        await talk.keep(showing)
        await talk.keep(talk.chat.id)
        await model.store.saveAll()
        for file in FileManager.default.enumerator(at: root, includingPropertiesForKeys: [.isRegularFileKey])?.compactMap({ $0 as? URL }) ?? [] {
            XCTAssertNil((try? Data(contentsOf: file))?.range(of: Data(secret.utf8)), file.path)
        }
    }

    /// 拷出去的配置里有能读全部笔记的令牌：不进剪贴板软件的历史，也不跟着跑到别的设备。
    func test口子的配置只留在这台电脑上() async throws {
        let (_, _, model, _) = try await ready { _, _ in FakeModel.say("好") }, hall = model.store.hall, board = ownBoard()
        await hall.open()
        addTeardownBlock { @MainActor in hall.close() }
        hall.copySetup()
        XCTAssertEqual(board.string(forType: .string), hall.setup)
        XCTAssertTrue(board.types?.contains(.init("org.nspasteboard.ConcealedType")) == true)
    }

    /// 两份一起开着的，先开的那一份留下。
    func test先开的那一份留下() {
        let day = Date(timeIntervalSinceReferenceDate: 100)
        XCTAssertEqual(Twin.first(of: [(9, day), (5, day.addingTimeInterval(3))], and: 5), 9)
        XCTAssertEqual(Twin.first(of: [(9, day), (5, day.addingTimeInterval(3))], and: 9), 9)
        XCTAssertEqual(Twin.first(of: [(9, day), (5, day)], and: 9), 5)
        XCTAssertEqual(Twin.first(of: [(9, nil), (5, day)], and: 9), 5)
        XCTAssertEqual(Twin.first(of: [], and: 5), 5)
        XCTAssertNil(Twin.elder, "测试里只有这一份")
    }

    // MARK: 说到一半

    func test说到一半就退了也在() async throws {
        let (_, _, model, _) = try await ready { _, _ in Self.hung }, talk = model.talk
        talk.words = "说长一点"
        talk.send()
        try await until { talk.turns.last?.hasWords == true }
        await model.store.leave(within: .seconds(5))
        let one = await kept(talk.chat.id), turn = one?.turns.last
        XCTAssertEqual(turn?.question, "说长一点")
        XCTAssertEqual(turn?.answer, "一二三四")
        XCTAssertEqual(turn?.end, .cut)
        XCTAssertEqual(turn?.carried, ["绿茶"])
        XCTAssertTrue(talk.isBusy, "存一下，不打断它")
    }

    /// 一个字还没出来的，问的话也在。
    func test问的话先存好() async throws {
        let (_, _, model, _) = try await ready { _, _ in FakeModel.Answer(chunks: [], hangs: true) }, talk = model.talk
        talk.words = "头一句"
        talk.send()
        try await kept(talk.chat.id) { $0.turns.map(\.question) == ["头一句"] }
    }

    // MARK: 几个窗口

    /// 同一篇开在两个窗口里，选着的、放进去的，各是各的。
    func test两个窗口各说各的() async throws {
        let (fake, _, model, editor) = try await ready { _, _ in FakeModel.say("放进来的。") }
        let next = AppModel(model.store, doc: editor.doc), seat = Seat()
        next.join(seat, .named("native"))
        let taken = await seat.take(editor.doc, next, .named("native")), other = try XCTUnwrap(taken), sheet = PageView.make(other)
        let window = NSWindow(contentRect: CGRect(x: 0, y: 0, width: 600, height: 400), styleMask: [.borderless], backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        window.contentView = sheet
        addTeardownBlock { @MainActor in
            window.close()
            await other.close()
        }
        select("绿茶怕热怕潮", in: editor)
        select("嫩芽", in: other)
        for (own, count, words, not) in [(model, 6, "绿茶怕热怕潮", "嫩芽再低一点"), (next, 2, "嫩芽", "绿茶怕热怕潮")] {
            let talk = own.talk
            talk.carry(.selection)
            talk.drop(.here)
            XCTAssertEqual(talk.carries.compactMap(talk.name), ["选中的 \(count) 字"])
            let showing = try await say("解释一下", own)
            XCTAssertTrue(body(fake.seen.last).contains(words))
            XCTAssertFalse(body(fake.seen.last).contains(not))
            talk.insert(showing)
        }
        // 各自放在自己选着的那一段后面。
        XCTAssertTrue(editor.draft.text.contains("一个月之内喝完。\n\n放进来的。"), editor.draft.text)
        XCTAssertTrue(other.draft.text.contains("七十五度就行。\n\n放进来的。"), other.draft.text)
    }

    /// 一个窗口里删了这一段，另一个窗口还开着它：接着说的另算一段，都存得下。
    func test别的窗口删了这一段() async throws {
        let (fake, _, model, _) = try await ready { _, at in FakeModel.say("第 \(at) 答") }, one = model.talk, chats = model.store.mind.chats
        _ = try await say("删掉的那一句", model)
        let next = AppModel(model.store), two = next.talk, id = one.chat.id
        await two.load(id)
        XCTAssertEqual(two.turns.count, 1)
        await one.delete(id)
        _ = try await say("后来说的", next)
        var all = await chats.list().map(\.title)
        XCTAssertEqual(all, ["后来说的"])
        XCTAssertEqual(two.turns.map(\.turn.question), ["后来说的"])
        // 正说着的时候删，这一句说完另存一段。
        fake.change { _, _ in FakeModel.say("慢慢说完这一句。", step: 1, pause: 0.05) }
        let own = two.chat.id, third = AppModel(model.store)
        await third.talk.load(own)
        two.words = "说着的时候"
        two.send()
        try await until { two.turns.last?.hasWords == true }
        await third.talk.delete(own)
        try await until { !two.isBusy }
        try await until { two.chat.id != own }
        XCTAssertEqual(two.turns.map(\.turn.question), ["说着的时候"])
        XCTAssertEqual(two.turns.last?.turn.answer, "慢慢说完这一句。")
        try await kept(two.chat.id) { $0.turns.map(\.question) == ["说着的时候"] }
        // 自己删掉正说着的，停下来就不再存回去。
        two.words = "自己删的"
        two.send()
        try await until { two.turns.last?.hasWords == true && two.isBusy }
        await two.delete(two.chat.id)
        try await until { fake.active == 0 }
        try await Task.sleep(for: .milliseconds(200))
        all = await chats.list().map(\.title)
        XCTAssertEqual(all, [])
    }

    /// 关了窗口就停，已经出来的字存好；卡片也收了。
    func test关了窗口就停下() async throws {
        let (fake, window, model, editor) = try await ready { _, _ in Self.hung }, talk = model.talk, id = talk.chat.id
        talk.words = "说长一点"
        talk.send()
        select("绿茶不发酵，喝的是鲜。", in: editor)
        editor.start(try job("polish"))
        try await until { fake.active == 2 && talk.turns.last?.hasWords == true }
        window.close()
        try await until { fake.active == 0 }
        try await kept(id) { $0.turns.last?.answer == "一二三四" && $0.turns.last?.end == .stopped }
    }

    func test只有一篇的窗口关了也停() async throws {
        let (fake, _, model, editor) = try await ready { _, _ in Self.hung }, store = model.store
        let window = NSWindow(contentViewController: NSHostingController(rootView: DocWindow(store: store, doc: editor.doc).themed(with: .named("native"), shade: .light)))
        window.isReleasedWhenClosed = false
        window.orderFront(nil)
        try await until { store.windows.allObjects.contains(where: \.isAlone) }
        let own = try XCTUnwrap(store.windows.allObjects.first(where: \.isAlone)), id = own.talk.chat.id
        own.talk.words = "说长一点"
        own.talk.send()
        try await until { fake.active == 1 && own.talk.turns.last?.hasWords == true }
        window.close()
        try await until { fake.active == 0 }
        try await kept(id) { $0.turns.last?.answer == "一二三四" }
    }

    /// 备料的时候窗口没了：不发，也不崩。
    func test备料的时候窗口没了() async throws {
        try put(["长.md": String(repeating: "密码写在别处，编号 abcd1234 只是样子。\n", count: 30_000)])
        let (fake, _, model, _) = try await ready { _, _ in FakeModel.say("好") }
        try await until { model.docs.contains { $0.path == "长.md" } }
        var next: AppModel? = AppModel(model.store)
        next?.talk.carry(.doc(try doc("长.md", model).id))
        next?.talk.words = "总结一下"
        next?.talk.send()
        let id = try XCTUnwrap(next?.talk.chat.id)
        next = nil
        try await kept(id) { $0.turns.last?.end == .stopped }
        XCTAssertTrue(fake.seen.isEmpty)
    }

    // MARK: 收走再回来

    /// 点掉过的不会自己又带上，打了一半的话还在。
    func test收走再回来带着的照旧() async throws {
        let (fake, window, model, _) = try await ready(Self.diary) { _, _ in FakeModel.say("二") }
        model.talk.drop(.here)
        model.talk.words = "一加一等于几"
        await model.store.noteNow()
        window.close()
        let (_, next) = try await start(fake), talk = next.talk
        try await until { talk.editor?.card.path == Self.diary }
        XCTAssertEqual(talk.carries, [])
        XCTAssertEqual(talk.words, "一加一等于几")
        XCTAssertTrue(talk.isOpen)
        talk.send()
        try await finished(next)
        XCTAssertFalse(body(fake.seen.last).contains("吃了饺子"))
    }

    /// 说到哪一段、带着整个库，都接得上；选中的字接不上，说一声，不换成整篇。
    func test收走再回来说到哪一段照旧() async throws {
        let (fake, window, model, editor) = try await ready(Self.diary) { _, _ in FakeModel.say("好") }
        select("冬至", in: editor)
        model.talk.drop(.here)
        model.talk.carry(.library)
        model.talk.carry(.selection)
        _ = try await say("冬至吃了什么", model)
        let id = model.talk.chat.id
        await model.store.noteNow()
        window.close()
        let (window2, next) = try await start(fake), talk = next.talk
        try await until { talk.chat.id == id }
        XCTAssertEqual(talk.turns.map(\.turn.question), ["冬至吃了什么"])
        XCTAssertEqual(talk.carries, [.library])
        XCTAssertTrue(talk.hasLost)
        try await shoot(window2, "助手-收走再回来")
        talk.carry(.here)
        XCTAssertFalse(talk.hasLost)
    }

    /// 几个窗口各记各的。读不懂的当成什么都不带。
    func test几个窗口各记各的() async throws {
        let den = Den.open(home), stands = Stands(den: den)
        let one = Stand(isOpen: true, chat: UUID(), words: "半句", carries: [.library, .tag("茶")]), two = Stand(carries: [])
        await stands.keep(one, for: ["甲", Stands.last])
        await stands.keep(two, for: ["乙"])
        let again = Stands(den: den)
        var found = await again.stand(of: ["甲"])
        XCTAssertEqual(found, one)
        found = await again.stand(of: ["乙", Stands.last])
        XCTAssertEqual(found, two)
        found = await again.stand(of: ["没有的"])
        XCTAssertNil(found)
        found = await again.stand(of: ["没有的", Stands.last])
        XCTAssertEqual(found, one)
        let odd = try JSONDecoder().decode(Stand.self, from: Data(#"{"isOpen":true,"words":"半句","carries":[{"以后才有的":{}}]}"#.utf8))
        XCTAssertEqual(odd, Stand(isOpen: true, words: "半句", carries: []))
        try Data("{坏了".utf8).write(to: den.appending(path: "stands.json"))
        found = await Stands(den: den).stand(of: ["甲", Stands.last])
        XCTAssertEqual(found?.carries, [])
    }

    // MARK: 写进去

    /// 写到一半收走的，重开以后不会再写一遍。
    func test写到一半收走不会写两遍() async throws {
        let paths = (0..<40).map { "多/第 \($0) 篇.md" }
        try put(Dictionary(uniqueKeysWithValues: paths.map { ($0, "# 一篇\n\n原来的。\n") }))
        let (_, _, model, _) = try await ready { _, at in at == 0 ? FakeModel.call(paths.map { ("append_note", ["path": $0, "text": "只加一遍。"]) }) : FakeModel.say("都加一句。") }, talk = model.talk
        try await until { model.docs.count { $0.folder == "多" } == paths.count }
        model.store.mind.change { $0.usesTools = true }
        talk.carry(.library)
        let showing = try await say("都加一句", model), ids = Set(showing.turn.proposals.map(\.id))
        XCTAssertEqual(ids.count, paths.count)
        let work = Task { await talk.write(ids, in: showing) }
        while !(try paths.contains { try text($0).contains("只加一遍。") }) { try await Task.sleep(for: .milliseconds(1)) }
        // 就在这时候收走：盘上的已经不能再点了。
        let states = await kept(talk.chat.id)?.turns.last?.proposals.map(\.state) ?? []
        XCTAssertEqual(states.count, paths.count)
        XCTAssertFalse(states.contains(.waiting))
        await work.value
        XCTAssertTrue(showing.turn.proposals.allSatisfy { $0.state == .written })
        for path in paths { XCTAssertEqual(try text(path), "# 一篇\n\n原来的。\n\n只加一遍。\n") }
    }

    // MARK: 意思相近的

    /// 再开一次应用：同一个文件夹，新的一份选了什么。
    private func reopened(_ model: AppModel) async throws -> (mind: Mind, near: Near) {
        try await Task.sleep(for: .milliseconds(200))
        let mind = Mind(home: home, secrets: pocket), near = Near(home: home, model.library, mind)
        near.calm = .milliseconds(50)
        return (mind, near)
    }

    func test按了停重开也不接着算() async throws {
        let (fake, _, model, _) = try await ready { _, _ in FakeModel.Answer(chunks: [], hangs: true) }, near = model.store.near
        near.turnOn("换算的")
        try await until { fake.active == 1 }
        near.stop()
        try await until { fake.active == 0 }
        let (_, again) = try await reopened(model)
        XCTAssertTrue(again.isOn)
        again.follow()
        try await Task.sleep(for: .milliseconds(400))
        XCTAssertEqual(fake.seen.count, 1)
        XCTAssertEqual(again.state, .stopped)
        XCTAssertEqual(near.state, .stopped, "晚到的进度不能又写成正在算")
    }

    /// 换走再换回来，要重新问过才接着算；算过的不重算。按过停的一样。
    func test换走再换回来也要重新问() async throws {
        let (fake, _, model, _) = try await ready { seen, _ in Self.measured(seen) }, near = model.store.near, mind = model.store.mind
        near.calm = .milliseconds(50)
        for (at, isStopped) in [false, true].enumerated() {
            near.turnOn("换算的")
            try await until { near.state == .idle(5 + at) }
            if isStopped { near.stop() }
            let count = fake.seen.count
            mind.choose(provider: nil)
            mind.choose(provider: "ollama")
            try put(["新的 \(at).md": "# 新的\n\n后来添的第 \(at) 篇。\n"])
            try await model.refresh()
            near.follow()
            try await Task.sleep(for: .milliseconds(400))
            XCTAssertEqual(fake.seen.count, count)
            XCTAssertEqual(near.state, .failed("换了一家，要重新打开"))
            XCTAssertNil(near.finder)
        }
        let count = fake.seen.count, (_, again) = try await reopened(model)
        again.follow()
        try await Task.sleep(for: .milliseconds(400))
        XCTAssertEqual(fake.seen.count, count)
        near.turnOn("换算的")
        try await until { near.state == .idle(7) }
        let sent = fake.seen.flatMap { $0.json["input"] as? [String] ?? [] }
        XCTAssertEqual(Set(sent).count, sent.count, "算过的不再发一遍")
    }

    /// 停在对面忙、连不上的，网回来了自己接着算。
    func test网回来了自己接着算() async throws {
        let (fake, _, model, _) = try await ready { seen, at in at < 3 ? FakeModel.json([:], status: 503, headers: ["retry-after": "0"]) : Self.measured(seen) }, near = model.store.near
        near.turnOn("换算的")
        try await until { near.state == .failed("对面太忙了，等一会儿再试") }
        XCTAssertEqual(fake.seen.count, 3)
        near.wake()
        try await until { near.state == .idle(5) }
        near.wake()
        try await Task.sleep(for: .milliseconds(200))
        XCTAssertEqual(fake.seen.count, 4, "算好了的不再跑")
    }

    /// 密钥不对的等人来：改了笔记、网回来了都不自己再要一遍。
    func test密钥不对的不自己再要() async throws {
        let (fake, _, model, _) = try await ready { _, _ in FakeModel.json([:], status: 401) }, near = model.store.near
        near.calm = .milliseconds(50)
        near.turnOn("换算的")
        try await until { near.state == .failed("密钥不对，或者没有权限") }
        try put(["新的.md": "# 新的\n\n后来添的。\n"])
        try await model.refresh()
        near.follow()
        near.wake()
        try await Task.sleep(for: .milliseconds(500))
        XCTAssertEqual(fake.seen.count, 1)
        fake.change { seen, _ in Self.measured(seen) }
        near.resume()
        try await until { near.state == .idle(6) }
    }

    /// 本机存不下，说人话；问整个库照样照字面找得到。
    func test意思相近的存不下说人话() async throws {
        let file = home.appending(path: "assist/vectors.db"), name = file.path(percentEncoded: false)
        try FileManager.default.createDirectory(at: file.appending(path: "里面"), withIntermediateDirectories: true)
        try FileManager.default.setAttributes([.posixPermissions: 0o500], ofItemAtPath: name)
        addTeardownBlock { try? FileManager.default.setAttributes([.posixPermissions: 0o700], ofItemAtPath: name) }
        let (_, _, model, _) = try await ready { seen, _ in seen.path.hasSuffix("/embeddings") ? Self.measured(seen) : FakeModel.say("八十度 [1]") }, near = model.store.near
        near.turnOn("换算的")
        try await until { near.state == .failed("意思相近的没存下：文件读写不了") }
        model.talk.drop(.here)
        model.talk.carry(.library)
        let showing = try await say("绿茶用多少度的水？", model)
        XCTAssertTrue(showing.turn.cites.contains { $0.name == "绿茶" })
    }

    /// 不用模型了、换到不会算的那一家，那一行还在，关得掉，关了就清掉。
    func test换到不会算的那一家也关得掉() async throws {
        let (_, _, model, _) = try await ready { seen, _ in Self.measured(seen) }, near = model.store.near, mind = model.store.mind
        near.turnOn("换算的")
        try await until { near.state == .idle(5) }
        let window = NSWindow(contentViewController: NSHostingController(rootView: Form { MindSection(mind: mind, near: near) }.formStyle(.grouped).themed(with: .named("native"), shade: .light)))
        window.isReleasedWhenClosed = false
        window.setContentSize(CGSize(width: 520, height: 420))
        window.orderFront(nil)
        addTeardownBlock { @MainActor in window.close() }
        for id in [nil, "anthropic"] {
            mind.choose(provider: id)
            try await until { window.contentView?.descendants(NSSwitch.self).count == 1 }
        }
        try await shoot(window, "助手-设置-换走了")
        near.turnOff()
        try await until { !FileManager.default.fileExists(atPath: self.home.appending(path: "assist/vectors.db").path) }
        try await until { window.contentView?.descendants(NSSwitch.self).isEmpty == true }
    }

    // MARK: 带着什么

    /// 选了别处，标签跟着变，不用等在框里再打一个字。
    func test选了别处标签跟着变() async throws {
        let (_, _, model, editor) = try await ready { _, _ in FakeModel.say("好") }, talk = model.talk, page = try XCTUnwrap(editor.surface as? PageView)
        for (range, want) in [(NSRange(location: 6, length: 5), "选中的 5 字"), (NSRange(location: 6, length: 0), nil), (NSRange(location: 6, length: 3), "选中的 3 字")] as [(NSRange, String?)] {
            let heard = expectation(description: "\(range)")
            heard.assertForOverFulfill = false
            withObservationTracking { _ = talk.name(.selection) } onChange: { heard.fulfill() }
            page.setSelectedRange(range)
            await fulfillment(of: [heard], timeout: 1)
            XCTAssertEqual(talk.name(.selection), want)
        }
    }
}
