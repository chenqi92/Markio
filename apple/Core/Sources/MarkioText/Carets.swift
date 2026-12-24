/// 往哪里走。删到哪里也用它。
public enum CaretStep: String, CaseIterable, Sendable {
    case left, right, up, down, top, bottom
    case wordLeft = "word_left", wordRight = "word_right", lineStart = "line_start", lineEnd = "line_end"
}

/// 源码视图里能对光标做的事。
public enum CaretAction: Equatable, Sendable {
    case move(CaretStep)
    /// 按住 Shift 走：光标动，另一头不动。
    case select(CaretStep)
    /// 键盘上打的。单个的括号、引号自动成对，选中了就包起来。
    case type(String)
    /// 原样放进去。几行正好对几个光标，就一行一个。
    case paste(String)
    /// 有选中的只删选中的。
    case delete(CaretStep)
    case enter, tab, backTab
    /// 每个光标的上一行、下一行也加一个。
    case addAbove, addBelow
    /// 从一个角拖到另一个角，行和列都从 0 数起，列可以超过这一行的长短。
    case column(line: Int, column: Int, toLine: Int, toColumn: Int)
    /// 没选中就选中光标挨着的词，选中了就把下一处一样的也选上。
    case next
    /// 一样的全选上。
    case all
    /// 跨几行的选区拆成每行一个。
    case split
    /// 回到一个。本来就是一个的，不再选着。
    case single
    /// 全选。
    case everything
}

/// 一篇里的几个光标。从前往后排，互不重叠，至少有一个。
public struct Carets: Equatable, Sendable {
    public struct Caret: Equatable, Sendable {
        /// 选区不动的那一头。
        public var anchor: Int
        /// 光标。
        public var head: Int
        /// 上下走的时候原本在第几列，经过短的一行也还记得。
        var column: Int?

        public init(anchor: Int, head: Int) { (self.anchor, self.head) = (anchor, head) }

        public var range: Range<Int> { min(anchor, head)..<max(anchor, head) }
    }

    public private(set) var all: [Caret]
    /// 最后加上的是第几个。画面跟着它走，回到一个时留下它。
    public private(set) var main: Int
    /// 从光标挨着的词选起的，接着找的也得是整个词。
    private var isWord = false

    /// 光标在每一段的末尾。
    public init(_ ranges: [Range<Int>]) {
        (all, main) = ([], 0)
        settle(ranges.isEmpty ? [Caret(anchor: 0, head: 0)] : ranges.map { Caret(anchor: $0.lowerBound, head: $0.upperBound) }, main: ranges.count - 1)
    }

    public init(_ carets: [Caret], main: Int? = nil) {
        (all, self.main) = ([], 0)
        settle(carets.isEmpty ? [Caret(anchor: 0, head: 0)] : carets, main: main ?? carets.count - 1)
    }

    public var ranges: [Range<Int>] { all.map(\.range) }

    /// 选中的字，几段的一段一行，拷贝时用。
    public func words(in text: [UInt16]) -> String {
        ranges.filter { !$0.isEmpty }.map { String(units: text[$0]) }.joined(separator: "\n")
    }

    /// 排好，碰到一起的并成一个：重叠的、光标正好贴着选区的。
    private mutating func settle(_ carets: [Caret], main: Int) {
        var out: [Caret] = [], own = 0
        for index in carets.indices.sorted(by: { (carets[$0].range.lowerBound, carets[$0].range.upperBound) < (carets[$1].range.lowerBound, carets[$1].range.upperBound) }) {
            let caret = carets[index], range = caret.range
            if let last = out.last?.range, range.lowerBound < last.upperBound || range.lowerBound == last.upperBound && (range.isEmpty || last.isEmpty) {
                let end = max(last.upperBound, range.upperBound), isBackward = out[out.count - 1].head < out[out.count - 1].anchor || caret.head < caret.anchor
                out[out.count - 1] = isBackward ? Caret(anchor: end, head: last.lowerBound) : Caret(anchor: last.lowerBound, head: end)
                if last == range { out[out.count - 1].column = caret.column }
            } else {
                out.append(caret)
            }
            if index == main { own = out.count - 1 }
        }
        (all, self.main) = (out, own)
    }

    /// 文字在别处改短了，留着的光标不能出界。
    mutating func clamp(to count: Int) {
        guard all[all.count - 1].range.upperBound > count else { return }
        settle(all.map { Caret(anchor: min($0.anchor, count), head: min($0.head, count)) }, main: main)
    }

