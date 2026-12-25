import Foundation

/// 续写的几个字，接在光标那里该怎么写进去。
public struct Continued: Equatable, Sendable {
    /// 要写进去的全部：前面补的换行、空格也在里面。
    public var text: String
    /// 新的那几个字在 `text` 的哪里。
    public var words: Range<Int>
}

extension Draft {
    /// 接在光标那里：行里有字的，照新字是什么另起一段、换一行、补个空格；只有记号的，不再多写一遍记号。空的是这里插不得，要放到整块后面。
    ///
    /// `isBroken` 是它一开口就换了行。两头的空行先去掉了，头一行自己的空格还在。
    public func continued(at place: Int, with words: String, isBroken: Bool = false) -> Continued? {
        guard joins(at: place), !words.isEmpty else { return nil }
        let words = words.replacingOccurrences(of: "\r\n", with: "\n")
        return document.read { (text: Units) -> Continued? in
            func done(_ lead: String, _ words: String, _ tail: String = "") -> Continued {
                func fitted(_ words: String) -> String { text.newline == "\r\n" ? words.replacingOccurrences(of: "\n", with: "\r\n") : words }
                let lead = fitted(lead), words = fitted(words)
                return Continued(text: lead + words + fitted(tail), words: lead.utf16.count..<lead.utf16.count + words.utf16.count)
            }
            if isPlain {
                let (lead, own) = Self.code(text.string(text.lineStart(place), place), words, isBroken)
                return done(lead, own)
            }
            let page = Page(document, text), line = page[page.line(at: place)], from = min(line.inner, place), before = text.string(from, place), rest = text.string(place, line.tail)
            // 接着往下的几行，还在同一层引用、同一层列表里。
            let edge = line.isVerbatim ? line.inner : line.bullet?.range.lowerBound ?? line.inner, lead = page.margin(line, to: min(edge, place))
            func inside(_ words: String) -> String {
                if lead.isEmpty { return words }
                let bare = lead.trimmedEnd
                return words.split(separator: "\n", omittingEmptySubsequences: false).enumerated().map { at, line in
                    at == 0 || line.hasPrefix(lead) || line == bare ? String(line) : line.isEmpty ? bare : lead + line
                }.joined(separator: "\n")
            }
            if line.isVerbatim {
                let (gap, own) = Self.code(before, words, isBroken)
                return done(gap.isEmpty ? "" : gap + lead, inside(own))
            }

            let isBare = before.allSatisfy(\.isWhitespace), hasRest = !rest.allSatisfy(\.isWhitespace), own = words.trimmingCharacters(in: .whitespacesAndNewlines), apart = "\n" + lead.trimmedEnd + "\n"
            if isBare {
                // 只有引用、列表的记号：它又写了一遍的去掉。
                let isMarked = line.inner > line.start && place >= line.inner
                return isMarked ? done("", inside(Self.unmarked(own, line.quote, line.bullet?.kind))) : done("", inside(own), hasRest ? apart + lead : "")
            }
            let tail = hasRest ? apart + lead : ""
            switch line.kind {
            // 一行就是一样东西的，不往里添字。标题只打了井号的，还没写。
            case .heading where before.allSatisfy({ $0 == "#" || $0.isWhitespace }): break
            // 上一行是字的，正要写的一项光有个减号，会被当成标题底下的那条线。
            case .heading where before.trimmingCharacters(in: .whitespaces) == "-" && before.last?.isWhitespace == true: return done("", inside(Self.unmarked(own, 0, .dot)))
            case .heading, .rule, .picture: return nil
            // 提示块的头一行是它的题目。
            case .callout: return done("\n" + lead, inside(own), tail)
            default: break
            }
            if let sign = own.prefixMatch(of: Self.item) {
                // 接在一段话后面的，从 1 数起的才算列表。
                let isApart = line.level == 0 && sign.1.map { Int($0.dropLast()) != 1 } ?? false
                return done(isApart ? apart + lead : "\n" + lead, inside(own), tail)
            }
            if isBroken || own.prefixMatch(of: /#{1,6}[ \t]|>|```|~~~|\||\$\$/) != nil { return done(apart + lead, inside(own), tail) }
            return done(Self.isTight(before, own, isSpaced: words.first?.isWhitespace == true) ? " " : "", inside(own), Self.isTight(own, rest) ? " " : "")
        }
    }

    private static var item: Regex<(Substring, Substring?)> { /(?:[-*+]|([0-9]{1,9}[.)]))[ \t]+(?:\[[ xX]\][ \t]+)?/ }

    /// 代码、公式、图表里：它写的空格、缩进照旧，只是不和上一行挤在一起。前一样是要先补的，后一样是它的字。
    private static func code(_ before: String, _ words: String, _ isBroken: Bool) -> (String, String) {
        if !before.allSatisfy(\.isWhitespace) { return (isBroken ? "\n" : "", words) }
        return ("", !before.isEmpty && words.hasPrefix(before) ? String(words.dropFirst(before.count)) : words)
    }

    /// 开头那一样和光标前面的记号重了的去掉。
    private static func unmarked(_ words: String, _ quote: Int, _ bullet: PaintBullet.Kind?) -> String {
        var out = words[...]
        for _ in 0..<quote { if let sign = out.prefixMatch(of: />[ \t]?/) { out = out[sign.range.upperBound...] } }
        guard let bullet, let sign = out.prefixMatch(of: /(?:[-*+]|[0-9]{1,9}[.)])[ \t]+/) else { return String(out) }
        out = out[sign.range.upperBound...]
        if case .task = bullet, let box = out.prefixMatch(of: /\[[ xX]\][ \t]+/) { out = out[box.range.upperBound...] }
        return String(out)
    }

    /// 两个西文的词、西文的标点和后面的词，中间要有空格。`isSpaced` 是它自己写了空格。
    private static func isTight(_ before: String, _ after: String, isSpaced: Bool = false) -> Bool {
        func isWestern(_ one: Unicode.Scalar) -> Bool { one.value < 0x0E00 && one.isAlphabetOrNumber }
        guard let last = before.unicodeScalars.last, let next = after.unicodeScalars.first, !last.isWhite, !next.isWhite else { return false }
        // 小数点不是一句话的末尾。
        if last == ".", next.isNumeric, before.unicodeScalars.dropLast().last?.isNumeric == true { return false }
        return isWestern(next) && (isWestern(last) || ".,;:!?)]".unicodeScalars.contains(last)) || isSpaced && last.value < 0x0E00
    }
}
