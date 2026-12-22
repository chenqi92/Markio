import Foundation

/// 回车、退格、Tab。
extension Page {
    func enter(_ select: Range<Int>) -> Typed? {
        let at = line(at: select.lowerBound), line = self[at]
        // 光标在记号前面，或者选了几行，都照平常的来。
        guard select.lowerBound >= line.inner, select.upperBound <= line.tail else { return nil }
        if line.isTable { return nextRow(at) }
        if line.isVerbatim {
            let indent = string(line.inner, min(text.skipBlanks(line.inner, to: line.tail), select.lowerBound))
            return .put(newline + margin(line, to: line.inner) + indent, select)
        }
        if isEmpty(line) { return leave(at, select) }
        if let bullet = line.bullet {
            let sign = string(bullet.range.lowerBound, bullet.range.upperBound)
            var typed = Typed.put(newline + string(line.start, bullet.range.lowerBound) + Self.next(sign, bullet.kind), select)
            if bullet.kind == .number { typed.edits += renumbered(after: at) }
            return typed
        }
        // 另起一段要空一行。还在引用、列表里，新的一段也留在里面。
        let margin = margin(line, to: line.inner)
        return .put(newline + (line.quote > 0 ? margin.trimmedEnd : "") + newline + margin, select)
    }

    /// 下一项的记号。勾过的任务，下一项是没勾的。
    private static func next(_ sign: String, _ kind: PaintBullet.Kind) -> String {
        switch kind {
        case .dot: return sign
        case .task: return sign.prefix { $0 != "[" } + "[ ] "
        case .number:
            let digits = sign.prefix(while: \.isNumber)
            return "\((Int(digits) ?? 0) + 1)" + sign.dropFirst(digits.count)
        }
    }

    /// 中间多了一项，后面原来接着数的跟着加一。
    private func renumbered(after at: Int) -> [TextEdit] {
        func number(_ line: Line) -> (range: Range<Int>, value: Int)? {
            guard let bullet = line.bullet, bullet.kind == .number else { return nil }
            let start = bullet.range.lowerBound
            var end = start
            while end < bullet.range.upperBound, isDigit(text.base[end]) { end += 1 }
            return Int(string(start, end)).map { (start..<end, $0) }
        }
        let first = self[at]
        guard var last = number(first)?.value else { return [] }
        var edits: [TextEdit] = [], next = itemEnd(at)
        while next < count {
            let line = self[next]
            guard line.quote == first.quote, line.level == first.level, let it = number(line), it.value == last + 1 else { break }
            last = it.value
            edits.append(TextEdit(range: it.range, text: String(last + 1)))
            next = itemEnd(next)
        }
        return edits
    }

    /// 空着的一项、空着的一行引用里又按了回车：退出一层。
    private func leave(_ at: Int, _ select: Range<Int>) -> Typed? {
        let line = self[at]
        if line.bullet != nil { return outdent(at, select) ?? dropSign(at, select) }
        return line.quote > 0 ? dropQuote(at, select) : nil
    }

    func backspace(_ select: Range<Int>) -> Typed? {
        guard select.isEmpty else { return nil }
        let caret = select.lowerBound, at = line(at: caret), line = self[at]
        if line.isTable {
            // 格子的开头再往前就是竖线，删了整张表会散。
            guard let cell = line.look.cells.firstIndex(where: { $0.range.lowerBound == caret }) else { return nil }
            let end = cell > 0 ? line.look.cells[cell - 1].range.upperBound : caret
            return .go(end..<end)
        }
        if caret == line.inner, line.bullet != nil { return outdent(at, select) ?? dropSign(at, select) }
        if case .heading = line.kind, caret > line.inner {
            let sign = text.trim(line.inner, caret).1
            if text.run(of: u("#"), at: line.inner) >= sign - line.inner {
                return .keeping([TextEdit(range: line.inner..<caret, text: "")], select)
            }
        }
        if caret == line.inner, line.quote > 0, line.level == 0 { return dropQuote(at, select) }
        // 上面隔着一个空行就是另一段，一次并过去。
        guard caret == line.start, at >= 2, self[at - 1].kind == .gap, !line.isVerbatim else { return nil }
        let above = self[at - 2]
        let isText = if case .heading = above.kind { true } else { above.kind == .body || above.kind == .blank }
        guard line.isBlank || isText, !above.isVerbatim, !above.isTable else { return nil }
        return .keeping([TextEdit(range: above.tail..<caret, text: "")], select)
    }

    /// 列表里换一层，表格里换一格，代码里缩进。别处什么也不做：正文行首的空格会把一段变成代码。
    func tab(_ select: Range<Int>, isDeeper: Bool) -> Typed? {
        let at = line(at: select.lowerBound), line = self[at]
        if line.isTable { return nextCell(at, select.lowerBound, isForward: isDeeper) ?? .go(select) }
        if line.isVerbatim { return shiftCode(select, isDeeper) }
        let moved = item(of: at).flatMap { isDeeper ? indent($0, select) : outdent($0, select) }
        return moved ?? .go(select)
    }

    /// 代码里没选字就在光标处空出四格，选了就整行整行地挪。
    private func shiftCode(_ select: Range<Int>, _ isDeeper: Bool) -> Typed {
        let step = 4
        if isDeeper, select.isEmpty { return .put(String(repeating: " ", count: step), select) }
        let edits = (line(at: select.lowerBound)...line(at: select.upperBound)).compactMap { at -> TextEdit? in
            let line = self[at], inner = line.inner
            guard line.isVerbatim else { return nil }
            if isDeeper { return isEmpty(line) ? nil : TextEdit(range: inner..<inner, text: String(repeating: " ", count: step)) }
            let width = inner < line.tail && text.base[inner] == 9 ? 1 : min(text.run(of: 32, at: inner), step, line.tail - inner)
            return width > 0 ? TextEdit(range: inner..<inner + width, text: "") : nil
        }
        return .keeping(edits, select)
    }

