import Foundation

/// 一篇文字和它的语法树。改了哪里就只重算碰到的那几块，其余的原样接着用。
struct Document {
    private(set) var units: [UInt16]
    /// 每一块从哪里开始，和 `chunks` 一一对应。
    private(set) var starts: [Int] = []
    private(set) var chunks: [Chunk] = []
    private(set) var names = Names()

    /// 没有考虑混在别处的账号块时的样子。这种文档极少，多数时候和 `chunks` 是同一份。
    private var plain: [Chunk] = []
    private var hidden: [Range<Int>] = []

    init(_ text: String) {
        units = text.units
        parseAll()
    }

    var front: Front? { chunks.first?.front }

    /// 在 `units` 上做点什么。空的数组没有地址，给一个不会用到的。
    func read<T>(_ body: (Units) throws -> T) rethrows -> T { try Self.read(units, body) }

    static func read<T>(_ units: [UInt16], _ body: (Units) throws -> T) rethrows -> T {
        try units.withUnsafeBufferPointer { buffer in
            guard let base = buffer.baseAddress else {
                return try withUnsafePointer(to: 0) { try body(Units($0, count: 0)) }
            }
            return try body(Units(base, count: buffer.count))
        }
    }

    /// 第 `chunk` 块自己的原文。
    func local(_ chunk: Int, _ text: Units) -> Units {
        Units(text.base + min(starts[chunk], text.count), count: chunks[chunk].length)
    }

    // MARK: 整篇

    private mutating func parseAll() {
        let fresh = read { text -> [Sketch] in
            var sketches: [Sketch] = []
            var at = 0
            if let front = Front(text) {
                sketches.append(Self.sketch(of: front))
                at = front.body
            }
            var parser = BlockParser(text)
            while at < text.count {
                sketches.append(parser.parse(from: at))
                at += sketches[sketches.count - 1].chunk.length
            }
            return sketches
        }
        settle([], fresh, [])
    }

    private static func sketch(of front: Front) -> Sketch {
        let sketch = Sketch()
        (sketch.chunk.front, sketch.chunk.length) = (front, front.body)
        return sketch
    }

    // MARK: 改一处

    /// 几处从前往后排，位置都按改之前的算。
    mutating func edit(_ patches: [Step.Patch]) {
        // 改的地方多了，不如从头来。
        guard patches.count > 8 else {
            for patch in patches.reversed() { edit(patch.at..<patch.end, with: patch.new) }
            return
        }
        for patch in patches.reversed() { units.replaceSubrange(patch.at..<patch.end, with: patch.new) }
        parseAll()
    }

    mutating func edit(_ range: Range<Int>, with new: [UInt16]) {
        let before = units
        units.replaceSubrange(range, with: new)
        let delta = new.count - range.count, changed = range.lowerBound..<range.lowerBound + new.count
        // 属性整块有没有、到哪里为止变了，正文的起点就变了，不如从头来。
        // 开头是 `---` 的，后面哪里补上了结尾，前面一整段就成了属性。
        let old = front, mayBegin = units.starts(with: [45, 45, 45]) || units.first == 0xFEFF
        if old.map({ range.lowerBound <= $0.body }) ?? (range.lowerBound < 5 || mayBegin) {
            let front = read { Front($0) }
            guard (front == nil) == (old == nil) else { return parseAll() }
            if let old, let front {
                guard range.upperBound < old.body, front.body == old.body + delta else { return parseAll() }
                return settle([], [Self.sketch(of: front)], Array(plain[1...]))
            }
        }
        var first = firstChunk(touching: range, in: before, changed)
        if old != nil { first = max(first, 1) }
        var next = first
        let fresh = read { text -> [Sketch] in
            var parser = BlockParser(text), sketches: [Sketch] = []
            var at = first < starts.count ? starts[first] : 0
            while at < text.count {
                sketches.append(parser.parse(from: at))
                at += sketches[sketches.count - 1].chunk.length
                guard at >= changed.upperBound else { continue }
                // 后面的开头和原来对上了，剩下的照旧。
                while next < starts.count, starts[next] + delta < at { next += 1 }
                if next < starts.count, starts[next] >= range.upperBound, starts[next] + delta == at { return sketches }
            }
            next = starts.count
            return sketches
        }
        settle(Array(plain[..<first]), fresh, Array(plain[min(next, plain.count)...]))
    }

    /// 从哪一块开始重算。
    private func firstChunk(touching range: Range<Int>, in old: [UInt16], _ changed: Range<Int>) -> Int {
        guard !starts.isEmpty else { return 0 }
        var first = starts.last(at: range.lowerBound)
        // 一块的第一行变了，可能就并到前一块里去了；公式少了结尾，也会变回普通文字并过去。
        let start = starts[first]
        let line = Self.read(old) { text -> Int in
            var line = LineCursor(text)
            line.next = start
            line.read()
            return line.next
        }
        if range.lowerBound < line || line == old.count || plain[first].nodes.first?.kind == .math { first = max(0, first - 1) }
        // 前面有没写完的 `$$`，这里补上了结尾。
        guard let open = plain[..<first].firstIndex(where: \.hasOpenMath) else { return first }
        return read { text in
            var line = LineCursor(text)
            line.next = changed.lowerBound
            while line.next > 0, !isNewline(text.base[line.next - 1]) { line.next -= 1 }
            while line.next < text.count, line.next <= changed.upperBound {
                line.read()
                if line.start <= changed.upperBound, line.isMathFence { return open }
            }
            return first
        }
    }

