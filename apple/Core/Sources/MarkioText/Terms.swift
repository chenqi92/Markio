import Foundation

/// 把一句话拆成可以比较的小块：汉字取相邻两个字，西文取整个词，数字连同它的单位，“15 分钟”和“15 篇”不是一回事。
///
/// 和服务端是同一套，用例在 `ai/cases/find.json`。改了要把索引的 `layout` 加一。
package enum Terms {
    package static func of(_ text: String) -> Set<String> { Set(split(asked(fold(text))).map(\.word)) }

    /// 这段字里有没有问到的那几个。
    package static func of(_ text: String, among some: Wanted) -> Set<String> {
        var out = Set<String>()
        for term in split(asked(fold(text)), among: some) where some.words.contains(term.word) { out.insert(term.word) }
        return out
    }

    /// 只找这几个。一万篇都要过一遍，对不上的先看一眼就跳过，不为它造字符串。
    package struct Wanted: Sendable {
        package let words: Set<String>
        fileprivate let heads: Heads
        fileprivate let pairs: Set<UInt64>

        package init(_ words: Set<String>) {
            self.words = words
            heads = Heads(words.compactMap(\.unicodeScalars.first))
            pairs = Set(words.compactMap { word in
                let two = Array(word.unicodeScalars)
                return two.count == 2 ? Self.pair(two[0], two[1]) : nil
            })
        }

        fileprivate static func pair(_ a: Unicode.Scalar, _ b: Unicode.Scalar) -> UInt64 { UInt64(a.value) << 32 | UInt64(b.value) }
    }

    /// 开头的那几个字。先看一位就筛掉大半。
    fileprivate struct Heads: Sendable {
        private let mask: UInt64
        private let all: Set<Unicode.Scalar>
        init(_ all: some Sequence<Unicode.Scalar>) {
            self.all = Set(all)
            mask = self.all.reduce(0) { $0 | 1 << UInt64($1.value & 63) }
        }
        func contains(_ one: Unicode.Scalar) -> Bool { mask >> UInt64(one.value & 63) & 1 == 1 && all.contains(one) }
    }

    /// 在全文索引里怎么找出所有可能有它的。数字只拿数字去找，后面的单位也许隔着空格。
    package static func stub(_ word: String) -> String {
        guard let first = word.unicodeScalars.first, kind(first) == .digit else { return word }
        let digits = word.unicodeScalars.prefix { kind($0) == .digit || $0 == "." || $0 == "," }
        return String(String.UnicodeScalarView(digits))
    }

    /// 是不是在问什么。
    package static func isQuestion(_ text: String) -> Bool {
        let plain = String(String.UnicodeScalarView(fold(text))).trimmingCharacters(in: .whitespacesAndNewlines)
        guard let last = plain.last, plain.count >= 4 else { return false }
        if "?？吗呢".contains(last) || opening.contains(where: plain.hasPrefix) { return true }
        return asking.contains { plain.contains($0) && !weak.contains($0) }
    }

    /// 平常说话里也有的，光有它不算在问。
    private static let weak: Set<String> = ["你好", "您好", "谢谢", "这个", "那个", "一下", "可以", "麻烦", "想要", "please"]
    private static let opening = ["how ", "what ", "why ", "when ", "where ", "who ", "which "]

    /// 只说明这是一句问话，不说明问的是什么。先长后短，去掉时才不会剩半截。
    private static let asking = [
        "能不能够", "可不可以", "请问一下", "什么时候", "是不是", "能不能", "会不会", "有没有", "要不要", "为什么", "怎么样", "怎么办", "请问", "你好", "您好", "怎么", "如何",
        "哪一个", "哪个", "哪些", "怎样", "可以", "可否", "能否", "是否", "为何", "什么", "哪里", "哪儿", "多久", "多少", "谢谢", "麻烦", "一下", "这个", "那个", "我想", "想要", "想问",
        "how do i", "how to", "can i", "is there", "does it", "please",
    ]
    static let askingWords = asking.map { Array($0.unicodeScalars) }
    private static let askingHeads = Heads(askingWords.map { $0[0] })
    private static let askingByHead = Dictionary(grouping: askingWords.indices) { askingWords[$0][0] }

    /// 到处都有的虚字，带着它的两字组没有意义。
    private static let empty = Set("的了是在和与就都也还又很把被让给到吗呢吧啊呀么之其而且或但则因所以于这那我你他她它们个会能要有没不".unicodeScalars)

    /// 带着虚字、却有实在意思的词。没有它们，“会议”“功能”一个都找不到。
    package static let solid = Set("""
    会议 开会 例会 周会 晨会 早会 晚会 年会 大会 聚会 会员 会计 会话 会诊 社会 协会 机会 约会 体会 领会
    能力 功能 性能 智能 技能 节能 能源 能量 职能 产能 要求 要点 要素 重要 主要 摘要 纪要 提要 有限 有效
    所有 拥有 有关 有氧 持有 个人 个性 个税 都市 成都 首都 在线 存在 所在 和平 总和 饱和 到期 到达 报到
    签到 到账 还款 归还 还原 还贷 供给 给水 补给 不同 不足 不锈 不良 是非 因素 原因 基因 被子 被告 棉被
    让步 转让 就业 成就 就诊 目的 的士 了解 没收 沉没 规则 原则 把手 把关 所得 场所 厕所
    """.split(whereSeparator: \.isWhitespace).map(String.init))

    /// 英文里的虚词。
    private static let little: Set<String> = [
        "a", "an", "the", "to", "of", "in", "on", "is", "are", "be", "it", "i", "my", "do", "and", "or", "for", "with", "can", "how", "what", "why", "when", "where", "this", "that",
    ]

    /// 一个小块，和它在折叠以后的文字里的位置。
    struct Term {
        var word: String
        var range: Range<Int>
    }

    /// 问话的词换成空格。后换的看得见先换的留下的空格，所以一个词一个词来。
    static func asked(_ text: [Unicode.Scalar]) -> [Unicode.Scalar] {
        // 先过一遍，看有哪几个。大多数段落一个都没有。
        var found = Set<Int>()
        for at in text.indices where askingHeads.contains(text[at]) {
            for one in askingByHead[text[at]] ?? [] where !found.contains(one) && at + askingWords[one].count <= text.count && text[at..<at + askingWords[one].count].elementsEqual(askingWords[one]) { found.insert(one) }
        }
        if found.isEmpty { return text }
        var text = text
        // 本来没有的，只有带空格的几个会因为前面换掉了什么冒出来。
        for (at, word) in askingWords.enumerated() where found.contains(at) || word.contains(" ") {
            var (out, at, isCut) = ([Unicode.Scalar](), 0, false)
            guard text.contains(word[0]) else { continue }
            out.reserveCapacity(text.count)
            while at < text.count {
                if text[at] == word[0], at + word.count <= text.count, text[at..<at + word.count].elementsEqual(word) {
                    out.append(" ")
                    (at, isCut) = (at + word.count, true)
                } else {
                    out.append(text[at])
                    at += 1
                }
            }
            if isCut { text = out }
        }
        return text
    }

    private enum Kind { case other, han, letter, digit }

    private static func kind(_ scalar: Unicode.Scalar) -> Kind {
        switch scalar.value {
        case 0x30...0x39: return .digit
        case 0x61...0x7A, 0x41...0x5A: return .letter
        case ..<0x80: return .other
        case 0x3400...0x9FFF, 0xF900...0xFAFF, 0x20000...0x3FFFF, 0x3040...0x30FF, 0xAC00...0xD7AF: return .han
        default:
            switch scalar.properties.generalCategory {
            case .uppercaseLetter, .lowercaseLetter, .titlecaseLetter, .modifierLetter, .otherLetter, .decimalNumber, .letterNumber, .otherNumber: return .letter
            default: return .other
            }
        }
    }

    static func split(_ text: [Unicode.Scalar], among some: Wanted? = nil) -> [Term] {
        var (out, at) = ([Term](), 0)
        func word(_ range: Range<Int>) -> String { String(String.UnicodeScalarView(text[range])) }
        while at < text.count {
            let this = kind(text[at])
            var end = at + 1
            while end < text.count, kind(text[end]) == this || joins(text, end, this) { end += 1 }
            // 去结尾、带单位都不动头一个字，头一个字对不上的就不是。
            if let some, this != .han || end - at == 1, !some.heads.contains(text[at]) {
                at = end
                continue
            }
            switch this {
            case .han:
                for from in at..<max(at, end - 1) {
                    if let some, !some.heads.contains(text[from]) || !some.pairs.contains(Wanted.pair(text[from], text[from + 1])) { continue }
                    let isPlain = !empty.contains(text[from]) && !empty.contains(text[from + 1])
                    if isPlain || solid.contains(word(from..<from + 2)) { out.append(Term(word: word(from..<from + 2), range: from..<from + 2)) }
                }
                if end - at == 1, !empty.contains(text[at]) { out.append(Term(word: word(at..<end), range: at..<end)) }
            case .letter:
                let own = word(at..<end)
                if !little.contains(own) { out.append(Term(word: stem(own), range: at..<end)) }
            case .digit: out.append(Term(word: word(at..<end) + unit(text[end...]), range: at..<end))
            case .other: break
            }
            at = end
        }
        return out
    }

    /// 小数点、版本号里的点，连字符连着的词，算在一起。
    private static func joins(_ text: [Unicode.Scalar], _ at: Int, _ this: Kind) -> Bool {
        let next = at + 1 < text.count ? kind(text[at + 1]) : .other
        return switch this {
        case .digit: (text[at] == "." || text[at] == ",") && next == .digit
        case .letter: kind(text[at]) == .digit || text[at] == "-" && next == .letter
        default: false
        }
    }

    /// 全角变半角，大写变小写。一个字还是一个字，位置对得回原文。
    static func fold(_ text: String) -> [Unicode.Scalar] {
        text.unicodeScalars.map { scalar in
            var value = scalar.value
            switch value {
            case 0x41...0x5A: return Unicode.Scalar(value + 32)!
            case ..<0x80, 0x3040...0x9FFF: return scalar
            case 0xFF01...0xFF5E: value -= 0xFEE0
            case 0x3000: value = 32
            default: break
            }
            let own = Unicode.Scalar(value) ?? scalar, lower = own.properties.lowercaseMapping.unicodeScalars
            // `İ` 变小写是两个字，只取头一个。
            return lower.first ?? own
        }
    }

    /// 数字后面的单位：一两个汉字，或者一个西文词，或者百分号、度。
    private static func unit(_ rest: ArraySlice<Unicode.Scalar>) -> String {
        let rest = rest.first == " " ? rest.dropFirst() : rest
        guard let first = rest.first else { return "" }
        switch kind(first) {
        case .han:
            let two = String(String.UnicodeScalarView(rest.prefix(2)))
            return ["分钟", "小时", "个月"].contains(two) ? two : String(first)
        case .letter: return String(String.UnicodeScalarView(rest.prefix { kind($0) == .letter }))
        default: return "%℃°".unicodeScalars.contains(first) ? String(first) : ""
        }
    }

    /// 英文的单复数、过去式当一个词。只去掉常见的结尾，两边用同一种去法就行，不必是真的词。
    private static func stem(_ word: String) -> String {
        var units = Array(word.utf8)
        guard units.count >= 4, units.allSatisfy({ 0x61...0x7A ~= $0 }) else { return word }
        func ends(_ tail: String) -> Bool { units.count >= tail.utf8.count && units.suffix(tail.utf8.count).elementsEqual(tail.utf8) }
        if !ends("ss"), ends("s") { units.removeLast() }
        for tail in ["ing", "ed"] where ends(tail) && units.count - tail.utf8.count > 3 {
            units.removeLast(tail.utf8.count)
            break
        }
        if units.count > 4, ends("e") { units.removeLast() }
        return String(decoding: units, as: UTF8.self)
    }
}

