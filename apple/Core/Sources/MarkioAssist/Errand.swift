import Foundation
import MarkioLibrary

/// 替人做的一件事，要发什么都备好了。
public struct Errand: Sendable {
    public let ask: Ask
    /// 给它看的那一段，和没发出去的原文。
    public let held: Held
    /// 没发出去的有几处，要求里写的也算。
    public let withheld: Int
    /// 太长放不下，有多少字没给它看。
    public let missing: Int
    /// 收拾回答的时候拿来比的。续写和整篇的事，回答的开头和原文的开头不相干，不比。
    private let before: String

    /// `range` 是整篇里给它看的那一段。光标前面的从后往前留，别的从头往后留。
    public init(_ job: Job, _ catalogue: Catalogue, text: String, range: Range<Int>, words: String = "", language: String = "", to provider: Provider, _ model: ModelInfo) {
        // 结果要放回笔记的，换掉不止一处就编上号，它调换了先后也放得回原处。
        let (order, own) = Held.pair(order: job.order(words, language: language), text, range, isNumbered: job.put != .show)
        var room = Room(context: model.context)
        room.take(catalogue.system + order.text)
        (held, missing) = own.fitted(in: &room, isTail: job.on == .before)
        withheld = order.count + held.cleaned.count
        before = job.on == .selection ? held.cleaned.text : ""
        ask = Ask(provider, model: model.id, system: Cleaned(cleaning: catalogue.system), messages: [.user(.joined([order, held.cleaned], by: "\n\n"))])
    }

    /// 收拾好的回答，没发出去的那几处还是换过的样子。`isAfter` 是放在后面、不换掉原文的。
    public func tidied(_ text: String, isAfter: Bool) -> String { Tidy.run(text, before: before, isAfter: isAfter) }

    /// 还没说完的时候给人看的。
    public func partial(_ text: String) -> String { Tidy.partial(text, before: before) }

    /// 收拾好、没发出去的也放回了原处的。说不清该放回哪里就是空的，不能放进笔记，只能拷贝。
    public func result(_ text: String, isAfter: Bool) -> String? { held.restored(tidied(text, isAfter: isAfter), isWhole: !isAfter) }
}

/// 问的时候带着的一样东西：一篇，或者选中的一段。
public struct Material: Sendable {
    /// 对模型叫什么，多半是路径。
    public var label: String
    public var text: Cleaned

    public init(label: String, text: Cleaned) { (self.label, self.text) = (label, text) }

    /// 带过的一样的就不再带第二遍。
    var stamp: String { Digest.hex(Data((label + "\n" + text.text).utf8)) }
}

/// 从笔记里找到的一段，编了号，答的时候照着写。
public struct Cite: Hashable, Sendable, Codable, Identifiable {
    public var number: Int
    public var doc: DocID
    public var name: String
    public var section: String
    /// 在那一篇的哪里，点了跳过去。
    public var range: Range<Int>
    /// 那一段开头的六十个字，洗过的。跳过去之前先对一对，后来改过的就说改过了。
    public var words: String?
    public var id: Int { number }

    public init(number: Int, doc: DocID, name: String, section: String, range: Range<Int>, words: String? = nil) {
        (self.number, self.doc, self.name, self.section, self.range, self.words) = (number, doc, name, section, range, words)
    }
}

/// 要问的一句，连同带着的东西，拼成一条发出去的话。
public struct Question: Sendable {
    public let message: Cleaned
    /// 太长没给它看的有多少字。
    public let missing: Int
    /// 编了号的几段。
    public let cites: [Cite]
    /// 这次带了哪几样，下次一样的不再带。
    let stamps: [String]

    /// 没发出去的有几处。
    public var withheld: Int { message.count }

    /// 找到的几段前后写的话。换成装得少的模型时，照它认出这几段在哪里。
    static let found = "从笔记里找到的几段：\n\n", rule = "只根据上面这几段回答，", opening = "\n<笔记>\n", closing = "\n</笔记>"

