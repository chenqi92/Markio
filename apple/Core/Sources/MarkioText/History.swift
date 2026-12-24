import Foundation

/// 一次改动。几处从前往后排，位置都按改之前的算。
struct Step {
    struct Patch {
        var at: Int
        var old: [UInt16]
        var new: [UInt16]

        var end: Int { at + old.count }
    }

    var patches: [Patch]
    /// 改之前、改之后光标都在哪里。空的是没说，就放在最后一处改动的后面。
    var before: [Range<Int>] = []
    var after: [Range<Int>] = []

    /// 改回去要怎么改。
    var inverse: Step {
        var shift = 0
        return Step(
            patches: patches.map { patch in
                defer { shift += patch.new.count - patch.old.count }
                return Patch(at: patch.at + shift, old: patch.new, new: patch.old)
            }, before: after, after: before)
    }

    /// 给界面照着改的：从后往前排。
    var edits: [TextEdit] { patches.reversed().map { TextEdit(range: $0.at..<$0.end, text: String(units: $0.new)) } }

    /// 改完以后光标都在哪里。
    var carets: [Range<Int>] {
        guard after.isEmpty else { return after }
        let end = inverse.patches.last.map { $0.at + $0.old.count } ?? 0
        return [end..<end]
    }

    /// 占多少地方。
    var weight: Int { patches.reduce(0) { $0 + $1.old.count + $1.new.count } }

    /// 接着打的字并进来，几个光标就一处接一处。有一处碰不到一起就是 `false`。
    mutating func join(_ next: Step) -> Bool {
        guard patches.count == next.patches.count else { return false }
        var (joined, shift, edge) = (patches, 0, 0)
        for (index, last) in patches.enumerated() {
            let patch = next.patches[index], start = last.at + shift, end = start + last.new.count
            // 往前删到上一处里面去了，也分不清是谁的。
            guard patch.at >= edge, patch.at <= end, patch.end >= start else { return false }
            if index + 1 < patches.count, patch.end > patches[index + 1].at + shift + last.new.count - last.old.count { return false }
            let (before, after) = (max(0, start - patch.at), max(0, patch.end - end))
            joined[index] = Patch(
                at: last.at - before,
                old: patch.old.prefix(before) + last.old + patch.old.suffix(after),
                new: last.new.prefix(max(0, patch.at - start)) + patch.new + last.new.suffix(max(0, end - patch.end)))
            (shift, edge) = (shift + last.new.count - last.old.count, max(end, patch.end))
        }
        (patches, after) = (joined, next.after)
        return true
    }
}

/// 一行的字，拿来认一样的行。
struct Row: Hashable {
    let units: ArraySlice<UInt16>

    /// 整段一起算，一个字一个字地喂要慢好几倍。
    func hash(into hasher: inout Hasher) { units.withUnsafeBytes { hasher.combine(bytes: $0) } }
}

extension Step {
    /// 从 `old` 到 `new` 的最小改动：先一行行地比，变了的几行里再一个字一个字地比。
    static func between(_ old: [UInt16], _ new: [UInt16]) -> Step {
        let (a, b) = (lines(old), lines(new))
        var patches: [Patch] = []
        for change in Diff.changes(a, b) {
            let (from, to) = (span(change.old, a, old.count), span(change.new, b, new.count))
            closely(old[from], new[to], at: from.lowerBound, &patches)
        }
        return Step(patches: patches)
    }

    /// 含换行符。
    private static func lines(_ units: [UInt16]) -> [Row] {
        var out: [Row] = [], start = 0
        for (at, unit) in units.enumerated() where unit == 10 {
            out.append(Row(units: units[start...at]))
            start = at + 1
        }
        if start < units.count { out.append(Row(units: units[start...])) }
        return out
    }

    private static func span(_ range: Range<Int>, _ lines: [Row], _ end: Int) -> Range<Int> {
        let from = range.lowerBound < lines.count ? lines[range.lowerBound].units.startIndex : end
        return from..<(range.isEmpty ? from : lines[range.upperBound - 1].units.endIndex)
    }

    /// 两处之间至少隔这么多个没变的字才算两处，不然一句话会被拆得零零碎碎。
    private static let apart = 3
    /// 逐字比的耗时随长度涨得快，超过这么多字就整块换。
    private static let most = 3000

    private static func closely(_ old: ArraySlice<UInt16>, _ new: ArraySlice<UInt16>, at start: Int, _ out: inout [Patch]) {
        // 只拆到知道太长为止，几十兆的不用整个拆成字。
        let (a, b) = (Array(String(units: old).prefix(most + 1)), Array(String(units: new).prefix(most + 1)))
        if a.isEmpty || b.isEmpty || max(a.count, b.count) > most { return out.append(Patch(at: start, old: Array(old), new: Array(new))) }
        // 按字节比：é 的合写和拆写看上去一样，换了写法也是换了。
        var changes = Diff.changes(a.map { Array($0.utf16) }, b.map { Array($0.utf16) })
        var merged: [Diff.Change] = []
        for change in changes {
            if let last = merged.last, change.old.lowerBound - last.old.upperBound < apart,
                !a[last.old.upperBound..<change.old.lowerBound].contains(where: \.isNewline) {
                merged[merged.count - 1] = Diff.Change(
                    old: last.old.lowerBound..<change.old.upperBound, new: last.new.lowerBound..<change.new.upperBound)
            } else {
                merged.append(change)
            }
        }
        changes = merged
        var (at, place) = (0, start)
        for change in changes {
            place += a[at..<change.old.lowerBound].reduce(0) { $0 + $1.utf16.count }
            let gone = a[change.old].flatMap(\.utf16)
            out.append(Patch(at: place, old: gone, new: b[change.new].flatMap(\.utf16)))
            place += gone.count
            at = change.old.upperBound
        }
    }
}
