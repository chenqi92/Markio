import Foundation

/// 全篇写了哪些定义：引用式链接和脚注。
struct Names: Equatable {
    var links: [String: Target] = [:]
    var notes: Set<String> = []
}

/// 认一段内容里的强调、链接、代码和公式。
///
/// 先从头到尾扫一遍，把整段的（代码、公式、双链）记成 `pieces`，成对的（强调、链接）记成
/// `marks`，剩下的空隙就是文字。最后按位置排成树。
struct InlineParser {
    let source: Units
    let names: Names
    var chunk = Chunk()
    /// 这一块在整篇里的起点。
    var start = 0

    /// 正在认的内容。多半就是原文里的一段；分了几行、去掉过前缀的才另抄一份。
    var text: Units
    var content = Content()
    /// `text` 是原文里的一段时，从哪里开始。
    var shift: Int?
    var at = 0

    var pieces: [Piece] = []
    var marks: [Mark] = []
    var signs: [Sign] = []
    var lastSign = -1
    var brackets: [Bracket] = []
    /// 每种记号往前找到哪里为止，和排树时还没走完的几层。放在外面是为了不必每段都要一次内存。
    var floors = [Int](repeating: 0, count: 24)
    var open: [(mark: Mark, node: Int)] = []
    /// 外面这几个方括号里面已经有链接了，不能再当链接。
    var deadBrackets = 0
    var entities: [(start: Int, end: Int, text: String)] = []
    var hasMail = false

    /// 找过一遍没有结尾的几种写法，后面不用再找。
    private var ticks: [Int: Int]?
    var unclosed: Set<UInt16> = []

    /// 不能再分的一段。`start` 到 `end` 是它占的地方，`from`、`to` 是内容。
    struct Piece {
        var kind: Kind
        var start: Int
        var end: Int
        var from: Int
        var to: Int
        var link = 0
    }

    /// 有头有尾、里面还有东西的一段。
    struct Mark {
        var kind: Kind
        var start: Int
        var from: Int
        var to: Int
        var end: Int
        var link = 0
    }

    struct Bracket {
        var isImage: Bool
        var start: Int
        var from: Int
        /// 开始时已经有几个强调记号。
        var signs: Int
        var hasInner = false
    }

    init(_ source: Units, names: Names) { (self.source, self.names, text) = (source, names, source) }

    /// 认 `segments` 这几行，结果接在 `chunk.nodes` 后面。`skipping` 是开头已经用掉的几个字。
    mutating func parse(_ segments: ArraySlice<Segment>, skipping: Int = 0) {
        guard let first = segments.first, let last = segments.last else { return }
        if Content.isContiguous(segments, in: source) {
            shift = first.from
            run(Units(source.base + first.from, count: last.to - first.from), from: skipping)
        } else {
            shift = nil
            content.fill(segments, from: source)
            let units = content.units
            units.withUnsafeBufferPointer { run(Units($0.baseAddress!, count: $0.count), from: skipping) }
        }
    }

    private mutating func run(_ units: Units, from: Int) {
        text = Units(units.base, count: units.trim(from, units.count).1)
        at = from
        (lastSign, deadBrackets, hasMail, ticks) = (-1, 0, false, nil)
        pieces.removeAll(keepingCapacity: true)
        marks.removeAll(keepingCapacity: true)
        signs.removeAll(keepingCapacity: true)
        brackets.removeAll(keepingCapacity: true)
        if !entities.isEmpty { entities.removeAll() }
        if !unclosed.isEmpty { unclosed.removeAll() }
        while at < text.count {
            let unit = text.base[at]
            if Self.isSpecial(unit) { step(unit) } else { at += 1 }
        }
        pairSigns(from: 0)
        trailingBlockId(from: from)
        emit(from: from)
    }

    /// `\n \ & < * _ ~ = $ % [ ] ! : w @` 和反引号。
    @inline(__always) private static func isSpecial(_ unit: UInt16) -> Bool {
        guard unit < 128 else { return false }
        let low: UInt64 = 1 << 10 | 1 << 37 | 1 << 38 | 1 << 60 | 1 << 42 | 1 << 61 | 1 << 36 | 1 << 33 | 1 << 58
        let high: UInt64 = 1 << 28 | 1 << 31 | 1 << 62 | 1 << 27 | 1 << 29 | 1 << 32 | 1 << 55 | 1 << 0
        return (unit < 64 ? low >> UInt64(unit) : high >> UInt64(unit - 64)) & 1 == 1
    }

