import Foundation

/// 把一个目标写成链接里的样子，照着原来的写法。
enum LinkWriter {
    /// 改几个链接的目标。`links` 是 `text` 里的全部链接，`wanted` 是要改的位置和没有编码的新目标。
    ///
    /// 写完要重新解析一遍核对：名字里的 `$`、反引号可能和前面的配成一对，把整个链接变成公式或代码。
    /// 遇到这种情况，把有风险的字都编码再试。
    static func edits(_ text: [UInt16], _ links: [Link], _ wanted: [Range<Int>: String]) throws(Edits.Failure) -> [TextEdit] {
        for isCareful in [false, true] {
            var edits: [Range<Int>: TextEdit] = [:]
            // 几个引用式链接共用一处定义，只改一次。
            for link in links where edits[link.targetRange] == nil {
                guard let new = wanted[link.targetRange] else { continue }
                let place = LinkPlace(link, in: text), range = link.targetRange
                // 换成网址时，原来的 `#标题` 是另一篇里的，跟着一起换掉。
                let end = place.isExternal(new) ? place.anchorEnd(text, range.upperBound) : range.upperBound
                let written = place.write(new, like: String(units: text[range]), isCareful: isCareful)
                edits[range] = TextEdit(range: range.lowerBound..<end, text: written)
            }
            let sorted = edits.values.sorted { $0.range.lowerBound > $1.range.lowerBound }
            guard readsBack(Edits.put(sorted, in: text), links, wanted) else { continue }
            return sorted.filter { !text[$0.range].elementsEqual($0.text.utf16) }
        }
        throw .invalid
    }

    /// 要改的都改对了，其余的链接一个没变。
    private static func readsBack(_ text: String, _ links: [Link], _ wanted: [Range<Int>: String]) -> Bool {
        let after = analyze(text).links
        return after.count == links.count && zip(links, after).allSatisfy { old, new in
            var (target, anchor) = (old.target, old.anchor)
            if let want = wanted[old.targetRange] {
                target = want
                if new.isExternal {
                    let parts = want.split(separator: "#", maxSplits: 1, omittingEmptySubsequences: false).map(String.init)
                    (target, anchor) = (parts[0], parts.count > 1 ? parts[1] : nil)
                }
            }
            // 双链和裸网址读出来是编码过的，查找时会解开。
            return new.kind == old.kind && new.anchor == anchor && (new.target == target || Target.decode(new.target) == target)
        }
    }
}

/// 目标写在哪里，决定哪些字符不能直接写。
enum LinkPlace {
    case wiki
    /// `<…>` 里，空格可以直接写。
    case angle
    case bare
    case html
    /// 网址本身，后面没有东西把它和正文隔开。
    case auto

    init(_ link: Link, in text: [UInt16]) {
        let start = link.targetRange.lowerBound
        self = switch link.kind {
        case .wiki, .embed: .wiki
        case .auto: .auto
        default: text[link.range.lowerBound] == u("<") ? .html : start > 0 && text[start - 1] == u("<") ? .angle : .bare
        }
    }

    func isExternal(_ target: String) -> Bool { self == .wiki ? Target(name: target, anchor: nil).isExternal : Target.hasScheme(target) }

    /// 目标后面跟着的 `#标题` 到哪里为止，没有就是 `from`。
    func anchorEnd(_ text: [UInt16], _ from: Int) -> Int {
        guard from < text.count, [u("#"), u("?"), u("\\"), u("&")].contains(text[from]) else { return from }
        let end = text[from...].indices.first { at in
            switch self {
            case .wiki: text[at] == u("|") || text[at] == u("]") && at + 1 < text.count && text[at + 1] == u("]")
            case .angle: text[at] == u(">")
            default: isSpace(text[at]) || [u(")"), u(">"), u("\""), u("'")].contains(text[at])
            }
        }
        return end ?? text.count
    }

