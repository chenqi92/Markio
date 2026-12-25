import Foundation
import MarkioText

/// 清洗过的字。能发出去的只有这一种，而它只能由这个文件里的清洗造出来，编译器替我们看着。
///
/// 账号块整块换掉，像密钥的长串换掉。换掉的原文不在这里面，见 `Held`。
public struct Cleaned: Hashable, Sendable {
    public let text: String
    /// 换掉了几处，界面上要说。
    public let count: Int

    fileprivate init(_ text: String, count: Int) { (self.text, self.count) = (text, count) }

    static let credential = Withheld.mark(true), secret = Withheld.mark(false)
    /// 上面那两样，也许带着编号。
    static var marks: Regex<(Substring, Substring, Substring?)> { /［(这里有一段账号信息|像是密钥)(?: ?([0-9]{1,6}))?，没有发送］/ }

    /// 字里已经有几处是换过的。
    static func withheld(in text: String) -> Int { text.contains("，没有发送］") ? text.matches(of: marks).count : 0 }

    public init(cleaning text: String) { self = Held(text).cleaned }

    /// 从一整篇里取一段。先看整篇再切：只选了半个账号块，光看选中的认不出来。
    public init(cleaning text: String, _ range: Range<Int>) { self = Held(text, range).cleaned }

    /// 从索引里拿出来的，建索引时照整篇洗过。再洗一遍，里面换掉过的几处也算数。
    static func stored(_ text: String) -> Cleaned { stored(Cleaned(cleaning: text)) }
    private static func stored(_ own: Cleaned) -> Cleaned { Cleaned(own.text, count: withheld(in: own.text)) }

    /// 要存下来的。叫停了也从头认完：半路停下的整段都算不能发，存下来就再也找不回原样了。
    public init(keeping text: String, _ range: Range<Int>? = nil) { self = Held(Sieve(text, canStop: false), range ?? 0..<text.utf16.count, false).cleaned }

    /// 几段干净的接在一起还是干净的。
    static func joined(_ parts: [Cleaned], by separator: String = "") -> Cleaned {
        let wall = separator.isEmpty ? "" : Cleaned(cleaning: separator).text
        return Cleaned(parts.map(\.text).joined(separator: wall), count: parts.reduce(0) { $0 + $1.count })
    }

    /// 只留开头这么多，切得再短也还是干净的。
    func prefix(_ units: Int) -> Cleaned { Cleaned(String(decoding: Array(text.utf16.prefix(units)), as: UTF16.self), count: count) }
    func suffix(_ units: Int) -> Cleaned { Cleaned(String(decoding: Array(text.utf16.suffix(units)), as: UTF16.self), count: count) }

    func part(_ range: Range<Int>) -> Cleaned { prefix(range.upperBound).suffix(range.count) }

    /// 两头的空白去掉。
    var trimmed: Cleaned { Cleaned(text.trimmingCharacters(in: .whitespacesAndNewlines), count: count) }

    public var isEmpty: Bool { text.isEmpty }
}

/// 存下来的对话再读出来，也要重新洗一遍。
extension Cleaned: Codable {
    public init(from decoder: any Decoder) throws { self = .stored(Cleaned(keeping: try decoder.singleValueContainer().decode(String.self))) }

    public func encode(to encoder: any Encoder) throws {
        var box = encoder.singleValueContainer()
        try box.encode(text)
    }
}

/// 认过一遍的一整篇。要从里面取好几段的，不用每取一段都从头认。
struct Sieve: Sendable {
    let units: [UInt16]
    fileprivate let holes: [Withheld.Hole]

    init(_ text: String, canStop: Bool = true) {
        units = Array(text.utf16)
        holes = Withheld.holes(in: text, units, nil, canStop: canStop)
    }

    func cleaned(_ range: Range<Int>) -> Cleaned { Held(self, range, false).cleaned }

    /// 这一段里要换掉的几处，切在两头的只算里面的。
    fileprivate func holes(in range: Range<Int>) -> [Withheld.Hole] {
        holes.map { hole in
            var own = hole
            own.range = hole.range.clamped(to: range)
            return own
        }.filter { !$0.range.isEmpty }
    }
}

/// 洗好的一段，和换下来的原文。原文只留在手边，改好的字要换回笔记里时放回原处。
public struct Held: Sendable {
    public let cleaned: Cleaned
    /// 在原文的哪里。
    public let range: Range<Int>
    /// 每一处：洗好的字里从哪里开始，换成了什么；原文里从哪里开始，原来是什么。
    private let cuts: [Cut]
    /// 人在要求里写的那几处，和原文的一起编号。它没写到不要紧。
    private let spare: [Cut]

    private struct Cut: Sendable {
        var at: Int, mark: String, from: Int, was: String, isAccount: Bool
        /// 换掉不止一处时的编号，从 1 数起。
        var number: Int?
        var end: Int { at + mark.utf16.count }
    }

    public init(_ text: String) { self.init(text, 0..<text.utf16.count) }

