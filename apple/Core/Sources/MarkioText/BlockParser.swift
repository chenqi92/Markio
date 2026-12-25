import Foundation

/// 叶子块里的一行内容，去掉了前面的引用记号和缩进。
struct Segment {
    var from: Int
    var to: Int
    /// 切开一个制表符时补上的空格。
    var pad = 0
    /// 后面接着换行。表格里 `\|` 前后是同一行的两段。
    var endsLine = true
}

/// 一块的骨架：只有块，行内的还没认。位置按整篇算。
struct Sketch {
    var start = 0
    /// 叶子的 `from`、`to` 是 `segments` 的下标。
    var nodes: [Node] = []
    var segments: [Segment] = []
    var fences: [Fence] = []
    let chunk = Chunk()

    struct Fence {
        var node: Int
        var mark: UInt16
        var length: Int
        var info: (Int, Int)
        var isClosed = false
    }
}

/// 按行认出块的结构。从一个顶层块的开头起，到下一个顶层块为止。
struct BlockParser {
    let text: Units
    var out = Sketch()
    var line: LineCursor
    /// 还没结束的块，从外到里。
    var opens: [Open] = []
    /// 新的块放在前几层里面。
    var depth = 0
    /// 正在的这张表格每一列怎么对齐。
    var aligns: [PaintCell.Align] = []

    /// 已经有过一块了，再开始一块就是下一个顶层块。
    private var isBegun = false
    private(set) var isOver = false
    /// 上一行的开头和结尾。
    private var last = (start: -1, end: 0)
    /// `- - - x` 每一层都想当分隔线，扫过一次不成就不再扫。
    var noRuleBefore = 0
    /// 这一层里面，到 `end` 为止都没有能配上的 `$$`。
    var unclosedMath: (node: Int, end: Int)?
    private var openers: [Stray] = []

    struct Open {
        var node: Int
        var kind: Kind
        /// 从哪一行开始的。
        var line: Int
        /// 列表项：后面的行要缩进多少。围栏：围栏自己缩进了多少。
        var width = 0
        /// 列表符号、围栏字符；HTML 块是第几类。
        var mark: UInt16 = 0
        /// 围栏长度，0 是缩进出来的代码。
        var length = 0
        /// 里面最后一块到哪里，空的是里面还没有东西。
        var childEnd: Int?
        /// 试过不是表格，后面的行不用再试。
        var isTried = false
    }

    /// 列表和脚注最多套这么多层，再深的当普通文字。
    static let deepest = 100

    init(_ text: Units) { (self.text, line) = (text, LineCursor(text)) }

    mutating func parse(from start: Int) -> Sketch {
        (out, isOver, isBegun, depth) = (Sketch(start: start), false, false, 0)
        (line.next, last) = (start, (-1, start))
        if let node = unclosedMath?.node, node >= 0 { unclosedMath = nil }
        repeat {
            line.read()
            readLine()
            if isOver { line.next = line.start; break }
            if let opener = Credential.opener(text, line.start, line.end) { openers.append(opener) }
            last = (line.start, line.end)
        } while line.next < text.count
        close(to: 0)
        out.chunk.length = line.next - start
        if !openers.isEmpty { out.chunk.strays = Credential.strays(openers, in: out); openers = [] }
        return out
    }

    // MARK: 一行

    private mutating func readLine() {
        guard let matched = match(opens.count) else { return }
        depth = matched
        noRuleBefore = 0
        let isAll = matched == opens.count
        let wasParagraph = opens.last?.kind == .paragraph
        // `> [!note]` 下一行直接写字，也算提示块里的。
        let wasCallout = opens.last.map { $0.kind == .callout && $0.line == last.start && $0.childEnd == nil } ?? false
        let mayBeLazy = !isAll && !line.isBlank && (wasParagraph || wasCallout)
        var isNew = false
        while !isLiteral(container), startBlock(isLazy: !isNew && (wasParagraph || mayBeLazy)) {
            guard !isOver else { return }
            isNew = true
            if container == .paragraph { break }
        }
        if mayBeLazy, !isNew {
            // 省掉了 `>` 或缩进的下一行，还算上面那一段。
            depth = opens.count
            if wasCallout { push(.paragraph, at: line.head) }
        } else {
            close(to: depth)
        }
        fill()
    }

    var container: Kind? { depth == 0 ? nil : opens[depth - 1].kind }

    private func isLiteral(_ kind: Kind?) -> Bool { kind == .code || kind == .math || kind == .html || kind == .comment }

    /// 这一行还在前 `limit` 层的哪几层里面。空的是整行都用完了。
    mutating func match(_ limit: Int, looksAhead: Bool = false) -> Int? {
        for at in 0..<limit {
            let open = opens[at]
            switch open.kind {
            case .quote, .callout:
                guard line.skipQuoteMark() else { return at }
            case .item:
                if line.indent >= open.width {
                    line.skip(columns: open.width)
                } else if line.isBlank, open.childEnd != nil || opens.count > at + 1 || looksAhead {
                    line.skip(to: line.head)
                } else {
                    return at
                }
            case .footnote:
                if line.indent >= 4 { line.skip(columns: 4) } else if !line.isBlank { return at }
            case .code where open.length == 0:
                if line.indent >= 4 {
                    line.skip(columns: 4)
                } else if line.isBlank {
                    line.skip(to: line.head)
                } else {
                    return at
                }
            case .code, .math:
                if closes(open) { closeFence(); return nil }
                for _ in 0..<open.width { line.skipBlank() }
            case .paragraph where line.isBlank: return at
            case .table where line.isBlank || line.headUnit == u("|") && line.isBlank(from: line.head + 1): return at
            case .html where line.isBlank && open.mark >= 6: return at
            default: break
            }
        }
        return limit
    }

