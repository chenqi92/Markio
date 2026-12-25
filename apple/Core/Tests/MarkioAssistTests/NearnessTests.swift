import Foundation
@testable import MarkioAssist
@testable import MarkioLibrary
import Testing

/// 意思相近也找得到。假的那个模型照几个意思给方向，字面不一样也能靠在一起。
@Suite struct NearnessTests {
    private static let notes = [
        "茶/水温.md": "# 水温\n\n龙井用八十度的水。\n", "茶/存放.md": "# 存放\n\n茶叶放冰箱。\n", "出门/车票.md": "# 车票\n\n火车票提前十五天买。\n", "家里/账号.md": "# 账号\n\n```server\npassword: s3cret\n```\n\n路由器在书房。\n",
        "家里/水管.md": "# 水管\n\n总阀在厨房柜子里。\n",
    ]

    /// 哪几个字说的是同一件事。
    private static let topics = [["水温", "八十度", "多热", "烫"], ["存放", "冰箱", "保鲜"], ["车票", "火车", "高铁"], ["账号", "路由器"], ["水管", "总阀"]]

    private static func value(_ text: String) -> [Double] { topics.map { words in words.contains(where: text.contains) ? 1 : 0 } + [0.2] }

    private static func fake() throws -> FakeModel {
        try FakeModel { seen, _ in
            let input = seen.json["input"] as? [String] ?? []
            // 次序打乱了给，靠编号认。
            return FakeModel.json(["data": input.enumerated().map { ["index": $0, "embedding": value($1)] as [String: Any] }.sorted { ($0["index"] as? Int ?? 0) > ($1["index"] as? Int ?? 0) }])
        }
    }

    private func provider(_ fake: FakeModel) throws -> Provider { try AI.provider("custom").at(fake.base) }

    private func ask(_ words: String, _ near: Nearness, _ shelf: Shelf, _ fake: FakeModel, in scope: Scope = .all) async throws -> [String] {
        try await near.answers(words, in: scope, tagged: nil, most: 6, shelf.library, Phone(), provider(fake), model: "m", key: "K").map(\.card.path)
    }

