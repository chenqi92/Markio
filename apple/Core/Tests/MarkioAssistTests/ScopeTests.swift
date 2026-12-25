import Foundation
@testable import MarkioAssist
@testable import MarkioLibrary
import Testing

/// 让它自己翻的时候，只看得到带着的那一片，和另外带上的几篇。
struct ScopeTests {
    private static let notes = [
        "旅行/京都.md": "# 京都\n\n清水寺早上人少。 #旅行\n", "旅行/路费.md": "# 路费\n\n高铁票提前十五天买。 #旅行 #钱\n", "日记/十二月.md": "# 十二月\n\n去律所谈了一次。 #离婚 #钱\n",
        "预算.md": "# 预算\n\n京都这一趟留四百。\n",
    ]

    private func run(_ desk: NoteDesk, _ name: String, _ input: JSON) async -> Outcome { await desk.run(Call(id: "1", name: name, input: input)) { _ in }.outcome }

    /// 标签的名字也是笔记里写的。范围外的才有的，一个都不说；两边都有的，只数看得到的。
    @Test func 标签只数带着的那几篇() async throws {
        let shelf = try await Shelf(Self.notes)
        #expect(await run(NoteDesk(shelf.library, in: .folder("旅行", in: shelf.place)), "list_tags", [:]).said.text == "#旅行 2\n#钱 1")
        #expect(await run(NoteDesk(shelf.library, in: .all, tagged: "离婚"), "list_tags", [:]).said.text == "#离婚 1\n#钱 1")
        #expect(await run(NoteDesk(shelf.library), "list_tags", [:]).said.text == "#旅行 2\n#钱 2\n#离婚 1")
    }

    /// 另外带着的那几篇也翻得到，断了接着说、存过再读回来也一样。
    @Test func 另外带着的那几篇也翻得到() async throws {
        let shelf = try await Shelf(Self.notes), budget = try #require(try await shelf.library.docs().first { $0.path == "预算.md" })
        nonisolated(unsafe) let calls: [(name: String, input: [String: Any])] = [("read_note", ["path": "预算"]), ("edit_note", ["path": "预算", "old": "四百", "new": "五百"]), ("read_note", ["path": "日记/十二月"]), ("list_tags", [:])]
        let fake = try FakeModel { _, at in
            switch at {
            case 0, 2, 4: FakeModel.call(calls)
            case 1: FakeModel.say("说了一半", stop: "length")
            default: FakeModel.say("好")
            }
        }
        let provider = try AI.provider("custom").at(fake.base), model = ModelInfo(id: "m")
        func finish(_ ready: Chat.Ready) async throws -> Chat.Turn {
            var live = ready.live
            for await heard in Dialogue(Phone(), key: nil).run(try #require(ready.ask), desk: ready.desk).heard { live.hear(heard) }
            return live.turn
        }
        var chat = Chat(), prompt = Prompt("把预算改成五百", carried: ["旅行", "预算"], scope: .folder("旅行", in: shelf.place), usesTools: true)
        prompt.loads = [.wide(.folder("旅行", in: shelf.place), tag: nil), .doc(budget.id, name: "预算")]
        chat.turns = [try await finish(chat.ready(prompt, AI.catalogue, shelf.library, to: provider, model))]
        chat = try JSONDecoder().decode(Chat.self, from: JSONEncoder().encode(chat))
        let more = try await finish(chat.more(chat.turns[0], AI.catalogue, shelf.library, to: provider, model))
        let again = try await finish(#require(chat.again(chat.turns[0], AI.catalogue, shelf.library, to: provider, model)))
        #expect(chat.turns[0].steps.map(\.isError) == [false, false, true, false] && more.steps.suffix(4).map(\.isError) == [false, true, true, false], "接着说的时候那一处已经提过了")
        #expect(again.steps.map(\.isError) == [false, false, true, false] && again.proposals.map(\.label) == ["预算.md"] && again.loads == prompt.loads)
        for seen in fake.seen { #expect(!String(decoding: seen.body, as: UTF8.self).contains("离婚")) }
    }

    /// 碰不到的那几处来源，连名字都不列。
    @Test func 碰不到的来源不列() async throws {
        let shelf = try await Shelf(Self.notes, also: ["周报.md": "# 周报\n\n乙\n"]), desk = NoteDesk(shelf.library, in: .folder("旅行", in: shelf.place))
        #expect(await run(desk, "list_notes", [:]).said.text == "随手记/（2 篇）")
        #expect(await run(desk, "list_notes", ["folder": "工作"]).said.text.contains("没有“工作”"))
        #expect(await run(desk, "list_notes", ["folder": "随手记/日记"]).said.text == "这里面没有笔记")
        // 没有笔记的一处，带着整个库的时候照样说。
        #expect(await run(NoteDesk(shelf.library), "list_notes", [:]).said.text == "随手记/（4 篇）\n工作/（1 篇）")
    }

    /// 别处写得再多，也不能把带着的这一篇挤掉。
    @Test func 先限定范围再找() async throws {
        var notes = Dictionary(uniqueKeysWithValues: (0..<60).map { ("别处/第 \($0) 篇.md", "# 预算\n\n预算预算，这一篇说的都是预算，预算要早做。\n") })
        notes["旅行/京都.md"] = "# 京都\n\n清水寺早上人少，路上顺便说过一句预算留四百，别的都是风景，写了很长很长的一段。 #旅行\n"
        let shelf = try await Shelf(notes)
        for query in ["预算", "预算留多少", "预算留四"] {
            #expect(await run(NoteDesk(shelf.library, tagged: "旅行"), "search_notes", ["query": .text(query)]).said.text.contains("留四百"), "\(query)")
            #expect(await run(NoteDesk(shelf.library), "search_notes", ["query": .text(query), "folder": "旅行"]).said.text.contains("留四百"), "\(query)")
            #expect(await run(NoteDesk(shelf.library), "search_notes", ["query": .text(query), "tag": "旅行"]).said.text.contains("留四百"), "\(query)")
        }
    }
}
