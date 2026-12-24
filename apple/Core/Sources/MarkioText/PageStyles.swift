import Foundation

/// 工具条上的按钮：行内的样式、链接，一段是什么，单独放一块。
extension Page {
    enum Style: String, CaseIterable {
        case strong = "**", emphasis = "*", strike = "~~", highlight = "==", code = "`"

        var run: PaintRun.Kind {
            switch self {
            case .strong: .strong
            case .emphasis: .emphasis
            case .strike: .strike
            case .highlight: .highlight
            case .code: .code
            }
        }

        var width: Int { rawValue.utf16.count }
    }

    /// 给选中的字加上样式，已经有了就去掉。没有选字时插入一对记号，光标停在中间。
    ///
    /// 样式不能跨段，选了几行就一行行地加。
    func toggle(_ style: Style, _ select: Range<Int>) -> Typed? {
        var edits: [TextEdit] = []
        for piece in pieces(select) {
            if let outer = covering(piece, style) { edits += unwrap(outer, style) } else { edits += wrap(piece, style) }
        }
        if !edits.isEmpty { return selecting(edits, select, style) }
        let caret = select.lowerBound, line = self[line(at: caret)]
        guard select.isEmpty, !line.isVerbatim, caret >= line.inner else { return nil }
        let pair = style.rawValue + style.rawValue, from = caret - style.width, to = min(caret + style.width, line.tail)
        // 刚插入的一对空记号，再按一次就收回去。
        if from >= 0, string(from, to) == pair { return .put("", from..<to) }
        return Typed(edits: [TextEdit(range: select, text: pair)], select: caret + style.width..<caret + style.width)
    }

    /// 选区在每一行里占的那一段，去掉两头的空格和各种记号。没有选字时就是光标那里。
    private func pieces(_ select: Range<Int>) -> [Range<Int>] {
        (line(at: select.lowerBound)...line(at: select.upperBound)).flatMap { at -> [Range<Int>] in
            let line = self[at]
            guard !line.isVerbatim, line.kind != .tableRule else { return [] }
            let start = max(select.lowerBound, line.inner), end = min(select.upperBound, line.tail)
            // 表格里一格一格地加。
            let cells = line.look.cells
            let parts = cells.isEmpty ? [(start, end)] : cells.map { (max($0.range.lowerBound, start), min($0.range.upperBound, end)) }
            return parts.compactMap { start, end in
                if select.isEmpty, start <= select.lowerBound, select.lowerBound <= end { return select }
                let (from, to) = text.trim(start, max(start, end))
                return from < to ? from..<to : nil
            }
        }
    }

    /// 已经盖住这一段的同一种样式。
    private func covering(_ piece: Range<Int>, _ style: Style) -> Range<Int>? {
        self[line(at: piece.lowerBound)].look.runs.last { run in
            guard run.kind == style.run else { return false }
            // 光标正好在两头外面不算在里面，不然没法接着写不带样式的字。
            if piece.isEmpty { return run.range.lowerBound < piece.lowerBound && piece.lowerBound < run.range.upperBound }
            return run.range.lowerBound <= piece.lowerBound && piece.upperBound <= run.range.upperBound
        }?.range
    }

    private func unwrap(_ range: Range<Int>, _ style: Style) -> [TextEdit] {
        let most = style == .emphasis ? 1 : style == .code ? Int.max : 2
        func isSign(_ unit: UInt16) -> Bool {
            style.rawValue.utf16.contains(unit) || unit == u("_") && (style == .strong || style == .emphasis)
        }
        // 样式跨了行，这一行里就只有一头有记号。不是记号的字一个也不能删。
        var (head, tail) = (0, 0)
        while head < min(most, range.count), isSign(text.base[range.lowerBound + head]) { head += 1 }
        while tail < min(most, range.count), isSign(text.base[range.upperBound - 1 - tail]) { tail += 1 }
        guard head + tail <= range.count else { return [] }
        let ranges = [range.lowerBound..<range.lowerBound + head, range.upperBound - tail..<range.upperBound]
        return ranges.filter { !$0.isEmpty }.map { TextEdit(range: $0, text: "") }
    }

