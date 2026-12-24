/// 一行一行的事：挪、删、排、去重。
///
/// 没选中就对整篇，选中了只管碰到的行；挪、删、留、再来一行、接起来、加注释只管光标在的行。大小写只改选中的字。
/// 篇末换行后面的空行不算一行，结尾有没有换行、每个地方用的是哪种换行都不变。
public enum LineTool: String, CaseIterable, Sendable {
    case moveUp = "move_up", moveDown = "move_down", duplicate, delete, join
    /// 只留下碰到的行，别的都删掉。
    case keep
    case sort, sortDown = "sort_down", sortNumber = "sort_number", sortNumberDown = "sort_number_down"
    case sortLength = "sort_length", sortLengthDown = "sort_length_down", reverse
    case unique, dropBlank = "drop_blank", trim
    case upper, lower, title
    case tabsToSpaces = "tabs_to_spaces", spacesToTabs = "spaces_to_tabs"
    case comment

    /// 要改哪里，和改完以后的光标。没有要改的是空的。
    ///
    /// `carets` 从前往后排。大文件放在后台算，所在的任务取消了就停下。`language` 是文件的扩展名或者语言的名字，加注释用。
    public func change(in text: [UInt16], carets: [Range<Int>], language: String? = nil) throws(CancellationError) -> TextChange? {
        let result = Document.read(text) { text in
            Result { () throws(CancellationError) in try LineWork(text, carets.map { $0.clamped(to: 0..<text.count) }, isWhole: isWhole).run(self, language) }
        }
        guard let (edits, carets) = try result.get(), !edits.isEmpty else { return nil }
        return TextChange(edits: edits.reversed(), carets: Carets(carets).ranges)
    }

    /// 没选中的时候对整篇。
    private var isWhole: Bool {
        switch self {
        case .moveUp, .moveDown, .duplicate, .delete, .join, .keep, .comment: false
        default: true
        }
    }
}

private struct LineWork {
    struct Line {
        var start: Int
        /// 不含换行符。
        var end: Int
        var next: Int
    }

    /// 改哪里，从前往后排；和改完以后的光标。
    typealias Work = (edits: [TextEdit], carets: [Range<Int>])

    let text: Units
    let carets: [Range<Int>]
    /// 碰到的行，挨着的在一起。
    var blocks: [[Line]] = []
    /// 没选中，对整篇做的。
    let isAll: Bool

    init(_ text: Units, _ carets: [Range<Int>], isWhole: Bool) {
        (self.text, self.carets) = (text, carets)
        isAll = isWhole && carets.allSatisfy(\.isEmpty)
        let starts = Carets.touched(isAll ? [0..<text.count] : carets, text)
        for start in starts where start < text.count {
            let line = line(from: start)
            if blocks.last?.last?.next == start { blocks[blocks.count - 1].append(line) } else { blocks.append([line]) }
        }
    }

    private func line(from start: Int) -> Line {
        let end = text.lineEnd(start)
        return Line(start: start, end: end, next: text.lineAfter(end) ?? end)
    }

    /// 停在这几行里的光标。
    private func own(_ block: [Line]) -> ArraySlice<Range<Int>> {
        carets[carets.partition { $0.lowerBound >= block[0].start }..<carets.partition { $0.lowerBound > block[block.count - 1].end }]
    }

    /// 停在篇末空行上的，哪一行里都没有它。
    private var idle: Range<Int>? { carets.last.flatMap { $0.lowerBound > blocks.last?.last?.end ?? -1 ? $0 : nil } }

    /// 一样一样地做，几十万行的中途不要了就停。
    private func each<T, U>(_ items: some Sequence<T>, _ body: (T) -> U?) throws(CancellationError) -> [U] {
        var out: [U] = [], seen = 0
        for item in items {
            seen += 1
            if seen % 4096 == 0, Task.isCancelled { throw CancellationError() }
            if let new = body(item) { out.append(new) }
        }
        return out
    }

