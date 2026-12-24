import Foundation

/// 一篇文字和它的语法树。改了哪里就只重算碰到的那几块，其余的原样接着用。
struct Document {
    private(set) var units: [UInt16]
    /// 不是 Markdown，或者太大了，只当一串字：没有语法树，下面几样都是空的。
    let isPlain: Bool
    /// 每一块从哪里开始，和 `chunks` 一一对应。
    private(set) var starts: [Int] = []
    private(set) var chunks: [Chunk] = []
    private(set) var names = Names()

    /// 没有考虑混在别处的账号块时的样子。这种文档极少，多数时候和 `chunks` 是同一份。
    private var plain: [Chunk] = []
    private var hidden: [Range<Int>] = []

    init(_ text: String, isPlain: Bool = false) {
        self.isPlain = isPlain
        // 大文件多留一点地方，头一次打字不用把整篇搬走。
        units = text.units(spare: isPlain ? 1 << 16 : 0)
        if !isPlain { parseAll() }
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
        settle([.fresh(fresh)])
    }

    private static func sketch(of front: Front) -> Sketch {
        let sketch = Sketch()
        (sketch.chunk.front, sketch.chunk.length) = (front, front.body)
        return sketch
    }

    // MARK: 改几处

    mutating func edit(_ range: Range<Int>, with new: [UInt16]) {
        edit([Step.Patch(at: range.lowerBound, old: Array(units[range]), new: new)])
    }

    /// 几处从前往后排，位置都按改之前的算。
    mutating func edit(_ patches: [Step.Patch]) {
        guard let head = patches.first else { return }
        // 每一处从哪一块开始重算，要看改之前那一行到哪里为止。
        var firsts = isPlain ? [] : firstChunks(touching: patches)
        units.splice(patches.map { ($0.at..<$0.end, $0.new) })
        guard !isPlain else { return }

        // 属性整块有没有、到哪里为止变了，正文的起点就变了，不如从头来。
        // 开头是 `---` 的，后面哪里补上了结尾，前面一整段就成了属性。
        var pieces: [Piece] = [], done = 0, shift = 0
        let old = front, mayBegin = units.starts(with: [45, 45, 45]) || units.first == 0xFEFF
        if old.map({ head.at <= $0.body }) ?? (head.at < 5 || mayBegin) {
            let front = read { Front($0) }
            guard (front == nil) == (old == nil) else { return parseAll() }
            if let old, let front {
                while done < patches.count, patches[done].at <= old.body {
                    guard patches[done].end < old.body else { return parseAll() }
                    shift += patches[done].new.count - patches[done].old.count
                    done += 1
                }
                guard front.body == old.body + shift else { return parseAll() }
                pieces.append(.fresh([Self.sketch(of: front)]))
            }
        }
        // 前面有没写完的 `$$`，后面哪一处补上了结尾，就从那里重算。
        if let open = plain.firstIndex(where: \.hasOpenMath) { reopen(open, patches, &firsts) }

        // 前几块照旧，碰到的重算，算到开头和原来对上了，又照旧，直到下一处。
        var next = pieces.isEmpty ? 0 : 1
        let floor = old == nil ? 0 : 1
        read { text in
            while done < patches.count {
                let first = max(firsts[done], next, floor)
                if first > next { pieces.append(.kept(next..<first)) }
                next = first
                var parser = BlockParser(text), sketches: [Sketch] = []
                var at = first < starts.count ? starts[first] + shift : text.count, isMet = false
                while at < text.count, !isMet {
                    sketches.append(parser.parse(from: at))
                    at += sketches[sketches.count - 1].chunk.length
                    while done < patches.count, patches[done].at + shift + patches[done].new.count <= at {
                        shift += patches[done].new.count - patches[done].old.count
                        done += 1
                    }
                    if done < patches.count, patches[done].at + shift < at { continue }
                    while next < starts.count, starts[next] + shift < at { next += 1 }
                    isMet = next < starts.count && starts[next] + shift == at && (done == 0 || starts[next] >= patches[done - 1].end)
                }
                pieces.append(.fresh(sketches))
                if !isMet { (done, next) = (patches.count, starts.count) }
            }
        }
        if next < plain.count { pieces.append(.kept(next..<plain.count)) }
        settle(pieces)
    }

    /// 每一处从哪一块开始重算。
    private func firstChunks(touching patches: [Step.Patch]) -> [Int] {
        read { text in
            var line = LineCursor(text), chunk = -1
            return patches.map { patch in
                let first = starts.last(at: patch.at)
                if first != chunk {
                    chunk = first
                    line.next = starts[first]
                    line.read()
                }
                // 一块的第一行变了，可能就并到前一块里去了；公式少了结尾，也会变回普通文字并过去。
                let isNear = patch.at < line.next || line.next == text.count || plain[first].nodes.first?.kind == .math
                return isNear ? max(0, first - 1) : first
            }
        }
    }

    /// 改过的几行里有 `$$` 的，从 `open` 那一块重算。
    private func reopen(_ open: Int, _ patches: [Step.Patch], _ firsts: inout [Int]) {
        read { text in
            var shift = 0
            for (index, patch) in patches.enumerated() {
                let start = patch.at + shift, end = start + patch.new.count
                shift += patch.new.count - patch.old.count
                guard firsts[index] > open else { continue }
                var line = LineCursor(text)
                line.next = start
                while line.next > 0, !isNewline(text.base[line.next - 1]) { line.next -= 1 }
                while line.next < text.count, line.next <= end {
                    line.read()
                    if line.start <= end, line.isMathFence { firsts[index] = open }
                }
            }
        }
        // 前面几处也要跟着从那里算起。
        for index in firsts.indices.dropLast().reversed() { firsts[index] = min(firsts[index], firsts[index + 1]) }
    }

    /// 照旧的几块，或者重算出来的几块。
    private enum Piece { case kept(Range<Int>), fresh([Sketch]) }

    // MARK: 拼起来

    /// 照旧的和新的接在一起。引用的名字变了的，用到它的也要重算。
    private mutating func settle(_ pieces: [Piece]) {
        var all: [Chunk] = [], isFresh: [Range<Int>] = [], fresh: [Sketch] = []
        for piece in pieces {
            switch piece {
            case .kept(let range): all += plain[range]
            case .fresh(let sketches):
                isFresh.append(all.count..<all.count + sketches.count)
                all += sketches.map(\.chunk)
                fresh += sketches
            }
        }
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
            for index in all.indices where !all[index].asked.isDisjoint(with: changed) && !isFresh.contains(where: { $0.contains(index) }) {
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