    /// 两头加上记号。里面原来同样的样式先去掉，免得套成两层。
    private func wrap(_ piece: Range<Int>, _ style: Style) -> [TextEdit] {
        guard !piece.isEmpty else { return [] }
        let runs = self[line(at: piece.lowerBound)].look.runs
        var (start, end) = (piece.lowerBound, piece.upperBound)
        for run in runs where Style.allCases.contains(where: { $0.run == run.kind }) {
            // 选区切开了另一段样式，就把那一段整个包进来。
            let (from, to) = (run.range.lowerBound, run.range.upperBound)
            if from < end, start < to, !(from <= start && end <= to) { (start, end) = (min(start, from), max(end, to)) }
        }
        var edits = runs.filter { $0.kind == style.run && start <= $0.range.lowerBound && $0.range.upperBound <= end }
            .flatMap { unwrap($0.range, style) }
        edits.append(TextEdit(range: start..<start, text: style.rawValue))
        edits.append(TextEdit(range: end..<end, text: style.rawValue))
        return edits
    }

    /// 加完、去完以后，选中的还是原来那几个字，不含记号。
    private func selecting(_ edits: [TextEdit], _ select: Range<Int>, _ style: Style) -> Typed {
        // 同一处又删又加的合成一处。
        var merged: [TextEdit] = []
        for edit in edits.sorted(by: { ($0.range.lowerBound, $0.range.upperBound) < ($1.range.lowerBound, $1.range.upperBound) }) {
            if let last = merged.last, last.range.upperBound == edit.range.lowerBound, last.range.isEmpty || edit.range.isEmpty {
                merged[merged.count - 1] = TextEdit(range: last.range.lowerBound..<edit.range.upperBound, text: last.text + edit.text)
            } else {
                merged.append(edit)
            }
        }
        var typed = Typed.keeping(merged, select)
        guard !select.isEmpty else { return typed }
        // 末尾刚加的记号不选进来。
        if merged.contains(where: { $0.range.upperBound == select.upperBound && !$0.text.isEmpty }),
            select.upperBound <= self[line(at: select.upperBound)].tail {
            let start = typed.select.lowerBound
            typed.select = start..<max(start, typed.select.upperBound - style.width)
        }
        return typed
    }

    /// 选中的字变成 `[文字]()`，光标在括号里等着写地址；没选字就先写方括号里的。
    func link(_ select: Range<Int>) -> Typed? {
        let line = self[line(at: select.lowerBound)]
        guard !line.isVerbatim, line.kind != .tableRule, select.upperBound <= line.tail else { return nil }
        let (from, to) = text.trim(max(select.lowerBound, line.inner), max(select.upperBound, line.inner))
        guard from < to else {
            let at = max(select.lowerBound, line.inner)
            return Typed(edits: [TextEdit(range: at..<at, text: "[]()")], select: at + 1..<at + 1)
        }
        let edits = [TextEdit(range: from..<from, text: "["), TextEdit(range: to..<to, text: "]()")]
        return Typed(edits: edits, select: to + 3..<to + 3)
    }

    // MARK: 一段是什么

    /// 把选中的几段换成 `key` 说的。都已经是了就换回正文。
    func setBlock(_ key: TextKey, _ select: Range<Int>) -> Typed? {
        let (first, last) = (line(at: select.lowerBound), line(at: select.upperBound))
        let lines = (first...last).map { self[$0] }.filter { line in
            !line.isVerbatim && !line.isTable && line.kind != .rule && !(line.isBlank && first != last)
        }
        guard let head = lines.first, let foot = lines.last else { return nil }
        let isOn = lines.allSatisfy { Self.isAlready($0, key) }
        if key == .quote { return quote(line(at: head.start)...line(at: foot.start), isOn: isOn, select) }
        var number = 0
        let edits = lines.compactMap { line -> TextEdit? in
            let range = sign(of: line)
            number += 1
            let new = switch isOn ? .body : key {
            case .heading(let level): String(repeating: "#", count: min(max(level, 1), 6)) + " "
            case .dots: "- "
            case .numbers: "\(number). "
            case .tasks: "- [ ] "
            default: ""
            }
            return string(range.lowerBound, range.upperBound) == new ? nil : TextEdit(range: range, text: new)
        }
        return .keeping(edits, select)
    }

    /// 这一行开头表示它是什么的记号：`## `、`- `、`1. `、`- [ ] `。
    private func sign(of line: Line) -> Range<Int> {
        if let bullet = line.bullet { return bullet.range }
        guard case .heading = line.kind else { return line.inner..<line.inner }
        let level = text.run(of: u("#"), at: line.inner)
        return line.inner..<(level == 0 ? line.inner : text.skipBlanks(line.inner + level, to: line.tail))
    }