    /// `known` 是前面带过的，`number` 是编号从几往后接。
    public init(_ words: String, with materials: [Material] = [], found: [(name: String, cited: Cited)] = [], known: Set<String> = [], after number: Int = 0, room: inout Room) {
        let words = Cleaned(cleaning: words)
        room.take(words.text)
        var (parts, missing, stamps, cites) = ([Cleaned](), 0, [String](), [Cite]())
        for one in materials where !known.contains(one.stamp) && !one.text.isEmpty {
            let (kept, left) = room.fit(one.text)
            missing += left
            guard !kept.isEmpty else { continue }
            stamps.append(one.stamp)
            parts.append(.joined([Cleaned(cleaning: "《\(one.label)》" + Self.opening), kept, Cleaned(cleaning: Self.closing)]))
        }
        var passages: [Cleaned] = []
        for (name, one) in found {
            let text = Cleaned.stored(one.clean), size = Room.size(text.text)
            // 一段要么整段给，要么不给，编了号的不能只有半截。
            guard size <= room.left || passages.isEmpty else { continue }
            let kept = room.fit(text).kept, at = number + cites.count + 1
            passages.append(.joined([Cleaned(cleaning: "[\(at)] \(name)\(one.section.isEmpty ? "" : " · \(one.section)")\n"), kept]))
            cites.append(Cite(number: at, doc: one.card.id, name: one.card.name, section: one.section, range: one.range, words: String(one.clean.prefix(60))))
        }
        if !passages.isEmpty {
            parts.append(.joined([Cleaned(cleaning: Self.found), .joined(passages, by: "\n\n")]))
            parts.append(Cleaned(cleaning: Self.rule + "每句话后面写上根据的是哪一段，照 [\(number + 1)] 这样写编号。里面没写到的就直说没写到，不要编。"))
        }
        parts.append(words)
        (message, self.missing, self.stamps, self.cites) = (.joined(parts, by: "\n\n"), missing, stamps, cites)
    }
}

/// 回答里的编号。对不上的去掉，几个写在一起的拆开。一边来一边认，还没写完的先留着。
struct Numbers {
    private let known: Set<Int>
    private var held = ""
    /// 前面那个空格。编号去掉了，后面又是标点，它也就不留。
    private var gap = false
    private var ticks = 0
    /// 在几个反引号里面。零是不在代码里。
    private var code = 0

    /// 编号写成什么。后一样是前面那个字。
    private let written: @Sendable (Int, Character?) -> String
    private var last: Character?

    init(_ known: some Sequence<Int>, _ written: @escaping @Sendable (Int, Character?) -> String = { number, _ in "[\(number)]" }) { (self.known, self.written) = (Set(known), written) }

    mutating func feed(_ text: String) -> String {
        if known.isEmpty { return text }
        var out = ""
        for char in text {
            take(char, &out)
            last = out.last ?? last
        }
        return out
    }

    mutating func finish() -> String {
        var out = ""
        if !held.isEmpty { settle(next: nil, &out) } else if gap { out = " " }
        (held, gap) = ("", false)
        return out
    }

    private mutating func take(_ char: Character, _ out: inout String) {
        if !held.isEmpty {
            let isClosed = held.last.map { "]］】".contains($0) } ?? false
            if !isClosed, char.isASCII && char.isNumber || " ,，、^".contains(char) || "]］】".contains(char) && held.count > 1, held.count < 40 { return held.append(char) }
            if isClosed { settle(next: char, &out) } else { out += (gap ? " " : "") + held }
            (held, gap) = ("", false)
        }
        // 代码里的方括号不是编号。
        if char == "`" { ticks += 1 } else if ticks > 0 {
            code = code == 0 ? ticks : ticks >= code ? 0 : code
            ticks = 0
        }
        if code == 0, ticks == 0, "[［【".contains(char) { return held = String(char) }
        if gap { out.append(" ") }
        gap = code == 0 && ticks == 0 && char == " "
        if !gap { out.append(char) }
    }

    private func settle(next: Character?, _ out: inout String) {
        let words = settled(next, gap ? " " : out.last ?? last)
        if gap, !words.isEmpty || !(next.map { $0.isWhitespace || $0.isPunctuation } ?? true) { out.append(" ") }
        out += words
    }

    private func settled(_ next: Character?, _ before: Character?) -> String {
        // `[1](…)` 是链接，`[1]:` 是定义，不动。
        if next == "(" || next == ":" { return held }
        let numbers = held.dropFirst().dropLast().split(whereSeparator: { " ,，、^".contains($0) }).compactMap { Int($0) }
        if numbers.isEmpty { return held }
        return numbers.filter(known.contains).enumerated().map { written($1, $0 == 0 ? before : nil) }.joined()
    }
}