    @Test func 字面不一样也找得到() async throws {
        let shelf = try await Shelf(Self.notes), fake = try Self.fake(), near = Nearness(home: shelf.home), done = Locked<[[Int]]>([])
        try await near.build(shelf.library, Phone(), provider(fake), model: "m", key: "K") { now, all in done.change { $0.append([now, all]) } }
        #expect(await near.count() == 5)
        #expect(done.change { $0.first } == [0, 5])
        #expect(done.change { $0.last } == [5, 5])
        #expect(fake.seen.allSatisfy { $0.path == "/v1/embeddings" && $0.headers["authorization"] == "Bearer K" })
        for seen in fake.seen { #expect(!String(decoding: seen.body, as: UTF8.self).contains("s3cret")) }
        #expect(try await ask("高铁怎么买", near, shelf, fake).first == "出门/车票.md")
        #expect(try await ask("要多热", near, shelf, fake).first == "茶/水温.md")
        #expect(try await !ask("高铁怎么买", near, shelf, fake, in: .folder("茶", in: shelf.place)).contains("出门/车票.md"))
        // 同一句不再发第二遍。
        let count = fake.seen.count
        _ = try await ask("要多热", near, shelf, fake)
        _ = try await ask("要多热", near, shelf, fake)
        #expect(fake.seen.count <= count + 1)
    }

    @Test func 改了哪段重算哪段() async throws {
        let shelf = try await Shelf(Self.notes), fake = try Self.fake(), near = Nearness(home: shelf.home)
        try await near.build(shelf.library, Phone(), provider(fake), model: "m", key: nil)
        var count = fake.seen.count
        try await near.build(shelf.library, Phone(), provider(fake), model: "m", key: nil)
        #expect(fake.seen.count == count, "没变就不发")

        let card = try #require(try await shelf.library.docs().first { $0.path == "家里/水管.md" }), open = try await shelf.library.open(card.id, quietly: true)
        _ = try await shelf.library.save(card.id, text: "# 水管\n\n高铁票夹在这里。\n", from: open.version)
        count = fake.seen.count
        try await near.build(shelf.library, Phone(), provider(fake), model: "m", key: nil)
        #expect(fake.seen.count == count + 1)
        #expect((fake.seen.last?.json["input"] as? [String])?.count == 1)
        #expect(try await ask("高铁怎么买", near, shelf, fake).contains("家里/水管.md"))

        try await shelf.library.trash(card.id)
        try await near.build(shelf.library, Phone(), provider(fake), model: "m", key: nil)
        #expect(await near.count() == 4)
        // 换了模型全部重来。
        count = fake.seen.count
        try await near.build(shelf.library, Phone(), provider(fake), model: "另一个", key: nil)
        #expect(fake.seen.count > count)
        #expect(await near.count() == 4)
    }

    @Test func 能停能清() async throws {
        let shelf = try await Shelf(Self.notes), fake = try FakeModel { _, _ in FakeModel.Answer(chunks: [], hangs: true) }, near = Nearness(home: shelf.home), provider = try provider(fake)
        let work = Task { try await near.build(shelf.library, Phone(), provider, model: "m", key: nil) }
        while fake.seen.isEmpty { try await Task.sleep(for: .milliseconds(10)) }
        work.cancel()
        await #expect(throws: (any Error).self) { try await work.value }
        #expect(await near.count() == 0)
        await near.clear()
        #expect(!FileManager.default.fileExists(atPath: shelf.home.appending(path: "vectors.db").path(percentEncoded: false)))
    }

    /// 存不下的用人话说；过一会儿自己会好的，和要人来的，分得开。
    @Test func 存不下的说人话() async throws {
        let shelf = try await Shelf(Self.notes), fake = try Self.fake(), file = shelf.home.appending(path: "near/vectors.db")
        // 该放文件的地方是一个装着东西的文件夹，删不掉。
        try FileManager.default.createDirectory(at: file.appending(path: "里面"), withIntermediateDirectories: true)
        try FileManager.default.setAttributes([.posixPermissions: 0o500], ofItemAtPath: file.path(percentEncoded: false))
        defer { try? FileManager.default.setAttributes([.posixPermissions: 0o700], ofItemAtPath: file.path(percentEncoded: false)) }
        let near = Nearness(home: file.deletingLastPathComponent())
        do {
            try await near.build(shelf.library, Phone(), provider(fake), model: "m", key: nil)
            Issue.record("该存不下")
        } catch { #expect(error.localizedDescription == "意思相近的没存下：文件读写不了" && (error as? Trouble)?.code == .unsaved) }
        #expect(Database.Failure(code: 13, message: "database or disk is full").say == "没有空间了")
        #expect([0, 408, 429, 500, 503, 529].allSatisfy { Fault(status: $0, tries: 2).isPassing } && ![400, 401, 402, 403, 404, 413].contains { Fault(status: $0).isPassing })
        #expect(Fault.slow.isPassing && Fault.cut.isPassing && !Fault(status: 429, body: Data(#"{"error":{"code":"insufficient_quota","message":"x"}}"#.utf8)).isPassing)
    }

    @Test func 对面不会的说清楚() async throws {
        let shelf = try await Shelf(Self.notes), fake = try FakeModel { _, _ in FakeModel.json(["error": ["message": "no"]], status: 404) }, near = Nearness(home: shelf.home)
        await #expect(throws: Fault.self) { try await near.build(shelf.library, Phone(), provider(fake), model: "m", key: nil) }
        #expect(try !AI.provider("anthropic").canMeasure)
        await #expect(throws: Fault.self) { try await near.build(shelf.library, Phone(), AI.provider("anthropic"), model: "m", key: nil) }
    }
}