    /// 去掉两头的空白，全是空白的停在行首。
    private func words(_ line: Line) -> Range<Int> {
        let (from, to) = text.trimWhite(line.start, line.end)
        return from < to ? from..<to : line.start..<line.start
    }

    func run(_ tool: LineTool, _ language: String?) throws(CancellationError) -> Work? {
        switch tool {
        case .moveUp: return moved { $0.start > 0 ? line(from: text.lineStart(text.before($0.start))) : nil }
        case .moveDown: return moved(isDown: true) { $0.next < text.count ? line(from: $0.next) : nil }
        case .duplicate: return duplicated()
        case .delete: return deleted()
        case .join: return joined()
        case .keep: return trailing(others())
        case .sort, .sortDown:
            let order = LetterOrder(blocks.lazy.joined().map { UnsafeBufferPointer(start: text.base + $0.start, count: $0.end - $0.start) })
            return try sorted(isDown: tool == .sortDown) { compare($0, $1, order) }
        case .sortNumber, .sortNumberDown: return try sorted(isDown: tool == .sortNumberDown, by: number)
        case .sortLength, .sortLengthDown: return try sorted(isDown: tool == .sortLengthDown, by: length)
        case .reverse: return arranged(blocks.map { $0.reversed() })
        case .unique: return try kept { block throws(CancellationError) in
            var seen = Set<Row>()
            let start = block[0].start, units = Array(UnsafeBufferPointer(start: text.base + start, count: block[block.count - 1].end - start))
            return try each(block) { seen.insert(Row(units: units[$0.start - start..<$0.end - start])).inserted }
        }
        case .dropBlank: return try kept { block throws(CancellationError) in try each(block) { !text.isWhite($0.start, $0.end) } }
        case .trim:
            return trailing(try each(blocks.joined()) { line in
                let end = words(line).upperBound
                return end < line.end ? TextEdit(range: end..<line.end, text: "") : nil
            })
        case .upper: return try lettered { cased($0, { $0 & ~32 }) { $0.uppercased() } }
        case .lower: return try lettered { cased($0, MarkioText.lower) { $0.lowercased() } }
        case .title: return try lettered(titled)
        case .tabsToSpaces: return trailing(try each(blocks.joined(), spaces).flatMap(\.self))
        case .spacesToTabs: return trailing(try each(blocks.joined(), tabs))
        case .comment: return commented(language)
        }
    }

    private func trailing(_ edits: [TextEdit]) -> Work {
        let trail = Trail(edits)
        return (edits, carets.map { trail.place($0.lowerBound)..<trail.place($0.upperBound) })
    }

    // MARK: 换地方

    /// 原来在第几行第几个字，换完还在新的那一行的第几个字。
    private func follow(_ place: Int, _ old: [Line], _ starts: [Int], _ order: [Int]) -> Int {
        let line = max(0, old.partition { $0.start > place } - 1), now = old[order[line]]
        return starts[line] + text.floor(now.start + min(place - old[line].start, now.end - now.start)) - now.start
    }

    /// 这几行按 `order` 重新排，每个位置上的换行符不动。给出新的文字和每一行新的开头。
    private func laid(_ lines: [Line], _ order: [Int]) -> (text: [UInt16], starts: [Int]) {
        var out: [UInt16] = [], starts: [Int] = []
        out.reserveCapacity(lines[lines.count - 1].next - lines[0].start)
        for (place, index) in order.enumerated() {
            starts.append(out.count)
            out += UnsafeBufferPointer(start: text.base + lines[index].start, count: lines[index].end - lines[index].start)
            if place + 1 < order.count { out += UnsafeBufferPointer(start: text.base + lines[place].end, count: lines[place].next - lines[place].end) }
        }
        return (out, starts)
    }

