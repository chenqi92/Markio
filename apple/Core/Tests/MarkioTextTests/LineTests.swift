import Foundation
import Testing
@testable import MarkioText

@Suite struct 一行一行 {
    private static let all = Result { try Cases("lines.json", ["text", "lines", "folds", "language", "do", "result"]).all }

    @Test func 切成行() throws {
        for item in try Self.all.get() {
            guard let want = item["lines"]?.strings else { continue }
            let units = try item.text("text").units, index = LineIndex(units)
            #expect((0..<index.count).map { String(units: units[index.range(of: $0)]) } == want, "\(item.name)")
            for line in 0..<index.count {
                #expect(index.line(at: index.start(of: line)) == line, "\(item.name)")
                #expect(index.range(of: line).allSatisfy { index.line(at: $0) == line }, "\(item.name)")
            }
            #expect(index.line(at: units.count) == want.count - 1, "\(item.name)")
        }
    }

    @Test func 行工具() throws {
        for item in try Self.all.get() where item["do"] != nil {
            let from = try Marked(carets: item.text("text")), tool = try #require(LineTool(rawValue: item.text("do")), "\(item.name)")
            let change = try tool.change(in: from.text.units, carets: from.ranges, language: item["language"]?.string)
            guard let want = item["result"]?.string else {
                #expect(item["result"] == .null && change == nil, "\(item.name)")
                continue
            }
            let draft = Draft(from.text, isPlain: true)
            draft.edit(try #require(change, "\(item.name)"), from: from.ranges)
            let carets = (change?.carets ?? []).map { Carets.Caret(anchor: $0.lowerBound, head: $0.upperBound) }
            #expect(Marked.put(carets, in: draft.text) == want, "\(item.name)")
            #expect(draft.undo()?.carets == from.ranges && draft.text == from.text, "\(item.name)")
        }
    }

    @Test func 折叠() throws {
        for item in try Self.all.get() where item["folds"] != nil {
            let units = try item.text("text").units
            let folds = try Folding.all(in: units, lines: LineIndex(units), language: item["language"]?.string)
            #expect(JSON.list(folds.map { .list([$0.line, $0.hidden.lowerBound, $0.hidden.upperBound].map { .number(Double($0)) }) }) == item["folds"], "\(item.name)")
        }
    }

    @Test func 每样工具都有用例() throws {
        let used = Set(try Self.all.get().compactMap { $0["do"]?.string })
        #expect(LineTool.allCases.filter { !used.contains($0.rawValue) }.isEmpty)
    }

    /// 改几处以后跟着改出来的，和从头算的一样。
    @Test func 改过以后行号还对得上() {
        var dice = Dice(31)
        let pieces = ["a", "茶", "\n", "\r", "\r\n", "\n\n", "\r\r\n", "🍵"]
        func pick(_ dice: inout Dice, _ most: Int) -> [UInt16] { (0..<dice.roll(0...most)).map { _ in pieces.randomElement(using: &dice)! }.joined().units }
        for _ in 0..<800 {
            var units = pick(&dice, 20), index = LineIndex(units)
            for _ in 0..<8 {
                let patches = dice.patches(units, 4) { pick(&$0, 3) }
                units.splice(patches.map { ($0.at..<$0.end, $0.new) })
                index.edit(patches.map { ($0.at..<$0.end, $0.new.count) }, in: units)
                #expect(index == LineIndex(units), "\(String(units: units).debugDescription)")
            }
        }
    }

    @Test func 取消了马上停() async throws {
        let units = (0..<20_000).map { "\($0 * 7919 % 20_000)\n" }.joined().units, lines = LineIndex(units)
        for tool in [LineTool.sort, .sortNumber, .unique, .upper, nil] {
            let task = Task.detached {
                while !Task.isCancelled { await Task.yield() }
                if let tool { _ = try tool.change(in: units, carets: [0..<0]) } else { _ = try Folding.all(in: units, lines: lines, language: nil) }
            }
            task.cancel()
            await #expect(throws: CancellationError.self, "\(String(describing: tool))") { try await task.value }
        }
    }

    @Test func 随便用工具都不会改坏() throws {
        var dice = Dice(41)
        for _ in 0..<120 {
            let text = dice.scramble(16), units = text.units
            if units.isEmpty { continue }
            let carets = dice.carets(units).ranges
            for tool in LineTool.allCases {
                guard let change = try tool.change(in: units, carets: carets, language: "swift") else { continue }
                let name: Comment = "\(tool) \(text.debugDescription) \(carets)"
                #expect(zip(change.edits, change.edits.dropFirst()).allSatisfy { $1.range.upperBound <= $0.range.lowerBound }, name)
                let new = Edits.put(change.edits, in: units).units
                // 两行一样的换了位置，只有光标挪了。
                if tool != .moveUp, tool != .moveDown { #expect(new != units, name) }
                #expect(change.carets.allSatisfy { caret in
                    [caret.lowerBound, caret.upperBound].allSatisfy { $0 == new.count || new.indices.contains($0) && new[$0] & 0xFC00 != 0xDC00 }
                }, name)
                // 挪来挪去的，字一个不少，结尾有没有换行也不变。
                switch tool {
                case .moveUp, .moveDown, .sort, .sortDown, .sortNumber, .sortLength, .reverse: #expect(new.sorted() == units.sorted(), name)
                default: break
                }
                // 空行排到最后的除外：没有字的一行前面总有一个换行。
                let index = LineIndex(units), hasBlank = (0..<index.count - 1 + (isNewline(units.last!) ? 0 : 1)).contains { String(units: units[index.range(of: $0)]).trimmed.isEmpty }
                if let last = new.last, !hasBlank { #expect(isNewline(last) == isNewline(units.last!), name) }
            }
        }
    }
}

extension Dice {
    /// 随便放几个光标，有的选着一段。
    mutating func carets(_ units: [UInt16]) -> Carets {
        Carets((0..<roll(1...4)).map { _ in
            let one = edge(units), other = chance(0.5) ? one : edge(units)
            return min(one, other)..<max(one, other)
        })
    }

    /// 随便改几处，从前往后排，互不重叠。
    mutating func patches(_ units: [UInt16], _ most: Int, _ new: (inout Dice) -> [UInt16]) -> [Step.Patch] {
        var places = (0..<roll(1...most) * 2).map { _ in edge(units) }.sorted(), out: [Step.Patch] = []
        if chance(0.5) { for at in stride(from: 0, to: places.count, by: 2) { places[at + 1] = places[at] } }
        for at in stride(from: 0, to: places.count, by: 2) where places[at] >= out.last?.end ?? 0 {
            // 同一个地方插两次分不出先后。
            if let last = out.last, last.at == places[at] { continue }
            out.append(Step.Patch(at: places[at], old: Array(units[places[at]..<places[at + 1]]), new: new(&self)))
        }
        return out
    }
}
