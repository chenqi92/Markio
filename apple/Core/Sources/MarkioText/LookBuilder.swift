import Foundation

/// 一块画出来的样子，还没有算上光标和前后的空行。
struct Look {
    /// 一段平时收起来的标记，从行首数起。光标碰到 `from` 到 `to`（含两端，从块的开头数起）才露出来，
    /// `from` 比 `to` 大就是一直收着。
    struct Mark: Equatable {
        var start: Int
        var end: Int
        var from: Int
        var to: Int
    }

    struct Row {
        /// 从块的开头数起。
        var start: Int
        /// 不含换行符。
        var end: Int
        /// 引用和列表的记号过去以后，里面的内容从哪里开始。
        var inner: Int
        /// 位置都从行首数起，前面增减了字也还能比。`hidden` 和 `shown` 是空的。
        var line: PaintLine
        var marks: [Mark] = []

        var isBlank: Bool { line.kind == .blank }
    }

    var rows: [Row] = []
}

/// 照语法树算出每一行的样子。
struct LookBuilder {
    private let chunk: Chunk
    private let text: Units
    private var rows: [Look.Row] = []
    /// 到这个下标为止都在链接的文字里，那里的井号不算标签。
    private var linkStop = 0
    /// 到这个下标为止都已经画成公式了。
    private var drawnStop = 0
    private var near = 0

    init(_ chunk: Chunk, _ text: Units) { (self.chunk, self.text) = (chunk, text) }

    mutating func build() -> Look {
        split()
        if let front = chunk.front { paint(front.range.lowerBound, front.range.upperBound, .front) }
        for at in chunk.nodes.indices { add(at) }
        for row in rows.indices where rows[row].marks.count > 1 {
            rows[row].marks.sort { ($0.start, $0.end) < ($1.start, $1.end) }
        }
        return Look(rows: rows)
    }

    /// 行的切法要和解析器一样：`\n`、`\r\n`、单独的 `\r` 都算换行。
    private mutating func split() {
        var start = 0
        repeat {
            var end = start
            while end < text.count, !isNewline(text.base[end]) { end += 1 }
            var next = end
            if end < text.count { next += text.base[end] == 13 && text[end + 1] == 10 ? 2 : 1 }
            let kind: PaintKind = text.isWhite(start, end) ? .blank : .body
            rows.append(Look.Row(start: start, end: end, inner: start, line: PaintLine(range: 0..<next - start, kind: kind)))
            start = next
        } while start < text.count
    }

    private mutating func add(_ at: Int) {
        let node = chunk.nodes[at], start = Int(node.start), end = Int(node.end)
        switch node.kind {
        case .paragraph: addParagraph(at, start, end)
        case .heading(let level):
            paint(start, end, .heading(level: Int(level)))
            wrap(at, start, end)
        case .quote: addQuote(start, end)
        case .callout:
            addQuote(start, end)
            addCallout(chunk.names[Int(node.from)], start)
        case .list: for row in lines(start, end) { rows[row].line.level += 1 }
        case .item: addItem(node, start, end)
        case .task(let isDone): addItem(node, start, end, isDone: isDone)
        case .table: addTable(at, start, end)
        case .code:
            addFenced(start, end, .code)
            dye(start, end)
        case .diagram where language(at: start) == "mermaid":
            draw(start, end, .diagram, chunk.read(node, in: text) { $0.string(0, $0.count) }, isFenced: true)
        case .diagram: addFenced(start, end, .code)
        case .indented: paint(start, end, .code)
        case .math:
            let source = chunk.read(node, in: text) { $0.string(0, $0.count) }
            if Formula(source) != nil { draw(start, end, .formula, source, isFenced: true) } else { addFenced(start, end, .math) }
        case .html: paint(start, end, .html)
        case .credential, .rule:
            paint(start, end, node.kind == .rule ? .rule : .credential)
            hide(start, end, start, end)
        case .comment:
            paint(start, end, .html)
            hide(start, end, start, end)
        case .blockId:
            mark(start, end, .footnote)
            hide(start, end, start, end)
        case .footnote:
            let row = line(at: start)
            rows[row].line.kind = .footnote
            mark(start, min(start + 4 + chunk.names[Int(node.from)].utf16.count, rows[row].end), .footnote)
        case .text where at >= linkStop: Tags.scan(text, start, end) { mark($0.lowerBound, $0.upperBound, .tag) }
        // 转义用的反斜杠。
        case .escape: hide(start, start + 1, start, start + 2)
        case .codeSpan: addQuoted(start, end, u("`"), .code)
        case .mathSpan where at < drawnStop: break
        case .mathSpan: addFormula(node, start, end)
        case .htmlSpan: mark(start, end, .html)
        case .commentSpan:
            mark(start, end, .html)
            hide(start, end, start, end)
        case .blockIdSpan:
            mark(start, end, .footnote)
            hide(start, end, start, end)
        case .strong: addInline(at, start, end, .strong)
        case .emphasis: addInline(at, start, end, .emphasis)
        case .strike: addInline(at, start, end, .strike)
        case .highlight: addInline(at, start, end, .highlight)
        case .link:
            linkStop = max(linkStop, Int(node.stop))
            addLink(at, start, end, chunk.links[Int(node.from)])
        case .footnoteMark: mark(start, end, .footnote)
        default: break
        }
    }