    private mutating func step(_ unit: UInt16) {
        let start = at
        switch unit {
        case 10: lineBreak()
        case u("\\"): backslash()
        case u("`"): if !code() { at = start + text.run(of: unit, at: start) }
        case u("%"): if !comment() { at = start + 1 }
        case u("$"): if !math() { at = max(at, start + 1) }
        case u("&"):
            if let entity = Entity.scan(text, at, to: text.count) {
                at += entity.length
                entities.append((start, at, entity.text))
            } else {
                at += 1
            }
        case u("<"): if !angle() { at = start + 1 }
        case u("*"), u("_"), u("~"), u("="): sign(unit)
        case u("["): if text[at + 1] != u("[") || !wiki(isEmbed: false) { openBracket(isImage: false) }
        case u("!"):
            if text[at + 1] != u("[") || text[at + 2] == u("^") {
                at += 1
            } else if text[at + 2] != u("[") || !wiki(isEmbed: true) {
                openBracket(isImage: true)
            }
        case u("]"): closeBracket()
        case u(":"), u("w"): if !bareLink() { at = start + 1 }
        default:
            hasMail = true
            at += 1
        }
    }

    // MARK: 换行和转义

    private mutating func lineBreak() {
        let floor = max(pieces.last?.end ?? 0, entities.last?.end ?? 0)
        var start = at
        while start > floor, isSpace(text.base[start - 1]) { start -= 1 }
        let isHard = at > 1 && text.base[at - 1] == 32 && text.base[at - 2] == 32
        let newline = at
        at = text.skipBlanks(at + 1, to: text.count)
        pieces.append(Piece(kind: isHard ? .hardBreak : .softBreak, start: start, end: at, from: newline, to: newline + 1))
    }

    private mutating func backslash() {
        let start = at, next = text[at + 1]
        if next == 10, at + 1 < text.count {
            at = text.skipBlanks(at + 2, to: text.count)
            pieces.append(Piece(kind: .hardBreak, start: start, end: at, from: start + 1, to: start + 2))
        } else if isPunctuation(next) {
            at += 2
            pieces.append(Piece(kind: .escape, start: start, end: at, from: start + 1, to: at))
        } else {
            at += 1
        }
    }

    // MARK: 代码和公式

    /// 从 `from` 起找一样长的一串反引号，返回它的开头。
    private mutating func closingTicks(_ length: Int, from: Int) -> Int? {
        if let ticks, ticks[length, default: -1] < from { return nil }
        var at = from, seen: [Int: Int] = [:]
        while let tick = text.first(u("`"), from: at, to: text.count) {
            let run = text.run(of: u("`"), at: tick)
            if run == length { return tick }
            seen[run] = tick
            at = tick + run
        }
        if ticks == nil { ticks = seen }
        return nil
    }

    private mutating func comment() -> Bool {
        guard text[at + 1] == u("%"), let close = BlockParser.findPercentClose(text, from: at + 2, to: text.count) else { return false }
        let start = at
        at = close + 2
        pieces.append(Piece(kind: .commentSpan, start: start, end: at, from: start + 2, to: close))
        return true
    }

    private mutating func trailingBlockId(from minStart: Int) {
        let end = text.count
        var floor = max(minStart, max(pieces.last?.end ?? 0, entities.last?.end ?? 0))
        for mark in marks where mark.end > floor { floor = mark.end }
        var i = end
        while i > floor, BlockParser.isBlockIdUnit(text.base[i - 1]) { i -= 1 }
        guard i < end, i > floor, text.base[i - 1] == u("^") else { return }
        let caret = i - 1
        if caret > floor, isSpace(text.base[caret - 1]) {
            var ws = caret - 1
            while ws > floor, isSpace(text.base[ws - 1]) { ws -= 1 }
            guard ws > minStart else { return }
            pieces.append(Piece(kind: .blockIdSpan, start: ws, end: end, from: caret + 1, to: end))
        } else if let last = pieces.last, (last.kind == .softBreak || last.kind == .hardBreak), last.end == caret, last.start > minStart {
            pieces[pieces.count - 1] = Piece(kind: .blockIdSpan, start: last.start, end: end, from: caret + 1, to: end)
        }
    }

