import Foundation
import MarkioText

/// 从文字上看出来：我写过去的还在不在，断在哪里，从哪一版合起。
///
/// 拿不准的都往“没写成”那边算：最多是同一句话出现两遍，认错了却会丢掉一句。
enum Traces {
    /// 合并从哪里算起。
    enum Start: Equatable {
        /// 两边都有过的一版。
        case agreed(String)
        /// 我写过去的被盖掉了，对方是从这一版改起的，空的是从没有改起。
        case overrun(String?)
        /// 我上次没传完，那边可能只剩前半截，还可能被人接着改过。
        case unfinished(String?)
        case nowhere
    }

    /// 我从 `before` 改到 `mine` 新写的每一行，在 `theirs` 里是不是一字不差地都在，而且一样多。
    ///
    /// 差一个字也不算：“第〔1〕段”和“第〔9〕段”、“买 2 盒”和“买 3 盒”都是两件事。
    static func isThere(before: String, mine: String, theirs: String) -> Bool {
        let (old, new) = (lines(before), lines(mine))
        let written = Set(Merge.changes(old, new).flatMap { new[$0.new] }.filter { !Merge.isBlank($0) })
        if written.isEmpty { return true }
        let (own, there) = (count(new), count(lines(theirs)))
        return written.allSatisfy { there[$0, default: 0] >= own[$0, default: 0] }
    }

    /// 我新写的，在 `theirs` 里少了哪几行，各少几处。别处接着我那一行往下写的不算少：我写的一个字还在。
    static func missing(before: String, mine: String, theirs: String) -> [Substring: Int] {
        let (old, all) = (count(lines(before)), lines(theirs))
        let there = count(all), grown = Grown(all.filter { old[$0] == nil }, least: 5)
        return count(lines(mine)).reduce(into: [:]) { out, one in
            let (line, own) = one
            guard own > old[line, default: 0], !Merge.isBlank(line), there[line, default: 0] < own else { return }
            if grown.count(from: line) >= own { return }
            out[line] = own - there[line, default: 0]
        }
    }

    /// 哪些行是在另一行的后面或者前面接着写出来的。按头尾几个字分好组，几千行对几千行也不慢。
    private struct Grown {
        /// 不到这么多字的不算：太短的在别处碰巧就能对上。
        let least: Int
        private var heads: [Substring: [Substring]] = [:], tails: [Substring: [Substring]] = [:]

        init(_ lines: [Substring], least: Int) {
            self.least = least
            for line in lines where line.count >= least {
                heads[line.prefix(least), default: []].append(line)
                tails[line.suffix(least), default: []].append(line)
            }
        }

        func count(from line: Substring) -> Int {
            guard line.count >= least else { return 0 }
            let after = heads[line.prefix(least)]?.count { $0.utf8.starts(with: line.utf8) } ?? 0
            let before = tails[line.suffix(least)]?.count { $0 != line && $0.utf8.reversed().starts(with: line.utf8.reversed()) } ?? 0
            return after + before
        }
    }

    /// 没等到回音的那一次写成了没有：新写的都在，而且对方那份离我写的更近。
    static func landed(before: String, mine: String, theirs: String) -> Bool {
        isThere(before: before, mine: mine, theirs: theirs) && distance(mine, theirs) < distance(before, theirs)
    }

    private static func lines(_ text: String) -> [Substring] {
        Merge.lines(text.utf8.contains(13) ? text.replacingOccurrences(of: "\r\n", with: "\n") : text)
    }

    private static func count(_ lines: [Substring]) -> [Substring: Int] { lines.reduce(into: [:]) { $0[$1, default: 0] += 1 } }

    private static func distance(_ a: String, _ b: String) -> Int {
        Merge.changes(lines(a), lines(b)).reduce(0) { $0 + $1.old.count + $1.new.count }
    }

