/// 快速打开时，打的几个字和一个名字像不像。
///
/// 用空格分开的几个词都要对得上，先后不论。名字里有的比路径里有的好，开头的比中间的好，连着的比隔开的好。
public struct Guess: Equatable, Sendable {
    /// 越大越像。
    public var score: Int
    /// 名字里对上的是哪几段，按 UTF-16 算。
    public var marks: [Range<Int>]

    /// 对不上就是空的。`words` 空着什么都对得上。
    public init?(_ words: String, name: String, path: String = "") {
        let words = words.split(whereSeparator: \.isWhitespace).map { Self.fold(Array($0.utf16)) }
        let raw = Array(name.utf16), name = Self.fold(raw), path = Self.fold(Array(path.utf16))
        (score, marks) = (0, [])
        for word in words {
            if let (own, found) = Self.find(word, in: name, raw) {
                score += own
                marks += found
            } else if let (own, _) = Self.find(word, in: path, path) {
                score += own / 5
            } else {
                return nil
            }
        }
        // 一样像的，名字短的在前。
        score = score * 100 - Swift.min(raw.count, 99)
        marks = Self.join(marks)
    }

    private static func find(_ word: [UInt16], in text: [UInt16], _ raw: [UInt16]) -> (Int, [Range<Int>])? {
        if let at = whole(word, in: text, raw) {
            let isStart = at == 0, isHead = isStart || isHead(at, raw)
            return (isStart ? (word.count == text.count ? 1200 : 1000) : isHead ? 800 : 600, [at..<at + word.count])
        }
        return apart(word, in: text, raw)
    }

    /// 整个连着出现在哪里，词头上的优先。
    private static func whole(_ word: [UInt16], in text: [UInt16], _ raw: [UInt16]) -> Int? {
        guard word.count <= text.count else { return nil }
        var first: Int?
        for at in 0...text.count - word.count where text[at] == word[0] && text[at..<at + word.count].elementsEqual(word) {
            if at == 0 || isHead(at, raw) { return at }
            first = first ?? at
        }
        return first
    }

    /// 几个字隔着出现，先后不变。隔得越开越不像，落在词头上的好一些。
    private static func apart(_ word: [UInt16], in text: [UInt16], _ raw: [UInt16]) -> (Int, [Range<Int>])? {
        var (at, score, marks, last) = (0, 300, [Range<Int>](), -1)
        for unit in word {
            guard let next = text[at...].firstIndex(of: unit) else { return nil }
            if last >= 0 { score -= Swift.min(next - last - 1, 20) * 4 }
            if next == 0 || isHead(next, raw) { score += 20 }
            marks.append(next..<next + 1)
            (last, at) = (next, next + 1)
        }
        return (Swift.max(1, Swift.min(score, 500)), marks)
    }

    /// 一个词从这里开始：前面是标点空格，或者大小写、中西文在这里换了。
    private static func isHead(_ at: Int, _ raw: [UInt16]) -> Bool {
        let (before, now) = (kind(raw[at - 1]), kind(raw[at]))
        return before != now && !(before == .upper && now == .lower)
    }

    private enum Kind { case lower, upper, digit, wide, mark }

    private static func kind(_ unit: UInt16) -> Kind {
        switch unit {
        case 97...122: .lower
        case 65...90: .upper
        case 48...57: .digit
        case 0...127: .mark
        default: .wide
        }
    }

    /// 只管英文大小写和全角的字母数字，每个字还占原来那么多。
    private static func fold(_ units: [UInt16]) -> [UInt16] {
        units.map { unit in
            let unit = (0xFF01...0xFF5E).contains(unit) ? unit - 0xFEE0 : unit
            return (65...90).contains(unit) ? unit + 32 : unit
        }
    }

    private static func join(_ marks: [Range<Int>]) -> [Range<Int>] {
        var out: [Range<Int>] = []
        for mark in marks.sorted(by: { ($0.lowerBound, $0.upperBound) < ($1.lowerBound, $1.upperBound) }) {
            if let last = out.last, mark.lowerBound <= last.upperBound {
                out[out.count - 1] = last.lowerBound..<Swift.max(last.upperBound, mark.upperBound)
            } else {
                out.append(mark)
            }
        }
        return out
    }
}