    // MARK: 做一件事

    /// 做一个动作，自己跟着变，给出要改哪里。只挪光标的没有要改的。`language` 是文件的扩展名或者语言的名字。
    public mutating func act(_ action: CaretAction, in text: [UInt16], language: String? = nil) -> TextChange {
        clamp(to: text.count)
        let edits = act(action, text, Source(language), { LineIndex(text) })
        return TextChange(edits: edits.reversed(), carets: ranges)
    }

    /// 要改的从前往后排。行号用到才算。
    mutating func act(_ action: CaretAction, _ units: [UInt16], _ source: Source, _ lines: () -> LineIndex) -> [TextEdit] {
        if action != .next, action != .all { isWord = false }
        switch action {
        case .next, .all: seek(action, units)
        case .column(let line, let column, let toLine, let toColumn):
            let lines = lines()
            Document.read(units) { box($0, lines, (line, column), (toLine, toColumn)) }
        default: return Document.read(units) { act(action, $0, source) }
        }
        return []
    }

    private mutating func act(_ action: CaretAction, _ text: Units, _ source: Source) -> [TextEdit] {
        switch action {
        case .move(let step): settle(all.map { Self.moved($0, step, text, isSelecting: false) }, main: main)
        case .select(let step): settle(all.map { Self.moved($0, step, text, isSelecting: true) }, main: main)
        case .type(let words): return put(all.map { source.type(words, over: $0, in: text) })
        case .paste(let words): return put(pasted(words, text))
        case .delete(let step): return put(all.map { Swap($0.range.isEmpty ? Self.reach($0.head, step, text) : $0.range, "") })
        case .enter:
            let newline = text.newline
            return put(all.map { source.enter($0.range, in: text, newline) })
        case .tab, .backTab: return tab(text, source, isDeeper: action == .tab)
        case .addAbove: add(.up, text)
        case .addBelow: add(.down, text)
        case .split: settle(all.flatMap { Self.lines(of: $0, text) }, main: all[...main].reduce(-1) { $0 + Self.lines(of: $1, text).count })
        case .single:
            let own = all[main]
            settle([all.count > 1 || own.range.isEmpty ? own : Caret(anchor: own.head, head: own.head)], main: 0)
        case .everything: settle([Caret(anchor: 0, head: text.count)], main: 0)
        case .next, .all, .column: break
        }
        return []
    }

    // MARK: 改

    /// 一个光标要换掉的一段，和改完以后它在新字里的哪里。
    struct Swap {
        var range: Range<Int>
        var text: String
        var anchor: Int
        var head: Int

        /// 光标停在新字后面。
        init(_ range: Range<Int>, _ text: String) {
            let count = text.utf16.count
            self.init(range, text, anchor: count, head: count)
        }

        init(_ range: Range<Int>, _ text: String, anchor: Int, head: Int) { (self.range, self.text, self.anchor, self.head) = (range, text, anchor, head) }
    }

    /// 从前往后一处一处换。两个光标要删的叠在一起，就当一处删。
    private mutating func put(_ swaps: [Swap]) -> [TextEdit] {
        var tidy: [Swap] = [], own = 0
        for (index, var swap) in swaps.enumerated() {
            // 往前删的一段，可能把前面好几处都盖住了。
            while let last = tidy.last, swap.range.lowerBound < last.range.upperBound {
                swap.range = min(last.range.lowerBound, swap.range.lowerBound)..<max(last.range.upperBound, swap.range.upperBound)
                tidy.removeLast()
            }
            tidy.append(swap)
            own = index == main ? tidy.count - 1 : min(own, tidy.count - 1)
        }
        var shift = 0
        settle(tidy.map { swap in
            let start = swap.range.lowerBound + shift
            shift += swap.text.utf16.count - swap.range.count
            return Caret(anchor: start + swap.anchor, head: start + swap.head)
        }, main: own)
        return tidy.filter { !$0.range.isEmpty || !$0.text.isEmpty }.map { TextEdit(range: $0.range, text: $0.text) }
    }

    private func pasted(_ words: String, _ text: Units) -> [Swap] {
        let plain = words.evenLines
        var lines = plain.split(separator: "\n", omittingEmptySubsequences: false).map(String.init)
        if lines.count > 1, lines.last == "" { lines.removeLast() }
        if all.count > 1, lines.count == all.count { return zip(all, lines).map { Swap($0.range, $1) } }
        let whole = plain.replacingOccurrences(of: "\n", with: text.newline)
        return all.map { Swap($0.range, whole) }
    }

