import Foundation
import Testing
@testable import MarkioText

/// 一层一层比：块的结构、画出来的样子。
private func shape(_ document: Document) -> [String] {
    zip(document.chunks, document.starts).map { chunk, start in
        "\(start) \(chunk.length) \(chunk.nodes) \(chunk.links) \(chunk.names) \(String(units: chunk.pool)) \(chunk.definitions) \(chunk.strays) \(String(describing: chunk.front))"
    }
}

@Suite struct 几处一起改 {
    @Test(arguments: 0..<6) func 只重算碰到的几块_结果和从头解析一样(seed: Int) {
        var dice = Dice(UInt64(seed) &+ 300)
        for _ in 0..<120 {
            var document = Document(dice.scramble(90))
            for _ in 0..<10 {
                let old = document.units, patches = dice.patches(old, 12) { $0.scramble($0.chance(0.8) ? 2 : 6).units }
                document.edit(patches)
                let (got, want) = (shape(document), shape(Document(String(units: document.units))))
                guard got == want else {
                    let at = zip(got, want).enumerated().first { $1.0 != $1.1 }?.offset ?? min(got.count, want.count)
                    Issue.record(
                        """
                        \(String(units: old).debugDescription) 改了 \(patches.map { "\($0.at)..<\($0.end) \(String(units: $0.new).debugDescription)" })
                        第 \(at) 块：\(at < got.count ? got[at] : "没有")
                        应该是：\(at < want.count ? want[at] : "没有")
                        """)
                    return
                }
            }
        }
    }

    @Test func 隔得远的几处_中间的块原样接着用() {
        let page = (0..<200).map { "## 第 \($0) 节\n\n一段话。\n" }.joined(separator: "\n")
        var document = Document(page)
        let before = document.chunks, places = [3, 900, 1800].map { document.starts[document.starts.last(at: $0)] + 1 }
        document.edit(places.map { Step.Patch(at: $0, old: [], new: "茶".units) })
        let kept = document.chunks.filter { chunk in before.contains { $0 === chunk } }.count
        #expect(document.chunks.count == before.count && kept >= before.count - 9)
    }

    @Test func 一起改算一步_撤销重做光标都放回原处() {
        for isPlain in [false, true] {
            let draft = Draft("甲\n\n乙\n\n丙\n", isPlain: isPlain)
            let change = TextChange(edits: [TextEdit(range: 6..<7, text: ""), TextEdit(range: 0..<1, text: "一二")], carets: [2..<2, 7..<7])
            draft.edit(change, from: [0..<1, 6..<7])
            #expect(draft.text == "一二\n\n乙\n\n\n")
            #expect(draft.undo() == TextChange(edits: [TextEdit(range: 7..<7, text: "丙"), TextEdit(range: 0..<2, text: "甲")], carets: [0..<1, 6..<7]))
            #expect(draft.redo()?.carets == change.carets && draft.text == "一二\n\n乙\n\n\n")
            #expect(draft.undo() != nil && !draft.canUndo && draft.text == "甲\n\n乙\n\n丙\n")
        }
    }

    @Test func 几个光标连着打的字算一步() {
        let draft = Draft("a\nb\n", isPlain: true)
        var carets = Carets([1..<1, 3..<3]), now = 100.0
        draft.clock = { now }
        for letter in ["(", "x", "y"] {
            now += 0.2
            _ = draft.act(.type(letter), &carets)
        }
        _ = draft.act(.delete(.left), &carets)
        #expect(draft.text == "a(x)\nb(x)\n")
        #expect(draft.undo()?.carets == [1..<1, 3..<3] && draft.text == "a\nb\n" && !draft.canUndo)
        #expect(draft.redo()?.carets == [3..<3, 8..<8] && draft.text == "a(x)\nb(x)\n")
        now += 0.2
        _ = draft.act(.paste("z"), &carets)
        #expect(draft.undo() != nil && draft.text == "a(x)\nb(x)\n", "粘贴另算一步")
    }
}