    /// 几行整个和上一行、下一行换位置，光标跟着走。
    private func moved(isDown: Bool = false, _ neighbor: (Line) -> Line?) -> Work? {
        var edits: [TextEdit] = [], out: [Range<Int>] = []
        for block in blocks {
            guard let other = neighbor(isDown ? block[block.count - 1] : block[0]) else { out += own(block); continue }
            let lines = isDown ? block + [other] : [other] + block
            let order = isDown ? [block.count] + Array(0..<block.count) : Array(1...block.count) + [0]
            let (new, starts) = laid(lines, order), start = lines[0].start
            edits.append(TextEdit(range: start..<lines[lines.count - 1].end, text: String(units: new)))
            // 光标在原来的第几行，去找这一行现在在哪里。
            func place(_ at: Int) -> Int {
                if at >= block[block.count - 1].next, at > block[block.count - 1].end { return start + (isDown ? new.count + lines[lines.count - 1].next - lines[lines.count - 1].end : starts[block.count]) }
                let line = max(0, block.partition { $0.start > at } - 1)
                return start + starts[isDown ? line + 1 : line] + at - block[line].start
            }
            out += own(block).map { place($0.lowerBound)..<place($0.upperBound) }
        }
        return (edits, out + [idle].compactMap(\.self))
    }

    /// 重新排过的几段。选中的整行选着，没选中的光标还在第几行第几个字。
    private func arranged(_ news: [[Line]]) -> Work { arranged(zip(blocks, news).map { block, new in new.map { line in block.partition { $0.start >= line.start } } }) }

    private func arranged(_ orders: [[Int]]) -> Work {
        var edits: [TextEdit] = [], out = isAll ? carets : blocks.map { $0[0].start..<$0[$0.count - 1].end }
        for (block, order) in zip(blocks, orders) where order != Array(0..<block.count) {
            let start = block[0].start, end = block[block.count - 1].end, (new, starts) = laid(block, order)
            if isAll { out = carets.map { let at = start + follow($0.lowerBound, block, starts, order); return at..<at } }
            guard !new.elementsEqual(UnsafeBufferPointer(start: text.base + start, count: end - start)) else { continue }
            edits.append(TextEdit(range: start..<end, text: String(units: new)))
        }
        return (edits, out)
    }

    // MARK: 排序

    /// 一样的照原来的先后。`isDown` 的只是反过来比，一样的还是照原来的先后。
    private func sorted(isDown: Bool, _ compare: (Line, Line) -> Int) throws(CancellationError) -> Work {
        var orders: [[Int]] = [], seen = 0
        for block in blocks {
            do {
                orders.append(try block.indices.sorted { one, other in
                    seen += 1
                    if seen % 4096 == 0, Task.isCancelled { throw CancellationError() }
                    let order = compare(block[one], block[other])
                    return order == 0 ? one < other : isDown ? order > 0 : order < 0
                })
            } catch { throw CancellationError() }
        }
        return arranged(orders)
    }

    /// 按每行算出来的一个数排，没有数的放最后。
    private func sorted<T: Comparable>(isDown: Bool, by value: (Line) -> T?) throws(CancellationError) -> Work {
        let values = Dictionary(uniqueKeysWithValues: try each(blocks.joined()) { line in value(line).map { (line.start, $0) } })
        return try sorted(isDown: false) { one, other in
            switch (values[one.start], values[other.start]) {
            case (let a?, let b?): a == b ? 0 : (a < b) == isDown ? 1 : -1
            case (nil, nil): 0
            case (let a, _): a == nil ? 1 : -1
            }
        }
    }

    private func compare(_ one: Line, _ other: Line, _ order: LetterOrder) -> Int {
        let (count, rest) = (one.end - one.start, other.end - other.start)
        let (a, b) = (text.base + one.start, text.base + other.start)
        for at in 0..<min(count, rest) where a[at] != b[at] {
            let (m, n) = (order[a[at]], order[b[at]])
            if m != n { return m < n ? -1 : 1 }
        }
        if count != rest { return count < rest ? -1 : 1 }
        // 只差大小写的，大写在前。
        for at in 0..<count where a[at] != b[at] { return a[at] < b[at] ? -1 : 1 }
        return 0
    }

