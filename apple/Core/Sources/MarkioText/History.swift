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

    /// 改回去要怎么改。
    var inverse: Step {
        var shift = 0
        return Step(
            patches: patches.map { patch in
                defer { shift += patch.new.count - patch.old.count }
                return Patch(at: patch.at + shift, old: patch.new, new: patch.old)
            })
    }

    /// 给界面照着改的：从后往前排。
    var edits: [TextEdit] { patches.reversed().map { TextEdit(range: $0.at..<$0.end, text: String(units: $0.new)) } }

    /// 改完以后，光标放在最后一处的后面。
    var caret: Range<Int> {
        let end = inverse.patches.last.map { $0.at + $0.old.count } ?? 0
        return end..<end
    }

    /// 接着打的字并进来。碰不到一起就是 `false`。
    mutating func join(_ next: Patch) -> Bool {
        guard patches.count == 1 else { return false }
        let last = patches[0], end = last.at + last.new.count
        guard next.at <= end, next.end >= last.at else { return false }
        let (before, after) = (max(0, last.at - next.at), max(0, next.end - end))
        patches[0] = Patch(
            at: min(last.at, next.at),
            old: next.old.prefix(before) + last.old + next.old.suffix(after),
            new: last.new.prefix(max(0, next.at - last.at)) + next.new + last.new.suffix(max(0, end - next.end)))
        return true
    }
}

extension Step {
    /// 从 `old` 到 `new` 的最小改动：先一行行地比，变了的几行里再一个字一个字地比。
    static func between(_ old: [UInt16], _ new: [UInt16]) -> Step {
        let (a, b) = (lines(old), lines(new))
        var patches: [Patch] = []
        for change in Diff.changes(a, b) {
            let (from, to) = (span(change.old, a, old.count), span(change.new, b, new.count))
            closely(String(units: old[from]), String(units: new[to]), at: from.lowerBound, &patches)
        }
        return Step(patches: patches)
    }

    /// 含换行符。
    private static func lines(_ units: [UInt16]) -> [ArraySlice<UInt16>] {
        var out: [ArraySlice<UInt16>] = [], start = 0
        for (at, unit) in units.enumerated() where unit == 10 {
            out.append(units[start...at])
            start = at + 1
        }
        if start < units.count { out.append(units[start...]) }
        return out
    }

    private static func span(_ range: Range<Int>, _ lines: [ArraySlice<UInt16>], _ end: Int) -> Range<Int> {
        let from = range.lowerBound < lines.count ? lines[range.lowerBound].startIndex : end
        return from..<(range.isEmpty ? from : lines[range.upperBound - 1].endIndex)
    }

    /// 两处之间至少隔这么多个没变的字才算两处，不然一句话会被拆得零零碎碎。
    private static let apart = 3
    /// 逐字比的耗时随长度涨得快，超过这么多字就整块换。
    private static let most = 3000

    private static func closely(_ old: String, _ new: String, at start: Int, _ out: inout [Patch]) {
        let (a, b) = (Array(old), Array(new))
        // 按字节比：é 的合写和拆写看上去一样，换了写法也是换了。
        var changes = a.isEmpty || b.isEmpty || max(a.count, b.count) > most
            ? [Diff.Change(old: 0..<a.count, new: 0..<b.count)] : Diff.changes(a.map { Array($0.utf16) }, b.map { Array($0.utf16) })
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
