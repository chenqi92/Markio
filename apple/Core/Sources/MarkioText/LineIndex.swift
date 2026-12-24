/// 每一行从哪里开始，位置和行号互换。行号从 0 数起，位置按 UTF-16 算。
///
/// 换行有 `\n`、`\r\n`、单独的 `\r` 三种。以换行结尾的，后面还有一行可以写字。
public struct LineIndex: Equatable, Sendable {
    /// 几十万行的文件一直带着它，一行只记四个字节。
    private var starts: [UInt32] = [0]
    /// 全篇多少个字。
    public private(set) var length: Int

    public init(_ text: [UInt16]) {
        length = text.count
        Self.collect(in: text, 1...max(1, length)) { starts.append($0) }
    }

    /// 至少有一行。
    public var count: Int { starts.count }

    /// 位置在第几行。
    public func line(at place: Int) -> Int { starts.partition { Int($0) > place } - 1 }

    /// 这一行的开头。
    public func start(of line: Int) -> Int { Int(starts[line]) }

    /// 这一行到哪里为止，含换行符。
    public func range(of line: Int) -> Range<Int> { Int(starts[line])..<(line + 1 < starts.count ? Int(starts[line + 1]) : length) }

    /// 文字改过以后跟着改。`text` 是改完的；几处从前往后排，`range` 按改之前的算，`count` 是换成了多少个字。
    public mutating func edit(_ changes: [(range: Range<Int>, count: Int)], in text: [UInt16]) {
        var shift = 0
        let patches = changes.map { change -> (range: Range<Int>, new: [UInt32]) in
            // 一处是不是行首，要看它前面一个字和后面一个字，所以两头都要重新看。
            let from = starts.partition { Int($0) >= max(change.range.lowerBound, 1) }
            let to = starts.partition { Int($0) > change.range.upperBound }
            var new: [UInt32] = []
            let start = change.range.lowerBound + shift
            if start + change.count > 0 { Self.collect(in: text, max(start, 1)...start + change.count) { new.append($0) } }
            shift += change.count - change.range.count
            return (from..<max(from, to), new)
        }
        length += shift
        // 两处挨着的，中间那个行首只算一次。
        var tidy: [(range: Range<Int>, new: [UInt32])] = [], (end, seen) = (0, UInt32(0))
        for var patch in patches {
            patch.range = max(patch.range.lowerBound, end)..<max(patch.range.upperBound, end)
            if patch.new.first == seen { patch.new.removeFirst() }
            (end, seen) = (patch.range.upperBound, patch.new.last ?? seen)
            tidy.append(patch)
        }
        starts.splice(tidy)
        // 每一处后面的都跟着挪，中间的一段只加一次。
        starts.withUnsafeMutableBufferPointer { starts in
            var (at, grown, step) = (0, 0, UInt32(0))
            for (patch, change) in zip(tidy, changes) {
                let next = patch.range.lowerBound + grown
                if step != 0 { for index in at..<next { starts[index] &+= step } }
                at = next + patch.new.count
                grown += patch.new.count - patch.range.count
                step &+= UInt32(truncatingIfNeeded: change.count - change.range.count)
            }
            for index in at..<starts.count { starts[index] &+= step }
        }
    }

    /// `range` 里哪些位置是一行的开头。
    private static func collect(in text: [UInt16], _ range: ClosedRange<Int>, _ found: (UInt32) -> Void) {
        text.withUnsafeBufferPointer { text in
            let end = min(range.upperBound, text.count)
            var at = range.lowerBound
            while at <= end {
                let unit = text[at - 1]
                if unit <= 13, unit == 10 || unit == 13 && (at == text.count || text[at] != 10) { found(UInt32(at)) }
                at += 1
            }
        }
    }
}

extension Array where Element: BitwiseCopyable {
    /// 几处一起换，中间的每一段只挪一次。几处从前往后排，位置都按换之前的算。
    mutating func splice(_ patches: [(range: Range<Int>, new: [Element])]) {
        guard patches.count > 1 else {
            if let patch = patches.first { replaceSubrange(patch.range, with: patch.new) }
            return
        }
        let old = count, total = patches.reduce(0) { $0 + $1.new.count - $1.range.count }
        if patches.allSatisfy({ $0.new.count >= $0.range.count }), let filler = first ?? patches.lazy.compactMap(\.new.first).first {
            // 都是往后挪，就从最后一段搬起，不用另开一份。
            append(contentsOf: repeatElement(filler, count: total))
            withUnsafeMutableBufferPointer { buffer in
                let base = buffer.baseAddress!
                var (end, shift) = (old, total)
                for patch in patches.reversed() {
                    let from = patch.range.upperBound
                    (base + from + shift).update(from: base + from, count: end - from)
                    shift -= patch.new.count - patch.range.count
                    patch.new.withUnsafeBufferPointer { new in
                        if let new = new.baseAddress { (base + patch.range.lowerBound + shift).update(from: new, count: patch.new.count) }
                    }
                    end = patch.range.lowerBound
                }
            }
        } else if patches.allSatisfy({ $0.new.count <= $0.range.count }) {
            withUnsafeMutableBufferPointer { buffer in
                guard let base = buffer.baseAddress else { return }
                var to = patches[0].range.lowerBound
                for (index, patch) in patches.enumerated() {
                    patch.new.withUnsafeBufferPointer { new in
                        if let new = new.baseAddress { (base + to).update(from: new, count: patch.new.count) }
                    }
                    to += patch.new.count
                    let end = index + 1 < patches.count ? patches[index + 1].range.lowerBound : old
                    (base + to).update(from: base + patch.range.upperBound, count: end - patch.range.upperBound)
                    to += end - patch.range.upperBound
                }
            }
            removeLast(-total)
        } else {
            var (out, at) = ([Element](), 0)
            out.reserveCapacity(old + total)
            for patch in patches {
                out += self[at..<patch.range.lowerBound]
                out += patch.new
                at = patch.range.upperBound
            }
            out += self[at...]
            self = out
        }
    }
}
