import Foundation

/// 不同步哪些：写法和 `.gitignore` 一样，照真的 git 的答案。
///
/// git 是一个字节一个字节比的，一个汉字算三个，这里也一样，免得两边说的不同。
struct Ignoring: Sendable {
    /// 一行规矩。
    struct Rule: Sendable {
        /// 一层一段，`**` 是随便几层。
        var parts: [[UInt8]]
        /// 只管文件夹。
        var isOnly: Bool
        /// 前面不要的，这一条挑回来。
        var isBack: Bool

        /// 没写成的、只有说明的是空的。
        init?(_ line: some StringProtocol) {
            var line = Array(line.utf8)[...]
            if line.last == 13 { line.removeLast() }
            if line.first == UInt8(ascii: "#") { return nil }
            // 行尾的空格不算，前面加了反斜杠的才算。
            while line.last == 32, line.dropLast().reversed().prefix(while: { $0 == 92 }).count % 2 == 0 { line.removeLast() }
            isBack = line.first == UInt8(ascii: "!")
            if isBack { line.removeFirst() }
            isOnly = line.last == 47
            if isOnly { line.removeLast() }
            // 中间、开头有斜杠的，从最上面一层算起。
            let isPinned = line.contains(47)
            parts = line.split(separator: 47).map(Array.init)
            if parts.isEmpty { return nil }
            if !isPinned { parts.insert(Self.any, at: 0) }
        }

        private static let any: [UInt8] = [42, 42]

        /// `path` 一层一段。
        ///
        /// `**` 先当成一层都没有，对不上再让它多吃一层。只退回最后那一个：前面的已经用最少的层数对上了，重来也不会更好。
        /// 每个都重来的话，几个凑在一起一比就是几分钟，规矩又是仓库里来的，谁能推谁就能写。
        func holds(_ path: ArraySlice<[UInt8]>) -> Bool {
            var (rule, rest) = (parts[...], path), back: (rule: ArraySlice<[UInt8]>, rest: ArraySlice<[UInt8]>)?
            while true {
                if rule.first == Self.any {
                    // 写在最后的是里面的全部，文件夹自己不算。
                    if rule.count == 1 { return !rest.isEmpty }
                    rule.removeFirst()
                    back = (rule, rest)
                } else if let part = rule.first, let level = rest.first, Self.matches(part[...], level[...]) {
                    (rule, rest) = (rule.dropFirst(), rest.dropFirst())
                } else if rule.isEmpty, rest.isEmpty { return true } else {
                    guard let last = back, !last.rest.isEmpty else { return false }
                    (rule, rest) = (last.rule, last.rest.dropFirst())
                    back = (rule, rest)
                }
            }
        }

        /// 一层里的名字：`*`、`?`、`[…]`，反斜杠后面的照字面。`*` 和上面的 `**` 一样，只退回最后那一个。
        private static func matches(_ rule: ArraySlice<UInt8>, _ name: ArraySlice<UInt8>) -> Bool {
            var (rule, name) = (rule, name), back: (rule: ArraySlice<UInt8>, name: ArraySlice<UInt8>)?
            while true {
                if rule.first == UInt8(ascii: "*") {
                    rule = rule.drop { $0 == UInt8(ascii: "*") }
                    if rule.isEmpty { return true }
                    back = (rule, name)
                } else if let unit = name.first, let next = one(rule, unit) {
                    (rule, name) = (next, name.dropFirst())
                } else if rule.isEmpty, name.isEmpty { return true } else {
                    guard let last = back, !last.name.isEmpty else { return false }
                    (rule, name) = (last.rule, last.name.dropFirst())
                    back = (rule, name)
                }
            }
        }

        /// 头一个记号对得上 `unit` 的，返回后面剩下的。
        private static func one(_ rule: ArraySlice<UInt8>, _ unit: UInt8) -> ArraySlice<UInt8>? {
            var rule = rule
            guard let sign = rule.popFirst() else { return nil }
            switch sign {
            case UInt8(ascii: "?"): return rule
            case UInt8(ascii: "["): return choice(rule, unit).flatMap { $0.isIn ? $0.rest : nil }
            case 92 where !rule.isEmpty: return rule.removeFirst() == unit ? rule : nil
            default: return sign == unit ? rule : nil
            }
        }