@Suite struct 只当一串字 {
    @Test func 不涂也不管加粗_只管回车和成对() {
        let draft = Draft("  # 茶\n(", isPlain: true)
        #expect(draft.isPlain && draft.paint(since: 0, select: 0..<0).lines.isEmpty && draft.lines(in: 0..<5).isEmpty)
        #expect(draft.press(.strong, select: 2..<3) == nil && draft.press(.backspace, select: 7..<7) == nil)
        #expect(draft.press(.enter, select: 5..<5) == TextChange(edits: [TextEdit(range: 5..<5, text: "\n  ")], select: 8..<8))
        draft.edit(10..<10, with: ")")
        #expect(draft.press(.backspace, select: 10..<10) == TextChange(edits: [TextEdit(range: 9..<11, text: "")], select: 9..<9))
        #expect(draft.text == "  # 茶\n  \n")
    }

    /// 每一步的文字、行号都和从头来的一样，撤销到底回到原来。
    @Test func 随便改随便撤() {
        var dice = Dice(51)
        for round in 0..<150 {
            let start = dice.scramble(30), draft = Draft(start, isPlain: round % 3 > 0)
            var units = start.units, carets = dice.carets(units)
            for _ in 0..<20 {
                if dice.chance(0.3) { carets = dice.carets(units) }
                let change: TextChange?
                switch dice.roll(0...6) {
                case 0:
                    let from = dice.edge(units), to = dice.edge(units, from, from + 4), new = dice.scramble(2)
                    draft.edit(from..<to, with: new)
                    change = TextChange(edits: [TextEdit(range: from..<to, text: new)])
                case 1:
                    let patches = dice.patches(units, 5) { $0.scramble(2).units }
                    let edits = patches.reversed().map { TextEdit(range: $0.at..<$0.end, text: String(units: $0.new)) }
                    draft.edit(TextChange(edits: edits))
                    change = TextChange(edits: edits)
                case 2: change = draft.undo()
                case 3: change = draft.redo()
                case 4:
                    let step = CaretStep.allCases.randomElement(using: &dice)!
                    change = draft.act([.move(step), .select(step), .delete(step), .addBelow, .next, .all].randomElement(using: &dice)!, &carets)
                default: change = draft.act([.type("茶"), .type("("), .type("\""), .enter, .paste("a\nb"), .tab, .backTab].randomElement(using: &dice)!, &carets)
                }
                for edit in change?.edits ?? [] { units.replaceSubrange(edit.range, with: edit.text.utf16) }
                #expect(draft.units == units)
                // 有时取一次整篇，看只换掉改过的那段对不对；行号也是，有时才用到。
                if dice.chance(0.5) { #expect(draft.text.utf16.elementsEqual(units)) }
                if dice.chance(0.5) { #expect(draft.lines == LineIndex(units)) }
                if let change, !change.edits.isEmpty { carets = Carets(change.carets.isEmpty ? [dice.edge(units)..<units.count] : change.carets) }
            }
            while draft.undo() != nil {}
            #expect(draft.text.utf16.elementsEqual(start.utf16))
        }
    }

    /// 界面按位置改字，切开了一个占两个位置的，取出来的整篇也还是对的。
    @Test func 切成两半的字() {
        let draft = Draft("a🍵茶🍵b", isPlain: true)
        for (range, new) in [(1..<2, "x"), (4..<4, "水"), (0..<1, ""), (4..<5, "🍵")] {
            draft.edit(range, with: new)
            #expect(draft.text == String(units: draft.units))
        }
        while draft.undo() != nil { #expect(draft.text == String(units: draft.units)) }
        #expect(draft.text == "a🍵茶🍵b")
    }

    @Test func 文字改短了_留着的光标不出界() throws {
        var carets = Carets([2..<3, 9..<12])
        #expect(carets.act(.type("x"), in: "abc".units) == TextChange(edits: [TextEdit(range: 2..<3, text: "x")], select: 3..<3))
        carets = Carets([9..<9])
        #expect(Draft("- 茶", isPlain: true, language: "md").act(.enter, &carets).edits == [TextEdit(range: 3..<3, text: "\n- ")])
        #expect(try LineTool.upper.change(in: "abc".units, carets: [2..<9])?.edits == [TextEdit(range: 2..<3, text: "C")])
    }

    @Test func 光标怎么动都不出界() {
        var dice = Dice(61)
        for _ in 0..<400 {
            let units = dice.scramble(14).units
            var carets = Carets((0..<dice.roll(1...4)).map { _ in let at = dice.edge(units); return at..<at })
            for _ in 0..<8 {
                let step = CaretStep.allCases.randomElement(using: &dice)!, other = CaretStep.allCases.randomElement(using: &dice)!
                let box = CaretAction.column(line: dice.roll(0...4), column: dice.roll(0...6), toLine: dice.roll(0...4), toColumn: dice.roll(0...6))
                let action = [.move(step), .select(other), .addAbove, .addBelow, .next, .all, .split, .single, box].randomElement(using: &dice)!
                #expect(carets.act(action, in: units).edits.isEmpty)
                let ranges = carets.ranges
                #expect(!ranges.isEmpty && carets.all.indices.contains(carets.main))
                #expect(ranges.allSatisfy { range in [range.lowerBound, range.upperBound].allSatisfy { $0 == units.count || units.indices.contains($0) && units[$0] & 0xFC00 != 0xDC00 } })
                #expect(zip(ranges, ranges.dropFirst()).allSatisfy { $0.upperBound < $1.lowerBound || $0.upperBound == $1.lowerBound && !$0.isEmpty && !$1.isEmpty }, "\(ranges)")
            }
        }
    }
}

@Suite struct 拆成编码 {
    @Test func 自己拆的和系统拆的一样() {
        var dice = Dice(71)
        // 每一种字节数的头尾都有。
        let edges = [0x00, 0x7F, 0x80, 0x7FF, 0x800, 0xD7FF, 0xE000, 0xFFFD, 0xFFFF, 0x10000, 0x103FF, 0x10400, 0x1F375, 0x10FFFF].map { String(Unicode.Scalar($0)!) } + ["abcdefgh", "abcdefghi"]
        for _ in 0..<2000 {
            let text = (0..<dice.roll(0...12)).map { _ in edges.randomElement(using: &dice)! }.joined()
            #expect(text.units == Array(text.utf16))
        }
        #expect(edges.joined().units(spare: 9) == Array(edges.joined().utf16) && String(units: [0xD83C, 97]).units == [0xFFFD, 97])
    }
}

#if !DEBUG
/// 界限是约定里写的 3 倍。约定里没有写的，只看有没有慢得离谱。
@Suite(.serialized) struct 大文件多快 {
    /// 20 MB，每行都不一样，先后是乱的。
    static let log = (0..<210_000).map { line in
        let id = line * 7919 % 210_000 + 100_000
        return "2026-12-23 \(id % 14 + 10):15:36.\(id % 900 + 100) INFO  worker-\(id % 9) request id=\(id) path=/api/items status=200 took=\(id % 90 + 10)ms\n"
    }.joined()

    static let page = String(repeating: "## 一节\n\n一段**字**，里面有[链接](a.md)。\n\n- 甲\n- 乙\n\n", count: 15_000)

    private func most(_ times: Int, _ limit: Duration, _ name: Comment, _ work: (Int) throws -> Void) rethrows {
        let clock = ContinuousClock(), spent = try (0..<times).map { index in try clock.measure { try work(index) } }.sorted()
        #expect(spent[times / 2] < limit, name)
        print("\(name)：中位 \(spent[times / 2])，最慢 \(spent[times - 1])")
    }

    @Test func 打开和按键() {
        most(3, .seconds(1), "20 MB 打开") { _ in _ = Draft(Self.log, isPlain: true) }
        let units = Self.log.units
        most(5, .milliseconds(150), "20 MB 数行") { _ in _ = LineIndex(units) }
        let draft = Draft(Self.log, isPlain: true)
        for at in [5, units.count / 2, units.count - 5] {
            most(40, .milliseconds(9), "20 MB 里 \(at) 处按一个键") { index in
                draft.edit(at + index..<at + index, with: "x")
                _ = draft.lines.line(at: at)
            }
        }
    }

    @Test func 一千个光标打字() {
        for (name, draft) in [("20 MB 日志", Draft(Self.log, isPlain: true)), ("1 MB 日志", Draft(String(Self.log.prefix(1_000_000)), isPlain: true)), ("1 MB Markdown", Draft(Self.page))] {
            let lines = draft.lines
            var carets = Carets((0..<1000).map { let at = lines.start(of: $0 * (lines.count / 1000)); return at..<at })
            most(20, .milliseconds(150), "\(name)，1000 个光标打一个字") { _ in _ = draft.act(.type("x"), &carets) }
        }
    }

    @Test func 一兆的Markdown() {
        let draft = Draft(Self.page), middle = draft.units.count / 2
        most(3, .milliseconds(600), "1 MB Markdown 打开") { _ in _ = Draft(Self.page).paint(since: 0, select: 0..<0, first: 0..<4000) }
        var ticket = draft.paint(since: 0, select: middle..<middle, first: 0..<4000).ticket
        most(20, .milliseconds(48), "1 MB Markdown 按一个键") { index in
            draft.edit(middle + index..<middle + index, with: "x")
            ticket = draft.paint(since: ticket, select: middle + index + 1..<middle + index + 1).ticket
        }
    }

    @Test func 整篇换掉() {
        let changed = ["一行": "x" + Self.log, "每一行": Self.log.replacingOccurrences(of: "INFO", with: "DEBUG")]
        for (name, new) in changed {
            let draft = Draft(Self.log, isPlain: true)
            most(1, .seconds(10), "20 MB 换掉\(name)") { _ in _ = draft.replace(with: new) }
            #expect(draft.text == new)
        }
    }

    @Test func 整篇做一件事() throws {
        let units = Self.log.units, lines = LineIndex(units)
        for language in ["swift", "md"] { try most(3, .seconds(2), "20 MB 折叠 \(language)") { _ in _ = try Folding.all(in: units, lines: lines, language: language) } }
        for tool in LineTool.allCases { try most(1, .seconds(10), "20 MB \(tool)") { _ in _ = try tool.change(in: units, carets: [0..<0], language: "swift") } }
        let names = (0..<50_000).map { "第\($0 * 7919 % 50_000)节 茶叶.md" }
        most(3, .milliseconds(900), "5 万个名字排先后") { _ in _ = Natural.sorted(names) { $0 } }
    }
}
#endif

/// 长文只画了开头，后半截没画过就在别处被改掉了。
struct UnseenTests {
    @Test func 没画过的旧块不拿新的原文去算() {
        let head = "# 开头\n\n一段\n\n", tail = "```swift\n" + String(repeating: "let a = 1 // 很长的一块代码\n", count: 20_000) + "```\n"
        let draft = Draft(head + "中间\n\n" + tail), big = draft.document.chunks.first { $0.length > 100_000 }
        let first = draft.paint(since: 0, select: nil, first: 0..<head.utf16.count)
        #expect(big?.isPainted == false)
        let count = draft.text.utf16.count
        draft.edit(head.utf16.count..<count, with: "\n短\n")
        let next = draft.paint(since: first.ticket, select: nil)
        #expect(big?.isPainted == false, "旧的那一大块比现在的整篇还长，照它去读会读到外面去")
        // 新的几行一定要画到。
        let units = Array(draft.text.utf16), place = units.count - 2
        #expect(next.lines.contains { $0.range.contains(place) })
    }
}