    // MARK: 列表里换一层

    /// 整项连同下面的往里一层，成为上一项的下级。
    private func indent(_ item: Int, _ select: Range<Int>) -> Typed? {
        guard let before = self.item(before: item), let bullet = self[before].bullet, let own = self[item].bullet else { return nil }
        // 上一项的正文从哪里开始，这一项的记号就放到哪里。任务的方框不算。
        let sign = string(bullet.range.lowerBound, bullet.range.upperBound)
        let width = String(repeating: " ", count: sign.prefix { $0 != "[" }.utf16.count)
        let margin = own.range.lowerBound - self[item].start
        let edits = (item..<itemEnd(item)).compactMap { at -> TextEdit? in
            let line = self[at]
            guard !line.isBlank else { return nil }
            // 后几行放在外层的记号和缩进后面。
            let place = at == item ? own.range.lowerBound : min(line.start + margin, line.inner)
            return TextEdit(range: place..<place, text: width)
        }
        return .keeping(edits, select)
    }

    /// 往外一层。已经在最外面就是空的。
    private func outdent(_ item: Int, _ select: Range<Int>) -> Typed? {
        let line = self[item]
        guard let bullet = line.bullet else { return nil }
        // 上一层的记号在第几个字，就退到那里。
        var outer: Int?
        for at in (0..<item).reversed() {
            let above = self[at]
            guard above.quote >= line.quote else { break }
            guard above.level < line.level, let sign = above.bullet else { continue }
            outer = sign.range.lowerBound - above.start
            break
        }
        let own = bullet.range.lowerBound - line.start
        guard let outer, own > outer else { return nil }
        let edits = (item..<itemEnd(item)).compactMap { at -> TextEdit? in
            let line = self[at]
            guard !line.isBlank else { return nil }
            let end = line.start + own, start = end - (own - outer)
            let gone = text.skipBlanks(start, to: max(start, min(end, line.tail)))
            return gone > start ? TextEdit(range: start..<gone, text: "") : nil
        }
        return .keeping(edits, select)
    }

    /// 去掉记号，变成普通的一段。上面还有别的项时要空一行，不然会算作上一项的后半段。
    private func dropSign(_ at: Int, _ select: Range<Int>) -> Typed? {
        let line = self[at]
        guard let bullet = line.bullet else { return nil }
        let follows = at > 0 && self[at - 1].level > 0 && !self[at - 1].isBlank
        let margin = string(line.start, bullet.range.lowerBound)
        let gap = follows ? margin.trimmedEnd + newline + margin : margin
        return .keeping([TextEdit(range: line.start..<bullet.range.upperBound, text: gap)], select)
    }

    /// 去掉最里面一层引用。
    private func dropQuote(_ at: Int, _ select: Range<Int>) -> Typed? {
        let line = self[at], head = string(line.start, line.inner)
        guard let sign = head.lastIndex(of: ">") else { return nil }
        let outer = String(head[..<sign])
        let follows = at > 0 && self[at - 1].quote >= line.quote && !self[at - 1].isBlank
        let gap = follows ? outer.trimmedEnd + newline + outer : outer
        return .keeping([TextEdit(range: line.start..<line.inner, text: gap)], select)
    }

    // MARK: 表格

    /// 下面加一行空的，光标在第一格。最后一行本来就空着，再按就是写完了，离开表格。
    private func nextRow(_ at: Int) -> Typed? {
        let line = self[at], margin = margin(line, to: line.inner)
        let isLast = at + 1 >= count || self[at + 1].kind != .table
        if line.kind == .table, isLast, line.look.cells.allSatisfy(\.range.isEmpty) {
            return .put(margin.trimmedEnd + newline + margin, line.start..<line.tail)
        }
        guard let head = (0...at).reversed().first(where: { self[$0].kind == .tableHead }) else { return nil }
        // 表头下面是分隔线，新的一行放在它后面。
        let end = self[at == head ? head + 1 : at].tail, start = newline + margin
        let row = String(repeating: "  |", count: self[head].look.cells.count)
        let caret = end + start.utf16.count + 2
        return Typed(edits: [TextEdit(range: end..<end, text: "\(start)|\(row)")], select: caret..<caret)
    }

    /// 前后一格，整格选中。最后一格再往后就加一行。
    private func nextCell(_ at: Int, _ caret: Int, isForward: Bool) -> Typed? {
        func cells(_ at: Int) -> [PaintCell] { self[at].look.cells }
        let own = cells(at), here = own.lastIndex { $0.range.lowerBound <= caret }
        let next = isForward ? (here ?? -1) + 1 : (here ?? 0) - 1
        if own.indices.contains(next) { return .go(own[next].range) }
        // 表头和第一行中间隔着一条分隔线。
        let near = isForward ? Array(at + 1..<min(at + 3, max(count, at + 1))) : (max(at - 2, 0)..<at).reversed()
        let row = near.first { self[$0].kind == .table || self[$0].kind == .tableHead }
        if let row, let cell = isForward ? cells(row).first : cells(row).last { return .go(cell.range) }
        return isForward ? nextRow(at) : nil
    }
}

extension String {
    var trimmedEnd: String {
        var scalars = unicodeScalars[...]
        while scalars.last?.isWhite == true { scalars.removeLast() }
        return String(scalars)
    }
}