    // MARK: 块

    private mutating func addParagraph(_ at: Int, _ start: Int, _ end: Int) {
        if chunk.isFormula(at) {
            let source = chunk.read(chunk.nodes[at + 1], in: text) { $0.string(0, $0.count) }
            guard Formula(source) != nil else { return paint(start, end, .math) }
            drawnStop = Int(chunk.nodes[at].stop)
            return draw(start, end, .formula, source, isFenced: false)
        }
        guard Int(chunk.nodes[at].stop) > at + 1, chunk.nodes[at + 1].kind == .link, chunk.nodes[at + 1].stop == chunk.nodes[at].stop else { return }
        let child = chunk.nodes[at + 1], link = chunk.links[Int(child.from)]
        guard Int(child.start) == start, Int(child.end) == text.trim(start, end).1, let target = link.picture else { return }
        var plain = PlainText(chunk, text)
        paint(start, end, .picture(target: target, label: link.kind == .embed ? link.label ?? "" : plain.string(of: at + 1)))
        hide(start, end, start, end)
    }

    private mutating func addQuote(_ start: Int, _ end: Int) {
        for row in lines(start, end) {
            rows[row].line.quote += 1
            let inner = rows[row].inner, sign = text.skipBlanks(inner, to: rows[row].end)
            // 段落的后几行可以省掉 `>`。
            guard sign < rows[row].end, text.base[sign] == u(">") else { continue }
            let after = sign + 1 < rows[row].end && isBlank(text.base[sign + 1]) ? sign + 2 : sign + 1
            rows[row].inner = after
            // 左边画了竖线，记号不用再露出来。
            bury(row, inner, after)
            if text.isWhite(after, rows[row].end) { rows[row].line.kind = .blank }
        }
    }

    /// 第一行的 `[!tip]-` 收起来，由界面写上这是什么。
    private mutating func addCallout(_ kind: String, _ start: Int) {
        let row = line(at: start), inner = rows[row].inner, end = rows[row].end
        rows[row].line.kind = .callout(kind: kind)
        guard let close = text.first(u("]"), from: inner, to: end) else { return }
        var title = close + 1
        while title < end, text.base[title] == u("+") || text.base[title] == u("-") { title += 1 }
        hide(inner, text.skipBlanks(title, to: end), rows[row].start, end)
    }

    private mutating func addItem(_ node: Node, _ start: Int, _ end: Int, isDone: Bool? = nil) {
        let row = line(at: start), inner = rows[row].inner, stop = rows[row].end
        var sign = start
        while sign < stop, isDigit(text.base[sign]) { sign += 1 }
        let isNumber = sign > start
        sign = min(sign + 1, stop)
        let content = text.skipBlanks(sign, to: stop)
        var (kind, after): (PaintBullet.Kind, Int) = (isNumber ? .number : .dot, content)
        if let isDone {
            let mark = Int(node.from)
            kind = .task(done: isDone, mark: mark - rows[row].start)
            after = text.skipBlanks(min(mark + 2, stop), to: stop)
        }
        rows[row].line.bullet = PaintBullet(kind: kind, range: start - rows[row].start..<after - rows[row].start)
        rows[row].inner = after
        // 缩进由界面按层级画，原文里那几个空格一直收着。
        bury(row, min(inner, start), start)
        let own = max(0, start - inner) + content - start
        for row in lines(start, end).dropFirst() {
            let inner = rows[row].inner
            let to = min(inner + own, text.skipBlanks(inner, to: rows[row].end))
            rows[row].inner = to
            bury(row, inner, to)
        }
    }

    private mutating func addTable(_ at: Int, _ start: Int, _ end: Int) {
        paint(start, end, .table)
        chunk.forChildren(of: at) { line in
            let node = chunk.nodes[line], row = self.line(at: Int(node.start)), end = rows[row].end
            if node.kind == .row(isHead: true) {
                rows[row].line.kind = .tableHead
                if row + 1 < rows.count {
                    let rule = rows[row + 1]
                    rows[row + 1].line.kind = .tableRule
                    hide(rule.inner, rule.end, rule.inner, rule.end)
                }
            }
            var from = rows[row].inner
            chunk.forChildren(of: line) { cell in
                let node = chunk.nodes[cell]
                guard case .cell(let align) = node.kind else { return }
                let clamped = (min(max(Int(node.start), from), end), min(max(Int(node.end), from), end))
                let (start, stop) = text.trim(clamped.0, clamped.1)
                bury(row, from, start)
                from = stop
                // 格子里的竖线一定要转义，写在代码里也一样。
                var at = start
                while at < stop {
                    if text.base[at] == u("\\") {
                        if text[at + 1] == u("|") { hide(at, at + 1, at, at + 2) }
                        at += 1
                    }
                    at += 1
                }
                rows[row].line.cells.append(PaintCell(range: start - rows[row].start..<stop - rows[row].start, align: align))
            }
            bury(row, from, end)
        }
    }

