import Foundation

/// 两边都改过的一篇合成一份。
public enum Merge {
    public enum Result: Equatable, Sendable {
        case merged(String)
        /// 同一处改得不一样，合不到一起，两份都要留。
        case clash
    }

    /// `base` 是分开之前的那一份。两边各自新建的没有。
    public static func text(base: String?, mine: String, theirs: String) -> Result {
        if mine == theirs { return .merged(mine) }
        let (own, their) = (Plain(mine), Plain(theirs))
        guard let base else { return twins(own, their) }
        let old = Plain(base)
        guard let lines = weave(old.lines, own.lines, their.lines, settle: settleLines) else { return .clash }
        var text = lines.joined(separator: "\n")
        if (own.isOpen == old.isOpen ? their : own).isOpen, text.hasSuffix("\n") { text.removeLast() }
        if breaksFrontMatter(text, own.text, their.text) { return .clash }
        // 换行符谁改过就听谁的，都改过听自己的。
        return .merged((own.isCRLF == old.isCRLF ? their : own).write(text))
    }

    /// 没有共同的起点，多半出自同一个模板的才合：相同的行要过半。
    private static func twins(_ mine: Plain, _ theirs: Plain) -> Result {
        let solid = { (lines: [Substring]) in lines.count { !isBlank($0) } }
        let smaller = min(solid(mine.lines), solid(theirs.lines))
        if smaller == 0 { return .merged(solid(mine.lines) == 0 ? theirs.write(theirs.text) : mine.write(mine.text)) }
        let shared = kept(mine.lines, in: theirs.lines)
        guard solid(shared) * 2 > smaller else { return .clash }
        return text(base: shared.joined(separator: "\n"), mine: mine.text, theirs: theirs.write(theirs.text))
    }

    /// `lines` 里按顺序还留在 `other` 里的那些。
    package static func kept(_ lines: [Substring], in other: [Substring]) -> [Substring] {
        var (out, at) = ([Substring](), 0)
        for change in changes(lines, other) {
            out += lines[at..<change.old.lowerBound]
            at = change.old.upperBound
        }
        return out + lines[at...]
    }

    package static func isBlank(_ line: Substring) -> Bool { line.unicodeScalars.allSatisfy(\.properties.isWhitespace) }

    /// 按行切开，不带换行符。末尾有换行的，最后多一个空的，拼回去才和原文一样。
    package static func lines(_ text: String) -> [Substring] {
        text.utf8.split(separator: UInt8(ascii: "\n"), omittingEmptySubsequences: false).map(Substring.init)
    }
}

/// 换行符统一以后的一份。
private struct Plain {
    var text: String
    /// 最后总有一个空的，末行有没有换行都一样比。
    var lines: [Substring]
    /// 末行没有换行。
    var isOpen: Bool
    var isCRLF: Bool

    init(_ raw: String) {
        let returns = raw.utf8.count { $0 == 13 }
        text = returns == 0 ? raw : raw.replacingOccurrences(of: "\r\n", with: "\n")
        lines = Merge.lines(text)
        isCRLF = returns > 0 && returns * 2 > lines.count - 1
        isOpen = lines.last?.isEmpty == false
        if isOpen { lines.append("") }
    }

    func write(_ text: String) -> String { isCRLF ? text.replacingOccurrences(of: "\n", with: "\r\n") : text }
}

// MARK: 编到一起

extension Merge {
    private typealias Settle = (_ base: ArraySlice<Substring>, _ mine: [Substring], _ theirs: [Substring]) -> [Substring]?

    /// 按 `base` 的顺序把两边的改动编到一起，碰上的交给 `settle`。它也没办法就是空的。
    private static func weave(
        _ base: [Substring], _ mine: [Substring], _ theirs: [Substring], touching: Bool = false, settle: Settle
    ) -> [Substring]? {
        var (left, right) = (changes(base, mine)[...], changes(base, theirs)[...])
        var (out, at) = ([Substring](), 0)
        while let first = [left.first, right.first].compactMap({ $0 }).min(by: comesBefore) {
            out += base[at..<first.old.lowerBound]
            var span = first.old
            var (ours, others) = ([Change](), [Change]())
            if left.first == first { ours.append(left.removeFirst()) } else { others.append(right.removeFirst()) }
            // 把真正碰上的都并进来。
            while true {
                if let next = left.first, meets(span, next.old, touching) {
                    ours.append(left.removeFirst())
                    span = span.lowerBound..<max(span.upperBound, next.old.upperBound)
                } else if let next = right.first, meets(span, next.old, touching) {
                    others.append(right.removeFirst())
                    span = span.lowerBound..<max(span.upperBound, next.old.upperBound)
                } else {
                    break
                }
            }
            let own = side(base, mine, ours, span), their = side(base, theirs, others, span)
            if own == their || others.isEmpty {
                out += own
            } else if ours.isEmpty {
                out += their
            } else {
                guard let settled = settle(base[span], own, their) else { return nil }
                out += settled
            }
            at = span.upperBound
        }
        return out + base[at...]
    }