    /// 照 `start` 合。`before` 是起点的原文。
    static func merge(_ start: Start, before: String?, mine: String, theirs: String) -> Merge.Result {
        switch start {
        case .nowhere: return Merge.text(base: nil, mine: mine, theirs: theirs)
        case .agreed:
            // 起点的原文没留下，就当各写各的。
            return Merge.text(base: before, mine: mine, theirs: theirs)
        case .overrun:
            // 只添不减，而且只添少了的。要是连带把对方的行换回我的，两台设备都以为自己被盖掉时，会来回换个没完。
            var need = missing(before: before ?? "", mine: mine, theirs: theirs)
            let (old, new) = (lines(before ?? ""), lines(mine))
            var (kept, at) = ([Substring](), 0)
            for change in Merge.changes(old, new) {
                let added = new[change.new].filter { line in
                    if Merge.isBlank(line) { return true }
                    guard let left = need[line], left > 0 else { return false }
                    need[line] = left - 1
                    return true
                }
                let isEmpty = added.allSatisfy(Merge.isBlank), grown = Grown(added, least: 1)
                // 原来的那一行整个还在我改过的里面，才用我的换掉它。
                kept += old[at..<change.old.lowerBound] + old[change.old].filter { line in Merge.isBlank(line) || grown.count(from: line) == 0 }
                if !isEmpty { kept += added }
                at = change.old.upperBound
            }
            return Merge.text(base: before ?? "", mine: (kept + old[at...]).joined(separator: "\n"), theirs: theirs)
        case .unfinished:
            // 少掉的不能当成是别人删的，只拿两边都还有的当起点。
            let whole = mended(mine: lines(mine), theirs: lines(theirs))
            let shared = Merge.kept(lines(before ?? ""), in: whole)
            return Merge.text(base: shared.joined(separator: "\n"), mine: mine, theirs: whole.joined(separator: "\n"))
        }
    }

    /// 断在半路的那一行照我写的补完整，免得合出来一行整的、一行半截的。
    ///
    /// 别处接着往下写的话，它会夹在中间。开头一样的有好几行，先认上一行也对得上的。
    static func mended(mine: [Substring], theirs: [Substring]) -> [Substring] {
        let (known, there) = (Set(mine), Set(theirs))
        for (at, half) in theirs.enumerated() where !half.isEmpty && !known.contains(half) {
            let whole = mine.indices.filter { mine[$0].utf8.starts(with: half.utf8) && !there.contains(mine[$0]) }
            guard let first = whole.first else { continue }
            let follows = whole.first { at > 0 && $0 > 0 && mine[$0 - 1] == theirs[at - 1] }
            return theirs[..<at] + [mine[follows ?? first]] + theirs[(at + 1)...]
        }
        return theirs
    }

    /// 像不像只传了前半截：结尾的几行没了，剩下的最后一行又断在半路。
    static func looksCut(before: Data?, theirs: Data) -> Bool {
        // 断在一个字的中间，一看就知道。
        if String(validating: theirs, as: UTF8.self) == nil, isInsideWord(theirs) { return true }
        guard let before, !before.isEmpty else { return false }
        if theirs.isEmpty { return true }
        guard let old = String(validating: before, as: UTF8.self), let new = String(validating: theirs, as: UTF8.self) else { return false }
        let (oldLines, newLines) = (lines(old), lines(new))
        guard let last = newLines.last, !last.isEmpty, let ending = oldLines.last(where: { !Merge.isBlank($0) }) else { return false }
        let isBroken = oldLines.last?.isEmpty == true || oldLines.contains { $0 != last && $0.utf8.starts(with: last.utf8) }
        return isBroken && !newLines.contains(ending)
    }

    private static func isInsideWord(_ data: Data) -> Bool {
        (1...3).contains { cut in
            data.count > cut && data[data.index(data.endIndex, offsetBy: -cut)] >= 0xc0 && String(validating: data.dropLast(cut), as: UTF8.self) != nil
        }
    }
}
