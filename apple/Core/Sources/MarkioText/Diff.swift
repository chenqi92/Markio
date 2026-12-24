/// 两串东西哪里不一样。
///
/// 不用标准库的 `difference(from:)`：它在 Swift 6.3 换过算法，一样短的改法会挑不同的，新旧系统上的两台设备就会合出不一样的结果。
package enum Diff {
    /// 一处不一样：旧的这几项换成了新的那几项。
    package struct Change: Equatable, Sendable {
        package var old: Range<Int>
        package var new: Range<Int>
    }

    package static func changes<T: Hashable>(_ old: [T], _ new: [T]) -> [Change] {
        // 前后一样的先放一边，几十万行里只改了一行的，不用每一行都编号。
        var (head, tail) = (0, 0)
        while head < min(old.count, new.count), old[head] == new[head] { head += 1 }
        while tail < min(old.count, new.count) - head, old[old.count - 1 - tail] == new[new.count - 1 - tail] { tail += 1 }
        // 换成编号再比，长行只比一次。
        var numbers = [T: Int]()
        func number(_ item: T) -> Int {
            if let known = numbers[item] { return known }
            numbers[item] = numbers.count
            return numbers.count - 1
        }
        let (a, b) = (old[head..<old.count - tail].map(number), new[head..<new.count - tail].map(number))
        var pairs = [(Int, Int)]()
        match(a, b, 0..<a.count, 0..<b.count, &pairs)
        pairs.append((a.count, b.count))
        var (out, i, j) = ([Change](), 0, 0)
        for (x, y) in pairs {
            if x > i || y > j { out.append(Change(old: head + i..<head + x, new: head + j..<head + y)) }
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
        let found = Myers(Array(a[old]), Array(b[new]))
        return Array(zip(old.filter { !found.isGone[$0 - old.lowerBound] }, new.filter { !found.isNew[$0 - new.lowerBound] }))
    }
}
