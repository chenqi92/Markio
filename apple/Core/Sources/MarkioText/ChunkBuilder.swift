import Foundation

/// 骨架有了，再认每一块里面的字。
struct ChunkBuilder {
    let text: Units
    let sketch: Sketch
    /// 混在别处的账号块，碰到的都藏起来。位置按整篇算。
    let hidden: [Range<Int>]
    var inline: InlineParser
    private var fence = 0

    init(_ sketch: Sketch, in text: Units, names: Names, hidden: [Range<Int>]) {
        (self.sketch, self.text, self.hidden) = (sketch, text, hidden)
        inline = InlineParser(text, names: names)
        (inline.chunk, inline.start) = (sketch.chunk, sketch.start)
    }

    mutating func build() -> Chunk {
        let chunk = sketch.chunk
        chunk.nodes.reserveCapacity(sketch.nodes.count * 3)
        // 骨架里的下标对应到新的下标。
        var moved = [Int32](repeating: 0, count: sketch.nodes.count + 1)
        var kept: [Int] = [], at = 0
        while at < sketch.nodes.count {
            let node = sketch.nodes[at]
            moved[at] = Int32(chunk.nodes.count)
            if node.kind == .table, isHidden(node) {
                for inner in at...Int(node.stop) { moved[inner] = Int32(chunk.nodes.count) }
                add(.credential, node)
                kept.append(at)
                at = Int(node.stop)
                continue
            }
            if add(node, at: at, isFirst: at > 0 && sketch.nodes[at - 1].kind == .item) { kept.append(at) }
            at += 1
        }
        moved[at] = Int32(chunk.nodes.count)
        for (place, node) in zip(kept, kept.map { moved[$0] }) {
            chunk.nodes[Int(node)].stop = moved[Int(sketch.nodes[place].stop)]
        }
        return chunk
    }

    private func isHidden(_ node: Node) -> Bool {
        hidden.contains { $0.lowerBound < node.end && $0.upperBound > node.start }
    }

    @discardableResult private func add(_ kind: Kind, _ node: Node) -> Int {
        var node = node
        node.kind = kind
        node.start -= Int32(sketch.start)
        node.end -= Int32(sketch.start)
        if !kind.holdsBlocks { (node.from, node.to) = (0, 0) }
        sketch.chunk.nodes.append(node)
        return sketch.chunk.nodes.count - 1
    }

    /// `isFirst` 是列表项里的第一块。返回有没有留下。
    private mutating func add(_ node: Node, at: Int, isFirst: Bool) -> Bool {
        // 提示块、脚注的 `from` 不是内容的位置。
        var segments = node.kind.holdsBlocks ? [] : sketch.segments[Int(node.from)..<max(Int(node.from), Int(node.to))]
        if node.kind.isLeaf, isHidden(node) {
            add(.credential, node)
            return true
        }
        switch node.kind {
        case .code: code(node, at: at, segments)
        case .math: literal(add(.math, node), segments, trimsEnd: true)
        case .html: literal(add(.html, node), segments)
        case .paragraph where isFirst:
            var node = node
            if let line = segments.first, let (isDone, mark, next) = task(line) {
                let item = sketch.chunk.nodes.count - 1
                sketch.chunk.nodes[item].kind = .task(isDone: isDone)
                sketch.chunk.nodes[item].from = Int32(mark - sketch.start)
                if next < line.to { segments[segments.startIndex].from = next } else { segments.removeFirst() }
                guard let line = segments.first else { return false }
                node.start = Int32(line.from)
            }
            add(node.kind, node)
            inline.parse(segments)
        case .paragraph, .heading, .calloutTitle, .cell:
            add(node.kind, node)
            if !segments.isEmpty { inline.parse(segments) }
        default: add(node.kind, node)
        }
        return true
    }

    /// `[ ] ` 或 `[x] `：勾没勾，方括号里那个字的位置，后面从哪里开始。
    private func task(_ line: Segment) -> (Bool, Int, Int)? {
        guard line.to - line.from >= 3, text.base[line.from] == u("["), text.base[line.from + 2] == u("]") else { return nil }
        guard line.to - line.from == 3 || isBlank(text.base[line.from + 3]) else { return nil }
        let mark = line.from + 1, isDone = lower(text.base[mark]) == u("x")
        guard isDone || isBlank(text.base[mark]) else { return nil }
        if isDone {
            sketch.chunk.asked.insert("x")
            guard inline.names.links["x"] == nil else { return nil }
        }
        return (isDone, mark, text.skipBlanks(line.from + 3, to: line.to))
    }

    // MARK: 照原样的内容

    private mutating func code(_ node: Node, at: Int, _ segments: ArraySlice<Segment>) {
        // 藏起来的围栏没有走到这里，也要数进去，不然后面的全会错位，账号块就认不出来了。
        while fence < sketch.fences.count, sketch.fences[fence].node < at { fence += 1 }
        guard fence < sketch.fences.count, sketch.fences[fence].node == at else {
            // 缩进出来的代码，结尾的空行不算。
            var segments = segments
            while let line = segments.last, text.skipBlanks(line.from, to: line.to) == line.to { segments.removeLast() }
            return literal(add(.indented, node), segments)
        }
        let info = sketch.fences[fence].info
        fence += 1
        let words = Entity.unescape(text, info.0, info.1)
        if Credential.isNamed(words) {
            add(.credential, node)
            return
        }
        let kind: Kind = switch words.prefix(while: { $0 != " " && $0 != "\t" && $0 != "{" }).lowercased() {
        case "mermaid", "chart", "charts", "markio-chart", "dot", "graphviz", "plantuml", "puml": .diagram
        case "math": .math
        default: .code
        }
        literal(add(kind, node), segments)
    }

    /// 几行接起来，最后没有换行。
    private mutating func literal(_ at: Int, _ segments: ArraySlice<Segment>, trimsEnd: Bool = false) {
        let chunk = sketch.chunk
        guard let first = segments.first, let last = segments.last else { return }
        if Content.isContiguous(segments, in: text) {
            var end = last.to
            while trimsEnd, end > first.from, isSpace(text.base[end - 1]) { end -= 1 }
            (chunk.nodes[at].from, chunk.nodes[at].to) = (Int32(first.from - sketch.start), Int32(end - sketch.start))
            return
        }
        let from = chunk.pool.count
        for (index, line) in segments.enumerated() {
            if index > 0 { chunk.pool.append(10) }
            chunk.pool.append(contentsOf: repeatElement(32, count: line.pad))
            chunk.pool.append(contentsOf: UnsafeBufferPointer(start: text.base + line.from, count: line.to - line.from))
        }
        while trimsEnd, let unit = chunk.pool.last, chunk.pool.count > from, isSpace(unit) { chunk.pool.removeLast() }
        chunk.nodes[at].isPooled = true
        (chunk.nodes[at].from, chunk.nodes[at].to) = (Int32(from), Int32(chunk.pool.count))
    }
}