    // MARK: 拼起来

    /// 前后的照旧，中间换成新的。引用的名字变了的，用到它的也要重算。
    private mutating func settle(_ before: [Chunk], _ fresh: [Sketch], _ after: [Chunk]) {
        var all = before
        all.append(contentsOf: fresh.map(\.chunk))
        all.append(contentsOf: after)
        if let last = all.last, last.length == 0 { all.removeLast() }
        starts.removeAll(keepingCapacity: true)
        var at = 0
        for chunk in all {
            starts.append(at)
            at += chunk.length
        }
        // 以换行结尾的，后面还有一行可以写字。原来就有的接着用，屏幕上才知道后面没变。
        if units.last.map(isNewline) ?? true {
            all.append(plain.last.flatMap { $0.length == 0 ? $0 : nil } ?? Chunk())
            starts.append(at)
        }
        hidden = all.contains { !$0.strays.isEmpty } ? hiddenRanges(all) : []
        let old = names
        names = self.names(of: all)
        let changed = old == names ? [] : Self.difference(old, names)
        read { text in
            for sketch in fresh where sketch.chunk.front == nil {
                var builder = ChunkBuilder(sketch, in: text, names: names, hidden: [])
                _ = builder.build()
            }
            guard !changed.isEmpty else { return }
            let isFresh = before.count..<before.count + fresh.count
            for index in all.indices where !isFresh.contains(index) && !all[index].asked.isDisjoint(with: changed) {
                all[index] = rebuild(starts[index], in: text, hidden: [])
            }
        }
        let views = chunks, bases = plain
        plain = all
        chunks = hidden.isEmpty ? all : masked(all, views, bases)
    }

    private func rebuild(_ start: Int, in text: Units, hidden: [Range<Int>]) -> Chunk {
        var parser = BlockParser(text)
        var builder = ChunkBuilder(parser.parse(from: start), in: text, names: names, hidden: hidden)
        return builder.build()
    }

    private func names(of chunks: [Chunk]) -> Names {
        var names = Names()
        for (index, chunk) in chunks.enumerated() where !chunk.definitions.isEmpty || !chunk.notes.isEmpty {
            // 同名的以第一个为准。
            for it in chunk.definitions where names.links[it.name] == nil {
                let place = starts[index] + it.place.lowerBound
                if !hidden.contains(where: { $0.contains(place) }) { names.links[it.name] = it.target }
            }
            names.notes.formUnion(chunk.notes.map(Names.fold))
        }
        return names
    }

    private static func difference(_ old: Names, _ new: Names) -> Set<String> {
        var changed = Set(old.notes.symmetricDifference(new.notes).map { "^" + $0 })
        for (name, target) in old.links where new.links[name] != target { changed.insert(name) }
        for name in new.links.keys where old.links[name] == nil { changed.insert(name) }
        return changed
    }

    // MARK: 混在别处的账号块

    private func hiddenRanges(_ chunks: [Chunk]) -> [Range<Int>] {
        read { text in
            var ranges: [Range<Int>] = []
            for (index, chunk) in chunks.enumerated() {
                for var stray in chunk.strays {
                    stray.at += starts[index]
                    guard stray.at >= ranges.last?.upperBound ?? 0 else { continue }
                    ranges.append(stray.at..<max(stray.at + 1, Credential.end(of: stray, in: text)))
                }
            }
            return ranges
        }
    }

    private func masked(_ all: [Chunk], _ views: [Chunk], _ bases: [Chunk]) -> [Chunk] {
        read { text in
            all.enumerated().map { index, chunk in
                let start = starts[index], end = start + chunk.length
                guard chunk.length > 0, hidden.contains(where: { $0.lowerBound < end && $0.upperBound > start }) else { return chunk }
                let view = rebuild(start, in: text, hidden: hidden)
                // 藏起来的还是那几块，就接着用上次的，屏幕上不用重画。
                if let same = bases.firstIndex(where: { $0 === chunk }), views[same].nodes == view.nodes { return views[same] }
                return view
            }
        }
    }
}

extension Names {
    static func fold(_ name: String) -> String { name.split(whereSeparator: \.isWhitespace).joined(separator: " ").lowercased() }
}

extension [Int] {
    /// 从小到大排好的，最后一个不超过 `value` 的在第几个。
    func last(at value: Int) -> Int {
        var (low, high) = (0, count)
        while high - low > 1 {
            let middle = (low + high) / 2
            if self[middle] <= value { low = middle } else { high = middle }
        }
        return low
    }
}
