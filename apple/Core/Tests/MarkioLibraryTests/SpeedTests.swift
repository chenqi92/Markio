import Foundation
import Testing
@testable import MarkioLibrary

/// 大文件和真磁盘。界限取目标的三倍，要发行方式编译才算数；平常只跑小的，看对不对。
@Suite(.serialized) struct SpeedTests {
    #if DEBUG
    private static let (isReal, scale) = (false, 20)
    #else
    private static let (isReal, scale) = (true, 1)
    #endif

    private func timed<T>(_ what: String, _ limit: Duration, _ work: () async throws -> T) async rethrows -> T {
        let start = ContinuousClock.now
        let out = try await work(), used = ContinuousClock.now - start
        if ProcessInfo.processInfo.environment["MEASURE"] != nil { print("用时 \(what)：\(used)") }
        #expect(!Self.isReal || used < limit, "\(what) 用了 \(used)")
        return out
    }

    @Test func 二十兆的日志打开和反复存() async throws {
        let desk = try await Desk(), place = desk.place
        let line = "2026-12-23 11:14:02 INFO 春夏秋冬 request finished in 12 ms, status 200\n"
        let text = String(repeating: line, count: (20 << 20) / Self.scale / line.utf8.count)
        try desk.folder.put(text, "a.log")
        try await desk.library.refresh(place)
        let opened = try await timed("打开 20 MB", .seconds(3)) { try await desk.library.open(path: "a.log", in: place) }
        #expect(opened.text.utf8.count == text.utf8.count)
        var version = opened.version
        for at in 0..<4 {
            let next = text + "第 \(at) 次\n"
            guard case let .written(new) = try await timed("第 \(at + 1) 次存 20 MB", .seconds(3), { try await desk.library.save(opened.card.id, text: next, from: version) }) else { throw Trouble(.other, "没存进去") }
            version = new
        }
        // 平常的历史一份，不是每次一份。
        #expect(try await desk.library.history(of: opened.card.id).count == (Self.isReal ? 1 : 4))
        let found = try await timed("在 20 MB 里找", .seconds(3)) { try await desk.library.every(.init("第 3 次")) }
        #expect(found.count == 1)
        let report = await timed("换掉再写", .seconds(6)) { await desk.library.replace(found, for: .init("第 3 次"), with: "最后一次") }
        #expect(report.count == 1)
    }

    @Test func 真磁盘上几千个文件() async throws {
        let count = 5_000 / Self.scale, home = Scratch(), folder = Scratch()
        for at in 0..<count { try folder.put("第 \(at) 篇\n", "\(at % 50)组/\(at % 250)册/第\(at)篇.\(at % 3 == 0 ? "txt" : "md")") }
        let library = try Library(home: home.url, device: "书房", secrets: Secrets(), transport: Nowhere())
        let place = try await library.addFolder(folder.url, name: nil).id
        let events = library.events()
        await library.start()
        // 不等内容，名字看完树就全了。
        try await timed("\(count) 个文件的树第一次全", .seconds(1)) {
            for await event in events where event == .docs(place: place) { if try await !library.tree(of: place).isPartial { break } }
        }
        #expect(try await library.tree(of: place).files().count == count)
        try await library.refresh(place)
        try await timed("没变再看一遍", .seconds(1)) { try await library.refresh(place) }
        await library.stop()
        let again = try Library(home: home.url, device: "书房", secrets: Secrets(), transport: Nowhere())
        let first = try await timed("重开第一次给出树", .milliseconds(900)) { try await again.tree(of: place) }
        #expect(first.children().count == 50)
    }

    /// 一万篇里几百篇指着同一节：看要改哪里、一起改、一起撤销。
    @Test func 几百处链接一起跟着标题走() async throws {
        let count = 10_000 / Self.scale, linked = 350, desk = try await Desk(), body = String(repeating: "平常的一段字，凑够长短。\n\n", count: 30)
        try desk.folder.put("# 手册\n\n## 水温\n\n正文\n", "手册.md")
        for at in 0..<count { try desk.folder.put("# 第 \(at) 篇\n\n\(body)\(at < linked ? "见 [[手册#水温]]\n" : "")", "\(at % 50)/第\(at)篇.md") }
        try await desk.library.refresh(desk.place)
        let id = try #require(try await desk.library.docs().first { $0.path == "手册.md" }?.id)
        let plan = try await timed("看 \(count) 篇里要改哪里", .seconds(3)) { try await desk.library.retitling(id, heading: 1, to: "冲泡的水温") }
        #expect(plan.links == linked && plan.left.isEmpty)
        let report = await timed("一起改 \(linked) 篇", .seconds(15)) { await desk.library.retitle(plan) }
        #expect(report.changed.count == linked + 1 && report.skipped.isEmpty)
        let back = await timed("一起撤销", .seconds(15)) { await desk.library.undo(report) }
        #expect(back.changed.count == linked + 1)
        #expect(desk.folder.text("0/第0篇.md")?.hasSuffix("见 [[手册#水温]]\n") == true)
    }

    /// 一万篇都说着差不多的事，问一句话。助手和搜索框里都要用。
    @Test func 一万篇里问一句话() async throws {
        let count = 10_000 / Self.scale, desk = try await Desk(), body = String(repeating: "泡茶的水温要看是什么茶，太烫了会苦，放凉一点再冲。\n\n", count: 20)
        for at in 0..<count { try desk.folder.put("# 第 \(at) 篇茶\n\n## 水温\n\n\(body)## 存放\n\n\(body)", "\(at % 50)/第\(at)篇.md") }
        try desk.folder.put("# 岩茶\n\n## 冲泡\n\n岩茶用一百度的水冲，出汤要快。\n", "岩茶.md")
        // 认密钥照的是整篇，也算在里面。
        try await timed("\(count) 篇第一次建好索引", .seconds(90)) {
            try await desk.library.refresh(desk.place)
            _ = try await desk.library.answers("第几篇")
        }
        let found = try await timed("在 \(count) 篇里问一句", .seconds(3)) { try await desk.library.answers("岩茶要用多少度的水冲？").found }
        #expect(found.first?.card.path == "岩茶.md")
        // 每一篇里都有的词，每一段都要打分。
        let all = try await timed("在 \(count) 篇里问到处都有的", .seconds(3)) { try await desk.library.answers("水温太烫了会怎么样？").found }
        #expect(!all.isEmpty)
    }

    /// 四万段，每段一千个数，挑最像的几段。
    @Test func 四万段里挑最像的() async throws {
        let count = 40_000 / Self.scale, home = Scratch(), store = try Vectors(home.url.appending(path: "vectors.db")), doc = DocID()
        var dice = SystemRandomNumberGenerator()
        func value() -> [Float] { (0..<1024).map { _ in Float(dice.next() & 0xffff) / 65535 - 0.5 } }
        let own = value()
        try store.keep((0..<count).map { ("\($0)", $0 == 77 ? own : value()) })
        try store.put(doc, "1", (0..<count).map { .init(range: $0..<$0 + 1, mark: "\($0)") })
        let best = try await timed("在 \(count) 段里挑", .seconds(2)) { try store.near(own, within: { _ in true }, most: 12) }
        #expect(best.first?.range == 77..<78)
        #expect(best.first.map { abs($0.score - 1) < 0.02 } == true)
    }
}