    /// 这一行头一个数。挨在字后面的横线不是负号，汉字后面的也不是。
    private func number(_ line: Line) -> Double? {
        guard var at = (line.start..<line.end).first(where: { isDigit(text.base[$0]) }) else { return nil }
        let start = at, sign = at - 1, before = sign > line.start ? text.scalar(before: sign).0 : " "
        let isMinus = sign >= line.start && text.base[sign] == u("-") && !before.isWordy && !before.isHanOrKana
        func digits() { while at < line.end, isDigit(text.base[at]) { at += 1 } }
        digits()
        if at + 1 < line.end, text.base[at] == u("."), isDigit(text.base[at + 1]) {
            at += 1
            digits()
        }
        return Double(text.string(start, at)).map { isMinus ? -$0 : $0 }
    }

    /// 看上去有几个字。
    private func length(_ line: Line) -> Int? {
        var (at, count) = (line.start, 0)
        while at < line.end { (at, count) = (text.after(at), count + 1) }
        return count
    }

    // MARK: 增减

    private func duplicated() -> Work? {
        var edits: [TextEdit] = [], out: [Range<Int>] = [], shift = 0
        let newline = text.newline
        for block in blocks {
            let last = block[block.count - 1], hasNewline = last.next > last.end
            let copy = text.string(block[0].start, last.next)
            edits.append(TextEdit(range: last.next..<last.next, text: hasNewline ? copy : newline + copy))
            // 光标到新的那几行上。
            shift += copy.utf16.count + (hasNewline ? 0 : newline.utf16.count)
            out += own(block).map { $0.lowerBound + shift..<$0.upperBound + shift }
        }
        return (edits, out + [idle].compactMap { $0.map { $0.lowerBound + shift..<$0.upperBound + shift } })
    }

    private func deleted() -> Work? {
        let edits = blocks.map { block in
            let last = block[block.count - 1], start = block[0].start
            // 最后一行自己没有换行符，就把上一行的去掉。
            return TextEdit(range: (last.next == last.end && start > 0 ? text.before(start) : start)..<last.next, text: "")
        }
        let trail = Trail(edits)
        let places = carets.map { caret -> Int in
            guard caret != idle else { return trail.place(caret.upperBound) }
            // 留在同一列：下面那一行，没有就上面那一行。
            let block = blocks[blocks.partition { $0[0].start > caret.lowerBound } - 1], last = block[block.count - 1], at = min(caret.upperBound, last.end), column = text.column(of: at, from: text.lineStart(at))
            let start = last.next > last.end ? last.next : block[0].start > 0 ? text.lineStart(text.before(block[0].start)) : text.count
            return trail.place(text.place(column: column, from: start, to: text.lineEnd(start)))
        }
        return (edits, places.map { $0..<$0 })
    }

    /// 没碰到的那几行都去掉。
    private func others() -> [TextEdit] {
        guard let last = blocks.last?.last else { return [] }
        // 末尾去掉的几行，最后一行没有换行符的话，留下的那一行也不要有。
        let rest = (isNewline(text.base[text.count - 1]) ? last.next : last.end)..<text.count
        let gaps = zip([0] + blocks.dropLast().map { $0[$0.count - 1].next }, blocks).map { $0..<$1[0].start }
        return (gaps + [rest]).filter { !$0.isEmpty }.map { TextEdit(range: $0, text: "") }
    }

    /// 只留下 `keeps` 说要的几行。
    private func kept(_ keeps: ([Line]) throws(CancellationError) -> [Bool]) throws(CancellationError) -> Work {
        var edits: [TextEdit] = [], ends: [Int?] = []
        for block in blocks {
            let keeps = try keeps(block), last = block[block.count - 1]
            var gone: Int?
            for (line, isKept) in zip(block, keeps) {
                if !isKept, gone == nil { gone = line.start }
                if isKept, let start = gone { edits.append(TextEdit(range: start..<line.start, text: "")) }
                if isKept { gone = nil }
            }
            let end = keeps.lastIndex(of: true).map { block[$0].end }
            // 末尾去掉的几行，最后一行没有换行符的话，留下的那一行也不要有。
            if let start = gone { edits.append(TextEdit(range: (last.next == last.end ? end ?? start : start)..<last.next, text: "")) }
            ends.append(end)
        }
        let trail = Trail(edits)
        if isAll { return (edits, carets.map { let at = trail.place($0.lowerBound); return at..<at }) }
        return (edits, zip(blocks, ends).map { block, end in
            let start = trail.place(block[0].start)
            return start..<max(start, end.map(trail.place) ?? start)
        })
    }