/// 一段能拿来回答的文字。
package struct Passage: Hashable, Sendable {
    package var title: String
    package var section: String
    package var text: String

    package init(title: String, section: String, text: String) { (self.title, self.section, self.text) = (title, section, text) }

    /// 每个小块有多重。标题里的更重。给了 `some` 就只看那几个。
    package func weights(among some: Terms.Wanted? = nil) -> [String: Double] {
        var out: [String: Double] = [:]
        for (text, weight) in [(text, 1), (section, 1.2), (title, 1.6)] {
            for word in some.map({ Terms.of(text, among: $0) }) ?? Terms.of(text) { out[word, default: 0] += weight }
        }
        return out
    }

    /// 有几个不一样的小块。
    package var length: Int { Terms.of(text).union(Terms.of(section)).union(Terms.of(title)).count }
}

/// 找到的东西能不能当答案。
///
/// 按字面找，问法和写法差得远时盖住的就少，所以中间留一档：可能有关，摆出来让人自己看，不说“这就是答案”，也不说“没写过”。
public enum Sureness: String, Sendable {
    case nothing, maybe, clear

    package init(_ covers: some Sequence<Double>) {
        let best = covers.max() ?? 0
        self = best >= 0.45 ? .clear : best >= 0.2 ? .maybe : .nothing
    }
}

