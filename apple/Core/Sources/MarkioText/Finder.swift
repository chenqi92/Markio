import Foundation

/// 要找什么。
public struct Query: Hashable, Codable, Sendable {
    public var words: String
    public var isRegex: Bool
    public var isCaseSensitive: Bool
    /// 两头挨着字母、数字、下划线的不要。只管西文：汉字写在一起不分词，照普通的字找。
    public var isWholeWord: Bool

    public init(_ words: String, isRegex: Bool = false, isCaseSensitive: Bool = false, isWholeWord: Bool = false) {
        (self.words, self.isRegex, self.isCaseSensitive, self.isWholeWord) = (words, isRegex, isCaseSensitive, isWholeWord)
    }
}

/// 找到的一处。`^` 这样的写法找到的没有字，只是一个位置。
public struct Hit: Equatable, Sendable {
    public var range: Range<Int>
    /// 正则里的 `$1`、`$2`……各是哪一段，没对上的是空的。
    public var groups: [Range<Int>?]

    public init(range: Range<Int>, groups: [Range<Int>?] = []) { (self.range, self.groups) = (range, groups) }
}

/// 在一篇里找和替换。
///
/// 文字给的是 `Array(text.utf16)`，位置都按它算。哪个线程上都能用；所在的任务取消了马上停下，报 `CancellationError`。
/// 来回试得太多的正则会把地方用完，这时改成一行一行地找，再不行的那一行跳过。
public struct Finder: Sendable {
    /// 正则写错了，`text` 是给人看的一句话。
    public struct Failure: Error, Equatable, Sendable {
        public var text: String

        public init(text: String) { self.text = text }
    }

    private enum Way: Sendable { case nothing, words(Needle), pattern(NSRegularExpression) }

    private let way: Way
    private let isRegex: Bool

    public init(_ query: Query) throws(Failure) {
        isRegex = query.isRegex
        if query.words.isEmpty {
            way = .nothing
        } else if query.isRegex {
            way = .pattern(try Pattern.compile(query))
        } else {
            way = .words(Needle(query))
        }
    }

    // MARK: 找

    /// 从前往后，互不重叠。`within` 是只在这几段里面找，`most` 是找到这么多处就停。
    public func all(in text: [UInt16], within: [Range<Int>]? = nil, most: Int = .max) throws(CancellationError) -> [Hit] {
        var hits: [Hit] = []
        for range in within ?? [0..<text.count] where hits.count < most {
            let range = range.clamped(to: 0..<text.count)
            switch way {
            case .nothing: break
            case .words(let needle): try needle.find(in: text, range, most, &hits)
            case .pattern(let pattern): try Pattern.find(pattern, in: text, range, most, &hits)
            }
        }
        return hits
    }

    /// 从选中的地方往后（往前）的下一处是第几个，到头了绕回去。`hits` 是 `all` 给的。
    public static func next(_ select: Range<Int>, in hits: [Hit], isBackward: Bool = false) -> Int? {
        guard !hits.isEmpty else { return nil }
        // 正停在没有字的一处上，要再往前走，不然原地打转。
        if isBackward {
            let after = hits.partition { $0.range.upperBound > select.lowerBound || $0.range == select }
            return after > 0 ? after - 1 : hits.count - 1
        }
        let after = hits.partition { $0.range.lowerBound >= select.upperBound && $0.range != select }
        return after < hits.count ? after : 0
    }

    // MARK: 换

    /// 这一处换成什么。正则里 `$1` 是第一组，`$0` 是整处，`$$` 是美元符号，`\n`、`\t` 是换行和制表符；不是正则就照字面。
    public func replacement(of hit: Hit, in text: [UInt16], with words: String) -> String {
        Filler(words, isRegex: isRegex, newline: Document.read(text, \.newline)).fill(hit, text)
    }

    /// 这几处都换掉。`hits` 从前往后排。
    public func change(_ hits: [Hit], in text: [UInt16], with words: String) -> TextChange {
        let filler = Filler(words, isRegex: isRegex, newline: Document.read(text, \.newline))
        return TextChange(edits: hits.reversed().map { TextEdit(range: $0.range, text: filler.fill($0, text)) })
    }
}

