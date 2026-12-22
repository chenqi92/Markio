import Foundation

/// 把扫出来的几样按位置排成树。
extension InlineParser {
    /// `text` 里的位置换成块里的。
    mutating func origin(_ range: Range<Int>) -> Range<Int> {
        let from = origin(range.lowerBound)
        return from..<(range.isEmpty ? from : origin(range.upperBound - 1) + 1)
    }

    private mutating func origin(_ at: Int) -> Int { (shift.map { $0 + at } ?? content.origin(at)) - start }

    /// `from` 是正文的开头，前面的已经用掉了。
    mutating func emit(from: Int) {
        if marks.count > 1 { marks.sort { ($0.start, $1.end) < ($1.start, $0.end) } }
        var (cursor, piece, mark, entity, links) = (from, 0, 0, 0, 0)
        var open: [(mark: Mark, node: Int)] = []
        while true {
            let stop = open.last?.mark.to ?? text.count
            let nextPiece = piece < pieces.count ? pieces[piece].start : .max
            let nextMark = mark < marks.count ? marks[mark].start : .max
            let next = min(stop, nextPiece, nextMark)
            words(cursor, next, &entity, isLinked: links > 0)
            if next == nextMark, nextMark < stop {
                let it = marks[mark]
                let range = origin(it.start..<it.end)
                open.append((it, chunk.nodes.count))
                chunk.nodes.append(Node(it.kind, range.lowerBound, range.upperBound, from: it.link))
                if it.kind == .link { links += 1 }
                (cursor, mark) = (it.from, mark + 1)
            } else if next == nextPiece, nextPiece < stop {
                add(pieces[piece])
                (cursor, piece) = (pieces[piece].end, piece + 1)
            } else if let (it, node) = open.popLast() {
                chunk.nodes[node].stop = Int32(chunk.nodes.count)
                if it.kind == .link { links -= 1 }
                cursor = it.end
            } else {
                break
            }
        }
    }

    private mutating func add(_ piece: Piece) {
        var node = Node(piece.kind, 0, 0, from: piece.from, to: piece.to)
        let isBreak = piece.kind == .softBreak || piece.kind == .hardBreak
        let range = origin(isBreak ? piece.from..<piece.to : piece.start..<piece.end)
        (node.start, node.end) = (Int32(range.lowerBound), Int32(range.upperBound))
        let at = chunk.nodes.count
        switch piece.kind {
        case .link:
            (node.from, node.to) = (Int32(piece.link), 0)
            chunk.nodes.append(node)
            if piece.from < piece.to { append(.text, piece.from, piece.to) }
        case .codeSpan, .mathSpan, .escape, .htmlSpan:
            setContent(&node, piece.from, piece.to)
            chunk.nodes.append(node)
        default: chunk.nodes.append(node)
        }
        chunk.nodes[at].stop = Int32(chunk.nodes.count)
    }

    /// 两样东西中间的文字。
    private mutating func words(_ from: Int, _ to: Int, _ entity: inout Int, isLinked: Bool) {
        var from = from
        guard from < to else { return }
        if hasMail, !isLinked {
            var at = from
            while let sign = text.first(u("@"), from: at, to: to) {
                at = sign + 1
                guard let range = BareLink.mail(text, sign, from: from, to: to), !hasEntity(in: range) else { continue }
                plain(from, range.lowerBound, &entity)
                let shown = text.string(range.lowerBound, range.upperBound)
                let node = chunk.nodes.count, place = origin(range)
                let url = shown.lowercased().hasPrefix("mailto:") ? shown : "mailto:" + shown
                chunk.nodes.append(Node(.link, place.lowerBound, place.upperBound, from: chunk.links.count))
                chunk.links.append(LinkNode(kind: .auto, target: Target(url), place: place))
                append(.text, range.lowerBound, range.upperBound)
                chunk.nodes[node].stop = Int32(chunk.nodes.count)
                (from, at) = (range.upperBound, range.upperBound)
            }
        }
        plain(from, to, &entity)
    }

    private func hasEntity(in range: Range<Int>) -> Bool {
        entities.contains { $0.start < range.upperBound && $0.end > range.lowerBound }
    }

    private mutating func plain(_ from: Int, _ to: Int, _ entity: inout Int) {
        guard from < to else { return }
        while entity < entities.count, entities[entity].end <= from { entity += 1 }
        guard entity < entities.count, entities[entity].start < to else { return append(.text, from, to) }
        let range = origin(from..<to), begin = chunk.pool.count
        var at = from
        while entity < entities.count, entities[entity].start < to {
            chunk.pool.append(contentsOf: UnsafeBufferPointer(start: text.base + at, count: entities[entity].start - at))
            chunk.pool.append(contentsOf: entities[entity].text.utf16)
            at = entities[entity].end
            entity += 1
        }
        chunk.pool.append(contentsOf: UnsafeBufferPointer(start: text.base + at, count: to - at))
        var node = Node(.text, range.lowerBound, range.upperBound, from: begin, to: chunk.pool.count)
        (node.isPooled, node.stop) = (true, Int32(chunk.nodes.count + 1))
        chunk.nodes.append(node)
    }

    private mutating func append(_ kind: Kind, _ from: Int, _ to: Int) {
        let range = origin(from..<to)
        var node = Node(kind, range.lowerBound, range.upperBound)
        setContent(&node, from, to)
        node.stop = Int32(chunk.nodes.count + 1)
        chunk.nodes.append(node)
    }

    /// 内容在原文里是连着的就指向原文，不然抄到 `pool` 里。
    private mutating func setContent(_ node: inout Node, _ from: Int, _ to: Int) {
        let range = origin(from..<to)
        let hasBreak = (node.kind == .codeSpan || shift == nil) && text.first(10, from: from, to: to) != nil
        if range.count == to - from, !hasBreak {
            (node.from, node.to) = (Int32(range.lowerBound), Int32(range.upperBound))
            return
        }
        node.isPooled = true
        node.from = Int32(chunk.pool.count)
        for at in from..<to { chunk.pool.append(node.kind == .codeSpan && text.base[at] == 10 ? 32 : text.base[at]) }
        node.to = Int32(chunk.pool.count)
    }
}
