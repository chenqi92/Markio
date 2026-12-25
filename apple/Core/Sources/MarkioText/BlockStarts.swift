import Foundation

/// 一行开头的记号能不能开始新的一块。
extension BlockParser {
    /// 从 `line.head` 起认一次。认出来了可能还能接着认：`> - # 标题`。
    mutating func startBlock(isLazy: Bool) -> Bool {
        guard !line.isBlank else { return false }
        guard line.indent < 4 else {
            // 段落的下一行缩进再多也还是那一段。
            guard !isLazy else { return false }
            line.skip(columns: 4)
            push(.code, at: line.offset)
            return true
        }
        let inParagraph = container == .paragraph
        switch line.headUnit {
        case u(">"): return startQuote()
        case u("#"): if startHeading() { return true }
        case u("`"), u("~"): if startFence() { return true }
        case u("$"): if startMath() { return true }
        case u("<"):
            if let type = HTMLScan.blockStart(text, line.head, to: line.end, inParagraph: inParagraph) {
                push(.html, at: line.head, mark: UInt16(type))
                return true
            }
        case u("%"): if startComment() { return true }
        case u("^"): if !inParagraph, startBlockId() { return true }
        case u("["): if startFootnote() { return true }
        case u("="): if inParagraph, underline() { return true }
        case u("-"): if inParagraph && underline() || startRule() || startItem() { return true }
        case u("*"): if startRule() || startItem() { return true }
        case u("_"): if startRule() { return true }
        case u("+"), u("0")...u("9"): if startItem() { return true }
        default: break
        }
        return startTable()
    }

    private mutating func startQuote() -> Bool {
        let start = line.head
        guard let header = Callout.header(text, start, to: line.end) else {
            _ = line.skipQuoteMark()
            push(.quote, at: start)
            return true
        }
        push(.callout, at: start)
        guard !isOver else { return true }
        out.nodes[out.nodes.count - 1].from = Int32(out.chunk.names.count)
        out.chunk.names.append(header.kind)
        let (from, to) = text.trim(header.title, line.end)
        if from < to {
            addLeaf(.calloutTitle, at: from, from: from, to: to)
            // 只有标题的，下一行不写 `>` 也还能接着写。
            opens[opens.count - 1].childEnd = nil
        }
        line.skip(to: line.end)
        return true
    }

    private mutating func startHeading() -> Bool {
        let start = line.head, level = text.run(of: u("#"), at: start)
        guard level <= 6, start + level >= line.end || isBlank(text.base[start + level]) else { return false }
        var (from, to) = text.trim(start + level, line.end)
        // 结尾的一串 `#` 是装饰，前面要隔着空格。
        var sign = to
        while sign > from, text.base[sign - 1] == u("#") { sign -= 1 }
        if sign < to, sign == from || isBlank(text.base[sign - 1]) { (from, to) = text.trim(from, sign) }
        addLeaf(.heading(level: UInt8(level)), at: start, from: from, to: to)
        return true
    }

    /// 段落下面的一行 `===` 或 `---`，上面那一段变成标题。
    private mutating func underline() -> Bool {
        let mark = line.headUnit
        guard line.isBlank(from: line.head + text.run(of: mark, at: line.head)) else { return false }
        let node = opens[depth - 1].node
        // 上面全是链接的定义，那这一行只是文字。
        guard settleDefinitions(of: node).hasContent else { return true }
        out.nodes[node].kind = .heading(level: mark == u("=") ? 1 : 2)
        out.nodes[node].end = Int32(line.end)
        opens.removeLast()
        depth -= 1
        seal(node)
        line.skip(to: line.end)
        return true
    }

    private mutating func startRule() -> Bool {
        guard noRuleBefore <= line.head else { return false }
        let mark = line.headUnit
        var (at, count) = (line.head, 0)
        while at < line.end, text.base[at] == mark || isBlank(text.base[at]) {
            if text.base[at] == mark { count += 1 }
            at += 1
        }
        guard at == line.end, count >= 3 else {
            noRuleBefore = at
            return false
        }
        addLeaf(.rule, at: line.head, from: 0, to: 0)
        return true
    }