/// 给几段打分。要紧的只有四样：问了什么，每个词几段里有，一共几段，平均多长。
package struct Scale: Sendable {
    private let asked: [(word: String, rarity: Double)]
    private let total: Double
    private let average: Double

    /// `places` 是每个词在几段里出现过。哪里都没有的词最少见，正说明没写过。
    package init(_ asked: Set<String>, places: [String: Int], count: Int, length: Int) {
        // 照字的顺序加，几端加出来的尾数才一样。
        self.asked = asked.sorted { $0.utf8.lexicographicallyPrecedes($1.utf8) }.map { word in
            let here = Double(places[word] ?? 0)
            return (word, log(1 + (Double(count) - here + 0.5) / (here + 0.5)))
        }
        total = self.asked.reduce(0) { $0 + $1.rarity }
        average = length > 0 ? Double(length) / Double(count) : 1
    }

    /// 一个词都没有的是空的。
    package func score(_ weights: [String: Double], length: Int) -> (score: Double, cover: Double)? {
        let long = Double(length) / average
        var (score, cover, isHit) = (0.0, 0.0, false)
        for (word, rarity) in asked {
            guard let weight = weights[word] else { continue }
            score += rarity * weight * 2.2 / (weight + 1.2 * (0.4 + 0.6 * long))
            cover += rarity
            isHit = true
        }
        return isHit ? (score, cover / total) : nil
    }
}