    private func closes(_ open: Open) -> Bool {
        if open.kind == .math { return line.isMathFence }
        guard line.indent < 4, line.headUnit == open.mark else { return false }
        let length = text.run(of: open.mark, at: line.head)
        return length >= open.length && line.isBlank(from: line.head + length)
    }

    private mutating func closeFence() {
        let open = opens[opens.count - 1]
        if open.kind == .code { out.fences[out.fences.count - 1].isClosed = true }
        out.nodes[open.node].end = Int32(line.end)
        close(to: opens.count - 1)
    }

    /// 没有新的块了，这一行剩下的字放进最里面那一块。
    private mutating func fill() {
        guard let open = opens.last else { return line.isBlank ? () : startParagraph() }
        switch open.kind {
        case .code, .math:
            // 围栏那一行自己不是内容。
            if open.line == line.start, open.kind == .math || open.length > 0 { return }
            addLiteral()
        case .html:
            addLiteral()
            if HTMLScan.closes(Int(open.mark), text, line.head, to: line.end) { close(to: opens.count - 1) }
        case .comment:
            out.nodes[open.node].end = Int32(line.end)
            if open.line != line.start, Self.findPercentClose(text, from: line.head, to: line.end) != nil {
                close(to: opens.count - 1)
            }
        case .paragraph:
            if !line.isBlank { addText() }
        default:
            if !line.isBlank { startParagraph() }
        }
    }

    private mutating func startParagraph() {
        push(.paragraph, at: line.head)
        if !isOver { addText() }
    }

    private mutating func addText() { add(Segment(from: line.head, to: line.end)) }

    /// 代码这些，缩进也是内容。
    private mutating func addLiteral() {
        add(Segment(from: line.offset + (line.pad > 0 ? 1 : 0), to: line.end, pad: line.pad))
    }

    private mutating func add(_ segment: Segment) {
        let node = opens[opens.count - 1].node
        // 前面几行都是链接的定义，正文从这里才开始。
        if out.nodes[node].kind == .paragraph, Int(out.nodes[node].from) == out.segments.count {
            out.nodes[node].start = Int32(segment.from)
        }
        out.segments.append(segment)
        out.nodes[node].to = Int32(out.segments.count)
        if !line.isBlank { out.nodes[node].end = Int32(line.end) }
    }

    // MARK: 开始和结束

    /// 在第 `depth` 层里面开始一块。前面放不下它的都先结束。
    mutating func push(_ kind: Kind, at start: Int, width: Int = 0, mark: UInt16 = 0, length: Int = 0) {
        guard prepare(for: kind) else { return }
        append(kind, start, line.end)
        opens.append(Open(node: out.nodes.count - 1, kind: kind, line: line.start, width: width, mark: mark, length: length))
        depth += 1
    }

    /// 只有一行、马上就结束的块。
    mutating func addLeaf(_ kind: Kind, at start: Int, from: Int, to: Int) {
        guard prepare(for: kind) else { return }
        append(kind, start, line.end)
        if from < to { out.segments.append(Segment(from: from, to: to)) }
        seal(out.nodes.count - 1)
        line.skip(to: line.end)
    }

    private mutating func prepare(for kind: Kind) -> Bool {
        close(to: depth)
        while let outer = opens.last?.kind, !(outer == .list ? kind == .item : outer.holdsBlocks) { close(to: opens.count - 1) }
        depth = opens.count
        isOver = opens.isEmpty && isBegun
        isBegun = true
        return !isOver
    }

    mutating func append(_ kind: Kind, _ start: Int, _ end: Int) {
        out.nodes.append(Node(kind, start, end, from: out.segments.count, to: out.segments.count))
    }

    /// 这一块后面不会再有内容了。
    mutating func seal(_ node: Int) {
        out.nodes[node].stop = Int32(out.nodes.count)
        out.nodes[node].to = Int32(out.segments.count)
        if !opens.isEmpty { opens[opens.count - 1].childEnd = Int(out.nodes[node].end) }
    }

    mutating func close(to count: Int) {
        while opens.count > count {
            let open = opens.removeLast()
            switch open.kind {
            case .list, .item, .footnote: if let end = open.childEnd { out.nodes[open.node].end = Int32(end) }
            case .quote, .callout: out.nodes[open.node].end = Int32(max(last.end, Int(out.nodes[open.node].start)))
            case .paragraph:
                let (hasContent, end) = settleDefinitions(of: open.node)
                if !hasContent {
                    out.nodes.removeLast()
                    if !opens.isEmpty { opens[opens.count - 1].childEnd = end }
                    continue
                }
            default: break
            }
            out.nodes[open.node].stop = Int32(out.nodes.count)
            if !opens.isEmpty { opens[opens.count - 1].childEnd = Int(out.nodes[open.node].end) }
        }
    }
}
