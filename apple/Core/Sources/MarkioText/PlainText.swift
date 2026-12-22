import Foundation

/// 一块里去掉标记以后的纯文字，给搜索、标题、任务列表用。
struct PlainText {
    let chunk: Chunk
    /// 这一块的原文，从它的开头数起。
    let text: Units
    private var out: [UInt16] = []
    private var isBroken = false

    init(_ chunk: Chunk, _ text: Units) { (self.chunk, self.text) = (chunk, text) }

    /// 节点 `at` 里的文字，不含脚注编号和 HTML 标签。算锚点时图片的说明也不算：GitHub 只看显示出来的字。
    mutating func string(of at: Int, isAnchor: Bool = false) -> String {
        out.removeAll(keepingCapacity: true)
        isBroken = false
        var next = at
        let stop = Int(chunk.nodes[at].stop)
        while next < stop {
            let node = chunk.nodes[next]
            next += 1
            switch node.kind {
            case .text, .escape, .codeSpan, .mathSpan, .math, .code, .indented, .diagram: push(node)
            case .softBreak: isBroken = true
            case .hardBreak: separate(32)
            case .htmlSpan: if text.has("<br", at: Int(node.start)) { separate(32) }
            case .row: separate(10)
            case .cell: separate(9)
            case .link:
                let link = chunk.links[Int(node.from)]
                if isAnchor, link.kind == .image || link.kind == .embed {
                    next = Int(node.stop)
                } else if link.kind == .wiki || link.kind == .embed {
                    push(link.shown.units)
                    next = Int(node.stop)
                }
            default: break
            }
        }
        return String(units: out)
    }

    private mutating func push(_ node: Node) {
        let (from, to) = (Int(node.from), Int(node.to))
        if node.isPooled { return push(chunk.pool[from..<to]) }
        push(UnsafeBufferPointer(start: text.base + from, count: to - from))
    }

    private mutating func push(_ units: some Collection<UInt16>) {
        guard !units.isEmpty else { return }
        // 原文里为了好编辑折的行，中文之间接回去不能留空格，否则一个词被拆成两半，搜不到也读不顺。
        if isBroken, !out.isEmpty {
            let last = out.withUnsafeBufferPointer { Units($0.baseAddress!, count: $0.count).scalar(before: $0.count).0 }
            let head = Array(units.prefix(2))
            let first = head.withUnsafeBufferPointer { Units($0.baseAddress!, count: $0.count).scalar(at: 0).0 }
            if !(last.joinsWithoutSpace && first.joinsWithoutSpace) { out.append(32) }
        }
        isBroken = false
        out.append(contentsOf: units)
    }

    private mutating func separate(_ mark: UInt16) {
        isBroken = false
        // 第一行、每行第一格前面不用隔开。
        if let last = out.last, !(mark == 9 && last == 10) { out.append(mark) }
    }
}

extension LinkNode {
    /// 双链显示成什么字。
    var shown: String {
        if let label { return label }
        guard let anchor = target.anchor else { return target.path }
        return target.path.isEmpty ? anchor : "\(target.path) > \(anchor)"
    }
}