/// 从一段里引出来的一两句，和问到的字。
public struct Quote: Hashable, Sendable {
    public struct Part: Hashable, Sendable {
        public var text: String
        public var isHit: Bool
    }

    public var parts: [Part] = []

    /// `most` 是最多多少字。
    package init(_ text: String, for question: String, most: Int) {
        let asked = Terms.of(question), chars = Array(text.unicodeScalars)
        var hits = [Bool](repeating: false, count: chars.count)
        for term in Terms.split(Terms.fold(text)) where asked.contains(term.word) { for at in term.range { hits[at] = true } }
        let range = Self.window(chars, hits, most)
        if range.lowerBound > 0 { parts.append(Part(text: "…", isHit: false)) }
        var at = range.lowerBound
        while at < range.upperBound {
            var end = at + 1
            while end < range.upperBound, hits[end] == hits[at] { end += 1 }
            parts.append(Part(text: String(String.UnicodeScalarView(chars[at..<end])), isHit: hits[at]))
            at = end
        }
        if range.upperBound < chars.count { parts.append(Part(text: "…", isHit: false)) }
    }

    /// 选问到的字最多的一截，头尾落在句子边上。
    private static func window(_ chars: [Unicode.Scalar], _ hits: [Bool], _ most: Int) -> Range<Int> {
        guard chars.count > most else { return 0..<chars.count }
        let starts = [0] + chars.indices.filter { $0 + 1 < chars.count && endsSentence(chars, $0) }.map { $0 + 1 }
        func count(_ range: Range<Int>) -> Int { hits[range].count { $0 } }
        // 一样多时取靠后的，问到的字离开头近。
        var (best, highest) = (0, 0)
        for from in starts {
            let total = count(from..<min(chars.count, from + most))
            if total > 0, total >= highest { (best, highest) = (from, total) }
        }
        var end = min(chars.count, best + most)
        // 截在最后一个句子结束的地方，一句都放不下才从中间断。
        if end < chars.count, let early = starts.first(where: { $0 > best + most / 3 && $0 <= end && count(best..<$0) == count(best..<end) }) { end = early }
        while best < end, chars[best].properties.isWhitespace { best += 1 }
        return best..<end
    }

    private static func endsSentence(_ chars: [Unicode.Scalar], _ at: Int) -> Bool {
        if "。！？；!?;\n".unicodeScalars.contains(chars[at]) { return true }
        return chars[at] == "." && chars[at + 1].properties.isWhitespace
    }
}
