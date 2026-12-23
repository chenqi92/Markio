import Foundation
import Testing
@testable import MarkioText

/// 时间由测试说了算的一篇。
private final class Desk {
    let draft: Draft
    var now = 100.0

    init(_ text: String) {
        draft = Draft(text)
        draft.clock = { [unowned self] in now }
    }

    /// 一个字一个字地打，每个字隔 `gap` 秒。
    func type(_ words: String, at: Int, gap: Double = 0.2) {
        var at = at
        for letter in words {
            now += gap
            draft.edit(at..<at, with: String(letter))
            at += letter.utf16.count
        }
    }
}

@Suite struct 撤销 {
    @Test func 连着打的字算一步() {
        let desk = Desk("茶"), draft = desk.draft
        #expect(!draft.canUndo && !draft.canRedo && draft.undo() == nil && draft.redo() == nil)
        desk.type("经之源😀", at: 1)
        #expect(draft.text == "茶经之源😀")
        #expect(draft.undo() == TextChange(edits: [TextEdit(range: 1..<6, text: "")], select: 1..<1))
        #expect(draft.text == "茶" && !draft.canUndo && draft.canRedo)
        #expect(draft.redo() == TextChange(edits: [TextEdit(range: 1..<1, text: "经之源😀")], select: 6..<6))
        #expect(draft.text == "茶经之源😀")
    }

    @Test func 停下来_换了位置_按了键_都另起一步() {
        let desk = Desk(""), draft = desk.draft
        desk.type("甲乙", at: 0)
        desk.now += 1.5
        desk.type("丙", at: 2)
        desk.type("丁", at: 0)
        _ = draft.press(.enter, select: 4..<4)
        desk.type("戊", at: 6)
        #expect(draft.text == "丁甲乙丙\n\n戊")
        var seen: [String] = []
        while draft.undo() != nil { seen.append(draft.text) }
        #expect(seen == ["丁甲乙丙\n\n", "丁甲乙丙", "甲乙丙", "甲乙", ""])
        while draft.redo() != nil {}
        #expect(draft.text == "丁甲乙丙\n\n戊")
    }

    @Test func 打字中间退格也在同一步里() {
        let desk = Desk("茶"), draft = desk.draft
        desk.type("精", at: 1)
        draft.edit(1..<2, with: "")
        desk.type("经", at: 1)
        #expect(draft.text == "茶经")
        #expect(draft.undo() != nil && draft.text == "茶" && !draft.canUndo)
    }

    @Test func 撤销以后再写就没有重做了() {
        let desk = Desk(""), draft = desk.draft
        desk.type("甲", at: 0)
        _ = draft.undo()
        desk.type("乙", at: 0)
        #expect(!draft.canRedo && draft.text == "乙")
    }

    @Test func 整篇换掉只动不一样的地方() {
        let draft = Draft("甲\n\n乙\n\n丙\n")
        #expect(draft.replace(with: "甲\n\n乙\n\n丙\n") == nil && !draft.canUndo)
        let change = draft.replace(with: "甲一\n\n乙\n\n丙丁\n")
        #expect(change?.edits == [TextEdit(range: 7..<7, text: "丁"), TextEdit(range: 1..<1, text: "一")])
        #expect(draft.text == "甲一\n\n乙\n\n丙丁\n")
        _ = draft.undo()
        #expect(draft.text == "甲\n\n乙\n\n丙\n" && !draft.canUndo)
    }

    @Test func 重音换了写法也算换了() {
        let draft = Draft("Caf\u{e9} 茶\n")
        let change = draft.replace(with: "Cafe\u{301} 茶\n")
        #expect(change?.edits.map(\.range) == [3..<4])
        #expect(Array(draft.text.utf16) == Array("Cafe\u{301} 茶\n".utf16))
        _ = draft.undo()
        #expect(Array(draft.text.utf16) == Array("Caf\u{e9} 茶\n".utf16))
    }

    @Test func 随便改随便换随便撤_文字一直对得上() {
        var dice = Dice(11)
        for _ in 0..<120 {
            let desk = Desk(dice.scramble(40)), draft = desk.draft
            var history = [draft.text], at = 0
            for _ in 0..<25 {
                var screen = draft.text.units
                let change: TextChange?
                switch dice.roll(0...5) {
                case 0, 1:
                    let start = dice.edge(screen), end = dice.edge(screen, start, start + 5), new = dice.scramble(3)
                    desk.now += 10
                    draft.edit(start..<end, with: new)
                    change = start == end && new.isEmpty ? nil : TextChange(edits: [TextEdit(range: start..<end, text: new)])
                case 2: change = draft.replace(with: dice.scramble(40))
                case 3: change = draft.undo().map { at -= 2; return $0 }
                case 4: change = draft.redo()
                default:
                    let caret = dice.edge(screen)
                    change = draft.press(.enter, select: caret..<caret).flatMap { $0.edits.isEmpty ? nil : $0 }
                }
                guard let change else { continue }
                for edit in change.edits { screen.replaceSubrange(edit.range, with: edit.text.utf16) }
                #expect(screen == draft.document.units)
                at += 1
                if at < history.count, history[at] == draft.text { continue }
                history = Array(history[..<at]) + [draft.text]
            }
            while draft.undo() != nil {}
            #expect(draft.text == history[0])
            while draft.redo() != nil {}
            #expect(draft.text == history[history.count - 1] || at < history.count - 1)
        }
    }
}

@Suite struct 分段涂 {
    private static let text = (0..<60).map { "## 第 \($0) 节\n\n**一**句话，[[别处]]。\n\n- 甲\n- 乙\n\n| 名 | 数 |\n| --- | --- |\n| 茶 | \($0) |\n" }.joined(separator: "\n")

    @Test(arguments: [1, 7, 300, 5000]) func 一段一段取的合起来和整篇一样(_ step: Int) {
        let draft = Draft(Self.text), whole = Draft(Self.text).paint(since: 0, select: 3..<3).lines
        var lines = draft.paint(since: 0, select: 3..<3, first: 0..<step).lines
        #expect(lines.count < whole.count || step >= draft.text.utf16.count)
        while let end = lines.last?.range.upperBound, end < draft.text.utf16.count {
            let more = draft.lines(in: end..<min(end + step, draft.text.utf16.count))
            #expect(more.first?.range.lowerBound == end)
            guard !more.isEmpty else { return }
            lines += more
        }
        // 篇末的空行里没有字，不用涂。
        #expect(lines.filter { !$0.range.isEmpty } == whole.filter { !$0.range.isEmpty })
    }

    @Test func 只涂了开头也接得上后面的改动() {
        let draft = Draft(Self.text), count = draft.text.utf16.count
        var paint = draft.paint(since: 0, select: nil, first: 0..<50)
        draft.edit(count - 3..<count - 3, with: "改")
        #expect(draft.lines(in: 0..<10).isEmpty)
        paint = draft.paint(since: paint.ticket, select: nil)
        #expect(paint.lines.map(\.range).contains { $0.contains(count - 3) } && paint.lines.count < 8)
        #expect(draft.lines(in: 0..<count + 1) == Draft(draft.text).paint(since: 0, select: nil).lines)
    }

    @Test func 空的一篇() {
        let draft = Draft("")
        #expect(draft.paint(since: 0, select: nil, first: 0..<0).lines == Draft("").paint(since: 0, select: nil).lines)
        #expect(draft.lines(in: 0..<100).count == draft.paint(since: 0, select: nil).lines.count)
    }
}