    private func joined() -> Work? {
        var edits: [TextEdit] = [], junctions: [Int: Int] = [:]
        for block in blocks {
            var lines = block
            if block.count == 1 {
                guard block[0].next < text.count else { continue }
                lines.append(line(from: block[0].next))
            }
            var end = words(lines[0]).upperBound
            if block.count == 1 { junctions[block[0].start] = end }
            for line in lines.dropFirst() {
                let words = words(line)
                guard !words.isEmpty else { continue }
                let isTight = end == lines[0].start || text.scalar(before: end).0.joinsWithoutSpace && text.scalar(at: words.lowerBound).0.joinsWithoutSpace
                edits.append(TextEdit(range: end..<words.lowerBound, text: isTight ? "" : " "))
                end = words.upperBound
            }
            if end < lines[lines.count - 1].end { edits.append(TextEdit(range: end..<lines[lines.count - 1].end, text: "")) }
        }
        let trail = Trail(edits)
        return (edits, carets.map { caret in
            // 没选中的，光标停在接缝那里。
            if caret.isEmpty, let end = junctions[text.lineStart(caret.lowerBound)] { return trail.place(end)..<trail.place(end) }
            return trail.place(caret.lowerBound)..<max(trail.place(caret.lowerBound), trail.place(caret.upperBound))
        })
    }

    // MARK: 改字

    /// 大小写。选中的只改选中的字；没选中就一行行地改，光标还在那一行的第几个字。
    private func lettered(_ change: (Range<Int>) -> [UInt16]) throws(CancellationError) -> Work {
        let ranges = isAll ? blocks.joined().map { $0.start..<$0.end } : carets.filter { !$0.isEmpty }
        let edits = try each(ranges) { range -> TextEdit? in
            let new = change(range)
            return new.elementsEqual(UnsafeBufferPointer(start: text.base + range.lowerBound, count: range.count)) ? nil : TextEdit(range: range, text: String(units: new))
        }
        let trail = Trail(edits)
        var (last, line) = (-1, [UInt16]())
        return (edits, carets.map { caret in
            // 有选中的，没选中的那几个不在改动里，跟着原来的字走。
            guard isAll else { return trail.place(caret.lowerBound)..<trail.place(caret.upperBound) }
            let start = text.lineStart(caret.lowerBound)
            // 几个光标在同一行的，这一行只摆一次。
            if start != last { (last, line) = (start, changed(edits, start, text.lineEnd(caret.lowerBound))) }
            let at = trail.place(start) + line.withUnsafeBufferPointer { units in
                units.baseAddress.map { Units($0, count: units.count).floor(min(caret.lowerBound - start, units.count)) } ?? 0
            }
            return at..<at
        })
    }

    /// 这一行改完是什么。`edits` 从前往后排。
    private func changed(_ edits: [TextEdit], _ from: Int, _ to: Int) -> [UInt16] {
        var (out, at) = ([UInt16](), from)
        for edit in edits[edits.partition { $0.range.lowerBound >= from }...].prefix(while: { $0.range.upperBound <= to }) {
            out += UnsafeBufferPointer(start: text.base + at, count: edit.range.lowerBound - at)
            out += Array(edit.text.utf16)
            at = edit.range.upperBound
        }
        return out + UnsafeBufferPointer(start: text.base + at, count: to - at)
    }