    /// 同一个地方，插入的排在改动前面。
    private static func comesBefore(_ a: Change, _ b: Change) -> Bool {
        (a.old.lowerBound, a.old.upperBound) < (b.old.lowerBound, b.old.upperBound)
    }

    /// 头尾相接不算碰上：任务列表里相邻两行各勾各的很常见。两边插在同一点算。
    private static func meets(_ a: Range<Int>, _ b: Range<Int>, _ touching: Bool) -> Bool {
        if touching { return a.lowerBound <= b.upperBound && b.lowerBound <= a.upperBound }
        if a.isEmpty && b.isEmpty { return a.lowerBound == b.lowerBound }
        return a.lowerBound < b.upperBound && b.lowerBound < a.upperBound
    }

    /// 一边在 `base` 的 `span` 这一段上最后的样子。
    private static func side(_ base: [Substring], _ new: [Substring], _ changes: [Change], _ span: Range<Int>) -> [Substring] {
        var (out, at) = ([Substring](), span.lowerBound)
        for change in changes {
            out += base[at..<change.old.lowerBound] + new[change.new]
            at = change.old.upperBound
        }
        return out + base[at..<span.upperBound]
    }

    private static func settleLines(_ base: ArraySlice<Substring>, _ mine: [Substring], _ theirs: [Substring]) -> [Substring]? {
        // 一边删一边改，留下改过的。
        if mine.allSatisfy(isBlank) { return theirs }
        if theirs.allSatisfy(isBlank) { return mine }
        if base.allSatisfy(isBlank) { return both(mine, theirs) }
        let cut = { (lines: [Substring]) in words(lines.joined(separator: "\n")) }
        let (old, own, their) = (cut(Array(base)), cut(mine), cut(theirs))
        // 改掉一大半的已经是另一句话，逐词拼出来不通。
        guard kept(old, in: own).count * 2 >= old.count, kept(old, in: their).count * 2 >= old.count,
              let merged = weave(old, own, their, touching: true, settle: settleWords)
        else { return nil }
        return lines(merged.joined())
    }

    /// 接在同一个词后面写的，一边正好包着另一边就用长的。
    private static func settleWords(_ base: ArraySlice<Substring>, _ mine: [Substring], _ theirs: [Substring]) -> [Substring]? {
        guard base.isEmpty else { return nil }
        return mine.starts(with: theirs) ? mine : theirs.starts(with: mine) ? theirs : nil
    }

    /// 在同一处各加各的：一样的行留一遍，其余都留，对方的在前。
    private static func both(_ mine: [Substring], _ theirs: [Substring]) -> [Substring] {
        var (out, at) = ([Substring](), 0)
        for change in changes(theirs, mine) {
            out += theirs[at..<change.old.upperBound] + mine[change.new]
            at = change.old.upperBound
        }
        return out + theirs[at...]
    }

    /// 字母数字连着的算一个词，其余一个字算一个。
    package static func words(_ text: String) -> [Substring] {
        var (out, start, inWord) = ([Substring](), text.startIndex, false)
        for at in text.indices {
            let c = text[at], joins = c.isASCII && (c.isLetter || c.isNumber)
            if at > start, !(joins && inWord) {
                out.append(text[start..<at])
                start = at
            }
            inWord = joins
        }
        if start < text.endIndex { out.append(text[start...]) }
        return out
    }
}

// MARK: 属性

extension Merge {
    /// 两边各加了同一个键，逐行合会留下两个，属性就读不出来了。
    private static func breaksFrontMatter(_ merged: String, _ mine: String, _ theirs: String) -> Bool {
        let (own, their, all) = (keys(mine), keys(theirs), keys(merged))
        guard let own, let their else {
            // 只有一边有属性，另一边又不是空的，多半是一边加上、一边删掉，合完有没有都行，但不能只剩半截。
            return all == nil && merged.hasPrefix("---\n") && !(mine.hasPrefix("---\n") && theirs.hasPrefix("---\n"))
        }
        guard let all else { return true }
        let isSound = { (keys: [Substring]) in Set(keys).count == keys.count }
        return isSound(own) && isSound(their) && !isSound(all) || !Set(own).intersection(their).isSubset(of: all)
    }