    /// 有围栏的代码块、公式块，头尾两行收起来。
    private mutating func addFenced(_ start: Int, _ end: Int, _ kind: PaintKind) {
        paint(start, end, kind)
        let span = lines(start, end), mark = text[start]
        let length = text.run(of: mark, at: start)
        func isFence(_ row: Int) -> Bool {
            let sign = text.skipBlanks(rows[row].inner, to: rows[row].end), count = text.run(of: mark, at: sign)
            return count >= length && text.skipBlanks(sign + count, to: rows[row].end) == rows[row].end
        }
        // 脚注的名字和围栏可能写在同一行，名字要留着。
        let inner = rows[span.lowerBound].inner
        fence(span.lowerBound, start, end, from: text.skipBlanks(inner, to: start) == start ? inner : start)
        if span.count > 1, isFence(span.upperBound - 1) {
            fence(span.upperBound - 1, start, end, from: rows[span.upperBound - 1].inner)
        }
    }

    private mutating func fence(_ row: Int, _ start: Int, _ end: Int, from: Int) {
        rows[row].line.kind = .fence
        hide(from, rows[row].end, start, end)
    }

    /// 围栏后面写的是什么语言。
    private func language(at start: Int) -> String {
        let from = text.skipBlanks(start + text.run(of: text[start], at: start), to: text.count)
        var to = from
        while to < text.count, !isSpace(text.base[to]), text.base[to] != u("{"), text.base[to] != u(",") { to += 1 }
        return text.string(from, to).lowercased()
    }

    /// 代码照语言分色。引用、列表里的，每行开头的记号不算在内。
    private mutating func dye(_ start: Int, _ end: Int) {
        guard let language = CodeLanguage.named(language(at: start)) else { return }
        let span = lines(start, end).filter { rows[$0].line.kind == .code }
        var units: [UInt16] = [], places: [(at: Int, row: Int)] = []
        for row in span {
            places.append((units.count, row))
            units.append(contentsOf: UnsafeBufferPointer(start: text.base + rows[row].inner, count: rows[row].end - rows[row].inner))
            units.append(10)
        }
        guard !units.isEmpty else { return }
        var near = 0
        for token in Document.read(units, language.tokens) {
            while near + 1 < places.count, places[near + 1].at <= token.range.lowerBound { near += 1 }
            var index = near
            // 跨了几行的，一行一段。
            while index < places.count, places[index].at < token.range.upperBound {
                let row = places[index].row, lead = rows[row].inner - rows[row].start - places[index].at, length = rows[row].end - rows[row].start
                let (from, to) = (max(token.range.lowerBound, places[index].at) + lead, min(token.range.upperBound + lead, length))
                if from < to { rows[row].line.runs.append(PaintRun(range: from..<to, kind: .ink(token.ink))) }
                index += 1
            }
        }
    }

    /// 整块画成一张图，光标进来才露出原文。
    private mutating func draw(_ start: Int, _ end: Int, _ kind: Drawing.Kind, _ source: String, isFenced: Bool) {
        let span = lines(start, end)
        for row in span {
            let (isFirst, isLast) = (row == span.lowerBound, row == span.upperBound - 1)
            rows[row].line.kind = .drawing(Drawing(kind: kind, source: source, isFirst: isFirst, isLast: isLast, isFence: isFenced && (isFirst || isLast)))
            // 空着的一行没有东西可收，也要知道光标在不在这一块里。
            let from = isFirst ? max(rows[row].inner, min(start, rows[row].end)) : rows[row].inner, base = rows[row].start
            rows[row].marks.append(Look.Mark(start: from - base, end: max(from, rows[row].end) - base, from: start, to: end))
        }
    }

    // MARK: 行内

    /// 写在一行里、排得出来的公式整个收起来。
    private mutating func addFormula(_ node: Node, _ start: Int, _ end: Int) {
        let source = chunk.read(node, in: text) { $0.string(0, $0.count) }
        guard lines(start, end).count == 1, Formula(source) != nil else { return addQuoted(start, end, u("$"), .math) }
        mark(start, end, .formula(source))
        hide(start, end, start, end)
    }