    /// 只有半角字母和汉字的不用问系统，日志、代码差不多都是。
    private func cased(_ range: Range<Int>, _ plain: (UInt16) -> UInt16, _ change: (String) -> String) -> [UInt16] {
        let units = UnsafeBufferPointer(start: text.base + range.lowerBound, count: range.count)
        guard units.allSatisfy({ $0 < 0x80 || (0x3000...0x9FFF).contains($0) || (0xFF01...0xFF20).contains($0) }) else { return change(String(units: units)).units }
        return units.map { isLetter($0) ? plain($0) : $0 }
    }

    /// 每个词的头一个字母大写，别的不动。`don't` 是一个词。
    private func titled(_ range: Range<Int>) -> [UInt16] {
        var out: [UInt16] = [], at = range.lowerBound, isInside = false, isAfterWord = false
        out.reserveCapacity(range.count)
        while at < range.upperBound {
            let (scalar, width) = text.scalar(at: at)
            let isWordy = scalar.isWordy
            if isWordy, !isInside {
                out += scalar.isASCII ? [isLetter(text.base[at]) ? text.base[at] & ~32 : text.base[at]] : scalar.properties.titlecaseMapping.units
            } else {
                for step in 0..<width { out.append(text.base[at + step]) }
            }
            isInside = isWordy || isAfterWord && (scalar == "'" || scalar == "’")
            isAfterWord = isWordy
            at += width
        }
        return out
    }

    private func spaces(_ line: Line) -> [TextEdit] {
        guard text.first(9, from: line.start, to: line.end) != nil else { return [] }
        var edits: [TextEdit] = [], column = 0, from = line.start
        while let at = text.first(9, from: from, to: line.end) {
            column += text.column(of: at, from: from)
            let width = Units.tab - column % Units.tab
            edits.append(TextEdit(range: at..<at + 1, text: String(repeating: " ", count: width)))
            (column, from) = (column + width, at + 1)
        }
        return edits
    }

    /// 只换行首的，字中间的空格是对齐用的。
    private func tabs(_ line: Line) -> TextEdit? {
        let inner = text.skipBlanks(line.start, to: line.end), width = text.column(of: inner, from: line.start)
        let new = String(repeating: "\t", count: width / Units.tab) + String(repeating: " ", count: width % Units.tab)
        return new == text.string(line.start, inner) ? nil : TextEdit(range: line.start..<inner, text: new)
    }

    // MARK: 注释

    private func commented(_ language: String?) -> Work? {
        guard let (open, close) = Source(language).comment else { return nil }
        // 空行不加，也不看它。
        let lines = blocks.joined().compactMap { line -> Range<Int>? in
            let words = words(line)
            return words.isEmpty ? nil : text.skipBlanks(line.start, to: line.end)..<words.upperBound
        }
        func has(_ sign: String, at: Int, to end: Int) -> Bool { at + sign.utf16.count <= end && text.string(at, at + sign.utf16.count) == sign }
        let (head, tail) = (open.utf16.count, close.utf16.count)
        let isDone = lines.allSatisfy { has(open, at: $0.lowerBound, to: $0.upperBound) && $0.count >= head + tail && has(close, at: $0.upperBound - tail, to: $0.upperBound) }
        let margin = lines.map { $0.lowerBound - text.lineStart($0.lowerBound) }.min() ?? 0
        return trailing(lines.flatMap { line -> [TextEdit] in
            let (from, to) = (line.lowerBound, line.upperBound)
            guard isDone else {
                let at = text.lineStart(from) + margin
                return [TextEdit(range: at..<at, text: open + " ")] + (close.isEmpty ? [] : [TextEdit(range: to..<to, text: " " + close)])
            }
            let inner = from + head + (from + head < to - tail && text.base[from + head] == 32 ? 1 : 0)
            let outer = to - tail - (tail > 0 && to - tail > inner && text.base[to - tail - 1] == 32 ? 1 : 0)
            return [TextEdit(range: from..<inner, text: "")] + (close.isEmpty ? [] : [TextEdit(range: outer..<to, text: "")])
        })
    }
}
