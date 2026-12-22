import Foundation
import Testing
@testable import MarkioText

/// 屏幕上每个字现在的样子。界面就是这么做的：先按原来的挪，再把给出来的几行重新涂。
private struct Canvas: Equatable {
    struct Dot: Equatable {
        var line: PaintLine
        var at: Int
    }

    var dots: [Dot?]

    /// 新打的字先跟着前一个字的样子，和系统的文本控件一样。
    mutating func edit(_ range: Range<Int>, _ count: Int) {
        let near = range.lowerBound > 0 ? dots[range.lowerBound - 1] : nil
        dots.replaceSubrange(range, with: repeatElement(near, count: count))
    }

    mutating func lay(_ lines: [PaintLine]) {
        for line in lines {
            let shape = line.shifted(by: -line.range.lowerBound)
            for at in line.range { dots[at] = Dot(line: shape, at: at - line.range.lowerBound) }
        }
    }

    static func whole(_ text: String, _ select: Range<Int>?) -> Canvas {
        var canvas = Canvas(dots: Array(repeating: nil, count: text.utf16.count))
        canvas.lay(Draft(text).paint(since: 0, select: select).lines)
        return canvas
    }
}

private func shape(_ document: Document) -> [String] {
    zip(document.chunks, document.starts).map { chunk, start in
        "\(start) \(chunk.length) \(chunk.nodes) \(chunk.links) \(chunk.names) \(String(units: chunk.pool)) \(chunk.definitions) \(chunk.strays) \(String(describing: chunk.front))"
    }
}

@Suite struct 随机 {
    @Test(arguments: 0..<6) func 改一处只重算几块_结果和整篇重算完全一样(seed: Int) {
        var dice = Dice(UInt64(seed) &+ 100)
        for _ in 0..<150 {
            var document = Document(dice.scramble(70))
            for _ in 0..<20 {
                let old = document.units, before = String(units: old)
                let start = dice.edge(old), end = dice.chance(0.5) ? dice.edge(old, start, start + 8) : start
                let new = dice.scramble(dice.chance(0.8) ? 2 : 8).units
                document.edit(start..<end, with: new)
                let fresh = Document(String(units: document.units))
                let (got, want) = (shape(document), shape(fresh))
                guard got == want else {
                    let at = zip(got, want).enumerated().first { $1.0 != $1.1 }?.offset ?? min(got.count, want.count)
                    Issue.record(
                        """
                        \(before.debugDescription) 的 \(start)..<\(end) 换成 \(String(units: new).debugDescription)
                        第 \(at) 块：\(at < got.count ? got[at] : "没有")
                        应该是：\(at < want.count ? want[at] : "没有")
                        """)
                    return
                }
            }
        }
    }

    @Test(arguments: 0..<6) func 只涂变了的几行_屏幕上和全部重涂一样(seed: Int) {
        var dice = Dice(UInt64(seed) &+ 200)
        var (redrawn, total) = (0, 0)
        for _ in 0..<60 {
            var text = dice.scramble(60)
            let draft = Draft(text)
            var canvas = Canvas(dots: Array(repeating: nil, count: text.utf16.count)), ticket = 0
            for step in 0..<30 {
                if dice.chance(0.7) {
                    let old = text.units
                    let start = dice.edge(old), end = dice.chance(0.4) ? dice.edge(old, start, start + 6) : start
                    // 有时原样贴回去：文字没变，样子却丢了。
                    let new = dice.chance(0.1) ? Array(old[start..<end]) : dice.scramble(3).units
                    draft.edit(start..<end, with: String(units: new))
                    canvas.edit(start..<end, new.count)
                    text = String(units: old[..<start] + new + old[end...])
                    #expect(draft.text == text)
                } else if dice.chance(0.5), let change = dice.chance(0.5) ? draft.undo() : draft.redo() {
                    var units = text.units
                    for edit in change.edits {
                        units.replaceSubrange(edit.range, with: edit.text.utf16)
                        canvas.edit(edit.range, edit.text.utf16.count)
                    }
                    text = String(units: units)
                    #expect(draft.text == text)
                }
                let units = text.units, one = dice.edge(units), other = dice.chance(0.7) ? one : dice.edge(units)
                let select = dice.chance(0.2) ? nil : min(one, other)..<max(one, other)
                let paint = draft.paint(since: ticket, select: select)
                // 有时候算完已经晚了，这一次不用。
                if step < 29, dice.chance(0.3) { continue }
                canvas.lay(paint.lines)
                ticket = paint.ticket
                let whole = Canvas.whole(text, select)
                if let at = canvas.dots.indices.first(where: { canvas.dots[$0] != whole.dots[$0] }) {
                    Issue.record("\(text.debugDescription)，第 \(at) 个字\n屏幕上 \(String(describing: canvas.dots[at]))\n应该是 \(String(describing: whole.dots[at]))")
                    return
                }
                redrawn += paint.lines.count
                total += Draft(text).paint(since: 0, select: select).lines.count
            }
        }
        #expect(redrawn * 2 < total, "多数时候只重涂一小半：\(redrawn) / \(total)")
    }

    @Test func 乱写也不会出界() {
        var dice = Dice(5)
        for _ in 0..<6000 {
            let text = dice.scramble(24), units = text.units
            func isWhole(_ at: Int) -> Bool { at == units.count || units.indices.contains(at) && units[at] & 0xFC00 != 0xDC00 }
            let caret = dice.edge(units)
            var at = 0
            for line in Draft(text).paint(since: 0, select: caret..<caret).lines {
                #expect(line.range.lowerBound == at, "\(text.debugDescription)")
                at = line.range.upperBound
                func isInside(_ range: Range<Int>) -> Bool {
                    line.range.lowerBound <= range.lowerBound && range.upperBound <= at && isWhole(range.lowerBound) && isWhole(range.upperBound)
                }
                let signs = line.hidden + line.shown
                let good = line.runs.allSatisfy { !$0.range.isEmpty && isInside($0.range) }
                    && zip(line.hidden, line.hidden.dropFirst()).allSatisfy { $0.upperBound < $1.lowerBound }
                    && signs.allSatisfy { !$0.isEmpty && isInside($0) && !units[$0].contains { isNewline($0) } }
                    && line.cells.allSatisfy { isInside($0.range) }
                    && (line.bullet.map { !$0.range.isEmpty && isInside($0.range) } ?? true)
                #expect(good, "\(text.debugDescription) \(line)")
            }
            #expect(at == units.count, "\(text.debugDescription)")

            let found = analyze(text)
            var ranges = found.headings.map(\.range) + found.tags.map(\.range) + found.blocks.map(\.range)
            ranges += found.links.flatMap { [$0.range, $0.targetRange] } + found.tasks.flatMap { [$0.range, $0.mark] }
            ranges += found.front.map { [$0.range] + $0.fields.map(\.range) } ?? []
            #expect(ranges.allSatisfy { $0.upperBound <= units.count && isWhole($0.lowerBound) && isWhole($0.upperBound) }, "\(text.debugDescription)")
        }
    }
}