    /// `isNumbered` 是结果要放回笔记的：换掉不止一处就编上号，它调换了先后也放得回原处。
    public init(_ text: String, _ range: Range<Int>, isNumbered: Bool = false) { self.init(Sieve(text), range, isNumbered) }

    /// 人的要求和原文的一段，编号从要求里的数起。
    static func pair(order: String, _ text: String, _ range: Range<Int>, isNumbered: Bool) -> (order: Cleaned, held: Held) {
        let (one, two) = (Sieve(order), Sieve(text)), first = one.holes.count, isMany = isNumbered && first + two.holes(in: range).count > 1
        let told = Held(one, 0..<one.units.count, isMany ? 1 : nil), own = Held(two, range, isMany ? first + 1 : nil)
        return (told.cleaned, Held(own.cleaned, own.range, own.cuts, told.cuts))
    }

    fileprivate init(_ sieve: Sieve, _ range: Range<Int>, _ isNumbered: Bool) { self.init(sieve, range, isNumbered && sieve.holes(in: range).count > 1 ? 1 : nil) }

    /// `first` 是从几编起，空的是不编。
    private init(_ sieve: Sieve, _ range: Range<Int>, _ first: Int?) {
        let units = sieve.units, range = range.clamped(to: 0..<units.count), holes = sieve.holes(in: range)
        var (out, at, cuts) = ([UInt16](), range.lowerBound, [Cut]())
        for (index, hole) in holes.enumerated() {
            let number = first.map { $0 + index }, mark = Self.mark(hole.isAccount, number)
            out += units[at..<hole.range.lowerBound]
            cuts.append(Cut(at: out.count, mark: mark, from: hole.range.lowerBound, was: String(decoding: units[hole.range], as: UTF16.self), isAccount: hole.isAccount, number: number))
            out += mark.utf16
            at = hole.range.upperBound
        }
        (spare, cleaned, self.cuts, self.range) = ([], Cleaned(String(decoding: out + units[at..<range.upperBound], as: UTF16.self), count: cuts.count), cuts, range)
    }

    private init(_ cleaned: Cleaned, _ range: Range<Int>, _ cuts: [Cut], _ spare: [Cut]) { (self.cleaned, self.range, self.cuts, self.spare) = (cleaned, range, cuts, spare) }

    private static func mark(_ isAccount: Bool, _ number: Int?) -> String {
        let mark = isAccount ? Cleaned.credential : Cleaned.secret
        return number.map { mark.replacingOccurrences(of: "，", with: " \($0)，") } ?? mark
    }

    /// 只留放得下的那些。`isTail` 是从尾巴留起。没给看的有多少字要说出来。
    public func fitted(in room: inout Room, isTail: Bool = false) -> (held: Held, missing: Int) {
        let (kept, missing) = isTail ? room.fitTail(cleaned) : room.fit(cleaned)
        if missing == 0 { return (self, 0) }
        let whole = cleaned.text.utf16.count, own = isTail ? whole - kept.text.utf16.count..<whole : 0..<kept.text.utf16.count
        // 切在换上去的那几个字中间的，整处都不要。
        let left = cuts.filter { $0.at >= own.lowerBound && $0.end <= own.upperBound }
        let torn = cuts.first { $0.at < own.upperBound && $0.end > own.lowerBound && !(own.lowerBound <= $0.at && $0.end <= own.upperBound) }
        let edge = isTail ? torn?.end ?? own.lowerBound : torn?.at ?? own.upperBound
        let part = isTail ? kept.suffix(whole - edge) : kept.prefix(edge), at = original(edge)
        let moved = left.map { cut in
            var cut = cut
            cut.at -= isTail ? edge : 0
            return cut
        }
        return (Held(Cleaned(part.text, count: left.count), isTail ? at..<range.upperBound : range.lowerBound..<at, moved, spare), missing)
    }

    /// 洗好的字里的这一处，在原文的哪里。
    private func original(_ at: Int) -> Int {
        guard let last = cuts.last(where: { $0.at < at }) else { return range.lowerBound + at }
        return last.from + last.was.utf16.count + at - last.end
    }

    /// 改好的字里，把没发出去的照编号放回原处。缺了、重了、种类不对，就说不清该放回哪里，返回空的，不能拿去换掉原文。
    ///
    /// `isWhole` 是要拿去换掉原文的，一处都不能少。放在后面的少了几处不要紧，那几处没写到而已。
    public func restored(_ text: String, isWhole: Bool = true) -> String? {
        var (out, at, used) = ("", text.startIndex, Set<Int>())
        let all = cuts + spare
        for match in text.matches(of: Cleaned.marks) {
            let number = match.2.flatMap { Int($0) }
            // 只有一处的，写不写编号都是它。
            let found = all.count == 1 && (number ?? 1) == (all[0].number ?? 1) ? 0 : all.firstIndex { $0.number != nil && $0.number == number }
            guard let index = found, used.insert(index).inserted, all[index].isAccount == (match.1.count > 4) else { return nil }
            out += text[at..<match.range.lowerBound] + all[index].was
            at = match.range.upperBound
        }
        return isWhole && !cuts.indices.allSatisfy(used.contains) ? nil : out + text[at...]
    }
}
