import Foundation
import Testing
@testable import MarkioLibrary

/// 文档很多的时候。平常跑四百篇，`MARKIO_DOCS=10000` 跑一万篇并把用时打出来。
@Suite(.serialized) struct SizeTests {
    private static let count = ProcessInfo.processInfo.environment["MARKIO_DOCS"].flatMap(Int.init)

    private static let words = "春夏秋冬风花雪月山水云雨茶酒书画琴棋诗歌日记周报会议项目计划总结问题办法时间地点人物事情开始结束今天明天昨天早上晚上"

    private func text(_ at: Int, _ dice: inout Dice) -> String {
        let chars = Array(Self.words)
        func line() -> String { String((0..<dice.roll(20..<80)).map { _ in chars[dice.roll(0..<chars.count)] }) }
        var out = "# 第 \(at) 篇 \(line().prefix(6))\n\n#工作/\(at % 40) 见 [[第\(at / 2)篇]]\n\n"
        for _ in 0..<20 { out += line() + "，word\(dice.roll(0..<5000))。\n\n" }
        return out + "- [\(at % 3 == 0 ? " " : "x")] \(line())\n"
    }

    @Test func 很多篇也查得快() async throws {
        let (home, folder) = (Scratch(), Scratch())
        var dice = Dice(7)
        let count = Self.count ?? 400
        for at in 0..<count { try folder.put(text(at, &dice), "\(at % 50)/第\(at)篇.md") }
        try folder.put("独一无二的饕餮", "0/特别.md")
        let clock = ContinuousClock()
        func timed<T>(_ what: String, _ work: () async throws -> T) async rethrows -> (T, Duration) {
            let start = clock.now
            let out = try await work()
            let used = clock.now - start
            if Self.count != nil { print("用时 \(what)：\(used)") }
            return (out, used)
        }

        var library = try Library(home: home.url, device: "书房", secrets: Secrets(), transport: Nowhere())
        let place = try await library.addFolder(folder.url, name: nil).id
        _ = try await timed("第一遍 \(count) 篇") { try await library.refresh(place) }
        _ = try await timed("再看一遍") { try await library.refresh(place) }
        #expect(try await timed("列表") { try await library.docs() }.0.count == count + 1)
        for query in ["饕", "饕餮", "茶", "日记", "春 夏 秋", "word12", "第"] {
            let (hits, first) = try await timed("搜“\(query)”") { try await library.search(query) }
            #expect(!hits.isEmpty)
            guard Self.count == nil else { continue }
            // 别的测试同时在抢处理器，超了就再量两次，取最快的。
            var best = first
            for _ in 0..<2 where best >= .milliseconds(500) { best = min(best, try await timed("") { try await library.search(query) }.1) }
            #expect(best < .milliseconds(500), "\(query)")
        }
        #expect(try await timed("标签") { try await library.tags() }.0.first?.count == count)
        let todos = try await timed("待办") { try await library.todos() }.0
        #expect(todos.count == (count + 2) / 3 && Set(todos.map(\.id)).count == todos.count)
        // 最后一条也到得了，勾掉它，只少它一条。
        let last = try #require(todos.last), page = try await library.open(last.card.id), words = NSMutableString(string: page.text)
        words.replaceCharacters(in: NSRange(location: last.mark, length: 1), with: "x")
        _ = try await library.save(last.card.id, text: words as String, from: page.version)
        #expect(Set(try await library.todos().map(\.id)) == Set(todos.map(\.id)).subtracting([last.id]))
        let one = try #require(try await library.docs().first { $0.path == "1/第1篇.md" })
        #expect(try await timed("反向链接") { try await library.backlinks(to: one.id) }.0.count == 2)
        let opened = try await timed("打开") { try await library.open(one.id) }.0
        _ = try await timed("存") { try await library.save(one.id, text: opened.text + "又写一句", from: opened.version) }
        #expect(try await timed("改名") { try await library.move(one.id, to: "1/改过.md") }.0 == 2)

        // 正在看磁盘的时候照样开得了。
        library = try Library(home: home.url, device: "书房", secrets: Secrets(), transport: Nowhere())
        _ = try await timed("重新打开后的列表") { try await library.docs() }
        for at in stride(from: 0, to: count, by: 2) { try folder.put(text(at, &dice), "\(at % 50)/第\(at)篇.md") }
        let busy = Task { [library] in try await library.refresh(place) }
        try await Task.sleep(for: .milliseconds(100))
        _ = try await timed("重读一半的时候打开") { try await library.open(one.id) }
        _ = try await timed("重读一半的时候搜") { try await library.search("茶") }
        try await busy.value
    }
}