    /// `target` 是没有编码过的路径或完整网址，`old` 是原来写的目标。
    ///
    /// 该编码的才编码：原来写的是 `%E8%8C%B6` 就继续这样写，原来写的是“茶”就还写“茶”。`isCareful` 时
    /// 除了字母、数字和路径里常见的几个符号，全部编码。
    func write(_ target: String, like old: String, isCareful: Bool) -> String {
        let letters = Array(target.unicodeScalars), isExternal = isExternal(target)
        if self == .wiki { return Self.wiki(letters, isExternal, isCareful) }
        let escapesAll = self == .auto || Self.hasEncodedLetters(old)
        let keepsSpaces = self == .angle && !old.contains("%20"), keepsBrackets = Self.matchesBrackets(letters)
        var out = ""
        for (at, letter) in letters.enumerated() {
            if letter == "&", Self.startsEntity(letters, at) { out += "&amp;"; continue }
            let isPlain = switch letter {
            case _ where isCareful && !isExternal && Self.isRisky(letter): false
            case " ": keepsSpaces && at > 0 && at < letters.count - 1
            case "(", ")": keepsBrackets
            case "<", ">", "\"", "`", "\\", "|", "$": false
            case "'": self != .html
            case "#", "?": isExternal
            case "%": isExternal || !Self.startsEscape(letters, at)
            default: !YAMLScalar.isControl(letter) && (letter.isASCII || !escapesAll)
            }
            Self.push(letter, isPlain, &out)
        }
        return out
    }

    /// 双链里不解码，能直接写的都直接写。写不了的编码，解析时原样找不到会再解码一次。
    private static func wiki(_ letters: [Unicode.Scalar], _ isExternal: Bool, _ isCareful: Bool) -> String {
        let from = letters.firstIndex { !$0.isWhite } ?? letters.count, to = letters.lastIndex { !$0.isWhite } ?? -1
        func isPlain(_ at: Int) -> Bool {
            let letter = letters[at]
            let breaks = letter == "|" || letter == "[" || letter == "]" || YAMLScalar.isControl(letter) || letter == "#" && !isExternal
                || isCareful && !isExternal && isRisky(letter)
            return !breaks && !(letter.isWhite && (at < from || at > to))
        }
        let isClean = letters.indices.allSatisfy(isPlain)
        return letters.indices.reduce(into: "") { out, at in
            push(letters[at], isPlain(at) && (isClean || !(letters[at] == "%" && startsEscape(letters, at))), &out)
        }
    }

    private static func push(_ letter: Unicode.Scalar, _ isPlain: Bool, _ out: inout String) {
        guard !isPlain else { return out.unicodeScalars.append(letter) }
        for byte in String(letter).utf8 { out += (byte < 16 ? "%0" : "%") + String(byte, radix: 16, uppercase: true) }
    }

    private static func isRisky(_ letter: Unicode.Scalar) -> Bool {
        !letter.isAlphabetOrNumber && letter != "/" && letter != "." && letter != "-"
    }

    /// `%E8` 这样编码过的非 ASCII 字符。`%20` 不算，那只是不得不编码。
    private static func hasEncodedLetters(_ old: String) -> Bool {
        let letters = Array(old.unicodeScalars)
        return letters.allSatisfy(\.isASCII)
            && letters.indices.contains { startsEscape(letters, $0) && letters[$0 + 1].value >= 0x38 }
    }

    private static func startsEscape(_ letters: [Unicode.Scalar], _ at: Int) -> Bool {
        letters[at] == "%" && at + 2 < letters.count && letters[at + 1].properties.isASCIIHexDigit && letters[at + 2].properties.isASCIIHexDigit
    }

    /// 直接写会被读成实体的 `&…;`。
    private static func startsEntity(_ letters: [Unicode.Scalar], _ at: Int) -> Bool {
        let name = letters[(at + 1)...].prefix { $0 == "#" || $0.isASCII && isAlphanumeric(UInt16($0.value)) }
        return !name.isEmpty && name.endIndex < letters.count && letters[name.endIndex] == ";"
    }

    /// 括号成对、嵌套不太深时才能直接写在 `(…)` 里。
    private static func matchesBrackets(_ letters: [Unicode.Scalar]) -> Bool {
        var depth = 0
        for letter in letters {
            if letter == "(" { depth += 1 } else if letter == ")" { depth -= 1 }
            if depth < 0 || depth > 30 { return false }
        }
        return depth == 0
    }
}