    private mutating func code() -> Bool {
        let start = at, length = text.run(of: u("`"), at: at)
        guard let close = closingTicks(length, from: at + length) else { return false }
        at = close + length
        let (from, to) = inner(start + length, close)
        pieces.append(Piece(kind: .codeSpan, start: start, end: at, from: from, to: to))
        return true
    }

    /// 两头各有一个空格的，那是为了隔开反引号，不算内容。
    private func inner(_ from: Int, _ to: Int) -> (Int, Int) {
        let isPadded = to - from > 1 && isBreakOrSpace(text.base[from]) && isBreakOrSpace(text.base[to - 1])
        guard isPadded, (from..<to).contains(where: { !isBreakOrSpace(text.base[$0]) }) else { return (from, to) }
        return (from + 1, to - 1)
    }

    private func isBreakOrSpace(_ unit: UInt16) -> Bool { unit == 32 || unit == 10 }

    private mutating func math() -> Bool {
        let start = at, length = text.run(of: u("$"), at: at)
        if length == 1, text[at + 1] == u("`") {
            let ticks = text.run(of: u("`"), at: at + 1), from = at + 1 + ticks
            guard let close = closingTicks(ticks, from: from), text[close + ticks] == u("$") else { return false }
            at = close + ticks + 1
            let (innerFrom, innerTo) = inner(from, close)
            pieces.append(Piece(kind: .mathSpan(isDisplay: false), start: start, end: at, from: innerFrom, to: innerTo))
            return true
        }
        let from = at + length
        guard length <= 2, let close = closingDollars(length, from: from), 
            length == 2 ? text.trim(from, close).0 < close : !isProse(from, close)
        else {
            // 只当前面这几个是文字，后面的可能是真公式的开头。
            at = from
            return false
        }
        at = close + length
        pieces.append(Piece(kind: .mathSpan(isDisplay: length == 2), start: start, end: at, from: from, to: close))
        return true
    }

    private func closingDollars(_ length: Int, from: Int) -> Int? {
        if length == 1, isSpace(text[from]) { return nil }
        var at = from
        while let sign = text.first(u("$"), from: at, to: text.count) {
            if length == 1, isSpace(text.base[sign - 1]) { return nil }
            var slashes = sign
            while slashes > from, text.base[slashes - 1] == u("\\") { slashes -= 1 }
            if (sign - slashes) % 2 == 1 { at = sign + 1; continue }
            let run = min(length, text.run(of: u("$"), at: sign))
            // `$5 和 $10`：后面跟着数字的不是结尾。
            if length == 1, isDigit(text[sign + 1]) { return nil }
            if run == length { return sign }
            at = sign + run
        }
        return nil
    }

    /// 两个 `$` 之间的是不是一句普通的话：“$5，比 US$ 便宜”。
    ///
    /// 有任何 TeX 记号就当公式；没有记号而夹着中文标点，或者以数字开头又含汉字的，当普通文字。
    /// `$速度$`、`$10 km$` 这类拿不准的仍算公式。
    private func isProse(_ from: Int, _ to: Int) -> Bool {
        var at = from, first: UInt16?, hasSign = false, hasWord = false
        while at < to {
            let unit = text.base[at]
            // `\$5` 写的就是钱，不是 TeX 命令。
            if unit == u("\\"), at + 1 < to, text.base[at + 1] == u("$") { at += 2; continue }
            if first == nil { first = unit }
            switch unit {
            case u("\\"), u("^"), u("_"), u("="), u("{"), u("}"), u("<"), u(">"): return false
            case 0..<128: break
            default:
                let scalar = text.scalar(at: at).0
                hasSign = hasSign || scalar.isCJKPunctuation
                hasWord = hasWord || scalar.isHanOrKana || scalar.isHangul
            }
            at += 1
        }
        return hasSign || hasWord && first.map(isDigit) == true
    }
}