        /// 方括号里挑一个，返回收尾以后剩下的。没有收尾的是空的，什么都对不上。
        private static func choice(_ rule: ArraySlice<UInt8>, _ unit: UInt8) -> (rest: ArraySlice<UInt8>, isIn: Bool)? {
            var (rule, isIn, isFirst) = (rule, false, true)
            let isNot = rule.first == UInt8(ascii: "!") || rule.first == UInt8(ascii: "^")
            if isNot { rule.removeFirst() }
            while var from = rule.popFirst() {
                if from == UInt8(ascii: "]"), !isFirst { return (rule, isIn != isNot) }
                isFirst = false
                if from == UInt8(ascii: "["), rule.first == UInt8(ascii: ":"), let end = rule.indices.dropFirst().first(where: { rule[$0] == UInt8(ascii: ":") && rule[rule.index(after: $0)...].first == UInt8(ascii: "]") }) {
                    if isKind(String(decoding: rule[(rule.startIndex + 1)..<end], as: UTF8.self), unit) { isIn = true }
                    rule = rule[(end + 2)...]
                    continue
                }
                if from == 92, let next = rule.popFirst() { from = next }
                var to = from
                if rule.first == UInt8(ascii: "-"), let next = rule.dropFirst().first, next != UInt8(ascii: "]") {
                    rule = rule.dropFirst(2)
                    to = next == 92 ? rule.popFirst() ?? next : next
                }
                if from <= to, from...to ~= unit { isIn = true }
            }
            return nil
        }

        private static func isKind(_ kind: String, _ unit: UInt8) -> Bool {
            let isUpper = 65...90 ~= unit, isLower = 97...122 ~= unit, isDigit = 48...57 ~= unit
            switch kind {
            case "alnum": return isUpper || isLower || isDigit
            case "alpha": return isUpper || isLower
            case "digit": return isDigit
            case "xdigit": return isDigit || 65...70 ~= unit || 97...102 ~= unit
            case "lower": return isLower
            case "upper": return isUpper
            case "space": return unit == 32 || 9...13 ~= unit
            case "blank": return unit == 32 || unit == 9
            case "punct": return 33...126 ~= unit && !isUpper && !isLower && !isDigit
            case "cntrl": return unit < 32 || unit == 127
            case "print": return 32...126 ~= unit
            case "graph": return 33...126 ~= unit
            default: return false
            }
        }
    }

    private let rules: [Rule]

    init(_ text: String = "") { rules = Self.lines(text).compactMap { Rule($0) } }

    /// 按字节拆行：回车换行挨着的时候，`Character` 把它们当成一个。
    static func lines(_ text: String) -> [Substring] {
        let text = text.hasPrefix("\u{feff}") ? text.dropFirst() : text[...]
        return text.utf8.split(separator: 10).map(Substring.init)
    }

    var isEmpty: Bool { rules.isEmpty }

    /// 只指这一个文件夹的一行。名字里有特别意思的字前面加反斜杠。
    static func only(_ folder: String) -> String {
        let escaped = folder.map { ch -> String in
            switch ch {
            case "*", "?", "[", "]", "\\": "\\\(ch)"
            default: String(ch)
            }
        }.joined()
        return "/\(escaped)/"
    }

    static func levels(_ path: String) -> [[UInt8]] { path.utf8.split(separator: 47).map(Array.init) }

    /// 这个文件是不是不要的。后写的说了算；上面的文件夹不要了，里面的挑不回来。
    func holds(_ path: String) -> Bool { holds(path, isItFolder: false) }

    /// 这个文件夹是不是整个都不要。
    func holdsFolder(_ path: String) -> Bool { holds(path, isItFolder: true) }

    /// 只看最后这一级是不是写明不要的，上面几层的另外问。
    func hits(_ path: String, isFolder: Bool) -> Bool {
        if isEmpty { return false }
        let lv = Self.levels(path)
        return rules.last { (isFolder || !$0.isOnly) && $0.holds(lv[...]) }.map { !$0.isBack } ?? false
    }

    private func holds(_ path: String, isItFolder: Bool) -> Bool {
        if isEmpty { return false }
        let levels = Self.levels(path)
        return (1...max(1, levels.count)).contains { depth in
            let isFolder = isItFolder || depth < levels.count
            return rules.last { (isFolder || !$0.isOnly) && $0.holds(levels.prefix(depth)) }.map { !$0.isBack } ?? false
        }
    }
}
