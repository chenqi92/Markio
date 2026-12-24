/// 能折叠的一段，都是行号。
public struct Folding: Equatable, Sendable {
    /// 小三角画在这一行，它一直露在外面。
    public var line: Int
    /// 收起来的几行。末尾的空行不收，折上以后还隔着一点。
    public var hidden: ClosedRange<Int>

    public init(line: Int, hidden: ClosedRange<Int>) { (self.line, self.hidden) = (line, hidden) }

    /// 一篇里全部能折叠的，按行号排。Markdown 按标题，别的按缩进。
    ///
    /// 大文件放在后台算，所在的任务取消了就停下。`lines` 是这一份文字的 `Draft.lines`。
    public static func all(in text: [UInt16], lines: LineIndex, language: String?) throws(CancellationError) -> [Folding] {
        let result = Document.read(text) { text in
            Result { () throws(CancellationError) in
                try Source(language).isMarkdown ? headings(text, lines) : indents(text, lines)
            }
        }
        return try result.get()
    }

    /// 每一行管着下面缩进比它多的。
    private static func indents(_ text: Units, _ lines: LineIndex) throws(CancellationError) -> [Folding] {
        var folds: [Folding] = [], opens: [(line: Int, width: Int)] = [], last = 0
        func close(downTo width: Int) {
            while let open = opens.last, open.width >= width {
                opens.removeLast()
                if last > open.line { folds.append(Folding(line: open.line, hidden: open.line + 1...last)) }
            }
        }
        for line in 0..<lines.count {
            if line % 4096 == 0, Task.isCancelled { throw CancellationError() }
            var at = lines.start(of: line), width = 0
            while text[at] == 32 || text[at] == 9 {
                width += text.base[at] == 9 ? Units.tab - width % Units.tab : 1
                at += 1
            }
            // 空行不管在哪一层。
            if at == text.count || isNewline(text.base[at]) { continue }
            close(downTo: width)
            opens.append((line, width))
            last = line
        }
        close(downTo: 0)
        return folds.sorted { $0.line < $1.line }
    }

    /// 只认块，不看行内的，和排版视图认出来的标题一样。
    private static func headings(_ text: Units, _ lines: LineIndex) throws(CancellationError) -> [Folding] {
        var folds: [Folding] = [], opens: [(line: Int, first: Int, level: UInt8)] = []
        func close(before next: Int, downTo level: UInt8) {
            var last = next - 1
            while last > 0, text.trim(lines.start(of: last), lines.range(of: last).upperBound).0 == lines.range(of: last).upperBound { last -= 1 }
            while let open = opens.last, open.level >= level {
                opens.removeLast()
                if last >= open.first { folds.append(Folding(line: open.line, hidden: open.first...last)) }
            }
        }
        var parser = BlockParser(text), at = Front(text)?.body ?? 0
        while at < text.count {
            if Task.isCancelled { throw CancellationError() }
            let sketch = parser.parse(from: at)
            if let node = sketch.nodes.first, case .heading(let level) = node.kind {
                let line = lines.line(at: Int(node.start))
                close(before: line, downTo: level)
                opens.append((line, lines.line(at: max(Int(node.start), Int(node.end) - 1)) + 1, level))
            }
            at += sketch.chunk.length
        }
        close(before: lines.count, downTo: 0)
        return folds.sorted { $0.line < $1.line }
    }
}