    private mutating func startFence() -> Bool {
        let (start, width, mark) = (line.head, line.indent, line.headUnit)
        let length = text.run(of: mark, at: start)
        guard length >= 3 else { return false }
        if mark == u("`"), text.first(mark, from: start + length, to: line.end) != nil { return false }
        push(.code, at: start, width: width, mark: mark, length: length)
        guard !isOver else { return true }
        let info = text.trim(start + length, line.end)
        out.fences.append(.init(node: out.nodes.count - 1, mark: mark, length: length, info: info))
        line.skip(to: line.end)
        return true
    }

    private mutating func startMath() -> Bool {
        guard line.isMathFence, mathCloses() else { return false }
        push(.math, at: line.head, width: line.indent)
        if !isOver { line.skip(to: line.end) }
        return true
    }

    /// 没有结尾的 `$$` 会把后面整篇都吞进公式，正在输入时尤其明显，所以先看看有没有结尾。
    private mutating func mathCloses() -> Bool {
        // 段落、表格、列表会为它让开，要在它们外面找。
        var outer = depth
        while outer > 0, !opens[outer - 1].kind.holdsBlocks { outer -= 1 }
        let owner = outer == 0 ? -1 : opens[outer - 1].node
        if let unclosedMath, unclosedMath.node == owner, line.start < unclosedMath.end {
            if owner == -1 { out.chunk.hasOpenMath = true }
            return false
        }
        let here = line
        defer { line = here }
        while line.next < text.count {
            if outer == 0 {
                // 外面没有别的，直接找下一个记号，不用一行行地认。
                guard let sign = text.first(u("$"), from: line.next, to: text.count) else { break }
                var start = sign
                while start > line.next, !isNewline(text.base[start - 1]) { start -= 1 }
                line.next = start
            }
            line.read()
            guard match(outer, looksAhead: true) == outer else {
                unclosedMath = (owner, line.start)
                return false
            }
            if line.isMathFence { return true }
        }
        unclosedMath = (owner, .max)
        if outer == 0 { out.chunk.hasOpenMath = true }
        return false
    }

    static func isBlockIdUnit(_ unit: UInt16) -> Bool {
        (unit >= u("a") && unit <= u("z")) || (unit >= u("A") && unit <= u("Z")) || (unit >= u("0") && unit <= u("9")) || unit == u("-")
    }

    static func findPercentClose(_ units: Units, from: Int, to: Int) -> Int? {
        var i = from
        while i + 1 < to {
            if units.base[i] == u("\\") { i += 2; continue }
            if units.base[i] == u("%"), units.base[i + 1] == u("%") { return i }
            i += 1
        }
        return nil
    }

    private mutating func startComment() -> Bool {
        guard text[line.head + 1] == u("%") else { return false }
        if let close = Self.findPercentClose(text, from: line.head + 2, to: line.end) {
            guard text.skipBlanks(close + 2, to: line.end) == line.end else { return false }
            addLeaf(.comment, at: line.head, from: 0, to: 0)
            return true
        }
        push(.comment, at: line.head)
        if !isOver { line.skip(to: line.end) }
        return true
    }

    private mutating func startBlockId() -> Bool {
        let from = line.head + 1
        var to = from
        while to < line.end, Self.isBlockIdUnit(text.base[to]) { to += 1 }
        guard to > from, text.skipBlanks(to, to: line.end) == line.end else { return false }
        let name = text.string(from, to)
        addLeaf(.blockId, at: line.head, from: 0, to: 0)
        if !isOver {
            out.nodes[out.nodes.count - 1].from = Int32(out.chunk.names.count)
            out.chunk.names.append(name)
        }
        return true
    }

    private mutating func startFootnote() -> Bool {
        let start = line.head
        guard text[start + 1] == u("^"), depth < Self.deepest else { return false }
        var at = start + 2
        while at < line.end, text.base[at] != u("]"), !isBlank(text.base[at]) { at += 1 }
        guard at > start + 2, at < line.end, text.base[at] == u("]"), text[at + 1] == u(":") else { return false }
        line.skip(to: at + 2)
        line.skip(to: line.head)
        push(.footnote, at: start)
        guard !isOver else { return true }
        let name = text.string(start + 2, at)
        out.nodes[out.nodes.count - 1].from = Int32(out.chunk.names.count)
        out.chunk.names.append(name)
        out.chunk.notes.append(name)
        return true
    }