    /// 开头属性里最外一层的键。没有属性的是空的。
    private static func keys(_ text: String) -> [Substring]? {
        guard text.hasPrefix("---\n") else { return nil }
        var out = [Substring]()
        for line in lines(text).dropFirst() {
            if line == "---" { return out }
            guard let first = line.first, !" \t#-".contains(first), let colon = line.firstIndex(of: ":") else { continue }
            out.append(line[..<colon])
        }
        return nil
    }
}

// MARK: 比较

extension Merge {
    /// 一处不一样：旧的这几项换成了新的那几项。
    package struct Change: Equatable, Sendable {
        package var old: Range<Int>
        package var new: Range<Int>
    }

    package static func changes<T: Hashable>(_ old: [T], _ new: [T]) -> [Change] {
        // 换成编号再比，长行只比一次。
        var numbers = [T: Int]()
        func number(_ item: T) -> Int {
            if let known = numbers[item] { return known }
            numbers[item] = numbers.count
            return numbers.count - 1
        }
        let (a, b) = (old.map(number), new.map(number))
        var pairs = [(Int, Int)]()
        match(a, b, 0..<a.count, 0..<b.count, &pairs)
        pairs.append((a.count, b.count))
        var (out, i, j) = ([Change](), 0, 0)
        for (x, y) in pairs {
            if x > i || y > j { out.append(Change(old: i..<x, new: j..<y)) }
            (i, j) = (x + 1, y + 1)
        }
        return out
    }

    /// 找出两边对得上的，按顺序放进 `pairs`。先认两边都只出现一次的，免得拿空行这些去凑。
    private static func match(_ a: [Int], _ b: [Int], _ old: Range<Int>, _ new: Range<Int>, _ pairs: inout [(Int, Int)]) {
        var (i, j, x, y) = (old.lowerBound, new.lowerBound, old.upperBound, new.upperBound)
        while i < x, j < y, a[i] == b[j] {
            pairs.append((i, j))
            (i, j) = (i + 1, j + 1)
        }
        while i < x, j < y, a[x - 1] == b[y - 1] { (x, y) = (x - 1, y - 1) }
        if i < x, j < y {
            let anchors = anchors(a, b, i..<x, j..<y)
            if anchors.isEmpty {
                pairs += plain(a, b, i..<x, j..<y)
            } else {
                for (p, q) in anchors {
                    match(a, b, i..<p, j..<q, &pairs)
                    pairs.append((p, q))
                    (i, j) = (p + 1, q + 1)
                }
                match(a, b, i..<x, j..<y, &pairs)
            }
        }
        for step in 0..<(old.upperBound - x) { pairs.append((x + step, y + step)) }
    }

    /// 两边都只出现一次、先后也一致的。
    private static func anchors(_ a: [Int], _ b: [Int], _ old: Range<Int>, _ new: Range<Int>) -> [(Int, Int)] {
        var (there, here) = ([Int: Int](), [Int: Int]())
        for j in new { there[b[j]] = there[b[j]] == nil ? j : -1 }
        for i in old { here[a[i], default: 0] += 1 }
        // 最长的一串递增。
        var (piles, nodes) = ([Int](), [(at: (Int, Int), below: Int)]())
        for i in old where here[a[i]] == 1 {
            guard let j = there[a[i]], j >= 0 else { continue }
            var (low, high) = (0, piles.count)
            while low < high {
                let middle = (low + high) / 2
                if nodes[piles[middle]].at.1 < j { low = middle + 1 } else { high = middle }
            }
            nodes.append(((i, j), low > 0 ? piles[low - 1] : -1))
            if low == piles.count { piles.append(nodes.count - 1) } else { piles[low] = nodes.count - 1 }
        }
        var (out, at) = ([(Int, Int)](), piles.last ?? -1)
        while at >= 0 {
            out.append(nodes[at].at)
            at = nodes[at].below
        }
        return out.reversed()
    }

    /// 没有只出现一次的，老老实实比。太大的算整段换掉，细比没有意义还很慢。
    private static func plain(_ a: [Int], _ b: [Int], _ old: Range<Int>, _ new: Range<Int>) -> [(Int, Int)] {
        guard old.count + new.count <= 4_000 else { return [] }
        let difference = b[new].difference(from: a[old])
        let gone = Set(difference.removals.map(\.offset)), come = Set(difference.insertions.map(\.offset))
        return Array(zip(old.filter { !gone.contains($0 - old.lowerBound) }, new.filter { !come.contains($0 - new.lowerBound) }))
    }
}

private extension CollectionDifference.Change {
    var offset: Int {
        switch self {
        case let .insert(offset, _, _), let .remove(offset, _, _): offset
        }
    }
}