extension Array {
    /// 前一半都不合 `isPast`、后一半都合的，后一半从第几个开始。
    func partition(_ isPast: (Element) -> Bool) -> Int {
        var (low, high) = (0, count)
        while low < high {
            let middle = (low + high) / 2
            if isPast(self[middle]) { high = middle } else { low = middle + 1 }
        }
        return low
    }
}

/// 照字面找的几个字。
struct Needle: Sendable {
    /// 换行都写成 `\n`，不分大小写的都是小写。
    private let units: [UInt16]
    private let isCaseBlind: Bool
    private let isWhole: Bool
    /// 头一个、末一个是不是西文的字，不是就不用看外面。
    private let isWordy: (head: Bool, tail: Bool)

    init(_ query: Query) {
        (isCaseBlind, isWhole) = (!query.isCaseSensitive, query.isWholeWord)
        let words = query.words.evenLines
        units = query.isCaseSensitive ? words.units : words.units.map { LetterCase.small[Int($0)] }
        let scalars = query.words.unicodeScalars
        isWordy = (scalars.first?.isWordy ?? false, scalars.last?.isWordy ?? false)
    }

    /// 看这么多字就问一次还要不要。
    private static let stride = 1 << 20

    func find(in text: [UInt16], _ range: Range<Int>, _ most: Int, _ hits: inout [Hit]) throws(CancellationError) {
        var at = range.lowerBound
        while at < range.upperBound, hits.count < most {
            if Task.isCancelled { throw CancellationError() }
            let stop = min(at + Self.stride, range.upperBound)
            at = Document.read(text) { find(in: $0, at, stop, range.upperBound, most, &hits) }
        }
    }

    /// 从 `from` 到 `stop` 之间开头的，不能超过 `end`。给出接着从哪里找。
    private func find(in text: Units, _ from: Int, _ stop: Int, _ end: Int, _ most: Int, _ hits: inout [Hit]) -> Int {
        let first = units[0], hasReturn = first == 10
        return LetterCase.small.withUnsafeBufferPointer { small in
            var at = from
            while at < stop {
                let unit = text.base[at]
                guard (isCaseBlind ? small[Int(unit)] : unit) == first || hasReturn && unit == 13,
                    let tail = match(text, at, end, small), !isWhole || isApart(text, at, tail)
                else { at += 1; continue }
                hits.append(Hit(range: at..<tail))
                if hits.count == most { return end }
                at = tail
            }
            return at
        }
    }

    /// 从 `start` 开始对得上的话，到哪里为止。
    @inline(__always) private func match(_ text: Units, _ start: Int, _ end: Int, _ small: UnsafeBufferPointer<UInt16>) -> Int? {
        var at = start
        for want in units {
            guard at < end else { return nil }
            let unit = text.base[at]
            if want == 10, unit == 13 {
                // 一对 \r\n 算一个换行，只露出一半的不算。
                let isPair = text[at + 1] == 10
                if isPair, at + 1 == end { return nil }
                at += isPair ? 2 : 1
            } else {
                guard (isCaseBlind ? small[Int(unit)] : unit) == want else { return nil }
                at += 1
            }
        }
        return at
    }

    private func isApart(_ text: Units, _ from: Int, _ to: Int) -> Bool {
        !(isWordy.head && from > 0 && text.scalar(before: from).0.isWordy) && !(isWordy.tail && to < text.count && text.scalar(at: to).0.isWordy)
    }
}

/// 一个字变成小写是哪个字。变了以后不止一个字的当作没有小写，前后的位置才对得上。
enum LetterCase {
    static let small: [UInt16] = (0...UInt16.max).map { unit in
        // 汉字和韩文没有大小写，不用一个个问。
        guard unit < 0x3000 || unit > 0xA000, unit < 0xAC00 || unit > 0xF000, let scalar = Unicode.Scalar(unit) else { return unit }
        let small = scalar.properties.lowercaseMapping.utf16
        return small.count == 1 ? small.first! : unit
    }
}

extension Unicode.Scalar {
    /// 西文的字：字母、数字、下划线，和写在它们上面的附标。连着的算一个词。
    var isWordy: Bool { (isAlphabetOrNumber || isMark || self == "_") && !isHanOrKana }
}