    // MARK: 列表

    private mutating func startItem() -> Bool {
        guard depth < Self.deepest, let (length, mark) = itemMark() else { return false }
        let (start, margin) = (line.head, line.indent)
        line.skip(to: start + length)
        // 记号后面空一到四格都算记号的，再多就是缩进的代码，只算一格。
        let after = line
        while line.column - after.column <= 5, line.offset < line.end, isBlank(text.base[line.offset]) { line.skipBlank() }
        var gap = line.column - after.column
        if !(1..<5).contains(gap) || line.offset >= line.end {
            line = after
            if gap > 0 { line.skipBlank() }
            gap = 1
        }
        if !(container == .list && opens[depth - 1].mark == mark) { push(.list, at: start, mark: mark) }
        if !isOver { push(.item, at: start, width: margin + length + gap) }
        return true
    }

    /// 列表记号有多长，是哪一种。
    private func itemMark() -> (length: Int, mark: UInt16)? {
        let start = line.head
        var at = start
        while at < line.end, at - start < 9, isDigit(text.base[at]) { at += 1 }
        let digits = at - start
        let mark = at < line.end ? text.base[at] : 0
        if digits > 0 { guard mark == u(".") || mark == u(")") else { return nil } }
        at += 1
        guard at >= line.end || isBlank(text.base[at]) else { return nil }
        if container == .paragraph {
            // 空着的一项、不从 1 开始的，不能打断一段。
            guard !line.isBlank(from: at) else { return nil }
            guard digits == 0 || Int(text.string(start, start + digits)) == 1 else { return nil }
        }
        return (at - start, mark)
    }

    // MARK: 表格

    private mutating func startTable() -> Bool {
        if container == .table {
            addRow(from: line.head, to: line.end, isHead: false)
            line.skip(to: line.end)
            return true
        }
        guard container == .paragraph, !opens[depth - 1].isTried else { return false }
        guard let aligns = Table.aligns(text, line.head, to: line.end) else { return false }
        let node = opens[depth - 1].node
        let first = Int(out.nodes[node].from), head = out.segments[out.segments.count - 1]
        guard Table.cells(text, head.from, to: head.to).count == aligns.count else {
            opens[depth - 1].isTried = true
            return false
        }
        // 表头是段落的最后一行，再上面的还是一段。
        if out.segments.count - first > 1 {
            out.nodes[node].end = Int32(out.segments[out.segments.count - 2].to)
            out.segments.removeLast()
            seal(node)
        } else {
            out.nodes.removeLast()
            out.segments.removeLast()
        }
        opens.removeLast()
        append(.table, head.from, line.end)
        opens.append(Open(node: out.nodes.count - 1, kind: .table, line: line.start))
        self.aligns = aligns
        addRow(from: head.from, to: head.to, isHead: true)
        line.skip(to: line.end)
        return true
    }

    private mutating func addRow(from: Int, to: Int, isHead: Bool) {
        let row = out.nodes.count
        append(.row(isHead: isHead), from, to)
        let cells = Table.cells(text, from, to: to)
        for (index, cell) in cells.enumerated() {
            append(.cell(index < aligns.count ? aligns[index] : .start), cell.from, cell.to)
            // 格子里的 `\|` 是一条普通的竖线，写在代码里也一样。
            var from = text.skipBlanks(cell.from, to: cell.to), at = from
            while at < cell.to {
                if text.base[at] == u("\\") {
                    if at + 1 < cell.to, text.base[at + 1] == u("|") {
                        out.segments.append(Segment(from: from, to: at, endsLine: false))
                        from = at + 1
                    }
                    at += 1
                }
                at += 1
            }
            out.segments.append(Segment(from: from, to: cell.to, endsLine: false))
            seal(out.nodes.count - 1)
        }
        // 少写的几格补成空的。
        for index in cells.count..<max(cells.count, aligns.count) where out.nodes.count < 200_000 {
            let end = cells.last?.to ?? to
            append(.cell(aligns[index]), end, end)
            seal(out.nodes.count - 1)
        }
        seal(row)
        let table = opens[opens.count - 1].node
        out.nodes[table].end = Int32(line.end)
    }
}