    private mutating func addInline(_ at: Int, _ start: Int, _ end: Int, _ kind: PaintRun.Kind) {
        mark(start, end, kind)
        wrap(at, start, end)
    }

    /// 子节点没有盖住的头和尾就是标记：`**`、`# `、`](地址)`。
    private mutating func wrap(_ at: Int, _ start: Int, _ end: Int) {
        guard Int(chunk.nodes[at].stop) > at + 1 else { return }
        var last = at + 1
        chunk.forChildren(of: at) { last = $0 }
        hide(start, Int(chunk.nodes[at + 1].start), start, end)
        hide(Int(chunk.nodes[last].end), end, start, end)
    }

    /// 行内代码和公式：两头一样多的记号。
    private mutating func addQuoted(_ start: Int, _ end: Int, _ sign: UInt16, _ kind: PaintRun.Kind) {
        mark(start, end, kind)
        let width = text.run(of: sign, at: start)
        guard width > 0, end - start > width * 2 else { return }
        hide(start, start + width, start, end)
        hide(end - width, end, start, end)
    }

    private mutating func addLink(_ at: Int, _ start: Int, _ end: Int, _ link: LinkNode) {
        if let picture = link.picture { return mark(start, end, .image(target: picture)) }
        let target = link.target
        mark(start, end, .link(target: target.isExternal ? target.url : target.path, anchor: target.isExternal ? nil : target.anchor, isExternal: target.isExternal))
        switch link.kind {
        case .wiki, .embed:
            // 写了显示文字的，前面的目标也收起来。
            let open = start + (link.kind == .embed ? 3 : 2)
            let shown = link.label == nil ? open : text.first(u("|"), from: open, to: end).map { $0 + 1 } ?? open
            hide(start, shown, start, end)
            hide(end - 2, end, start, end)
        case .auto:
            guard text[start] == u("<") else { return }
            hide(start, start + 1, start, end)
            hide(end - 1, end, start, end)
        case .markdown, .image: wrap(at, start, end)
        }
    }

    // MARK: 记下来

    private mutating func paint(_ start: Int, _ end: Int, _ kind: PaintKind) {
        for row in lines(start, end) { rows[row].line.kind = kind }
    }

    private mutating func mark(_ start: Int, _ end: Int, _ kind: PaintRun.Kind) {
        guard start < end else { return }
        for row in lines(start, end) {
            if let range = cut(row, start, end) { rows[row].line.runs.append(PaintRun(range: range, kind: kind)) }
        }
    }

    /// 光标不在 `from` 到 `to` 里就收起来。
    private mutating func hide(_ start: Int, _ end: Int, _ from: Int, _ to: Int) {
        guard start < end else { return }
        for row in lines(start, end) {
            guard let range = cut(row, start, end) else { continue }
            rows[row].marks.append(Look.Mark(start: range.lowerBound, end: range.upperBound, from: from, to: to))
        }
    }

    /// 一直收着。
    private mutating func bury(_ row: Int, _ start: Int, _ end: Int) {
        guard start < end else { return }
        rows[row].marks.append(Look.Mark(start: start - rows[row].start, end: end - rows[row].start, from: 1, to: 0))
    }

    /// 落在这一行里的一段，从行首数起。换行符不算：收起来以后两行会并成一行。
    private func cut(_ row: Int, _ start: Int, _ end: Int) -> Range<Int>? {
        let (from, to) = (max(start, rows[row].start), min(end, rows[row].end))
        return from < to ? from - rows[row].start..<to - rows[row].start : nil
    }

    private mutating func line(at place: Int) -> Int {
        // 多半是从前往后问的，先看上次那一行。
        if rows[near].start <= place, near + 1 == rows.count || rows[near + 1].start > place { return near }
        var (low, high) = (0, rows.count)
        while high - low > 1 {
            let middle = (low + high) / 2
            if rows[middle].start <= place { low = middle } else { high = middle }
        }
        near = low
        return low
    }

    /// 碰到的几行，至少一行。
    private mutating func lines(_ start: Int, _ end: Int) -> Range<Int> {
        let first = line(at: start)
        var last = first
        while last + 1 < rows.count, rows[last + 1].start < end { last += 1 }
        return first..<last + 1
    }
}

extension LinkNode {
    private static let pictures: Set<String> = ["png", "jpg", "jpeg", "gif", "webp", "avif", "heic", "svg", "bmp"]

    /// 是图片，或者嵌进来的图片文件，就给出目标。
    var picture: String? {
        let place = target.isExternal ? target.url : target.path
        switch kind {
        case .image: return place
        case .embed:
            guard let dot = place.lastIndex(of: ".") else { return nil }
            return Self.pictures.contains(place[place.index(after: dot)...].lowercased()) ? place : nil
        default: return nil
        }
    }
}
