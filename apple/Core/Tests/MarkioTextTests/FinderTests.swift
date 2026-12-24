import Foundation
import Testing
@testable import MarkioText

private let keys: Set<String> = [
    "text", "words", "regex", "case", "whole", "hits", "within", "from", "next", "previous", "with", "result", "error",
    "glob", "paths", "keeps", "names", "sorted",
]

extension JSON {
    fileprivate func query() throws -> Query {
        try Query(text("words"), isRegex: self["regex"]?.flag ?? false, isCaseSensitive: self["case"]?.flag ?? false, isWholeWord: self["whole"]?.flag ?? false)
    }
}

@Suite struct 找和替换 {
    private static let all = Result { try Cases("find.json", keys).all }

    @Test func 每条用例都查了一样() throws {
        for item in try Self.all.get() {
            #expect(["hits", "next", "result", "error", "keeps", "sorted"].contains { item[$0] != nil }, "\(item.name)")
        }
    }

    @Test func 找和换() throws {
        for item in try Self.all.get() where item["words"] != nil {
            let query = try item.query()
            if let want = item["error"]?.string {
                #expect(throws: Finder.Failure(text: want), "\(item.name)") { try Finder(query) }
                continue
            }
            let text = try item.text("text"), units = text.units, finder = try Finder(query)
            let within = item["within"]?.string.map { Marked($0).ranges }
            let hits = try finder.all(in: units, within: within)
            if let want = item["hits"]?.string { #expect(Marked.put(hits.map(\.range), in: text) == want, "\(item.name)") }
            for key in ["next", "previous"] {
                guard let want = item[key] else { continue }
                let from = try #require(Marked(item.text("from")).ranges.first, "\(item.name)")
                let found = Finder.next(from, in: hits, isBackward: key == "previous").map { Marked.put([hits[$0].range], in: text) }
                #expect(found == want.string, "\(item.name)：\(key)")
            }
            if let want = item["result"]?.string {
                let words = try item.text("with"), change = finder.change(hits, in: units, with: words)
                #expect(Edits.put(change.edits, in: units) == want, "\(item.name)")
                #expect(hits.map { finder.replacement(of: $0, in: units, with: words) } == change.edits.reversed().map(\.text), "\(item.name)")
            }
        }
    }

    @Test func 通配() throws {
        for item in try Self.all.get() {
            guard let want = item["keeps"]?.strings else { continue }
            let glob = try Glob(item.text("glob"))
            #expect(item["paths"]?.strings?.filter(glob.holds) == want, "\(item.name)")
        }
    }

    @Test func 自然顺序() throws {
        for item in try Self.all.get() {
            guard let want = item["sorted"]?.strings else { continue }
            let names = item["names"]?.strings ?? []
            #expect(names.sorted(by: Natural.isBefore) == want && Natural.sorted(names) { $0 } == want, "\(item.name)")
        }
    }

    @Test func 先停在这么多处() throws {
        let units = "茶茶茶茶".units
        #expect(try Finder(Query("茶")).all(in: units, most: 3).count == 3)
        #expect(try Finder(Query("茶", isRegex: true)).all(in: units, most: 3).count == 3)
        #expect(try Finder(Query("茶")).all(in: units, within: [0..<2, 3..<4], most: 3).map(\.range) == [0..<1, 1..<2, 3..<4])
    }

    /// 平常的找和正则两条路，照字面找的结果要一样。
    @Test func 两条路找到的一样() throws {
        var dice = Dice(21)
        let pieces = ["a", "A", "b", "茶", "🍵", " ", "\n", "\r\n", "_", "1", "é", "."]
        func pick(_ most: Int) -> String { (0..<dice.roll(1...most)).map { _ in pieces.randomElement(using: &dice)! }.joined() }
        for _ in 0..<300 {
            // 直接写在正则里的 \r\n 就只认 \r\n，和照字面找的不一样。
            let units = pick(30).units, words = pick(3).replacingOccurrences(of: "\r\n", with: "\n")
            for (isCase, isWhole) in [(false, false), (true, false), (false, true), (true, true)] {
                let plain = try Finder(Query(words, isCaseSensitive: isCase, isWholeWord: isWhole)).all(in: units)
                let regex = try Finder(Query(NSRegularExpression.escapedPattern(for: words), isRegex: true, isCaseSensitive: isCase, isWholeWord: isWhole)).all(in: units)
                #expect(plain.map(\.range) == regex.map(\.range), "\(String(units: units).debugDescription) 里找 \(words.debugDescription)")
            }
        }
    }

    /// 很长的一行会让正则把地方用完，不能因为它别的行也找不到了。
    @Test func 太长的一行不连累别的行() throws {
        let long = String(repeating: "ab", count: 1_000_000), finder = try Finder(Query("(?:a|b)*z", isRegex: true))
        let units = "az\n\(long)\nabz\n\(long)\nz".units
        #expect(try finder.all(in: units).map { String(units: units[$0.range]) } == ["az", "abz", "z"])
    }

    @Test func 取消了马上停() async throws {
        // 这样的写法试起来没完没了，取消要管用。
        let slow = Query("(a+)+$", isRegex: true), units = [UInt16](repeating: u("a"), count: 40) + "b".units
        let many = [UInt16](repeating: u("a"), count: 4_000_000)
        for (query, units) in [(slow, units), (Query("b"), many)] {
            let finder = try Finder(query)
            let task = Task.detached {
                while !Task.isCancelled { await Task.yield() }
                return try finder.all(in: units)
            }
            task.cancel()
            await #expect(throws: CancellationError.self) { try await task.value }
        }
    }
}

#if !DEBUG
@Suite(.serialized) struct 找得多快 {
    /// 20 MB 的日志。
    static let log = String(repeating: "2026-12-23 10:15:36.123 INFO  worker-7 request id=8f21 path=/api/items status=200 took=12ms\n", count: 210_000).units
    static let words = String(repeating: "同一包茶，换一壶水就是另一杯。The Quick brown fox.\n", count: 210_000).units

    @Test(arguments: ["error", "Status=200 took=13", "10:15:37", "茶", "2026"], [true, false]) func 照字面找(_ words: String, _ isCase: Bool) throws {
        for text in [Self.log, Self.words] {
            let finder = try Finder(Query(words, isCaseSensitive: isCase))
            let took = try ContinuousClock().measure { _ = try finder.all(in: text) }
            #expect(took < .milliseconds(900), "\(words) \(took)")
        }
    }
}
#endif