    private mutating func tab(_ text: Units, _ source: Source, isDeeper: Bool) -> [TextEdit] {
        let unit = source.unit(near: all[0].head, in: text)
        let isWide = all.contains { text.lineEnd($0.range.lowerBound) < $0.range.upperBound }
        if isDeeper, !isWide {
            return put(all.map { Swap($0.range, unit == "\t" ? unit : String(repeating: " ", count: unit.count - text.column(of: $0.range.lowerBound, from: text.lineStart($0.range.lowerBound)) % unit.count)) })
        }
        var edits: [TextEdit] = []
        for start in Self.touched(ranges, text) {
            let inner = text.skipBlanks(start, to: text.lineEnd(start))
            if isDeeper {
                if inner < text.count, !isNewline(text.base[inner]) { edits.append(TextEdit(range: start..<start, text: unit)) }
            } else if inner > start {
                let width = text.base[start] == 9 ? 1 : min(text.run(of: 32, at: start), unit == "\t" ? Units.tab : unit.count)
                edits.append(TextEdit(range: start..<start + width, text: ""))
            }
        }
        follow(edits)
        return edits
    }

    /// 改的不是光标那里，光标跟着原来的字走。
    private mutating func follow(_ edits: [TextEdit]) {
        let trail = Trail(edits)
        settle(all.map { Caret(anchor: trail.place($0.anchor), head: trail.place($0.head)) }, main: main)
    }

    /// 碰到的几行各从哪里开始。选到下一行开头为止的，不算碰到下一行。
    static func touched(_ ranges: [Range<Int>], _ text: Units) -> [Int] {
        var starts: [Int] = []
        for range in ranges {
            var start = text.lineStart(range.lowerBound)
            while true {
                if start > starts.last ?? -1 { starts.append(start) }
                guard let next = text.lineAfter(text.lineEnd(start)), next < range.upperBound else { break }
                start = next
            }
        }
        return starts
    }

    // MARK: 走

    private static func moved(_ caret: Caret, _ step: CaretStep, _ text: Units, isSelecting: Bool) -> Caret {
        let range = caret.range
        var head = caret.head
        if !isSelecting, !range.isEmpty {
            switch step {
            case .left: return Caret(anchor: range.lowerBound, head: range.lowerBound)
            case .right: return Caret(anchor: range.upperBound, head: range.upperBound)
            case .up: head = range.lowerBound
            case .down: head = range.upperBound
            default: break
            }
        }
        var out = caret
        if step == .up || step == .down {
            let start = text.lineStart(head), column = caret.column ?? text.column(of: head, from: start)
            out.column = column
            out.head = vertical(start, step, column, text) ?? (step == .up ? 0 : text.count)
        } else {
            (out.head, out.column) = (place(head, step, text), nil)
        }
        if !isSelecting { out.anchor = out.head }
        return out
    }

    /// 上一行、下一行的这一列在哪里。没有这一行就是空的。
    private static func vertical(_ start: Int, _ step: CaretStep, _ column: Int, _ text: Units) -> Int? {
        guard let line = step == .up ? (start > 0 ? text.lineStart(text.before(start)) : nil) : text.lineAfter(text.lineEnd(start)) else { return nil }
        return text.place(column: column, from: line, to: text.lineEnd(line))
    }

    private static func place(_ at: Int, _ step: CaretStep, _ text: Units) -> Int {
        switch step {
        case .left: return text.before(at)
        case .right: return text.after(at)
        case .wordLeft: return text.wordBefore(at)
        case .wordRight: return text.wordAfter(at)
        case .lineStart:
            // 先到缩进后面，已经在那里就到最前面。
            let start = text.lineStart(at), inner = text.skipBlanks(start, to: text.lineEnd(start))
            return at == inner ? start : inner
        case .lineEnd: return text.lineEnd(at)
        case .top, .up: return 0
        case .bottom, .down: return text.count
        }
    }

    /// 从光标往那边删，删掉哪一段。
    private static func reach(_ at: Int, _ step: CaretStep, _ text: Units) -> Range<Int> {
        if step == .left, Source.isPair(around: at, in: text) { return at - 1..<at + 1 }
        let end = switch step {
        case .lineStart: text.isLineStart(at) ? text.before(at) : text.lineStart(at)
        case .lineEnd: text.lineEnd(at) == at ? text.after(at) : text.lineEnd(at)
        default: place(at, step, text)
        }
        return min(at, end)..<max(at, end)
    }