    private static func isAlready(_ line: Line, _ key: TextKey) -> Bool {
        switch key {
        case .heading(let level): line.kind == .heading(level: level)
        case .dots: line.bullet?.kind == .dot
        case .numbers: line.bullet?.kind == .number
        case .tasks: if case .task = line.bullet?.kind { true } else { false }
        case .quote: line.quote > 0
        default: false
        }
    }

    /// 引用要连着中间的空行一起加，不然会断成几块。
    private func quote(_ lines: ClosedRange<Int>, isOn: Bool, _ select: Range<Int>) -> Typed {
        let edits = lines.compactMap { at -> TextEdit? in
            let line = self[at]
            if !isOn { return TextEdit(range: line.start..<line.start, text: line.isBlank && lines.count > 1 ? ">" : "> ") }
            guard let sign = text.first(u(">"), from: line.start, to: line.inner) else { return nil }
            let end = sign + 1 < line.inner && isBlank(text.base[sign + 1]) ? sign + 2 : sign + 1
            return TextEdit(range: sign..<end, text: "")
        }
        return .keeping(edits, select)
    }

    // MARK: 别的

    /// 点了任务前面的方框。
    func check(_ place: Int) -> Typed? {
        guard case .task(let isDone, let mark) = self[line(at: place)].bullet?.kind else { return nil }
        return Typed(edits: [TextEdit(range: mark..<mark + 1, text: isDone ? " " : "x")], select: place..<place)
    }

    /// 把 `block` 单独放成一段：图片、手写、表格都这么放。光标停在它后面的新一段，说了 `inside` 就停在里面。
    func insert(_ block: String, _ select: Range<Int>, caret inside: Int? = nil, isDone: Bool = false) -> Typed? {
        let at = line(at: select.upperBound), line = self[at]
        var (range, above) = (line.start..<line.tail, "")
        if line.isBlank, line.quote == 0 {
            // 空着的一行直接用掉，否则放到这一段后面。
            if at > 0, !self[at - 1].isBlank { above = newline }
        } else {
            let end = lastOfBlock(at)
            (range, above) = (end..<end, newline + newline)
        }
        // 光标自己占一段，前后都隔开：挨着图片写，图片就不再单独成段了。
        let below = self.line(at: range.upperBound) + 1
        let text = above + block + (isDone ? "" : newline + newline)
        let caret = range.lowerBound + (inside.map { above.utf16.count + $0 } ?? text.utf16.count)
        let isApart = below >= count || self[below].isBlank
        return Typed(edits: [TextEdit(range: range, text: isApart ? text : text + newline)], select: caret..<caret)
    }

    /// 写好的一段放在选中的后面：不插进表格、代码、文件头中间，也不盖掉选中的。
    func place(_ block: String, after select: Range<Int>) -> Typed? {
        let own = line(at: select.upperBound)
        // 光标停在空着的一行上，就用这一行。
        if select.isEmpty, self[own].isBlank { return insert(block, select, caret: block.utf16.count, isDone: true) }
        let last = line(after: select), end = self[last].tail, lead = newline + newline
        let isApart = last + 1 >= count || self[last + 1].isBlank, caret = end + lead.utf16.count + block.utf16.count
        return Typed(edits: [TextEdit(range: end..<end, text: lead + block + (isApart ? "" : newline))], select: caret..<caret)
    }

    /// 放在第几行的后面。列表里的放在最外面那一条后面，别的放在那一整块后面。
    func line(after select: Range<Int>) -> Int {
        var at = line(at: select.upperBound)
        let first = line(at: select.lowerBound)
        // 选到了下一行的开头，算的是上一行。末尾带着的空行也不算。
        if at > first, self[at].start == select.upperBound { at -= 1 }
        while at > first, self[at].isBlank { at -= 1 }
        var last = (firsts.first { $0 > at } ?? count) - 1
        if self[at].level > 0, let item = (0...at).reversed().first(where: { self[$0].level == 1 && self[$0].bullet != nil }) { last = itemEnd(item) - 1 }
        while last > at, self[last].isBlank { last -= 1 }
        return last
    }

    /// 光标所在的一段、一张表、一个代码块、整个列表，到哪里结束。
    private func lastOfBlock(_ at: Int) -> Int {
        var last = self[at]
        let isVerbatim = last.isVerbatim
        for next in at + 1..<max(count, at + 1) {
            let line = self[next], isInside = line.level > 0 || line.quote > 0
            guard isInside || (line.isBlank ? last.isVerbatim && isVerbatim : !last.isBlank) else { break }
            last = line
        }
        return last.tail
    }
}
