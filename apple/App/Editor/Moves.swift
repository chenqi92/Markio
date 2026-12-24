import Foundation
import MarkioText

/// 几处改动以后，原来的位置到了哪里。几千处一起改的也只排一次，一个位置找一下就有。
struct Moves {
    /// 从前往后。
    private let edits: [TextEdit]
    /// 前面几处一共多出来多少字。
    private let grown: [Int]

    init(_ edits: [TextEdit]) {
        self.edits = edits.count > 1 ? edits.sorted { $0.range.lowerBound < $1.range.lowerBound } : edits
        grown = self.edits.reduce(into: [0]) { $0.append($0.last! + $1.text.utf16.count - $1.range.count) }
    }

    /// 前面的字多了少了跟着挪；自己被换掉了，就停在换过的后面。
    func place(_ place: Int) -> Int {
        let at = edits.cut(from: { $0.range.upperBound > place || $0.range.lowerBound == place })
        guard at < edits.count, edits[at].range.lowerBound < place else { return place + grown[at] }
        return edits[at].range.lowerBound + grown[at] + edits[at].text.utf16.count
    }

    func range(_ range: NSRange) -> NSRange {
        let start = place(range.location)
        return NSRange(location: start, length: range.length > 0 ? max(0, place(NSMaxRange(range)) - start) : 0)
    }

    func range(_ range: Range<Int>) -> Range<Int> { Range(self.range(NSRange(range)))! }

    /// 一行的开头。在行首打字还是这一行，在行首回车就到了下一行。
    func line(_ place: Int) -> Int? {
        let at = edits.cut(from: { $0.range.upperBound > place || $0.range.lowerBound == place && !$0.text.hasSuffix("\n") })
        if at < edits.count, edits[at].range.lowerBound < place { return nil }
        return place + grown[at]
    }

    func veil(_ range: Range<Int>) -> Range<Int>? {
        let at = edits.cut(from: { $0.range.upperBound > range.lowerBound })
        // 在标题末尾回车，原来的标题不管它们了。
        if at > 0, edits[at - 1].range.upperBound == range.lowerBound, edits[at - 1].text.contains(where: \.isNewline) { return nil }
        if at < edits.count, edits[at].range.lowerBound <= range.upperBound { return nil }
        return range.lowerBound + grown[at]..<range.upperBound + grown[at]
    }

    /// 这几个字整个没了。
    func covers(_ range: Range<Int>) -> Bool {
        let at = edits.cut(from: { $0.range.upperBound >= range.upperBound })
        return at < edits.count && !range.isEmpty && edits[at].text.isEmpty && edits[at].range.lowerBound <= range.lowerBound
    }

    /// 这一段一个字都没碰到，它到了哪里。
    func kept(_ range: Range<Int>) -> Range<Int>? {
        let at = edits.cut(from: { $0.range.upperBound > range.lowerBound })
        if at < edits.count, edits[at].range.lowerBound < range.upperBound { return nil }
        return range.lowerBound + grown[at]..<range.upperBound + grown[at]
    }
}

extension Array {
    /// 排好的一串里，从哪一个起都算。
    func cut(from isIn: (Element) -> Bool) -> Int {
        var (low, high) = (0, count)
        while low < high {
            let middle = (low + high) / 2
            if isIn(self[middle]) { high = middle } else { low = middle + 1 }
        }
        return low
    }
}