    // MARK: 加几个

    private mutating func add(_ step: CaretStep, _ text: Units) {
        var out = all, own = main
        for (index, caret) in all.enumerated() {
            let start = text.lineStart(caret.head), column = caret.column ?? text.column(of: caret.head, from: start)
            out[index].column = column
            guard let head = Self.vertical(start, step, column, text) else { continue }
            let line = text.lineStart(caret.anchor)
            let anchor = caret.range.isEmpty ? head : Self.vertical(line, step, text.column(of: caret.anchor, from: line), text) ?? head
            var next = Caret(anchor: anchor, head: head)
            next.column = column
            out.append(next)
            // 往下加的画面跟着最下面那个，往上加的跟着最上面那个。
            if step == .down || own < all.count { own = out.count - 1 }
        }
        settle(out, main: own)
    }

    private static func lines(of caret: Caret, _ text: Units) -> [Caret] {
        let range = caret.range
        guard text.lineEnd(range.lowerBound) < range.upperBound else { return [caret] }
        return touched([range], text).map { start in
            let (from, to) = (max(start, range.lowerBound), min(text.lineEnd(start), range.upperBound))
            return caret.head < caret.anchor ? Caret(anchor: to, head: from) : Caret(anchor: from, head: to)
        }
    }

    /// 两个角之间，每一行的这几列。不够长的行跳过。
    private mutating func box(_ text: Units, _ lines: LineIndex, _ from: (line: Int, column: Int), _ to: (line: Int, column: Int)) {
        let last = lines.count - 1, (start, end) = (min(max(from.line, 0), last), min(max(to.line, 0), last))
        var out: [Caret] = []
        for line in stride(from: start, through: end, by: start <= end ? 1 : -1) {
            let start = lines.start(of: line), end = text.lineEnd(start)
            // 左边那一列够不到的不要。
            guard text.column(of: end, from: start) >= min(from.column, to.column) else { continue }
            out.append(Caret(anchor: text.place(column: from.column, from: start, to: end), head: text.place(column: to.column, from: start, to: end)))
        }
        if out.isEmpty {
            let place = text.lineEnd(lines.start(of: end))
            out = [Caret(anchor: place, head: place)]
        }
        settle(out, main: out.count - 1)
    }

    // MARK: 一样的

    private mutating func seek(_ action: CaretAction, _ units: [UInt16]) {
        func select(_ range: Range<Int>) -> Caret { Caret(anchor: range.lowerBound, head: range.upperBound) }
        let words = Document.read(units) { text in all.map { $0.range.isEmpty ? text.word(at: $0.head).map(select) ?? $0 : $0 } }
        if words != all {
            isWord = all[main].range.isEmpty
            settle(words, main: main)
            if action == .next { return }
        }
        let own = all[main], held = ranges
        guard !own.range.isEmpty, let finder = try? Finder(Query(String(units: units[own.range]), isCaseSensitive: true, isWholeWord: isWord)) else { return }
        // 只在还没选上的几段里找。从最后加的那个往后，到底了绕回来。
        if action == .all {
            let hits = (try? finder.all(in: units, within: [0..<own.range.lowerBound, own.range.upperBound..<units.count])) ?? []
            settle(hits.map { select($0.range) } + [own], main: hits.count)
        } else {
            let gaps = zip([0] + held.map(\.upperBound), held.map(\.lowerBound) + [units.count]).map { $0..<$1 }
            guard let next = try? finder.all(in: units, within: Array(gaps[(main + 1)...] + gaps[...main]), most: 1).first else { return }
            settle(all + [select(next.range)], main: all.count)
        }
    }
}

/// 改完以后，原来在一处的光标到了哪里。正好插在光标上的，光标在新字后面。
struct Trail {
    /// 从前往后排，互不重叠。
    private let edits: [TextEdit]
    /// 每一处前面一共多了几个字，最后多一个总数。
    private let shifts: [Int]

    init(_ edits: [TextEdit]) {
        self.edits = edits
        shifts = edits.reduce(into: [0]) { $0.append($0[$0.count - 1] + $1.text.utf16.count - $1.range.count) }
    }

    func place(_ at: Int) -> Int {
        let next = edits.partition { $0.range.upperBound > at }
        guard next < edits.count, edits[next].range.lowerBound < at else { return at + shifts[next] }
        return edits[next].range.lowerBound + shifts[next] + edits[next].text.utf16.count
    }
}
